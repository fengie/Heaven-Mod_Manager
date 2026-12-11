namespace MhwModManager.Core;

internal static class UnrealPakAssetConflicts
{
    private sealed record Claim(string Digest, ProviderCandidate First, ProviderCandidate? Different, bool Changed);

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

        const long byteBudget = 128L * 1024 * 1024;
        const int claimBudget = 262_144;
        var bytesLeft = byteBudget;
        var unavailable = 0;
        var claims = new Dictionary<string, Claim>(PathRules.Comparer);
        var overlaps = new HashSet<string>(PathRules.Comparer);
        foreach (var (item, changed) in paks)
        {
            if (item.File.Length <= 0 || item.File.Length > bytesLeft)
            {
                unavailable++;
                continue;
            }
            bytesLeft -= item.File.Length;
            var assets = readAssets(item.File);
            if (assets is null || assets.Count > claimBudget - claims.Count)
            {
                unavailable++;
                continue;
            }
            foreach (var (path, digest) in assets)
            {
                if (!claims.TryGetValue(path, out var existing))
                {
                    claims.Add(path, new(digest, item, null, changed));
                    continue;
                }
                var other = existing.Different ??
                    (PathRules.Comparer.Equals(existing.Digest, digest) ? null : item);
                var changeInvolved = existing.Changed || changed;
                if (other is not null && changeInvolved) overlaps.Add(path);
                claims[path] = existing with { Different = other, Changed = changeInvolved };
            }
        }

        var decisions = new List<ConflictDecision>(2);
        if (overlaps.Count > 0)
        {
            var path = overlaps.Min(PathRules.Comparer)!;
            var claim = claims[path];
            var other = claim.Different!;
            decisions.Add(new("<unreal-pak-assets>", ConflictKind.HardGameData, true, null,
                "unreal-pak-asset-conflict",
                $"{overlaps.Count} internal Unreal asset target(s) have different bytes in selected PAK files. " +
                $"'{claim.First.ModName}' ({claim.First.File.Path}) and '{other.ModName}' ({other.File.Path}) " +
                $"both supply '{path}'. Disable a competing package or choose compatible variants before applying.",
                Confidence.High));
        }
        if (unavailable > 0)
            decisions.Add(new("<unreal-pak-coverage>", ConflictKind.PossibleOverlay, false, null,
                "unreal-pak-coverage-incomplete",
                $"Internal asset coverage is unavailable for {unavailable} of {paks.Length} selected PAK files.",
                Confidence.Low));
        return decisions;
    }
}
