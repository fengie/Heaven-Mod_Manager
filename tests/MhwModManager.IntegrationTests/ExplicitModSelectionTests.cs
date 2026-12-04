using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class ExplicitModSelectionTests
{
    private static readonly string[] FixtureIds = ["one", "two", "three"];

    public static bool IsExplicitApplyMeasurementEnabled =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MANAGER_735_PROBE_OUTPUT"));

    [Fact(Skip = "Set MANAGER_735_PROBE_OUTPUT to a new file to capture disposable apply timings",
        SkipUnless = nameof(IsExplicitApplyMeasurementEnabled))]
    public Task MeasureDisposableExplicitApply() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var output = Environment.GetEnvironmentVariable("MANAGER_735_PROBE_OUTPUT")
                ?? throw new InvalidOperationException("The disposable measurement destination is required.");
            using var vm = new MainWindowViewModel(services) { ConfirmBeforeApply = false };
            vm.BackgroundMetadataRefreshEnabled = false;
            var fixtureFiles = new Dictionary<string, string>(PathRules.Comparer);
            var samples = new List<object>();
            try
            {
                for (var i = 1; i <= 8; i++)
                {
                    var id = $"fixture-{i:D2}";
                    var directory = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, id));
                    await File.WriteAllTextAsync(Path.Combine(directory.FullName, id + ".bin"), id, ct);
                    var mod = new ModDescriptor(id, id, id, directory.FullName, false, i);
                    await services.Database.UpsertModAsync(mod, ct);
                    var file = Assert.Single(await services.Scanner.CaptureAsync(mod, ct));
                    fixtureFiles.Add(id, services.Executor.Destination(file.Path));
                    vm.Mods.Add(new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => { }));
                }

                for (var round = 0; round <= 6; round++)
                {
                    int[] sizes = round % 2 == 0 ? [2, 8] : [8, 2];
                    foreach (var size in sizes)
                    {
                        var selected = fixtureFiles.Keys.Order(StringComparer.Ordinal).Take(size).ToHashSet(PathRules.Comparer);
                        await MeasureAsync(enable: true);
                        await MeasureAsync(enable: false);

                        async Task MeasureAsync(bool enable)
                        {
                            foreach (var row in vm.Mods)
                                row.BulkSelected = selected.Contains(Assert.Single(row.Members).Id);
                            Assert.Equal(size, vm.BulkSelectedCount);
                            var stageStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                            var stage = enable ? vm.EnableSelectedCommand : vm.DisableSelectedCommand;
                            await stage.ExecuteAsync(null);
                            var stageMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(stageStarted).TotalMilliseconds;
                            Assert.Equal(size, vm.StagedCount);
                            Assert.All(fixtureFiles, file => Assert.Equal(!enable && selected.Contains(file.Key), File.Exists(file.Value)));

                            var applyStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                            await vm.ApplyCommand.ExecuteAsync(null);
                            var applyMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(applyStarted).TotalMilliseconds;
                            Assert.False(vm.HasPendingDeployment);
                            Assert.Equal(0, vm.StagedCount);
                            var enabled = (await services.Database.GetModsAsync(ct)).Where(x => x.Enabled)
                                .Select(x => x.Id).ToHashSet(PathRules.Comparer);
                            Assert.True(enable ? enabled.SetEquals(selected) : enabled.Count == 0);
                            foreach (var (id, path) in fixtureFiles)
                            {
                                if (enabled.Contains(id))
                                    Assert.Equal(id, await File.ReadAllTextAsync(path, ct));
                                else
                                    Assert.False(File.Exists(path));
                            }
                            samples.Add(new { round, size, enable, stageMilliseconds, applyMilliseconds });
                        }
                    }
                }
                Assert.Equal(28, samples.Count);
                await using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
                await System.Text.Json.JsonSerializer.SerializeAsync(stream, samples, cancellationToken: ct);
            }
            finally { await vm.StopPageReadsAsync(); }
        });

    [Fact]
    public Task MarkingAndBulkStagingNeverDeployUntilApply() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services) { ConfirmBeforeApply = false };
            vm.BackgroundMetadataRefreshEnabled = false;
            try
            {
                var files = new Dictionary<string, string>(PathRules.Comparer);
                foreach (var id in FixtureIds)
                {
                    var root = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, id));
                    await File.WriteAllTextAsync(Path.Combine(root.FullName, id + ".bin"), id, ct);
                    var mod = new ModDescriptor(id, id, id, root.FullName, false, 1);
                    await services.Database.UpsertModAsync(mod, ct);
                    var file = Assert.Single(await services.Scanner.CaptureAsync(mod, ct));
                    files.Add(id, services.Executor.Destination(file.Path));
                    vm.Mods.Add(new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => { }));
                }

                var selected = vm.Mods.Where(row => row.Id != vm.Mods[2].Id).ToArray();
                foreach (var row in selected) row.BulkSelected = true;
                Assert.Equal(2, vm.BulkSelectedCount);
                Assert.All(vm.Mods, row => Assert.False(row.AppliedEnabled));
                Assert.Equal(0, vm.StagedCount);
                Assert.All(files.Values, file => Assert.False(File.Exists(file)));
                Assert.All(await services.Database.GetModsAsync(ct), mod => Assert.False(mod.Enabled));

                await vm.EnableSelectedCommand.ExecuteAsync(null);
                Assert.Equal(2, vm.StagedCount);
                Assert.True(vm.HasPendingDeployment);
                Assert.All(selected, row => Assert.Equal("Pending enable", row.PendingStateLabel));
                Assert.All(files.Values, file => Assert.False(File.Exists(file)));
                Assert.All(await services.Database.GetModsAsync(ct), mod => Assert.False(mod.Enabled));
                await vm.ApplyCommand.ExecuteAsync(null);
                Assert.Equal(2, (await services.Database.GetModsAsync(ct)).Count(mod => mod.Enabled));
                Assert.Equal("one", await File.ReadAllTextAsync(files["one"], ct));
                Assert.Equal("two", await File.ReadAllTextAsync(files["two"], ct));
                Assert.False(File.Exists(files["three"]));
                Assert.Equal(0, vm.StagedCount);
                Assert.False(vm.HasPendingDeployment);
                Assert.All(vm.Mods, row => Assert.Empty(row.PendingStateLabel));
                vm.ClearBulkSelectionCommand.Execute(null);
                vm.SetModViewCommand.Execute("Disabled");
                Assert.Single(vm.ModsView.Cast<ModRowViewModel>());
                Assert.Equal("three", Assert.Single(vm.ModsView.Cast<ModRowViewModel>()).DisplayName);

                vm.SetModViewCommand.Execute("Enabled");
                vm.SelectAllVisibleCommand.Execute(null);
                await vm.DisableSelectedCommand.ExecuteAsync(null);
                Assert.Equal(2, vm.StagedCount);
                Assert.True(vm.HasPendingDeployment);
                Assert.True(File.Exists(files["one"]));
                Assert.True(File.Exists(files["two"]));
                Assert.Equal(2, (await services.Database.GetModsAsync(ct)).Count(mod => mod.Enabled));
                await vm.ApplyCommand.ExecuteAsync(null);
                Assert.False(vm.HasPendingDeployment);
                Assert.All(vm.Mods, row => Assert.Empty(row.PendingStateLabel));
                Assert.All(files.Values, file => Assert.False(File.Exists(file)));
                Assert.All(await services.Database.GetModsAsync(ct), mod => Assert.False(mod.Enabled));
                vm.SetModViewCommand.Execute("Disabled");
                Assert.Equal(3, vm.ModsView.Cast<ModRowViewModel>().Count());
                vm.ClearBulkSelectionCommand.Execute(null);
                await vm.AutoPopulateCommand.ExecuteAsync(null);
                Assert.True(vm.HasStagedChanges, vm.StatusText);
                Assert.All(vm.Mods, row => Assert.False(row.AppliedEnabled));
                Assert.All(await services.Database.GetModsAsync(ct), mod => Assert.False(mod.Enabled));
                Assert.All(files.Values, file => Assert.False(File.Exists(file)));
            }
            finally
            {
                await vm.StopPageReadsAsync();
                Assert.False(vm.PageReadsInProgress);
            }
        });

    [Fact]
    public Task CommittedApplySettlesPendingEvenWhenPostCommitRevalidationFails() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services) { ConfirmBeforeApply = false };
            vm.BackgroundMetadataRefreshEnabled = false;
            try
            {
                var root = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "settle"));
                await File.WriteAllTextAsync(Path.Combine(root.FullName, "settle.bin"), "committed bytes", ct);
                var mod = new ModDescriptor("settle", "settle", "Settle", root.FullName, false, 1);
                await services.Database.UpsertModAsync(mod, ct);
                var file = Assert.Single(await services.Scanner.CaptureAsync(mod, ct));
                var destination = services.Executor.Destination(file.Path);
                var row = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => { });
                vm.Mods.Add(row);
                row.StagedEnabled = true;
                await using (var connection = await services.Database.OpenAsync(ct))
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = """
                        CREATE TRIGGER fixture_fail_post_commit_revalidation
                        BEFORE INSERT ON mod_revalidation
                        WHEN NEW.mod_id = 'settle' AND NEW.required = 0
                        BEGIN SELECT RAISE(ABORT, 'fixture refresh failure'); END;
                        """;
                    await command.ExecuteNonQueryAsync(ct);
                }

                await vm.ApplyCommand.ExecuteAsync(null);
                Assert.True(Assert.Single(await services.Database.GetModsAsync(ct)).Enabled);
                Assert.Equal("committed bytes", await File.ReadAllTextAsync(destination, ct));
                Assert.True(row.AppliedEnabled);
                Assert.False(row.HasStagedChanges);
                Assert.Empty(row.PendingStateLabel);
                Assert.Equal(0, vm.StagedCount);
                Assert.False(vm.HasPendingDeployment);
                Assert.Contains("Applied", vm.StatusText);
                Assert.Contains("refresh", vm.StatusText, StringComparison.OrdinalIgnoreCase);
            }
            finally { await vm.StopPageReadsAsync(); }
        });

    [Fact]
    public Task FailedApplyKeepsTheUncommittedChoicePending() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services) { ConfirmBeforeApply = false };
            vm.BackgroundMetadataRefreshEnabled = false;
            try
            {
                var empty = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "empty"));
                var mod = new ModDescriptor("empty", "empty", "Empty", empty.FullName, false, 1);
                await services.Database.UpsertModAsync(mod, ct);
                var row = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => { });
                vm.Mods.Add(row);
                row.StagedEnabled = true;

                await vm.ApplyCommand.ExecuteAsync(null);
                Assert.False(Assert.Single(await services.Database.GetModsAsync(ct)).Enabled);
                Assert.False(row.AppliedEnabled);
                Assert.Equal("Pending enable", row.PendingStateLabel);
                Assert.Equal(1, vm.StagedCount);
                Assert.True(vm.HasPendingDeployment);
                Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);
                Assert.Contains("empty source folder", vm.StatusText, StringComparison.OrdinalIgnoreCase);
            }
            finally { await vm.StopPageReadsAsync(); }
        });

    [Fact]
    public Task ApplyMissingNativeLoaderReportsWhyAndCommitsOnRetry() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services) { ConfirmBeforeApply = false };
            vm.BackgroundMetadataRefreshEnabled = false;
            try
            {
                var root = Path.Combine(services.Paths.ToolRoot, "plugin");
                var plugins = Directory.CreateDirectory(Path.Combine(root, "nativePC", "plugins"));
                var payload = "disposable plugin bytes";
                await File.WriteAllTextAsync(Path.Combine(plugins.FullName, "Fixture.dll"), payload, ct);
                var mod = new ModDescriptor("plugin", "Plugin", "Fixture Plugin", root, false, 1);
                await services.Database.UpsertModAsync(mod, ct);
                var file = Assert.Single(await services.Scanner.CaptureAsync(mod, ct));
                var destination = services.Executor.Destination(file.Path);
                var row = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => { });
                vm.Mods.Add(row);
                row.StagedEnabled = true;

                var catalogStatusUpdates = 0;
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(vm.StatusText) &&
                        (vm.StatusText.Contains("Stracker/native plugin loader", StringComparison.Ordinal) ||
                         vm.StatusText.Contains("Committed 1 pending package", StringComparison.Ordinal)))
                    {
                        catalogStatusUpdates++;
                        vm.StatusText = "Catalog metadata refreshed.";
                    }
                };

                await vm.ApplyCommand.ExecuteAsync(null);

                Assert.Equal(1, catalogStatusUpdates);
                Assert.Contains("blocked", vm.ApplyFeedback, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Fixture Plugin", vm.ApplyFeedback);
                Assert.Contains("Stracker/native plugin loader", vm.ApplyFeedback);
                Assert.DoesNotContain("finished in", vm.FooterText);
                Assert.Equal(1, vm.StagedCount);
                var pendingRow = Assert.Single(vm.Mods);
                Assert.Equal("Pending enable", pendingRow.PendingStateLabel);
                Assert.False(pendingRow.AppliedEnabled);
                Assert.False(File.Exists(destination));
                Assert.False(Assert.Single(await services.Database.GetModsAsync(ct)).Enabled);
                Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);
                Assert.DoesNotContain(await services.PresentationReads.GetRecentActivityAsync(ct: ct),
                    entry => entry.State == "Committed");

                // This fixture exercises loader presence validation only. It never starts a game.
                await File.WriteAllTextAsync(Path.Combine(services.Paths.GameRoot, "dinput8.dll"), "fixture proxy", ct);
                await File.WriteAllTextAsync(Path.Combine(services.Paths.GameRoot, "loader.dll"), "fixture loader", ct);

                await vm.ApplyCommand.ExecuteAsync(null);

                Assert.Equal(2, catalogStatusUpdates);
                Assert.Equal(0, vm.StagedCount);
                Assert.True(Assert.Single(await services.Database.GetModsAsync(ct)).Enabled);
                Assert.True(Assert.Single(vm.Mods).AppliedEnabled);
                Assert.Equal(payload, await File.ReadAllTextAsync(destination, ct));
                Assert.Single(await services.PresentationReads.GetRecentActivityAsync(ct: ct),
                    entry => entry.State == "Committed");
                Assert.Contains("Applied", vm.ApplyFeedback);
                Assert.DoesNotContain("blocked", vm.ApplyFeedback, StringComparison.OrdinalIgnoreCase);
            }
            finally { await vm.StopPageReadsAsync(); }
        }, GameProfile.MonsterHunterWorld("fixture"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ApplyUsesBootstrapAlongsideNativePcForStagedStrackerAndDependentPlugin(bool explicitGameRoot) =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services)
                { ConfirmBeforeApply = false, BackgroundMetadataRefreshEnabled = false };
            try
            {
                var loader = new ModDescriptor("stracker", "Stracker", "Stracker fixture",
                    Path.Combine(services.Paths.ModsRoot, "stracker"), false, 1);
                var dependent = new ModDescriptor("skip", "Skip", "Skip fixture",
                    Path.Combine(services.Paths.ModsRoot, "skip"), false, 2);
                var bootstrapDirectory = explicitGameRoot ? @"GameRoot\" : "";
                var payloads = new[]
                {
                    (loader, bootstrapDirectory + "dinput8.dll", @"root\dinput8.dll", "proxy fixture"),
                    (loader, bootstrapDirectory + "loader.dll", @"root\loader.dll", "loader fixture"),
                    (loader, bootstrapDirectory + "loader-config.json", @"root\loader-config.json", "{}"),
                    (loader, @"nativePC\plugins\QuestLoader.dll", @"nativePC\plugins\QuestLoader.dll", "quest fixture"),
                    (dependent, @"nativePC\plugins\Skip.dll", @"nativePC\plugins\Skip.dll", "dependent fixture")
                };
                foreach (var (mod, source, _, content) in payloads)
                {
                    var path = Path.Combine(mod.SourcePath, source);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await File.WriteAllTextAsync(path, content, ct);
                    if (explicitGameRoot && source.StartsWith(bootstrapDirectory, StringComparison.Ordinal))
                        await File.WriteAllTextAsync(Path.Combine(mod.SourcePath, Path.GetFileName(source)), content, ct);
                }
                await File.WriteAllTextAsync(Path.Combine(loader.SourcePath, "unrelated.dll"), "unrelated fixture", ct);
                foreach (var mod in new[] { loader, dependent })
                {
                    await services.Database.UpsertModAsync(mod, ct);
                    vm.Mods.Add(new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => { })
                        { StagedEnabled = true });
                }

                await vm.ApplyCommand.ExecuteAsync(null);

                Assert.All(vm.Mods, row => Assert.True(row.AppliedEnabled, vm.ApplyFeedback));
                Assert.DoesNotContain(vm.Mods, row => row.HasStagedChanges);
                Assert.All(await services.Database.GetModsAsync(ct), mod => Assert.True(mod.Enabled));
                var manifest = (await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest;
                Assert.Equal(payloads.Select(file => file.Item3).Order(PathRules.Comparer),
                    manifest.Keys.Order(PathRules.Comparer));
                foreach (var (mod, source, logicalPath, content) in payloads)
                {
                    Assert.Equal(content, await File.ReadAllTextAsync(services.Executor.Destination(logicalPath), ct));
                    Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(mod.SourcePath, source), ct));
                }
                Assert.Equal(explicitGameRoot, Directory.Exists(Path.Combine(loader.SourcePath, "GameRoot")));
                Assert.False(File.Exists(Path.Combine(services.Paths.GameRoot, "unrelated.dll")));
                Assert.False(File.Exists(services.Executor.Destination(@"nativePC\dinput8.dll")));
                Assert.Single(await services.PresentationReads.GetRecentActivityAsync(ct: ct),
                    entry => entry.State == "Committed");
            }
            finally { await vm.StopPageReadsAsync(); }
        }, GameProfile.MonsterHunterWorld("fixture"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ExplicitApplyReportsAdmissionRefusalAndCanRetry(bool handoffArmed) =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services) { ConfirmBeforeApply = false };
            vm.BackgroundMetadataRefreshEnabled = false;
            var gate = Assert.IsType<MhwModManager.Updater.UpdateHandoffGate>(
                typeof(MainWindowViewModel).GetField("programUpdateHandoffGate",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(vm));
            try
            {
                var source = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "apply refusal fixture"));
                var payload = Path.Combine(source.FullName, "pending.bin");
                await File.WriteAllTextAsync(payload, "pending bytes", ct);
                var mod = new ModDescriptor("apply-refusal", "ApplyRefusal", "Apply refusal", source.FullName, false, 1);
                await services.Database.UpsertModAsync(mod, ct);
                var file = Assert.Single(await services.Scanner.CaptureAsync(mod, ct));
                var destination = services.Executor.Destination(file.Path);
                var row = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => { });
                vm.Mods.Add(row);
                row.StagedEnabled = true;
                Assert.True(vm.HasPendingDeployment);
                if (handoffArmed)
                    Assert.True(gate.TryArmHandoff());
                else
                    vm.BusyVisibility = System.Windows.Visibility.Visible;

                try
                {
                    await vm.ApplyCommand.ExecuteAsync(null);
                    Assert.Contains("Apply blocked", vm.StatusText, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("Apply blocked", vm.ApplyFeedback, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("retry", vm.ApplyFeedback, StringComparison.OrdinalIgnoreCase);
                    Assert.True(vm.HasPendingDeployment);
                    Assert.True(row.HasStagedChanges);
                    Assert.False(Assert.Single(await services.Database.GetModsAsync(ct)).Enabled);
                    Assert.False(File.Exists(destination));
                }
                finally
                {
                    if (handoffArmed)
                        gate.DisarmHandoff();
                    else
                        vm.BusyVisibility = System.Windows.Visibility.Collapsed;
                }

                await vm.ApplyCommand.ExecuteAsync(null);
                Assert.False(vm.HasPendingDeployment, vm.ApplyFeedback);
                Assert.False(row.HasStagedChanges);
                Assert.True(Assert.Single(await services.Database.GetModsAsync(ct)).Enabled);
                Assert.Equal("pending bytes", await File.ReadAllTextAsync(destination, ct));
                Assert.Equal("pending bytes", await File.ReadAllTextAsync(payload, ct));
                Assert.Contains("Committed 1 pending package", vm.ApplyFeedback, StringComparison.OrdinalIgnoreCase);
            }
            finally { await vm.StopPageReadsAsync(); }
        }, GameProfile.Generic("apply-admission-fixture", "Apply admission fixture",
            Path.GetTempPath(), $"ManagerApplyAdmission-{Guid.NewGuid():N}.exe", "Mods"));

    [Fact]
    public void BulkMarkDoesNotChangeFamilyComponentsOrActivation()
    {
        var baseMod = new ModDescriptor("base", "Base", "Base", "base", false, 1,
            FamilyId: "manual:fixture", FamilyRole: "Main");
        var child = new ModDescriptor("child", "Child", "Child", "child", false, 2,
            FamilyId: "manual:fixture", FamilyRole: "Optional");
        var row = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([baseMod, child])), () => { });
        row.BulkSelected = true;
        Assert.False(row.AppliedEnabled);
        Assert.False(row.HasStagedChanges);
        Assert.All(row.ExpandStage(), entry => Assert.False(entry.Value.enabled));
        row.BulkSelected = false;
        Assert.False(row.HasStagedChanges);
    }
}
