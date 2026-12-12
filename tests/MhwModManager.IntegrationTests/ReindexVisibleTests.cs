using System.Text.Json;
using System.Globalization;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class ReindexVisibleTests
{
    private static readonly string[] GuardedIds=["ghost","source","component","pending"];
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Saved_resource_or_newer_version_reference_keeps_missing_empty_source_unavailable(bool newerVersion) =>
        IsolatedWpfSession.RunAsync(async (s,ct)=>
        {
            var source=new ModDescriptor("source","source","Referenced source",Path.Combine(s.Paths.ModsRoot,"source"),false,1);
            await s.Database.UpsertModAsync(source,ct);
            if(newerVersion)
            {
                await s.Database.UpsertModAsync(new("old","old","Old",Path.Combine(s.Paths.ModsRoot,"old"),false,1),ct);
                await s.Database.ExecuteAsync("INSERT INTO mod_supersession(older_mod_id,newer_mod_id,confidence_score,reason,created_at) VALUES('old','source',100,'fixture','now')",new Dictionary<string,object?>(),ct);
            }
            else await s.Database.ExecuteAsync("INSERT INTO resource_providers(namespace,mod_id) VALUES('fixture','source')",new Dictionary<string,object?>(),ct);
            var hidden=await s.Catalog.ReconcileMissingEmptySourcesAsync(ct:ct);
            Assert.DoesNotContain(source.Id,hidden);
            Assert.NotEqual("1",await s.Database.GetSettingAsync(MissingEmptySourceVisibility.SettingPrefix+source.Id,ct));
            Assert.Contains(await s.Database.GetModsAsync(ct),mod=>mod.Id==source.Id);
            var unavailable=await s.Catalog.CaptureForDeploymentAsync([source],ct);
            Assert.Equal("capture-source-missing",Assert.Single(unavailable).ReasonCode);
            Assert.Contains(await s.Database.GetModsAsync(true,ct),mod=>mod.Id==source.Id);
        },DiscoveredGameProfiles.Load().Single(game=>game.Id=="wuchang-fallen-feathers"));

    [Theory]
    [InlineData("deleted-empty",true)]
    [InlineData("indexed",false)]
    [InlineData("enabled",false)]
    [InlineData("protected",false)]
    [InlineData("review",false)]
    [InlineData("declared-source",false)]
    [InlineData("provenance",false)]
    [InlineData("present-empty",false)]
    [InlineData("present-file",false)]
    [InlineData("offline-root",false)]
    [InlineData("outside-root",false)]
    public void Only_verified_deleted_empty_shell_is_hidden(string scenario,bool expected)
    {
        var ct=TestContext.Current.CancellationToken;
        var temp=Directory.CreateTempSubdirectory("source-visibility-");
        try
        {
            var root=Path.Combine(temp.FullName,"Installed");
            if(scenario!="offline-root") Directory.CreateDirectory(root);
            var source=Path.Combine(scenario=="outside-root"?temp.FullName:root,"removed");
            if(scenario=="present-empty") Directory.CreateDirectory(source);
            if(scenario=="present-file") File.WriteAllText(source,"present unrelated file");
            var model=new ModDescriptor("shell","shell","Empty source",source,scenario=="enabled",1)
            {
                RequiresLayoutReview=scenario=="review",
                SourceUrl=scenario=="declared-source"?"https://example.invalid/declared-mod":null
                ,ProvenanceScore=scenario=="provenance"?50:0
            };
            var indexed=new HashSet<string>(PathRules.Comparer);
            var protectedIds=new HashSet<string>(PathRules.Comparer);
            if(scenario=="indexed") indexed.Add(model.Id);
            if(scenario=="protected") protectedIds.Add(model.Id);
            var hidden=MissingEmptySourceVisibility.Find([model],indexed,protectedIds,[root],ct);
            Assert.Equal(expected,hidden.Contains(model.Id));
            if(expected)
            {
                Directory.CreateDirectory(source);
                Assert.Empty(MissingEmptySourceVisibility.Find([model],indexed,protectedIds,[root],ct));
            }
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public Task Missing_shell_keeps_history_and_pending_component_custody() =>
        IsolatedWpfSession.RunAsync(async (services,ct)=>
        {
            foreach(var id in GuardedIds)
                await services.Database.UpsertModAsync(new(id,id,id,Path.Combine(services.Paths.ModsRoot,id),false,1),ct);
            await services.Database.SetSettingAsync(ArmorOutfitPreference.ComponentSourcePrefix+"component","source",ct);
            await services.Database.SetSettingAsync("discovery.pending:pending","pending",ct);
            await using(var c=await services.Database.OpenAsync(ct))
            await using(var command=c.CreateCommand())
            {
                command.CommandText="INSERT INTO operations(id,state,description,started_at,state_before_json,state_after_json) VALUES('old','Completed','Existing recovery snapshot',$time,$state,$state)";
                command.Parameters.AddWithValue("$time",DateTimeOffset.UtcNow.ToString("O"));
                command.Parameters.AddWithValue("$state",JsonSerializer.Serialize(new Dictionary<string,object>{{"ghost",new {enabled=false,priority=1}}}));
                await command.ExecuteNonQueryAsync(ct);
            }
            var hidden=await services.Catalog.ReconcileMissingEmptySourcesAsync(ct:ct);
            Assert.Equal("ghost",Assert.Single(hidden));
            Assert.Equal(4,(await services.Database.GetModsAsync(true,ct)).Count);
            Assert.Null(await services.Database.GetSettingAsync(MissingEmptySourceVisibility.SettingPrefix+"component",ct));
            Assert.Null(await services.Database.GetSettingAsync(MissingEmptySourceVisibility.SettingPrefix+"pending",ct));
            await using(var c=await services.Database.OpenAsync(ct))
            await using(var command=c.CreateCommand())
            {
                command.CommandText="SELECT COUNT(*) FROM operations WHERE id='old' AND instr(state_before_json,'ghost')>0";
                Assert.Equal(1L,Convert.ToInt64(await command.ExecuteScalarAsync(ct),CultureInfo.InvariantCulture));
            }
            Directory.CreateDirectory(Path.Combine(services.Paths.ModsRoot,"ghost"));
            Assert.Empty(await services.Catalog.ReconcileMissingEmptySourcesAsync(ct:ct));
            Assert.Equal("0",await services.Database.GetSettingAsync(MissingEmptySourceVisibility.SettingPrefix+"ghost",ct));
        },DiscoveredGameProfiles.Load().Single(game=>game.Id=="wuchang-fallen-feathers"));

    [Fact]
    public Task Visible_rebuild_continues_healthy_sources_and_preserves_pending_and_game_files() =>
        IsolatedWpfSession.RunAsync(async (services,ct)=>
        {
            for(var i=0;i<11;i++)
            {
                var id="package-"+i;
                var folder=Directory.CreateDirectory(Path.Combine(services.Paths.ModsRoot,id)).FullName;
                await File.WriteAllBytesAsync(Path.Combine(folder,id+".pak"),[1,2,3],ct);
                var mod=new ModDescriptor(id,id,id,folder,false,i);
                await services.Database.UpsertModAsync(mod,ct);
                await services.Scanner.CaptureAsync(mod,ct);
                if(i==10) Directory.Delete(folder,true); // Retain its captured inventory for recovery.
            }
            await services.Database.UpsertModAsync(new("ghost","ghost","Deleted empty source",Path.Combine(services.Paths.ModsRoot,"ghost"),false,99),ct);
            var models=await services.Database.GetModsAsync(ct);
            var files=await services.Database.GetModFilesAsync(ct);
            var before=Directory.GetFiles(services.Paths.Game.GameRoot,"*",SearchOption.AllDirectories);
            using var vm=new MainWindowViewModel(services) {BackgroundMetadataRefreshEnabled=false};
            foreach(var family in LogicalModFamilies.Build(models,files,services.Paths.Game))
                vm.Mods.Add(new ModRowViewModel(family,()=>{}));
            vm.Mods.Single(row=>row.Members.Any(mod=>mod.Id=="package-0")).StagedEnabled=true;
            await vm.RebuildModInfoCommand.ExecuteAsync(null);
            Assert.Contains("Indexed 10 package(s); 1 unavailable; 1 empty",vm.RebuildModInfoFeedback);
            Assert.Equal(vm.RebuildModInfoFeedback,vm.FooterText);
            Assert.True(vm.Mods.Single(row=>row.Members.Any(mod=>mod.Id=="package-0")).HasStagedChanges);
            Assert.Equal(12,(await services.Database.GetModsAsync(true,ct)).Count);
            Assert.DoesNotContain(vm.Mods,row=>row.Members.Any(mod=>mod.Id=="ghost"));
            Assert.DoesNotContain(await services.Database.GetModsAsync(ct),mod=>mod.Id=="ghost");
            Assert.Contains(vm.Mods,row=>row.Members.Any(mod=>mod.Id=="package-10"));
            Assert.Equal("1",await services.Database.GetSettingAsync(MissingEmptySourceVisibility.SettingPrefix+"ghost",ct));
            Assert.All(await services.Database.GetModsAsync(true,ct),mod=>Assert.False(mod.Enabled));
            Assert.Equal(before,Directory.GetFiles(services.Paths.Game.GameRoot,"*",SearchOption.AllDirectories));
        },DiscoveredGameProfiles.Load().Single(game=>game.Id=="wuchang-fallen-feathers"));
}
