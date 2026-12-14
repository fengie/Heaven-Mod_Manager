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
    [InlineData("saved")]
    [InlineData("restore")]
    [InlineData("save")]
    [InlineData("abort")]
    [InlineData("ignore")]
    [InlineData("removed")]
    public async Task FailedOperationShowsMatchingReferenceAndCanBeDismissed(string mode)
    {
        var root = Directory.CreateTempSubdirectory("manager-error-");
        var ct = TestContext.Current.CancellationToken;
        var database = new ManagerDatabase(Path.Combine(root.FullName, "test.db"));
        try
        {
            await database.InitializeAsync(ct);
            using var logger = new LoggerConfiguration().CreateLogger();
            var telemetry = new DiagnosticTelemetry(database, logger);
            var writable = mode is "saved" or "restore" or "save";
            if (!writable)
                await database.ExecuteAsync(mode switch
                {
                    "ignore" => "CREATE TRIGGER refuse BEFORE INSERT ON error_reports BEGIN SELECT RAISE(IGNORE); END",
                    "removed" => "CREATE TRIGGER discard AFTER INSERT ON error_reports BEGIN DELETE FROM error_reports WHERE id=NEW.id; END",
                    _ => "CREATE TRIGGER refuse BEFORE INSERT ON error_reports BEGIN SELECT RAISE(ABORT,'busy'); END"
                },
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
                        if (mode is "restore" or "save")
                        {
                            var path = Path.Combine(root.FullName, "sensitive-settings.json");
                            if (mode == "restore") File.WriteAllText(path, "{invalid");
                            var store = ManagerSettingsStore.Load(path);
                            if (mode == "save") File.WriteAllText(path, "{invalid");
                            var reports = new List<OperationFailure>();
                            var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            telemetry.OperationFailed += failure => { reports.Add(failure); received.TrySetResult(); };
                            await store.ObserveFailuresAsync(telemetry);
                            store.Update(settings => settings.LastSelectedTab = 3);
                            store.Update(settings => settings.LastSelectedTab = 4);
                            await received.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            surface.Measure(new Size(620, 220));
                            surface.Arrange(new Rect(0, 0, 620, 220));
                            surface.UpdateLayout();
                            var report = Assert.Single(reports);
                            Assert.True(report.ReportSaved);
                            Assert.True(alert.IsVisible);
                            Assert.True(alert.Details.ActualHeight > 0);
                            Assert.Contains("Reference " + report.Id, alert.Details.Text);
                            Assert.Contains(mode == "restore" ? "temporary" : "in memory only", alert.Details.Text);
                            Assert.DoesNotContain("sensitive", alert.Details.Text);
                            Assert.Equal("{invalid", File.ReadAllText(path));
                            done.SetResult();
                            return;
                        }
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
                        Assert.Equal(!writable, alert.Details.Text.Contains("Could not confirm"));
                        await using var connection = await database.OpenAsync(ct);
                        await using var command = connection.CreateCommand();
                        command.CommandText = "SELECT operation_id FROM error_reports";
                        Assert.Equal(writable ? id : null, await command.ExecuteScalarAsync(ct));

                        var panel = Assert.IsType<DockPanel>(Assert.IsType<Border>(alert.Content).Child);
                        Assert.Equal("ERROR", Assert.Single(panel.Children.OfType<TextBlock>()).Text);
                        Assert.True(alert.ShowEvidence.IsVisible && alert.ShowEvidence.ActualWidth > 0);
                        var original = alert.Details.Text;
                        alert.ShowEvidence.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Contains("Reference " + id, alert.Details.Text);
                        Assert.Contains("connected", alert.Details.Text);
                        Assert.Contains(writable ? "Local report verified" : "Local report unconfirmed", alert.Details.Text);
                        Assert.DoesNotContain("sensitive", alert.Details.Text);
                        alert.ShowEvidence.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Equal(original, alert.Details.Text);
                        alert.ShowEvidence.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if (!writable)
                            await database.ExecuteAsync(mode == "removed" ? "DROP TRIGGER discard" : "DROP TRIGGER refuse",
                                new Dictionary<string,object?>(), ct);
                        var next = await telemetry.ReportBackgroundFailureAsync("Index scan", new InvalidDataException("sensitive"));
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        Assert.Contains("Reference " + next, alert.Details.Text);
                        Assert.DoesNotContain(id!, alert.Details.Text);
                        Assert.Equal("Details", alert.ShowEvidence.Content);
                        alert.ShowEvidence.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Contains("Verify the source", alert.Details.Text);
                        Assert.Contains("Local report verified", alert.Details.Text);
                        command.CommandText = "SELECT operation_id FROM error_reports WHERE operation_id=$next";
                        command.Parameters.AddWithValue("$next", next);
                        Assert.Equal(next, await command.ExecuteScalarAsync(ct));
                        Assert.DoesNotContain("sensitive", alert.Details.Text);
                        surface.UpdateLayout();
                        var older = Assert.IsType<Button>(alert.FindName("Older"));
                        var newer = Assert.IsType<Button>(alert.FindName("Newer"));
                        Assert.True(older.IsVisible && older.IsEnabled && older.ActualWidth > 0);
                        Assert.False(newer.IsEnabled);
                        older.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Contains("Reference " + id, alert.Details.Text);
                        Assert.DoesNotContain(next, alert.Details.Text);
                        Assert.Contains(writable ? "Local report verified" : "Local report unconfirmed", alert.Details.Text);
                        Assert.False(older.IsEnabled);
                        Assert.True(newer.IsEnabled);
                        newer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Contains("Reference " + next, alert.Details.Text);
                        Assert.DoesNotContain(id!, alert.Details.Text);
                        Assert.Single(panel.Children.OfType<Button>(), b => Equals(b.Content, "Dismiss"))
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Empty(alert.Details.Text);
                        Assert.Equal(Visibility.Collapsed, alert.Visibility);
                        if (writable)
                        {
                            var refs = new List<string>();
                            for (int i = 0; i < 21; i++)
                                refs.Add(await telemetry.ReportBackgroundFailureAsync("Index scan", new InvalidDataException("private")));
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            Assert.Contains("Error 21 of 21", alert.Details.Text);
                            Assert.Contains("latest 20", alert.Details.Text);
                            for (int i = 0; i < 19; i++)
                                older.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Assert.Contains("Reference " + refs[1], alert.Details.Text);
                            Assert.False(older.IsEnabled);
                            alert.Observe(telemetry);
                            Assert.Empty(alert.Details.Text);
                            var fresh = await telemetry.ReportBackgroundFailureAsync("New scan", cause);
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            Assert.Contains(fresh, alert.Details.Text);
                            Assert.Equal(Visibility.Collapsed, older.Visibility);
                            Assert.Equal(Visibility.Collapsed, newer.Visibility);
                        }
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
