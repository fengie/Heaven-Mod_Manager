using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

internal sealed record CnsSelection(string Id, string Title, string Manifest, string Json, string[] Containers);

// Share a single asset set, map exact stems, or prove ownership from indexed game assets.
// Bind the catalog identity to the original leaf, file set and original definition bytes.
public sealed record CnsLeafPackage(string Id, string Title, string[] Files, string Mount)
{
    internal CnsSelection[] Selections { get; init; } = [];
    public const string PartPrefix = "cns-part-";
    private const string Prefix = "cns-leaf-";
    private const string Cosmetics = "SB/Content/Paks/~mods/CustomNanosuitSystem/Cosmetics/";

    public static bool IsLeaf(ModDescriptor mod)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return mod.Id.StartsWith(Prefix, StringComparison.Ordinal) || mod.Id.StartsWith(PartPrefix, StringComparison.Ordinal);
    }

    internal static List<CnsLeafPackage> Discover(string[] roots, HashSet<string> tracked, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var found = new List<CnsLeafPackage>();
        var rows = CnsLibraryInventory.Read(roots, ct, error =>
            MasterDebugLog.Write("CNS", "A collection could not be fully inspected.", error));
        var blocked = rows.Where(row => row.NeedsReview && !row.TrailingCommasOnly).SelectMany(row => row.Files)
            .Select(file => Path.GetDirectoryName(file)!).ToHashSet(PathRules.Comparer);
        var owners = roots.ToHashSet(PathRules.Comparer);
        foreach (var row in rows.Where(row => row.NeedsReview))
            foreach (var file in row.Files)
                owners.Remove(file); // A limit or incomplete traversal uses the source root as its marker.
        foreach (var folder in rows.Where(row => !row.NeedsReview || row.TrailingCommasOnly).SelectMany(row => row.Files)
            .Select(file => Path.GetDirectoryName(file)!).Distinct(PathRules.Comparer))
        {
            ct.ThrowIfCancellationRequested();
            if (tracked.Contains(folder) || blocked.Contains(folder)) continue;
            var parent = Directory.GetParent(folder);
            while (parent is not null && !tracked.Contains(parent.FullName)) parent = parent.Parent;
            if (parent is null || !owners.Contains(parent.FullName)) continue;
            // Do not register a second provider inside an already mounted package.
            var relative = Path.GetRelativePath(parent.FullName, folder).Replace('\\','/') + "/";
            if (relative.StartsWith("SB/Content/Paks/", StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith("~mods/", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (Inspect(folder, ct) is { } package) found.Add(package);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                MasterDebugLog.Write("CNS", "Could not validate a nested CNS package. Kept for review.", error);
            }
        }
        return found;
    }

    internal static CnsLeafPackage? Inspect(string folder, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        folder = Path.TrimEndingDirectorySeparator(folder);
        for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
        {
            SafeRecursiveTraversal.EnsureRootIsNotReparse(dir.FullName);
            // A child cannot silently shed the requirements of an enclosing package.
            if (File.Exists(Path.Combine(dir.FullName, "mod-manager.requirements.json")) ||
                File.Exists(Path.Combine(dir.FullName, "mhw-manager.requirements.json"))) return null;
        }
        var entries = Directory.EnumerateFileSystemEntries(folder).Take(33).Order(PathRules.Comparer).ToArray();
        if (entries.Length is < 4 or > 32 || entries.Any(path =>
            (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
            !PathRules.IsSafeArchiveRelativePath(Path.GetFileName(path)) || new FileInfo(path).Length == 0)) return null;
        // Keep thumbnails and README sidecars out of deployment. Other sidecars still require review.
        entries = entries.Where(p => !p.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
            !(p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) &&
              (Path.GetFileName(p).StartsWith("README", StringComparison.OrdinalIgnoreCase) ||
               Path.GetFileName(p).TrimStart('!').Equals("MUST_READ_README.txt", StringComparison.OrdinalIgnoreCase)))).ToArray();
        var names = entries.Select(path => Path.GetFileName(path)).ToArray();
        var containers = entries.Where(UnrealPakLayout.IsMember).ToArray();
        var manifests = entries.Where(p => p.EndsWith(".dekcns.json", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (manifests.Length == 0 || manifests.Length + containers.Length != entries.Length) return null;
        var sets = containers.GroupBy(p => Path.GetFileNameWithoutExtension(p), PathRules.Comparer).ToArray();
        if (sets.Length == 0 || sets.Any(set => set.Count() != 3 ||
            !UnrealPakLayout.Complete(set.Select(p=>Path.GetFileName(p)), singleStem:true) ||
            !new HashSet<string>(set.Select(p => Path.GetExtension(p)), PathRules.Comparer)
                .SetEquals([".pak", ".utoc", ".ucas"]))) return null;
        var assets = new Dictionary<string,string[]>(PathRules.Comparer);
        var byIndex = sets.Any(set => CnsAssetIndex.IsNonCns(set.Key));
        if (sets.Length == 1 && !byIndex)
        {
            foreach (var file in manifests) assets.Add(file,containers);
        }
        else
        {
            byIndex |= sets.Length != manifests.Length;
            foreach (var set in sets)
            {
                var stem = set.Key.EndsWith("_P",StringComparison.OrdinalIgnoreCase) ? set.Key[..^2] : set.Key;
                var matches = manifests.Where(p => PathRules.Comparer.Equals(Path.GetFileName(p),stem + ".dekcns.json") ||
                    PathRules.Comparer.Equals(Path.GetFileName(p),set.Key + ".dekcns.json")).ToArray();
                if (matches.Length != 1 || !assets.TryAdd(matches[0],set.ToArray()))
                {
                    byIndex = true;
                    break;
                }
            }
        }

        var mount = Cosmetics;
        var full = folder.Replace('\\','/') + "/";
        var start = full.LastIndexOf("/SB/Content/Paks/", StringComparison.OrdinalIgnoreCase);
        if (start >= 0)
        {
            mount = full[(start + 1)..];
            if (!mount.StartsWith(Cosmetics, StringComparison.OrdinalIgnoreCase) &&
                !mount.Equals("SB/Content/Paks/~mods/CustomNanosuitSystem/", StringComparison.OrdinalIgnoreCase)) return null;
        }
        var identity = new StringBuilder(Path.GetFullPath(folder).ToUpperInvariant());
        foreach (var name in names) identity.Append('\0').Append(name.ToUpperInvariant());
        var records = new List<(string Id, string Title)>();
        var definitions = new List<(string Path,string Json)>();
        var requiresSplit = false;
        foreach (var path in manifests)
        {
            ct.ThrowIfCancellationRequested();
            var length = new FileInfo(path).Length;
            if (length > CnsManifestInspector.MaxBytes) return null;
            using var file = File.OpenRead(path);
            if (file.Length != length) return null;
            var normalize = false;
            var namesInFile = new List<(string Id, string Title)>();
            try { CnsManifestInspector.ReadLibrary(path, length, namesInFile, false, ct); }
            catch (InvalidDataException error) when (error.InnerException is JsonException)
            {
                namesInFile.Clear();
                CnsManifestInspector.ReadLibrary(path, length, namesInFile, true, ct);
                normalize = requiresSplit = true;
            }
            records.AddRange(namesInFile);
            using var document = JsonDocument.Parse(file, new JsonDocumentOptions { AllowTrailingCommas = normalize });
            foreach (var record in document.RootElement.EnumerateArray())
            {
                // Capture a strict selection even for a single recovered record. Keep source bytes
                // in the identity so edits invalidate the selection before capture.
                var json = normalize ? JsonSerializer.Serialize(record) : record.GetRawText();
                if (normalize && Encoding.UTF8.GetByteCount(json) + 2 > CnsManifestInspector.MaxBytes) return null;
                definitions.Add((path,json));
            }
            file.Position = 0;
            identity.Append('\0').Append(Convert.ToHexString(SHA256.HashData(file)));
        }
        if (records.Count == 0 || records.Select(r => r.Id).Distinct(PathRules.Comparer).Count() != records.Count)
            return null;
        var indexed = byIndex ? CnsAssetIndex.Resolve(sets.Select(s => s.ToArray()).ToArray(), definitions, identity, ct) : null;
        if (byIndex && indexed is null) return null;
        var id = Prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString())));
        var title = string.Join(" / ", records.Select(r => r.Title).Distinct(PathRules.Comparer));
        if (definitions.Count != records.Count) return null;
        if (records.Count == 1 && !requiresSplit && !byIndex) return new(id, title, entries, mount);
        var parts = records.Select((record,index) =>
        {
            var key = Encoding.UTF8.GetBytes(id + "\0" + record.Id);
            return new CnsSelection(PartPrefix + Convert.ToHexStringLower(SHA256.HashData(key)),
                record.Title, definitions[index].Path, "[" + definitions[index].Json + "]", indexed?[index] ?? assets[definitions[index].Path]);
        }).ToArray();
        return new(id, title, entries, mount) { Selections = parts };
    }
}
