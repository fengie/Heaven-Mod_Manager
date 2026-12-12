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

    public async Task<string?> RefreshAsync(bool hasSemanticCoverage,CancellationToken ct=default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"semanticCoverage={hasSemanticCoverage}");
        if(!hasSemanticCoverage)
        {
            await dispatcher.InvokeAsync(Rows.Clear);
            return "This generic game profile has file-level coverage through Mods and Overlaps. Add a rich game adapter to define semantic outfit/asset slots.";
        }

        var coverage=await reads.GetOutfitCoverageAsync(ct);
        var options=await reads.GetArmorOptionsAsync(ct);
        var rows=coverage.Select(x=>new OutfitRow(
            x.Armor,
            x.ModelId,
            options[x.ModelId].Count(),
            x.WinningPieces,
            !options[x.ModelId].Any()?"Unmodded":string.IsNullOrWhiteSpace(x.WinningPieces)?"Available / off":"Active",
            x.PreviewPath,
            string.Join(", ",options[x.ModelId].Select(o=>o.DisplayName))) { Options=options[x.ModelId].ToArray() }).ToArray();
        await dispatcher.InvokeAsync(()=>
        {
            var sameInventory=Rows.Count==rows.Length && Rows.Zip(rows)
                .All(pair=>pair.First.ModelId==pair.Second.ModelId && pair.First.Armor==pair.Second.Armor);
            if (sameInventory)
                for (var i=0;i<rows.Length;i++) Rows[i].RefreshFrom(rows[i]);
            else Rows.ReplaceAll(rows);
        });
        return null;
    }
}
