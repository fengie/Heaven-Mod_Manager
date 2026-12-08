using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class SourceModInspectorNestedTests : IDisposable
{
    private readonly DirectoryInfo home = Directory.CreateTempSubdirectory("manager-source-nested-test-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Nested_original_archives_can_be_listed_and_read_without_manager_state()
    {
        const string member = "Project_Plague/Config/Engine.ini";
        var expected = Encoding.UTF8.GetBytes("[Loader]\r\nMods=First\r\nMods=Second\r\n");
        var deep = MakeZip(member, expected);
        var inner = MakeZip("second.zip", deep);
        var outer = Path.Combine(home.FullName, "outer.zip");
        await File.WriteAllBytesAsync(outer, MakeZip("downloads/first.zip", inner), Ct);
        var before = await File.ReadAllBytesAsync(outer, Ct);
        string[] chain = ["downloads/first.zip", "second.zip"];

        var inventory = await SourceModInspector.InspectNestedAsync(outer, chain, Ct);
        var entry = Assert.Single(inventory.Entries);
        Assert.Equal(member, entry.RelativePath);
        Assert.Equal(chain, inventory.ArchiveChain);
        Assert.Equal(expected.LongLength, entry.Length);

        var read = await SourceModInspector.ReadNestedRangeAsync(outer, chain, member, 0, 1024, Ct);
        Assert.True(read.Complete);
        Assert.Equal(chain, read.ArchiveChain);
        Assert.Equal(expected, read.Bytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(expected)), read.Sha256);
        Assert.Equal(before, await File.ReadAllBytesAsync(outer, Ct));
        Assert.Single(home.GetFiles());
        Assert.Empty(home.GetDirectories());
    }

    [Theory]
    [InlineData("download.zip")]
    [InlineData("download.bin")]
    [InlineData("download")]
    public async Task A_collection_folder_can_address_a_downloaded_archive_directly(string archiveName)
    {
        var path = Path.Combine(home.FullName, archiveName);
        var data = Encoding.UTF8.GetBytes("actual source bytes");
        await File.WriteAllBytesAsync(path, MakeZip("nativePC/pl/example.tex", data), Ct);

        var direct = SourceModInspector.Inspect(path, Ct);
        Assert.Equal("nativePC/pl/example.tex", Assert.Single(direct.Entries).RelativePath);
        var read = await SourceModInspector.ReadNestedRangeAsync(home.FullName,
            [archiveName], "nativePC/pl/example.tex", 0, 1024, Ct);
        Assert.True(read.Complete);
        Assert.Equal(data, read.Bytes);
        var census = await SourceModInspector.CensusAsync(path, Ct);
        Assert.True(census.InventoryComplete);
        Assert.Equal(1, census.ListedFiles);
        var directRead = await SourceModInspector.ReadAsync(path, "nativePC/pl/example.tex", Ct);
        Assert.Equal(data, directRead.Bytes);
    }

    [Fact]
    public async Task Exact_nested_archive_identity_can_be_established_from_bytes_instead_of_suffix()
    {
        var outer = Path.Combine(home.FullName, "outer.zip");
        var data = Encoding.UTF8.GetBytes("original payload");
        await File.WriteAllBytesAsync(outer, MakeZip("child.data", MakeZip("file.txt", data)), Ct);
        var before = await File.ReadAllBytesAsync(outer, Ct);
        var inventory = await SourceModInspector.InspectNestedAsync(outer, ["child.data"], Ct);
        Assert.Equal("file.txt", Assert.Single(inventory.Entries).RelativePath);
        var read = await SourceModInspector.ReadNestedRangeAsync(outer, ["child.data"], "file.txt", 0, 1024, Ct);
        Assert.True(read.Complete);
        Assert.Equal(data, read.Bytes);
        Assert.Equal(before, await File.ReadAllBytesAsync(outer, Ct));

        var notArchive = Path.Combine(home.FullName, "ordinary.bin");
        await File.WriteAllBytesAsync(notArchive, data, Ct);
        Assert.Throws<InvalidDataException>(() => SourceModInspector.Inspect(notArchive, Ct));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SourceModInspector.InspectNestedAsync(home.FullName, ["ordinary.bin"], Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ranges_retrieve_binary_tails_and_do_not_claim_whole_file_hashes(bool archived)
    {
        const string member = "sample.utoc";
        var bytes = new byte[SourceModInspector.MaxReadBytes + 8];
        bytes[^8] = 19;
        bytes[^1] = 27;
        var source = home.FullName;
        if (archived)
        {
            source = Path.Combine(home.FullName, "package.zip");
            await File.WriteAllBytesAsync(source, MakeZip(member, bytes), Ct);
        }
        else
        {
            await File.WriteAllBytesAsync(Path.Combine(source, member), bytes, Ct);
        }

        var read = await SourceModInspector.ReadRangeAsync(source, member,
            SourceModInspector.MaxReadBytes, 8, Ct);
        Assert.False(read.Complete);
        Assert.Null(read.Sha256);
        Assert.Equal(bytes.LongLength, read.FileLength);
        Assert.Equal((long)SourceModInspector.MaxReadBytes, read.Offset);
        Assert.Equal(bytes[^8..], read.Bytes);
    }

    [Fact]
    public async Task Nested_unsafe_members_and_traversal_are_not_read()
    {
        var inner = MakeZip("../outside.txt", Encoding.UTF8.GetBytes("unsafe"));
        var outer = Path.Combine(home.FullName, "outer.zip");
        await File.WriteAllBytesAsync(outer, MakeZip("inside.zip", inner), Ct);
        var inventory = await SourceModInspector.InspectNestedAsync(outer, ["inside.zip"], Ct);
        Assert.True(inventory.HasSuspiciousPaths);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SourceModInspector.ReadNestedRangeAsync(outer, ["inside.zip"], "outside.txt", 0, 128, Ct));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SourceModInspector.InspectNestedAsync(outer, ["../outside.zip"], Ct));
        Assert.Single(home.GetFiles());
    }

    [Fact]
    public async Task Inspection_limits_are_explicit_and_invalid_offsets_are_rejected()
    {
        const string member = "payload.bin";
        await File.WriteAllBytesAsync(Path.Combine(home.FullName, member), [1, 2, 3], Ct);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            SourceModInspector.ReadRangeAsync(home.FullName, member, -1, 1, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            SourceModInspector.ReadRangeAsync(home.FullName, member, 0, SourceModInspector.MaxReadBytes + 1, Ct));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SourceModInspector.ReadRangeAsync(home.FullName, member, 4, 1, Ct));
        var chain = Enumerable.Repeat("child.zip", SourceModInspector.MaxNestedArchives + 1).ToArray();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SourceModInspector.InspectNestedAsync(home.FullName, chain, Ct));
    }

    private static byte[] MakeZip(string path, byte[] bytes)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry(path).Open())
            entry.Write(bytes);
        return buffer.ToArray();
    }

    public void Dispose() => home.Delete(recursive: true);
}
