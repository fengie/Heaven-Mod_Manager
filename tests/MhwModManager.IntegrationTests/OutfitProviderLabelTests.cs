using MhwModManager.Core;
using MhwModManager.Storage;
using MhwModManager.Testing;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class OutfitProviderLabelTests
{
    [Fact]
    public async Task Equal_size_manual_captures_stay_distinct_and_custom_labels_survive()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixtures = new FixtureDatabases();
        var root = Directory.CreateTempSubdirectory("mhw-outfit-label-").FullName;
        try
        {
            var db = await fixtures.CreateAsync(Path.Combine(root,"manager.db"),ct);
            const string custom = "Imported Manual Install - custom";
            foreach (var id in new[]{"a","b","c"})
            {
                var name = id=="c" ? custom : "Imported Manual Install 2026-09-29 110911";
                await db.UpsertModAsync(new(id,id,name,Path.Combine(root,id),false,10),ct);
                await db.ReplaceModFilesAsync(id,[new ModFileDescriptor(id,
                    @"nativePC\pl\f_equip\pl014_0000\body\mod\body.mod3",new string(id[0],64),
                    null,1,DateTimeOffset.UtcNow,FileClass.Structural)],ct);
            }
            var reads=new PresentationReadRepository(db);
            var labels=(await reads.GetArmorOptionsAsync(ct))["pl014_0000"].ToDictionary(x=>x.ModId,x=>x.DisplayName);
            Assert.Equal(custom,labels["c"]);
            Assert.Equal("pl014_0000 (manual) · 1 file · #1",labels["a"]);
            Assert.Equal("pl014_0000 (manual) · 1 file · #2",labels["b"]);
        }
        finally { await fixtures.DeleteFixtureAsync(root); }
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("different")]
    [InlineData("partial")]
    [InlineData("ambiguous")]
    [InlineData("split")]
    public async Task Manual_capture_names_and_active_providers_are_model_specific(string scenario)
    {
        var ct = TestContext.Current.CancellationToken;
        var fixtures = new FixtureDatabases();
        var root = Directory.CreateTempSubdirectory("mhw-outfit-label-").FullName;
        try
        {
            var db = await fixtures.CreateAsync(Path.Combine(root,"manager.db"),ct);
            const string model = "pl014_0000";
            const string manual = "Imported Manual Install 2026-09-29 110911";
            const string body = @"nativePC\pl\f_equip\pl014_0000\body\mod\body.mod3";
            const string head = @"nativePC\pl\f_equip\pl014_0000\helm\mod\helm.tex";
            const string other = @"nativePC\pl\f_equip\pl046_0000\body\mod\body.mod3";
            string[] ids = scenario=="ambiguous" ? ["capture","named","another"] : ["capture","named"];
            foreach (var id in ids)
            {
                string[] paths = id=="capture" ? [body,head,other] :
                    scenario=="partial" ? [body] : [body,head];
                var name = id=="capture" ? manual : id=="named" ? "Zinc" : "Other";
                await db.UpsertModAsync(new(id,id,name,Path.Combine(root,id),id!="capture",10),ct);
                await db.ReplaceModFilesAsync(id,paths.Select(p=>new ModFileDescriptor(id,p,
                    new string(scenario=="different" && id=="named" && p==head?'b':'a',64),
                    null,1,DateTimeOffset.UtcNow,FileClass.Structural)).ToArray(),ct);
            }
            await using (var connection=await db.OpenAsync(ct))
            await using (var cmd=connection.CreateCommand())
            {
                cmd.CommandText="""
                    INSERT INTO armor_catalog VALUES(15,'Chainmail','pl014_0000'),(39,'Chainmail','pl014_0000'),
                        (40,'Chainmail','pl014_0000'),(315,'Chain','pl014_0000'),(46,'Teostra','pl046_0000');
                    INSERT INTO deployment_manifest(path,provider_mod_id,deployed_at)
                    SELECT path,CASE WHEN $split AND path=$head THEN 'capture' ELSE mod_id END,'2026-09-29'
                    FROM mod_files WHERE mod_id='named';
                    """;
                cmd.Parameters.AddWithValue("$split",scenario=="split");
                cmd.Parameters.AddWithValue("$head",head);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            var reads=new PresentationReadRepository(db);
            var options=await reads.GetArmorOptionsAsync(ct);
            var captured=Assert.Single(options[model],o=>o.ModId=="capture");
            Assert.Equal(scenario is "exact" or "split" ? "Zinc (manual copy)" : "Chainmail (manual)",captured.DisplayName);
            Assert.Equal("Teostra (manual)",Assert.Single(options["pl046_0000"]).DisplayName);
            Assert.Equal(ids.Length,options[model].Count());
            var coverage=await reads.GetOutfitCoverageAsync(ct);
            var row=Assert.Single(coverage,x=>x.Armor=="Chainmail");
            Assert.Single(coverage,x=>x.Armor=="Chain");
            Assert.Equal(scenario=="split" ? "Zinc, Zinc (manual copy)" : "Zinc",row.Providers);
            Assert.Equal(manual,Assert.Single(await db.GetModsAsync(ct),x=>x.Id=="capture").DisplayName);
        }
        finally { await fixtures.DeleteFixtureAsync(root); }
    }
}
