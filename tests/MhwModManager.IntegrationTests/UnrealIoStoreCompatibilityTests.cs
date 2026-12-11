using System.Buffers.Binary;
using System.Security.Cryptography;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class UnrealIoStoreCompatibilityTests
{
    [Theory]
    [InlineData(0, 42, false)]
    [InlineData(0, 43, true)]
    [InlineData(1, 43, false)]
    public void PreviewComparesExactExportChunkAcrossDifferentContainerNames(
        byte secondChunkIndex, byte secondHash, bool expectsReview)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var game = GameProfile.Generic("stellar-blade", "Stellar Blade", root.FullName,
                "SB.exe", "SB/Content/Paks", "unreal-paks");
            var blobRoot = root.CreateSubdirectory("blobs");
            var store = new BlobStore(blobRoot.FullName, new ManagerDatabase(Path.Combine(root.FullName, "catalog.db")));
            ModDescriptor first = new("a", "a", "First package", root.FullName, true, 0);
            ModDescriptor second = new("b", "b", "Second package", root.FullName, true, 1);

            ModFileDescriptor Capture(ModDescriptor mod, byte[] table)
            {
                var digest = Convert.ToHexStringLower(SHA256.HashData(table));
                File.WriteAllBytes(store.PathFor(digest), table);
                return new(mod.Id, $@"root\SB\Content\Paks\~mods\{mod.Id}.utoc",
                    digest, null, table.Length, DateTimeOffset.UnixEpoch, FileClass.Other);
            }

            var a = Capture(first, WriteTable(0, 42));
            var b = Capture(second, WriteTable(secondChunkIndex, secondHash));
            var planner = new DeploymentPlanner(new ConflictEngine(game), game,
                pakAssets: new CapturedUnrealPakAssets(store).Read);
            var snapshot = new PlannerSnapshot([first, second], [a, b], [], new Dictionary<string, string>(),
                new Dictionary<string, string>(), new Dictionary<string, DeploymentManifestEntry>(),
                new Dictionary<string, string?>());
            var proposal = planner.Build(snapshot);
            Assert.False(proposal.IsBlocked);
            Assert.Equal(2, proposal.Changes.Count);
            var review = DeploymentReview.Project(proposal, snapshot.Mods);
            Assert.Equal(expectsReview, review.Any(row => row.Action == "Review overlap" &&
                row.ReasonCode == "unreal-iostore-export-overlap" &&
                row.Detail.Contains("First package", StringComparison.Ordinal) &&
                row.Detail.Contains("Second package", StringComparison.Ordinal)));
            Assert.DoesNotContain(review, row => row.Action == "Coverage incomplete");

            var baseline = new[] { a, b }.ToDictionary(file => file.Path, file =>
                new DeploymentManifestEntry(file.Path, file.ModId, file.BlobSha256, file.BlobSha256,
                    null, DateTimeOffset.UnixEpoch), PathRules.Comparer);
            var keep = planner.Build(snapshot with { CurrentManifest = baseline });
            Assert.DoesNotContain(keep.Conflicts, decision => decision.ReasonCode == "unreal-iostore-export-overlap");

            var invalid = WriteTable(0, 43);
            invalid[16] = 3;
            var partial = planner.Build(snapshot with { Files = [a, Capture(second, invalid)] });
            Assert.Contains(DeploymentReview.Project(partial, snapshot.Mods),
                row => row.Action == "Coverage incomplete" && row.ReasonCode == "unreal-iostore-coverage-incomplete");
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void ReaderRejectsTruncatedSignedAndEmptyDigestTables()
    {
        var valid = WriteTable(0, 42);
        Assert.Single(UnrealIoStoreExportReader.Read(new MemoryStream(valid))!);
        Assert.Null(UnrealIoStoreExportReader.Read(new MemoryStream(valid[..^1])));
        var signed = valid.ToArray();
        signed[80] |= 4;
        Assert.Null(UnrealIoStoreExportReader.Read(new MemoryStream(signed)));
        Assert.Null(UnrealIoStoreExportReader.Read(new MemoryStream(WriteTable(0, 0))));
    }

    private static byte[] WriteTable(byte chunkIndex, byte hash)
    {
        // Version 2 header, one export ID, offset/length, one compression
        // block and one metadata record storing the declared digest.
        const int headerBytes = 144;
        const int metadataOffset = headerBytes + 12 + 10 + 12;
        var table = new byte[metadataOffset + 33];
        "-==--==--==--==-"u8.CopyTo(table);
        table[16] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(20), headerBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(24), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(28), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(32), 12);
        table[headerBytes] = 0xA5;
        table[headerBytes + 8] = chunkIndex;
        table[headerBytes + 11] = 2;
        table[metadataOffset] = hash;
        return table;
    }
}
