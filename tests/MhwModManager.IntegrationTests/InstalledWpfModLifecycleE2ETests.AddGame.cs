using System.Windows.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed partial class InstalledWpfModLifecycleE2ETests
{
    private static async Task ExerciseAddGameAsync(DisposableWpfRun run, AutomationElement window,
        List<string> passed, CancellationToken ct)
    {
        int pid = window.Current.ProcessId;
        var registry = new GameProfileRegistry(Path.Combine(run.ManagerHome, "State"));
        var before = registry.Load().ToArray();
        const string pickerTitle = "Select a game executable";
        const string packageName = "E2E Inbox Fixture";

        AutomationElement? CurrentSettings() => window.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "SettingsTab")));

        // UI Automation can invoke an enabled button through the blocking overlay.
        // The game switch itself rejects requests while that overlay is visible.
        bool Busy() => window.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
            new PropertyCondition(AutomationElement.NameProperty, "Current operation phase"),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false))) is not null;

        async Task<Task> OpenAddGameAsync()
        {
            var settings = await WaitForElementAsync(CurrentSettings,
                UiTimeout, "Settings game management", ct);
            ((SelectionItemPattern)settings.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            var add = await WaitForElementAsync(() =>
            {
                if (Busy() || CurrentSettings() is not { } selected ||
                    !selected.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection) ||
                    selection is not SelectionItemPattern state || !state.Current.IsSelected)
                    return null;
                return window.FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.NameProperty, "Add Game"),
                    new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            }, UiTimeout, "idle Settings and visible Add Game control", ct);
            return Task.Run(() => Invoke(add), ct);
        }
        async Task<AutomationElement> Dialog(string title) => await WaitForElementAsync(
            () => FindProcessDialog(pid, title), UiTimeout, title, ct);
        async Task<AutomationElement> PendingDialog() => await WaitForElementAsync(() =>
        {
            var confirmation = FindProcessDialog(pid, "Pending Mod Changes");
            if (confirmation is not null) return confirmation;
            if (FindProcessDialog(pid, pickerTitle) is not null)
                throw new InvalidOperationException("Add Game opened the executable picker without confirming the staged choice.");
            return null;
        }, UiTimeout, "Pending Mod Changes confirmation", ct);
        async Task Choose(AutomationElement dialog, string choice) => Invoke(await WaitForElementAsync(
            () => FindButton(dialog, choice, enabled: true), UiTimeout, choice, ct));
        AutomationElement? CurrentModsTab() => window.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
            new PropertyCondition(AutomationElement.NameProperty, "Mods")));

        bool ModsIsSelected() => CurrentModsTab() is { } tab &&
            tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern) &&
            pattern is SelectionItemPattern selection && selection.Current.IsSelected;

        AutomationElement? CurrentSearch() => !ModsIsSelected() ? null :
            window.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "ModSearchBox"),
                new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
        bool SearchIsCurrent() => CurrentSearch() is { } current &&
            current.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) &&
            pattern is ValuePattern value && value.Current.Value == packageName;

        var locatorState = "Mods view not yet inspected";
        AutomationElement? CurrentPrimaryToggle()
        {
            locatorState = "Mods tab or visible search is not current";
            if (!SearchIsCurrent()) return null;
            var grid = window.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataGrid),
                new PropertyCondition(AutomationElement.NameProperty, "Mod library"),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            locatorState = "current search has no visible Mods grid";
            if (grid is null) return null;

            // A stale/offscreen peer can be the first exact-name result. Require
            // a unique current, visible, enabled activation checkbox instead.
            var matching = grid.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
                new PropertyCondition(AutomationElement.NameProperty, packageName)));
            var usable = matching.Cast<AutomationElement>().Where(element =>
                element.Current.IsEnabled && !element.Current.IsOffscreen &&
                element.TryGetCurrentPattern(TogglePattern.Pattern, out var pattern) &&
                pattern is TogglePattern).ToArray();
            locatorState = $"exact checkbox peers: {matching.Count}; visible enabled toggle peers: {usable.Length}";
            if (usable.Length == 1) return usable[0];
            if (usable.Length > 1) return null;

            // Realize the exact matching row if the discovery view has left
            // the library scrolled away from its activation cell. Do not
            // select another package or accept a partial name match.
            var row = grid.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem),
                new PropertyCondition(AutomationElement.NameProperty, packageName)));
            if (row is not null && row.Current.IsOffscreen &&
                row.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var itemPattern) &&
                itemPattern is ScrollItemPattern item)
            {
                locatorState += "; exact row offscreen, requested realization";
                item.ScrollIntoView();
                return null;
            }

            if (grid.TryGetCurrentPattern(ScrollPattern.Pattern, out var scrolling) &&
                scrolling is ScrollPattern scroll)
            {
                var horizontal = scroll.Current.HorizontallyScrollable && scroll.Current.HorizontalScrollPercent > 0;
                var vertical = scroll.Current.VerticallyScrollable && scroll.Current.VerticalScrollPercent > 0;
                if (horizontal || vertical)
                {
                    locatorState += "; returning grid to activation column and first filtered row";
                    scroll.SetScrollPercent(horizontal ? 0 : ScrollPattern.NoScroll,
                        vertical ? 0 : ScrollPattern.NoScroll);
                }
            }
            return null;
        }

        async Task<TogglePattern> PrimaryToggle()
        {
            await SelectModsTabAsync(window, ct);
            var search = await WaitForElementAsync(CurrentSearch,
                UiTimeout, "selected Mods tab and visible search before adding game", ct);
            ((ValuePattern)search.GetCurrentPattern(ValuePattern.Pattern)).SetValue(packageName);
            await WaitForAsync(SearchIsCurrent, UiTimeout, "current Mods search contains the managed package name", ct);
            try
            {
                var box = await WaitForElementAsync(CurrentPrimaryToggle,
                    UiTimeout, "managed package before adding game", ct);
                return (TogglePattern)box.GetCurrentPattern(TogglePattern.Pattern);
            }
            catch (TimeoutException ex)
            {
                throw new TimeoutException("Managed package lookup failed after Add Game transition: " +
                    locatorState, ex);
            }
        }

        async Task<TogglePattern> WitnessStagedChoiceAsync(ToggleState expected, int pendingCount, string operation)
        {
            var pendingName = $"Pending ({pendingCount})";
            // A recycled checkbox peer can expose its visual toggle before
            // the current library and bound pending count agree. Require both
            // witnesses from the live view without toggling a second time.
            var box = await WaitForElementAsync(() =>
            {
                var current = CurrentPrimaryToggle();
                if (current is null || !current.TryGetCurrentPattern(TogglePattern.Pattern, out var pattern) ||
                    pattern is not TogglePattern toggle || toggle.Current.ToggleState != expected)
                    return null;
                var pending = window.FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.NameProperty, pendingName)));
                return pending is null ? null : current;
            }, UiTimeout, operation, ct);
            return (TogglePattern)box.GetCurrentPattern(TogglePattern.Pattern);
        }

        var original = SeedDiscoverySample(run.FirstGame.GameRoot,
            run.FirstGame.AdapterId == "unreal-paks" ? run.FirstGame.LiveModRoot : null, "Original scope fixture");
        var other = SeedDiscoverySample(run.SecondGame.GameRoot, null, "Other scope fixture");
        await VerifyDiscoveryScopeAsync(window, run.FirstGame, original, other,
            Path.Combine(run.FirstGame.GameRoot, "Mods", "inventory-test", "mod.json"),
            run.FirstGame.IsMonsterHunterWorld || run.FirstGame.AdapterId == "unreal-paks" ? run.LiveModPath : null, ct);
        passed.Add("Map the current package, other game and evidence-only file to distinct library statuses");

        var opening = await OpenAddGameAsync();
        await Choose(await Dialog(pickerTitle), "Cancel");
        await opening.WaitAsync(UiTimeout, ct);
        await WaitForAsync(() => FindProcessDialog(pid, pickerTitle) is null, UiTimeout, "cancel game picker", ct);
        Assert.Equal(before, registry.Load().ToArray());
        Assert.Equal(run.FirstGame.Id, registry.GetActive()?.Id);
        passed.Add("Cancel Add Game picker and retain original registry and selection");

        var toggle = await PrimaryToggle();
        Assert.Equal(ToggleState.On, toggle.Current.ToggleState);
        toggle = await WitnessStagedChoiceAsync(ToggleState.On, 0, "original applied package and Pending (0) before staging");
        var externalEdit=new byte[]{42,14,9};
        File.WriteAllBytes(run.LiveModPath,externalEdit);
        toggle.Toggle();
        await WitnessStagedChoiceAsync(ToggleState.Off, 1, "current package staged off and bound Pending (1)");
        passed.Add("Observe current package staged off and one bound pending choice");
        opening = await OpenAddGameAsync();
        await Choose(await PendingDialog(), "No");
        await opening.WaitAsync(UiTimeout, ct);
        Assert.Null(FindProcessDialog(pid, pickerTitle));
        Assert.Equal(before, registry.Load().ToArray());
        Assert.Equal(run.FirstGame.Id, registry.GetActive()?.Id);
        toggle = await PrimaryToggle();
        Assert.Equal(ToggleState.Off, toggle.Current.ToggleState);
        await WitnessStagedChoiceAsync(ToggleState.Off, 1, "declined switch preserves current package off and Pending (1)");
        Assert.Equal(externalEdit, File.ReadAllBytes(run.LiveModPath));
        File.WriteAllBytes(run.LiveModPath,run.ModBytes);
        passed.Add("Decline Add Game while staged and retain pending choice and deployed bytes");

        var folder = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(run.ManagerHome)!, "Added fixture game"));
        var addedSample = SeedDiscoverySample(folder.FullName, null, "Added scope fixture");
        var executable = Path.Combine(folder.FullName, "AddedFixture.exe");
        File.Copy(run.FirstGame.ExecutablePath, executable);
        opening = await OpenAddGameAsync();
        await Choose(await PendingDialog(), "Yes");
        var picker = await Dialog(pickerTitle);
        var filename = await WaitForElementAsync(() => FindPickerField(picker, false), UiTimeout, "game executable filename", ct);
        ((ValuePattern)filename.GetCurrentPattern(ValuePattern.Pattern)).SetValue(executable);
        await Choose(picker, "Open");
        await opening.WaitAsync(UiTimeout, ct);
        try
        {
            await WaitForAsync(() => registry.GetActive() is { } active &&
                PathRules.Comparer.Equals(active.ExecutablePath, executable) && ReadActiveGame(window) == active.DisplayName,
                UiTimeout, "added game committed and displayed in the original window", ct);
        }
        catch (TimeoutException ex)
        {
            // Snapshot each condition independently without exposing local paths or game names.
            static string Observe(Func<bool> condition)
            {
                try { return condition().ToString(); }
                catch (Exception error) { return error.GetType().Name; }
            }

            var registered = Observe(() => registry.Load().Any(game =>
                PathRules.Comparer.Equals(game.ExecutablePath, executable)));
            var activePath = Observe(() => registry.GetActive() is { } active &&
                PathRules.Comparer.Equals(active.ExecutablePath, executable));
            var displayed = Observe(() => registry.Load().Any(game =>
                PathRules.Comparer.Equals(game.ExecutablePath, executable) && ReadActiveGame(window) == game.DisplayName));
            throw new TimeoutException(
                $"{ex.Message}; registered={registered}; activePath={activePath}; displayed={displayed}; busy={Observe(Busy)}", ex);
        }
        var added = Assert.Single(registry.Load(), game => PathRules.Comparer.Equals(game.ExecutablePath, executable));
        Assert.Equal(before.Length + 1, registry.Load().Count);
        foreach (var previous in before) Assert.Contains(previous, registry.Load());
        Assert.Equal(added.Id, registry.GetActive()?.Id);
        Assert.Equal(run.ModBytes, File.ReadAllBytes(run.LiveModPath));
        Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));
        passed.Add("Add a new game through the native executable picker and switch in place while preserving all original registrations and files");
        await VerifyDiscoveryScopeAsync(window, added, addedSample, original, null, null, ct);
        passed.Add("Switch Mods to the newly registered game while Installed files keeps the prior game visible");
    }
}
