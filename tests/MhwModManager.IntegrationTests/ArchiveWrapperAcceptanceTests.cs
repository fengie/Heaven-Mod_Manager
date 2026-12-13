using System.IO.Compression;
using MhwModManager.App.ViewModels;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class ArchiveWrapperAcceptanceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task PreviewAndApplyCheckSideloaderIdentityAcrossDifferentNames(bool differ)
    {
        var game = GameProfile.Generic("sideloader-fixture", "Honey Select 2", Path.GetTempPath(),
            "HoneySelect2.exe", @"BepInEx\plugins", "bepinex");
        return IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            services.Settings.Update(settings => settings.BackgroundMetadataRefreshEnabled = false);
            const string reason = "sideloader-duplicate-mod-id";
            var first = Directory.CreateDirectory(Path.Combine(services.Paths.ModsRoot, "Original", "mods"));
            var second = Directory.CreateDirectory(Path.Combine(services.Paths.ModsRoot, "Copy", "mods"));
            var primary = Path.Combine(first.FullName, "original.zipmod");
            var copy = Path.Combine(second.FullName, "renamed.zip");
            WriteZipmod(primary, 4);
            if (differ) WriteZipmod(copy, 7);
            else File.Copy(primary, copy);
            await services.Catalog.RefreshFoldersAsync(ct);
            var packages = await services.Database.GetModsAsync(ct);
            Assert.Equal(2, packages.Count);
            using var vm = new MainWindowViewModel(services) { RememberLastTab = false, ConfirmBeforeApply = false };
            try
            {
                foreach (var family in LogicalModFamilies.Build(packages, game: services.Paths.Game))
                    vm.Mods.Add(new ModRowViewModel(family, () => { }) { StagedEnabled = true });

                await vm.PreviewApplyCommand.ExecuteAsync(null);
                Assert.True(vm.HasPendingReview);
                Assert.Equal(differ, vm.PendingReviewRows.Any(row => row.ReasonCode == reason));
                await vm.ApplyCommand.ExecuteAsync(null);
                if (differ)
                {
                    Assert.Equal(reason, Assert.Single(vm.PendingReviewRows).ReasonCode);
                    Assert.All(vm.Mods, row => Assert.True(row.StagedEnabled == true));
                    Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);
                    Assert.False(Directory.Exists(Path.Combine(services.Paths.GameRoot, "mods")));
                    Assert.Single(vm.Mods, row => row.Members.Any(member => member.Name == "Copy")).StagedEnabled = false;
                    await vm.ApplyCommand.ExecuteAsync(null);
                }
                var manifest = (await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest;
                Assert.Equal(differ ? 1 : 2, manifest.Count);
                Assert.All(manifest.Keys, relative => Assert.True(File.Exists(services.Executor.Destination(relative))));
            }
            finally
            {
                await vm.StopPageReadsAsync();
            }
        }, game);
    }

    [Theory]
    [InlineData(".zip", true)]
    [InlineData(".zipmod", true)]
    [InlineData(".zip", false)]
    [InlineData(".zipmod", false)]
    public Task InboxKeepsZipmodsIntactAndValidatesTheSelectedGame(string extension, bool compatible)
    {
        var profile = GameProfile.Generic("sideloader-inbox-fixture", "Honey Select 2", Path.GetTempPath(),
            "HoneySelect2.exe", @"BepInEx\plugins", "bepinex");
        return IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var name = "sample" + extension;
            var package = Path.Combine(services.Paths.InboxRoot, name);
            WriteZipmod(package, 3, compatible ? null : "Koikatsu");
            var bytes = await File.ReadAllBytesAsync(package, ct);
            Assert.True(services.Inbox.HasPendingPackages());
            var imported = await services.Inbox.ProcessAsync(null, refreshMetadata: false, ct);
            if (!compatible)
            {
                Assert.Equal(0, imported.Imported);
                Assert.Equal(bytes, await File.ReadAllBytesAsync(package, ct));
                Assert.Empty(await services.Database.GetModsAsync(ct));
                return;
            }

            Assert.Equal(1, imported.Imported);
            Assert.False(File.Exists(package));
            var processed = Assert.Single(Directory.EnumerateFiles(
                Path.Combine(services.Paths.InboxRoot, "Processed"), "*" + extension, SearchOption.AllDirectories));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(processed, ct));
            var mod = Assert.Single(await services.Database.GetModsAsync(ct));
            Assert.False(mod.Enabled);
            await services.Catalog.EnsureCapturedAsync([mod], ct);
            var snapshot = await services.PlannerSnapshots.LoadAsync(ct);
            var target = Assert.Single(snapshot.Files);
            Assert.Equal(PathRules.Normalize("root/mods/" + name), target.Path);
            Assert.False(File.Exists(services.Executor.Destination(target.Path)));
        }, profile);
    }

    private static void WriteZipmod(string path, byte content, string? game = null)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry("manifest.xml").Open()))
        {
            writer.Write("<manifest schema-ver=\"1\"><guid>test.sample</guid><version>1.0</version>");
            if (game is not null) writer.Write($"<game>{game}</game>");
            writer.Write("</manifest>");
        }
        using var payload = archive.CreateEntry("abdata/test.unity3d").Open();
        payload.WriteByte(content);
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("folder")]
    [InlineData("nested")]
    [InlineData("plain-zip")]
    [InlineData("nested-plain")]
    public async Task ReviewedSideloaderContentStaysIntactThroughApplyAndUndo(string transport)
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory();
        var manager = Path.Combine(root.FullName, "manager");
        var state = Path.Combine(manager, "state");
        var db = new ManagerDatabase(Path.Combine(state, "catalog.db"));
        try
        {
            var game = GameProfile.Generic("one", "Honey Select 2", Path.Combine(root.FullName, "game"),
                "HoneySelect2.exe", @"BepInEx\plugins", "bepinex");
            var other = GameProfile.Generic("other", "Another BepInEx game", Path.Combine(root.FullName, "other"),
                "Other.exe", @"BepInEx\plugins", "bepinex");
            var wrapper = Directory.CreateDirectory(Path.Combine(root.FullName, "downloads", "mods"));
            var name = transport is "plain-zip" or "nested-plain" ? "sample.zip" : "sample.zipmod";
            var zipmod = Path.Combine(wrapper.FullName, name);
            WriteZipmod(zipmod, 1);
            var expected = await File.ReadAllBytesAsync(zipmod, ct);
            var input = zipmod;
            if (transport == "folder") input = wrapper.Parent!.FullName;
            if (transport is "nested" or "nested-plain")
            {
                var inner = Path.Combine(root.FullName, "inner.zip");
                using (var archive = ZipFile.Open(inner, ZipArchiveMode.Create))
                    archive.CreateEntryFromFile(zipmod, "collection/mods/" + name);
                input = Path.Combine(root.FullName, "outer.zip");
                using var outer = ZipFile.Open(input, ZipArchiveMode.Create);
                outer.CreateEntryFromFile(inner, "wrapper/inner.zip");
            }

            var inspector = new ArchiveInspector();
            if (transport == "plain-zip")
                Assert.True(ModBoundaryDiscovery.RequiresGlobalArchiveIntake(await inspector.InspectAsync(input, ct),
                    Path.GetFileNameWithoutExtension(input), game, hasFomod: false));
            var intake = new GameModIntakeService(manager, state, () => [game, other], inspector);
            var initial = await intake.ImportPathAsync(input, ct);
            Assert.Equal(0, initial.Routed);
            Assert.Equal(1, initial.NeedsReview);
            var review = Assert.Single(initial.Items);
            Assert.Contains("Sideloader game", review.Reason);
            await Assert.ThrowsAsync<InvalidDataException>(() => intake.AssignReviewedPackageAsync(review, other.Id, ct));
            Assert.Equal(1, (await intake.AssignReviewedPackageAsync(review, game.Id, ct)).Routed);
            var paths = GameModStorage.Resolve(manager, game);
            Assert.False(Directory.Exists(GameModStorage.Resolve(manager, other).InboxRoot));

            await db.InitializeAsync(ct);
            var blobs = new BlobStore(Path.Combine(manager, "blobs"), db);
            var hashing = new HashingService();
            var catalog = new CatalogService(db, new ModScanner(db, blobs, hashing, game), paths.InstalledRoot);
            var snapshots = new PlannerSnapshotRepository(db);
            var inbox = new SmartInboxService(db, inspector, catalog, new NexusMetadataService(db, snapshots, state, game),
                new AutoCategoryService(db), paths.InboxRoot, paths.InstalledRoot);
            Assert.Equal(1, (await inbox.ProcessAsync(null, refreshMetadata: false, ct)).Imported);
            var mod = Assert.Single(await db.GetModsAsync(ct));
            Assert.False(mod.Enabled);
            await catalog.EnsureCapturedAsync([mod], ct);
            var snapshot = await snapshots.LoadAsync(ct);
            Assert.Equal(PathRules.Normalize("root/mods/" + name), Assert.Single(snapshot.Files).Path);

            var plan = new DeploymentPlanner(new ConflictEngine(game), game).Build(snapshot with
                { Mods = [mod with { Enabled = true }] });
            Assert.False(plan.IsBlocked);
            Assert.Single(plan.Changes);
            Directory.CreateDirectory(game.GameRoot);
            var marker = Path.Combine(game.GameRoot, "unrelated.txt");
            await File.WriteAllTextAsync(marker, "unaffected", ct);
            var executor = new DeploymentExecutor(db, blobs, hashing, game.GameRoot);
            var deployed = Path.Combine(game.GameRoot, "mods", name);
            Assert.False(File.Exists(deployed));
            Assert.True((await executor.ApplyAsync(plan, "Enable Sideloader content", ct: ct)).Success);
            Assert.Equal(expected, await File.ReadAllBytesAsync(deployed, ct));
            Assert.False(Directory.Exists(Path.Combine(game.GameRoot, "BepInEx")));
            Assert.True((await executor.UndoLastAsync(ct)).Success);
            Assert.Equal(marker, Assert.Single(Directory.GetFileSystemEntries(game.GameRoot)));
            Assert.Equal("unaffected", await File.ReadAllTextAsync(marker, ct));
            Assert.Equal(expected, await File.ReadAllBytesAsync(zipmod, ct));
        }
        finally
        {
            await using (var connection = await db.OpenAsync(CancellationToken.None))
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewedPlayerPairUsesSelectedNierInstallationAndUndoesBothFiles(bool nestedZip)
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory();
        var manager = Path.Combine(root.FullName, "manager");
        var state = Path.Combine(manager, "state");
        var db = new ManagerDatabase(Path.Combine(state, "catalog.db"));
        try
        {
            var unavailable = GameProfile.Generic("nier-automata", "NieR:Automata", Path.Combine(root.FullName, "missing"),
                "NieRAutomata.exe", "");
            var game = unavailable with { Id = "nier-automata-2", GameRoot = Path.Combine(root.FullName, "game") };
            string[] names = ["pl1234.dat", "pl1234.dtt"];
            var package = Path.Combine(root.FullName, "loose");
            var wrapper = Directory.CreateDirectory(Path.Combine(package, "inner-wrapper"));
            var data = Directory.CreateDirectory(Path.Combine(game.GameRoot, "data", "pl"));
            var original = "DAT\0original"u8.ToArray();
            var replacement = "DAT\0replacement"u8.ToArray();
            foreach (var name in names)
            {
                await File.WriteAllBytesAsync(Path.Combine(wrapper.FullName, name), replacement, ct);
                await File.WriteAllBytesAsync(Path.Combine(data.FullName, name), original, ct);
            }
            var input = package;
            if (nestedZip)
            {
                var child = Path.Combine(root.FullName, "inner.zip");
                ZipFile.CreateFromDirectory(package, child);
                input = Path.Combine(root.FullName, "outer.zip");
                using var zip = ZipFile.Open(input, ZipArchiveMode.Create);
                zip.CreateEntryFromFile(child, "nested/transport.zip");
            }

            var inspector = new ArchiveInspector();
            var intake = new GameModIntakeService(manager, state, () => [unavailable, game], inspector);
            var receipt = await intake.ImportPathAsync(input, ct);
            Assert.Equal(0, receipt.Routed);
            Assert.Equal(1, receipt.NeedsReview);
            var review = Assert.Single(receipt.Items);
            Assert.Contains("paired player asset package", review.Reason);
            Assert.Equal(1, (await intake.AssignReviewedPackageAsync(review, game.Id, ct)).Routed);
            var paths = GameModStorage.Resolve(manager, game);
            Assert.False(Directory.Exists(GameModStorage.Resolve(manager, unavailable).InboxRoot));

            await db.InitializeAsync(ct);
            var blobs = new BlobStore(Path.Combine(manager, "blobs"), db);
            var hashing = new HashingService();
            var catalog = new CatalogService(db, new ModScanner(db, blobs, hashing, game), paths.InstalledRoot);
            var snapshots = new PlannerSnapshotRepository(db);
            var inbox = new SmartInboxService(db, inspector, catalog, new NexusMetadataService(db, snapshots, state, game),
                new AutoCategoryService(db), paths.InboxRoot, paths.InstalledRoot);
            Assert.Equal(1, (await inbox.ProcessAsync(null, refreshMetadata: false, ct)).Imported);
            var mod = Assert.Single(await db.GetModsAsync(ct));
            Assert.False(mod.Enabled);
            await catalog.EnsureCapturedAsync([mod], ct);
            var snapshot = await snapshots.LoadAsync(ct);
            Assert.Equal(names.Select(name => PathRules.Normalize("root/data/pl/" + name)),
                snapshot.Files.Select(file => file.Path).Order(PathRules.Comparer), PathRules.Comparer);
            var plan = new DeploymentPlanner(new ConflictEngine(game), game).Build(snapshot with
                { Mods = [mod with { Enabled = true }] });
            Assert.False(plan.IsBlocked);
            Assert.Equal(2, plan.Changes.Count);
            var executor = new DeploymentExecutor(db, blobs, hashing, game.GameRoot);
            Assert.True((await executor.ApplyAsync(plan, "Selected player assets", ct: ct)).Success);
            foreach (var name in names)
                Assert.Equal(replacement, await File.ReadAllBytesAsync(Path.Combine(data.FullName, name), ct));

            Assert.True((await executor.UndoLastAsync(ct)).Success);
            foreach (var name in names)
            {
                Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(data.FullName, name), ct));
                Assert.Equal(replacement, await File.ReadAllBytesAsync(Path.Combine(wrapper.FullName, name), ct));
            }
        }
        finally
        {
            await using (var connection = await db.OpenAsync(CancellationToken.None))
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public async Task RegisteredProjectRootSurvivesArchiveImport(bool useInbox, bool transportWrapper, bool mixedRuntime)
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory();
        var db = new ManagerDatabase(Path.Combine(root.FullName, "state", "catalog.db"));
        try
        {
            var game = GameProfile.Generic("quartz", "Quartz", Path.Combine(root.FullName, "game"),
                "Quartz.exe", @"QuartzProject\Content\Paks", "unreal-paks");
            Directory.CreateDirectory(game.LiveModRoot);
            var paths = GameModStorage.Resolve(root.FullName, game);

            await db.InitializeAsync(ct);
            var scanner = new ModScanner(db, new BlobStore(Path.Combine(root.FullName, "blobs"), db),
                new HashingService(), game);
            var inspector = new ArchiveInspector();
            var intake = new GameModIntakeService(root.FullName, Path.Combine(root.FullName, "state"), () => [game], inspector);
            var catalog = new CatalogService(db, scanner, paths.InstalledRoot, paths.LegacyInstalledRoot,
                (dir, cancel) => intake.SelectableManagedFolders(dir, game, cancel));
            var zip = Path.Combine(root.FullName, "Quartz garment.zip");
            const string payload = "QuartzProject/Content/Paks/~mods/garment.pak";
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                var prefix = transportWrapper ? "download-wrapper/" : "";
                var pathsInArchive = mixedRuntime
                    ? new[] { payload, "QuartzProject/Binaries/Win64/ue4ss/Mods/Test/main.lua",
                        "QuartzProject/Content/Paks/LogicMods/recipe.pak", "QuartzProject/Content/Paks/~mods/garment.json" }
                    : [payload];
                foreach (var path in pathsInArchive)
                {
                    await using var body = archive.CreateEntry(prefix + path).Open();
                    await body.WriteAsync(new byte[] { 1, 2, 3 }, ct);
                }
            }
            if (useInbox)
            {
                var routing = await intake.ImportPathsAsync([zip], ct: ct);
                Assert.Equal(1, routing.Routed);
                var inbox = new SmartInboxService(db, inspector, catalog,
                    new NexusMetadataService(db, new PlannerSnapshotRepository(db), Path.Combine(root.FullName, "state"), game),
                    new AutoCategoryService(db), paths.InboxRoot, paths.InstalledRoot);
                var result = await inbox.ProcessAsync(null, refreshMetadata: false, ct);
                Assert.Equal(1, result.Imported);
            }
            else
            {
                var importer = new ArchiveImportService(inspector, catalog, paths.InstalledRoot);
                await importer.ImportAsync(zip, ct);
            }

            var mod = Assert.Single(await db.GetModsAsync(ct));
            Assert.False(mod.Enabled);
            Assert.True(File.Exists(Path.Combine(mod.SourcePath, payload)));
            if (mixedRuntime)
            {
                Assert.True(File.Exists(Path.Combine(mod.SourcePath, "QuartzProject/Binaries/Win64/ue4ss/Mods/Test/main.lua")));
                Assert.True(File.Exists(Path.Combine(mod.SourcePath, "QuartzProject/Content/Paks/LogicMods/recipe.pak")));
                Assert.True(File.Exists(Path.Combine(mod.SourcePath, "QuartzProject/Content/Paks/~mods/garment.json")));
            }
            else
            {
                await catalog.EnsureCapturedAsync([mod], ct);
                var captured = Assert.Single(await db.GetModFilesAsync(ct));
                Assert.Equal(@"root\QuartzProject\Content\Paks\~mods\garment.pak", captured.Path, ignoreCase: true);
            }
            Assert.Empty(Directory.GetFiles(game.GameRoot, "*", SearchOption.AllDirectories));
        }
        finally
        {
            await using (var connection = await db.OpenAsync(ct))
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
            root.Delete(true);
        }
    }
    [Theory]
    [InlineData("folder")]
    [InlineData("zip")]
    [InlineData("nested-zip")]
    public async Task MovieReplacementRoutesThroughInboxAndUndoPreservesBaseline(string transport)
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory();
        var manager = Path.Combine(root.FullName, "manager");
        var state = Path.Combine(manager, "state");
        var db = new ManagerDatabase(Path.Combine(state, "catalog.db"));
        try
        {
            var game = GameProfile.Generic("quartz", "Quartz", Path.Combine(root.FullName, "game"),
                "Quartz.exe", @"QzProject\Content\Paks", "unreal-paks");
            var paths = GameModStorage.Resolve(manager, game);
            const string movieRoot = "QzProject/Content/Movies/";
            string[] targets = [movieRoot + "Intro.mp4", movieRoot + "Splash/Logo.mp4"];
            foreach (var target in targets)
            {
                var installed = Path.Combine(game.GameRoot, target);
                Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
                await File.WriteAllTextAsync(installed, "baseline:" + target, ct);
            }

            var input = Path.Combine(root.FullName, "downloads");
            var extracted = Path.Combine(input, "batch", "nested", "movie replacement");
            foreach (var target in targets)
            {
                var packageFile = Path.Combine(extracted, target);
                Directory.CreateDirectory(Path.GetDirectoryName(packageFile)!);
                await File.WriteAllTextAsync(packageFile, "replacement:" + target, ct);
            }
            await File.WriteAllTextAsync(Path.Combine(extracted, "readme.txt"), "Overwrite the game movies.", ct);
            if (transport != "folder")
            {
                var inner = Path.Combine(root.FullName, "inner.zip");
                ZipFile.CreateFromDirectory(transport == "zip" ? extracted : input, inner);
                input = inner;
                if (transport == "nested-zip")
                {
                    input = Path.Combine(root.FullName, "outer.zip");
                    using var zip = ZipFile.Open(input, ZipArchiveMode.Create);
                    zip.CreateEntryFromFile(inner, "collection/downloads/movie.zip");
                }
            }

            var inspector = new ArchiveInspector();
            if (transport != "folder")
                Assert.True(ModBoundaryDiscovery.RequiresGlobalArchiveIntake(await inspector.InspectAsync(input, ct),
                    Path.GetFileNameWithoutExtension(input), game, hasFomod: false));
            var intake = new GameModIntakeService(manager, state, () => [game], inspector);
            var receipt = await intake.ImportPathAsync(input, ct);
            Assert.True(receipt.Routed == 1, string.Join(Environment.NewLine, receipt.Items.Select(item => item.Reason)));
            Assert.Equal(0, receipt.NeedsReview);

            await db.InitializeAsync(ct);
            var blobs = new BlobStore(Path.Combine(root.FullName, "blobs"), db);
            var hashing = new HashingService();
            var catalog = new CatalogService(db, new ModScanner(db, blobs, hashing, game), paths.InstalledRoot);
            var snapshots = new PlannerSnapshotRepository(db);
            var metadata = new NexusMetadataService(db, snapshots, state, game);
            var inbox = new SmartInboxService(db, inspector, catalog, metadata, new AutoCategoryService(db),
                paths.InboxRoot, paths.InstalledRoot);
            Assert.Equal(1, (await inbox.ProcessAsync(null, refreshMetadata: false, ct)).Imported);
            var mod = Assert.Single(await db.GetModsAsync(ct));
            Assert.False(mod.Enabled);
            await catalog.EnsureCapturedAsync([mod], ct);
            var snapshot = await snapshots.LoadAsync(ct);
            Assert.Equal(targets.Select(target => PathRules.Normalize("root/" + target)).Order(PathRules.Comparer),
                snapshot.Files.Select(file => file.Path).Order(PathRules.Comparer), PathRules.Comparer);
            var plan = new DeploymentPlanner(new ConflictEngine(game), game).Build(snapshot with
                { Mods = [mod with { Enabled = true }] });
            Assert.False(plan.IsBlocked);
            Assert.Equal(2, plan.Changes.Count);
            foreach (var target in targets)
                Assert.Equal("baseline:" + target, await File.ReadAllTextAsync(Path.Combine(game.GameRoot, target), ct));

            var executor = new DeploymentExecutor(db, blobs, hashing, game.GameRoot);
            Assert.True((await executor.ApplyAsync(plan, "Install movie replacements", ct: ct)).Success);
            foreach (var target in targets)
                Assert.Equal("replacement:" + target, await File.ReadAllTextAsync(Path.Combine(game.GameRoot, target), ct));
            Assert.True((await executor.UndoLastAsync(ct)).Success);
            foreach (var target in targets)
                Assert.Equal("baseline:" + target, await File.ReadAllTextAsync(Path.Combine(game.GameRoot, target), ct));
            Assert.Equal(2, Directory.GetFiles(game.GameRoot, "*", SearchOption.AllDirectories).Length);
            Assert.True(File.Exists(Path.Combine(extracted, "readme.txt")));
        }
        finally
        {
            db.ClearConnectionPool();
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MovieIntakeHoldsAnUnmappedFileOrMissingInstalledTarget(bool mixedPayload)
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var manager = Path.Combine(root.FullName, "manager");
            var source = Path.Combine(root.FullName, "source");
            var game = GameProfile.Generic("quartz", "Quartz", Path.Combine(root.FullName, "game"),
                "Quartz.exe", @"QzProject\Content\Paks", "unreal-paks");
            const string movie = "QzProject/Content/Movies/Intro.mp4";
            var sourceMovie = Path.Combine(source, movie);
            var gameMovie = Path.Combine(game.GameRoot, movie);
            Directory.CreateDirectory(Path.GetDirectoryName(sourceMovie)!);
            Directory.CreateDirectory(Path.GetDirectoryName(gameMovie)!);
            await File.WriteAllTextAsync(sourceMovie, "replacement", ct);
            if (mixedPayload)
            {
                await File.WriteAllTextAsync(gameMovie, "baseline", ct);
                await File.WriteAllTextAsync(Path.ChangeExtension(sourceMovie, ".ini"), "unmapped", ct);
            }
            var intake = new GameModIntakeService(manager, Path.Combine(manager, "state"), () => [game]);
            var receipt = await intake.ImportPathAsync(source, ct);
            Assert.Equal(0, receipt.Routed);
            Assert.Equal(1, receipt.NeedsReview);
            Assert.False(Directory.Exists(GameModStorage.Resolve(manager, game).InboxRoot));
            Assert.Equal(mixedPayload, File.Exists(gameMovie));
            Assert.Equal("replacement", await File.ReadAllTextAsync(sourceMovie, ct));
        }
        finally
        {
            root.Delete(true);
        }
    }

}
