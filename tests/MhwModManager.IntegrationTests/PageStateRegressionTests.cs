using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Xml.Linq;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class PageStateRegressionTests
{
    private static readonly bool[] CoverageTransitions = [false, true, false];
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static string Standalone(XElement element)
    {
        element.SetAttributeValue(XNamespace.Xmlns + "x", "http://schemas.microsoft.com/winfx/2006/xaml");
        element.Descendants(W + "Style").Attributes("BasedOn").Remove();
        return element.ToString();
    }

    private static XDocument Shell()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MhwModManager.sln"))) dir = dir.Parent;
        return XDocument.Load(Path.Combine(dir!.FullName, "src", "MhwModManager.App", "MainWindow.xaml"));
    }

    [Fact]
    public Task ProfileActionRequiresSelectionAndDisablesAgainAfterClear() =>
        IsolatedWpfSession.RunAsync((_, ct) =>
        {
            var action = Shell().Descendants(W + "Button").Single(e => (string?)e.Attribute("Command") == "{Binding StageProfileCommand}");
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var style = action.Document!.Descendants(W + "Style").Single(e => (string?)e.Attribute(x + "Key") == "ProfileAction");
            Assert.Equal("{StaticResource ProfileAction}", (string?)action.Attribute("Style"));
            action.Attribute("Style")!.Remove();
            style.Attribute(x + "Key")!.Remove();
            action.Add(new XElement(W + "Button.Style", style));
            var button = (Button)XamlReader.Parse(Standalone(action));
            foreach (var selected in new object?[] { null, new object(), null })
            {
                button.DataContext = new { SelectedProfile = selected };
                button.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle, ct);
                button.Measure(new Size(500, 100));
                Assert.Equal(selected != null, button.IsEnabled);
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task GenericCoverageNeverOffersAnEmptyArmorTable() =>
        IsolatedWpfSession.RunAsync((_, ct) =>
        {
            var table = Shell().Descendants(W + "DataGrid").Single(e => (string?)e.Attribute("ItemsSource") == "{Binding OutfitRows}");
            // Exercise the real visibility binding without loading window-only cell templates.
            table.Elements().Where(e => e.Name != W + "DataGrid.Style").Remove();
            var grid = (DataGrid)XamlReader.Parse(Standalone(table));
            foreach (var supported in CoverageTransitions)
            {
                grid.DataContext = new { HasSemanticCoverage = supported };
                grid.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle, ct);
                grid.Measure(new Size(640, 300));
                Assert.Equal(supported ? Visibility.Visible : Visibility.Collapsed, grid.Visibility);
            }
            return Task.CompletedTask;
        });

    [Fact]
    public void SetupAndOperationFeedbackHaveSeparateHomes()
    {
        var shell = Shell();
        var setup = shell.Descendants(W + "TextBlock").Single(e => (string?)e.Attribute("Text") == "CURRENT SETUP").Parent!;
        Assert.Contains(setup.Elements(), e => (string?)e.Attribute("Text") == "{Binding HeaderSummary}");
        Assert.DoesNotContain(setup.Descendants(), e => (string?)e.Attribute("Text") == "{Binding StatusText}");
        var status = shell.Descendants(W + "TextBlock").Single(e => (string?)e.Attribute("Text") == "{Binding StatusText}");
        Assert.Empty(status.Ancestors(W + "TabItem"));
        Assert.Equal("Polite", (string?)status.Attribute("AutomationProperties.LiveSetting"));
    }
}
