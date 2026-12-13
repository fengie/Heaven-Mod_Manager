using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Automation;
using MhwModManager.App;
using MhwModManager.Automation;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed partial class InstalledWpfModLifecycleE2ETests
{
    [Fact(Skip = "Requires the disposable hosted Windows acceptance workflow", SkipUnless = nameof(IsOptedIn))]
    [Trait("Category", "InstalledWpf")]
    public Task EveryDiscoveredGameRunsItsOwnInstalledModLifecycle() =>
        VerifyAllGamesAsync("game", async (game, passed, ct) =>
        {
            await ExerciseGameWindowAsync(game, passed, ct);
            if (game.IsMonsterHunterWorld)
                await ExerciseMissingLoaderApplyAsync(game, passed, ct);
        });

    [Fact(Skip = "Requires the disposable hosted Windows acceptance workflow", SkipUnless = nameof(IsOptedIn))]
    [Trait("Category", "InstalledWpf")]
    public Task EveryDiscoveredGameCanRelinkItsMovedExecutable() =>
        VerifyAllGamesAsync("repair", ExerciseRepairAsync);

    private static bool IsEarlyLifecycleProfile(GameProfile game) =>
        game.IsMonsterHunterWorld || game.Id is "bright-memory-infinite" or "sword-and-fairy-7";

    internal static IReadOnlyList<GameProfile> OrderAcceptanceProfiles(IReadOnlyList<GameProfile> games, bool lifecycle)
    {
        var byAdapter = games.GroupBy(game => game.AdapterId).ToArray();
        var early = lifecycle
            ? games.Where(IsEarlyLifecycleProfile).OrderByDescending(game => game.IsMonsterHunterWorld)
            : Enumerable.Empty<GameProfile>();
        return early.Concat(byAdapter.Select(group => group.First()))
            .Concat(byAdapter.SelectMany(group => group.Skip(1)))
            .DistinctBy(game => game.Id, StringComparer.Ordinal).ToArray();
    }

    private static Task VerifyAllGamesAsync(string scenario,
        Func<GameProfile, List<string>, CancellationToken, Task> exercise) =>
        VerifyAllGamesAsync(scenario, Environment.GetEnvironmentVariable("MHW_GAME_UI_EVIDENCE"), exercise);

    internal static async Task VerifyAllGamesAsync(string scenario, string? evidence,
        Func<GameProfile, List<string>, CancellationToken, Task> exercise)
    {
        IReadOnlyList<GameProfile> games = DiscoveredGameProfiles.Load();
        Assert.NotEmpty(games);
        var failures = new List<string>();
        var failedOperations = new HashSet<(string LastSuccess, string Error)>();
        // Previously failing lifecycle profiles lead the same receipt-producing matrix.
        // Other adapters still get an early representative, followed by every profile.
        var lifecycle = scenario == "game";
        var ordered = OrderAcceptanceProfiles(games, lifecycle);
        foreach (var game in ordered)
        {
            TestToken.ThrowIfCancellationRequested();
            var passed = new List<string>();
            string? error = null;
            string? exceptionDetail = null;
            var elapsed = Stopwatch.StartNew();
            try
            {
                await exercise(game, passed, TestToken);
            }
            catch (Exception ex) when (!TestToken.IsCancellationRequested)
            {
                error = ex.Message;
                // Preserve the type and call site for hosted diagnostics; do
                // not reduce product failures to an untraceable message string.
                exceptionDetail = ex.ToString();
                failures.Add($"{game.Id} after {passed.LastOrDefault() ?? "startup"}: {error}");
            }
            var durationMs = elapsed.ElapsedMilliseconds;
            Console.WriteLine(FormattableString.Invariant(
                $"[installed-wpf-profile] {scenario}/{game.Id} {durationMs}ms {(error is null ? "passed" : "failed")}"));
            if (!string.IsNullOrEmpty(evidence))
                File.WriteAllText(Path.Combine(evidence, $"{scenario}-{game.Id}.json"),
                    JsonSerializer.Serialize(new { game.Id, game.AdapterId, passed, error, exceptionDetail, durationMs }));
            if (error is not null && lifecycle && IsEarlyLifecycleProfile(game))
                break;
            if (error is not null && !failedOperations.Add((passed.LastOrDefault() ?? "startup", error)))
            {
                failures.Add("The same operation failed twice. Remaining profiles require a corrected candidate.");
                break;
            }
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static async Task InspectGameTabsAsync(GameProfile game, AutomationElement window, CancellationToken ct)
    {
        var main = await WaitForElementAsync(() => Find(window, e => e.Current.AutomationId == "MainTabs"),
            UiTimeout, "main tab navigation", ct);
        var tabs = main.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem))
            .Cast<AutomationElement>().ToArray();
        var names = tabs.Select(tab => tab.Current.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var name in new[] { "Dashboard", "Mods", game.SupportsSemanticCoverage ? "Outfits" : "Coverage",
            "Needs attention", "Profiles", "History", "Shared Files", "Settings", "Browse Mods", "Installed files" })
            Assert.Contains(name, names);

        var tabReports = new Dictionary<string, object>();
        var actionTypes = new[] { ControlType.Button, ControlType.CheckBox, ControlType.RadioButton,
            ControlType.ComboBox, ControlType.Edit, ControlType.Hyperlink, ControlType.MenuItem };
        var filter = new OrCondition(actionTypes.Select(type => (Condition)new PropertyCondition(
            AutomationElement.ControlTypeProperty, type)).ToArray());
        foreach (var tab in tabs)
        {
            ct.ThrowIfCancellationRequested();
            var selection = (SelectionItemPattern)tab.GetCurrentPattern(SelectionItemPattern.Pattern);
            selection.Select();
            await WaitForAsync(() => selection.Current.IsSelected, UiTimeout, tab.Current.Name, ct);
            var cache = new CacheRequest();
            cache.Add(AutomationElement.AutomationIdProperty);
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.ControlTypeProperty);
            cache.Add(AutomationElement.IsEnabledProperty);
            cache.Add(AutomationElement.IsOffscreenProperty);
            cache.Add(AutomationElement.IsInvokePatternAvailableProperty);
            using (cache.Activate())
            {
                var controls = main.FindAll(TreeScope.Descendants, filter).Cast<AutomationElement>()
                    .Select(e => new { name = e.Cached.Name, id = e.Cached.AutomationId,
                        type = e.Cached.ControlType.ProgrammaticName, enabled = e.Cached.IsEnabled,
                        offscreen = e.Cached.IsOffscreen,
                        supportsInvoke = (bool)e.GetCachedPropertyValue(AutomationElement.IsInvokePatternAvailableProperty) })
                    .ToArray();
                tabReports.Add(tab.Current.Name, controls);
            }
        }
        var evidence = Environment.GetEnvironmentVariable("MHW_GAME_UI_EVIDENCE");
        if (!string.IsNullOrEmpty(evidence))
            File.WriteAllText(Path.Combine(evidence, $"controls-{game.Id}.json"), JsonSerializer.Serialize(tabReports));
    }

    private static async Task ExerciseRepairAsync(GameProfile game, List<string> passed, CancellationToken ct)
    {
        using var run = new DisposableWpfRun(seedInbox: false, profile: game, moved: true);
        var app = run.Launch();
        AutomationElement? FindRepairPrompt()
        {
            if (app.HasExited) throw new InvalidOperationException($"Startup exited with {app.ExitCode} before repair.");
            var roots = AutomationElement.RootElement.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ProcessIdProperty, app.Id));
            foreach (AutomationElement root in roots)
            {
                // Windows may expose an owned message box under the splash rather than at desktop level.
                var found = Find(root, element => element.Current.Name == "Game installation moved" &&
                    (element.Current.ControlType == ControlType.Window || element.Current.ClassName == "#32770"));
                if (found is not null) return found;
            }
            return null;
        }
        AutomationElement prompt;
        try
        {
            prompt = await WaitForElementAsync(FindRepairPrompt, UiTimeout, "moved game repair prompt", ct);
        }
        catch (TimeoutException)
        {
            var evidence = Environment.GetEnvironmentVariable("MHW_GAME_UI_EVIDENCE");
            if (!string.IsNullOrEmpty(evidence) && !app.HasExited)
            {
                var roots = AutomationElement.RootElement.FindAll(TreeScope.Children,
                    new PropertyCondition(AutomationElement.ProcessIdProperty, app.Id));
                var windows = roots.Cast<AutomationElement>().Take(8)
                    .Select(e => new { e.Current.Name, e.Current.ClassName, type = e.Current.ControlType.ProgrammaticName });
                File.WriteAllText(Path.Combine(evidence, $"windows-{game.Id}.json"), JsonSerializer.Serialize(windows));
            }
            throw;
        }
        passed.Add("Recognize unavailable registered executable");
        var yes = await WaitForElementAsync(() => FindButton(prompt, "Yes"), UiTimeout, "relink game", ct);
        var confirmation = Task.Run(() => Invoke(yes), ct);
        var picker = await WaitForElementAsync(() => FindFileDialog(app.Id), UiTimeout, "relink executable picker", ct);
        var executable = FindPickerField(picker, false)!;
        ((ValuePattern)executable.GetCurrentPattern(ValuePattern.Pattern)).SetValue(run.FirstGame.ExecutablePath);
        Invoke(await WaitForElementAsync(() => FindButton(picker, "Open", enabled: true),
            UiTimeout, "open replacement executable", ct));
        await confirmation.WaitAsync(UiTimeout, ct);
        var window = await WaitForMainWindowAsync(app, ct);
        await WaitForElementAsync(() => Find(window, e => e.Current.AutomationId == "ActiveGameSelector"),
            UiTimeout, "relinked game selector", ct);
        Assert.Equal(game.DisplayName, ReadActiveGame(window));
        var repaired = run.RegisteredGame();
        Assert.Equal(run.FirstGame.GameRoot, repaired.GameRoot);
        Assert.Equal(run.FirstGame.LiveModRoot, repaired.LiveModRoot);
        passed.Add("Relink executable and verify saved installation and mod directory");
    }

    private static async Task ExerciseWorkspaceLayoutAsync(AutomationElement window, DisposableWpfRun run,
        List<string> passed, CancellationToken ct)
    {
        AutomationElement? FindVisible(string controlName) => Find(window, element =>
            element.Current.Name == controlName && !element.Current.IsOffscreen);

        WorkspaceLayout? SavedLayout() => ManagerSettingsStore.Load(run.SettingsPath).Current.Workspace;

        var original = WorkspaceLayout.Normalize(SavedLayout());
        AutomationElement? FixtureRow()
        {
            var row = FindModToggle(window, "E2E Inbox Fixture");
            while (row is not null && row.Current.ControlType != ControlType.DataItem)
                row = TreeWalker.ControlViewWalker.GetParent(row);
            return row;
        }
        static SelectionItemPattern RowSelection(AutomationElement row) =>
            (SelectionItemPattern)row.GetCurrentPattern(SelectionItemPattern.Pattern);
        bool IsFixtureSelected() => FixtureRow() is { } row && RowSelection(row).Current.IsSelected;
        RowSelection(await WaitForElementAsync(FixtureRow, UiTimeout, "Mods workspace fixture", ct)).Select();
        var mods = await WaitForElementAsync(() => Find(window, element =>
            element.Current.AutomationId == "ModsTab" && element.Current.ControlType == ControlType.TabItem),
            UiTimeout, "Mods workspace tab", ct);
        var dashboard = await WaitForElementAsync(() => Find(window, element =>
            element.Current.AutomationId == "DashboardTab" && element.Current.ControlType == ControlType.TabItem),
            UiTimeout, "Dashboard workspace tab", ct);
        Assert.True(dashboard.Current.BoundingRectangle.Top < mods.Current.BoundingRectangle.Top);
        Assert.True(((SelectionItemPattern)mods.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected);

        dynamic keys = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        try
        {
            mods.SetFocus();
            Assert.True(System.Windows.Automation.Automation.Compare(mods, AutomationElement.FocusedElement));
            keys.SendKeys("^+{UP}");
            await WaitForAsync(() => mods.Current.BoundingRectangle.Top < dashboard.Current.BoundingRectangle.Top &&
                SavedLayout()?.NavigationOrder[0] == "ModsTab", UiTimeout, "keyboard tab reorder persisted", ct);
            passed.Add("Reorder workspace navigation with the keyboard and verify saved layout");

            var navigation = await WaitForElementAsync(() => FindVisible("Resize navigation pane"), UiTimeout,
                "navigation splitter", ct);
            navigation.SetFocus();
            Assert.True(System.Windows.Automation.Automation.Compare(navigation, AutomationElement.FocusedElement));
            keys.SendKeys("{RIGHT}");
            await WaitForAsync(() => SavedLayout()?.SidebarWidth > original.SidebarWidth, UiTimeout,
                "keyboard navigation resize persisted", ct);
            passed.Add("Resize workspace navigation with the keyboard and verify saved width");

            var tools = await WaitForElementAsync(() => FindVisible("Resize mod tools and library"), UiTimeout,
                "Mods tools splitter", ct);
            tools.SetFocus();
            Assert.True(System.Windows.Automation.Automation.Compare(tools, AutomationElement.FocusedElement));
            keys.SendKeys("{DOWN}");
            await WaitForAsync(() => SavedLayout()?.ModToolsHeight is not null, UiTimeout,
                "keyboard Mods tools resize persisted", ct);
            passed.Add("Resize Mods tools with the keyboard and verify saved height");

            var organization = await WaitForElementAsync(() => Find(window, element =>
                element.Current.Name == "Library organization and range selection" &&
                element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out _)), UiTimeout, "library options", ct);
            ((ExpandCollapsePattern)organization.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
            async Task DockDetailsAsync(WorkspaceDetailsDock dock, string label)
            {
                var selector = await WaitForElementAsync(() => Find(window, element =>
                    element.Current.Name == "Mod details position" && element.Current.ControlType == ControlType.ComboBox),
                    UiTimeout, "Mod details position", ct);
                selector.SetFocus();
                var list = (ExpandCollapsePattern)selector.GetCurrentPattern(ExpandCollapsePattern.Pattern);
                list.Expand();
                bool IsChoice(AutomationElement element) => element.Current.ControlType == ControlType.ListItem &&
                    element.Current.Name == label;
                var choice = await WaitForElementAsync(() => Find(selector, IsChoice) ?? Find(window, IsChoice),
                    UiTimeout, label, ct);
                ((SelectionItemPattern)choice.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                if (list.Current.ExpandCollapseState == ExpandCollapseState.Expanded) list.Collapse();
                await WaitForAsync(() =>
                {
                    var details = FindVisible("Selected mod details");
                    var library = FindVisible("Mod library");
                    return details is not null && library is not null && SavedLayout()?.ModDetailsDock == dock &&
                        (dock == WorkspaceDetailsDock.Right
                            ? details.Current.BoundingRectangle.Left > library.Current.BoundingRectangle.Left
                            : details.Current.BoundingRectangle.Left < library.Current.BoundingRectangle.Left);
                }, UiTimeout, label + " persisted and visible", ct);
                Assert.True(IsFixtureSelected());
            }
            await DockDetailsAsync(WorkspaceDetailsDock.Right, "Dock details right");
            var detailsSplitter = await WaitForElementAsync(() => FindVisible("Resize mod details pane"), UiTimeout,
                "mod details splitter", ct);
            detailsSplitter.SetFocus();
            Assert.True(System.Windows.Automation.Automation.Compare(detailsSplitter, AutomationElement.FocusedElement));
            keys.SendKeys("{RIGHT}");
            await WaitForAsync(() => SavedLayout()?.ModDetailsWidth < original.ModDetailsWidth, UiTimeout,
                "independent mod details width persisted", ct);
            await DockDetailsAsync(WorkspaceDetailsDock.Left, "Dock details left");
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject((object)keys); }

        Assert.True(((SelectionItemPattern)mods.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected);
        Invoke(await WaitForElementAsync(() => FindButton(window, "Reset workspace layout", enabled: true),
            UiTimeout, "Reset Layout", ct));
        await WaitForAsync(() => SavedLayout() is WorkspaceLayout saved &&
            saved.NavigationOrder.SequenceEqual(original.NavigationOrder) &&
            saved.SidebarWidth == original.SidebarWidth && saved.ModToolsHeight == original.ModToolsHeight &&
            saved.ModDetailsDock == original.ModDetailsDock && saved.ModDetailsWidth == original.ModDetailsWidth &&
            FindVisible("Selected mod details") is { } detailsBelow &&
            FindVisible("Mod library") is { } libraryAbove &&
            detailsBelow.Current.BoundingRectangle.Top >= libraryAbove.Current.BoundingRectangle.Bottom &&
            IsFixtureSelected() &&
            dashboard.Current.BoundingRectangle.Top < mods.Current.BoundingRectangle.Top,
            UiTimeout, "Reset Layout restores selected details below the library", ct);
        Assert.True(((SelectionItemPattern)mods.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected);
        Assert.Equal(run.ModBytes, await File.ReadAllBytesAsync(run.LiveModPath, ct));
        Assert.Single((await run.OpenCatalog().GetModsAsync(ct)).Where(mod => mod.Enabled),
            mod => mod.DisplayName == "E2E Inbox Fixture");
        passed.Add("Reorder and resize the workspace with the keyboard, reset the layout, and preserve the active Mods deployment");
        passed.Add("Re-dock and independently resize mod details without changing the selected mod or deployment");
    }

    private static async Task ExerciseGameWindowAsync(GameProfile game, List<string> passed, CancellationToken ct)
    {
        using var run = new DisposableWpfRun(seedInbox: false, profile: game);
        SeedProfileInventoryEvidence(run);
        var archiveHash = SHA256.HashData(File.ReadAllBytes(run.ArchivePath));
        var app = run.Launch();
        var window = await WaitForMainWindowAsync(app, ct);
        await WaitForElementAsync(() => Find(window, e => e.Current.AutomationId == "ActiveGameSelector"),
            UiTimeout, "active game selector", ct);
        await WaitForAsync(() => ReadActiveGame(window) == game.DisplayName, UiTimeout, "active profile " + game.Id, ct);
        passed.Add("Open registered profile");

        await SelectModsTabAsync(window, ct);
        var externalName = game.SteamAppId is not null ? "新皮肤 Workshop fixture" :
            game.AdapterId == "bepinex" ? "Example plugin" : null;
        if (externalName is not null)
        {
            var grid = await WaitForElementAsync(() => Find(window, e => e.Current.ControlType == ControlType.DataGrid &&
                e.Current.Name == "Mod library"), UiTimeout, "discovered library", ct);
            var title = await WaitForElementAsync(() => Find(grid, e => e.Current.Name == externalName),
                UiTimeout, "external mod visible on Mods", ct);
            var row = title;
            while (row is not null && row.Current.ControlType != ControlType.DataItem)
                row = TreeWalker.ControlViewWalker.GetParent(row);
            Assert.NotNull(row);
            Assert.Null(Find(row, e => e.Current.ControlType == ControlType.CheckBox));
            Assert.False(FindButton(window, "Select all visible mods")!.Current.IsEnabled);
            passed.Add("Discover externally owned mod without a deployment toggle");
        }
        run.CopyToInbox(run.ArchivePath);
        const string name = "E2E Inbox Fixture";
        var toggle = await WaitForElementAsync(() => FindModToggle(window, name), UiTimeout, "Inbox mod in Mods", ct);
        await WaitForAsync(()=>File.Exists(run.LiveModPath)&&File.ReadAllBytes(run.LiveModPath).SequenceEqual(run.ModBytes), UiTimeout,"Inbox data automatically installed under this game",ct);
        Assert.Null(FindModToggle(window, "E2E Inbox"));
        passed.Add("Discover Inbox archive in Mods");
        if (game.IsMonsterHunterWorld)
            await ExerciseWorkspaceLayoutAsync(window, run, passed, ct);

        // Use the current native field for each edit; a UIA pattern obtained
        // before a library refresh is not proof that a later input reached WPF.
        AutomationElement? CurrentSearch() => window.FindFirst(TreeScope.Descendants,
            new AndCondition(new PropertyCondition(AutomationElement.AutomationIdProperty, "ModSearchBox"),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)));

        AutomationElement? CurrentPackage() => FindModToggle(window, name);

        bool SearchEquals(string expected)
        {
            var field = CurrentSearch();
            return field is not null && field.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)
                && pattern is ValuePattern value && StringComparer.Ordinal.Equals(value.Current.Value, expected);
        }

        bool EmptyViewVisible()
        {
            var empty = window.FindFirst(TreeScope.Descendants,
                new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                    new PropertyCondition(AutomationElement.NameProperty, "No mods match this view")));
            return empty is not null && !empty.Current.IsOffscreen;
        }

        async Task TypeSearchAsync(string text)
        {
            var field = await WaitForElementAsync(CurrentSearch, UiTimeout, "current Mods search field", ct);
            // Do not press Enter: this scenario tests live debounced filtering,
            // not the explicit SubmitModSearch command.
            await TypeNativePathAsync(field, text, app.Id, ct, submit: false);
            await WaitForAsync(() => SearchEquals(text), UiTimeout, "current search contains typed text", ct);
        }

        const string absent = "absent_fixture_74812";
        await TypeSearchAsync(absent);
        // An unavailable or virtualized checkbox is not enough to establish
        // exclusion. Require the actual empty-library overlay as positive proof.
        await WaitForAsync(() => SearchEquals(absent) && EmptyViewVisible() && CurrentPackage() is null,
            UiTimeout, "filter excludes package and shows empty library", ct);
        passed.Add("Search excludes package with visible empty state");

        const string present = "Inbox Fixture";
        await TypeSearchAsync(present);
        toggle = await WaitForElementAsync(() =>
        {
            if (!SearchEquals(present) || EmptyViewVisible()) return null;
            var package = CurrentPackage();
            return package is not null && !package.Current.IsOffscreen ? package : null;
        }, UiTimeout, "filter returns package in current library", ct);
        Assert.True(toggle.Current.IsEnabled);
        passed.Add("Filter mod list");

        async Task Filter(string label, bool visible)
        {
            var filter = await WaitForElementAsync(() => Find(window, e => e.Current.ControlType == ControlType.Button &&
                e.Current.Name.StartsWith(label + " (", StringComparison.Ordinal)), UiTimeout, label + " filter", ct);
            Invoke(filter);
            await WaitForAsync(() => (FindModToggle(window, name) is not null) == visible,
                UiTimeout, label + " filters the staged package", ct);
        }
        foreach (var label in new[] { "Review families", "Updates", "Problems", "Needs check", "Not used" })
        {
            await Filter(label, false);
            await Filter("All", true);
        }
        await Filter("Updates", false);
        await Filter("Enabled", true);
        await Filter("Disabled", false);
        await Filter("Updates", false);
        await Filter("Pending", false);
        await Filter("All", true);
        passed.Add("All nine mod filters show or exclude the known installed package");

        async Task Click(string label) => Invoke(await WaitForElementAsync(() => FindButton(window, label, enabled: true),
            UiTimeout, label, ct));
        passed.Add("Automatic discovery applied exact game bytes");
        toggle=await WaitForElementAsync(()=>FindModToggle(window,name),UiTimeout,"installed mod",ct);
        ((TogglePattern)toggle.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        Assert.True(File.Exists(run.LiveModPath), "Staging a disable must preserve the applied payload.");
        await Filter("Pending", true);
        await Filter("Disabled", false);
        await Filter("Enabled", true);
        await Filter("All", true);
        await Click("Apply Mod Changes");
        await WaitForAsync(()=>!File.Exists(run.LiveModPath),UiTimeout,"explicit disable removed managed payload",ct);
        await Filter("Disabled", true);
        await Filter("Enabled", false);
        await Filter("All", true);
        passed.Add("Staging does not deploy; explicit Apply updates files and applied-status filters");
        await Click("Undo Last Applied Change");
        await WaitForAsync(()=>File.Exists(run.LiveModPath)&&File.ReadAllBytes(run.LiveModPath).SequenceEqual(run.ModBytes),UiTimeout,"Undo restored the explicit switch",ct);
        passed.Add("Undo deployment");
        if (game.SteamAppId is not null) Assert.Equal(run.ModBytes, File.ReadAllBytes(run.WorkshopPayload));
        Assert.Equal(archiveHash, SHA256.HashData(File.ReadAllBytes(run.ArchivePath)));
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));
        Assert.False(File.Exists(Path.Combine(run.SecondGame.LiveModRoot, Path.GetFileName(run.LiveModPath))));
        passed.Add("Preserve source, unmanaged file and other game");

        await ExerciseProfileActionsAsync(game, run, window, passed, ct);
        await InspectGameTabsAsync(game, window, ct);
        passed.Add("Open each main tab and inspect accessible controls");
        var dashboard = await WaitForElementAsync(() => Find(window, e => e.Current.ControlType == ControlType.TabItem &&
            e.Current.Name == "Dashboard"), UiTimeout, "Dashboard launch status", ct);
        ((SelectionItemPattern)dashboard.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        await ExerciseWatchedFolderPickerAsync(run, window, passed, ct);
        // The monitored-folder workflow can finish persisting its setting while
        // a foreground operation is still unwinding. Invoke Launch once from
        // the idle UI rather than racing the operation gate behind the overlay.
        Invoke(await WaitForElementAsync(() =>
        {
            if (!window.Current.IsEnabled || Find(window, element =>
                element.Current.Name == "Current operation phase" && !element.Current.IsOffscreen) is not null)
                return null;
            return Find(window, element => element.Current.ControlType == ControlType.Button &&
                element.Current.Name == "Launch Game" && element.Current.IsEnabled && !element.Current.IsOffscreen);
        }, UiTimeout, "visible launch control after monitored-folder work", ct));
        try
        {
            await WaitForAsync(() => File.Exists(run.LaunchReceipt) && File.ReadAllLines(run.LaunchReceipt).Length == 3,
                UiTimeout, "fixture game launch receipt", ct);
        }
        catch (TimeoutException error)
        {
            var feedback = Find(window, element => element.Current.AutomationId == "LastLaunchResult" &&
                !element.Current.IsOffscreen)?.Current.Name;
            throw new TimeoutException(error.Message + "; Manager last launch status: " +
                (string.IsNullOrWhiteSpace(feedback) ? "unavailable" : feedback), error);
        }
        var launched = File.ReadAllLines(run.LaunchReceipt);
        Assert.True(PathRules.Comparer.Equals(run.FirstGame.ExecutablePath, launched[0]), "Unexpected game executable.");
        Assert.True(PathRules.Comparer.Equals(run.FirstGame.GameRoot, launched[1]), "Unexpected working directory.");
        using var process = System.Diagnostics.Process.GetProcessById(int.Parse(launched[2], System.Globalization.CultureInfo.InvariantCulture));
        try
        {
            // The launch journal also survives a subsequent status message or tab change.
            var connectionString = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(Path.GetDirectoryName(run.SettingsPath)!, "manager.db"),
                Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString();
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
            connection.Open();
            using var verifiedLaunch = connection.CreateCommand();
            verifiedLaunch.CommandText = "SELECT COUNT(*) FROM launch_history WHERE success=1 AND startup_survived=1";
            await WaitForAsync(() => (long)verifiedLaunch.ExecuteScalar()! == 1,
                UiTimeout, "committed successful observed launch for this profile", ct);

            // A successful real fixture process and its recovery baseline must
            // describe the same observed mod state and game build.
            using var knownGood = connection.CreateCommand();
            knownGood.CommandText = "SELECT value FROM settings WHERE key='automation:last-known-good'";
            await WaitForAsync(() => knownGood.ExecuteScalar() is string { Length: > 0 },
                UiTimeout, "committed last-known-good recovery baseline", ct);
            using var known = JsonDocument.Parse(Assert.IsType<string>(knownGood.ExecuteScalar()));
            using var observed = connection.CreateCommand();
            observed.CommandText = "SELECT state_json,game_build_sha256,ended_at FROM launch_history WHERE mode='Modded' AND success=1 AND startup_survived=1";
            using (var reader = observed.ExecuteReader())
            {
                Assert.True(reader.Read());
                using var launchState = JsonDocument.Parse(reader.GetString(0));
                Assert.True(JsonElement.DeepEquals(launchState.RootElement, known.RootElement.GetProperty("mods")));
                var observedBuild = reader.IsDBNull(1) ? null : reader.GetString(1);
                var knownBuild = known.RootElement.TryGetProperty("gameBuildSha256", out var build) ? build.GetString() : null;
                Assert.Equal(observedBuild, knownBuild);
                Assert.Equal(DateTimeOffset.Parse(reader.GetString(2), System.Globalization.CultureInfo.InvariantCulture),
                    known.RootElement.GetProperty("recordedAt").GetDateTimeOffset());
                Assert.False(reader.Read());
            }
            var snapshotRoot = known.RootElement.GetProperty("snapshotRoot").GetString();
            Assert.False(string.IsNullOrWhiteSpace(snapshotRoot));
            using var backup = connection.CreateCommand();
            backup.CommandText = "SELECT COUNT(*) FROM save_snapshots WHERE reason='pre-launch' AND success=1 AND root_path=$root";
            backup.Parameters.AddWithValue("$root", snapshotRoot);
            Assert.Equal(1L, Assert.IsType<long>(backup.ExecuteScalar()));
            Assert.True(File.Exists(Path.Combine(snapshotRoot!, "snapshot.json")));
        }
        finally
        {
            File.WriteAllText(run.LaunchReceipt + ".done", "");
        }
        await process.WaitForExitAsync(ct);
        passed.Add("Launch registered fixture and verify process path and startup");
        if (game.IsMonsterHunterWorld)
        {
            // Keep the same Manager process and profile alive across three
            // distinct fixture launches; do not reuse a stale launch receipt.
            for (var expected = 2; expected <= 3; expected++)
            {
                File.Delete(run.LaunchReceipt);
                File.Delete(run.LaunchReceipt + ".done");
                await Click("Launch Game");
                try
                {
                    await WaitForAsync(() => File.Exists(run.LaunchReceipt) && File.ReadAllLines(run.LaunchReceipt).Length == 3,
                        UiTimeout, "fresh repeated fixture launch", ct);
                    var nextLaunch = File.ReadAllLines(run.LaunchReceipt);
                    Assert.True(PathRules.Comparer.Equals(run.FirstGame.ExecutablePath, nextLaunch[0]));
                    Assert.True(PathRules.Comparer.Equals(run.FirstGame.GameRoot, nextLaunch[1]));
                    using var nextProcess = System.Diagnostics.Process.GetProcessById(int.Parse(nextLaunch[2], System.Globalization.CultureInfo.InvariantCulture));
                    var catalog = run.OpenCatalog();
                    await using var connection = await catalog.OpenAsync(ct);
                    await using var successful = connection.CreateCommand();
                    successful.CommandText = "SELECT COUNT(*) FROM launch_history WHERE mode='Modded' AND success=1 AND startup_survived=1";
                    await WaitForAsync(() => (long)successful.ExecuteScalar()! == expected,
                        UiTimeout, "committed repeated successful launch", ct);
                    File.WriteAllText(run.LaunchReceipt + ".done", "");
                    await nextProcess.WaitForExitAsync(ct);
                }
                finally { File.WriteAllText(run.LaunchReceipt + ".done", ""); }
            }
            passed.Add("Three consecutive launches and exits in one Manager session");
        }

        // A saved enable that has never been applied must survive vanilla play as a
        // choice, without being silently deployed when the game exits.
        var db = run.OpenCatalog();
        try
        {
            var waiting = Assert.Single(await db.GetModsAsync(ct), item => item.DisplayName == "Independent Verification");
            Assert.False(waiting.Enabled);
            var waitingPath = Path.Combine(Path.GetDirectoryName(run.LiveModPath)!, "independent-" + Path.GetFileName(run.LiveModPath));
            Assert.False(File.Exists(waitingPath));
            await db.SetEnabledAndPriorityAsync(new Dictionary<string, (bool, int)> { [waiting.Id] = (true, waiting.Priority) }, ct);
            File.Delete(run.LaunchReceipt);
            File.Delete(run.LaunchReceipt + ".done");
            await Click("Launch Without Mods");
            try
            {
                await WaitForAsync(() => File.Exists(run.LaunchReceipt) && File.ReadAllLines(run.LaunchReceipt).Length == 3,
                    UiTimeout, "vanilla game launched", ct);
                Assert.Equal(run.FirstGame.ExecutablePath, File.ReadAllLines(run.LaunchReceipt)[0], ignoreCase: true);
                Assert.False(File.Exists(run.LiveModPath));
                Assert.False(File.Exists(waitingPath));
                Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));
            }
            finally { File.WriteAllText(run.LaunchReceipt + ".done", ""); }
            await WaitForAsync(() => File.Exists(run.LiveModPath) && File.ReadAllBytes(run.LiveModPath).SequenceEqual(run.ModBytes),
                UiTimeout, "previously applied payload restored after vanilla exit", ct);
            await using var readback = await db.OpenAsync(ct);
            await using var committed = readback.CreateCommand();
            committed.CommandText = "SELECT COUNT(*) FROM operations WHERE state='Committed' AND description='Restore after safe mode'";
            await WaitForAsync(() => (long)committed.ExecuteScalar()! == 1, UiTimeout, "vanilla restore committed", ct);
            Assert.False(File.Exists(waitingPath));
            Assert.True(Assert.Single(await db.GetModsAsync(ct), item => item.Id == waiting.Id).Enabled);
            Assert.Equal(archiveHash, SHA256.HashData(File.ReadAllBytes(run.ArchivePath)));
            passed.Add("Launch Without Mods removes the deployed payload for play and restores only the prior deployment");
        }
        finally
        {
            await using var connection = await db.OpenAsync(CancellationToken.None);
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
        }
        await ExerciseAddGameAsync(run, window, passed, ct);
    }

    private static async Task ExerciseWatchedFolderPickerAsync(DisposableWpfRun run, AutomationElement window,
        List<string> passed, CancellationToken ct)
    {
        var parent = Path.Combine(Path.GetDirectoryName(run.ManagerHome)!, "watch sources");
        var target = Directory.CreateDirectory(Path.Combine(parent, "watch-" + Guid.NewGuid().ToString("N")));
        var keep = Path.Combine(target.FullName, "keep.txt");
        File.WriteAllText(keep, "owned fixture");
        var fieldName = "Add automatic mod sorting folder";
        var add = await WaitForElementAsync(() => FindButton(window, fieldName, enabled: true), UiTimeout, fieldName, ct);
        var opening = Task.Run(() => Invoke(add), ct);
        var picker = await WaitForElementAsync(() => FindFileDialog(window.Current.ProcessId, folder: true),
            UiTimeout, "watched folder picker", ct);
        var filename = await WaitForElementAsync(() => FindPickerField(picker, true), UiTimeout, "folder name", ct);
        filename.SetFocus();
        // A filename edit can show a path while the shell still has Documents selected.
        // Navigate via the native address bar and select the unique fixture item itself.
        dynamic keys = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        try
        {
            Assert.Equal(window.Current.ProcessId, AutomationElement.FocusedElement.Current.ProcessId);
            keys.SendKeys("^l");
            var address = await WaitForElementAsync(() =>
            {
                var focused = AutomationElement.FocusedElement;
                return focused.Current.ProcessId == window.Current.ProcessId &&
                    focused.Current.ControlType == ControlType.Edit && !System.Windows.Automation.Automation.Compare(focused, filename)
                    ? focused : null;
            }, UiTimeout, "native folder address field", ct);
            await TypeNativePathAsync(address, parent, window.Current.ProcessId, ct);
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject((object)keys); }
        var choice = await WaitForElementAsync(() => Find(picker, e => e.Current.Name == target.Name &&
            e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _)), UiTimeout, "unique watched folder in picker", ct);
        ((SelectionItemPattern)choice.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        Invoke(await WaitForElementAsync(() => FindButton(picker, "Select Folder", enabled: true),
            UiTimeout, "confirm selected watched folder", ct));
        await opening.WaitAsync(UiTimeout, ct);
        var state = Path.Combine(run.ManagerHome, "State", "mod-intake-folders.json");
        bool Watching()
        {
            if (!File.Exists(state)) return false;
            using var reader = new FileStream(state, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return (JsonSerializer.Deserialize<string[]>(reader) ?? []).Contains(target.FullName, StringComparer.OrdinalIgnoreCase);
        }
        await WaitForAsync(Watching, UiTimeout, "persisted selected watched folder", ct);
        if (run.FirstGame.IsMonsterHunterWorld)
        {
            await WaitForElementAsync(() => FindButton(window, fieldName, enabled: true), UiTimeout, "initial watch scan finished", ct);
            // Allow the initial four-second event debounce to finish before replacing the watched root.
            await Task.Delay(TimeSpan.FromSeconds(6), ct);
            var replacement = Directory.CreateDirectory(Path.Combine(parent, "replacement"));
            replacement.CreationTimeUtc = DateTime.UtcNow.AddDays(-2);
            var archiveName = "MHW Reconnect Fixture.zip";
            var archive = Path.Combine(replacement.FullName, archiveName);
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            using (var payload = zip.CreateEntry("nativePC/pl/fixture-reconnect.bin").Open())
                payload.Write(run.ModBytes);
            var hash = SHA256.HashData(File.ReadAllBytes(archive));
            File.Copy(keep, Path.Combine(replacement.FullName, "keep.txt"));
            var detached = Path.Combine(parent, "detached");
            Directory.Move(target.FullName, detached);
            Directory.Move(replacement.FullName, target.FullName);
            await SelectModsTabAsync(window, ct);
            var installed = Path.Combine(run.FirstGame.LiveModRoot, "pl", "fixture-reconnect.bin");
            await WaitForAsync(() => FindModToggle(window, "MHW Reconnect Fixture") is { } mod &&
                ((TogglePattern)mod.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState == ToggleState.On &&
                File.Exists(installed) && File.ReadAllBytes(installed).SequenceEqual(run.ModBytes),
                UiTimeout, "reconnected folder automatically installs the verified game payload", ct);
            var recovered = Path.Combine(target.FullName, GameModIntakeService.ProcessedSourceFolder);
            Assert.False(File.Exists(Path.Combine(target.FullName, archiveName)));
            Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(Assert.Single(
                Directory.EnumerateFiles(recovered, archiveName, SearchOption.AllDirectories)))));
            Assert.Equal("owned fixture", File.ReadAllText(Path.Combine(detached, "keep.txt")));
            var dashboard = await WaitForElementAsync(() => Find(window, item =>
                item.Current.ControlType == ControlType.TabItem && item.Current.Name == "Dashboard"), UiTimeout, "Dashboard", ct);
            ((SelectionItemPattern)dashboard.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            passed.Add("Automatically import a package deposited while a watched folder was disconnected and move the verified original into recoverable storage");
        }
        Invoke(await WaitForElementAsync(() => FindButton(window, "Stop monitoring selected mod folder without deleting data",
            enabled: true), UiTimeout, "remove watched fixture", ct));
        await WaitForAsync(() => !Watching(), UiTimeout, "remove folder from monitoring", ct);
        Assert.Equal("owned fixture", File.ReadAllText(keep));
        passed.Add("Select the watched folder through the native chooser, verify its saved path and remove it without deleting the source");
    }
}
