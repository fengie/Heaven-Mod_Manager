using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MhwModManager.Core;
using MhwModManager.Updater;

namespace MhwModManager.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly SemaphoreSlim programUpdateGate = new(1, 1);
    private readonly UpdateHandoffGate programUpdateHandoffGate = new();
    private StagedUpdate? stagedProgramUpdate;
    private Task? stagedProgramHandoffTask;
    private bool programUpdaterStarted;
    private int programUpdateFailures;
    private readonly Func<TimeSpan, CancellationToken, Task>? waitForUpdateCheck;
    private CancellationTokenSource? liveUpdates;
    private bool stagedProgramUpdateRequestedManually;
    private readonly string? programUpdateInstallRoot;
    private readonly Func<CancellationToken, Task<StagedUpdate?>>? checkAndStageProgramUpdate;

    internal MainWindowViewModel(
        AppServices services, string installRoot, Func<CancellationToken, Task<StagedUpdate?>> checkAndStage,
        Func<TimeSpan, CancellationToken, Task>? waitForCheck = null)
        : this(services)
    {
        using var trace = MasterDebugLog.BeginMethod();
        programUpdateInstallRoot = installRoot;
        checkAndStageProgramUpdate = checkAndStage;
        waitForUpdateCheck = waitForCheck ?? Task.Delay;
    }

    [ObservableProperty] private string currentProgramBuildText = "Program build unavailable";
    [ObservableProperty] private string programUpdateStatus = "Program updater has not checked yet.";
    [ObservableProperty] private string latestProgramBuildText = "Latest build: not checked";
    [ObservableProperty] private bool programUpdateCheckInProgress;

    public void StartProgramUpdater()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (disposed || programUpdaterStarted || !AutoUpdateEnabled)
        {
            if (!AutoUpdateEnabled && UpdateClientService.CanSelfUpdate(UpdateClientService.GetInstallRoot()))
                ProgramUpdateStatus = "Automatic program updates are off. Manual checks remain available.";
            return;
        }
        if (!UpdateClientService.CanSelfUpdate(programUpdateInstallRoot ?? UpdateClientService.GetInstallRoot())) return;
        programUpdaterStarted = true;
        liveUpdates = CancellationTokenSource.CreateLinkedTokenSource(backgroundCts.Token);
        _ = ProgramUpdateLoopAsync(liveUpdates);
    }

    private void StopProgramUpdater()
    {
        using var trace = MasterDebugLog.BeginMethod();
        programUpdaterStarted = false;
        liveUpdates?.Cancel();
    }

    [RelayCommand]
    private async Task CheckForProgramUpdates()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await CheckAndStageProgramUpdateAsync(manual: true, backgroundCts.Token);
    }

    private async Task ProgramUpdateLoopAsync(CancellationTokenSource lifetime)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var ct = lifetime.Token;
        var wait = waitForUpdateCheck ?? new ReleaseHintListener(s.BuildIdentity.BuildNumber).WaitAsync;
        try
        {
            while (!ct.IsCancellationRequested && AutoUpdateEnabled && stagedProgramUpdate is null)
            {
                try
                {
                    await CheckAndStageProgramUpdateAsync(manual: false, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    programUpdateFailures = Math.Min(4, programUpdateFailures + 1);
                    ProgramUpdateStatus = "Background update check interrupted. Manager will retry automatically.";
                    s.Log.Warning(ex, "Background update check interrupted.");
                }
                if (stagedProgramUpdate is not null || ct.IsCancellationRequested) return;
                var fallback = programUpdateFailures == 0
                    ? TimeSpan.FromDays(1)
                    : TimeSpan.FromMinutes(Math.Min(60, 5 << programUpdateFailures));
                try
                {
                    await wait(fallback, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    s.Log.Warning(ex, "Release notifications unavailable. Retaining scheduled fallback.");
                    await Task.Delay(fallback, ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(liveUpdates, lifetime))
            {
                liveUpdates = null;
                programUpdaterStarted = false;
            }
            lifetime.Dispose();
        }
    }

    private async Task CheckAndStageProgramUpdateAsync(bool manual, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"manual={manual}");
        var installRoot = programUpdateInstallRoot ?? UpdateClientService.GetInstallRoot();
        if (!UpdateClientService.CanSelfUpdate(installRoot))
        {
            ProgramUpdateStatus =
                "Self-update is disabled for this development/unmanaged installation.";
            return;
        }

        bool entered;
        try
        {
            // An older cancelled check may still be unwinding after an off/on toggle.
            entered = await programUpdateGate.WaitAsync(manual ? 0 : Timeout.Infinite, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        if (!entered)
        {
            if (manual) ProgramUpdateStatus = "An update check is already running.";
            return;
        }

        if (!manual && (ct.IsCancellationRequested || !AutoUpdateEnabled || stagedProgramUpdate is not null))
        {
            programUpdateGate.Release();
            return;
        }

        ProgramUpdateCheckInProgress = true;
        try
        {
            ProgramUpdateStatus = "Checking for a verified program update…";
            var staged = checkAndStageProgramUpdate is null
                ? await s.Updater.CheckAndStageAsync(s.BuildIdentity, ct)
                : await checkAndStageProgramUpdate(ct);
            programUpdateFailures = 0;
            if (staged is null)
            {
                LatestProgramBuildText =
                    $"Latest build: {s.BuildIdentity.DisplayId}";
                ProgramUpdateStatus = AutoUpdateEnabled
                    ? "Program is up to date. Live release alerts enabled. Daily backup check while open."
                    : "Program is up to date.";
                return;
            }

            stagedProgramUpdate = staged;
            stagedProgramUpdateRequestedManually = manual;
            LatestProgramBuildText =
                $"Latest build: {staged.Manifest.ProductVersion} · build {staged.Manifest.BuildNumber} · {ShortSha(staged.Manifest.SourceSha)}";
            if (AutoUpdateEnabled || stagedProgramUpdateRequestedManually)
            {
                ProgramUpdateStatus =
                    $"Verified update build {staged.Manifest.BuildNumber} is staged safely. Waiting for a safe restart point.";
                ScheduleStagedProgramHandoff();
            }
            else
            {
                ProgramUpdateStatus =
                    $"Verified update build {staged.Manifest.BuildNumber} is staged, but automatic installation is paused because automatic updates are off.";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (manual) ProgramUpdateStatus = "Program update check cancelled.";
        }
        catch (UpdateStorageCapacityException ex)
        {
            programUpdateFailures = Math.Min(4, programUpdateFailures + 1);
            ProgramUpdateStatus = ex.Message + " The current build remains active.";
            s.Log.Warning(ex,"Program updater could not stage the update because available space is insufficient.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or
            HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden })
        {
            programUpdateFailures = Math.Min(4, programUpdateFailures + 1);
            // Record only the boundary and status, never paths, tokens or response bodies.
            Exception safe = ex is HttpRequestException http
                ? new HttpRequestException("Update service denied access.", null, http.StatusCode)
                : new UnauthorizedAccessException("Windows denied local update access.");
            var id = await s.Telemetry.ReportBackgroundFailureAsync("Checking or staging the program update", safe);
            var guidance = safe is UnauthorizedAccessException
                ? "Windows denied local access. Check the update folder permissions and retry."
                : MhwModManager.Diagnostics.ExceptionPolicy.Assess(safe).UserSummary;
            ProgramUpdateStatus = $"ERROR: {guidance} The current build remains active. Reference {id}";
        }
        catch (Exception ex)
        {
            programUpdateFailures = Math.Min(4, programUpdateFailures + 1);
            ProgramUpdateStatus =
                $"Program update check failed ({ex.GetType().Name}). The current build remains active.";
            s.Log.Warning(ex,"Program updater check/stage failed non-fatally.");
        }
        finally
        {
            ProgramUpdateCheckInProgress = false;
            programUpdateGate.Release();
        }
    }

    private void ScheduleStagedProgramHandoff()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (stagedProgramUpdate is null || disposed) return;
        if (stagedProgramHandoffTask is { IsCompleted: false }) return;
        stagedProgramHandoffTask =
            ApplyStagedProgramUpdateWhenSafeAsync(backgroundCts.Token);
    }

    private async Task ApplyStagedProgramUpdateWhenSafeAsync(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        try
        {
            PreparedUpdateHandoff? prepared = null;
            StagedUpdate? preparedFor = null;
            while (!ct.IsCancellationRequested && stagedProgramUpdate is not null)
            {
                var staged = stagedProgramUpdate;
                if (staged is null) return;
                if (prepared is not null && !IsPreparedHandoffCurrent(prepared, preparedFor, staged))
                {
                    prepared = null;
                    preparedFor = null;
                }

                if (!AutoUpdateEnabled && !stagedProgramUpdateRequestedManually)
                {
                    ProgramUpdateStatus =
                        $"Verified update build {staged.Manifest.BuildNumber} remains staged; automatic installation is off.";
                    return;
                }

                if (HasStagedChanges)
                {
                    ProgramUpdateStatus =
                        $"Verified update build {staged.Manifest.BuildNumber} is ready. Apply or discard your staged mods before restart.";
                    await DelayForSafeUpdateRetryAsync(ct);
                    continue;
                }

                if (CriticalOperation || BusyVisibility == Visibility.Visible)
                {
                    ProgramUpdateStatus =
                        $"Verified update build {staged.Manifest.BuildNumber} is staged; waiting for the current operation to finish.";
                    await DelayForSafeUpdateRetryAsync(ct);
                    continue;
                }

                if (HasActiveGameProcess())
                {
                    ProgramUpdateStatus =
                        $"Verified update build {staged.Manifest.BuildNumber} is staged; it will install after the game exits.";
                    await DelayForSafeUpdateRetryAsync(ct);
                    continue;
                }

                try
                {
                    if (prepared is null)
                    {
                        prepared = await s.Updater.PrepareHandoffAsync(
                            staged,
                            UpdateClientService.GetInstallRoot(),
                            s.StartupArguments,
                            Environment.ProcessId,
                            ct,
                            managerHomeRoot:s.Paths.ToolRoot);
                        preparedFor = staged;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    ProgramUpdateStatus =
                        $"Update build {staged.Manifest.BuildNumber} is staged, but restart preparation failed ({ex.GetType().Name}). It will be retried on a later launch.";
                    s.Log.Warning(ex,"Program updater handoff preparation failed.");
                    return;
                }

                if (prepared is null || !IsPreparedHandoffCurrent(prepared, preparedFor, stagedProgramUpdate))
                {
                    prepared = null;
                    preparedFor = null;
                    continue;
                }

                if (HasStagedChanges || CriticalOperation
                    || BusyVisibility == Visibility.Visible
                    || HasActiveGameProcess())
                {
                    await DelayForSafeUpdateRetryAsync(ct);
                    continue;
                }

                if (!AutoUpdateEnabled && !stagedProgramUpdateRequestedManually)
                {
                    ProgramUpdateStatus =
                        $"Verified update build {staged.Manifest.BuildNumber} remains staged; automatic installation is off.";
                    return;
                }

                // Update checks replace stagedProgramUpdate under programUpdateGate.
                // Hold the same gate across the final identity/policy checks and
                // synchronous helper launch so a newer staged candidate cannot
                // cross the prepared-handoff boundary.
                await programUpdateGate.WaitAsync(ct);
                try
                {
                    if (!IsPreparedHandoffCurrent(prepared, preparedFor, stagedProgramUpdate))
                    {
                        prepared = null;
                        preparedFor = null;
                        continue;
                    }

                    if (!AutoUpdateEnabled && !stagedProgramUpdateRequestedManually)
                    {
                        ProgramUpdateStatus =
                            $"Verified update build {staged.Manifest.BuildNumber} remains staged; automatic installation is off.";
                        return;
                    }

                    if (HasStagedChanges || CriticalOperation
                        || BusyVisibility == Visibility.Visible
                        || HasActiveGameProcess())
                        continue;

                    if (!programUpdateHandoffGate.TryArmHandoff())
                    {
                        ProgramUpdateStatus =
                            $"Verified update build {staged.Manifest.BuildNumber} is staged; waiting for the current operation to finish.";
                        continue;
                    }

                    var keepHandoffArmed = false;
                    try
                    {
                        // No RunBusy operation can begin after the handoff gate is armed,
                        // and no update check can replace stagedProgramUpdate while
                        // programUpdateGate is held. Do not yield before helper launch.
                        if (HasStagedChanges || CriticalOperation
                            || BusyVisibility == Visibility.Visible
                            || HasActiveGameProcess()
                            || !AutoUpdateEnabled && !stagedProgramUpdateRequestedManually
                            || !IsPreparedHandoffCurrent(prepared, preparedFor, stagedProgramUpdate))
                            continue;

                        using var helper = s.Updater.LaunchHelper(prepared);
                        keepHandoffArmed = true;
                        ProgramUpdateStatus =
                            $"Installing verified update build {staged.Manifest.BuildNumber}; restarting…";
                        s.Log.Information(
                            "Program updater helper launched for build {Build}; shutting down current PID {Pid}.",
                            staged.Manifest.BuildNumber,
                            Environment.ProcessId);
                        Application.Current.Shutdown();
                        return;
                    }
                    catch (Exception ex)
                    {
                        ProgramUpdateStatus =
                            $"Update build {staged.Manifest.BuildNumber} remains staged because the updater helper could not start ({ex.GetType().Name}).";
                        s.Log.Warning(ex,"Program updater helper launch failed; current application remains active.");
                        return;
                    }
                    finally
                    {
                        if (!keepHandoffArmed)
                            programUpdateHandoffGate.DisarmHandoff();
                    }
                }
                finally
                {
                    programUpdateGate.Release();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ProgramUpdateStatus =
                $"Staged program update handoff stopped ({ex.GetType().Name}). It will be retried on a later launch.";
            s.Log.Warning(ex,"Program updater safe-handoff loop stopped non-fatally.");
        }
    }

    private static bool IsPreparedHandoffCurrent(
        PreparedUpdateHandoff? prepared,
        StagedUpdate? preparedFor,
        StagedUpdate? current)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return prepared is not null && preparedFor is not null && ReferenceEquals(preparedFor, current);
    }

    private bool HasActiveGameProcess()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        try
        {
            return s.ProcessGuard.GetKnownBlockers().Count > 0;
        }
        catch (Exception ex)
        {
            s.Log.Warning(ex,"Could not prove the game is stopped; deferring program-update restart.");
            return true;
        }
    }

    private static Task DelayForSafeUpdateRetryAsync(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return Task.Delay(TimeSpan.FromSeconds(2), ct);
    }

    private static string ShortSha(string sha)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return sha.Length <= 12 ? sha : sha[..12];
    }
}
