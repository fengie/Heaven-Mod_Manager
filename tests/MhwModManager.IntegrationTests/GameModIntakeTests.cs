using System.IO.Compression;
using System.Text.Json;
using MhwModManager.Automation;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

/// <summary>Regression contract: auto-sort uses registered game identity, not the active game.</summary>
public sealed class GameModIntakeTests : IDisposable
{
    private readonly string home = Path.Combine(Path.GetTempPath(), "umm-game-intake-" + Guid.NewGuid().ToString("N"));
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    private IReadOnlyList<GameProfile> Games =>
    [
        GameProfile.MonsterHunterWorld(Path.Combine(home, "MHW")),
        GameProfile.Generic("nier-automata", "NieR:Automata", Path.Combine(home, "NieR"), "NieRAutomata.exe", "mods"),
        GameProfile.Generic("another-unity-game", "Another Unity Game", Path.Combine(home, "Unity"), "UnityGame.exe", "BepInEx/plugins")
    ];

    [Fact]
    public void Published_wuchang_name_routes_only_to_the_matching_registered_game()
    {
        // Directory metadata of the author's v1.0 release. No package contents are needed.
        var wuchang = GameProfile.Generic("wuchang-fallen-feathers", "WUCHANG: Fallen Feathers",
            Path.Combine(home, "Wuchang"), @"Project_Plague\Binaries\Win64\Project_Plague-Win64-Shipping.exe",
            @"Project_Plague\Content\Paks") with { AdapterId = "unreal-paks" };
        var games = Games.Append(wuchang).ToArray();
        const string archive = "Wuchang_ForcePS5Icons_v1.0.zip";
        string[] files = ["ForcePS5Icons/enabled.txt", "ForcePS5Icons/Scripts/main.lua"];

        var matched = GameModIntakeClassifier.Classify(games, archive, files);
        var reordered = GameModIntakeClassifier.Classify(games.Reverse().ToArray(), archive, files.Reverse().ToArray());
        Assert.Equal(GameModIntakeKind.Identified, matched.Kind);
        Assert.Equal(wuchang.Id, matched.GameId);
        Assert.Equal(matched.GameId, reordered.GameId);
        Assert.Equal(GameModIntakeKind.Unknown, GameModIntakeClassifier.Classify(Games, archive, files).Kind);
        Assert.Equal(GameModIntakeKind.Unknown, GameModIntakeClassifier.Classify(games, "NotWuchang.zip", files).Kind);
        var conflicting = GameModIntakeClassifier.Classify(games, archive, ["nativePC/pl/armor/example.tex", .. files]);
        Assert.Equal(GameModIntakeKind.Ambiguous, conflicting.Kind);
    }

    [Fact]
    public void Recognizes_unique_game_signatures_but_not_shared_mod_extensions()
    {
        var games = Games;
        var mhw = GameModIntakeClassifier.Classify(games, "AnonymousMod.zip",
            ["ModFolder/nativePC/pl/wp/wp000.tex"]);
        var nier = GameModIntakeClassifier.Classify(games, "NieR Automata Outfit.zip",
            ["mods/outfit.dds"]);
        var unknown = GameModIntakeClassifier.Classify(games, "pretty-graphics.zip",
            ["BepInEx/plugins/PrettyGraphics.dll"]);
        var conflict = GameModIntakeClassifier.Classify(games, "NieR Automata Outfit.zip",
            ["nativePC/pl/wp/wp000.tex"]);

        Assert.Equal(GameModIntakeKind.Identified, mhw.Kind);
        Assert.Equal("monster-hunter-world", mhw.GameId);
        Assert.Equal(GameModIntakeKind.Identified, nier.Kind);
        Assert.Equal("nier-automata", nier.GameId);
        Assert.Equal(GameModIntakeKind.Unknown, unknown.Kind);
        Assert.Equal(GameModIntakeKind.Ambiguous, conflict.Kind);
    }

    [Fact]
    public void Documentation_and_screenshot_layouts_cannot_identify_a_game()
    {
        var games = Games.Append(GameProfile.Generic("stellar-blade", "Stellar Blade",
            Path.Combine(home, "Stellar"), "SB.exe", "SB/Content/Paks/~mods")).ToArray();
        var result = GameModIntakeClassifier.Classify(games, "Anonymous.zip",
        [
            "docs/nativePC/pl/armor/example.tex",
            "Screenshots/SB/Content/Paks/~mods/preview.pak",
            "readme-nier-automata.md"
        ]);

        Assert.Equal(GameModIntakeKind.Unknown, result.Kind);
        Assert.Null(result.GameId);
    }

