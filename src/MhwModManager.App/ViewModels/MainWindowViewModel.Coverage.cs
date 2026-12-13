using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MhwModManager.Core;
using MhwModManager.Storage;
using MhwModManager.Filesystem;

namespace MhwModManager.App.ViewModels;

public sealed partial class MainWindowViewModel
{

    [ObservableProperty] private int outfitDetailsTab;
    [ObservableProperty] private string outfitFeedback=string.Empty;

    [RelayCommand]
    private void ShowOutfitOptions(OutfitRow outfit)
    {
        using var trace = MasterDebugLog.BeginMethod();
        SelectedOutfit=outfit;
        OutfitDetailsTab=outfit.Available==0 ? 1 : 0;
    }

    [RelayCommand]
    private Task ChooseOutfit(ArmorOutfitOption option)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return ChangeOutfit(new(option.ModelId,option.ModId));
    }

    [RelayCommand]
    private Task ClearOutfitChoice(OutfitRow outfit)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return ChangeOutfit(new(outfit.ModelId,null));
    }

    private Task ChangeOutfit(ArmorOutfitSelection selection)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return RunBusy("coverage.choose","Changing armor outfit","Checking the selected outfit and its game files…",false,async ct =>
        {
            OutfitFeedback="Checking this armor's captured outfit…";
            var committed=false;
            var previousPending=s.Database.GetPendingModIds();
            try
            {
            var requestedSource = selection.ModId;
            var armor = SelectedOutfit;
            if (!HasSemanticCoverage || armor?.ModelId != selection.ModelId)
                throw new InvalidOperationException("Select an armor in the current game's Coverage page.");
            if (StagedCount != 0)
                throw new InvalidOperationException("Resolve pending mod changes before choosing an outfit.");
            if (s.ProcessGuard.GetKnownBlockers().Count > 0)
                throw new InvalidOperationException("Close the game before changing an armor outfit.");

            var snapshot = await s.PlannerSnapshots.LoadAsync(ct);
            var stage = snapshot.Mods.ToDictionary(m => m.Id,m => (enabled:m.Enabled,priority:m.Priority),PathRules.Comparer);
            if (selection.ModId is { } provider)
            {
                var family = LogicalModFamilies.Build(snapshot.Mods,snapshot.Files,s.Paths.Game)
                    .SingleOrDefault(f => f.Members.Any(m => m.Id == provider));
                if (family is null) throw new InvalidOperationException("This outfit is no longer available.");
                var row = new ModRowViewModel(family,() => {});
                if (!row.CanStage) throw new InvalidOperationException("This outfit needs layout review.");
                var component=await new ArmorOutfitComponentService(s.Database,s.Blobs,s.Catalog,s.Paths.ModsRoot)
                    .PrepareAsync(snapshot,provider,selection.ModelId,ct);
                selection=selection with { ModId=component.Id };
                stage[component.Id]=(true,component.Priority);
                s.Database.SetPendingModIds(previousPending.Append(component.Id));
            }

            // Only an explicitly selected generated component changes activation.
            // Legacy choices never activate their disabled source on upgrade.
            var sources=await s.Database.GetSettingsByPrefixAsync(ArmorOutfitPreference.ComponentSourcePrefix,ct);
            foreach(var mod in snapshot.Mods.Where(mod=>sources.ContainsKey(ArmorOutfitPreference.ComponentSourcePrefix+mod.Id)))
                if(mod.Id!=selection.ModId && snapshot.Files.Any(file=>file.ModId==mod.Id &&
                    PathRules.TryGetArmorComponent(file.Path,out var model,out _) && PathRules.Comparer.Equals(model,selection.ModelId)))
                    stage[mod.Id]=(false,mod.Priority);

            // Refresh the index after capture, including the membership of this exact armor model.
            snapshot = await s.PlannerSnapshots.LoadAsync(null,selection,ct);
            var metadata = await ArmorOutfitPreference.PrepareAsync(s.Database,selection,snapshot,ct);
            foreach(var mod in snapshot.Mods) stage.TryAdd(mod.Id,(mod.Enabled,mod.Priority));
            var staged = snapshot.Mods.Select(m => m with { Enabled=stage[m.Id].enabled, Priority=stage[m.Id].priority }).ToArray();
            var plan = await Task.Run(() => s.Planner.Build(snapshot with { Mods=staged }),ct);
            if (plan.IsBlocked)
                throw new InvalidOperationException(plan.Conflicts.First(c => c.Blocking).Explanation);
            var dependencies = await GetDependencyBlockersAsync(stage,plan,ct);
            if (dependencies.Length > 0) throw new InvalidOperationException(DescribeDependencyBlockers(dependencies));
            var outside = ArmorOutfitPreference.OutsideArmor(plan,selection.ModelId);
            if (outside.Count > 0)
            {
                var examples = string.Join(Environment.NewLine,outside.Take(6).Select(c => $"{c.Kind}  {c.Path}"));
                var answer = MessageBox.Show($"This change also affects {outside.Count} files outside {armor.Armor}." +
                    Environment.NewLine + examples + Environment.NewLine + "Apply these package changes with the outfit?",
                    "Additional package files",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes)
                {
                    StatusText=OutfitFeedback="Outfit choice cancelled.";
                    return;
                }
            }
            if (metadata.Count > 0 || plan.Changes.Count > 0 || staged.Where((m,i) => m.Enabled != snapshot.Mods[i].Enabled).Any())
            {
                var checkedPlan = plan with { Changes=plan.Changes.Select(change => change.Kind==ChangeKind.Add
                    ? change with { RequireAbsent=true } : change).ToArray() };
                var result = await s.Executor.ApplyWithMetadataAsync(checkedPlan,$"Choose outfit for {armor.Armor}",metadata,stage,ct:ct);
                if (!result.Success) throw result.Exception ?? new InvalidOperationException(result.Message);
                committed=true;
                await ReloadMods(ct);
                await RefreshAnalysis(ct);
                await RefreshActivity(ct);
            }
            await LoadOutfits(ct);
            var unchanged = plan.Changes.Count > 0 && outside.Count == 0 && plan.Changes.All(change =>
                change.Kind == ChangeKind.Replace && change.BeforeBlobSha256 is { Length: 64 } before &&
                string.Equals(before, change.AfterBlobSha256, StringComparison.OrdinalIgnoreCase));
            var refreshed = OutfitRows.FirstOrDefault(r => r.ModelId == armor.ModelId && r.Armor == armor.Armor);
            var preferred = refreshed?.Options.FirstOrDefault(o => o.IsPreferred);
            var confirmed = refreshed is not null && (requestedSource is null
                ? preferred is null
                : preferred?.ModId == requestedSource && preferred.WinningFiles > 0);
            MasterDebugLog.Write("OUTFIT-RESULT",
                $"model={armor.ModelId} committed={committed} confirmed={confirmed} changes={plan.Changes.Count} identical={unchanged} status={refreshed?.Status} preferredFiles={preferred?.WinningFiles}/{preferred?.FileCount}");
            if (!confirmed)
                throw new InvalidOperationException("Could not confirm the outfit after refresh. Check the armor details and History before retrying.");
            StatusText = OutfitFeedback = requestedSource is null ? "Armor uses the normal load order." :
                !committed ? "This outfit is already preferred. No changes were needed." :
                plan.Changes.Count == 0 ? "Preference saved. No game files needed updating." :
                unchanged ? $"Provider changed to {preferred!.DisplayName}. The outfit files have identical contents." :
                "Outfit applied.";
            }
            catch(OperationCanceledException)
            {
                OutfitFeedback=committed ? "Outfit change saved, but refreshing the view was cancelled. Refresh the armor view before another change."
                    : "Outfit operation cancelled. Refresh the armor view to check its current state.";
                throw;
            }
            catch(Exception ex)
            {
                OutfitFeedback=(committed ? "Outfit change saved, but refreshing the view failed. Refresh the armor view before another change. "
                    : "Outfit operation failed. ")+ex.Message;
                throw;
            }
            finally { s.Database.SetPendingModIds(previousPending); }
        });
    }

    private async Task LoadOutfits(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var selected=SelectedOutfit;
        await Coverage.RefreshAsync(HasSemanticCoverage,ct);
        if (selected is not null)
            SelectedOutfit=OutfitRows.FirstOrDefault(r => r.ModelId==selected.ModelId && r.Armor==selected.Armor);
    }
}
