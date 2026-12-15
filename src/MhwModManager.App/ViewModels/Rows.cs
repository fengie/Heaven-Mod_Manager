using CommunityToolkit.Mvvm.ComponentModel;
using MhwModManager.Automation;
using MhwModManager.Core;

namespace MhwModManager.App.ViewModels;

public sealed record ModFamilySuggestionRow(string ParentId,string ChildId,string ParentName,int Score,string Evidence)
{
    public string Title
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return $"Possible add-on to {ParentName} (review required)";
        }
    }
}

public partial class ModPartRowViewModel:ObservableObject
{
    private readonly Action<string,bool> changed;
    public string MemberId{get;}
    public string Label{get;}
    public string Role{get;}
    public string Source{get;}
    public string? NexusLabel{get;}
    [ObservableProperty]private bool enabled;
    private bool suppress;

    public ModPartRowViewModel(ModDescriptor mod,string label,bool initial,Action<string,bool> onChanged)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        MemberId=mod.Id;Label=label;Role=DescribeRole(mod);Source=mod.SourcePath;changed=onChanged;enabled=initial;
        NexusLabel=!string.IsNullOrWhiteSpace(mod.NexusModId)?$"Nexus {mod.NexusModId} • {mod.NexusCategory}":null;
    }
    partial void OnEnabledChanged(bool value){if(!suppress)changed(MemberId,value);}
    public void SetSilently(bool value){
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        suppress=true;try{Enabled=value;}finally{suppress=false;}}

    private static string DescribeRole(ModDescriptor mod)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!string.IsNullOrWhiteSpace(mod.ChoiceGroup)) return "Choose one: " + mod.ChoiceGroup;
        if (mod.FamilyId?.StartsWith("authored:", StringComparison.Ordinal) == true && mod.FamilyRole is { } role) return role;
        if(StringComparer.OrdinalIgnoreCase.Equals(mod.FamilyRole,"Main"))return "Main (manual)";
        if(StringComparer.OrdinalIgnoreCase.Equals(mod.FamilyRole,"Optional"))return "Optional (manual)";
        if(StringComparer.OrdinalIgnoreCase.Equals(mod.FamilyRole,"Component"))return "Component (manual)";
        if(AutoCompatibility.IsRequiredBasePackage(mod))return "Main";
        if(mod.NexusCategory==NexusFileCategory.Main)return "Main";
        if(mod.NexusCategory==NexusFileCategory.Update)return "Update";
        if(mod.NexusCategory==NexusFileCategory.Optional)return "Optional";
        var n=mod.DisplayName.ToLowerInvariant();
        if(n.Contains("hotfix",StringComparison.Ordinal))return "Hotfix";
        if(n.Contains("fix",StringComparison.Ordinal))return "Fix";
        if(n.Contains("patch",StringComparison.Ordinal))return "Patch";
        if(AutoCompatibility.IsOptionalPackage(mod))return "Optional";
        if(AutoCompatibility.TryGetPackageVersion(mod,out var version))return $"Revision {string.Join(".",version)}";
        if(n.Contains("texture",StringComparison.Ordinal)||n.Contains("skin",StringComparison.Ordinal))return "Texture";
        return "Component";
    }
}

public partial class ModRowViewModel:ObservableObject
{
    private readonly Action _changed;
    private readonly Action<string,(bool enabled,int priority)>? userEdited;
    private readonly Dictionary<string,(bool enabled,int priority)> _appliedMembers;
    private readonly Dictionary<string,(bool enabled,int priority)> _stagedMembers;
    private bool _updatingSummary;
    private readonly Action? bulkSelectionChanged;

