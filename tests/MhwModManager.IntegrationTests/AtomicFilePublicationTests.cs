using System.Text;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class AtomicFilePublicationTests : IDisposable
{
    private readonly DirectoryInfo home = Directory.CreateTempSubdirectory("manager-private-report-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Publishes_only_after_the_complete_report_is_written()
    {
        var destination = Path.Combine(home.FullName, "report.json");
        var expected = Encoding.UTF8.GetBytes("{\"complete\":true}");
        await AtomicFileOps.WriteNewAsync(destination, async (stream, token) =>
        {
            await stream.WriteAsync(expected, token);
            Assert.False(File.Exists(destination));
        }, Ct);
        Assert.Equal(expected, await File.ReadAllBytesAsync(destination, Ct));
        Assert.Equal(destination, Assert.Single(home.GetFiles()).FullName);
    }

    [Fact]
    public async Task Failed_report_write_does_not_publish_partial_bytes()
    {
        var destination = Path.Combine(home.FullName, "report.json");
        await Assert.ThrowsAsync<IOException>(() =>
            AtomicFileOps.WriteNewAsync(destination, async (stream, token) =>
            {
                await stream.WriteAsync(new byte[] { 1, 2, 3 }, token);
                throw new IOException("Injected write failure.");
            }, Ct));
        Assert.False(File.Exists(destination));
        Assert.Empty(home.GetFileSystemInfos());
    }

    [Fact]
    public async Task Cancellation_after_writing_does_not_publish_and_allows_retry()
    {
        var destination = Path.Combine(home.FullName, "report.json");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AtomicFileOps.WriteNewAsync(destination, async (stream, token) =>
            {
                await stream.WriteAsync(new byte[] { 1, 2, 3 }, token);
                cancellation.Cancel();
            }, cancellation.Token));
        Assert.Empty(home.GetFileSystemInfos());

        var bytes = new byte[] { 4, 5, 6 };
        await AtomicFileOps.WriteNewAsync(destination, (stream, token) =>
            stream.WriteAsync(bytes, token).AsTask(), Ct);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(destination, Ct));
        Assert.Single(home.GetFiles());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Never_replaces_an_existing_or_concurrently_created_report(bool concurrent)
    {
        var destination = Path.Combine(home.FullName, "report.json");
        if (!concurrent)
            await File.WriteAllTextAsync(destination, "preserve me", Ct);

        await Assert.ThrowsAsync<IOException>(() =>
            AtomicFileOps.WriteNewAsync(destination, async (stream, token) =>
            {
                await stream.WriteAsync(new byte[] { 1, 2, 3 }, token);
                if (concurrent)
                    await File.WriteAllTextAsync(destination, "preserve me", token);
            }, Ct));

        Assert.Equal("preserve me", await File.ReadAllTextAsync(destination, Ct));
        Assert.Equal(destination, Assert.Single(home.GetFiles()).FullName);
    }

    public void Dispose()
    {
        home.Delete(recursive: true);
    }
}
