using System.Globalization;
using MhwModManager.App.ViewModels;
using MhwModManager.Automation;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class SharedFileEvidenceTests
{
    private static readonly string[] ProviderNames = ["Evidence A", "Evidence B"];

    [Fact]
    public Task ArchiveNamespaceDoesNotInheritARepresentativePaksConfidence() =>
        IsolatedWpfSession.RunAsync(async (services, _) =>
        {
            using var vm = new MainWindowViewModel(services) { RememberLastTab = false };
            var names = Enumerable.Range(1, 19).Select(i => $"Provider {i}").ToArray();
            var paths = names.Select(name => $"Paks/~mods/{name}.PAK").ToArray();
            var heat = new AssetHeatmapRow("binary:paks/~mods", "Paks/~mods", names.Length, false, names, paths);
            var choices = new HashSet<string>(PathRules.Comparer);
            vm.SelectedOverlap = MainWindowViewModel.BuildOverlapRow(heat, choices);
            var initial = vm.ExplainWhyStatus;
            await vm.ExplainSelectedOverlapCommand.ExecuteAsync(null);
            Assert.NotEqual(initial, vm.ExplainWhyStatus);
            Assert.Contains("19 files from 19 mods", vm.ExplainWhyStatus);
            Assert.Contains("inside the game archives", vm.ExplainWhyStatus);
            Assert.Null(vm.SelectedExplanation);
            Assert.Equal("Plan blocked", MainWindowViewModel.BuildOverlapRow(heat with { NeedsChoice = true }, choices).Resolution);
            vm.SelectedOverlap = MainWindowViewModel.BuildOverlapRow(heat with { Paths = null }, choices);
            await vm.ExplainSelectedOverlapCommand.ExecuteAsync(null);
            Assert.Contains("File list unavailable", vm.ExplainWhyStatus);
            Assert.Null(vm.SelectedExplanation);
        });

    [Fact]
    public Task LaterChoiceOpensTheMatchingConflictInsteadOfTheExampleFile() =>
        IsolatedWpfSession.RunAsync(async (services, _) =>
        {
            using var vm = new MainWindowViewModel(services) { RememberLastTab = false };
            try
            {
                const string later = "shared/later.pak";
                var conflict = new ConflictRow("binary:shared", later, [later], 1, default,
                    "Choose a provider", default, 0, "", []);
                vm.Conflicts.Add(conflict);
                var group = MainWindowViewModel.BuildOverlapRow(
                    new AssetHeatmapRow("binary:shared", "Shared", 2, true, ProviderNames,
                        ["shared/first.pak", later]),
                    new HashSet<string>(PathRules.Comparer) { "SHARED/LATER.PAK" });
                Assert.Equal("Needs choice", group.Resolution);
                Assert.Equal(later, group.PrimaryPath);
                vm.SelectedOverlap = group;
                await vm.ExplainSelectedOverlapCommand.ExecuteAsync(null);
                Assert.Null(vm.SelectedExplanation);
                Assert.Contains(later, vm.ExplainWhyStatus);
                vm.ReviewSharedFileChoiceCommand.Execute(group);
                Assert.Equal(3, vm.SelectedTab);
                Assert.Same(conflict, vm.SelectedConflict);
            }
            finally { await vm.StopPageReadsAsync(); }
        });

    [Fact]
    public Task DistinctPathsDoNotGiveTheFirstFileAuthorityOverTheGroup() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            foreach (var name in ProviderNames)
            {
                var folder = Path.Combine(services.Paths.ModsRoot, name, services.Paths.Game.ModRootRelativePath, "shared");
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(folder, name + ".bin"), name, ct);
            }
            await services.Catalog.RefreshFoldersAsync(ct);
            var mods = await services.Database.GetModsAsync(ct);
            await services.Catalog.EnsureCapturedAsync(mods.Select(mod => mod with { Enabled = true }).ToArray(), ct);
            using var vm = new MainWindowViewModel(services) { RememberLastTab = false };
            try
            {
                foreach (var family in LogicalModFamilies.Build(mods, game: services.Paths.Game))
                    vm.Mods.Add(new ModRowViewModel(family, () => { }) { StagedEnabled = true });
                vm.SelectedTab = 6;
                await vm.RefreshAnalysisNowCommand.ExecuteAsync(null);
                var group = Assert.Single(vm.OverlapRows);
                Assert.Equal(2, group.ProviderCount);
                vm.SelectedOverlap = group;
                await vm.ExplainSelectedOverlapCommand.ExecuteAsync(null);
                Assert.Null(vm.SelectedExplanation);
                Assert.Equal("File group", group.Resolution);
                Assert.Contains("2 files", vm.ExplainWhyStatus);
                Assert.Contains("2 mods", vm.ExplainWhyStatus);
                Assert.Contains("winner", vm.ExplainWhyStatus);
            }
            finally { await vm.StopPageReadsAsync(); }
        });

    [Fact]
    public Task SelectingAnotherSharedFileClearsThePreviousExplanation() =>
        IsolatedWpfSession.RunAsync((services, _) =>
        {
            using var vm = new MainWindowViewModel(services) { RememberLastTab = false };
            vm.SelectedOverlap = new("file:first.bin", "First", 2, "A • B", "Needs choice", "", "first.bin");
            vm.SelectedExplanation = new EffectiveDecisionExplanation("first.bin", "Fixture evidence",
                true, null, null, null, null, false, default, "fixture", "Fixture detail",
                default, 0, "Fixture evidence", null, "", false, []);

            vm.SelectedOverlap = new("file:second.bin", "Second", 2, "A • B", "Needs choice", "", "second.bin");

            Assert.Null(vm.SelectedExplanation);
            Assert.Contains("Why This Mod Wins", vm.ExplainWhyStatus, StringComparison.Ordinal);
            return Task.CompletedTask;
        });

    [Fact]
    public Task RefreshKeepsAStillPresentSharedFileSelectedAndDropsItsOldEvidence() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            foreach (var name in ProviderNames)
            {
                var folder = Path.Combine(services.Paths.ModsRoot, name, services.Paths.Game.ModRootRelativePath);
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(folder, "shared.bin"), name, ct);
            }
            await services.Catalog.RefreshFoldersAsync(ct);
            var mods = await services.Database.GetModsAsync(ct);
            await services.Catalog.EnsureCapturedAsync(mods.Select(mod => mod with { Enabled = true }).ToArray(), ct);
            using var vm = new MainWindowViewModel(services) { RememberLastTab = false };
            try
            {
                foreach (var family in LogicalModFamilies.Build(mods, game: services.Paths.Game))
                    vm.Mods.Add(new ModRowViewModel(family, () => { }) { StagedEnabled = true });

                vm.SelectedTab = 6;
                await vm.RefreshAnalysisNowCommand.ExecuteAsync(null);
                var original = Assert.Single(vm.OverlapRows);
                vm.SelectedOverlap = original;
                await vm.ExplainSelectedOverlapCommand.ExecuteAsync(null);
                Assert.Equal(original.PrimaryPath, vm.SelectedExplanation?.Path, ignoreCase: true);

                vm.SelectedTab = 1;
                vm.SelectedTab = 6;
                Assert.Null(vm.SelectedExplanation);

                await vm.RefreshAnalysisNowCommand.ExecuteAsync(null);
                Assert.Equal(original.AssetKey, vm.SelectedOverlap?.AssetKey);
                Assert.Same(Assert.Single(vm.OverlapRows), vm.SelectedOverlap);
                Assert.Null(vm.SelectedExplanation);

                vm.Mods[0].StagedEnabled = false;
                await vm.RefreshAnalysisNowCommand.ExecuteAsync(null);
                Assert.Empty(vm.OverlapRows);
                Assert.Null(vm.SelectedOverlap);
            }
            finally { await vm.StopPageReadsAsync(); }
        });

    [Fact]
    public Task SharedFilesRetainsAndExplainsAssetsPastTheFirstFiveHundredRows() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            const int assetCount = 505;
            foreach (var name in ProviderNames)
            {
                var folder = Path.Combine(services.Paths.ModsRoot, name, services.Paths.Game.ModRootRelativePath);
                for (var i = 0; i < assetCount; i++)
                {
                    var asset = "asset-" + i.ToString("D3", CultureInfo.InvariantCulture);
                    var assetDirectory = Directory.CreateDirectory(Path.Combine(folder, asset));
                    await File.WriteAllTextAsync(Path.Combine(assetDirectory.FullName, "game.bin"), name + " " + asset, ct);
                }
            }
            await services.Catalog.RefreshFoldersAsync(ct);
            var mods = await services.Database.GetModsAsync(ct);
            Assert.Equal(ProviderNames.Length, mods.Count);
            await services.Catalog.EnsureCapturedAsync(mods.Select(mod => mod with { Enabled = true }).ToArray(), ct);
            using var vm = new MainWindowViewModel(services) { RememberLastTab = false };
            try
            {
                foreach (var family in LogicalModFamilies.Build(mods, game: services.Paths.Game))
                    vm.Mods.Add(new ModRowViewModel(family, () => { }) { StagedEnabled = true });

                vm.SelectedTab = 6;
                await vm.RefreshAnalysisNowCommand.ExecuteAsync(null);
                Assert.Equal(assetCount, vm.OverlapRows.Count);
                var last = vm.OverlapRows[^1];
                Assert.EndsWith(@"asset-504\game.bin", last.PrimaryPath, StringComparison.OrdinalIgnoreCase);
                vm.SelectedOverlap = last;
                await vm.ExplainSelectedOverlapCommand.ExecuteAsync(null);
                Assert.Equal(last.PrimaryPath, vm.SelectedExplanation?.Path, ignoreCase: true);
            }
            finally { await vm.StopPageReadsAsync(); }
        });
}
