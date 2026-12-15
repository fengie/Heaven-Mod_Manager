using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MhwModManager.App;
using MhwModManager.App.ViewModels;
using MhwModManager.Automation;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

/// <summary>
/// Structural groups are inspection evidence, never automatic installation authority.
/// All fixture names are synthetic; no user mod files are needed or published.
/// </summary>
public sealed class ModLayoutPreviewTests
{
    private static GameProfile Game(string id) => GameProfile.Generic(
        id, id, Path.Combine(Path.GetTempPath(), "layout-preview-game"),
        "Game.exe", "mods", nexusGameDomain: id == "stellar-blade" ? "stellarblade" : id);

    private static ModLayoutInspection Inspect(string game, params string[] paths) =>
        ModLayoutPreview.Inspect(ModBoundaryDiscovery.Discover(paths), Game(game), TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("", "Cosmetics/", "CNS companion data")]
    [InlineData("transport/", "Cosmetics/", "CNS companion data")]
    [InlineData("transport/", "", "Legacy CNS companion data")]
    public void Mixed_stellar_review_explains_sidecars_and_shared_loader_settings(string wrapper, string category, string expected)
    {
        var game = Game("stellar-blade") with { AdapterId = "unreal-paks", ModRootRelativePath = @"SB\Content\Paks" };
        string[] paths =
        [
            wrapper + "SB/Content/Paks/~mods/CustomNanosuitSystem/" + category + "example.dekcns.json",
            wrapper + "SB/Content/Paks/~mods/CustomNanosuitSystem/Cosmetics/fixture.pak",
            wrapper + "SB/Content/Paks/~mods/CustomNanosuitSystem/Cosmetics/fixture.utoc",
            wrapper + "SB/Content/Paks/~mods/CustomNanosuitSystem/Cosmetics/fixture.ucas",
            wrapper + "SB/Binaries/Win64/ue4ss/Mods/Example/Scripts/main.lua",
            wrapper + "SB/Binaries/Win64/ue4ss/UE4SS-settings.ini"
        ];
        var discovery = ModBoundaryDiscovery.Discover(paths.Reverse());
        var result = ModLayoutPreview.Inspect(discovery, game, TestContext.Current.CancellationToken);
        AssertConserved(paths, result);
        Assert.True(discovery.NeedsReview);
        Assert.Contains("shared UE4SS settings", Assert.Single(discovery.Candidates).Evidence, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(expected, Assert.Single(result.Groups, x => x.Files.Contains(paths[0])).Reason);
        Assert.Contains("Shared UE4SS settings", Assert.Single(result.Groups, x => x.Files.Contains(paths[5])).Reason);
        Assert.Contains(result.Groups, group => group.Kind == ModLayoutGroupKind.CompanionPattern && group.Files.Count == 3);
    }

    [Fact]
    public void Similar_settings_and_sidecar_names_outside_registered_project_stay_unclassified()
    {
        var game = Game("stellar-blade") with { AdapterId = "unreal-paks", ModRootRelativePath = @"SB\Content\Paks" };
        string[] files = ["Other/UE4SS-settings.ini", "Other/loose.dekcns.json"];
        var result = ModLayoutPreview.Inspect(ModBoundaryDiscovery.Discover(files), game, TestContext.Current.CancellationToken);
        AssertConserved(files, result);
        Assert.All(result.Groups, x => Assert.Equal(ModLayoutGroupKind.Unclassified, x.Kind));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(98)]
    public void Loose_cns_outfits_keep_each_sidecar_with_its_own_trio_for_review(int count)
    {
        var game = Game("stellar-blade") with { AdapterId = "unreal-paks", ModRootRelativePath = @"SB\Content\Paks" };
        var paths = Enumerable.Range(1, count).SelectMany(index =>
        {
            var dir = count == 1 ? "" : $"Collection/Set {index}/";
            return new[] { dir + "fit.dekcns.json", dir + "part.pak", dir + "part.utoc", dir + "part.ucas" };
        }).ToArray();
        var discovery = ModBoundaryDiscovery.Discover(paths.Reverse());
        var result = ModLayoutPreview.Inspect(discovery, game, TestContext.Current.CancellationToken);
        AssertConserved(paths, result);
        Assert.Equal(count, result.Groups.Count);
        Assert.All(result.Groups, group =>
        {
            Assert.Equal(ModLayoutGroupKind.PackageReview, group.Kind);
            Assert.Contains("CNS", group.Reason);
            Assert.DoesNotContain("Suggested folder", group.Reason);
            Assert.Equal(4, group.Files.Count);
            Assert.Single(group.Files.Select(Path.GetDirectoryName).Distinct());
        });
    }

    [Theory]
    [InlineData("extra.dll")]
    [InlineData("another.dekcns.json")]
    [InlineData("child/extra.txt")]
    [InlineData("manifest.json")]
    public void Extra_members_prevent_loose_cns_placement_hints(string extra)
    {
        var game = Game("stellar-blade") with { AdapterId = "unreal-paks", ModRootRelativePath = @"SB\Content\Paks" };
        string[] paths = ["one.dekcns.json", "part.pak", "part.utoc", "part.ucas", extra];
        var result = ModLayoutPreview.Inspect(ModBoundaryDiscovery.Discover(paths), game, TestContext.Current.CancellationToken);
        AssertConserved(paths, result);
        Assert.DoesNotContain(result.Groups, group => group.Reason.Contains("Possible CNS outfit", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sifu", "kit/part.ucas")]
    [InlineData("stellar-blade", "kit/other.ucas")]
    [InlineData("stellar-blade", "kit/part.sig")]
    [InlineData("stellar-blade", "Kit/part.ucas")]
    public void Wrong_profile_or_ambiguous_trios_cannot_suggest_cns(string id, string last)
    {
        var game = Game(id) with { AdapterId = "unreal-paks", ModRootRelativePath = @"SB\Content\Paks" };
        string[] paths = ["kit/one.dekcns.json", "kit/part.pak", "kit/part.utoc", last];
        var result = ModLayoutPreview.Inspect(ModBoundaryDiscovery.Discover(paths), game, TestContext.Current.CancellationToken);
        AssertConserved(paths, result);
        Assert.DoesNotContain(result.Groups, group => group.Reason.Contains("Possible CNS outfit", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Pack/CustomNanosuitSystem/Leaf", true)]
    [InlineData("Pack/SB/CustomNanosuitSystem/Leaf", true)]
    [InlineData("SB/Content/Paks/~mods/CustomNanosuitSystem/Cosmetics/Leaf", false)]
    [InlineData("Pack/SB/Content/Paks/~mods/CustomNanosuitSystem", false)]
    public void Loose_cns_review_distinguishes_wrapper_names_from_original_targets(string directory, bool loose)
    {
        var game = Game("stellar-blade") with { AdapterId = "unreal-paks", ModRootRelativePath = @"SB\Content\Paks" };
        string[] paths = [$"{directory}/fit.dekcns.json", $"{directory}/part.pak", $"{directory}/part.utoc", $"{directory}/part.ucas"];
        var result = ModLayoutPreview.Inspect(ModBoundaryDiscovery.Discover(paths), game, TestContext.Current.CancellationToken);
        AssertConserved(paths, result);
        Assert.Equal(loose, result.Groups.Any(group => group.Files.Count == 4 &&
            group.Reason.Contains("Possible CNS outfit", StringComparison.Ordinal)));
    }

    [Fact]
    public void Managed_review_checks_each_definition_before_showing_any_placement()
    {
        var home = Directory.CreateTempSubdirectory("cns-preview-");
        try
        {
            var game = Game("stellar-blade") with { AdapterId = "unreal-paks", ModRootRelativePath = @"SB\Content\Paks" };
            var source = Path.Combine(home.FullName, "Mods by Game", game.Id, "Installed", "Shelf");
            const string wrapped = "pack/SB/Content/Paks/~mods/CustomNanosuitSystem/Cosmetics/Set";
            foreach (var directory in new[] { "Loose", "Broken", wrapped })
            {
                var folder = Directory.CreateDirectory(Path.Combine(source, directory)).FullName;
                File.WriteAllText(Path.Combine(folder, "fit.dekcns.json"), directory == "Broken" ? "{"
                    : """[{"UniqueFitID":"one","OutfitPaths":["/Game/Example"]}]""");
                foreach (var name in new[] { "part.pak", "part.utoc", "part.ucas" })
                    File.WriteAllText(Path.Combine(folder, name), name);
            }
            var intake = new GameModIntakeService(home.FullName, Path.Combine(home.FullName, "State"), () => [game]);
            var review = intake.PreviewManagedCollectionLayoutWithEvidence(source, game, TestContext.Current.CancellationToken);
            Assert.Equal(3, review.Groups.Count);
            Assert.All(review.Groups, group => Assert.Equal(4, group.Files.Count));
            Assert.Contains("Suggested folder", Assert.Single(review.Groups, g => g.RelativePath == "Loose").Reason);
            Assert.Contains("Keep the original", Assert.Single(review.Groups, g => g.RelativePath == wrapped).Reason);
            var broken = Assert.Single(review.Groups, g => g.RelativePath == "Broken");
            Assert.Contains("unreadable or invalid", broken.Reason);
            Assert.DoesNotContain("Suggested folder", broken.Reason);
            Assert.False(Directory.Exists(Path.Combine(home.FullName, "State")));
        }
        finally { home.Delete(true); }
    }

    [Fact]
    public void Nested_members_share_one_read_only_shelf_with_loose_mains_and_keep_import_guards()
    {
        var home = Directory.CreateTempSubdirectory("layout-shelves-");
        try
        {
            var game = Game("stellar-blade");
            var ct = TestContext.Current.CancellationToken;
            var installed = Path.Combine(home.FullName, "Mods by Game", game.Id, "Installed");
            var shelf = Path.Combine(installed, "Outfits");
            var sources = new List<string>();
            foreach (var (name, count) in new[] { ("Outfits", 115), ("Textures", 39) })
                for (var i = 0; i < count; i++)
                {
                    var source = Directory.CreateDirectory(Path.Combine(installed, name, "Options", $"part{i}")).FullName;
                    File.WriteAllText(Path.Combine(source, "part.pak"), "fixture");
                    sources.Add(source);
                }
            File.WriteAllText(Path.Combine(shelf, "Main.pak"), "main");
            var intake = new GameModIntakeService(home.FullName, Path.Combine(home.FullName, "State"), () => [game]);
            string Root(string source) => ModLayoutPreview.InspectionRoot(home.FullName, source, game, [game]);
            var family = new LogicalModFamily("set", "set", "Set",
                [new ModDescriptor("a", "a", "A", sources[0], true, 1),
                 new ModDescriptor("b", "b", "B", sources[1], false, 2)], null);
            var row = new ModRowViewModel(family, () => { });
            Assert.Empty(row.SourcePath);
            var members = MainWindowViewModel.InspectionSources([row, row]);
            Assert.Equal(sources.Take(2), members);
            var tracked = members.Concat(sources.Skip(2)).Append(shelf).Append(Path.Combine(shelf, "missing"));
            var reviews = MainWindowViewModel.PreviewManagedCollectionLayouts(intake, home.FullName, game, [game], tracked, ct);
            Assert.Equal(3, reviews.Count);
            Assert.Equal(1, Assert.Single(reviews, r => r.Error != null).SourceCount);
            var scanned = reviews.Where(r => r.Inspection != null).ToArray();
            Assert.Equal(155, scanned.Sum(r => r.SourceCount));
            Assert.Equal(155, scanned.Sum(r => r.Inspection!.FileCount));
            Assert.Single(scanned.SelectMany(r => r.Inspection!.Groups).SelectMany(g => g.Files), f => f == "Main.pak");
            Assert.False(row.HasStagedChanges);
            Assert.Throws<InvalidDataException>(() => intake.PreviewManagedCollection(sources[0], game, ct));
            Assert.Throws<InvalidDataException>(() => Root(installed));
            Assert.Throws<InvalidDataException>(() => Root(Directory.CreateDirectory(installed + "-other").FullName));
            Assert.Throws<DirectoryNotFoundException>(() => Root(Path.Combine(shelf, "gone")));
            var live = Game("sifu") with { GameRoot = sources[1] };
            Assert.Throws<InvalidDataException>(() => ModLayoutPreview.InspectionRoot(home.FullName, sources[0], game, [game, live]));
            var legacy = Path.Combine(home.FullName, "Games", game.Id, "Mods", "Shelf");
            Assert.Equal(legacy, Root(Directory.CreateDirectory(Path.Combine(legacy, "part")).FullName));
            Assert.False(Directory.Exists(Path.Combine(home.FullName, "State")));
            Assert.False(Directory.Exists(Path.Combine(home.FullName, "Mods by Game", game.Id, "Inbox")));
        }
        finally { home.Delete(true); }
    }

    [Fact]
    public Task Compact_review_uses_window_theme_and_keeps_last_group_and_close_reachable() =>
        IsolatedWpfSession.RunAsync((_, _) =>
        {
            var groups = Enumerable.Range(1, 375).Select(i => new ModLayoutGroup($"group-{i}",
                ModLayoutGroupKind.PackageReview, [$"part-{i}.pak"], "Review")).ToArray();
            var window = new ModLayoutReviewWindow([new("Shelf", new("test", 375, groups), null, 160)]);
            try
            {
                var style = new Style(typeof(Window));
                style.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Bg")));
                window.Resources[typeof(Window)] = style;
                window.Resources["Bg"] = Brushes.Black;
                var client = Assert.IsType<Grid>(window.Content);
                client.Measure(new Size(740, 396));
                client.Arrange(new Rect(0, 0, 740, 396));
                client.UpdateLayout();
                Assert.Same(Brushes.Black, window.Background);
                window.Resources["Bg"] = Brushes.Ivory;
                Assert.Same(Brushes.Ivory, window.Background);
                var table = Assert.Single(client.Children.OfType<MhwModManager.App.ResizePane>().Select(pane => pane.Child).OfType<DataGrid>());
                var details = Assert.Single(client.Children.OfType<MhwModManager.App.ResizePane>().Select(pane => pane.Child).OfType<TextBox>());
                var close = Assert.Single(client.Children.OfType<Button>());
                Assert.True(table.ActualHeight >= 110);
                Assert.True(details.ActualHeight >= 70);
                Assert.True(close.TranslatePoint(new Point(0, close.ActualHeight), client).Y <= client.ActualHeight);
                table.SelectedIndex = 374;
                table.ScrollIntoView(table.SelectedItem);
                client.UpdateLayout();
                Assert.NotNull(table.ItemContainerGenerator.ContainerFromIndex(374));
                Assert.Contains("part-375.pak", details.Text);
                Assert.True(details.IsReadOnly);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        });

    private static void AssertConserved(string[] paths, ModLayoutInspection inspection)
    {
        var expected = paths.Select(path => path.Replace('\\', '/'))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var actual = inspection.Groups.SelectMany(group => group.Files)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(expected, actual);
        Assert.Equal(expected.Length, inspection.FileCount);
        Assert.Equal(actual.Length, actual.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData("unreal-paks", "unreal-container-members/v1", ModLayoutGroupKind.CompanionPattern)]
    [InlineData("generic-folder", "generic/v1", ModLayoutGroupKind.Unclassified)]
    public void Root_pak_pattern_is_recognized_only_with_unreal_game_context(
        string adapter, string profileId, ModLayoutGroupKind kind)
    {
        string[] paths = ["Single.pak"];
        var game = Game("wuchang") with { AdapterId = adapter };
        var result = ModLayoutPreview.Inspect(
            ModBoundaryDiscovery.Discover(paths), game, TestContext.Current.CancellationToken);

        Assert.Equal(profileId, result.ProfileId);
        Assert.Equal(kind, Assert.Single(result.Groups).Kind);
        AssertConserved(paths, result);
    }

    [Fact]
    public void Unreal_adapter_keeps_partial_containers_and_loader_groups_visible()
    {
        string[] paths = [
            "Complete/Outfit.pak", "Complete/Outfit.utoc", "Complete/Outfit.ucas",
            "Partial/Outfit.pak", "Partial/Outfit.utoc", "UE4SS/Mods/Shared.pak"];
        var game = Game("wuchang") with { AdapterId = "unreal-paks" };
        var result = ModLayoutPreview.Inspect(
            ModBoundaryDiscovery.Discover(paths), game, TestContext.Current.CancellationToken);

        Assert.Collection(result.Groups,
            group => Assert.Equal(ModLayoutGroupKind.CompanionPattern, group.Kind),
            group => Assert.Equal(ModLayoutGroupKind.PartialCompanionPattern, group.Kind),
            group => Assert.Equal(ModLayoutGroupKind.PackageReview, group.Kind));
        AssertConserved(paths, result);
    }

    [Theory]
    [InlineData("unreal-paks", true, ModLayoutGroupKind.PackageReview)]
    [InlineData("generic-folder", true, ModLayoutGroupKind.Unclassified)]
    [InlineData("unreal-paks", false, ModLayoutGroupKind.Unclassified)]
    public void Loose_ue4ss_mod_requires_both_game_context_and_an_activation_marker(
        string adapter, bool activated, ModLayoutGroupKind kind)
    {
        string[] paths = activated
            ? ["Loose/Scripts/main.lua", "Loose/enabled.txt", "Loose/README.md", "Loose/config/settings.ini"]
            : ["Loose/Scripts/main.lua", "Loose/README.md", "Loose/config/settings.ini"];
        var result = ModLayoutPreview.Inspect(ModBoundaryDiscovery.Discover(paths),
            Game("wuchang") with { AdapterId = adapter }, TestContext.Current.CancellationToken);

        Assert.All(result.Groups, group => Assert.Equal(kind, group.Kind));
        if (kind == ModLayoutGroupKind.PackageReview)
            Assert.Equal("Loose", Assert.Single(result.Groups).RelativePath);
        AssertConserved(paths, result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Collection/")]
    public void Loose_ue4ss_evidence_does_not_hide_other_layouts_in_a_mixed_folder(string prefix)
    {
        string[] paths = [
            "enabled.txt", "Scripts/main.lua", "config/settings.ini", "Outfit/Other.pak",
            "Installer/fomod/ModuleConfig.xml", "Installer/Options/Optional.pak", "Separate.7z"];
        paths = paths.Select(path => prefix + path).ToArray();
        var result = ModLayoutPreview.Inspect(ModBoundaryDiscovery.Discover(paths),
            Game("wuchang") with { AdapterId = "unreal-paks" }, TestContext.Current.CancellationToken);

        Assert.Equal(4, result.Groups.Count);
        var loader = Assert.Single(result.Groups, group => group.RelativePath ==
            (prefix.Length == 0 ? "." : prefix.TrimEnd('/')));
        Assert.Equal(ModLayoutGroupKind.PackageReview, loader.Kind);
        Assert.Equal(new[] { prefix + "config/settings.ini", prefix + "enabled.txt", prefix + "Scripts/main.lua" },
            loader.Files);
        var installer = Assert.Single(result.Groups, group => group.RelativePath == prefix + "Installer");
        Assert.Equal(ModLayoutGroupKind.PackageReview, installer.Kind);
        Assert.Contains("FOMOD", installer.Reason);
        Assert.Equal(2, installer.Files.Count);
        Assert.Contains(result.Groups, group => group.RelativePath == prefix + "Outfit/Other" &&
            group.Kind == ModLayoutGroupKind.CompanionPattern);
        Assert.Contains(result.Groups, group => group.RelativePath == prefix + "Separate.7z" &&
            group.Kind == ModLayoutGroupKind.ArchiveReview);
        AssertConserved(paths, result);
    }

    [Theory]
    [InlineData("dlls/.dll", null, false)]
    [InlineData("dlls/main.dll", null, true)]
    [InlineData("dlls/Example.dll", null, false)]
    [InlineData("dlls/Example.dll", "Example", true)]
    [InlineData("Named/dlls/Named.dll", "Collection", true)]
    public void Loose_ue4ss_requires_an_attributable_native_entrypoint(
        string entrypoint, string? sourceName, bool recognized)
    {
        var activationMarker = entrypoint.StartsWith("Named/", StringComparison.Ordinal)
            ? "Named/enabled.txt" : "enabled.txt";
        string[] paths = [activationMarker, entrypoint];
        var result = ModLayoutPreview.Inspect(ModBoundaryDiscovery.Discover(paths, sourceName),
            Game("wuchang") with { AdapterId = "unreal-paks" }, TestContext.Current.CancellationToken);

        Assert.Equal(recognized, result.Groups.Any(group => group.Kind == ModLayoutGroupKind.PackageReview));
        AssertConserved(paths, result);
    }

    [Fact]
    public void Boundary_discovery_retains_even_files_omitted_from_automatic_candidates()
    {
        string[] paths = ["readme.md", "screenshots/preview.png", "unknown.bin"];
        var discovery = ModBoundaryDiscovery.Discover(paths);
        Assert.NotNull(discovery.FileInventory);
        Assert.Equal(paths.Order(StringComparer.OrdinalIgnoreCase), discovery.FileInventory);
        AssertConserved(paths, ModLayoutPreview.Inspect(discovery, Game("sifu"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Bare_sifu_companions_are_visible_without_game_named_wrapper_folders()
    {
        string[] paths = ["OutfitA.pak", "OutfitA.sig", "OutfitB.pak", "OutfitB.sig"];
        var result = Inspect("sifu", paths);
        Assert.Equal("unreal-pak-signature/v1", result.ProfileId);
        Assert.Equal(2, result.Groups.Count);
        Assert.All(result.Groups, group =>
        {
            Assert.Equal(ModLayoutGroupKind.CompanionPattern, group.Kind);
            Assert.Equal(2, group.Files.Count);
            Assert.Contains("not proof", group.Reason, StringComparison.OrdinalIgnoreCase);
        });
        AssertConserved(paths, result);
    }

    [Fact]
    public void Nested_stellar_companions_do_not_require_a_repeated_SB_installation_tree()
    {
        string[] paths = [
            "Collection/A/One_P.pak", "Collection/A/One_P.ucas", "Collection/A/One_P.utoc",
            "Collection/B/Two_P.pak", "Collection/B/Two_P.ucas", "Collection/B/Two_P.utoc"];
        var result = Inspect("stellar-blade", paths);
        Assert.Equal("unreal-iostore-companions/v1", result.ProfileId);
        Assert.Equal(2, result.Groups.Count);
        Assert.All(result.Groups, group => Assert.Equal(ModLayoutGroupKind.CompanionPattern, group.Kind));
        AssertConserved(paths, result);
    }

    [Fact]
    public void Same_stem_in_different_folders_is_never_joined_across_sources()
    {
        string[] paths = ["A/Skin.pak", "A/Skin.sig", "B/Skin.pak", "B/Skin.sig"];
        var result = Inspect("sifu", paths);
        Assert.Equal(2, result.Groups.Count);
        Assert.All(result.Groups, group => Assert.Single(group.Files.Select(Path.GetDirectoryName).Distinct()));
        AssertConserved(paths, result);
    }

    [Fact]
    public void Companion_matching_is_case_insensitive_but_preserves_original_spelling()
    {
        string[] paths = ["Set/Outfit.PAK", "set/outfit.SIG"];
        var result = Inspect("sifu", paths);
        Assert.Equal(ModLayoutGroupKind.CompanionPattern, Assert.Single(result.Groups).Kind);
        AssertConserved(paths, result);
    }

    [Fact]
    public void Partial_patterns_and_unclassified_files_are_not_discarded_or_declared_invalid()
    {
        string[] paths = ["Complete.pak", "Complete.sig", "Partial.pak", "readme.md", "extra.bin"];
        var result = Inspect("sifu", paths);
        Assert.Contains(result.Groups, group => group.Kind == ModLayoutGroupKind.PartialCompanionPattern);
        Assert.Contains(result.Groups, group => group.Kind == ModLayoutGroupKind.Unclassified);
        AssertConserved(paths, result);
    }

    [Fact]
    public void Fomod_choices_remain_one_review_scope_including_all_options()
    {
        string[] paths = [
            "Package/fomod/ModuleConfig.xml", "Package/Options/A.pak", "Package/Options/A.sig",
            "Package/Options/B.pak", "Package/Options/B.sig", "Package/readme.md"];
        var result = Inspect("sifu", paths);
        Assert.Equal(ModLayoutGroupKind.PackageReview, Assert.Single(result.Groups).Kind);
        AssertConserved(paths, result);
    }

    [Fact]
    public void Metadata_is_a_review_boundary_not_unvalidated_permission_to_split_a_package()
    {
        string[] paths = ["Package/manifest.json", "Package/A.pak", "Package/A.sig", "Package/B.pak", "Package/B.sig"];
        var result = Inspect("sifu", paths);
        Assert.Equal(ModLayoutGroupKind.PackageReview, Assert.Single(result.Groups).Kind);
        AssertConserved(paths, result);
    }

    [Fact]
    public void Shared_loader_contents_stay_together_and_do_not_hide_unrelated_siblings()
    {
        string[] paths = [
            "UE4SS/Mods/A/Scripts/main.lua", "UE4SS/Mods/B/Scripts/main.lua", "UE4SS/UE4SS.dll",
            "Outfit.pak", "Outfit.sig"];
        var result = Inspect("sifu", paths);
        Assert.Equal(2, result.Groups.Count);
        Assert.Contains(result.Groups, group => group.Kind == ModLayoutGroupKind.PackageReview && group.Files.Count == 3);
        Assert.Contains(result.Groups, group => group.Kind == ModLayoutGroupKind.CompanionPattern);
        AssertConserved(paths, result);
    }

    [Fact]
    public void Unknown_games_do_not_inherit_Sifu_semantics_from_extensions()
    {
        string[] paths = ["A.pak", "A.sig", "archive.zip"];
        var result = Inspect("unknown-game", paths);
        Assert.Equal("generic/v1", result.ProfileId);
        Assert.DoesNotContain(result.Groups, group => group.Kind == ModLayoutGroupKind.CompanionPattern);
        Assert.Contains(result.Groups, group => group.Kind == ModLayoutGroupKind.ArchiveReview);
        AssertConserved(paths, result);
    }

    [Fact]
    public void Two_thousand_nested_sifu_patterns_are_all_accounted_for_deterministically()
    {
        var paths = Enumerable.Range(0, 2000).SelectMany(index => new[]
        {
            $"Collection/Downloads/Archive/Outfits/{index:D4}/Outfit.pak",
            $"Collection/Downloads/Archive/Outfits/{index:D4}/Outfit.sig"
        }).ToArray();
        var first = Inspect("sifu", paths);
        var reversed = Inspect("sifu", paths.Reverse().ToArray());
        Assert.Equal(2000, first.Groups.Count);
        Assert.Equal(first.Groups.Select(group => group.RelativePath), reversed.Groups.Select(group => group.RelativePath));
        AssertConserved(paths, first);
        AssertConserved(paths, reversed);
    }

    [Theory]
    [InlineData("../outside.pak")]
    [InlineData("C:/outside.pak")]
    [InlineData("/outside.pak")]
    public void Existing_unsafe_path_rejection_is_preserved(string path)
    {
        Assert.Throws<InvalidDataException>(() => Inspect("sifu", path));
    }

    [Fact]
    public void Missing_inventory_is_not_reported_as_a_successful_empty_inspection()
    {
        var legacy = new ModBoundaryResult([]);
        Assert.Throws<InvalidOperationException>(() => ModLayoutPreview.Inspect(legacy, Game("sifu"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void An_observed_empty_inventory_is_distinct_from_missing_evidence()
    {
        var result = Inspect("sifu");
        Assert.Equal(0, result.FileCount);
        Assert.Empty(result.Groups);
    }
}
