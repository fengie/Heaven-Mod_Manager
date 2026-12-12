using System.Net;
using System.Net.Http.Headers;
using MhwModManager.Core;
using MhwModManager.App.ViewModels;
using MhwModManager.Updater;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class LiveUpdateDetectionTests
{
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
            CancellationToken lifetime = default;
            using var view = new MainWindowViewModel(services, install.FullName, _ =>
            {
                checks++;
                if (checks == 2) throw new IOException("Offline");
                return Task.FromResult<StagedUpdate?>(checks == 4
                    ? new StagedUpdate(manifest, install.FullName, "fixture") : null);
            }, (delay, token) =>
            {
                waits.Add(delay);
                lifetime = token;
                return waits.Count < 5 ? Task.CompletedTask : Task.Delay(Timeout.Infinite, token);
            });
            var mod = new ModDescriptor("sample", "Example", "Example", install.FullName, false, 1);
            var row = new ModRowViewModel(new LogicalModFamily("family", "Example", "Example", [mod], null), () => { });
            view.Mods.Add(row);
            row.StagedEnabled = true;
            view.StartProgramUpdater();
            view.StartProgramUpdater();
            Assert.Equal(4, checks);
            Assert.Equal(5, waits.Count);
            Assert.InRange(waits[0].TotalMinutes, 5, 6);
            Assert.InRange(waits[1].TotalMinutes, 10, 11);
            Assert.InRange(waits[2].TotalMinutes, 5, 6);
            Assert.True(view.HasStagedChanges);
            Assert.Contains("999", view.ProgramUpdateStatus);
            Assert.Contains("staged mods", view.ProgramUpdateStatus);
            Assert.False(view.ProgramUpdateCheckInProgress);
            view.Dispose();
            Assert.True(lifetime.IsCancellationRequested);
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

    private sealed class Feed : HttpMessageHandler
    {
        public bool Changed { get; set; }
        public List<bool> Conditional { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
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
