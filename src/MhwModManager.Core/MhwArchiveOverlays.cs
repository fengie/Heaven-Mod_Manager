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
        foreach (var page in mods.Where(m => !m.IsSuperseded && !m.RequiresLayoutReview &&
                     !m.NeedsRevalidation && m.FamilyRole is null or "Main" or "Optional" && m.ChoiceGroup is null &&
                     !m.Id.StartsWith("outfit-", StringComparison.Ordinal))
                 .GroupBy(ArchivePage))
        {
            if (page.Key is null || page.Count() < 2) continue;
            var bases = page.Where(m => indexed[m.Id].Where(f => f.Path.EndsWith(".mod3", StringComparison.OrdinalIgnoreCase))
                .Select(f => PathRules.TryGetArmorComponent(f.Path, out var model, out var piece) ? model + "/" + piece : null)
                .Where(key => key != null).Distinct().Take(3).Count() == 3).ToArray();
            if (bases.Length != 1 || bases[0].FamilyRole == "Optional" || bases[0].NexusCategory == NexusFileCategory.Optional) continue;
            var main = bases[0];
            var targets = indexed[main.Id].ToLookup(f => f.Path.Replace('/', '\\'), PathRules.Comparer);
            foreach (var child in page)
            {
                if (child.Id == main.Id || child.FamilyRole == "Main" ||
                    (child.FamilyRole == "Optional" && child.FamilyId != main.FamilyId) || child.NexusCategory is not (NexusFileCategory.Unknown or NexusFileCategory.Optional))
                    continue;
                var parts = indexed[child.Id].ToArray();
                if (parts.Length == 0 || parts.Length >= targets.Count ||
                    parts.Select(f => f.Path.Replace('/', '\\')).Distinct(PathRules.Comparer).Count() != parts.Length) continue;
                var valid = true;
                string? model = null;
                foreach (var part in parts)
                {
                    var path = part.Path.Replace('/', '\\');
                    var originals = targets[path];
                    if (!path.StartsWith(@"nativePC\pl\", StringComparison.OrdinalIgnoreCase) ||
                        !(path.StartsWith(@"nativePC\pl\f_equip\", StringComparison.OrdinalIgnoreCase) ||
                          path.StartsWith(@"nativePC\pl\m_equip\", StringComparison.OrdinalIgnoreCase)) ||
                        originals.Count() != 1 || !PathRules.TryGetArmorComponent(path, out var target, out _) ||
                        (model != null && model != target) ||
                        part.FileClass is not (FileClass.Structural or FileClass.Texture or FileClass.GameData) ||
                        !ValidHash(part) || !ValidHash(originals.First()))
                    {
                        valid = false;
                        break;
                    }
                    model = target;
                }
                if (valid) result.Add(child.Id, main.Id);
            }
            // Never strand a saved child or repurpose an unrelated manual group.
            if (main.FamilyRole == "Main" && mods.Any(m => m.Id != main.Id && m.FamilyId == main.FamilyId &&
                !m.IsSuperseded && !result.ContainsKey(m.Id)))
                foreach (var child in page) result.Remove(child.Id);
        }
        return result;
    }

    private static bool ValidHash(ModFileDescriptor f) =>
        f.BlobSha256 is { Length: 64 } digest && digest.All(Uri.IsHexDigit);

    private static string? ArchivePage(ModDescriptor m)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var hint = ReceiptPage(m);
        var page = m.NexusModId ?? hint;
        if (page == null && m.FamilyRole is "Main" or "Optional" &&
            m.FamilyId?.StartsWith("manual:local-", StringComparison.Ordinal) == true)
            return m.FamilyId;
        if (string.IsNullOrWhiteSpace(page) || !page.All(char.IsAsciiDigit) ||
            (!string.IsNullOrWhiteSpace(m.FamilyId) && m.FamilyId != "nexus:" + page &&
             !(m.FamilyId.StartsWith("manual:local-", StringComparison.Ordinal) && m.FamilyRole is "Main" or "Optional"))) return null;
        if (m.NexusModId == null && NexusArchiveIdentity.TryParse(ModDisplayNames.StripTransportDigest(m.SourcePath), out var source) &&
            source.ModId != page) return null;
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
            ModDescriptor[] members = [main, ..options];
            var conflicts = options.ToDictionary(m => m.Id, m => options.Where(peer => peer.Id != m.Id &&
                indexed[m.Id].Any(a => indexed[peer.Id].Any(b => PathRules.Comparer.Equals(a.Path,b.Path) &&
                    !PathRules.Comparer.Equals(a.BlobSha256,b.BlobSha256)))).Select(peer => peer.Id).ToArray(), PathRules.Comparer);
            families.Add(new("logical:armor:" + main.Id, main.Name, CleanDisplayName(main.DisplayName), members,
                main.Category, members.SelectMany(m => archived.GetValueOrDefault(m.Id) ?? []).ToArray())
                { ArmorAlternatives = conflicts });
        }
    }
}
