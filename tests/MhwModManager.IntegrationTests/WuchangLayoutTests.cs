using MhwModManager.Automation;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class WuchangLayoutTests
{
    private static GameProfile Game=>DiscoveredGameProfiles.Load().Single(p=>p.Id=="wuchang-fallen-feathers");
    private const string Runtime=@"Project_Plague\Binaries\Win64";

    [Fact]
    public Task Loader_pair_is_explicit_complete_and_reversible() =>
        IsolatedWpfSession.RunAsync(async (s,ct)=>
        {
            var source=Path.Combine(s.Paths.ModsRoot,"loader");
            var win=Path.Combine(source,Runtime);
            Directory.CreateDirectory(Path.Combine(win,"bitfix"));
            var mod=new ModDescriptor("loader","loader","loader",source,false,10);
            await s.Database.UpsertModAsync(mod,ct);
            await File.WriteAllTextAsync(Path.Combine(win,"dsound.dll"),"inert",ct);
            await Assert.ThrowsAsync<InvalidDataException>(()=>s.Scanner.CaptureAsync(mod,ct));
            await File.WriteAllTextAsync(Path.Combine(win,"bitfix","sig.lua"),"inert",ct);
            await File.WriteAllTextAsync(Path.Combine(source,"LICENSE.txt"),"license",ct);
            var extra=Path.Combine(win,"extra.dll");
            await File.WriteAllTextAsync(extra,"extra",ct);
            await Assert.ThrowsAsync<InvalidDataException>(()=>s.Scanner.CaptureAsync(mod,ct));
            File.Delete(extra);
            await Assert.ThrowsAsync<InvalidDataException>(()=>s.Scanner.CaptureForAutoPopulateAsync(mod,ct));
            Assert.Empty(await s.Catalog.CaptureForDeploymentAsync([mod],ct));
            var snapshot=await s.PlannerSnapshots.LoadAsync(ct);
            var plan=s.Planner.Build(snapshot with { Mods=[mod with {Enabled=true}] });
            Assert.False(plan.IsBlocked,string.Join(",",plan.Conflicts.Select(c=>c.ReasonCode)));
            Assert.Equal(2,plan.Changes.Count);
            var target=Path.Combine(s.Paths.Game.GameRoot,Runtime);
            Assert.True((await s.Executor.ApplyAsync(plan,"inert loader",ct:ct)).Success);
            Assert.Equal("inert",await File.ReadAllTextAsync(Path.Combine(target,"dsound.dll"),ct));
            Assert.Equal("inert",await File.ReadAllTextAsync(Path.Combine(target,"bitfix","sig.lua"),ct));
            Assert.True((await s.Executor.UndoLastAsync(ct)).Success);
            Assert.False(File.Exists(Path.Combine(target,"dsound.dll")));
            Assert.False(File.Exists(Path.Combine(target,"bitfix","sig.lua")));
        },Game);

    [Fact]
    public Task Real_reviewed_folders_refresh_select_and_apply_without_activating_addons() =>
        IsolatedWpfSession.RunAsync(async (s,ct)=>
        {
            var root=Environment.GetEnvironmentVariable("WUCHANG_DISPOSABLE_SOURCE");
            Assert.SkipWhen(string.IsNullOrWhiteSpace(root),"Private WUCHANG sample absent.");
            var home=s.Paths.ModsRoot;
            var game=s.Paths.Game;
            var installed=GameModStorage.Resolve(home,game).InstalledRoot;
            var intake=new GameModIntakeService(home,Path.Combine(home,"State"),()=>[game]);
            var catalog=new CatalogService(s.Database,s.Scanner,installed,inspectShelf:(folder,token)=>intake.InspectManagedShelf(folder,game,token));
            foreach(var src in SafeRecursiveTraversal.Snapshot(root!,64,ct).Files)
            {
                var target=Path.Combine(installed,Path.GetRelativePath(root!,src));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(src,target);
            }
            // A mixed shelf forces the ordinary reviewed-source reconciliation path.
            var sibling=Path.Combine(installed,"~mods","unrelated","fixture.pak");
            Directory.CreateDirectory(Path.GetDirectoryName(sibling)!);
            await File.WriteAllTextAsync(sibling,"fixture",ct);
            foreach(var name in (string[])["imperial","cleric","loader"])
            {
                var folder=Path.Combine(installed,name);
                await s.Database.UpsertModAsync(new(name,name,name,folder,false,10),ct);
                if(name!="loader")await s.Database.SetShelfEntriesAsync(folder,[(name,"review",null)],ct);
            }
            foreach(var name in (string[])["imperial","cleric"])
            {
                var folder=Path.Combine(installed,"~mods",name);
                await s.Database.UpsertModAsync(new("shelf-"+name,name,name,folder,false,10),ct);
            }
            var shelf=Path.Combine(installed,"~mods");
            await s.Database.SetShelfEntriesAsync(shelf,[("shelf-imperial","review",null),("shelf-cleric","review",null)],ct);
            await catalog.RefreshFoldersAsync(ct);
            await catalog.RefreshFoldersAsync(ct);
            var mods=await s.Database.GetModsAsync(ct);
            var roles=await s.Database.ReadShelfEntriesAsync(ct);
            Assert.True(!mods.Any(m=>m.Id.StartsWith("shelf-",StringComparison.Ordinal)),string.Join(" ",mods.Select(m=>m.DisplayName+"="+m.FamilyRole+"|"+roles[shelf].FirstOrDefault(r=>r.Id==m.Id).Role)));
            Assert.Equal(2,mods.Count(m=>m.FamilyRole=="Main"));
            Assert.Equal(3,mods.Count(m=>m.FamilyRole=="Optional"));
            Assert.All(mods,m=>Assert.False(m.Enabled));
            var picked=mods.Where(m=>m.FamilyRole=="Main" || m.FamilyRole=="Optional" || m.Id=="loader").ToArray();
            var blocked=await s.Catalog.CaptureForDeploymentAsync(picked,ct);
            Assert.True(blocked.Count==0,string.Join("; ",blocked.Select(b=>b.Detail)));
            var snapshot=await s.PlannerSnapshots.LoadAsync(ct);
            using var vm=new MainWindowViewModel(s){BackgroundMetadataRefreshEnabled=false,ConfirmBeforeApply=false};
            foreach(var family in LogicalModFamilies.Build(snapshot.Mods,snapshot.Files,s.Paths.Game))
                vm.Mods.Add(new ModRowViewModel(family,()=>{}));
            var armor=vm.Mods.Single(m=>m.Members.Any(member=>member.Id=="imperial"));
            Assert.True(armor.CanStage);
            Assert.Equal(3,armor.MemberCount);
            vm.SelectAllVisibleCommand.Execute(null);
            Assert.True(armor.BulkSelected);
            await vm.EnableSelectedCommand.ExecuteAsync(null);
            Assert.True(armor.StagedEnabled);
            Assert.Equal(1,armor.StagedEnabledMembers);
            var chosen=vm.Mods.SelectMany(m=>m.StagedChanges()).Where(p=>p.Value.enabled).Select(p=>p.Key).ToHashSet();
            Assert.Contains("loader",chosen);
            Assert.Contains("imperial",chosen);
            Assert.Contains("cleric",chosen);
            var plan=s.Planner.Build(snapshot with {Mods=snapshot.Mods.Select(m=>m with {Enabled=chosen.Contains(m.Id)}).ToArray()});
            Assert.False(plan.IsBlocked,string.Join(",",plan.Conflicts.Where(c=>c.Blocking).Select(c=>c.ReasonCode)));
            Assert.Equal(5,plan.Changes.Count);
            Assert.True((await s.Executor.ApplyAsync(plan,"private smoke",ct:ct)).Success);
            foreach(var file in snapshot.Files.Where(f=>chosen.Contains(f.ModId)))
            {
                await using var stream=File.OpenRead(s.Executor.Destination(file.Path));
                Assert.True(Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(stream,ct))==file.BlobSha256);
            }
            Assert.True((await s.Executor.UndoLastAsync(ct)).Success);
            Assert.All(plan.Changes,c=>Assert.False(File.Exists(s.Executor.Destination(c.Path))));
            foreach(var addon in armor.Members.Where(m=>m.FamilyRole=="Optional"))
            {
                armor.SetMemberEnabled(addon.Id,true);
                Assert.Equal(2,armor.StagedEnabledMembers);
                var layer=s.Planner.Build(snapshot with { Mods=snapshot.Mods.Select(m=>m with
                    {Enabled=m.Id==addon.Id || m.Id=="imperial"}).ToArray() });
                Assert.False(layer.IsBlocked);
                Assert.Equal(2,layer.Changes.Count);
                Assert.True((await s.Executor.ApplyAsync(layer,"private addon",ct:ct)).Success);
                Assert.True((await s.Executor.UndoLastAsync(ct)).Success);
                armor.SetMemberEnabled(addon.Id,false);
            }
            armor.DiscardStaged();
            Assert.False(armor.HasStagedChanges);
        },Game);
}
