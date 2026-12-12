using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class ArmorOutfitComponentTests : IAsyncDisposable
{
    private readonly DirectoryInfo temp=Directory.CreateTempSubdirectory("outfit-component-");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Captured_component_is_scoped_reusable_and_never_activates_original(bool sourceEnabled)
    {
        var ct=TestContext.Current.CancellationToken;
        var db=new ManagerDatabase(Path.Combine(temp.FullName,"manager.db"));
        await db.InitializeAsync(ct);
        var blobs=new BlobStore(Path.Combine(temp.FullName,"blobs"),db);
        var profile=DiscoveredGameProfiles.Isolate(DiscoveredGameProfiles.Load().Single(game=>game.IsMonsterHunterWorld),temp.FullName);
        var scanner=new ModScanner(db,blobs,new HashingService(),profile);
        var root=Directory.CreateDirectory(Path.Combine(temp.FullName,"Installed")).FullName;
        var source=Path.Combine(root,"collection");
        const string armor=@"nativePC\pl\f_equip\pl046_0000\body\mod\body.mod3";
        const string unrelated=@"nativePC\npc\npc002\mod\npc.mod3";
        foreach(var path in new[]{armor,unrelated})
        {
            var file=Path.Combine(source,path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file,path,ct);
        }
        var original=new ModDescriptor("source","source","Original collection",source,sourceEnabled,10);
        await db.UpsertModAsync(original,ct);
        await scanner.CaptureAsync(original,ct);
        var snapshots=new PlannerSnapshotRepository(db);
        var catalog=new CatalogService(db,scanner,root);
        var service=new ArmorOutfitComponentService(db,blobs,catalog,root);
        var snapshot=await snapshots.LoadAsync(ct);
        var component=await service.PrepareAsync(snapshot,original.Id,"pl046_0000",ct);
        Assert.False(component.Enabled);
        Assert.Equal(sourceEnabled,(await db.GetModsAsync(ct)).Single(mod=>mod.Id==original.Id).Enabled);
        var files=(await db.GetModFilesAsync(ct)).Where(file=>file.ModId==component.Id).ToArray();
        Assert.Equal(armor,Assert.Single(files).Path,ignoreCase:true);
        var again=await service.PrepareAsync(await snapshots.LoadAsync(ct),original.Id,"pl046_0000",ct);
        Assert.Equal(component.Id,again.Id);
        Assert.Equal(2,(await db.GetModsAsync(ct)).Count);
        Assert.Contains(component.Id,await db.GetDiscoveryProtectedIdsAsync(ct));
        Assert.DoesNotContain("discovery.pending:"+component.Id,(await db.GetSettingsByPrefixAsync("discovery.pending:",ct)).Keys);
        await File.WriteAllTextAsync(Path.Combine(source,armor),"new captured version",ct);
        await scanner.CaptureAsync(original,ct);
        var changed=await service.PrepareAsync(await snapshots.LoadAsync(ct),original.Id,"pl046_0000",ct);
        Assert.NotEqual(component.Id,changed.Id);
        Assert.False(changed.Enabled);
        Assert.Equal(armor,await File.ReadAllTextAsync(Path.Combine(component.SourcePath,armor),ct));
        var extra=Path.Combine(component.SourcePath,"unowned.txt");
        await File.WriteAllTextAsync(extra,"preserve this unexpected file",ct);
        await Assert.ThrowsAsync<IOException>(()=>service.PrepareAsync(snapshot,original.Id,"pl046_0000",ct));
        Assert.True(File.Exists(extra));
        Assert.Equal(unrelated,await File.ReadAllTextAsync(Path.Combine(source,unrelated),ct));
    }

    public async ValueTask DisposeAsync()
    {
        await using(var connection=await new ManagerDatabase(Path.Combine(temp.FullName,"manager.db")).OpenAsync())
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
        temp.Delete(true);
    }
}
