using System.Windows.Threading;
using MhwModManager.Core;
using MhwModManager.Storage;

namespace MhwModManager.App.ViewModels;

public sealed class CoveragePageViewModel
{
    private readonly PresentationReadRepository reads;
    private readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;

    public CoveragePageViewModel(PresentationReadRepository reads)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        this.reads=reads;
    }

    public ObservableRangeCollection<OutfitRow> Rows{get;}=[];

    internal static string OutfitStatus(ArmorOutfitOption[] options)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (options.Length == 0) return "Unmodded";
        var preferred = Array.FindIndex(options, o => o.IsPreferred);
        var active = options.Count(o => o.WinningFiles > 0);
        if (preferred >= 0 && options[preferred].WinningFiles == 0) return "Pick inactive";
        if (active == 0) return "Available / off";
        if(preferred>=0 && options.Any(o=>o.IsLayer) &&
            options.Where(o=>o.IsLayer).All(o=>o.WinningFiles==o.FileCount) &&
            options.Where(o=>o.IsLayer || o.IsPreferred).Sum(o=>o.WinningFiles)==options[preferred].FileCount &&
            options.All(o=>o.WinningFiles==0 || o.IsPreferred || o.IsLayer)) return "Layered";
        if (active > 1) return "Mixed";
        if (preferred < 0) return "Load order";
        if (options[preferred].WinningFiles < options[preferred].FileCount) return "Partial";
        return $"Preferred #{preferred + 1}";
    }

    public async Task RefreshAsync(bool hasSemanticCoverage,CancellationToken ct=default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"semanticCoverage={hasSemanticCoverage}");
        if(!hasSemanticCoverage)
        {
            await dispatcher.InvokeAsync(Rows.Clear);
            return;
        }

        var options=await reads.GetArmorOptionsAsync(ct);
        var coverage=await reads.GetOutfitCoverageAsync(options,ct);
        var rows = coverage.Select(x =>
        {
            // Keep each button in the same position when the winning file count changes.
            var choices = options[x.ModelId].OrderBy(o => o.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(o => o.ModId, StringComparer.Ordinal)
                .Select((o,index)=>o with { SourceNumber=index+1 }).ToArray();
            return new OutfitRow(x.Armor, x.ModelId, choices.Count(o=>o.CopyOf is null || o.WinningFiles>0 || o.IsLayer || o.IsPreferred), x.WinningPieces,
                OutfitStatus(choices), x.PreviewPath, x.Providers) { Options = choices };
        }).ToArray();
        await dispatcher.InvokeAsync(()=>
        {
            var sameInventory=Rows.Count==rows.Length && Rows.Zip(rows)
                .All(pair=>pair.First.ModelId==pair.Second.ModelId && pair.First.Armor==pair.Second.Armor);
            if (sameInventory)
                for (var i=0;i<rows.Length;i++) Rows[i].RefreshFrom(rows[i]);
            else Rows.ReplaceAll(rows);
        });
    }
}
