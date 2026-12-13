using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MhwModManager.Core;

namespace MhwModManager.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty] private string rebuildModInfoFeedback=string.Empty;

    [RelayCommand]
    private async Task RebuildModInfo()
    {
        using var trace=MasterDebugLog.BeginMethod();
        await RunBusy("catalog.reindex","Refreshing Mod Info",
            "Re-reading visible source packages without applying game changes…",true,async ct=>
        {
            var visible=ModsView.Cast<ModRowViewModel>().ToArray();
            var preserve=Mods.Where(row=>row.HasStagedChanges).SelectMany(row=>row.Members)
                .Select(mod=>mod.Id).ToHashSet(PathRules.Comparer);
            var hidden=await s.Catalog.ReconcileMissingEmptySourcesAsync(preserve,ct);
            var targets=visible.SelectMany(row=>row.Members)
                .Where(mod=>!mod.RequiresLayoutReview && !hidden.Contains(mod.Id))
                .DistinctBy(mod=>mod.Id,PathRules.Comparer).ToArray();
            if(!GameAdapters.DirectFileAdmission(s.Paths.Game).Allowed)
            {
                StatusText="This game profile supports source review only; deployment indexes were not changed.";
                return;
            }
            var unavailable=await s.Catalog.CaptureForDeploymentAsync(targets,ct);
            await ReloadMods(ct,preserveStagedChanges:true);
            await RefreshAnalysis(ct);
            var held=visible.Count(row=>!row.CanStage);
            StatusText=$"Indexed {targets.Length-unavailable.Count} package(s); {unavailable.Count} unavailable; {hidden.Count} empty removed-source record(s) hidden; {held} row(s) need layout review.";
            if(unavailable.Count>0)
                StatusText+=" Restore or reconnect unavailable sources. "+
                    string.Join("; ",unavailable.Take(3).Select(item=>item.ModName+": "+item.ReasonCode));
        });
        // This outcome belongs on the page where the maintenance command ran.
        // RunBusy's default footer otherwise hides it behind a generic category.
        RebuildModInfoFeedback=FooterText=StatusText;
    }
}
