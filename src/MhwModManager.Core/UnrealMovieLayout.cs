namespace MhwModManager.Core;

/// <summary>A single project mirror whose only payload is replacement Unreal movies.</summary>
public sealed record UnrealMovieLayout(string Project, IReadOnlyList<string> Members)
{
    public string PakMount
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            return Project + "/Content/Paks";
        }
    }

    public static UnrealMovieLayout? Read(IEnumerable<string> files)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var members = new HashSet<string>(PathRules.Comparer);
        string? project = null;
        foreach (var file in files)
        {
            if (!PathRules.IsSafeArchiveRelativePath(file)) return null;
            var path = file.Replace('\\', '/');
            if (!path.Contains('/') && (ManagedCollectionNotes.IsNote(path) ||
                PathRules.Comparer.Equals(path, "mod-intake.json"))) continue;
            var part = path.Split('/', 4);
            if (!IsMirror(part) || !Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                (project is not null && !StringComparer.Ordinal.Equals(project, part[0])) || !members.Add(path))
                return null;
            project ??= part[0];
        }
        return project is null ? null : new(project, members.Order(PathRules.Comparer).ToArray());
    }

    public static bool ContainsMirror(IEnumerable<string> files)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return files.Any(file => IsMirror(file.Replace('\\', '/').Split('/', 4)));
    }

    public bool Matches(GameProfile profile)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return profile.AdapterId == "unreal-paks" &&
            PathRules.Comparer.Equals(PakMount, UnrealPakLayout.ProjectMount(profile.ModRootRelativePath));
    }

    private static bool IsMirror(string[] parts)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return parts.Length == 4 && parts[0].Length > 0 && parts[3].Length > 0 &&
            !PathRules.Comparer.Equals(parts[0], "GameRoot") &&
            PathRules.Comparer.Equals(parts[1], "Content") && PathRules.Comparer.Equals(parts[2], "Movies");
    }
}
