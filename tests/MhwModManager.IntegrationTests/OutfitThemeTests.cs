using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class OutfitThemeTests
{
    private static readonly int[] TabOrder = [0, 1, 0];
    private static readonly string[] OutfitSources = ["Original source", "Dedicated outfit"];

    [Fact]
    public Task AppearanceChangesLiveAndSurvivesReopen() => RunStaAsync(() =>
    {
        var resources = ReadTheme();
        var tabs = new TabControl { Resources = resources };
        using var host = Show(tabs);
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".txt");
        var deviceLight = false;
        try
        {
            var theme = new MhwModManager.App.WorkspaceTheme(resources, file, () => deviceLight);
            foreach (var role in resources.Keys.OfType<string>().Where(key => !key.StartsWith("Light", StringComparison.Ordinal)))
                if (resources[role] is SolidColorBrush)
                    Assert.IsType<SolidColorBrush>(resources["Light" + role]);
            var dark = ColorOf(tabs.Background);
            Assert.True(theme.Save("Light"));
            Drain(tabs);
            Assert.NotEqual(dark, ColorOf(tabs.Background));
            Assert.Equal(ColorOf(resources["LightPanel"]), ColorOf(tabs.Background));
            Assert.Equal(ColorOf(resources["LightText"]), ColorOf(tabs.Foreground));
            Assert.True(new MhwModManager.App.WorkspaceTheme(ReadTheme(), file, () => false).IsLight);
            Assert.True(theme.Save("Device"));
            Drain(tabs);
            Assert.Equal(dark, ColorOf(tabs.Background));
            deviceLight = true;
            theme.Refresh();
            Drain(tabs);
            Assert.NotEqual(dark, ColorOf(tabs.Background));
            Assert.True(theme.Save("Dark"));
            Assert.False(theme.Save("unknown"));
            Drain(tabs);
            Assert.Equal(dark, ColorOf(tabs.Background));
        }
        finally { File.Delete(file); }
    });

    [Fact]
    public void WorkspaceUsesNamedBrushesForEverySurface()
    {
        var main = XDocument.Load(Path.Combine(AppRoot(), "MainWindow.xaml"));
        Assert.DoesNotContain(main.Descendants().Attributes(), a => a.Value.StartsWith('#'));
        var seal = main.Descendants().Single(e => (string?)e.Attribute("Text") == "UM");
        Assert.Equal("{DynamicResource SealText}", (string?)seal.Attribute("Foreground"));
        Assert.Equal("{DynamicResource Seal}", (string?)seal.Parent!.Attribute("Background"));
    }

    [Fact]
    public Task OutfitFeedbackKeepsTheCompleteReasonReadableAndHidesWhenIrrelevant() => RunStaAsync(() =>
    {
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var main = XDocument.Load(Path.Combine(AppRoot(), "MainWindow.xaml"));
        var control = main.Descendants(w + "TextBox").Single(element =>
            (string?)element.Attribute("AutomationProperties.Name") == "Outfit action result");
        var panel = (StackPanel)XamlReader.Parse(new XElement(w + "StackPanel",
            new XAttribute(XNamespace.Xmlns + "x", x),
            new XElement(w + "StackPanel.Resources", ThemeMarkup()), control).ToString());
        var reason = string.Join(Environment.NewLine, Enumerable.Repeat("The chosen source needs a verified repair before applying.", 30));
        panel.DataContext = new { OutfitFeedback = reason, HasSemanticCoverage = true };
        using var host = Show(panel);
        var text = Assert.IsType<TextBox>(Assert.Single(panel.Children.Cast<UIElement>()));
        Assert.Equal(Visibility.Visible, text.Visibility);
        Assert.True(text.IsReadOnly);
        Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
        Assert.InRange(text.ActualHeight, 1, 104);
        text.ScrollToEnd();
        Drain(panel);
        Assert.True(text.VerticalOffset > 0);
        text.SelectAll();
        Assert.Equal(reason, text.SelectedText);
        panel.DataContext = new { OutfitFeedback = string.Empty, HasSemanticCoverage = true };
        Drain(panel);
        Assert.Equal(Visibility.Collapsed, text.Visibility);
        panel.DataContext = new { OutfitFeedback = reason, HasSemanticCoverage = false };
        Drain(panel);
        Assert.Equal(Visibility.Collapsed, text.Visibility);
    });

    [Fact]
    public Task NestedOutfitTabsUseTheThemeSurfaceAndKeepBothPagesReachable() => RunStaAsync(() =>
    {
        var resources = ReadTheme();
        var first = new TextBlock { Text = "Available outfit choices" };
        var second = new TextBlock { Text = "Current deployed pieces" };
        var tabs = new TabControl { Resources = resources };
        tabs.Items.Add(new TabItem { Header = "Outfit options", Content = first });
        tabs.Items.Add(new TabItem { Header = "Armor details", Content = second });
        using var host = Show(tabs);
        Assert.Equal(ColorOf(resources["Panel"]), ColorOf(tabs.Background));
        Assert.Equal(ColorOf(resources["Text"]), ColorOf(tabs.Foreground));
        var page = tabs.Template.FindName("SelectedPage", tabs);
        Assert.Equal(ColorOf(resources["Panel"]), ColorOf(Assert.IsType<Border>(page).Background));
        foreach (var index in TabOrder)
        {
            tabs.SelectedIndex = index;
            Drain(tabs);
            Assert.Same(index == 0 ? first : second, tabs.SelectedContent);
            var presenter = Assert.IsType<ContentPresenter>(tabs.Template.FindName("PART_SelectedContentHost", tabs));
            Assert.Same(tabs.SelectedContent, presenter.Content);
            Assert.True(presenter.ActualHeight > 0);
        }
    });

    [Fact]
    public Task OutfitCellsUseThePaletteWhenSelectedAndRetainTheFocusCue() => RunStaAsync(() =>
    {
        var resources = ReadTheme();
        var grid = new DataGrid
        {
            Resources = resources, AutoGenerateColumns = false,
            ItemsSource = OutfitSources,
            SelectionMode = DataGridSelectionMode.Single
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "Outfit", Binding = new Binding(".") });
        using var host = Show(grid);
        grid.SelectedIndex = 0;
        Drain(grid);
        var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(0));
        var cell = Assert.Single(Descendants<DataGridCell>(row));
        Assert.True(cell.IsSelected);
        Assert.Equal(ColorOf(resources["Text"]), ColorOf(cell.Foreground));
        Assert.Equal(ColorOf(resources["AccentDim"]), ColorOf(cell.Background));
        Assert.Contains(Descendants<Border>(cell), border =>
            border.Background is SolidColorBrush brush && brush.Color == ColorOf(resources["AccentDim"]));
        grid.UnselectAll();
        Drain(grid);
        Assert.False(cell.IsSelected);
        Assert.Equal(Colors.Transparent, ColorOf(cell.Background));
        // Native keyboard focus is verified on the receiving app separately.
        var trigger = Assert.Single(cell.Style.Triggers.OfType<Trigger>(), candidate =>
            candidate.Property == UIElement.IsKeyboardFocusWithinProperty);
        var setter = Assert.Single(trigger.Setters.OfType<Setter>(), candidate =>
            candidate.Property == Control.BorderBrushProperty);
        Assert.Equal("FocusRing", Assert.IsType<DynamicResourceExtension>(setter.Value).ResourceKey);
    });

    private static string AppRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MhwModManager.sln"))) root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root.FullName, "src", "MhwModManager.App");
    }

    private static ResourceDictionary ReadTheme() => (ResourceDictionary)XamlReader.Parse(ThemeMarkup().ToString());

    private static XElement ThemeMarkup()
    {
        var source = XDocument.Load(Path.Combine(AppRoot(), "App.xaml"));
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var entries = source.Root!.Element(w + "Application.Resources")!.Elements().Where(element =>
            element.Name == w + "Color" || element.Name == w + "SolidColorBrush" ||
            element.Name == w + "Style" && element.Attribute(x + "Key") is null &&
            (string?)element.Attribute("TargetType") is "TabControl" or "TextBox" or "DataGrid" or "DataGridRow" or "DataGridCell" or "DataGridColumnHeader");
        return new XElement(w + "ResourceDictionary", new XAttribute(XNamespace.Xmlns + "x", x), entries);
    }

    private static Color ColorOf(object value) => Assert.IsType<SolidColorBrush>(value).Color;

    private static HwndSource Show(FrameworkElement element)
    {
        var host = new HwndSource(new HwndSourceParameters("Disposable outfit theme fixture")
        { Width = 460, Height = 300, WindowStyle = 0 });
        host.RootVisual = element;
        Drain(element);
        return host;
    }

    private static void Drain(FrameworkElement element)
    {
        element.Measure(new Size(460, 300));
        element.Arrange(new Rect(0, 0, 460, 300));
        element.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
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
