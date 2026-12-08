using System.IO.Compression;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class ArchiveManifestLimitsTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("umm-archive-manifest-").FullName;
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Directory_entries_count_toward_inspection_and_extraction_limits()
    {
        var archive = CreateArchive("over.zip", "a/", "b/", "c/");
        var inspector = new ArchiveInspector(maxEntries: 3);
        var target = Path.Combine(home, "over");

        await Assert.ThrowsAsync<InvalidDataException>(() => inspector.InspectAsync(archive, TestToken));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            inspector.ExtractSafelyAsync(archive, target, home, TestToken));
        Assert.False(Directory.Exists(target));
        Assert.True(File.Exists(archive));
    }

    [Fact]
    public async Task Exact_entry_limit_accepts_safe_directory_metadata_and_payload()
    {
        var archive = CreateArchive("exact.zip", "a/", "b/");
        var inspector = new ArchiveInspector(maxEntries: 3);
        var target = Path.Combine(home, "exact");

        Assert.Equal(3, (await inspector.InspectAsync(archive, TestToken)).Entries.Count);
        await inspector.ExtractSafelyAsync(archive, target, home, TestToken);
        Assert.Equal("payload", await File.ReadAllTextAsync(
            Path.Combine(target, "payload.bin"), TestToken));
    }

    [Theory]
    [InlineData("../outside/")]
    [InlineData("payload.bin/")]
    public async Task Unsafe_or_colliding_directory_entry_refuses_entire_extraction(string directory)
    {
        var archive = CreateArchive("invalid.zip", directory);
        var target = Path.Combine(home, "invalid");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new ArchiveInspector().ExtractSafelyAsync(archive, target, home, TestToken));
        Assert.False(Directory.Exists(target));
        Assert.False(Directory.Exists(Path.Combine(home, "outside")));
        Assert.True(File.Exists(archive));
    }

    [Fact]
    public async Task Reviewed_directory_extracts_only_the_exact_original_subtree()
    {
        var archive = Path.Combine(home, "case-distinct-subtrees.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("Mod/one.txt").Open()))
                writer.Write("first");
            using (var writer = new StreamWriter(zip.CreateEntry("mod/two.txt").Open()))
                writer.Write("second");
            using (var writer = new StreamWriter(zip.CreateEntry("independent.txt").Open()))
                writer.Write("unrelated");
        }

        var original = await File.ReadAllBytesAsync(archive, TestToken);
        var inspector = new ArchiveInspector();
        var upperTarget = Path.Combine(home, "upper");
        var lowerTarget = Path.Combine(home, "lower");
        var limits = new ArchiveExtractionLimits(1024, 1024);

        await inspector.ExtractReviewedMemberAsync(archive, upperTarget, home, limits, "Mod", true, TestToken);
        await inspector.ExtractReviewedMemberAsync(archive, lowerTarget, home, limits, "mod", true, TestToken);

        Assert.Equal("first", await File.ReadAllTextAsync(
            Path.Combine(upperTarget, "Mod", "one.txt"), TestToken));
        Assert.Equal("second", await File.ReadAllTextAsync(
            Path.Combine(lowerTarget, "mod", "two.txt"), TestToken));
        Assert.Single(Directory.GetFiles(upperTarget, "*", SearchOption.AllDirectories));
        Assert.Single(Directory.GetFiles(lowerTarget, "*", SearchOption.AllDirectories));
        Assert.Equal(original, await File.ReadAllBytesAsync(archive, TestToken));
    }

    [Fact]
    public async Task Reviewed_file_rejects_a_case_alias_without_creating_output()
    {
        var archive = CreateArchive("case-alias.zip");
        var original = await File.ReadAllBytesAsync(archive, TestToken);
        var inspector = new ArchiveInspector();
        var target = Path.Combine(home, "alias");
        var limits = new ArchiveExtractionLimits(1024, 1024);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            inspector.ExtractReviewedMemberAsync(archive, target, home, limits,
                "Payload.bin", false, TestToken));
        Assert.False(Directory.Exists(target));
        Assert.Equal(original, await File.ReadAllBytesAsync(archive, TestToken));

        await inspector.ExtractReviewedMemberAsync(archive, target, home, limits,
            "payload.bin", false, TestToken);
        Assert.Equal("payload", await File.ReadAllTextAsync(
            Path.Combine(target, "payload.bin"), TestToken));
    }

    private string CreateArchive(string name, params string[] directories)
    {
        var path = Path.Combine(home, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("payload.bin").Open()))
            writer.Write("payload");
        foreach (var directory in directories)
            zip.CreateEntry(directory);
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(home, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }
}
