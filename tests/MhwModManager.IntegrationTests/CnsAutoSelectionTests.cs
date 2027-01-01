using MhwModManager.App.ViewModels;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class CnsAutoSelectionTests
{
    [Fact]
    public void OnlyRecognizedMountedSidecarsCanAccompanyCompleteContainers()
    {
        const string root = @"root\SB\Content\Paks\~mods\CustomNanosuitSystem\";
        foreach (var dir in new[] {root, root + @"Cosmetics\Deep\"})
        {
            string[] trio = [dir+"asset.pak",dir+"asset.utoc",dir+"asset.ucas"];
            var json = dir + "suit.dekcns.json";
            Assert.True(UnrealPakLayout.Complete([..trio,json]));
            Assert.False(UnrealPakLayout.Complete([..trio,json],singleStem:true));
            Assert.False(UnrealPakLayout.Complete([..trio,dir+"other.json"]));
            Assert.False(UnrealPakLayout.Complete([..trio,dir+@"..\other.dekcns.json"]));
            Assert.False(UnrealPakLayout.Complete([..trio,dir+@"other\suit.dekcns.json"]));
            Assert.False(UnrealPakLayout.Complete([trio[0],trio[1],json]));
            Assert.False(UnrealPakLayout.Complete([json]));
            Assert.False(UnrealPakLayout.Complete(trio.Append(json).Select(p=>p[5..])));
        }
    }

    [Fact]
    public async Task AutomaticSelectionIncludesSharedOutfitsAndHonorsExplicitOff()
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory();
        try
        {
            var game = GameProfile.Generic("stellar-blade","Stellar Blade",Path.Combine(home.FullName,"game"),
                "Game.exe","SB/Content/Paks","unreal-paks");
            var db = new ManagerDatabase(Path.Combine(home.FullName,"catalog.db"));
            await db.InitializeAsync(ct);
            var blobs = new BlobStore(Path.Combine(home.FullName,"blobs"),db);
            var scanner = new ModScanner(db,blobs,new HashingService(),game);
            var root = home.CreateSubdirectory("Collection");
            var folder = root.CreateSubdirectory("nested/suit");
            var exts = new[] {".pak",".utoc",".ucas"};
            for (var i=0; i<exts.Length; i++)
                File.WriteAllBytes(Path.Combine(folder.FullName,"asset"+exts[i]),UnrealPackageFixtures.NestedMember(1,i));
            File.WriteAllText(Path.Combine(folder.FullName,"suit.dekcns.json"),
                """[{"UniqueFitID":"Blue","OutfitPaths":["x"]},{"UniqueFitID":"Red","OutfitPaths":["y"]}]""");
            var leaf = Assert.Single(CnsLeafPackage.Discover([root.FullName],new(){root.FullName},ct));
            foreach (var part in leaf.Selections)
                await db.UpsertModAsync(new ModDescriptor(part.Id,part.Title,part.Title,part.Manifest,false,1),ct);
            var selector = new AutoPopulateService(new PlannerSnapshotRepository(db),
                MhwModManager.App.App.CreateDeploymentPlanner(game,blobs),
                new DependencyDoctorService(db,game.GameRoot,game),game.GameRoot,game,blobs,scanner);
            var result = await selector.BuildAsync(ct);
            Assert.Equal(2,result.EnabledMods);
            var first = leaf.Selections[0].Id;
            var second = leaf.Selections[1].Id;
            var excluded = await selector.BuildAsync([first],[second],ct);
            Assert.True(excluded.State[first].Enabled);
            Assert.False(excluded.State[second].Enabled);
            Assert.False(Directory.Exists(game.GameRoot));
            Assert.All(await db.GetModsAsync(ct),m=>Assert.False(m.Enabled));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            home.Delete(true);
        }
    }
}
