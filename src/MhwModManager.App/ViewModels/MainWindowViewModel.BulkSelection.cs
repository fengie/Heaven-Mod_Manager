using System.Collections;
using CommunityToolkit.Mvvm.Input;
using MhwModManager.Core;

namespace MhwModManager.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private bool suppressBulkSelectionNotifications;

    public bool HasPendingDeployment
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return HasStagedChanges || RulesNeedApply;
        }
    }

    public int BulkSelectedCount
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return Mods.Count(row => row.BulkSelected && row.CanStage);
        }
    }

    public bool HasBulkSelection
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return BulkSelectedCount > 0;
        }
    }

    private int selectedCollections;
    private int selectedReadOnly;

    public bool HasLibrarySelection
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            return HasBulkSelection || selectedCollections + selectedReadOnly > 0;
        }
    }

    private int PendingPackageCount
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            return Mods.Where(row => row.HasStagedChanges).Sum(row => row.StagedChanges().Count());
        }
    }

    public string BulkSelectionSummary
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            var bulk = BulkSelectedCount;
            var selected = bulk + selectedCollections + selectedReadOnly;
            var pending = PendingPackageCount;
            var summary = $"{selected} selected";
            if (selectedCollections > 0) summary += selectedCollections == 1 ? " · 1 collection. Choose parts in details" : $" · {selectedCollections} collections. Choose parts in details";
            if (selectedReadOnly > 0) summary += $" · {selectedReadOnly} read-only";
            if (bulk > 0 && bulk != selected) summary += $" · {bulk} eligible for bulk changes";
            if (pending > 0) summary += pending == 1 ? " · 1 package pending" : $" · {pending} packages pending";
            return summary;
        }
    }

    private void NotifyBulkSelection()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (suppressBulkSelectionNotifications) return;
        OnPropertyChanged(nameof(BulkSelectedCount));
        OnPropertyChanged(nameof(HasBulkSelection));
        OnPropertyChanged(nameof(HasLibrarySelection));
        OnPropertyChanged(nameof(BulkSelectionSummary));
    }

    internal void ReplaceBulkSelection(IList selection)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var visible = ModsView.Cast<ModRowViewModel>().ToHashSet();
        // Inspection is allowed even when activation requires a specific part or a review.
        selectedCollections = selection.OfType<ModRowViewModel>()
            .Count(row => visible.Contains(row) && !row.CanStage && row.CanEditParts);
        selectedReadOnly = selection.OfType<ModRowViewModel>()
            .Count(row => visible.Contains(row) && !row.CanEditParts)
            + selection.OfType<MhwModManager.Filesystem.ExternalLibraryReference>().Count();
        var targets = selection.OfType<ModRowViewModel>().Where(row => row.CanStage && visible.Contains(row)).ToHashSet();
        suppressBulkSelectionNotifications = true;
        try { foreach (var row in Mods) row.BulkSelected = targets.Contains(row); }
        finally { suppressBulkSelectionNotifications = false; NotifyBulkSelection(); }
    }

    internal void ReportSelectionLimits(IEnumerable<ModRowViewModel> visible)
    {
        using var trace=MasterDebugLog.BeginMethod();
        var held=visible.Where(row=>!row.CanStage).ToArray();
        var applications=held.Count(row=>row.IsManagerDistribution);
        held=held.Where(row=>!row.IsManagerDistribution).ToArray();
        var review=held.Count(row=>!row.CanEditParts);
        StatusText=$"Selected {BulkSelectedCount} eligible mod(s)." +
            (applications>0?$" Skipped {applications} Manager application(s).":"") +
            (review>0?$" {review} need layout review. Inspect Existing Mod Layouts before enabling.":"") +
            (held.Length>review?$" {held.Length-review} require individual choices in Details.":"");
    }

    [RelayCommand]
    private void SelectAllVisible()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var targets = ModsView.Cast<ModRowViewModel>().Where(row => row.CanStage).ToArray();
        suppressBulkSelectionNotifications = true;
        try { foreach (var row in targets) row.BulkSelected = true; }
        finally { suppressBulkSelectionNotifications = false; NotifyBulkSelection(); }
        ReportSelectionLimits(ModsView.Cast<ModRowViewModel>());
    }

    [RelayCommand]
    private void ClearBulkSelection()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        suppressBulkSelectionNotifications = true;
        selectedCollections = selectedReadOnly = 0;
        try { foreach (var row in Mods) row.BulkSelected = false; }
        finally { suppressBulkSelectionNotifications = false; NotifyBulkSelection(); }
        StatusText = "Cleared bulk selection. No game files changed.";
    }

    [RelayCommand]
    private async Task EnableSelected(IList? selection)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (selection is not null) ReplaceBulkSelection(selection);
        var bulk = Mods.Count(row => row.BulkSelected && row.CanStage && !row.IsManagerDistribution) > 1;
        StageSelected(true);
        if (!bulk || !HasPendingDeployment || busyCts != null) return;
        var origin = SelectedTab;
        await PreviewApply();
        if (HasPendingReview && pendingIoStoreReview is null &&
            !PendingReviewRows.Any(row => row.Action is "Blocked" or "Dependency blocker" or "Source capture blocked"))
        {
            // The implicit check only needs to interrupt staging for a decision.
            InvalidatePendingReview();
            if (SelectedTab == 0) SelectedTab = origin;
            return;
        }
        if (CanReviewOutfits) await ReviewOutfits();
    }

    [RelayCommand]
    private Task DisableSelected(IList? selection)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (selection is not null) ReplaceBulkSelection(selection);
        StageSelected(false);
        return Task.CompletedTask;
    }

    private void StageSelected(bool enabled)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var targets = Mods.Where(row => row.BulkSelected && row.CanStage && (!enabled || !row.IsManagerDistribution)).ToArray();
        if (targets.Length == 0)
        {
            StatusText = selectedCollections > 0
                ? "Choose individual parts in the selected collection’s details."
                : "Select one or more managed mod rows first.";
            return;
        }
        if (busyCts is not null)
        {
            StatusText = "Finish the current operation before staging selected mods.";
            return;
        }

        // Selection identifies targets, never authorizes live writes. Batch UI
        // updates while preserving every other pending choice.
        suppressChanged = true;
        try { foreach (var row in targets) row.StagedEnabled = enabled; }
        finally { suppressChanged = false; Changed(); }
        StatusText = HasPendingDeployment
            ? $"Staged {targets.Length} selected mod(s) {(enabled ? "on" : "off")}. {PendingPackageCount} package(s) pending. Apply Mod Changes commits the setup."
            : "Selected mods already match the requested activation. No game files changed.";
    }
}
