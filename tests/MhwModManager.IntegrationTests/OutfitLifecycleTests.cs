using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class OutfitLifecycleTests
{
    [Theory]
    [InlineData("mod-manager.requirements.json")]
    [InlineData("mhw-manager.requirements.json")]
    [InlineData("authored-main")]
    public Task Scoped_outfit_keeps_original_requirements_on_later_ordinary_stages(string contract) =>
        IsolatedWpfSession.RunAsync(async (s,ct)=>
        {
            var source=Path.Combine(s.Paths.ModsRoot,"original");
            const string target=@"nativePC\pl\f_equip\pl046_0000\body\mod\body.mod3";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(source,target))!);
            await File.WriteAllTextAsync(Path.Combine(source,target),"outfit",ct);
            var dependencyPath=Directory.CreateDirectory(Path.Combine(s.Paths.ModsRoot,"required-main")).FullName;
            await s.Database.UpsertModAsync(new("main","main","Required main",dependencyPath,true,1),ct);
            await s.Database.UpsertModAsync(new("source","source","Original",source,false,2),ct);
            await s.Scanner.CaptureAsync((await s.Database.GetModsAsync(ct)).Single(mod=>mod.Id=="source"),ct);
            if(contract=="authored-main")
                await s.Database.ExecuteAsync("""
                    INSERT INTO mod_families VALUES('authored:test','Test','now');
                    UPDATE mods SET family_id='authored:test' WHERE id IN ('main','source');
                    INSERT INTO mod_family_members(family_id,mod_id,role) VALUES('authored:test','main','Main'),('authored:test','source','Optional');
                    """,new Dictionary<string,object?>(),ct);
            else await File.WriteAllTextAsync(Path.Combine(source,contract),"{\"mods\":[\"main\"]}",ct);
            var original=(await s.Database.GetModsAsync(ct)).Single(mod=>mod.Id=="source");
            var component=await new ArmorOutfitComponentService(s.Database,s.Blobs,s.Catalog,s.Paths.ModsRoot)
                .PrepareAsync(await s.PlannerSnapshots.LoadAsync(ct),original.Id,"pl046_0000",ct);
            await s.Database.SetEnabledAndPriorityAsync(new Dictionary<string,(bool enabled,int priority)> {[component.Id]=(true,2)},ct);
            var doctor=new DependencyDoctorService(s.Database,s.Paths.Game.GameRoot,s.Paths.Game);
            var valid=await doctor.ScanStageAsync(new HashSet<string>{"main",component.Id},ct);
            Assert.All(valid,status=>Assert.True(status.Ready,string.Join("; ",status.Missing)));
            // Same component remains active while an ordinary stage turns off its required main.
            var invalid=await doctor.ScanStageAsync(new HashSet<string>{component.Id},ct);
            var blocked=Assert.Single(invalid,status=>status.ModId==component.Id);
            Assert.False(blocked.Ready);
            Assert.Contains(blocked.Missing,reason=>reason.Contains("main",StringComparison.OrdinalIgnoreCase));
            Assert.False((await s.Database.GetModsAsync(ct)).Single(mod=>mod.Id=="source").Enabled);
            Assert.False(File.Exists(s.Executor.Destination(target)));
        },DiscoveredGameProfiles.Load().Single(game=>game.IsMonsterHunterWorld));

    [Fact]
    public Task Cached_outfits_are_not_auto_selected_and_cleanup_preserves_source_and_picker() =>
        IsolatedWpfSession.RunAsync(async (s,ct)=>
        {
            const string target=@"nativePC\pl\f_equip\pl046_0000\body\mod\body.mod3";
            var folder=Path.Combine(s.Paths.ModsRoot,"original");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder,target))!);
            await File.WriteAllTextAsync(Path.Combine(folder,target),"same outfit",ct);
            var original=new ModDescriptor("original","original","Original",folder,false,1);
            await s.Database.UpsertModAsync(original,ct);
            await s.Scanner.CaptureAsync(original,ct);
            var component=await new ArmorOutfitComponentService(s.Database,s.Blobs,s.Catalog,s.Paths.ModsRoot)
                .PrepareAsync(await s.PlannerSnapshots.LoadAsync(ct),original.Id,"pl046_0000",ct);
            Assert.DoesNotContain(await s.Database.GetModsAsync(ct),mod=>mod.Id==component.Id);
            Assert.Contains(await s.Database.GetModsAsync(true,ct),mod=>mod.Id==component.Id);
            var automatic=await new AutoPopulateService(s.PlannerSnapshots,s.Planner,
                new DependencyDoctorService(s.Database,s.Paths.Game.GameRoot,s.Paths.Game),s.Paths.Game.GameRoot,s.Paths.Game,s.Blobs,s.Scanner).BuildAsync(ct);
            Assert.False(automatic.State.TryGetValue(component.Id,out var state) && state.Enabled);
            await s.Database.SetEnabledAndPriorityAsync(new Dictionary<string,(bool enabled,int priority)>{[component.Id]=(true,2)},ct);
            var cleanup=new DuplicateCleanupService(s.Database,s.Paths.ModsArchiveRoot);
            Assert.Empty((await cleanup.AnalyzeAsync(ct)).ExactDuplicates);
            Assert.Equal(0,await cleanup.ArchiveSafeAsync(ct));
            Assert.True(Directory.Exists(original.SourcePath));
            Assert.Contains(await s.Database.GetModsAsync(ct),mod=>mod.Id==original.Id);
            Assert.Equal(original.Id,Assert.Single((await s.PresentationReads.GetArmorOptionsAsync(ct))["pl046_0000"]).ModId);
        },DiscoveredGameProfiles.Load().Single(game=>game.IsMonsterHunterWorld));
}