    [Fact]
    public void Nested_documentation_layouts_do_not_override_a_real_game_scoped_payload()
    {
        var games = Games.Append(GameProfile.Generic("stellar-blade", "Stellar Blade",
            Path.Combine(home, "Stellar"), "SB.exe", "SB/Content/Paks/~mods")).ToArray();
        var result = GameModIntakeClassifier.Classify(games, "Anonymous.zip",
        [
            "mods/nier-automata/outfit.dds",
            "wrapper/documentation/nativePC/pl/armor/example.tex",
            "wrapper/screenshots/SB/Content/Paks/~mods/preview.pak"
        ]);

        Assert.Equal(GameModIntakeKind.Identified, result.Kind);
        Assert.Equal("nier-automata", result.GameId);
    }

    [Fact]
    public void Supporting_files_do_not_contradict_a_declared_game()
    {
        var result = GameModIntakeClassifier.Classify(Games, "Anonymous.zip",
        [
            "nativePC/README.txt",
            "mods/another-unity-game/README.md",
            "mods/nier-automata/real.bin"
        ], "nier-automata");

        Assert.Equal(GameModIntakeKind.Identified, result.Kind);
        Assert.Equal("nier-automata", result.GameId);
    }

    [Fact]
    public void Real_game_specific_payload_still_identifies_game_despite_unrelated_docs()
    {
        var games = Games.Append(GameProfile.Generic("stellar-blade", "Stellar Blade",
            Path.Combine(home, "Stellar"), "SB.exe", "SB/Content/Paks/~mods")).ToArray();
        var result = GameModIntakeClassifier.Classify(games, "Anonymous.zip",
        [
            "nativePC/pl/wp/wp000.tex",
            "screenshots/SB/Content/Paks/~mods/example.pak"
        ]);

        Assert.Equal(GameModIntakeKind.Identified, result.Kind);
        Assert.Equal("monster-hunter-world", result.GameId);
    }

    [Fact]
    public void Explicit_provider_game_identity_matches_only_registered_games()
    {
        var games = Games;
        var nier = GameModIntakeClassifier.Classify(games, "untitled.zip",
            ["mods/generic.bin"], "nier-automata");
        var nexus = GameModIntakeClassifier.Classify(games, "untitled.zip",
            ["mods/generic.bin"], "monsterhunterworld");
        var invalid = GameModIntakeClassifier.Classify(games, "untitled.zip",
            ["mods/generic.bin"], "unregistered-game");

        Assert.Equal("nier-automata", nier.GameId);
        Assert.Equal("monster-hunter-world", nexus.GameId);
        Assert.Null(invalid.GameId);
        Assert.Equal(GameModIntakeKind.Unknown, invalid.Kind);
    }


    [Fact]
    public void Registered_game_name_cannot_override_unregistered_contradictory_payload_layout()
    {
        var nierOnly = Games.Where(g => g.Id == "nier-automata").ToArray();
        var nativePcPayload = new[] { "nativePC/pl/armor/example.tex" };

        var fromName = GameModIntakeClassifier.Classify(
            nierOnly, "NieR Automata Outfit.zip", nativePcPayload);
        Assert.Equal(GameModIntakeKind.Unknown, fromName.Kind);
        Assert.Null(fromName.GameId);

        var fromManifest = GameModIntakeClassifier.Classify(
            nierOnly, "unlabelled.zip", nativePcPayload, "nier-automata");
        Assert.Equal(GameModIntakeKind.Ambiguous, fromManifest.Kind);
        Assert.Null(fromManifest.GameId);
    }

