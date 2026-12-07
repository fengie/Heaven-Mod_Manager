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

        AutomationElement? CurrentDashboard() => window.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
            new PropertyCondition(AutomationElement.NameProperty, "Dashboard")));

        async Task<Task> OpenAddGameAsync()
        {
            var dashboard = await WaitForElementAsync(CurrentDashboard,
                UiTimeout, "Dashboard game management", ct);
            ((SelectionItemPattern)dashboard.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            var add = await WaitForElementAsync(() =>
            {
                if (CurrentDashboard() is not { } selected ||
                    !selected.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection) ||
                    selection is not SelectionItemPattern state || !state.Current.IsSelected)
                    return null;
                return window.FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.NameProperty, "Add Game"),
                    new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            }, UiTimeout, "selected Dashboard and visible Add Game control", ct);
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
        AutomationElement? CurrentSearch() => window.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "ModSearchBox")));
        bool SearchIsCurrent() => CurrentSearch() is { } current &&
            current.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) &&
            pattern is ValuePattern value && value.Current.Value == packageName;

        AutomationElement? CurrentPrimaryToggle()
        {
            if (!SearchIsCurrent()) return null;
            var grid = window.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataGrid),
                new PropertyCondition(AutomationElement.NameProperty, "Mod library")));
            if (grid is null) return null;
            var toggle = grid.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
                new PropertyCondition(AutomationElement.NameProperty, packageName)));
            if (toggle is not null && toggle.Current.IsEnabled && !toggle.Current.IsOffscreen) return toggle;
            // The prior discovery view can leave a different scroll position
            // even when this search should now show the managed fixture.
            if (grid.TryGetCurrentPattern(ScrollPattern.Pattern, out var scrolling) &&
                scrolling is ScrollPattern scroll && scroll.Current.VerticallyScrollable &&
                scroll.Current.VerticalScrollPercent > 0)
                scroll.SetScrollPercent(ScrollPattern.NoScroll, 0);
            return null;
        }

        async Task<TogglePattern> PrimaryToggle()
        {
            await SelectModsTabAsync(window, ct);
            var search = await WaitForElementAsync(CurrentSearch,
                UiTimeout, "Mods search before adding game", ct);
            ((ValuePattern)search.GetCurrentPattern(ValuePattern.Pattern)).SetValue(packageName);
            await WaitForAsync(SearchIsCurrent, UiTimeout, "current Mods search contains the managed package name", ct);
            var box = await WaitForElementAsync(CurrentPrimaryToggle,
                UiTimeout, "managed package before adding game", ct);
            return (TogglePattern)box.GetCurrentPattern(TogglePattern.Pattern);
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
        await WaitForAsync(() => registry.GetActive() is { } active &&
            PathRules.Comparer.Equals(active.ExecutablePath, executable) && ReadActiveGame(window) == active.DisplayName,
            UiTimeout, "added game committed and displayed in the original window", ct);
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
