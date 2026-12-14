using MhwModManager.App.ViewModels;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class CnsLeafPackageTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BundledDefinitionsFoldOnlyWithExactContentAndRemainSearchable(bool identical)
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory();
        try
        {
            var root = home.CreateSubdirectory("framework");
            var mounted = root.CreateSubdirectory("SB/Content/Paks/~mods/CustomNanosuitSystem");
            var loose = home.CreateSubdirectory("old");
            const string json = """[{"UniqueFitID":"Hair","DisplayName":"Ribbon","OutfitPaths":["x"]}]""";
            File.WriteAllText(Path.Combine(mounted.FullName,"part.dekcns.json"),json);
            File.WriteAllText(Path.Combine(loose.FullName,"part.dekcns.json"),identical ? json : json.Replace("Ribbon","Bow"));
            var inventory = CnsLibraryInventory.Read([root.FullName,loose.FullName],ct);
            var item = Assert.Single(inventory);
            Assert.Equal(!identical,item.NeedsReview);
            var rows = new[] { root,loose }.Select(dir =>
                new ModRowViewModel(new LogicalModFamily(dir.Name,dir.Name,dir.Name,
                    [new ModDescriptor(dir.Name,dir.Name,dir.Name,dir.FullName,false,0)],null),()=>{})).ToArray();
            var refs = MainWindowViewModel.ProjectCnsRows(rows,inventory);
            if (identical)
            {
                Assert.Empty(refs);
                Assert.Contains("included",rows[0].FamilyHint);
                Assert.Equal(root.FullName,item.BundledSource);
                Assert.True(MainWindowViewModel.MatchesCnsRow(item,"CNS","All categories","All","Ribbon"));
            }
            else Assert.Single(refs);
            Assert.All(rows,row=>Assert.False(row.HasStagedChanges));
        }
        finally { home.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SharedFolderRequiresExactOneToOneContainerMapping(bool matches)
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var stem in new[] { "Blue","Red" })
            {
                foreach (var ext in new[] { ".pak",".ucas",".utoc" })
                    File.WriteAllBytes(Path.Combine(home.FullName,stem + "_P" + ext), [1]);
                var file = !matches && stem=="Red" ? "Other" : stem;
                File.WriteAllText(Path.Combine(home.FullName,file + ".dekcns.json"),
                    $$"""[{"UniqueFitID":"{{stem}}","OutfitPaths":["x"]}]""");
            }
            File.WriteAllBytes(Path.Combine(home.FullName,"preview.png"), [1]);
            var leaf = CnsLeafPackage.Inspect(home.FullName,ct);
            if (!matches) { Assert.Null(leaf); return; }
            var parts = Assert.IsType<CnsLeafPackage>(leaf).Selections;
            Assert.Equal(2,parts.Length);
            foreach (var part in parts)
            {
                Assert.Equal(3,part.Containers.Length);
                Assert.All(part.Containers,p=>Assert.StartsWith(part.Title + "_P.",Path.GetFileName(p)));
            }
        }
        finally { home.Delete(true); }
    }

    [Fact]
    public void SingleRecoveredRecordUsesStrictOutputAndDuplicateIdsStayHeld()
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory();
        try
        {
            var folder = home.CreateSubdirectory("suit").FullName;
            var file = Path.Combine(folder,"suit.dekcns.json");
            const string source = """[{"UniqueFitID":"Angel","OutfitPaths":["x",],"Extra":{"values":[3,4,],},},]""";
            File.WriteAllText(file,source);
            HashSet<string> tracked = new(PathRules.Comparer) { home.FullName };
            List<CnsLeafPackage> Scan() => CnsLeafPackage.Discover([home.FullName],tracked,ct);
            foreach (var ext in new[] { "ucas","utoc" })
                File.WriteAllBytes(Path.Combine(folder,"suit." + ext), [1]);
            Assert.Empty(Scan());
            File.WriteAllBytes(Path.Combine(folder,"suit.pak"), [1]);
            var part = Assert.Single(Assert.Single(Scan()).Selections);
            Assert.Equal(3,part.Containers.Length);
            using var doc = System.Text.Json.JsonDocument.Parse(part.Json);
            Assert.Equal(4,doc.RootElement[0].GetProperty("Extra").GetProperty("values")[1].GetInt32());
            Assert.Equal(source,File.ReadAllText(file));
            File.WriteAllText(Path.Combine(home.FullName,"duplicate.dekcns.json"),source);
            Assert.Empty(Scan());
            File.Delete(Path.Combine(home.FullName,"duplicate.dekcns.json"));
            File.WriteAllText(file,source.Replace("3,4","3 4"));
            Assert.Empty(Scan());
        }
        finally { home.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NestedSuitStagesEachRecordAndSharesOnlyItsContainers(bool trailing)
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory();
        var db = new ManagerDatabase(Path.Combine(home.FullName,"catalog.db"));
        try
        {
            var game = GameProfile.Generic("stellar-blade", "Stellar Blade", Path.Combine(home.FullName,"game"),
                "Game.exe", "SB/Content/Paks", "unreal-paks");
            var installed = Directory.CreateDirectory(GameModStorage.Resolve(home.FullName,game).InstalledRoot);
            var root = installed.CreateSubdirectory("Collection");
            var suit = root.CreateSubdirectory("misc/suit");
            const string strict = """[{"UniqueFitID":"Blue","DisplayName":"Sky","OutfitPaths":["x"]},{"UniqueFitID":"Red","DisplayName":"Rose","OutfitPaths":["y"]}]""";
            var definition = trailing ? strict.Replace("]}",",],}") : strict;
            File.WriteAllText(Path.Combine(suit.FullName,"colors.dekcns.json"), definition);
            foreach (var ext in new[] { "pak", "ucas", "utoc" })
                File.WriteAllBytes(Path.Combine(suit.FullName,"mesh." + ext), [1,2,3]);
            var bad = root.CreateSubdirectory("other");
            File.WriteAllText(Path.Combine(bad.FullName,"incomplete.dekcns.json"),
                """[{"UniqueFitID":"Other","OutfitPaths":["x"]}]""");
            await db.InitializeAsync(ct);
            var scanner = new ModScanner(db, new BlobStore(Path.Combine(home.FullName,"blobs"),db), new HashingService(),game);
            var intake = new GameModIntakeService(home.FullName, Path.Combine(home.FullName,"State"), () => [game]);
            var catalog = new CatalogService(db,scanner,installed.FullName,
                inspectShelf: (folder,token) => intake.InspectManagedShelf(folder,game,token),
                discoverChildren: (folder,token) => intake.SelectableManagedFolders(folder,game,token));
            await db.UpsertModAsync(new ModDescriptor("parent","Collection","Collection",root.FullName,false,1),ct);
            db.SetPendingModIds(["parent"]);
            await catalog.RefreshFoldersAsync(ct);
            Assert.DoesNotContain(await db.GetModsAsync(ct),CnsLeafPackage.IsLeaf);
            db.SetPendingModIds([]);
            await catalog.RefreshFoldersAsync(ct);
            var models = await db.GetModsAsync(ct);
            var child = Assert.Single(models,m => m.DisplayName == "Sky");
            var sibling = Assert.Single(models,m => m.DisplayName == "Rose");
            Assert.Equal(child.SourcePath,sibling.SourcePath);
            Assert.True(File.Exists(child.SourcePath));
            Assert.False(sibling.Enabled);
            Assert.False(child.Enabled);
            Assert.Equal("CNS",child.Category);
            Assert.DoesNotContain(child.Id, (await db.GetSettingsByPrefixAsync("discovery.pending:",ct)).Values);
            Assert.Empty(await db.GetModFilesAsync(ct));
            var rows = LogicalModFamilies.Build(models,game:game).Select(f => new ModRowViewModel(f,()=>{})).ToArray();
            var managed = Assert.Single(rows,r => r.Members.Any(m=>m.Id==child.Id));
            var refs = MainWindowViewModel.ProjectCnsRows(rows,CnsLibraryInventory.Read([root.FullName],ct));
            Assert.Equal("Other",Assert.Single(refs).ItemId);
            Assert.Contains("CNS",await ModFrameworkEvidence.ForPackageAsync(game,child,[],ct));
            Assert.True(managed.CanStage);
            managed.StagedEnabled = true;
            Assert.True(managed.HasStagedChanges);
            var second = Assert.Single(rows,r => r.Members.Any(m=>m.Id==sibling.Id));
            Assert.NotSame(managed,second);
            Assert.False(second.StagedEnabled);
            second.StagedEnabled = true;
            Assert.True(second.HasStagedChanges);
            managed.StagedEnabled = false;
            Assert.False(managed.HasStagedChanges);
            var files = await scanner.CaptureAsync(child,ct);
            Assert.True(second.StagedEnabled);
            second.StagedEnabled = false;
            Assert.False(second.HasStagedChanges);
            var others = await scanner.CaptureAsync(sibling,ct);
            Assert.Equal(4,files.Count);
            Assert.Equal(4,others.Count);
            Assert.Equal(3,files.Select(f=>(f.Path,f.BlobSha256)).Intersect(others.Select(f=>(f.Path,f.BlobSha256))).Count());
            var blobs = new BlobStore(Path.Combine(home.FullName,"blobs"),db);
            foreach (var (set,index) in new[] { (files,0),(others,1) })
            {
                var json = Assert.Single(set,f=>f.Path.EndsWith(".dekcns.json",StringComparison.OrdinalIgnoreCase));
                using var original = System.Text.Json.JsonDocument.Parse(strict);
                Assert.Equal("[" + original.RootElement[index].GetRawText() + "]",File.ReadAllText(blobs.PathFor(json.BlobSha256)));
            }
            Assert.Equal(definition,File.ReadAllText(child.SourcePath));
            Assert.All(files,f => Assert.StartsWith(@"root\SB\Content\Paks\~mods\CustomNanosuitSystem\Cosmetics\",f.Path));
            await catalog.RefreshFoldersAsync(ct);
            Assert.Equal(2,(await db.GetModsAsync(ct)).Count(CnsLeafPackage.IsLeaf));
            var requirement = Path.Combine(root.FullName,"mod-manager.requirements.json");
            File.WriteAllText(requirement,"{}");
            await Assert.ThrowsAsync<InvalidDataException>(()=>scanner.CaptureAsync(child,ct));
            File.Delete(requirement);
            var definitionPath = Path.Combine(suit.FullName,"colors.dekcns.json");
            // A source edit changes the content-bound IDs of both records. Refresh
            // must not create replacement providers alongside the saved choices.
            db.SetPendingModIds([sibling.Id]);
            foreach (var changed in new[] { definition.Replace("Sky","Azure"), definition.Replace("Blue","Gray"),
                """[{"UniqueFitID":"Red","DisplayName":"Rose","OutfitPaths":["y"]}]""" })
            {
                File.WriteAllText(definitionPath, changed);
                await catalog.RefreshFoldersAsync(ct);
                var saved = (await db.GetModsAsync(true,ct)).Where(CnsLeafPackage.IsLeaf).ToArray();
                Assert.Equal(2, saved.Length);
                Assert.Contains(saved,m=>m.Id==child.Id && !m.Enabled && m.Priority==child.Priority);
                Assert.Contains(saved,m=>m.Id==sibling.Id && !m.Enabled && m.Priority==sibling.Priority);
                Assert.Equal(sibling.Id,Assert.Single(db.GetPendingModIds()));
                await Assert.ThrowsAsync<InvalidDataException>(()=>scanner.CaptureAsync(child,ct));
            }
            db.SetPendingModIds([]);
            File.WriteAllText(definitionPath,definition);
            await catalog.RefreshFoldersAsync(ct);
            Assert.Equal(2, (await db.GetModsAsync(true,ct)).Count(CnsLeafPackage.IsLeaf));
            Assert.Equal(4, (await scanner.CaptureAsync(child,ct)).Count);
            Assert.Equal(4, (await scanner.CaptureAsync(sibling,ct)).Count);
            File.Delete(Path.Combine(suit.FullName,"mesh.utoc"));
            await Assert.ThrowsAsync<InvalidDataException>(()=>scanner.CaptureAsync(child,ct));
            Assert.False(Directory.Exists(game.GameRoot));
            File.WriteAllBytes(Path.Combine(suit.FullName,"mesh.utoc"), [1,2,3]);
            Directory.CreateDirectory(game.GameRoot);
            var planner = new DeploymentPlanner(new ConflictEngine(game),game,new CnsCapturedContentReader(blobs).ReadIdentities);
            var executor = new DeploymentExecutor(db,blobs,new HashingService(),game.GameRoot);
            foreach (var (blue,red,count) in new[] { (true,false,4),(true,true,5),(false,true,4),(false,false,0) })
            {
                var stage = new Dictionary<string,(bool,int)>
                {
                    [child.Id]=(blue,child.Priority),
                    [sibling.Id]=(red,sibling.Priority)
                };
                var snapshot = await new PlannerSnapshotRepository(db).LoadAsync(ct);
                var plan = planner.Build(WorkflowAnalysis.WithState(snapshot,stage));
                Assert.False(plan.IsBlocked);
                Assert.True((await executor.ApplyAsync(plan,"CNS toggle",stage,null,ct)).Success);
                var deployed = Directory.GetFiles(game.GameRoot,"*",SearchOption.AllDirectories);
                Assert.Equal(count,deployed.Length);
                var json = deployed.Where(p=>p.EndsWith(".json",StringComparison.OrdinalIgnoreCase)).Select(File.ReadAllText).ToArray();
                Assert.Equal(blue,json.Any(text=>text.Contains("Blue")));
                Assert.Equal(red,json.Any(text=>text.Contains("Red")));
            }
            Assert.True((await executor.UndoLastAsync(ct)).Success);
            var restored = Assert.Single(Directory.GetFiles(game.GameRoot,"*.json",SearchOption.AllDirectories));
            Assert.Contains("Red",File.ReadAllText(restored));
            Assert.Equal(definition,File.ReadAllText(definitionPath));
        }
        finally { db.ClearConnectionPool(); home.Delete(true); }
    }
}
