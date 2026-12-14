using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MhwModManager.Core;

namespace MhwModManager.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty] private PakConflictReview? pakConflict;

    partial void OnPendingReviewRowsChanged(IReadOnlyList<DeploymentReviewRow> value)
    {
        using var trace = MasterDebugLog.BeginMethod();
        PakConflict = value.FirstOrDefault(row => row.PakReview is not null)?.PakReview;
        if (PakConflict is { } conflict)
            MasterDebugLog.Write("deployment.review",
                $"unreal-pak-asset-conflict targets={conflict.TargetCount} pending={PendingPackageCount} writes=0. Stage off a competing package and preview again.");
    }

    [RelayCommand]
    private async Task StageOffPak(PakConflictOption? option)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (busyCts is not null || !HasPendingReview || option is null ||
            PakConflict?.Options.Any(item => ReferenceEquals(item, option)) != true)
        {
            StatusText = "Review expired or busy. Preview the current selection again.";
            return;
        }

        var row = Mods.FirstOrDefault(item => item.ContainsMember(option.ModId));
        if (row is null || !row.CanEditParts || !row.ExpandStage()[option.ModId].enabled)
        {
            StatusText = "This package cannot be changed here. Review its components in Mods.";
            PlanPreviewText = StatusText;
            return;
        }

        row.SetMemberEnabled(option.ModId, false);
        if (row.ExpandStage()[option.ModId].enabled)
        {
            await PreviewApply();
            StatusText = "Other selected components require this package. Stage those off in Mods first.";
            PlanPreviewText = StatusText;
            return;
        }
        await PreviewApply();
    }
}
