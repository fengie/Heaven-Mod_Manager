using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using MhwModManager.Automation;
using MhwModManager.Core;

namespace MhwModManager.App;

public sealed record ModLayoutReviewSource(
    string Source, ModLayoutInspection? Inspection, string? Error, int SourceCount = 1);

public sealed record ModLayoutReviewRow(
    string Source, string Group, string Profile, string Kind, int FilesCount,
    string Reason, IReadOnlyList<string> Files)
{
    public IReadOnlyList<string> SharedDestinations { get; init; } = [];
}

/// <summary>
/// Read-only visibility into every observed file in previously tracked library
/// packages. Patterns are evidence for review, never automatic import authority.
/// </summary>
public sealed class ModLayoutReviewWindow : Window
{
    public ModLayoutReviewWindow(IReadOnlyList<ModLayoutReviewSource> sources)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(sources);
        SetResourceReference(StyleProperty, typeof(Window));
        Title = "Existing mod layouts — read-only preview";
        Width = 1100;
        Height = 690;
        MinWidth = 760;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var rows = new List<ModLayoutReviewRow>();
        foreach (var source in sources)
        {
            if (source.Inspection is not null)
            {
                foreach (var group in source.Inspection.Groups)
                    rows.Add(new ModLayoutReviewRow(source.Source, group.RelativePath,
                        source.Inspection.ProfileId, group.Kind.ToString(),
                        group.Files.Count, group.Reason, group.Files) { SharedDestinations = group.SharedDestinations });
                if (source.Inspection.Groups.Count == 0)
                    rows.Add(new ModLayoutReviewRow(source.Source, ".",
                        source.Inspection.ProfileId, "Empty", 0,
                        "No files were observed in this tracked source package.", []));
            }
            else
            {
                rows.Add(new ModLayoutReviewRow(source.Source, ".", "unavailable",
                    "NotInspected", 0,
                    source.Error ?? "No file inventory was available for this tracked source.", []));
            }
        }

        var scanned = sources.Where(source => source.Inspection is not null).ToArray();
        var files = scanned.Sum(source => source.Inspection!.FileCount);
        var errors = sources.Where(source => source.Inspection is null).Sum(source => source.SourceCount);
        var heading = new TextBlock
        {
            Text = $"Inspected {scanned.Sum(s => s.SourceCount)} of {sources.Sum(s => s.SourceCount)} managed packages in {scanned.Length} top-level folders, " +
                $"{files:N0} files, {rows.Count:N0} result groups, {errors} inaccessible sources.",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };

        var note = new TextBlock
        {
            Text = "No original files are changed. Select a group to review its files. Matching names alone do not prove compatibility.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };

        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            SelectionMode = DataGridSelectionMode.Single,
            EnableRowVirtualization = true,
            EnableColumnVirtualization = true,
            ItemsSource = rows
        };
        AutomationProperties.SetName(grid, "Existing mod layouts and unclassified file groups");
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "SOURCE PACKAGE",
            Binding = new Binding(nameof(ModLayoutReviewRow.Source)),
            Width = new DataGridLength(1.8, DataGridLengthUnitType.Star)
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "NESTED GROUP",
            Binding = new Binding(nameof(ModLayoutReviewRow.Group)),
            Width = new DataGridLength(2.3, DataGridLengthUnitType.Star)
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "EVIDENCE",
            MinWidth = 104,
            Binding = new Binding(nameof(ModLayoutReviewRow.Kind)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star)
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "FILES",
            MinWidth = 68,
            Binding = new Binding(nameof(ModLayoutReviewRow.FilesCount)),
            Width = new DataGridLength(0.55, DataGridLengthUnitType.Star)
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "REASON / REVIEW",
            Binding = new Binding(nameof(ModLayoutReviewRow.Reason)),
            Width = new DataGridLength(2.5, DataGridLengthUnitType.Star)
        });

        var details = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 8, 0, 0),
            VerticalContentAlignment = VerticalAlignment.Top
        };
        AutomationProperties.SetName(details, "Selected group complete relative file list");
        grid.SelectionChanged += (_, _) =>
        {
            if (grid.SelectedItem is not ModLayoutReviewRow selected)
                return;
            details.Text = $"{selected.Source} — {selected.Group} ({selected.Profile})" +
                Environment.NewLine + selected.Reason + Environment.NewLine +
                string.Join(Environment.NewLine,
                    selected.SharedDestinations.Select(path => $"Shared destination: {path}").Concat(selected.Files));
        };

        var close = new Button
        {
            Content = "Close preview",
            IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 120,
            MinHeight = 32,
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 10, 0, 0)
        };
        close.Click += (_, _) => Close();

        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 100 });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 88 });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var element in new FrameworkElement[] { heading, note, new ResizePane { Child = grid }, new ResizePane { Child = details }, close })
        {
            Grid.SetRow(element, root.Children.Count);
            root.Children.Add(element);
        }
        var divider = new GridSplitter
        {
            Height = 6, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Stretch,
            ResizeBehavior = GridResizeBehavior.PreviousAndCurrent, ResizeDirection = GridResizeDirection.Rows
        };
        divider.SetResourceReference(BackgroundProperty, "Border");
        AutomationProperties.SetName(divider, "Resize layout groups and file details");
        Grid.SetRow(divider, 3);
        root.Children.Add(divider);
        Content = root;
    }
}
