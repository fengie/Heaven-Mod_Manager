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
        var destination = Path.Combine(run.FirstGame.LiveModRoot, "plugins", dll);
        var existingDestination = Path.Combine(run.FirstGame.LiveModRoot, texture);

        var app = run.Launch();
        var window = await WaitForMainWindowAsync(app, ct);
        await SelectModsTabAsync(window, ct);

        var catalog = run.OpenCatalog();
        var history = new PresentationReadRepository(catalog);
        async Task StageAsync(string label, ToggleState currentState)
        {
            var toggle = await WaitForElementAsync(() => FindModToggle(window, label), UiTimeout, label, ct);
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
        }
        finally
        {
            await using var connection = await catalog.OpenAsync(CancellationToken.None);
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
        }
    }
}
