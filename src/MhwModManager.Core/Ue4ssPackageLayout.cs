namespace MhwModManager.Core;

/// <summary>Original project-qualified UE4SS source layout. Recognition is
/// evidence of destination identity, not authorization or runtime compatibility.</summary>
public static class Ue4ssPackageLayout
{
    public static string? ProjectModRoot(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!PathRules.IsSafeArchiveRelativePath(path)) return null;
        var parts = path.Replace('\\', '/').Split('/');
        if (parts.Length < 5 || parts.Any(string.IsNullOrEmpty) ||
            !parts[1].Equals("Binaries", StringComparison.OrdinalIgnoreCase) ||
            !parts[2].Equals("Win64", StringComparison.OrdinalIgnoreCase))
            return null;
        var count = parts[3].Equals("Mods", StringComparison.OrdinalIgnoreCase) ? 4 :
            parts.Length >= 6 && parts[3].Equals("ue4ss", StringComparison.OrdinalIgnoreCase) &&
            parts[4].Equals("Mods", StringComparison.OrdinalIgnoreCase) ? 5 : 0;
        return count == 0 ? null : string.Join('/', parts.Take(count));
    }

    public static string[] ModRoots(GameProfile profile)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!profile.AdapterId.Equals("unreal-paks", StringComparison.OrdinalIgnoreCase) ||
            !PathRules.IsSafeArchiveRelativePath(profile.ExecutableRelativePath))
            return [];
        var path = profile.ExecutableRelativePath.Replace('\\', '/');
        var separator = path.LastIndexOf('/');
        var directory = separator < 0 ? "" : path[..(separator + 1)];
        return [directory + "ue4ss/Mods", directory + "Mods"];
    }

    public static bool IsEntrypoint(string modName, string modRelativePath)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var member = modRelativePath.Replace('\\', '/');
        return member.Equals("Scripts/main.lua", StringComparison.OrdinalIgnoreCase) ||
            member.Equals("dlls/main.dll", StringComparison.OrdinalIgnoreCase) ||
            member.Equals("dlls/" + modName + ".dll", StringComparison.OrdinalIgnoreCase);
    }
}