    [ObservableProperty]private bool bulkSelected;
    [ObservableProperty]private bool isFavorite;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayCategory))]
    private string? customCategory;

    public string LibraryPreferenceKey { get; }
    public bool HasIndexedCnsContent { get; init; }
    public IReadOnlyList<string> Frameworks { get; init; } = [];
    public string FrameworkSummary
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            return Frameworks.Count == 0 ? "" : " · " + string.Join(", ", Frameworks);
        }
    }
    public string DisplayCategory
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CustomCategory ?? (HasIndexedCnsContent ? AutoCategoryService.CnsCategoryName : Category) ?? "Uncategorized";
        }
    }

    partial void OnBulkSelectedChanged(bool value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (value && !CanStage) { BulkSelected = false; return; }
        bulkSelectionChanged?.Invoke();
    }

    public string Id{get;}
    public string Name{get;}
    private readonly string packageTitle;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    [NotifyPropertyChangedFor(nameof(FamilyHint))]
    private NestedReviewInventory? nestedReview;

    public string DisplayName
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            return NestedReview is { } review
                ? $"Collection · {review.Tracked.Length} tracked · {packageTitle}" : packageTitle;
        }
    }
    public DateTimeOffset? ImportedAt { get; }
    public long? IndexedSizeBytes { get; init; }
    public string IndexedSizeText
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return IndexedSizeBytes switch
            {
                null => "—",
                >= 1_073_741_824 => $"{IndexedSizeBytes.Value / 1_073_741_824d:0.##} GiB",
                >= 1_048_576 => $"{IndexedSizeBytes.Value / 1_048_576d:0.##} MiB",
                >= 1024 => $"{IndexedSizeBytes.Value / 1024d:0.##} KiB",
                var bytes => $"{bytes:N0} B"
            };
        }
    }
    public bool HasUnavailableSource { get; init; }
    public string SourcePath{get;}
    public string SourceSummary{get;}
    public string SourceName{get;}
    public string IdentityHint{get;}
    public string? Category{get;}
    public IReadOnlyList<ModDescriptor> Members{get;}
    private readonly IReadOnlyList<ModDescriptor> _compositionMembers;
    private readonly IReadOnlyDictionary<string,string[]>? armorAlternatives;
    private readonly string? authoredBaseId;
    public IReadOnlyList<ModDescriptor> ArchivedMembers{get;}
    public ObservableRangeCollection<ModPartRowViewModel> Parts{get;}=[];
    public ObservableRangeCollection<ModFamilySuggestionRow> SuggestedParents{get;}=[];
    public bool HasSuggestedParents
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return SuggestedParents.Count>0;
        }
    }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FamilyHint))]
    private string? sourceContext;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FamilyHint))]
    private string? cnsInventoryHint;

    public string FamilyHint
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            if (IsManagerDistribution) return "Manager application · keep outside the mod library";
            var hint = HasUnavailableSource ? "Source unavailable · restore the source folder or reconnect its drive" :
                !CanEditParts ? "Needs layout review" :
                armorAlternatives != null && armorAlternatives.Count < Members.Count - 1 ? "Review manual links · stage unrelated parts separately" :
                parameterHint is not null ? parameterHint :
                addonLabels is not null ? $"{MemberCount} options · Edit individually in Components and add-ons" : HasSuggestedParents
                ? $"Review {SuggestedParents.Count} possible parent relationship(s)"
                : IdentityHint;
            if (!HasUnavailableSource && NestedReview is { } nested)
                hint = nested.Items.Length == 0 ? $"Needs layout review · {nested.OtherFiles} other files"
                    : $"{nested.Items.Length} sets for review · {nested.OtherFiles} other files";
            if (CnsInventoryHint is not null)
                hint = hint == "Single package" ? CnsInventoryHint : $"{CnsInventoryHint} · {hint}";
            if (string.IsNullOrWhiteSpace(SourceContext)) return hint;
            return hint == "Single package" ? SourceContext : $"{SourceContext} · {hint}";
        }
    }

    public static void DisambiguateSources(IEnumerable<ModRowViewModel> rows)
    {
        using var trace = MasterDebugLog.BeginMethod();
        foreach (var group in rows.Where(row => !row.IsComposite)
            .GroupBy(row => row.DisplayName, PathRules.Comparer).Where(group => group.Skip(1).Any()))
        {
            var sources = group.Select(row => (Row: row, Parts: row.SourcePath.Split(['\\', '/'],
                StringSplitOptions.RemoveEmptyEntries).Select(ModDisplayNames.StripTransportDigest).ToArray())).ToArray();
            var maxDepth = sources.Max(item => item.Parts.Length);
            for (var depth = 1; depth <= maxDepth && sources.Any(item => item.Row.SourceContext is null); depth++)
            {
                var suffixes = sources.Where(item => item.Parts.Length >= depth)
                    .ToLookup(item => string.Join(" / ", item.Parts[^depth..]), PathRules.Comparer);
                foreach (var unique in suffixes.Where(label => label.Count() == 1))
                {
                    var (row, parts) = unique.Single();
                    if (row.SourceContext is not null || PathRules.Comparer.Equals(unique.Key, row.DisplayName)) continue;
                    // Use the shortest unique source suffix without repeating the displayed title.
                    row.SourceContext = depth > 1 && PathRules.Comparer.Equals(parts[^1], row.DisplayName)
                        ? string.Join(" / ", parts[^depth..^1]) : unique.Key;
                }
            }
        }
    }
    public ObservableRangeCollection<string> GalleryPaths{get;}=[];
    [ObservableProperty]private bool isPreviewGalleryExpanded;
    private readonly IReadOnlyDictionary<string,string>? addonLabels;
    private readonly string? parameterHint;
    public bool IsManagerDistribution { get; }
    public bool CanStage
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            return addonLabels is null && parameterHint is null && CanEditParts;
        }
    }
    public bool CanEditParts
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return (!IsManagerDistribution || AppliedEnabled) && Members.All(member => !member.RequiresLayoutReview);
        }
    }
    public int MemberCount=>Members.Count;
    public int ArchivedCount=>ArchivedMembers.Count;
    public bool IsComposite=>MemberCount>1;
    public int Priority=>_stagedMembers.Count==0?0:_stagedMembers.Values.Max(x=>x.priority);
    public bool AppliedEnabled=>_appliedMembers.Values.Any(x=>x.enabled);
    public int AppliedEnabledMembers=>_appliedMembers.Values.Count(x=>x.enabled);
    public bool HasStagedChanges=>_stagedMembers.Any(x=>!_appliedMembers.TryGetValue(x.Key,out var old)||old!=x.Value);
    public int StagedEnabledMembers=>_stagedMembers.Values.Count(x=>x.enabled);
    public bool WillEnable=>HasStagedChanges&&StagedEnabledMembers>AppliedEnabledMembers;
    public bool WillDisable=>HasStagedChanges&&StagedEnabledMembers<AppliedEnabledMembers;
    public string PendingStateLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return !HasStagedChanges?string.Empty:WillEnable?"Pending enable":WillDisable?"Pending disable":"Pending changes";
        }
    }
    private readonly string? importDetails;
    public string PartsLabel
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            var baseLabel=IsComposite?$"{MemberCount} parts • {BuildPartsLabel()}":importDetails ?? "Single package";
            return ArchivedCount>0?$"{baseLabel} • {ArchivedCount} older revision(s) archived":baseLabel;
        }
    }
    public string StateLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            if (IsManagerDistribution && !AppliedEnabled) return "Application";
            if (!CanEditParts) return "Needs layout review";
            return AppliedEnabledMembers switch
            {
                0 => "Disabled",
                var count when count == MemberCount => "Enabled",
                var count => $"Partially enabled {count}/{MemberCount}"
            };
        }
    }

    [ObservableProperty]private bool? stagedEnabled;
    [ObservableProperty]private EffectiveModState effectiveState=EffectiveModState.Disabled;
    [ObservableProperty]private string effectiveReason="Not analyzed yet.";
    [ObservableProperty]private int winningFiles;
    [ObservableProperty]private int shadowedFiles;
    [ObservableProperty]private string? issueBadge;
    [ObservableProperty]private string? issueReason;
    [ObservableProperty]private int issueScore;
    [ObservableProperty]private string? thumbnailPath;
    [ObservableProperty]private string? updateBadge;
    public bool HasVisuals=>GalleryPaths.Count>0||!string.IsNullOrWhiteSpace(ThumbnailPath);
    public bool HasUpdate=>!string.IsNullOrWhiteSpace(UpdateBadge);
    public bool HasIssue=>!string.IsNullOrWhiteSpace(IssueBadge);
    public string EffectLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            if (IsManagerDistribution) return StagedEnabled == true ? "Turn off Manager application" : "Excluded from staging";
            if (HasUnavailableSource) return "Source unavailable";
            return EffectiveState switch
            {
                EffectiveModState.FullyEffective=>"Working",
                EffectiveModState.PartiallyOverridden=>$"Partly overridden • {ShadowedFiles} file(s)",
                EffectiveModState.FullySuperseded=>"Not currently used",
                EffectiveModState.NeedsChoice=>"Needs your choice",
                EffectiveModState.NeedsRevalidation=>"Needs a check",
                EffectiveModState.PlanBlocked=>"Plan blocked",
                _=>"Disabled"
            };
        }
    }

    public void SetSuggestedParents(IEnumerable<ModFamilySuggestionRow> suggestions)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        SuggestedParents.ReplaceAll(suggestions);
        OnPropertyChanged(nameof(HasSuggestedParents));
        OnPropertyChanged(nameof(FamilyHint));
    }

    public ModRowViewModel(LogicalModFamily family,Action changed,
        IReadOnlyDictionary<string,(bool enabled,int priority)>? pending = null, Action<string,(bool enabled,int priority)>? userEdited = null,
        Action? bulkSelectionChanged = null)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        IsManagerDistribution = family.IsManagerDistribution;
        Id=family.Id;Name=family.Name;packageTitle=family.DisplayName;Category=family.Category;Members=family.Members;ArchivedMembers=family.SupersededMembers;
        // A texture match affects presentation only. It cannot introduce or
        // satisfy a required dependency, even when the texture is already on.
        addonLabels = family.AddonLabels;
        armorAlternatives = family.ArmorAlternatives;
        importDetails = family.ImportDetails;
        if (armorAlternatives is not null) authoredBaseId = Members[0].Id;
        // Individual material patches have independent PAK file identities.
        // Ordinary directory-based families keep their existing bulk behavior.
        if(Members.Count>1 && Members.Count(m=>m.FamilyRole=="Main")==1 &&
            Members.Where(m=>m.FamilyRole=="Optional").All(MhwModManager.Filesystem.WuchangLayout.IsMaterialPatch) &&
            Members.All(m=>m.FamilyId==Members[0].FamilyId && m.FamilyId?.StartsWith("authored:",StringComparison.Ordinal)==true &&
                m.ChoiceGroup is null && m.FamilyRole is "Main" or "Optional"))
            authoredBaseId=Members.Single(m=>m.FamilyRole=="Main").Id;
        // A parameter family has no base switch. Its independent choices must
        // not be reduced to a single checkbox that only stages the extras.
        IEnumerable<ModDescriptor> displayOrder = Members;
        if (Members.Count > 1 && Members.All(m => m.FamilyId?.StartsWith("authored:", StringComparison.Ordinal) == true &&
            m.AuthoredPartLabel is not null && (m.FamilyRole == "Option" && !string.IsNullOrWhiteSpace(m.ChoiceGroup) ||
            m.FamilyRole == "Optional" && m.ChoiceGroup is null)))
        {
            var groups = Members.Where(m => m.ChoiceGroup is not null).GroupBy(m => m.ChoiceGroup, StringComparer.Ordinal).ToArray();
            if (groups.Length > 1)
            {
                var extras = Members.Where(m => m.ChoiceGroup is null).ToArray();
                var suffix = extras.Length switch { 0 => "", 1 => " + 1 extra", _ => $" + {extras.Length} extras" };
                parameterHint = $"{Members.Count - extras.Length} options in {groups.Length} groups{suffix} · Choose in Components and add-ons";
                displayOrder = groups.SelectMany(group => group).Concat(extras);
            }
        }
        _compositionMembers = addonLabels is not null || armorAlternatives is not null ? [] : family.InferredTextureId is null ? Members
            : Members.Where(m => !PathRules.Comparer.Equals(m.Id, family.InferredTextureId)).ToArray();
        ImportedAt=Members.Max(member=>member.ImportedAt);
        LibraryPreferenceKey=string.Concat(Members.Select(member=>member.Id).Order(PathRules.Comparer)
            .Select(id=>id.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)+":"+id));
        SourcePath=family.Members.Count==1?family.Members[0].SourcePath:string.Empty;
        SourceSummary=family.Members.Count==1?family.Members[0].SourcePath:$"{family.Members.Count} source packages";
        SourceName=family.Members.Count==1?ModDisplayNames.StripTransportDigest(System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(SourcePath))):$"{family.Members.Count} source packages";
        if(string.IsNullOrWhiteSpace(SourceName))SourceName=DisplayName;
        var identity=SourceName;
        if(StringComparer.OrdinalIgnoreCase.Equals(identity,DisplayName))identity="Single package";
        else if(identity.StartsWith(DisplayName,StringComparison.OrdinalIgnoreCase))
        {
            var suffix=identity[DisplayName.Length..].Trim(' ','-',':','|','_','–','—');
            if(!string.IsNullOrWhiteSpace(suffix))identity=suffix;
        }
        if (family.Members is [{ RequiresLayoutReview: true }] &&
            System.IO.Path.GetDirectoryName(SourcePath) is { Length: > 0 } parent)
            SourceName = System.IO.Path.Combine(System.IO.Path.GetFileName(parent), SourceName);
        // The visible source label already strips receipt hashes; parse only the
        // untouched original package name and present its source ID as a hint.
        if(!IsComposite && NexusArchiveIdentity.TryParse(family.Members[0].Name,out var sourceIdentity))
            identity=$"Possible Nexus {sourceIdentity.ModId} • unverified source";
        IdentityHint=IsComposite?PartsLabel:identity;
        _appliedMembers=family.Members.ToDictionary(x=>x.Id,x=>(x.Enabled,x.Priority),StringComparer.OrdinalIgnoreCase);
        _stagedMembers=new(_appliedMembers,StringComparer.OrdinalIgnoreCase);_changed=changed;this.userEdited=userEdited;
        this.bulkSelectionChanged=bulkSelectionChanged;
        if (pending is not null && CanEditParts)
            foreach (var member in Members)
                if (pending.TryGetValue(member.Id, out var stage)) _stagedMembers[member.Id] = stage;
        EnsureRequiredCompositionMembers();
        ThumbnailPath=family.Members.Select(m=>m.PreviewPath).FirstOrDefault(p=>!string.IsNullOrWhiteSpace(p)&&System.IO.File.Exists(p));
        foreach(var member in displayOrder)
        {
            var label = addonLabels?[member.Id] ?? member.AuthoredPartLabel ?? PartName(member.DisplayName);
            if (armorAlternatives is not null)
                label = member.Id == authoredBaseId ? "Main" : armorAlternatives.ContainsKey(member.Id)
                    ? "Sub-mod · " + label : "Review manual link · " + label;
            Parts.Add(new ModPartRowViewModel(member,label,_stagedMembers[member.Id].enabled,OnPartChanged));
        }
        SetSummaryFromMembers();
    }

    partial void OnStagedEnabledChanged(bool? value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(_updatingSummary)return;
        if (!CanStage) { SetSummaryFromMembers(); return; }
        var before = userEdited is null ? null : new Dictionary<string,(bool enabled,int priority)>(_stagedMembers,PathRules.Comparer);
        if(value.HasValue)
        {
            var choices = Members.Where(member=>!string.IsNullOrWhiteSpace(member.ChoiceGroup))
                .GroupBy(member=>member.ChoiceGroup!,StringComparer.Ordinal)
                .Select(group =>
                {
                    var chosen = group.Where(member=>_stagedMembers[member.Id].enabled).ToArray();
                    return chosen.Length == 1 ? chosen[0].Id : group.FirstOrDefault(member=>member.Id==member.PreferredChoiceId)?.Id;
                }).Where(id=>id is not null).ToHashSet(StringComparer.Ordinal);
            foreach(var member in Members)
            {
                var current = _stagedMembers[member.Id];
                if (armorAlternatives is not null && member.Id != authoredBaseId && !armorAlternatives.ContainsKey(member.Id)) continue;
                if(value.Value && authoredBaseId is not null && member.Id!=authoredBaseId)continue;
                _stagedMembers[member.Id]=(value.Value && (member.ChoiceGroup is null || choices.Contains(member.Id)),current.priority);
            }
        }
        EnsureRequiredCompositionMembers();
        SetSummaryFromMembers();_changed();ReportUserChanges(before);
    }

    public IEnumerable<KeyValuePair<string,(bool enabled,int priority)>> StagedChanges()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return _stagedMembers.Where(pair => _appliedMembers[pair.Key] != pair.Value);
    }

    public IReadOnlyDictionary<string,(bool enabled,int priority)> ExpandStage()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return _stagedMembers;
    }
    public IReadOnlyList<ModDescriptor> StagedMemberDescriptors()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return Members.Where(m=>_stagedMembers.TryGetValue(m.Id,out var state)&&state.enabled).Select(m=>m with{Enabled=true,Priority=_stagedMembers[m.Id].priority}).ToArray();
    }

    public void SetMemberEnabled(string memberId,bool enabled)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!CanEditParts || !_stagedMembers.TryGetValue(memberId,out var current)) return;
        var before = userEdited is null ? null : new Dictionary<string,(bool enabled,int priority)>(_stagedMembers,PathRules.Comparer);
        var member = Members.First(item => StringComparer.OrdinalIgnoreCase.Equals(item.Id,memberId));
        if (enabled && !string.IsNullOrWhiteSpace(member.ChoiceGroup))
            foreach (var peer in Members.Where(item => item.Id != member.Id && item.ChoiceGroup == member.ChoiceGroup))
                _stagedMembers[peer.Id] = (false, _stagedMembers[peer.Id].priority);
        if (armorAlternatives is not null && authoredBaseId is not null)
        {
            if (enabled && armorAlternatives.TryGetValue(memberId, out var competing))
            {
                _stagedMembers[authoredBaseId] = (true, _stagedMembers[authoredBaseId].priority);
                foreach (var id in competing) _stagedMembers[id] = (false, _stagedMembers[id].priority);
            }
            if (!enabled && memberId == authoredBaseId)
                foreach (var id in armorAlternatives.Keys) _stagedMembers[id] = (false, _stagedMembers[id].priority);
        }
        _stagedMembers[memberId]=(enabled,current.priority);
        EnsureRequiredCompositionMembers();
        SetSummaryFromMembers();
        _changed();ReportUserChanges(before);
    }
    private void ReportUserChanges(Dictionary<string,(bool enabled,int priority)>? before)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod();
        if (before is null || userEdited is null) return;
        foreach(var state in _stagedMembers)
            if(before[state.Key]!=state.Value) userEdited(state.Key,state.Value);
    }

    public bool ContainsMember(string memberId)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return _stagedMembers.ContainsKey(memberId);
    }

    public void ApplyProfileState(IReadOnlyDictionary<string,(bool enabled,int priority)> state)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!CanEditParts) return;
        foreach(var member in Members)_stagedMembers[member.Id]=state.TryGetValue(member.Id,out var value)?value:(false,member.Priority);
        EnsureRequiredCompositionMembers();
        SetSummaryFromMembers();_changed();
    }
    public void CommitApplied(IReadOnlyDictionary<string,(bool enabled,int priority)> committed)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        foreach(var member in Members)
            if(committed.TryGetValue(member.Id,out var state)) _appliedMembers[member.Id]=state;
        RaiseStateChanged();
    }

    public void DiscardStaged()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        _stagedMembers.Clear();
        foreach(var item in _appliedMembers)_stagedMembers[item.Key]=item.Value;
        EnsureRequiredCompositionMembers();
        SetSummaryFromMembers();
        _changed();
    }

    public void SetEffective(EffectiveModSummary summary)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        EffectiveState=summary.State;EffectiveReason=summary.Reason;WinningFiles=summary.WinningFiles;ShadowedFiles=summary.ShadowedFiles;OnPropertyChanged(nameof(EffectLabel));
    }

    public void SetIssue(string? badge,int score,string? reason)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        IssueBadge=badge;IssueScore=score;IssueReason=reason;OnPropertyChanged(nameof(HasIssue));
    }

    public void SetVisuals(IEnumerable<string> paths)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var items=paths.Where(System.IO.File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToArray();
        GalleryPaths.ReplaceAll(items);
        if(items.Length>0)ThumbnailPath=items[0];
        OnPropertyChanged(nameof(HasVisuals));
    }

    public void SetUpdateBadge(string? text)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        UpdateBadge=text;OnPropertyChanged(nameof(HasUpdate));
    }

    private void OnPartChanged(string id,bool enabled){
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(!CanEditParts) { SyncParts(); return; }
        SetMemberEnabled(id,enabled);
    }

    private void EnsureRequiredCompositionMembers()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(!_compositionMembers.Any(m=>_stagedMembers[m.Id].enabled))return;

        foreach(var member in _compositionMembers.Where(AutoCompatibility.IsRequiredBasePackage))
        {
            if(!_stagedMembers.TryGetValue(member.Id,out var state)||state.enabled)continue;
            _stagedMembers[member.Id]=(true,state.priority);
        }

        var activeMembers=_compositionMembers
            .Where(member=>_stagedMembers.TryGetValue(member.Id,out var state)&&state.enabled)
            .ToArray();
        foreach(var active in activeMembers)
        {
            var legacy=AutoCompatibility.FindRequiredRetainedLegacyGeneration(_compositionMembers,active);
            if(legacy is null||!_stagedMembers.TryGetValue(legacy.Id,out var state)||state.enabled)continue;
            _stagedMembers[legacy.Id]=(true,state.priority);
        }
    }

    private void SyncParts(){
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        foreach(var part in Parts)if(_stagedMembers.TryGetValue(part.MemberId,out var state))part.SetSilently(state.enabled);}
    private void SetSummaryFromMembers(){
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        _updatingSummary=true;try{var enabled=StagedEnabledMembers;StagedEnabled=enabled==0?false:
            authoredBaseId is not null && _stagedMembers[authoredBaseId].enabled ? true :
            enabled==MemberCount?true:null;}finally{_updatingSummary=false;}SyncParts();RaiseStateChanged();}
    private void RaiseStateChanged(){
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        OnPropertyChanged(nameof(Priority));OnPropertyChanged(nameof(AppliedEnabled));OnPropertyChanged(nameof(AppliedEnabledMembers));OnPropertyChanged(nameof(HasStagedChanges));OnPropertyChanged(nameof(StagedEnabledMembers));OnPropertyChanged(nameof(WillEnable));OnPropertyChanged(nameof(WillDisable));OnPropertyChanged(nameof(PendingStateLabel));OnPropertyChanged(nameof(StateLabel));OnPropertyChanged(nameof(PartsLabel));}
    private string BuildPartsLabel()
    {
        using var trace = MasterDebugLog.BeginMethod();
        var labels=Members.Select(m=>addonLabels?[m.Id] ?? PartName(m.DisplayName)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();return labels.Length<=4?string.Join(" + ",labels):string.Join(" + ",labels.Take(4))+$" +{labels.Length-4}";}
    private string PartName(string value){
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (Members.Count == 1) value = ModDisplayNames.StripTransportDigest(value);
        if (StringComparer.OrdinalIgnoreCase.Equals(value, DisplayName)) return "Main";
        if (value.StartsWith(DisplayName, StringComparison.OrdinalIgnoreCase))
        {
            var suffix = value[DisplayName.Length..].Trim(' ', '-', ':', '|', '–', '—');
            if (suffix.Length > 0) return suffix;
        }
        return value;
    }
}

