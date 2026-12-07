namespace MhwModManager.Core;

/// <summary>Documented CNS outfit/animation data layout. Framework installation
/// and runtime compatibility are separate capabilities, not inferred from this path.</summary>
public static class CnsPackageLayout
{
    private const string Root = "SB/Content/Paks/~mods/CustomNanosuitSystem/";

    public static string? CategoryRoot(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var normalized = path.Replace('\\', '/');
        if (!normalized.StartsWith(Root, StringComparison.OrdinalIgnoreCase)) return null;
        var remainder = normalized[Root.Length..];
        var separator = remainder.IndexOf('/');
        if (separator <= 0 || separator == remainder.Length - 1) return null;
        var category = remainder[..separator];
        if (!category.Equals("Cosmetics", StringComparison.OrdinalIgnoreCase) &&
            !category.Equals("Animations", StringComparison.OrdinalIgnoreCase)) return null;
        return normalized[..(Root.Length + separator + 1)];
    }

    public static bool IsSidecarPath(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var root = CategoryRoot(path);
        return root is not null &&
            (root.EndsWith("/Cosmetics/", StringComparison.OrdinalIgnoreCase)
                ? path.EndsWith(".dekcns.json", StringComparison.OrdinalIgnoreCase)
                : path.EndsWith(".dekani.json", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsSidecarTarget(GameProfile profile, string key)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var mount = profile.ModRootRelativePath.Replace('\\', '/');
        return profile.AdapterId.Equals("unreal-paks", StringComparison.OrdinalIgnoreCase) &&
            (profile.Id.Equals("stellar-blade", StringComparison.OrdinalIgnoreCase) ||
                GameProfile.NormalizeId(profile.DisplayName).Equals("stellar-blade", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(profile.NexusGameDomain, "stellarblade", StringComparison.OrdinalIgnoreCase)) &&
            (mount.Equals("SB/Content/Paks", StringComparison.OrdinalIgnoreCase) ||
                mount.Equals("SB/Content/Paks/~mods", StringComparison.OrdinalIgnoreCase)) &&
            key.StartsWith("root\\", StringComparison.OrdinalIgnoreCase) && IsSidecarPath(key[5..]);
    }
}
