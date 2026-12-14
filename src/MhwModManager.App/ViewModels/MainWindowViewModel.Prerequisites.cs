using System.Windows;
using MhwModManager.Core;

namespace MhwModManager.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private int prerequisiteRevision;
    internal Task PrerequisiteCheck { get; private set; }=Task.CompletedTask;
    internal Func<string,bool>? ConfirmPrerequisites { get; init; }

    private async Task CheckPrerequisitesAsync(int revision)
    {
        using var trace=MasterDebugLog.BeginMethod();
        try
        {
            // Coalesce bulk edits. Never initiate deployment or alter an in-flight operation.
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            if(revision!=prerequisiteRevision||backgroundCts.IsCancellationRequested||busyCts is not null)return;
            await IncludePrerequisitesAsync(names=>revision==prerequisiteRevision&&
                (ConfirmPrerequisites?.Invoke(names) ?? MessageBox.Show("Include these local prerequisites in your pending changes?\n\n"+names+
                    "\n\nSome packages can contain executable code. Include only sources you trust. Apply Mod Changes installs them together.",
                    "Mod prerequisites",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes),
                backgroundCts.Token);
        }
        catch(OperationCanceledException) when(backgroundCts.IsCancellationRequested) { }
        catch(Exception ex)
        {
            MasterDebugLog.Write("PREREQUISITES",$"Selection check failed: {ex}");
            if(revision==prerequisiteRevision&&!backgroundCts.IsCancellationRequested)
                FooterText=StatusText="ERROR: Could not check prerequisites. Review package sources and retry. "+ex.Message;
        }
    }

    internal async Task IncludePrerequisitesAsync(Func<string,bool> confirm,CancellationToken ct)
    {
        using var trace=MasterDebugLog.BeginMethod();
        var requested=Mods.SelectMany(row=>row.StagedChanges()).Where(p=>p.Value.enabled)
            .Select(p=>p.Key).ToArray();
        if(requested.Length==0)return;
        var stage=CaptureStage();
        var rows=Mods.ToArray();
        var enabled=stage.Where(p=>p.Value.enabled).Select(p=>p.Key).ToArray();
        var revision=prerequisiteRevision;
        var additions=await Task.Run(()=>s.Dependencies.FindPrerequisitesAsync(requested,enabled,ct),ct);
        bool Current()
        {
            using var checkTrace=MasterDebugLog.BeginMethod();
            return revision==prerequisiteRevision&&!ct.IsCancellationRequested&&busyCts is null&&
            rows.SequenceEqual(Mods)&&!stage.Except(CaptureStage()).Any();
        }
        if(additions.Length==0||!Current())return;
        var targets=rows.Where(row=>row.MemberCount==1&&row.CanStage&&!row.HasUnavailableSource&&
            additions.Contains(row.Members.Single().Id,PathRules.Comparer)).ToArray();
        if(targets.Length!=additions.Length)
        {
            FooterText=StatusText="Review prerequisite components in the Mods list before applying.";
            return;
        }
        var names=string.Join("\n",targets.Select(row=>row.DisplayName));
        if(!confirm(names)||!Current())return;
        foreach(var row in targets)
        {
            var member=row.Members.Single();
            var choice=(enabled:true,priority:stage[member.Id].priority);
            row.ApplyProfileState(new Dictionary<string,(bool enabled,int priority)>{{member.Id,choice}});
            if(discoveryUserEdits is not null)discoveryUserEdits[member.Id]=choice;
        }
        FooterText=StatusText="Prerequisites staged: "+string.Join(", ",targets.Select(row=>row.DisplayName));
    }
}
