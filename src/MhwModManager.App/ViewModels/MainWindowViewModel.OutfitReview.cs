using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MhwModManager.Core;
using MhwModManager.Storage;

namespace MhwModManager.App.ViewModels;

public sealed record PendingOutfitOption(string Id, string Label);
public sealed partial class PendingOutfit(string model, string label, PendingOutfitOption[] options) : ObservableObject
{
    public string[] Paths { get; init; } = [];
    public string Model { get; } = model;
    public string Label { get; } = label;
    public PendingOutfitOption[] Options { get; } = options;
    [ObservableProperty] private PendingOutfitOption? choice;
    [ObservableProperty] private string suggestion = "";
}

public sealed partial class MainWindowViewModel
{
    [ObservableProperty] private bool canReviewOutfits;
    [ObservableProperty] private bool hasFileDecisions;
    [ObservableProperty] private PendingOutfit[] pendingOutfits = [];
    [ObservableProperty] private string outfitReviewResult = "";
    [ObservableProperty] private bool reviewingFiles;
    [ObservableProperty] private string reviewLabel = "Choose outfit winners";
    [ObservableProperty] private PendingOutfit? activeDecision;
    [ObservableProperty] private string decisionProgress = "";
    [ObservableProperty] private string decisionSummary = "";
    [ObservableProperty] private bool canGoBack;
    [ObservableProperty] private bool decisionsComplete;
    private int decisionIndex;

