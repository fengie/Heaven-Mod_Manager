using System.Xml.Linq;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using MhwModManager.Automation;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class PlannedEffectNavigationTests
{
    [Fact]
    public Task PreviewPublishesExactPlannedEffectsForNewlyStagedPackages() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var packages = new[] { (Name: "Amber Fixture", Target: "choice-a/shared.bin"),
                (Name: "Birch Fixture", Target: "choice-a/shared.bin"),
                (Name: "Cobalt Fixture", Target: "choice-z/shared.bin"),
                (Name: "Dune Fixture", Target: "choice-z/shared.bin"),
                (Name: "Independent Fixture", Target: "independent.bin") };
            foreach (var package in packages)
            {
                var target = Path.Combine(services.Paths.ModsRoot, package.Name,
                    services.Paths.Game.ModRootRelativePath, package.Target);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await File.WriteAllTextAsync(target, package.Name, ct);
            }

            await services.Catalog.RefreshFoldersAsync(ct);
            var mods = await services.Database.GetModsAsync(ct);
            Assert.All(mods, mod => Assert.False(mod.Enabled));
            Assert.Empty(await services.Database.GetModFilesAsync(ct));
            using var vm = new MainWindowViewModel(services) { RememberLastTab = false };
            try
            {
                foreach (var family in LogicalModFamilies.Build(mods, game: services.Paths.Game))
                    vm.Mods.Add(new ModRowViewModel(family, () => { }) { StagedEnabled = true });

                await vm.PreviewApplyCommand.ExecuteAsync(null);
                Assert.True(vm.HasPendingReview);
                Assert.Equal(2, vm.Conflicts.Count);
                var affected = Assert.Single(vm.Mods, row => row.DisplayName == "Cobalt Fixture");
                Assert.Equal(EffectiveModState.NeedsChoice, affected.EffectiveState);
                var unrelated = Assert.Single(vm.Mods, row => row.DisplayName == "Independent Fixture");
                Assert.Equal(EffectiveModState.FullyEffective, unrelated.EffectiveState);
                var otherProvider = Assert.Single(vm.Mods, row => row.DisplayName == "Dune Fixture");
                otherProvider.StagedEnabled = false;
                await vm.PreviewApplyCommand.ExecuteAsync(null);
                Assert.Single(vm.Conflicts);
                Assert.Equal(EffectiveModState.FullyEffective, affected.EffectiveState);
                otherProvider.StagedEnabled = true;
                await vm.PreviewApplyCommand.ExecuteAsync(null);
                vm.ReviewModChoiceCommand.Execute(affected);
                Assert.Equal(3, vm.SelectedTab);
                Assert.NotNull(vm.SelectedConflict);
                Assert.Collection(vm.SelectedConflict.Options.OrderBy(option => option.DisplayName, StringComparer.Ordinal),
                    option => Assert.Equal("Cobalt Fixture", option.DisplayName),
                    option => Assert.Equal("Dune Fixture", option.DisplayName));
                Assert.All(await services.Database.GetModsAsync(ct), mod => Assert.False(mod.Enabled));
                Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);
                Assert.All(packages, package =>
                    Assert.False(File.Exists(Path.Combine(services.Paths.Game.LiveModRoot, package.Target))));
            }
            finally { await vm.StopPageReadsAsync(); }
        }, DiscoveredGameProfiles.Load().Single(game => game.IsMonsterHunterWorld));

    [Fact]
    public Task AnUnrelatedModKeepsItsPlannedWinnerAndTheBlockedModOpensItsExactChoice() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            foreach (var (name, file) in new[] { ("Provider A", "shared.bin"), ("Provider B", "shared.bin"),
                         ("Independent", "independent.bin") })
            {
                var folder = Path.Combine(services.Paths.ModsRoot, name, services.Paths.Game.ModRootRelativePath);
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(folder, file), name, ct);
            }
            await services.Catalog.RefreshFoldersAsync(ct);
            var mods = await services.Database.GetModsAsync(ct);
            Assert.Equal(3, mods.Count);
            await services.Catalog.EnsureCapturedAsync(mods.Select(mod => mod with { Enabled = true }).ToArray(), ct);
            using var vm = new MainWindowViewModel(services) { RememberLastTab = false };
            try
            {
                foreach (var family in LogicalModFamilies.Build(mods, game: services.Paths.Game))
                    vm.Mods.Add(new ModRowViewModel(family, () => { }) { StagedEnabled = true });

                await vm.RefreshAnalysisNowCommand.ExecuteAsync(null);
                var conflict = Assert.Single(vm.Conflicts);
                var independent = Assert.Single(vm.Mods, row => row.DisplayName == "Independent");
                Assert.Equal(EffectiveModState.FullyEffective, independent.EffectiveState);
                Assert.Equal(1, independent.WinningFiles);
                var affected = Assert.Single(vm.Mods, row => row.DisplayName == "Provider A");
                Assert.Equal(EffectiveModState.NeedsChoice, affected.EffectiveState);

                vm.ReviewModChoiceCommand.Execute(affected);
                Assert.Equal(3, vm.SelectedTab);
                Assert.Equal(conflict.Path, vm.SelectedConflict?.Path);
                Assert.Contains(vm.SelectedConflict!.Options,
                    option => option.MemberIds.Contains(affected.Members[0].Id, PathRules.Comparer));
                vm.SelectedConflict = null;
                vm.ReviewSharedFileChoiceCommand.Execute(new AssetOverlapRow(
                    conflict.BundleKey, "Shared file", 2, conflict.Providers, "Needs choice", "", conflict.Path));
                Assert.Same(conflict, vm.SelectedConflict);
                Assert.False(File.Exists(Path.Combine(services.Paths.Game.LiveModRoot, "shared.bin")));
            }
            finally
            {
                // Match the application's async shutdown: cancel and drain deferred
                // page reads before Dispose and the fixture's SQLite pool cleanup.
                await vm.StopPageReadsAsync();
            }
            Assert.False(vm.PageReadsInProgress, "Session database users still active before fixture deletion");
        });

    [Fact]
    public Task GlobalRuleBlockerShowsItsReasonAndOpensReadOnlyReviewWithoutLosingSelections() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var packages = new[] { ("Rule Alpha", "alpha.bin"), ("Rule Beta", "beta.bin"),
                         ("Independent", "independent.bin") };
            foreach (var (name, file) in packages)
            {
                var folder = Path.Combine(services.Paths.ModsRoot, name, services.Paths.Game.ModRootRelativePath);
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(folder, file), name, ct);
            }
            await services.Catalog.RefreshFoldersAsync(ct);
            var mods = await services.Database.GetModsAsync(ct);
            Assert.Equal(3, mods.Count);
            var alpha = Assert.Single(mods, mod => mod.DisplayName == "Rule Alpha");
            var beta = Assert.Single(mods, mod => mod.DisplayName == "Rule Beta");
            var editor = new RulesEditorService(services.Database);
            await editor.SaveAsync(new ConflictRule("fixture-incompatible", RuleKind.Incompatible, RuleScope.ModPair,
                alpha.Id, beta.Id, null, null, "fixture incompatibility", true, DateTimeOffset.UtcNow), ct);
            await services.Catalog.EnsureCapturedAsync(mods.Select(mod => mod with { Enabled = true }).ToArray(), ct);
            using var vm = new MainWindowViewModel(services) { RememberLastTab = false, ConfirmBeforeApply = false };
            try
            {
                foreach (var family in LogicalModFamilies.Build(mods, game: services.Paths.Game))
                    vm.Mods.Add(new ModRowViewModel(family, () => { }) { StagedEnabled = true });

                await vm.RefreshAnalysisNowCommand.ExecuteAsync(null);
                Assert.Empty(vm.Conflicts);
                Assert.All(vm.Mods, row =>
                {
                    Assert.Equal(EffectiveModState.PlanBlocked, row.EffectiveState);
                    Assert.Equal(0, row.WinningFiles);
                    Assert.Equal(0, row.ShadowedFiles);
                    Assert.Contains("explicit-incompatible", row.EffectiveReason, StringComparison.Ordinal);
                });

                await vm.ApplyCommand.ExecuteAsync(null);
                Assert.Equal(0, vm.SelectedTab);
                Assert.True(vm.HasPendingReview);
                Assert.Equal("explicit-incompatible", Assert.Single(vm.PendingReviewRows).ReasonCode);
                Assert.All(vm.Mods, row => Assert.True(row.StagedEnabled == true));
                Assert.All(await services.Database.GetModsAsync(ct), mod => Assert.False(mod.Enabled));
                foreach (var (_, file) in packages)
                    Assert.False(File.Exists(Path.Combine(services.Paths.Game.LiveModRoot, file)));

                var disabled = Assert.Single(vm.Mods, row => row.DisplayName == "Rule Beta");
                disabled.StagedEnabled = false;
                await vm.RefreshAnalysisNowCommand.ExecuteAsync(null);
                Assert.Equal(EffectiveModState.Disabled, disabled.EffectiveState);
                Assert.All(vm.Mods.Where(row => row != disabled), row =>
                {
                    Assert.Equal(EffectiveModState.FullyEffective, row.EffectiveState);
                    Assert.Equal(1, row.WinningFiles);
                });
            }
            finally
            {
                // Match the application's async shutdown: cancel and drain deferred
                // page reads before Dispose and the fixture's SQLite pool cleanup.
                await vm.StopPageReadsAsync();
            }
            Assert.False(vm.PageReadsInProgress, "Session database users still active before fixture deletion");
        });

    [Fact]
    public Task CaptureFailuresIdentifyEachPackageAndPreservePendingSelectionUntilRepaired() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var packages = new[] { (Name: "Empty source", File: "empty.bin"),
                (Name: "Missing source", File: "missing.bin"), (Name: "Valid source", File: "valid.bin") };
            foreach (var package in packages)
            {
                var folder = Directory.CreateDirectory(Path.Combine(services.Paths.ModsRoot, package.Name,
                    services.Paths.Game.ModRootRelativePath));
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, package.File), package.Name, ct);
            }
            await services.Catalog.RefreshFoldersAsync(ct);
            var mods = await services.Database.GetModsAsync(ct);
            Assert.Equal(3, mods.Count);
            var empty = Assert.Single(mods, mod => mod.DisplayName == "Empty source");
            var missing = Assert.Single(mods, mod => mod.DisplayName == "Missing source");
            var valid = Assert.Single(mods, mod => mod.DisplayName == "Valid source");
            foreach (var file in Directory.GetFiles(empty.SourcePath, "*", SearchOption.AllDirectories))
                File.Delete(file);
            // Retain the recorded package identities while making one source empty and one absent.
            foreach (var directory in Directory.GetDirectories(empty.SourcePath))
                Directory.Delete(directory, recursive: true);
            Directory.Delete(missing.SourcePath, recursive: true);
            using var vm = new MainWindowViewModel(services) { RememberLastTab = false, ConfirmBeforeApply = false };
            try
            {
                foreach (var family in LogicalModFamilies.Build(mods, game: services.Paths.Game))
                    vm.Mods.Add(new ModRowViewModel(family, () => { }) { StagedEnabled = true });

                await vm.PreviewApplyCommand.ExecuteAsync(null);
                Assert.True(vm.HasPendingReview);
                Assert.Equal(0, vm.SelectedTab);
                Assert.Equal(2, vm.PendingReviewRows.Count);
                Assert.Contains("empty source folder", vm.StatusText, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(vm.PendingReviewRows, row => row.Path == empty.DisplayName &&
                    row.ReasonCode == "capture-empty-source");
                Assert.Contains(vm.PendingReviewRows, row => row.Path == missing.DisplayName &&
                    row.ReasonCode == "capture-source-missing");
                Assert.Contains(await services.Database.GetModFilesAsync(ct), file => file.ModId == valid.Id);
                Assert.All(vm.Mods, row => Assert.True(row.StagedEnabled == true));

                await vm.ApplyCommand.ExecuteAsync(null);
                Assert.True(vm.HasPendingReview);
                Assert.Equal(2, vm.PendingReviewRows.Count);
                Assert.Contains("empty source folder", vm.StatusText, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(missing.DisplayName, vm.StatusText, StringComparison.Ordinal);
                Assert.All(await services.Database.GetModsAsync(ct), mod => Assert.False(mod.Enabled));
                Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);
                Assert.False(File.Exists(Path.Combine(services.Paths.Game.LiveModRoot, "valid.bin")));

                foreach (var row in vm.Mods.Where(row => row.Members.Any(member => member.Id == empty.Id ||
                    member.Id == missing.Id)))
                    row.StagedEnabled = false;
                await vm.PreviewApplyCommand.ExecuteAsync(null);
                Assert.True(vm.HasPendingReview);
                Assert.DoesNotContain(vm.PendingReviewRows, row => row.ReasonCode.StartsWith("capture-", StringComparison.Ordinal));
                await vm.ApplyCommand.ExecuteAsync(null);
                Assert.Equal("Valid source", await File.ReadAllTextAsync(Path.Combine(
                    services.Paths.Game.LiveModRoot, "valid.bin"), ct));
                Assert.True(Assert.Single(await services.Database.GetModsAsync(ct), mod => mod.Id == valid.Id).Enabled);
            }
            finally
            {
                // Match the application's async shutdown: cancel and drain deferred
                // page reads before Dispose and the fixture's SQLite pool cleanup.
                await vm.StopPageReadsAsync();
            }
            Assert.False(vm.PageReadsInProgress, "Session database users still active before fixture deletion");
        });

    [Fact]
    public void ChoicePagesKeepTheResolutionControlsInsideScrollViewports()
    {
        var checkout = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(checkout.FullName, "MhwModManager.sln")))
            checkout = checkout.Parent ?? throw new InvalidOperationException("Manager checkout required.");
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var markup = XDocument.Load(Path.Combine(checkout.FullName, "src", "MhwModManager.App", "MainWindow.xaml"));
        foreach (var (tab, command) in new[] { ("Needs attention", "ChooseConflictOptionCommand"),
                     ("Shared Files", "ReviewSharedFileChoiceCommand") })
        {
            var page = Assert.Single(markup.Descendants(w + "TabItem"), element => (string?)element.Attribute("Header") == tab);
            var scroll = Assert.Single(page.Elements(w + "ScrollViewer"));
            Assert.Equal("Auto", (string?)scroll.Attribute("VerticalScrollBarVisibility"));
            Assert.Contains(scroll.Descendants(w + "Button"), button =>
                (string?)button.Attribute("Command") is { } binding && binding.Contains(command, StringComparison.Ordinal));
            Assert.Contains(scroll.Descendants(w + "DataGrid"), grid => grid.Parent?.Attribute("MaxHeight") is not null);
        }
    }
}
