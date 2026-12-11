using System.Collections;
using MhwModManager.App;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class LibraryPreferenceTests
{
    [Fact]
    public void RepeatedTitlesUseTheShortestDistinctSourceContext()
    {
        ModRowViewModel Row(string id, string label, string source)
        {
            var mod = new ModDescriptor(id, label, label, source, true, 1);
            return new(Assert.Single(LogicalModFamilies.Build([mod])), () => { });
        }

        var first = Row("first", "Add-ons", "Installed/Amber/Optional/Add-ons");
        var second = Row("second", "Add-ons", "Installed/Coral/Optional/Add-ons");
        var third = Row("third", "Add-ons", "Installed/Slate/Add-ons");
        var unrelated = Row("unrelated", "Different title", "Installed/Slate/Different title");
        ModRowViewModel.DisambiguateSources([first, second, third, unrelated]);

        Assert.Equal("Amber / Optional", first.FamilyHint);
        Assert.Equal("Coral / Optional", second.FamilyHint);
        Assert.Equal("Slate", third.FamilyHint);
        Assert.Equal("Single package", unrelated.FamilyHint);
        Assert.Equal(first.DisplayName, second.DisplayName);
        Assert.True(first.AppliedEnabled);
        Assert.True(second.AppliedEnabled);
    }

    [Fact]
    public Task FrameworkFilterCombinesWithCategoryAndSurvivesSavingAView() =>
        IsolatedWpfSession.RunAsync(async (s, ct) =>
        {
            using var vm = new MainWindowViewModel(s);
            var package = new ModDescriptor("both", "Both", "Both", "both", false, 1, Category: "Outfit");
            var ordinary = new ModDescriptor("none", "None", "None", "none", false, 2, Category: "Outfit");
            var one = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([package])), () => { })
                { Frameworks = ["CNS", "UE4SS"] };
            var two = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([ordinary])), () => { });
            vm.Mods.Add(one);
            vm.Mods.Add(two);
            vm.CategoryFilter = "Outfit";
            vm.FrameworkFilter = "UE4SS";
            Assert.Same(one, Assert.Single(vm.ModsView.Cast<ModRowViewModel>()));
            vm.FrameworkFilter = "CNS";
            Assert.Same(one, Assert.Single(vm.ModsView.Cast<ModRowViewModel>()));
            vm.NewSavedViewName = "CNS outfits";
            vm.SaveLibraryViewCommand.Execute(null);
            var saved = Assert.Single(vm.SavedLibraryViews);
            Assert.Equal("CNS", saved.Framework);
            vm.ClearModFiltersCommand.Execute(null);
            Assert.Equal(2, vm.ModsView.Cast<ModRowViewModel>().Count());
            vm.SelectedSavedLibraryView = saved;
            vm.UseSavedLibraryViewCommand.Execute(null);
            Assert.Same(one, Assert.Single(vm.ModsView.Cast<ModRowViewModel>()));
            Assert.Equal("Outfit", vm.CategoryFilter);
            Assert.Equal(0, vm.StagedCount);
            Assert.Empty((await s.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);
            await vm.StopPageReadsAsync();
        });

    [Fact]
    public Task CnsCategoryFiltersExistingIndexedRowsWithoutChangingSavedCategories() =>
        IsolatedWpfSession.RunAsync(async (s, ct) =>
        {
            using var vm = new MainWindowViewModel(s);
            try
            {
                var outfit = new ModDescriptor("outfit", "Outfit", "Outfit", "outfit", false, 1, Category: "Texture");
                var ordinary = new ModDescriptor("ordinary", "Ordinary", "Ordinary", "ordinary", false, 2, Category: "Texture");
                await s.Database.UpsertModAsync(outfit, ct);
                await s.Database.UpsertModAsync(ordinary, ct);
                var row = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([outfit])), () => { })
                    { HasIndexedCnsContent = true };
                vm.Mods.Add(row);
                vm.Mods.Add(new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([ordinary])), () => { }));

                vm.CategoryFilter = "CNS";
                Assert.Equal("CNS", row.DisplayCategory);
                Assert.Same(row, Assert.Single(vm.ModsView.Cast<ModRowViewModel>()));
                row.CustomCategory = "Favorite outfits";
                Assert.Equal("Favorite outfits", row.DisplayCategory);
                Assert.All(await s.Database.GetModsAsync(ct), mod => Assert.Equal("Texture", mod.Category));
                Assert.Equal(0, vm.StagedCount);
            }
            finally
            {
                await vm.StopPageReadsAsync();
            }
        });

    [Fact]
    public Task PreferencesAndHighlightedSelectionAreIndependentOfActivation() =>
        IsolatedWpfSession.RunAsync(async (s, ct) =>
        {
            using var vm = new MainWindowViewModel(s);
            vm.BackgroundMetadataRefreshEnabled = false;
            try
            {
                var first = new ModDescriptor("first", "First", "First", "first", false, 1, Category: "Armor");
                var second = new ModDescriptor("second", "Second", "Second", "second", false, 2, Category: "Texture");
                await s.Database.UpsertModAsync(first, ct);
                await s.Database.UpsertModAsync(second, ct);
                var one = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([first])), () => { });
                var two = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([second])), () => { });
                vm.Mods.Add(one);
                vm.Mods.Add(two);
                vm.SelectedMod = one;
                vm.ToggleFavoriteCommand.Execute(null);
                Assert.True(one.IsFavorite);
                vm.CustomCategoryText = "My visual mods";
                vm.AssignCustomCategoryCommand.Execute(null);
                Assert.Equal("My visual mods", one.DisplayCategory);
                vm.SetModViewCommand.Execute("Favorites");
                vm.CategoryFilter = "My visual mods";
                vm.NewSavedViewName = "Favorite visuals";
                vm.SaveLibraryViewCommand.Execute(null);
                var saved = Assert.Single(vm.SavedLibraryViews);
                vm.ClearModFiltersCommand.Execute(null);
                vm.SelectedSavedLibraryView = saved;
                vm.UseSavedLibraryViewCommand.Execute(null);
                Assert.Same(one, Assert.Single(vm.ModsView.Cast<ModRowViewModel>()));
                // A highlighted row hidden by the saved filter is not marked by this command.
                vm.MarkHighlightedCommand.Execute((IList)new ArrayList { one, two, new object() });
                Assert.True(one.BulkSelected);
                Assert.False(two.BulkSelected);
                Assert.Equal(0, vm.StagedCount);
                Assert.All(await s.Database.GetModsAsync(ct), mod => Assert.False(mod.Enabled));
                Assert.Empty((await s.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);

                var persisted = ManagerSettingsStore.Load(Path.Combine(s.Paths.NextStateRoot, "settings.json")).Current;
                Assert.Contains(one.LibraryPreferenceKey, persisted.FavoriteLibraryKeys);
                Assert.Equal("My visual mods", persisted.CustomLibraryCategories[one.LibraryPreferenceKey]);
                Assert.Equal(saved, Assert.Single(persisted.SavedLibraryViews));
                vm.DeleteSavedLibraryViewCommand.Execute(null);
                Assert.Empty(vm.SavedLibraryViews);
            }
            finally
            {
                await vm.StopPageReadsAsync();
                Assert.False(vm.PageReadsInProgress);
            }
        });

    [Theory]
    [InlineData(100)]
    [InlineData(500)]
    [InlineData(1000)]
    public Task LargeLibraryMarkingDoesNotStageOrDeploy(int count) =>
        IsolatedWpfSession.RunAsync(async (s, ct) =>
        {
            using var vm = new MainWindowViewModel(s);
            for (var i = 0; i < count; i++)
            {
                var id = $"mod-{i}";
                var mod = new ModDescriptor(id, id, id, id, false, i);
                vm.Mods.Add(new ModRowViewModel(new LogicalModFamily(id, id, id, [mod], null), () => { }));
            }

            vm.SelectAllVisibleCommand.Execute(null);
            Assert.Equal(count, vm.BulkSelectedCount);
            Assert.Equal(0, vm.StagedCount);
            Assert.All(vm.Mods, row => Assert.False(row.AppliedEnabled));
            vm.ClearBulkSelectionCommand.Execute(null);
            Assert.Equal(0, vm.BulkSelectedCount);
            Assert.Empty((await s.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);
        });

    [Fact]
    public void PreferenceIdentityIsOrderIndependentButChangesWithFamilyMembership()
    {
        var first = new ModDescriptor("first", "First", "First", "first", false, 1);
        var second = new ModDescriptor("second", "Second", "Second", "second", false, 2);
        var a = new ModRowViewModel(new LogicalModFamily("f", "F", "F", [first, second], null), () => { });
        var b = new ModRowViewModel(new LogicalModFamily("g", "G", "G", [second, first], null), () => { });
        var c = new ModRowViewModel(new LogicalModFamily("f", "F", "F", [first], null), () => { });
        Assert.Equal(a.LibraryPreferenceKey, b.LibraryPreferenceKey);
        Assert.NotEqual(a.LibraryPreferenceKey, c.LibraryPreferenceKey);
    }
}
