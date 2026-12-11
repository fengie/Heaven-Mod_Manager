namespace MhwModManager.Core;

/// <summary>Recognizes armor packages distributed relative to nativePC.</summary>
public static class MhwNativePcArmorLayout
{
    public static bool IsPackage(IEnumerable<string> payloadPaths)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var hasPrimaryAsset = false;
        foreach (var path in payloadPaths)
        {
            if (!PathRules.IsSafeArchiveRelativePath(path)) return false;
            var segments = path.Replace('\\', '/').Split('/');
            if (segments.Length != 6 ||
                !PathRules.Comparer.Equals(segments[0], "pl") ||
                !(PathRules.Comparer.Equals(segments[1], "f_equip") || PathRules.Comparer.Equals(segments[1], "m_equip")) ||
                !PathRules.TryGetArmorComponent(@"nativePC\" + path, out var model, out var component) ||
                !PathRules.Comparer.Equals(model, segments[2]))
                return false;

            var extension = Path.GetExtension(segments[5]).ToLowerInvariant();
            if (!IsArmorAsset(extension, component, segments[4].ToLowerInvariant())) return false;
            hasPrimaryAsset |= extension is ".mod3" or ".tex" or ".epv3";
        }

        return hasPrimaryAsset;
    }

    private static bool IsArmorAsset(string extension, string component, string directory)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return extension switch
        {
            ".mod3" or ".mrl3" or ".ccl" or ".ctc" or ".tex" => directory is "mod" or "tex",
            ".evhl" => component == "head" && directory == "mod",
            ".evbd" => component == "chest" && directory == "mod",
            ".evam" => component == "arms" && directory == "mod",
            ".epv3" => directory == "epv",
            ".wwbk" => directory == "sound",
            _ => false
        };
    }
}
