using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class CnsSourcePackageTests
{
    private const string Mount = "SB/Content/Paks/~mods";
    private const string Cosmetics = Mount + "/CustomNanosuitSystem/Cosmetics/";
    private const string Animations = Mount + "/CustomNanosuitSystem/Animations/";
    private const string ValidOutfit =
        """[{"UniqueFitID":"Fixture_Outfit","OutfitPaths":["/Game/Fixture/Mesh.Mesh"]}]""";

    [Fact]
    public async Task FrameworkGroupsReadRequiredDeclarationsWithoutGuessingFromOptionalNames()
    {
        var source = Directory.CreateTempSubdirectory("manager-framework-sidecar-");
        try
        {
            var game = CreateGame(source.FullName);
            var mod = new ModDescriptor("id", "Test", "Test", source.FullName, false, 1);
            File.WriteAllText(Path.Combine(source.FullName, "mod-manager.requirements.json"),
                """{"requires":["ReShade",{"id":"UE4SS","required":false},"unrelated-name"]}""");
            var frameworks = await ModFrameworkEvidence.ForPackageAsync(game, mod, ["root/SB/Content/Paks/outfit.pak"],
                TestContext.Current.CancellationToken);
            Assert.Equal("ReShade", Assert.Single(frameworks));
        }
        finally
        {
            source.Delete(true);
        }
    }

    [Fact]
    public void FrameworkGroupsUseEvidenceAndAllowOnePackageToMatchSeveral()
    {
        var game = GameProfile.Generic("stellar-blade", "Stellar Blade", Path.GetTempPath(),
            "SB/Binaries/Win64/Game.exe", Mount, "unreal-paks");
        var known = ModFrameworkEvidence.Classify(game, [
            Cosmetics + "Fixture/one.dekcns.json",
            "GameRoot/SB/Binaries/Win64/ue4ss/Mods/Fixture/Scripts/main.lua",
            "GameRoot/SB/Binaries/Win64/reshade-shaders/Shaders/Fixture.fx",
            "README-UE4SS.txt"
        ]);
        Assert.Collection(known, label => Assert.Equal("CNS", label),
            label => Assert.Equal("UE4SS", label), label => Assert.Equal("ReShade", label));
        Assert.Empty(ModFrameworkEvidence.Classify(game, [
            "README-UE4SS.txt", "outfit.dekcns.json", "notes/old-preset.ini", "../ReShade.ini"
        ]));
    }

    [Fact]
    public async Task CategoryUsesStellarBladeSidecarEvidenceAndPreservesOtherGameCategories()
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("manager-cns-category-");
        var db = new ManagerDatabase(Path.Combine(home.FullName, "category.db"));
        try
        {
            var stellar = CreateGame(home.FullName);
            var service = new AutoCategoryService(db, stellar);
            var cosmetic = Cosmetics + "Outfit/definition.dekcns.json";
            var animation = Animations + "Pose/definition.dekani.json";
            Assert.Equal(AutomationCategory.Cns, service.Classify([cosmetic, "screenshot.png"]));
            Assert.Equal(AutomationCategory.Cns, service.Classify(["GameRoot/" + animation]));
            Assert.Equal(AutomationCategory.Cns, service.Classify(["Wrapper/Extracted/" + cosmetic]));
            Assert.Equal(AutomationCategory.Cns, service.Classify(["CustomNanosuitSystem/Animations/Pose/definition.dekani.json"]));
            Assert.Equal(AutomationCategory.Cns, service.Classify([Mount + "/CustomNanosuitSystem/legacy.dekcns.json"]));
            Assert.Equal(AutomationCategory.Unknown, service.Classify(["notes/definition.dekcns.json"]));
            Assert.Equal(AutomationCategory.Unknown, service.Classify(["../" + cosmetic]));
            Assert.Equal(AutomationCategory.Unknown, new AutoCategoryService(db, stellar with
                { Id = "other", DisplayName = "Other", NexusGameDomain = null }).Classify([cosmetic]));

            await db.InitializeAsync(ct);
            var mod = new ModDescriptor("cns", "Outfit", "Outfit", home.FullName, false, 0);
            await db.UpsertModAsync(mod, ct);
            await db.ReplaceModFilesAsync(mod.Id,
                [new(mod.Id, PathRules.Normalize("root/" + cosmetic), new string('a', 64), null, 4,
                    DateTimeOffset.UnixEpoch, FileClass.Other)], ct);
            var source = Path.Combine(home.FullName, "existing");
            var sidecar = Path.Combine(source, "Wrapped", cosmetic);
            Directory.CreateDirectory(Path.GetDirectoryName(sidecar)!);
            File.WriteAllText(sidecar, ValidOutfit);
            await db.UpsertModAsync(new("old", "Old", "Old", source, false, 1, Category: "Body"), ct);
            await db.SetShelfEntriesAsync(source, [("old", "review", null)], ct);

            Assert.Equal(2, await service.AssignMissingAsync(ct));
            var rows = await db.GetModsAsync(ct);
            Assert.All(rows, row => Assert.Equal(AutoCategoryService.CnsCategoryName, row.Category));
            Assert.True(Assert.Single(rows, row => row.Id == "old").RequiresLayoutReview);
            Assert.Equal(0, await service.AssignMissingAsync(ct));
        }
        finally
        {
            db.ClearConnectionPool();
            home.Delete(recursive: true);
        }
    }

    [Fact]
    public void Authored_outfit_keeps_the_manifest_and_container_set_as_one_package()
    {
        string[] paths =
        [
            Cosmetics + "Outfit/definition.dekcns.json",
            Cosmetics + "Outfit/model.pak",
            Cosmetics + "Outfit/model.utoc",
            Cosmetics + "Outfit/model.ucas"
        ];
        var result = ModBoundaryDiscovery.Discover(paths, "Author Outfit");
        Assert.Equal(ModBoundaryKind.Folder, Assert.Single(result.Candidates).Kind);
        Assert.Equal(paths.Order(StringComparer.OrdinalIgnoreCase), result.FileInventory!);
    }

    [Fact]
    public void Explicit_collection_separates_named_CNS_children_without_splitting_companions()
    {
        string[] paths =
        [
            Cosmetics + "Armor/a.dekcns.json", Cosmetics + "Armor/model.pak",
            Cosmetics + "Hair/b.dekcns.json", Cosmetics + "Hair/model.pak",
            Cosmetics + "Broken/c.dekcns.json", Cosmetics + "Broken/model.utoc",
            Cosmetics + "unbound.dekcns.json"
        ];
        var result = ModBoundaryDiscovery.Discover(paths, "Collection");
        Assert.Equal(2, result.Candidates.Count(candidate => candidate.Kind == ModBoundaryKind.FileSet));
        Assert.Equal(2, result.Candidates.Count(candidate => candidate.Kind == ModBoundaryKind.Review));
        Assert.Equal(paths.Order(StringComparer.OrdinalIgnoreCase),
            result.Candidates.SelectMany(candidate => candidate.Files!).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(result.Candidates.Select(candidate => (candidate.RelativePath, candidate.Kind)),
            ModBoundaryDiscovery.Discover(paths.Reverse(), "Collection").Candidates
                .Select(candidate => (candidate.RelativePath, candidate.Kind)));
    }

    [Fact]
    public void Case_colliding_nested_CNS_directories_require_review_without_hiding_independent_siblings()
    {
        string[] ambiguous =
        [
            Cosmetics + "Armor/Parts/definition.dekcns.json",
            Cosmetics + "Armor/parts/model.pak"
        ];
        string[] independent =
        [
            Cosmetics + "Hair/Parts/definition.dekcns.json",
            Cosmetics + "Hair/Parts/model.pak"
        ];
        string[] paths = [.. ambiguous, .. independent];
        foreach (var inventory in new[] { paths, paths.Reverse().ToArray() })
        {
            var result = ModBoundaryDiscovery.Discover(inventory, "Collection");
            var review = Assert.Single(result.Candidates, candidate => candidate.Kind == ModBoundaryKind.Review);
            Assert.Equal(Cosmetics + "Armor", review.RelativePath);
            Assert.Equal(ambiguous.Order(StringComparer.OrdinalIgnoreCase), review.Files!.Order(StringComparer.OrdinalIgnoreCase));
            var accepted = Assert.Single(result.Candidates, candidate => candidate.Kind == ModBoundaryKind.FileSet);
            Assert.Equal(Cosmetics + "Hair", accepted.RelativePath);
            Assert.Equal(independent.Order(StringComparer.OrdinalIgnoreCase), accepted.Files!.Order(StringComparer.OrdinalIgnoreCase));
        }
        Assert.Equal(ModBoundaryKind.Review, Assert.Single(
            ModBoundaryDiscovery.Discover(ambiguous, "Author Outfit").Candidates).Kind);
        Assert.Equal(ModBoundaryKind.Folder, Assert.Single(
            ModBoundaryDiscovery.Discover(independent, "Author Outfit").Candidates).Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Normal_and_automatic_capture_preserve_original_CNS_data_and_assets(bool automatic)
    {
        var files = await CaptureAsync(new Dictionary<string, string>
        {
            [Cosmetics + "Outfit/definition.dekcns.json"] = ValidOutfit,
            [Cosmetics + "Outfit/model.pak"] = "fixture",
            [Cosmetics + "Outfit/model.utoc"] = "fixture",
            [Cosmetics + "Outfit/model.ucas"] = "fixture"
        }, automatic);
        Assert.Equal(4, files.Count);
        Assert.Contains(files, file => file.Path ==
            @"root\SB\Content\Paks\~mods\CustomNanosuitSystem\Cosmetics\Outfit\definition.dekcns.json");
    }


    [Fact]
    public async Task Flat_legacy_CNS_data_is_captured_with_its_original_target()
    {
        const string manifest = Mount + "/CustomNanosuitSystem/definition.dekcns.json";
        var files = await CaptureAsync(new Dictionary<string, string>
        {
            [manifest] = ValidOutfit,
            [Mount + "/CustomNanosuitSystem/fixture.pak"] = "fixture"
        }, automatic: false);
        Assert.Equal(2, files.Count);
        Assert.Contains(files, file => file.Path.Equals(
            @"root\SB\Content\Paks\~mods\CustomNanosuitSystem\definition.dekcns.json", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Flat_and_categorized_CNS_data_do_not_bypass_duplicate_identity_validation()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => CaptureAsync(new Dictionary<string, string>
        {
            [Mount + "/CustomNanosuitSystem/definition.dekcns.json"] = ValidOutfit,
            [Cosmetics + "Fixture/definition.dekcns.json"] = ValidOutfit
        }, automatic: false));
    }

    [Fact]
    public async Task Documented_data_only_animation_and_outfit_packages_can_be_captured()
    {
        var files = await CaptureAsync(new Dictionary<string, string>
        {
            [Cosmetics + "Outfit/definition.dekcns.json"] = ValidOutfit,
            [Animations + "Pose/definition.dekani.json"] =
                """[{"AniFilePath":"/Game/Fixture/Pose.Pose"}]"""
        }, automatic: true);
        Assert.Equal(2, files.Count);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""[{"DisplayName":"No identity"}]""")]
    [InlineData("""[{"UniqueFitID":"x","OutfitPaths":[]}]""")]
    [InlineData("""[{"UniqueFitID":"x","UniqueFitID":"y","OutfitPaths":["/Game/A.A"]}]""")]
    public async Task Malformed_or_ambiguous_manifest_contents_are_refused(string json)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => CaptureAsync(new Dictionary<string, string>
        {
            [Cosmetics + "Outfit/definition.dekcns.json"] = json
        }, automatic: false));
    }

    [Fact]
    public async Task Different_filenames_do_not_hide_duplicate_outfit_identities()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => CaptureAsync(new Dictionary<string, string>
        {
            [Cosmetics + "First/a.dekcns.json"] = ValidOutfit,
            [Cosmetics + "Second/b.dekcns.json"] = ValidOutfit
        }, automatic: false));
    }

    [Fact]
    public async Task Unknown_json_and_orphaned_containers_do_not_gain_deployment_permission()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => CaptureAsync(new Dictionary<string, string>
        {
            [Cosmetics + "Outfit/definition.dekcns.json"] = ValidOutfit,
            [Cosmetics + "Outfit/unrelated.json"] = "{}"
        }, automatic: false));
        await Assert.ThrowsAsync<InvalidDataException>(() => CaptureAsync(new Dictionary<string, string>
        {
            [Cosmetics + "Outfit/definition.dekcns.json"] = ValidOutfit,
            [Cosmetics + "Outfit/model.utoc"] = "fixture"
        }, automatic: false));
    }

    [Fact]
    public async Task Normal_intake_preserves_an_authored_CNS_source_tree()
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("manager-cns-intake-");
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(home.FullName, "Author Outfit")).FullName;
            var game = CreateGame(home.FullName);
            var manifest = Cosmetics + "Outfit/definition.dekcns.json";
            await WriteAsync(source, manifest, ValidOutfit, ct);
            await WriteAsync(source, Cosmetics + "Outfit/model.pak", "fixture", ct);
            var manager = Path.Combine(home.FullName, "Manager");
            var intake = new GameModIntakeService(manager, Path.Combine(manager, "State"), () => [game]);
            var result = await intake.ImportPathAsync(source, ct);
            Assert.Equal(1, result.Routed);
            Assert.Equal(0, result.NeedsReview);
            var package = Assert.Single(Directory.GetDirectories(GameModStorage.Resolve(manager, game).InboxRoot));
            Assert.Equal(ValidOutfit, await File.ReadAllTextAsync(Path.Combine(package, manifest), ct));
            Assert.Equal(ValidOutfit, await File.ReadAllTextAsync(Path.Combine(source, manifest), ct));
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, true, false, false, true, "cns-record-identity-collision")]
    [InlineData(false, false, false, false, true, "")]
    [InlineData(true, true, false, false, true, "")]
    [InlineData(false, true, true, false, true, "")]
    [InlineData(false, true, false, true, true, "cns-content-evidence-unavailable")]
    [InlineData(false, true, false, false, false, "cns-content-evidence-unavailable")]
    public async Task Planner_checks_actual_effective_CNS_records_not_just_target_paths(
        bool sameTarget, bool secondEnabled, bool distinctIdentity, bool corrupt, bool provideReader,
        string expectedBlocker)
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("manager-cns-plan-");
        ManagerDatabase? db = null;
        try
        {
            var game = CreateGame(home.FullName);
            db = new ManagerDatabase(Path.Combine(home.FullName, "state", "manager.db"));
            await db.InitializeAsync(ct);
            var blobs = new BlobStore(Path.Combine(home.FullName, "state", "blobs"), db);
            var scanner = new ModScanner(db, blobs, new HashingService(), game);
            var mods = new List<ModDescriptor>();
            var files = new List<ModFileDescriptor>();
            for (var index = 0; index < 2; index++)
            {
                var id = index == 0 ? "a" : "b";
                var source = Directory.CreateDirectory(Path.Combine(home.FullName, id)).FullName;
                var folder = sameTarget ? "Common" : id;
                var content = index == 1 && distinctIdentity
                    ? ValidOutfit.Replace("Fixture_Outfit", "Other_Outfit", StringComparison.Ordinal)
                    : ValidOutfit;
                await WriteAsync(source, Cosmetics + folder + "/definition.dekcns.json", content, ct);
                var mod = new ModDescriptor(id, id, id, source, index == 0 || secondEnabled, index);
                await db.UpsertModAsync(mod, ct);
                mods.Add(mod);
                files.AddRange(await scanner.CaptureAsync(mod, ct));
            }

            if (corrupt)
                File.Delete(blobs.PathFor(files[0].BlobSha256));

            Func<ModFileDescriptor, IReadOnlyList<string>>? reader = provideReader
                ? new CnsCapturedContentReader(blobs).ReadIdentities : null;
            var planner = new DeploymentPlanner(new ConflictEngine(game), game, reader);
            var snapshot = new PlannerSnapshot(mods, files, [],
                new Dictionary<string, string>(), new Dictionary<string, string>(),
                new Dictionary<string, DeploymentManifestEntry>(), new Dictionary<string, string?>());
            var plan = planner.Build(snapshot);
            Assert.Equal(expectedBlocker.Length > 0, plan.IsBlocked);
            if (expectedBlocker.Length > 0)
            {
                Assert.Contains(plan.Conflicts, decision => decision.Blocking &&
                    decision.ReasonCode == expectedBlocker);
                Assert.Empty(plan.Changes);
            }
            else
            {
                Assert.Equal(secondEnabled && !sameTarget ? 2 : 1, plan.Changes.Count);
            }
            var reversed = planner.Build(snapshot with { Mods = mods.AsEnumerable().Reverse().ToArray(),
                Files = files.AsEnumerable().Reverse().ToArray() });
            Assert.Equal(plan.Conflicts.Where(d => d.Blocking).Select(d => d.Explanation),
                reversed.Conflicts.Where(d => d.Blocking).Select(d => d.Explanation));
            Assert.Empty(Directory.GetFiles(Path.Combine(game.GameRoot, Mount), "*", SearchOption.AllDirectories));
        }
        finally
        {
            db?.ClearConnectionPool();
            home.Delete(recursive: true);
        }
    }

    private static GameProfile CreateGame(string home)
    {
        var gameRoot = Path.Combine(home, "game");
        Directory.CreateDirectory(Path.Combine(gameRoot, Mount));
        var exe = Path.Combine(gameRoot, "SB/Binaries/Win64/Game.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, "fixture");
        return GameProfile.Generic("stellar-blade", "Stellar Blade", gameRoot,
            "SB/Binaries/Win64/Game.exe", Mount, "unreal-paks");
    }

    private static async Task<IReadOnlyList<ModFileDescriptor>> CaptureAsync(
        IReadOnlyDictionary<string, string> sourceFiles, bool automatic)
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("manager-cns-capture-");
        ManagerDatabase? db = null;
        try
        {
            var game = CreateGame(home.FullName);
            var source = Directory.CreateDirectory(Path.Combine(home.FullName, "source")).FullName;
            foreach (var (path, content) in sourceFiles)
                await WriteAsync(source, path, content, ct);
            db = new ManagerDatabase(Path.Combine(home.FullName, "state", "manager.db"));
            await db.InitializeAsync(ct);
            var mod = new ModDescriptor("mod", "Outfit", "Outfit", source, false, 0);
            await db.UpsertModAsync(mod, ct);
            var blobs = new BlobStore(Path.Combine(home.FullName, "state", "blobs"), db);
            var scanner = new ModScanner(db, blobs, new HashingService(), game);
            var captured = automatic ? await scanner.CaptureForAutoPopulateAsync(mod, ct)
                : await scanner.CaptureAsync(mod, ct);
            foreach (var (path, content) in sourceFiles)
                Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(source, path), ct));
            Assert.Empty(Directory.GetFiles(Path.Combine(game.GameRoot, Mount), "*", SearchOption.AllDirectories));
            return captured;
        }
        finally
        {
            db?.ClearConnectionPool();
            home.Delete(recursive: true);
        }
    }

    private static async Task WriteAsync(string root, string relative, string content, CancellationToken ct)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content, ct);
    }
}
