using MhwModManager.App.ViewModels;
using MhwModManager.Updater;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class UpdaterStorageCapacityPolicyTests
{
    [Fact]
    public void Capacity_estimate_reserves_artifact_expansion_and_headroom()
    {
        var manifest = Manifest(artifactSize: 64L * 1024L * 1024L);

        var estimate = UpdateStorageCapacityPolicy.Estimate(
            manifest,
            availableBytes: long.MaxValue / 4);

        Assert.Equal(manifest.ArtifactSize, estimate.ArtifactBytes);
        Assert.True(
            estimate.ExtractionReserveBytes
            >= UpdateStorageCapacityPolicy.MinimumExtractionReserveBytes);
        Assert.Equal(
            UpdateStorageCapacityPolicy.FreeSpaceHeadroomBytes,
            estimate.FreeSpaceHeadroomBytes);
        Assert.Equal(
            estimate.ArtifactBytes
            + estimate.ExtractionReserveBytes
            + estimate.FreeSpaceHeadroomBytes,
            estimate.RequiredAvailableBytes);
        Assert.True(estimate.HasCapacity);
    }

    [Fact]
    public void Capacity_preflight_rejects_before_download_when_one_byte_short()
    {
        var manifest = Manifest(artifactSize: 128L * 1024L * 1024L);
        var required = UpdateStorageCapacityPolicy.Estimate(
            manifest,
            availableBytes: long.MaxValue / 4).RequiredAvailableBytes;

        var ex = Assert.Throws<UpdateStorageCapacityException>(() =>
            UpdateStorageCapacityPolicy.EnsureCanStage(
                manifest,
                availableBytes: required - 1));

        Assert.Contains(
            "Not enough free disk space",
            ex.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "Settings > Storage",
            ex.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Capacity_preflight_accepts_exact_required_space()
    {
        var manifest = Manifest(artifactSize: 32L * 1024L * 1024L);
        var required = UpdateStorageCapacityPolicy.Estimate(
            manifest,
            availableBytes: long.MaxValue / 4).RequiredAvailableBytes;

        var estimate = UpdateStorageCapacityPolicy.EnsureCanStage(
            manifest,
            availableBytes: required);

        Assert.True(estimate.HasCapacity);
        Assert.Equal(required, estimate.AvailableBytes);
    }

    [Fact]
    public void Capacity_estimate_caps_expansion_at_extraction_resource_budget()
    {
        var manifest = Manifest(UpdateProtocol.MaxArtifactBytes);

        var estimate = UpdateStorageCapacityPolicy.Estimate(
            manifest,
            availableBytes: long.MaxValue / 4);

        Assert.Equal(
            UpdateProtocol.MaxExtractedBytes,
            estimate.ExtractionReserveBytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Manual_update_command_distinguishes_low_space_from_other_io(bool lowSpace) =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var install = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "install"));
            foreach (var marker in new[] { UpdateProtocol.InstallMarkerFileName,
                UpdateProtocol.BuildIdentityFileName, UpdateProtocol.ProductManifestFileName })
            {
                await File.WriteAllTextAsync(Path.Combine(install.FullName, marker), "fixture", ct);
            }

            var updaterRoot = Directory.CreateDirectory(Path.Combine(services.Paths.ToolRoot, "Updater"));
            var handler = new RefuseDownload();
            using var http = new HttpClient(handler);
            var stager = new UpdatePackageStager(new GitHubUpdateSource(http));
            var manifest = Manifest(128L * 1024L * 1024L);
            var required = UpdateStorageCapacityPolicy.Estimate(manifest, long.MaxValue).RequiredAvailableBytes;
            var artifact = new Uri("https://example.invalid/fixture");
            var candidate = new UpdateCandidate(manifest, artifact, artifact);
            var checks = 0;
            using var view = new MainWindowViewModel(services, install.FullName, async token =>
                await stager.StageInUpdaterRootAsync(candidate, null, updaterRoot.FullName, value =>
                {
                    checks++;
                    if (!lowSpace) throw new IOException("Unrelated fixture I/O failure.");
                    return UpdateStorageCapacityPolicy.EnsureCanStage(value, required - 1);
                }, token));

            await view.CheckForProgramUpdatesCommand.ExecuteAsync(null);

            Assert.Equal(1, checks);
            Assert.Equal(0, handler.Attempts);
            Assert.Empty(Directory.EnumerateFileSystemEntries(updaterRoot.FullName));
            Assert.False(view.ProgramUpdateCheckInProgress);
            if (lowSpace)
            {
                Assert.Contains("Not enough free disk space", view.ProgramUpdateStatus, StringComparison.Ordinal);
                Assert.Contains("Settings > Storage", view.ProgramUpdateStatus, StringComparison.Ordinal);
                Assert.Contains($"required={required} bytes", view.ProgramUpdateStatus, StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal("Program update check failed (IOException). The current build remains active.",
                    view.ProgramUpdateStatus);
            }
        });

    private sealed class RefuseDownload : HttpMessageHandler
    {
        public int Attempts { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Attempts++;
            throw new InvalidOperationException("Capacity refusal must occur before the artifact request.");
        }
    }

    private static UpdateManifest Manifest(long artifactSize) =>
        new(
            UpdateProtocol.ManifestSchemaVersion,
            UpdateProtocol.Channel,
            "8.8.86",
            "abcdef0123456789abcdef0123456789abcdef01",
            999,
            "release.zip",
            artifactSize,
            new string('A', 64),
            new string('B', 64),
            "MHW Mod Manager.exe",
            UpdateProtocol.UpdaterProtocolVersion,
            DateTimeOffset.UtcNow);
}
