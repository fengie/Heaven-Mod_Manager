using MhwModManager.Automation;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

/// <summary>
/// Previously tracked collections must be inspectable even when not eligible for
/// automatic splitting. Inspection must never alter original mod files or game state.
/// </summary>
public sealed class ManagedLayoutPreviewWiringTests : IDisposable
{
    private readonly string home = Path.Combine(Path.GetTempPath(),
        "umm-layout-preview-" + Guid.NewGuid().ToString("N"));
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Existing_sifu_collection_reports_separate_companion_groups_without_importing()
    {
        var manager = Path.Combine(home, "Manager");
        var source = Path.Combine(manager, "Mods by Game", "sifu", "Installed", "BulkCollection");
        Directory.CreateDirectory(source);
        var originals = new List<string>();
        foreach (var name in new[] { "SkinOne", "SkinTwo" })
        foreach (var ext in new[] { ".pak", ".sig" })
        {
            var path = Path.Combine(source, "Nested", "Downloads", name + ext);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, name + ext, TestToken);
            originals.Add(path);
        }
        var game = GameProfile.Generic("sifu", "Sifu", Path.Combine(home, "Sifu"),
            "Sifu.exe", "Sifu/Content/Paks/~mods");
        var intake = new GameModIntakeService(manager, Path.Combine(manager, "State"), () => [game]);

        var inspected = intake.PreviewManagedCollectionLayout(source, game, TestToken);
        Assert.Equal(4, inspected.FileCount);
        Assert.Equal(2, inspected.Groups.Count);
        Assert.All(inspected.Groups, group =>
        {
            Assert.Equal(ModLayoutGroupKind.CompanionPattern, group.Kind);
            Assert.Equal(2, group.Files.Count);
        });
        Assert.Equal(4, inspected.Groups.Sum(group => group.Files.Count));

        // The existing automatic importer remains conservative. Layout patterns
        // alone do not authorize automatic staging, install or deletion.
        var import = await intake.ImportManagedCollectionAsync(source, game, TestToken);
        Assert.Equal(0, import.Routed);
        Assert.All(originals, path => Assert.True(File.Exists(path)));
        Assert.False(Directory.Exists(Path.Combine(manager, "Mods by Game", "sifu", "Inbox")));
    }

    [Fact]
    public void Existing_mods_screen_exposes_read_only_layout_review()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MhwModManager.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var xaml = File.ReadAllText(Path.Combine(root!.FullName, "src",
            "MhwModManager.App", "MainWindow.xaml"));
        var vm = File.ReadAllText(Path.Combine(root.FullName, "src",
            "MhwModManager.App", "ViewModels", "MainWindowViewModel.ManagedCollections.cs"));
        var window = File.ReadAllText(Path.Combine(root.FullName, "src",
            "MhwModManager.App", "ModLayoutReviewWindow.cs"));
        Assert.Contains("Inspect Existing Mod Layouts", xaml);
        Assert.Contains("InspectExistingModCollectionsCommand", xaml);
        Assert.Contains("PreviewManagedCollectionLayout", vm);
        Assert.Contains("new ModLayoutReviewWindow(", vm);
        Assert.Contains("No original files are changed", window);
    }

    [Theory]
    [InlineData("Dashboard", "ShowLibraryReviewsCommand")]
    [InlineData("Mods", "ReanalyzeManagedCollectionsCommand")]
    [InlineData("Needs attention", "AutoDiagnoseCrashCommand")]
    [InlineData("Profiles", "ExportRecipeCommand")]
    [InlineData("Settings", "AddGameCommand")]
    public void Workspace_actions_live_with_their_task(string tab, string command)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MhwModManager.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var layout = System.Xml.Linq.XDocument.Load(Path.Combine(root.FullName, "src", "MhwModManager.App", "MainWindow.xaml"));
        var button = Assert.Single(layout.Descendants(), element => element.Name.LocalName == "Button" &&
            (string?)element.Attribute("Command") == "{Binding " + command + "}");
        Assert.Equal(tab, (string?)button.Ancestors().First(element => element.Name.LocalName == "TabItem").Attribute("Header"));
    }

    [Fact]
    public Task Dashboard_layout_action_opens_only_flagged_library_rows() =>
        IsolatedWpfSession.RunAsync(async (services, _) =>
        {
            services.Settings.Update(settings => settings.BackgroundMetadataRefreshEnabled = false);
            using var vm = new MhwModManager.App.ViewModels.MainWindowViewModel(services);
            try
            {
                var held = new ModDescriptor("held", "held", "Held source", Path.Combine(home, "held"), false, 17)
                {
                    RequiresLayoutReview = true
                };
                var ordinary = new ModDescriptor("ordinary", "ordinary", "Other mod", Path.Combine(home, "ordinary"), true, 11);
                foreach (var mod in new[] { held, ordinary })
                    vm.Mods.Add(new MhwModManager.App.ViewModels.ModRowViewModel(
                        Assert.Single(LogicalModFamilies.Build([mod])), () => { }));
                vm.SearchText = "old search";

                Assert.Equal(1, vm.LayoutReviewCount);
                vm.ShowLibraryReviewsCommand.Execute(null);

                Assert.Equal(1, vm.SelectedTab);
                Assert.Equal("LayoutReview", vm.ModViewMode);
                var row = Assert.IsType<MhwModManager.App.ViewModels.ModRowViewModel>(Assert.Single(vm.ModsView.Cast<object>()));
                Assert.Equal("held", Assert.Single(row.Members).Id);
                Assert.All(vm.Mods, item => Assert.False(item.HasStagedChanges));
            }
            finally
            {
                await vm.StopPageReadsAsync();
            }
        });

    public void Dispose()
    {
        if (Directory.Exists(home)) Directory.Delete(home, recursive: true);
    }
}
