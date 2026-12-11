using MhwModManager.Core;

namespace MhwModManager.Filesystem;

public sealed partial class CatalogService
{
    private async Task<HashSet<string>> FindCoveredShelfReviewsAsync(string shelf,
        IReadOnlyList<ManagedCollectionUnit> units, IReadOnlyList<ModDescriptor> mods, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var covered = new HashSet<string>(PathRules.Comparer);
        var reviews = units.Where(unit => unit.PakCopyCandidates.Count > 0).ToArray();
        if (reviews.Length == 0) return covered;

        var prefixes = ManagedRoots().Select(root => Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar).ToArray();
        var shelfPrefix = Path.TrimEndingDirectorySeparator(shelf) + Path.DirectorySeparatorChar;
        var peers = new List<FileInfo[]>();
        foreach (var mod in mods.Take(2048))
        {
            ct.ThrowIfCancellationRequested();
            if (mod.RequiresLayoutReview || mod.IsSuperseded || mod.FamilyId is not null ||
                !Path.IsPathFullyQualified(mod.SourcePath)) continue;
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod.SourcePath));
            if (PathRules.Comparer.Equals(root, shelf) || root.StartsWith(shelfPrefix, StringComparison.OrdinalIgnoreCase) ||
                !prefixes.Any(prefix => root.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) continue;
            try
            {
                CheckShelfSourceComponents(root);
                var payload = scanner.ReadStandalonePakPayload(mod, ct);
                if (payload.Length > 0) peers.Add(payload);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        var byShape = peers.ToLookup(PakCopyShape, PathRules.Comparer);
        long budget = 1024L * 1024 * 1024;
        foreach (var review in reviews)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var allFiles = new List<FileInfo>(review.PakCopyCandidates.Count);
                foreach (var relative in review.PakCopyCandidates)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!PathRules.IsSafeArchiveRelativePath(relative))
                        throw new InvalidDataException("Invalid shelf member path.");
                    var path = Path.Combine(review.SourcePath, relative);
                    CheckShelfSourceComponents(path);
                    allFiles.Add(new FileInfo(path));
                }
                var groups = allFiles.GroupBy(file => Path.Combine(file.DirectoryName!, Path.GetFileNameWithoutExtension(file.Name)),
                    PathRules.Comparer);
                var accounted = true;
                foreach (var group in groups)
                {
                    var files = group.OrderBy(file => file.Name, PathRules.Comparer).ToArray();
                    var matches = byShape[PakCopyShape(files)].ToArray();
                    var matched = false;
                    var bytes = files.Sum(file => file.Length);
                    if (matches.Length > 0 && bytes <= budget)
                    {
                        budget -= bytes;
                        var hash = await shelfCopyHashes.ContentAsync(files, ct);
                        foreach (var peer in matches)
                        {
                            var size = peer.Sum(file => file.Length);
                            if (size > budget) break;
                            foreach (var member in peer) CheckShelfSourceComponents(member.FullName);
                            budget -= size;
                            if (await shelfCopyHashes.ContentAsync(peer, ct) != hash) continue;
                            matched = true;
                            break;
                        }
                    }
                    if (matched) continue;
                    accounted = false;
                    break;
                }
                if (accounted) covered.Add(review.SourcePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        }
        return covered;
    }

    private static void CheckShelfSourceComponents(string path)
    {
        using var trace = MasterDebugLog.BeginMethod();
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Redirected shelf content cannot be compared.");
    }

    private static string PakCopyShape(FileInfo[] files)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return string.Join("\0", files.Select(file => file.Name + ":" +
            file.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }
}
