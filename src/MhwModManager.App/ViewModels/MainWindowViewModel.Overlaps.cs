using CommunityToolkit.Mvvm.Input;
using MhwModManager.Automation;
using MhwModManager.Core;

namespace MhwModManager.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private async Task RefreshOverlaps(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ClearSharedFileExplanation();
        var generation = conflictPreviewGeneration;
        var heatmap=await s.Inspector.HeatmapAsync(CaptureStage(),ct);
        ct.ThrowIfCancellationRequested();
        var choicePaths=Conflicts.SelectMany(conflict=>conflict.Paths).ToHashSet(PathRules.Comparer);
        var rows=heatmap.Select(item => BuildOverlapRow(item, choicePaths))
          .OrderByDescending(x=>StringComparer.OrdinalIgnoreCase.Equals(x.Resolution,"Needs choice"))
          .ThenByDescending(x=>x.ProviderCount)
          .ThenBy(x=>x.DisplayName,StringComparer.OrdinalIgnoreCase)
          .ThenBy(x=>x.AssetKey,PathRules.Comparer)
          .ToArray();
        await viewDispatcher.InvokeAsync(()=>
        {
            ct.ThrowIfCancellationRequested();
            if (generation != conflictPreviewGeneration) return;
            var selectedAssetKey = SelectedOverlap?.AssetKey;
            SelectedOverlap = null;
            OverlapRows.ReplaceAll(rows);
            if (selectedAssetKey is not null)
                SelectedOverlap = rows.FirstOrDefault(row => PathRules.Comparer.Equals(row.AssetKey, selectedAssetKey));
            OnPropertyChanged(nameof(OverlapCount));
        });
    }

    internal static AssetOverlapRow BuildOverlapRow(AssetHeatmapRow item, IReadOnlySet<string> choicePaths)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var paths = item.Paths ?? [];
        var count = paths.Count;
        var choice = paths.FirstOrDefault(choicePaths.Contains);
        var primary = choice ?? (count > 0 ? paths[0] : item.AssetKey);
        var needsChoice = choice is not null || (count == 0 && choicePaths.Contains(primary));
        var resolution = needsChoice ? "Needs choice" : item.NeedsChoice ? "Plan blocked"
            : count == 1 ? "Resolved in plan" : "File group";
        var detail = needsChoice ? "Review the competing mods in Needs attention."
            : item.NeedsChoice ? "Check the pending deployment review for the blocker."
            : count == 1 ? "The pending resolver has a winner. This does not mean the file is already deployed."
            : paths.Any(path => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".pak" or ".utoc" or ".ucas")
                ? "The outer files do not establish which mod wins inside the game archives."
                : "Each file can have a different provider.";
        if (count != 1)
        {
            var scope = count == 0 ? $"File list unavailable for {item.ProviderCount} mods" : $"{count} files from {item.ProviderCount} mods";
            detail = $"{scope}. No group winner is established. {detail}";
            if (count > 0)
                detail += needsChoice ? $" Choice: {primary}" : $" Example file: {primary}";
        }
        return new AssetOverlapRow(item.AssetKey, item.DisplayName, item.ProviderCount,
            string.Join("  •  ", item.Providers), resolution, detail, primary) { PathCount = count };
    }

    partial void OnSelectedOverlapChanged(AssetOverlapRow? value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ClearSharedFileExplanation();
    }

    private void ClearSharedFileExplanation()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        SelectedExplanation = null;
        ExplainWhyStatus = SelectedOverlap is null
            ? "Select a shared file, then choose Why This Mod Wins to see the reason."
            : SelectedOverlap.PathCount != 1 ? "Select Why This Mod Wins to see what this group of files shows."
            : "Choose Why This Mod Wins to check the selected file.";
    }

    private ConflictRow? FindSharedFileChoice(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return Conflicts.FirstOrDefault(conflict=>conflict.Paths.Contains(path,PathRules.Comparer));
    }

    [RelayCommand]
    private void ReviewSharedFileChoice(AssetOverlapRow? overlap)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(overlap is null||FindSharedFileChoice(overlap.PrimaryPath) is not { } choice)return;
        SelectedTab=3;
        SelectedConflict=choice;
    }

    [RelayCommand]
    private void ShowOverlaps()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        SelectedTab=6;
    }

    [RelayCommand]
    private async Task ExplainSelectedOverlap()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var selected=SelectedOverlap;
        if(selected is null)
        {
            ExplainWhyStatus="Select a shared file first.";
            return;
        }

        ClearSharedFileExplanation();
        // A per-file score cannot explain a whole bundle or container namespace.
        if (selected.PathCount != 1)
        {
            ExplainWhyStatus = selected.Detail;
            return;
        }
        var generation = conflictPreviewGeneration;
        await RunBusy("analysis.explain-why","Explaining File Choice","Checking the current mod setup and collecting the reason for this file choice…",true,async ct=>
        {
            var explanation=await s.Inspector.ExplainWhyAsync(selected.PrimaryPath,CaptureStage(),ct);
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(SelectedOverlap, selected) || generation != conflictPreviewGeneration)
                return;
            SelectedExplanation=explanation;
            ExplainWhyStatus=explanation is null
                ?"No enabled mod currently supplies this file."
                :explanation.Blocking
                    ?FindSharedFileChoice(explanation.Path) is not null
                        ?"Review the competing mods in Needs attention."
                        :"Check the pending deployment review for the blocker."
                    :explanation.AppliedMatchesPlan
                        ?"Recorded applied provider and digest match the pending plan."
                        :"Your pending setup differs from the files currently installed. Check Needs attention for any unresolved choices.";
        });
    }
}
