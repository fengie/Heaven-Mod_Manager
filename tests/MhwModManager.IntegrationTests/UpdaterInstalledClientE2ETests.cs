using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Updater;
using Xunit;

namespace MhwModManager.IntegrationTests;

[Collection(UpdaterGlobalStateFixture.Name)]
public sealed class UpdaterInstalledClientE2ETests
{
    private const string OldTag = "updater-main-60";
    private const long OldBuild = 60;
    private const string OldSource = "ffd218b6ad4e9f4fea4b143d266712a6fa17a285";
    private const string ActiveGameSelectorAutomationName = "Active game";
    private const string ActiveGameSelectorAutomationId = "ActiveGameSelector";
    private const string ExpectedFakeGameDisplayName = "Updater E2E Fake Game";
    private const string ScratchMarkerName = ".mhw-test-scratch.json";

    private static readonly JsonSerializerOptions EvidenceJson = new(UpdateProtocol.Json)
    {
        WriteIndented = true
    };

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Category", "UpdaterInstalledClientE2E")]
    public async Task Published_build_60_to_configured_target_and_fault_rollback_are_safe()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("MHW_RUN_UPDATER_INSTALLED_E2E"),
                "1",
                StringComparison.Ordinal))
            return;

        Assert.True(OperatingSystem.IsWindows(), "Installed-client updater E2E requires Windows.");

        var token = Environment.GetEnvironmentVariable("MHW_MOD_MANAGER_GITHUB_TOKEN");
        Assert.False(string.IsNullOrWhiteSpace(token),
            "Updater E2E requires MHW_MOD_MANAGER_GITHUB_TOKEN.");

        var targetBuildText = Environment.GetEnvironmentVariable("MHW_E2E_TARGET_BUILD");
        if (!long.TryParse(targetBuildText, out var targetBuild) || targetBuild <= OldBuild)
            throw new InvalidOperationException(
                $"MHW_E2E_TARGET_BUILD must be an updater build newer than {OldBuild}; got '{targetBuildText}'.");

        var targetSource = Environment.GetEnvironmentVariable("MHW_E2E_TARGET_SOURCE");
        if (string.IsNullOrWhiteSpace(targetSource)
            || targetSource.Length != 40
            || targetSource.Any(ch => !Uri.IsHexDigit(ch)))
            throw new InvalidOperationException(
                "MHW_E2E_TARGET_SOURCE must be the exact 40-hex source SHA of the published target.");
        targetSource = targetSource.ToLowerInvariant();

        var root = Path.Combine(Path.GetTempPath(), "mhw-updater-installed-e2e-" + Guid.NewGuid().ToString("N"));
        var downloads = Path.Combine(root, "downloads");
        var successInstall = Path.Combine(root, "success-install");
        var rollbackInstall = Path.Combine(root, "rollback-install");
        var managerHome = Path.Combine(root, "manager-home");
        var fakeGameRoot = Path.Combine(root, "fake-game");
        var evidencePath = Environment.GetEnvironmentVariable("MHW_E2E_EVIDENCE_PATH");
        if (string.IsNullOrWhiteSpace(evidencePath))
            evidencePath = Path.Combine(root, "evidence.json");

        Directory.CreateDirectory(root);
        await WriteScratchMarkerAsync(root);
        Directory.CreateDirectory(downloads);
        Directory.CreateDirectory(successInstall);
        Directory.CreateDirectory(rollbackInstall);
        Directory.CreateDirectory(managerHome);
        Directory.CreateDirectory(fakeGameRoot);

        var previousManagerHome = Environment.GetEnvironmentVariable("MOD_MANAGER_HOME");
        var log = new List<string>();
        var evidence = new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["oldTag"] = OldTag,
            ["oldBuild"] = OldBuild,
            ["oldSource"] = OldSource,
            ["targetBuild"] = targetBuild,
            ["targetSource"] = targetSource,
            ["startedUtc"] = DateTimeOffset.UtcNow
        };

        try
        {
            PrepareFakeGame(managerHome, fakeGameRoot);
            Environment.SetEnvironmentVariable("MOD_MANAGER_HOME", managerHome);

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            var oldRelease = await DownloadExactReleaseAsync(
                http, token!, OldTag, OldBuild, OldSource, downloads, TestToken);

            ExtractPackage(oldRelease.ArchivePath, successInstall);
            await VerifyPublishedInstallAsync(
                successInstall, oldRelease.Manifest, OldBuild, OldSource, TestToken);
            SeedSentinels(successInstall);
            var successSentinelsBefore = await SnapshotSentinelsAsync(successInstall, TestToken);

            var updaterRoot = UpdatePackageStager.GetUpdaterRoot();
            // A self-hosted Windows runner may share a user profile with a real
            // updater. Never delete that user's existing pending/staging state.
            RequireUnoccupiedUpdaterRoot(updaterRoot);
            UpdatePackageStager.EnsureUpdaterRoot(updaterRoot);

            var oldMarker = await ReleaseInstallMarker.LoadAsync(successInstall, TestToken);
            var oldExecutable = Path.Combine(
                successInstall,
                oldMarker.ExecutableRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(oldExecutable), $"Old packaged executable is missing: {oldExecutable}");

            var oldStart = new ProcessStartInfo(oldExecutable)
            {
                UseShellExecute = false,
                WorkingDirectory = successInstall
            };
            oldStart.Environment["MOD_MANAGER_HOME"] = managerHome;
            oldStart.Environment["MHW_MOD_MANAGER_GITHUB_TOKEN"] = token!;
            using var oldClient = Process.Start(oldStart)
                                  ?? throw new InvalidOperationException(
                                      "Could not launch the real build-60 installed client.");

            var confirmed = await WaitForConfirmedTransactionAsync(
                updaterRoot,
                successInstall,
                oldClient,
                targetBuild,
                targetSource,
                TimeSpan.FromMinutes(5),
                evidence,
                TestToken);

            using (var oldExitTimeout = CancellationTokenSource.CreateLinkedTokenSource(TestToken))
            {
                oldExitTimeout.CancelAfter(TimeSpan.FromSeconds(30));
                await oldClient.WaitForExitAsync(oldExitTimeout.Token);
            }
            Assert.Equal(0, oldClient.ExitCode);

            var installedIdentity = await UpdateBuildIdentity.LoadRequiredAsync(successInstall, TestToken);
            Assert.Equal(targetBuild, installedIdentity.BuildNumber);
            Assert.Equal(targetSource, installedIdentity.SourceSha, ignoreCase: true);

            var selectorUi = await VerifyInstalledSelectorUiAsync(
                confirmed.Health.ProcessId,
                ExpectedFakeGameDisplayName,
                TimeSpan.FromSeconds(30),
                TestToken);

            var targetManifest = await UpdatePackageVerifier.VerifyAsync(
                confirmed.Request.StagingRoot,
                confirmed.Request.Manifest.ProductManifestSha256,
                TestToken);
            var stagedIdentity = await UpdateBuildIdentity.LoadRequiredAsync(
                confirmed.Request.StagingRoot,
                TestToken);
            Assert.Equal(targetBuild, stagedIdentity.BuildNumber);
            Assert.Equal(targetSource, stagedIdentity.SourceSha, ignoreCase: true);

            var successSentinelsAfter = await SnapshotSentinelsAsync(successInstall, TestToken);
            AssertSnapshotsEqual(successSentinelsBefore, successSentinelsAfter);

            evidence["scenarioA"] = new
            {
                status = "PASS",
                installRoot = successInstall,
                requestPath = confirmed.RequestPath,
                targetBuild = confirmed.Request.Manifest.BuildNumber,
                targetSource = confirmed.Request.Manifest.SourceSha,
                oldClientExitCode = oldClient.ExitCode,
                healthProcessId = confirmed.Health.ProcessId,
                healthAttemptId = confirmed.Health.AttemptId,
                healthBuild = confirmed.Health.BuildNumber,
                healthSource = confirmed.Health.SourceSha,
                selectorDisplayText = selectorUi.DisplayText,
                gameSelectorEnabled = selectorUi.GameSelectorEnabled,
                settingsButtonEnabled = selectorUi.SettingsButtonEnabled,
                journalPhase = confirmed.Journal.Phase.ToString(),
                sentinelSha256 = successSentinelsAfter
            };

            StopTrackedProcessBestEffort(confirmed.Health.ProcessId);

            ExtractPackage(oldRelease.ArchivePath, rollbackInstall);
            var rollbackOldManifest = await VerifyPublishedInstallAsync(
                rollbackInstall, oldRelease.Manifest, OldBuild, OldSource, TestToken);
            SeedSentinels(rollbackInstall);
            var rollbackSentinelsBefore = await SnapshotSentinelsAsync(rollbackInstall, TestToken);
            var oldOwnedBefore = await SnapshotOwnedAsync(
                rollbackInstall, rollbackOldManifest, TestToken);

            UpdatePackageStager.EnsureUpdaterRoot(updaterRoot);
            var rollbackRoot = Path.Combine(
                updaterRoot, "e2e-rollback-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(rollbackRoot);
            var rollbackRequest = new UpdateApplyRequest(
                confirmed.Request.Manifest,
                rollbackInstall,
                confirmed.Request.StagingRoot,
                Path.Combine(rollbackRoot, "backup"),
                Path.Combine(rollbackRoot, "journal.json"),
                Path.Combine(rollbackRoot, "pending.json"),
                Path.Combine(rollbackRoot, "health.json"),
                Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                Environment.ProcessId,
                []);

            var injected = false;
            var rollbackInstaller = new UpdateInstaller(
                (point, _) =>
                {
                    if (point != UpdateApplyFaultPoint.AfterFileApply || injected) return;
                    injected = true;
                    throw new InvalidOperationException("installed-e2e-injected-after-first-file");
                },
                message =>
                {
                    log.Add(message);
                    Console.WriteLine("[updater-e2e-rollback] " + message);
                });

            var injectedError = await Assert.ThrowsAsync<InvalidOperationException>(
                () => rollbackInstaller.ApplyAsync(rollbackRequest, TestToken));
            Assert.Equal("installed-e2e-injected-after-first-file", injectedError.Message);
            Assert.True(injected);

            var rollbackJournal = await ReadJournalAsync(rollbackRequest.JournalPath, TestToken);
            Assert.Equal(UpdateJournalPhase.RolledBack, rollbackJournal.Phase);
            Assert.Equal(targetBuild, rollbackJournal.TargetBuildNumber);
            Assert.Equal(targetSource, rollbackJournal.TargetSourceSha, ignoreCase: true);

            var oldOwnedAfter = await SnapshotOwnedAsync(
                rollbackInstall, rollbackOldManifest, TestToken);
            AssertSnapshotsEqual(oldOwnedBefore, oldOwnedAfter);

            var rollbackSentinelsAfter = await SnapshotSentinelsAsync(rollbackInstall, TestToken);
            AssertSnapshotsEqual(rollbackSentinelsBefore, rollbackSentinelsAfter);

            var oldPaths = rollbackOldManifest.Files
                .Select(x => Normalize(x.Path))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var newOnlyPaths = targetManifest.Files
                .Select(x => Normalize(x.Path))
                .Where(x => !oldPaths.Contains(x))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var relative in newOnlyPaths)
                Assert.False(
                    File.Exists(Path.Combine(rollbackInstall, relative.Replace('/', Path.DirectorySeparatorChar))),
                    $"Rollback left target-only product file '{relative}'.");

            var restoredIdentity = await UpdateBuildIdentity.LoadRequiredAsync(rollbackInstall, TestToken);
            Assert.Equal(OldBuild, restoredIdentity.BuildNumber);
            Assert.Equal(OldSource, restoredIdentity.SourceSha, ignoreCase: true);

            evidence["scenarioB"] = new
            {
                status = "PASS",
                installRoot = rollbackInstall,
                journalPhase = rollbackJournal.Phase.ToString(),
                restoredBuild = restoredIdentity.BuildNumber,
                restoredSource = restoredIdentity.SourceSha,
                oldOwnedFileCount = oldOwnedAfter.Count,
                targetOnlyFileCount = newOnlyPaths.Length,
                targetOnlyPaths = newOnlyPaths,
                sentinelSha256 = rollbackSentinelsAfter
            };
            evidence["productLog"] = log;
            evidence["completedUtc"] = DateTimeOffset.UtcNow;

            await WriteEvidenceAsync(evidencePath!, evidence, TestToken);
        }
        catch (Exception ex)
        {
            evidence["status"] = "FAIL";
            evidence["failureType"] = ex.GetType().FullName;
            evidence["failureMessage"] = ex.Message;
            evidence["productLog"] = log;
            evidence["completedUtc"] = DateTimeOffset.UtcNow;
            try { await WriteEvidenceAsync(evidencePath!, evidence, CancellationToken.None); } catch { }
            throw;
        }
        finally
        {
            Environment.SetEnvironmentVariable("MOD_MANAGER_HOME", previousManagerHome);
            StopProcessesFromInstallRootBestEffort(successInstall);
            StopProcessesFromInstallRootBestEffort(rollbackInstall);
            DeleteOwnedScratchDirectory(root);
        }
    }

    private static async Task<ConfirmedTransaction> WaitForConfirmedTransactionAsync(
        string updaterRoot,
        string installRoot,
        Process launchedClient,
        long targetBuild,
        string targetSource,
        TimeSpan timeout,
        Dictionary<string, object?> evidence,
        CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        var transactionsRoot = Path.Combine(updaterRoot, "transactions");
        var expectedRoot = Path.TrimEndingDirectorySeparator(installRoot);
        var expectedProcessId = launchedClient.Id;
        var lastObservation = "AwaitingApplyRequest";
        var matchingRequestObserved = false;
        var otherRequestObserved = false;
        var mismatchedJournalObserved = false;
        var healthFileObserved = false;
        var journalPhases = new HashSet<UpdateJournalPhase>();
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(transactionsRoot))
            {
                foreach (var requestPath in Directory.EnumerateFiles(
                             transactionsRoot,
                             "apply-request.json",
                             SearchOption.AllDirectories))
                {
                    UpdateApplyRequest request;
                    try
                    {
                        request = await UpdateRequestStore.ReadAsync(requestPath, ct);
                    }
                    catch (Exception ex) when (ex is IOException or JsonException)
                    {
                        continue;
                    }

                    if (request.Manifest.BuildNumber != targetBuild
                        || !string.Equals(
                            request.Manifest.SourceSha,
                            targetSource,
                            StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (request.CurrentProcessId != expectedProcessId ||
                        !string.Equals(Path.TrimEndingDirectorySeparator(request.InstallRoot), expectedRoot,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        otherRequestObserved = true;
                        continue;
                    }

                    matchingRequestObserved = true;
                    lastObservation = "AwaitingJournal";
                    var hasHealthFile = File.Exists(request.HealthFile);
                    healthFileObserved |= hasHealthFile;
                    if (!File.Exists(request.JournalPath))
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
                        continue;
                    }

                    UpdateJournal journal;
                    try
                    {
                        journal = await ReadJournalAsync(request.JournalPath, ct);
                    }
                    catch (Exception ex) when (ex is IOException or JsonException)
                    {
                        lastObservation = "JournalUnreadable";
                        continue;
                    }

                    if (journal.TargetBuildNumber != request.Manifest.BuildNumber ||
                        !string.Equals(journal.TargetSourceSha, request.Manifest.SourceSha,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        mismatchedJournalObserved = true;
                        lastObservation = "JournalTargetMismatch";
                        continue;
                    }

                    journalPhases.Add(journal.Phase);
                    lastObservation = "AwaitingConfirmation";
                    if (journal.Phase == UpdateJournalPhase.RolledBack)
                        throw new InvalidOperationException(
                            "Real installed-client update rolled back instead of reaching startup health.");
                    if (journal.Phase == UpdateJournalPhase.Failed)
                        throw new InvalidOperationException(
                            "Real installed-client update entered Failed state.");

                    if (journal.Phase != UpdateJournalPhase.Confirmed)
                        continue;

                    lastObservation = "AwaitingStartupHealth";
                    if (!hasHealthFile)
                        continue;

                    UpdateStartupHealth? health;
                    try
                    {
                        health = JsonSerializer.Deserialize<UpdateStartupHealth>(
                            await File.ReadAllTextAsync(request.HealthFile, ct),
                            UpdateProtocol.Json);
                    }
                    catch (Exception ex) when (ex is IOException or JsonException)
                    {
                        lastObservation = "StartupHealthUnreadable";
                        continue;
                    }

                    if (health is null)
                    {
                        lastObservation = "StartupHealthUnreadable";
                        continue;
                    }
                    Assert.Equal(request.HealthToken, health.Token);
                    Assert.Equal(targetBuild, health.BuildNumber);
                    Assert.Equal(targetSource, health.SourceSha, ignoreCase: true);
                    Assert.True(health.ProcessId > 0);
                    Assert.False(string.IsNullOrWhiteSpace(health.AttemptId));
                    return new ConfirmedTransaction(
                        requestPath,
                        request,
                        journal,
                        health);
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        }

        int? clientExitCode = launchedClient.HasExited ? launchedClient.ExitCode : null;
        var clientState = clientExitCode is int exitCode ? $"exited ({exitCode})" : "running";
        var phaseNames = journalPhases.Order().Select(phase => phase.ToString()).ToArray();
        evidence["confirmationTimeout"] = new
        {
            lastObservation = !matchingRequestObserved && otherRequestObserved ? "AwaitingScopedApplyRequest" : lastObservation,
            clientState = clientExitCode.HasValue ? "exited" : "running",
            clientExitCode,
            matchingRequestObserved,
            otherRequestObserved,
            mismatchedJournalObserved,
            healthFileObserved,
            journalPhases = phaseNames,
            runtimeLogPresentAtTimeout = File.Exists(Path.Combine(updaterRoot, "updater.log"))
        };
        var phases = phaseNames.Length == 0 ? "none" : string.Join(", ", phaseNames);
        throw new TimeoutException(
            $"Timed out waiting for real installed-client update to confirm build {targetBuild}. " +
            $"Legacy client: {clientState}. Matching request observed: {matchingRequestObserved}. " +
            $"Other same-build request observed: {otherRequestObserved}. " +
            $"Journal phases observed: {phases}. Health file observed: {healthFileObserved}.");
    }

    private static async Task<SelectorUiEvidence> VerifyInstalledSelectorUiAsync(
        int processId,
        string expectedDisplayName,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        Exception? lastError = null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var process = Process.GetProcessById(processId);
                if (process.HasExited)
                    throw new InvalidOperationException(
                        $"Updated client process {processId} exited before UI acceptance.");

                process.Refresh();
                AutomationElement? window = null;
                if (process.MainWindowHandle != IntPtr.Zero)
                    window = AutomationElement.FromHandle(process.MainWindowHandle);

                window ??= FindTopLevelWindowForProcess(processId);
                if (window is null)
                    throw new InvalidOperationException(
                        $"No top-level WPF window is available for updated client process {processId}.");

                var selector = FindRawDescendant(
                    window,
                    element =>
                    {
                        var current = element.Current;
                        return string.Equals(
                                   current.AutomationId,
                                   ActiveGameSelectorAutomationId,
                                   StringComparison.Ordinal)
                               || ((current.ControlType == ControlType.MenuItem || current.ControlType == ControlType.ComboBox)
                                   && string.Equals(
                                       current.Name,
                                       ActiveGameSelectorAutomationName,
                                       StringComparison.Ordinal));
                    });

                if (selector is null)
                    throw new InvalidOperationException(
                        $"Could not find selector id '{ActiveGameSelectorAutomationId}' / name " +
                        $"'{ActiveGameSelectorAutomationName}' in the updated client. " +
                        $"Window UIA: {DescribeRawSubtree(window)}");

                var selectorCurrent = selector.Current;
                var legacyPicker = selectorCurrent.ControlType == ControlType.ComboBox;
                if (selectorCurrent.ControlType != ControlType.MenuItem && !legacyPicker)
                    throw new InvalidOperationException(
                        $"Installed selector had control type '{selectorCurrent.ControlType.ProgrammaticName}' instead of a current or legacy game picker.");

                if (selectorCurrent.IsOffscreen || selectorCurrent.BoundingRectangle.IsEmpty)
                    throw new InvalidOperationException(
                        "Installed selector is not visibly bounded in the updated client.");

                if (!string.Equals(
                        selectorCurrent.Name,
                        ActiveGameSelectorAutomationName,
                        StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        $"Installed selector accessibility name was '{selectorCurrent.Name}'; " +
                        $"expected '{ActiveGameSelectorAutomationName}'.");

                var displayText = selectorCurrent.ItemStatus?.Trim();
                if (!string.Equals(displayText, expectedDisplayName, StringComparison.Ordinal))
                {
                    if (displayText?.Contains("GameProfile {", StringComparison.Ordinal) == true)
                        throw new InvalidOperationException(
                            "Installed selector exposed raw GameProfile record text instead of DisplayName " +
                            "on the ComboBox automation peer.");

                    throw new InvalidOperationException(
                        $"Installed selector automation value was '{displayText ?? "<missing>"}'; " +
                        $"expected '{expectedDisplayName}'. Selector UIA: {DescribeRawSubtree(selector)}");
                }

                if (!selectorCurrent.IsEnabled || !selector.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out _))
                    throw new InvalidOperationException("The installed game picker cannot be opened.");

                // Older immutable updater targets (including the pinned hosted probe) use two controls.
                if (legacyPicker && FindNamedButton(window, "Switch")?.Current.IsEnabled != true)
                    throw new InvalidOperationException("The legacy game picker has no enabled Switch action.");

                var settingsButton = FindNamedButton(window, "Settings");
                if (settingsButton is null || !settingsButton.Current.IsEnabled)
                    throw new InvalidOperationException(
                        "Installed selector acceptance could not find an enabled Settings button.");

                var confirmedDisplayText = displayText
                    ?? throw new InvalidOperationException(
                        "Installed selector matched the expected name but exposed a null display text.");

                return new SelectorUiEvidence(
                    confirmedDisplayText,
                    selectorCurrent.IsEnabled,
                    settingsButton.Current.IsEnabled);
            }
            catch (Exception ex) when (
                ex is ArgumentException
                    or InvalidOperationException
                    or ElementNotAvailableException
                    or COMException)
            {
                lastError = ex;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
        }

        throw new TimeoutException(
            $"Timed out waiting for installed selector UI acceptance for process {processId}. " +
            $"Last error: {lastError?.Message ?? "none"}",
            lastError);
    }

    private static AutomationElement? FindTopLevelWindowForProcess(int processId)
    {
        var windows = AutomationElement.RootElement.FindAll(
            TreeScope.Children,
            new PropertyCondition(AutomationElement.ProcessIdProperty, processId));
        for (var i = 0; i < windows.Count; i++)
        {
            var window = windows[i];
            if (window.Current.ControlType == ControlType.Window)
                return window;
        }

        return null;
    }

    private static AutomationElement? FindNamedButton(AutomationElement root, string name) =>
        FindRawDescendant(
            root,
            element =>
            {
                var current = element.Current;
                return current.ControlType == ControlType.Button
                       && string.Equals(current.Name, name, StringComparison.Ordinal);
            });

    private static AutomationElement? FindRawDescendant(
        AutomationElement root,
        Func<AutomationElement, bool> predicate)
    {
        foreach (var element in EnumerateRawDescendants(root))
        {
            try
            {
                if (predicate(element))
                    return element;
            }
            catch (ElementNotAvailableException)
            {
            }
        }

        return null;
    }

    private static IEnumerable<AutomationElement> EnumerateRawDescendants(
        AutomationElement root,
        int maxElements = 512)
    {
        var walker = TreeWalker.RawViewWalker;
        var stack = new Stack<AutomationElement>();
        var first = TryGetFirstChild(walker, root);
        if (first is not null)
            stack.Push(first);

        var seen = 0;
        while (stack.Count > 0 && seen < maxElements)
        {
            var element = stack.Pop();
            seen++;
            yield return element;

            var sibling = TryGetNextSibling(walker, element);
            if (sibling is not null)
                stack.Push(sibling);

            var child = TryGetFirstChild(walker, element);
            if (child is not null)
                stack.Push(child);
        }
    }

    private static AutomationElement? TryGetFirstChild(
        TreeWalker walker,
        AutomationElement element)
    {
        try
        {
            return walker.GetFirstChild(element);
        }
        catch (ElementNotAvailableException)
        {
            return null;
        }
    }

    private static AutomationElement? TryGetNextSibling(
        TreeWalker walker,
        AutomationElement element)
    {
        try
        {
            return walker.GetNextSibling(element);
        }
        catch (ElementNotAvailableException)
        {
            return null;
        }
    }

    private static string DescribeRawSubtree(AutomationElement root)
    {
        var snapshots = new List<string>();
        foreach (var element in EnumerateRawDescendants(root, maxElements: 96))
        {
            try
            {
                var current = element.Current;
                snapshots.Add(
                    $"{current.ControlType.ProgrammaticName}" +
                    $" id='{current.AutomationId}' name='{current.Name}' offscreen={current.IsOffscreen}");
            }
            catch (ElementNotAvailableException)
            {
                snapshots.Add("<element unavailable>");
            }
        }

        return snapshots.Count == 0 ? "<empty>" : string.Join(" | ", snapshots);
    }

    private static void PrepareFakeGame(string managerHome, string fakeGameRoot)
    {
        Directory.CreateDirectory(fakeGameRoot);
        Directory.CreateDirectory(Path.Combine(fakeGameRoot, "Mods"));
        var sourceExe = Environment.GetEnvironmentVariable("ComSpec") ?? @"C:\Windows\System32\cmd.exe";
        var fakeExe = Path.Combine(fakeGameRoot, "FakeGame.exe");
        File.Copy(sourceExe, fakeExe, overwrite: true);

        var stateRoot = Path.Combine(managerHome, "State");
        var registry = new GameProfileRegistry(stateRoot);
        var profile = GameProfile.Generic(
            "updater-e2e-game",
            ExpectedFakeGameDisplayName,
            fakeGameRoot,
            "FakeGame.exe",
            "Mods");
        registry.Upsert(profile);
        registry.SetActive(profile.Id);
    }

    [Fact]
    public void Installed_e2e_rejects_foreign_updater_state_without_deleting_it()
    {
        var sandbox = Path.Combine(Path.GetTempPath(),
            "mhwmm-e2e-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        var pending = Path.Combine(sandbox, UpdateProtocol.PendingFileName);
        try
        {
            File.WriteAllText(pending, "UNRELATED-UPDATER-STATE");
            var error = Assert.Throws<InvalidOperationException>(
                () => RequireUnoccupiedUpdaterRoot(sandbox));
            Assert.Contains("refusing to delete", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("UNRELATED-UPDATER-STATE", File.ReadAllText(pending));
        }
        finally
        {
            Directory.Delete(sandbox, recursive: true);
        }
    }

    [Fact]
    public void Installed_e2e_accepts_a_clean_runner_root_without_mutation()
    {
        var sandbox = Path.Combine(Path.GetTempPath(),
            "mhwmm-e2e-clean-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        try
        {
            RequireUnoccupiedUpdaterRoot(sandbox);
            Assert.Empty(Directory.EnumerateFileSystemEntries(sandbox));
        }
        finally
        {
            Directory.Delete(sandbox, recursive: true);
        }
    }

    [Fact]
    public async Task Installed_e2e_timeout_reports_when_no_scoped_request_was_seen()
    {
        var sandbox = Directory.CreateTempSubdirectory("mhwmm-e2e-confirmation-");
        using var client = Process.GetCurrentProcess();
        try
        {
            var evidence = new Dictionary<string, object?>();
            var error = await Assert.ThrowsAsync<TimeoutException>(() => WaitForConfirmedTransactionAsync(
                sandbox.FullName, sandbox.FullName, client, OldBuild + 1, OldSource, TimeSpan.FromMilliseconds(100), evidence, TestToken));
            Assert.Contains("Legacy client: running", error.Message, StringComparison.Ordinal);
            Assert.Contains("Matching request observed: False", error.Message, StringComparison.Ordinal);
            Assert.Contains("Journal phases observed: none", error.Message, StringComparison.Ordinal);
            Assert.Contains("Health file observed: False", error.Message, StringComparison.Ordinal);
            var timeout = JsonSerializer.SerializeToElement(evidence["confirmationTimeout"]);
            Assert.Equal("AwaitingApplyRequest", timeout.GetProperty("lastObservation").GetString());
            Assert.Equal("running", timeout.GetProperty("clientState").GetString());
            Assert.Equal(JsonValueKind.Null, timeout.GetProperty("clientExitCode").ValueKind);
            Assert.False(timeout.GetProperty("matchingRequestObserved").GetBoolean());
            Assert.False(timeout.GetProperty("runtimeLogPresentAtTimeout").GetBoolean());
        }
        finally { sandbox.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public async Task Installed_e2e_timeout_distinguishes_scoped_progress_from_other_transactions(
        bool otherRoot, bool otherProcess, bool otherJournalBuild, bool otherJournalSource)
    {
        var sandbox = Directory.CreateTempSubdirectory("mhwmm-e2e-confirmation-");
        using var client = Process.GetCurrentProcess();
        try
        {
            var installRoot = sandbox.CreateSubdirectory("installed").FullName;
            const string privateCanary = "synthetic-private-updater-evidence-canary";
            var transaction = Directory.CreateDirectory(Path.Combine(sandbox.FullName, "transactions", "fixture")).FullName;
            var fixtureManifest = new UpdateManifest(UpdateProtocol.ManifestSchemaVersion, UpdateProtocol.Channel,
                "8.0.0", OldSource, OldBuild + 1, "fixture.zip", 1, new string('0', 64), new string('1', 64),
                "MHW Mod Manager.exe", UpdateProtocol.UpdaterProtocolVersion, DateTimeOffset.UtcNow);
            var request = new UpdateApplyRequest(fixtureManifest, otherRoot ? sandbox.FullName : installRoot,
                transaction, transaction, Path.Combine(transaction, "journal.json"),
                Path.Combine(transaction, "pending.json"), Path.Combine(transaction, "health.json"),
                privateCanary, otherProcess ? checked(client.Id + 1) : client.Id, []);
            var otherRequest = otherRoot || otherProcess;
            var mismatchedJournal = otherJournalBuild || otherJournalSource;
            var phase = otherRequest || mismatchedJournal ? UpdateJournalPhase.Confirmed : UpdateJournalPhase.AppliedAwaitingHealth;
            await File.WriteAllTextAsync(Path.Combine(transaction, "apply-request.json"),
                JsonSerializer.Serialize(request, UpdateProtocol.Json), TestToken);
            await File.WriteAllTextAsync(request.JournalPath,
                JsonSerializer.Serialize(new UpdateJournal(phase, fixtureManifest.BuildNumber + (otherJournalBuild ? 1 : 0),
                    otherJournalSource ? new string('f', 40) : OldSource,
                    DateTimeOffset.UtcNow), UpdateProtocol.Json), TestToken);

            if (otherRequest || mismatchedJournal)
            {
                var health = new UpdateStartupHealth(request.HealthToken, "fixture-attempt", client.Id,
                    fixtureManifest.BuildNumber, OldSource, DateTimeOffset.UtcNow);
                await File.WriteAllTextAsync(request.HealthFile, JsonSerializer.Serialize(health, UpdateProtocol.Json), TestToken);
            }

            await File.WriteAllTextAsync(Path.Combine(sandbox.FullName, "updater.log"), privateCanary, TestToken);
            var evidence = new Dictionary<string, object?>();
            var error = await Assert.ThrowsAsync<TimeoutException>(() => WaitForConfirmedTransactionAsync(
                sandbox.FullName, installRoot, client, fixtureManifest.BuildNumber, OldSource,
                TimeSpan.FromMilliseconds(200), evidence, TestToken));
            Assert.Contains($"Matching request observed: {!otherRequest}", error.Message, StringComparison.Ordinal);
            Assert.Contains($"Other same-build request observed: {otherRequest}", error.Message, StringComparison.Ordinal);
            Assert.Contains($"Journal phases observed: {(otherRequest || mismatchedJournal ? "none" : nameof(UpdateJournalPhase.AppliedAwaitingHealth))}",
                error.Message, StringComparison.Ordinal);
            Assert.Contains($"Health file observed: {mismatchedJournal}", error.Message, StringComparison.Ordinal);
            var evidencePath = Path.Combine(sandbox.FullName, "evidence.json");
            await WriteEvidenceAsync(evidencePath, evidence, TestToken);
            var json = await File.ReadAllTextAsync(evidencePath, TestToken);
            Assert.DoesNotContain(privateCanary, json, StringComparison.Ordinal);
            Assert.DoesNotContain("apply-request.json", json, StringComparison.Ordinal);
            Assert.DoesNotContain(JsonEncodedText.Encode(installRoot).ToString(), json, StringComparison.Ordinal);
            using var payload = JsonDocument.Parse(json);
            var timeout = payload.RootElement.GetProperty("confirmationTimeout");
            Assert.Equal(otherRequest ? "AwaitingScopedApplyRequest" : mismatchedJournal ? "JournalTargetMismatch" : "AwaitingConfirmation",
                timeout.GetProperty("lastObservation").GetString());
            Assert.Equal(!otherRequest, timeout.GetProperty("matchingRequestObserved").GetBoolean());
            Assert.Equal(otherRequest, timeout.GetProperty("otherRequestObserved").GetBoolean());
            Assert.Equal(mismatchedJournal, timeout.GetProperty("mismatchedJournalObserved").GetBoolean());
            Assert.True(timeout.GetProperty("runtimeLogPresentAtTimeout").GetBoolean());
            var phases = timeout.GetProperty("journalPhases").EnumerateArray().Select(phase => phase.GetString());
            Assert.Equal(otherRequest || mismatchedJournal ? [] : new[] { nameof(UpdateJournalPhase.AppliedAwaitingHealth) }, phases);
        }
        finally { sandbox.Delete(recursive: true); }
    }

    private static void RequireUnoccupiedUpdaterRoot(string updaterRoot)
    {
        if (!Directory.Exists(updaterRoot)) return;
        if ((File.GetAttributes(updaterRoot) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Updater E2E root is a reparse point; refusing unsafe test setup.");
        if (Directory.EnumerateFileSystemEntries(updaterRoot).Any())
            throw new InvalidOperationException(
                "Updater E2E needs a dedicated empty Windows updater state root; refusing to delete existing pending, staged, transaction, or unrelated user state.");
    }

    private static void SeedSentinels(string installRoot)
    {
        Directory.CreateDirectory(Path.Combine(installRoot, "Mods"));
        Directory.CreateDirectory(Path.Combine(installRoot, "Mods by Game", "nier-automata", "Downloads"));
        Directory.CreateDirectory(Path.Combine(installRoot, "State"));
        File.WriteAllText(Path.Combine(installRoot, "Mods", "e2e-user.mod"), "E2E-USER-MOD");
        File.WriteAllText(Path.Combine(installRoot, "Mods by Game", "nier-automata", "Downloads", "e2e-user.zip"), "E2E-GAME-DOWNLOAD");
        File.WriteAllText(Path.Combine(installRoot, "State", "e2e-state.json"), "{\"e2e\":true}");
        File.WriteAllText(Path.Combine(installRoot, "e2e-unknown-user-file.txt"), "E2E-UNKNOWN");
    }

    private static async Task<Dictionary<string, string>> SnapshotSentinelsAsync(
        string installRoot,
        CancellationToken ct)
    {
        var paths = new[]
        {
            "Mods/e2e-user.mod",
            "Mods by Game/nier-automata/Downloads/e2e-user.zip",
            "State/e2e-state.json",
            "e2e-unknown-user-file.txt"
        };
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in paths)
        {
            var full = Path.Combine(
                installRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(full), $"Sentinel is missing: {relative}");
            result[relative] = await UpdatePackageVerifier.HashFileAsync(full, ct);
        }
        return result;
    }

    private static async Task<Dictionary<string, string>> SnapshotOwnedAsync(
        string installRoot,
        ProductFileManifest manifest,
        CancellationToken ct)
    {
        var paths = manifest.Files.Select(x => Normalize(x.Path))
            .Append(UpdateProtocol.ProductManifestFileName)
            .Append(UpdateProtocol.InstallMarkerFileName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in paths)
        {
            var full = Path.Combine(
                installRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(full), $"Owned file is missing: {relative}");
            result[relative] = await UpdatePackageVerifier.HashFileAsync(full, ct);
        }
        return result;
    }

    private static void AssertSnapshotsEqual(
        Dictionary<string, string> expected,
        Dictionary<string, string> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach (var pair in expected)
        {
            Assert.True(actual.TryGetValue(pair.Key, out var value),
                $"Snapshot path disappeared: {pair.Key}");
            Assert.Equal(pair.Value, value, ignoreCase: true);
        }
    }

    private static async Task<ProductFileManifest> VerifyPublishedInstallAsync(
        string installRoot,
        UpdateManifest releaseManifest,
        long expectedBuild,
        string expectedSource,
        CancellationToken ct)
    {
        var product = await UpdatePackageVerifier.VerifyAsync(
            installRoot, releaseManifest.ProductManifestSha256, ct);
        var identity = await UpdateBuildIdentity.LoadRequiredAsync(installRoot, ct);
        Assert.Equal(expectedBuild, identity.BuildNumber);
        Assert.Equal(expectedSource, identity.SourceSha, ignoreCase: true);
        var marker = await ReleaseInstallMarker.LoadAsync(installRoot, ct);
        Assert.Equal(expectedBuild, marker.Build.BuildNumber);
        Assert.Equal(expectedSource, marker.Build.SourceSha, ignoreCase: true);
        return product;
    }

    private static void ExtractPackage(string archivePath, string destination)
    {
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        ZipFile.ExtractToDirectory(archivePath, destination);
    }

    private static async Task<DownloadedRelease> DownloadExactReleaseAsync(
        HttpClient http,
        string token,
        string tag,
        long expectedBuild,
        string expectedSource,
        string downloadRoot,
        CancellationToken ct)
    {
        using var releaseRequest = CreateGitHubRequest(
            HttpMethod.Get,
            $"https://api.github.com/repos/{UpdateProtocol.Repository}/releases/tags/{tag}",
            token,
            "application/vnd.github+json");
        using var releaseResponse = await http.SendAsync(
            releaseRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        releaseResponse.EnsureSuccessStatusCode();
        using var releaseDoc = JsonDocument.Parse(
            await releaseResponse.Content.ReadAsStringAsync(ct));
        var root = releaseDoc.RootElement;
        Assert.False(root.GetProperty("draft").GetBoolean());
        Assert.False(root.GetProperty("prerelease").GetBoolean());
        if (root.TryGetProperty("immutable", out var immutable))
            Assert.True(immutable.GetBoolean(), $"Release {tag} is not immutable.");

        var assets = root.GetProperty("assets").EnumerateArray()
            .Select(x => new ReleaseAsset(
                x.GetProperty("name").GetString() ?? string.Empty,
                x.GetProperty("url").GetString() ?? string.Empty,
                x.GetProperty("size").GetInt64(),
                x.TryGetProperty("digest", out var digest) ? digest.GetString() : null))
            .ToArray();

        var manifestAsset = Assert.Single(
            assets,
            x => string.Equals(
                x.Name, "update-manifest.json", StringComparison.OrdinalIgnoreCase));
        var manifestBytes = await DownloadAssetBytesAsync(
            http, token, manifestAsset.ApiUrl, 64 * 1024, ct);
        var manifest = DeserializeManifestBytes(manifestBytes, tag);
        manifest.Validate();
        Assert.Equal(expectedBuild, manifest.BuildNumber);
        Assert.Equal(expectedSource, manifest.SourceSha, ignoreCase: true);

        var packageAsset = Assert.Single(
            assets,
            x => string.Equals(
                x.Name, manifest.ArtifactName, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(manifest.ArtifactSize, packageAsset.Size);
        if (!string.IsNullOrWhiteSpace(packageAsset.Digest))
            Assert.Equal(
                "sha256:" + manifest.Sha256.ToLowerInvariant(),
                packageAsset.Digest!.ToLowerInvariant());

        var archivePath = Path.Combine(downloadRoot, $"{tag}-{manifest.ArtifactName}");
        await DownloadAssetToFileAsync(
            http, token, packageAsset.ApiUrl, archivePath, manifest.ArtifactSize, ct);
        var archiveHash = await UpdatePackageVerifier.HashFileAsync(archivePath, ct);
        Assert.Equal(manifest.Sha256, archiveHash, ignoreCase: true);

        return new DownloadedRelease(manifest, archivePath);
    }

    private static UpdateManifest DeserializeManifestBytes(byte[] bytes, string tag)
    {
        ReadOnlySpan<byte> json = bytes;
        if (json.Length >= 3 && json[0] == 0xEF && json[1] == 0xBB && json[2] == 0xBF)
            json = json[3..];
        return JsonSerializer.Deserialize<UpdateManifest>(json, UpdateProtocol.Json)
               ?? throw new InvalidDataException($"Release {tag} manifest is empty.");
    }

    private static HttpRequestMessage CreateGitHubRequest(
        HttpMethod method,
        string uri,
        string token,
        string accept)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.UserAgent.ParseAdd("MHW-Manual-Mod-Manager-Updater-E2E/1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return request;
    }

    private static async Task<byte[]> DownloadAssetBytesAsync(
        HttpClient http,
        string token,
        string apiUrl,
        int maxBytes,
        CancellationToken ct)
    {
        using var request = CreateGitHubRequest(
            HttpMethod.Get, apiUrl, token, "application/octet-stream");
        using var response = await http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(), ct);
            if (read == 0) break;
            Assert.True(memory.Length + read <= maxBytes, "Release metadata exceeded size budget.");
            await memory.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return memory.ToArray();
    }

    private static async Task DownloadAssetToFileAsync(
        HttpClient http,
        string token,
        string apiUrl,
        string destination,
        long expectedBytes,
        CancellationToken ct)
    {
        using var request = CreateGitHubRequest(
            HttpMethod.Get, apiUrl, token, "application/octet-stream");
        using var response = await http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true);
        await input.CopyToAsync(output, 128 * 1024, ct);
        await output.FlushAsync(ct);
        Assert.Equal(expectedBytes, output.Length);
    }

    private static async Task<UpdateJournal> ReadJournalAsync(
        string path,
        CancellationToken ct)
    {
        Assert.True(File.Exists(path), $"Updater journal is missing: {path}");
        return JsonSerializer.Deserialize<UpdateJournal>(
                   await File.ReadAllTextAsync(path, ct),
                   UpdateProtocol.Json)
               ?? throw new InvalidDataException("Updater journal is empty.");
    }

    private static async Task WriteEvidenceAsync(
        string path,
        IReadOnlyDictionary<string, object?> evidence,
        CancellationToken ct)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(path))
                     ?? throw new InvalidOperationException("Evidence path has no parent.");
        Directory.CreateDirectory(parent);
        await File.WriteAllTextAsync(
            path,
            JsonSerializer.Serialize(evidence, EvidenceJson),
            ct);
    }

    private static string Normalize(string path) => path.Replace('\\', '/').Trim('/');

    private static async Task WriteScratchMarkerAsync(string root)
    {
        using var process = Process.GetCurrentProcess();
        var marker = new
        {
            schema = "mhw-test-scratch/v1",
            owner = nameof(UpdaterInstalledClientE2ETests),
            processId = Environment.ProcessId,
            processStartUtc = process.StartTime.ToUniversalTime(),
            createdUtc = DateTimeOffset.UtcNow
        };
        await File.WriteAllTextAsync(
            Path.Combine(root, ScratchMarkerName),
            JsonSerializer.Serialize(marker, EvidenceJson));
    }

    private static void DeleteOwnedScratchDirectory(string root)
    {
        if (!Directory.Exists(root)) return;

        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
        if (!fullRoot.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(fullRoot).StartsWith(
                "mhw-updater-installed-e2e-",
                StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Refusing to delete unexpected updater E2E scratch root: {fullRoot}");

        if ((File.GetAttributes(fullRoot) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Refusing to recursively delete reparse-point scratch root: {fullRoot}");

        var markerPath = Path.Combine(fullRoot, ScratchMarkerName);
        if (!File.Exists(markerPath))
            throw new IOException($"Refusing to delete unmarked updater E2E scratch root: {fullRoot}");

        Exception? last = null;
        for (var attempt = 1; attempt <= 8; attempt++)
        {
            if (!Directory.Exists(fullRoot)) return;
            try
            {
                Directory.Delete(fullRoot, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                if (attempt < 8)
                    Thread.Sleep(100 * attempt);
            }
        }

        throw new IOException(
            $"Failed to remove updater E2E scratch root after stopping owned processes and retrying: {fullRoot}",
            last);
    }

    private static void StopTrackedProcessBestEffort(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(15000);
            }
        }
        catch (Exception ex) when (
            ex is ArgumentException
                or InvalidOperationException
                or System.ComponentModel.Win32Exception
                or NotSupportedException)
        {
        }
    }

    private static void StopProcessesFromInstallRootBestEffort(string installRoot)
    {
        var fullRoot = Path.GetFullPath(installRoot)
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    if (!Path.GetFullPath(path).StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                        continue;
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(10000);
                }
                catch (Exception ex) when (
                    ex is InvalidOperationException
                        or System.ComponentModel.Win32Exception
                        or NotSupportedException)
                {
                }
            }
        }
    }

    private sealed record SelectorUiEvidence(
        string DisplayText,
        bool GameSelectorEnabled,
        bool SettingsButtonEnabled);
    private sealed record DownloadedRelease(UpdateManifest Manifest, string ArchivePath);
    private sealed record ReleaseAsset(string Name, string ApiUrl, long Size, string? Digest);
    private sealed record ConfirmedTransaction(
        string RequestPath,
        UpdateApplyRequest Request,
        UpdateJournal Journal,
        UpdateStartupHealth Health);
}
