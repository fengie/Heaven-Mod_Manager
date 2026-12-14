using System.Security.Cryptography;
using System.Text;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

// The selectable unit is a complete container and all of its definitions.
// Bind the catalog identity to the original leaf, file set and strict definition bytes.
public sealed record CnsLeafPackage(string Id, string Title, string[] Files, string Mount)
{
    private const string Prefix = "cns-leaf-";
    private const string Cosmetics = "SB/Content/Paks/~mods/CustomNanosuitSystem/Cosmetics/";

    public static bool IsLeaf(ModDescriptor mod)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return mod.Id.StartsWith(Prefix, StringComparison.Ordinal);
    }

    internal static List<CnsLeafPackage> Discover(string[] roots, HashSet<string> tracked, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var found = new List<CnsLeafPackage>();
        var rows = CnsLibraryInventory.Read(roots, ct, error =>
            MasterDebugLog.Write("CNS", "A collection could not be fully inspected.", error));
        var blocked = rows.Where(row => row.NeedsReview).SelectMany(row => row.Files)
            .Select(file => Path.GetDirectoryName(file)!).ToHashSet(PathRules.Comparer);
        var owners = roots.ToHashSet(PathRules.Comparer);
        foreach (var row in rows.Where(row => row.NeedsReview))
            foreach (var file in row.Files)
                owners.Remove(file); // A limit or incomplete traversal uses the source root as its marker.
        foreach (var folder in rows.Where(row => !row.NeedsReview).SelectMany(row => row.Files)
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
        for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
        {
            SafeRecursiveTraversal.EnsureRootIsNotReparse(dir.FullName);
            // A child cannot silently shed the requirements of an enclosing package.
            if (File.Exists(Path.Combine(dir.FullName, "mod-manager.requirements.json")) ||
                File.Exists(Path.Combine(dir.FullName, "mhw-manager.requirements.json"))) return null;
        }
        var entries = Directory.EnumerateFileSystemEntries(folder).Take(13).Order(PathRules.Comparer).ToArray();
        if (entries.Length is < 4 or > 12 || entries.Any(path =>
            (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
            !PathRules.IsSafeArchiveRelativePath(Path.GetFileName(path)) || new FileInfo(path).Length == 0)) return null;
        var names = entries.Select(path => Path.GetFileName(path)).ToArray();
        var containers = names.Where(UnrealPakLayout.IsMember).ToArray();
        if (containers.Length != 3 || !UnrealPakLayout.Complete(containers, singleStem:true) ||
            !new HashSet<string>(containers.Select(p => Path.GetExtension(p)), PathRules.Comparer)
                .SetEquals([".pak", ".utoc", ".ucas"])) return null;
        var manifests = entries.Where(p => p.EndsWith(".dekcns.json", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (manifests.Length + containers.Length != entries.Length) return null;

        var mount = Cosmetics;
        var full = folder.Replace('\\','/') + "/";
        var start = full.LastIndexOf("/SB/Content/Paks/", StringComparison.OrdinalIgnoreCase);
        if (start >= 0)
        {
            mount = full[(start + 1)..];
            if (!mount.StartsWith(Cosmetics, StringComparison.OrdinalIgnoreCase)) return null;
        }
        var identity = new StringBuilder(Path.GetFullPath(folder).ToUpperInvariant());
        foreach (var name in names) identity.Append('\0').Append(name.ToUpperInvariant());
        var records = new List<(string Id, string Title)>();
        foreach (var path in manifests)
        {
            ct.ThrowIfCancellationRequested();
            var length = new FileInfo(path).Length;
            if (length > CnsManifestInspector.MaxBytes) return null;
            using var file = File.OpenRead(path);
            CnsManifestInspector.ReadLibrary(path, length, records, false, ct);
            identity.Append('\0').Append(Convert.ToHexString(SHA256.HashData(file)));
        }
        if (records.Count == 0 || records.Select(r => r.Id).Distinct(PathRules.Comparer).Count() != records.Count)
            return null;
        var id = Prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString())));
        var title = string.Join(" / ", records.Select(r => r.Title).Distinct(PathRules.Comparer));
        return new(id, title, entries, mount);
    }
}
