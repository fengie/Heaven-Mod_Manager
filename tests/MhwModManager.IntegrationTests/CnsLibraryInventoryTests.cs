using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class CnsLibraryInventoryTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("cns-inventory-").FullName;
    private readonly GameProfile game = GameProfile.Generic("stellar-blade", "Stellar Blade",
        Path.Combine(Path.GetTempPath(), "other-game"), "Game.exe", "mods", nexusGameDomain: "stellarblade")
        with { AdapterId = "unreal-paks", ModRootRelativePath = @"SB\Content\Paks" };
    private const string First = """{"UniqueFitID":"A","DisplayName":"Ocean","OutfitPaths":["x"]}""";
    private const string Second = """{"UniqueFitID":"B","DisplayName":"Cloud","OutfitDatas":[{}]}""";

    private string Add(string root, string file, string contents)
    {
        var folder = Path.Combine(GameModStorage.Resolve(home, game).InstalledRoot, root);
        var nested = Directory.CreateDirectory(Path.Combine(folder, "deep", "more"));
        File.WriteAllText(Path.Combine(nested.FullName, file + ".dekcns.json"), contents);
        return folder;
    }

    [Fact]
    public void NestedDefinitionsAreSearchableByTitleIdentityAndSourceWithoutStaging()
    {
        var root = Add("Collection", "data", $"[{First},{Second}]");
        var other = Add("Other", "more", $"[{First}]");
        var rows = MainWindowViewModel.DiscoverCnsRows(home, game, [game], [root, other, root], TestContext.Current.CancellationToken);
        Assert.Equal(2, rows.Count);
        var shared = Assert.Single(rows, row => row.Title == "Ocean");
        Assert.Equal(2, shared.Locations.Count);
        Assert.True(shared.NeedsReview);
        Assert.True(MainWindowViewModel.MatchesCnsRow(shared,"CNS","All categories","All","ocEan"));
        Assert.True(MainWindowViewModel.MatchesCnsRow(shared,"All frameworks","CNS","All","collection"));
        Assert.False(MainWindowViewModel.MatchesCnsRow(shared,"CNS","All categories","Enabled",""));
        Assert.False(MainWindowViewModel.MatchesCnsRow(shared,"UE4SS","All categories","All",""));
        Assert.False(Assert.Single(rows, row => row.ItemId == "B").NeedsReview);
        Assert.Equal($"[{First},{Second}]", File.ReadAllText(Path.Combine(root,"deep","more","data.dekcns.json")));
    }

    [Fact]
    public void TolerantPreviewKeepsPlacementStrictAndIsolatesBrokenFiles()
    {
        var root = Add("Collection","partial",$"[{First},]");
        Add("Collection","bad","[garbage");
        Add("Collection","valid",$"[{Second}]");
        var rows = CnsLibraryInventory.Read([root], TestContext.Current.CancellationToken);
        Assert.Equal(3, rows.Count);
        Assert.Equal(2, rows.Count(r => r.NeedsReview));
        var partial = Assert.Single(rows, row => row.Title == "Ocean");
        Assert.True(partial.NeedsReview);
        Assert.Contains("No PAK",partial.Status);
        Assert.Contains(rows,r => r.Status.Contains("Invalid JSON at line 1"));
        var path = Assert.Single(partial.Locations);
        Assert.Throws<InvalidDataException>(() => CnsManifestInspector.CountOutfits(path,
            new FileInfo(path).Length, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void MultipleAssetSetsWithoutAMappingStayVisibleForReview()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Add("Collection","outfit",$"[{First}]");
        foreach (var stem in new[] { "red", "blue" })
            foreach (var ext in new[] { "pak", "utoc", "ucas" })
                File.WriteAllBytes(Path.Combine(root,"deep","more",stem + "." + ext),[1]);
        var row = Assert.Single(CnsLibraryInventory.Read([root],ct));
        Assert.Contains("Multiple PAKs",row.Status);
        Assert.Empty(CnsLeafPackage.Discover([root],new(PathRules.Comparer) { root },ct));
    }

    [Fact]
    public void RejectsOutsideAndLiveRootsAndHonorsCancellation()
    {
        var root = Add("Collection","valid",$"[{First}]");
        var ct = TestContext.Current.CancellationToken;
        Assert.Empty(MainWindowViewModel.DiscoverCnsRows(home,game,[game],[home],ct));
        Assert.Empty(MainWindowViewModel.DiscoverCnsRows(home,game,[game with { GameRoot = root }],[root],ct));
        Assert.Throws<OperationCanceledException>(() => CnsLibraryInventory.Read([root], new CancellationToken(true)));
    }

    [Fact]
    public void RefreshDropsStaleChildrenAndNeverChangesStaging()
    {
        var root = Add("Collection","valid",$"[{First},{Second}]");
        var descriptor = new ModDescriptor("id","source","Collection",root,false,1);
        var row = new ModRowViewModel(new LogicalModFamily("id","source","Collection",[descriptor],null), () => { });
        var inventory = CnsLibraryInventory.Read([root], TestContext.Current.CancellationToken);
        Assert.Equal(2, MainWindowViewModel.ProjectCnsRows([row], inventory).Length);
        Assert.Contains("CNS collection", row.FamilyHint);
        Assert.False(row.StagedEnabled);
        Assert.False(row.HasStagedChanges);
        Assert.Empty(MainWindowViewModel.ProjectCnsRows([], inventory));
        Assert.Empty(MainWindowViewModel.ProjectCnsRows([row], []));
        Assert.DoesNotContain("CNS collection", row.FamilyHint);
    }

    public void Dispose() => Directory.Delete(home, true);
}
