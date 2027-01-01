using MhwModManager.Core;

namespace MhwModManager.Filesystem;

// Definition identity is not a package boundary or permission to deploy assets.
public sealed record CnsLibraryRow(string Key, string Title, string Status, string[] Files,
    string[] Sources, bool NeedsReview) : ExternalLibraryReference(Key, Title, Status, Files)
{
    public bool TrailingCommasOnly { get; init; }
    public string? BundledSource { get; init; }
}

public static class CnsLibraryInventory
{
    private sealed record Entry(string Id, string Title, string File, string Source, bool Review, string Digest, int PakCount);

    public static IReadOnlyList<CnsLibraryRow> Read(IEnumerable<string> validatedRoots, CancellationToken ct,
        Action<Exception>? onFailure = null)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var entries = new List<Entry>();
        var rows = new List<CnsLibraryRow>();
        long budget = 32L * 1024 * 1024;
        var remaining = 32768;
        foreach (var root in validatedRoots.Distinct(PathRules.Comparer).Order(PathRules.Comparer))
        {
            ct.ThrowIfCancellationRequested();
            if (remaining <= 0 || budget <= 0 || entries.Count + rows.Count >= 8192)
            {
                rows.Add(Unresolved(root, root, "Inventory limit reached"));
                break;
            }
            try
            {
                var snapshot = SafeRecursiveTraversal.Snapshot(root, remaining, ct);
                var paks = snapshot.Files.Where(path => path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase))
                    .ToLookup(path => Path.GetDirectoryName(path)!, PathRules.Comparer);
                remaining -= snapshot.Files.Count + snapshot.Directories.Count;
                foreach (var file in snapshot.Files.Where(f => f.EndsWith(".dekcns.json", StringComparison.OrdinalIgnoreCase))
                             .Order(PathRules.Comparer))
                {
                    ct.ThrowIfCancellationRequested();
                    if (entries.Count + rows.Count >= 8192 || budget <= 0)
                    {
                        rows.Add(Unresolved(root, root, "Inventory limit reached"));
                        return Sort(rows, entries, ct);
                    }
                    try
                    {
                        var length = new FileInfo(file).Length;
                        if (length > budget || length > CnsManifestInspector.MaxBytes)
                        {
                            rows.Add(Unresolved(root, file, "Definition exceeds inspection limit"));
                            continue;
                        }
                        budget -= length;
                        using var input = File.OpenRead(file);
                        if (input.Length != length) throw new InvalidDataException("CNS definition changed while inspecting.");
                        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
                        var names = new List<(string Id, string Title)>();
                        var review = false;
                        try { CnsManifestInspector.ReadLibrary(file, length, names, false, ct); }
                        catch (InvalidDataException ex) when (ex.InnerException is System.Text.Json.JsonException)
                        {
                            // Only isolated selections can regenerate strict JSON. Never deploy this file verbatim.
                            names.Clear();
                            review = true;
                            CnsManifestInspector.ReadLibrary(file, length, names, true, ct);
                        }
                        if (names.Count + entries.Count > 8192)
                        {
                            rows.Add(Unresolved(root, file, "Too many outfits"));
                            continue;
                        }
                        var pakCount = paks[Path.GetDirectoryName(file)!].Count();
                        entries.AddRange(names.Select(n => new Entry(n.Id, n.Title, file, root, review, digest, pakCount)));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        if (ex is IOException or UnauthorizedAccessException) onFailure?.Invoke(ex);
                        var reason = ex.InnerException is System.Text.Json.JsonException { LineNumber: long line }
                            ? $"Invalid JSON at line {line + 1}. Repair or replace the definition."
                            : "Unreadable CNS definition";
                        rows.Add(Unresolved(root, file, reason));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                onFailure?.Invoke(ex);
                rows.Add(Unresolved(root, root, "Incomplete CNS inspection"));
            }
        }
        return Sort(rows, entries, ct);
    }

    private static CnsLibraryRow[] Sort(List<CnsLibraryRow> rows, List<Entry> entries, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        foreach (var group in entries.GroupBy(e => e.Id, PathRules.Comparer))
        {
            ct.ThrowIfCancellationRequested();
            var files = group.Select(e => e.File).Distinct(PathRules.Comparer).ToArray();
            var roots = group.Select(e => e.Source).Distinct(PathRules.Comparer).ToArray();
            // A mounted framework may carry a whole default wardrobe. Only fold
            // repeated records when every copy of the defining file is identical.
            var owners = group.Where(e => Path.GetRelativePath(e.Source, e.File).Replace('\\','/').Equals(
                "SB/Content/Paks/~mods/CustomNanosuitSystem/" + Path.GetFileName(e.File),
                StringComparison.OrdinalIgnoreCase)).ToArray();
            var bundled = owners.Length == 1 && !group.Any(e => e.Review) &&
                files.Length == group.Count() && group.All(e => e.Digest == owners[0].Digest &&
                    PathRules.Comparer.Equals(Path.GetFileName(e.File), Path.GetFileName(owners[0].File)))
                ? owners[0].Source : null;
            var review = group.Any(e => e.Review) || (group.Count() > 1 && bundled is null);
            var origin = group.Count() > 1 ? $"{group.Count()} definitions · shared ID" : Path.GetFileName(roots[0]);
            var recoverable = group.Count() == 1 && review;
            var status = group.Count() > 1 && review ? "Review duplicate outfit ID" :
                group.First().PakCount switch
                {
                    0 => "No PAK beside definition - restore the matching .pak, .utoc and .ucas set",
                    > 1 => "Multiple PAKs - verify which files are required",
                    _ => recoverable ? "Check package files (trailing commas)" : "No separate managed package"
                };
            rows.Add(new(group.Key, group.OrderBy(e => e.Review).First().Title,
                $"CNS · {status} · {origin} · {group.Key}", files, roots, review) { BundledSource = bundled, TrailingCommasOnly = recoverable });
        }
        return rows.OrderBy(r => r.DisplayName, PathRules.Comparer).ThenBy(r => r.ItemId, PathRules.Comparer).ToArray();
    }

    private static CnsLibraryRow Unresolved(string root, string file, string reason)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return new(file, Path.GetFileName(file), $"CNS · Review · {reason}", [file], [root], true);
    }
}