public sealed record ConflictOptionRow(string Token,string DisplayName,string? PreviewPath,string Detail,IReadOnlyList<string> MemberIds,bool CanSeparate=false);

public sealed record ConflictRow(
    string BundleKey,
    string Path,
    IReadOnlyList<string> Paths,
    int FileCount,
    ConflictKind Kind,
    string Explanation,
    Confidence Confidence,
    int ResolverScore,
    string Evidence,
    IReadOnlyList<ConflictOptionRow> Options)
{
    public string Providers=>string.Join("  ↔  ",Options.Select(x=>x.DisplayName));
    public string Scope
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return FileCount<=1?AssetBundles.DisplayNameForPath(Path):$"{FileCount} files • {AssetBundles.DisplayNameForPath(Path)}";
        }
    }
    public string FileCountLabel=>FileCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string ConfidenceLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return $"{Confidence} confidence";
        }
    }
}

public sealed class OutfitRow(string armor,string modelId,int available,string winningPieces,string status,string? previewPath,string providers) : ObservableObject
{
    public string Armor { get; } = armor;
    public string ModelId { get; } = modelId;
    public int Available { get; private set; } = available;
    public string WinningPieces { get; private set; } = winningPieces;
    public string Status { get; private set; } = status;
    public string? PreviewPath { get; private set; } = previewPath;
    public string Providers { get; private set; } = providers;

