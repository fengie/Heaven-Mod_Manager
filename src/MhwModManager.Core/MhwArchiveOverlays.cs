namespace MhwModManager.Core;

public static partial class LogicalModFamilies
{
    // A page is only a candidate pool. Require one multi-piece armor and a
    // proper subset of its actual targets. Never infer links from shared skins.
    internal static Dictionary<string,string> ArmorParents(IReadOnlyList<ModDescriptor> mods,
        IReadOnlyList<ModFileDescriptor> files)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var result = new Dictionary<string,string>(PathRules.Comparer);
        var indexed = files.ToLookup(f => f.ModId, PathRules.Comparer);
        var candidates = mods.Where(m => !m.IsSuperseded && !m.RequiresLayoutReview &&
            !m.NeedsRevalidation && m.FamilyRole is null or "Main" or "Optional" && m.ChoiceGroup is null &&
            !m.Id.StartsWith("outfit-", StringComparison.Ordinal) && !ManualTitle(m) &&
            (string.IsNullOrEmpty(m.FamilyId) || m.FamilyId.StartsWith("nexus:", StringComparison.Ordinal) ||
                (m.FamilyId.StartsWith("manual:local-", StringComparison.Ordinal) && m.FamilyRole != null))).ToArray();
        var pages = candidates.ToDictionary(m => m.Id, ArchivePage, PathRules.Comparer);
        var bases = candidates.Where(m => m.FamilyRole != "Optional" &&
            m.NexusCategory is NexusFileCategory.Unknown or NexusFileCategory.Main &&
            indexed[m.Id].Any(f => f.Path.EndsWith(".mod3", StringComparison.OrdinalIgnoreCase)))
            .Select(m => (Mod:m, Targets:indexed[m.Id].ToLookup(f => f.Path.Replace('/', '\\'), PathRules.Comparer))).ToArray();
        foreach (var child in candidates)
        {
            if (child.FamilyRole == "Main" || child.NexusCategory is not (NexusFileCategory.Unknown or NexusFileCategory.Optional))
                continue;
            var parts = indexed[child.Id].ToArray();
            if (parts.Length == 0 || parts.Select(f => f.Path.Replace('/', '\\')).Distinct(PathRules.Comparer).Count() != parts.Length)
                continue;
            if (!parts.All(f => PathRules.IsSafeArchiveRelativePath(f.Path))) continue;
            var model = ArmorModel(parts[0]);
            if (model == null || !parts.All(f => ArmorModel(f) == model && ValidHash(f) &&
                f.FileClass is FileClass.Structural or FileClass.Texture or FileClass.GameData)) continue;
            var matches = new List<string>();
            foreach (var (main, targets) in bases)
            {
                if (main.Id == child.Id || parts.Length >= targets.Count) continue;
                var saved = main.FamilyRole == "Main" && child.FamilyRole == "Optional" && main.FamilyId == child.FamilyId;
                if (!saved && (child.FamilyRole == "Optional" || pages[main.Id] == null || pages[main.Id] != pages[child.Id])) continue;
                if (pages[main.Id] != null && pages[child.Id] != null && pages[main.Id] != pages[child.Id]) continue;
                if (!parts.All(f => targets[f.Path.Replace('/', '\\')].ToArray() is [var original] && ValidHash(original))) continue;
                var sameModel = indexed[main.Id].Where(f => ArmorModel(f) == model).ToArray();
                if (sameModel.Length <= parts.Length || !sameModel.Any(f => f.Path.EndsWith(".mod3", StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!saved && main.NexusCategory != NexusFileCategory.Main && child.NexusCategory != NexusFileCategory.Optional &&
                    (Pieces(sameModel) < 3 || Pieces(parts) > 2 || AutoCompatibility.IsOptionalPackage(main) ||
                     AutoCompatibility.IsRequiredBasePackage(child))) continue;
                matches.Add(main.Id);
            }
            if (matches.Count == 1) result.Add(child.Id, matches[0]);
        }
        // A chain is not a flat choice. Never emit an intermediate package
        // both as a child and as the root of another visible row.
        foreach (var id in result.Values.Distinct(PathRules.Comparer).ToArray()) result.Remove(id);
        return result;
    }

    private static int Pieces(ModFileDescriptor[] files)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return files.Select(f => PathRules.TryGetArmorComponent(f.Path, out _, out var piece) ? piece : null)
            .Distinct(PathRules.Comparer).Count();
    }

