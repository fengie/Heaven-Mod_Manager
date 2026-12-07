using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class SourceModInspectorTests : IDisposable
{
    private readonly DirectoryInfo home = Directory.CreateTempSubdirectory("manager-source-inspector-test-");
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reads_original_nested_mod_files_without_a_manager_database()
    {
        var source = Directory.CreateDirectory(Path.Combine(home.FullName, "source")).FullName;
        const string relative = "Project_Plague/Content/Paks/~mods/Outfit/Engine.ini";
        var original = Path.Combine(source, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
        var bytes = Encoding.UTF8.GetBytes("[Loader]\r\nMods=First\r\nMods=Second\r\n");
        await File.WriteAllBytesAsync(original, bytes, TestToken);
        var inventory = SourceModInspector.Inspect(source, TestToken);
        Assert.Equal("directory", inventory.Kind);
        Assert.False(inventory.HasSuspiciousPaths);
        var member = Assert.Single(inventory.Entries, item => !item.IsDirectory);
        Assert.Equal(relative, member.RelativePath);
        Assert.Equal(bytes.LongLength, member.Length);

        var read = await SourceModInspector.ReadAsync(source, relative, TestToken);
        Assert.True(read.Complete);
        Assert.Equal(bytes, read.Bytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), read.Sha256);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(original, TestToken));
        Assert.False(Directory.Exists(Path.Combine(home.FullName, "State")));
    }

    [Fact]
    public async Task Reads_a_specific_original_archive_member_and_keeps_other_members_separate()
    {
        var archivePath = Path.Combine(home.FullName, "collection.zip");
        const string relative = "SB/Binaries/Win64/ue4ss/Mods/Example/Scripts/main.lua";
        var bytes = Encoding.UTF8.GetBytes("-- inspected, never executed\nreturn true");
        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            await using (var entry = zip.CreateEntry(relative).Open())
                await entry.WriteAsync(bytes, TestToken);
            await using (var entry = zip.CreateEntry("SB/Content/Paks/~mods/Other.pak").Open())
                await entry.WriteAsync(new byte[] { 1, 2, 3 }, TestToken);
        }

        var before = await File.ReadAllBytesAsync(archivePath, TestToken);
        var inventory = SourceModInspector.Inspect(archivePath, TestToken);
        Assert.Equal("archive", inventory.Kind);
        Assert.Equal(2, inventory.Entries.Count(item => !item.IsDirectory));
        Assert.Contains(inventory.Entries, item => item.RelativePath == relative);
        Assert.Contains(inventory.Entries, item => item.RelativePath.EndsWith("Other.pak", StringComparison.Ordinal));
        var read = await SourceModInspector.ReadAsync(archivePath, relative, TestToken);
        Assert.True(read.Complete);
        Assert.Equal(bytes, read.Bytes);
        Assert.Equal(before, await File.ReadAllBytesAsync(archivePath, TestToken));
        Assert.Single(home.GetFiles());
        Assert.Empty(home.GetDirectories());
    }

    [Fact]
    public async Task Rejects_unsafe_source_paths_and_archive_manifests()
    {
        var source = Directory.CreateDirectory(Path.Combine(home.FullName, "source")).FullName;
        await File.WriteAllTextAsync(Path.Combine(home.FullName, "outside.txt"), "outside", TestToken);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SourceModInspector.ReadAsync(source, "../outside.txt", TestToken));

        var archivePath = Path.Combine(home.FullName, "unsafe.zip");
        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            zip.CreateEntry("../outside.txt");
            zip.CreateEntry("safe.txt");
        }
        Assert.True(SourceModInspector.Inspect(archivePath, TestToken).HasSuspiciousPaths);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SourceModInspector.ReadAsync(archivePath, "safe.txt", TestToken));
    }

    [Fact]
    public async Task Rejects_case_colliding_archive_members_without_guessing_a_provider()
    {
        var archivePath = Path.Combine(home.FullName, "collision.zip");
        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            zip.CreateEntry("CNS/Mod.dekcns.json");
            zip.CreateEntry("CNS/mod.dekcns.json");
        }
        var before = await File.ReadAllBytesAsync(archivePath, TestToken);
        var inventory = SourceModInspector.Inspect(archivePath, TestToken);
        Assert.True(inventory.HasSuspiciousPaths);
        Assert.Equal(2, inventory.Entries.Count(item => !item.IsDirectory));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SourceModInspector.ReadAsync(archivePath, "CNS/Mod.dekcns.json", TestToken));
        Assert.Equal(before, await File.ReadAllBytesAsync(archivePath, TestToken));
    }

    [Theory]
    [InlineData("package/Engine.ini")]
    [InlineData("Package/engine.ini")]
    public async Task Loose_member_reads_require_original_case_in_each_path_component(string alias)
    {
        var folder = Directory.CreateDirectory(Path.Combine(home.FullName, "Package")).FullName;
        var original = Path.Combine(folder, "Engine.ini");
        var bytes = Encoding.UTF8.GetBytes("[Settings]\nKey=Value");
        await File.WriteAllBytesAsync(original, bytes, TestToken);
        var exact = await SourceModInspector.ReadAsync(home.FullName, "Package/Engine.ini", TestToken);
        Assert.Equal(bytes, exact.Bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SourceModInspector.ReadAsync(home.FullName, alias, TestToken));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(original, TestToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Archive_implicit_directory_case_collisions_require_review_in_either_order(bool reversed)
    {
        var archivePath = Path.Combine(home.FullName, "directory-collision.zip");
        var paths = new[] { "Collection/first.lua", "collection/second.lua", "Independent.txt" };
        if (reversed) Array.Reverse(paths);
        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            foreach (var path in paths) zip.CreateEntry(path);

        var before = await File.ReadAllBytesAsync(archivePath, TestToken);
        var inventory = SourceModInspector.Inspect(archivePath, TestToken);
        Assert.True(inventory.HasSuspiciousPaths);
        Assert.Equal(3, inventory.Entries.Count);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SourceModInspector.ReadAsync(archivePath, "Independent.txt", TestToken));
        Assert.Equal(before, await File.ReadAllBytesAsync(archivePath, TestToken));
    }

    [Fact]
    public async Task Large_loose_binary_reads_are_bounded_and_do_not_claim_a_whole_file_hash()
    {
        var path = Path.Combine(home.FullName, "example.pak");
        var bytes = new byte[SourceModInspector.MaxReadBytes + 1];
        bytes[0] = 42;
        bytes[^1] = 99;
        await File.WriteAllBytesAsync(path, bytes, TestToken);
        var read = await SourceModInspector.ReadAsync(home.FullName, "example.pak", TestToken);
        Assert.False(read.Complete);
        Assert.Null(read.Sha256);
        Assert.Equal(bytes.LongLength, read.FileLength);
        Assert.Equal(SourceModInspector.MaxReadBytes, read.Bytes.Length);
        Assert.Equal(42, read.Bytes[0]);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, TestToken));
    }

    [Fact]
    public void Bounded_traversal_rejects_an_excessive_inventory()
    {
        Directory.CreateDirectory(Path.Combine(home.FullName, "first"));
        Directory.CreateDirectory(Path.Combine(home.FullName, "second"));
        Assert.Throws<InvalidDataException>(() =>
            SafeRecursiveTraversal.Snapshot(home.FullName, 1, TestToken));
    }

    public void Dispose()
    {
        home.Delete(recursive: true);
    }
}
