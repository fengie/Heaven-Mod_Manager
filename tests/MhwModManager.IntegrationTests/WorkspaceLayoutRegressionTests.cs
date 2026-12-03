using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MhwModManager.App;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class WorkspaceLayoutRegressionTests
{
    [Fact]
    public void UnknownDuplicateAndInvalidSavedLayoutValuesRecoverWithoutLosingTabs()
    {
        var recovered = WorkspaceLayout.Normalize(new WorkspaceLayout(
            ["ModsTab", "retired-tab", "ModsTab", "DashboardTab"], double.NaN, 10000));
        Assert.Equal("ModsTab", recovered.NavigationOrder[0]);
        Assert.Equal("DashboardTab", recovered.NavigationOrder[1]);
        Assert.Equal(WorkspaceLayout.Default.NavigationOrder.Order(), recovered.NavigationOrder.Order());
        Assert.Equal(WorkspaceLayout.DefaultSidebarWidth, recovered.SidebarWidth);
        Assert.Equal<double?>(WorkspaceLayout.MaximumToolsHeight, recovered.ModToolsHeight);
        Assert.Equal(WorkspaceLayout.MinimumSidebarWidth,
            WorkspaceLayout.Normalize(new WorkspaceLayout([], -50, -50)).SidebarWidth);
        Assert.Null(WorkspaceLayout.Normalize(new WorkspaceLayout([], 200, double.NaN)).ModToolsHeight);
    }

    [Fact]
    public void ReorderAndResetPersistOnlyPresentationPreferences()
    {
        var root = Directory.CreateTempSubdirectory("manager-workspace-");
        var path = Path.Combine(root.FullName, "settings.json");
        try
        {
            var store = ManagerSettingsStore.Load(path);
            var order = WorkspaceLayout.Reorder(WorkspaceLayout.Default.NavigationOrder, "HistoryTab", "ModsTab", false);
            Assert.Equal("HistoryTab", order[1]);
            Assert.Equal("ModsTab", order[2]);
            store.Update(settings =>
            {
                settings.LastSelectedTab = 3;
                settings.AutoEnableDiscoveredMods = false;
                settings.Workspace = new WorkspaceLayout(order, 290, 155)
                {
                    ModDetailsDock = WorkspaceDetailsDock.Left,
                    ModDetailsWidth = 380
                };
            });
            var saved = ManagerSettingsStore.Load(path);
            var layout = WorkspaceLayout.Normalize(saved.Current.Workspace);
            Assert.Equal(order, layout.NavigationOrder);
            Assert.Equal(290d, layout.SidebarWidth);
            Assert.Equal<double?>(155d, layout.ModToolsHeight);
            Assert.Equal(WorkspaceDetailsDock.Left, layout.ModDetailsDock);
            Assert.Equal(380d, layout.ModDetailsWidth);
            saved.Update(settings => settings.Workspace = WorkspaceLayout.Default);
            var reset = ManagerSettingsStore.Load(path).Current;
            Assert.Equal(WorkspaceLayout.Default.NavigationOrder, WorkspaceLayout.Normalize(reset.Workspace).NavigationOrder);
            Assert.Equal(WorkspaceLayout.DefaultSidebarWidth, reset.Workspace!.SidebarWidth);
            Assert.Null(reset.Workspace.ModToolsHeight);
            Assert.Equal(WorkspaceDetailsDock.Inline, reset.Workspace.ModDetailsDock);
            Assert.Equal(WorkspaceLayout.Default.ModDetailsWidth, reset.Workspace.ModDetailsWidth);
            Assert.Equal(3, reset.LastSelectedTab);
            Assert.False(reset.AutoEnableDiscoveredMods);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void WorkspaceResizePersistsWhileAReaderHoldsThePreviousSettingsSnapshot()
    {
        var root = Directory.CreateTempSubdirectory("manager-workspace-");
        var path = Path.Combine(root.FullName, "settings.json");
        try
        {
            var store = ManagerSettingsStore.Load(path);
            store.Update(settings => settings.Workspace = WorkspaceLayout.Default with { SidebarWidth = 228 });
            var previousBytes = File.ReadAllBytes(path);

            using var previous = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            store.Update(settings => settings.Workspace = WorkspaceLayout.Default with { SidebarWidth = 272 });

            Assert.Equal(272d, ManagerSettingsStore.Load(path).Current.Workspace!.SidebarWidth);
            using var snapshot = new MemoryStream();
            previous.CopyTo(snapshot);
            Assert.Equal(previousBytes, snapshot.ToArray());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public Task LibraryColumnsRestoreAcrossSettingsReloadAndResetWithoutChangingSelection() =>
        IsolatedWpfSession.RunAsync((services, _) =>
        {
            var path = Path.Combine(services.Paths.NextStateRoot, "column-layout.json");
            var store = ManagerSettingsStore.Load(path);
            var original = CreateModGrid("Size");
            var originalLayout = new WorkspaceModColumns(original);
            Assert.Empty(originalLayout.Capture());
            original.Columns[2].DisplayIndex = 0;
            original.Columns[2].Width = new DataGridLength(184);
            original.Columns[1].Width = new DataGridLength(3.5, DataGridLengthUnitType.Star);
            store.Update(settings => settings.Workspace = WorkspaceLayout.Default with
            {
                ModColumns = originalLayout.Capture()
            });

            var reopened = CreateModGrid("Renamed size heading");
            var reopenedLayout = new WorkspaceModColumns(reopened);
            var selection = new object();
            reopened.Items.Add(selection);
            reopened.SelectedItem = selection;
            reopened.Columns[2].SortDirection = System.ComponentModel.ListSortDirection.Descending;
            var saved = WorkspaceLayout.Normalize(ManagerSettingsStore.Load(path).Current.Workspace);
            reopenedLayout.Apply(saved.ModColumns);
            Assert.Equal(0, reopened.Columns[2].DisplayIndex);
            Assert.Equal(184d, reopened.Columns[2].Width.Value);
            Assert.Equal(DataGridLengthUnitType.Pixel, reopened.Columns[2].Width.UnitType);
            Assert.Equal(3.5d, reopened.Columns[1].Width.Value);
            Assert.Equal(DataGridLengthUnitType.Star, reopened.Columns[1].Width.UnitType);

            reopenedLayout.Apply(
            [
                new("RetiredColumn", 200),
                new("LibraryIndexedSize", 100_000),
                new("LibraryIndexedSize", 180)
            ]);
            Assert.Equal(0, reopened.Columns[2].DisplayIndex);
            Assert.Equal(104d, reopened.Columns[2].Width.Value);
            Assert.Equal(1, reopened.Columns[0].DisplayIndex);
            Assert.Equal(2, reopened.Columns[1].DisplayIndex);

            reopenedLayout.Apply(WorkspaceLayout.Default.ModColumns);
            Assert.Empty(reopenedLayout.Capture());
            Assert.Equal(Enumerable.Range(0, reopened.Columns.Count), reopened.Columns.Select(column => column.DisplayIndex));
            Assert.Equal(2.8d, reopened.Columns[1].Width.Value);
            Assert.Same(selection, reopened.SelectedItem);
            Assert.Equal(System.ComponentModel.ListSortDirection.Descending, reopened.Columns[2].SortDirection);
            return Task.CompletedTask;
        });

    private static DataGrid CreateModGrid(string sizeHeading)
    {
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false };
        foreach (var (id, header, width) in new (string, string, DataGridLength)[]
        {
            ("LibraryStaged", "Staged", new DataGridLength(72)),
            ("LibraryMod", "Mod", new DataGridLength(2.8, DataGridLengthUnitType.Star)),
            ("LibraryIndexedSize", sizeHeading, new DataGridLength(104))
        })
        {
            var column = new DataGridTextColumn { Header = header, Width = width };
            AutomationProperties.SetAutomationId(column, id);
            grid.Columns.Add(column);
        }
        return grid;
    }

    [Fact]
    public void ModDetailsDockKeepsItsPreferenceWhenWindowOrSelectionRequiresInline()
    {
        var saved = WorkspaceLayout.Normalize(WorkspaceLayout.Default with
        {
            ModDetailsDock = WorkspaceDetailsDock.Right,
            ModDetailsWidth = 480
        });
        Assert.Equal<double?>(480d, WorkspaceLayout.FitModDetails(saved.ModDetailsDock, saved.ModDetailsWidth, 1100, true));
        Assert.Equal<double?>(328d, WorkspaceLayout.FitModDetails(saved.ModDetailsDock, saved.ModDetailsWidth, 700, true));
        Assert.Null(WorkspaceLayout.FitModDetails(saved.ModDetailsDock, saved.ModDetailsWidth, 550, true));
        Assert.Null(WorkspaceLayout.FitModDetails(saved.ModDetailsDock, saved.ModDetailsWidth, 1100, false));
        Assert.Equal<double?>(480d, WorkspaceLayout.FitModDetails(saved.ModDetailsDock, saved.ModDetailsWidth, 1100, true));
        var invalid = WorkspaceLayout.Normalize(saved with { ModDetailsDock = (WorkspaceDetailsDock)42, ModDetailsWidth = double.NaN });
        Assert.Equal(WorkspaceDetailsDock.Inline, invalid.ModDetailsDock);
        Assert.Equal(WorkspaceLayout.Default.ModDetailsWidth, invalid.ModDetailsWidth);
        Assert.Null(WorkspaceLayout.FitModDetails(invalid.ModDetailsDock, invalid.ModDetailsWidth, 1100, true));
    }

    [Fact]
    public Task ReorderedHeaderVisualsKeepCanonicalChildrenAndKeyboardOrder() =>
        IsolatedWpfSession.RunAsync((_, _) =>
        {
            var panel = new WorkspaceTabPanel();
            var dashboard = new TabItem { Header = "Dashboard", Height = 32 };
            var mods = new TabItem { Header = "Mods", Height = 32 };
            AutomationProperties.SetAutomationId(dashboard, "DashboardTab");
            AutomationProperties.SetAutomationId(mods, "ModsTab");
            panel.Children.Add(dashboard);
            panel.Children.Add(mods);
            panel.SetOrder(WorkspaceLayout.Reorder(panel.Order, "ModsTab", "DashboardTab", false));
            panel.Measure(new Size(200, 100));
            panel.Arrange(new Rect(0, 0, 200, 100));
            Assert.Same(dashboard, panel.Children[0]);
            Assert.Same(mods, panel.Children[1]);
            Assert.True(VisualTreeHelper.GetOffset(mods).Y < VisualTreeHelper.GetOffset(dashboard).Y);
            Assert.Equal(0, System.Windows.Input.KeyboardNavigation.GetTabIndex(mods));
            Assert.Equal(1, System.Windows.Input.KeyboardNavigation.GetTabIndex(dashboard));
            return Task.CompletedTask;
        });
}
