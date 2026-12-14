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

    [Fact]
    public async Task NestedSuitStagesAsOnePackageAndOnlyCapturesItsOwnFiles()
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
            const string definition = """[{"UniqueFitID":"Blue","DisplayName":"Sky","OutfitPaths":["x"]},{"UniqueFitID":"Red","DisplayName":"Rose","OutfitPaths":["y"]}]""";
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
            Assert.DoesNotContain(await db.GetModsAsync(ct),m=>m.SourcePath==suit.FullName);
            db.SetPendingModIds([]);
            await catalog.RefreshFoldersAsync(ct);
            var models = await db.GetModsAsync(ct);
            var child = Assert.Single(models,m => m.SourcePath == suit.FullName);
            Assert.Contains("Sky",child.DisplayName);
            Assert.Contains("Rose",child.DisplayName);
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
            managed.StagedEnabled = false;
            Assert.False(managed.HasStagedChanges);
            var files = await scanner.CaptureAsync(child,ct);
            Assert.Equal(4,files.Count);
            Assert.All(files,f => Assert.StartsWith(@"root\SB\Content\Paks\~mods\CustomNanosuitSystem\Cosmetics\",f.Path));
            await catalog.RefreshFoldersAsync(ct);
            Assert.Equal(child.Id,Assert.Single(await db.GetModsAsync(ct),m=>m.SourcePath==suit.FullName).Id);
            var requirement = Path.Combine(root.FullName,"mod-manager.requirements.json");
            File.WriteAllText(requirement,"{}");
            await Assert.ThrowsAsync<InvalidDataException>(()=>scanner.CaptureAsync(child,ct));
            File.Delete(requirement);
            var definitionPath = Path.Combine(suit.FullName,"colors.dekcns.json");
            File.WriteAllText(definitionPath, definition.Replace("Blue","Gray"));
            await Assert.ThrowsAsync<InvalidDataException>(()=>scanner.CaptureAsync(child,ct));
            File.WriteAllText(definitionPath,definition);
            File.Delete(Path.Combine(suit.FullName,"mesh.utoc"));
            await Assert.ThrowsAsync<InvalidDataException>(()=>scanner.CaptureAsync(child,ct));
            Assert.False(Directory.Exists(game.GameRoot));
        }
        finally { db.ClearConnectionPool(); home.Delete(true); }
    }
}
