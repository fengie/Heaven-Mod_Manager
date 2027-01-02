using System.Windows.Automation;
using System.Text.Json;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed partial class InstalledWpfModLifecycleE2ETests
{
    private static void SeedProfileInventoryEvidence(DisposableWpfRun run)
    {
        foreach (var fixture in new[] { run.FirstGame, run.SecondGame })
        {
            var folder = Directory.CreateDirectory(Path.Combine(fixture.GameRoot, "Mods", "inventory-test"));
            File.WriteAllText(Path.Combine(folder.FullName, "mod.json"), "{}");
        }
    }

    private static async Task ExerciseProfileActionsAsync(GameProfile game, DisposableWpfRun run, AutomationElement window,
        List<string> passed, CancellationToken ct)
    {
        async Task SelectTab(string name)
        {
            var tab = await WaitForElementAsync(() => Find(window, item => item.Current.ControlType == ControlType.TabItem &&
                item.Current.Name == name), UiTimeout, name + " tab", ct);
            ((SelectionItemPattern)tab.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        }

        async Task<AutomationElement> Button(string name) => await WaitForElementAsync(
            () => FindButton(window, name, enabled: true), UiTimeout, name, ct);

        async Task<AutomationElement> Grid(string name) => await WaitForElementAsync(() => Find(window, item =>
            item.Current.ControlType == ControlType.DataGrid && item.Current.Name == name), UiTimeout, name, ct);

        const string fixtureMod = "E2E Inbox Fixture";
        var profile = "Verified setup " + game.Id;
        await SelectTab("Profiles");
        var field = await WaitForElementAsync(() => Find(window, item => item.Current.ControlType == ControlType.Edit &&
            item.Current.Name == "New profile name"), UiTimeout, "new profile name field", ct);
        field.SetFocus();
        ((ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern)).SetValue(profile);
        var save = await Button("Save Current Setup");
        save.SetFocus(); // The name binding commits when the edit field loses focus.
        Invoke(save);

        var profiles = await Grid("Saved profiles");
        await WaitForElementAsync(() => Find(profiles, item => item.Current.Name == profile), UiTimeout,
            "saved profile " + game.Id, ct);
        passed.Add("Save active mod setup as a named profile");

        await SelectModsTabAsync(window, ct);
        var mod = await WaitForElementAsync(() => FindModToggle(window, fixtureMod), UiTimeout, "applied mod", ct);
        var toggle = (TogglePattern)mod.GetCurrentPattern(TogglePattern.Pattern);
        Assert.Equal(ToggleState.On, toggle.Current.ToggleState);
        toggle.Toggle();
        await WaitForAsync(() => toggle.Current.ToggleState == ToggleState.Off, UiTimeout, "staged mod disable", ct);
        Assert.True(File.Exists(run.LiveModPath), "Staged profile edit must not deploy.");
        Invoke(await Button("Apply Mod Changes"));
        await WaitForAsync(() => !File.Exists(run.LiveModPath), UiTimeout, "explicit disable applied", ct);

        // A second writer changes the disposable catalog while Profiles is hidden.
        // Returning to the page must discover the new row without any repair command.
        var externalProfile = "Imported setup " + game.Id;
        await new MhwModManager.Storage.ProfileRepository(run.OpenCatalog()).SaveCurrentAsync(externalProfile, ct);
        await SelectTab("Profiles");
        var revisitedProfiles = await Grid("Saved profiles");
        await WaitForElementAsync(() => Find(revisitedProfiles, item => item.Current.Name == externalProfile),
            UiTimeout, "profile saved while page was hidden", ct);
        AutomationElement? SavedRow()
        {
            var current = Find(window, item => item.Current.ControlType == ControlType.DataGrid &&
                item.Current.Name == "Saved profiles");
            if (current is null) return null;
            return current.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem),
                new PropertyCondition(AutomationElement.NameProperty, profile))) ??
                Find(current, item => item.Current.ControlType == ControlType.DataItem &&
                    Find(item, cell => cell.Current.Name == profile) is not null);
        }
        var row = await WaitForElementAsync(SavedRow, UiTimeout, "named saved profile", ct);
        ((SelectionItemPattern)row.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        await SelectTab("History");
        await SelectTab("Profiles");
        await WaitForAsync(() => SavedRow() is { } saved &&
            ((SelectionItemPattern)saved.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected,
            UiTimeout, "refresh preserves selected saved profile", ct);
        Invoke(await Button("Use Selected Profile"));
        await SelectModsTabAsync(window, ct);
        await WaitForAsync(() => FindModToggle(window, fixtureMod) is { } current &&
            ((TogglePattern)current.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState == ToggleState.On,
            UiTimeout, "saved profile restores the staged enabled choice", ct);
        Assert.False(File.Exists(run.LiveModPath), "Using a profile only stages its choices.");
        Invoke(await Button("Apply Mod Changes"));
        await WaitForAsync(() => File.Exists(run.LiveModPath), UiTimeout, "explicit profile application", ct);
        passed.Add("Refresh and use saved profile, then explicitly apply its selection");

        await SelectTab("History");
        var history = await Grid("Recent activity");
        await WaitForElementAsync(() => Find(history, item => item.Current.ControlType == ControlType.DataItem &&
            Find(item, cell => cell.Current.Name.Contains("staged mod-state change", StringComparison.Ordinal)) is not null &&
            Find(item, cell => cell.Current.Name == "Committed") is not null), UiTimeout, "committed deployment in history", ct);
        passed.Add("Refresh History and verify the committed deployment");
        Invoke(await Button("Create Support Bundle"));
        var supportDir = Path.Combine(run.ManagerHome, "Support Bundles");
        await WaitForAsync(() =>
        {
            if (!Directory.Exists(supportDir)) return false;
            var zip = Directory.GetFiles(supportDir, "*.zip").SingleOrDefault();
            if (zip is null) return false;
            try
            {
                using var bundle = System.IO.Compression.ZipFile.OpenRead(zip);
                var manifest = bundle.GetEntry("manifest-summary.json");
                if (manifest is null) return false;
                using var stream = manifest.Open();
                using var summary = JsonDocument.Parse(stream);
                return summary.RootElement.ToString().Contains(Path.GetFileName(run.LiveModPath), StringComparison.OrdinalIgnoreCase)
                    && bundle.GetEntry("settings-redacted.json") is not null;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { return false; }
        }, UiTimeout, "support bundle contains this game's deployed file and redacted settings", ct);
        passed.Add("Create support bundle with this profile's manifest");
        Invoke(await Button("Collect Diagnostics"));
        // Start observing at launch. Unrelated UI work can outlast the entire capture
        // deadline, even when the correct process was recorded almost immediately.
        var managerPid = window.Current.ProcessId;
        var captures = Path.Combine(run.ManagerHome, "diagnostics");
        var capture = WaitForAsync(() =>
        {
            if (!Directory.Exists(captures)) return false;
            var meta = Directory.EnumerateFiles(captures, "capture.json", SearchOption.AllDirectories).SingleOrDefault();
            if (meta is null) return false;
            var details = Path.Combine(Path.GetDirectoryName(meta)!, "process.json");
            if (!File.Exists(details)) return false;
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(meta));
                using var process = JsonDocument.Parse(File.ReadAllText(details));
                return json.RootElement.GetProperty("processId").GetInt32() == managerPid &&
                    process.RootElement.GetProperty("Id").GetInt32() == managerPid;
            }
            catch (Exception ex) when (ex is IOException or JsonException) { return false; }
        }, UiTimeout, "packaged diagnostics script captured this Manager process", ct);

        await Task.WhenAll(ExerciseRemainingActionsAsync(), capture);
        passed.Add("Collect diagnostics for the running Manager process");

        async Task ExerciseRemainingActionsAsync()
        {
            await SelectTab("Settings");
            var packageDirectory = Environment.GetEnvironmentVariable("MHW_WPF_E2E_PACKAGE_DIR")!;
            Assert.False(MhwModManager.Updater.UpdateClientService.CanSelfUpdate(packageDirectory));
            foreach (var (label, key) in new[] { ("Interface animations", "uiAnimationsEnabled"),
                ("Remember last tab", "rememberLastTab"), ("Confirm before apply", "confirmBeforeApply"),
                ("Confirm before discard", "confirmBeforeDiscardStaged"), ("Background metadata refresh", "backgroundMetadataRefreshEnabled"),
                ("Automatic program updates", "autoUpdateEnabled"), ("Automatically enable discovered mods", "autoEnableDiscoveredMods") })
            {
                var box = await WaitForElementAsync(() => Find(window, item => item.Current.ControlType == ControlType.CheckBox &&
                    item.Current.Name == label), UiTimeout, label, ct);
                var pattern = (TogglePattern)box.GetCurrentPattern(TogglePattern.Pattern);
                bool Saved()
                {
                    using var settings = JsonDocument.Parse(File.ReadAllBytes(run.SettingsPath));
                    return settings.RootElement.GetProperty(key).GetBoolean();
                }
                var before = Saved();
                Assert.Equal(before, pattern.Current.ToggleState == ToggleState.On);
                pattern.Toggle();
                await WaitForAsync(() => Saved() != before && (pattern.Current.ToggleState == ToggleState.On) != before,
                    UiTimeout, label + " persisted", ct);
                pattern.Toggle();
                await WaitForAsync(() => Saved() == before && (pattern.Current.ToggleState == ToggleState.On) == before,
                    UiTimeout, label + " restored", ct);
                passed.Add("Persist and restore " + label);
            }
            await WaitForElementAsync(() => Find(window, e => e.Current.ControlType == ControlType.Text &&
                e.Current.Name.StartsWith("Storage totals refreshed", StringComparison.Ordinal)), UiTimeout, "storage measurement", ct);
            passed.Add("Measure manager storage");
            Assert.Equal(run.ModBytes, File.ReadAllBytes(run.LiveModPath));

            await SelectTab("Installed files");
            var filter = await WaitForElementAsync(() => Find(window, item => item.Current.ControlType == ControlType.Edit &&
                item.Current.AutomationId == "LocalModSearch"), UiTimeout, "installed file inventory filter", ct);
            var inventoryQuery = (ValuePattern)filter.GetCurrentPattern(ValuePattern.Pattern);
            var inventory = await WaitForElementAsync(() => Find(window, item => item.Current.ControlType == ControlType.DataGrid &&
                Find(item, header => header.Current.ControlType == ControlType.HeaderItem && header.Current.Name == "Evidence") is not null),
                UiTimeout, "installed files evidence grid", ct);
            var firstEvidence = Path.Combine(run.FirstGame.GameRoot, "Mods", "inventory-test", "mod.json");
            var secondEvidence = Path.Combine(run.SecondGame.GameRoot, "Mods", "inventory-test", "mod.json");
            foreach (var (expected, excluded) in new[] { (firstEvidence, secondEvidence), (secondEvidence, firstEvidence) })
            {
                inventoryQuery.SetValue(expected);
                await WaitForAsync(() => Find(inventory, cell => cell.Current.Name == expected) is not null &&
                    Find(inventory, cell => cell.Current.Name == excluded) is null, UiTimeout, "inventory path filtering", ct);
            }
            inventoryQuery.SetValue("");
            passed.Add("Filter installed file evidence across both registered game folders");

            await SelectTab(game.SupportsSemanticCoverage ? "Outfits" : "Coverage");
            if (game.SupportsSemanticCoverage)
            {
                var leather = await WaitForElementAsync(() => Find(window, item => item.Current.ControlType == ControlType.DataItem &&
                    Find(item, cell => cell.Current.Name == "Leather") is not null &&
                    Find(item, cell => cell.Current.Name == "pl001_0000") is not null),
                    UiTimeout, "indexed armor name and model ID in the same row", ct);
                Invoke(await WaitForElementAsync(() => FindButton(leather,"View outfits for Leather",enabled:true),UiTimeout,"Leather options",ct));
                await SelectTab("Details");
                await WaitForElementAsync(() => Find(window,item => item.Current.ControlType == ControlType.Text &&
                    item.Current.Name=="Winning pieces"),UiTimeout,"armor details",ct);
                await SelectTab("Outfit options");
                Invoke(await Button("Use outfit " + fixtureMod));
                await WaitForElementAsync(() => Find(window, item => item.Current.ControlType == ControlType.Text &&
                    item.Current.Name.Contains("Preferred outfit",StringComparison.Ordinal)),UiTimeout,"saved Leather outfit",ct);
                Assert.Equal(run.ModBytes,File.ReadAllBytes(run.LiveModPath));
                Invoke(await Button("Use normal load order"));
                await WaitForAsync(() => FindButton(window,"Use normal load order") is { Current.IsEnabled: false },UiTimeout,"cleared Leather preference",ct);
                passed.Add("Choose and clear the Leather outfit from Coverage and verify installed bytes");
            }
            else
            {
                await WaitForElementAsync(() => Find(window, item => item.Current.ControlType == ControlType.Text &&
                    item.Current.Name.StartsWith("Detailed game-specific coverage is not available", StringComparison.Ordinal)),
                    UiTimeout, "unsupported semantic coverage explanation", ct);
                Assert.Null(Find(window, item => item.Current.ControlType == ControlType.DataItem));
                Invoke(await Button("See shared files"));
                await Button("Why This Mod Wins");
                passed.Add("Open generic coverage and inspect shared files");
            }
            await ExerciseFilteredLibraryActionsAsync(run, window, passed, ct);
            await ExerciseWorkflowActionsAsync(run, window, passed, ct);
        }
    }

    // Only the pre-input acquisition is retryable. Re-resolve after SetFocus
    // because WPF can replace a recycled container while focus is moving.
    internal static bool TryAcquireCurrentFocus<T>(Func<T?> findReady, Func<T, bool> hasFocus, Action<T> focus)
        where T : class
    {
        try
        {
            var candidate = findReady();
            if (candidate is null) return false;
            if (!hasFocus(candidate)) focus(candidate);
            return findReady() is { } current && hasFocus(current);
        }
        catch (Exception ex) when (ex is ElementNotEnabledException || IsTransientAutomationQueryFailure(ex))
        {
            return false;
        }
    }

    private static async Task ExerciseFilteredLibraryActionsAsync(DisposableWpfRun run, AutomationElement window,
        List<string> passed, CancellationToken ct)
    {
        await SelectModsTabAsync(window, ct);
        const string primaryName = "E2E Inbox Fixture";
        const string alternateName = "Independent Verification";
        var originalArchiveHash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(run.ArchivePath));
        var archive = Path.Combine(Path.GetDirectoryName(run.ArchivePath)!, alternateName + ".zip");
        var alternateLive = Path.Combine(Path.GetDirectoryName(run.LiveModPath)!, "independent-" + Path.GetFileName(run.LiveModPath));
        var relative = Path.GetRelativePath(run.FirstGame.GameRoot, alternateLive).Replace(Path.DirectorySeparatorChar, '/');
        var payload = ProfilePackagePayload(alternateLive, [21, 41, 67, 101, 149]);
        using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
        using (var stream = zip.CreateEntry(relative).Open())
            stream.Write(payload);
        var alternateHash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(archive));
        run.CopyToInbox(archive);

        // File publication and the first visible checkbox can precede the end
        // of automatic discovery/rebinding. The blocking overlay prevents real
        // users from acting during that interval; do not bypass it with UIA Toggle.
        bool Busy()
        {
            var phase=window.FindFirst(TreeScope.Descendants,new AndCondition(
                new PropertyCondition(AutomationElement.NameProperty,"Current operation phase"),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text)));
            return phase is not null && !phase.Current.IsOffscreen;
        }
        AutomationElement? CurrentSearch()=>window.FindFirst(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty,"ModSearchBox"),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit)));
        AutomationElement? Package(string name)
        {
            var grid=window.FindFirst(TreeScope.Descendants,new AndCondition(
                new PropertyCondition(AutomationElement.NameProperty,"Mod library"),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.DataGrid)));
            return grid?.FindFirst(TreeScope.Descendants,new AndCondition(
                new PropertyCondition(AutomationElement.NameProperty,name),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.CheckBox)));
        }
        ToggleState? ReadToggle(string name)=>Package(name) is { } checkbox && !checkbox.Current.IsOffscreen
            ? ((TogglePattern)checkbox.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState : null;
        await WaitForAsync(()=>File.Exists(alternateLive) && File.ReadAllBytes(alternateLive).SequenceEqual(payload),
            UiTimeout,"second package automatically active",ct);
        var search=await WaitForElementAsync(()=>!Busy()?CurrentSearch():null,
            UiTimeout,"idle native search for independent package",ct);
        await TypeNativePathAsync(search,alternateName,window.Current.ProcessId,ct,submit:false);
        bool ExactSearch()=>CurrentSearch() is { } field &&
            ((ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern)).Current.Value==alternateName;
        AutomationElement? ReadyPackage()
        {
            if(Busy()||!ExactSearch()||Package(alternateName) is not { } checkbox||
                !checkbox.Current.IsEnabled||checkbox.Current.IsOffscreen||!checkbox.Current.IsKeyboardFocusable||
                ((TogglePattern)checkbox.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState!=ToggleState.On)return null;
            return checkbox;
        }
        bool HasCurrentFocus(AutomationElement current)
        {
            var focused=AutomationElement.FocusedElement;
            return focused is not null &&
                focused.Current.ProcessId==window.Current.ProcessId &&
                current.Current.HasKeyboardFocus &&
                focused.GetRuntimeId().SequenceEqual(current.GetRuntimeId());
        }
        bool FocusedOnCurrentPackage() => ReadyPackage() is { } current && HasCurrentFocus(current);
        await WaitForElementAsync(ReadyPackage,UiTimeout,"new package enabled in an idle current Mods library",ct);
        var focusAttempts=0;
        try
        {
            // Reacquire a current, idle, visible checkbox on every bounded
            // pre-input attempt. Focus is idempotent; activation is not.
            await WaitForAsync(() => TryAcquireCurrentFocus(ReadyPackage, HasCurrentFocus, element =>
            {
                focusAttempts++;
                element.SetFocus();
            }),UiTimeout,"focused current enabled independent package",ct);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException($"Independent package focus was not acquired before activation; attempts={focusAttempts}; no activation was sent.",ex);
        }
        // One native Space activation, never a retry/double toggle of uncertain effect.
        dynamic keys=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",throwOnError:true)!)!;
        try
        {
            Assert.True(FocusedOnCurrentPackage(),"Current independent package changed before native input.");
            keys.SendKeys(" ");
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject((object)keys); }
        await WaitForAsync(() => ReadToggle(alternateName) == ToggleState.Off,
            UiTimeout, "native keyboard stages disable", ct);
        Assert.Equal(payload, File.ReadAllBytes(alternateLive));
        Invoke(await WaitForElementAsync(() => FindButton(window, "Apply Mod Changes", enabled: true),
            UiTimeout, "explicit keyboard edit Apply", ct));
        try
        {
            await WaitForAsync(()=>ReadToggle(alternateName)==ToggleState.Off && !File.Exists(alternateLive),
                UiTimeout,"user disabled second package",ct);
        }
        catch (TimeoutException ex)
        {
            var visible=ReadToggle(alternateName)?.ToString() ?? "not-visible";
            var catalog=run.OpenCatalog();
            string persisted;
            try
            {
                var row=(await catalog.GetModsAsync(ct)).SingleOrDefault(mod=>mod.DisplayName==alternateName);
                persisted=row?.Enabled.ToString()??"missing";
            }
            finally
            {
                await using var connection=await catalog.OpenAsync(CancellationToken.None);
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
            }
            throw new TimeoutException(
                $"Second-package native disable did not converge: ui={visible}; live-file-present={File.Exists(alternateLive)}; catalog-enabled={persisted}; busy={Busy()}; search-matched={ExactSearch()}.",ex);
        }
        await WaitForAsync(() => ReadToggle(alternateName) == ToggleState.Off && ReadToggle(primaryName) is null,
            UiTimeout, "only independent disabled package visible", ct);
        passed.Add("Wait for active package checkbox and verify user disable persists in UI and game files");
        async Task<AutomationElement> Button(string label) => await WaitForElementAsync(
            () => FindButton(window, label, enabled: true), UiTimeout, label, ct);

        // Simulate a missing catalog index for the disposable disabled package without touching either source.
        var db = run.OpenCatalog();
        try
        {
            var mod = Assert.Single(await db.GetModsAsync(ct), item => item.DisplayName == alternateName);
            await db.ReplaceModFilesAsync(mod.Id, [], ct);
            Assert.DoesNotContain(await db.GetModFilesAsync(ct), row => row.ModId == mod.Id);
            Invoke(await Button("Rebuild index for 1 visible mod"));
            var wantHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(payload));
            await WaitForAsync(() => db.GetModFilesAsync(ct).GetAwaiter().GetResult().Any(row =>
                row.ModId == mod.Id && row.BlobSha256 == wantHash && row.Length == payload.Length &&
                Path.GetFileName(row.Path) == Path.GetFileName(alternateLive)),
                UiTimeout, "filtered reindex restores exact missing catalog payload", ct);
        }
        finally
        {
            await using var connection = await db.OpenAsync(CancellationToken.None);
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
        }
        Assert.False(File.Exists(alternateLive));
        passed.Add("Refresh one filtered package and rebuild its missing content index from original bytes");

        int pid = window.Current.ProcessId;
        var clearSearch = await WaitForElementAsync(() => !Busy() ? CurrentSearch() : null,
            UiTimeout, "idle native search before clearing independent package filter", ct);
        ((ValuePattern)clearSearch.GetCurrentPattern(ValuePattern.Pattern)).SetValue("");
        await WaitForAsync(() => CurrentSearch() is { } field &&
            ((ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern)).Current.Value == "" &&
            !Busy() && ReadToggle(primaryName) == ToggleState.On && ReadToggle(alternateName) == ToggleState.Off,
            UiTimeout, "both packages with independent choices", ct);
        Invoke(await Button("Select all visible mods"));
        await WaitForAsync(() => ReadToggle(primaryName) == ToggleState.On && ReadToggle(alternateName) == ToggleState.Off,
            UiTimeout, "bulk marking leaves both activation checkboxes unchanged", ct);
        Assert.True(File.Exists(run.LiveModPath));
        Assert.False(File.Exists(alternateLive));
        Invoke(await Button("Deselect all selected mods"));
        await WaitForAsync(() => ReadToggle(primaryName) == ToggleState.On && ReadToggle(alternateName) == ToggleState.Off,
            UiTimeout, "clearing marks leaves both activation checkboxes unchanged", ct);
        Assert.True(File.Exists(run.LiveModPath));
        Assert.False(File.Exists(alternateLive));

        // Marking and staging remain distinct from the only deployment action.
        async Task CheckDashboardAsync(string applied, string pending)
        {
            var tab = await WaitForElementAsync(() => Find(window, element =>
                element.Current.ControlType == ControlType.TabItem &&
                element.Current.AutomationId == "DashboardTab"), UiTimeout, "Dashboard tab", ct);
            ((SelectionItemPattern)tab.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            foreach (var expected in new[] { "Applied to game", applied, "Pending deployment", pending })
            {
                await WaitForElementAsync(() => Find(window, element =>
                    element.Current.ControlType == ControlType.Text && element.Current.Name.Trim() == expected),
                    UiTimeout, $"Dashboard text: {expected}", ct);
            }
            await SelectModsTabAsync(window, ct);
        }

        var alternateToggle = (TogglePattern)(await WaitForElementAsync(() => Package(alternateName), UiTimeout,
            "independent activation checkbox", ct)).GetCurrentPattern(TogglePattern.Pattern);
        alternateToggle.Toggle();
        Assert.False(File.Exists(alternateLive));
        Invoke(await Button("Select all visible mods"));
        Invoke(await Button("Stage enable selected"));
        await WaitForAsync(() => ReadToggle(primaryName) == ToggleState.On && ReadToggle(alternateName) == ToggleState.On,
            UiTimeout, "both packages staged on", ct);
        Assert.True(File.Exists(run.LiveModPath));
        Assert.False(File.Exists(alternateLive));
        await CheckDashboardAsync("1 mods enabled", "1 pending • 1 turning on • 0 turning off");
        Invoke(await Button("Apply Mod Changes"));
        await WaitForAsync(()=>File.Exists(run.LiveModPath)&&File.Exists(alternateLive)&&!Busy()&&
            FindButton(window,"Apply Mod Changes") is { } apply && !apply.Current.IsEnabled,
            UiTimeout,"explicit Apply commits additions and clears pending state",ct);
        await CheckDashboardAsync("2 mods enabled", "No pending activation changes");
        Invoke(await Button("Select all visible mods"));
        Invoke(await Button("Stage disable selected"));
        await WaitForAsync(() => ReadToggle(primaryName) == ToggleState.Off && ReadToggle(alternateName) == ToggleState.Off,
            UiTimeout, "both packages staged off", ct);
        Assert.True(File.Exists(run.LiveModPath) && File.Exists(alternateLive));
        await CheckDashboardAsync("2 mods enabled", "2 pending • 0 turning on • 2 turning off");
        Invoke(await Button("Apply Mod Changes"));
        await WaitForAsync(()=>!File.Exists(run.LiveModPath)&&!File.Exists(alternateLive)&&!Busy()&&
            FindButton(window,"Apply Mod Changes") is { } apply && !apply.Current.IsEnabled,
            UiTimeout,"explicit Apply commits removals and clears pending state",ct);
        await CheckDashboardAsync("0 mods enabled", "No pending activation changes");
        Assert.NotNull(await Button("Auto Select Mods"));
        Invoke(await Button("Undo Last Applied Change"));
        await WaitForAsync(()=>File.Exists(run.LiveModPath)&&File.Exists(alternateLive),UiTimeout,"Undo restored both installed mods",ct);
        passed.Add("Stage bulk changes, verify separate Dashboard applied and pending states, explicitly apply, then undo");

        const string toolsLabel = "Library organization and range selection";
        var tools = await WaitForElementAsync(() => Find(window, item => item.Current.Name == toolsLabel &&
            item.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out _)), UiTimeout, toolsLabel, ct);
        var expansion = (ExpandCollapsePattern)tools.GetCurrentPattern(ExpandCollapsePattern.Pattern);
        if (expansion.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) expansion.Expand();

        const string review = "Existing mod layouts — read-only preview";
        var inspect = await Button("Inspect nested mod package layouts without making changes");
        var inspectInvocation = Task.Run(() => Invoke(inspect), ct);
        var preview = await WaitForElementAsync(() => FindProcessDialog(pid, review), UiTimeout, review, ct);
        await WaitForElementAsync(() => Find(preview, item => item.Current.ControlType == ControlType.Text &&
            item.Current.Name.StartsWith("Inspected 2 of 2 managed packages", StringComparison.Ordinal)),
            UiTimeout, "two readable package layouts", ct);
        Invoke(await WaitForElementAsync(() => FindButton(preview, "Close preview", enabled: true), UiTimeout, "Close preview", ct));
        await inspectInvocation.WaitAsync(UiTimeout, ct);
        await WaitForAsync(() => FindProcessDialog(pid, review) is null, UiTimeout, "read-only preview closed", ct);
        Assert.Equal(originalArchiveHash, System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(run.ArchivePath)));
        Assert.Equal(alternateHash, System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(archive)));
        Assert.Equal(run.ModBytes, File.ReadAllBytes(run.LiveModPath));
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));
        Assert.Equal(payload, File.ReadAllBytes(alternateLive));
        passed.Add("Inspect two package layouts, close preview and preserve archives, deployed and unmanaged files");

        // Vanilla-launch verification later distinguishes saved choices from deployed files.
        // Disable only the alternate through the normal UI after proving Undo restored it.
        var restored = await WaitForElementAsync(() => FindModToggle(window, alternateName),
            UiTimeout, "restored alternate mod", ct);
        var restoredToggle = (TogglePattern)restored.GetCurrentPattern(TogglePattern.Pattern);
        Assert.Equal(ToggleState.On, restoredToggle.Current.ToggleState);
        restoredToggle.Toggle();
        Assert.Equal(payload, File.ReadAllBytes(alternateLive));
        Invoke(await Button("Apply Mod Changes"));
        await WaitForAsync(() => !Busy() && !File.Exists(alternateLive) &&
            ReadToggle(alternateName) == ToggleState.Off &&
            FindButton(window, "Apply Mod Changes") is { } apply && !apply.Current.IsEnabled,
            UiTimeout, "single alternate removed and no changes pending", ct);
        Assert.Equal(run.ModBytes, File.ReadAllBytes(run.LiveModPath));
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));
        passed.Add("Apply one alternate removal, clear pending changes and preserve primary and unmanaged bytes");
    }

    private static AutomationElement? FindProcessDialog(int pid, string title)
    {
        var owned = AutomationElement.RootElement.FindAll(TreeScope.Children,
            new PropertyCondition(AutomationElement.ProcessIdProperty, pid));
        foreach (AutomationElement root in owned)
        {
            if (root.Current.Name == title) return root;
            var child = root.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window),
                new PropertyCondition(AutomationElement.NameProperty, title)));
            if (child is not null) return child;
        }
        return null;
    }
}
