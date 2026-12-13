using System.Text.RegularExpressions;

namespace MhwModManager.Core;

public static partial class LogicalModFamilies
{
    // Imported folders carry the archive digest after a sometimes clipped title.
    // A filename is only a grouping hint. Never populate provider IDs from it.
    private static string? ReceiptPage(ModDescriptor mod)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (string.IsNullOrWhiteSpace(mod.SourcePath)) return null;
        var leaf = mod.SourcePath.Replace('\\', '/').TrimEnd('/').Split('/')[^1];
        var match = TextureReceipt().Match(leaf);
        if (!match.Success) return null;
        var stem = leaf[..^65];
        if (match.Groups["time"].Length != 10 && stem.Length != 48) return null;
        if (!NexusArchiveIdentity.TryParse(stem, out var hint) || hint.ModId != match.Groups["page"].Value)
            return null;
        return string.IsNullOrWhiteSpace(mod.NexusModId) || mod.NexusModId == hint.ModId ? hint.ModId : null;
    }

    [GeneratedRegex(@"-(?<page>[1-9]\d{1,6})-(?:\d{1,8}-){1,6}(?<time>(?:1[5-9]|2\d)\d{2,8})-[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex TextureReceipt();

    private static Dictionary<string, string> TextureParents(IReadOnlyList<ModDescriptor> mods, IReadOnlyList<ModFileDescriptor> files)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var parents = new Dictionary<string, string>(PathRules.Comparer);
        var byMod = files.ToLookup(f => f.ModId, PathRules.Comparer);
        foreach (var page in mods.Where(m => !m.IsSuperseded).GroupBy(ReceiptPage))
        {
            if (page.Key is null) continue;
            var models = page.Where(m => byMod[m.Id].Any(f =>
                (f.Path.Replace('/', '\\').StartsWith(@"nativePC\pl\f_equip\", StringComparison.OrdinalIgnoreCase) ||
                 f.Path.Replace('/', '\\').StartsWith(@"nativePC\pl\m_equip\", StringComparison.OrdinalIgnoreCase)) &&
                f.Path.EndsWith(".mod3", StringComparison.OrdinalIgnoreCase))).ToArray();
            var bases = models.Where(m => !StringComparer.OrdinalIgnoreCase.Equals(m.FamilyRole, "Optional")).ToArray();
            if (bases.Length != 1) continue;
            var main = bases[0];
            if (main.RequiresLayoutReview || main.FamilyRole is not (null or "Main") || main.ChoiceGroup is not null ||
                (!string.IsNullOrWhiteSpace(main.FamilyId) && !(main.FamilyId.StartsWith("manual:local-", StringComparison.Ordinal) &&
                main.FamilyRole == "Main"))) continue;

            var textures = byMod[main.Id].Where(f => f.FileClass == FileClass.Texture)
                .ToLookup(f => f.Path.Replace('/', '\\'), PathRules.Comparer);
            foreach (var child in page)
            {
                if (child.RequiresLayoutReview || !string.IsNullOrWhiteSpace(child.FamilyId) ||
                    child.NexusCategory is not (NexusFileCategory.Unknown or NexusFileCategory.Optional) ||
                    child.ChoiceGroup is not null || !string.IsNullOrWhiteSpace(child.FamilyRole) ||
                    !Tokenize(child.DisplayName.Replace('-', ' ')).Any(TextureWords.Contains)) continue;
                var changed = false;
                var covered = true;
                foreach (var file in byMod[child.Id])
                {
                    var matches = textures[file.Path.Replace('/', '\\')].Take(2).ToArray();
                    if (file.FileClass != FileClass.Texture || matches.Length != 1 ||
                        string.IsNullOrWhiteSpace(file.BlobSha256) || string.IsNullOrWhiteSpace(matches[0].BlobSha256))
                    {
                        covered = false;
                        break;
                    }
                    changed |= !StringComparer.OrdinalIgnoreCase.Equals(file.BlobSha256, matches[0].BlobSha256);
                }
                if (covered && changed) parents.Add(child.Id, main.Id);
            }
        }
        return parents;
    }

    private static void AttachTextures(List<LogicalModFamily> families, ILookup<string, ModDescriptor> overlays,
        IReadOnlyDictionary<string, ModDescriptor[]> archivedBySuccessor)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // Group only in the presentation projection. A family toggle must keep the
        // original texture unless the user explicitly picked the replacement.
        for (var i = families.Count - 1; i >= 0; i--)
        {
            var family = families[i];
            var options = family.Members.SelectMany(m => overlays[m.Id]).ToArray();
            if (options.Length == 0) continue;
            var main = family.Members.First(m => overlays.Contains(m.Id));
            if (options.Length != 1 || family.Members.Any(m => m.Id != main.Id &&
                (string.IsNullOrWhiteSpace(main.FamilyId) || m.FamilyId != main.FamilyId)))
            {
                foreach (var option in options)
                    families.Add(CreateFamily("single:" + option.Id, [option], archivedBySuccessor.GetValueOrDefault(option.Id)));
                continue;
            }
            var overlay = options[0] with { ChoiceGroup = "original or optional texture", PreferredChoiceId = null };
            families[i] = family with
            {
                Name = main.Name,
                InferredTextureId = overlay.Id,
                DisplayName = main.FamilyDisplayName ?? CleanDisplayName(main.DisplayName),
                Members = [main, .. family.Members.Where(m => m.Id != main.Id), overlay],
                ArchivedMembers = [.. family.SupersededMembers, .. archivedBySuccessor.GetValueOrDefault(overlay.Id) ?? []]
            };
        }
    }
}
