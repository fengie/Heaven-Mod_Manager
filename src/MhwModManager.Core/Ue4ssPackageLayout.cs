namespace MhwModManager.Core;

/// <summary>Original project-qualified UE4SS source layout. Recognition is
/// evidence of destination identity, not authorization or runtime compatibility.</summary>
public static class Ue4ssPackageLayout
{
    public static string? ProjectModRoot(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var parts = path.Replace('\\', '/').Split('/', 7);
        if (parts.Length < 5 || parts.Any(string.IsNullOrEmpty) ||
            !parts[1].Equals("Binaries", StringComparison.OrdinalIgnoreCase) ||
            !parts[2].Equals("Win64", StringComparison.OrdinalIgnoreCase))
            return null;
        var count = parts[3].Equals("Mods", StringComparison.OrdinalIgnoreCase) ? 4 :
            parts.Length >= 6 && parts[3].Equals("ue4ss", StringComparison.OrdinalIgnoreCase) &&
            parts[4].Equals("Mods", StringComparison.OrdinalIgnoreCase) ? 5 : 0;
        return count == 0 || !PathRules.IsSafeArchiveRelativePath(path) ? null : string.Join('/', parts.Take(count));
    }

    public static bool IsProjectSharedSettingsPath(string path, string project)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return !string.IsNullOrEmpty(project) && PathRules.IsSafeArchiveRelativePath(path) &&
            path.Replace('\\', '/').Equals(project + "/Binaries/Win64/ue4ss/UE4SS-settings.ini",
                StringComparison.OrdinalIgnoreCase);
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
        var roots = new List<string> { directory + "ue4ss/Mods", directory + "Mods" };
        // A registered launcher can live at the game root even though the
        // actual Unreal project is nested. Derive this candidate only from
        // the already configured project mount, never from a source title.
        if (UnrealPakLayout.ProjectMount(profile.ModRootRelativePath) is { } mount &&
            PathRules.IsSafeArchiveRelativePath(mount))
        {
            var project = mount[..mount.IndexOf('/')];
            roots.Add(project + "/Binaries/Win64/ue4ss/Mods");
            roots.Add(project + "/Binaries/Win64/Mods");
        }
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static bool IsSeparatePayload(string memberPath)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var normalized = memberPath.Replace('\\', '/');
        return UnrealPakLayout.IsMember(normalized) ||
            Path.GetExtension(normalized).ToLowerInvariant() is ".zip" or ".7z" or ".rar" ||
            normalized.EndsWith("fomod/ModuleConfig.xml", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsEntrypoint(string modName, string modRelativePath)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var member = modRelativePath.Replace('\\', '/');
        return member.Equals("Scripts/main.lua", StringComparison.OrdinalIgnoreCase) ||
            member.Equals("dlls/main.dll", StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(modName) &&
                member.Equals("dlls/" + modName + ".dll", StringComparison.OrdinalIgnoreCase));
    }
}
