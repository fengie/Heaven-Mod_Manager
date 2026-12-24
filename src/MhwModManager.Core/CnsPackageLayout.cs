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

    public static bool IsLegacySidecarTarget(GameProfile profile, string key)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return HasCnsTarget(profile, key) && IsLegacyDefinition(key);
    }

    internal static bool IsMountedDefinition(string key)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return key.StartsWith(@"root\", StringComparison.OrdinalIgnoreCase) &&
            key.EndsWith(".dekcns.json", StringComparison.OrdinalIgnoreCase) &&
            PathRules.IsSafeArchiveRelativePath(key.Replace('\\', '/')) &&
            (IsSidecarPath(key[5..]) || IsLegacyDefinition(key));
    }

    private static bool IsLegacyDefinition(string key)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var path = key[5..].Replace('\\', '/');
        if (!path.StartsWith(Root, StringComparison.OrdinalIgnoreCase)) return false;
        var leaf = path[Root.Length..];
        return !leaf.Contains('/') && leaf.Length > ".dekcns.json".Length &&
            leaf.EndsWith(".dekcns.json", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSidecarTarget(GameProfile profile, string key)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return (HasCnsTarget(profile, key) && IsSidecarPath(key[5..])) || IsLegacySidecarTarget(profile, key);
    }

    public static bool SupportsProfile(GameProfile profile)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var mount = profile.ModRootRelativePath.Replace('\\', '/');
        return profile.AdapterId.Equals("unreal-paks", StringComparison.OrdinalIgnoreCase) &&
            (profile.Id.Equals("stellar-blade", StringComparison.OrdinalIgnoreCase) ||
                GameProfile.NormalizeId(profile.DisplayName).Equals("stellar-blade", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(profile.NexusGameDomain, "stellarblade", StringComparison.OrdinalIgnoreCase)) &&
            (mount.Equals("SB/Content/Paks", StringComparison.OrdinalIgnoreCase) ||
                mount.Equals("SB/Content/Paks/~mods", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasCnsTarget(GameProfile profile, string key)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return key.StartsWith("root\\", StringComparison.OrdinalIgnoreCase) && SupportsProfile(profile);
    }
}
