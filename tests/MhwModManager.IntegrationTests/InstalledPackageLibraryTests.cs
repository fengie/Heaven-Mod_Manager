using System.Security.Cryptography;
using System.Text.Json;
using System.Reflection;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class InstalledPackageLibraryTests
{
    [Fact]
    public Task ReturningDuringInitialScanQueuesOneRefreshInsteadOfDroppingTheChange() =>
        IsolatedWpfSession.RunAsync((services, _) =>
        {
            using var vm = new MainWindowViewModel(services);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var running = typeof(MainWindowViewModel).GetField("localInventoryScan", flags)!;
            var queued = typeof(MainWindowViewModel).GetField("localInventoryChanged", flags)!;
            vm.RefreshAfterReturningToManager();
            Assert.Null(running.GetValue(vm));
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            running.SetValue(vm, pending.Task);
            Assert.True(vm.CheckingDiscoveredLibrary);
            vm.RefreshAfterReturningToManager();
            vm.RefreshAfterReturningToManager();
            Assert.Same(pending.Task, running.GetValue(vm));
            pending.SetResult();
            Assert.True((bool)queued.GetValue(vm)!);
            return Task.CompletedTask;
        });

    [Fact]
    public Task ReturningToManagerRefreshesManualOutfitsWithoutChangingStagedChoices() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var game = services.Paths.Game;
            var mod = new ModDescriptor("pending","Pending","Pending",services.Paths.ModsRoot,false,7);
            await services.Database.UpsertModAsync(mod,ct);
            using var vm = new MainWindowViewModel(services);
            var row = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => { });
            vm.Mods.Add(row);
            row.StagedEnabled = true;
            var stage = row.ExpandStage().ToArray();
            // Seed only the disposable current game, never the host's installation registry.
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var scan = typeof(MainWindowViewModel).GetMethod("ScanLocalModInventoryAsync",flags)!;
            var running = typeof(MainWindowViewModel).GetField("localInventoryScan",flags)!;
            var initial = (Task)scan.Invoke(vm,[true,ct])!;
            running.SetValue(vm,initial);
            await initial;
            var folder = Directory.CreateDirectory(Path.Combine(game.GameRoot,
                "SB/Content/Paks/~mods/CustomNanosuitSystem/Cosmetics/Collection"));
            var path = Path.Combine(folder.FullName,"manual.dekcns.json");
            await VerifyReturn(present:true);
            await VerifyReturn(present:false);
            async Task VerifyReturn(bool present)
            {
                if (present)
                    File.WriteAllText(path,"""[{"UniqueFitID":"Blue","DisplayName":"Sky","OutfitPaths":["x"]}]""");
                else File.Delete(path);
                vm.RefreshAfterReturningToManager();
                await ((Task)running.GetValue(vm)!).WaitAsync(ct);
                var external = vm.LibraryView.OfType<ExternalLibraryReference>().Where(x=>x.IsExternalInstall);
                if (present) Assert.Equal("On disk",Assert.Single(external).InventoryBadge);
                else Assert.Empty(external);
                Assert.Same(row,Assert.Single(vm.Mods));
                Assert.True(row.HasStagedChanges);
                Assert.Equal(stage,row.ExpandStage().ToArray());
                Assert.False(Assert.Single(await services.Database.GetModsAsync(ct)).Enabled);
            }
        }, GameProfile.Generic("stellar-blade","Stellar Blade",Path.GetTempPath(),"Game.exe",
            "SB/Content/Paks","unreal-paks"));

    [Fact]
    public void ManualCnsDropShowsEachRecordThenForgetsRemovedFiles()
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory();
        try
        {
            var game = GameProfile.Generic("stellar-blade","Stellar Blade",home.FullName,"Game.exe","SB/Content/Paks","unreal-paks");
            var folder = home.CreateSubdirectory("SB/Content/Paks/~mods/CustomNanosuitSystem/Cosmetics/Collection");
            var path = Path.Combine(folder.FullName,"pack.dekcns.json");
            const string json = """[{"UniqueFitID":"Blue","DisplayName":"Sky","OutfitPaths":["x"]},{"UniqueFitID":"Red","DisplayName":"Rose","OutfitPaths":["y"]}]""";
            File.WriteAllText(path,json);
            File.WriteAllText(Path.Combine(home.FullName,"ignored.dekcns.json"),json);
            var scan = LocalModInventory.RefreshCurrentInstallation([],game,ct);
            var empty = new HashSet<string>(PathRules.Comparer);
            var rows = LocalModInventory.InstalledPackages(scan,game,empty,ct);
            Assert.Equal("Rose|Sky",string.Join("|",rows.Select(r=>r.DisplayName).Order()));
            Assert.All(rows,r=>Assert.Equal("On disk",r.InventoryBadge));
            var second = Path.Combine(folder.FullName,"duplicate.dekcns.json");
            File.WriteAllText(second,json);
            var duplicateScan = LocalModInventory.RefreshCurrentInstallation(scan,game,ct);
            var duplicates = LocalModInventory.InstalledPackages(duplicateScan,game,empty,ct);
            Assert.Equal(2,duplicates.Count);
            Assert.All(duplicates,r=>{ Assert.False(r.IsExternalInstall); Assert.Contains("Review",r.OwnerLabel); });
            var mixed = LocalModInventory.InstalledPackages(duplicateScan,game,new HashSet<string>([path],PathRules.Comparer),ct);
            Assert.Equal(2,mixed.Count);
            Assert.All(mixed,r=>{ Assert.Contains("managed CNS",r.OwnerLabel); Assert.Equal(second,Assert.Single(r.Locations)); });
            File.Delete(second);
            Assert.Empty(LocalModInventory.InstalledPackages(scan,game,new HashSet<string>([path],PathRules.Comparer),ct));
            File.WriteAllText(path,"[]");
            Assert.Contains("Review",Assert.Single(LocalModInventory.InstalledPackages(scan,game,empty,ct)).OwnerLabel);
            File.Delete(path);
            Assert.Empty(LocalModInventory.InstalledPackages(LocalModInventory.RefreshCurrentInstallation(scan,game,ct),game,empty,ct));
        }
        finally { home.Delete(true); }
    }

    [Fact]
    public Task ReplacedFileIsNotHiddenByOldManifest() => IsolatedWpfSession.RunAsync(async (services,ct) =>
    {
        const string key = @"root\reframework\autorun\external.lua";
        var path = services.Executor.Destination(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,"first");
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        await using (var connection = await services.Database.OpenAsync(ct))
        {
            using var command = connection.CreateCommand();
            command.CommandText="INSERT INTO deployment_manifest(path,provider_mod_id,expected_live_sha256,deployed_at) VALUES($path,'old',$hash,datetime('now'))";
            command.Parameters.AddWithValue("$path",key);
            command.Parameters.AddWithValue("$hash",hash);
            await command.ExecuteNonQueryAsync(ct);
        }
        var scan = LocalModInventory.RefreshCurrentInstallation([],services.Paths.Game,ct);
        Assert.Contains(path,await services.Adoption.RepresentedInventoryPathsAsync(scan,[],services.Executor.Destination,ct));
        File.WriteAllText(path,"other");
        var changed = await services.Adoption.RepresentedInventoryPathsAsync(scan,[],services.Executor.Destination,ct);
        Assert.DoesNotContain(path,changed);
        var row = Assert.Single(LocalModInventory.InstalledPackages(scan,services.Paths.Game,changed,ct),r=>r.Locations.Contains(path));
        Assert.Contains("On disk",row.OwnerLabel);
        Assert.Equal("other",File.ReadAllText(path));
    });

    [Fact]
    public void DiscoveryGroupsOwnedAndPreviousLocationsAndExcludesUnprovenPackages()
    {
        var ct = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var root = Path.Combine(temp.FullName,"Steam","steamapps","common","Sample");
            var previous = Path.Combine(temp.FullName,"former");
            var steam = Path.Combine(temp.FullName,"OtherSteam");
            var guessed = Path.Combine(steam,"steamapps","common","Sample");
            var profile = GameProfile.Generic("sample","Sample",root,"Project/Binaries/Win64/Sample.exe","Project/Content/Paks","unreal-paks","123");
            string Put(string install,string path,string bytes = "test")
            {
                var file=Path.GetFullPath(Path.Combine(install,path));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file,bytes);
                return file;
            }
            const string mount = "Project/Content/Paks/";
            var first=Put(root,mount+"~mods/Outfit.pak");
            var toc=Put(root,mount+"~mods/Outfit.utoc");
            Put(root,mount+"~mods/Outfit.ucas");
            Put(previous,mount+"~mods/Outfit.pak");
            Put(guessed,mount+"~mods/Guessed.pak");
            Put(root,mount+"Stock.pak");
            Put(root,mount+"~mods/Incomplete.pak");
            Put(root,mount+"~mods/Incomplete.ucas");
            Put(root,"Mods/Sound/mod.json","{\"name\":\"Quiet sounds\"}");
            Put(root,"Mods/Sound/Sound.lua");
            Put(root,"Mods/Invalid/mod.json","broken");
            Put(root,"Mods/Invalid/Helper.dll");
            Put(root,"UE4SS/Mods/Actual/Scripts/main.lua");
            Put(root,"UE4SS/Mods/Actual/dlls/main.dll");
            Put(root,"Wrapper/Project/Binaries/Win64/bitfix/sig.lua");
            Put(root,"Wrapper/Project/Binaries/Win64/dsound.dll");
            Put(root,"reframework/autorun/Weather.lua");
            var runtime=Put(root,"Project/Binaries/Win64/nvngx_dlssnr.dll");
            var ini=Put(root,"Project/Binaries/Win64/settings.ini","user edit");
            var addon=Put(root,"Project/Binaries/Win64/renodx-dlss.addon64");
            var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(addon)));
            using (var large = File.OpenWrite(runtime)) large.SetLength(9*1024*1024);
            string Receipt(string[] dests) => JsonSerializer.Serialize(new{product="DLSS Nexus",status="Complete",files=dests.Select(path=>new{destination=path,installedHash=hash})});
            Put(root,"DLSS-Nexus-Backups/now/installation.json",Receipt([runtime,addon,ini]));
            Put(root,"DLSS-Nexus-Backups/stale/installation.json",Receipt([runtime,Path.Combine(root,"absent.dll")]));
            Put(root,"DLSS-Nexus-Backups/escape/installation.json",Receipt([runtime,Put(temp.FullName,"other.dll")]));
            var inventory = LocalModInventory.Scan([profile],[steam],[],new Dictionary<string,string[]>{{profile.Id,[previous]}},ct);
            var pair = Assert.Single(inventory,r=>r.Name=="sig.lua");
            Assert.Equal(InstalledEvidenceKind.LoaderPair,pair.FileEvidence);
            Assert.True(File.Exists(Path.Combine(Directory.GetParent(Path.GetDirectoryName(pair.Location)!)!.FullName,"dsound.dll")));
            var none=new HashSet<string>(PathRules.Comparer);
            var all=LocalModInventory.InstalledPackages(inventory,profile,none,ct);
            Assert.Equal("Actual|Bitfix loader|DLSS Nexus|Outfit|Outfit|Quiet sounds|Weather",string.Join("|",all.Select(r=>r.DisplayName).Order(StringComparer.Ordinal)));
            var outfits=all.Where(r=>r.DisplayName=="Outfit").ToArray();
            Assert.Equal(2,outfits.Length);
            Assert.NotEqual(outfits[0].ItemId,outfits[1].ItemId);
            Assert.Equal(3,Assert.Single(outfits,r=>!r.OwnerLabel.Contains("Previous",StringComparison.Ordinal)).Locations.Count);
            Assert.Equal(2,Assert.Single(all,r=>r.DisplayName=="Quiet sounds").Locations.Count);
            Assert.Equal(2,Assert.Single(all,r=>r.DisplayName=="Actual").Locations.Count);
            Assert.Contains("source location",Assert.Single(all,r=>r.DisplayName=="Bitfix loader").OwnerLabel);
            Assert.Single(Assert.Single(all,r=>r.DisplayName=="DLSS Nexus").Locations);
            Assert.Contains(all,r=>r.DisplayName=="Weather");
            var partial=LocalModInventory.InstalledPackages(inventory,profile,new HashSet<string>([toc],PathRules.Comparer),ct);
            Assert.Equal(2,Assert.Single(partial,r=>r.OwnerLabel.Contains("partially managed",StringComparison.Ordinal)).Locations.Count);
            var owned=outfits.Single(r=>r.Locations.Contains(first)).Locations.ToHashSet(PathRules.Comparer);
            Assert.DoesNotContain(LocalModInventory.InstalledPackages(inventory,profile,owned,ct),r=>r.Locations.Contains(first));
            Assert.Equal("user edit",File.ReadAllText(ini));
        }
        finally {temp.Delete(true);}
    }

    [Fact]
    public Task CopiedLoaderRequiresBothExactMembersAndRetainsDisabledOwner() => IsolatedWpfSession.RunAsync(async (services,ct) =>
    {
        string Pair(string root)
        {
            var runtime = Directory.CreateDirectory(Path.Combine(root,"Project","Binaries","Win64")).FullName;
            var bitfix = Directory.CreateDirectory(Path.Combine(runtime,"bitfix")).FullName;
            File.WriteAllText(Path.Combine(bitfix,"sig.lua"),"original");
            var dll = Path.Combine(runtime,"dsound.dll");
            File.WriteAllText(dll,"matching");
            return dll;
        }
        var live = Pair(Path.Combine(services.Paths.GameRoot,"wrapped"));
        var source = Path.Combine(services.Paths.ToolRoot,"owned");
        var owned = Pair(source);
        var mod = new ModDescriptor("managed","Loader","My loader",source,false,7);
        await services.Database.UpsertModAsync(mod,ct);
        var observed = LocalModInventory.Scan([services.Paths.Game],[],[],ct:ct);
        var titles = new Dictionary<string,string>(PathRules.Comparer);
        var represented = await services.Adoption.RepresentedInventoryPathsAsync(observed,[mod],services.Executor.Destination,ct,titles);
        Assert.Contains(live,represented);
        Assert.Contains("My loader",titles.Values);
        Assert.Empty(LocalModInventory.InstalledPackages(observed,services.Paths.Game,represented,ct));
        File.WriteAllText(owned,"changed");
        represented = await services.Adoption.RepresentedInventoryPathsAsync(observed,[mod],services.Executor.Destination,ct);
        Assert.DoesNotContain(live,represented);
        Assert.Equal("Bitfix loader",Assert.Single(LocalModInventory.InstalledPackages(observed,services.Paths.Game,represented,ct)).DisplayName);
        Assert.False(Assert.Single(await services.Database.GetModsAsync(ct)).Enabled);
        Assert.Equal("matching",File.ReadAllText(live));
    });
}
