using MhwModManager.Core;

namespace MhwModManager.Filesystem;

public sealed record AuthoredPart(string Label, string SourceDirectory, string Role, string? ChoiceGroup, string[]? Files = null);

public static class AuthoredPackageFamily
{
    public static bool IsInstructionNote(string path)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var extension = Path.GetExtension(path);
        return extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".md", StringComparison.OrdinalIgnoreCase) && ManagedCollectionNotes.IsNote(path);
    }

    public static bool IsPackageNote(string path)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return ManagedCollectionNotes.IsNote(path) || Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<AuthoredPart> Read(string root, GameProfile? game, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        SafeRecursiveTraversal.EnsureRootIsNotReparse(root);
        if(WuchangLayout.Clothing(root,game,ct) is { } clothing)return clothing;
        var dirs = Directory.EnumerateDirectories(root).Take(33).ToArray();
        if (dirs.Length is < 2 or > 32) return [];
        Array.Sort(dirs, PathRules.Comparer);
        // Keep Manager's root game declaration as package metadata. It neither
        // supplies relationship evidence nor belongs to a deployable component.
        var rootFiles = Directory.EnumerateFiles(root).Take(18).ToArray();
        var notes = rootFiles.Where(path => !Path.GetFileName(path).Equals("mod-intake.json", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (notes.Length is 0 or > 16 || rootFiles.Length - notes.Length > 1 ||
            !notes.All(IsPackageNote)) return [];
        if (dirs.Concat(rootFiles).Any(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)) return [];
        var labels = dirs.Select(Path.GetFileName).ToArray();
        if (labels.Distinct(PathRules.Comparer).Count() != labels.Length) return [];
        var contrast = labels.Select(UnrealPakLayout.ContrastOption).ToArray();
        var alternatives = game?.AdapterId == "unreal-paks" && dirs.Length == 2 && contrast[0] is { } a &&
            contrast[1] is { } b && a.Feature == b.Feature && a.Enabled != b.Enabled;
        var main = Array.FindIndex(labels, label => label!.StartsWith("Main File", StringComparison.OrdinalIgnoreCase));
        var optional = Enumerable.Range(0, dirs.Length).Where(i => labels[i]!.StartsWith("Optional File", StringComparison.OrdinalIgnoreCase)).ToArray();
        var overlay = main >= 0 && optional.Length == dirs.Length - 1;
        if (!alternatives && !overlay)
            return game?.AdapterId=="unreal-paks" && labels.Count(name=>name is {Length:>0} && char.IsAsciiDigit(name[0]))>1
                ? ParameterFamilyReader.Read(root,ct) : [];

        var text = string.Join("\n", notes.Where(IsInstructionNote).Select(ReadBoundedNote)).ToLowerInvariant();
        if (alternatives)
        {
            var feature = contrast[0]!.Value.Feature;
            if (!(text.Contains("choose one") || text.Contains("only one") ||
                (text.Contains(feature) && (text.Contains(feature + " version") || text.Contains("options") || text.Contains("without"))))) return [];
            foreach (var dir in dirs)
            {
                var files = SafeRecursiveTraversal.Snapshot(dir, ct).Files;
                if (files.Any(f => Path.GetDirectoryName(f) != dir) || !UnrealPakLayout.Complete(files.Select(Path.GetFileName)!,true)) return [];
            }
            return dirs.Select(dir => new AuthoredPart(Path.GetFileName(dir), dir, "Option", feature)).ToArray();
        }
        // Some authors explicitly put the instruction in the note title and
        // refer to it from the body. A filename alone supplies no relationship.
        text = string.Join("\n", notes.Where(IsInstructionNote).Select(path =>
        {
            var body = ReadBoundedNote(path);
            var refersToTitle = body.Trim().TrimEnd('.', '!').Equals("title says it all", StringComparison.OrdinalIgnoreCase);
            return refersToTitle ? Path.GetFileNameWithoutExtension(path) + "\n" + body : body;
        })).ToLowerInvariant();
        var statements = text.Split(['.', '!', '?', ';', '\n', '\r'],
                StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(statement => statement.TrimStart('-', '*', ' ')).ToArray();
        if (!RequiresMainFile(statements)) return [];
        if (optional.Length > 1 && !IndependentlySelectable(text, statements)) return [];

        // Compare the same declared mount in every part. GameRoot is the scanner's explicit
        // game-relative layout, including for profiles without a narrower loader directory.
        var mount = Directory.Exists(Path.Combine(dirs[main], "GameRoot"))
            ? "GameRoot" : game?.ModRootRelativePath ?? "nativePC";
        if (string.IsNullOrWhiteSpace(mount)) return [];
        var paths = new HashSet<string>[dirs.Length];
        for (var i = 0; i < dirs.Length; i++)
        {
            var target = Path.Combine(dirs[i],mount);
            if (!Directory.Exists(target)) return [];
            var files = SafeRecursiveTraversal.Snapshot(dirs[i],ct).Files;
            if (files.Count == 0 || files.Any(f => !f.StartsWith(target + Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))) return [];
            paths[i] = files.Select(f => Path.GetRelativePath(target,f)).ToHashSet(PathRules.Comparer);
        }

        var assigned = new HashSet<string>(PathRules.Comparer);
        foreach (var i in optional)
        {
            if (!paths[i].IsSubsetOf(paths[main]) || assigned.Overlaps(paths[i])) return [];
            assigned.UnionWith(paths[i]);
        }
        return dirs.Select((dir, i) => new AuthoredPart(labels[i]!, dir, i == main ? "Main" : "Optional", null)).ToArray();
    }

    private static string ReadBoundedNote(string path)
    {
        using var trace=MasterDebugLog.BeginMethod();
        const int limit=65536;
        using var stream = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if (stream.Length>limit) return "";
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        using var memory = new MemoryStream(bytes);
        using var reader = new StreamReader(memory,detectEncodingFromByteOrderMarks:true);
        return reader.ReadToEnd();
    }

    private static bool RequiresMainFile(string[] statements)
    {
        using var trace = MasterDebugLog.BeginMethod();
        // Recognize explicit author instructions and leave ambiguous prose for review.
        return statements.Any(statement => statement is
            "install the main file first" or "install main file first" or "download main file first" or "requires the main file" or
            "requires main file" or "main file required" or "the main file is required" or
            "this optional file requires the main file" or "the optional file requires the main file" or
            "use this add-on together with the main files" or
            "use this add-on together with the main files to activate it") &&
            !statements.Any(statement => statement is
                "main file not required" or "the main file is not required" or "do not install the main file" or
                "use this option without the main file" or "use without the main file" or
                "install without the main file" or "do not use with the main file" or
                "this optional file does not require the main file" or "the optional file does not require the main file" or
                "optional files do not require the main file" or "the optional files do not require the main file" or
                "the main files are not required" or "do not use this add-on together with the main files" or
                "use this add-on without the main files" or "this add-on does not require the main files");
    }

    private static bool IndependentlySelectable(string notes, string[] statements)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return statements.Any(sentence => sentence is "optional files can be combined" or
            "the optional files can be combined" or "optional files can be used together" or
            "the optional files can be used together" or "optional files may be installed independently") &&
            !(notes.Contains("only one") || notes.Contains("choose one") || notes.Contains("incompatible") || notes.Contains("except"));
    }
}
