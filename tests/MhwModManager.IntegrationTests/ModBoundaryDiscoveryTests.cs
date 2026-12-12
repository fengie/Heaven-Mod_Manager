using System.IO.Compression;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

/// <summary>
/// A dumped collection must be separated by package identity, not its enclosing folder.
/// Unknown or optional files must never be silently installed as another mod.
/// </summary>
public sealed class ModBoundaryDiscoveryTests : IDisposable
{
    private readonly string home = Path.Combine(Path.GetTempPath(), "umm-mod-boundaries-" + Guid.NewGuid().ToString("N"));
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    private IReadOnlyList<GameProfile> Games =>
    [
        GameProfile.MonsterHunterWorld(Path.Combine(home, "MHW")),
        GameProfile.Generic("nier-automata", "NieR:Automata", Path.Combine(home, "NieR"), "NieRAutomata.exe", "mods")
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Embedded_transport_in_a_loader_tree_gets_separate_review_without_staging(bool archiveInput)
    {
        const string transport = "mixed/wrapper/nativePC/backup/embedded.zip";
        string[] remainder =
        [
            "mixed/wrapper/nativePC/pl/armor/base.tex",
            "mixed/wrapper/nativePC/another/nativePC/pl/armor/other.tex",
            "mixed/wrapper/notes.txt"
        ];
        var inputFolder = Path.Combine(home, "collection");
        var nested = Path.Combine(inputFolder, transport);
        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
        CreateZip(nested, "nativePC/pl/armor/embedded.tex");
        foreach (var member in remainder)
        {
            var path = Path.Combine(inputFolder, member);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, member, TestToken);
        }

        var input = inputFolder;
        if (archiveInput)
        {
            input = Path.Combine(home, "collection.zip");
            using var zip = ZipFile.Open(input, ZipArchiveMode.Create);
            foreach (var member in remainder.Append(transport))
                zip.CreateEntryFromFile(Path.Combine(inputFolder, member), member);
        }

        var original = await File.ReadAllBytesAsync(archiveInput ? input : nested, TestToken);
        var manager = Path.Combine(home, "Manager");
        var service = new GameModIntakeService(manager, Path.Combine(manager, "State"), () => Games);
        var report = await service.ImportPathAsync(input, TestToken);
        Assert.Equal(2, report.NeedsReview);
        Assert.Equal(0, report.Routed);
        Assert.Equal(0, report.AlreadyPresent);
        var label = archiveInput ? input + "!/" + transport : Path.GetFullPath(nested);
        Assert.Single(report.Items, item => item.SourcePath == label);
        foreach (var item in report.Items)
        {
            Assert.True(item.RequiresLayoutReview);
            Assert.NotNull(item.LayoutReview);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                service.AssignReviewedPackageAsync(item, Games[0].Id, TestToken));
        }
        var candidates = ModBoundaryDiscovery.Discover(remainder.Append(transport)).Candidates;
        Assert.Collection(candidates,
            loose => Assert.Equal(remainder.Order(), loose.Files!.Order()),
            archive => Assert.Equal(new[] { transport }, archive.Files));
        var preview = ModLayoutPreview.Inspect(ModBoundaryDiscovery.Discover(remainder.Append(transport)), Games[0], TestToken);
        Assert.Single(preview.Groups, group => group.Kind == ModLayoutGroupKind.ArchiveReview &&
            group.RelativePath == transport && group.Files.SequenceEqual(new[] { transport }));
        Assert.Equal(remainder.Append(transport).Order(), preview.Groups.SelectMany(group => group.Files).Order());
        Assert.False(Directory.Exists(GameModStorage.Resolve(manager, Games[0]).InboxRoot));
        Assert.Equal(original, await File.ReadAllBytesAsync(archiveInput ? input : nested, TestToken));
    }

    [Fact]
    public async Task NativePc_layouts_with_shared_destinations_remain_separately_reviewable()
    {
        const string original = "nativePC/pl/armor/base.tex";
        const string alternative = "alternate/nativePC/pl/armor/base.tex";
        const string separate = "extra/nativePC/pl/armor/extra.tex";
        Directory.CreateDirectory(home);
        var path = Path.Combine(home, "layouts.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (var member in new[] { original, alternative, separate })
                using (var entry = new StreamWriter(zip.CreateEntry(member).Open()))
                    entry.Write(member);

        var boundaries = ModBoundaryDiscovery.Discover([original, alternative, separate]).Candidates;
        Assert.Equal(3, boundaries.Count);
        Assert.All(boundaries, boundary =>
        {
            Assert.Equal(ModBoundaryKind.Review, boundary.Kind);
            Assert.True(boundary.RequiresLayoutReview);
        });
        Assert.Equal(new[] { original }, Assert.Single(boundaries, row => row.RelativePath == "nativePC").Files);
        Assert.Equal(new[] { alternative }, Assert.Single(boundaries, row => row.RelativePath == "alternate/nativePC").Files);
        Assert.Equal(new[] { separate }, Assert.Single(boundaries, row => row.RelativePath == "extra/nativePC").Files);
        Assert.Equal(2, boundaries.Count(row => row.Evidence.Contains("1 shared destination", StringComparison.Ordinal)));

        var manager = Path.Combine(home, "Manager");
        var service = new GameModIntakeService(manager, Path.Combine(manager, "State"), () => Games);
        var scan = await service.ImportPathAsync(path, TestToken);
        Assert.Equal(3, scan.NeedsReview);
        Assert.Equal(0, scan.Routed);
        Assert.All(scan.Items, item => Assert.True(item.RequiresLayoutReview));
        Assert.False(Directory.Exists(GameModStorage.Resolve(manager, Games[0]).InboxRoot));

        var preview = ModLayoutPreview.Inspect(ModBoundaryDiscovery.Discover([original, alternative, separate]), Games[0], TestToken);
        Assert.Equal(3, preview.Groups.Count);
        Assert.Equal(new[] { original, alternative, separate }.Order(),
            preview.Groups.SelectMany(group => group.Files).Order());
        Assert.Equal(2, preview.Groups.Count(group => group.Reason.Contains("1 shared destination", StringComparison.Ordinal)));
        Assert.Equal(2, preview.Groups.Count(group => group.SharedDestinations.SequenceEqual(new[] { original })));
        Assert.Equal(2, scan.Items.Count(item => item.LayoutReview?.SharedDestinations.SequenceEqual(new[] { original }) == true));
    }

    [Theory]
    [InlineData("")]
    [InlineData("backups/collection/package/")]
    public async Task NativePc_relative_armor_is_discovered_without_losing_its_player_directory(string prefix)
    {
        Directory.CreateDirectory(home);
        string[] assets =
        [
            "pl/f_equip/pl009_0000/wst/mod/waist.mod3",
            "pl/f_equip/pl009_0000/wst/mod/waist.mrl3",
            "pl/f_equip/pl009_0000/wst/mod/waist.ccl",
            "pl/f_equip/pl009_0000/wst/mod/waist.ctc",
            "pl/f_equip/pl009_0000/helm/mod/helmet.mod3",
            "pl/f_equip/pl009_0000/helm/mod/helmet.evhl",
            "pl/f_equip/pl009_0000/body/mod/body.mod3",
            "pl/f_equip/pl009_0000/body/mod/body.evbd",
            "pl/f_equip/pl009_0000/arm/mod/arms.mod3",
            "pl/f_equip/pl009_0000/arm/mod/arms.evam",
            "pl/f_equip/pl009_0000/body/epv/body.epv3",
            "pl/f_equip/pl009_0000/arm/sound/arms.wwbk"
        ];
        var input = Path.Combine(home, "armor.zip");
        CreateZip(input, assets.Select(path => prefix + path).ToArray());
        using (var archive = ZipFile.Open(input, ZipArchiveMode.Update))
            archive.CreateEntry(prefix + "pl/f_equip/");
        var original = await File.ReadAllBytesAsync(input, TestToken);
        var game = Games[0];
        var manager = Path.Combine(home, "Manager");
        var library = GameModStorage.Resolve(manager, game);
        var inspector = new ArchiveInspector();
        var service = new GameModIntakeService(manager, Path.Combine(manager, "State"), () => Games, inspector);
        var report = await service.ImportPathAsync(input, TestToken);
        Assert.Equal(1, report.Routed);
        Assert.Equal(game.Id, Assert.Single(report.Items).GameId);

        var db = new ManagerDatabase(Path.Combine(home, "db", "manager.db"));
        await db.InitializeAsync(TestToken);
        var blobs = new BlobStore(Path.Combine(home, "blobs"), db);
        var scanner = new ModScanner(db, blobs, new HashingService(), game);
        var catalog = new CatalogService(db, scanner, library.InstalledRoot, library.LegacyInstalledRoot);
        var inspection = await inspector.InspectAsync(input, TestToken);
        Assert.Equal(prefix.Length > 0, ModBoundaryDiscovery.RequiresGlobalArchiveIntake(inspection, "armor", game, false));
        Assert.True(ModBoundaryDiscovery.RequiresGlobalArchiveIntake(inspection, "armor", Games[1], false));
        if (prefix.Length == 0)
            await new ArchiveImportService(inspector, catalog, library.InstalledRoot).ImportAsync(input, TestToken);
        else
        {
            var staged = Assert.Single(Directory.GetDirectories(library.InboxRoot));
            Directory.CreateDirectory(library.InstalledRoot);
            Directory.Move(staged, Path.Combine(library.InstalledRoot, "approved"));
            await catalog.RefreshFoldersAsync(TestToken);
        }

        var mod = Assert.Single(await db.GetModsAsync(TestToken));
        var captured = await scanner.CaptureAsync(mod, TestToken);
        Assert.Equal(assets.Select(path => @"nativePC\" + path.Replace('/', '\\')).Order(),
            captured.Select(file => file.Path).Order());
        Assert.All(captured.Where(file => file.Path.EndsWith(".evam", StringComparison.OrdinalIgnoreCase)),
            file => Assert.Equal(FileClass.Structural, file.FileClass));
        Assert.Equal(original, await File.ReadAllBytesAsync(input, TestToken));
    }

    [Theory]
    [InlineData("pl/f_equip/pl009_0000/wst/mod/waist.dll")]
    [InlineData("pl/other/pl009_0000/wst/mod/waist.mod3")]
    [InlineData("pl/f_equip/pl009_0000/wst/mod/waist.ccl")]
    public void Rootless_armor_inference_requires_a_known_asset_layout_and_primary_member(string path)
    {
        var detection = GameModIntakeClassifier.Classify(Games, "anonymous", [path]);
        Assert.Equal(GameModIntakeKind.Unknown, detection.Kind);
    }

    [Theory]
    [InlineData("pl/f_equip/pl009_0000/wst/mod/waist.evhl")]
    [InlineData("pl/f_equip/pl009_0000/helm/tex/helmet.evhl")]
    [InlineData("pl/f_equip/pl009_0000/helm/mod/helmet.backup")]
    [InlineData("pl/f_equip/pl009_0000/body/sound/body.epv3")]
    [InlineData("pl/f_equip/pl009_0000/arm/epv/arms.wwbk")]
    public void Rootless_armor_does_not_guess_where_an_unrecognized_companion_belongs(string path)
    {
        var detection = GameModIntakeClassifier.Classify(Games, "anonymous",
            ["pl/f_equip/pl009_0000/helm/mod/helmet.mod3", path]);
        Assert.Equal(GameModIntakeKind.Unknown, detection.Kind);
    }

    [Fact]
    public void Rootless_armor_effect_can_be_the_only_payload()
    {
        string[] files = ["pl/f_equip/pl009_0000/body/epv/body.epv3"];
        var found = Assert.Single(ModBoundaryDiscovery.Discover(files).Candidates);
        Assert.Equal(ModBoundaryKind.Folder, found.Kind);
        Assert.Equal(".", found.RelativePath);
        var detected = GameModIntakeClassifier.Classify(Games, "anonymous", files);
        Assert.Equal("monster-hunter-world", detected.GameId);
    }

    [Theory]
    [InlineData("Project_Plague/Content/Paks/~mods/costume.pak", "wuchang-fallen-feathers")]
    [InlineData("nativePC/pl/armor/costume.tex", "monster-hunter-world")]
    public async Task Single_rooted_package_uses_its_own_game_and_strips_only_transport_wrappers(
        string target, string gameId)
    {
        Directory.CreateDirectory(home);
        var wuchang = GameProfile.Generic("wuchang-fallen-feathers", "WUCHANG: Fallen Feathers",
            Path.Combine(home, "Wuchang"), "Project_Plague.exe", @"Project_Plague\Content\Paks\~mods", "unreal-paks");
        var games = Games.Append(wuchang).ToArray();
        var intended = games.Single(game => game.Id == gameId);
        var wrong = games.Single(game => game.Id == "nier-automata");
        const string name = "Collection";
        var file = Path.Combine(home, name + ".zip");
        CreateZip(file, "uploads/season/archive/" + target);
        var original = await File.ReadAllBytesAsync(file, TestToken);
        var inspector = new ArchiveInspector();
        var info = await inspector.InspectAsync(file, TestToken);

        Assert.True(ModBoundaryDiscovery.RequiresGlobalArchiveIntake(info, name, intended, hasFomod: false));
        Assert.True(ModBoundaryDiscovery.RequiresGlobalArchiveIntake(info, name, wrong, hasFomod: false));

        var manager = Path.Combine(home, "Manager");
        var intake = new GameModIntakeService(manager, Path.Combine(manager, "State"), () => games, inspector);
        var report = await intake.ImportPathAsync(file, TestToken);
        Assert.Equal(1, report.Routed);
        Assert.Equal(gameId, Assert.Single(report.Items).GameId);
        var inbox = GameModStorage.Resolve(manager, intended).InboxRoot;
        var package = Assert.Single(Directory.GetDirectories(inbox));
        var staged = Assert.Single(Directory.GetFiles(package, "*", SearchOption.AllDirectories));
        Assert.Equal(target, Path.GetRelativePath(package, staged).Replace('\\', '/'));
        Assert.Equal(original, await File.ReadAllBytesAsync(file, TestToken));
        Assert.False(Directory.Exists(GameModStorage.Resolve(manager, wrong).InboxRoot));

        var unwrapped = info with { Entries = [new ArchiveEntryInfo(target, 1, false)] };
        Assert.False(ModBoundaryDiscovery.RequiresGlobalArchiveIntake(unwrapped, name, intended, hasFomod: false));
        Assert.True(ModBoundaryDiscovery.RequiresGlobalArchiveIntake(unwrapped, name, wrong, hasFomod: false));
    }

    [Fact]
    public void Authored_alternative_parameters_keep_companions_and_situational_choices_together()
    {
        var result = ModBoundaryDiscovery.Discover([
            "README.txt", "desktop.ini", "90 FOV/1v1/wideA.pak", "90 FOV/1v1/wideA.sig",
            "105 FOV/1v1/wideB.pak", "105 FOV/1v1/wideB.sig",
            "NoFixedCam/helper.pak", "Other/Fixed/Level.pak"
        ]);
        Assert.Equal(ModBoundaryKind.Review, Assert.Single(result.Candidates).Kind);
    }

    [Fact]
    public void Signed_complete_iostore_groups_are_consistent_across_project_mounts()
    {
        foreach (var project in new[] { "SB", "AnotherProject" })
        {
            var mount = project + "/Content/Paks/~mods/";
            string[] stems = ["Robe", "Hair"];
            string[] extensions = [".pak", ".sig", ".utoc", ".ucas"];
            var paths = stems.SelectMany(stem => extensions.Select(ext => mount + stem + ext)).ToArray();
            var groups = ModBoundaryDiscovery.Discover(paths).Candidates;
            Assert.Equal(2, groups.Count);
            Assert.All(groups, group =>
            {
                Assert.Equal(ModBoundaryKind.FileSet, group.Kind);
                Assert.Equal(4, group.Files!.Count);
            });
        }
    }

    [Fact]
    public void Loose_parent_payload_does_not_hide_independent_flat_children()
    {
        var result = ModBoundaryDiscovery.Discover([
            "loose.pak", "First/armor.pak", "First/armor.sig", "Second/hat.pak",
            "Choices/option1.pak", "Choices/option2.pak"
        ]);
        Assert.Equal(["First", "Second"], result.Candidates.Where(c => c.Kind == ModBoundaryKind.Folder)
            .Select(c => c.RelativePath));
        Assert.Contains("loose.pak", result.Candidates.Single(c => c.RelativePath == ".").Evidence, StringComparison.Ordinal);
        Assert.Equal([".", "Choices"], result.Candidates.Where(c => c.Kind == ModBoundaryKind.Review)
            .Select(c => c.RelativePath));
    }

    [Fact]
    public void Finished_package_with_editor_project_is_one_assignable_package()
    {
        var files = new[] { "outfit.pak", "outfit.sig", "readme.txt", "sources/CJ.blend",
            "sources/UEProject/CJ/CJ.uproject", "sources/UEProject/CJ/Content/Mesh.uasset" };
        var package = Assert.Single(ModBoundaryDiscovery.Discover(files).Candidates);
        Assert.Equal(ModBoundaryKind.Folder, package.Kind);
        Assert.Equal(".", package.RelativePath);
        foreach (var foreign in new[] { "Extras/runtime.dll", "sources/Extras/other.pak", "sources/download.zip",
                "sources/another/mod-intake.json", "sources/another/BepInEx/plugins/independent.dll" })
            Assert.DoesNotContain(ModBoundaryDiscovery.Discover(files.Append(foreign)).Candidates,
                c => c.RelativePath == "." && c.Kind == ModBoundaryKind.Folder);
    }

    [Fact]
    public void Two_independent_package_roots_are_not_combined_with_a_readme()
    {
        var result = ModBoundaryDiscovery.Discover(
        [
            "Armor A/nativePC/pl/armor/first.tex",
            "Weapon B/nativePC/pl/wp/second.tex",
            "README.md"
        ]);

        Assert.Collection(result.Candidates,
            candidate => Assert.Equal("Armor A", candidate.RelativePath),
            candidate => Assert.Equal("Weapon B", candidate.RelativePath));
        Assert.All(result.Candidates, candidate => Assert.Equal(ModBoundaryKind.Folder, candidate.Kind));
    }

    [Fact]
    public void Nested_collection_wrapper_does_not_hide_mod_boundaries()
    {
        var result = ModBoundaryDiscovery.Discover(
        [
            "Downloads/Collection/Armor A/nativePC/pl/first.tex",
            "Downloads/Collection/Weapon B/nativePC/wp/second.tex"
        ]);

        Assert.Collection(result.Candidates,
            candidate => Assert.Equal("Downloads/Collection/Armor A", candidate.RelativePath),
            candidate => Assert.Equal("Downloads/Collection/Weapon B", candidate.RelativePath));
    }

    [Fact]
    public void One_mod_with_multiple_payload_subfolders_stays_one_mod()
    {
        var result = ModBoundaryDiscovery.Discover(
        [
            "nativePC/pl/armor/first.tex",
            "nativePC/pl/wp/second.tex",
            "config/settings.json",
            "README.txt"
        ]);

        var only = Assert.Single(result.Candidates);
        Assert.Equal(".", only.RelativePath);
        Assert.Equal(ModBoundaryKind.Folder, only.Kind);
    }

    [Fact]
    public void Installer_variants_are_not_misidentified_as_independent_mods()
    {
        var fomod = ModBoundaryDiscovery.Discover(
        [
            "fomod/ModuleConfig.xml",
            "options/Armor A/nativePC/armor.tex",
            "options/Armor B/nativePC/armor.tex"
        ]);
        Assert.Equal(ModBoundaryKind.Review, Assert.Single(fomod.Candidates).Kind);

        var alternatives = ModBoundaryDiscovery.Discover(
        [
            "High Resolution/nativePC/armor.tex",
            "Low Resolution/nativePC/armor.tex"
        ]);
        Assert.Equal(ModBoundaryKind.Review, Assert.Single(alternatives.Candidates).Kind);
    }

    [Fact]
    public void Separate_nested_archives_are_independent_inputs()
    {
        var result = ModBoundaryDiscovery.Discover(
        [
            "Pack/MHW Armor.zip",
            "Pack/NieR Outfit.7z",
            "Pack/Readme.txt"
        ]);

        Assert.Collection(result.Candidates,
            candidate => Assert.Equal("Pack/MHW Armor.zip", candidate.RelativePath),
            candidate => Assert.Equal("Pack/NieR Outfit.7z", candidate.RelativePath));
        Assert.All(result.Candidates, candidate => Assert.Equal(ModBoundaryKind.Archive, candidate.Kind));
    }

    [Fact]
    public void Unattributed_root_files_stay_in_review_instead_of_disappearing()
    {
        var result = ModBoundaryDiscovery.Discover(["ModA.dll", "ModB.dll"]);
        Assert.Equal(ModBoundaryKind.Review, Assert.Single(result.Candidates).Kind);
    }

    [Fact]
    public async Task One_shot_folder_import_separates_nested_mods_and_keeps_originals()
    {
        var input = Path.Combine(home, "incoming");
        var bundle = Path.Combine(input, "Bundle");
        var a = Path.Combine(bundle, "MHW Armor", "nativePC", "pl", "armor", "armor.tex");
        var b = Path.Combine(bundle, "MHW Weapon", "nativePC", "pl", "wp", "weapon.tex");
        Directory.CreateDirectory(Path.GetDirectoryName(a)!);
        Directory.CreateDirectory(Path.GetDirectoryName(b)!);
        await File.WriteAllTextAsync(a, "armor", TestToken);
        await File.WriteAllTextAsync(b, "weapon", TestToken);
        await File.WriteAllTextAsync(Path.Combine(bundle, "README.md"), "mod collection", TestToken);

        var service = new GameModIntakeService(Path.Combine(home, "Manager"), Path.Combine(home, "Manager", "State"), () => Games);
        var first = await service.ImportPathAsync(input, TestToken);
        Assert.Equal(2, first.Routed);
        var inbox = Path.Combine(home, "Manager", "Mods by Game", "monster-hunter-world", "Inbox");
        Assert.Equal(2, Directory.GetDirectories(inbox).Length);
        Assert.True(File.Exists(a));
        Assert.True(File.Exists(b));

        var repeat = await service.ImportPathAsync(input, TestToken);
        Assert.Equal(0, repeat.Routed);
        Assert.Equal(2, repeat.AlreadyPresent);
    }

    [Fact]
    public async Task Multi_mod_zip_imports_two_independent_packages_without_discarding_source()
    {
        var input = Path.Combine(home, "outer.zip");
        Directory.CreateDirectory(home);
        CreateZip(input,
            "Armor A/nativePC/pl/armor/armor.tex",
            "Weapon B/nativePC/pl/wp/weapon.tex",
            "README.md");

        var service = new GameModIntakeService(Path.Combine(home, "Manager"), Path.Combine(home, "Manager", "State"), () => Games);
        var result = await service.ImportPathAsync(input, TestToken);

        Assert.Equal(2, result.Routed);
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(home, "Manager", "Mods by Game", "monster-hunter-world", "Inbox")).Length);
        Assert.True(File.Exists(input));
        var again = await service.ImportPathAsync(input, TestToken);
        Assert.Equal(2, again.AlreadyPresent);
        Assert.Equal(0, again.Routed);
    }

    [Fact]
    public async Task Mixed_game_nested_archives_are_routed_per_child_not_per_outer_pack()
    {
        var input = Path.Combine(home, "outer.zip");
        Directory.CreateDirectory(home);
        var mhw = CreateZipBytes("nativePC/pl/armor/armor.tex");
        var nier = CreateZipBytes("mods/outfit.dds");
        using (var outer = ZipFile.Open(input, ZipArchiveMode.Create))
        {
            using (var entry = outer.CreateEntry("MHW Armor.zip").Open())
                await entry.WriteAsync(mhw, TestToken);
            using (var entry = outer.CreateEntry("NieR Automata Outfit.zip").Open())
                await entry.WriteAsync(nier, TestToken);
        }

        var service = new GameModIntakeService(Path.Combine(home, "Manager"), Path.Combine(home, "Manager", "State"), () => Games);
        var result = await service.ImportPathAsync(input, TestToken);

        Assert.Equal(2, result.Routed);
        Assert.Single(Directory.GetFiles(Path.Combine(home, "Manager", "Mods by Game", "monster-hunter-world", "Inbox")));
        Assert.Single(Directory.GetFiles(Path.Combine(home, "Manager", "Mods by Game", "nier-automata", "Inbox")));
        Assert.True(File.Exists(input));
    }

    [Fact]
    public async Task Fomod_archive_is_held_for_review_without_publication()
    {
        var input = Path.Combine(home, "fomod.zip");
        Directory.CreateDirectory(home);
        CreateZip(input, "fomod/ModuleConfig.xml", "options/Armor/nativePC/pl/armor.tex");
        var service = new GameModIntakeService(Path.Combine(home, "Manager"), Path.Combine(home, "Manager", "State"), () => Games);

        var result = await service.ImportPathAsync(input, TestToken);

        Assert.Equal(0, result.Routed);
        Assert.Equal(1, result.NeedsReview);
        Assert.True(File.Exists(input));
    }

    [Fact]
    public async Task Loose_unknown_files_do_not_hide_independent_archive_mods()
    {
        var input = Path.Combine(home, "mixed");
        Directory.CreateDirectory(input);
        CreateZip(Path.Combine(input, "MHW Armor.zip"), "nativePC/pl/armor/armor.tex");
        await File.WriteAllTextAsync(Path.Combine(input, "unknown.bin"), "unidentified", TestToken);
        var service = new GameModIntakeService(Path.Combine(home, "Manager"),
            Path.Combine(home, "Manager", "State"), () => Games);

        var result = await service.ImportPathAsync(input, TestToken);

        Assert.Equal(1, result.Routed);
        Assert.Equal(1, result.NeedsReview);
        Assert.True(File.Exists(Path.Combine(input, "unknown.bin")));
        Assert.True(File.Exists(Path.Combine(input, "MHW Armor.zip")));
    }

    [Fact]
    public void Loose_file_and_nested_docs_do_not_mask_independent_archive_inputs()
    {
        var discovery = ModBoundaryDiscovery.Discover(
        [
            "MHW Armor.zip",
            "NieR Automata Outfit.7z",
            "unknown.bin",
            "Screenshots/preview.png"
        ]);

        Assert.Equal(2, discovery.Candidates.Count(x => x.Kind == ModBoundaryKind.Archive));
        Assert.Contains(discovery.Candidates, x => x.Kind == ModBoundaryKind.Archive
            && x.RelativePath == "MHW Armor.zip");
        Assert.Contains(discovery.Candidates, x => x.Kind == ModBoundaryKind.Archive
            && x.RelativePath == "NieR Automata Outfit.7z");
        Assert.Single(discovery.Candidates, x => x.Kind == ModBoundaryKind.Review);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_deep_archive_remains_discoverable_beside_unattributed_files(bool zippedCollection)
    {
        var input = Path.Combine(home, "Collection" + (zippedCollection ? ".zip" : ""));
        const string member = "Downloads/Backup/Batch/MHW Armor.zip";
        var payload = CreateZipBytes("nativePC/pl/armor/armor.tex");
        byte[]? original = null;
        if (zippedCollection)
        {
            Directory.CreateDirectory(home);
            using (var collection = ZipFile.Open(input, ZipArchiveMode.Create))
            {
                collection.CreateEntry("unknown.bin");
                collection.CreateEntry("Loose/unverified.dll");
                using var stream = collection.CreateEntry(member).Open();
                await stream.WriteAsync(payload, TestToken);
            }
            original = await File.ReadAllBytesAsync(input, TestToken);
        }
        else
        {
            Directory.CreateDirectory(Path.Combine(input, "Downloads", "Backup", "Batch"));
            Directory.CreateDirectory(Path.Combine(input, "Loose"));
            await File.WriteAllBytesAsync(Path.Combine(input, "unknown.bin"), [1], TestToken);
            await File.WriteAllBytesAsync(Path.Combine(input, "Loose", "unverified.dll"), [2], TestToken);
            await File.WriteAllBytesAsync(Path.Combine(input, member), payload, TestToken);
        }

        var manager = Path.Combine(home, "Manager");
        var state = Path.Combine(manager, "State");
        var service = new GameModIntakeService(manager, state, () => Games);
        var report = await service.ImportPathAsync(input, TestToken);

        Assert.Equal(1, report.Routed);
        Assert.Equal(1, report.NeedsReview);
        var routed = Assert.Single(report.Items, item => item.Status == GameModIntakeStatus.Routed);
        Assert.EndsWith(member, routed.SourcePath.Replace('\\', '/'), StringComparison.Ordinal);
        var staged = Assert.Single(Directory.GetFiles(Path.Combine(manager, "Mods by Game", "monster-hunter-world", "Inbox")));
        Assert.Equal(payload, await File.ReadAllBytesAsync(staged, TestToken));
        var replay = await new GameModIntakeService(manager, state, () => Games).ImportPathAsync(input, TestToken);
        Assert.Equal(1, replay.AlreadyPresent);
        Assert.Equal(1, replay.NeedsReview);
        if (zippedCollection)
            Assert.Equal(original, await File.ReadAllBytesAsync(input, TestToken));
        else
        {
            Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(input, member), TestToken));
            Assert.True(File.Exists(Path.Combine(input, "Loose", "unverified.dll")));
            Assert.True(File.Exists(Path.Combine(input, "unknown.bin")));
        }
    }

    [Theory]
    [InlineData("manifest.json")]
    [InlineData("fomod/ModuleConfig.xml")]
    [InlineData("nativePC/pl/armor/base.tex")]
    public void Collection_fallback_does_not_split_a_deep_archive_from_a_known_package_boundary(string outerMember)
    {
        var discovery = ModBoundaryDiscovery.Discover(
            [outerMember, "unknown.bin", "Downloads/Backup/Batch/MHW Armor.zip"]);
        Assert.Equal(ModBoundaryKind.Review, Assert.Single(discovery.Candidates).Kind);
    }

    [Fact]
    public void Direct_package_manifest_or_loader_root_still_blocks_unsafe_archive_splitting()
    {
        var manifest = ModBoundaryDiscovery.Discover(
        [
            "manifest.json",
            "MHW Armor.zip",
            "unknown.bin",
            "Extras/notes.txt"
        ]);
        Assert.Equal(ModBoundaryKind.Review, Assert.Single(manifest.Candidates).Kind);

        var loader = ModBoundaryDiscovery.Discover(
        [
            "nativePC/pl/armor/test.tex",
            "MHW Armor.zip",
            "unknown.bin",
            "Extras/notes.txt"
        ]);
        Assert.Equal(ModBoundaryKind.Review, Assert.Single(loader.Candidates).Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Case_distinct_sibling_package_roots_stay_in_review_without_holding_an_independent_mod(bool reverse)
    {
        Directory.CreateDirectory(home);
        var input = Path.Combine(home, "Collection.zip");
        string[] entries =
        [
            "Armor/nativePC/pl/armor/first.tex",
            "armor/nativePC/pl/armor/second.tex",
            "Weapon/nativePC/wp/weapon.tex"
        ];
        CreateZip(input, reverse ? entries.Reverse().ToArray() : entries);
        var original = await File.ReadAllBytesAsync(input, TestToken);
        var manager = Path.Combine(home, "Manager");
        var state = Path.Combine(manager, "State");
        var service = new GameModIntakeService(manager, state, () => Games);

        var report = await service.ImportPathAsync(input, TestToken);
        Assert.Equal(1, report.Routed);
        var review = Assert.Single(report.Items, item => item.Status == GameModIntakeStatus.NeedsReview);
        Assert.EndsWith("!/Armor", review.SourcePath, StringComparison.Ordinal);
        Assert.Contains("collide by case", review.Reason, StringComparison.OrdinalIgnoreCase);
        var package = Assert.Single(Directory.GetDirectories(
            Path.Combine(manager, "Mods by Game", "monster-hunter-world", "Inbox")));
        var payload = Assert.Single(Directory.EnumerateFiles(package, "*.tex", SearchOption.AllDirectories));
        Assert.Equal("weapon.tex", Path.GetFileName(payload));

        var restarted = new GameModIntakeService(manager, state, () => Games);
        var replay = await restarted.ImportPathAsync(input, TestToken);
        Assert.Equal(1, replay.AlreadyPresent);
        Assert.Equal(review, Assert.Single(replay.Items, item => item.Status == GameModIntakeStatus.NeedsReview));
        Assert.Equal(original, await File.ReadAllBytesAsync(input, TestToken));
    }

    [Theory]
    [InlineData(true, false, 2, 1)]
    [InlineData(true, true, 1, 2)]
    [InlineData(false, false, 1, 2)]
    public async Task Explicit_bulk_folder_preserves_independent_direct_archive_budgets(
        bool bulk, bool nested, int expectedRouted, int expectedReview)
    {
        var input = Path.Combine(home, "mixed-downloads");
        var downloads = nested ? Path.Combine(input, "Collection") : input;
        Directory.CreateDirectory(downloads);
        var armor = Path.Combine(downloads, "MHW Armor.zip");
        var outfit = Path.Combine(downloads, "NieR Automata Outfit.zip");
        var unknown = Path.Combine(downloads, "unknown.bin");
        CreateZip(armor, "nativePC/pl/armor/armor.tex");
        CreateZip(outfit, "mods/outfit.dds");
        await File.WriteAllTextAsync(unknown, "unattributed", TestToken);
        var armorBytes = await File.ReadAllBytesAsync(armor, TestToken);
        var outfitBytes = await File.ReadAllBytesAsync(outfit, TestToken);
        // Either standalone archive fits, but the two cannot fit the same
        // collection budget. Use small real archives instead of GiB fixtures.
        var budget = Math.Max(armorBytes.LongLength, outfitBytes.LongLength);
        var manager = Path.Combine(home, "Manager");
        var state = Path.Combine(manager, "State");
        var service = new GameModIntakeService(manager, state, () => Games,
            collectionCopyBudget: budget);

        var first = bulk ? await service.ImportPathsAsync([input], ct: TestToken)
            : await service.ImportPathAsync(input, TestToken);
        Assert.Equal(expectedRouted, first.Routed);
        Assert.Equal(expectedReview, first.NeedsReview);
        Assert.Equal(armorBytes, await File.ReadAllBytesAsync(armor, TestToken));
        Assert.Equal(outfitBytes, await File.ReadAllBytesAsync(outfit, TestToken));
        Assert.Equal("unattributed", await File.ReadAllTextAsync(unknown, TestToken));

        if (bulk && !nested)
        {
            var review = Assert.Single(first.Items, item => item.Status == GameModIntakeStatus.NeedsReview);
            Assert.Equal(unknown, review.SourcePath);
            Assert.Single(Directory.GetFiles(Path.Combine(manager, "Mods by Game", "monster-hunter-world", "Inbox")));
            Assert.Single(Directory.GetFiles(Path.Combine(manager, "Mods by Game", "nier-automata", "Inbox")));
            var replay = await new GameModIntakeService(manager, state, () => Games,
                collectionCopyBudget: budget).ImportPathsAsync([input], ct: TestToken);
            Assert.Equal(0, replay.Routed);
            Assert.Equal(2, replay.AlreadyPresent);
            Assert.Equal(1, replay.NeedsReview);
        }
    }

    [Fact]
    public async Task Mixed_folder_archives_route_even_with_unrelated_loose_files_and_nested_docs()
    {
        var input = Path.Combine(home, "mixed-archives-and-docs");
        Directory.CreateDirectory(input);
        CreateZip(Path.Combine(input, "MHW Armor.zip"), "nativePC/pl/armor/armor.tex");
        CreateZip(Path.Combine(input, "NieR Automata Outfit.zip"), "mods/outfit.dds");
        await File.WriteAllTextAsync(Path.Combine(input, "unknown.bin"), "unidentified", TestToken);
        var docs = Path.Combine(input, "Screenshots");
        Directory.CreateDirectory(docs);
        await File.WriteAllTextAsync(Path.Combine(docs, "preview.png"), "preview", TestToken);

        var manager = Path.Combine(home, "Manager");
        var service = new GameModIntakeService(manager, Path.Combine(manager, "State"), () => Games);
        var first = await service.ImportPathAsync(input, TestToken);

        Assert.Equal(2, first.Routed);
        Assert.Equal(1, first.NeedsReview);
        Assert.Single(Directory.GetFiles(Path.Combine(manager, "Mods by Game", "monster-hunter-world", "Inbox")));
        Assert.Single(Directory.GetFiles(Path.Combine(manager, "Mods by Game", "nier-automata", "Inbox")));
        Assert.True(File.Exists(Path.Combine(input, "unknown.bin")));
        Assert.True(File.Exists(Path.Combine(input, "MHW Armor.zip")));

        var replay = await service.ImportPathAsync(input, TestToken);
        Assert.Equal(0, replay.Routed);
        Assert.Equal(2, replay.AlreadyPresent);
        Assert.Equal(1, replay.NeedsReview);
    }

    [Fact]
    public async Task Mixed_folder_routes_unpacked_mod_and_archive_while_holding_loose_files()
    {
        var input = Path.Combine(home, "mixed-folder");
        var archive = Path.Combine(input, "NieR Automata Outfit.zip");
        var armor = Path.Combine(input, "MHW Armor", "nativePC", "pl", "armor", "armor.tex");
        var loose = Path.Combine(input, "unknown.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(armor)!);
        CreateZip(archive, "mods/outfit.dds");
        await File.WriteAllTextAsync(armor, "armor", TestToken);
        await File.WriteAllTextAsync(loose, "unidentified", TestToken);

        var manager = Path.Combine(home, "Manager");
        var state = Path.Combine(manager, "State");
        var service = new GameModIntakeService(manager, state, () => Games);
        var first = await service.ImportPathAsync(input, TestToken);
        Assert.Equal(2, first.Routed);
        Assert.Equal(1, first.NeedsReview);
        var worldInbox = Path.Combine(manager, "Mods by Game", "monster-hunter-world", "Inbox");
        var worldMod = Assert.Single(Directory.GetDirectories(worldInbox));
        Assert.Equal("armor", await File.ReadAllTextAsync(
            Path.Combine(worldMod, "nativePC", "pl", "armor", "armor.tex"), TestToken));
        Assert.Single(Directory.GetFiles(Path.Combine(manager, "Mods by Game", "nier-automata", "Inbox")));
        Assert.Equal("unidentified", await File.ReadAllTextAsync(loose, TestToken));
        Assert.True(File.Exists(armor));
        Assert.True(File.Exists(archive));

        var replay = await new GameModIntakeService(manager, state, () => Games).ImportPathAsync(input, TestToken);
        Assert.Equal(0, replay.Routed);
        Assert.Equal(2, replay.AlreadyPresent);
        Assert.Equal(1, replay.NeedsReview);
    }

    [Fact]
    public async Task Mixed_bundle_holds_fomod_child_without_blocking_independent_mods()
    {
        var input = Path.Combine(home, "mixed-installer.zip");
        Directory.CreateDirectory(home);
        CreateZip(input, "Fomod Child/fomod/ModuleConfig.xml",
            "Fomod Child/options/Armor/nativePC/armor.tex",
            "Separate Armor/nativePC/pl/armor/armor.tex");
        var service = new GameModIntakeService(Path.Combine(home, "Manager"),
            Path.Combine(home, "Manager", "State"), () => Games);

        var result = await service.ImportPathAsync(input, TestToken);

        Assert.Equal(1, result.Routed);
        Assert.Equal(1, result.NeedsReview);
        Assert.True(File.Exists(input));
        Assert.Single(Directory.GetDirectories(Path.Combine(home, "Manager", "Mods by Game",
            "monster-hunter-world", "Inbox")));
    }

    [Theory]
    [InlineData("README.txt", true, false)]
    [InlineData("README.md", true, false)]
    [InlineData("README.md", true, true)]
    [InlineData("unrelated.md", false, false)]
    [InlineData(null, false, false)]
    [InlineData("Main File.txt", false, false, "Changelog for the latest version.")]
    [InlineData("README.md", false, false, "The main file changed in this release.")]
    [InlineData("README.md", false, false, "Use this option without the main file.")]
    [InlineData("README.md", false, false, "Install the main file first. The main file is not required.")]
    [InlineData("README.md", false, false, "Install the main file first. The optional file does not require the main file.")]
    [InlineData("README.md", false, false, "Install the main file first. Optional files do not require the main file.")]
    [InlineData("README.md", false, false, "Install the main file first. Do not use with the main file.")]
    [InlineData("README.md", true, false, "- Requires the main file.")]
    [InlineData("README.md", true, false, "The optional file requires the main file.")]
    [InlineData("README.md", false, false, "The optional file requires the main file. Do not use with the main file.")]
    [InlineData("Main File.txt", false, false, "")]
    [InlineData("Main File.txt", true, false, "Install the main file first.")]
    [InlineData("Installation Instructions.txt", true, false, "Install the main file first.")]
    public async Task Nested_main_and_optional_layout_preserves_the_family_before_routing(
        string? notes, bool documented, bool sameGameArchiveWithLoosePayload,
        string instructions = "Install the main file first.")
    {
        var input = Path.Combine(home, "collection");
        var family = Path.Combine(input, "MHW Expedition Kit");
        var main = Path.Combine("Main File", "nativePC", "pl", "armor.tex");
        var optional = Path.Combine("Optional File - Weathered", "nativePC", "pl", "armor.tex");
        foreach (var member in new[] { (optional, "overlay"), (main, "base") })
        {
            var path = Path.Combine(family, member.Item1);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, member.Item2, TestToken);
        }
        if (notes is not null)
            await File.WriteAllTextAsync(Path.Combine(family, notes), instructions, TestToken);
        var loose = Path.Combine(input, "unassigned.bin");
        if (sameGameArchiveWithLoosePayload)
        {
            CreateZip(Path.Combine(input, "MHW Independent Lantern.zip"), "nativePC/pl/lantern.tex");
            await File.WriteAllTextAsync(loose, "unknown", TestToken);
        }
        else
        {
            CreateZip(Path.Combine(input, "NieR Automata Outfit.zip"), "mods/outfit.dds");
        }

        var manager = Path.Combine(home, "Manager");
        var games = Games;
        var service = new GameModIntakeService(manager, Path.Combine(manager, "State"), () => games);
        var result = await service.ImportPathAsync(input, TestToken);
        Assert.Equal(documented ? 2 : 1, result.Routed);
        Assert.Equal(documented && !sameGameArchiveWithLoosePayload ? 0 : 1, result.NeedsReview);
        var archiveGame = sameGameArchiveWithLoosePayload ? "monster-hunter-world" : "nier-automata";
        Assert.Single(Directory.GetFiles(Path.Combine(manager, "Mods by Game", archiveGame, "Inbox")));
        if (sameGameArchiveWithLoosePayload)
        {
            var held = Assert.Single(result.Items, item => item.Status == GameModIntakeStatus.NeedsReview);
            Assert.Equal(input, held.SourcePath);
            Assert.Equal("unknown", await File.ReadAllTextAsync(loose, TestToken));
        }
        Assert.Equal("overlay", await File.ReadAllTextAsync(Path.Combine(family, optional), TestToken));

        var worldInbox = Path.Combine(manager, "Mods by Game", "monster-hunter-world", "Inbox");
        if (documented)
        {
            var package = Assert.Single(Directory.GetDirectories(worldInbox));
            Assert.Equal("base", await File.ReadAllTextAsync(Path.Combine(package, main), TestToken));
            Assert.Equal("overlay", await File.ReadAllTextAsync(Path.Combine(package, optional), TestToken));
            var parts = AuthoredPackageFamily.Read(package, games[0], TestToken);
            Assert.Collection(parts.OrderBy(part => part.Role, StringComparer.Ordinal),
                part => Assert.Equal(("Main File", "Main"), (part.Label, part.Role)),
                part => Assert.Equal(("Optional File - Weathered", "Optional"), (part.Label, part.Role)));
        }
        else
        {
            Assert.False(Directory.Exists(worldInbox));
            var held = Assert.Single(result.Items, item => item.Status == GameModIntakeStatus.NeedsReview);
            Assert.Equal(family, held.SourcePath);
            if (notes is not null)
                Assert.Equal(instructions, await File.ReadAllTextAsync(Path.Combine(family, notes), TestToken));
        }
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task Instructions_and_explicit_game_metadata_keep_the_verified_family_together(
        bool archived, bool declaredGame, bool unknownRootPayload)
    {
        var input = Path.Combine(home, "Downloads");
        var packageName = declaredGame ? "Expedition Kit" : "MHW Expedition Kit";
        var family = Path.Combine(input, packageName);
        const string main = "Main File/nativePC/pl/armor.tex";
        const string optional = "Optional File - Weathered/nativePC/pl/armor.tex";
        foreach (var member in new[] { main, optional })
        {
            var path = Path.Combine(family, member);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, member, TestToken);
        }
        await File.WriteAllTextAsync(Path.Combine(family, "README.md"), "Install the main file first.", TestToken);
        const string metadata = "{\"gameId\":\"monster-hunter-world\"}";
        if (declaredGame)
            await File.WriteAllTextAsync(Path.Combine(family, "mod-intake.json"), metadata, TestToken);
        if (unknownRootPayload)
            await File.WriteAllTextAsync(Path.Combine(family, "settings.json"), "{}", TestToken);
        if (archived)
        {
            ZipFile.CreateFromDirectory(family, Path.Combine(input, packageName + ".zip"));
            Directory.Move(family, Path.Combine(home, "original"));
        }
        CreateZip(Path.Combine(input, "NieR Automata Outfit.zip"), "mods/outfit.dds");

        var manager = Path.Combine(home, "Manager");
        var state = Path.Combine(manager, "State");
        var games = Games;
        GameModIntakeService NewService() => new(manager, state, () => games);
        var result = await NewService().ImportPathAsync(input, TestToken);
        Assert.Equal(unknownRootPayload ? 1 : 2, result.Routed);
        Assert.Equal(unknownRootPayload ? 1 : 0, result.NeedsReview);
        var inbox = Path.Combine(manager, "Mods by Game", "monster-hunter-world", "Inbox");
        var replay = await NewService().ImportPathAsync(input, TestToken);
        Assert.Equal(unknownRootPayload ? 1 : 2, replay.AlreadyPresent);
        Assert.Equal(unknownRootPayload ? 1 : 0, replay.NeedsReview);
        if (unknownRootPayload)
        {
            Assert.False(Directory.Exists(inbox));
            Assert.Equal(Assert.Single(result.Items, item => item.Status == GameModIntakeStatus.NeedsReview),
                Assert.Single(replay.Items, item => item.Status == GameModIntakeStatus.NeedsReview));
            return;
        }
        var package = Assert.Single(Directory.GetDirectories(inbox));
        if (declaredGame)
            Assert.Equal(metadata, await File.ReadAllTextAsync(Path.Combine(package, "mod-intake.json"), TestToken));
        Assert.Collection(AuthoredPackageFamily.Read(package, games[0], TestToken),
            part => Assert.Equal("Main", part.Role),
            part => Assert.Equal("Optional", part.Role));
    }

    [Theory]
    [InlineData("A Expedition Kit")]
    [InlineData("Z Expedition Kit")]
    public async Task Invalid_authored_member_does_not_block_independent_archive_sibling(string family)
    {
        Directory.CreateDirectory(home);
        var source = Path.Combine(home, "Game Collection.zip");
        (string Path, string Text)[] files =
        [
            ($"{family}/README.md", "Install the main file first."),
            ($"{family}/mod-intake.json", "{\"gameId\":\"monster-hunter-world\",\"gameId\":\"nier-automata\"}"),
            ($"{family}/Main File/nativePC/pl/armor.tex", "base"),
            ($"{family}/Optional File Weathered/nativePC/pl/armor.tex", "overlay"),
            ("NieR Automata Outfit/mods/outfit.dds", "outfit")
        ];
        using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
            foreach (var member in files.Reverse())
            {
                using var writer = new StreamWriter(zip.CreateEntry(member.Path).Open());
                await writer.WriteAsync(member.Text.AsMemory(), TestToken);
            }
        var original = await File.ReadAllBytesAsync(source, TestToken);
        var manager = Path.Combine(home, "Manager");
        var games = Games;
        GameModIntakeService Service() => new(manager, Path.Combine(manager, "State"), () => games);

        var report = await Service().ImportPathAsync(source, TestToken);
        Assert.Equal(1, report.Routed);
        Assert.Equal(1, report.NeedsReview);
        var review = Assert.Single(report.Items, row => row.Status == GameModIntakeStatus.NeedsReview);
        Assert.Contains(family, review.SourcePath, StringComparison.Ordinal);
        Assert.Contains("conflicting target games", review.Reason, StringComparison.OrdinalIgnoreCase);
        var inbox = Path.Combine(manager, "Mods by Game", "nier-automata", "Inbox");
        var package = Assert.Single(Directory.GetDirectories(inbox));
        Assert.Equal("outfit", await File.ReadAllTextAsync(Path.Combine(package, "mods", "outfit.dds"), TestToken));
        var replay = await Service().ImportPathAsync(source, TestToken);
        Assert.Equal(1, replay.AlreadyPresent);
        Assert.Equal(1, replay.NeedsReview);
        Assert.Equal(original, await File.ReadAllBytesAsync(source, TestToken));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Case_colliding_authored_parts_stay_in_review_beside_an_independent_mod(
        bool reverseArchiveOrder, bool collisionInsideComponent)
    {
        var input = Path.Combine(home, "collection");
        Directory.CreateDirectory(input);
        var archive = Path.Combine(input, "MHW Ambiguous Kit.zip");
        var folder = collisionInsideComponent ? "nativePC/pl/Effects" : "nativePC/pl";
        var secondOptionalPath = collisionInsideComponent
            ? "Optional File Effect/nativePC/pl/effects"
            : "OPTIONAL FILE EFFECT/nativePC/pl";
        (string Path, string Text)[] files =
        [
            ("README.md", "Install the main file first. Optional files can be combined."),
            ($"Main File/{folder}/first.tex", "base first"),
            ($"Main File/{folder}/second.tex", "base second"),
            ($"Optional File Effect/{folder}/first.tex", "optional first"),
            ($"{secondOptionalPath}/second.tex", "optional second")
        ];
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            foreach (var member in reverseArchiveOrder ? files.Reverse() : files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(member.Path).Open());
                await writer.WriteAsync(member.Text.AsMemory(), TestToken);
            }
        var archiveBytes = await File.ReadAllBytesAsync(archive, TestToken);
        CreateZip(Path.Combine(input, "NieR Automata Outfit.zip"), "mods/outfit.dds");
        var manager = Path.Combine(home, "Manager");
        var state = Path.Combine(manager, "State");
        var games = Games;
        GameModIntakeService NewService() => new(manager, state, () => games);

        var result = await NewService().ImportPathAsync(input, TestToken);
        var held = Assert.Single(result.Items, item => item.Status == GameModIntakeStatus.NeedsReview);
        Assert.Equal(archive, held.SourcePath);
        Assert.Contains("case", held.Reason, StringComparison.OrdinalIgnoreCase);
        var routed = Assert.Single(result.Items, item => item.Status == GameModIntakeStatus.Routed);
        Assert.Equal("nier-automata", routed.GameId);
        var replay = await NewService().ImportPathAsync(input, TestToken);
        Assert.Equal(1, replay.AlreadyPresent);
        Assert.Equal(held, Assert.Single(replay.Items, item => item.Status == GameModIntakeStatus.NeedsReview));
        Assert.False(Directory.Exists(Path.Combine(manager, "Mods by Game", "monster-hunter-world", "Inbox")));
        Assert.Equal(archiveBytes, await File.ReadAllBytesAsync(archive, TestToken));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Archive_family_inference_requires_preserved_original_member_names(
        bool nested, bool collision)
    {
        Directory.CreateDirectory(home);
        var archive = Path.Combine(home, nested ? "Mixed Collection.zip" : "Stellar Blade Choices.zip");
        var prefix = nested ? "Stellar Blade Choices/" : "";
        var companionRoot = collision ? "with hair/" : "With Hair/";
        var members = new List<(string Path, string Text)>
        {
            (prefix + "README.txt", "Choose one."),
            (prefix + "With Hair/model.pak", "with pak"),
            (prefix + companionRoot + "model.utoc", "with index"),
            (prefix + companionRoot + "model.ucas", "with data"),
            (prefix + "Without Hair/model.pak", "without pak")
        };
        if (nested)
            members.Add(("NieR Automata Outfit/mods/outfit.dds", "independent"));
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            foreach (var member in members)
            {
                using var writer = new StreamWriter(zip.CreateEntry(member.Path).Open());
                await writer.WriteAsync(member.Text.AsMemory(), TestToken);
            }
        var original = await File.ReadAllBytesAsync(archive, TestToken);
        var stellar = GameProfile.Generic("stellar-blade", "Stellar Blade", Path.Combine(home, "SB"),
            "SB/Binaries/Win64/Game.exe", "SB/Content/Paks/~mods", "unreal-paks");
        var games = Games.Append(stellar).ToArray();
        var manager = Path.Combine(home, "Manager");
        GameModIntakeService Service() => new(manager, Path.Combine(manager, "State"), () => games);

        var expectedRouted = (collision ? 0 : 1) + (nested ? 1 : 0);
        var result = await Service().ImportPathAsync(archive, TestToken);
        Assert.Equal(expectedRouted, result.Routed);
        Assert.Equal(collision ? 1 : 0, result.NeedsReview);
        var inbox = GameModStorage.Resolve(manager, stellar).InboxRoot;
        if (collision)
        {
            Assert.False(Directory.Exists(inbox));
            var held = Assert.Single(result.Items, item => item.Status == GameModIntakeStatus.NeedsReview);
            Assert.Contains(Path.GetFileName(archive), held.SourcePath, StringComparison.Ordinal);
        }
        else
        {
            var package = Assert.Single(Directory.GetDirectories(inbox));
            Assert.Equal(2, AuthoredPackageFamily.Read(package, stellar, TestToken).Count);
            Assert.Equal("with index", await File.ReadAllTextAsync(
                Path.Combine(package, "With Hair/model.utoc"), TestToken));
        }
        var replay = await Service().ImportPathAsync(archive, TestToken);
        Assert.Equal(expectedRouted, replay.AlreadyPresent);
        Assert.Equal(collision ? 1 : 0, replay.NeedsReview);
        Assert.Equal(original, await File.ReadAllBytesAsync(archive, TestToken));
    }

    [Fact]
    public async Task A_single_unpacked_mod_root_with_multiple_game_payload_files_remains_one_package()
    {
        var input = Path.Combine(home, "single");
        var a = Path.Combine(input, "nativePC", "pl", "armor", "armor.tex");
        var b = Path.Combine(input, "nativePC", "pl", "wp", "weapon.tex");
        Directory.CreateDirectory(Path.GetDirectoryName(a)!);
        Directory.CreateDirectory(Path.GetDirectoryName(b)!);
        await File.WriteAllTextAsync(a, "armor", TestToken);
        await File.WriteAllTextAsync(b, "weapon", TestToken);
        var service = new GameModIntakeService(Path.Combine(home, "Manager"),
            Path.Combine(home, "Manager", "State"), () => Games);

        var result = await service.ImportPathAsync(input, TestToken);

        Assert.Equal(1, result.Routed);
        Assert.Single(Directory.GetDirectories(Path.Combine(home, "Manager", "Mods by Game",
            "monster-hunter-world", "Inbox")));
        Assert.True(File.Exists(a));
        Assert.True(File.Exists(b));
    }

    [Fact]
    public async Task Unsafe_archive_entries_never_publish_packages()
    {
        var input = Path.Combine(home, "unsafe.zip");
        Directory.CreateDirectory(home);
        CreateZip(input, "../escape.dll", "MHW Armor/nativePC/pl/armor/armor.tex");
        var service = new GameModIntakeService(Path.Combine(home, "Manager"),
            Path.Combine(home, "Manager", "State"), () => Games);

        var result = await service.ImportPathAsync(input, TestToken);

        Assert.Equal(0, result.Routed);
        Assert.Equal(1, result.NeedsReview);
        Assert.True(File.Exists(input));
        Assert.False(Directory.Exists(Path.Combine(home, "Manager", "Mods by Game",
            "monster-hunter-world", "Inbox")));
        Assert.False(File.Exists(Path.Combine(home, "escape.dll")));
    }

    [Fact]
    public void Shared_loader_root_plus_separate_manifest_package_is_not_merged()
    {
        var result = ModBoundaryDiscovery.Discover(
        [
            "nativePC/pl/armor/base.tex",
            "Another Mod/manifest.json",
            "Another Mod/nativePC/pl/armor/other.tex"
        ]);
        Assert.Equal(ModBoundaryKind.Review, Assert.Single(result.Candidates).Kind);
    }

    [Fact]
    public async Task A_single_loose_payload_file_in_a_named_archive_retains_single_mod_import()
    {
        var input = Path.Combine(home, "NieR Automata Plugin.zip");
        Directory.CreateDirectory(home);
        CreateZip(input, "OutfitPlugin.dll");
        var service = new GameModIntakeService(Path.Combine(home, "Manager"),
            Path.Combine(home, "Manager", "State"), () => Games);

        var report = await service.ImportPathAsync(input, TestToken);

        Assert.Equal(1, report.Routed);
        Assert.Single(Directory.GetFiles(Path.Combine(home, "Manager", "Mods by Game",
            "nier-automata", "Inbox")));
    }

    [Fact]
    public async Task Excessively_nested_archives_stop_before_any_package_is_routed()
    {
        var bytes = CreateZipBytes("nativePC/pl/armor/test.tex");
        for (var depth = 0; depth < 5; depth++)
        {
            using var output = new MemoryStream();
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var stream = zip.CreateEntry("next.zip").Open();
                stream.Write(bytes);
            }
            bytes = output.ToArray();
        }

        var input = Path.Combine(home, "deep.zip");
        Directory.CreateDirectory(home);
        await File.WriteAllBytesAsync(input, bytes, TestToken);
        var service = new GameModIntakeService(Path.Combine(home, "Manager"),
            Path.Combine(home, "Manager", "State"), () => Games);

        var result = await service.ImportPathAsync(input, TestToken);

        Assert.Equal(0, result.Routed);
        Assert.Equal(1, result.NeedsReview);
        Assert.True(File.Exists(input));
    }

    [Fact]
    public void Dashboard_exposes_a_one_shot_folder_import_without_enabling_a_watcher()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MhwModManager.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var xaml = File.ReadAllText(Path.Combine(root!.FullName, "src", "MhwModManager.App", "MainWindow.xaml"));
        var vm = File.ReadAllText(Path.Combine(root.FullName, "src", "MhwModManager.App",
            "ViewModels", "MainWindowViewModel.AutoSort.cs"));
        Assert.Contains("ImportModFolderCommand", xaml);
        Assert.Contains("await ImportModPathsAsync([picker.FolderName]);", vm);
        Assert.Contains("sorter.ImportPathsAsync(paths, updates, ct)", vm);
    }

    [Fact]
    public async Task One_wrapped_mod_archive_with_readme_uses_the_payload_root()
    {
        var input = Path.Combine(home, "MHW Armor.zip");
        Directory.CreateDirectory(home);
        CreateZip(input, "Armor Mod/nativePC/pl/armor/armor.tex", "README.md");
        var service = new GameModIntakeService(Path.Combine(home, "Manager"),
            Path.Combine(home, "Manager", "State"), () => Games);

        var result = await service.ImportPathAsync(input, TestToken);

        Assert.Equal(1, result.Routed);
        var inbox = Path.Combine(home, "Manager", "Mods by Game", "monster-hunter-world", "Inbox");
        var package = Assert.Single(Directory.GetDirectories(inbox));
        Assert.True(File.Exists(Path.Combine(package, "nativePC", "pl", "armor", "armor.tex")));
        Assert.False(Directory.Exists(Path.Combine(package, "Armor Mod")));
        Assert.True(File.Exists(input));
    }

    [Fact]
    public async Task Single_wrapper_retains_original_archive_game_identity_when_content_is_generic()
    {
        var input = Path.Combine(home, "NieR Automata Outfit.zip");
        Directory.CreateDirectory(home);
        CreateZip(input, "Custom Outfit/mods/asset.dds", "README.md");
        var service = new GameModIntakeService(Path.Combine(home, "Manager"),
            Path.Combine(home, "Manager", "State"), () => Games);

        var result = await service.ImportPathAsync(input, TestToken);

        Assert.Equal(1, result.Routed);
        Assert.Single(Directory.GetDirectories(Path.Combine(home, "Manager", "Mods by Game",
            "nier-automata", "Inbox")));
    }

    [Fact]
    public void Manual_mod_pack_intake_displays_candidate_routes_and_evidence_without_watcher_popups()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MhwModManager.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "MhwModManager.App");
        var window = File.ReadAllText(Path.Combine(app, "ModIntakeReviewWindow.cs"));
        var folder = File.ReadAllText(Path.Combine(app, "ViewModels", "MainWindowViewModel.AutoSort.cs"));
        var archive = File.ReadAllText(Path.Combine(app, "ViewModels", "MainWindowViewModel.Import.cs"));

        Assert.Contains("GameModIntakeScan", window);
        // New WPF code must remain visible to the mandatory function tracer.
        Assert.Contains("using var __mhwTrace = MasterDebugLog.BeginMethod()", window);
        Assert.Contains("report.Items", window);
        foreach (var evidence in new[] { "SourcePath", "GameId", "Status", "Reason" })
            Assert.Contains(evidence, window);
        Assert.Contains("DataGridTextColumn", window);
        Assert.Contains("ModIntakeReviewWindow(report)", folder);
        Assert.Contains("ModIntakeReviewWindow(modPackReport)", archive);
        // Background file watchers must never steal focus with unexpected review dialogs.
        var automaticStart = folder.IndexOf("private async Task ScanAutoSortAsync", StringComparison.Ordinal);
        var automaticEnd = folder.IndexOf("private void DisposeAutoSorting", StringComparison.Ordinal);
        Assert.True(automaticStart >= 0 && automaticEnd > automaticStart);
        Assert.DoesNotContain("ModIntakeReviewWindow", folder[automaticStart..automaticEnd]);
    }

    private static void CreateZip(string path, params string[] entries)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var file in entries)
        {
            using var entry = archive.CreateEntry(file).Open();
            entry.WriteByte(42);
        }
    }

    private static byte[] CreateZipBytes(string entry)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var stream = zip.CreateEntry(entry).Open();
            stream.WriteByte(42);
        }
        return output.ToArray();
    }

    public void Dispose()
    {
        try { if (Directory.Exists(home)) Directory.Delete(home, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }
}
