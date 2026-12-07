using System.Security.Cryptography;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

public sealed record SourceModEntry(string RelativePath, long Length, bool IsDirectory);
public sealed record SourceModInventory(string Kind, IReadOnlyList<SourceModEntry> Entries, bool HasSuspiciousPaths);
public sealed record SourceModRead(string RelativePath, long FileLength, byte[] Bytes, bool Complete, string? Sha256);

/// <summary>
/// Owner-local inspection of original mod sources. Does not consult Manager state,
/// classify a package, execute its payload, or change a live deployment.
/// Results contain private paths and bytes; callers must keep them local or use
/// an explicitly authorized private evidence route.
/// </summary>
public static class SourceModInspector
{
    public const int MaxReadBytes = 1024 * 1024;
    public const long MaxArchiveDecodeBytes = 64L * 1024 * 1024;

    public static SourceModInventory Inspect(string sourcePath, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var source = ValidateSource(sourcePath, ct);
        if (!Directory.Exists(source))
        {
            EnsureArchiveExtension(source);
            var inspection = new ArchiveInspector().Inspect(source, ct);
            var archiveEntries = inspection.Entries.Select(entry => new SourceModEntry(
                entry.Key.Replace('\\', '/'), entry.IsDirectory ? 0 : entry.Size, entry.IsDirectory))
                .OrderBy(entry => entry.RelativePath, StringComparer.Ordinal)
                .ThenBy(entry => entry.IsDirectory).ThenBy(entry => entry.Length).ToArray();
            var collisions = archiveEntries.Where(entry => !entry.IsDirectory)
                .GroupBy(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase)
                .Any(group => group.Count() > 1);
            return new("archive", archiveEntries, inspection.HasSuspiciousPaths || collisions);
        }

        var snapshot = SafeRecursiveTraversal.Snapshot(source, ArchiveInspector.MaxEntries, ct);
        var entries = new List<SourceModEntry>(snapshot.Directories.Count + snapshot.Files.Count);
        foreach (var directory in snapshot.Directories)
        {
            ct.ThrowIfCancellationRequested();
            entries.Add(new(Path.GetRelativePath(source, directory).Replace('\\', '/'), 0, true));
        }
        foreach (var file in snapshot.Files)
        {
            ct.ThrowIfCancellationRequested();
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Source inventory changed to a reparse point.");
            entries.Add(new(Path.GetRelativePath(source, file).Replace('\\', '/'), new FileInfo(file).Length, false));
        }
        var ordered = entries.OrderBy(entry => entry.RelativePath, StringComparer.Ordinal)
            .ThenBy(entry => entry.IsDirectory).ThenBy(entry => entry.Length).ToArray();
        return new("directory", ordered, ordered.Any(entry => !PathRules.IsSafeArchiveRelativePath(entry.RelativePath)));
    }

    public static async Task<SourceModRead> ReadAsync(string sourcePath, string relativePath,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var source = ValidateSource(sourcePath, ct);
        if (!PathRules.IsSafeArchiveRelativePath(relativePath))
            throw new InvalidDataException("Unsafe source member path.");
        var relative = relativePath.Replace('\\', '/');
        if (relative.Split('/').Any(string.IsNullOrEmpty))
            throw new InvalidDataException("Source member path must identify one canonical relative file.");

        if (!Directory.Exists(source))
        {
            EnsureArchiveExtension(source);
            return await ReadArchiveAsync(source, relative, ct).ConfigureAwait(false);
        }

        var path = Path.GetFullPath(Path.Combine(source, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Source member escaped its directory.");
        EnsureOrdinaryPath(path, ct);
        return await ReadFileAsync(path, relative, ct).ConfigureAwait(false);
    }

    private static async Task<SourceModRead> ReadArchiveAsync(string archive, string relative, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // Retain a read-share handle while inspecting and extracting. The normal
        // local Windows writer cannot replace or edit the source in this interval.
        using var source = File.OpenRead(archive);
        var inventory = Inspect(archive, ct);
        if (inventory.HasSuspiciousPaths)
            throw new InvalidDataException("Archive paths require review before reading a member.");
        var matches = inventory.Entries.Where(entry => !entry.IsDirectory &&
            entry.RelativePath.Equals(relative, StringComparison.Ordinal)).Take(2).ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException("Source archive member is missing or ambiguous.");
        var member = matches[0];
        if (member.Length < 0 || member.Length > MaxReadBytes)
            throw new InvalidDataException("Archive member exceeds the bounded inspection read limit.");

        // Reuse the same whole-manifest validation, selected-member extraction,
        // solid decoder and actual expansion limits as the normal archive reader.
        // Scratch is newly owned and never lies within a source or game folder.
        var scratch = Directory.CreateTempSubdirectory("manager-source-inspection-");
        try
        {
            EnsureOrdinaryPath(scratch.FullName, ct);
            await new ArchiveInspector().ExtractReviewedMemberAsync(archive, scratch.FullName, scratch.FullName,
                new ArchiveExtractionLimits(ArchiveInspector.MaxExpandedBytes, MaxArchiveDecodeBytes),
                member.RelativePath, false, ct).ConfigureAwait(false);
            var path = Path.Combine(scratch.FullName, member.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            EnsureOrdinaryPath(path, ct);
            if (new FileInfo(path).Length != member.Length)
                throw new InvalidDataException("Extracted member did not match the inspected source length.");
            var result = await ReadFileAsync(path, member.RelativePath, ct).ConfigureAwait(false);
            if (!result.Complete || result.FileLength != member.Length)
                throw new InvalidDataException("Source archive member changed during inspection.");
            return result;
        }
        finally
        {
            // Do not follow an unexpected junction during cleanup. A failed
            // cleanup is an error, not permission to remove unrelated content.
            EnsureOrdinaryPath(scratch.FullName, CancellationToken.None);
            SafeRecursiveTraversal.EnsureNoReparsePoints(scratch.FullName, CancellationToken.None);
            scratch.Delete(recursive: true);
        }
    }

    private static async Task<SourceModRead> ReadFileAsync(string path, string relative, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var length = stream.Length;
        var bytes = new byte[(int)Math.Min(length, MaxReadBytes)];
        await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        if (stream.Length != length)
            throw new IOException("Source member changed length during inspection.");
        var complete = bytes.LongLength == length;
        return new(relative, length, bytes, complete, complete ? Convert.ToHexString(SHA256.HashData(bytes)) : null);
    }

    private static string ValidateSource(string sourcePath, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath));
        if (string.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select an explicit mod source directory or archive, not a drive root.");
        EnsureOrdinaryPath(full, ct);
        return full;
    }

    private static void EnsureOrdinaryPath(string path, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var ancestors = new Stack<string>();
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            ancestors.Push(current);
        while (ancestors.TryPop(out var ancestor))
        {
            ct.ThrowIfCancellationRequested();
            if ((File.GetAttributes(ancestor) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Source inspection rejected a reparse point.");
        }
    }

    private static void EnsureArchiveExtension(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".zip" or ".rar" or ".7z"))
            throw new InvalidDataException("Select a ZIP, RAR, 7z archive or source directory.");
    }
}
