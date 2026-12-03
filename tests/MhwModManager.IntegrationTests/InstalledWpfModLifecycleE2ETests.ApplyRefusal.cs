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
        const string dll = "ApplyFixture.dll";
        var source = Directory.CreateDirectory(Path.Combine(run.InstalledRoot, name, "nativePC", "plugins")).FullName;
        await File.WriteAllTextAsync(Path.Combine(source, dll), name, ct);
        var destination = Path.Combine(run.FirstGame.LiveModRoot, "plugins", dll);

        var app = run.Launch();
        var window = await WaitForMainWindowAsync(app, ct);
        await SelectModsTabAsync(window, ct);

        var catalog = run.OpenCatalog();
        var history = new PresentationReadRepository(catalog);
        try
        {
            var toggle = await WaitForElementAsync(() => FindModToggle(window, name), UiTimeout, name, ct);
            Assert.Equal(ToggleState.Off, ((TogglePattern)toggle.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState);
            ((TogglePattern)toggle.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
            var apply = await WaitForElementAsync(() => FindButton(window, "Apply Mod Changes", enabled: true),
                UiTimeout, "Mods-page Apply", ct);
            Invoke(apply);

            await WaitForElementAsync(() => Find(window, element =>
                (element.Current.AutomationId == "LastApplyResult" || element.Current.Name == "Last apply result") &&
                !element.Current.IsOffscreen &&
                element.Current.HelpText.Contains("blocked", StringComparison.OrdinalIgnoreCase) &&
                element.Current.HelpText.Contains("Stracker/native plugin loader", StringComparison.Ordinal)),
                UiTimeout, "visible missing loader refusal", ct);
            Assert.NotNull(FindButton(window, "Pending (1)"));
            Assert.False(File.Exists(destination));
            Assert.False(Assert.Single(await catalog.GetModsAsync(ct), mod => mod.DisplayName == name).Enabled);
            Assert.DoesNotContain(await history.GetRecentActivityAsync(ct: ct), entry => entry.State == "Committed");
            Assert.Equal(run.BaselineBytes, await File.ReadAllBytesAsync(run.SentinelPath, ct));
            passed.Add("Mods-page Apply explains the missing loader and preserves staged choice and deployment");

            // The fixture only tests loader presence; it never runs either binary.
            await File.WriteAllTextAsync(Path.Combine(run.FirstGame.GameRoot, "dinput8.dll"), "fixture proxy", ct);
            await File.WriteAllTextAsync(Path.Combine(run.FirstGame.GameRoot, "loader.dll"), "fixture loader", ct);
            Invoke(await WaitForElementAsync(() => FindButton(window, "Apply Mod Changes", enabled: true),
                UiTimeout, "retry pending Mods-page Apply", ct));
            await WaitForAsync(() => File.Exists(destination) &&
                FindButton(window, "Pending (0)") is not null &&
                FindButton(window, "Apply Mod Changes") is { } button && !button.Current.IsEnabled,
                UiTimeout, "retried Apply commits and clears pending state", ct);
            Assert.True(Assert.Single(await catalog.GetModsAsync(ct), mod => mod.DisplayName == name).Enabled);
            Assert.Single(await history.GetRecentActivityAsync(ct: ct), entry => entry.State == "Committed");
            Assert.Equal(name, await File.ReadAllTextAsync(destination, ct));
            Assert.Equal(name, await File.ReadAllTextAsync(Path.Combine(source, dll), ct));
            Assert.Equal(run.BaselineBytes, await File.ReadAllBytesAsync(run.SentinelPath, ct));
            passed.Add("Mods-page Apply retry commits after the loader requirement is satisfied");
        }
        finally
        {
            await using var connection = await catalog.OpenAsync(CancellationToken.None);
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
        }
    }
}
