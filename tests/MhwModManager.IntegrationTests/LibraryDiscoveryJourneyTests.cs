using System.Reflection;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using Xunit;
using static MhwModManager.IntegrationTests.LibraryRowRecyclingTests;

namespace MhwModManager.IntegrationTests;

public sealed class LibraryDiscoveryJourneyTests
{
    private static readonly bool[] Presence = [true,false,true];
    private static readonly string[] Extensions = [".pak",".utoc",".ucas"];

    [Theory]
    [InlineData("sifu","Sifu/Content/Paks")]
    [InlineData("wuchang-fallen-feathers","Project_Plague/Content/Paks")]
    [InlineData("monster-hunter-world","nativePC")]
    public Task OutsideChangesAcrossRefreshes(string id,string mount)
    {
        var mhw = id == "monster-hunter-world";
        var profile = mhw ? GameProfile.MonsterHunterWorld(Path.GetTempPath()) :
            GameProfile.Generic(id,id,Path.GetTempPath(),"Game.exe",mount,"unreal-paks");
        return IsolatedWpfSession.RunAsync(async (services,ct) =>
        {
            var game = services.Paths.Game;
            services.GameRegistry.Upsert(game);
            var grid = ReadGrid(true);
            using var vm = new MainWindowViewModel(services);
            grid.DataContext = vm;
            grid.ItemsSource = vm.LibraryView;
            using var host = Show(grid);
            var folder = Directory.CreateDirectory(Path.Combine(game.LiveModRoot,mhw ? "pl" : "~mods","Nested"));
            var live = Path.Combine(folder.FullName,mhw ? "example.tex" : "example.pak");
            var ignored = Path.Combine(game.GameRoot,"example.pak");
            File.WriteAllText(ignored,"unrelated");
            try
            {
                vm.SelectedTab=9;
                await Join(vm,"localInventoryScan",ct);
                vm.ModViewMode="Enabled";
                foreach (var present in Presence)
                {
                    if (present) File.WriteAllText(live,"manual");
                    else File.Delete(live);
                    vm.RefreshAfterReturningToManager();
                    await Join(vm,"localInventoryScan",ct);
                    Drain(grid);
                    if (present)
                    {
                        var item = Assert.IsType<ExternalLibraryReference>(Assert.Single(grid.Items.Cast<object>()));
                        Assert.Equal(live,Assert.Single(item.Locations));
                        Assert.Contains(Descendants<TextBlock>(grid),b=>b.Text=="On disk");
                        Assert.Empty(Descendants<CheckBox>(grid));
                        Assert.Equal("manual",File.ReadAllText(live));
                    }
                    else Assert.Empty(grid.Items.Cast<object>());
                    Assert.Equal(0,vm.StagedCount);
                    Assert.Empty(await services.Database.GetModsAsync(ct));
                    Assert.Equal("unrelated",File.ReadAllText(ignored));
                }
            }
            finally { await vm.StopPageReadsAsync(); }
        },profile);
    }

