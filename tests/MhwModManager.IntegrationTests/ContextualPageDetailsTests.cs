using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using MhwModManager.App;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class ContextualPageDetailsTests
{
    private static readonly double[] SavedHeaderWidths = [72d, 76d, 1d, 184d];

    [Theory]
    [InlineData(1d)]
    [InlineData(1.5d)]
    [InlineData(2d)]
    public Task LibraryHeadersFitAfterNarrowSavedWidthsAreRestored(double scale) => RunStaAsync(() =>
    {
        var (theme, main) = ReadWorkspaceMarkup();
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var resources = theme.Root!.Element(w + "Application.Resources")!;
        var headerStyle = resources.Elements(w + "Style")
            .Single(style => (string?)style.Attribute("TargetType") == "DataGridColumnHeader");
        var dictionary = (ResourceDictionary)XamlReader.Parse(new XElement(w + "ResourceDictionary",
            new XAttribute(XNamespace.Xmlns + "x", x), resources.Elements().Where(element =>
                element.Name == w + "Color" || element.Name == w + "SolidColorBrush"), headerStyle).ToString());
        var declarations = main.Descendants().Where(element =>
            (string?)element.Attribute("Header") is "STAGED ON" or "LOAD ORDER" or "INSTALLED FROM" or "PLANNED EFFECT").ToArray();
        Assert.Equal(5, declarations.Length);
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, Width = 760, Height = 150,
            ColumnHeaderStyle = (Style)dictionary[typeof(System.Windows.Controls.Primitives.DataGridColumnHeader)],
            LayoutTransform = new ScaleTransform(scale, scale)
        };
        foreach (var declaration in declarations)
        {
            var column = new DataGridTextColumn
            {
                Header = (string)declaration.Attribute("Header")!,
                Width = (DataGridLength)new DataGridLengthConverter().ConvertFromInvariantString(
                    (string)declaration.Attribute("Width")!)!
            };
            if (declaration.Attribute("MinWidth") is { } minimum)
                column.MinWidth = double.Parse(minimum.Value, System.Globalization.CultureInfo.InvariantCulture);
            AutomationProperties.SetAutomationId(column, "Header" + grid.Columns.Count);
            grid.Columns.Add(column);
        }
        grid.Items.Add(new { Value = 1 });
        var layout = new WorkspaceModColumns(grid);
        using var fixture = new HwndSource(new HwndSourceParameters("Header fit fixture")
        {
            Width = (int)(760 * scale), Height = (int)(150 * scale), WindowStyle = 0
        });
        fixture.RootVisual = grid;
        // Exercise the actual settings-restoration path, including pre-fix widths.
        foreach (var savedWidth in SavedHeaderWidths)
        {
            layout.Apply(grid.Columns.Select(column => new WorkspaceModColumn(
                AutomationProperties.GetAutomationId(column), savedWidth)).ToArray());
            foreach (var column in grid.Columns)
                column.SortDirection = System.ComponentModel.ListSortDirection.Ascending;
            grid.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            grid.UpdateLayout();
            foreach (var column in grid.Columns)
            {
                var header = VisualDescendants(grid)
                    .OfType<System.Windows.Controls.Primitives.DataGridColumnHeader>()
                    .Single(element => ReferenceEquals(element.Column, column));
                var text = new FormattedText((string)column.Header,
                    System.Globalization.CultureInfo.InvariantCulture, header.FlowDirection,
                    new Typeface(header.FontFamily, header.FontStyle, header.FontWeight, header.FontStretch),
                    header.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(header).PixelsPerDip);
                var needed = Math.Ceiling(text.WidthIncludingTrailingWhitespace +
                    header.Padding.Left + header.Padding.Right + 16); // Retain room for the sort cue.
                Assert.True(column.ActualWidth >= needed,
                    $"{column.Header}: saved {savedWidth}, scale {scale}, needs {needed}, has {column.ActualWidth}");
            }
        }
    });

    [Fact]
    public Task CatalogSummaryAndGuidanceScrollWithoutWrappingTheFileGridInASecondScroller() => RunStaAsync(() =>
    {
        var (theme, main) = ReadWorkspaceMarkup();
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var summary = main.Descendants(w + "TextBox")
            .Single(item => (string?)item.Attribute("AutomationProperties.Name") == "Selected mod summary");
        var guidance = main.Descendants(w + "ScrollViewer")
            .Single(item => (string?)item.Attribute("AutomationProperties.Name") == "Catalog installation guidance");
        var files = main.Descendants(w + "DataGrid")
            .Single(item => (string?)item.Attribute("AutomationProperties.Name") == "Exact provider files");
        Assert.Empty(files.Ancestors(w + "ScrollViewer"));

        var resources = theme.Root!.Element(w + "Application.Resources")!.Elements()
            .Where(item => item.Name == w + "Color" || (string?)item.Attribute(x + "Key") is "ContextDetailLine" or "Text" or "Muted");
        var markup = new XElement(w + "StackPanel", new XAttribute(XNamespace.Xmlns + "x", x),
            new XElement(w + "StackPanel.Resources", resources), summary, guidance);
        var panel = (StackPanel)XamlReader.Parse(markup.ToString());
        var prose = string.Join("\n", Enumerable.Repeat("A long synthetic provider description.", 30)) + "\nDescription ends.";
        var help = string.Join("\n", Enumerable.Repeat("A long synthetic explanation of the selected file.", 30));
        panel.DataContext = new { SelectedCatalogItem = new { Summary = prose },
            CatalogInstallGuidance = help, CatalogStatusText = "Final status" };
        using var fixture = new HwndSource(new HwndSourceParameters("Scrollable catalog card fixture")
        {
            Width = 270, Height = 220, WindowStyle = 0
        });
        fixture.RootVisual = panel;
        panel.Measure(new Size(270, 220));
        panel.Arrange(new Rect(0, 0, 270, 220));
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        var summaryBox = Assert.IsType<TextBox>(panel.Children[0]);
        var guidanceScroll = Assert.IsType<ScrollViewer>(panel.Children[1]);
        summaryBox.ScrollToEnd();
        guidanceScroll.ScrollToBottom();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.True(summaryBox.VerticalOffset > 0);
        Assert.True(guidanceScroll.VerticalOffset > 0);
        Assert.True(summaryBox.IsReadOnly);
        summaryBox.SelectAll();
        Assert.Equal(prose, summaryBox.SelectedText);
        var guidanceContent = Assert.IsType<StackPanel>(guidanceScroll.Content);
        Assert.Equal("Final status", Assert.IsType<TextBlock>(guidanceContent.Children[1]).Text);
    });

    [Fact]
    public Task ProfileAndSupportActionsWrapInsideANarrowWorkspace() => RunStaAsync(() =>
    {
        var (_, main) = ReadWorkspaceMarkup();
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        foreach (var (name, count) in new[] { ("Profile actions", 3), ("Support actions", 4) })
        {
            var controls = new XElement(main.Descendants(w + "WrapPanel")
                .Single(item => (string?)item.Attribute("AutomationProperties.Name") == name));
            foreach (var button in controls.Descendants(w + "Button")) button.Attribute("Style")?.Remove();
            var panel = (WrapPanel)XamlReader.Parse(controls.ToString());
            panel.Measure(new Size(178, 400));
            panel.Arrange(new Rect(0, 0, 178, panel.DesiredSize.Height));
            Assert.Equal(count, panel.Children.Count);
            if (name == "Profile actions")
                Assert.Contains(panel.Children.Cast<Button>(), button => Equals(button.Content, "Export Mod List"));
            var slots = panel.Children.Cast<Button>().Select(System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot).ToArray();
            Assert.True(slots[^1].Top > slots[0].Top);
            Assert.All(slots, slot => Assert.InRange(slot.Right, 1, 178));
        }
    });

    [Fact]
    public Task OperationStatusUsesBothThemePalettesAcrossTabs() => RunStaAsync(() =>
    {
        var (theme, main) = ReadWorkspaceMarkup();
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var status = main.Descendants(w + "TextBlock")
            .Single(item => (string?)item.Attribute("AutomationProperties.Name") == "Operation status");
        var footer = status.Ancestors(w + "Border").First();
        var markup = new XElement(w + "DockPanel", new XAttribute(XNamespace.Xmlns + "x", x),
            new XElement(w + "DockPanel.Resources",
                theme.Descendants(w + "Color"), theme.Descendants(w + "SolidColorBrush")),
            new XElement(w + "Border", new XAttribute("DockPanel.Dock", "Bottom"),
                new XAttribute(footer.Attribute("Background")!), status),
            new XElement(w + "TabControl", new XElement(w + "TabItem", new XAttribute("Header", "Coverage")),
                new XElement(w + "TabItem", new XAttribute("Header", "Mods"))));
        var panel = (DockPanel)XamlReader.Parse(markup.ToString());
        var background = Assert.IsType<Border>(panel.Children[0]);
        var text = Assert.IsType<TextBlock>(background.Child);
        var tabs = Assert.IsType<TabControl>(panel.Children[1]);
        using var fixture = new HwndSource(new HwndSourceParameters("Operation status contrast")
            { Width = 420, Height = 320, WindowStyle = 0 });
        fixture.RootVisual = panel;
        panel.DataContext = new { StatusText = "Inspect shared files" };
        for (var mode = 0; mode < 2; mode++)
        {
            if (mode == 1)
            {
                panel.Resources["Bg"] = panel.Resources["LightBg"];
                panel.Resources["Text"] = panel.Resources["LightText"];
            }
            for (var page = 0; page < 2; page++)
            {
                tabs.SelectedIndex = page;
                panel.Measure(new Size(420, 320));
                panel.Arrange(new Rect(0, 0, 420, 320));
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal("Inspect shared files", text.Text);
                Assert.True(text.IsVisible && text.ActualHeight > 0);
                Assert.Equal(Assert.IsType<SolidColorBrush>(panel.Resources["Bg"]).Color, Assert.IsType<SolidColorBrush>(background.Background).Color);
                Assert.Equal(Assert.IsType<SolidColorBrush>(panel.Resources["Text"]).Color, Assert.IsType<SolidColorBrush>(text.Foreground).Color);
            }
        }
    });

    [Fact]
    public Task LongApplyAndLaunchResultsCanBeExpandedScrolledAndSelected() => RunStaAsync(() =>
    {
        var (theme, main) = ReadWorkspaceMarkup();
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var lineStyle = theme.Descendants(w + "Style")
            .Single(item => (string?)item.Attribute(x + "Key") == "ContextDetailLine");
        var details = main.Descendants(w + "Expander")
            .Where(item => (string?)item.Attribute("AutomationProperties.AutomationId") is "LastApplyResult" or "LastLaunchResult")
            .ToArray();
        Assert.Equal(2, details.Length);
        var markup = new XElement(w + "StackPanel", new XAttribute(XNamespace.Xmlns + "x", x),
            new XElement(w + "StackPanel.Resources",
                new XElement(w + "SolidColorBrush", new XAttribute(x + "Key", "Text"), new XAttribute("Color", "White")),
                lineStyle), details);
        foreach (var pane in markup.Descendants().Where(e => e.Name.LocalName == "ResizePane").ToList())
            pane.Name = XName.Get("ResizePane", $"clr-namespace:MhwModManager.App;assembly={typeof(MhwModManager.App.ResizePane).Assembly.GetName().Name}");
        var panel = (StackPanel)XamlReader.Parse(markup.ToString());
        var apply = string.Join("\n", Enumerable.Repeat("A very long synthetic apply result with a file path and a reason.", 30))
            + "\nLast apply detail";
        var launch = string.Join("\n", Enumerable.Repeat("A very long synthetic launch result with a different outcome.", 30))
            + "\nLast launch detail";
        panel.DataContext = new { ApplyFeedback = apply, LaunchFeedback = launch };
        using var fixture = new HwndSource(new HwndSourceParameters("Operation result layout fixture")
        {
            Width = 420, Height = 320, WindowStyle = 0
        });
        fixture.RootVisual = panel;

        foreach (var (expander, expected) in panel.Children.OfType<Expander>().Zip(new[] { apply, launch }))
        {
            Assert.False(expander.IsExpanded);
            Assert.Equal(expected, AutomationProperties.GetHelpText(expander));
            var peer = new ExpanderAutomationPeer(expander);
            ((System.Windows.Automation.Provider.IExpandCollapseProvider)peer).Expand();
            panel.Measure(new Size(420, 320));
            panel.Arrange(new Rect(0, 0, 420, 320));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            var message = Assert.IsType<TextBox>(Assert.IsType<MhwModManager.App.ResizePane>(expander.Content).Child);
            Assert.True(message.IsReadOnly);
            Assert.True(message.Focusable);
            Assert.Equal(TextWrapping.Wrap, message.TextWrapping);
            Assert.InRange(message.ActualHeight, 1, 112);
            message.ScrollToEnd();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(message.VerticalOffset > 0);
            message.SelectAll();
            Assert.Equal(expected, message.SelectedText);
            ((System.Windows.Automation.Provider.IExpandCollapseProvider)peer).Collapse();
        }

        panel.DataContext = new { ApplyFeedback = string.Empty, LaunchFeedback = launch };
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        Assert.Equal(Visibility.Collapsed, Assert.IsType<Expander>(panel.Children[0]).Visibility);
        Assert.Equal(Visibility.Visible, Assert.IsType<Expander>(panel.Children[1]).Visibility);
    });

    [Fact]
    public Task ExpandedDetailsFollowTheCurrentPageAndItsSelectedItem() => RunStaAsync(VerifyPageDetails);

    [Fact]
    public Task CatalogResultsAndExactFilesUseTheAvailablePaneWidths() => RunStaAsync(() =>
    {
        var (theme, main) = ReadWorkspaceMarkup();
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var windowWidth = int.Parse((string)main.Root!.Attribute("MinWidth")!, System.Globalization.CultureInfo.InvariantCulture);
        var paneWidth = windowWidth - 236 - 52 - 12;
        var resultWidth = Math.Floor(paneWidth * 1.45 / 2.45);
        var grids = new[]
        {
            (Name: "Provider catalog results", Width: resultWidth),
            (Name: "Exact provider files", Width: paneWidth - resultWidth - 28)
        };
        foreach (var (name, width) in grids)
        {
            var element = new XElement(main.Descendants(w + "DataGrid")
                .Single(e => (string?)e.Attribute("AutomationProperties.Name") == name));
            element.Attribute("ItemsSource")!.Remove();
            element.Attribute("SelectedItem")!.Remove();
            element.Attribute("Visibility")!.Remove();
            element.AddFirst(new XElement(w + "DataGrid.Resources",
                theme.Descendants(w + "Color"), theme.Descendants(w + "SolidColorBrush")));
            var grid = (DataGrid)XamlReader.Parse(element.ToString());
            using var fixture = new HwndSource(new HwndSourceParameters("Catalog layout fixture")
            {
                Width = (int)width, Height = 250, WindowStyle = 0
            });
            grid.Width = width;
            grid.Height = 250;
            grid.Items.Add(new
            {
                Name = "Example exact provider file with a long title to wrap.zip",
                Summary = "Synthetic summary", Author = "Author", Category = "Gameplay", Downloads = "100",
                Provider = "Example provider", Version = "1.2.3", CacheState = "Fresh", Updated = "2026-12-04",
                Size = "512 KiB", Uploaded = "2026-12-03", ThumbnailUri = (Uri?)null
            });
            fixture.RootVisual = grid;
            grid.ApplyTemplate();
            grid.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            grid.UpdateLayout();
            Assert.All(grid.Columns, column => Assert.True(column.Width.IsStar));
            Assert.InRange(grid.Columns[0].ActualWidth, width * 0.5, width);
            Assert.InRange(grid.Columns.Sum(column => column.ActualWidth), width * 0.85, width);
        }
    });

    [Fact]
    public Task ModInspectorKeepsWrappedComponentLabelsInsideItsDock() => RunStaAsync(() =>
    {
        var (theme, main) = ReadWorkspaceMarkup();
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace client = $"clr-namespace:MhwModManager.App;assembly={typeof(MhwModManager.App.MainWindow).Assembly.GetName().Name}";
        var paneMarkup = new XElement(main.Descendants(w + "Border")
            .Single(border => (string?)border.Attribute(x + "Name") == "ModDetailsPane"));
        paneMarkup.Attribute("Visibility")!.Remove();

        var palette = theme.Root!.Element(w + "Application.Resources")!.Elements()
            .Where(item => item.Name == w + "Color" || item.Name == w + "SolidColorBrush" ||
                (string?)item.Attribute(x + "Key") == "SectionTitle");
        var template = main.Descendants(w + "DataTemplate")
            .Single(element => (string?)element.Attribute(x + "Key") == "ModDetailsTemplate");
        var dockMarkup = new XElement(w + "Grid", new XAttribute(XNamespace.Xmlns + "x", x),
            new XAttribute(XNamespace.Xmlns + "client", client),
            new XElement(w + "Grid.Resources", palette,
                new XElement(client + "SafeImageSourceConverter", new XAttribute(x + "Key", "SafeImage")), template),
            paneMarkup);
        var dock = (Grid)XamlReader.Parse(dockMarkup.ToString());
        var pane = (Border)dock.Children[0];
        const string longLabel = "Weathered expedition lantern with a long package name for the optional lighting component";
        const string shortLabel = "Base lantern";
        var parts = new[]
        {
            new StagingPart(shortLabel, "Main", "Source package") { Enabled = true },
            new StagingPart(longLabel, "Optional", "Optional lighting package")
        };
        var galleryPaths = new ObservableCollection<string>();
        var selectedPackage = new InspectorPackage("Expedition Toolkit", galleryPaths, parts);
        pane.DataContext = new { SelectedLibraryItem = selectedPackage };
        const double height = 460;
        foreach (var width in new[] { MhwModManager.App.WorkspaceLayout.MinimumModDetailsWidth,
                     MhwModManager.App.WorkspaceLayout.DefaultModDetailsWidth })
        {
            dock.Measure(new Size(width, height));
            dock.Arrange(new Rect(0, 0, width, height));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            dock.UpdateLayout();

            var visuals = VisualDescendants(pane).ToArray();
            var heading = Assert.Single(visuals.OfType<TextBlock>(), text => text.Text == "Possible parent relationships");
            Assert.Equal(AutomationHeadingLevel.Level3, AutomationProperties.GetHeadingLevel(heading));
            var attach = visuals.OfType<Button>().Where(button => Equals(button.Content, "Attach as add-on")).ToArray();
            Assert.Collection(attach,
                button => Assert.Equal("Attach as add-on to Expedition Base", UIElementAutomationPeer.CreatePeerForElement(button)!.GetName()),
                button => Assert.Equal("Attach as add-on to Alternate Base", UIElementAutomationPeer.CreatePeerForElement(button)!.GetName()));
            Assert.NotSame(attach[0].CommandParameter, attach[1].CommandParameter);
            var secondTitle = Assert.Single(visuals.OfType<TextBlock>(), text => text.Text == "Alternate Base");
            Assert.True(Bounds(attach[0]).Bottom < Bounds(secondTitle).Top);
            Assert.True(Bounds(secondTitle).Bottom < Bounds(attach[1]).Top);
            var gallery = Assert.Single(visuals.OfType<Expander>());
            Assert.Equal(Visibility.Collapsed, gallery.Visibility);
            Assert.False(gallery.IsExpanded);
            galleryPaths.Add("synthetic-preview.png");
            Assert.Equal(Visibility.Visible, gallery.Visibility);
            var galleryPeer = UIElementAutomationPeer.CreatePeerForElement(gallery)!;
            Assert.Equal("Preview gallery", galleryPeer.GetName());
            var galleryAction = Assert.IsAssignableFrom<System.Windows.Automation.Provider.IExpandCollapseProvider>(
                galleryPeer.GetPattern(PatternInterface.ExpandCollapse));
            galleryAction.Expand();
            Assert.True(gallery.IsExpanded);
            Assert.True(selectedPackage.IsPreviewGalleryExpanded);
            galleryAction.Collapse();
            Assert.False(selectedPackage.IsPreviewGalleryExpanded);

            var boxes = visuals.OfType<CheckBox>().ToArray();
            Assert.Equal(2, boxes.Length);
            Assert.Equal(new[] { shortLabel, longLabel }, boxes.Select(box =>
                UIElementAutomationPeer.CreatePeerForElement(box)!.GetName()));
            Assert.All(boxes, box => Assert.True(box.Focusable && box.IsTabStop && box.IsEnabled &&
                box.ActualWidth >= 32 && box.ActualHeight >= 32));
            var shortText = Assert.Single(visuals.OfType<TextBlock>(), text => text.Text == shortLabel);
            var longText = Assert.Single(visuals.OfType<TextBlock>(), text => text.Text == longLabel);
            Assert.True(longText.ActualHeight > shortText.ActualHeight);
            var firstToggle = Bounds(boxes[0]);
            Assert.True(Bounds(attach[1]).Bottom < firstToggle.Top);
            var secondToggle = Bounds(boxes[1]);
            var shortBounds = Bounds(shortText);
            var longBounds = Bounds(longText);
            Assert.Equal(firstToggle.Left, secondToggle.Left, precision: 1);
            Assert.Equal(shortBounds.Left, longBounds.Left, precision: 1);
            Assert.True(secondToggle.Top > firstToggle.Top);
            Assert.True(secondToggle.Right < longBounds.Left);
            Assert.InRange(longBounds.Right, longBounds.Left + 1, width);
            Assert.Equal(FontWeights.SemiBold, shortText.FontWeight);
            Assert.Equal(FontWeights.Normal, longText.FontWeight);
            var toggle = Assert.IsAssignableFrom<System.Windows.Automation.Provider.IToggleProvider>(
                UIElementAutomationPeer.CreatePeerForElement(boxes[1])!.GetPattern(PatternInterface.Toggle));
            toggle.Toggle();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(parts[1].Enabled);
            Assert.Equal(FontWeights.SemiBold, longText.FontWeight);
            toggle.Toggle();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.False(parts[1].Enabled);
            Assert.Equal(FontWeights.Normal, longText.FontWeight);
            galleryPaths.Clear();
            Assert.Equal(Visibility.Collapsed, gallery.Visibility);
        }

        galleryPaths.Add("synthetic-preview.png");
        var firstGallery = Assert.Single(VisualDescendants(pane).OfType<Expander>());
        firstGallery.SetCurrentValue(Expander.IsExpandedProperty, true);
        Assert.True(selectedPackage.IsPreviewGalleryExpanded);

        var secondPackage = new InspectorPackage("Other package", ["other-preview.png"], parts);
        Assert.False(SelectGallery(secondPackage).IsExpanded);
        Assert.True(SelectGallery(selectedPackage).IsExpanded);

        Expander SelectGallery(InspectorPackage package)
        {
            pane.DataContext = new { SelectedLibraryItem = package };
            dock.UpdateLayout();
            return Assert.Single(VisualDescendants(pane).OfType<Expander>());
        }

        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(pane)
            .TransformBounds(new Rect(element.RenderSize));
    });

    private sealed class InspectorPackage(string displayName,
        ObservableCollection<string> galleryPaths, StagingPart[] parts)
    {
        public string DisplayName { get; } = displayName;
        public bool HasSuggestedParents { get; } = true;
        public bool CanStage { get; } = true;
        public object SuggestedParents { get; } = new[]
        {
            new { Title = "Expedition Base", Evidence = "Matching game paths in the base package." },
            new { Title = "Alternate Base", Evidence = "Matching files in the alternate package." }
        };
        public ObservableCollection<string> GalleryPaths { get; } = galleryPaths;
        public StagingPart[] Parts { get; } = parts;
        public bool IsPreviewGalleryExpanded { get; set; }
    }

    private sealed class StagingPart(string label, string role, string nexusLabel) : System.ComponentModel.INotifyPropertyChanged
    {
        public string Label { get; } = label;
        public string Role { get; } = role;
        public string NexusLabel { get; } = nexusLabel;
        private bool _enabled;
        public bool Enabled
        {
            get => _enabled;
            set
            {
                _enabled = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Enabled)));
            }
        }

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in VisualDescendants(child))
                yield return descendant;
        }
    }

    [Fact]
    public Task NavigationExposesItsResizeHandleAndTabSelectionToAutomation() => RunStaAsync(() =>
    {
        var (theme, main) = ReadWorkspaceMarkup();
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace local = $"clr-namespace:MhwModManager.App;assembly={typeof(MhwModManager.App.MainWindow).Assembly.GetName().Name}";
        var tabsElement = main.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "MainTabs");
        var controlName = tabsElement.Name.NamespaceName.StartsWith("clr-namespace:", StringComparison.Ordinal)
            ? local + tabsElement.Name.LocalName : tabsElement.Name;
        var splitter = theme.Descendants(w + "GridSplitter").Single(e => (string?)e.Attribute(x + "Name") == "PART_NavigationSplitter");
        var splitterFixture = new XElement(splitter);
        splitterFixture.Attribute("Background")?.Remove();

        var fixture = new XElement(controlName, new XAttribute("xmlns", w),
            new XAttribute(XNamespace.Xmlns + "local", local), new XAttribute(XNamespace.Xmlns + "x", x),
            new XElement(controlName + ".Template",
                new XElement(w + "ControlTemplate", new XAttribute(XNamespace.Xmlns + "w", w),
                    new XAttribute("TargetType", "w:TabControl"),
                    new XElement(w + "Grid",
                        new XElement(w + "Grid.ColumnDefinitions",
                            new XElement(w + "ColumnDefinition", new XAttribute("Width", 200)),
                            new XElement(w + "ColumnDefinition")),
                        new XElement(w + "TabPanel", new XAttribute("IsItemsHost", true)),
                        splitterFixture))),
            new XElement(w + "TabItem", new XAttribute("Header", "Mods")));
        var control = (TabControl)XamlReader.Parse(fixture.ToString());
        control.Measure(new Size(900, 600));
        control.Arrange(new Rect(0, 0, 900, 600));
        var peer = Assert.IsAssignableFrom<TabControlAutomationPeer>(UIElementAutomationPeer.CreatePeerForElement(control));
        var children = peer.GetChildren();
        Assert.Contains(children, child => child is TabItemAutomationPeer && child.GetName() == "Mods");
        var handle = Assert.Single(children.OfType<GridSplitterAutomationPeer>());
        Assert.Equal("Resize navigation pane", handle.GetName());
        Assert.True(((GridSplitter)handle.Owner).Focusable);
    });

    private static async Task RunStaAsync(Action verify)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { verify(); finished.SetResult(); }
            catch (Exception error) { finished.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
    }

    private sealed class Selection : ObservableObject
    {
        public string GamePathText { get; init; } = "Fixture game folder";
        public object? SelectedOverlap { get; init; }
        public IRelayCommand ExplainSelectedOverlapCommand { get; init; } = null!;
        public IRelayCommand LoadCatalogFilesCommand { get; init; } = null!;
        private object? catalogItem;
        public object? SelectedCatalogItem { get => catalogItem; set => SetProperty(ref catalogItem, value); }
        private object? selected;
        public object? SelectedInstalledFile { get => selected; set => SetProperty(ref selected, value); }
    }

    private static (XDocument Theme, XDocument Main) ReadWorkspaceMarkup()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MhwModManager.sln"))) directory = directory.Parent;
        var app = Path.Combine(directory!.FullName, "src", "MhwModManager.App");
        return (XDocument.Load(Path.Combine(app, "App.xaml")), XDocument.Load(Path.Combine(app, "MainWindow.xaml")));
    }

    private static void VerifyPageDetails()
    {
        var (theme, main) = ReadWorkspaceMarkup();
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var nav = theme.Descendants(w + "Style").Single(s => (string?)s.Attribute(x + "Key") == "MainNavigationTabs");
        var body = nav.Descendants(w + "DockPanel").Single(d => d.Element(w + "Expander") is not null);
        var lineStyle = theme.Descendants(w + "Style").Single(s => (string?)s.Attribute(x + "Key") == "ContextDetailLine");
        var tabs = main.Descendants().Single(tab => (string?)tab.Attribute(x + "Name") == "MainTabs").Elements(w + "TabItem").ToArray();
        var withoutDetails = Assert.Single(tabs, t => t.Element(w + "TabItem.Tag") is null);
        Assert.Contains("CoverageTabLabel", (string?)withoutDetails.Attribute("Header"));
        // Use the production presentation and page contents without starting Manager or loading user data.
        var fixture = new XElement(w + "TabControl", new XAttribute(XNamespace.Xmlns + "x", x),
            new XAttribute(XNamespace.Xmlns + "vm", $"clr-namespace:MhwModManager.App.ViewModels;assembly={typeof(MhwModManager.App.ViewModels.MainWindowViewModel).Assembly.GetName().Name}"),
            new XElement(w + "TabControl.Resources", new XElement(w + "SolidColorBrush", new XAttribute(x + "Key", "Text"), new XAttribute("Color", "White")), new XElement(w + "Style", new XAttribute(x + "Key", "QuietButton"), new XAttribute("TargetType", "Button")), lineStyle),
            new XElement(w + "TabControl.Template", new XElement(w + "ControlTemplate", new XAttribute("TargetType", "TabControl"), body)),
            tabs.Select(t => new XElement(w + "TabItem", new XAttribute("Header", t == withoutDetails ? "Coverage" : (string)t.Attribute("Header")!), t.Element(w + "TabItem.Tag"),
                new XElement(w + "ListBox", t.Descendants(w + "DataGrid").Attributes("SelectedItem").Where(a => a.Value.Contains("SelectedInstalledFile", StringComparison.Ordinal)).Select(a => new XAttribute(a))))));
        var control = (TabControl)XamlReader.Parse(fixture.ToString());
        var invocations = 0;
        control.DataContext = new Selection { SelectedOverlap = new { PrimaryPath = "shared/file", Providers = "A, B", Detail = "Winner A" }, ExplainSelectedOverlapCommand = new RelayCommand(() => invocations++), LoadCatalogFilesCommand = new RelayCommand(() => invocations++) };
        control.ApplyTemplate();
        var panel = (DockPanel)VisualTreeHelper.GetChild(control, 0);
        var details = (Expander)panel.Children[0];
        details.IsExpanded = true;
        void Select(string page)
        {
            control.SelectedItem = control.Items.Cast<TabItem>().Single(t => Equals(t.Header, page));
            control.Measure(new Size(900, 600)); control.Arrange(new Rect(0, 0, 900, 600));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        }
        StackPanel DetailPanel()
        {
            var presenter = (ContentPresenter)((ScrollViewer)details.Content).Content;
            presenter.ApplyTemplate();
            return (StackPanel)VisualTreeHelper.GetChild(presenter, 0);
        }
        string[] Lines() => DetailPanel().Children.OfType<TextBox>().Where(box => box.IsReadOnly).Select(box => box.Text).ToArray();
        Select("Dashboard"); Assert.Contains("Game folder: Fixture game folder", Lines());
        Select("Installed files"); Assert.Contains("Select an installed file to see its evidence and location.", Lines());
        var files = (ListBox)((TabItem)control.SelectedItem).Content;
        files.Items.Add(new { Evidence = "Workshop manifest", Location = "Fixture.pack", InstallationRoot = "Fixture root" });
        files.SelectedIndex = 0;
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        Assert.Same(files.SelectedItem, ((Selection)control.DataContext).SelectedInstalledFile);
        Assert.Contains("File location: Fixture.pack", Lines());
        Select("Shared Files");
        Assert.Contains("File: shared/file", Lines());
        var option = Assert.Single(DetailPanel().Children.OfType<Button>());
        var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(option);
        ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Assert.Equal(1, invocations);
        Select("Browse Mods");
        var provider = Assert.Single(DetailPanel().Children.OfType<Button>());
        Assert.Equal(Visibility.Collapsed, provider.Visibility);
        ((Selection)control.DataContext).SelectedCatalogItem = new { Provider = "Fixture provider", Name = "Fixture mod" };
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        Assert.Equal(Visibility.Visible, provider.Visibility);
        Assert.Contains("Catalog provider: Fixture provider", Lines());
        ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(provider)).Invoke();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Assert.Equal(2, invocations);
        Select("Coverage"); Assert.Equal(Visibility.Collapsed, details.Visibility);
        Select("Installed files"); Assert.Equal(Visibility.Visible, details.Visibility);
        Assert.Contains("Evidence: Workshop manifest", Lines());
    }
}
