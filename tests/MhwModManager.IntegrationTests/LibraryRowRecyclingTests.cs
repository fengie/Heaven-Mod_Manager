using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using MhwModManager.Filesystem;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using CommunityToolkit.Mvvm.Input;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class LibraryRowRecyclingTests
{
    private sealed record Managed(string DisplayName, bool CanStage)
    {
        public bool StagedEnabled { get; set; }
        public string PendingStateLabel => CanStage ? "" : "Needs layout review";
    }

    [Fact]
    public Task ScrollingMixedLibraryKeepsReviewAndStageControlsOnTheirOwnRows() => RunStaAsync(() =>
    {
        var grid = ReadGrid(includeEffect: false);
        var items = Enumerable.Range(0, 32).Select(i => i % 5 == 2
            ? (object)new ExternalLibraryReference($"item{i}", $"External {i}", "External owner", ["location"])
            : new Managed($"Package {i}", i % 2 == 0)).ToArray();
        grid.ItemsSource = items;
        using var host = Show(grid);
        var seen = new Dictionary<DataGridRow,bool>();
        var crossed = false;
        foreach (var item in items.Concat(items.Reverse()))
        {
            grid.ScrollIntoView(item);
            Drain(grid);
            var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(item));
            Assert.Same(item, row.Item);
            if (seen.TryGetValue(row, out var prior) && prior != (item is Managed)) crossed = true;
            seen[row] = item is Managed;
            if (item is Managed mod)
            {
                var box = Assert.Single(Descendants<CheckBox>(row));
                Assert.Equal(mod.CanStage, box.IsEnabled);
                if (!mod.CanStage) Assert.Contains(Descendants<TextBlock>(row), b => b.Text == mod.PendingStateLabel);
            }
            else
            {
                Assert.Empty(Descendants<CheckBox>(row));
                Assert.Contains(Descendants<TextBlock>(row), b => b.Text == "External owner");
            }
        }
        Assert.True(crossed);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PlannedEffectCommandSurvivesChangingGames(bool cns) => RunStaAsync(() =>
    {
        var grid = ReadGrid(includeEffect: true);
        var descriptor = new ModDescriptor("a", "a", "Managed", "source", false, 1);
        var managed = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([descriptor])), () => { });
        ExternalLibraryReference reference = cns
            ? new CnsLibraryRow("hair", "Style", "CNS review", ["item"], ["source"], true)
            : new ExternalLibraryReference("item", "External", "External owner", ["location"]);
        var command = new RelayCommand<ModRowViewModel>(_ => throw new InvalidOperationException("Unexpected action"));
        var window = new Window
        {
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Width = 460, Height = 300,
            Content = grid, DataContext = new { ReviewModChoiceCommand = command }
        };
        try
        {
            grid.ItemsSource = new object[] { managed };
            window.Show();
            Drain(grid);
            var button = Assert.Single(Descendants<Button>(grid), b => b.Command == command);
            Assert.Same(managed, button.CommandParameter);
            // The content changes before WPF retires the previous cell template.
            // Even a collapsed button calls CanExecute on this transition.
            button.DataContext = reference;
            Drain(grid);
            Assert.Null(button.CommandParameter);
            button.ClearValue(FrameworkElement.DataContextProperty);
            grid.ItemsSource = new object[] { reference };
            Drain(grid);
            Assert.Empty(Descendants<CheckBox>(grid));
            Assert.Contains(Descendants<TextBlock>(grid), t => t.Text == "Read-only");
            grid.ItemsSource = new object[] { managed };
            Drain(grid);
            Assert.Same(managed, Assert.Single(Descendants<Button>(grid), b => b.Command == command).CommandParameter);
            Assert.False(managed.StagedEnabled);
        }
        finally { window.Close(); }
    });

    internal static DataGrid ReadGrid(bool includeEffect = false)
    {
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace vm = "clr-namespace:MhwModManager.App.ViewModels";
        var source = XDocument.Load(Path.Combine(AppRoot(), "MainWindow.xaml"))
            .Descendants(w + "DataGrid").Single(e => (string?)e.Attribute(x + "Name") == "ModLibraryGrid");
        var grid = new XElement(w + "DataGrid", new XAttribute(XNamespace.Xmlns + "x", x),
            new XAttribute(XNamespace.Xmlns + "vm", vm.NamespaceName),
            source.Attributes().Where(a => a.Name.LocalName is "IsReadOnly" or "AutoGenerateColumns" or "RowHeight"),
            new XElement(w + "DataGrid.Resources", new XElement(w + "Style", new XAttribute("TargetType", "DataGridRow"))),
            source.Elements().Where(e => e.Name.LocalName is "DataGrid.ItemContainerStyleSelector" or "DataGrid.RowStyle"),
            new XElement(w + "DataGrid.Columns", source.Element(w + "DataGrid.Columns")!.Elements()
                .Where(e => (string?)e.Attribute("Header") == "STAGED ON" ||
                    (includeEffect && (string?)e.Attribute("Header") == "PLANNED EFFECT"))));
        grid.Element(w + "DataGrid.Resources")!.Add(new XElement(w + "Style",
            new XAttribute(x + "Key", "QuietButton"), new XAttribute("TargetType", "Button")));
        var markup = grid.ToString().Replace(vm.NamespaceName, vm.NamespaceName + ";assembly=MHW Mod Manager", StringComparison.Ordinal);
        return (DataGrid)XamlReader.Parse(markup);
    }

    private static string AppRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MhwModManager.sln"))) root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root.FullName, "src", "MhwModManager.App");
    }

    internal static HwndSource Show(FrameworkElement element)
    {
        var host = new HwndSource(new HwndSourceParameters("Disposable mixed library")
        { Width = 460, Height = 300, WindowStyle = 0 });
        host.RootVisual = element;
        Drain(element);
        return host;
    }

    internal static void Drain(FrameworkElement element)
    {
        element.Measure(new Size(460, 300));
        element.Arrange(new Rect(0, 0, 460, 300));
        element.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static async Task RunStaAsync(Action action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completed.SetResult(); }
            catch (Exception error) { completed.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
    }
}