    private static bool ValidHash(ModFileDescriptor f)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return f.BlobSha256 is { Length: 64 } digest && digest.All(Uri.IsHexDigit);
    }

    private static string? ArchivePage(ModDescriptor m)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var leaf = ModDisplayNames.StripTransportDigest(m.SourcePath);
        var page = m.NexusModId ?? ReceiptPage(m);
        if (NexusArchiveIdentity.TryParse(leaf, out var source))
        {
            if (page != null && page != source.ModId) return null;
            if (source.FileSlug != null && leaf != m.SourcePath) page = source.ModId;
        }
        if (string.IsNullOrWhiteSpace(page) || !page.All(char.IsAsciiDigit) ||
            (m.FamilyId?.StartsWith("nexus:", StringComparison.Ordinal) == true && m.FamilyId != "nexus:" + page))
            return null;
        return page;
    }

    private static void AttachArmor(List<LogicalModFamily> families, IReadOnlyList<ModDescriptor> mods,
        IReadOnlyList<ModFileDescriptor> files, Dictionary<string,string> parents,
        IReadOnlyDictionary<string, ModDescriptor[]> archived)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var byId = mods.ToDictionary(m => m.Id, PathRules.Comparer);
        var indexed = files.ToLookup(f => f.ModId, PathRules.Comparer);
        foreach (var group in parents.GroupBy(pair => pair.Value, PathRules.Comparer))
        {
            var main = byId[group.Key];
            var options = group.Select(pair => byId[pair.Key]).OrderBy(m => m.DisplayName, PathRules.Comparer)
                .ThenBy(m => m.Id, PathRules.Comparer).ToArray();
            var retained = mods.Where(m => main.FamilyRole == "Main" && m.FamilyId == main.FamilyId &&
                m.Id != main.Id && !m.IsSuperseded && !parents.ContainsKey(m.Id)).OrderBy(m => m.Id, PathRules.Comparer);
            ModDescriptor[] members = [main, ..options, ..retained];
            var conflicts = options.ToDictionary(m => m.Id, m => options.Where(peer => peer.Id != m.Id &&
                indexed[m.Id].Any(a => indexed[peer.Id].Any(b => PathRules.Comparer.Equals(a.Path.Replace('/', '\\'),b.Path.Replace('/', '\\')) &&
                    !PathRules.Comparer.Equals(a.BlobSha256,b.BlobSha256)))).Select(peer => peer.Id).ToArray(), PathRules.Comparer);
            families.Add(new("logical:armor:" + main.Id, main.Name, CleanDisplayName(main.DisplayName), members,
                main.Category, members.SelectMany(m => archived.GetValueOrDefault(m.Id) ?? []).ToArray())
                { ArmorAlternatives = conflicts });
        }
    }

    // Preserve saved links and their history. A full outfit for a different
    // model is never an implied selection when toggling the recorded main.
    private static void ReviewMixedArmor(List<LogicalModFamily> families, IReadOnlyList<ModFileDescriptor> files)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var indexed = files.ToLookup(f => f.ModId, PathRules.Comparer);
        for (var i = 0; i < families.Count; i++)
        {
            var family = families[i];
            if (family.ArmorAlternatives != null || family.Members.Count < 2 ||
                family.Members.Any(m => m.FamilyId?.StartsWith("manual:local-", StringComparison.Ordinal) != true ||
                    m.ChoiceGroup != null) || family.Members.Where(m => m.FamilyRole == "Main").ToArray() is not [var main]) continue;
            var own = indexed[main.Id].Select(ArmorModel).OfType<string>().ToHashSet(PathRules.Comparer);
            if (own.Count == 0 || !family.Members.Any(m => m.FamilyRole == "Optional" &&
                indexed[m.Id].Any(f => f.Path.EndsWith(".mod3", StringComparison.OrdinalIgnoreCase) &&
                    ArmorModel(f) is { } model && !own.Contains(model)))) continue;
            families[i] = family with
            {
                Members = [main, ..family.Members.Where(m => m.Id != main.Id)],
                ArmorAlternatives = new Dictionary<string,string[]>(PathRules.Comparer)
            };
        }
    }

    private static bool ManualTitle(ModDescriptor mod)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return mod.DisplayName.StartsWith("Imported Manual Install ", StringComparison.OrdinalIgnoreCase) ||
        PathRules.Comparer.Equals(mod.DisplayName, "Imported Mod");
    }

    // Only describe what the captured bytes prove. No catalog rename, new ID,
    // dependency or load-order change follows from a content match.
    private static void DescribeImports(List<LogicalModFamily> families, IReadOnlyList<ModDescriptor> mods,
        IReadOnlyList<ModFileDescriptor> files, Dictionary<string,string> parents)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!mods.Any(ManualTitle)) return;
        var sources = mods.Where(m => !m.IsSuperseded && !m.RequiresLayoutReview && !ManualTitle(m) &&
            !m.Id.StartsWith("outfit-", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(m.DisplayName))
            .ToDictionary(m => m.Id, PathRules.Comparer);
        var indexed = files.ToLookup(f => f.ModId, PathRules.Comparer);
        var named = sources.Values.SelectMany(m => indexed[m.Id].GroupBy(ArmorModel).Where(g => g.Key != null)
            .Select(g => (Model:g.Key!, Source:m, Files:g.ToArray()))).ToLookup(x => x.Model, PathRules.Comparer);
        for (var i = 0; i < families.Count; ++i)
        {
            if (families[i].Members is not [var mod] || !ManualTitle(mod)) continue;
            var actual = indexed[mod.Id].ToArray();
            if (actual.Length == 0) continue;
            var models = actual.GroupBy(ArmorModel).Where(g => g.Key != null).ToArray();
            if (models.Length == 0) continue;
            var descriptions = models.OrderBy(g => g.Key, PathRules.Comparer)
                .Select(g => Describe(g.Key!,g.ToArray())).ToArray();
            if (models.Length == 1 && models[0].Count() == actual.Length)
                families[i] = families[i] with { DisplayName = descriptions[0], ImportDetails = descriptions[0] };
            else
                families[i] = families[i] with
                {
                    DisplayName = $"Manual collection · {models.Length} armor sets · {actual.Length} files",
                    ImportDetails = string.Join(" | ", descriptions)
                };
        }

        string Describe(string model, ModFileDescriptor[] actual)
        {
            using var detailTrace = MasterDebugLog.BeginMethod();
            var targets = actual.ToLookup(f => f.Path, PathRules.Comparer);
            if (targets.Count != actual.Length || !actual.All(ValidHash)) return "Unverified · " + model;
            bool Matches(ModFileDescriptor file)
            {
                using var trace = MasterDebugLog.BeginMethod();
                return targets[file.Path].Any(t => PathRules.Comparer.Equals(t.BlobSha256, file.BlobSha256));
            }
            var candidates = named[model].Where(x => x.Files.Length == actual.Length &&
                x.Files.Select(f => f.Path).Distinct(PathRules.Comparer).Count() == actual.Length &&
                x.Files.All(f => targets.Contains(f.Path) && ValidHash(f))).ToArray();
            var exact = candidates.Where(x => x.Files.All(Matches)).ToArray();
            var titles = new List<string>();
            if (exact.Length == 1) titles.Add(exact[0].Source.DisplayName);
            if (exact.Length == 0)
            {
                foreach (var basis in candidates)
                {
                    var different = basis.Files.Where(f => !Matches(f)).Select(f => f.Path).ToHashSet(PathRules.Comparer);
                    if (different.Count == actual.Length) continue;
                    var parts = named[model].Where(x => parents.TryGetValue(x.Source.Id, out var parent) &&
                        parent == basis.Source.Id && x.Files.All(Matches) && x.Files.Any(f => different.Contains(f.Path)))
                        .OrderBy(x => x.Source.DisplayName, PathRules.Comparer).ToArray();
                    if (different.All(path => parts.Count(p => p.Files.Any(f => PathRules.Comparer.Equals(f.Path,path))) == 1))
                        titles.Add(string.Join(" + ", parts.Select(x => x.Source.DisplayName).Prepend(basis.Source.DisplayName)));
                }
            }
            var title = titles.Count == 1 ? titles[0] + " (manual copy)" : "Mixed or unverified outfit";
            return title + " · " + model;
        }
    }

    private static string? ArmorModel(ModFileDescriptor file)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return (file.Path.Replace('/', '\\').StartsWith(@"nativePC\pl\f_equip\", StringComparison.OrdinalIgnoreCase) ||
         file.Path.Replace('/', '\\').StartsWith(@"nativePC\pl\m_equip\", StringComparison.OrdinalIgnoreCase)) &&
        PathRules.TryGetArmorComponent(file.Path, out var model, out _) ? model : null;
    }
}
