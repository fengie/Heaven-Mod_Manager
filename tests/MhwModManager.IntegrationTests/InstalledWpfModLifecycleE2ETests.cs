using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Automation;
using MhwModManager.App;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

// Exercise the catalog independently of the hosted, fixed-count UI suite.
public sealed class SavedShelfCatalogTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    internal static async Task<(string first, string second, string[] duplicateNames, Dictionary<string, byte[]> files)>
        SeedSavedShelfAsync(string installed, MhwModManager.Storage.ManagerDatabase db)
    {
        var wrapper = Directory.CreateDirectory(Path.Combine(installed, "Travel shelf")).FullName;
        var first = Directory.CreateDirectory(Path.Combine(wrapper, "Blue Outfit")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(wrapper, "Deeper", "Gold Outfit")).FullName;
        var files = new Dictionary<string, byte[]>
        {
            [Path.Combine(first, "blue_P.pak")] = UnrealPackageFixtures.Pak("Acceptance/Blue", [1, 2, 3]),
            [Path.Combine(first, "blue_P.sig")] = [9],
            [Path.Combine(second, "gold_P.pak")] = UnrealPackageFixtures.Pak("Acceptance/Gold", [4, 5, 6]),
            [Path.Combine(second, "gold_P.sig")] = [9]
        };
        foreach (var choice in new[] { "Low", "High" })
        {
            var option = Directory.CreateDirectory(Path.Combine(wrapper, "Choose options", choice));
            files[Path.Combine(option.FullName, "option.pak")] = System.Text.Encoding.UTF8.GetBytes(choice);
        }
        // Two plain folders arrived while Manager was closed. Neither has a saved index.
        var duplicateNames = new[] { "Amber Costume", "Coral Costume" };
        foreach (var name in duplicateNames)
        {
            var source = Directory.CreateDirectory(Path.Combine(installed, name));
            Directory.CreateDirectory(Path.Combine(source.FullName, "Extras"));
            files[Path.Combine(source.FullName, "costume_P.pak")] = UnrealPackageFixtures.Pak("Acceptance/Costume", [11, 12, 13]);
            files[Path.Combine(source.FullName, "README.txt")] = [65, 66];
        }
        foreach (var (path, bytes) in files) File.WriteAllBytes(path, bytes);
        await db.InsertDiscoveredModAsync("old-shelf", "Travel shelf", "Travel shelf", wrapper, 10, TestToken);
        await db.InsertDiscoveredModAsync("saved-blue", "Blue Outfit", "Blue Outfit", first, 42, TestToken);
        await db.FinishDiscoveryAsync(["old-shelf","saved-blue"],TestToken); // Existing catalog predates automatic intake.

        return (first, second, duplicateNames, files);
    }

    [Fact]
    public async Task SavedShelfCatalogRetainsBothNamedChildrenAcrossRefresh()
    {
        var root = Directory.CreateTempSubdirectory("mhw-saved-shelf-").FullName;
        var db = new MhwModManager.Storage.ManagerDatabase(Path.Combine(root,"State","manager.db"));
        try
        {
            await db.InitializeAsync(TestToken);
            var game = GameProfile.Generic("e2e-game-a", "E2E Fake Game A", Path.Combine(root,"game"),
                "FakeA.exe", @"Quartz\Content\Paks", "unreal-paks");
            var installed = GameModStorage.Resolve(root, game).InstalledRoot;
            var (first, second, duplicateNames, files) = await SeedSavedShelfAsync(installed, db);
            var intake = new MhwModManager.Automation.GameModIntakeService(root, Path.Combine(root,"State"), () => [game]);
            var scanner = new ModScanner(db, new BlobStore(Path.Combine(root,"blobs"),db), new HashingService(), game);
            var catalog = new CatalogService(db, scanner, installed,
                inspectShelf: (dir, ct) => intake.InspectManagedShelf(dir, game, ct),
                discoverChildren: (dir, ct) => intake.SelectableManagedFolders(dir, game, ct));
            for (var pass = 0; pass < 2; pass++)
            {
                await catalog.RefreshFoldersAsync(TestToken);
                var rows = await db.GetModsAsync(TestToken);
                Assert.Equal("saved-blue", Assert.Single(rows, m => m.SourcePath == first).Id);
                Assert.Equal("Gold Outfit", Assert.Single(rows, m => m.SourcePath == second).DisplayName);
                Assert.Single(rows, m => duplicateNames.Contains(m.DisplayName));
                Assert.All(rows, row => Assert.False(row.Enabled));
            }
            foreach (var (path, bytes) in files) Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        finally
        {
            await using (var connection = await db.OpenAsync(CancellationToken.None))
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
            Directory.Delete(root, recursive:true);
        }
    }

}

/// <summary>
/// Runs an actual published WinExe in a disposable Windows runner and drives its
/// native accessibility tree. The normal test suite reports SKIP; only the hosted
/// acceptance workflow opts in. Never point this at the user's live installation.
/// </summary>
[Collection(UpdaterGlobalStateFixture.Name)]
public sealed partial class InstalledWpfModLifecycleE2ETests
{
    public static bool IsOptedIn =>
        string.Equals(Environment.GetEnvironmentVariable("MHW_RUN_INSTALLED_WPF_E2E"),
            "1", StringComparison.Ordinal);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(75);

