using MhwModManager.Core;

namespace MhwModManager.Filesystem;

public static class UnrealMovieTargets
{
    public static UnrealMovieLayout? ReadPackage(string source, GameProfile game, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (game.AdapterId != "unreal-paks" || UnrealPakLayout.ProjectMount(game.ModRootRelativePath) is not { } mount ||
            !Directory.Exists(Path.Combine(source, mount[..mount.IndexOf('/')], "Content", "Movies"))) return null;

        var files = SafeRecursiveTraversal.Snapshot(source, 50_000, ct).Files;
        var layout = UnrealMovieLayout.Read(files.Select(file => Path.GetRelativePath(source, file))) ??
            throw new InvalidDataException("Project Movies layout contains unmapped files or mixed payloads.");
        VerifyReplacements(layout, game, ct);
        return layout;
    }

    public static void VerifyReplacements(UnrealMovieLayout layout, GameProfile game, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!layout.Matches(game))
            throw new InvalidDataException("The movie package does not match the registered Unreal project.");
        var root = Path.TrimEndingDirectorySeparator(SafeRecursiveTraversal.EnsureRootIsNotReparse(game.GameRoot));
        var validated = new Dictionary<string, FileAttributes>(PathRules.Comparer);
        foreach (var member in layout.Members)
        {
            ct.ThrowIfCancellationRequested();
            if (!PathRules.IsSafeArchiveRelativePath(member))
                throw new InvalidDataException("The replacement movie target is not a safe relative path.");
            var target = Path.Combine(root, member.Replace('/', Path.DirectorySeparatorChar));
            for (var path = target; !PathRules.Comparer.Equals(path, root); path = Path.GetDirectoryName(path)!)
            {
                var previouslyChecked = validated.TryGetValue(path, out var attributes);
                if (!previouslyChecked) attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                    ((attributes & FileAttributes.Directory) == 0) != PathRules.Comparer.Equals(path, target))
                    throw new InvalidDataException("The replacement movie target must be an ordinary existing game file.");
                if (previouslyChecked) break;
                validated.Add(path, attributes);
            }
        }
    }
}
