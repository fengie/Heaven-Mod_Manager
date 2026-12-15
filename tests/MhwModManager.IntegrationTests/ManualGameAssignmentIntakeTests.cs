using System.ComponentModel;
using System.IO.Compression;
using System.Windows.Automation;
using System.Windows.Controls;
using MhwModManager.App;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using Xunit;
using Visibility = System.Windows.Visibility;

namespace MhwModManager.IntegrationTests;

/// <summary>
/// A deliberate game choice can route one review-only, structurally independent
/// package, but cannot turn a collection or installer into a guessed single mod.
/// </summary>
public sealed class ManualGameAssignmentIntakeTests : IDisposable
{
    private readonly string home = Path.Combine(Path.GetTempPath(),
        "umm-manual-game-assignment-" + Guid.NewGuid().ToString("N"));
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    private IReadOnlyList<GameProfile> Games =>
    [
        GameProfile.MonsterHunterWorld(Path.Combine(home, "MHW")),
        GameProfile.Generic("nier-automata", "NieR:Automata", Path.Combine(home, "NieR"),
            "NieRAutomata.exe", "mods")
    ];

    private GameModIntakeService CreateService(ArchiveInspector? inspector = null)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var manager = Path.Combine(home, "Manager");
        return new GameModIntakeService(manager, Path.Combine(manager, "State"), () => Games, inspector);
    }

    [Fact]
    public async Task Mixed_folder_review_identifies_stray_file_without_offering_game_assignment()
    {
        var source = Directory.CreateDirectory(Path.Combine(home, "Downloads")).FullName;
        var zipPath = Path.Combine(source, "MHW Armor.zip");
        var stray = Path.Combine(source, "unknown.bin");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        using (var entry = archive.CreateEntry("nativePC/pl/armor/base.tex").Open())
            entry.WriteByte(42);
        await File.WriteAllTextAsync(stray, "unattributed", TestToken);

        var service = CreateService();
        var report = await service.ImportPathsAsync([source], ct: TestToken);
        Assert.Equal(1, report.Routed);
        var review = Assert.Single(report.Items, item => item.Status == GameModIntakeStatus.NeedsReview);
        Assert.Equal(stray, review.SourcePath);

        await IsolatedWpfSession.RunAsync((_, _) =>
        {
            var window = new ModIntakeReviewWindow(report);
            try
            {
                window.EnableManualAssignment(Games,
                    (candidate, game) => service.AssignReviewedPackageAsync(candidate, game, TestToken));
                var panel = Assert.IsType<DockPanel>(window.Content);
                var grid = Assert.Single(panel.Children.OfType<MhwModManager.App.ResizePane>().Select(pane => pane.Child).OfType<DataGrid>());
                var controls = Assert.Single(panel.Children.OfType<StackPanel>());
                var actions = Assert.Single(controls.Children.OfType<WrapPanel>());
                var games = Assert.Single(actions.Children.OfType<ComboBox>());
                var assign = Assert.Single(actions.Children.OfType<Button>());

                grid.SelectedItem = review;
                games.SelectedIndex = 0;
                Assert.False(assign.IsEnabled);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public Task Sorted_review_updates_the_assigned_package_and_preserves_other_candidates() =>
        IsolatedWpfSession.RunAsync((_, _) =>
        {
            var unrelated = new GameModIntakeItem("Zebra.zip", null, GameModIntakeStatus.NeedsReview, "Unknown game");
            var selected = new GameModIntakeItem("Aardvark.zip", null, GameModIntakeStatus.NeedsReview, "Unknown game");
            var assigned = selected with { GameId = "nier-automata", Status = GameModIntakeStatus.Routed };
            var window = new ModIntakeReviewWindow(new GameModIntakeScan([unrelated, selected]));
            try
            {
                var grid = Assert.Single(Assert.IsType<DockPanel>(window.Content).Children.OfType<MhwModManager.App.ResizePane>().Select(pane => pane.Child).OfType<DataGrid>());
                grid.Items.SortDescriptions.Add(new SortDescription(nameof(GameModIntakeItem.SourcePath), ListSortDirection.Ascending));
                Assert.Same(selected, grid.Items[0]);
                grid.SelectedItem = selected;

                window.RecordAssignment(selected, assigned);

                Assert.Collection(Assert.IsAssignableFrom<IEnumerable<GameModIntakeItem>>(grid.ItemsSource),
                    first => Assert.Same(unrelated, first), second => Assert.Same(assigned, second));
                Assert.Collection(grid.Items.Cast<GameModIntakeItem>(),
                    first => Assert.Same(assigned, first), second => Assert.Same(unrelated, second));
                Assert.Same(assigned, grid.SelectedItem);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        });

    [Fact]
    public Task Shared_loader_package_can_be_staged_in_its_reviewed_game_only() =>
        IsolatedWpfSession.RunAsync((_, _) =>
        {
            Directory.CreateDirectory(home);
            var source = Path.Combine(home, "Mixed.zip");
            using (ZipFile.Open(source, ZipArchiveMode.Create)) { }
            var candidate = new GameModIntakeItem(source, null, GameModIntakeStatus.NeedsReview, "Shared settings")
            {
                SharedLoaderReview = new(source, new string('0', 64), Games[1].Id, 2)
            };
            var window = new ModIntakeReviewWindow(new GameModIntakeScan([candidate]));
            try
            {
                window.EnableManualAssignment(Games, (_, _) => throw new InvalidOperationException());
                var panel = Assert.IsType<DockPanel>(window.Content);
                var grid = Assert.Single(panel.Children.OfType<MhwModManager.App.ResizePane>().Select(pane => pane.Child).OfType<DataGrid>());
                var controls = Assert.Single(panel.Children.OfType<StackPanel>());
                var actions = Assert.Single(controls.Children.OfType<WrapPanel>());
                var games = Assert.Single(actions.Children.OfType<ComboBox>());
                var assign = Assert.Single(actions.Children.OfType<Button>());
                grid.SelectedItem = candidate;

                const string label = "Stage package files without shared settings";
                Assert.Equal(label, assign.Content);
                Assert.Equal(label, AutomationProperties.GetName(assign));
                Assert.False(assign.IsEnabled);
                games.SelectedItem = Assert.Single(games.Items.OfType<GameProfile>(), game => game.Id == Games[0].Id);
                Assert.False(assign.IsEnabled);
                games.SelectedItem = Assert.Single(games.Items.OfType<GameProfile>(), game => game.Id == Games[1].Id);
                Assert.True(assign.IsEnabled);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        });

    [Fact]
    public Task Held_layout_review_shows_exact_paths_and_clears_details_when_selection_changes() =>
        IsolatedWpfSession.RunAsync((_, _) =>
        {
            const string shared = "nativePC/pl/armor/base.tex";
            const string branchMember = "alternate/" + shared;
            var held = new GameModIntakeItem("collection.zip!/alternate/nativePC", null,
                GameModIntakeStatus.NeedsReview, "Review shared destinations.")
            {
                LayoutReview = new("alternate/nativePC", ModLayoutGroupKind.PackageReview, [branchMember], "Review shared destinations.")
                {
                    SharedDestinations = [shared]
                }
            };
            var ordinary = new GameModIntakeItem("independent.zip", null, GameModIntakeStatus.NeedsReview, "Unknown game");
            var window = new ModIntakeReviewWindow(new GameModIntakeScan([held, ordinary]));
            try
            {
                var panel = Assert.IsType<DockPanel>(window.Content);
                var grid = Assert.Single(panel.Children.OfType<MhwModManager.App.ResizePane>().Select(pane => pane.Child).OfType<DataGrid>());
                var details = Assert.Single(panel.Children.OfType<MhwModManager.App.ResizePane>().Select(pane => pane.Child).OfType<ListBox>());
                Assert.Equal(Visibility.Collapsed, details.Visibility);
                grid.SelectedItem = held;
                Assert.Equal(Visibility.Visible, details.Visibility);
                Assert.Equal(new[] { "Shared destination: " + shared, branchMember }, details.Items.Cast<string>());
                grid.SelectedItem = ordinary;
                Assert.Equal(Visibility.Collapsed, details.Visibility);
                Assert.Empty(details.Items);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Authored_archive_uses_explicit_instructions_for_the_exact_reviewed_family(bool wrapped, bool nested)
    {
        Directory.CreateDirectory(home);
        var input = Path.Combine(home, "collection.zip");
        const string main = "Main File/nativePC/pl/armor/base.tex";
        const string option = "Optional File - Alternate/nativePC/pl/armor/base.tex";
        var familyArchive = nested ? Path.Combine(home, "inner.zip") : input;
        var wrapper = wrapped ? "Wrapped/Family/" : "";
        using (var zip = ZipFile.Open(familyArchive, ZipArchiveMode.Create))
        {
            foreach (var path in new[] { main, option })
                using (var entry = new StreamWriter(zip.CreateEntry(wrapper + path).Open()))
                    entry.Write(path);
        }
        if (nested)
        {
            using var zip = ZipFile.Open(input, ZipArchiveMode.Create);
            zip.CreateEntryFromFile(familyArchive, "Backup/Family.zip");
        }

        var sourceBytes = await File.ReadAllBytesAsync(input, TestToken);
        var service = CreateService();
        var item = Assert.Single((await service.ImportPathAsync(input, TestToken)).Items);
        Assert.Equal(GameModIntakeStatus.NeedsReview, item.Status);
        var identity = Assert.IsType<ArchiveReviewIdentity>(item.AuthoredArchiveReview);
        Assert.Null(item.ArchiveReview);
        Assert.Equal(nested ? 2 : 1, identity.Members.Count);
        Assert.Equal(wrapped ? wrapper.TrimEnd('/') : ".", identity.Members[^1].RelativePath);
        Assert.Equal(ModBoundaryKind.Review, identity.Members[^1].Kind);
        var inbox = GameModStorage.Resolve(Path.Combine(home, "Manager"), Games[0]).InboxRoot;
        await Assert.ThrowsAsync<InvalidDataException>(() => service.AssignReviewedPackageAsync(item, Games[0].Id, TestToken));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.StageWithAuthorInstructionsAsync(
            item, "The optional file requires the main file. Do not use with the main file.", TestToken));
        Assert.False(Directory.Exists(inbox));

        const string instructions = "The optional file requires the main file.";
        var staged = Assert.Single((await service.StageWithAuthorInstructionsAsync(item, instructions, TestToken)).Items);
        Assert.Equal(GameModIntakeStatus.Routed, staged.Status);
        Assert.Equal(Games[0].Id, staged.GameId);
        var published = Assert.Single(Directory.EnumerateDirectories(inbox));
        Assert.Equal(main, await File.ReadAllTextAsync(Path.Combine(published, main), TestToken));
        Assert.Equal(option, await File.ReadAllTextAsync(Path.Combine(published, option), TestToken));
        Assert.Equal(instructions, await File.ReadAllTextAsync(Path.Combine(published, "Manager supplied author instructions.txt"), TestToken));
        Assert.Collection(AuthoredPackageFamily.Read(published, Games[0], TestToken).OrderBy(part => part.Role),
            mainPart => Assert.Equal("Main", mainPart.Role), optionalPart => Assert.Equal("Optional", optionalPart.Role));
        Assert.Equal(1, (await service.StageWithAuthorInstructionsAsync(item, instructions, TestToken)).AlreadyPresent);
        Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(input, TestToken));
        Assert.False(Directory.Exists(Games[0].GameRoot));

        await using (var stream = File.Open(input, FileMode.Append))
            stream.WriteByte(0);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.StageWithAuthorInstructionsAsync(item, instructions, TestToken));
        Assert.Single(Directory.EnumerateDirectories(inbox));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Authored_folder_stages_only_the_unchanged_reviewed_family(bool wrapped)
    {
        const string main = "Main File/nativePC/pl/armor/base.tex";
        const string option = "Optional File - Alternate/nativePC/pl/armor/base.tex";
        const string instructions = "The optional file requires the main file.";
        var input = Path.Combine(home, "collection");
        var family = wrapped ? Path.Combine(input, "Backup", "Family") : input;
        foreach (var (file, contents) in new[] { (main, "base"), (option, "alt!") })
        {
            var target = Path.Combine(family, file);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllTextAsync(target, contents, TestToken);
        }
        var service = CreateService();
        var held = Assert.Single((await service.ImportPathAsync(input, TestToken)).Items);
        Assert.Equal(GameModIntakeStatus.NeedsReview, held.Status);
        Assert.Null(held.AuthoredArchiveReview);
        Assert.Equal(family, Assert.IsType<FolderReviewIdentity>(held.AuthoredFolderReview).FolderPath);
        var inbox = GameModStorage.Resolve(Path.Combine(home, "Manager"), Games[0]).InboxRoot;
        await Assert.ThrowsAsync<InvalidDataException>(() => service.AssignReviewedPackageAsync(held, Games[0].Id, TestToken));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.StageWithAuthorInstructionsAsync(held,
            "The optional file requires the main file. Do not use with the main file.", TestToken));
        Assert.False(Directory.Exists(inbox));

        var originalOptional = Path.Combine(family, option);
        var originalTime = File.GetLastWriteTimeUtc(originalOptional);
        await File.WriteAllTextAsync(originalOptional, "edit", TestToken);
        File.SetLastWriteTimeUtc(originalOptional, originalTime);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.StageWithAuthorInstructionsAsync(held, instructions, TestToken));
        Assert.False(Directory.Exists(inbox));
        await File.WriteAllTextAsync(originalOptional, "alt!", TestToken);

        var staged = await service.StageWithAuthorInstructionsAsync(held, instructions, TestToken);
        Assert.Equal(1, staged.Routed);
        var published = Assert.Single(Directory.EnumerateDirectories(inbox));
        Assert.Equal("base", await File.ReadAllTextAsync(Path.Combine(published, main), TestToken));
        Assert.Equal("alt!", await File.ReadAllTextAsync(Path.Combine(published, option), TestToken));
        Assert.Equal(instructions, await File.ReadAllTextAsync(Path.Combine(published, "Manager supplied author instructions.txt"), TestToken));
        Assert.Equal(1, (await service.StageWithAuthorInstructionsAsync(held, instructions, TestToken)).AlreadyPresent);
        Assert.Empty(Directory.GetFiles(family));
        Assert.False(Directory.Exists(Games[0].GameRoot));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Review_shows_author_instructions_only_for_a_bound_family(bool archive) =>
        IsolatedWpfSession.RunAsync((_, _) =>
        {
            var held = new GameModIntakeItem("collection.zip", null, GameModIntakeStatus.NeedsReview, "Review the optional files.")
            {
                AuthoredArchiveReview = archive ? new("collection.zip", new string('0', 64), [new(".", ModBoundaryKind.Review)]) : null,
                AuthoredFolderReview = archive ? null : new("collection", new string('0', 64))
            };
            var ordinary = new GameModIntakeItem("unknown.zip", null, GameModIntakeStatus.NeedsReview, "Unknown game.");
            var window = new ModIntakeReviewWindow(new GameModIntakeScan([held, ordinary]));
            try
            {
                window.EnableManualAssignment(Games, (_, _) => throw new InvalidOperationException(),
                    (_, _) => throw new InvalidOperationException());
                var panel = Assert.IsType<DockPanel>(window.Content);
                var grid = Assert.Single(panel.Children.OfType<MhwModManager.App.ResizePane>().Select(pane => pane.Child).OfType<DataGrid>());
                var controls = Assert.Single(panel.Children.OfType<StackPanel>());
                var instructionButton = Assert.Single(controls.Children.OfType<Button>());
                var assignment = Assert.Single(Assert.Single(controls.Children.OfType<WrapPanel>()).Children.OfType<Button>());
                grid.SelectedItem = held;
                Assert.Equal(Visibility.Visible, instructionButton.Visibility);
                Assert.Equal("Add author instructions", instructionButton.Content);
                Assert.True(instructionButton.IsEnabled);
                Assert.False(assignment.IsEnabled);
                grid.SelectedItem = ordinary;
                Assert.Equal(Visibility.Collapsed, instructionButton.Visibility);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        });

    [Fact]
    public async Task Unknown_standalone_folder_can_be_assigned_only_to_a_registered_game_and_replayed()
    {
        var selected = Path.Combine(home, "Unknown Outfit");
        Directory.CreateDirectory(selected);
        var original = Path.Combine(selected, "plugin.dll");
        await File.WriteAllTextAsync(original, "payload", TestToken);
        var service = CreateService();
        Assert.Equal(1, (await service.ImportPathAsync(selected, TestToken)).NeedsReview);

        var result = await service.AssignReviewedPackageAsync(selected, "nier-automata", TestToken);
        Assert.Equal(1, result.Routed);
        Assert.Equal("nier-automata", Assert.Single(result.Items).GameId);
        Assert.Contains("manually", Assert.Single(result.Items).Reason, StringComparison.OrdinalIgnoreCase);
        var inbox = Path.Combine(home, "Manager", "Mods by Game", "nier-automata", "Inbox");
        Assert.Single(Directory.GetDirectories(inbox));
        Assert.True(File.Exists(original));
        Assert.False(Directory.Exists(Path.Combine(home, "Manager", "Mods by Game",
            "monster-hunter-world", "Inbox")));

        var repeat = await service.AssignReviewedPackageAsync(selected, "nier-automata", TestToken);
        Assert.Equal(0, repeat.Routed);
        Assert.Equal(1, repeat.AlreadyPresent);
    }

    [Fact]
    public async Task Unknown_single_archive_can_be_assigned_with_original_untouched()
    {
        Directory.CreateDirectory(home);
        var selected = Path.Combine(home, "Unknown Mod.zip");
        using (var zip = ZipFile.Open(selected, ZipArchiveMode.Create))
        {
            using var payload = zip.CreateEntry("plugin.dll").Open();
            await payload.WriteAsync(new byte[] { 42 }, TestToken);
        }
        var service = CreateService();
        Assert.Equal(1, (await service.ImportPathAsync(selected, TestToken)).NeedsReview);

        var result = await service.AssignReviewedPackageAsync(selected, "nier-automata", TestToken);
        Assert.Equal(1, result.Routed);
        Assert.True(File.Exists(selected));
        var inbox = Path.Combine(home, "Manager", "Mods by Game", "nier-automata", "Inbox");
        Assert.Single(Directory.GetFiles(inbox));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Manual_assignment_rechecks_the_selected_game_after_waiting_to_publish(bool useArchive)
    {
        Directory.CreateDirectory(home);
        var source = Path.Combine(home, useArchive ? "Unknown Mod.zip" : "Unknown Mod");
        if (useArchive)
        {
            using var zip = ZipFile.Open(source, ZipArchiveMode.Create);
            using var payload = zip.CreateEntry("plugin.dll").Open();
            await payload.WriteAsync(new byte[] { 42 }, TestToken);
        }
        else
        {
            Directory.CreateDirectory(source);
            await File.WriteAllBytesAsync(Path.Combine(source, "plugin.dll"), new byte[] { 42 }, TestToken);
        }
        var original = useArchive ? source : Path.Combine(source, "plugin.dll");
        var bytes = await File.ReadAllBytesAsync(original, TestToken);
        var manager = Path.Combine(home, "Manager");
        var state = Path.Combine(manager, "State");
        Directory.CreateDirectory(state);
        var scratch = Path.Combine(state, "ModIntakeScratch");
        var games = Games;
        var selected = games.Single(game => game.Id == "nier-automata");
        var service = new GameModIntakeService(manager, state, () => Volatile.Read(ref games));

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        Task<GameModIntakeScan> assignment;
        await using (var heldLock = new FileStream(Path.Combine(state, "mod-intake-receipts.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            assignment = service.AssignReviewedPackageAsync(source, selected.Id, deadline.Token);
            try
            {
                while (!Directory.Exists(scratch) || !Directory.EnumerateFileSystemEntries(scratch).Any())
                {
                    Assert.False(assignment.IsCompleted);
                    await Task.Delay(20, deadline.Token);
                }
                Volatile.Write(ref games, [games[0], selected with { GameRoot = Path.Combine(home, "Other installation") }]);
            }
            catch
            {
                await deadline.CancelAsync();
                try { await assignment; } catch (OperationCanceledException) { }
                throw;
            }
        }

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => assignment);
        Assert.Contains("registration changed", error.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(manager, "Mods by Game", selected.Id, "Inbox")));
        Assert.Empty(Directory.GetFileSystemEntries(scratch));
        Assert.False(File.Exists(Path.Combine(state, "mod-intake-receipts.json")));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(original, TestToken));
        var retry = await service.AssignReviewedPackageAsync(source, selected.Id, TestToken);
        Assert.Equal(1, retry.Routed);
    }

    [Theory]
    [InlineData("zip", false)]
    [InlineData("rar", false)]
    [InlineData("7z", false)]
    [InlineData("zip", true)]
    [InlineData("rar", true)]
    [InlineData("7z", true)]
    public async Task Nested_review_assigns_only_the_selected_archive_and_refuses_a_stale_review(
        string format, bool mixedFolder)
    {
        Directory.CreateDirectory(home);
        var outer = Path.Combine(home, $"Collection.{format}");
        await WriteReviewCollectionAsync(outer, format);
        var original = await File.ReadAllBytesAsync(outer, TestToken);
        var selectedInput = outer;
        if (mixedFolder)
        {
            var folder = Path.Combine(home, "Mixed mods");
            Directory.CreateDirectory(folder);
            var archiveInFolder = Path.Combine(folder, Path.GetFileName(outer));
            File.Move(outer, archiveInFolder);
            outer = archiveInFolder;
            var unpacked = Path.Combine(folder, "MHW Armor", "nativePC", "pl", "armor");
            Directory.CreateDirectory(unpacked);
            await File.WriteAllTextAsync(Path.Combine(unpacked, "armor.tex"), "unpacked payload", TestToken);
            selectedInput = folder;
        }
        var writtenEntries = new List<string>();
        var service = CreateService(new ArchiveInspector((point, path) =>
        {
            if (point == ArchiveExtractionFaultPoint.BeforePayloadWrite)
                writtenEntries.Add(Path.GetFileName(path));
        }));

        var report = await service.ImportPathAsync(selectedInput, TestToken);
        Assert.Equal(mixedFolder ? 1 : 0, report.Routed);
        Assert.Equal(2, report.NeedsReview);
        var selected = Assert.Single(report.Items, item => item.SourcePath.EndsWith("!/First.zip", StringComparison.Ordinal));
        var identity = Assert.IsType<ArchiveReviewIdentity>(selected.ArchiveReview);
        Assert.Equal(outer, identity.ArchivePath);
        Assert.Equal("First.zip", Assert.Single(identity.Members).RelativePath);
        await IsolatedWpfSession.RunAsync((_, _) =>
        {
            var window = new ModIntakeReviewWindow(report);
            try
            {
                window.EnableManualAssignment(Games,
                    (candidate, game) => service.AssignReviewedPackageAsync(candidate, game, TestToken));
                var panel = Assert.IsType<DockPanel>(window.Content);
                var grid = Assert.Single(panel.Children.OfType<MhwModManager.App.ResizePane>().Select(pane => pane.Child).OfType<DataGrid>());
                var controls = Assert.Single(panel.Children.OfType<StackPanel>());
                var actions = Assert.Single(controls.Children.OfType<WrapPanel>());
                var games = Assert.Single(actions.Children.OfType<ComboBox>());
                var assign = Assert.Single(actions.Children.OfType<Button>());
                grid.SelectedItem = selected;
                Assert.False(assign.IsEnabled);
                games.SelectedIndex = 0;
                Assert.True(assign.IsEnabled);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        });

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.AssignReviewedPackageAsync(selected.SourcePath, "nier-automata", TestToken));
        writtenEntries.Clear();
        var assignment = await service.AssignReviewedPackageAsync(selected, "nier-automata", TestToken);
        Assert.Equal(1, assignment.Routed);
        Assert.Contains("First.zip", writtenEntries);
        Assert.DoesNotContain("Second.zip", writtenEntries);
        Assert.Equal(selected.SourcePath, Assert.Single(assignment.Items).SourcePath);
        var inbox = Path.Combine(home, "Manager", "Mods by Game", "nier-automata", "Inbox");
        var package = Assert.Single(Directory.GetFiles(inbox));
        using (var zip = ZipFile.OpenRead(package))
        using (var payload = Assert.Single(zip.Entries).Open())
            Assert.Equal(42, payload.ReadByte());
        Assert.Equal(original, await File.ReadAllBytesAsync(outer, TestToken));
        Assert.Equal(1, (await service.AssignReviewedPackageAsync(selected, "nier-automata", TestToken)).AlreadyPresent);

        await File.AppendAllTextAsync(outer, "changed after review", TestToken);
        var sibling = Assert.Single(report.Items, item => item.SourcePath.EndsWith("!/Second.zip", StringComparison.Ordinal));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.AssignReviewedPackageAsync(sibling, "nier-automata", TestToken));
        Assert.Contains("changed since review", error.Message, StringComparison.Ordinal);
        Assert.Equal(package, Assert.Single(Directory.GetFiles(inbox)));
    }

    [Theory]
    [InlineData("rar")]
    [InlineData("7z")]
    public async Task Solid_review_discards_earlier_members_but_counts_their_decoded_bytes(string format)
    {
        Directory.CreateDirectory(home);
        var archive = Path.Combine(home, $"Collection.{format}");
        await WriteReviewCollectionAsync(archive, format);
        var inspector = new ArchiveInspector();
        var destination = Path.Combine(home, "selected");

        var decodedBytes = await inspector.ExtractReviewedMemberAsync(archive, destination, home,
            new ArchiveExtractionLimits(4096, 4096), "Second.zip", isDirectory: false, TestToken);

        var selected = Assert.Single(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(destination, "Second.zip"), selected);
        Assert.True(decodedBytes > new FileInfo(selected).Length);
        using (var zip = ZipFile.OpenRead(selected))
        using (var payload = Assert.Single(zip.Entries).Open())
            Assert.Equal(43, payload.ReadByte());
        var denied = Path.Combine(home, "over-budget");
        await Assert.ThrowsAsync<InvalidDataException>(() => inspector.ExtractReviewedMemberAsync(archive, denied, home,
            new ArchiveExtractionLimits(4096, new FileInfo(selected).Length), "Second.zip", isDirectory: false, TestToken));
        Assert.Empty(Directory.GetFiles(denied, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Nested_review_holds_when_selected_game_is_removed_or_replaced(bool replaceDuringExtraction)
    {
        Directory.CreateDirectory(home);
        var outer = Path.Combine(home, "Collection.rar");
        await WriteReviewCollectionAsync(outer, "rar");
        var original = await File.ReadAllBytesAsync(outer, TestToken);
        var games = Games;
        var target = games.Single(game => game.Id == "nier-automata");
        var manager = Path.Combine(home, "Manager");
        var assigning = false;
        var writes = 0;
        var inspector = new ArchiveInspector((point, _) =>
        {
            if (!assigning || point != ArchiveExtractionFaultPoint.BeforePayloadWrite) return;
            writes++;
            if (replaceDuringExtraction)
                games = [games[0], target with { GameRoot = Path.Combine(home, "Other NieR installation") }];
        });
        var service = new GameModIntakeService(manager, Path.Combine(manager, "State"), () => games, inspector);
        var review = await service.ImportPathAsync(outer, TestToken);
        var candidate = Assert.Single(review.Items, item => item.SourcePath.EndsWith("!/First.zip", StringComparison.Ordinal));
        if (!replaceDuringExtraction) games = [games[0]];
        assigning = true;

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.AssignReviewedPackageAsync(candidate, target.Id, TestToken));
        if (replaceDuringExtraction) Assert.NotEqual(0, writes);
        else Assert.Equal(0, writes);
        Assert.False(Directory.Exists(Path.Combine(manager, "Mods by Game")));
        Assert.False(Directory.Exists(target.GameRoot));
        Assert.False(Directory.Exists(Path.Combine(home, "Other NieR installation")));
        Assert.Equal(original, await File.ReadAllBytesAsync(outer, TestToken));
    }

    private static async Task WriteReviewCollectionAsync(string path, string format)
    {
        if (format == "zip")
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            WriteNestedPackage(zip, "First.zip", 42);
            WriteNestedPackage(zip, "Second.zip", 43);
            return;
        }

        // Solid RAR5 and 7z archives made from the same two synthetic one-byte ZIP packages.
        // Embedded so ordinary tests need no local encoder, network or external fixture store.
        var encoded = format switch
        {
            "rar" => "UmFyIRoHAQAgtvoRCgEFBgQFAQGAgACM3u1FGQIC4wAE9wAgegaxI4AbAAlGaXJzdC56aXDE/mAgRDUvdQNPefkF" +
                     "uRvaUFQbng/qZe2oIhBGltR5a0vA3lMQ9IoiKDxLYQkNM03lm7mGV5dhlGcPBjr0aulKFk2sKz9TYiMRyuvwqtEaAYtx" +
                     "o/hdrRGPMWwfgRlZ5WfZ+TDPbAjFGgICjgAE9wAgWFhPSMAbAApTZWNvbmQuemlwRRQL9X95Nsyikl8JXGwdd1ZRAwUEAA==",
            "7z" => "N3q8ryccAAQxWFsrtAAAAAAAAAAgAAAAAAAAAHw2fUjgAO0AT10AKBK8YCiX1XJLQD0Yqv105IEUUNxDbRt29XGy" +
                    "XZN2nmbJRzEsB1Ftjk1hlacDEw4Py2l5q8xC9X3ewvz+PFSE0vrQg1OSbyZJsNNuAAeMAAAAAIEzB64P0xvCvUDAkNL/" +
                    "fWlNjxz8hmawt71Sy2qmCuwsirsgwHLtQoFwzSBpvgDUiaY1QyWbi89W8strrntGYT80a5Op2mg2pEVlFBVwUny6GEmq" +
                    "ZoalTlofVQAXBlcBCV0ABwsBAAEjAwEBBV0AEAAADGoKAWWpF6UAAA==",
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        await File.WriteAllBytesAsync(path, Convert.FromBase64String(encoded), TestToken);
    }

    [Fact]
    public async Task Reviewed_folder_uses_only_its_output_budget_and_still_rejects_unsafe_siblings()
    {
        Directory.CreateDirectory(home);
        var input = Path.Combine(home, "Folders.zip");
        using (var zip = ZipFile.Open(input, ZipArchiveMode.Create))
        {
            using (var payload = zip.CreateEntry("Package/plugin.dll").Open())
                payload.WriteByte(42);
            using (var sibling = zip.CreateEntry("Package extras/large.bin").Open())
                await sibling.WriteAsync(new byte[1024], TestToken);
        }
        var inspector = new ArchiveInspector();
        var destination = Path.Combine(home, "selected");
        await inspector.ExtractReviewedMemberAsync(input, destination, home,
            new ArchiveExtractionLimits(2048, 1), "Package", isDirectory: true, TestToken);
        var file = Assert.Single(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(destination, "Package", "plugin.dll"), file);
        Assert.Equal(new byte[] { 42 }, await File.ReadAllBytesAsync(file, TestToken));

        using (var zip = ZipFile.Open(input, ZipArchiveMode.Update))
            zip.CreateEntry("../outside.bin");
        var refusedDestination = Path.Combine(home, "refused");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            inspector.ExtractReviewedMemberAsync(input, refusedDestination, home,
                new ArchiveExtractionLimits(2048, 1), "Package", isDirectory: true, TestToken));
        Assert.False(Directory.Exists(refusedDestination));
        Assert.False(File.Exists(Path.Combine(home, "outside.bin")));
    }

    [Fact]
    public async Task Nested_review_labels_distinguish_literal_markers_from_archive_boundaries()
    {
        Directory.CreateDirectory(home);
        var outer = Path.Combine(home, "Collection.zip");
        using (var zip = ZipFile.Open(outer, ZipArchiveMode.Create))
        {
            WriteArchiveMember(zip, "A.zip", inner => WriteNestedPackage(inner, "B.zip", 42));
            WriteNestedPackage(zip, "A.zip!/B.zip", 43);
            WriteNestedPackage(zip, "A.zip%21/B.zip", 44);
        }
        var service = CreateService();
        var report = await service.ImportPathAsync(outer, TestToken);

        Assert.Equal(3, report.NeedsReview);
        var literal = Assert.Single(report.Items, item =>
            item.ArchiveReview?.Members.SingleOrDefault(member => member.RelativePath == "A.zip!/B.zip") is not null);
        Assert.Equal(outer + "!/A.zip%21/B.zip", literal.SourcePath);
        Assert.Contains(report.Items, item => item.SourcePath == outer + "!/A.zip!/B.zip" &&
            item.ArchiveReview?.Members.Count == 2);
        Assert.Contains(report.Items, item => item.SourcePath == outer + "!/A.zip%2521/B.zip");

        Assert.Equal(1, (await service.AssignReviewedPackageAsync(literal, "nier-automata", TestToken)).Routed);
        var inbox = Path.Combine(home, "Manager", "Mods by Game", "nier-automata", "Inbox");
        using var assigned = ZipFile.OpenRead(Assert.Single(Directory.GetFiles(inbox)));
        using var payload = Assert.Single(assigned.Entries).Open();
        Assert.Equal(43, payload.ReadByte());
    }

    private static void WriteNestedPackage(ZipArchive outer, string name, byte value) =>
        WriteArchiveMember(outer, name, inner =>
        {
            using var payload = inner.CreateEntry("plugin.dll").Open();
            payload.WriteByte(value);
        });

    private static void WriteArchiveMember(ZipArchive outer, string name, Action<ZipArchive> write)
    {
        using var bytes = new MemoryStream();
        using (var inner = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            write(inner);
        bytes.Position = 0;
        using var member = outer.CreateEntry(name).Open();
        bytes.CopyTo(member);
    }

    [Fact]
    public async Task Multiple_sibling_mods_cannot_be_collapsed_by_manual_game_choice()
    {
        var source = Path.Combine(home, "Mixed");
        var first = Path.Combine(source, "Mod A");
        var second = Path.Combine(source, "Mod B");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        await File.WriteAllTextAsync(Path.Combine(first, "mod-intake.json"),
            "{\"gameId\":\"monster-hunter-world\"}", TestToken);
        await File.WriteAllTextAsync(Path.Combine(second, "mod-intake.json"),
            "{\"gameId\":\"nier-automata\"}", TestToken);
        await File.WriteAllTextAsync(Path.Combine(first, "a.bin"), "a", TestToken);
        await File.WriteAllTextAsync(Path.Combine(second, "b.bin"), "b", TestToken);
        var service = CreateService();

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.AssignReviewedPackageAsync(source, "nier-automata", TestToken));
        Assert.False(Directory.Exists(Path.Combine(home, "Manager", "Mods by Game")));
        Assert.True(File.Exists(Path.Combine(first, "a.bin")));
        Assert.True(File.Exists(Path.Combine(second, "b.bin")));
    }

    [Fact]
    public async Task Fomod_options_remain_unrouted_despite_explicit_game_choice()
    {
        var selected = Path.Combine(home, "Installer");
        var fomod = Path.Combine(selected, "fomod");
        Directory.CreateDirectory(fomod);
        await File.WriteAllTextAsync(Path.Combine(fomod, "ModuleConfig.xml"), "<config />", TestToken);
        await File.WriteAllTextAsync(Path.Combine(selected, "payload.dll"), "payload", TestToken);
        var service = CreateService();

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.AssignReviewedPackageAsync(selected, "nier-automata", TestToken));
        Assert.False(Directory.Exists(Path.Combine(home, "Manager", "Mods by Game")));
    }

    [Fact]
    public async Task Manual_assignment_refuses_invalid_games_and_high_confidence_overrides()
    {
        var selected = Path.Combine(home, "MHW Armor");
        var nativePc = Path.Combine(selected, "nativePC");
        Directory.CreateDirectory(nativePc);
        await File.WriteAllTextAsync(Path.Combine(nativePc, "armor.tex"), "payload", TestToken);
        var service = CreateService();

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.AssignReviewedPackageAsync(selected, "unknown-unregistered-game", TestToken));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.AssignReviewedPackageAsync(selected, "nier-automata", TestToken));
        Assert.False(Directory.Exists(Path.Combine(home, "Manager", "Mods by Game")));
    }

    [Fact]
    public async Task Manual_assignment_never_reads_from_a_live_game_or_manager_library()
    {
        var liveMod = Path.Combine(home, "MHW", "nativePC");
        Directory.CreateDirectory(liveMod);
        await File.WriteAllTextAsync(Path.Combine(liveMod, "file.dll"), "payload", TestToken);
        var service = CreateService();

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.AssignReviewedPackageAsync(liveMod, "nier-automata", TestToken));
        Assert.False(Directory.Exists(Path.Combine(home, "Manager", "Mods by Game")));
    }

    [Fact]
    public void One_shot_review_exposes_manual_assignment_without_automatic_watcher_popups()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MhwModManager.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "MhwModManager.App");
        var window = File.ReadAllText(Path.Combine(app, "ModIntakeReviewWindow.cs"));
        var folder = File.ReadAllText(Path.Combine(app, "ViewModels", "MainWindowViewModel.AutoSort.cs"));
        var archive = File.ReadAllText(Path.Combine(app, "ViewModels", "MainWindowViewModel.Import.cs"));

        Assert.Contains("EnableManualAssignment", window);
        Assert.Contains("Confirm manual game assignment", window);
        Assert.Contains("AssignReviewedPackageAsync", folder);
        Assert.Contains("AssignReviewedPackageAsync", archive);
        var watcherStart = folder.IndexOf("private async Task ScanAutoSortAsync", StringComparison.Ordinal);
        var watcherEnd = folder.IndexOf("private void DisposeAutoSorting", StringComparison.Ordinal);
        Assert.True(watcherStart >= 0 && watcherEnd > watcherStart);
        Assert.DoesNotContain("ModIntakeReviewWindow", folder[watcherStart..watcherEnd]);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(home)) Directory.Delete(home, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }
}