    private static string OutfitPayload(PlannerSnapshot snapshot, string id, IEnumerable<ModFileDescriptor> members)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var files = members.OrderBy(f => f.Path, PathRules.Comparer).ToArray();
        // Content equivalence is scoped to this model. An explicit path rule
        // depends on provider identity even when bytes happen to match.
        if (files.Any(f => f.BlobSha256 is not { Length: 64 } || !f.BlobSha256.All(Uri.IsHexDigit) ||
            snapshot.ExactWinners.ContainsKey(f.Path))) return "provider:" + id;
        return "files:" + string.Join("\n", files.Select(f => f.Path + "\0" + f.BlobSha256));
    }

    partial void OnPendingOutfitsChanged(PendingOutfit[] value)
    {
        using var trace = MasterDebugLog.BeginMethod();
        // A sole complete payload is a draft, never an implicit saved rule.
        foreach (var row in value.Where(r => r.Options.Length == 1)) row.Choice = row.Options[0];
        ShowDecision(0);
    }

    private void ShowDecision(int index)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var questions = PendingOutfits.Where(r => r.Options.Length > 1).ToArray();
        decisionIndex = index;
        CanGoBack = index > 0;
        ActiveDecision = questions.ElementAtOrDefault(index);
        DecisionsComplete = PendingOutfits.Length > 0 && ActiveDecision == null && PendingOutfits.All(p => p.Choice != null);
        DecisionProgress = ActiveDecision != null
            ? $"{(ReviewingFiles ? "File conflict" : "Outfit conflict")} {index + 1} of {questions.Length} · Choose which mod wins"
            : DecisionsComplete ? "Review your choices" : "";
        DecisionSummary = DecisionsComplete
            ? string.Join(Environment.NewLine, PendingOutfits.Select(r => $"{r.Label} → {r.Choice!.Label}"))
            : "";
    }

    [RelayCommand]
    private void ChooseProvider(PendingOutfitOption? option)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (busyCts != null || !HasPendingReview || reviewedOutfits == null || option == null ||
            ActiveDecision is not { } row || !row.Options.Any(o => ReferenceEquals(o, option))) return;
        row.Choice = option;
        ShowDecision(decisionIndex + 1);
    }

    [RelayCommand]
    private void PreviousDecision()
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (busyCts == null && CanGoBack) ShowDecision(decisionIndex - 1);
    }

    [RelayCommand]
    private void NextDecision()
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (busyCts == null && ActiveDecision?.Choice != null) ShowDecision(decisionIndex + 1);
    }


    private PlannerSnapshot? reviewedOutfits;

    partial void OnHasPendingReviewChanged(bool value)
    {
        using var trace = MasterDebugLog.BeginMethod();
        reviewedOutfits = null;
        PendingOutfits = [];
        OutfitReviewResult = "";
        HasFileDecisions = value && s.Paths.Game.IsMonsterHunterWorld && Conflicts.Count > 0 &&
            PendingReviewRows.Any(r => r.Action == "Blocked" && !r.Path.StartsWith('<'));
        var armor = value && s.Paths.Game.IsMonsterHunterWorld &&
            PendingReviewRows.Any(r => r.Action == "Blocked" && !r.Path.StartsWith('<') &&
                PathRules.TryGetArmorComponent(r.Path, out _, out _));
        ReviewingFiles = !armor && HasFileDecisions;
        CanReviewOutfits = armor || ReviewingFiles;
        ReviewLabel = ReviewingFiles ? "Choose file winners" : "Choose outfit winners";
    }

    // Undo reverses a committed operation. Uncommitted edits belong to the user.
    [RelayCommand]
    private async Task UndoKeepingStage()
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!Mods.Any(row => row.HasStagedChanges))
        {
            await Undo();
            return;
        }
        await RunBusy("deployment.undo", "Undo Last Change", "Restoring the previous setup and keeping pending choices…", false, async ct =>
        {
            var result = await s.Executor.UndoLastAsync(ct);
            if (!result.Success) throw new InvalidOperationException($"{result.Message} Rollback completed: {result.RollbackCompleted}.", result.Exception);
            InvalidatePendingReview();
            await ReloadMods(ct, preserveStagedChanges:true);
            await RefreshAnalysis(ct);
            await RefreshActivity(ct);
            StatusText = result.Message;
        });
    }

    [RelayCommand]
    private void ReviewFileDecisions()
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!HasFileDecisions || busyCts != null || Conflicts.Count == 0) return;
        SelectedConflict = Conflicts.FirstOrDefault(c => !PathRules.TryGetArmorComponent(c.Path, out _, out _)) ?? Conflicts[0];
        SelectedTab = 3;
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
    private async Task ReviewOutfits()
    {
        using var trace = MasterDebugLog.BeginMethod();
        await RunBusy("outfits.review", "Checking conflicts", "Matching staged sources…", true, async ct =>
        {
            if (!CanReviewOutfits) return;
            var generation = pendingReviewGeneration;
            var snapshot = await ReadOutfitStage(ct);
            if (generation != pendingReviewGeneration) return;
            if (ReviewingFiles) { ReviewFiles(snapshot); return; }
            var names = OutfitRows.GroupBy(r => r.ModelId).ToDictionary(g => g.Key, g => g.First().Armor, PathRules.Comparer);
            if (names.Count == 0)
            {
                foreach (var item in await s.PresentationReads.GetOutfitCoverageAsync(ct))
                    names.TryAdd(item.ModelId, item.Armor);
                if (generation != pendingReviewGeneration) return;
            }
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
                var saved = snapshot.ArmorOutfitChoices.GetValueOrDefault(group.Key);
                var options = files[group.Key].GroupBy(p => p.f.ModId)
                    .Select(g => new { Mod = enabled[g.Key], Coverage = g.Select(p => p.piece).Distinct().Count(pieces.Contains),
                        Count = g.Count(), Payload = OutfitPayload(snapshot, g.Key, g.Select(p => p.f)) })
                    .Where(p => p.Coverage > 0).OrderByDescending(p => p.Coverage).ThenByDescending(p => p.Mod.Priority)
                    .ThenBy(p => p.Mod.Id, PathRules.Comparer)
                    .GroupBy(p => p.Payload, StringComparer.OrdinalIgnoreCase)
                    .Select(g => (Source: g.FirstOrDefault(p => p.Mod.Id == saved) ?? g.First(), Copies: g.Count())).ToArray();
                if (options.Length < 2) continue;
                var label = names.TryGetValue(group.Key, out var name) ? $"{name} · {group.Key}" : group.Key;
                choices.Add(new(group.Key, $"{label} · {group.Count()} conflicts",
                    options.Select((option,i) =>
                    {
                        var p = option.Source;
                        return new PendingOutfitOption(p.Mod.Id,
                            $"{i + 1}. {(saved == p.Mod.Id ? "Preferred · " : "")}{p.Mod.DisplayName} · {p.Coverage}/{pieces.Count} affected parts · {p.Count} files · order {p.Mod.Priority}" +
                            (option.Copies > 1 ? $" · {option.Copies} identical sources" : ""));
                    }).ToArray()));
            }
            reviewedOutfits = snapshot;
            PendingOutfits = choices.ToArray();
            OutfitReviewResult = choices.Count == 0 ? "No competing outfits found. Check the remaining file decisions."
                : $"{choices.Count} outfits have conflicting files. Other overlaps follow your rules and load order.";
        });
        if (CanReviewOutfits && !ReviewingFiles && PendingOutfits.Length > 0) await SuggestOutfitWinners();
    }

    private async Task SuggestOutfitWinners()
    {
        using var trace = MasterDebugLog.BeginMethod();
        await RunBusy("outfits.suggest", "Comparing choices", "Testing load order against staged files…", true, async ct =>
        {
            if (!CanReviewOutfits || reviewedOutfits is not { } snapshot) return;
            var rows = PendingOutfits.Where(row => row.Choice == null &&
                !snapshot.ArmorOutfitChoices.ContainsKey(row.Model)).ToArray();
            if (rows.Length == 0) return;
            // One planner pass per rank across all models. A suggestion is only a draft.
            // Never treat an early guard or a mixed bundle as a resolved outfit.
            var manual = PendingOutfits.Where(r => r.Choice != null).ToDictionary(r => r.Model, r => r.Choice!.Id);
            var proposed = await Task.Run(() =>
            {
                var suggestions = new Dictionary<PendingOutfit, PendingOutfitOption>();
                var picks = new Dictionary<string, string>(snapshot.ArmorOutfitChoices, PathRules.Comparer);
                foreach (var (model, id) in manual) picks[model] = id;
                for (var rank = 0; rank < Math.Min(10, rows.Max(r => r.Options.Length)); rank++)
                {
                    ct.ThrowIfCancellationRequested();
                    var trying = rows.Where(r => !suggestions.ContainsKey(r) && rank < r.Options.Length).ToArray();
                    if (trying.Length == 0) break;
                    foreach (var row in trying) picks[row.Model] = row.Options[rank].Id;
                    var plan = s.Planner.Build(snapshot with { ArmorOutfitChoices = picks });
                    var blocks = plan.Conflicts.Where(c => c.Blocking).ToArray();
                    if (blocks.Any(b => b.Path.StartsWith('<') || b.ReasonCode == "outfit-file-rule")) break;
                    foreach (var row in trying)
                    {
                        if (blocks.Any(c => PathRules.TryGetArmorComponent(c.Path, out var model, out _) && model == row.Model))
                            picks.Remove(row.Model);
                        else suggestions.Add(row, row.Options[rank]);
                    }
                }
                return suggestions;
            }, ct);
            if (!ReferenceEquals(snapshot, reviewedOutfits)) return;
            foreach (var (row, option) in proposed)
                row.Suggestion = $"Suggested by coverage and load order · {option.Label}";
        });
    }

    [RelayCommand]
    private async Task SaveOutfitWinners()
    {
        using var trace = MasterDebugLog.BeginMethod();
        var saved = 0;
        var kind = ReviewingFiles ? "file rules" : "outfit preferences";
        await RunBusy("outfits.save", "Saving preferences", "Checking the staged sources again…", false, async ct =>
        {
            if (!CanReviewOutfits || reviewedOutfits is not { } before) return;
            var generation = pendingReviewGeneration;
            if (!DecisionsComplete) { OutfitReviewResult = "Choose a source for each conflict first."; return; }
            var selected = PendingOutfits.Where(p => p.Choice != null).ToArray();
            var chosen = selected.Where(p => p.Paths.Length == 0).Select(p =>
                new ArmorOutfitSelection(p.Model, p.Options.Single(o => ReferenceEquals(o, p.Choice)).Id)).ToArray();
            if (selected.Length == 0) { OutfitReviewResult = "Choose a source first."; return; }
            var current = await ReadOutfitStage(ct);
            if (generation != pendingReviewGeneration ||
                !before.Rules.SequenceEqual(current.Rules) || !before.Mods.SequenceEqual(current.Mods) || !before.Files.SequenceEqual(current.Files) ||
                !before.ArmorOutfitChoices.OrderBy(p => p.Key).SequenceEqual(current.ArmorOutfitChoices.OrderBy(p => p.Key)))
                throw new InvalidOperationException("The staged library changed. Preview again before saving choices.");
            var edits = new List<MetadataRowChange>();
            foreach (var row in selected.Where(p => p.Paths.Length > 0))
                edits.AddRange(FileWinnerEdits(current, row));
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
                $"Save {edits.Count} {kind}", edits, ct:ct);
            if (!result.Success) throw new InvalidOperationException(result.Message, result.Exception);
            saved = edits.Count;
            RequestRuleApply();
        });
        if (saved == 0) return;
        await PreviewApply();
        if (CanReviewOutfits) await ReviewOutfits();
        OutfitReviewResult = $"Saved {saved} {kind}. No game files changed. " +
            (CanReviewOutfits ? OutfitReviewResult : "Check the preview before Apply.");
    }
}
