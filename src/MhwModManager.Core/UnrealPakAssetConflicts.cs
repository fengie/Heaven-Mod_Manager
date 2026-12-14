namespace MhwModManager.Core;

internal static class UnrealPakAssetConflicts
{
    private sealed record Claim(string Digest, ProviderCandidate Item, bool Changed);

    internal static IReadOnlyList<ConflictDecision> Evaluate(IEnumerable<ProviderCandidate> effective,
        IReadOnlyDictionary<string, DeploymentManifestEntry> current,
        Func<ModFileDescriptor, IReadOnlyDictionary<string, string>?> readAssets)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var paks = effective.Where(item => item.File.Path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase))
            .Select(item => (Item: item, Changed: !current.TryGetValue(item.File.Path, out var installed) ||
                !PathRules.Comparer.Equals(installed.BlobSha256, item.File.BlobSha256)))
            .OrderByDescending(item => item.Changed).ThenBy(item => item.Item.File.Path, PathRules.Comparer).ToArray();
        if (paks.Length < 2 || !paks[0].Changed) return [];

        // Allow a pair of full-size supported replacements, still bounded per plan.
        const long byteBudget = 768L * 1024 * 1024;
        const int claimBudget = 262_144;
        var bytesLeft = byteBudget;
        var unavailable = 0;
        var claims = new Dictionary<string, List<Claim>>(PathRules.Comparer);
        var claimCount = 0;
        foreach (var (item, changed) in paks)
        {
            if (item.File.Length <= 0 || item.File.Length > bytesLeft)
            {
                unavailable++;
                continue;
            }
            bytesLeft -= item.File.Length;
            var assets = readAssets(item.File);
            if (assets is null || assets.Count > claimBudget - claimCount)
            {
                unavailable++;
                continue;
            }
            foreach (var (path, digest) in assets)
            {
                if (!claims.TryGetValue(path, out var entries))
                {
                    entries = [];
                    claims.Add(path, entries);
                }
                entries.Add(new(digest, item, changed));
            }
            claimCount += assets.Count;
        }

        var decisions = new List<ConflictDecision>(2);
        var overlaps = 0;
        (string Path, Claim Changed, Claim Other)? example = null;
        foreach (var (path, entries) in claims)
        {
            var changed = FindChangedOverlap(entries);
            if (changed is null) continue;
            overlaps++;
            var other = entries.First(entry => !PathRules.Comparer.Equals(entry.Item.ModId, changed.Item.ModId) &&
                !StringComparer.Ordinal.Equals(entry.Digest, changed.Digest));
            if (example is null || PathRules.Comparer.Compare(path, example.Value.Path) < 0)
                example = (path, changed, other);
        }
        if (example is { } pair)
        {
            decisions.Add(new("<unreal-pak-assets>", ConflictKind.HardGameData, true, null,
                "unreal-pak-asset-conflict",
                $"{overlaps} internal Unreal asset target(s) have different bytes in selected PAK files. " +
                $"'{pair.Changed.Item.ModName}' ({pair.Changed.Item.File.Path}) and '{pair.Other.Item.ModName}' ({pair.Other.Item.File.Path}) " +
                $"both supply '{pair.Path}'. Disable a competing package or choose compatible variants before applying.",
                Confidence.High)
            {
                PakReview = new(overlaps, pair.Path,
                [
                    new(pair.Changed.Item.ModId, pair.Changed.Item.ModName, pair.Changed.Item.File.Path),
                    new(pair.Other.Item.ModId, pair.Other.Item.ModName, pair.Other.Item.File.Path)
                ])
            });
        }
        if (unavailable > 0)
            decisions.Add(new("<unreal-pak-coverage>", ConflictKind.PossibleOverlay, false, null,
                "unreal-pak-coverage-incomplete",
                $"Could not check {unavailable} of {paks.Length} selected PAK files for overlapping assets. Compatibility is unknown. Preview fewer packages at a time or check for unsupported containers.",
                Confidence.Low));
        return decisions;
    }

    private static Claim? FindChangedOverlap(List<Claim> entries)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (entries.Count < 2 || !entries.Any(entry => entry.Changed)) return null;
        var byProvider = entries.ToLookup(entry => entry.Item.ModId, PathRules.Comparer);
        if (byProvider.Count < 2) return null;
        var byDigest = entries.ToLookup(entry => entry.Digest, StringComparer.Ordinal);
        if (byDigest.Count < 2) return null;
        var byPair = entries.ToLookup(entry => (entry.Item.ModId.ToUpperInvariant(), entry.Digest));
        // Match IoStore accounting: only a changed claim with different provider
        // and different bytes establishes a conflict between selectable mods.
        return entries.FirstOrDefault(entry => entry.Changed &&
            entries.Count > byProvider[entry.Item.ModId].Count() + byDigest[entry.Digest].Count() -
                byPair[(entry.Item.ModId.ToUpperInvariant(), entry.Digest)].Count());
    }
}
