using Microsoft.Data.Sqlite;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class AuthoredFamilyCatalogTests
{
    [Theory]
    [InlineData(false, "Use this add-on together with the main files.", true)]
    [InlineData(true, "Use this add-on together with the main files to activate it.", true)]
    [InlineData(false, "Use this add-on together with the main files. Do not use this add-on together with the main files.", false)]
    [InlineData(true, "The add-on and main files were updated together.", false)]
    public async Task ExplicitAuthorDependenciesKeepOneMainAndOneOptionalTogether(
        bool zip, string instructions, bool expectedFamily)
    {
        var ct = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("family-documented-dependency-");
        try
        {
            // The author note supplies the relationship. All paths and payload bytes are synthetic.
            var game = DiscoveredGameProfiles.Isolate(DiscoveredGameProfiles.Load().Single(
                profile => profile.Id == "wuchang-fallen-feathers"), temp.FullName);
            var collection = Directory.CreateDirectory(Path.Combine(temp.FullName, "Collection")).FullName;
            var family = Directory.CreateDirectory(Path.Combine(collection, "Fixture outfit")).FullName;
            const string main = "Main File/GameRoot/outfit.pak";
            const string optional = "Optional File - Trim/GameRoot/outfit.pak";
            foreach (var relative in new[] { main, optional })
            {
                var file = Path.Combine(family, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllTextAsync(file, relative, ct);
            }
            await File.WriteAllTextAsync(Path.Combine(family, "README.txt"), instructions, ct);
            await File.WriteAllTextAsync(Path.Combine(family, "mod-intake.json"),
                """{"gameId":"wuchang-fallen-feathers"}""", ct);

            var input = collection;
            if (zip)
            {
                input = Path.Combine(collection, "Fixture outfit.zip");
                System.IO.Compression.ZipFile.CreateFromDirectory(family, input);
            }
            var manager = Path.Combine(temp.FullName, "Manager");
            var service = new GameModIntakeService(manager, Path.Combine(manager, "State"), () => [game]);
            var report = await service.ImportPathAsync(input, ct);
            Assert.Equal(expectedFamily ? 1 : 0, report.Routed);
            Assert.Equal(expectedFamily ? 0 : 1, report.NeedsReview);
            Assert.Equal(main, await File.ReadAllTextAsync(Path.Combine(family, main), ct));
            Assert.Equal(optional, await File.ReadAllTextAsync(Path.Combine(family, optional), ct));
            if (expectedFamily)
            {
                var published = Assert.Single(Directory.GetDirectories(GameModStorage.Resolve(manager, game).InboxRoot));
                var parts = AuthoredPackageFamily.Read(published, game, ct);
                Assert.Collection(parts,
                    part => Assert.Equal(("Main File", "Main"), (part.Label, part.Role)),
                    part => Assert.Equal(("Optional File - Trim", "Optional"), (part.Label, part.Role)));
            }
        }
        finally { temp.Delete(true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NormalPickerKeepsBothDocumentedAlternativesTogetherForTheIdentifiedGame(bool zip)
    {
        var ct = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("family-picker-");
        try
        {
            var games = DiscoveredGameProfiles.Load().Select(profile=>DiscoveredGameProfiles.Isolate(profile,temp.FullName)).ToArray();
            var owner = games.First(profile=>profile.AdapterId=="unreal-paks");
            var manager=Path.Combine(temp.FullName,"Manager");
            var root=Directory.CreateDirectory(Path.Combine(temp.FullName,owner.Id + " Traveller Outfit")).FullName;
            foreach(var label in new[]{"WITH_Cape","NO_Cape"})
            {
                var folder=Directory.CreateDirectory(Path.Combine(root,label)).FullName;
                foreach(var extension in new[]{".pak",".utoc",".ucas"})
                    await File.WriteAllTextAsync(Path.Combine(folder,"outfit"+extension),label,ct);
            }
            await File.WriteAllTextAsync(Path.Combine(root,"outfit_readme.txt"),"Includes a cape version and another without it. Choose only one.",ct);
            var input=root;
            if(zip)
            {
                input=root+".zip";
                System.IO.Compression.ZipFile.CreateFromDirectory(root,input);
            }
            var intake=new GameModIntakeService(manager,Path.Combine(manager,"State"),()=>games);
            var result=await intake.ImportPathAsync(input,ct);
            var routed=Assert.Single(result.Items);
            Assert.Equal(GameModIntakeStatus.Routed,routed.Status);
            Assert.Equal(owner.Id,routed.GameId);
            var published=Assert.Single(Directory.EnumerateDirectories(GameModStorage.Resolve(manager,owner).InboxRoot));
            Assert.Equal(7,Directory.GetFiles(published,"*",SearchOption.AllDirectories).Length);
            Assert.Equal(1,(await intake.ImportPathAsync(input,ct)).AlreadyPresent);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task ReferencedNoteTitleCannotEstablishUnrealAlternativeChoices()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("family-title-contrast-");
        try
        {
            var game = DiscoveredGameProfiles.Load().First(profile => profile.AdapterId == "unreal-paks");
            foreach (var label in new[] { "WITH_Cape", "NO_Cape" })
            {
                var folder = root.CreateSubdirectory(label);
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, "outfit.pak"), label, ct);
            }
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "Do not choose one.txt"),
                "title says it all", ct);
            Assert.Empty(AuthoredPackageFamily.Read(root.FullName, game, ct));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task NestedChoicesShareTheirExistingShelfOwnershipAcrossRefreshes()
    {
        var ct=TestContext.Current.CancellationToken;
        var temp=Directory.CreateTempSubdirectory("family-nested-");
        var db=new ManagerDatabase(Path.Combine(temp.FullName,"manager.db"));
        try
        {
            await db.InitializeAsync(ct);
            var game=DiscoveredGameProfiles.Isolate(DiscoveredGameProfiles.Load().First(p=>p.AdapterId=="unreal-paks"),temp.FullName);
            var installed=Path.Combine(temp.FullName,"Installed");
            var shelf=Path.Combine(installed,"Various outfits");
            var family=Directory.CreateDirectory(Path.Combine(shelf,"Traveller")).FullName;
            await File.WriteAllTextAsync(Path.Combine(family,"README.txt"),"Choose one option only.",ct);
            foreach(var label in new[]{"NO_Cape","WITH_Cape"})
                await File.WriteAllTextAsync(Path.Combine(Directory.CreateDirectory(Path.Combine(family,label)).FullName,"costume.pak"),label,ct);
            var other=Directory.CreateDirectory(Path.Combine(shelf,"Another outfit")).FullName;
            await File.WriteAllTextAsync(Path.Combine(other,"other.pak"),"other",ct);
            await db.UpsertModAsync(new("legacy","Traveller","Traveller",family,false,1),ct);
            await db.SetShelfEntriesAsync(family,[("legacy","wrapper",null)],ct);
            var scanner=new ModScanner(db,new BlobStore(Path.Combine(temp.FullName,"blobs"),db),new HashingService(),game);
            var catalog=new CatalogService(db,scanner,installed,inspectShelf:(_,_)=>new([new(family,true),new(other,false)],true));
            await catalog.RefreshFoldersAsync(ct);
            await catalog.RefreshFoldersAsync(ct);
            Assert.Equal(3,(await db.GetModsAsync(ct)).Count);
            Assert.Contains((await db.ReadShelfEntriesAsync(ct))[shelf],item=>item.Id=="legacy" && item.Role=="wrapper");
        }
        finally
        {
            await using(var connection=await db.OpenAsync(CancellationToken.None)) SqliteConnection.ClearPool(connection);
            temp.Delete(true);
        }
    }

    [Theory]
    [InlineData("new-catalog")]
    [InlineData("legacy-members")]
    [InlineData("legacy-rule")]
    public async Task Verified_main_requirement_survives_removing_main_and_conflict_rule(string mode)
    {
        var ct = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("authored-prerequisite-");
        var db = new ManagerDatabase(Path.Combine(temp.FullName, "state.db"));
        try
        {
            await db.InitializeAsync(ct);
            var game = DiscoveredGameProfiles.Isolate(DiscoveredGameProfiles.Load().First(p => p.IsMonsterHunterWorld),
                temp.FullName);
            var installed = Directory.CreateDirectory(Path.Combine(temp.FullName, "Installed")).FullName;
            var package = Directory.CreateDirectory(Path.Combine(installed, "Verified overlay family")).FullName;
            var mainFile = Path.Combine(Directory.CreateDirectory(Path.Combine(package, "Main File", "nativePC", "npc")).FullName, "body.mod3");
            var optionalFile = Path.Combine(Directory.CreateDirectory(Path.Combine(package, "Optional File", "nativePC", "npc")).FullName, "body.mod3");
            await File.WriteAllTextAsync(mainFile, "main bytes", ct);
            await File.WriteAllTextAsync(optionalFile, "optional bytes", ct);
            await File.WriteAllTextAsync(Path.Combine(package, "README.txt"), "Main file required.", ct);

            var blobs = new BlobStore(Path.Combine(temp.FullName, "blobs"), db);
            var scanner = new ModScanner(db, blobs, new HashingService(), game);
            var catalog = new CatalogService(db, scanner, installed);
            await catalog.RefreshFoldersAsync(ct);
            var rows = await db.GetModsAsync(ct);
            var main = Assert.Single(rows, mod => mod.FamilyRole == "Main");
            var optional = Assert.Single(rows, mod => mod.FamilyRole == "Optional");
            Assert.Equal(main.FamilyId, optional.FamilyId);
            await catalog.EnsureCapturedAsync(rows, ct);

            var planner = new DeploymentPlanner(new ConflictEngine(game), game);
            var repo = new PlannerSnapshotRepository(db);
            var both = rows.ToDictionary(mod => mod.Id, mod => (true, mod.Priority));
            Assert.False(planner.Build(WorkflowAnalysis.WithState(await repo.LoadAsync(ct), both)).IsBlocked);

            // Simulate an older installed database, never an actual user database.
            // Migration must recover evidence from existing family rows or the
            // exact catalog-owned overlay rule if the main was already removed.
            if (mode != "new-catalog")
                await db.ExecuteAsync("DROP TABLE IF EXISTS authored_family_main_evidence", new Dictionary<string, object?>(), ct);
            if (mode == "legacy-members")
                await db.InitializeAsync(ct);

            var mainId = new Dictionary<string, object?> { ["$id"] = main.Id };
            await db.ExecuteAsync("DELETE FROM mods WHERE id=$id", mainId, ct);
            if (mode == "legacy-rule")
                await db.InitializeAsync(ct);
            await db.ExecuteAsync("DELETE FROM conflict_rules WHERE left_mod_id=$id OR right_mod_id=$id OR winner_mod_id=$id", mainId, ct);

            var onlyOptional = new Dictionary<string, (bool enabled, int priority)> { [optional.Id] = (true, optional.Priority) };
            async Task AssertMissingMainBlocksAsync(ManagerDatabase database)
            {
                var snapshot = await new PlannerSnapshotRepository(database).LoadAsync(ct);
                Assert.DoesNotContain(snapshot.Mods, mod => mod.Id == main.Id);
                Assert.DoesNotContain(snapshot.Rules, rule => rule.LeftModId == main.Id || rule.RightModId == main.Id);
                var blocked = planner.Build(WorkflowAnalysis.WithState(snapshot, onlyOptional));
                Assert.True(blocked.IsBlocked);
                Assert.Empty(blocked.Changes);
                Assert.Contains(blocked.Conflicts, conflict => conflict.ReasonCode == "required-package-base");
                Assert.False(planner.Build(WorkflowAnalysis.WithState(snapshot,
                    new Dictionary<string, (bool enabled, int priority)> { [optional.Id] = (false, optional.Priority) })).IsBlocked);
            }

            await AssertMissingMainBlocksAsync(db);
            // Reopen and re-run idempotent initialization before planning again.
            db.ClearConnectionPool();
            var reopened = new ManagerDatabase(db.DatabasePath);
            await reopened.InitializeAsync(ct);
            await reopened.InitializeAsync(ct);
            await AssertMissingMainBlocksAsync(reopened);
            Assert.Equal("main bytes", await File.ReadAllTextAsync(mainFile, ct));
            Assert.Equal("optional bytes", await File.ReadAllTextAsync(optionalFile, ct));
            Assert.Empty((await new PlannerSnapshotRepository(reopened).LoadAsync(ct)).CurrentManifest);
            reopened.ClearConnectionPool();
        }
        finally
        {
            db.ClearConnectionPool();
            temp.Delete(true);
        }
    }

    [Theory]
    [InlineData("Main file required.")]
    [InlineData("title says it all")]
    public async Task ActiveLegacyPackagePreviewsItsMainAndOptionalOverlayAndSurvivesChangedSource(string authorInstructions)
    {
        var ct = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("family-legacy-");
        var db = new ManagerDatabase(Path.Combine(temp.FullName,"state.db"));
        try
        {
            await db.InitializeAsync(ct);
            var game = DiscoveredGameProfiles.Isolate(DiscoveredGameProfiles.Load().First(p=>p.IsMonsterHunterWorld),temp.FullName);
            var installed=Path.Combine(temp.FullName,"Installed");
            var root=Path.Combine(installed,"Traveller Outfit");
            var main=Path.Combine(root,"Main File - Outfit","nativePC","npc");
            var overlay=Path.Combine(root,"Optional File - Alternate","nativePC","npc");
            Directory.CreateDirectory(main);
            Directory.CreateDirectory(overlay);
            var instructions = Path.Combine(root,"Download main file first..txt");
            await File.WriteAllTextAsync(instructions, authorInstructions,ct);
            await File.WriteAllTextAsync(Path.Combine(main,"body.mod3"),"base",ct);
            await File.WriteAllTextAsync(Path.Combine(main,"other.mod3"),"other",ct);
            await File.WriteAllTextAsync(Path.Combine(overlay,"body.mod3"),"alternate",ct);
            var blobs=new BlobStore(Path.Combine(temp.FullName,"blobs"),db);
            var scanner=new ModScanner(db,blobs,new HashingService(),game);
            var catalog=new CatalogService(db,scanner,installed);
            var old=new ModDescriptor("existing-owner","Traveller Outfit","Traveller Outfit",root,true,12);
            await db.UpsertModAsync(old,ct);
            Assert.Equal(4,(await scanner.CaptureAsync(old,ct)).Count);
            var planner=new DeploymentPlanner(new ConflictEngine(game),game);
            var repo=new PlannerSnapshotRepository(db);
            var executor=new DeploymentExecutor(db,blobs,new HashingService(),game.GameRoot);
            var oldPlan=planner.Build(await repo.LoadAsync(ct));
            Assert.True((await executor.ApplyAsync(oldPlan,"Initial legacy layout",ct:ct)).Success);
            await catalog.RefreshFoldersAsync(ct);
            var rows=await db.GetModsAsync(ct);
            Assert.Equal(2,rows.Count);
            var primary=Assert.Single(rows,mod=>mod.FamilyRole=="Main");
            var extra=Assert.Single(rows,mod=>mod.FamilyRole=="Optional");
            await Assert.ThrowsAsync<InvalidOperationException>(()=>db.SeparateLogicalMemberAsync(extra.Id,ct));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>db.ChainManualFamilyAsync(primary.Id,[primary.Id],[[extra.Id]],"Unrelated",ct));
            Assert.Equal(old.Id,primary.Id);
            Assert.True(primary.Enabled);
            Assert.False(extra.Enabled);
            Assert.Equal(4,(await repo.LoadAsync(ct)).CurrentManifest.Count);
            await catalog.EnsureCapturedAsync(rows,ct);
            var snapshot=await repo.LoadAsync(ct);
            Assert.Equal(3,snapshot.Files.Count);
            var family=Assert.Single(LogicalModFamilies.Build(rows,game:game));
            var presets=new OutfitPresetService().Build(family);
            Assert.Single(presets.Single(p=>p.Name=="Default").EnabledMemberIds);
            var optionalOnly=WorkflowAnalysis.WithState(snapshot, rows.ToDictionary(m=>m.Id,m=>(m.Id==extra.Id,m.Priority)));
            Assert.True(planner.Build(optionalOnly).IsBlocked);
            var both=rows.ToDictionary(m=>m.Id,m=>(true,m.Priority));
            var corrected=planner.Build(WorkflowAnalysis.WithState(snapshot,both));
            Assert.False(corrected.IsBlocked);
            Assert.True((await executor.ApplyAsync(corrected,"Use alternate",both,ct:ct)).Success);
            Assert.Equal("alternate",await File.ReadAllTextAsync(Path.Combine(game.GameRoot,"nativePC","npc","body.mod3"),ct));
            var unexpected=Path.Combine(overlay,"unexpected.mod3");
            await File.WriteAllTextAsync(unexpected,"unattributed",ct);
            await Assert.ThrowsAsync<InvalidDataException>(()=>scanner.CaptureAsync(extra,ct));
            File.Delete(unexpected);
            await File.WriteAllTextAsync(instructions, "Alternate appearance.", ct);
            await catalog.RefreshFoldersAsync(ct);
            var held = planner.Build(await repo.LoadAsync(ct));
            Assert.Empty(held.Changes);
            var reason = Assert.Single(held.Conflicts, decision => decision.Blocking);
            Assert.Equal("changed-package-layout", reason.ReasonCode);
            Assert.Contains("could not verify the saved layout", reason.Explanation);
            Assert.Equal("base", await File.ReadAllTextAsync(Path.Combine(main,"body.mod3"),ct));
            Assert.Equal("alternate", await File.ReadAllTextAsync(Path.Combine(overlay,"body.mod3"),ct));
            Assert.Equal("alternate", await File.ReadAllTextAsync(Path.Combine(game.GameRoot,"nativePC","npc","body.mod3"),ct));
            await File.WriteAllTextAsync(instructions, authorInstructions, ct);
            await catalog.RefreshFoldersAsync(ct);
            Assert.DoesNotContain(await db.GetModsAsync(ct),mod=>mod.RequiresLayoutReview);
            var optionalDir=Directory.GetParent(Directory.GetParent(overlay)!.FullName)!.FullName;
            var parked=Path.Combine(temp.FullName,"offline");
            Directory.Move(optionalDir,parked);
            await catalog.RefreshFoldersAsync(ct);
            await catalog.RefreshFoldersAsync(ct);
            Assert.All(await db.GetModsAsync(ct),mod=>Assert.True(mod.RequiresLayoutReview));
            Directory.Move(parked,optionalDir);
            await catalog.RefreshFoldersAsync(ct);
            var restored=await db.GetModsAsync(ct);
            Assert.Equal(rows.Select(m=>m.Id).Order(),restored.Select(m=>m.Id).Order());
            Assert.DoesNotContain(restored,m=>m.RequiresLayoutReview);
        }
        finally
        {
            await using(var connection=await db.OpenAsync(CancellationToken.None)) SqliteConnection.ClearPool(connection);
            temp.Delete(true);
        }
    }
}
