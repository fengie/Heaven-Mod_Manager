using MhwModManager.Automation;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class SafeLaunchTests
{
    [Fact]
    public Task ModdedLaunchReportsTheForegroundRefusal() =>
        IsolatedWpfSession.RunAsync(async (services, _) =>
        {
            using var vm = new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled = false };
            vm.BusyVisibility = System.Windows.Visibility.Visible;
            try
            {
                await vm.LaunchModdedCommand.ExecuteAsync(null);

                Assert.Contains("Launch blocked", vm.LaunchFeedback, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("current operation", vm.LaunchFeedback, StringComparison.OrdinalIgnoreCase);
            }
            finally { await vm.StopPageReadsAsync(); }
        });

    [Fact]
    public Task ModdedLaunchReportsTheMissingNativeLoaderWithoutSayingFinished() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled = false };
            try
            {
                var source = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "native package"));
                var plugins = Directory.CreateDirectory(Path.Combine(source.FullName, "nativePC", "plugins"));
                await File.WriteAllTextAsync(Path.Combine(plugins.FullName, "Fixture.dll"), "fixture plugin", ct);
                var mod = new ModDescriptor("native", "Native", "Native fixture", source.FullName, true, 1);
                await services.Database.UpsertModAsync(mod, ct);
                Assert.Single(await services.Scanner.CaptureAsync(mod, ct));
                vm.Mods.Add(new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => { }));
                Assert.False(vm.HasPendingDeployment);
                var metadataUpdated = false;
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(vm.StatusText) &&
                        vm.StatusText.Contains("Stracker/native plugin loader", StringComparison.Ordinal))
                    {
                        metadataUpdated = true;
                        vm.StatusText = "Catalog metadata refreshed.";
                    }
                };

                await vm.LaunchModdedCommand.ExecuteAsync(null);

                Assert.True(metadataUpdated);
                Assert.Contains("Stracker/native plugin loader", vm.LaunchFeedback);
                Assert.DoesNotContain("finished", vm.FooterText, StringComparison.OrdinalIgnoreCase);
            }
            finally { await vm.StopPageReadsAsync(); }
        }, DiscoveredGameProfiles.Load().Single(game => game.IsMonsterHunterWorld));

    [Theory]
    [MemberData(nameof(DiscoveredGameLifecycleTests.ProfileIds), MemberType = typeof(DiscoveredGameLifecycleTests))]
    public Task MissingAndLockedExecutablesLeaveTheAppliedSetupIntact(string id) =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services with { StartupArguments = ["--offline-catalog"] });
            var game = services.Paths.Game;
            var source = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "source package"));
            var payload = Path.Combine(source.FullName, game.AdapterId == "unreal-paks" ? "sample.pak" : "sample.bin");
            await File.WriteAllTextAsync(payload, "mod bytes", ct);
            var mod = new ModDescriptor("sample", "Sample", "Sample", source.FullName, true, 1);
            await services.Database.UpsertModAsync(mod, ct);
            var file = Assert.Single(await services.Scanner.CaptureAsync(mod, ct));
            var live = services.Executor.Destination(file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(live)!);
            // Alternate the two real deployment shapes: a mod-only file and a mod
            // taking over a stock file that safe mode temporarily restores.
            var hasOriginal = game.AdapterId == "unreal-paks";
            if (hasOriginal) await File.WriteAllTextAsync(live, "original game bytes", ct);
            var plan = services.Planner.Build(await services.PlannerSnapshots.LoadAsync(ct));
            Assert.True((await services.Executor.ApplyAsync(plan, "Enable sample", ct: ct)).Success);
            var before = await services.PlannerSnapshots.LoadAsync(ct);
            var stock = Path.Combine(Path.GetDirectoryName(live)!, "untouched.dat");
            await File.WriteAllTextAsync(stock, "stock bytes", ct);
            var waiting = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "unapplied package"));
            var waitingPayload = Path.Combine(waiting.FullName, "unapplied" + Path.GetExtension(payload));
            await File.WriteAllTextAsync(waitingPayload, "unapplied bytes", ct);
            var unapplied = mod with { Id = "unapplied", SourcePath = waiting.FullName };
            await services.Database.UpsertModAsync(unapplied, ct);
            var waitingFile = Assert.Single(await services.Scanner.CaptureAsync(unapplied, ct));
            File.Delete(game.ExecutablePath);

            await vm.LaunchSafeModeCommand.ExecuteAsync(null);
            Assert.True(File.Exists(live), vm.StatusText);
            Assert.Contains("unavailable", vm.StatusText, StringComparison.OrdinalIgnoreCase);

            await File.WriteAllBytesAsync(game.ExecutablePath, new byte[] { 1, 2, 3 }, ct);
            using (var locked = new FileStream(game.ExecutablePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                await vm.LaunchSafeModeCommand.ExecuteAsync(null);

            Assert.Contains("was restored", vm.StatusText, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(live), vm.StatusText);
            Assert.Equal("mod bytes", await File.ReadAllTextAsync(live, ct));
            Assert.Equal("stock bytes", await File.ReadAllTextAsync(stock, ct));
            Assert.Equal("mod bytes", await File.ReadAllTextAsync(payload, ct));
            var after = await services.PlannerSnapshots.LoadAsync(ct);
            Assert.Equal(2, after.Mods.Count);
            Assert.All(after.Mods, m => Assert.True(m.Enabled));
            Assert.Single(after.CurrentManifest);
            Assert.Equal(before.Originals.OrderBy(item => item.Key), after.Originals.OrderBy(item => item.Key));
            Assert.False(File.Exists(services.Executor.Destination(waitingFile.Path)));
            Assert.Equal(waitingFile.Path, Assert.Single(services.Planner.Build(after).Changes).Path);
        }, DiscoveredGameProfiles.Load().Single(game => game.Id == id));

    [Fact]
    public Task MissingModdedExecutableDoesNotStartOrCreateBackup() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            File.Delete(services.Paths.Game.ExecutablePath);
            var root = services.Backups.SnapshotRoot;
            var before = Directory.Exists(root) ? Directory.GetDirectories(root) : [];
            var result = await services.Automation.LaunchAndObserveAsync(
                LaunchMode.Modded, TimeSpan.Zero, ct);
            Assert.False(result.Started);
            Assert.Contains("unavailable", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(before.Order(), (Directory.Exists(root) ? Directory.GetDirectories(root) : []).Order());
        }, DiscoveredGameProfiles.Load().Single(game => game.IsMonsterHunterWorld));

    [Fact]
    public Task ModdedLaunchRejectsUnappliedDeployment() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var source = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "pending package"));
            await File.WriteAllTextAsync(Path.Combine(source.FullName, "sample.bin"), "pending bytes", ct);
            var mod = new ModDescriptor("pending", "Pending", "Pending", source.FullName, true, 1);
            await services.Database.UpsertModAsync(mod, ct);
            var file = Assert.Single(await services.Scanner.CaptureAsync(mod, ct));
            var plan = services.Planner.Build(await services.PlannerSnapshots.LoadAsync(ct));
            Assert.False(plan.IsBlocked);
            Assert.NotEmpty(plan.Changes);
            var result = await services.Automation.LaunchAndObserveAsync(
                LaunchMode.Modded, TimeSpan.Zero, ct);
            Assert.False(result.Started);
            Assert.Contains("not applied", result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(services.Executor.Destination(file.Path)));
        });

    [Fact]
    public Task RefreshClearsTheApplyRequirementWhenGameFilesAlreadyMatch() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled = false };
            try
            {
                var source = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "saved choice"));
                await File.WriteAllTextAsync(Path.Combine(source.FullName, "choice.bin"), "saved bytes", ct);
                var mod = new ModDescriptor("saved-choice", "SavedChoice", "Saved choice", source.FullName, true, 1);
                await services.Database.UpsertModAsync(mod, ct);
                var file = Assert.Single(await services.Scanner.CaptureAsync(mod, ct));
                vm.Mods.Add(new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => { }));

                await vm.RefreshAnalysisNowCommand.ExecuteAsync(null);
                Assert.True(vm.HasPendingDeployment);
                Assert.False(vm.HasStagedChanges);
                await vm.LaunchModdedCommand.ExecuteAsync(null);
                Assert.Contains("apply pending deployment choices", vm.LaunchFeedback);
                Assert.False(File.Exists(services.Executor.Destination(file.Path)));
                var plan = services.Planner.Build(await services.PlannerSnapshots.LoadAsync(ct));
                Assert.Single(plan.Changes);
                var result = await services.Executor.ApplyAsync(plan, "Complete saved deployment", ct: ct);
                Assert.True(result.Success, result.Message);

                await vm.RefreshAnalysisNowCommand.ExecuteAsync(null);
                Assert.False(vm.HasPendingDeployment, vm.PendingActionsHelp);
                Assert.Equal("saved bytes", await File.ReadAllTextAsync(services.Executor.Destination(file.Path), ct));
            }
            finally { await vm.StopPageReadsAsync(); }
        });

    [Fact]
    public Task MissingExecutableReportsActionableLaunchResultOutsideDashboard() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services);
            vm.BackgroundMetadataRefreshEnabled = false;
            try
            {
                vm.SelectedTab = 1;
                File.Delete(services.Paths.Game.ExecutablePath);
                var before = await services.PlannerSnapshots.LoadAsync(ct);
                await vm.LaunchModdedCommand.ExecuteAsync(null);
                Assert.Contains("unavailable", vm.StatusText, StringComparison.OrdinalIgnoreCase);
                Assert.Empty(vm.FooterText);
                Assert.Contains("installation path", vm.LaunchFeedback, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("unavailable", vm.LaunchFeedback, StringComparison.OrdinalIgnoreCase);
                var after = await services.PlannerSnapshots.LoadAsync(ct);
                Assert.Equal(before.CurrentManifest.OrderBy(item => item.Key), after.CurrentManifest.OrderBy(item => item.Key));
            }
            finally { await vm.StopPageReadsAsync(); }
        });

    [Fact]
    public Task LaunchWithStagedChangesReportsTheApplyRequirementAndPreservesFiles() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services);
            vm.BackgroundMetadataRefreshEnabled = false;
            try
            {
                var source = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "staged launch fixture"));
                await File.WriteAllTextAsync(Path.Combine(source.FullName, "pending.bin"), "pending launch bytes", ct);
                var mod = new ModDescriptor("pending-launch", "PendingLaunch", "Pending launch", source.FullName, false, 1);
                await services.Database.UpsertModAsync(mod, ct);
                var file = Assert.Single(await services.Scanner.CaptureAsync(mod, ct));
                var row = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => { });
                vm.Mods.Add(row);
                row.BulkSelected = true;
                await vm.EnableSelectedCommand.ExecuteAsync(null);
                Assert.True(vm.HasPendingDeployment);
                await vm.LaunchModdedCommand.ExecuteAsync(null);
                Assert.Empty(vm.FooterText);
                Assert.Contains("Apply", vm.LaunchFeedback, StringComparison.OrdinalIgnoreCase);
                Assert.True(vm.HasPendingDeployment);
                Assert.False(File.Exists(services.Executor.Destination(file.Path)));
                Assert.False(Assert.Single(await services.Database.GetModsAsync(ct)).Enabled);
            }
            finally { await vm.StopPageReadsAsync(); }
        });

}
