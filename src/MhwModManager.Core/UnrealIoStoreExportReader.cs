using System.Buffers.Binary;

namespace MhwModManager.Core;

public static class UnrealIoStoreExportReader
{
    public const int MaximumTocBytes = 4 * 1024 * 1024;
    private const int HeaderBytes = 144;
    private const int ChunkIdBytes = 12;
    private const int OffsetLengthBytes = 10;
    private const int MetadataBytes = 33;

    // Version 2 (DirectoryIndex) uses chunk type 2 for ExportBundleData and
    // stores a 32-byte declared digest followed by flags for each chunk.
    // https://github.com/trumank/retoc/blob/885a8dae740cb1ce1e41ff2e74f67f9f0c118237/retoc/src/lib.rs
    public static IReadOnlyDictionary<string, string>? Read(Stream input)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!input.CanSeek || input.Length is < HeaderBytes or > MaximumTocBytes) return null;
        input.Position = 0;
        Span<byte> header = stackalloc byte[HeaderBytes];
        if (input.ReadAtLeast(header, HeaderBytes, false) != HeaderBytes ||
            !header[..16].SequenceEqual("-==--==--==--==-"u8) ||
            header[16] != 2 || (header[80] & 6) != 0 || Field(header, 20) != HeaderBytes) return null;

        var count = Field(header, 24);
        var blocks = Field(header, 28);
        var blockEntryBytes = Field(header, 32);
        var methods = Field(header, 36);
        var methodNameBytes = Field(header, 40);
        var directoryBytes = Field(header, 48);
        if (count is 0 or > 4096 || blockEntryBytes != 12 || methods > 64 || methodNameBytes > 256)
            return null;

        var metadataOffset = HeaderBytes + count * (ChunkIdBytes + OffsetLengthBytes) +
            (long)blocks * blockEntryBytes + methods * methodNameBytes + directoryBytes;
        if (metadataOffset + count * MetadataBytes != input.Length) return null;

        var ids = new byte[count * ChunkIdBytes];
        var metadata = new byte[count * MetadataBytes];
        if (input.ReadAtLeast(ids, ids.Length, false) != ids.Length) return null;
        input.Position = metadataOffset;
        if (input.ReadAtLeast(metadata, metadata.Length, false) != metadata.Length) return null;

        var exports = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < count; index++)
        {
            var id = ids.AsSpan(index * ChunkIdBytes, ChunkIdBytes);
            if (id[^1] != 2) continue;
            var digest = metadata.AsSpan(index * MetadataBytes, MetadataBytes - 1);
            if (!digest.ContainsAnyExcept((byte)0) ||
                !exports.TryAdd(Convert.ToHexStringLower(id), Convert.ToHexStringLower(digest))) return null;
        }
        return exports;
    }

    private static uint Field(ReadOnlySpan<byte> header, int offset)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return BinaryPrimitives.ReadUInt32LittleEndian(header[offset..]);
    }
}