    // Join the queued work without injecting a scan, rows, or task completion.
    private static async Task Join(MainWindowViewModel vm,string field,CancellationToken ct)
    {
        var work = typeof(MainWindowViewModel).GetField(field,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(vm);
        await Assert.IsAssignableFrom<Task>(work).WaitAsync(TimeSpan.FromSeconds(15),ct);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FilesToControlsAndBack(bool externalFirst) => IsolatedWpfSession.RunAsync(async (services, ct) =>
    {
        var game = services.Paths.Game;
        services.GameRegistry.Upsert(game);
        var source = Directory.CreateDirectory(Path.Combine(services.Paths.ModsRoot,"Collection","nested","colors"));
        // Use titles outside the random temp suffix alphabet. Absolute path matches
        // are a separate search defect and can obscure the inventory assertion.
        const string original = """[{"UniqueFitID":"A","DisplayName":"Sky Outfit","OutfitPaths":["a"]},{"UniqueFitID":"B","DisplayName":"Rose Outfit","OutfitPaths":["b"]}]""";
        var manifest = Path.Combine(source.FullName,"colors.dekcns.json");
        File.WriteAllText(manifest, original);
        foreach (var extension in Extensions)
            File.WriteAllBytes(Path.Combine(source.FullName,"mesh" + extension),[1,2,3]);
        var destination = Path.Combine(game.LiveModRoot,"~mods","CustomNanosuitSystem","Cosmetics","Manual");
        const string manual = """[{"UniqueFitID":"C","DisplayName":"Ocean Outfit","OutfitPaths":["c"]}]""";
        var outside = Path.Combine(destination,"loose.dekcns.json");
        void Drop()
        {
            Directory.CreateDirectory(destination);
            File.WriteAllText(outside,manual);
        }
        if (externalFirst) Drop();
        using var vm = new MainWindowViewModel(services) { ConfirmBeforeDiscardStaged=false };
        try
        {
            vm.SelectedTab=9;
            await Join(vm,"localInventoryScan",ct);
            vm.SelectedTab=1;
            await Join(vm,"pageVisits",ct);
            await Join(vm,"localInventoryScan",ct);
            var grid = ReadGrid(true);
            grid.DataContext = vm;
            grid.ItemsSource = vm.LibraryView;
            using var host = Show(grid);
            DataGridRow Find(string title)
            {
                vm.SearchText=title;
                vm.SubmitModSearchCommand.Execute(null);
                Drain(grid);
                var item=Assert.Single(grid.Items.Cast<object>());
                grid.ScrollIntoView(item);
                Drain(grid);
                return Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(item));
            }
            CheckBox ToggleFor(string title)
            {
                var row=Find(title);
                Assert.Equal(title,Assert.IsType<ModRowViewModel>(row.Item).DisplayName);
                var box=Assert.Single(Descendants<CheckBox>(row));
                Assert.True(box.IsEnabled);
                return box;
            }
            var observedTotals = new List<string>();
            void CheckManual()
            {
                vm.ModViewMode="Enabled";
                var row=Find("Ocean Outfit");
                Assert.Contains(Descendants<TextBlock>(row),b=>b.Text=="On disk");
                Assert.Empty(Descendants<CheckBox>(row));
                observedTotals.Add(vm.LibraryCountLabel);
                vm.ModViewMode="All";
            }
            var seed = int.TryParse(Environment.GetEnvironmentVariable("MHW_PLAYTEST_SEED"),out var supplied) ? supplied : 946;
            TestContext.Current.TestOutputHelper?.WriteLine($"Exploration seed {seed}, externalFirst={externalFirst}");
            var random = new Random(seed);
            var first=externalFirst ? "Rose Outfit" : "Sky Outfit";
            var other=externalFirst ? "Sky Outfit" : "Rose Outfit";
            if (externalFirst) CheckManual();
            Assert.False(ToggleFor(first).IsChecked);
            ToggleFor(first).SetCurrentValue(ToggleButton.IsCheckedProperty,true);
            Assert.Equal(1,vm.StagedCount);
            Assert.False(ToggleFor(other).IsChecked);
            string[] visits = [first,other,first,other];
            random.Shuffle(visits);
            foreach (var title in visits)
            {
                vm.FrameworkFilter=random.Next(2)==0 ? "CNS" : "All frameworks";
                Assert.Equal(title==first,ToggleFor(title).IsChecked);
                Assert.Equal(1,vm.StagedCount);
            }
            vm.FrameworkFilter="CNS";
            if (!externalFirst) Drop();
            vm.RefreshAfterReturningToManager();
            await Join(vm,"localInventoryScan",ct);
            CheckManual();
            Assert.Equal(manual,File.ReadAllText(outside));
            File.Delete(outside);
            vm.RefreshAfterReturningToManager();
            await Join(vm,"localInventoryScan",ct);
            vm.SubmitModSearchCommand.Execute(null);
            Assert.Empty(grid.Items.Cast<object>());
            Assert.DoesNotContain("on disk",vm.LibraryCountLabel,StringComparison.OrdinalIgnoreCase);
            Assert.True(ToggleFor(first).IsChecked);
            Assert.False(ToggleFor(other).IsChecked);
            vm.DiscardStagedCommand.Execute(null);
            Assert.False(ToggleFor(first).IsChecked);
            Assert.Equal(0,vm.StagedCount);
            Assert.DoesNotContain(await services.Database.GetModsAsync(ct),m=>m.Enabled);
            Assert.Equal(original,File.ReadAllText(manifest));
            Assert.Empty(Directory.GetFiles(game.LiveModRoot,"*",SearchOption.AllDirectories));
            Assert.Equal(externalFirst ? 2 : 1,observedTotals.Count);
            Assert.All(observedTotals,label=>Assert.Contains("1 on disk",label,StringComparison.OrdinalIgnoreCase));
        }
        finally { await vm.StopPageReadsAsync(); }
    },GameProfile.Generic("stellar-blade","Stellar Blade",Path.GetTempPath(),"Game.exe","SB/Content/Paks","unreal-paks"));
}
