using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using MhwModManager.App;
using MhwModManager.Diagnostics;
using MhwModManager.Storage;
using Serilog;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class OperationFailureAlertTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedOperationShowsMatchingReferenceAndCanBeDismissed(bool writable)
    {
        var root = Directory.CreateTempSubdirectory("manager-error-");
        var ct = TestContext.Current.CancellationToken;
        var database = new ManagerDatabase(Path.Combine(root.FullName, "test.db"));
        try
        {
            await database.InitializeAsync(ct);
            using var logger = new LoggerConfiguration().CreateLogger();
            var telemetry = new DiagnosticTelemetry(database, logger);
            if (!writable)
                await database.ExecuteAsync("CREATE TRIGGER refuse BEFORE INSERT ON error_reports BEGIN SELECT RAISE(ABORT,'busy'); END",
                    new Dictionary<string,object?>(), ct);

            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        using var host = new HwndSource(new HwndSourceParameters("Error alert test")
                            { Width = 620, Height = 220, WindowStyle = 0 });
                        var alert = new OperationFailureAlert();
                        var surface = new Grid { Children = { alert } };
                        host.RootVisual = surface;
                        alert.Observe(telemetry);
                        var metadata = new Dictionary<string,object?> { ["title"] = "Refreshing Mod Info" };
                        await telemetry.TrackAsync("catalog.reindex", (_,_) => Task.CompletedTask, metadata, ct);
                        await Assert.ThrowsAsync<OperationCanceledException>(() => telemetry.TrackAsync(
                            "catalog.reindex", (_,_) => throw new OperationCanceledException(), metadata, ct));
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        Assert.Equal(Visibility.Collapsed, alert.Visibility);

                        string? id = null;
                        var cause = new FileNotFoundException("sensitive test path");
                        var observed = await Assert.ThrowsAsync<FileNotFoundException>(() =>
                            telemetry.TrackAsync("catalog.reindex", (key,_) => { id = key; throw cause; }, metadata, ct));
                        Assert.Same(cause, observed);
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        surface.Measure(new Size(620, 220));
                        surface.Arrange(new Rect(0, 0, 620, 220));
                        surface.UpdateLayout();
                        Assert.True(alert.IsVisible);
                        Assert.True(alert.Details.ActualHeight > 0);
                        Assert.Contains("Refreshing Mod Info failed", alert.Details.Text);
                        Assert.Contains("missing", alert.Details.Text);
                        Assert.DoesNotContain("sensitive", alert.Details.Text);
                        Assert.Contains("Reference " + id, alert.Details.Text);
                        Assert.Equal(!writable, alert.Details.Text.Contains("could not be saved"));
                        await using var connection = await database.OpenAsync(ct);
                        await using var command = connection.CreateCommand();
                        command.CommandText = "SELECT operation_id FROM error_reports";
                        Assert.Equal(writable ? id : null, await command.ExecuteScalarAsync(ct));

                        var panel = Assert.IsType<DockPanel>(Assert.IsType<Border>(alert.Content).Child);
                        Assert.Equal("ERROR", Assert.Single(panel.Children.OfType<TextBlock>()).Text);
                        Assert.Single(panel.Children.OfType<Button>()).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Equal(Visibility.Collapsed, alert.Visibility);
                        alert.Observe(null);
                        await Assert.ThrowsAsync<FileNotFoundException>(() =>
                            telemetry.TrackAsync("catalog.reindex", (_,_) => throw cause, metadata, ct));
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        Assert.Equal(Visibility.Collapsed, alert.Visibility);
                        done.SetResult();
                    }
                    catch (Exception error) { done.SetException(error); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                });
                Dispatcher.Run();
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            await done.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        }
        finally
        {
            database.ClearConnectionPool();
            root.Delete(recursive: true);
        }
    }
}
