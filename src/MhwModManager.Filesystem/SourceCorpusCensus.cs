using MhwModManager.Core;
using SharpCompress.Common;

namespace MhwModManager.Filesystem;

public sealed record SourceCorpusLimits(int MaxEntries = 200_000, int MaxArchives = 64);

public sealed record SourceCorpusScope(IReadOnlyList<string> ArchiveChain, string Status,
    string? Reason, int? DeclaredEntries, IReadOnlyList<SourceModEntry> Entries);

public sealed record SourceCorpusSignatureProbeFailure(string RelativePath, string Reason);

/// <summary>Inventory coverage only. Neither an extension nor a readable
/// archive manifest establishes payload compatibility or runtime behavior.</summary>
public sealed record SourceCorpusInventory(
    IReadOnlyList<SourceCorpusScope> Scopes, int ListedFiles, int ListedDirectories,
    int TransportReferences, int UnresolvedTransportReferences, int OmittedKnownEntries,
    IReadOnlyDictionary<string, int> Extensions, bool InventoryComplete)
{
    public bool PayloadContentsVerified { get; init; }
    public int LooseSignatureProbes { get; init; }
    public int SignatureDiscoveredLooseTransports { get; init; }
    public IReadOnlyList<SourceCorpusSignatureProbeFailure> LooseSignatureProbeFailures { get; init; } = [];
    public int UnprobedArchiveMembers { get; init; }
}

public static partial class SourceModInspector
{
    public static Task<SourceCorpusInventory> CensusAsync(string sourcePath, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return CensusAsync(sourcePath, new SourceCorpusLimits(), ct);
    }

