using System.Diagnostics;
using System.Globalization;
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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HistoryWriteFailurePreservesObservedProcessAndRecoveryEvidence(bool exitsDuringStartup) =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var game = services.Paths.Game;
            await CompileGameLaunchProbeAsync(game.ExecutablePath, ct);

            var modSource = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "source mod"));
            await File.WriteAllTextAsync(Path.Combine(modSource.FullName, "sample.bin"), "disposable mod", ct);
            var mod = new ModDescriptor("recording-test", "Recording test", "Recording test", modSource.FullName, true, 1);
            await services.Database.UpsertModAsync(mod, ct);
            await services.Scanner.CaptureAsync(mod, ct);
            var plan = services.Planner.Build(await services.PlannerSnapshots.LoadAsync(ct));
            Assert.NotEmpty(plan.Changes);
            Assert.True((await services.Executor.ApplyAsync(plan, "Deploy disposable sample", ct: ct)).Success);

            const string recoveryKey = "automation:last-known-good";
            await services.LastGood.RecordAsync("previous snapshot", ct);
            var priorRecovery = await services.Database.GetSettingAsync(recoveryKey, ct);
            Assert.NotNull(priorRecovery);
            await services.Trust.RecordLaunchAsync([mod.Id], success: true, rollback: false, ct: ct);
            var priorTrust = await services.Trust.GetAsync(mod.Id, ct);
            Assert.NotNull(priorTrust);

            await services.Database.ExecuteAsync(
                """
                CREATE TRIGGER fail_launch_history
                BEFORE INSERT ON launch_history
                BEGIN
                    SELECT RAISE(ABORT, 'injected launch-history write failure');
                END;
                """,
                ct: ct);

            const string receiptVariable = "MHW_DISPOSABLE_GAME_RECEIPT";
            const string saveVariable = "MOD_MANAGER_SAVE_PATH";
            var receiptPath = Path.Combine(services.Paths.ToolRoot, "launch-receipt.txt");
            var probeDone = receiptPath + ".done";
            var savePath = Path.Combine(services.Paths.ToolRoot, "fixture-save.bin");
            await File.WriteAllTextAsync(savePath, "disposable save", ct);
            var priorReceiptVariable = Environment.GetEnvironmentVariable(receiptVariable);
            var priorSaveVariable = Environment.GetEnvironmentVariable(saveVariable);
            Process? probe = null;
            int? observedProbeExit = null;
            try
            {
                Environment.SetEnvironmentVariable(receiptVariable, receiptPath);
                Environment.SetEnvironmentVariable(saveVariable, savePath);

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
                Assert.Contains("Launch history could not be saved", result.Message, StringComparison.Ordinal);

                await using var connection = await services.Database.OpenAsync(ct);
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM launch_history";
                Assert.Equal(0L, (long)(await command.ExecuteScalarAsync(ct))!);
                Assert.Equal(priorTrust, await services.Trust.GetAsync(mod.Id, ct));
                Assert.Equal(priorRecovery, await services.Database.GetSettingAsync(recoveryKey, ct));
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
                    }
                }
            }
            Assert.Equal(0, observedProbeExit);
        });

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
