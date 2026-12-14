using MhwModManager.Core;
using MhwModManager.Filesystem;

namespace MhwModManager.Automation;

/// <summary>Framework associations from package layout evidence. These labels do not assert that a runtime is installed.</summary>
public static class ModFrameworkEvidence
{
    public const string ReShade = "ReShade";
    public static IReadOnlyList<string> KnownFrameworks { get; } =
        [AutoCategoryService.CnsCategoryName, "UE4SS", ReShade, "BepInEx", "REFramework", "Sideloader", "IPA"];

    public static string[] Classify(GameProfile game, IEnumerable<string> paths)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var found = new HashSet<string>(PathRules.Comparer);
        var ue4ssRoots = Ue4ssPackageLayout.ModRoots(game);
        if (ue4ssRoots.Length > 0) ue4ssRoots = [.. ue4ssRoots, "ue4ss/Mods"];
        var supportsCns = CnsPackageLayout.SupportsProfile(game);
        foreach (var path in paths)
        {
            if (!PathRules.IsSafeArchiveRelativePath(path)) continue;
            var normalized = path.Replace('\\', '/');
            var extension = Path.GetExtension(normalized);
            if (supportsCns && AutoCategoryService.IsCnsEvidence(game, path))
                found.Add(AutoCategoryService.CnsCategoryName);

            if (MatchesUe4ssEntrypoint(normalized, ue4ssRoots))
                found.Add("UE4SS");

            if (Path.GetFileName(normalized).Equals("ReShade.ini", StringComparison.OrdinalIgnoreCase) ||
                (Under(normalized, "reshade-shaders/Shaders") is not null &&
                 (extension.Equals(".fx", StringComparison.OrdinalIgnoreCase) ||
                  extension.Equals(".fxh", StringComparison.OrdinalIgnoreCase))))
                found.Add(ReShade);

            if (extension.Equals(".dll", StringComparison.OrdinalIgnoreCase))
            {
                if (Under(normalized, "BepInEx/plugins") is not null ||
                    Under(normalized, "BepInEx/patchers") is not null) found.Add("BepInEx");
                if (Under(normalized, "BepInEx/IPA") is not null) found.Add("IPA");
                if (Under(normalized, "reframework/plugins") is not null) found.Add("REFramework");
            }
            if (extension.Equals(".lua", StringComparison.OrdinalIgnoreCase) &&
                Under(normalized, "reframework/autorun") is not null) found.Add("REFramework");
            if (extension.Equals(".zipmod", StringComparison.OrdinalIgnoreCase) &&
                game.AdapterId.Equals("bepinex", StringComparison.OrdinalIgnoreCase) &&
                Under(normalized, "mods") is not null) found.Add("Sideloader");
        }
        return KnownFrameworks.Where(found.Contains).ToArray();
    }

    public static async Task<string[]> ForPackageAsync(GameProfile game, ModDescriptor mod, IReadOnlyList<string> indexedPaths,
        CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var found = Classify(game, indexedPaths).ToHashSet(PathRules.Comparer);
        if (CnsPackageLayout.SupportsProfile(game) && CnsLeafPackage.IsLeaf(mod))
            found.Add(AutoCategoryService.CnsCategoryName);
        if (!Path.IsPathFullyQualified(mod.SourcePath) || !Directory.Exists(mod.SourcePath))
            return KnownFrameworks.Where(found.Contains).ToArray();

        try
        {
            for (var directory = new DirectoryInfo(mod.SourcePath); directory is not null; directory = directory.Parent)
                SafeRecursiveTraversal.EnsureRootIsNotReparse(directory.FullName);
            if (indexedPaths.Count == 0)
            {
                var inventory = SafeRecursiveTraversal.Snapshot(mod.SourcePath, 1024, ct);
                found.UnionWith(Classify(game, inventory.Files.Select(file => Path.GetRelativePath(mod.SourcePath, file))));
            }
            var sidecar = ModRequirementReader.FindSidecar(mod.SourcePath);
            if (sidecar is not null && (File.GetAttributes(sidecar) & FileAttributes.ReparsePoint) == 0)
            {
                var requirements = await ModRequirementReader.ReadAsync(mod, [], isMonsterHunterWorld: false, ct)
                    .ConfigureAwait(false);
                if (requirements.Errors.Count == 0)
                    found.UnionWith(requirements.ModRequirements.Where(requirement => requirement.Required)
                        .Select(requirement => requirement.Token));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Keep classifications based on the existing verified file index.
        }
        return KnownFrameworks.Where(found.Contains).ToArray();
    }

    private static bool MatchesUe4ssEntrypoint(string path, string[] profileRoots)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (profileRoots.Length == 0) return false;
        foreach (var root in profileRoots)
        {
            if (Under(path, root) is not { } member) continue;
            var separator = member.IndexOf('/');
            if (separator > 0 && Ue4ssPackageLayout.IsEntrypoint(member[..separator], member[(separator + 1)..]))
                return true;
        }
        return false;
    }

    private static string? Under(string path, string directory)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var prefix = directory + "/";
        if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return path[prefix.Length..];
        var index = path.IndexOf("/" + prefix, StringComparison.OrdinalIgnoreCase);
        return index < 0 ? null : path[(index + prefix.Length + 1)..];
    }
}
