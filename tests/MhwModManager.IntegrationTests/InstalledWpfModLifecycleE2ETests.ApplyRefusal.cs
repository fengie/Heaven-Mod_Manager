using System.Windows.Automation;
using MhwModManager.App;
using MhwModManager.Core;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed partial class InstalledWpfModLifecycleE2ETests
{
    private static async Task ExerciseMissingLoaderApplyAsync(GameProfile game, List<string> passed, CancellationToken ct)
    {
        using var run = new DisposableWpfRun(seedInbox: false, profile: game);
        ManagerSettingsStore.Load(run.SettingsPath).Update(settings => settings.AutoEnableDiscoveredMods = false);
        const string name = "Native Plugin Fixture";
        const string existing = "Existing Texture Fixture";
        const string loader = "Stracker Layout Fixture";
        const string dll = "ApplyFixture.dll";
        const string amber = "Amber Fixture";
        const string birch = "Birch Fixture";
        const string cobalt = "Cobalt Fixture";
        const string dune = "Dune Fixture";
        const string firstChoice = @"choice-a\shared.bin";
        const string secondChoice = @"choice-z\shared.bin";
        var choiceFixtures = new[] { (amber, firstChoice), (birch, firstChoice),
            (cobalt, secondChoice), (dune, secondChoice) };
        var texture = Path.Combine("pl", "f_equip", "pl001_0000", "body", "tex", "apply-baseline.tex");
        var source = Directory.CreateDirectory(Path.Combine(run.InstalledRoot, name, "nativePC", "plugins")).FullName;
        var existingSource = Path.Combine(run.InstalledRoot, existing, "nativePC", texture);
        Directory.CreateDirectory(Path.GetDirectoryName(existingSource)!);
        await File.WriteAllBytesAsync(existingSource, run.ModBytes, ct);
        await File.WriteAllTextAsync(Path.Combine(source, dll), name, ct);
        var loaderRoot = Path.Combine(run.InstalledRoot, loader);
        var loaderPlugins = Directory.CreateDirectory(Path.Combine(loaderRoot, "nativePC", "plugins")).FullName;
        await File.WriteAllTextAsync(Path.Combine(loaderPlugins, "QuestLoader.dll"), "fixture quest plugin", ct);
        var bootstrap = new Dictionary<string, string>
        {
            ["dinput8.dll"] = "fixture proxy",
            ["loader.dll"] = "fixture loader",
            ["loader-config.json"] = "{}"
        };
        foreach (var (file, content) in bootstrap)
            await File.WriteAllTextAsync(Path.Combine(loaderRoot, file), content, ct);
        foreach (var (provider, path) in choiceFixtures)
        {
            var fixtureSource = Path.Combine(run.InstalledRoot, provider, "nativePC", path);
            Directory.CreateDirectory(Path.GetDirectoryName(fixtureSource)!);
            await File.WriteAllTextAsync(fixtureSource, provider, ct);
        }
        var destination = Path.Combine(run.FirstGame.LiveModRoot, "plugins", dll);
        var existingDestination = Path.Combine(run.FirstGame.LiveModRoot, texture);

        var app = run.Launch();
        var window = await WaitForMainWindowAsync(app, ct);
        await SelectModsTabAsync(window, ct);

        var catalog = run.OpenCatalog();
        var history = new PresentationReadRepository(catalog);
        async Task SearchModsAsync(string label)
        {
            await WaitForAsync(() => window.Current.IsEnabled &&
                Find(window, element => element.Current.Name == "Current operation phase" &&
                    !element.Current.IsOffscreen) is null, UiTimeout, "Mods ready to search for " + label, ct);
            var search = await WaitForElementAsync(() => Find(window, element =>
                element.Current.ControlType == ControlType.Edit && element.Current.AutomationId == "ModSearchBox"),
                UiTimeout, "Mods search", ct);
            ((ValuePattern)search.GetCurrentPattern(ValuePattern.Pattern)).SetValue(label);
        }
        async Task StageAsync(string label, ToggleState currentState)
        {
            // A larger library only realizes rows in the viewport. Drive the
            // same search the user has before looking for the exact checkbox.
            await SearchModsAsync(label);
            var toggle = await WaitForElementAsync(() =>
                FindModToggle(window, label) is { } row && !row.Current.IsOffscreen && row.Current.IsEnabled ? row : null,
                UiTimeout, "visible mod " + label, ct);
            var state = (TogglePattern)toggle.GetCurrentPattern(TogglePattern.Pattern);
            Assert.Equal(currentState, state.Current.ToggleState);
            state.Toggle();
        }
        async Task ApplyAsync() => Invoke(await WaitForElementAsync(() => FindButton(window, "Apply Mod Changes", enabled: true),
            UiTimeout, "Mods-page Apply", ct));
        async Task<bool> EnabledAsync(string label) =>
            Assert.Single(await catalog.GetModsAsync(ct), mod => mod.DisplayName == label).Enabled;
        bool PendingCleared() => FindButton(window, "Pending (0)") is not null &&
            FindButton(window, "Apply Mod Changes") is { } button && !button.Current.IsEnabled;
        AutomationElement? VisiblePlannedEffect(string label, string previouslyVisible)
        {
            if (FindModToggle(window, previouslyVisible) is { } formerToggle && !formerToggle.Current.IsOffscreen)
                return null;
            var toggle = FindModToggle(window, label);
            if (toggle is null || toggle.Current.IsOffscreen) return null;
            // The checkbox names the managed package. The row peer itself
            // does not have the external-row display-name binding.
            var row = TreeWalker.RawViewWalker.GetParent(toggle);
            while (row is not null && row.Current.ControlType != ControlType.DataItem)
            {
                if (row.Current.ControlType == ControlType.DataGrid) return null;
                row = TreeWalker.RawViewWalker.GetParent(row);
            }
            if (row is null || row.Current.IsOffscreen) return null;
            var action = FindButton(row, "Review choices for " + label, enabled: true);
            return action is not null && !action.Current.IsOffscreen ? action : null;
        }
        var mainTabs = await WaitForElementAsync(() => Find(window, element => element.Current.AutomationId == "MainTabs"),
            UiTimeout, "main tab navigation", ct);
        AutomationElement? Tab(string name) => mainTabs.FindFirst(TreeScope.Children, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
            new PropertyCondition(AutomationElement.NameProperty, name)));
        static bool TabSelected(AutomationElement? tab) =>
            tab is not null && tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern) &&
            pattern is SelectionItemPattern selection && selection.Current.IsSelected;
        string SelectedPage()
        {
            try
            {
                if (mainTabs.TryGetCurrentPattern(SelectionPattern.Pattern, out var pattern) &&
                    pattern is SelectionPattern selection)
                    return string.Join(", ", selection.Current.GetSelection().Select(tab =>
                        $"{tab.Current.Name} ({tab.Current.AutomationId})").DefaultIfEmpty("none"));
            }
            catch (Exception ex) when (IsTransientAutomationQueryFailure(ex)) { }
            return "unavailable";
        }
        AutomationElement? ConflictGrid() => window.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty, "Unresolved conflicts"));
        AutomationElement? SelectedConflictRow()
        {
            var grid = ConflictGrid();
            return grid is not null && grid.TryGetCurrentPattern(SelectionPattern.Pattern, out var pattern) &&
                pattern is SelectionPattern selection ? selection.Current.GetSelection().SingleOrDefault() : null;
        }
        bool HasChoiceCard(string provider) =>
            window.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                new PropertyCondition(AutomationElement.NameProperty, provider))) is not null;
        async Task ExpectChoiceAsync(string first, string second)
        {
            try
            {
                await WaitForAsync(() => TabSelected(Tab("Needs attention")), UiTimeout,
                    "Needs attention is selected", ct);
            }
            catch (TimeoutException ex)
            {
                throw new TimeoutException($"{ex.Message}. Selected page: {SelectedPage()}.", ex);
            }
            await WaitForElementAsync(SelectedConflictRow, UiTimeout, "a conflict row is selected", ct);
            // The resolution cards expose the chosen providers. DataGrid text
            // cells can omit their display text from the automation Name.
            await WaitForAsync(() => HasChoiceCard(first) && HasChoiceCard(second),
                UiTimeout, $"the selected conflict offers the {first} and {second} cards", ct);
            await WaitForElementAsync(() => FindButton(window, "Use This Mod", enabled: true),
                UiTimeout, "the matching conflict offers a resolution action", ct);
        }
        try
        {
            await StageAsync(existing, ToggleState.Off);
            await ApplyAsync();
            await WaitForAsync(() => File.Exists(existingDestination) && PendingCleared(),
                UiTimeout, "commit the existing texture fixture", ct);
            Assert.True(await EnabledAsync(existing));
            var baselineCommit = Assert.Single(await history.GetRecentActivityAsync(ct: ct), entry => entry.State == "Committed");

            await StageAsync(existing, ToggleState.On);
            await StageAsync(name, ToggleState.Off);
            await ApplyAsync();

            await WaitForElementAsync(() => Find(window, element =>
                (element.Current.AutomationId == "LastApplyResult" || element.Current.Name == "Last apply result") &&
                !element.Current.IsOffscreen &&
                element.Current.HelpText.Contains("blocked", StringComparison.OrdinalIgnoreCase) &&
                element.Current.HelpText.Contains("Stracker/native plugin loader", StringComparison.Ordinal)),
                UiTimeout, "visible missing loader refusal", ct);
            Assert.NotNull(FindButton(window, "Pending (2)"));
            Assert.False(File.Exists(destination));
            Assert.False(await EnabledAsync(name));
            Assert.False(await EnabledAsync(loader));
            Assert.All(bootstrap.Keys, file => Assert.False(File.Exists(Path.Combine(run.FirstGame.GameRoot, file))));
            Assert.True(await EnabledAsync(existing));
            Assert.Equal(baselineCommit.Id, Assert.Single(await history.GetRecentActivityAsync(ct: ct),
                entry => entry.State == "Committed").Id);
            Assert.Equal(run.ModBytes, await File.ReadAllBytesAsync(existingDestination, ct));
            Assert.Equal(run.BaselineBytes, await File.ReadAllBytesAsync(run.SentinelPath, ct));
            passed.Add("Mods-page Apply explains the missing loader and preserves staged choice and deployment");

            // Stage the original Stracker layout in the same transaction as its dependents.
            // The fixture only tests placement; it never runs either binary.
            await StageAsync(loader, ToggleState.Off);
            await ApplyAsync();
            await WaitForAsync(() => File.Exists(destination) && !File.Exists(existingDestination) && PendingCleared(),
                UiTimeout, "retried Apply commits and clears pending state", ct);
            Assert.True(await EnabledAsync(name));
            Assert.True(await EnabledAsync(loader));
            Assert.False(await EnabledAsync(existing));
            Assert.Equal(2, (await history.GetRecentActivityAsync(ct: ct)).Count(entry => entry.State == "Committed"));
            Assert.Equal(name, await File.ReadAllTextAsync(destination, ct));
            Assert.Equal(name, await File.ReadAllTextAsync(Path.Combine(source, dll), ct));
            Assert.Equal("fixture quest plugin",
                await File.ReadAllTextAsync(Path.Combine(run.FirstGame.LiveModRoot, "plugins", "QuestLoader.dll"), ct));
            foreach (var (file, content) in bootstrap)
            {
                Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(run.FirstGame.GameRoot, file), ct));
                Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(loaderRoot, file), ct));
                Assert.False(File.Exists(Path.Combine(run.FirstGame.LiveModRoot, file)));
            }
            Assert.Equal(run.ModBytes, await File.ReadAllBytesAsync(existingSource, ct));
            Assert.Equal(run.BaselineBytes, await File.ReadAllBytesAsync(run.SentinelPath, ct));
            passed.Add("Mods-page Apply retry commits after the loader requirement is satisfied");
            passed.Add("Mods-page Apply deploys staged Stracker bootstrap beside the game executable");

            await SelectModsTabAsync(window, ct);
            foreach (var (provider, _) in choiceFixtures)
                await StageAsync(provider, ToggleState.Off);
            Invoke(await WaitForElementAsync(() => FindButton(window, "Preview Mod Changes", enabled: true),
                UiTimeout, "Preview Mod Changes for the staged conflict packages", ct));
            await WaitForAsync(() => TabSelected(Tab("Dashboard")), UiTimeout,
                "the preview opens the deployment review", ct);
            await SelectModsTabAsync(window, ct);
            await SearchModsAsync(cobalt);
            // Search updates the visible library asynchronously. A peer from
            // the previous filter or a virtualized row is not the live action.
            Invoke(await WaitForElementAsync(() => VisiblePlannedEffect(cobalt, dune),
                UiTimeout, "visible planned effect button in the filtered Cobalt row", ct));
            await ExpectChoiceAsync(cobalt, dune);
            passed.Add("Mods planned effect opens the matching choice when another conflict exists");

            // Start from the other selection so an unchanged selection cannot
            // accidentally pass the Shared Files navigation check.
            var otherRow = await WaitForElementAsync(() => ConflictGrid() is { } grid ? Find(grid, item =>
                item.Current.ControlType == ControlType.DataItem &&
                item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern) &&
                pattern is SelectionItemPattern selection && !selection.Current.IsSelected) : null,
                UiTimeout, "the other conflict row", ct);
            ((SelectionItemPattern)otherRow.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            await ExpectChoiceAsync(amber, birch);

            var sharedFiles = await WaitForElementAsync(() => Tab("Shared Files"),
                UiTimeout, "Shared Files tab", ct);
            ((SelectionItemPattern)sharedFiles.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            var asset = AssetBundles.DisplayNameForPath(@"nativePC\" + secondChoice);
            Invoke(await WaitForElementAsync(() => FindButton(window, "Review choice for " + asset, enabled: true),
                UiTimeout, "Shared Files button for the second conflict", ct));
            await ExpectChoiceAsync(cobalt, dune);
            Assert.False(File.Exists(Path.Combine(run.FirstGame.LiveModRoot, firstChoice)));
            Assert.False(File.Exists(Path.Combine(run.FirstGame.LiveModRoot, secondChoice)));
            Assert.Equal(run.ModBytes, await File.ReadAllBytesAsync(existingSource, ct));
            passed.Add("Shared Files opens the same matching choice without applying either conflict");
        }
        finally
        {
            await using var connection = await catalog.OpenAsync(CancellationToken.None);
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
        }
    }
}