    [Fact]
    public void Mixed_unreal_layout_reports_missing_registration_without_guessing_a_game()
    {
        string[] paths = ["SB/Binaries/Win64/ue4ss/Mods/Coop/Scripts/main.lua",
            "SB/Content/Paks/~mods/Lobby.pak", "SB/Content/Paks/~mods/Lobby.ucas", "SB/Content/Paks/~mods/Lobby.utoc"];
        var missing = GameModIntakeClassifier.Classify(Games, "Coop.zip", paths);
        Assert.Equal(GameModIntakeKind.Unknown, missing.Kind);
        Assert.Null(missing.GameId);
        Assert.Contains("registered game", missing.Reason, StringComparison.Ordinal);

        var stellar = GameProfile.Generic("stellar-blade", "Stellar Blade", Path.Combine(home, "Stellar"),
            "SB/Binaries/Win64/SB-Win64-Shipping.exe", "SB/Content/Paks/~mods") with { AdapterId = "unreal-paks" };
        var registered = GameModIntakeClassifier.Classify([.. Games, stellar], "Coop.zip", paths);
        Assert.Equal(GameModIntakeKind.Identified, registered.Kind);
        Assert.Equal(stellar.Id, registered.GameId);

        paths[0] = "OtherProject/Binaries/Win64/ue4ss/Mods/Coop/Scripts/main.lua";
        var mixed = GameModIntakeClassifier.Classify(Games, "Coop.zip", paths);
        Assert.Equal(GameModIntakeKind.Ambiguous, mixed.Kind);
        Assert.Null(mixed.GameId);
    }

    [Fact]
    public void Mixed_unreal_layout_uses_project_identity_instead_of_ue4ss_directory_spelling()
    {
        var stellar = GameProfile.Generic("stellar-blade", "Stellar Blade", Path.Combine(home, "Stellar"),
            "LauncherProject/Binaries/Win64/Launcher.exe", "SB/Content/Paks/~mods") with { AdapterId = "unreal-paks" };
        string[] matching = ["SB/Binaries/Win64/ue4ss/Mods/Modern/Scripts/main.lua",
            "sb/Binaries/Win64/Mods/Legacy/Scripts/main.lua", "SB/Content/Paks/~mods/Lobby.pak"];
        string[] conflicting = ["LauncherProject/Binaries/Win64/Mods/Legacy/Scripts/main.lua",
            "SB/Content/Paks/~mods/Lobby.pak"];

        foreach (var paths in new[] { matching, matching.Reverse().ToArray() })
        {
            var registered = GameModIntakeClassifier.Classify([.. Games, stellar], "Coop.zip", paths);
            Assert.Equal(GameModIntakeKind.Identified, registered.Kind);
            Assert.Equal(stellar.Id, registered.GameId);
            var missing = GameModIntakeClassifier.Classify(Games, "Coop.zip", paths);
            Assert.Equal(GameModIntakeKind.Unknown, missing.Kind);
            Assert.Null(missing.GameId);
            Assert.Contains("registered game", missing.Reason, StringComparison.Ordinal);
        }

        foreach (var paths in new[] { conflicting, conflicting.Reverse().ToArray() })
        {
            var detected = GameModIntakeClassifier.Classify([.. Games, stellar], "Coop.zip", paths);
            Assert.Equal(GameModIntakeKind.Ambiguous, detected.Kind);
            Assert.Null(detected.GameId);
        }
    }

    [Fact]
    public async Task Mixed_ue4ss_folder_keeps_all_files_in_review_until_loader_selection_is_resolved()
    {
        var source = Directory.CreateTempSubdirectory("umm-intake-ue4ss-");
        try
        {
            var package = source.CreateSubdirectory("Coop package");
            string[] members = ["SB/Binaries/Win64/ue4ss/Mods/Modern/Scripts/main.lua",
                "SB/Binaries/Win64/Mods/Legacy/Scripts/main.lua", "SB/Content/Paks/~mods/Lobby.pak"];
            foreach (var member in members)
            {
                var path = Path.Combine(package.FullName, member);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, member, TestToken);
            }

            var stellar = GameProfile.Generic("stellar-blade", "Stellar Blade", Path.Combine(home, "Stellar"),
                "SB/Binaries/Win64/SB-Win64-Shipping.exe", "SB/Content/Paks/~mods") with { AdapterId = "unreal-paks" };
            var state = Path.Combine(home, "State");
            IReadOnlyList<GameProfile> RegisteredGames() => [.. Games, stellar];
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var sorter = new GameModIntakeService(home, state, RegisteredGames);
                var result = await sorter.ImportPathAsync(package.FullName, TestToken);
                Assert.Equal(0, result.Routed);
                var review = Assert.Single(result.Items);
                Assert.Equal(GameModIntakeStatus.NeedsReview, review.Status);
                Assert.Contains("UE4SS working roots", review.Reason, StringComparison.Ordinal);
                foreach (var member in members)
                    Assert.Equal(member, await File.ReadAllTextAsync(Path.Combine(package.FullName, member), TestToken));
            }

