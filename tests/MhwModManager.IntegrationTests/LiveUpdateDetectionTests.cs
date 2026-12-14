using System.Net;
using System.Net.Http.Headers;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MhwModManager.App;
using MhwModManager.Core;
using MhwModManager.App.ViewModels;
using MhwModManager.Updater;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class LiveUpdateDetectionTests
{
    [Theory]
    [InlineData(0, "Windows")]
    [InlineData(401, "HTTP 401")]
    [InlineData(403, "HTTP 403")]
    public Task Access_denials_report_the_correct_boundary_and_allow_retry(int status, string expected) =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var install = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "install"));
            foreach (var marker in new[] { UpdateProtocol.InstallMarkerFileName,
                UpdateProtocol.BuildIdentityFileName, UpdateProtocol.ProductManifestFileName })
                await File.WriteAllTextAsync(Path.Combine(install.FullName, marker), "fixture", ct);

            using var http = new HttpClient(new Feed { Denial = (HttpStatusCode)status });
            var source = new GitHubUpdateSource(http);
            var errors = new List<MhwModManager.Diagnostics.OperationFailure>();
            services.Telemetry.OperationFailed += errors.Add;
            using var host = new HwndSource(new HwndSourceParameters("Update access test")
                { Width = 620, Height = 220, WindowStyle = 0 });
            var alert = new OperationFailureAlert();
            host.RootVisual = alert;
            alert.Observe(services.Telemetry);
            var checks = 0;
            using var view = new MainWindowViewModel(services, install.FullName, async token =>
            {
                if (++checks > 1) return null;
                if (status == 0) throw new UnauthorizedAccessException("private-fixture");
                await source.FindLatestAsync(services.BuildIdentity, "private-fixture", token);
                return null;
            });
            await view.CheckForProgramUpdatesCommand.ExecuteAsync(null);
            Assert.Contains(expected, view.ProgramUpdateStatus);
            Assert.DoesNotContain("Credential Manager", view.ProgramUpdateStatus);
            var error = Assert.Single(errors);
            Assert.True(error.ReportSaved);
            Assert.Contains(error.Id, view.ProgramUpdateStatus);
            Assert.Contains(expected, error.Assessment.UserSummary);
            Assert.DoesNotContain("private-fixture", error.ToString());
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            alert.Measure(new Size(620, 220));
            alert.Arrange(new Rect(0, 0, 620, 220));
            alert.UpdateLayout();
            Assert.True(alert.IsVisible && alert.Details.ActualHeight > 0);
            Assert.Contains(expected, alert.Details.Text);
            Assert.Contains(error.Id, alert.Details.Text);
            Assert.DoesNotContain("private-fixture", alert.Details.Text);
            await view.CheckForProgramUpdatesCommand.ExecuteAsync(null);
            Assert.Equal(2, checks);
            Assert.Contains("up to date", view.ProgramUpdateStatus);
            Assert.Single(errors);
            Assert.Contains(error.Id, alert.Details.Text);
            alert.Observe(null);
        });

    [Fact]
    public async Task Unchanged_feed_revalidates_only_for_the_same_repository_and_build()
    {
        using var handler = new Feed();
        using var http = new HttpClient(handler);
        var source = new GitHubUpdateSource(http);
        var current = new UpdateBuildIdentity(1, UpdateProtocol.Channel, "8.8.0", new string('a', 40), 750, DateTimeOffset.UtcNow);
        var ct = TestContext.Current.CancellationToken;
        Assert.Null(await source.FindLatestAsync(current, null, ct));
        Assert.Null(await source.FindLatestAsync(current, null, ct));
        Assert.Null(await source.FindLatestAsync(current, null, ct, "other/repo"));
        Assert.Null(await source.FindLatestAsync(current with { BuildNumber = 749 }, null, ct));
        Assert.Equal([false, true, false, false], handler.Conditional);
    }

    [Fact]
    public Task Open_session_recovers_then_discovers_a_release_without_restarting_over_pending_mods() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var install = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "install"));
            foreach (var marker in new[] { UpdateProtocol.InstallMarkerFileName,
                UpdateProtocol.BuildIdentityFileName, UpdateProtocol.ProductManifestFileName })
                await File.WriteAllTextAsync(Path.Combine(install.FullName, marker), "fixture", ct);

            var manifest = new UpdateManifest(UpdateProtocol.ManifestSchemaVersion, UpdateProtocol.Channel,
                "8.8.99", new string('a', 40), 999, "release.zip", 100, new string('A', 64),
                new string('B', 64), "MHW Mod Manager.exe", UpdateProtocol.UpdaterProtocolVersion, DateTimeOffset.UtcNow);
            var waits = new List<TimeSpan>();
            var checks = 0;
            using var view = new MainWindowViewModel(services, install.FullName, _ =>
            {
                checks++;
                if (checks == 2) throw new IOException("Offline");
                return Task.FromResult<StagedUpdate?>(checks == 4
                    ? new StagedUpdate(manifest, install.FullName, "fixture") : null);
            }, (delay, token) =>
            {
                waits.Add(delay);
                return waits.Count < 5 ? Task.CompletedTask : Task.Delay(Timeout.Infinite, token);
            });
            var mod = new ModDescriptor("sample", "Example", "Example", install.FullName, false, 1);
            var row = new ModRowViewModel(new LogicalModFamily("family", "Example", "Example", [mod], null), () => { });
            view.Mods.Add(row);
            row.StagedEnabled = true;
            view.StartProgramUpdater();
            view.StartProgramUpdater();
            Assert.Equal(4, checks);
            Assert.Equal(3, waits.Count);
            Assert.Equal(TimeSpan.FromDays(1), waits[0]);
            Assert.InRange(waits[1].TotalMinutes, 10, 11);
            Assert.Equal(TimeSpan.FromDays(1), waits[2]);
            Assert.True(view.HasStagedChanges);
            Assert.Contains("999", view.ProgramUpdateStatus);
            Assert.Contains("staged mods", view.ProgramUpdateStatus);
            Assert.False(view.ProgramUpdateCheckInProgress);
        });

    [Fact]
    public async Task Changed_release_is_checked_again_after_manifest_failure()
    {
        using var handler = new Feed();
        using var http = new HttpClient(handler);
        var source = new GitHubUpdateSource(http);
        var current = new UpdateBuildIdentity(1, UpdateProtocol.Channel, "8.8.0", new string('a', 40), 750, DateTimeOffset.UtcNow);
        var ct = TestContext.Current.CancellationToken;
        Assert.Null(await source.FindLatestAsync(current, null, ct));
        handler.Changed = true;
        for (var i = 0; i < 2; i++)
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => source.FindLatestAsync(current, null, ct));
            Assert.Contains("update-manifest.json", error.Message);
        }
        Assert.Equal([false, true, false], handler.Conditional);
    }

    [Fact]
    public Task Disabled_updates_never_schedule_a_check_but_manual_check_still_works() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var install = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "install"));
            foreach (var marker in new[] { UpdateProtocol.InstallMarkerFileName,
                UpdateProtocol.BuildIdentityFileName, UpdateProtocol.ProductManifestFileName })
                await File.WriteAllTextAsync(Path.Combine(install.FullName, marker), "fixture", ct);
            var checks = 0;
            using var view = new MainWindowViewModel(services, install.FullName, _ =>
            {
                checks++;
                return Task.FromResult<StagedUpdate?>(null);
            }) { AutoUpdateEnabled = false };
            view.StartProgramUpdater();
            Assert.Equal(0, checks);
            await view.CheckForProgramUpdatesCommand.ExecuteAsync(null);
            Assert.Equal(1, checks);
            Assert.False(view.AutoUpdateEnabled);
        });

    [Fact]
    public async Task Listener_reconnects_and_only_a_newer_build_wakes_the_verifier()
    {
        var retries = 0;
        using var handler = new RelayFeed();
        using var http = new HttpClient(handler);
        var listener = new ReleaseHintListener(750, http, (interval, token) =>
        {
            Assert.InRange(interval.TotalSeconds, 10, 19);
            Assert.Equal(1, ++retries);
            return Task.CompletedTask;
        });
        var ct = TestContext.Current.CancellationToken;
        await listener.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(2, handler.Connections);
        Assert.Equal(1, retries);
        Assert.False(listener.Accept(Hint("751")));
        Assert.True(listener.Accept(Hint("752", "different")));
    }

    [Theory]
    [InlineData("750")]
    [InlineData("-1")]
    [InlineData("99999999999999999999999")]
    [InlineData("https://example.invalid/update.zip")]
    [InlineData("751 https://example.invalid")]
    public void Untrusted_content_cannot_choose_an_update(string message)
    {
        var listener = new ReleaseHintListener(750);
        Assert.False(listener.Accept(Hint(message)));
        Assert.True(listener.Accept(Hint("751")));
    }

    [Fact]
    public async Task Fallback_expires_even_during_an_outage_and_stop_cancels_immediately()
    {
        using var handler = new RelayFeed();
        using var http = new HttpClient(handler);
        var listener = new ReleaseHintListener(750, http, Task.Delay);
        await listener.WaitAsync(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => listener.WaitAsync(TimeSpan.FromDays(1), stop.Token));
    }

    [Fact]
    public async Task A_second_release_during_cooldown_is_coalesced_instead_of_lost()
    {
        using var handler = new RelayFeed();
        using var http = new HttpClient(handler);
        var waits = new List<TimeSpan>();
        var listener = new ReleaseHintListener(750, http, (interval, _) =>
        {
            waits.Add(interval);
            return Task.CompletedTask;
        });
        var ct = TestContext.Current.CancellationToken;
        await listener.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await listener.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(3, handler.Connections);
        Assert.Equal(2, waits.Count);
        Assert.InRange(waits[1].TotalMinutes, 9, 10);
    }

    private static byte[] Hint(string message, string id = "event") =>
        System.Text.Encoding.UTF8.GetBytes($$"""{"id":"{{id}}","event":"message","topic":"heaven-mod-manager-release-v1","message":"{{message}}"}""");

    private sealed class RelayFeed : HttpMessageHandler
    {
        public int Connections { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://ntfy.sh/heaven-mod-manager-release-v1/json?since=1h", request.RequestUri?.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            if (++Connections == 1) throw new HttpRequestException("Offline");
            var content = "malformed\n{\"event\":\"keepalive\"}\n" + System.Text.Encoding.UTF8.GetString(Hint("750")) +
                "\n" + System.Text.Encoding.UTF8.GetString(Connections == 2 ? Hint("751") : Hint("752", "different")) + "\n";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) });
        }
    }

    [Fact]
    public Task Switching_off_cancels_the_connection_and_reenabling_starts_one_new_session() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var install = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "install"));
            foreach (var marker in new[] { UpdateProtocol.InstallMarkerFileName,
                UpdateProtocol.BuildIdentityFileName, UpdateProtocol.ProductManifestFileName })
                await File.WriteAllTextAsync(Path.Combine(install.FullName, marker), "fixture", ct);
            var waits = new List<CancellationToken>();
            using var view = new MainWindowViewModel(services, install.FullName, _ => Task.FromResult<StagedUpdate?>(null),
                (delay, token) =>
                {
                    waits.Add(token);
                    return Task.Delay(Timeout.Infinite, token);
                });
            view.StartProgramUpdater();
            Assert.Single(waits);
            view.AutoUpdateEnabled = false;
            Assert.True(waits[0].IsCancellationRequested);
            view.AutoUpdateEnabled = true;
            view.StartProgramUpdater();
            Assert.Equal(2, waits.Count);
            view.Dispose();
            Assert.True(waits[1].IsCancellationRequested);
        });

    [Fact]
    public Task Reenabled_session_waits_for_the_cancelled_check_to_release_the_gate() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var install = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "install"));
            foreach (var marker in new[] { UpdateProtocol.InstallMarkerFileName,
                UpdateProtocol.BuildIdentityFileName, UpdateProtocol.ProductManifestFileName })
                await File.WriteAllTextAsync(Path.Combine(install.FullName, marker), "fixture", ct);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var listening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var checks = 0;
            using var view = new MainWindowViewModel(services, install.FullName, async token =>
            {
                if (++checks == 1)
                {
                    await release.Task.WaitAsync(ct);
                    token.ThrowIfCancellationRequested();
                }
                return null;
            }, (_, token) =>
            {
                listening.TrySetResult();
                return Task.Delay(Timeout.Infinite, token);
            });
            view.StartProgramUpdater();
            view.AutoUpdateEnabled = false;
            view.AutoUpdateEnabled = true;
            release.SetResult();
            await listening.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(2, checks);
            Assert.False(view.ProgramUpdateCheckInProgress);
        });

    private sealed class Feed : HttpMessageHandler
    {
        public HttpStatusCode Denial { get; init; }
        public bool Changed { get; set; }
        public List<bool> Conditional { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Denial != 0) return Task.FromResult(new HttpResponseMessage(Denial)
                { Content = new StringContent("private-fixture") });
            var matched = request.Headers.IfNoneMatch.Any(t => t.Tag == "\"unchanged\"");
            Conditional.Add(matched);
            const string newer = """[{"tag_name":"updater-main-751","immutable":true,"draft":false,"prerelease":false,"assets":[]}]""";
            var response = new HttpResponseMessage(matched && !Changed ? HttpStatusCode.NotModified : HttpStatusCode.OK)
            {
                Content = new StringContent(Changed ? newer : matched ? "" : "[]")
            };
            response.Headers.ETag = new EntityTagHeaderValue(Changed ? "\"new\"" : "\"unchanged\"");
            return Task.FromResult(response);
        }
    }
}