    public static async Task<SourceCorpusInventory> CensusAsync(string sourcePath, SourceCorpusLimits limits,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limits.MaxEntries);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limits.MaxEntries, ArchiveInspector.MaxEntries);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limits.MaxArchives);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limits.MaxArchives, 64);
        var source = ValidateSource(sourcePath, ct);
        var state = new CorpusState(limits);
        var protectedRoot = Directory.Exists(source) ? source : null;
        await CollectCorpusScopeAsync(source, [], protectedRoot, state, ct).ConfigureAwait(false);

        var entries = state.Scopes.SelectMany(scope => scope.Entries);
        var extensions = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var files = 0;
        var directories = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.IsDirectory)
            {
                directories++;
                continue;
            }
            files++;
            var extension = Path.GetExtension(entry.RelativePath).ToLowerInvariant();
            if (extension.Length == 0) extension = "(none)";
            extensions[extension] = extensions.GetValueOrDefault(extension) + 1;
        }

        var transport = state.Scopes.Where(scope => scope.ArchiveChain.Count > 0).ToArray();
        return new(state.Scopes.AsReadOnly(), files, directories, transport.Length,
            transport.Count(scope => scope.Status != "listed"),
            state.OmittedKnownEntries, extensions,
            state.Scopes.All(scope => scope.Status == "listed") && state.OmittedKnownEntries == 0 &&
            state.LooseSignatureProbeFailures.Count == 0)
        {
            LooseSignatureProbes = state.LooseSignatureProbes,
            SignatureDiscoveredLooseTransports = state.SignatureDiscoveredLooseTransports,
            LooseSignatureProbeFailures = state.LooseSignatureProbeFailures.AsReadOnly(),
            UnprobedArchiveMembers = state.UnprobedArchiveMembers
        };
    }

    private static async Task CollectCorpusScopeAsync(string source, string[] chain,
        string? protectedRoot, CorpusState state, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ct.ThrowIfCancellationRequested();
        var isDirectory = Directory.Exists(source);
        SourceModInventory inventory;
        FileStream? sourceLock = null;
        try
        {
            if (!isDirectory)
            {
                sourceLock = File.OpenRead(source);
                if (!IsSupportedTransport(source) &&
                    (IsTransportCandidate(source) ||
                        ReadTransportSignature(sourceLock, ct) == TransportSignature.None))
                {
                    sourceLock.Dispose();
                    state.Scopes.Add(UnresolvedScope(chain, "unsupported-transport", "No supported archive reader for this transport."));
                    return;
                }
            }
            inventory = Inspect(source, ct);
        }
        catch (Exception ex)
        {
            sourceLock?.Dispose();
            if (!IsExpectedCorpusReadFailure(ex)) throw;
            state.Scopes.Add(UnresolvedScope(chain, "unreadable", ex.GetType().Name));
            return;
        }

        using (sourceLock)
        {
            var observed = inventory.Entries.Take(state.RemainingEntries).ToArray();
            var omitted = inventory.Entries.Count - observed.Length;
            state.RemainingEntries -= observed.Length;
            state.OmittedKnownEntries += omitted;
            var status = inventory.HasSuspiciousPaths ? "unsafe-manifest" :
                omitted > 0 ? "entry-budget" : "listed";
            state.Scopes.Add(new(Array.AsReadOnly(chain), status,
                inventory.HasSuspiciousPaths ? "Source paths need review before reading members." :
                omitted > 0 ? "Global inventory entry limit reached." : null,
                inventory.Entries.Count, Array.AsReadOnly(observed)));

            // Account for each transport reference in the retained inventory.
            // Unlisted entries and unknown descendants are not counted as inspected.
            foreach (var entry in observed)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.IsDirectory) continue;
                var namedCandidate = IsTransportCandidate(entry.RelativePath);
                var supported = IsSupportedTransport(entry.RelativePath);
                if (!isDirectory && !namedCandidate)
                    state.UnprobedArchiveMembers++;

                // Probe retained loose files with unfamiliar suffixes. Do not
                // decompress arbitrary archive members just to guess their type.
                if (isDirectory && !inventory.HasSuspiciousPaths && !namedCandidate)
                {
                    try
                    {
                        supported = ProbeLooseTransport(source, entry, ct);
                        state.LooseSignatureProbes++;
                        if (supported) state.SignatureDiscoveredLooseTransports++;
                    }
                    catch (Exception ex) when (IsExpectedCorpusReadFailure(ex))
                    {
                        state.LooseSignatureProbeFailures.Add(new(entry.RelativePath, ex.GetType().Name));
                        if (namedCandidate)
                            state.Scopes.Add(UnresolvedScope([.. chain, entry.RelativePath], "unreadable", ex.GetType().Name));
                        continue;
                    }
                }
                if (!namedCandidate && !supported) continue;
                string[] child = [.. chain, entry.RelativePath];
                if (inventory.HasSuspiciousPaths)
                {
                    state.Scopes.Add(UnresolvedScope(child, "unsafe-parent", "Parent manifest requires review."));
                    continue;
                }
                if (!supported)
                {
                    state.Scopes.Add(UnresolvedScope(child, "unsupported-transport", "Transport format has no supported reader."));
                    continue;
                }
                if (state.RemainingArchives == 0)
                {
                    state.Scopes.Add(UnresolvedScope(child, "archive-budget", "Archive traversal count limit reached."));
                    continue;
                }
                if (child.Length > MaxNestedArchives)
                {
                    state.Scopes.Add(UnresolvedScope(child, "depth-budget", "Nested archive depth limit reached."));
                    continue;
                }
                if (state.RemainingEntries == 0)
                {
                    state.Scopes.Add(UnresolvedScope(child, "entry-budget", "No remaining inventory entries."));
                    continue;
                }
                if (!isDirectory && (state.RemainingDecodeBytes <= 0 || entry.Length > state.RemainingDecodeBytes))
                {
                    state.Scopes.Add(UnresolvedScope(child, "decode-budget", "Cumulative archive decode limit reached."));
                    continue;
                }
                state.RemainingArchives--;
                var entered = false;
                try
                {
                    await WithMemberAsync(source, NormalizeMember(entry.RelativePath), state.RemainingDecodeBytes,
                        protectedRoot, async (path, remaining, token) =>
                        {
                            entered = true;
                            state.RemainingDecodeBytes = remaining;
                            await CollectCorpusScopeAsync(path, child, protectedRoot, state, token).ConfigureAwait(false);
                            return true;
                        }, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!entered && IsExpectedCorpusReadFailure(ex))
                {
                    // A failed decoder may have consumed an unknown amount of
                    // the remaining budget. Do not spend it again. Independent
                    // loose archives can still have their manifests inspected.
                    if (!isDirectory) state.RemainingDecodeBytes = 0;
                    state.Scopes.Add(UnresolvedScope(child, "unreadable", ex.GetType().Name));
                }
            }
        }
    }

    private static bool ProbeLooseTransport(string source, SourceModEntry entry, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var path = ResolveExactLooseMember(source, NormalizeMember(entry.RelativePath), ct);
        EnsureOrdinaryPath(path, ct);
        using var stream = File.OpenRead(path);
        if (stream.Length != entry.Length)
            throw new IOException("Loose source member changed length before signature inspection.");
        var signature = ReadTransportSignature(stream, ct);
        if (stream.Length != entry.Length)
            throw new IOException("Loose source member changed length during signature inspection.");
        return signature != TransportSignature.None;
    }

    private static SourceCorpusScope UnresolvedScope(string[] chain, string status, string reason)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return new(Array.AsReadOnly(chain), status, reason, null, []);
    }

    private static bool IsExpectedCorpusReadFailure(Exception ex)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return ex is IOException or InvalidDataException or UnauthorizedAccessException or
            NotSupportedException or ArchiveOperationException;
    }

    private static bool IsSupportedTransport(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".rar" or ".7z";
    }

    private static bool IsTransportCandidate(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return IsSupportedTransport(path) || Path.GetExtension(path).ToLowerInvariant() is
            ".tar" or ".gz" or ".bz2" or ".xz" or ".zst" or ".tgz" or ".tbz2" or ".txz" or
            ".cab" or ".zipx" or ".iso" or ".001";
    }

    private sealed class CorpusState(SourceCorpusLimits limits)
    {
        internal List<SourceCorpusScope> Scopes { get; } = [];
        internal int RemainingEntries { get; set; } = limits.MaxEntries;
        internal int RemainingArchives { get; set; } = limits.MaxArchives;
        internal long RemainingDecodeBytes { get; set; } = MaxArchiveDecodeBytes;
        internal int OmittedKnownEntries { get; set; }
        internal int LooseSignatureProbes { get; set; }
        internal int SignatureDiscoveredLooseTransports { get; set; }
        internal List<SourceCorpusSignatureProbeFailure> LooseSignatureProbeFailures { get; } = [];
        internal int UnprobedArchiveMembers { get; set; }
    }
}
