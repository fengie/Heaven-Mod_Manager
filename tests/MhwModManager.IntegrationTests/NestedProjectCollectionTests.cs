using System.IO.Compression;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class NestedProjectCollectionTests
{
    [Theory]
    [InlineData("SB")]
    [InlineData("Project_Plague")]
    public void Project_qualified_collection_retains_mount_and_separates_complete_nested_children(string project)
    {
        var mount = project + "/Content/Paks/~mods/";
        string[] members =
        [
            mount + "Cloak/cloth.pak", mount + "Cloak/cloth.sig",
            mount + "Mask/inner/mask.pak", mount + "Mask/inner/mask.utoc", mount + "Mask/inner/mask.ucas",
            mount + "Broken/lost.ucas",
            mount + "Unassigned/unknown.pak", mount + "Unassigned/Engine.ini"
        ];
        var result = ModBoundaryDiscovery.Discover(members, "Collection");
        var good = result.Candidates.Where(candidate => candidate.Kind == ModBoundaryKind.FileSet).ToArray();
        Assert.Equal(2, good.Length);
        Assert.Equal(mount + "Cloak", good[0].RelativePath);
        Assert.Equal(mount + "Mask", good[1].RelativePath);
        Assert.Equal(members.Take(2).Order(StringComparer.OrdinalIgnoreCase), good[0].Files!);
        Assert.Equal(members.Skip(2).Take(3).Order(StringComparer.OrdinalIgnoreCase), good[1].Files!);
        Assert.All(good, candidate => Assert.Null(candidate.SourcePrefix));
        Assert.Equal(2, result.Candidates.Count(candidate => candidate.Kind == ModBoundaryKind.Review));
        Assert.Equal(members.Order(StringComparer.OrdinalIgnoreCase),
            result.Candidates.SelectMany(candidate => candidate.Files!).Order(StringComparer.OrdinalIgnoreCase));

        var reverse = ModBoundaryDiscovery.Discover(members.Reverse(), "Collection");
        Assert.Equal(result.Candidates.Select(candidate => (candidate.RelativePath, candidate.Kind)),
            reverse.Candidates.Select(candidate => (candidate.RelativePath, candidate.Kind)));
    }

    [Fact]
    public void Related_variants_and_case_colliding_children_are_not_automatically_split()
    {
        const string mount = "SB/Content/Paks/~mods/";
        var result = ModBoundaryDiscovery.Discover([
            mount + "Armor/armor.pak", mount + "armor/armor.sig",
            mount + "Costume/costume.pak", mount + "Costume Addon/addon.pak",
            mount + "Hat/hat.pak"
        ], "Collection");
        var routed = Assert.Single(result.Candidates, candidate => candidate.Kind == ModBoundaryKind.FileSet);
        Assert.Equal(mount + "Hat", routed.RelativePath);
        Assert.Equal(3, result.Candidates.Count(candidate => candidate.Kind == ModBoundaryKind.Review));
    }

    [Fact]
    public void Named_authored_package_and_ambiguous_multi_stem_child_remain_under_review()
    {
        const string mount = "SB/Content/Paks/~mods/";
        string[] members = [mount + "First/first.pak", mount + "Second/second.pak"];
        Assert.Equal(ModBoundaryKind.Review,
            Assert.Single(ModBoundaryDiscovery.Discover(members, "Author Outfit").Candidates).Kind);

        var collection = ModBoundaryDiscovery.Discover([
            mount + "First/first.pak", mount + "First/second.pak", mount + "Second/hat.pak"
        ], "Collection");
        Assert.Equal(mount + "First", Assert.Single(collection.Candidates,
            candidate => candidate.Kind == ModBoundaryKind.Review).RelativePath);
        Assert.Equal(mount + "Second", Assert.Single(collection.Candidates,
            candidate => candidate.Kind == ModBoundaryKind.FileSet).RelativePath);
    }

    [Fact]
    public void Nested_collection_wrapper_removal_keeps_the_project_mount()
    {
        const string wrapper = "Batch/Collection/";
        const string mount = "Project_Plague/Content/Paks/~mods/";
        var result = ModBoundaryDiscovery.Discover([
            wrapper + mount + "Cloak/cloak.pak", wrapper + mount + "Mask/mask.pak"
        ], "Batch");
        Assert.Equal(2, result.Candidates.Count);
        Assert.All(result.Candidates, candidate =>
        {
            Assert.Equal(ModBoundaryKind.FileSet, candidate.Kind);
            Assert.Equal("Batch/Collection", candidate.SourcePrefix);
            Assert.StartsWith(wrapper + mount, Assert.Single(candidate.Files!), StringComparison.Ordinal);
        });
    }
    [Theory]
    [InlineData("stellar-blade", "SB", false)]
    [InlineData("wuchang-fallen-feathers", "Project_Plague", true)]
    public async Task Normal_import_and_capture_retain_exact_original_nested_targets(string id, string project, bool zip)
    {
        var ct = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("nested-project-intake-");
        ManagerDatabase? db = null;
        try
        {
            var gameRoot = Path.Combine(temp.FullName, "game");
            var mount = project + "/Content/Paks/~mods";
            Directory.CreateDirectory(Path.Combine(gameRoot, mount));
            await File.WriteAllTextAsync(Path.Combine(gameRoot, "Game.exe"), "fixture", ct);
            var game = GameProfile.Generic(id, id, gameRoot, "Game.exe", mount, "unreal-paks");
            var manager = Path.Combine(temp.FullName, "Manager");
            var source = Directory.CreateDirectory(Path.Combine(temp.FullName, "Collection")).FullName;
            string[] members =
            [
                mount + "/Cloak/cloth.pak",
                mount + "/Cloak/cloth.sig",
                mount + "/Mask/inner/mask.pak",
                mount + "/Mask/inner/mask.utoc",
                mount + "/Mask/inner/mask.ucas"
            ];
            foreach (var relative in members)
            {
                var file = Path.Combine(source, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllTextAsync(file, relative, ct);
            }
            var input = source;
            if (zip)
            {
                input = Path.Combine(temp.FullName, "Collection.zip");
                ZipFile.CreateFromDirectory(source, input);
            }
            var intake = new GameModIntakeService(manager, Path.Combine(manager, "State"), () => [game]);
            var imported = await intake.ImportPathAsync(input, ct);
            Assert.Equal(2, imported.Routed);
            Assert.Equal(0, imported.NeedsReview);

            var inbox = GameModStorage.Resolve(manager, game).InboxRoot;
            var packages = Directory.GetDirectories(inbox);
            Assert.Equal(2, packages.Length);
            db = new ManagerDatabase(Path.Combine(temp.FullName, "capture-state", "manager.db"));
            await db.InitializeAsync(ct);
            var blobs = new BlobStore(Path.Combine(temp.FullName, "capture-state", "blobs"), db);
            var scanner = new ModScanner(db, blobs, new HashingService(), game);
            var captured = new List<string>();
            foreach (var package in packages)
            {
                var name = Path.GetFileName(package);
                var mod = new ModDescriptor(name, name, name, package, false, 0);
                await db.UpsertModAsync(mod, ct);
                captured.AddRange((await scanner.CaptureAsync(mod, ct)).Select(file => file.Path));
            }
            Assert.Equal(members.Select(relative => @"root\" + relative.Replace('/', '\\')).Order(StringComparer.OrdinalIgnoreCase),
                captured.Order(StringComparer.OrdinalIgnoreCase));
            foreach (var relative in members)
                Assert.Equal(relative, await File.ReadAllTextAsync(Path.Combine(source, relative), ct));
            Assert.Empty(Directory.GetFiles(gameRoot, "*.pak", SearchOption.AllDirectories));
        }
        finally
        {
            db?.ClearConnectionPool();
            temp.Delete(recursive: true);
        }
    }

}
