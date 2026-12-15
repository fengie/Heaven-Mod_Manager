using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MhwModManager.Automation;
using MhwModManager.Core;

namespace MhwModManager.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public sealed partial class AddonCandidate(ModDescriptor package) : ObservableObject
    {
        public ModDescriptor Package { get; } = package;
        [ObservableProperty] private bool included;
    }


    [RelayCommand]
    private async Task UnlinkManualAddon(ModPartRowViewModel? part)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (part == null || busyCts != null) return;
        var group = Mods.FirstOrDefault(r => r.Parts.Contains(part));
        if (group == null) return;
        if (System.Windows.MessageBox.Show(
            $"Separate '{part.Label}' from '{group.DisplayName}'?\n\nOnly its manual link and generated overlay rules are removed. Pending selections stay staged. Review any remaining conflicts before Apply.",
            "Separate add-on", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question,
            System.Windows.MessageBoxResult.No) != System.Windows.MessageBoxResult.Yes) return;
        await SeparateCheckedAddonAsync(part);
    }

    internal async Task SeparateCheckedAddonAsync(ModPartRowViewModel part)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var member = Mods.FirstOrDefault(r => r.Parts.Contains(part))?.Members.SingleOrDefault(m => m.Id == part.MemberId);
        if (busyCts != null || member?.FamilyId?.StartsWith("manual:", StringComparison.OrdinalIgnoreCase) != true ||
            member.FamilyRole is not ("Optional" or "Component")) return;
        var staged = CaptureStage();
        await RunBusy("family.manual-separate", "Separating add-on", part.Label, false, async ct =>
        {
            var current = (await s.Database.GetModsAsync(ct)).SingleOrDefault(m => m.Id == member.Id);
            if (current?.FamilyId != member.FamilyId || current.FamilyRole != member.FamilyRole)
                throw new InvalidOperationException("This relationship changed. Refresh the library and review it again.");
            await s.Database.SeparateLogicalMemberAsync(member.Id, ct);
            await ReloadMods(ct);
            suppressChanged = true;
            try { foreach (var row in Mods) row.ApplyProfileState(staged); }
            finally { suppressChanged = false; Changed(); }
            await RefreshAnalysis(ct);
            StatusText = $"Separated {part.Label}. Review remaining conflicts before Apply.";
            RequestRuleApply();
        });
    }

    private static bool IsIndependentPackage(ModDescriptor mod)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return string.IsNullOrEmpty(mod.FamilyId) ||
            (mod.FamilyRole == null && mod.FamilyId.StartsWith("manual:split:", StringComparison.OrdinalIgnoreCase));
    }

    private ConflictRow? familyConflict;
    private long familyGeneration;
    [ObservableProperty] private ModDescriptor[] familyMainOptions = [];
    [ObservableProperty] private ModDescriptor? familyMain;
    [ObservableProperty] private AddonCandidate[] addonCandidates = [];
    [ObservableProperty] private string familyPickerMessage = "";

    partial void OnSelectedConflictChanged(ConflictRow? value)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!ReferenceEquals(familyConflict, value)) CancelFamilyPicker();
    }

    [RelayCommand]
    private void CancelFamilyPicker()
    {
        using var trace = MasterDebugLog.BeginMethod();
        familyConflict = null;
        FamilyMain = null;
        FamilyMainOptions = [];
        AddonCandidates = [];
        FamilyPickerMessage = "";
    }

    [RelayCommand]
    private void BeginChainConflictFamily(ConflictOptionRow? option)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (busyCts != null || SelectedConflict is not { } conflict ||
            option == null || !conflict.Options.Any(o => ReferenceEquals(o, option))) return;
        CancelFamilyPicker();
        familyConflict = conflict;
        familyGeneration = pendingReviewGeneration;
        var ids = option.MemberIds.ToHashSet(PathRules.Comparer);
        FamilyMainOptions = Mods.SelectMany(r => r.Members).Where(m => ids.Contains(m.Id) &&
            (IsIndependentPackage(m) || (m.FamilyRole == "Main" &&
             m.FamilyId?.StartsWith("manual:", StringComparison.OrdinalIgnoreCase) == true))).ToArray();
        if (FamilyMainOptions.Length == 1) FamilyMain = FamilyMainOptions[0];
        else FamilyPickerMessage = FamilyMainOptions.Length == 0
            ? "This package already belongs to a group. Review its existing relationship first."
            : "Select the main source package first.";
    }

    partial void OnFamilyMainChanged(ModDescriptor? value)
    {
        using var trace = MasterDebugLog.BeginMethod();
        AddonCandidates = [];
        if (value == null || familyConflict == null) return;
        var ids = familyConflict.Options.SelectMany(o => o.MemberIds).ToHashSet(PathRules.Comparer);
        ids.Remove(value.Id);
        AddonCandidates = Mods.SelectMany(r => r.Members)
            .Where(m => ids.Contains(m.Id) && IsIndependentPackage(m))
            .OrderBy(m => m.Priority).ThenBy(m => m.Id, PathRules.Comparer)
            .Select(m => new AddonCandidate(m)).ToArray();
        FamilyPickerMessage = AddonCandidates.Length == 0
            ? "No independent packages available. Separate incorrect links first."
            : "Check only add-ons for this main. Unchecked packages stay independent. Checked packages overlay in the order shown." +
              (ids.Count > AddonCandidates.Length ? " Existing links are protected." : "");
    }

    [RelayCommand]
    private async Task SaveFamilyLinks()
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (busyCts != null || familyConflict is not { } conflict || FamilyMain is not { } main ||
            !FamilyMainOptions.Any(o => ReferenceEquals(main, o))) return;
        var children = AddonCandidates.Where(o => o.Included).Select(o => o.Package).ToArray();
        if (children.Length == 0) { FamilyPickerMessage = "Check at least one add-on or cancel."; return; }
        var chosen = children.Prepend(main).ToArray();
        var staged = CaptureStage();
        await RunBusy("family.selective", "Saving Mod Relationship", "Checking selected add-ons…", false, async ct =>
        {
            var current = (await s.Database.GetModsAsync(ct)).ToDictionary(m => m.Id, PathRules.Comparer);
            if (!ReferenceEquals(conflict, SelectedConflict) || !ReferenceEquals(familyConflict, conflict) ||
                !ReferenceEquals(main, FamilyMain) || familyGeneration != pendingReviewGeneration ||
                !Conflicts.Any(r => ReferenceEquals(r, conflict)) ||
                !children.SequenceEqual(AddonCandidates.Where(o => o.Included).Select(o => o.Package)) ||
                chosen.Any(m => !current.TryGetValue(m.Id, out var fresh) ||
                    fresh.FamilyId != m.FamilyId || fresh.FamilyRole != m.FamilyRole ||
                    fresh.ChoiceGroup != m.ChoiceGroup || fresh.SourcePath != m.SourcePath ||
                    fresh.Priority != m.Priority || fresh.IsSuperseded || fresh.RequiresLayoutReview))
            {
                FamilyPickerMessage = StatusText = "The conflict or package changed. Reopen the conflict and check the selected packages.";
                return;
            }
            var groups = children.Select(m => (IReadOnlyList<string>)new[] { m.Id }).ToArray();
            var family = await s.Database.ChainManualFamilyAsync(main.Id, [main.Id], groups,
                main.FamilyDisplayName ?? main.DisplayName, refuseExistingPairRules: true, ct: ct);
            CancelFamilyPicker();
            await ReloadMods(ct);
            suppressChanged = true;
            try { foreach (var row in Mods) row.ApplyProfileState(staged); }
            finally { suppressChanged = false; Changed(); }
            await RefreshAnalysis(ct);
            StatusText = $"Linked {children.Length} add-on(s) to {main.DisplayName}. Review remaining conflicts before Apply.";
            RequestRuleApply();
            await s.Timeline.RecordAsync("family.selective", AutomationSeverity.Info, StatusText,
                new { conflict.BundleKey, family, main.Id, groups }, ct);
        });
    }
}
