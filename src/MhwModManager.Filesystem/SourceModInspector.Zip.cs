using System.IO.Compression;
using System.IO.Hashing;
using System.Security.Cryptography;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

public static partial class SourceModInspector
{
    private static async Task<SourceModRead> ReadSelectedRangeAsync(string source, string relative,
        long offset, int count, long remaining, string? protectedRoot, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ct.ThrowIfCancellationRequested();
        // Ordinary ZIP entries have independent compressed streams. Do not
        // materialize a large asset merely to inspect its header. Other archive
        // types keep the existing bounded extraction/solid-decoder path.
        if (!Directory.Exists(source) && Path.GetExtension(source).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            EnsureOrdinaryPath(source, ct);
            using var sourceLock = File.OpenRead(source);
            var signature = new byte[4];
            var read = await sourceLock.ReadAtLeastAsync(signature, signature.Length,
                false, ct).ConfigureAwait(false);
            if (read == signature.Length && signature[0] == 'P' && signature[1] == 'K' &&
                ((signature[2] == 3 && signature[3] == 4) || (signature[2] == 5 && signature[3] == 6)))
            {
                sourceLock.Position = 0;
                return await ReadZipRangeAsync(source, sourceLock, relative, offset, count, remaining, ct)
                    .ConfigureAwait(false);
            }
        }

        return await WithMemberAsync(source, relative, remaining, protectedRoot,
            (path, _, token) => ReadFileAsync(path, relative, offset, count, token), ct).ConfigureAwait(false);
    }

    private static async Task<SourceModRead> ReadZipRangeAsync(string source, Stream sourceLock,
        string relative, long offset, int count, long remaining, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // Keep the established archive inspector as the authoritative manifest
        // preflight. The read-mode ZIP decoder must agree with that entire
        // manifest before opening the selected entry. Refuse disagreement,
        // encryption, ambiguous output topology and unbounded range requests.
        var inventory = Inspect(source, ct);
        if (inventory.HasSuspiciousPaths)
            throw new InvalidDataException("Archive paths require review before reading a member.");

        using var archive = new ZipArchive(sourceLock, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count != inventory.Entries.Count || archive.Entries.Count > ArchiveInspector.MaxEntries)
            throw new InvalidDataException("ZIP decoder inventory does not match the inspected source.");
        var observed = new List<SourceModEntry>(archive.Entries.Count);
        ZipArchiveEntry? selected = null;
        long declared = 0;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var path = entry.FullName.Replace('\\', '/');
            var directory = path.EndsWith('/') || (entry.ExternalAttributes & (int)FileAttributes.Directory) != 0;
            var length = directory ? 0 : entry.Length;
            if (length < 0 || length > ArchiveInspector.MaxExpandedBytes - declared)
                throw new InvalidDataException("ZIP declared expansion exceeds its safety limit.");
            declared += length;
            observed.Add(new(path, length, directory));
            if (directory || !path.Equals(relative, StringComparison.Ordinal)) continue;
            if (selected is not null)
                throw new InvalidDataException("ZIP member identity is ambiguous.");
            selected = entry;
        }

        if (HasUnsafeArchiveTopology(observed, ct) ||
            !CanonicalArchiveEntries(observed).SequenceEqual(CanonicalArchiveEntries(inventory.Entries)))
            throw new InvalidDataException("ZIP decoder paths or lengths disagree with the inspected source.");
        if (selected is null)
            throw new InvalidDataException("The exact ZIP source member was not found.");
        if (selected.IsEncrypted)
            throw new InvalidDataException("Encrypted ZIP members require separate authorized inspection.");

        var fileLength = selected.Length;
        if (offset > fileLength)
            throw new InvalidDataException("The requested offset exceeds the ZIP member length.");
        var requested = (int)Math.Min(fileLength - offset, count);
        var complete = offset == 0 && requested == fileLength;
        // Nonseekable decompression also costs the skipped bytes. A whole-read
        // certification reserves one extra byte for an EOF/length probe.
        if (remaining < 0 || offset > remaining || requested > remaining - offset ||
            (complete && remaining - offset - requested == 0))
            throw new InvalidDataException("ZIP range exceeds the cumulative decoded-byte budget.");

        using var stream = selected.Open();
        if (offset > 0)
        {
            var discard = new byte[(int)Math.Min(64 * 1024, offset)];
            for (long left = offset; left > 0;)
            {
                var length = (int)Math.Min(left, discard.Length);
                await stream.ReadExactlyAsync(discard.AsMemory(0, length), ct).ConfigureAwait(false);
                left -= length;
            }
        }

        var bytes = new byte[requested];
        await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        if (complete)
        {
            // .NET 10 does not automatically verify ZIP CRC on read. Only
            // return a complete-file SHA after the exact length and CRC match.
            var probe = new byte[1];
            if (await stream.ReadAsync(probe, ct).ConfigureAwait(false) != 0 ||
                Crc32.HashToUInt32(bytes) != selected.Crc32)
                throw new InvalidDataException("ZIP member length or CRC did not match the source manifest.");
        }

        return new(relative, fileLength, bytes, complete,
            complete ? Convert.ToHexString(SHA256.HashData(bytes)) : null) { Offset = offset };
    }

    private static SourceModEntry[] CanonicalArchiveEntries(IEnumerable<SourceModEntry> entries)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return entries.Select(entry => entry.IsDirectory
                ? entry with { RelativePath = entry.RelativePath.TrimEnd('/') } : entry)
            .OrderBy(entry => entry.RelativePath, StringComparer.Ordinal)
            .ThenBy(entry => entry.IsDirectory).ThenBy(entry => entry.Length).ToArray();
    }

    private static bool HasUnsafeArchiveTopology(IEnumerable<SourceModEntry> entries, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var path = entry.IsDirectory ? entry.RelativePath.TrimEnd('/') : entry.RelativePath;
            if (!PathRules.IsSafeArchiveRelativePath(path) || path.Split('/').Any(string.IsNullOrEmpty))
                return true;
            if (!entry.IsDirectory && !files.Add(path)) return true;

            // An implicit directory has identity too. Different original
            // spellings of the same Windows prefix must not be collapsed,
            // even when all individual filenames differ.
            for (var end = entry.IsDirectory ? path.Length : path.LastIndexOf('/');
                end > 0; end = path.LastIndexOf('/', end - 1))
            {
                ct.ThrowIfCancellationRequested();
                var prefix = path[..end];
                if (directories.TryGetValue(prefix, out var existing))
                {
                    if (!existing.Equals(prefix, StringComparison.Ordinal)) return true;
                }
                else directories.Add(prefix, prefix);
            }
        }
        return files.Overlaps(directories.Keys);
    }
}
