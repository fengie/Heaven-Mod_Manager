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

    public OperationFailureAlert()
    {
        using var trace = MasterDebugLog.BeginMethod();
        InitializeComponent();
    }

    internal void Observe(DiagnosticTelemetry? telemetry)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (source != null) source.OperationFailed -= handler;
        source = telemetry;
        Dismiss(this, new RoutedEventArgs());
        if (telemetry == null) return;
        handler = failure => Dispatcher.BeginInvoke(() => {
            // A queued failure must not appear under a different game.
            if (source != telemetry) return;
            count++;
            var heading = count == 1 ? failure.Title : $"{count} failures. Latest: {failure.Title}";
            var guidance = failure.ReportSaved
                ? "Check the operation details before retrying."
                : "The error report could not be saved. Check storage and permissions.";
            var summary = failure.Assessment.UserSummary.Replace(" Diagnostic details were recorded.", "");
            Details.Text = $"{heading} failed. {summary}\n{guidance} Reference {failure.Id}";
            Details.ScrollToHome();
            Visibility = Visibility.Visible;
        });
        telemetry.OperationFailed += handler;
    }

    private void Dismiss(object sender, RoutedEventArgs e)
    {
        using var trace = MasterDebugLog.BeginMethod();
        Visibility = Visibility.Collapsed;
        Details.Clear();
        count = 0;
    }
}
