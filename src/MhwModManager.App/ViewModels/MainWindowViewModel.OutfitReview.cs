using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MhwModManager.Core;
using MhwModManager.Storage;

namespace MhwModManager.App.ViewModels;

public sealed record PendingOutfitOption(string Id, string Label);
public sealed class PendingOutfit(string model, string label, PendingOutfitOption[] options)
{
    public string Model { get; } = model;
    public string Label { get; } = label;
    public PendingOutfitOption[] Options { get; } = options;
    public PendingOutfitOption? Choice { get; set; }
}

public sealed partial class MainWindowViewModel
{
    [ObservableProperty] private bool canReviewOutfits;
    [ObservableProperty] private PendingOutfit[] pendingOutfits = [];
    [ObservableProperty] private string outfitReviewResult = "";
    private PlannerSnapshot? reviewedOutfits;

    partial void OnHasPendingReviewChanged(bool value)
    {
        using var trace = MasterDebugLog.BeginMethod();
        reviewedOutfits = null;
        PendingOutfits = [];
        OutfitReviewResult = "";
        CanReviewOutfits = value && s.Paths.Game.IsMonsterHunterWorld &&
            PendingReviewRows.Any(r => r.Action == "Blocked" && !r.Path.StartsWith('<') &&
                PathRules.TryGetArmorComponent(r.Path, out _, out _));
    }

    private async Task<PlannerSnapshot> ReadOutfitStage(CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var stage = CaptureStage();
        var snapshot = await s.PlannerSnapshots.LoadAsync(stage.Where(p => p.Value.enabled).Select(p => p.Key).ToArray(), ct);
        return snapshot with { Mods = snapshot.Mods.Select(m => stage.TryGetValue(m.Id, out var state)
            ? m with { Enabled = state.enabled, Priority = state.priority } : m).ToArray() };
    }

    [RelayCommand]
    private Task ReviewOutfits()
    {
        using var trace = MasterDebugLog.BeginMethod();
        return RunBusy("outfits.review", "Checking outfit choices", "Matching the staged packages to armor slots…", true, async ct =>
        {
            if (!CanReviewOutfits) return;
            var generation = pendingReviewGeneration;
            var snapshot = await ReadOutfitStage(ct);
            if (generation != pendingReviewGeneration) return;
            var names = OutfitRows.GroupBy(r => r.ModelId).ToDictionary(g => g.Key, g => g.First().Armor, PathRules.Comparer);
            var enabled = snapshot.Mods.Where(m => m.Enabled && !m.IsSuperseded).ToDictionary(m => m.Id);
            var conflicts = PendingReviewRows.Where(r => r.Action == "Blocked" && !r.Path.StartsWith('<'))
                .Select(r => PathRules.TryGetArmorComponent(r.Path, out var model, out var piece) ? (model,piece) : default)
                .Where(p => p.model != null).ToLookup(p => p.model!, p => p.piece);
            var files = snapshot.Files.Where(f => enabled.ContainsKey(f.ModId))
                .Select(f => PathRules.TryGetArmorComponent(f.Path, out var model, out var piece) ? (model,piece,f) : default)
                .Where(p => p.model != null && conflicts.Contains(p.model)).ToLookup(p => p.model!);
            var choices = new List<PendingOutfit>();
            foreach (var group in conflicts.OrderBy(g => g.Key, PathRules.Comparer))
            {
                var pieces = group.ToHashSet(PathRules.Comparer);
                var options = files[group.Key].GroupBy(p => p.f.ModId)
                    .Select(g => new { Mod = enabled[g.Key], Coverage = g.Select(p => p.piece).Distinct().Count(pieces.Contains), Count = g.Count() })
                    .Where(p => p.Coverage > 0).OrderByDescending(p => p.Coverage).ThenByDescending(p => p.Mod.Priority)
                    .ThenBy(p => p.Mod.Id, PathRules.Comparer).ToArray();
                if (options.Length < 2) continue;
                var label = names.TryGetValue(group.Key, out var name) ? $"{name} · {group.Key}" : group.Key;
                choices.Add(new(group.Key, $"{label} · {group.Count()} conflicts",
                    options.Select(p => new PendingOutfitOption(p.Mod.Id,
                        $"{p.Mod.DisplayName} · {p.Coverage}/{pieces.Count} affected parts · {p.Count} files · order {p.Mod.Priority}")).ToArray()));
            }
            reviewedOutfits = snapshot;
            PendingOutfits = choices.ToArray();
            OutfitReviewResult = choices.Count == 0 ? "No competing outfits found. Check the remaining file decisions."
                : $"{choices.Count} outfits. Pick a preferred source for each. Unselected outfits stay unchanged.";
        });
    }

    [RelayCommand]
    private async Task SaveOutfitWinners()
    {
        using var trace = MasterDebugLog.BeginMethod();
        var saved = 0;
        await RunBusy("outfits.save", "Saving outfit preferences", "Checking the staged sources again…", false, async ct =>
        {
            if (!CanReviewOutfits || reviewedOutfits is not { } before) return;
            var generation = pendingReviewGeneration;
            var chosen = PendingOutfits.Where(p => p.Choice != null).Select(p =>
                new ArmorOutfitSelection(p.Model, p.Options.Single(o => ReferenceEquals(o, p.Choice)).Id)).ToArray();
            if (chosen.Length == 0) { OutfitReviewResult = "Choose an outfit first."; return; }
            var current = await ReadOutfitStage(ct);
            if (generation != pendingReviewGeneration ||
                !before.Mods.SequenceEqual(current.Mods) || !before.Files.SequenceEqual(current.Files) ||
                !before.ArmorOutfitChoices.OrderBy(p => p.Key).SequenceEqual(current.ArmorOutfitChoices.OrderBy(p => p.Key)))
                throw new InvalidOperationException("The staged library changed. Preview again before saving outfit choices.");
            var edits = new List<MetadataRowChange>();
            foreach (var choice in chosen)
            {
                if (current.ArmorOutfitChoices.Keys.Any(k => k.StartsWith(choice.ModelId + ":layer:", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException($"Review saved layers for {choice.ModelId} in Outfits before switching its base.");
                var delta = await ArmorOutfitPreference.PrepareAsync(s.Database, choice, current, ct);
                if (delta.Any(edit => edit.Before?["mod_id"] != current.ArmorOutfitChoices.GetValueOrDefault(choice.ModelId)))
                    throw new InvalidOperationException("A saved preference changed. Preview again.");
                edits.AddRange(delta);
            }
            if (edits.Count == 0) { OutfitReviewResult = "These preferences are already saved. Check remaining conflicts."; return; }
            if (generation != pendingReviewGeneration) return;
            // Journal only the explicit preferences. The normal Apply path still owns
            // capture, dependency validation, activation and every game file change.
            var result = await s.Executor.ApplyWithMetadataAsync(
                new DeploymentPlan(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, [], [], []),
                $"Save {edits.Count} outfit preferences", edits, ct:ct);
            if (!result.Success) throw new InvalidOperationException(result.Message, result.Exception);
            saved = edits.Count;
            RequestRuleApply();
        });
        if (saved == 0) return;
        await PreviewApply();
        OutfitReviewResult = $"Saved {saved} outfit preferences. No game files changed. Review before Apply.";
    }
}