            var selected = source.CreateSubdirectory("Selected loader");
            foreach (var member in new[] { members[0], members[2] })
            {
                var target = Path.Combine(selected.FullName, member);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(package.FullName, member), target);
            }
            var accepted = await new GameModIntakeService(home, state, RegisteredGames)
                .ImportPathAsync(selected.FullName, TestToken);
            var routed = Assert.Single(accepted.Items);
            Assert.Equal(GameModIntakeStatus.Routed, routed.Status);
            Assert.Equal(stellar.Id, routed.GameId);
            var inbox = Path.Combine(home, "Mods by Game", stellar.Id, "Inbox");
            var saved = Assert.Single(Directory.GetDirectories(inbox));
            Assert.True(File.Exists(Path.Combine(saved, members[0])));
            Assert.True(File.Exists(Path.Combine(saved, members[2])));
            Assert.False(File.Exists(Path.Combine(saved, members[1])));
            Assert.True(File.Exists(Path.Combine(package.FullName, members[1])));
        }
        finally
        {
            source.Delete(recursive: true);
        }
    }

    [Fact]
    public void Game_identity_evidence_after_first_512_paths_still_identifies_registered_game()
    {
        var paths = Enumerable.Range(0, 513)
            .Select(i => $"assets/texture-{i:D4}.dds").ToList();
        paths.Add("mods/nier-automata/late-payload.bin");

        var detected = GameModIntakeClassifier.Classify(Games, "anonymous.zip", paths);
        Assert.Equal(GameModIntakeKind.Identified, detected.Kind);
        Assert.Equal("nier-automata", detected.GameId);
    }

    [Fact]
    public void Late_conflicting_game_identity_does_not_silently_route_the_first_game()
    {
        var paths = new List<string> { "mods/nier-automata/first.bin" };
        paths.AddRange(Enumerable.Range(0, 512)
            .Select(i => $"assets/generic-{i:D4}.dds"));
        paths.Add("mods/another-unity-game/late-payload.bin");

        var detected = GameModIntakeClassifier.Classify(Games, "anonymous.zip", paths);
        Assert.Equal(GameModIntakeKind.Ambiguous, detected.Kind);
        Assert.Null(detected.GameId);
        Assert.Contains("nier-automata", detected.CandidateGameIds);
        Assert.Contains("another-unity-game", detected.CandidateGameIds);
    }

    [Fact]
    public void Oversized_identity_input_requires_review_instead_of_guessing_from_early_name()
    {
        var paths = Enumerable.Repeat("assets/generic.bin", 50_001).ToArray();
        var detected = GameModIntakeClassifier.Classify(
            Games, "NieR Automata Outfit.zip", paths);

        Assert.Equal(GameModIntakeKind.Unknown, detected.Kind);
        Assert.Null(detected.GameId);
        Assert.Contains("50,000", detected.Reason);

        var declared = GameModIntakeClassifier.Classify(
            Games, "anonymous.zip", paths, "nier-automata");
        Assert.Equal(GameModIntakeKind.Unknown, declared.Kind);
        Assert.Null(declared.GameId);
    }

    [Fact]
    public void Removes_a_monitored_folder_while_a_reader_holds_the_previous_settings_snapshot()
    {
        var sources = Directory.CreateDirectory(home + "-sources");
        try
        {
            var selected = sources.CreateSubdirectory("selected").FullName;
            var sibling = sources.CreateSubdirectory("sibling").FullName;
            var sentinel = Path.Combine(selected, "keep.txt");
            File.WriteAllText(sentinel, "original download");
            var state = Path.Combine(home, "State");
            var sorter = new GameModIntakeService(home, state, () => Games);
            sorter.AddSource(selected);
            sorter.AddSource(sibling);

            using var previous = new FileStream(Path.Combine(state, "mod-intake-folders.json"),
                FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            sorter.RemoveSource(selected);

            Assert.Equal(new[] { sibling }, sorter.LoadSources());
            Assert.Equal(new[] { selected, sibling }, JsonSerializer.Deserialize<string[]>(previous));
            Assert.Equal("original download", File.ReadAllText(sentinel));
        }
        finally { sources.Delete(recursive: true); }
    }

    [Fact]
    public async Task Routes_both_games_from_one_designated_source_and_preserves_originals()
    {
        var source = Path.Combine(Path.GetTempPath(), "umm-intake-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        try
        {
            CreateZip(Path.Combine(source, "MHW Armor.zip"), "nativePC/pl/armor/test.tex");
            CreateZip(Path.Combine(source, "NieR Automata Outfit.zip"), "mods/outfit.dds");
            CreateZip(Path.Combine(source, "Unknown.zip"), "BepInEx/plugins/unknown.dll");

            var sorter = new GameModIntakeService(home, Path.Combine(home, "State"), () => Games);
            sorter.AddSource(source);
            Assert.Contains(source, sorter.LoadSources());

            var result = await sorter.ScanAsync(TestToken);
            Assert.Equal(2, result.Routed);
            Assert.Equal(1, result.NeedsReview);
            Assert.Single(Directory.GetFiles(Path.Combine(home, "Mods by Game", "monster-hunter-world", "Inbox")));
            Assert.Single(Directory.GetFiles(Path.Combine(home, "Mods by Game", "nier-automata", "Inbox")));
            Assert.False(Directory.Exists(Path.Combine(home, "Mods by Game", "another-unity-game", "Inbox")));
            Assert.True(File.Exists(Path.Combine(source, "MHW Armor.zip")));
            Assert.True(File.Exists(Path.Combine(source, "NieR Automata Outfit.zip")));
            Assert.True(File.Exists(Path.Combine(source, "Unknown.zip")));

            // Smart Inbox archives processed imports. A second intake scan must not
            // reintroduce them just because the destination Inbox is now empty.
            foreach (var id in new[] { "monster-hunter-world", "nier-automata" })
            {
                var inbox = Path.Combine(home, "Mods by Game", id, "Inbox");
                var processed = Path.Combine(inbox, "Processed");
                Directory.CreateDirectory(processed);
                foreach (var file in Directory.GetFiles(inbox))
                    File.Move(file, Path.Combine(processed, Path.GetFileName(file)));
            }

            var again = await sorter.ScanAsync(TestToken);
            Assert.Equal(0, again.Routed);
            Assert.Equal(2, again.AlreadyPresent);
            Assert.Empty(Directory.GetFiles(Path.Combine(home, "Mods by Game", "nier-automata", "Inbox")));
        }
        finally
        {
            Directory.Delete(source, recursive: true);
        }
    }

    [Fact]
    public async Task Nested_folder_mods_are_detected_without_scanning_unrelated_directories()
    {
        var source = Path.Combine(Path.GetTempPath(), "umm-intake-nested-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(source, "Downloads", "Nier Mods"));
        try
        {
            CreateZip(Path.Combine(source, "Downloads", "Nier Mods", "outfit.zip"), "mods/outfit.dds");
            var sorter = new GameModIntakeService(home, Path.Combine(home, "State"), () => Games);
            sorter.AddSource(source);

            var report = await sorter.ScanAsync(TestToken);

            Assert.Equal(1, report.Routed);
            Assert.Single(Directory.GetFiles(Path.Combine(home, "Mods by Game", "nier-automata", "Inbox")));
        }
        finally
        {
            Directory.Delete(source, recursive: true);
        }
    }

    [Fact]
    public async Task Extracted_folder_mod_is_routed_without_moving_source_files()
    {
        var source = Path.Combine(Path.GetTempPath(), "umm-intake-unpacked-" + Guid.NewGuid().ToString("N"));
        var unpacked = Path.Combine(source, "An MHW armor mod");
        var payload = Path.Combine(unpacked, "nativePC", "pl", "armor", "armor.tex");
        Directory.CreateDirectory(Path.GetDirectoryName(payload)!);
        await File.WriteAllTextAsync(payload, "native content", TestToken);
        try
        {
            var sorter = new GameModIntakeService(home, Path.Combine(home, "State"), () => Games);
            sorter.AddSource(source);

            var result = await sorter.ScanAsync(TestToken);

            Assert.Equal(1, result.Routed);
            var inbox = Path.Combine(home, "Mods by Game", "monster-hunter-world", "Inbox");
            var copied = Assert.Single(Directory.GetDirectories(inbox));
            Assert.True(File.Exists(Path.Combine(copied, "nativePC", "pl", "armor", "armor.tex")));
            Assert.True(File.Exists(payload));

            // Processed Inbox entries disappear from the Inbox root; the source must
            // not be reimported by the next startup or filesystem event.
            var processed = Path.Combine(inbox, "Processed");
            Directory.CreateDirectory(processed);
            Directory.Move(copied, Path.Combine(processed, Path.GetFileName(copied)));
            var again = await sorter.ScanAsync(TestToken);
            Assert.Equal(0, again.Routed);
            Assert.Equal(1, again.AlreadyPresent);
        }
        finally
        {
            Directory.Delete(source, recursive: true);
        }
    }

    [Fact]
    public async Task Source_folder_name_alone_does_not_make_every_archive_a_mod_for_that_game()
    {
        var source = Path.Combine(Path.GetTempPath(), "NieR Automata Downloads-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        try
        {
            CreateZip(Path.Combine(source, "Unknown.zip"), "BepInEx/plugins/unknown.dll");
            var sorter = new GameModIntakeService(home, Path.Combine(home, "State"), () => Games);
            sorter.AddSource(source);

            var result = await sorter.ScanAsync(TestToken);

            Assert.Equal(0, result.Routed);
            Assert.Equal(1, result.NeedsReview);
            Assert.False(Directory.Exists(Path.Combine(home, "Mods by Game", "nier-automata", "Inbox")));
            Assert.True(File.Exists(Path.Combine(source, "Unknown.zip")));
        }
        finally
        {
            Directory.Delete(source, recursive: true);
        }
    }

    [Fact]
    public void Malformed_or_oversized_saved_sources_fail_with_bounded_recoverable_errors()
    {
        var state = Path.Combine(home, "State");
        Directory.CreateDirectory(state);
        var configuration = Path.Combine(state, "mod-intake-folders.json");
        var sorter = new GameModIntakeService(home, state, () => Games);

        File.WriteAllText(configuration, "{broken JSON");
        Assert.Throws<InvalidDataException>(() => sorter.LoadSources());

        File.WriteAllText(configuration, new string('x', 32768));
        Assert.Throws<InvalidDataException>(() => sorter.LoadSources());
    }

    [Fact]
    public async Task Archive_with_nested_mod_archives_is_queued_for_bundle_review_instead_of_misrouted()
    {
        var source = Path.Combine(Path.GetTempPath(), "umm-intake-bundle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        try
        {
            CreateZip(Path.Combine(source, "MHW bundle.zip"), "DifferentGame.zip");
            var sorter = new GameModIntakeService(home, Path.Combine(home, "State"), () => Games);
            sorter.AddSource(source);

            var report = await sorter.ScanAsync(TestToken);

            Assert.Equal(0, report.Routed);
            Assert.Equal(1, report.NeedsReview);
            Assert.False(Directory.Exists(Path.Combine(home, "Mods by Game", "monster-hunter-world", "Inbox")));
            Assert.True(File.Exists(Path.Combine(source, "MHW bundle.zip")));
        }
        finally { Directory.Delete(source, recursive: true); }
    }

    [Fact]
    public void Refuses_scanning_manager_owned_or_drive_root_directories()
    {
        var sorter = new GameModIntakeService(home, Path.Combine(home, "State"), () => Games);
        Directory.CreateDirectory(home);
        Assert.Throws<InvalidDataException>(() => sorter.AddSource(home));
        var root = Path.GetPathRoot(home)!;
        Assert.Throws<InvalidDataException>(() => sorter.AddSource(root));
    }

    [Fact]
    public void Dashboard_exposes_designated_source_management_and_scan_status()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MhwModManager.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var xaml = File.ReadAllText(Path.Combine(root!.FullName, "src", "MhwModManager.App", "MainWindow.xaml"));
        var vm = File.ReadAllText(Path.Combine(root.FullName, "src", "MhwModManager.App", "ViewModels", "MainWindowViewModel.AutoSort.cs"));
        Assert.Contains("AddAutoSortFolderCommand", xaml);
        Assert.Contains("RemoveAutoSortFolderCommand", xaml);
        Assert.DoesNotContain("ScanAutoSortFoldersCommand", xaml);
        Assert.Contains("ScheduleAutoSortScan();", vm);
        Assert.Contains("StartAutoSorting", vm);
    }


    [Fact]
    public async Task Bulk_import_routes_selected_archives_once_and_reuses_receipts_on_folder_replay()
    {
        var source = Path.Combine(Path.GetTempPath(), "umm-bulk-selected-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        try
        {
            var mhw = Path.Combine(source, "MHW armor.zip");
            var nier = Path.Combine(source, "NieR Automata outfit.zip");
            CreateZip(mhw, "nativePC/pl/armor/test.tex");
            CreateZip(nier, "mods/outfit.dds");

            var sorter = new GameModIntakeService(home, Path.Combine(home, "State"), () => Games);
            var progress = new ImmediateProgress<GameModIntakeProgress>();

            var result = await sorter.ImportPathsAsync([mhw, nier, mhw], progress, TestToken);

            Assert.Equal(2, result.Routed);
            Assert.Equal(0, result.NeedsReview);
            Assert.Single(Directory.GetFiles(Path.Combine(home, "Mods by Game", "monster-hunter-world", "Inbox")));
            Assert.Single(Directory.GetFiles(Path.Combine(home, "Mods by Game", "nier-automata", "Inbox")));
            Assert.True(File.Exists(mhw));
            Assert.True(File.Exists(nier));
            Assert.Contains(progress.Reports, update => update.Completed == 2 && update.Total == 2);

            var replay = await sorter.ImportPathsAsync([source], ct: TestToken);
            Assert.Equal(0, replay.Routed);
            Assert.Equal(2, replay.AlreadyPresent);
        }
        finally { Directory.Delete(source, recursive: true); }
    }

    [Fact]
    public async Task Bulk_import_reports_bad_archive_without_losing_valid_siblings()
    {
        var source = Path.Combine(Path.GetTempPath(), "umm-bulk-mixed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        try
        {
            var good = Path.Combine(source, "MHW gloves.zip");
            var bad = Path.Combine(source, "broken.rar");
            CreateZip(good, "nativePC/pl/armor/gloves.tex");
            await File.WriteAllTextAsync(bad, "not a RAR archive", TestToken);

            var sorter = new GameModIntakeService(home, Path.Combine(home, "State"), () => Games);
            var progress = new ImmediateProgress<GameModIntakeProgress>();
            var result = await sorter.ImportPathsAsync([bad, good], progress, TestToken);

            Assert.Equal(1, result.Routed);
            Assert.Equal(1, result.NeedsReview);
            Assert.True(File.Exists(bad));
            Assert.True(File.Exists(good));
            Assert.Contains(progress.Reports, update => update.Completed == 2 && update.Total == 2);
            Assert.Single(Directory.GetFiles(Path.Combine(home, "Mods by Game", "monster-hunter-world", "Inbox")));
        }
        finally { Directory.Delete(source, recursive: true); }
    }

    [Fact]
    public async Task Archive_only_folder_processes_independent_archives_under_per_archive_budget()
    {
        var source = Path.Combine(Path.GetTempPath(), "umm-many-archives-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        try
        {
            var mhw = Path.Combine(source, "MHW armor.zip");
            var nier = Path.Combine(source, "NieR Automata outfit.zip");
            CreateZip(mhw, "nativePC/pl/armor/armor.tex");
            CreateZip(nier, "mods/outfit.dds");
            var capacity = Math.Max(new FileInfo(mhw).Length, new FileInfo(nier).Length) + 1;
            Assert.True(new FileInfo(mhw).Length + new FileInfo(nier).Length > capacity);

            var sorter = new GameModIntakeService(home, Path.Combine(home, "State"), () => Games,
                collectionCopyBudget: capacity);
            var report = await sorter.ImportPathsAsync([source], ct: TestToken);

            Assert.Equal(2, report.Routed);
            Assert.Single(Directory.GetFiles(Path.Combine(home, "Mods by Game", "monster-hunter-world", "Inbox")));
            Assert.Single(Directory.GetFiles(Path.Combine(home, "Mods by Game", "nier-automata", "Inbox")));
        }
        finally { Directory.Delete(source, recursive: true); }
    }

    [Fact]
    public async Task Single_path_import_preserves_missing_source_failure_contract()
    {
        var sorter = new GameModIntakeService(home, Path.Combine(home, "State"), () => Games);
        var missing = Path.Combine(home, "not-created.zip");
        await Assert.ThrowsAsync<FileNotFoundException>(() => sorter.ImportPathAsync(missing, TestToken));
    }

    [Fact]
    public void Window_wires_drag_drop_and_multi_archive_file_picker_to_batch_intake()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MhwModManager.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var xaml = File.ReadAllText(Path.Combine(root!.FullName, "src", "MhwModManager.App", "MainWindow.xaml"));
        var window = File.ReadAllText(Path.Combine(root.FullName, "src", "MhwModManager.App", "MainWindow.xaml.cs"));
        var importer = File.ReadAllText(Path.Combine(root.FullName, "src", "MhwModManager.App", "ViewModels", "MainWindowViewModel.Import.cs"));
        Assert.Contains("PreviewDrop=\"OnWindowPreviewDrop\"", xaml);
        Assert.Contains("PreviewDragOver=\"OnWindowPreviewDragOver\"", xaml);
        Assert.Contains("OnWindowPreviewDrop", window);
        Assert.Contains("ImportModPathsAsync", window);
        Assert.Contains("Multiselect=true", importer);
    }


    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Explicit_mixed_zip_staging_preserves_shared_settings_and_the_original_zip(bool loaderPresent)
    {
        Directory.CreateDirectory(home);
        var game = GameProfile.Generic("stellar-blade", "Stellar Blade", Path.Combine(home, "Stellar"),
            "SB/Binaries/Win64/SB-Win64-Shipping.exe", "SB/Content/Paks/~mods") with { AdapterId = "unreal-paks" };
        var loader = Path.Combine(game.GameRoot, "SB", "Binaries", "Win64", "ue4ss");
        var settings = Path.Combine(loader, "UE4SS-settings.ini");
        if (loaderPresent)
        {
            Directory.CreateDirectory(Path.Combine(loader, "Mods"));
            await File.WriteAllTextAsync(Path.Combine(loader, "UE4SS.dll"), "inert test reference", TestToken);
            await File.WriteAllTextAsync(settings, "preserve it", TestToken);
        }
        var downloads = MhwModManager.Filesystem.GameModStorage.Resolve(home, game).DownloadsRoot;
        Directory.CreateDirectory(downloads);
        var path = Path.Combine(downloads, "Mixed.zip");
        string[] kept = [
            "SB/Binaries/Win64/ue4ss/Mods/Example/Scripts/main.lua",
            "SB/Content/Paks/~mods/CustomNanosuitSystem/definition.dekcns.json",
            "SB/Content/Paks/~mods/CustomNanosuitSystem/example.pak"
        ];
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (var member in kept.Append("SB/Binaries/Win64/ue4ss/UE4SS-settings.ini"))
                using (var output = zip.CreateEntry("transport/" + member).Open())
                    output.WriteByte(42);
        var original = await File.ReadAllBytesAsync(path, TestToken);

        var intake = new GameModIntakeService(home, Path.Combine(home, "State"), () => [game]);
        var review = Assert.Single((await intake.ImportPathAsync(path, TestToken)).Items);
        var evidence = Assert.IsType<SharedLoaderArchiveReview>(review.SharedLoaderReview);
        Assert.Equal(kept.Length, evidence.IncludedFiles);
        Assert.Equal(GameModIntakeStatus.NeedsReview, review.Status);
        var inbox = MhwModManager.Filesystem.GameModStorage.Resolve(home, game).InboxRoot;
        Assert.False(Directory.Exists(inbox));
        if (!loaderPresent)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => intake.AssignReviewedPackageAsync(review, game.Id, TestToken));
            Assert.False(Directory.Exists(inbox));
            Assert.Equal(original, await File.ReadAllBytesAsync(path, TestToken));
            return;
        }

        var stage = Assert.Single((await intake.AssignReviewedPackageAsync(review, game.Id, TestToken)).Items);
        Assert.Equal(GameModIntakeStatus.Routed, stage.Status);
        var directory = Assert.Single(Directory.EnumerateDirectories(inbox));
        var published = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(directory, file).Replace('\\', '/')).Order().ToArray();
        Assert.Equal(kept.Order(), published);
        Assert.Equal("preserve it", await File.ReadAllTextAsync(settings, TestToken));
        var again = Assert.Single((await intake.AssignReviewedPackageAsync(review, game.Id, TestToken)).Items);
        Assert.Equal(GameModIntakeStatus.AlreadyPresent, again.Status);
        Assert.Equal(original, await File.ReadAllBytesAsync(path, TestToken));

        await using (var stream = File.Open(path, FileMode.Append)) stream.WriteByte(0);
        await Assert.ThrowsAsync<InvalidDataException>(() => intake.AssignReviewedPackageAsync(review, game.Id, TestToken));
        Assert.Single(Directory.EnumerateDirectories(inbox));
    }

    private sealed class ImmediateProgress<T> : IProgress<T>
    {
        public List<T> Reports { get; } = [];
        public void Report(T value) => Reports.Add(value);
    }

    private static void CreateZip(string path, string internalFile)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var entryStream = zip.CreateEntry(internalFile).Open();
        entryStream.WriteByte(42);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(home)) Directory.Delete(home, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }
}
