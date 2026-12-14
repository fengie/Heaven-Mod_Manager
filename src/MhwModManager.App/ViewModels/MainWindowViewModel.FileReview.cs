using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Storage;

namespace MhwModManager.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void ReviewFiles(PlannerSnapshot snapshot)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var enabled = snapshot.Mods.Where(m => m.Enabled && !m.IsSuperseded).ToDictionary(m => m.Id);
        var rules = ConflictRuleIndex.Create(snapshot.Rules);
        var files = snapshot.Files.Where(f => enabled.ContainsKey(f.ModId)).ToLookup(f =>
            f.FileClass == FileClass.Structural ? AssetBundles.KeyForPath(f.Path) : f.Path, PathRules.Comparer);
        var keys = PendingReviewRows.Where(r => r.Action == "Blocked" && !r.Path.StartsWith('<'))
            .Select(r => PathRules.ClassifyFile(r.Path) == FileClass.Structural ? AssetBundles.KeyForPath(r.Path) : r.Path)
            .Distinct(PathRules.Comparer).Order(PathRules.Comparer).ToArray();
        var choices = new List<PendingOutfit>();
        foreach (var key in keys)
        {
            var group = files[key].ToArray();
            if (group.Length == 0 || group.Any(f => !f.Path.StartsWith(@"nativePC\", StringComparison.OrdinalIgnoreCase) ||
                f.FileClass is FileClass.Plugin or FileClass.Executable ||
                f.BlobSha256 is not {Length:64} || !f.BlobSha256.All(Uri.IsHexDigit)) ||
                rules.FindIncompatible(group.Select(f => f.ModId).ToHashSet(PathRules.Comparer)) != null) continue;
            var paths = group.Select(f => f.Path).Distinct(PathRules.Comparer).Order(PathRules.Comparer).ToArray();
            var options = group.GroupBy(f => f.ModId)
                .Select(g => new { Mod = enabled[g.Key], Files = g.OrderBy(f => f.Path, PathRules.Comparer).ToArray() })
                .Where(p => p.Files.Select(f => f.Path).SequenceEqual(paths, PathRules.Comparer) &&
                    paths.All(path => !snapshot.ExactWinners.TryGetValue(path, out var winner) || winner == p.Mod.Id))
                .OrderByDescending(p => p.Mod.Priority).ThenBy(p => p.Mod.Id, PathRules.Comparer)
                .GroupBy(p => string.Concat(p.Files.Select(f => f.BlobSha256)), StringComparer.OrdinalIgnoreCase)
                .Select(g => new PendingOutfitOption(g.First().Mod.Id, $"{g.First().Mod.DisplayName} · order {g.First().Mod.Priority}" +
                    (g.Count() > 1 ? $" · {g.Count()} identical sources" : ""))).ToArray();
            if (options.Length == 0 || paths.All(snapshot.ExactWinners.ContainsKey)) continue;
            choices.Add(new(key, string.Join(Environment.NewLine, paths), options) { Paths = paths });
        }
        reviewedOutfits = snapshot;
        PendingOutfits = choices.ToArray();
        OutfitReviewResult = $"{choices.Count} conflicting file sets. Only complete sources are offered. " +
            $"{choices.Count(r => r.Options.Length == 1)} filled automatically." +
            (keys.Length > choices.Count ? $" {keys.Length - choices.Count} require separate review." : "");
    }

    private static IEnumerable<MetadataRowChange> FileWinnerEdits(PlannerSnapshot snapshot, PendingOutfit row)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var winner = row.Options.Single(o => ReferenceEquals(o, row.Choice)).Id;
        foreach (var path in row.Paths)
        {
            if (snapshot.ExactWinners.GetValueOrDefault(path) == winner) continue;
            var rule = new ConflictRule(Guid.NewGuid().ToString("N"), RuleKind.ExactWinner, RuleScope.ExactPath,
                null, null, winner, path, "Selected in deployment review", true, DateTimeOffset.UtcNow);
            var normalized = RulesEditorService.ValidateExactWinner(snapshot, rule);
            yield return new MetadataRowChange("conflict_rules", new() { ["id"] = rule.Id }, null, new()
            {
                ["id"] = rule.Id, ["kind"] = rule.Kind.ToString(), ["scope"] = rule.Scope.ToString(),
                ["left_mod_id"] = null, ["right_mod_id"] = null, ["winner_mod_id"] = winner,
                ["path_pattern"] = normalized, ["reason"] = rule.Reason, ["explicit"] = "1",
                ["created_at"] = rule.CreatedUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture)
            });
        }
    }
}
