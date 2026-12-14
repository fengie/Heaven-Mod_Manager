using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

/// <summary>Hashes unencrypted PAK assets in uncompressed version 11 and raw or Zlib version 3 archives.</summary>
public static class UnrealPakAssetReader
{
    private const int FooterBytes = 221;
    private const int LegacyFooterBytes = 44;
    private const int DataHeaderBytes = 53;
    private const int MaximumIndexBytes = 4 * 1024 * 1024;
    private const int MaximumEntries = 16_384;
    public const int MaximumContainerBytes = 384 * 1024 * 1024;
    private const int MaximumCompressedEntryBytes = 32 * 1024 * 1024;
    private const uint Magic = 0x5A6F12E1;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly Encoding StrictUtf16 = new UnicodeEncoding(false, false, true);

    /// <remarks>Layout reference: repak v0.2.3, footer.rs, pak.rs, entry.rs and ext.rs.
    /// Null indicates an unsupported, incomplete or invalid index. Never return a partial inventory.</remarks>
    public static IReadOnlyDictionary<string, string>? Read(Stream input, CancellationToken ct = default)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return ReadCore(input,false,ct);
    }

    // Directory evidence only. Compressed members never acquire an invented
    // content digest or count toward verified conflict coverage.
    internal static HashSet<string>? ReadTargetNames(Stream input,CancellationToken ct)
    {
        using var trace=MasterDebugLog.BeginMethod();
        return ReadCore(input,true,ct)?.Keys.ToHashSet(PathRules.Comparer);
    }

    private static Dictionary<string,string>? ReadCore(Stream input,bool namesOnly,CancellationToken ct)
    {
        using var trace=MasterDebugLog.BeginMethod();
        if (!input.CanRead || !input.CanSeek || input.Length is <= LegacyFooterBytes or > MaximumContainerBytes)
            return null;
        try
        {
            input.Position = input.Length - LegacyFooterBytes;
            Span<byte> legacyFooter = stackalloc byte[LegacyFooterBytes];
            input.ReadExactly(legacyFooter);
            if (BinaryPrimitives.ReadUInt32LittleEndian(legacyFooter) == Magic &&
                BinaryPrimitives.ReadUInt32LittleEndian(legacyFooter[4..]) == 3)
                return namesOnly ? null : ReadLegacy(input, legacyFooter, ct);
            if (input.Length <= FooterBytes) return null;

            var footerStart = input.Length - FooterBytes;
            input.Position = footerStart;
            Span<byte> footer = stackalloc byte[FooterBytes];
            input.ReadExactly(footer);
            if (footer[16] != 0 || BinaryPrimitives.ReadUInt32LittleEndian(footer[17..]) != Magic ||
                BinaryPrimitives.ReadUInt32LittleEndian(footer[21..]) != 11) return null;

            var indexOffset = BinaryPrimitives.ReadInt64LittleEndian(footer[25..]);
            var indexSize = BinaryPrimitives.ReadInt64LittleEndian(footer[33..]);
            using var index = ReadIndex(input, indexOffset, indexSize, footerStart, footer.Slice(41, 20));
            var mount = ReadMount(index);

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
                    var hash = namesOnly ? string.Empty : HashEntry(input, entries, entryOffset, payloadLimit, ref payloadBudget, hasher, scratch, ct);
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

    private static Dictionary<string, string>? ReadLegacy(Stream input, ReadOnlySpan<byte> footer,
        CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var indexStart = BinaryPrimitives.ReadInt64LittleEndian(footer[8..]);
        var indexSize = BinaryPrimitives.ReadInt64LittleEndian(footer[16..]);
        var footerStart = input.Length - LegacyFooterBytes;
        if (indexSize <= 0 || indexStart != footerStart - indexSize) return null;
        using var index = ReadIndex(input, indexStart, indexSize, footerStart, footer[24..]);
        var mount = ReadMount(index);
        var count = index.ReadInt32();
        if (count is <= 0 or > MaximumEntries) return null;

        var inventory = new Dictionary<string, string>(count, PathRules.Comparer);
        var storedBudget = indexStart;
        // Small compressed maps can exceed 8:1. Limit the extra allowance to 4 MiB
        // and retain both the normal ratio and absolute ceiling on larger files.
        var smallArchiveBudget = Math.Min(4L * 1024 * 1024, input.Length * 16);
        var decodedBudget = Math.Min(MaximumContainerBytes, Math.Max(smallArchiveBudget, input.Length * 8));
        var scratch = new byte[16 * 1024];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
#pragma warning disable CA5350 // PAK v3 mandates SHA-1 for the stored data checksum only.
        using var checksum = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
#pragma warning restore CA5350
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var path = ReadUnrealString(index).Replace('\\', '/');
            if (!PathRules.IsSafeArchiveRelativePath(path) || path.Contains("//", StringComparison.Ordinal))
                return null;
            var recordStart = index.BaseStream.Position;
            var offset = index.ReadInt64();
            var stored = index.ReadInt64();
            var decoded = index.ReadInt64();
            var method = index.ReadUInt32();
            var storedDigest = index.ReadBytes(20);
            if (offset < 0 || stored < 0 || stored > storedBudget || decoded < 0 || decoded > decodedBudget ||
                storedDigest.Length != 20 || method > 1) return null;

            var blocks = method == 1 ? index.ReadInt32() : 0;
            if (method == 1 && blocks is <= 0 or > 1024) return null;
            var headerLength = DataHeaderBytes + (method == 1 ? 4 + blocks * 16 : 0);
            if (offset > indexStart - headerLength - stored) return null;
            var dataStart = offset + headerLength;
            var blockLengths = new int[blocks];
            var nextBlock = dataStart;
            for (var block = 0; block < blocks; block++)
            {
                var start = index.ReadInt64();
                var end = index.ReadInt64();
                if (start != nextBlock || end <= start || end > dataStart + stored) return null;
                blockLengths[block] = (int)(end - start);
                nextBlock = end;
            }
            if (index.ReadByte() != 0) return null; // Encrypted and deleted entries are opaque.
            var blockSize = index.ReadUInt32();
            if (method == 0 ? decoded != stored
                : blockSize == 0 || nextBlock != dataStart + stored || blocks != (decoded + blockSize - 1) / blockSize)
                return null;

            // The on-disk record repeats the protected index descriptor with a zero relative offset.
            index.BaseStream.Position = recordStart + sizeof(long);
            var indexedHeader = index.ReadBytes(headerLength - sizeof(long));
            input.Position = offset;
            var dataHeader = new byte[headerLength];
            input.ReadExactly(dataHeader);
            if (BinaryPrimitives.ReadInt64LittleEndian(dataHeader) != 0 ||
                !dataHeader.AsSpan(sizeof(long)).SequenceEqual(indexedHeader)) return null;

            storedBudget -= stored;
            decodedBudget -= decoded;
            if (method == 0)
            {
                AppendPayload(input, stored, hash, scratch, ct, checksum);
                if (!checksum.GetHashAndReset().AsSpan().SequenceEqual(storedDigest)) return null;
            }
            else
            {
                // Preserve the original allocation ceiling even for large archives.
                if (stored > MaximumCompressedEntryBytes) return null;
                var bytes = new byte[(int)stored];
                input.ReadExactly(bytes);
                checksum.AppendData(bytes);
                if (!checksum.GetHashAndReset().AsSpan().SequenceEqual(storedDigest)) return null;
                var blockOffset = 0;
                foreach (var length in blockLengths)
                {
                    using var compressed = new MemoryStream(bytes, blockOffset, length, writable: false);
                    using var decompressed = new ZLibStream(compressed, CompressionMode.Decompress);
                    var expected = Math.Min(decoded, blockSize);
                    AppendPayload(decompressed, expected, hash, scratch, ct);
                    if (decompressed.ReadByte() != -1) return null;
                    blockOffset += length;
                    decoded -= expected;
                }
                if (decoded != 0) return null;
            }
            if (!inventory.TryAdd(mount + path, Convert.ToHexStringLower(hash.GetHashAndReset()))) return null;
        }
        return index.BaseStream.Position == index.BaseStream.Length ? inventory : null;
    }

    private static string ReadMount(BinaryReader index)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var mount = ReadUnrealString(index).Replace('\\', '/');
        // The prefix is part of the game's mount namespace.
        if (!mount.StartsWith("../../../", StringComparison.Ordinal) || !mount.EndsWith('/'))
            throw new InvalidDataException("Invalid PAK mount prefix.");
        mount = mount[9..];
        if (mount.Length != 0 && !PathRules.IsSafeArchiveRelativePath(mount.TrimEnd('/')))
            throw new InvalidDataException("Invalid PAK mount path.");
        return mount;
    }

    private static BinaryReader ReadIndex(Stream input, long offset, long size, long limit, ReadOnlySpan<byte> expected)
    {
        using var trace = MasterDebugLog.BeginMethod();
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
        using var trace = MasterDebugLog.BeginMethod();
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
        AppendPayload(input, length, hasher, scratch, ct);
        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    private static void AppendPayload(Stream input, long length, IncrementalHash hasher, byte[] scratch,
        CancellationToken ct, IncrementalHash? checksum = null)
    {
        using var trace = MasterDebugLog.BeginMethod();
        while (length > 0)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = scratch.AsSpan(0, (int)Math.Min(length, scratch.Length));
            input.ReadExactly(chunk);
            hasher.AppendData(chunk);
            checksum?.AppendData(chunk);
            length -= chunk.Length;
        }
    }

    private static string ReadUnrealString(BinaryReader reader)
    {
        using var trace = MasterDebugLog.BeginMethod();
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
        using var trace = MasterDebugLog.BeginMethod();
        if (reader.ReadBytes(count).Length != count) throw new EndOfStreamException();
    }
}
