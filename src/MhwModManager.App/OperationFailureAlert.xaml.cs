using System.Windows;
using System.Windows.Controls;
using MhwModManager.Core;
using MhwModManager.Diagnostics;

namespace MhwModManager.App;

public partial class OperationFailureAlert : UserControl
{
    private DiagnosticTelemetry? source;
    private Action<OperationFailure>? handler;
    private int count;
    private const int HistoryLimit = 20;
    private readonly List<(string Summary, string Evidence)> history = new();
    private int selected;
    private bool expanded;
    private int generation;

    public OperationFailureAlert()
    {
        using var trace = MasterDebugLog.BeginMethod();
        InitializeComponent();
    }

    internal void Observe(DiagnosticTelemetry? telemetry)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (source != null) source.OperationFailed -= handler;
        var subscription = ++generation;
        source = telemetry;
        Dismiss(this, new RoutedEventArgs());
        if (telemetry == null) return;
        handler = failure => Dispatcher.BeginInvoke(() => {
            // A queued failure must not appear under a different game.
            if (subscription != generation) return;
            count++;
            var heading = failure.Title;
            var guidance = failure.ReportSaved
                ? "Open Details for recovery steps."
                : "Could not confirm the local report. Check storage and permissions.";
            var summary = failure.Assessment.UserSummary.Replace(" Diagnostic details were recorded.", "");
            var summaryText = $"{heading} failed. {summary}\n{guidance} Reference {failure.Id}";
            var recovery = failure.Assessment.Category switch
            {
                FailureCategory.UserActionRequired => "Check that the source is connected, accessible and not locked by another app.",
                FailureCategory.ExpectedTransient => "Wait for other operations to finish, then check the current state.",
                FailureCategory.DataIntegrityFailure => "Keep the original files. Verify the source and backup before making changes.",
                FailureCategory.FatalProcessState => "Stop making changes and restart Manager before checking the affected files.",
                _ => "Check the current state before retrying. Include the reference when reporting the problem."
            };
            var native = failure.Assessment.NativeCode is int code ? $" (code {code})" : "";
            var report = failure.ReportSaved ? "Local report verified" : "Local report unconfirmed";
            var evidenceText = $"{heading} failed. {summary}\n{recovery}\n{report} · {failure.Assessment.Category}{native}\nReference {failure.Id}";
            if (history.Count == HistoryLimit) history.RemoveAt(0);
            history.Add((summaryText, evidenceText));
            selected = history.Count - 1;
            expanded = false;
            RenderError();
            Visibility = Visibility.Visible;
        });
        telemetry.OperationFailed += handler;
    }

    private void ToggleEvidence(object sender, RoutedEventArgs e)
    {
        using var trace = MasterDebugLog.BeginMethod();
        expanded = !expanded;
        RenderError();
    }

    private void Navigate(object sender, RoutedEventArgs e)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (history.Count == 0) return;
        var button = (Button)sender;
        var focused = button.IsKeyboardFocused;
        selected = Math.Clamp(selected + (button == Older ? -1 : 1), 0, history.Count - 1);
        RenderError();
        if (focused && !button.IsEnabled) (button == Older ? Newer : Older).Focus();
    }

    private void RenderError()
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (history.Count == 0) return;
        Older.Visibility = Newer.Visibility = history.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        Older.IsEnabled = selected > 0;
        Newer.IsEnabled = selected < history.Count - 1;
        var position = count - history.Count + selected + 1;
        var prefix = count == 1 ? "" : $"Error {position} of {count}. ";
        if (count > HistoryLimit) prefix += $"Showing the latest {HistoryLimit}. ";
        var (summaryText, evidenceText) = history[selected];
        ShowEvidence.Content = expanded ? "Summary" : "Details";
        Details.Text = prefix + (expanded ? evidenceText : summaryText);
        Details.ScrollToHome();
    }

    private void Dismiss(object sender, RoutedEventArgs e)
    {
        using var trace = MasterDebugLog.BeginMethod();
        Visibility = Visibility.Collapsed;
        history.Clear();
        selected = 0;
        Details.Clear();
        count = 0;
    }
}