    public void RefreshFrom(OutfitRow current)
    {
        using var trace = MasterDebugLog.BeginMethod();
        Available=current.Available;
        WinningPieces=current.WinningPieces;
        Status=current.Status;
        PreviewPath=current.PreviewPath;
        Providers=current.Providers;
        Options=current.Options;
        // Keep the selected row and its details container alive. Replacing the
        // collection can leave a recycled RowDetails presenter on the old row.
        OnPropertyChanged(string.Empty);
    }
    public IReadOnlyList<MhwModManager.Storage.ArmorOutfitOption> PickerOptions
    {
        get
        {
            using var trace=MasterDebugLog.BeginMethod();
            return Options.Where(o=>o.CopyOf is null || o.WinningFiles>0 || o.IsLayer || o.IsPreferred).ToArray();
        }
    }
    public string OptionsLabel
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            // Available counts physical sources even when the picker groups copies.
            var visible=Options.Count==0?Available:PickerOptions.Count;
            return visible==0 ? "Details" : $"Outfits ({visible})";
        }
    }
    public bool HasPreference
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            return Options.Any(option => option.IsPreferred);
        }
    }
    public IReadOnlyList<MhwModManager.Storage.ArmorOutfitOption> Options { get; set; } = [];
}
public sealed record AssetOverlapRow(string AssetKey,string DisplayName,int ProviderCount,string Providers,string Resolution,string Detail,string PrimaryPath)
{
    public int PathCount { get; init; } = 1;
}
public sealed record ActivityRow(string Id,string State,string Description,string Started);
public sealed record ModIssueRow(string ModId,string DisplayName,string Kind,int Score,string Reason,string LastSeen,int FailureCount,bool Confirmed)
{
    public string ConfidenceLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return Confirmed?"Confirmed by test":$"Evidence {Score}%";
        }
    }
    public string FailureLabel=>FailureCount==1?"1 report":$"{FailureCount} reports";
}

