using MhwModManager.Core;
using MhwModManager.Filesystem;

namespace MhwModManager.Automation;

// Source inventory only. A shared stem neither establishes independent mods nor permits deployment.
public sealed record NestedReviewItem(string Stem, string Title, string Reason, string[] Files, bool Complete)
    : ExternalLibraryReference(Stem, Title, Reason, Files);

public sealed record NestedReviewInventory(string Source, string[] Tracked, NestedReviewItem[] Items, int OtherFiles)
{
    public static string SourceKey(string path)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return Path.TrimEndingDirectorySeparator(path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar));
    }

    public static NestedReviewInventory[] Read(string home, GameProfile game, IReadOnlyList<GameProfile> registered,
        IReadOnlyList<ModDescriptor> visible, IReadOnlyList<ModDescriptor> all, CancellationToken ct,
        Action<Exception>? onFailure = null)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!game.AdapterId.Equals("unreal-paks", StringComparison.OrdinalIgnoreCase)) return [];
        var results = new List<NestedReviewInventory>();
        var tracked = visible.Select(m => SourceKey(m.SourcePath)).ToHashSet(PathRules.Comparer);
        var known = all.Select(m => SourceKey(m.SourcePath)).Concat(tracked).ToHashSet(PathRules.Comparer);
        var budget = 32768;
        foreach (var parent in visible.Where(m => m.RequiresLayoutReview).DistinctBy(m => SourceKey(m.SourcePath), PathRules.Comparer))
        {
            ct.ThrowIfCancellationRequested();
            if (budget <= 0) break;
            var source = SourceKey(parent.SourcePath);
            var prefix = Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar;
            var nested = tracked.Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (nested.Length == 0) continue;
            try
            {
                _ = ModLayoutPreview.InspectionRoot(home, source, game, registered);
                var snapshot = SafeRecursiveTraversal.Snapshot(source, budget, ct);
                budget -= snapshot.Files.Count + snapshot.Directories.Count;
                var residual = snapshot.Files.Where(file => !HasOwner(file, source, known)).ToArray();
                // Definitions and their assets may span folders. Leave those to CNS inspection.
                if (residual.Any(path => path.EndsWith(".dekcns.json", StringComparison.OrdinalIgnoreCase))) continue;
                var sets = residual.Where(UnrealPakLayout.IsMember)
                    .GroupBy(path => Path.ChangeExtension(path, null)!, PathRules.Comparer)
                    .OrderBy(group => group.Key, PathRules.Comparer);
                var items = new List<NestedReviewItem>();
                foreach (var group in sets)
                {
                    ct.ThrowIfCancellationRequested();
                    var files = group.ToArray();
                    var complete = UnrealPakLayout.Complete(files, singleStem: true)
                        && files.Distinct(PathRules.Comparer).Count() == files.Length;
                    var reason = complete ? "Review · unindexed container set" :
                        files.Any(path => path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase))
                            ? "Review · incomplete container set" : "Review · missing PAK";
                    var folder = Path.GetRelativePath(source, Path.GetDirectoryName(group.Key)!);
                    var origin = folder == "." ? parent.DisplayName : Path.Combine(parent.DisplayName, folder);
                    items.Add(new(group.Key, Path.GetFileName(group.Key), $"{reason} · {origin}", files, complete));
                }
                results.Add(new(source, nested, items.ToArray(), residual.Length - items.Sum(i => i.Files.Length)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or ArgumentException or InvalidOperationException)
            {
                if (ex is IOException or UnauthorizedAccessException) onFailure?.Invoke(ex);
                // Keep the original review row intact when inspection cannot establish coverage.
                MasterDebugLog.Write("MOD-INTAKE", "Nested review inventory unavailable.", ex);
            }
        }
        return results.ToArray();
    }

    private static bool HasOwner(string file, string source, HashSet<string> known)
    {
        using var trace = MasterDebugLog.BeginMethod();
        for (var dir = Path.GetDirectoryName(file); dir is not null && !PathRules.Comparer.Equals(dir, source);
             dir = Path.GetDirectoryName(dir))
            if (known.Contains(dir)) return true;
        return false;
    }
}