    [Fact(Skip = "Requires the disposable hosted Windows acceptance workflow", SkipUnless = nameof(IsOptedIn))]
    [Trait("Category", "InstalledWpf")]
    public async Task AutoPopulateAppliesAnUnindexedLibraryForARegisteredUnrealGame()
    {
        using var run = new DisposableWpfRun(seedInbox: false, unreal: true);
        var expected = new Dictionary<string, byte[]>();
        for (var index = 0; index < 104; index++)
        {
            var folder = Directory.CreateDirectory(Path.Combine(run.InstalledRoot, $"Outfit {index:D3}"));
            var filename = $"outfit_{index:D3}_P.pak";
            var payload = WarmPackagePayload(index, 1000);
            File.WriteAllBytes(Path.Combine(folder.FullName, filename), payload);
            expected.Add(Path.Combine(run.FirstGame.LiveModRoot, "~mods", filename), payload);
        }

        var window = await WaitForMainWindowAsync(run.Launch(), TestToken);
        await SelectModsTabAsync(window, TestToken);
        Assert.Null(FindButton(window,"Auto Populate"));
        await WaitForAsync(() => expected.Keys.All(File.Exists), TimeSpan.FromMinutes(3),
            "all 104 independent packages in the registered game's loader directory", TestToken);
        foreach (var (path, payload) in expected)
            Assert.Equal(payload, File.ReadAllBytes(path));
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));
    }

    [Fact(Skip = "Requires the disposable hosted Windows acceptance workflow", SkipUnless = nameof(IsOptedIn))]
    [Trait("Category", "InstalledWpf")]
    public async Task PreviouslyCatalogedCollectionShowsItsIndividualModsOnOpen()
    {
        using var run = new DisposableWpfRun(seedInbox: false, unreal: true);
        var db = run.OpenCatalog();
        try
        {
            await db.InitializeAsync(TestToken);
            var (first, second, duplicateNames, files) = await SavedShelfCatalogTests.SeedSavedShelfAsync(run.InstalledRoot, db);
            var window = await WaitForMainWindowAsync(run.Launch(), TestToken);
            await SelectModsTabAsync(window, TestToken);
            var grid = await WaitForElementAsync(() => Find(window, e => e.Current.ControlType == ControlType.DataGrid
                && e.Current.Name == "Mod library"), UiTimeout, "ordinary collection library", TestToken);
            // A virtualized DataGrid only exposes checkboxes for realized cells.
            // Traverse the unfiltered grid without selecting or changing any package.
            AutomationElement? RevealToggle(string name)
            {
                var toggle = FindModToggle(grid, name);
                if (toggle is not null && !toggle.Current.IsOffscreen) return toggle;
                var item = grid.FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem),
                    new PropertyCondition(AutomationElement.NameProperty, name)));
                if (item is not null && item.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var pattern)
                    && pattern is ScrollItemPattern scrollItem)
                    scrollItem.ScrollIntoView();
                else if (grid.TryGetCurrentPattern(ScrollPattern.Pattern, out var scrolling)
                    && scrolling is ScrollPattern scroll && scroll.Current.VerticallyScrollable)
                    scroll.Scroll(ScrollAmount.NoAmount, scroll.Current.VerticalScrollPercent >= 100
                        ? ScrollAmount.LargeDecrement : ScrollAmount.SmallIncrement);
                return null;
            }
            foreach (var name in new[] { "Blue Outfit", "Gold Outfit" })
            {
                var row = await WaitForElementAsync(() => RevealToggle(name), UiTimeout, name, TestToken);
                if(name=="Blue Outfit")Assert.Equal(ToggleState.Off, ((TogglePattern)row.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState);
            }
            var discovered = await db.GetModsAsync(TestToken);
            Assert.Contains(discovered, m => m.SourcePath == second && m.DisplayName == "Gold Outfit");
            var costume = Assert.Single(discovered, m => duplicateNames.Contains(m.DisplayName));
            await WaitForElementAsync(() => RevealToggle(costume.DisplayName), UiTimeout,
                "visible unique costume", TestToken);
            Assert.Null(FindModToggle(grid, "Travel shelf"));
            await WaitForAsync(() => duplicateNames.Count(name => FindModToggle(grid, name) is not null) == 1,
                UiTimeout, "one selectable package for two identical source folders", TestToken);
            Assert.All(duplicateNames, name => Assert.True(Directory.Exists(Path.Combine(run.InstalledRoot, name, "Extras"))));
            var mods = await db.GetModsAsync(TestToken);
            var retained = Assert.Single(mods, m => PathRules.Comparer.Equals(m.SourcePath, first));
            Assert.Equal("saved-blue", retained.Id);
            Assert.Equal(42, retained.Priority);
            Assert.Contains(mods, mod => mod.DisplayName == "Choose options" && mod.RequiresLayoutReview);
            var (dialog, invocation) = await OpenWorkflowAsync(window, TestToken);
            ((WindowPattern)dialog.GetCurrentPattern(WindowPattern.Pattern)).Close();
            await invocation.WaitAsync(UiTimeout, TestToken);
            foreach (var (path, bytes) in files) Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.DoesNotContain(Directory.GetFiles(run.FirstGame.LiveModRoot,"*",SearchOption.AllDirectories), path=>Path.GetFileName(path).Equals("blue_P.pak",StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            await using var connection = await db.OpenAsync(CancellationToken.None);
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
        }
    }

    [Fact(Skip = "Requires the disposable hosted Windows acceptance workflow", SkipUnless = nameof(IsOptedIn))]
    [Trait("Category", "InstalledWpf")]
    public async Task VerifiedWorkshopItemAppearsInOrdinaryLibraryWithoutDeploymentControls()
    {
        using var run = new DisposableWpfRun(seedInbox: false, workshop: true);
        var window = await WaitForMainWindowAsync(run.Launch(), TestToken);
        await SelectModsTabAsync(window, TestToken);
        var grid = await WaitForElementAsync(() => Find(window, element =>
            element.Current.ControlType == ControlType.DataGrid && element.Current.Name == "Mod library"),
            UiTimeout, "ordinary mod library", TestToken);
        const string title = "新皮肤 Workshop fixture";
        var item = await WaitForElementAsync(() => Find(grid, element =>
            element.Current.Name == title), UiTimeout, "verified Workshop title in unfiltered Mods", TestToken);
        Assert.Null(Find(item, element => element.Current.ControlType == ControlType.CheckBox));
        var plugin = await WaitForElementAsync(() => Find(grid, element => element.Current.Name == "Example plugin"),
            UiTimeout, "externally owned BepInEx plugin", TestToken);
        Assert.Null(Find(plugin, element => element.Current.ControlType == ControlType.CheckBox));
        Assert.Null(Find(grid, element => element.Current.Name == "Workshop item 271828"));
        var selectAll = await WaitForElementAsync(() => FindButton(window, "Select all visible mods"),
            UiTimeout, "managed bulk selection", TestToken);
        Assert.False(selectAll.Current.IsEnabled);
        var search = await WaitForElementAsync(() => Find(window, element =>
            element.Current.ControlType == ControlType.Edit && element.Current.Name == "Search mods"),
            UiTimeout, "Search mods field", TestToken);
        var field = (ValuePattern)search.GetCurrentPattern(ValuePattern.Pattern);
        foreach (var query in new[] { "新皮肤", "314159" })
        {
            field.SetValue("absent-workshop-fixture");
            await WaitForAsync(() => Find(grid, element => element.Current.Name == title) is null,
                UiTimeout, "Workshop row filtered out", TestToken);
            field.SetValue(query);
            await WaitForElementAsync(() => Find(grid, element => element.Current.Name == title),
                UiTimeout, "Workshop title restored by " + query, TestToken);
        }
        Assert.Equal(run.ModBytes, File.ReadAllBytes(run.WorkshopPayload));
        Assert.False(File.Exists(run.LiveModPath));
    }

    [Fact(Skip = "Requires the disposable hosted Windows acceptance workflow", SkipUnless = nameof(IsOptedIn))]
    [Trait("Category", "InstalledWpf")]
    public async Task InboxDropsAppearInOpenModsAndPreserveStagedSelections()
    {
        using var run = new DisposableWpfRun(seedInbox: false, confirmBeforeApply: true);
        var app = run.Launch();
        var window = await WaitForMainWindowAsync(app, TestToken);
        await SelectModsTabAsync(window, TestToken);
        await WaitForElementAsync(() => Find(window, element =>
            element.Current.ControlType == ControlType.DataGrid && element.Current.Name == "Mod library"),
            UiTimeout, "open Mods before dropping any packages", TestToken);

        // The native locator matches the complete activation label, not a suffix.
        // Derive the expected fixture identities from their actual archive names.
        var firstName = Path.GetFileNameWithoutExtension(run.BatchFirstArchive);
        var secondName = Path.GetFileNameWithoutExtension(run.BatchSecondArchive);

        // Reacquire the live row after each Inbox refresh instead of retaining a stale UIA grid.
        Task<AutomationElement> WaitForToggle(string name) => WaitForElementAsync(
            () => FindModToggle(window, name), UiTimeout, "automatic Inbox row " + name, TestToken);

        async Task ConfirmApplyAsync(int count, string answer)
        {
            var apply = await WaitForElementAsync(() => FindButton(window, "Apply Mod Changes", enabled: true),
                UiTimeout, "explicit Apply", TestToken);
            var invocation = Task.Run(() => Invoke(apply), TestToken);
            const string title = "Apply mod changes";
            var dialog = await WaitForElementAsync(() => FindProcessDialog(app.Id, title),
                UiTimeout, "native Apply confirmation", TestToken);
            await WaitForElementAsync(() => Find(dialog, element =>
                element.Current.Name.Contains($"Apply all {count} pending mod change(s)", StringComparison.Ordinal)),
                UiTimeout, "confirmation describes the staged count", TestToken);
            Invoke(await WaitForElementAsync(() => FindButton(dialog, answer, enabled: true),
                UiTimeout, "confirmation " + answer, TestToken));
            await invocation.WaitAsync(UiTimeout, TestToken);
            await WaitForAsync(() => FindProcessDialog(app.Id, title) is null,
                UiTimeout, "Apply confirmation closed", TestToken);
        }

        Task WaitForPendingAsync(int count) => WaitForAsync(
            () => FindButton(window, $"Pending ({count})") is not null,
            UiTimeout, $"visible Pending count {count}", TestToken);

        async Task AssertCatalogAsync(bool firstEnabled, bool secondEnabled)
        {
            var catalog = run.OpenCatalog();
            try
            {
                var mods = await catalog.GetModsAsync(TestToken);
                Assert.Equal(firstEnabled, Assert.Single(mods, mod =>
                    mod.DisplayName.Equals(firstName, StringComparison.Ordinal)).Enabled);
                Assert.Equal(secondEnabled, Assert.Single(mods, mod =>
                    mod.DisplayName.Equals(secondName, StringComparison.Ordinal)).Enabled);
            }
            finally
            {
                await using var connection = await catalog.OpenAsync(CancellationToken.None);
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
            }
        }
        var firstHash = SHA256.HashData(File.ReadAllBytes(run.BatchFirstArchive));
        var secondHash = SHA256.HashData(File.ReadAllBytes(run.BatchSecondArchive));
        run.CopyToInbox(run.BatchFirstArchive);
        var firstLive=Path.Combine(run.FirstGame.LiveModRoot,"bulk-one.bin");
        var secondLive=Path.Combine(run.FirstGame.LiveModRoot,"bulk-two.bin");
        await WaitForAsync(()=>File.Exists(firstLive),UiTimeout,"first Inbox mod deployed",TestToken);
        var first = (TogglePattern)(await WaitForToggle(firstName)).GetCurrentPattern(TogglePattern.Pattern);
        first.Toggle();
        Assert.True(File.Exists(firstLive), "Selection alone must not remove the applied file.");
        await WaitForPendingAsync(1);
        await ConfirmApplyAsync(1, "Yes");
        await WaitForAsync(()=>!File.Exists(firstLive),UiTimeout,"explicit off reached disk",TestToken);
        await WaitForPendingAsync(0);
        run.CopyToInbox(run.BatchSecondArchive);
        await WaitForToggle(secondName);
        await WaitForAsync(()=>File.Exists(secondLive),UiTimeout,"second Inbox mod deployed",TestToken);
        Assert.False(File.Exists(firstLive));
        await AssertCatalogAsync(firstEnabled: false, secondEnabled: true);

        // Native row selection, unlike the single activation checkbox, must
        // neither stage changes nor deploy anything. Bulk commands act on it.
        Assert.Null(Find(window, element => element.Current.ControlType == ControlType.CheckBox &&
            element.Current.Name.EndsWith(" for bulk action", StringComparison.Ordinal)));
        async Task SelectRowAsync(string name)
        {
            var element = await WaitForToggle(name);
            var walker = TreeWalker.ControlViewWalker;
            AutomationElement? row = element;
            while (row is not null && row.Current.ControlType != ControlType.DataItem)
                row = walker.GetParent(row);
            Assert.NotNull(row);
            ((SelectionItemPattern)row.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        }
        await SelectRowAsync(firstName);
        await WaitForPendingAsync(0);
        Invoke(await WaitForElementAsync(() => FindButton(window, "Stage enable selected", enabled: true),
            UiTimeout, "stage only the selected first row", TestToken));
        await WaitForPendingAsync(1);
        Assert.False(File.Exists(firstLive));
        Assert.Equal(run.ModBytes, File.ReadAllBytes(secondLive));
        await SelectRowAsync(secondName);
        await WaitForPendingAsync(1);
        Invoke(await WaitForElementAsync(() => FindButton(window, "Stage disable selected", enabled: true),
            UiTimeout, "stage only the selected second row", TestToken));
        await WaitForPendingAsync(2);
        Assert.False(File.Exists(firstLive));
        Assert.Equal(run.ModBytes, File.ReadAllBytes(secondLive));

        await ConfirmApplyAsync(2, "No");
        await WaitForPendingAsync(2);
        Assert.False(File.Exists(firstLive));
        Assert.Equal(run.ModBytes, File.ReadAllBytes(secondLive));
        await AssertCatalogAsync(firstEnabled: false, secondEnabled: true);

        await ConfirmApplyAsync(2, "Yes");
        await WaitForAsync(() => File.Exists(firstLive) && File.ReadAllBytes(firstLive).SequenceEqual(run.ModBytes) &&
            !File.Exists(secondLive) && FindButton(window, "Pending (0)") is not null &&
            FindButton(window, "Apply Mod Changes") is { } apply && !apply.Current.IsEnabled,
            UiTimeout, "confirmed mixed Apply settled both UI and disk", TestToken);
        await AssertCatalogAsync(firstEnabled: true, secondEnabled: false);
        Assert.Equal(ToggleState.On, ((TogglePattern)(await WaitForToggle(firstName)).GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState);
        Assert.Equal(ToggleState.Off, ((TogglePattern)(await WaitForToggle(secondName)).GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState);
        Assert.Equal(firstHash, SHA256.HashData(File.ReadAllBytes(run.BatchFirstArchive)));
        Assert.Equal(secondHash, SHA256.HashData(File.ReadAllBytes(run.BatchSecondArchive)));
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));


    }

    [Fact(Skip = "Requires the disposable hosted Windows acceptance workflow", SkipUnless = nameof(IsOptedIn))]
    [Trait("Category", "InstalledWpf")]
    public async Task InboxImportPreviewApplyUndoAndGameSwitchPreserveExactFiles()
    {
        using var run = new DisposableWpfRun(seedInbox: true);
        var app = run.Launch();
        var window = await WaitForMainWindowAsync(app, TestToken);
        // The top-level native window can exist before its WPF accessibility tree
        // is populated; wait for the real selector instead of racing startup.
        await WaitForElementAsync(() => Find(window, element =>
            element.Current.AutomationId == "ActiveGameSelector"),
            UiTimeout, "initial active game selector", TestToken);
        Assert.Equal(run.FirstGame.DisplayName, ReadActiveGame(window));

        await WaitForAsync(() => Directory.Exists(run.InstalledModPath) &&
            File.Exists(Path.Combine(run.InstalledModPath, "e2e-payload.bin")),
            UiTimeout, "Inbox never published the approved fixture", TestToken);

        await SelectModsTabAsync(window, TestToken);
        var toggle = await WaitForElementAsync(() => Find(window, element =>
            element.Current.ControlType == ControlType.CheckBox &&
            element.Current.Name.Contains("E2E Inbox Fixture", StringComparison.OrdinalIgnoreCase)),
            UiTimeout, "Indexed Inbox mod checkbox", TestToken);
        await WaitForAsync(() => File.Exists(run.LiveModPath) &&
            File.ReadAllBytes(run.LiveModPath).SequenceEqual(run.ModBytes),
            UiTimeout, "Apply did not write the exact expected fixture bytes", TestToken);
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));

        await SelectModsTabAsync(window, TestToken);
        Invoke(await WaitForElementAsync(() => FindButton(window, "Undo Last Applied Change", enabled: true),
            UiTimeout, "Undo Last Applied Change", TestToken));
        await WaitForAsync(() => !File.Exists(run.LiveModPath),
            UiTimeout, "Undo left the installed fixture in the fake game", TestToken);
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));

        // The switch must reuse the exact same WPF PID and keep game A's files intact.
        var selector = await WaitForElementAsync(() => Find(window, element =>
            element.Current.AutomationId == "ActiveGameSelector"),
            UiTimeout, "active game selector", TestToken);
        var expander = (ExpandCollapsePattern)selector.GetCurrentPattern(ExpandCollapsePattern.Pattern);
        expander.Expand();
        var nextGame = await WaitForElementAsync(() =>
            Find(selector, element => element.Current.ControlType == ControlType.MenuItem &&
                element.Current.AutomationId == run.SecondGame.Id),
            UiTimeout, "second registered game by profile ID", TestToken);
        nextGame.SetFocus();
        Assert.Equal(run.FirstGame.DisplayName, ReadActiveGame(window));
        Invoke(nextGame);
        await WaitForAsync(() => ReadActiveGame(window) == run.SecondGame.DisplayName,
            UiTimeout, "game selector never switched to the second fake profile", TestToken);
        Assert.False(app.HasExited);
        Assert.Equal(app.Id, window.Current.ProcessId);
        Assert.False(File.Exists(run.LiveModPath));
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));
    }

    [Theory(Skip = "Requires the disposable hosted Windows acceptance workflow", SkipUnless = nameof(IsOptedIn))]
    [Trait("Category", "InstalledWpf")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeArchivePickerImportsOneDisabledModWithoutTouchingFakeGame(bool unreal)
    {
        using var run = new DisposableWpfRun(seedInbox: false, unreal: unreal);
        var app = run.Launch();
        var window = await WaitForMainWindowAsync(app, TestToken);
        var originalHash = SHA256.HashData(File.ReadAllBytes(run.ArchivePath));

        // Explicitly present the Mods view before locating its native import
        // control; WPF tabs can defer accessibility children until selected.
        await SelectModsTabAsync(window, TestToken);
        Invoke(await WaitForElementAsync(() => FindButton(window, "Install Mod"),
            UiTimeout, "Install Mod", TestToken));
        var dialog = await WaitForElementAsync(() => FindFileDialog(app.Id),
            UiTimeout, "native archive file picker", TestToken);
        var fileNameEdit = Find(dialog, element =>
            element.Current.ControlType == ControlType.Edit &&
            (element.Current.AutomationId == "1148" ||
             element.Current.Name.Contains("File name", StringComparison.OrdinalIgnoreCase)))
            ?? throw new InvalidOperationException("Windows file picker has no accessible file-name field.");
        if (!fileNameEdit.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
            pattern is not ValuePattern field)
            throw new InvalidOperationException("Windows file picker has no editable ValuePattern.");
        field.SetValue(run.ArchivePath);
        Invoke(await WaitForElementAsync(() => FindButton(dialog, "Open", enabled: true),
            UiTimeout, "native file picker Open", TestToken));

        await WaitForAsync(() => Directory.Exists(run.InstalledModPath) &&
            File.Exists(Path.Combine(run.InstalledModPath, unreal ? "Quartz/Content/Paks/~mods/e2e.pak" : "e2e-payload.bin")),
            UiTimeout, "file picker import never reached installed library", TestToken);
        await SelectModsTabAsync(window, TestToken);
        var toggle = await WaitForElementAsync(() => Find(window, element =>
            element.Current.ControlType == ControlType.CheckBox &&
            element.Current.Name.Contains("E2E Inbox Fixture", StringComparison.OrdinalIgnoreCase)),
            UiTimeout, "newly imported mod in visible WPF list", TestToken);
        await WaitForAsync(()=>File.Exists(run.LiveModPath) && File.ReadAllBytes(run.LiveModPath).SequenceEqual(run.ModBytes),UiTimeout,"Inbox payload deployed automatically",TestToken);
        Assert.Equal(run.ModBytes, File.ReadAllBytes(Path.Combine(run.InstalledModPath,
            unreal ? "Quartz/Content/Paks/~mods/e2e.pak" : "e2e-payload.bin")));
        Assert.Equal(originalHash, SHA256.HashData(File.ReadAllBytes(run.ArchivePath)));
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));
    }


    [Fact(Skip = "Requires the disposable hosted Windows acceptance workflow", SkipUnless = nameof(IsOptedIn))]
    [Trait("Category", "InstalledWpf")]
    public async Task BulkArchivePickerImmediatelyIndexesSafeModsForActiveGame()
    {
        using var run = new DisposableWpfRun(seedInbox: false);
        var app = run.Launch();
        var window = await WaitForMainWindowAsync(app, TestToken);
        var originalA = SHA256.HashData(File.ReadAllBytes(run.BatchFirstArchive));
        var originalB = SHA256.HashData(File.ReadAllBytes(run.BatchSecondArchive));

        await SelectModsTabAsync(window, TestToken);
        Invoke(await WaitForElementAsync(() => FindButton(window, "Install Mod"),
            UiTimeout, "bulk Install Mod", TestToken));
        var dialog = await WaitForElementAsync(() => FindFileDialog(app.Id),
            UiTimeout, "native multi-archive file picker", TestToken);
        var name = Find(dialog, element => element.Current.ControlType == ControlType.Edit &&
            (element.Current.AutomationId == "1148" ||
             element.Current.Name.Contains("File name", StringComparison.OrdinalIgnoreCase)))
            ?? throw new InvalidOperationException("Native picker has no editable filename field.");
        var fileName = (ValuePattern)name.GetCurrentPattern(ValuePattern.Pattern);
        fileName.SetValue($"\"{run.BatchFirstArchive}\" \"{run.BatchSecondArchive}\"");
        Invoke(await WaitForElementAsync(() => FindButton(dialog, "Open", enabled: true),
            UiTimeout, "native multi-archive Open", TestToken));

        // These checkboxes are created only when the real Inbox → catalog workflow
        // has completed. Previously both ZIPs remained in Inbox with no library rows.
        await SelectModsTabAsync(window, TestToken);
        var a = await WaitForElementAsync(() => Find(window, element =>
            element.Current.ControlType == ControlType.CheckBox &&
            element.Current.Name.Contains("e2e-game-a-BulkOne", StringComparison.OrdinalIgnoreCase)),
            UiTimeout, "first bulk-imported mod", TestToken);
        var b = await WaitForElementAsync(() => Find(window, element =>
            element.Current.ControlType == ControlType.CheckBox &&
            element.Current.Name.Contains("e2e-game-a-BulkTwo", StringComparison.OrdinalIgnoreCase)),
            UiTimeout, "second bulk-imported mod", TestToken);
        Assert.Equal(originalA, SHA256.HashData(File.ReadAllBytes(run.BatchFirstArchive)));
        Assert.Equal(originalB, SHA256.HashData(File.ReadAllBytes(run.BatchSecondArchive)));
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));
        await WaitForAsync(()=>File.Exists(Path.Combine(run.FirstGame.LiveModRoot,"bulk-one.bin")) && File.Exists(Path.Combine(run.FirstGame.LiveModRoot,"bulk-two.bin")),UiTimeout,"both selected archives automatically installed",TestToken);
    }

    [Theory(Skip = "Requires the disposable hosted Windows acceptance workflow", SkipUnless = nameof(IsOptedIn))]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [Trait("Category", "InstalledWpf")]
    public async Task NestedUnrealPackagesRemainSeparateThroughPreviewApplyAndUndo(bool archive, bool alreadyManaged)
    {
        var mixed = !archive && !alreadyManaged;
        var profile = mixed ? DiscoveredGameProfiles.Load().Single(game => game.Id == "wuchang-fallen-feathers") : null;
        using var run = new DisposableWpfRun(seedInbox: false, unreal: true, profile: profile);
        var input = Path.Combine(Path.GetDirectoryName(alreadyManaged ? run.InstalledModPath : run.ArchivePath)!, "Nested Unreal Collection");
        var shelf = alreadyManaged ? input : mixed ? Path.Combine(input, "~mods") : Path.Combine(input, "Mods", "Shelf");
        var names = mixed
            ? new[] { "NestedFirst", "NestedSecond", "NestedThird", "NestedFourth", "NestedFifth", "NestedSixth" }
            : ["NestedFirst", "NestedSecond"];
        var sources = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var deployed = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < names.Length; index++)
        {
            var folder = mixed ? Path.Combine(shelf, names[index]) :
                Path.Combine(shelf, names[index], alreadyManaged ? "" : run.FirstGame.ModRootRelativePath, "~mods");
            Directory.CreateDirectory(folder);
            string[] members = index == 0 ? ["first.pak", "first.utoc", "first.ucas"] : [$"outfit{index}.pak"];
            for (int member = 0; member < members.Length; member++)
            {
                var payload = UnrealPackageFixtures.NestedMember(index, member);
                // A flat Unreal container identifies no game. These payloads carry the registered game ID.
                var filename = mixed ? run.FirstGame.Id + "-" + members[member] : members[member];
                sources.Add(Path.Combine(folder, filename), payload);
                deployed.Add(Path.Combine(run.FirstGame.LiveModRoot, "~mods", filename), payload);
            }
        }
        if (mixed)
        {
            sources.Add(Path.Combine(shelf, "unassigned.pak"), [53, 71]);
            foreach (var choice in new[] { "Explo", "1v1", "1vX" })
            {
                var folder = Directory.CreateDirectory(Path.Combine(shelf, "Alternative Camera"));
                sources.Add(Path.Combine(folder.FullName, $"Camera-{choice}_P.pak"), System.Text.Encoding.UTF8.GetBytes(choice));
            }
        }
        foreach (var source in sources)
            File.WriteAllBytes(source.Key, source.Value);

        var selectedInput = archive ? input + ".zip" : mixed ? shelf : input;
        if (archive) ZipFile.CreateFromDirectory(input, selectedInput);
        var archiveHash = archive ? SHA256.HashData(File.ReadAllBytes(selectedInput)) : null;
        var gameRoot = run.FirstGame.GameRoot;
        var before = Directory.GetFiles(gameRoot, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
        var expected = deployed.Keys.ToArray();

        var familySources = archive ? await SeedPackagedFamiliesAsync(run, TestToken) : null;
        var app = run.Launch();
        var window = await WaitForMainWindowAsync(app, TestToken);
        if (archive) await SelectModsTabAsync(window, TestToken);
        if (!alreadyManaged)
        {
            var importName = archive ? "Install Mod" : "Import ZIP/RAR/7z Folder";
            Invoke(await WaitForElementAsync(() => FindButton(window, importName, enabled: true),
                UiTimeout, importName, TestToken));
            var dialog = await WaitForElementAsync(() => FindFileDialog(app.Id, folder: !archive),
                UiTimeout, "nested collection picker", TestToken);
            var edit = FindPickerField(dialog, folder: !archive)
                ?? throw new InvalidOperationException("Nested collection picker has no accessible path field.");
            ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).SetValue(selectedInput);
            var confirm = archive ? "Open" : "Select Folder";
            Invoke(await WaitForElementAsync(() => FindButton(dialog, confirm, enabled: true),
                UiTimeout, "confirm nested input", TestToken));
        }

        if (mixed)
        {
            var review = await WaitForElementAsync(() => FindProcessDialog(app.Id, "Mod pack — candidate review"),
                UiTimeout, "mixed package review", TestToken);
            await WaitForElementAsync(() => Find(review, element => element.Current.Name.Contains("6 routed,", StringComparison.Ordinal) &&
                element.Current.Name.Contains("2 require review,", StringComparison.Ordinal)),
                UiTimeout, "six independently routed packages and two unresolved candidates", TestToken);
            foreach (var unresolved in new[] { shelf, Path.Combine(shelf, "Alternative Camera") })
            {
                await WaitForElementAsync(() => Find(review, row => row.Current.ControlType == ControlType.DataItem &&
                    Find(row, cell => cell.Current.Name == unresolved) is not null &&
                    Find(row, cell => cell.Current.Name == "NeedsReview") is not null),
                    UiTimeout, "unassigned parent or mutually exclusive camera files kept for review", TestToken);
            }
            Invoke(await WaitForElementAsync(() => FindButton(review, "Close review", enabled: true), UiTimeout, "close review", TestToken));
            var database = run.OpenCatalog();
            try
            {
                var catalog = await database.GetModsAsync(TestToken);
                Assert.Equal(names.Order(StringComparer.Ordinal), catalog.Select(mod => mod.DisplayName).Order(StringComparer.Ordinal));

            }
            finally
            {
                await using var connection = await database.OpenAsync(CancellationToken.None);
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
            }
        }
        await SelectModsTabAsync(window, TestToken);
        var search = await WaitForElementAsync(() => Find(window, element =>
            element.Current.ControlType == ControlType.Edit && element.Current.Name == "Search mods"), UiTimeout, "Mods search", TestToken);
        var query = (ValuePattern)search.GetCurrentPattern(ValuePattern.Pattern);
        foreach (var name in names)
        {
            var field=await WaitForElementAsync(()=>Find(window,element=>element.Current.AutomationId=="ModSearchBox"),UiTimeout,"current Mods search",TestToken);
            await TypeNativePathAsync(field,name,app.Id,TestToken);
            var checkbox = await WaitForElementAsync(() =>
            {
                var grid=window.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,"Mod library"));
                return grid?.FindFirst(TreeScope.Descendants,new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.CheckBox),
                    new PropertyCondition(AutomationElement.NameProperty,name)));
            }, UiTimeout, name + " in ordinary Mods", TestToken);
            Assert.True(checkbox.Current.IsEnabled);
        }
        query.SetValue("");
        await WaitForAsync(() => expected.All(File.Exists), UiTimeout,
            "complete companion set in the exact fake loader destination", TestToken);
        Assert.Equal(before.Concat(expected).Order(StringComparer.Ordinal),
            Directory.GetFiles(gameRoot, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        foreach (var target in deployed)
            Assert.Equal(target.Value, File.ReadAllBytes(target.Key));
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));

        await SelectModsTabAsync(window, TestToken);
        Invoke(await WaitForElementAsync(() => FindButton(window, "Undo Last Applied Change", enabled: true),
            UiTimeout, "undo selected nested packages", TestToken));
        await WaitForAsync(() => expected.All(path => !File.Exists(path)), UiTimeout,
            "undo removed the exact companion set", TestToken);
        Assert.Equal(before, Directory.GetFiles(gameRoot, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));
        foreach (var source in sources)
            Assert.Equal(source.Value, File.ReadAllBytes(source.Key));
        if (archiveHash is not null)
            Assert.Equal(archiveHash, SHA256.HashData(File.ReadAllBytes(selectedInput)));
        if (familySources is not null)
            await ExercisePackagedFamiliesAsync(run, app, window, familySources, TestToken);
    }

    [Fact(Skip = "Requires the disposable hosted Windows acceptance workflow", SkipUnless = nameof(IsOptedIn))]
    [Trait("Category", "InstalledWpf")]
    public async Task FolderPickerKeepsDocumentedMainAndOptionalTogetherAndReviewsUnassignedFiles()
    {
        var game = DiscoveredGameProfiles.Load().Single(profile => profile.Id == "monster-hunter-world");
        using var run = new DisposableWpfRun(seedInbox: false, profile: game);
        var input = Path.Combine(Path.GetDirectoryName(run.ArchivePath)!, "Mixed MHW Collection");
        const string familyName = "Expedition Kit";
        const string archiveName = "MHW Independent Lantern";
        const string mainLabel = "Main File";
        const string optionalLabel = "Optional File - Weathered";
        const string familyAsset = "nativePC/pl/f_equip/pl001_0000/body/tex/expedition.tex";
        const string independentAsset = "nativePC/pl/f_equip/pl001_0000/body/tex/lantern.tex";
        var family = Path.Combine(input, familyName);
        var loose = Path.Combine(input, "unassigned.bin");
        var archive = Path.Combine(input, "MHW Mixed Archive.zip");
        const string conflictingMember = "A Conflicting Expedition Kit";
        const string undocumentedName = "MHW Undocumented Kit";
        const string collidingName = "MHW Ambiguous Kit";
        var undocumented = Path.Combine(input, undocumentedName);
        var colliding = Path.Combine(input, collidingName + ".zip");
        const string undocumentedAsset = "nativePC/pl/f_equip/pl001_0000/body/tex/undocumented.tex";
        const string collidingAssetRoot = "nativePC/pl/f_equip/pl001_0000/body/tex";
        byte[] mainBytes = [11, 22, 33];
        byte[] optionalBytes = [44, 55, 66];
        byte[] independentBytes = [77, 88, 99];
        var original = new Dictionary<string, byte[]>
        {
            [Path.Combine(family, mainLabel, familyAsset.Replace('/', Path.DirectorySeparatorChar))] = mainBytes,
            [Path.Combine(family, optionalLabel, familyAsset.Replace('/', Path.DirectorySeparatorChar))] = optionalBytes,
            [Path.Combine(family, "README.md")] = "Install the main file first."u8.ToArray(),
            [Path.Combine(family, "mod-intake.json")] = "{\"gameId\":\"monster-hunter-world\"}"u8.ToArray(),
            [Path.Combine(undocumented, "Main File.txt")] = "Changelog for the latest version."u8.ToArray(),
            [Path.Combine(undocumented, mainLabel, undocumentedAsset.Replace('/', Path.DirectorySeparatorChar))] = [101],
            [Path.Combine(undocumented, optionalLabel, undocumentedAsset.Replace('/', Path.DirectorySeparatorChar))] = [102],
            [loose] = [42, 58]
        };
        foreach (var (path, bytes) in original)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using (var note = zip.CreateEntry($"{conflictingMember}/README.md").Open())
                note.Write("Install the main file first."u8);
            using (var manifest = zip.CreateEntry($"{conflictingMember}/mod-intake.json").Open())
                manifest.Write("{\"gameId\":\"monster-hunter-world\",\"gameId\":\"nier-automata\"}"u8);
            using (var payload = zip.CreateEntry($"{conflictingMember}/{mainLabel}/{familyAsset}").Open())
                payload.Write(mainBytes);
            using (var payload = zip.CreateEntry($"{conflictingMember}/{optionalLabel}/{familyAsset}").Open())
                payload.Write(optionalBytes);
            using (var asset = zip.CreateEntry($"{archiveName}/{independentAsset}").Open())
                asset.Write(independentBytes);
        }
        original.Add(archive, File.ReadAllBytes(archive));

        using (var zip = ZipFile.Open(colliding, ZipArchiveMode.Create))
        {
            using (var note = zip.CreateEntry("README.md").Open())
                note.Write("Install the main file first. Optional files can be combined."u8);
            foreach (var (part, file, value) in new (string Part, string File, byte Value)[]
            {
                (mainLabel, "first.tex", 103),
                (mainLabel, "second.tex", 104),
                ("OPTIONAL FILE EFFECT", "second.tex", 105),
                ("Optional File Effect", "first.tex", 106)
            })
            {
                using var member = zip.CreateEntry($"{part}/{collidingAssetRoot}/{file}").Open();
                member.WriteByte(value);
            }
        }
        original.Add(colliding, File.ReadAllBytes(colliding));

        var app = run.Launch();
        var window = await WaitForMainWindowAsync(app, TestToken);
        const string import = "Import ZIP/RAR/7z Folder";
        Invoke(await WaitForElementAsync(() => FindButton(window, import, enabled: true), UiTimeout, import, TestToken));
        var picker = await WaitForElementAsync(() => FindFileDialog(app.Id, folder: true),
            UiTimeout, "mixed MHW collection picker", TestToken);
        var field = FindPickerField(picker, folder: true)
            ?? throw new InvalidOperationException("Collection picker has no accessible path field.");
        ((ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern)).SetValue(input);
        Invoke(await WaitForElementAsync(() => FindButton(picker, "Select Folder", enabled: true),
            UiTimeout, "confirm folder", TestToken));

        var review = await WaitForElementAsync(() => FindProcessDialog(app.Id, "Mod pack — candidate review"),
            UiTimeout, "mixed MHW collection review", TestToken);
        await WaitForElementAsync(() => Find(review, element =>
            element.Current.Name.Contains(": 2 routed,", StringComparison.Ordinal) &&
            element.Current.Name.Contains("4 require review,", StringComparison.Ordinal)),
            UiTimeout, "two routed packages and four review candidates", TestToken);
        foreach (var unresolved in new[] { input, undocumented, colliding, $"{archive}!/{conflictingMember}" })
        {
            await WaitForElementAsync(() => Find(review, row => row.Current.ControlType == ControlType.DataItem &&
                Find(row, cell => cell.Current.Name == unresolved) is not null &&
                Find(row, cell => cell.Current.Name == "NeedsReview") is not null),
                UiTimeout, unresolved + " held for review", TestToken);
        }
        Invoke(await WaitForElementAsync(() => FindButton(review, "Close review", enabled: true),
            UiTimeout, "close mixed MHW collection review", TestToken));
        await SelectModsTabAsync(window, TestToken);

        var catalog = run.OpenCatalog();
        await using var connection = await catalog.OpenAsync(TestToken);
        try
        {
            var mods = await catalog.GetModsAsync(TestToken);
            var files = await catalog.GetModFilesAsync(TestToken);
            var groups = LogicalModFamilies.Build(mods, files, run.FirstGame);
            Assert.Equal(new[] { familyName, archiveName }.Order(StringComparer.Ordinal),
                groups.Select(group => group.DisplayName).Order(StringComparer.Ordinal));
            var linked = Assert.Single(groups, group => group.DisplayName == familyName);
            var main = Assert.Single(linked.Members, member => member.AuthoredPartLabel == mainLabel);
            var optional = Assert.Single(linked.Members, member => member.AuthoredPartLabel == optionalLabel);
            Assert.Equal(2, linked.Members.Count);
            Assert.Equal("Main", main.FamilyRole);
            Assert.Equal("Optional", optional.FamilyRole);
            var independent = Assert.Single(Assert.Single(groups, group => group.DisplayName == archiveName).Members);
            Assert.NotEqual(main.FamilyId, independent.FamilyId);
            AssertAsset(main, "expedition.tex", mainBytes);
            AssertAsset(optional, "expedition.tex", optionalBytes);
            AssertAsset(independent, "lantern.tex", independentBytes);
            Assert.DoesNotContain(files, file => Path.GetFileName(file.Path) == Path.GetFileName(loose));
            Assert.DoesNotContain(files, file => Path.GetFileName(file.Path) == "mod-intake.json");

            void AssertAsset(ModDescriptor member, string assetName, byte[] bytes)
            {
                var file = Assert.Single(files, file => file.ModId == member.Id && Path.GetFileName(file.Path) == assetName);
                Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), file.BlobSha256, ignoreCase: true);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
        }

        foreach (var name in new[] { familyName, archiveName })
            await WaitForElementAsync(() => Find(window, element =>
                element.Current.ControlType == ControlType.CheckBox && element.Current.Name == name),
                UiTimeout, name + " is shown in the Mods library", TestToken);
        Assert.Equal(original.Keys.Order(StringComparer.Ordinal),
            Directory.GetFiles(input, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        foreach (var (path, bytes) in original)
            Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));
    }

    [Fact]
    public void PreflightRejectsNonDisposableOrUnapprovedRunner()
    {
        Assert.Throws<InvalidOperationException>(() => DisposableWpfRun.GuardRunner(
            "1", "self-hosted", "Windows", @"C:\test", @"C:\test\build"));
        Assert.Throws<InvalidOperationException>(() => DisposableWpfRun.GuardRunner(
            "0", "github-hosted", "Windows", @"C:\test", @"C:\test\build"));
        Assert.Throws<InvalidOperationException>(() => DisposableWpfRun.GuardRunner(
            "1", "github-hosted", "Linux", @"C:\test", @"C:\test\build"));
        Assert.Throws<InvalidOperationException>(() => DisposableWpfRun.GuardRunner(
            "1", "github-hosted", "Windows", @"C:\test", @"D:\foreign"));
    }

    private static string ReadActiveGame(AutomationElement window)
    {
        var selector = Find(window, element =>
            element.Current.AutomationId == "ActiveGameSelector")
            ?? throw new InvalidOperationException("Installed active game selector disappeared.");
        return selector.Current.ItemStatus?.Trim() ?? string.Empty;
    }

    private static async Task SelectModsTabAsync(AutomationElement window, CancellationToken ct)
    {
        var tab = await WaitForElementAsync(() => Find(window, element =>
            element.Current.ControlType == ControlType.TabItem &&
            element.Current.Name == "Mods"), UiTimeout, "Mods tab", ct);
        var selected = (SelectionItemPattern)tab.GetCurrentPattern(SelectionItemPattern.Pattern);
        selected.Select();
    }

    private static async Task<AutomationElement> WaitForMainWindowAsync(Process process, CancellationToken ct) =>
        await WaitForElementAsync(() =>
        {
            if (process.HasExited)
                throw new InvalidOperationException("Packaged WPF process terminated before showing the main window.");
            var roots = AutomationElement.RootElement.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id));
            foreach (AutomationElement window in roots)
            {
                if (window.Current.ControlType != ControlType.Window) continue;
                var title = window.Current.Name;
                // Splash uses "Universal Mod Manager" and a startup-failure modal
                // uses "Universal Mod Manager startup failed". Neither has the real
                // UI controls. Never mistake either for the product's main window.
                if (title is "Universal Mod Manager startup failed" or "Universal Mod Manager unexpected UI failure")
                {
                    var message = Find(window, element =>
                        element.Current.ControlType == ControlType.Text &&
                        element.Current.Name.Contains("Exception", StringComparison.OrdinalIgnoreCase));
                    var detail = message?.Current.Name ?? "<no accessible error detail>";
                    throw new InvalidOperationException(
                        "Packaged mod manager failed during startup: " +
                        detail[..Math.Min(800, detail.Length)]);
                }
                if (title.StartsWith("Universal Mod Manager — ", StringComparison.Ordinal))
                    return window;
                if (window.FindFirst(TreeScope.Descendants, new PropertyCondition(
                    AutomationElement.AutomationIdProperty, "ActiveGameSelector")) is not null)
                    throw new InvalidOperationException(
                        $"Packaged main window has the game selector but an unexpected title: '{title}'.");
            }
            return null;
        }, UiTimeout, "packaged WPF main window", ct);

    private static AutomationElement? FindFileDialog(int pid, bool folder = false)
    {
        var windows = AutomationElement.RootElement.FindAll(TreeScope.Children,
            new PropertyCondition(AutomationElement.ProcessIdProperty, pid));
        foreach (AutomationElement element in windows)
        {
            if (FindPickerField(element, folder) is not null) return element;
        }
        return null;
    }

    private static AutomationElement? FindPickerField(AutomationElement dialog, bool folder) =>
        Find(dialog, node => node.Current.ControlType == ControlType.Edit &&
            (node.Current.AutomationId == "1148" ||
             node.Current.Name.Contains(folder ? "Folder:" : "File name", StringComparison.OrdinalIgnoreCase)));

    private static AutomationElement? FindModToggle(AutomationElement root, string name)
    {
        var gridType = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataGrid);
        var gridName = new PropertyCondition(AutomationElement.NameProperty, "Mod library");
        var checkbox = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox);
        var exactName = new PropertyCondition(AutomationElement.NameProperty, name, PropertyConditionFlags.IgnoreCase);
        // Let the existing waits retry transient failures. A failed query must
        // not satisfy a caller checking that a package disappeared.
        var grid = root.FindFirst(TreeScope.Element | TreeScope.Descendants, new AndCondition(gridType, gridName));
        return grid?.FindFirst(TreeScope.Descendants, new AndCondition(checkbox, exactName));
    }

    private static AutomationElement? FindButton(AutomationElement root, string name, bool enabled = false)
    {
        var button = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
        var exactName = new PropertyCondition(AutomationElement.NameProperty, name);
        var condition = enabled
            ? new AndCondition(button, exactName, new PropertyCondition(AutomationElement.IsEnabledProperty, true))
            : new AndCondition(button, exactName);
        try
        {
            // Let UI Automation search within the application or dialog instead
            // of querying each raw tree element across the process boundary.
            var match = root.FindFirst(TreeScope.Element | TreeScope.Descendants, condition);
            if (match is not null) return match;
        }
        catch (Exception ex) when (IsTransientAutomationQueryFailure(ex)) { }

        return Find(root, element => element.Current.ControlType == ControlType.Button &&
            element.Current.Name == name && (!enabled || element.Current.IsEnabled));
    }

    /// <summary>
    /// UI Automation can briefly lose a child element while WPF rebuilds a tab,
    /// or encounter a denied token query from a transient hosted provider.
    /// Retry only those cross-process UIA lookup failures; unrelated application,
    /// filesystem and cancellation exceptions must still fail the acceptance test.
    /// </summary>
    internal static bool IsTransientAutomationQueryFailure(Exception ex)
    {
        if (ex is ElementNotAvailableException or COMException) return true;
        if (ex is not (System.ComponentModel.Win32Exception or
            System.Security.SecurityException or InvalidOperationException))
            return false;
        return ex.Message.Contains("Could not open the process token", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("target element corresponds to UI that is no longer available",
                StringComparison.OrdinalIgnoreCase);
    }

    private static AutomationElement? Find(AutomationElement root, Func<AutomationElement, bool> predicate)
    {
        var walker = TreeWalker.RawViewWalker;
        var pending = new Stack<AutomationElement>();
        pending.Push(root);
        var visited = 0;
        while (pending.Count > 0 && visited++ < 2500)
        {
            var current = pending.Pop();
            try
            {
                if (predicate(current)) return current;
                var child = walker.GetFirstChild(current);
                var sibling = ReferenceEquals(current, root) ? null : walker.GetNextSibling(current);
                if (sibling is not null) pending.Push(sibling);
                if (child is not null) pending.Push(child);
            }
            catch (Exception ex) when (IsTransientAutomationQueryFailure(ex)) { }
        }
        return null;
    }

    private static void Invoke(AutomationElement button)
    {
        if (!button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern) ||
            pattern is not InvokePattern invoke)
            throw new InvalidOperationException("Expected an accessible InvokePattern button: " +
                button.Current.Name);
        invoke.Invoke();
    }

    private static async Task<AutomationElement> WaitForElementAsync(
        Func<AutomationElement?> find, TimeSpan timeout, string operation, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var result = find();
                if (result is not null) return result;
            }
            catch (Exception ex) when (IsTransientAutomationQueryFailure(ex)) { }
            await Task.Delay(200, ct);
        }
        throw new TimeoutException("Installed WPF accessibility timeout: " + operation);
    }

    private static async Task WaitForAsync(Func<bool> succeeded, TimeSpan timeout,
        string operation, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (succeeded()) return;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (Exception ex) when (IsTransientAutomationQueryFailure(ex)) { }
            await Task.Delay(200, ct);
        }
        throw new TimeoutException("Installed WPF functional timeout: " + operation);
    }

    internal static byte[] FixtureTexture(byte[] payload)
    {
        // The launch health gate requires the TEX signature and at least 16 bytes.
        var texture = new byte[Math.Max(16, payload.Length + 4)];
        "TEX"u8.CopyTo(texture);
        payload.CopyTo(texture, 4);
        return texture;
    }

    private sealed class DisposableWpfRun : IDisposable
    {
        private readonly string root;
        private readonly string marker;
        private Process? app;
        private readonly string home;
        private readonly string gameA;
        private readonly string gameB;

        public GameProfile FirstGame { get; }
        public GameProfile SecondGame { get; }
        public string ArchivePath { get; }
        public string ManagerHome => home;
        private string ProfileState => Path.Combine(home, "State", FirstGame.IsMonsterHunterWorld ? "" : Path.Combine("Games", FirstGame.Id), "Next");
        public string SettingsPath => Path.Combine(ProfileState, "settings.json");
        public GameProfile RegisteredGame() => new GameProfileRegistry(Path.Combine(home, "State")).Load().Single(game => game.Id == FirstGame.Id);
        public string LaunchReceipt => Path.Combine(root, "game-launch.txt");
        public string InstalledRoot => GameModStorage.Resolve(home, FirstGame).InstalledRoot;
        public MhwModManager.Storage.ManagerDatabase OpenCatalog() =>
            new(Path.Combine(ProfileState, "manager.db"));
        public string BatchFirstArchive { get; }
        public string BatchSecondArchive { get; }
        public string InstalledModPath { get; }
        public string LiveModPath { get; }
        public string SentinelPath { get; }
        public byte[] ModBytes { get; } = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
        public byte[] BaselineBytes { get; } = [13, 37, 73, 101];

        public string WorkshopPayload => Path.Combine(root, "steamapps", "workshop", "content", FirstGame.SteamAppId!, "314159", "payload.bin");

        public DisposableWpfRun(bool seedInbox, bool unreal = false, bool workshop = false, GameProfile? profile = null, bool moved = false, bool confirmBeforeApply = false)
        {
            var temp = Environment.GetEnvironmentVariable("RUNNER_TEMP");
            var packageDir = Environment.GetEnvironmentVariable("MHW_WPF_E2E_PACKAGE_DIR");
            GuardRunner(Environment.GetEnvironmentVariable("MHW_RUN_INSTALLED_WPF_E2E"),
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT"),
                Environment.GetEnvironmentVariable("RUNNER_OS"), temp, packageDir);
            var fullTemp = Path.GetFullPath(temp!);
            root = Path.Combine(fullTemp, "mhw-wpf-acceptance-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            marker = Guid.NewGuid().ToString("N");
            File.WriteAllText(Path.Combine(root, ".owned-e2e-root"), marker);
            home = Path.Combine(root, "manager-home");
            gameA = workshop || !string.IsNullOrWhiteSpace(profile?.SteamAppId) ? Path.Combine(root, "steamapps", "common", "game-A") : Path.Combine(root, "game-A");
            gameB = Path.Combine(root, "game-B");
            Directory.CreateDirectory(gameA);
            Directory.CreateDirectory(gameB);
            Directory.CreateDirectory(Path.Combine(gameA, "Mods"));
            Directory.CreateDirectory(Path.Combine(gameB, "Mods"));
            var cmd = Environment.GetEnvironmentVariable("ComSpec") ?? Path.Combine(
                Environment.SystemDirectory, "cmd.exe");
            File.Copy(cmd, Path.Combine(gameA, "FakeA.exe"));
            File.Copy(cmd, Path.Combine(gameB, "FakeB.exe"));

            FirstGame = GameProfile.Generic("e2e-game-a", "E2E Fake Game A", gameA, "FakeA.exe", "Mods");
            if (workshop) FirstGame = FirstGame with { SteamAppId = "987654321" };
            if (unreal)
                FirstGame = FirstGame with { AdapterId = "unreal-paks", ModRootRelativePath = @"Quartz\Content\Paks" };
            if (profile is not null)
            {
                FirstGame = profile with
                {
                    GameRoot = gameA,
                    ExecutableRelativePath = GameProfile.NormalizeRelative(profile.ExecutableRelativePath, false),
                    ModRootRelativePath = GameProfile.NormalizeRelative(profile.ModRootRelativePath, true),
                    SavePath = profile.SavePath is null ? null : Path.Combine(root, "saves")
                };
                Directory.CreateDirectory(Path.GetDirectoryName(FirstGame.ExecutablePath)!);
                File.Copy(Path.Combine(fullTemp, "mhw-game-launch-probe.exe"), FirstGame.ExecutablePath, overwrite: true);
                if (FirstGame.SavePath is not null) Directory.CreateDirectory(FirstGame.SavePath);
            }
            ModBytes = ProfilePackagePayload(FirstGame.AdapterId == "unreal-paks" ? "e2e.pak" :
                FirstGame.SupportsSemanticCoverage ? "e2e.tex" : "e2e-payload.bin", ModBytes);
            if (FirstGame.SteamAppId is { } steamId)
            {
                if (!uint.TryParse(steamId, out _)) throw new InvalidDataException("Invalid Steam app ID.");
                var workshopRoot = Path.Combine(root, "steamapps", "workshop");
                Directory.CreateDirectory(Path.GetDirectoryName(WorkshopPayload)!);
                Directory.CreateDirectory(Path.Combine(workshopRoot, "content", steamId, "271828"));
                File.WriteAllBytes(WorkshopPayload, ModBytes);
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(WorkshopPayload)!, "data.json"),
                    """{"folderName":"314159","id":314159,"title":"新皮肤 Workshop fixture"}""");
                File.WriteAllText(Path.Combine(workshopRoot, $"appworkshop_{steamId}.acf"),
                    $$""" "AppWorkshop" { "appid" "{{steamId}}" "WorkshopItemsInstalled" { "314159" { "manifest" "1" } } } """);
            }
            if (workshop || FirstGame.AdapterId == "bepinex")
            {
                var pluginDir = Directory.CreateDirectory(Path.Combine(gameA,"BepInEx","plugins"));
                BepInExPluginLibraryTests.WritePlugin(Path.Combine(pluginDir.FullName,"sample.dll"));
            }
            SecondGame = GameProfile.Generic("e2e-game-b", "E2E Fake Game B", gameB, "FakeB.exe", "Mods");
            var state = Path.Combine(home, "State");
            var registry = new GameProfileRegistry(state);
            registry.Upsert(!moved ? FirstGame : FirstGame with { GameRoot = Path.Combine(root, "previous-game-location") });
            registry.Upsert(SecondGame);
            registry.SetActive(FirstGame.Id);

            foreach (var game in new[] { FirstGame, SecondGame })
            {
                var settingPath = game.IsMonsterHunterWorld ? Path.Combine(state, "Next", "settings.json") :
                    Path.Combine(state, "Games", game.Id, "Next", "settings.json");
                ManagerSettingsStore.Load(settingPath).Update(settings =>
                {
                    settings.AutoUpdateEnabled = false;
                    settings.BackgroundMetadataRefreshEnabled = false;
                    settings.ConfirmBeforeApply = confirmBeforeApply;
                    settings.UiAnimationsEnabled = false;
                });
            }

            var input = Path.Combine(root, "input");
            Directory.CreateDirectory(input);
            ArchivePath = Path.Combine(input, "E2E Inbox Fixture.zip");
            var pakProfile = FirstGame.AdapterId == "unreal-paks";
            var inMount = pakProfile && Path.GetFileName(FirstGame.ModRootRelativePath).Equals("Paks", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine("~mods", "e2e.pak") : pakProfile ? "e2e.pak" : FirstGame.SupportsSemanticCoverage
                    ? Path.Combine("pl","f_equip","pl001_0000","body","tex","e2e.tex") : "e2e-payload.bin";
            var archiveMember = Path.Combine(FirstGame.ModRootRelativePath, inMount).Replace('\\', '/');
            using (var zip = ZipFile.Open(ArchivePath, ZipArchiveMode.Create))
            {
                using var payload = zip.CreateEntry(archiveMember,
                    CompressionLevel.NoCompression).Open();
                payload.Write(ModBytes);
            }

            BatchFirstArchive = Path.Combine(input, "e2e-game-a-BulkOne.zip");
            BatchSecondArchive = Path.Combine(input, "e2e-game-a-BulkTwo.zip");
            using (var first = ZipFile.Open(BatchFirstArchive, ZipArchiveMode.Create))
            {
                using var payload = first.CreateEntry("Mods/bulk-one.bin", CompressionLevel.NoCompression).Open();
                payload.Write(ModBytes);
            }
            using (var second = ZipFile.Open(BatchSecondArchive, ZipArchiveMode.Create))
            {
                using var payload = second.CreateEntry("Mods/bulk-two.bin", CompressionLevel.NoCompression).Open();
                payload.Write(ModBytes);
            }

            var storage = GameModStorage.Resolve(home, FirstGame);
            InstalledModPath = Path.Combine(storage.InstalledRoot, "E2E Inbox Fixture");
            LiveModPath = Path.Combine(FirstGame.LiveModRoot, inMount);
            Directory.CreateDirectory(FirstGame.LiveModRoot);
            SentinelPath = Path.Combine(FirstGame.LiveModRoot, "keep-user-owned.bin");
            File.WriteAllBytes(SentinelPath, BaselineBytes);
            if (seedInbox) CopyToInbox(ArchivePath);
        }

        public void CopyToInbox(string source)
        {
            var inbox = GameModStorage.Resolve(home, FirstGame).InboxRoot;
            Directory.CreateDirectory(inbox);
            File.Copy(source, Path.Combine(inbox, Path.GetFileName(source)));
        }

        public static void GuardRunner(string? optIn, string? runnerEnvironment,
            string? runnerOs, string? runnerTemp, string? packageDir)
        {
            if (optIn != "1" || runnerEnvironment != "github-hosted" || runnerOs != "Windows")
                throw new InvalidOperationException(
                    "Installed WPF UI automation requires explicit opt-in and a disposable GitHub-hosted Windows VM.");
            if (string.IsNullOrWhiteSpace(runnerTemp) || string.IsNullOrWhiteSpace(packageDir))
                throw new InvalidOperationException("Disposable runner paths are not configured.");
            var temp = Path.GetFullPath(runnerTemp).TrimEnd(Path.DirectorySeparatorChar);
            var package = Path.GetFullPath(packageDir);
            if (!package.StartsWith(temp + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Packaged candidate is not under the disposable runner root.");
        }

        public Process Launch()
        {
            var packageDir = Path.GetFullPath(
                Environment.GetEnvironmentVariable("MHW_WPF_E2E_PACKAGE_DIR")!);
            var executable = Path.Combine(packageDir, "MHW Mod Manager.exe");
            if (!File.Exists(executable))
                throw new FileNotFoundException("Candidate WinExe was not published in the disposable workspace.", executable);
            var start = new ProcessStartInfo(executable)
            {
                WorkingDirectory = packageDir,
                UseShellExecute = false
            };
            start.ArgumentList.Add("--offline-catalog");
            start.Environment["MHW_DISPOSABLE_GAME_RECEIPT"] = LaunchReceipt;
            start.Environment["MOD_MANAGER_HOME"] = home;
            start.Environment["MOD_MANAGER_GAME_ROOT"] = gameA;
            start.Environment["MOD_MANAGER_DEBUG_ROOT"] = Path.Combine(root, "diagnostics");
            start.Environment["MHWMM_DIAGNOSTIC"] = "0";
            app = Process.Start(start) ??
                throw new InvalidOperationException("Could not launch the isolated packaged WPF application.");
            return app;
        }

        public void Dispose()
        {
            try
            {
                if (app is { HasExited: false })
                {
                    if (app.CloseMainWindow() && app.WaitForExit(4000)) { }
                    else
                    {
                        app.Kill(entireProcessTree: true);
                        app.WaitForExit(5000);
                    }
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally { app?.Dispose(); }

            // Never delete unmarked, foreign, or reparse-point roots.
            var temp = Environment.GetEnvironmentVariable("RUNNER_TEMP");
            if (string.IsNullOrWhiteSpace(temp) || !Directory.Exists(root)) return;
            var fullTemp = Path.GetFullPath(temp).TrimEnd(Path.DirectorySeparatorChar);
            if (!root.StartsWith(fullTemp + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(root).StartsWith("mhw-wpf-acceptance-", StringComparison.Ordinal) ||
                (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 ||
                File.ReadAllText(Path.Combine(root, ".owned-e2e-root")) != marker)
                throw new InvalidOperationException("Refusing to clean an unowned WPF acceptance root.");
            // The observer process can retain its own pooled connection when an assertion
            // interrupts a sequence of catalog observations. Release only this fixture's pool.
            var catalog = OpenCatalog();
            if (File.Exists(catalog.DatabasePath))
            {
                using var connection = catalog.OpenAsync(CancellationToken.None).GetAwaiter().GetResult();
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
            }
            Directory.Delete(root, recursive: true);
        }
    }
}
