using System.IO.Compression;
using System.Text;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class SourceCorpusCensusTests : IDisposable
{
    private readonly DirectoryInfo home = Directory.CreateTempSubdirectory("manager-corpus-census-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Census_discovers_nested_original_archives_and_unknown_extensions_without_metadata()
    {
        var source = Directory.CreateDirectory(Path.Combine(home.FullName, "source")).FullName;
        var archive = Path.Combine(source, "collection.zip");
        var original = MakeZip(("mods/inner.zip", MakeZip(("nativePC/pl/data.unfamiliar",
            Encoding.UTF8.GetBytes("unrecognized payload")))), ("readme.txt", Encoding.UTF8.GetBytes("instructions")));
        await File.WriteAllBytesAsync(archive, original, Ct);
        await File.WriteAllTextAsync(Path.Combine(source, "Engine.ini"), "[Settings]\nKey=Value", Ct);
        var report = await SourceModInspector.CensusAsync(source, Ct);
        Assert.True(report.InventoryComplete);
        Assert.Equal(3, report.Scopes.Count);
        Assert.Equal(5, report.ListedFiles);
        Assert.Equal(2, report.TransportReferences);
        Assert.Equal(0, report.UnresolvedTransportReferences);
        Assert.Equal(1, report.Extensions[".unfamiliar"]);
        Assert.False(report.PayloadContentsVerified);
        var deepest = Assert.Single(report.Scopes, scope => scope.ArchiveChain.Count == 2);
        Assert.Equal(["collection.zip", "mods/inner.zip"], deepest.ArchiveChain);
        Assert.Equal("nativePC/pl/data.unfamiliar", Assert.Single(deepest.Entries).RelativePath);
        Assert.Equal(original, await File.ReadAllBytesAsync(archive, Ct));
        Assert.False(Directory.Exists(Path.Combine(home.FullName, "State")));
    }

    [Fact]
    public async Task Loose_archive_signatures_discover_misnamed_and_extensionless_sources()
    {
        var source = Directory.CreateDirectory(Path.Combine(home.FullName, "source")).FullName;
        var first = MakeZip(("one.ini", [1]));
        var second = MakeZip(("two.lua", [2]));
        await File.WriteAllBytesAsync(Path.Combine(source, "download.bin"), first, Ct);
        await File.WriteAllBytesAsync(Path.Combine(source, "download"), second, Ct);
        await File.WriteAllBytesAsync(Path.Combine(source, "ordinary.bin"), [1, 2, 3], Ct);

        var report = await SourceModInspector.CensusAsync(source, Ct);
        Assert.True(report.InventoryComplete);
        Assert.Equal(3, report.LooseSignatureProbes);
        Assert.Equal(2, report.SignatureDiscoveredLooseTransports);
        Assert.Empty(report.LooseSignatureProbeFailures);
        Assert.Equal(2, report.TransportReferences);
        Assert.Equal(5, report.ListedFiles);
        Assert.Equal("one.ini", Assert.Single(Assert.Single(report.Scopes,
            scope => scope.ArchiveChain.SequenceEqual(["download.bin"])).Entries).RelativePath);
        Assert.Equal("two.lua", Assert.Single(Assert.Single(report.Scopes,
            scope => scope.ArchiveChain.SequenceEqual(["download"])).Entries).RelativePath);
        Assert.DoesNotContain(report.Scopes, scope => scope.ArchiveChain.SequenceEqual(["ordinary.bin"]));
        Assert.False(report.PayloadContentsVerified);
        Assert.Equal(first, await File.ReadAllBytesAsync(Path.Combine(source, "download.bin"), Ct));
        Assert.Equal(second, await File.ReadAllBytesAsync(Path.Combine(source, "download"), Ct));
    }

    [Fact]
    public async Task Known_unsupported_split_volume_names_keep_their_review_boundary()
    {
        var path = Path.Combine(home.FullName, "collection.001");
        await File.WriteAllBytesAsync(path, MakeZip(("payload.ini", [1])), Ct);
        var report = await SourceModInspector.CensusAsync(home.FullName, Ct);
        Assert.False(report.InventoryComplete);
        Assert.Equal(0, report.SignatureDiscoveredLooseTransports);
        Assert.Equal(1, report.UnresolvedTransportReferences);
        Assert.Equal("unsupported-transport", Assert.Single(report.Scopes,
            scope => scope.ArchiveChain.SequenceEqual(["collection.001"])).Status);
        Assert.Throws<InvalidDataException>(() => SourceModInspector.Inspect(path, Ct));
    }

    [Fact]
    public async Task Unreadable_unknown_loose_file_does_not_disappear_from_signature_coverage()
    {
        var source = Directory.CreateDirectory(Path.Combine(home.FullName, "source")).FullName;
        var unknown = Path.Combine(source, "opaque.bin");
        await File.WriteAllBytesAsync(unknown, [1, 2, 3], Ct);
        await File.WriteAllBytesAsync(Path.Combine(source, "working.zip"), MakeZip(("known.lua", [4])), Ct);
        using var held = new FileStream(unknown, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var report = await SourceModInspector.CensusAsync(source, Ct);
        Assert.False(report.InventoryComplete);
        Assert.Equal("opaque.bin", Assert.Single(report.LooseSignatureProbeFailures).RelativePath);
        Assert.Equal(0, report.LooseSignatureProbes);
        Assert.Equal(1, report.TransportReferences);
        Assert.Equal("listed", Assert.Single(report.Scopes,
            scope => scope.ArchiveChain.SequenceEqual(["working.zip"])).Status);
    }

    [Fact]
    public async Task Corrupt_and_unsupported_transport_files_remain_explicit_while_other_sources_are_listed()
    {
        var source = Directory.CreateDirectory(Path.Combine(home.FullName, "source")).FullName;
        await File.WriteAllTextAsync(Path.Combine(source, "broken.zip"), "not an archive", Ct);
        await File.WriteAllTextAsync(Path.Combine(source, "unknown.tar"), "unsupported", Ct);
        await File.WriteAllBytesAsync(Path.Combine(source, "working.zip"),
            MakeZip(("actual.lua", Encoding.UTF8.GetBytes("return true"))), Ct);
        var report = await SourceModInspector.CensusAsync(source, Ct);
        Assert.False(report.InventoryComplete);
        Assert.Equal(3, report.TransportReferences);
        Assert.Equal(2, report.UnresolvedTransportReferences);
        Assert.Equal("unreadable", Assert.Single(report.Scopes,
            scope => scope.ArchiveChain.SequenceEqual(["broken.zip"])).Status);
        Assert.Equal("unsupported-transport", Assert.Single(report.Scopes,
            scope => scope.ArchiveChain.SequenceEqual(["unknown.tar"])).Status);
        Assert.Equal("listed", Assert.Single(report.Scopes,
            scope => scope.ArchiveChain.SequenceEqual(["working.zip"])).Status);
    }

    [Fact]
    public async Task Archive_and_entry_budgets_do_not_claim_complete_coverage()
    {
        var source = Directory.CreateDirectory(Path.Combine(home.FullName, "source")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(source, "a.zip"), MakeZip(("one.ini", [1]), ("two.lua", [2])), Ct);
        await File.WriteAllBytesAsync(Path.Combine(source, "b.zip"), MakeZip(("three.bin", [3])), Ct);
        var limited = await SourceModInspector.CensusAsync(source, new(3, 1), Ct);
        Assert.False(limited.InventoryComplete);
        Assert.Equal(3, limited.ListedFiles);
        Assert.Equal(1, limited.OmittedKnownEntries);
        Assert.Equal(2, limited.UnresolvedTransportReferences);
        Assert.Contains(limited.Scopes, scope => scope.Status == "entry-budget");
        Assert.Contains(limited.Scopes, scope => scope.Status == "archive-budget");
    }

    [Fact]
    public async Task Unsafe_archive_manifest_is_recorded_without_traversing_or_extracting_it()
    {
        var outer = Path.Combine(home.FullName, "outer.zip");
        var original = MakeZip(("../escape.txt", [1]), ("inside.zip", MakeZip(("data.txt", [2]))));
        await File.WriteAllBytesAsync(outer, original, Ct);
        var result = await SourceModInspector.CensusAsync(outer, Ct);
        Assert.False(result.InventoryComplete);
        var root = Assert.Single(result.Scopes, scope => scope.ArchiveChain.Count == 0);
        Assert.Equal("unsafe-manifest", root.Status);
        Assert.Equal(2, root.Entries.Count);
        Assert.Equal("unsafe-parent", Assert.Single(result.Scopes, scope => scope.ArchiveChain.Count == 1).Status);
        Assert.Equal(original, await File.ReadAllBytesAsync(outer, Ct));
        Assert.Single(home.GetFiles());
        Assert.Empty(home.GetDirectories());
    }

    private static byte[] MakeZip(params (string Name, byte[] Bytes)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(bytes);
            }
        }
        return buffer.ToArray();
    }

    public void Dispose() => home.Delete(recursive: true);
}
