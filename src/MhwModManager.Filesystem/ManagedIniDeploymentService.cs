using System.Security.Cryptography;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

/// <summary>
/// Prepare an ordinary journaled deployment plus one explicitly bound shared INI
/// target. Read exact indexed CAS content; derive every selection from the same
/// immutable original baseline, never from previously composed live bytes.
/// This prepares private CAS objects only, not live changes or target permission.
/// </summary>
public sealed class ManagedIniDeploymentService(
    ManagedIniTarget target, DeploymentPlanner planner, BlobStore blobs)
{
    public async Task<DeploymentPlan> BuildAsync(PlannerSnapshot snapshot, UnrealIniProfile profile,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(snapshot);
        ct.ThrowIfCancellationRequested();
        var enabled = snapshot.Mods.Where(mod => mod.Enabled && !mod.IsSuperseded)
            .ToDictionary(mod => mod.Id, PathRules.Comparer);
        var candidates = snapshot.Files.Where(file => enabled.ContainsKey(file.ModId) &&
                ManagedIniTarget.IsManagedKey(file.Path)).ToArray();
        if (candidates.Any(file => !PathRules.Comparer.Equals(file.Path, target.Key)) ||
            snapshot.CurrentManifest.Keys.Concat(snapshot.Originals.Keys).Any(path =>
                ManagedIniTarget.IsManagedKey(path) && !PathRules.Comparer.Equals(path, target.Key)))
            return Block("managed-ini-binding-mismatch", "The recorded configuration belongs to another target binding.");

        var filtered = snapshot with
        {
            Files = snapshot.Files.Where(file => !ManagedIniTarget.IsManagedKey(file.Path)).ToArray(),
            CurrentManifest = snapshot.CurrentManifest.Where(pair => !ManagedIniTarget.IsManagedKey(pair.Key))
                .ToDictionary(pair => pair.Key, pair => pair.Value, PathRules.Comparer),
            Originals = snapshot.Originals.Where(pair => !ManagedIniTarget.IsManagedKey(pair.Key))
                .ToDictionary(pair => pair.Key, pair => pair.Value, PathRules.Comparer)
        };
        var plan = planner.Build(filtered);
        if (plan.IsBlocked) return plan;
        snapshot.CurrentManifest.TryGetValue(target.Key, out var current);
        var hasOriginal = snapshot.Originals.TryGetValue(target.Key, out var originalDigest);
        if (candidates.Length == 0 && current is null && !hasOriginal) return plan;
        if (snapshot.ExactWinners.Keys.Any(path => PathRules.Comparer.Equals(path, target.Key)) ||
            snapshot.Rules.Any(rule => rule.PathPattern is not null &&
                PathRules.Comparer.Equals(rule.PathPattern, target.Key)))
            return Block("managed-ini-opaque-rule", "Remove the whole-file winner rule before composing this shared INI.");

        if (candidates.Length > UnrealIniComposer.MaxContributions ||
            candidates.Select(file => file.ModId).Distinct(PathRules.Comparer).Count() != candidates.Length ||
            candidates.Any(file => file.Length < 0 || file.Length > UnrealIniComposer.MaxDocumentBytes) ||
            candidates.Sum(file => file.Length) > UnrealIniComposer.MaxTotalBytes)
            return Block("managed-ini-contribution-budget", "Configuration contributions are ambiguous or exceed their supported bounds.");

        try
        {
            VerifyOrdinaryTarget(target);
            var live = File.Exists(target.FullPath)
                ? await ReadBoundedAsync(target.FullPath, UnrealIniComposer.MaxTotalBytes, ct).ConfigureAwait(false)
                : null;
            var liveDigest = live is null ? null : Digest(live);
            byte[] baseline;
            if (current is null)
            {
                if (hasOriginal)
                    return Block("managed-ini-baseline-orphan", "Configuration baseline exists without matching ownership; review recovery state.");
                baseline = live ?? [];
            }
            else
            {
                if (!hasOriginal)
                    return Block("managed-ini-baseline-missing", "The owned configuration has no explicit original baseline record; review recovery state.");
                if (current.ProviderModId is null || current.BlobSha256 is null ||
                    !PathRules.Comparer.Equals(liveDigest, current.ExpectedLiveSha256 ?? current.BlobSha256) ||
                    !PathRules.Comparer.Equals(liveDigest, current.BlobSha256))
                    return Block("managed-ini-external-drift", "The managed configuration changed outside the manager.");
                baseline = originalDigest is null ? [] :
                    await ReadBlobAsync(originalDigest, null, UnrealIniComposer.MaxDocumentBytes, ct).ConfigureAwait(false);
            }

            // Priority ties are deterministically broken by stable mod identity.
            // Give the pure composer unique explicit ordinal load positions.
            var ordered = candidates.OrderBy(file => enabled[file.ModId].Priority)
                .ThenBy(file => file.ModId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(file => file.ModId, StringComparer.Ordinal).ToArray();
            var contributions = new List<UnrealIniContribution>(ordered.Length);
            foreach (var file in ordered)
            {
                ct.ThrowIfCancellationRequested();
                var bytes = await ReadBlobAsync(file.BlobSha256, file.Length,
                    UnrealIniComposer.MaxDocumentBytes, ct).ConfigureAwait(false);
                contributions.Add(new(file.ModId, contributions.Count, bytes));
            }

            var composed = UnrealIniComposer.Compose(baseline, contributions, profile);
            if (composed.Bytes is null)
                return plan with
                {
                    Changes = [],
                    Conflicts = plan.Conflicts.Concat(composed.Blockers.Select(blocker =>
                        new ConflictDecision(target.Key, ConflictKind.HardGameData, true, null,
                            blocker.Code, "INI composition needs review: " + blocker.Section + " / " + blocker.Key,
                            Confidence.Explicit, Evidence: string.Join(", ", blocker.SourceIds)))).ToArray()
                };

            var provider = ordered.FirstOrDefault()?.ModId;
            string? afterDigest;
            if (provider is null)
                afterDigest = originalDigest;
            else
                afterDigest = await StoreBytesAsync(composed.Bytes, ct).ConfigureAwait(false);

            if (current is null && live is not null)
                _ = await StoreBytesAsync(live, ct).ConfigureAwait(false);
            if (current is not null && live is not null)
                _ = await ReadBlobAsync(current.BlobSha256!, live.LongLength,
                    UnrealIniComposer.MaxTotalBytes, ct).ConfigureAwait(false);

            var decisions = plan.Conflicts.Concat(ordered.Length == 0 ? [] :
                [new ConflictDecision(target.Key, ConflictKind.None, false, provider,
                    ManagedIniTarget.CompositionRuleId, "Configuration composed from the immutable baseline and all selected contributions.",
                    Confidence.Explicit, ManagedIniTarget.CompositionRuleId,
                    Evidence: string.Join(", ", ordered.Select(file => file.ModId)))]).ToArray();

            if (current is not null && provider is not null &&
                PathRules.Comparer.Equals(current.ProviderModId, provider) &&
                PathRules.Comparer.Equals(current.BlobSha256, afterDigest))
                return plan with { Conflicts = decisions };

            var kind = provider is null ? afterDigest is null ? ChangeKind.Remove : ChangeKind.RestoreOriginal :
                current is null ? ChangeKind.Add : ChangeKind.Replace;
            var change = new DeploymentChange(plan.Changes.Count + 1, kind, target.Key, liveDigest,
                afterDigest, current?.ProviderModId, provider, liveDigest, ManagedIniTarget.CompositionRuleId)
                { RequireAbsent = live is null };
            return plan with { Changes = [.. plan.Changes, change], Conflicts = decisions };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return Block("managed-ini-content-unavailable", "The approved configuration or exact content evidence could not be read: " +
                ex.GetType().Name);
        }
    }

    internal static void VerifyOrdinaryTarget(ManagedIniTarget target)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        for (string? directory = Path.GetDirectoryName(target.FullPath); directory is not null;
            directory = Path.GetDirectoryName(directory))
            SafeRecursiveTraversal.EnsureRootIsNotReparse(directory);
        if (Directory.Exists(target.FullPath))
            throw new IOException("Configuration target is a directory.");
        try
        {
            if ((File.GetAttributes(target.FullPath) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Configuration target is redirected.");
        }
        catch (FileNotFoundException) { }
    }

    private async Task<byte[]> ReadBlobAsync(string digest, long? expectedLength, int maxBytes, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (digest.Length != 64 || !digest.All(Uri.IsHexDigit))
            throw new InvalidDataException("Invalid content identity.");
        var path = blobs.PathFor(digest);
        SafeRecursiveTraversal.EnsureRootIsNotReparse(blobs.Root);
        var bytes = await ReadBoundedAsync(path, maxBytes, ct).ConfigureAwait(false);
        if ((expectedLength.HasValue && expectedLength.Value != bytes.LongLength) ||
            !PathRules.Comparer.Equals(Digest(bytes), digest))
            throw new InvalidDataException("Captured configuration bytes do not match their recorded identity.");
        return bytes;
    }

    private static async Task<byte[]> ReadBoundedAsync(string path, int maxBytes, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Redirected configuration evidence.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var length = stream.Length;
        if (length > maxBytes)
            throw new InvalidDataException("Configuration exceeds its byte budget.");
        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        if (stream.Length != length)
            throw new IOException("Configuration evidence changed during its read.");
        return bytes;
    }

    private async Task<string> StoreBytesAsync(byte[] bytes, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        Directory.CreateDirectory(blobs.Root);
        SafeRecursiveTraversal.EnsureRootIsNotReparse(blobs.Root);
        var temp = Path.Combine(blobs.Root, ".compose-" + Guid.NewGuid().ToString("N") + ".tmp");
        var created = false;
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous))
            {
                created = true;
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            }

            var digest = await blobs.CaptureAsync(temp, ct).ConfigureAwait(false);
            if (!PathRules.Comparer.Equals(digest, Digest(bytes)))
                throw new InvalidDataException("Generated configuration CAS identity mismatch.");
            return digest;
        }
        finally
        {
            if (created) File.Delete(temp);
        }
    }

    private static string Digest(byte[] bytes)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static DeploymentPlan Block(string code, string explanation)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return new(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, [],
            [new ConflictDecision("<configuration>", ConflictKind.HardGameData, true, null,
                code, explanation, Confidence.Explicit)], []);
    }
}
