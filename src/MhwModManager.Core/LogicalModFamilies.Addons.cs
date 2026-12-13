namespace MhwModManager.Core;

public static partial class LogicalModFamilies
{
    // Automatic discovery may observe the first option before its siblings or its base.
    // Never wait for a full display group before withholding automatic activation.
    public static bool RequiresAddonChoice(GameProfile game, ModDescriptor mod)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!CnsPackageLayout.SupportsProfile(game)) return false;
        var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(mod.SourcePath));
        return IsAddonLabel(leaf) || IsAddonLabel(mod.Name) || IsAddonLabel(mod.DisplayName);
    }

    private static bool IsAddonLabel(string label)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var words = ModDisplayNames.StripTransportDigest(label)
            .Replace("add-on", "addon", StringComparison.OrdinalIgnoreCase)
            .Split(['_', '-', ' ', '.', '(', ')', '[', ']'], StringSplitOptions.RemoveEmptyEntries);
        return words.Any(word => word.Equals("addon", StringComparison.OrdinalIgnoreCase) ||
            word.Equals("addons", StringComparison.OrdinalIgnoreCase) ||
            word.Equals("optional", StringComparison.OrdinalIgnoreCase));
    }

    // Presentation only: <collection>/<option>/<repeated named add-ons folder>.
    // Matching asset IDs neither establish a dependency nor make options mutually exclusive.
    private static void CollectAddonOptions(List<LogicalModFamily> families, IReadOnlyList<ModFileDescriptor> files)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var index = files.ToLookup(file => file.ModId, PathRules.Comparer);
        var candidates = new List<(LogicalModFamily Row, ModDescriptor Mod, string Root, string Label)>();
        foreach (var row in families)
        {
            if (row.Members is not [var mod] || row.SupersededMembers.Count != 0 ||
                mod.RequiresLayoutReview || mod.NeedsRevalidation || mod.FamilyId is not null ||
                mod.FamilyRole is not null || mod.ChoiceGroup is not null || mod.IsSuperseded ||
                mod.NexusModId is not null || !Path.IsPathFullyQualified(mod.SourcePath)) continue;
            var source = Path.TrimEndingDirectorySeparator(mod.SourcePath);
            var leaf = Path.GetFileName(source);
            if (!PathRules.Comparer.Equals(leaf, mod.DisplayName) ||
                !leaf.EndsWith("_Addons", StringComparison.OrdinalIgnoreCase) || leaf.Length <= "_Addons".Length ||
                Path.GetDirectoryName(source) is not { } option || Path.GetDirectoryName(option) is not { } parent) continue;
            var label = Path.GetFileName(option);
            if (string.IsNullOrWhiteSpace(label) || label is "." or "..") continue;
            var targets = index[mod.Id].Select(file => file.Path.Replace('\\','/')).ToArray();
            if (targets.Length != 3 || targets.Any(path => !PathRules.IsSafeArchiveRelativePath(path) ||
                    !path.StartsWith("root/SB/Content/Paks/~mods/", StringComparison.OrdinalIgnoreCase)) ||
                !targets.Any(path => path.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)) ||
                !UnrealPakLayout.Complete(targets, singleStem: true)) continue;
            candidates.Add((row, mod, Path.Combine(parent, leaf), label));
        }

        foreach (var group in candidates.GroupBy(item => item.Root, PathRules.Comparer))
        {
            var options = group.OrderBy(item => item.Label, PathRules.Comparer).ToArray();
            if (options.Length < 2 ||
                options.Select(item => item.Label).Distinct(PathRules.Comparer).Count() != options.Length ||
                options.SelectMany(item => index[item.Mod.Id]).Select(file => file.Path.Replace('\\','/'))
                    .Distinct(PathRules.Comparer).Count() != options.Length * 3) continue;
            var first = options[0].Mod;
            var title = first.DisplayName[..^"_Addons".Length].Replace('_', ' ').Trim();
            if (title.Length == 0) continue;
            foreach (var item in options) families.Remove(item.Row);
            families.Add(new LogicalModFamily("addons:" + first.Id, first.Name, title + " add-ons",
                options.Select(item => item.Mod).ToArray(), first.Category)
            {
                AddonLabels = options.ToDictionary(item => item.Mod.Id, item => item.Label, PathRules.Comparer)
            });
        }
    }
}
