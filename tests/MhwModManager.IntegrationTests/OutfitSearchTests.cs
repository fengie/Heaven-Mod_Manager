using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using MhwModManager.App;
using MhwModManager.App.ViewModels;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class OutfitSearchTests
{
    [Fact]
    public Task SearchStaysInOutfits() => RunSta(() =>
    {
        var rows = new[]
        {
            new OutfitRow("Chainmail", "pl014_0000", 1, "", "", null, "Iron")
            {
                Options = [new ArmorOutfitOption("pl014_0000", "A", "Copper weave", "", 2, 0, false)]
            },
            new OutfitRow("Vespoid", "pl007_0000", 0, "", "", null, "")
        };
        var grid = new DataGrid { ItemsSource = rows, IsReadOnly = true, AutoGenerateColumns = false };
        var search = new TextBox();
        search.TextChanged += (_, _) => MainWindow.FilterOutfits(grid, search.Text);
        var panel = new StackPanel { Children = { search, grid } };
        using var host = new HwndSource(new HwndSourceParameters("Outfit search")
            { Width = 460, Height = 300, WindowStyle = 0 }) { RootVisual = panel };
        panel.UpdateLayout();
        string[] queries = [" CHAINmail ", "014_00", "copper weave", "iron"];
        foreach (var query in queries)
        {
            search.Text = query;
            Assert.Same(rows[0], Assert.Single(grid.Items.Cast<OutfitRow>()));
        }
        Assert.True(MainWindow.HandleOutfitKey(Key.F, ModifierKeys.Control, search, grid));
        Assert.Equal(search.Text, search.SelectedText);
        search.Text = "none";
        Assert.Empty(grid.Items.Cast<OutfitRow>());
        search.Clear();
        Assert.Equal(rows, grid.Items.Cast<OutfitRow>());
        search.Visibility = Visibility.Collapsed;
        Assert.False(MainWindow.HandleOutfitKey(Key.F, ModifierKeys.Control, search, grid));
        Assert.False(rows[0].Options[0].IsPreferred);
    });

    [Fact]
    public Task OptionsReachBottomIndependently() => RunSta(() =>
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "MhwModManager.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var xml = XDocument.Load(Path.Combine(root.FullName, "src", "MhwModManager.App", "MainWindow.xaml"));
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var tab = xml.Descendants(w+"TabItem").Single(t => (string?)t.Attribute("Header") == "Outfit options");
        var markup = new XElement(w+"StackPanel", new XAttribute(XNamespace.Xmlns+"x", x),
            new XElement(w+"StackPanel.Resources", new XElement(w+"Style", new XAttribute("TargetType","Button"))),
            tab.Descendants(w+"ScrollViewer").Single());
        var panel = (StackPanel)XamlReader.Parse(markup.ToString());
        var options = Enumerable.Range(1, 30).Select(i =>
            new ArmorOutfitOption("pl007_0000", i.ToString(System.Globalization.CultureInfo.InvariantCulture), $"Option {i}", "", 2, 0, false)).ToArray();
        panel.DataContext = new OutfitRow("Vespoid","pl007_0000",30,"","",null,"") { Options = options };
        var outer = new ScrollViewer { Content = panel, Height = 300, Width = 460 };
        using var host = new HwndSource(new HwndSourceParameters("Outfit options")
            { Width = 460, Height = 300, WindowStyle = 0 }) { RootVisual = outer };
        void Layout()
        {
            outer.Measure(new Size(460,300));
            outer.Arrange(new Rect(0,0,460,300));
            outer.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            outer.UpdateLayout();
        }
        Layout();
        var scroll = Assert.IsType<ScrollViewer>(panel.Children[0]);
        var body = Assert.IsType<StackPanel>(scroll.Content);
        var list = Assert.Single(body.Children.OfType<ItemsControl>());
        Assert.Equal(30, list.Items.Count);
        Assert.True(scroll.ScrollableHeight > 0);
        var end = body.Children.OfType<Button>().Single();
        scroll.ScrollToBottom();
        Layout();
        Assert.Equal(scroll.ScrollableHeight, scroll.VerticalOffset, 1);
        Assert.InRange(end.TranslatePoint(new Point(0,end.ActualHeight), scroll).Y, 1, scroll.ActualHeight + 1);
        Assert.Equal(0, outer.VerticalOffset);
        scroll.ScrollToTop();
        Layout();
        Assert.Equal(0, scroll.VerticalOffset);
    });

    private static async Task RunSta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception error) { done.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
    }
}
