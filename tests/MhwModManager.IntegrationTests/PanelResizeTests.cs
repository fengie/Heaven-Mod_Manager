using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Xml.Linq;
using MhwModManager.App;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class PanelResizeTests
{
    [Fact]
    public Task IndependentGripsResizeScrollAndResetWithoutChangingSelection() =>
        IsolatedWpfSession.RunAsync((_, _) =>
        {
            var card = new ScrollViewer { Content = new Border { Height = 140 } };
            var upper = new ResizePane { Child = card };
            var items = new DataGrid { MaxHeight = 275, ItemsSource = Enumerable.Range(1,134).Select(i => new { Number = i }).ToList(),
                SelectedIndex = 3, IsReadOnly = true };
            var lower = new ResizePane { Child = items };
            var stack = new StackPanel { Children = { upper, lower } };
            var page = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            using var host = new HwndSource(new HwndSourceParameters("Pane sizing", 850, 700)
                { WindowStyle = unchecked((int)0x80000000) }) { RootVisual = page };
            void Layout()
            {
                page.Measure(new Size(800,650));
                page.Arrange(new Rect(0,0,800,650));
                page.UpdateLayout();
            }
            Layout();
            var selection = items.SelectedItem;
            Assert.NotNull(selection);
            Assert.Equal(275, items.ActualHeight, 1);
            var originalWidth = items.ActualWidth;
            var vertical = (Thumb)VisualTreeHelper.GetChild(upper, 1);
            var both = (Thumb)VisualTreeHelper.GetChild(lower, 3);
            Assert.True(vertical.ActualWidth > 0 && both.ActualHeight > 0);
            Assert.Same(vertical, upper.InputHitTest(vertical.TranslatePoint(new Point(5,5), upper)));
            Assert.Same(both, lower.InputHitTest(both.TranslatePoint(new Point(5,5), lower)));
            void Drag(Thumb grip, double dx, double dy, bool cancel = false)
            {
                grip.RaiseEvent(new DragStartedEventArgs(2,2) { RoutedEvent = Thumb.DragStartedEvent });
                grip.RaiseEvent(new DragDeltaEventArgs(dx,dy) { RoutedEvent = Thumb.DragDeltaEvent });
                Layout();
                grip.RaiseEvent(new DragCompletedEventArgs(dx,dy,cancel) { RoutedEvent = Thumb.DragCompletedEvent });
                Layout();
            }
            Drag(vertical,0,-64);
            Assert.True(card.ScrollableHeight > 0);
            Assert.Equal(275, items.ActualHeight, 1);
            Drag(both,-120,120);
            Assert.Equal(395, items.ActualHeight, 1);
            Assert.Equal(originalWidth-120, items.ActualWidth, 1);
            Drag(both,0,-80,true);
            Assert.Equal(395, items.ActualHeight, 1);
            both.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left)
                { RoutedEvent = Control.PreviewMouseDoubleClickEvent });
            Layout();
            Assert.Equal(275, items.ActualHeight, 1);
            Assert.Equal(originalWidth, items.ActualWidth, 1);
            Assert.Same(selection, items.SelectedItem);
            Drag(both,0,340);
            Assert.True(page.ScrollableHeight > 0);
            card.ScrollToBottom();
            Layout();
            card.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,0,-120)
                { RoutedEvent = Mouse.PreviewMouseWheelEvent });
            Layout();
            Assert.True(page.VerticalOffset > 0);
            return Task.CompletedTask;
        });

    [Fact]
    public void WorkspaceAndAdvancedTabsExposeAdjustableContent()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName,"MhwModManager.sln"))) root = root.Parent;
        Assert.NotNull(root);
        foreach (var file in new[] {"MainWindow.xaml","WorkflowWindow.xaml"})
        {
            var doc = XDocument.Load(Path.Combine(root.FullName,"src","MhwModManager.App",file));
            foreach (var tab in doc.Descendants().Where(e => e.Name.LocalName == "TabItem"))
                Assert.Contains(tab.Descendants(), e => e.Name.LocalName is "ResizePane" or "GridSplitter");
            foreach (var grid in doc.Descendants().Where(e => e.Name.LocalName == "DataGrid" &&
                         (string?)e.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Name") != "ModLibraryGrid"))
                Assert.Contains(grid.Ancestors(), e => e.Name.LocalName == "ResizePane");
        }
    }
}
