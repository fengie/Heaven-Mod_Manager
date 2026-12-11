using System.IO.Compression;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class Ue4ssSourceIntakeTests
{
    [Theory]
    [InlineData("SB", true)]
    [InlineData("Project_Plague", false)]
    public void Qualified_script_layout_identifies_the_registered_game_without_archive_name_hints(
        string project, bool modern)
    {
        var home = Path.GetTempPath();
        var owner = Profile(project, home);
        var other = Profile(project == "SB" ? "Project_Plague" : "SB", home);
        var mount = ModsRoot(project, modern);
        string[] paths = [mount + "/Example/Scripts/main.lua", mount + "/Example/enabled.txt"];
        var result = GameModIntakeClassifier.Classify([owner, other], "download", paths);
        Assert.Equal(GameModIntakeKind.Identified, result.Kind);
        Assert.Equal(owner.Id, result.GameId);
        Assert.Equal(GameModIntakeKind.Ambiguous,
            GameModIntakeClassifier.Classify([owner, other], "download", paths, other.Id).Kind);
        Assert.Equal(GameModIntakeKind.Unknown,
            GameModIntakeClassifier.Classify([other], other.Id, paths).Kind);
        Assert.Equal(GameModIntakeKind.Ambiguous, GameModIntakeClassifier.Classify([owner, other],
            "download", [.. paths, ModsRoot(other.DisplayName, true) + "/Different/Scripts/main.lua"]).Kind);
    }

    [Fact]
    public void Registered_project_mount_is_evidence_even_when_the_profile_uses_a_root_launcher()
    {
        var owner = GameProfile.Generic("quartz", "Quartz", Path.GetTempPath(),
            "Quartz.exe", "QuartzProject/Content/Paks", "unreal-paks");
        string[] paths = ["QuartzProject/Binaries/Win64/ue4ss/Mods/Example/Scripts/main.lua"];
        Assert.Equal("quartz", GameModIntakeClassifier.Classify([owner], "download", paths).GameId);
        Assert.Equal(GameModIntakeKind.Unknown, GameModIntakeClassifier.Classify([owner], "Quartz",
            ["Unrelated/Binaries/Win64/ue4ss/Mods/Example/Scripts/main.lua"]).Kind);
    }

    [Fact]
    public void Authored_script_and_asset_package_keeps_the_full_project_layout()
    {
        const string project = "Project_Plague";
        string[] paths =
        [
            ModsRoot(project, true) + "/Example/Scripts/main.lua",
            ModsRoot(project, true) + "/Example/enabled.txt",
            project + "/Content/Paks/~mods/Example.pak"
        ];
        var candidate = Assert.Single(ModBoundaryDiscovery.Discover(paths, "Author package").Candidates);
        Assert.Equal(ModBoundaryKind.Folder, candidate.Kind);
        Assert.Equal(".", candidate.RelativePath);
        Assert.Equal(ModBoundaryKind.Review, Assert.Single(ModBoundaryDiscovery.Discover(
            [.. paths, ModsRoot(project, true) + "/mods.txt"], "Author package").Candidates).Kind);
    }

    [Fact]
    public void Shared_registry_and_case_colliding_children_are_not_imported_as_independent_mods()
    {
        var mount = ModsRoot("SB", true);
        string[] paths =
        [
            mount + "/First/Scripts/main.lua", mount + "/First/enabled.txt",
            mount + "/SECOND/Scripts/main.lua", mount + "/second/enabled.txt",
            mount + "/Third/Scripts/main.lua", mount + "/Third/enabled.txt",
            mount + "/mods.txt"
        ];
        var result = ModBoundaryDiscovery.Discover(paths, "Collection");
        Assert.Equal(2, result.Candidates.Count(c => c.Kind == ModBoundaryKind.FileSet));
        Assert.Equal(2, result.Candidates.Count(c => c.Kind == ModBoundaryKind.Review));
        Assert.Equal(paths.Order(StringComparer.OrdinalIgnoreCase),
            result.Candidates.SelectMany(candidate => candidate.Files!).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(result.Candidates.Select(c => (c.RelativePath, c.Kind)),
            ModBoundaryDiscovery.Discover(paths.Reverse(), "Collection").Candidates.Select(c => (c.RelativePath, c.Kind)));
    }

    [Fact]
    public void Case_colliding_nested_UE4SS_directories_require_review_without_hiding_independent_siblings()
    {
        var mount = ModsRoot("SB", true);
        string[] ambiguous =
        [
            mount + "/First/Scripts/main.lua",
            mount + "/First/scripts/helper.lua"
        ];
        string[] independent =
        [
            mount + "/Third/Scripts/main.lua",
            mount + "/Third/Scripts/helper.lua"
        ];
        string[] paths = [.. ambiguous, .. independent];
        foreach (var inventory in new[] { paths, paths.Reverse().ToArray() })
        {
            var result = ModBoundaryDiscovery.Discover(inventory, "Collection");
            var review = Assert.Single(result.Candidates, candidate => candidate.Kind == ModBoundaryKind.Review);
            Assert.Equal(mount + "/First", review.RelativePath);
            Assert.Equal(ambiguous.Order(StringComparer.OrdinalIgnoreCase), review.Files!.Order(StringComparer.OrdinalIgnoreCase));
            var accepted = Assert.Single(result.Candidates, candidate => candidate.Kind == ModBoundaryKind.FileSet);
            Assert.Equal(mount + "/Third", accepted.RelativePath);
            Assert.Equal(independent.Order(StringComparer.OrdinalIgnoreCase), accepted.Files!.Order(StringComparer.OrdinalIgnoreCase));
        }
        Assert.Equal(ModBoundaryKind.Review, Assert.Single(
            ModBoundaryDiscovery.Discover(ambiguous, "Author package").Candidates).Kind);
        Assert.Equal(ModBoundaryKind.Folder, Assert.Single(
            ModBoundaryDiscovery.Discover(independent, "Author package").Candidates).Kind);
    }

    [Theory]
    [InlineData("SB", true, false)]
    [InlineData("Project_Plague", false, true)]
    public async Task Normal_intake_apply_disable_and_undo_preserve_authored_enable_markers_and_shared_registry(
        string project, bool modern, bool zip)
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("manager-ue4ss-intake-");
        ManagerDatabase? db = null;
        try
        {
            var game = Profile(project, home.FullName);
            var source = Directory.CreateDirectory(Path.Combine(home.FullName, "Collection")).FullName;
            var mount = ModsRoot(project, modern);
            var loader = mount[..mount.LastIndexOf('/')];
            const string registry = "; user registry\r\nUnmanaged : 1\r\nKeybinds : 1\r\n";
            await WriteAsync(game.GameRoot, loader + "/UE4SS.dll", "fixture", ct);
            await WriteAsync(game.GameRoot, loader + "/UE4SS-settings.ini", "[General]\r\n", ct);
            await WriteAsync(game.GameRoot, mount + "/mods.txt", registry, ct);
            await WriteAsync(game.GameRoot, game.ExecutableRelativePath, "fixture", ct);
            Directory.CreateDirectory(Path.Combine(game.GameRoot, game.ModRootRelativePath));
            foreach (var name in new[] { "First", "Third" })
            {
                await WriteAsync(source, mount + "/" + name + "/Scripts/main.lua", "-- " + name, ct);
                await WriteAsync(source, mount + "/" + name + "/enabled.txt", "", ct);
            }
            var input = source;
            if (zip)
            {
                input = Path.Combine(home.FullName, "Collection.zip");
                ZipFile.CreateFromDirectory(source, input);
            }
            var manager = Path.Combine(home.FullName, "Manager");
            var intake = new GameModIntakeService(manager, Path.Combine(manager, "State"), () => [game]);
            var report = await intake.ImportPathAsync(input, ct);
            Assert.Equal(2, report.Routed);
            Assert.Equal(0, report.NeedsReview);
            var packages = Directory.GetDirectories(GameModStorage.Resolve(manager, game).InboxRoot);
            Assert.Equal(2, packages.Length);

            db = new ManagerDatabase(Path.Combine(home.FullName, "capture-state", "manager.db"));
            await db.InitializeAsync(ct);
            var hashing = new HashingService();
            var blobs = new BlobStore(Path.Combine(home.FullName, "capture-state", "blobs"), db);
            var scanner = new ModScanner(db, blobs, hashing, game);
            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var package in packages)
            {
                var name = Assert.Single(Directory.GetDirectories(Path.Combine(package, mount))
                    .Select(Path.GetFileName).OfType<string>());
                ids.Add(name, name);
                var mod = new ModDescriptor(name, name, name, package, false, 0);
                await db.UpsertModAsync(mod, ct);
                var files = await scanner.CaptureAsync(mod, ct);
                Assert.Equal(2, files.Count);
                Assert.Contains(files, file => file.Path.EndsWith(@"\enabled.txt", StringComparison.OrdinalIgnoreCase));
            }

            var planner = new DeploymentPlanner(new ConflictEngine(game), game);
            var snapshots = new PlannerSnapshotRepository(db);
            var executor = new DeploymentExecutor(db, blobs, hashing, game.GameRoot);
            var snapshot = await snapshots.LoadAsync(ct);
            var stage = snapshot.Mods.ToDictionary(mod => mod.Id, mod => (enabled: true, priority: mod.Priority));
            var plan = planner.Build(WorkflowAnalysis.WithState(snapshot, stage));
            Assert.False(plan.IsBlocked);
            Assert.Equal(4, plan.Changes.Count);
            Assert.True((await executor.ApplyAsync(plan, "Enable authored marker packages", stage, ct: ct)).Success);
            foreach (var name in ids.Keys)
            {
                Assert.True(File.Exists(Path.Combine(game.GameRoot, mount, name, "enabled.txt")));
                Assert.Equal("-- " + name, await File.ReadAllTextAsync(
                    Path.Combine(game.GameRoot, mount, name, "Scripts/main.lua"), ct));
            }

            stage["First"] = (false, 0);
            snapshot = await snapshots.LoadAsync(ct);
            var disable = planner.Build(WorkflowAnalysis.WithState(snapshot, stage));
            Assert.False(disable.IsBlocked);
            Assert.Equal(2, disable.Changes.Count);
            Assert.True((await executor.ApplyAsync(disable, "Disable First", stage, ct: ct)).Success);
            Assert.False(File.Exists(Path.Combine(game.GameRoot, mount, "First/enabled.txt")));
            Assert.False(File.Exists(Path.Combine(game.GameRoot, mount, "First/Scripts/main.lua")));
            Assert.True(File.Exists(Path.Combine(game.GameRoot, mount, "Third/enabled.txt")));
            Assert.True((await executor.UndoLastAsync(ct)).Success);
            Assert.True(File.Exists(Path.Combine(game.GameRoot, mount, "First/enabled.txt")));
            Assert.Equal(registry, await File.ReadAllTextAsync(Path.Combine(game.GameRoot, mount, "mods.txt"), ct));
            Assert.Equal("", await File.ReadAllTextAsync(Path.Combine(source, mount, "First/enabled.txt"), ct));
        }
        finally
        {
            db?.ClearConnectionPool();
            home.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Global_intake_preserves_the_named_ue4ss_archive_for_the_owning_inbox()
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("manager-ue4ss-global-");
        var manager = Path.Combine(home.FullName, "Manager");
        var state = Path.Combine(manager, "state");
        var db = new ManagerDatabase(Path.Combine(state, "catalog.db"));
        try
        {
            var game = Profile("Project_Plague", home.FullName);
            var other = Profile("SB", home.FullName);
            var downloads = Directory.CreateDirectory(Path.Combine(home.FullName, "Downloads")).FullName;
            var source = Path.Combine(downloads, "Wuchang Fallen Feathers ForcePS5Icons.zip");
            using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
            {
                zip.CreateEntry("ForcePS5Icons/enabled.txt");
                zip.CreateEntry("ForcePS5Icons/Scripts/main.lua");
                zip.CreateEntry("ForcePS5Icons/README.md");
            }

            var sorter = new GameModIntakeService(manager, state, () => [other]);
            var unregistered = Assert.Single((await sorter.ImportPathsAsync([downloads], ct: ct)).Items);
            Assert.Equal(GameModIntakeStatus.NeedsReview, unregistered.Status);
            Assert.Null(unregistered.GameId);

            sorter = new GameModIntakeService(manager, state, () => [other, game]);
            var result = await sorter.ImportPathsAsync([downloads], ct: ct);
            var routed = Assert.Single(result.Items);
            Assert.True(routed.Status == GameModIntakeStatus.Routed, routed.Reason);
            Assert.Equal(game.Id, routed.GameId);
            var paths = GameModStorage.Resolve(manager, game);
            var inbox = paths.InboxRoot;
            var staged = Assert.Single(Directory.GetFiles(inbox));
            Assert.Empty(Directory.GetDirectories(inbox));
            Assert.Equal(".zip", Path.GetExtension(staged));
            Assert.Equal(await File.ReadAllBytesAsync(source, ct), await File.ReadAllBytesAsync(staged, ct));
            Assert.False(Directory.Exists(GameModStorage.Resolve(manager, other).InboxRoot));

            sorter = new GameModIntakeService(manager, state, () => [game, other]);
            var repeated = Assert.Single((await sorter.ImportPathsAsync([downloads], ct: ct)).Items);
            Assert.Equal(GameModIntakeStatus.AlreadyPresent, repeated.Status);
            Assert.Equal(game.Id, repeated.GameId);
            Assert.Equal(staged, Assert.Single(Directory.GetFiles(inbox)));

            const string loader = "Project_Plague/Binaries/Win64/ue4ss";
            await WriteAsync(game.GameRoot, loader + "/UE4SS.dll", "fixture", ct);
            await WriteAsync(game.GameRoot, loader + "/UE4SS-settings.ini", "[General]", ct);
            await WriteAsync(game.GameRoot, loader + "/Mods/mods.txt", "Unmanaged : 1", ct);
            await db.InitializeAsync(ct);
            var scanner = new ModScanner(db, new BlobStore(Path.Combine(manager, "blobs"), db),
                new HashingService(), game);
            var catalog = new CatalogService(db, scanner, paths.InstalledRoot);
            var metadata = new NexusMetadataService(db, new PlannerSnapshotRepository(db), state, game);
            var importer = new SmartInboxService(db, new ArchiveInspector(), catalog, metadata,
                new AutoCategoryService(db), inbox, paths.InstalledRoot);
            var imported = await importer.ProcessAsync(null, refreshMetadata: false, ct);
            Assert.True(imported.Imported == 1, string.Join("; ", imported.Items.Select(item => item.Message)));
            var mod = Assert.Single(await db.GetModsAsync(ct));
            await catalog.EnsureCapturedAsync([mod], ct);
            Assert.Contains(await db.GetModFilesAsync(ct), file => file.Path.Equals(
                @"root\Project_Plague\Binaries\Win64\ue4ss\Mods\ForcePS5Icons\Scripts\main.lua",
                StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            db.ClearConnectionPool();
            home.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(2, false)]
    [InlineData(0, true)]
    [InlineData(2, true)]
    public async Task Named_archive_uses_only_the_selected_games_single_installed_loader(int loaders, bool useInbox)
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("manager-ue4ss-named-");
        var db = new ManagerDatabase(Path.Combine(home.FullName, "state", "catalog.db"));
        try
        {
            const string project = "Project_Plague";
            const string name = "ForcePS5Icons";
            const string registry = "Unmanaged : 1";
            var game = Profile(project, home.FullName);
            var mount = ModsRoot(project, true);
            Directory.CreateDirectory(game.LiveModRoot);
            for (var i = 0; i < loaders; i++)
            {
                var candidate = ModsRoot(project, i == 0);
                var loader = candidate[..candidate.LastIndexOf('/')];
                await WriteAsync(game.GameRoot, loader + "/UE4SS.dll", "fixture", ct);
                await WriteAsync(game.GameRoot, loader + "/UE4SS-settings.ini", "[General]", ct);
                await WriteAsync(game.GameRoot, candidate + "/mods.txt", registry, ct);
            }

            var paths = GameModStorage.Resolve(home.FullName, game);
            var zipRoot = useInbox ? paths.InboxRoot : home.FullName;
            Directory.CreateDirectory(zipRoot);
            var source = Directory.CreateDirectory(Path.Combine(home.FullName, "fixture")).FullName;
            await WriteAsync(source, name + "/Scripts/main.lua", "-- fixture", ct);
            await WriteAsync(source, name + "/enabled.txt", "", ct);
            await WriteAsync(source, name + "/README.md", "Author documentation", ct);
            var zip = Path.Combine(zipRoot, "Download-v1.0.zip");
            ZipFile.CreateFromDirectory(source, zip);

            await db.InitializeAsync(ct);
            var hashing = new HashingService();
            var blobs = new BlobStore(Path.Combine(home.FullName, "blobs"), db);
            var scanner = new ModScanner(db, blobs, hashing, game);
            var catalog = new CatalogService(db, scanner, paths.InstalledRoot);
            var snapshots = new PlannerSnapshotRepository(db);
            var inspector = new ArchiveInspector();
            if (useInbox)
            {
                var metadata = new NexusMetadataService(db, snapshots, Path.Combine(home.FullName, "state"), game);
                var inbox = new SmartInboxService(db, inspector, catalog, metadata,
                    new AutoCategoryService(db), paths.InboxRoot, paths.InstalledRoot);
                var companion = Path.Combine(zipRoot, "Working outfit");
                if (loaders != 1)
                    await WriteAsync(companion, "WorkingOutfit.pak", "fixture", ct);

                var result = await inbox.ProcessAsync(null, refreshMetadata: false, ct);
                Assert.Equal(1, result.Imported);
                if (loaders != 1)
                {
                    Assert.Equal(1, result.Skipped);
                    var blocked = Assert.Single(result.Items, item => !item.Imported);
                    Assert.Equal(zip, blocked.Source);
                    Assert.Contains("exactly one installed loader", blocked.Message, StringComparison.Ordinal);
                    Assert.True(File.Exists(zip));
                    Assert.False(Directory.Exists(companion));
                    var captured = Assert.Single(await db.GetModFilesAsync(ct));
                    Assert.EndsWith("WorkingOutfit.pak", captured.Path, StringComparison.OrdinalIgnoreCase);
                    return;
                }
            }
            else
            {
                var inspection = await inspector.InspectAsync(zip, ct);
                const string sourceName = "Download-v1.0";
                Assert.True(ModBoundaryDiscovery.Discover(
                    inspection.Entries.Where(entry => !entry.IsDirectory).Select(entry => entry.Key), sourceName).NeedsReview);
                Assert.False(ModBoundaryDiscovery.RequiresGlobalArchiveIntake(inspection, sourceName, game, hasFomod: false));
                Assert.True(ModBoundaryDiscovery.RequiresGlobalArchiveIntake(inspection, sourceName,
                    game with { AdapterId = "generic-folder" }, hasFomod: false));
                Assert.True(ModBoundaryDiscovery.RequiresGlobalArchiveIntake(inspection with
                {
                    Entries = [.. inspection.Entries, new ArchiveEntryInfo("Separate.zip", 1, false)]
                }, sourceName, game, hasFomod: false));
                await new ArchiveImportService(inspector, catalog, paths.InstalledRoot).ImportAsync(zip, ct);
            }

            var mod = Assert.Single(await db.GetModsAsync(ct));
            Assert.True(File.Exists(Path.Combine(mod.SourcePath, name, "README.md")));
            if (loaders != 1)
            {
                var error = await Assert.ThrowsAsync<InvalidDataException>(() => scanner.CaptureAsync(mod, ct));
                Assert.Contains("exactly one installed loader", error.Message, StringComparison.Ordinal);
                Assert.Empty(await db.GetModFilesAsync(ct));
                return;
            }

            await catalog.EnsureCapturedAsync([mod], ct);
            var files = await db.GetModFilesAsync(ct);
            var prefix = "root\\" + mount.Replace('/', '\\') + "\\" + name + "\\";
            Assert.Contains(files, file => file.Path.Equals(prefix + "Scripts\\main.lua", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(files, file => file.Path.Equals(prefix + "enabled.txt", StringComparison.OrdinalIgnoreCase));
            Assert.All(files, file => Assert.StartsWith(prefix, file.Path, StringComparison.OrdinalIgnoreCase));
            var planner = new DeploymentPlanner(new ConflictEngine(game), game);
            var executor = new DeploymentExecutor(db, blobs, hashing, game.GameRoot);
            var state = new Dictionary<string, (bool enabled, int priority)> { [mod.Id] = (true, mod.Priority) };
            var plan = planner.Build(WorkflowAnalysis.WithState(await snapshots.LoadAsync(ct), state));
            Assert.False(plan.IsBlocked);
            Assert.True((await executor.ApplyAsync(plan, "Enable named script package", state, ct: ct)).Success);
            Assert.True(File.Exists(Path.Combine(game.GameRoot, mount, name, "Scripts", "main.lua")));
            Assert.True((await executor.UndoLastAsync(ct)).Success);
            Assert.False(File.Exists(Path.Combine(game.GameRoot, mount, name, "Scripts", "main.lua")));
            Assert.Equal(registry, await File.ReadAllTextAsync(Path.Combine(game.GameRoot, mount, "mods.txt"), ct));
            Assert.Empty(Directory.GetFiles(game.LiveModRoot, "*", SearchOption.AllDirectories));
        }
        finally
        {
            db.ClearConnectionPool();
            home.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("Outfit.PAK", false, false)]
    [InlineData("Companion.7z", false, false)]
    [InlineData("Outfit.PAK", true, false)]
    [InlineData("Companion.7z", true, false)]
    [InlineData("Outfit.PAK", true, true)]
    public async Task Ue4ss_inbox_and_capture_validate_the_package_destination(string member, bool mirrored, bool separateRoot)
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("manager-ue4ss-mixed-inbox-");
        var state = Path.Combine(home.FullName, "state");
        var db = new ManagerDatabase(Path.Combine(state, "catalog.db"));
        try
        {
            const string project = "Project_Plague";
            const string name = "Example";
            var game = Profile(project, home.FullName);
            var modsRoot = ModsRoot(project, true);
            var loader = modsRoot[..modsRoot.LastIndexOf('/')];
            await WriteAsync(game.GameRoot, loader + "/UE4SS.dll", "fixture", ct);
            await WriteAsync(game.GameRoot, loader + "/UE4SS-settings.ini", "[General]", ct);
            await WriteAsync(game.GameRoot, modsRoot + "/mods.txt", "Unmanaged : 1", ct);
            var paths = GameModStorage.Resolve(home.FullName, game);
            Directory.CreateDirectory(paths.InboxRoot);
            var source = Directory.CreateDirectory(Path.Combine(home.FullName, "fixture")).FullName;
            var packageRoot = mirrored ? modsRoot + "/" + name : name;
            await WriteAsync(source, packageRoot + "/enabled.txt", "", ct);
            await WriteAsync(source, packageRoot + "/Scripts/main.lua", "-- fixture", ct);
            Directory.CreateDirectory(game.LiveModRoot);
            var memberRoot = separateRoot ? game.ModRootRelativePath : packageRoot;
            await WriteAsync(source, memberRoot + "/" + member, "independent fixture", ct);
            var archive = Path.Combine(paths.InboxRoot, "Mixed.zip");
            ZipFile.CreateFromDirectory(source, archive);
            var original = await File.ReadAllBytesAsync(archive, ct);
            var inspector = new ArchiveInspector();
            var inspection = await inspector.InspectAsync(archive, ct);
            if (!mirrored)
                Assert.True(ModBoundaryDiscovery.RequiresGlobalArchiveIntake(inspection, "Mixed", game, hasFomod: false));

            await db.InitializeAsync(ct);
            var scanner = new ModScanner(db, new BlobStore(Path.Combine(home.FullName, "blobs"), db),
                new HashingService(), game);
            var catalog = new CatalogService(db, scanner, paths.InstalledRoot);
            var metadata = new NexusMetadataService(db, new PlannerSnapshotRepository(db), state, game);
            var inbox = new SmartInboxService(db, new ArchiveInspector(), catalog, metadata,
                new AutoCategoryService(db), paths.InboxRoot, paths.InstalledRoot);
            var result = await inbox.ProcessAsync(null, refreshMetadata: false, ct);
            var item = Assert.Single(result.Items);
            if (separateRoot)
            {
                Assert.True(item.Imported, item.Message);
                var captured = await db.GetModFilesAsync(ct);
                Assert.Contains(captured, file => file.Path.EndsWith(@"Mods\Example\Scripts\main.lua", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(captured, file => file.Path.EndsWith(@"Content\Paks\~mods\Outfit.PAK", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(captured, file => file.Path.EndsWith(@"Mods\Example\Outfit.PAK", StringComparison.OrdinalIgnoreCase));
                return;
            }
            Assert.False(item.Imported);
            Assert.Contains("separate package payload", item.Message, StringComparison.Ordinal);
            Assert.Equal(original, await File.ReadAllBytesAsync(archive, ct));
            Assert.False(Directory.Exists(Path.Combine(paths.InstalledRoot, "Mixed")));
            Assert.Empty(await db.GetModsAsync(ct));

            var direct = new ModDescriptor(name, name, name, source, false, 0);
            await db.UpsertModAsync(direct, ct);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => scanner.CaptureAsync(direct, ct));
            Assert.Contains("separate package payload", error.Message, StringComparison.Ordinal);
            Assert.Empty(await db.GetModFilesAsync(ct));
            Assert.Equal("Unmanaged : 1", await File.ReadAllTextAsync(Path.Combine(game.GameRoot, modsRoot, "mods.txt"), ct));
        }
        finally
        {
            db.ClearConnectionPool();
            home.Delete(recursive: true);
        }
    }

    private static GameProfile Profile(string project, string home) =>
        GameProfile.Generic(project == "SB" ? "stellar-blade" : "wuchang-fallen-feathers", project,
            Path.Combine(home, project + "-game"), project + "/Binaries/Win64/Game.exe",
            project + "/Content/Paks/~mods", "unreal-paks");

    private static string ModsRoot(string project, bool modern) =>
        project + "/Binaries/Win64/" + (modern ? "ue4ss/" : "") + "Mods";

    private static async Task WriteAsync(string root, string relative, string content, CancellationToken ct)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content, ct);
    }
}
