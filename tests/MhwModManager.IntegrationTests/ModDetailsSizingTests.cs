using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Xml.Linq;
using MhwModManager.App;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class ModDetailsSizingTests
{
    [Fact]
    public Task AllButtonRestoresFullLibraryWithoutDiscardingChoices() =>
        IsolatedWpfSession.RunAsync(async (services, _) =>
        {
            services.Settings.Update(settings => settings.BackgroundMetadataRefreshEnabled = false);
            using var vm = new MainWindowViewModel(services);
            try
            {
                var root = new DirectoryInfo(AppContext.BaseDirectory);
                while (root != null && !File.Exists(Path.Combine(root.FullName, "MhwModManager.sln"))) root = root.Parent;
                Assert.NotNull(root);
                var source = XDocument.Load(Path.Combine(root.FullName, "src", "MhwModManager.App", "MainWindow.xaml"));
                var button = source.Descendants().Single(e => (string?)e.Attribute("Content") == "{Binding AllViewLabel}");
                Assert.Equal("{Binding ClearModFiltersCommand}", (string?)button.Attribute("Command"));
                var rows = (System.Collections.IList)vm.LibraryView.SourceCollection;
                var originals = (vm.FrameworkFilter, vm.CategoryFilter);
                var mod = new ModDescriptor("id", "Coat", "Coat", "Coat", false, 1);
                var row = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => {});
                vm.Mods.Add(row);
                rows.Add(row);
                row.StagedEnabled = true;
                vm.FrameworkFilter = "CNS";
                vm.CategoryFilter = "Other";
                vm.SearchText = "unrelated";
                vm.SubmitModSearchCommand.Execute(null);
                Assert.Empty(vm.LibraryView.Cast<object>());
                vm.ClearModFiltersCommand.Execute(null);
                Assert.Equal(originals, (vm.FrameworkFilter, vm.CategoryFilter));
                Assert.Empty(vm.SearchText);
                Assert.Same(row, Assert.Single(vm.LibraryView.Cast<object>()));
                Assert.True(row.HasStagedChanges);
            }
            finally { await vm.StopPageReadsAsync(); }
        });

    [Fact]
    public async Task BottomDetailsCanShrinkCollapseAndRestoreWithoutLosingSelection()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { ExercisePane(); done.SetResult(); }
            catch (Exception error) { done.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
    }

    private static void ExercisePane()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "MhwModManager.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var source = XDocument.Load(Path.Combine(root.FullName, "src", "MhwModManager.App", "MainWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => new(source.Descendants().Single(e => (string?)e.Attribute(x + "Name") == name));
        var splitter = Named("ModBottomSplitter");
        var toggle = Named("ModBottomToggle");
        Assert.Equal("OnToggleBottomDetails", (string?)toggle.Attribute("Click"));
        toggle.Attribute("Click")!.Remove();
        var gridMarkup = Named("ModDockGrid");
        gridMarkup.Attribute("SizeChanged")!.Remove();
        gridMarkup.Elements().Where(e => !e.Name.LocalName.EndsWith("Definitions", StringComparison.Ordinal)).Remove();
        gridMarkup.Add(new XAttribute(XNamespace.Xmlns + "x", x), splitter, toggle);
        var grid = (Grid)XamlReader.Parse(gridMarkup.ToString());
        var divider = Assert.IsType<GridSplitter>(grid.Children[0]);
        var button = Assert.IsType<Button>(grid.Children[1]);
        var list = grid.RowDefinitions[0];
        var details = grid.RowDefinitions[1];
        var expanded = new GridLength(2, GridUnitType.Star);
        var library = new ListBox();
        Grid.SetColumn(library, 2);
        grid.Children.Add(library);
        var input = Environment.GetEnvironmentVariable("MHW_DETAILS_TEST_COPY");
        var layout = input is null ? WorkspaceLayout.Default :
            WorkspaceLayout.Normalize(ManagerSettingsStore.Load(Path.Combine(input, "settings.json")).Current.Workspace);
        Assert.Null(WorkspaceLayout.FitModDetails(layout.ModDetailsDock, layout.ModDetailsWidth, 1040, true));
        var name = input is null ? "Graphics settings--" + new string('a',64) :
            File.ReadAllText(Path.Combine(input, "label.txt"));
        var mod = new ModDescriptor("id", name, name, name, false, 1);
        var row = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => {});
        var part = Assert.Single(row.Parts);
        Assert.True(part.Label == "Main");
        part.Enabled = true;
        library.Items.Add(row);
        library.SelectedIndex = 0;
        using var host = new HwndSource(new HwndSourceParameters("Details sizing") { Width=1040, Height=420, WindowStyle=0 });
        host.RootVisual = grid;
        void Layout(bool selected, bool collapsed)
        {
            MainWindow.SizeBottomDetails(list, details, selected, collapsed, ref expanded);
            divider.Visibility = selected && !collapsed ? Visibility.Visible : Visibility.Collapsed;
            button.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            grid.Measure(new Size(1040,420));
            grid.Arrange(new Rect(0,0,1040,420));
            grid.UpdateLayout();
        }
        Layout(true,false);
        double initial = details.ActualHeight;
        divider.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,host,0,Key.Down) { RoutedEvent = Keyboard.KeyDownEvent });
        grid.UpdateLayout();
        double smaller = details.ActualHeight;
        Assert.InRange(smaller,88,initial-1);
        Layout(true,true);
        Assert.InRange(details.ActualHeight, 1, smaller-1);
        Assert.Same(row, library.SelectedItem);
        Assert.Single(row.StagedChanges());
        Layout(false,true);
        Assert.Equal(0,details.ActualHeight);
        Layout(true,false);
        Assert.Equal(smaller,details.ActualHeight,1);
        Assert.True(part.Enabled);
    }
}
