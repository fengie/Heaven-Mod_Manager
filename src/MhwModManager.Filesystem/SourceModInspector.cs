using System.Security.Cryptography;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

public sealed record SourceModEntry(string RelativePath, long Length, bool IsDirectory);
public sealed record SourceModInventory(string Kind, IReadOnlyList<SourceModEntry> Entries, bool HasSuspiciousPaths)
{
    public IReadOnlyList<string> ArchiveChain { get; init; } = [];
}
public sealed record SourceModRead(string RelativePath, long FileLength, byte[] Bytes, bool Complete, string? Sha256)
{
    public long Offset { get; init; }
    public IReadOnlyList<string> ArchiveChain { get; init; } = [];
}

/// <summary>
/// Owner-local inspection of original mod sources. Does not consult Manager state,
/// classify a package, execute its payload, or change a live deployment.
/// Results contain private paths and bytes; callers must keep them local or use
/// an explicitly authorized private evidence route.
/// </summary>
public static partial class SourceModInspector
{
    public const int MaxReadBytes = 1024 * 1024;
    public const int MaxNestedArchives = 4;
    public const long MaxArchiveDecodeBytes = 64L * 1024 * 1024;

    public static SourceModInventory Inspect(string sourcePath, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var source = ValidateSource(sourcePath, ct);
        if (!Directory.Exists(source))
        {
            using var sourceLock = File.OpenRead(source);
            if (!IsSupportedTransport(source) &&
                (IsTransportCandidate(source) ||
                    ReadTransportSignature(sourceLock, ct) == TransportSignature.None))
                throw new InvalidDataException("Select a ZIP, RAR, 7z archive or source directory.");
            var inspection = new ArchiveInspector().Inspect(source, ct);
            var archiveEntries = inspection.Entries.Select(entry => new SourceModEntry(
                entry.Key.Replace('\\', '/'), entry.IsDirectory ? 0 : entry.Size, entry.IsDirectory))
                .OrderBy(entry => entry.RelativePath, StringComparer.Ordinal)
                .ThenBy(entry => entry.IsDirectory).ThenBy(entry => entry.Length).ToArray();
            return new("archive", archiveEntries,
                inspection.HasSuspiciousPaths || HasUnsafeArchiveTopology(archiveEntries, ct));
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

    public static Task<SourceModRead> ReadAsync(string sourcePath, string relativePath,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return ReadRangeAsync(sourcePath, relativePath, 0, MaxReadBytes, ct);
    }

    /// <summary>Inspect a bounded byte range of an original loose file or archive
    /// member. Only a whole-file read reports a whole-file SHA-256.</summary>
    public static async Task<SourceModRead> ReadRangeAsync(string sourcePath, string relativePath,
        long offset, int count, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ValidateRange(offset, count);
        var source = ValidateSource(sourcePath, ct);
        var relative = NormalizeMember(relativePath);
        return await ReadSelectedRangeAsync(source, relative, offset, count, MaxArchiveDecodeBytes,
            Directory.Exists(source) ? source : null, ct).ConfigureAwait(false);
    }

    /// <summary>Follow exact, explicitly selected archive member identities.
    /// Every extraction shares one cumulative decoded-byte budget.</summary>
    public static async Task<SourceModInventory> InspectNestedAsync(string sourcePath,
        IReadOnlyList<string> archiveMembers, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var chain = NormalizeChain(archiveMembers);
        var source = ValidateSource(sourcePath, ct);
        var result = await WithNestedSourceAsync(source, chain, 0, MaxArchiveDecodeBytes,
            Directory.Exists(source) ? source : null,
            (path, _, token) => Task.FromResult(Inspect(path, token)), ct).ConfigureAwait(false);
        return result with { ArchiveChain = Array.AsReadOnly(chain) };
    }

    public static async Task<SourceModRead> ReadNestedRangeAsync(string sourcePath,
        IReadOnlyList<string> archiveMembers, string relativePath, long offset, int count,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ValidateRange(offset, count);
        var chain = NormalizeChain(archiveMembers);
        var source = ValidateSource(sourcePath, ct);
        var relative = NormalizeMember(relativePath);
        var protectedRoot = Directory.Exists(source) ? source : null;
        var result = await WithNestedSourceAsync(source, chain, 0, MaxArchiveDecodeBytes, protectedRoot,
            (path, remaining, token) => ReadSelectedRangeAsync(path, relative, offset, count,
                remaining, protectedRoot, token),
            ct).ConfigureAwait(false);
        return result with { ArchiveChain = Array.AsReadOnly(chain) };
    }

    private static async Task<T> WithNestedSourceAsync<T>(string source, string[] chain, int index,
        long remaining, string? protectedRoot, Func<string, long, CancellationToken, Task<T>> inspect,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ct.ThrowIfCancellationRequested();
        if (index == chain.Length)
            return await inspect(source, remaining, ct).ConfigureAwait(false);
        return await WithMemberAsync(source, chain[index], remaining, protectedRoot,
            (path, nextBudget, token) => WithNestedSourceAsync(path, chain, index + 1,
                nextBudget, protectedRoot, inspect, token), ct).ConfigureAwait(false);
    }

    private static async Task<T> WithMemberAsync<T>(string source, string relative, long remaining,
        string? protectedRoot, Func<string, long, CancellationToken, Task<T>> inspect,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ct.ThrowIfCancellationRequested();
        if (Directory.Exists(source))
        {
            var path = Path.GetFullPath(Path.Combine(source, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Source member escaped its directory.");
            path = ResolveExactLooseMember(source, relative, ct);
            EnsureOrdinaryPath(path, ct);
            using var selected = File.OpenRead(path);
            return await inspect(path, remaining, ct).ConfigureAwait(false);
        }

        // Keep a read-share handle across the manifest and selected extraction,
        // including every recursive child inspection.
        using var sourceLock = File.OpenRead(source);
        var inventory = Inspect(source, ct);
        if (inventory.HasSuspiciousPaths)
            throw new InvalidDataException("Archive paths require review before reading a member.");
        var matches = inventory.Entries.Where(entry => !entry.IsDirectory &&
            entry.RelativePath.Equals(relative, StringComparison.Ordinal)).Take(2).ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException("Source archive member is missing or ambiguous.");
        var member = matches[0];
        if (remaining <= 0 || member.Length < 0 || member.Length > remaining)
            throw new InvalidDataException("Source archive member exceeds the cumulative decoded-byte budget.");

        // Never materialize unrelated files or create scratch inside the source tree.
        var tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        if (protectedRoot is not null &&
            (tempRoot.Equals(protectedRoot, StringComparison.OrdinalIgnoreCase) ||
             tempRoot.StartsWith(protectedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The source inspection scratch directory must be outside the source tree.");
        EnsureOrdinaryPath(tempRoot, ct);
        var scratch = Directory.CreateTempSubdirectory("manager-source-inspection-");
        try
        {
            EnsureOrdinaryPath(scratch.FullName, ct);
            var decoded = await new ArchiveInspector().ExtractReviewedMemberAsync(source,
                scratch.FullName, scratch.FullName,
                new ArchiveExtractionLimits(ArchiveInspector.MaxExpandedBytes, remaining),
                member.RelativePath, false, ct).ConfigureAwait(false);
            if (decoded < member.Length || decoded > remaining)
                throw new InvalidDataException("Decoded archive bytes did not match the inspection budget.");
            var path = Path.Combine(scratch.FullName, member.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            EnsureOrdinaryPath(path, ct);
            if (new FileInfo(path).Length != member.Length)
                throw new InvalidDataException("Extracted member did not match the inspected source length.");
            return await inspect(path, remaining - decoded, ct).ConfigureAwait(false);
        }
        finally
        {
            EnsureOrdinaryPath(scratch.FullName, CancellationToken.None);
            SafeRecursiveTraversal.EnsureNoReparsePoints(scratch.FullName, CancellationToken.None);
            scratch.Delete(recursive: true);
        }
    }

    // A Windows path can open successfully under a different spelling. Use
    // actual enumerated names at each component so that the evidence identifies
    // the original member, not a case-insensitive alias or ambiguous sibling.
    private static string ResolveExactLooseMember(string source, string relative, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var current = source;
        var options = new EnumerationOptions
        {
            MatchType = MatchType.Simple,
            MatchCasing = MatchCasing.CaseInsensitive,
            AttributesToSkip = 0,
            IgnoreInaccessible = false
        };
        foreach (var component in relative.Split('/'))
        {
            ct.ThrowIfCancellationRequested();
            EnsureOrdinaryPath(current, ct);
            string? exact = null;
            foreach (var candidate in Directory.EnumerateFileSystemEntries(current, component, options))
            {
                ct.ThrowIfCancellationRequested();
                var spelling = Path.GetFileName(candidate);
                if (!spelling.Equals(component, StringComparison.OrdinalIgnoreCase)) continue;
                if (exact is not null || !spelling.Equals(component, StringComparison.Ordinal))
                    throw new InvalidDataException("Loose source member spelling is ambiguous or differs from the original.");
                exact = candidate;
            }
            current = exact ?? throw new InvalidDataException("The exact loose source member was not found.");
        }
        return current;
    }

    private static async Task<SourceModRead> ReadFileAsync(string path, string relative,
        long offset, int count, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.RandomAccess);
        var length = stream.Length;
        if (offset > length)
            throw new InvalidDataException("The requested offset exceeds the source member length.");
        stream.Position = offset;
        var bytes = new byte[(int)Math.Min(length - offset, count)];
        await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        if (stream.Length != length)
            throw new IOException("Source member changed length during inspection.");
        var complete = offset == 0 && bytes.LongLength == length;
        return new(relative, length, bytes, complete, complete ? Convert.ToHexString(SHA256.HashData(bytes)) : null)
            { Offset = offset };
    }

    private static void ValidateRange(long offset, int count)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxReadBytes);
    }

    private static string NormalizeMember(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!PathRules.IsSafeArchiveRelativePath(path))
            throw new InvalidDataException("Unsafe source member path.");
        var relative = path.Replace('\\', '/');
        if (relative.Split('/').Any(string.IsNullOrEmpty))
            throw new InvalidDataException("Source member path must identify one canonical relative file.");
        return relative;
    }

    private static string[] NormalizeChain(IReadOnlyList<string> members)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(members);
        if (members.Count == 0 || members.Count > MaxNestedArchives)
            throw new InvalidDataException("The explicit source archive chain exceeds the supported nesting limit.");
        // Names establish exact member identity, not archive type. Validate the
        // selected bytes at each recursive archive boundary, under the decode budget.
        return members.Select(NormalizeMember).ToArray();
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

    private enum TransportSignature { None, Zip, Rar, SevenZip }

    // A bounded offset-zero signature is a transport candidate, not proof of
    // a valid archive. All actual listing and reading still use manifest checks.
    private static TransportSignature ReadTransportSignature(Stream stream, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ct.ThrowIfCancellationRequested();
        Span<byte> prefix = stackalloc byte[8];
        var count = stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
        ct.ThrowIfCancellationRequested();
        var bytes = prefix[..count];
        if (bytes.Length >= 4 && bytes[0] == 'P' && bytes[1] == 'K' &&
            ((bytes[2] == 3 && bytes[3] == 4) || (bytes[2] == 5 && bytes[3] == 6)))
            return TransportSignature.Zip;
        if (bytes.Length >= 7 && bytes[0] == 0x52 && bytes[1] == 0x61 &&
            bytes[2] == 0x72 && bytes[3] == 0x21 && bytes[4] == 0x1a && bytes[5] == 0x07 &&
            (bytes[6] == 0 || (bytes.Length >= 8 && bytes[6] == 1 && bytes[7] == 0)))
            return TransportSignature.Rar;
        if (bytes.Length >= 6 && bytes[0] == 0x37 && bytes[1] == 0x7a &&
            bytes[2] == 0xbc && bytes[3] == 0xaf && bytes[4] == 0x27 && bytes[5] == 0x1c)
            return TransportSignature.SevenZip;
        return TransportSignature.None;
    }
}
