namespace MhwModManager.Core;

/// <summary>A complete, same-directory player asset pair. The layout alone does not identify the game.</summary>
public sealed record PlatinumPlayerPairLayout(string Directory, string DataFile, string TextureFile)
{
    public static PlatinumPlayerPairLayout? Read(IEnumerable<string> files)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var paths = files.Select(file => file.Replace('\\', '/')).Take(3).ToArray();
        if (paths.Length != 2 || !paths.All(PathRules.IsSafeArchiveRelativePath)) return null;
        var data = paths.FirstOrDefault(path => PathRules.Comparer.Equals(Path.GetExtension(path), ".dat"));
        var texture = paths.FirstOrDefault(path => PathRules.Comparer.Equals(Path.GetExtension(path), ".dtt"));
        if (data is null || texture is null) return null;
        var parent = Path.GetDirectoryName(data) ?? "";
        if (!string.Equals(parent, Path.GetDirectoryName(texture) ?? "", StringComparison.Ordinal)) return null;
        var directories = parent.Replace('\\', '/').Split('/');
        var dataRoot = Array.FindIndex(directories, name => PathRules.Comparer.Equals(name, "data"));
        if (dataRoot >= 0 && (dataRoot != directories.Length - 2 ||
            !PathRules.Comparer.Equals(directories[^1], "pl"))) return null;
        var stem = Path.GetFileNameWithoutExtension(data);
        if (stem.Length != 6 || !stem.StartsWith("pl", StringComparison.OrdinalIgnoreCase) ||
            !stem.Skip(2).All(char.IsAsciiHexDigit) ||
            !PathRules.Comparer.Equals(stem, Path.GetFileNameWithoutExtension(texture))) return null;
        return new(parent, data, texture);
    }

    public static bool IsNierLooseDataProfile(GameProfile? profile)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return profile is not null && string.IsNullOrEmpty(profile.ModRootRelativePath) &&
            PathRules.Comparer.Equals(Path.GetFileName(profile.ExecutableRelativePath), "NieRAutomata.exe");
    }
}
