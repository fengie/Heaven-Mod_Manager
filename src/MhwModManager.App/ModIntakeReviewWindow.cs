using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using MhwModManager.Automation;
using MhwModManager.Core;

namespace MhwModManager.App;

/// <summary>
/// Results of an explicitly chosen folder/archive scan. Manual game assignment
/// is opt-in, only for one structurally independent review candidate;
/// the intake service revalidates every source before publishing to an Inbox.
/// </summary>
public sealed class ModIntakeReviewWindow : Window
{
    private readonly ObservableCollection<GameModIntakeItem> items;
    private readonly TextBlock heading;
    private readonly DataGrid grid;
    private readonly ListBox layoutDetails;
    private readonly StackPanel manualControls;
    private readonly ComboBox gameChoices;
    private readonly Button assignButton;
    private readonly Button authorInstructionsButton;
    private Func<GameModIntakeItem, string, Task<GameModIntakeScan>>? assignCandidate;
    private Func<GameModIntakeItem, string, Task<GameModIntakeScan>>? stageWithInstructions;
    private bool assigning;

    public ModIntakeReviewWindow(GameModIntakeScan report)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(report);
        items = new ObservableCollection<GameModIntakeItem>(report.Items);
        Title = "Mod pack — candidate review";
        Width = 980;
        Height = 600;
        MinWidth = 720;
        MinHeight = 430;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(18) };
        heading = new TextBlock
        {
            Text = Summary(),
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12),
            TextWrapping = TextWrapping.Wrap
        };
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);

        var note = new TextBlock
        {
            Text = "Routed mods are in the matching game's Inbox, not installed in a live game. " +
                "Unknown and conflicting packages remain untouched until you choose how to handle them. " +
                "Nested archive children and installer variants require separate review.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14)
        };
        DockPanel.SetDock(note, Dock.Top);
        root.Children.Add(note);

        var close = new Button
        {
            Content = "Close review", IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 110, MinHeight = 32, Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 12, 0, 0)
        };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Bottom);
        root.Children.Add(close);

        manualControls = new StackPanel
        {
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 12, 0, 0)
        };
        manualControls.Children.Add(new TextBlock
        {
            Text = "For a single review-only folder or archive: select its row, choose a registered game, " +
                "and confirm copying that package to the game's Inbox. Originals are preserved.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });
        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        gameChoices = new ComboBox
        {
            MinWidth = 220, MaxWidth = 340,
            DisplayMemberPath = nameof(GameProfile.DisplayName),
            Margin = new Thickness(0, 0, 10, 6)
        };
        AutomationProperties.SetName(gameChoices, "Assign reviewed mod to registered game");
        gameChoices.SelectionChanged += (_, _) => UpdateAssignmentAvailability();
        actions.Children.Add(gameChoices);
        assignButton = new Button
        {
            Content = "Assign selected package to Inbox", MinWidth = 220,
            MinHeight = 32, IsEnabled = false, Padding = new Thickness(12, 5, 12, 5)
        };
        assignButton.Click += AssignButton_Click;
        actions.Children.Add(assignButton);
        manualControls.Children.Add(actions);
        authorInstructionsButton = new Button
        {
            Content = "Add author instructions",
            HorizontalAlignment = HorizontalAlignment.Left,
            MinHeight = 32, Padding = new Thickness(12, 5, 12, 5),
            Visibility = Visibility.Collapsed
        };
        authorInstructionsButton.Click += AuthorInstructionsButton_Click;
        manualControls.Children.Add(authorInstructionsButton);
        DockPanel.SetDock(manualControls, Dock.Bottom);
        root.Children.Add(manualControls);

        layoutDetails = new ListBox
        {
            Height = 110,
            Margin = new Thickness(0, 10, 0, 0),
            Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetName(layoutDetails, "Selected layout file paths and shared destinations");
        DockPanel.SetDock(layoutDetails, Dock.Bottom);
        root.Children.Add(layoutDetails);

        grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            SelectionMode = DataGridSelectionMode.Single,
            ItemsSource = items
        };
        AutomationProperties.SetName(grid, "Mod intake candidate review");
        grid.SelectionChanged += (_, _) => UpdateSelection();
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "SOURCE / ARCHIVE CHILD",
            Binding = new Binding(nameof(GameModIntakeItem.SourcePath)),
            Width = new DataGridLength(2.6, DataGridLengthUnitType.Star)
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "TARGET GAME",
            Binding = new Binding(nameof(GameModIntakeItem.GameId))
                { TargetNullValue = "Unassigned" },
            Width = new DataGridLength(1.1, DataGridLengthUnitType.Star)
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "RESULT",
            Binding = new Binding(nameof(GameModIntakeItem.Status)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star)
        });
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = "WHY / NEXT REVIEW",
            Binding = new Binding(nameof(GameModIntakeItem.Reason)),
            Width = new DataGridLength(2.5, DataGridLengthUnitType.Star)
        });
        root.Children.Add(grid);
        Content = root;
    }

    public void EnableManualAssignment(
        IReadOnlyList<GameProfile> registeredGames,
        Func<GameModIntakeItem, string, Task<GameModIntakeScan>> onAssign,
        Func<GameModIntakeItem, string, Task<GameModIntakeScan>>? onAuthorInstructions = null)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(registeredGames);
        ArgumentNullException.ThrowIfNull(onAssign);
        var games = registeredGames.Where(game => GameProfile.IsCanonicalId(game.Id))
            .DistinctBy(game => game.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(game => game.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
        if (games.Length == 0) return;
        assignCandidate = onAssign;
        stageWithInstructions = onAuthorInstructions;
        gameChoices.ItemsSource = games;
        manualControls.Visibility = Visibility.Visible;
        UpdateAssignmentAvailability();
    }

    private string Summary()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var report = new GameModIntakeScan(items);
        return $"Detected {report.Items.Count} candidate result(s): {report.Routed} routed, " +
            $"{report.AlreadyPresent} already present, {report.NeedsReview} require review, " +
            $"{report.Skipped} skipped.";
    }

    private void UpdateAssignmentAvailability()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var selected = grid.SelectedItem as GameModIntakeItem;
        var shared = selected?.SharedLoaderReview;
        var needsInstructions = selected is { Status: GameModIntakeStatus.NeedsReview, AuthoredArchiveReview: not null };
        authorInstructionsButton.Visibility = needsInstructions && stageWithInstructions is not null
            ? Visibility.Visible : Visibility.Collapsed;
        authorInstructionsButton.IsEnabled = !assigning;
        assignButton.Content = shared is null ? "Assign selected package to Inbox" : "Stage package files without shared settings";
        AutomationProperties.SetName(assignButton, shared is null
            ? "Confirm game assignment for selected review candidate"
            : "Stage package files without shared settings");
        assignButton.IsEnabled = !assigning && assignCandidate is not null &&
            gameChoices.SelectedItem is GameProfile game &&
            (shared is null || PathRules.Comparer.Equals(game.Id, shared.GameId)) &&
            selected is { } item &&
            item.Status == GameModIntakeStatus.NeedsReview &&
            !item.RequiresLayoutReview && !needsInstructions &&
            (item.ArchiveReview is { } review ? File.Exists(review.ArchivePath) :
                !item.SourcePath.Contains("!/", StringComparison.Ordinal) &&
                (Directory.Exists(item.SourcePath) || File.Exists(item.SourcePath)));
    }

    private void UpdateSelection()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        UpdateAssignmentAvailability();
        var layout = (grid.SelectedItem as GameModIntakeItem)?.LayoutReview;
        layoutDetails.Visibility = layout is null ? Visibility.Collapsed : Visibility.Visible;
        layoutDetails.ItemsSource = layout?.SharedDestinations.Select(path => $"Shared destination: {path}")
            .Concat(layout.Files);
    }

    private async void AssignButton_Click(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (assigning || assignCandidate is null ||
            grid.SelectedItem is not GameModIntakeItem candidate ||
            gameChoices.SelectedItem is not GameProfile game ||
            candidate.Status != GameModIntakeStatus.NeedsReview || candidate.RequiresLayoutReview ||
            candidate.AuthoredArchiveReview is not null)
            return;

        var prompt = candidate.SharedLoaderReview is { } shared
            ? $"Stage {shared.IncludedFiles} mod files in {game.DisplayName}'s Inbox? The shared UE4SS settings stay in the original ZIP. The installed loader settings are unchanged."
            : $"Copy this one reviewed package to {game.DisplayName}'s Inbox?\n\n" +
                $"{candidate.SourcePath}\n\nThis will not install the mod or change the original source.";
        var confirm = MessageBox.Show(this,
            prompt,
            "Confirm manual game assignment", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        assigning = true;
        UpdateAssignmentAvailability();
        try
        {
            var outcome = await assignCandidate(candidate, game.Id);
            var updated = outcome.Items.Single();
            if (updated.Status is not (GameModIntakeStatus.Routed or GameModIntakeStatus.AlreadyPresent))
                throw new InvalidDataException("Manual game assignment did not finish safely.");
            RecordAssignment(candidate, updated);
        }
        catch (OperationCanceledException)
        {
            MessageBox.Show(this, "The assignment was cancelled. Check the review results before retrying.",
                "Mod assignment cancelled", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The package was not confirmed for assignment: " + ex.Message,
                "Mod assignment needs review", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            assigning = false;
            UpdateAssignmentAvailability();
        }
    }

    private async void AuthorInstructionsButton_Click(object sender, RoutedEventArgs e)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (assigning || stageWithInstructions is null || grid.SelectedItem is not GameModIntakeItem
            { Status: GameModIntakeStatus.NeedsReview, AuthoredArchiveReview: not null } candidate)
            return;
        var instructions = AskForAuthorInstructions();
        if (string.IsNullOrWhiteSpace(instructions)) return;

        assigning = true;
        UpdateAssignmentAvailability();
        try
        {
            var result = await stageWithInstructions(candidate, instructions);
            RecordAssignment(candidate, result.Items.Single());
        }
        catch (OperationCanceledException)
        {
            MessageBox.Show(this, "Staging was cancelled.", "Author instructions", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Author instructions need review", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            assigning = false;
            UpdateAssignmentAvailability();
        }
    }

    private string? AskForAuthorInstructions()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var dialog = new Window
        {
            Owner = this, Title = "Author instructions", WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 550, Height = 345, MinWidth = 420, MinHeight = 255
        };
        var panel = new DockPanel { Margin = new Thickness(16) };
        var explanation = new TextBlock
        {
            Text = "Paste the instructions for this version that explain how to use the optional files with the main package. " +
                "Manager will check the layout and put the package in the game's Inbox.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        };
        DockPanel.SetDock(explanation, Dock.Top);
        panel.Children.Add(explanation);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var stage = new Button { Content = "Stage with instructions", IsDefault = true, IsEnabled = false, Padding = new Thickness(10, 5, 10, 5) };
        buttons.Children.Add(stage);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(8, 0, 0, 0) });
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        var input = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 65536,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 10)
        };
        AutomationProperties.SetName(input, "Version-specific author instructions");
        input.TextChanged += (_, _) => stage.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
        stage.Click += (_, _) => dialog.DialogResult = true;
        panel.Children.Add(input);
        dialog.Content = panel;
        dialog.Loaded += (_, _) => input.Focus();
        return dialog.ShowDialog() == true ? input.Text : null;
    }

    internal void RecordAssignment(GameModIntakeItem candidate, GameModIntakeItem updated)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var sourceIndex = Enumerable.Range(0, items.Count).First(index => ReferenceEquals(items[index], candidate));
        items[sourceIndex] = updated;
        grid.SelectedItem = updated;
        heading.Text = Summary();
    }
}
