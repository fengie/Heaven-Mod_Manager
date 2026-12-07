using System.Xml.Linq;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using MhwModManager.Automation;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class PlannedEffectNavigationTests
{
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
        });

    [Fact]
    public Task GlobalRuleBlockerShowsItsReasonAndOpensReadOnlyReviewWithoutLosingSelections() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            foreach (var (name, file) in new[] { ("Rule Alpha", "alpha.bin"), ("Rule Beta", "beta.bin"),
                         ("Independent", "independent.bin") })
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
            foreach (var file in new[] { "alpha.bin", "beta.bin", "independent.bin" })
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
