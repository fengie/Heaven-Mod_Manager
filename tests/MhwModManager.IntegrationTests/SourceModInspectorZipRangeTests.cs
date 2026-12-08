using System.IO.Compression;
using System.Security.Cryptography;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class SourceModInspectorZipRangeTests : IDisposable
{
    private readonly DirectoryInfo home = Directory.CreateTempSubdirectory("manager-source-zip-range-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_small_header_is_readable_even_when_the_declared_member_exceeds_the_decode_budget(bool nested)
    {
        const string member = "Project/Content/Paks/~mods/large.ucas";
        var path = Path.Combine(home.FullName, "large.zip");
        var length = SourceModInspector.MaxArchiveDecodeBytes + 1;
        byte[] expected = [17, 29, 42, 99];
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        await using (var stream = zip.CreateEntry(member, CompressionLevel.Fastest).Open())
        {
            await stream.WriteAsync(expected, Ct);
            var buffer = new byte[64 * 1024];
            for (long remaining = length - expected.Length; remaining > 0;)
            {
                var count = (int)Math.Min(remaining, buffer.Length);
                await stream.WriteAsync(buffer.AsMemory(0, count), Ct);
                remaining -= count;
            }
        }

        var original = await File.ReadAllBytesAsync(path, Ct);
        var source = path;
        if (nested)
        {
            source = Path.Combine(home.FullName, "collection.zip");
            using var zip = ZipFile.Open(source, ZipArchiveMode.Create);
            await using var stream = zip.CreateEntry("inside.zip").Open();
            await stream.WriteAsync(original, Ct);
        }
        var before = await File.ReadAllBytesAsync(source, Ct);
        var read = nested
            ? await SourceModInspector.ReadNestedRangeAsync(source, ["inside.zip"], member, 0, 4, Ct)
            : await SourceModInspector.ReadRangeAsync(source, member, 0, 4, Ct);
        Assert.Equal(expected, read.Bytes);
        Assert.Equal(length, read.FileLength);
        Assert.False(read.Complete);
        Assert.Null(read.Sha256);
        Assert.Equal(before, await File.ReadAllBytesAsync(source, Ct));
        Assert.Empty(home.GetDirectories());

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SourceModInspector.ReadRangeAsync(path, member, SourceModInspector.MaxArchiveDecodeBytes, 1, Ct));
    }

    [Fact]
    public async Task Complete_zip_reads_validate_the_stored_crc_and_never_claim_corrupt_bytes_as_complete()
    {
        var path = Path.Combine(home.FullName, "crc.zip");
        byte[] original = [25, 36, 47, 58, 69, 80, 91, 102];
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        await using (var stream = zip.CreateEntry("data.bin", CompressionLevel.NoCompression).Open())
            await stream.WriteAsync(original, Ct);

        var valid = await SourceModInspector.ReadRangeAsync(path, "data.bin", 0, 32, Ct);
        Assert.True(valid.Complete);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(original)), valid.Sha256);
        var archive = await File.ReadAllBytesAsync(path, Ct);
        var offset = archive.AsSpan().IndexOf(original);
        Assert.True(offset >= 0);
        archive[offset] ^= 0x40;
        await File.WriteAllBytesAsync(path, archive, Ct);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SourceModInspector.ReadRangeAsync(path, "data.bin", 0, 32, Ct));
    }

    [Fact]
    public async Task Streaming_does_not_bypass_full_manifest_topology_checks()
    {
        var path = Path.Combine(home.FullName, "collision.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.CreateEntry("ambiguous");
            zip.CreateEntry("ambiguous/child.bin");
            zip.CreateEntry("safe.bin");
        }

        Assert.True(SourceModInspector.Inspect(path, Ct).HasSuspiciousPaths);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SourceModInspector.ReadRangeAsync(path, "safe.bin", 0, 1, Ct));
    }

    public void Dispose() => home.Delete(recursive: true);
}
