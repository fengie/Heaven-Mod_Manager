using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using MhwModManager.App.ViewModels;
using MhwModManager.Automation;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

[CollectionDefinition(LaunchProbeEnvironment.Name, DisableParallelization = true)]
public sealed class LaunchProbeEnvironment
{
    public const string Name = "Launch probe environment";
}

[Collection(LaunchProbeEnvironment.Name)]
public sealed class LaunchRecordingFailureTests
{
    private enum RecordingFault { None, History, Recovery, CanceledStartup }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HistoryWriteFailurePreservesObservedProcessAndRecoveryEvidence(bool exitsDuringStartup) =>
        VerifyLaunchRecordingAsync(exitsDuringStartup, RecordingFault.History);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task RecoveryWriteFailurePreservesCommittedSuccessfulLaunch(bool failRecovery) =>
        VerifyLaunchRecordingAsync(exitsDuringStartup: false, failRecovery ? RecordingFault.Recovery : RecordingFault.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CancellationBeforeStartupObservationPreservesPriorRecordingEvidence(bool throughUi) =>
        VerifyLaunchRecordingAsync(exitsDuringStartup: false, RecordingFault.CanceledStartup, throughUi);

    [Fact]
    public async Task ProbeCleanupWaitsForTheExecutableToBecomeDeletable()
    {
        var directory = Directory.CreateTempSubdirectory("manager-launch-cleanup-");
        var path = Path.Combine(directory.FullName, "probe.exe");
        var ct = TestContext.Current.CancellationToken;
        try
        {
            Task cleanup;
            using (var handle = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                cleanup = DeleteExitedProbeAsync(path);
                Assert.False(cleanup.IsCompleted);
            }
            await cleanup.WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.False(File.Exists(path));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task IsolatedWpfCleanupWaitsForAnOwnedExecutableHandle()
    {
        var root = Directory.CreateTempSubdirectory(IsolatedWpfSession.ScratchPrefix);
        var executable = Path.Combine(root.FullName, "disposable-probe.exe");
        try
        {
            Task cleanup;
            using (File.Open(executable, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                cleanup = IsolatedWpfSession.DeleteOwnedRootAsync(root);
                Assert.False(cleanup.IsCompleted);
                Assert.True(File.Exists(executable));
            }
            await cleanup;
            Assert.False(Directory.Exists(root.FullName));
        }
        finally
        {
            await IsolatedWpfSession.DeleteOwnedRootAsync(root);
        }
    }

    private static Task VerifyLaunchRecordingAsync(bool exitsDuringStartup, RecordingFault fault, bool throughUi = false) =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var game = services.Paths.Game;
            await CompileGameLaunchProbeAsync(game.ExecutablePath, ct);
            if (fault != RecordingFault.History)
                await services.GameBuild.CheckAsync(ct);

            var modSource = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "source mod"));
            await File.WriteAllTextAsync(Path.Combine(modSource.FullName, "sample.bin"), "disposable mod", ct);
            var mod = new ModDescriptor("recording-test", "Recording test", "Recording test", modSource.FullName, true, 1);
            await services.Database.UpsertModAsync(mod, ct);
            await services.Scanner.CaptureAsync(mod, ct);
            var plan = services.Planner.Build(await services.PlannerSnapshots.LoadAsync(ct));
            Assert.NotEmpty(plan.Changes);
            Assert.True((await services.Executor.ApplyAsync(plan, "Deploy disposable sample", ct: ct)).Success);

            await services.LastGood.RecordAsync("previous snapshot", ct);
            var priorRecovery = await ReadRecoveryBytesAsync();
            await services.Trust.RecordLaunchAsync([mod.Id], success: true, rollback: false, ct: ct);
            const string priorHistoryId = "fixture-observed-before-cancellation";
            if (fault == RecordingFault.CanceledStartup)
            {
                var endedAt = DateTimeOffset.UtcNow;
                var prior = new LaunchObservationRecord(priorHistoryId, endedAt.AddSeconds(-15), endedAt,
                    LaunchMode.Modded, "fixture-prior-build", true, null, true,
                    new Dictionary<string, ModState> { [mod.Id] = new(true, 1) }, "Prior fixture observation");
                await new LaunchObservationRepository(services.Database).PersistAsync(prior);
            }
            var priorTrust = await services.Trust.GetAsync(mod.Id, ct);
            Assert.NotNull(priorTrust);

            if (fault == RecordingFault.History)
                await services.Database.ExecuteAsync(
                    """
                    CREATE TRIGGER fail_launch_history
                    BEFORE INSERT ON launch_history
                    BEGIN
                        SELECT RAISE(ABORT, 'injected launch-history write failure');
                    END;
                    """, ct: ct);
            if (fault == RecordingFault.Recovery)
                await services.Database.ExecuteAsync(
                    """
                    CREATE TRIGGER fail_last_known_good
                    BEFORE UPDATE OF value ON settings
                    WHEN NEW.key = 'automation:last-known-good'
                      AND EXISTS (SELECT 1 FROM launch_history WHERE mode = 'Modded' AND success = 1 AND startup_survived = 1)
                      AND EXISTS (SELECT 1 FROM mod_trust WHERE mod_id = 'recording-test' AND successful_launches = 2)
                    BEGIN
                        SELECT RAISE(ABORT, 'injected last-known-good write failure after history and trust');
                    END;
                    """, ct: ct);

            const string receiptVariable = "MHW_DISPOSABLE_GAME_RECEIPT";
            const string saveVariable = "MOD_MANAGER_SAVE_PATH";
            var receiptPath = Path.Combine(services.Paths.ToolRoot, "launch-receipt.txt");
            var probeDone = receiptPath + ".done";
            var savePath = Path.Combine(services.Paths.ToolRoot, "fixture-save.bin");
            await File.WriteAllTextAsync(savePath, "disposable save", ct);
            var competingSnapshot = Path.Combine(services.Backups.SnapshotRoot,
                "99991231-235959-999-ffffffffffffffffffffffffffffffff");
            var priorReceiptVariable = Environment.GetEnvironmentVariable(receiptVariable);
            var priorSaveVariable = Environment.GetEnvironmentVariable(saveVariable);
            Process? probe = null;
            int? observedProbeExit = null;
            try
            {
                Environment.SetEnvironmentVariable(receiptVariable, receiptPath);
                Environment.SetEnvironmentVariable(saveVariable, savePath);

                if (fault == RecordingFault.CanceledStartup)
                {
                    await VerifyCanceledStartupAsync();
                    return;
                }

                if (fault == RecordingFault.None)
                {
                    var unrelated = await services.Backups.CreateAsync("unrelated fixture backup", ct);
                    Assert.True(unrelated.Success, unrelated.Message);
                    var original = Assert.IsType<string>(unrelated.SnapshotRoot);
                    Assert.Equal(services.Backups.SnapshotRoot, Path.GetDirectoryName(original), ignoreCase: true);
                    Directory.Move(original, competingSnapshot);
                    await services.Database.ExecuteAsync(
                        "UPDATE save_snapshots SET root_path = $new WHERE root_path = $old",
                        new Dictionary<string, object?> { ["$new"] = competingSnapshot, ["$old"] = original }, ct);
                }

                // The same probe exits cleanly as soon as it sees this marker.
                if (exitsDuringStartup)
                    await File.WriteAllTextAsync(probeDone, string.Empty, ct);
                var startupWindow = exitsDuringStartup ? TimeSpan.FromSeconds(15) : TimeSpan.FromSeconds(2);
                var result = await services.Automation.LaunchAndObserveAsync(LaunchMode.Modded, startupWindow, ct);

                Assert.True(File.Exists(receiptPath), result.Message);
                var receipt = await File.ReadAllLinesAsync(receiptPath, ct);
                Assert.Equal(3, receipt.Length);
                Assert.Equal(game.ExecutablePath, receipt[0], ignoreCase: true);
                Assert.Equal(game.GameRoot, receipt[1], ignoreCase: true);
                if (exitsDuringStartup)
                {
                    observedProbeExit = result.ExitCode;
                }
                else
                {
                    probe = Process.GetProcessById(int.Parse(receipt[2], CultureInfo.InvariantCulture));
                    Assert.False(probe.HasExited);
                }

                Assert.True(result.Started, result.Message);
                Assert.Equal(!exitsDuringStartup, result.StartupSurvived);
                Assert.Equal(exitsDuringStartup ? 0 : (int?)null, result.ExitCode);
                Assert.Contains(exitsDuringStartup ? "exited during startup" : "survived the startup observation window",
                    result.Message, StringComparison.Ordinal);
                var recoveryBytes = await ReadRecoveryBytesAsync();
                await using var connection = await services.Database.OpenAsync(ct);
                await using var command = connection.CreateCommand();
                if (fault == RecordingFault.History)
                {
                    Assert.Contains("Launch history could not be saved", result.Message, StringComparison.Ordinal);
                    command.CommandText = "SELECT COUNT(*) FROM launch_history";
                    Assert.Equal(0L, (long)(await command.ExecuteScalarAsync(ct))!);
                    Assert.Equal(priorTrust, await services.Trust.GetAsync(mod.Id, ct));
                    Assert.Equal(priorRecovery, recoveryBytes);
                }
                else
                {
                    const string followUp = "Launch history was saved, but recovery or diagnostic recording did not complete.";
                    if (fault == RecordingFault.Recovery)
                        Assert.Contains(followUp, result.Message, StringComparison.Ordinal);
                    else
                        Assert.DoesNotContain(followUp, result.Message, StringComparison.Ordinal);
                    Assert.DoesNotContain("Launch history could not be saved", result.Message, StringComparison.Ordinal);

                    var build = await services.Database.GetGameBuildFingerprintAsync(ct);
                    Assert.NotNull(build);
                    var probeHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(game.ExecutablePath, ct)));
                    Assert.Equal(probeHash, build.Sha256, ignoreCase: true);
                    command.CommandText = """
                        SELECT id, ended_at, mode, game_build_sha256, success, exit_code, startup_survived, state_json
                        FROM launch_history
                        """;
                    await using var history = await command.ExecuteReaderAsync(ct);
                    Assert.True(await history.ReadAsync(ct));
                    Assert.True(Guid.TryParseExact(history.GetString(0), "N", out _));
                    var endedAt = DateTimeOffset.Parse(history.GetString(1), CultureInfo.InvariantCulture);
                    Assert.Equal("Modded", history.GetString(2));
                    Assert.Equal(build.Sha256, history.GetString(3));
                    Assert.True(history.GetBoolean(4));
                    Assert.True(history.IsDBNull(5));
                    Assert.True(history.GetBoolean(6));
                    using var state = JsonDocument.Parse(history.GetString(7));
                    var enabledMod = Assert.Single(state.RootElement.EnumerateObject());
                    Assert.Equal(mod.Id, enabledMod.Name);
                    Assert.True(enabledMod.Value.GetProperty("enabled").GetBoolean());
                    Assert.Equal(1, enabledMod.Value.GetProperty("priority").GetInt32());
                    Assert.False(await history.ReadAsync(ct));
                    Assert.Equal(priorTrust with { SuccessfulLaunches = 2, LastSuccess = endedAt },
                        await services.Trust.GetAsync(mod.Id, ct));

                    if (fault == RecordingFault.Recovery)
                        Assert.Equal(priorRecovery, recoveryBytes);
                    else
                    {
                        Assert.False(priorRecovery.SequenceEqual(recoveryBytes));
                        var recovery = Assert.IsType<LastKnownGoodState>(await services.LastGood.LoadAsync(ct));
                        Assert.Equal(endedAt, recovery.RecordedAt);
                        Assert.Equal(build.Sha256, recovery.GameBuildSha256);
                        Assert.Equal(new ModState(true, 1), Assert.Single(recovery.Mods).Value);
                        using var snapshotQuery = connection.CreateCommand();
                        snapshotQuery.CommandText = "SELECT root_path FROM save_snapshots WHERE reason = 'pre-launch' AND success = 1";
                        await using var snapshots = await snapshotQuery.ExecuteReaderAsync(ct);
                        Assert.True(await snapshots.ReadAsync(ct));
                        var attemptSnapshot = snapshots.GetString(0);
                        Assert.False(await snapshots.ReadAsync(ct));
                        // The old directory-order shortcut would choose this unrelated directory.
                        Assert.True(Directory.Exists(competingSnapshot));
                        Assert.True(StringComparer.OrdinalIgnoreCase.Compare(competingSnapshot, attemptSnapshot) > 0);
                        Assert.Equal(attemptSnapshot, recovery.SnapshotRoot, ignoreCase: true);
                        Assert.Equal("disposable save", await File.ReadAllTextAsync(
                            Path.Combine(attemptSnapshot, "save", Path.GetFileName(savePath)), ct));
                    }
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(receiptVariable, priorReceiptVariable);
                Environment.SetEnvironmentVariable(saveVariable, priorSaveVariable);
                await File.WriteAllTextAsync(probeDone, string.Empty, CancellationToken.None);
                using (probe)
                {
                    if (probe is not null)
                    {
                        await probe.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                        observedProbeExit = probe.ExitCode;
                        if (fault == RecordingFault.CanceledStartup)
                            Assert.Equal(0, observedProbeExit);
                    }
                }
                await DeleteExitedProbeAsync(game.ExecutablePath);
            }
            Assert.Equal(0, observedProbeExit);

            async Task VerifyCanceledStartupAsync()
            {
                using var observing = CancellationTokenSource.CreateLinkedTokenSource(ct);
                using var vm = throughUi ? new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled = false } : null;
                var startupWindow = throughUi ? TimeSpan.FromSeconds(15) : TimeSpan.FromMinutes(1);
                var elapsed = Stopwatch.StartNew();
                var observation = vm is null
                    ? services.Automation.LaunchAndObserveAsync(LaunchMode.Modded, startupWindow, observing.Token)
                    : vm.LaunchModdedCommand.ExecuteAsync(null);
                try
                {
                    // The probe remains running until the fixture signals its own exit.
                    var receipt = await WaitForLaunchReceiptAsync(receiptPath, ct);
                    Assert.Equal(game.ExecutablePath, receipt[0], ignoreCase: true);
                    Assert.Equal(game.GameRoot, receipt[1], ignoreCase: true);
                    probe = Process.GetProcessById(int.Parse(receipt[2], CultureInfo.InvariantCulture));
                    Assert.False(probe.HasExited);
                    Assert.Equal(game.ExecutablePath, probe.MainModule?.FileName, ignoreCase: true);
                    Assert.True(elapsed.Elapsed < startupWindow);
                    Assert.False(observation.IsCompleted);

                    if (vm is null)
                    {
                        observing.Cancel();
                        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => observation);
                    }
                    else
                    {
                        vm.CancelBusyCommand.Execute(null);
                        await observation;
                        Assert.Contains("Check whether the game is running", vm.LaunchFeedback, StringComparison.Ordinal);
                        Assert.Empty(vm.FooterText);
                    }
                    Assert.False(probe.HasExited);

                    await using var connection = await services.Database.OpenAsync(ct);
                    using var command = connection.CreateCommand();
                    command.CommandText = "SELECT id, success, startup_survived FROM launch_history";
                    await using var history = await command.ExecuteReaderAsync(ct);
                    Assert.True(await history.ReadAsync(ct));
                    Assert.Equal(priorHistoryId, history.GetString(0));
                    Assert.True(history.GetBoolean(1));
                    Assert.True(history.GetBoolean(2));
                    Assert.False(await history.ReadAsync(ct));
                    Assert.Equal(priorTrust, await services.Trust.GetAsync(mod.Id, ct));
                    Assert.Equal(priorRecovery, await ReadRecoveryBytesAsync());
                }
                finally
                {
                    observing.Cancel();
                    vm?.CancelBusyCommand.Execute(null);
                    try { await observation; }
                    catch (OperationCanceledException) when (observing.IsCancellationRequested) { }
                    if (vm is not null) await vm.StopPageReadsAsync();
                }
            }

            async Task<byte[]> ReadRecoveryBytesAsync()
            {
                await using var connection = await services.Database.OpenAsync(ct);
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT CAST(value AS BLOB) FROM settings WHERE key = 'automation:last-known-good'";
                return Assert.IsType<byte[]>(await command.ExecuteScalarAsync(ct));
            }
        });

    private static async Task DeleteExitedProbeAsync(string path)
    {
        // Windows can retain an executable lock briefly after the observed process exits.
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) &&
                                       elapsed.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), CancellationToken.None);
            }
        }
    }

    private static async Task<string[]> WaitForLaunchReceiptAsync(string path, CancellationToken ct)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(20))
        {
            try
            {
                var text = await File.ReadAllTextAsync(path, ct);
                var lines = text.Split(Environment.NewLine);
                if (lines.Length == 4 && lines[3].Length == 0) return lines[..3];
            }
            catch (IOException) { }
            await Task.Delay(TimeSpan.FromMilliseconds(50), ct);
        }
        throw new TimeoutException("The disposable launch probe produced no complete process receipt.");
    }

    private static async Task CompileGameLaunchProbeAsync(string destination, CancellationToken ct)
    {
        var fixture = Path.Combine("tests", "fixtures", "packaged-ui", "GameLaunchProbe.cs");
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(repository.FullName, fixture)))
            repository = repository.Parent ?? throw new FileNotFoundException("Disposable game launch probe source was not found.", fixture);

        var compiler = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe");
        var start = new ProcessStartInfo(compiler)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("/nologo");
        start.ArgumentList.Add("/target:winexe");
        start.ArgumentList.Add("/out:" + destination);
        start.ArgumentList.Add(Path.Combine(repository.FullName, fixture));

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the game probe compiler.");
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var errors = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        Assert.True(process.ExitCode == 0, (await output) + (await errors));
    }
}
