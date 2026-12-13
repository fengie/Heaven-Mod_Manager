namespace MhwModManager.Core;

internal static class UnrealIoStoreExportConflicts
{
    internal const string PossibleOverlap = "unreal-iostore-export-overlap";
    internal const string CoverageIncomplete = "unreal-iostore-coverage-incomplete";

    private sealed record Claim(string Provider, string Name, string Digest, bool Changed);

    internal static IReadOnlyList<ConflictDecision> Evaluate(IEnumerable<ProviderCandidate> effective,
        IReadOnlyDictionary<string, DeploymentManifestEntry> current,
        IReadOnlyDictionary<string, ModDescriptor> enabled,
        Func<ModFileDescriptor, IReadOnlyDictionary<string, string>?> readAssets)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var tables = effective.Where(item => item.File.Path.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase))
            .Select(item => (Item: item, Changed: !current.TryGetValue(item.File.Path, out var installed) ||
                !PathRules.Comparer.Equals(installed.BlobSha256, item.File.BlobSha256)))
            .OrderByDescending(table => table.Changed)
            .ThenBy(table => table.Item.File.Path, PathRules.Comparer)
            .ToArray();
        if (tables.Length < 2 || !tables[0].Changed) return [];

        var bytesLeft = 32L * 1024 * 1024;
        var claimsLeft = 65_536;
        var unavailable = 0;
        var claims = new Dictionary<string, List<Claim>>(StringComparer.Ordinal);
        foreach (var (item, changed) in tables)
        {
            if (item.File.Length <= 0 || item.File.Length > bytesLeft || claimsLeft <= 0)
            {
                unavailable++;
                continue;
            }
            bytesLeft -= item.File.Length;
            var exports = readAssets(item.File);
            if (exports is null || exports.Count > claimsLeft)
            {
                unavailable++;
                continue;
            }

            claimsLeft -= exports.Count;
            foreach (var (id, digest) in exports)
            {
                if (!claims.TryGetValue(id, out var entries)) claims.Add(id, entries = []);
                entries.Add(new(item.ModId, enabled[item.ModId].DisplayName, digest, changed));
            }
        }

        var decisions = new List<ConflictDecision>(2);
        var overlaps = 0;
        (Claim Changed, Claim Other)? example = null;
        foreach (var entries in claims.Values)
        {
            var changed = FindChangedOverlap(entries);
            if (changed is null) continue;
            overlaps++;
            example ??= (changed, entries.First(entry => !PathRules.Comparer.Equals(entry.Provider, changed.Provider) &&
                !StringComparer.Ordinal.Equals(entry.Digest, changed.Digest)));
        }
        if (example is { } pair)
            decisions.Add(new("<unreal-iostore-exports>", ConflictKind.PossibleOverlay, false, null,
                PossibleOverlap, $"{overlaps} IoStore export(s) are declared with different hashes by selected mods. " +
                $"For example, review '{pair.Changed.Name}' and '{pair.Other.Name}' before applying. " +
                "Their payload bytes were not compared.", Confidence.Medium));
        if (unavailable > 0)
            decisions.Add(new("<unreal-iostore-coverage>", ConflictKind.PossibleOverlay, false, null,
                CoverageIncomplete, $"IoStore export coverage is unavailable for {unavailable} of {tables.Length} selected tables.",
                Confidence.Low));
        return decisions;
    }

    private static Claim? FindChangedOverlap(List<Claim> entries)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (entries.Count < 2 || !entries.Any(entry => entry.Changed)) return null;
        var byProvider = entries.ToLookup(entry => entry.Provider, PathRules.Comparer);
        if (byProvider.Count < 2) return null;
        var byDigest = entries.ToLookup(entry => entry.Digest, StringComparer.Ordinal);
        if (byDigest.Count < 2) return null;

        // Inclusion-exclusion: claims with the same provider or digest cannot
        // demonstrate a cross-mod overlap for this changed claim.
        var byPair = entries.ToLookup(entry => (entry.Provider.ToUpperInvariant(), entry.Digest));
        return entries.FirstOrDefault(entry => entry.Changed &&
            entries.Count > byProvider[entry.Provider].Count() + byDigest[entry.Digest].Count() -
                byPair[(entry.Provider.ToUpperInvariant(), entry.Digest)].Count());
    }
}
