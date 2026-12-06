using System.Xml.Linq;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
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
