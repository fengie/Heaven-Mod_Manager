using MhwModManager.Updater;
using Xunit;

namespace MhwModManager.IntegrationTests;

[Collection(UpdaterGlobalStateFixture.Name)]
public sealed class UpdaterFixtureProfileTests
{
    [Fact]
    public void A_preexisting_marker_blocks_helper_setup_without_changing_its_bytes()
    {
        using var profile = new UpdatePackageStager.FixtureProfile();
        var root = UpdatePackageStager.GetUpdaterRoot();
        UpdatePackageStager.EnsureUpdaterRoot(root);
        var marker = Path.Combine(root, UpdateProtocol.PendingFileName);
        File.WriteAllText(marker, "existing marker");
        Assert.Throws<InvalidOperationException>(() =>
            UpdaterInstalledClientE2ETests.RequireUnoccupiedUpdaterRoot(root));
        Assert.Equal("existing marker", File.ReadAllText(marker));
    }

    [Fact]
    public async Task Separate_fixtures_keep_their_own_pending_marker_across_async_handoffs()
    {
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MhwModManager", "Updater");
        Assert.Equal(installed, UpdatePackageStager.GetUpdaterRoot());
        var token = TestContext.Current.CancellationToken;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<string> ExerciseAsync(string value, TaskCompletionSource ready, Task peer)
        {
            using var profile = new UpdatePackageStager.FixtureProfile();
            var path = Path.Combine(profile.Local, "MhwModManager", "Updater");
            Assert.NotEqual(installed, path);
            Assert.Equal(path, UpdatePackageStager.GetUpdaterRoot());
            UpdatePackageStager.EnsureUpdaterRoot(path);
            var pending = Path.Combine(path, UpdateProtocol.PendingFileName);
            await File.WriteAllTextAsync(pending, value, token);
            ready.SetResult();
            await peer.WaitAsync(TimeSpan.FromSeconds(10), token);
            Assert.Equal(path, await Task.Run(UpdatePackageStager.GetUpdaterRoot, token));
            Assert.Equal(value, await File.ReadAllTextAsync(pending, token));
            return profile.Local;
        }

        var paths = await Task.WhenAll(ExerciseAsync("first", first, second.Task),
            ExerciseAsync("second", second, first.Task));
        Assert.NotEqual(paths[0], paths[1]);
        Assert.All(paths, path => Assert.False(Directory.Exists(path)));
        Assert.Equal(installed, UpdatePackageStager.GetUpdaterRoot());
    }
}
