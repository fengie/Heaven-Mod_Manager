using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

/// <summary>Reads and hashes uncompressed, unencrypted version 11 PAK entries without extracting them.</summary>
public static class UnrealPakAssetReader
{
    private const int FooterBytes = 221;
    private const int DataHeaderBytes = 53;
    private const int MaximumIndexBytes = 4 * 1024 * 1024;
    private const int MaximumEntries = 16_384;
    public const int MaximumContainerBytes = 32 * 1024 * 1024;
    private const uint Magic = 0x5A6F12E1;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly Encoding StrictUtf16 = new UnicodeEncoding(false, false, true);

    /// <remarks>Layout reference: repak v0.2.3, footer.rs, pak.rs, entry.rs and ext.rs.
    /// Null indicates an unsupported, incomplete or invalid index. Never return a partial inventory.</remarks>
    public static IReadOnlyDictionary<string, string>? Read(Stream input, CancellationToken ct = default)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!input.CanRead || !input.CanSeek || input.Length is <= FooterBytes or > MaximumContainerBytes)
            return null;
        try
        {
            var footerStart = input.Length - FooterBytes;
            input.Position = footerStart;
            Span<byte> footer = stackalloc byte[FooterBytes];
            input.ReadExactly(footer);
            if (footer[16] != 0 || BinaryPrimitives.ReadUInt32LittleEndian(footer[17..]) != Magic ||
                BinaryPrimitives.ReadUInt32LittleEndian(footer[21..]) != 11) return null;

            var indexOffset = BinaryPrimitives.ReadInt64LittleEndian(footer[25..]);
            var indexSize = BinaryPrimitives.ReadInt64LittleEndian(footer[33..]);
            using var index = ReadIndex(input, indexOffset, indexSize, footerStart, footer.Slice(41, 20));
            var mount = ReadUnrealString(index).Replace('\\', '/');
            // The prefix is part of the game's mount namespace. It is never a filesystem path.
            if (!mount.StartsWith("../../../", StringComparison.Ordinal) || !mount.EndsWith('/')) return null;
            mount = mount[9..];
            if (mount.Length != 0 && !PathRules.IsSafeArchiveRelativePath(mount.TrimEnd('/'))) return null;

            var entryCount = index.ReadInt32();
            if (entryCount is <= 0 or > MaximumEntries) return null;
            _ = index.ReadUInt64(); // Path hash seed.
            switch (index.ReadUInt32())
            {
                case 0: break;
                case 1: Skip(index, 36); break;
                default: return null;
            }
            if (index.ReadUInt32() != 1) return null;
            var directoryOffset = index.ReadInt64();
            var directorySize = index.ReadInt64();
            using var directory = ReadIndex(input, directoryOffset, directorySize, footerStart, index.ReadBytes(20));
            var entriesSize = index.ReadInt32();
            if (entriesSize is <= 0 or > MaximumIndexBytes) return null;
            using var entries = new BinaryReader(new MemoryStream(index.ReadBytes(entriesSize), writable: false));
            if (entries.BaseStream.Length != entriesSize || index.ReadInt32() != 0) return null;

            var directoryCount = directory.ReadInt32();
            if (directoryCount is <= 0 or > MaximumEntries) return null;
            var inventory = new Dictionary<string, string>(entryCount, PathRules.Comparer);
            var payloadLimit = Math.Min(indexOffset, directoryOffset);
            var payloadBudget = input.Length;
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var scratch = new byte[16 * 1024];
            for (var i = 0; i < directoryCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                var parent = ReadUnrealString(directory).Replace('\\', '/');
                if (parent.StartsWith('/')) parent = parent[1..];
                if (parent.Length > 0 && (!parent.EndsWith('/') ||
                    !PathRules.IsSafeArchiveRelativePath(parent.TrimEnd('/')))) return null;
                var count = directory.ReadInt32();
                if (count < 0 || count > entryCount - inventory.Count) return null;
                for (var j = 0; j < count; j++)
                {
                    var name = ReadUnrealString(directory);
                    if (!PathRules.IsSafeArchiveRelativePath(name) || name.Contains('/') || name.Contains('\\')) return null;
                    var entryOffset = directory.ReadInt32();
                    if (entryOffset < 0 || entryOffset > entriesSize - 4) return null;
                    var hash = HashEntry(input, entries, entryOffset, payloadLimit, ref payloadBudget, hasher, scratch, ct);
                    var asset = mount + parent + name;
                    if (asset.Contains("//", StringComparison.Ordinal) || !inventory.TryAdd(asset, hash)) return null;
                }
            }
            return inventory.Count == entryCount && directory.BaseStream.Position == directory.BaseStream.Length
                ? inventory : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or DecoderFallbackException or OverflowException)
        {
            return null;
        }
    }

    private static BinaryReader ReadIndex(Stream input, long offset, long size, long limit, ReadOnlySpan<byte> expected)
    {
        if (size is <= 0 or > MaximumIndexBytes || offset < 0 || offset > limit - size || expected.Length != 20)
            throw new InvalidDataException("Invalid PAK index bounds.");
        input.Position = offset;
        var bytes = new byte[(int)size];
        input.ReadExactly(bytes);
        // The Unreal footer specifies SHA-1 for index integrity. Asset identity below uses SHA-256.
#pragma warning disable CA5350
        Span<byte> digest = stackalloc byte[20];
        SHA1.HashData(bytes, digest);
#pragma warning restore CA5350
        if (!digest.SequenceEqual(expected)) throw new InvalidDataException("PAK index digest did not match.");
        return new BinaryReader(new MemoryStream(bytes, writable: false));
    }

    private static string HashEntry(Stream input, BinaryReader entries, int entryOffset, long payloadLimit,
        ref long payloadBudget, IncrementalHash hasher, byte[] scratch, CancellationToken ct)
    {
        entries.BaseStream.Position = entryOffset;
        var flags = entries.ReadUInt32();
        // Bits 6 through 28 encode compression blocks, entry encryption and compression method.
        if ((flags & 0x1fffffc0u) != 0) throw new InvalidDataException("Unsupported PAK entry compression or encryption.");
        if ((flags & 0x3fu) == 0x3f) _ = entries.ReadUInt32();
        var offset = checked((long)((flags & (1u << 31)) != 0 ? entries.ReadUInt32() : entries.ReadUInt64()));
        var length = checked((long)((flags & (1u << 30)) != 0 ? entries.ReadUInt32() : entries.ReadUInt64()));
        if (length > payloadBudget || offset > payloadLimit - DataHeaderBytes - length)
            throw new InvalidDataException("PAK entry exceeds the data region or read budget.");
        payloadBudget -= length;
        input.Position = offset;
        Span<byte> header = stackalloc byte[DataHeaderBytes];
        input.ReadExactly(header);
        if (BinaryPrimitives.ReadInt64LittleEndian(header[8..]) != length ||
            BinaryPrimitives.ReadInt64LittleEndian(header[16..]) != length ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[24..]) != 0 || header[48] != 0)
            throw new InvalidDataException("The PAK entry index and header disagree.");
        while (length > 0)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = scratch.AsSpan(0, (int)Math.Min(length, scratch.Length));
            input.ReadExactly(chunk);
            hasher.AppendData(chunk);
            length -= chunk.Length;
        }
        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    private static string ReadUnrealString(BinaryReader reader)
    {
        var length = reader.ReadInt32();
        if (length is < -4096 or > 4096) throw new InvalidDataException("PAK string exceeds the path limit.");
        if (length == 0) return "";
        var wide = length < 0;
        var byteCount = wide ? -length * 2 : length;
        var bytes = reader.ReadBytes(byteCount);
        var terminator = wide ? 2 : 1;
        if (bytes.Length != byteCount || bytes.AsSpan(^terminator).IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("PAK string terminator is invalid.");
        var value = (wide ? StrictUtf16 : StrictUtf8).GetString(bytes.AsSpan(0, byteCount - terminator));
        if (value.Contains('\0')) throw new InvalidDataException("PAK string has an embedded terminator.");
        return value;
    }

    private static void Skip(BinaryReader reader, int count)
    {
        if (reader.ReadBytes(count).Length != count) throw new EndOfStreamException();
    }
}
