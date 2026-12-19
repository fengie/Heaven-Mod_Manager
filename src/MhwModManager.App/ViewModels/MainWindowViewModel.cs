using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Microsoft.Win32;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MhwModManager.Core;
using MhwModManager.Storage;
using MhwModManager.Diagnostics;
using MhwModManager.Filesystem;
using MhwModManager.Automation;
using MhwModManager.Updater;

namespace MhwModManager.App.ViewModels;

public sealed partial class MainWindowViewModel:ObservableObject, IDisposable
{
    private readonly AppServices s;
    private CancellationTokenSource? busyCts;
    private CancellationTokenSource? searchCts;
    private readonly CancellationTokenSource backgroundCts=new();
    private readonly SemaphoreSlim metadataGate=new(1,1);
    private readonly HashSet<int> refreshingPages=[];
    private long lastInventoryVisit;
    private bool initialMetadataRefreshStarted;
    private bool initialMetadataRefreshCompleted;
    private int conflictPreviewGeneration;
    private int committedStageGeneration;
    private bool suppressChanged;
    [ObservableProperty] private Visibility reviewRetryVisibility=Visibility.Collapsed;
    private bool disposed;

    public ObservableRangeCollection<ModRowViewModel> Mods{get;}=[];
    public ICollectionView ModsView{get;}
    public ObservableRangeCollection<ConflictRow> Conflicts{get;}=[];
    public ProfilesPageViewModel ProfilesPage{get;}
    public ObservableRangeCollection<ProfileSummary> Profiles{get;}
    public ActivityPageViewModel Activity{get;}
    public ObservableRangeCollection<ActivityRow> ActivityRows{get;}
    public CoveragePageViewModel Coverage{get;}
    public ObservableRangeCollection<OutfitRow> OutfitRows{get;}
    public ObservableRangeCollection<ModIssueRow> IssueSuspects{get;}=[];
    public ObservableRangeCollection<AssetOverlapRow> OverlapRows{get;}=[];
    public GamesPageViewModel GamesPage{get;}
    public ObservableRangeCollection<GameProfile> Games{get;}

    [ObservableProperty]private string searchText="";
    [ObservableProperty]private string modViewMode="All";
    [ObservableProperty]private string planPreviewText="No change preview yet.";
    [ObservableProperty]private bool hasPendingReview;
    [ObservableProperty]private IReadOnlyList<DeploymentReviewRow> pendingReviewRows=[];
    private int pendingReviewGeneration;
    [ObservableProperty] private string? ioStoreReviewDetail;
    private (DeploymentPlan Plan, Dictionary<string, (bool enabled, int priority)> Stage)? pendingIoStoreReview;
    [ObservableProperty]private string statusText="Ready.";
    [ObservableProperty]private string footerText="Ready";
    [ObservableProperty]private string applyFeedback=string.Empty;
    [ObservableProperty]private string launchFeedback=string.Empty;
    [ObservableProperty]private string busyTitle="Working…";
    [ObservableProperty]private string busyDetail="";
    [ObservableProperty]private bool busyProgressIndeterminate=true;
    [ObservableProperty]private double busyProgressPercent;
    [ObservableProperty]private string busyProgressSummary="";
    [ObservableProperty]private double busyItemProgressPercent;
    [ObservableProperty]private string busyItemProgressLabel="";
    [ObservableProperty]private Visibility busyItemProgressVisibility=Visibility.Collapsed;
    [ObservableProperty]private string busyElapsedText="Elapsed: 0s";
    [ObservableProperty]private string busyOperationId="";
    [ObservableProperty]private Visibility busyVisibility=Visibility.Collapsed;
    [ObservableProperty]private Visibility cancelVisibility=Visibility.Collapsed;
    [ObservableProperty]private int selectedTab;
    [ObservableProperty]private string newProfileName="";
    [ObservableProperty]private ProfileSummary? selectedProfile;
    [ObservableProperty]private ActivityRow? selectedActivity;
    [ObservableProperty]private ConflictRow? selectedConflict;
    [ObservableProperty]private ModRowViewModel? selectedMod;
    [ObservableProperty]private OutfitRow? selectedOutfit;
    [ObservableProperty]private bool criticalOperation;
    [ObservableProperty]private int unmanagedFileCount;
    [ObservableProperty]private bool manualFileScanCompleted;
    public GameProfile? SelectedGame
    {
        get { using var trace = MasterDebugLog.BeginMethod(); return GamesPage.Selected; }
        set { using var trace = MasterDebugLog.BeginMethod(); GamesPage.Selected=value; }
    }
    [ObservableProperty]private AssetOverlapRow? selectedOverlap;
    [ObservableProperty]private EffectiveDecisionExplanation? selectedExplanation;
    [ObservableProperty]private string explainWhyStatus="Select a shared file, then choose Why This Mod Wins to see the reason.";

    public string UnmanagedAdoptionLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return !SupportsLiveAdoption?"Manual mod import is unavailable when the whole game folder is managed":!ManualFileScanCompleted?"Manual files have not been scanned. Choose Bring In Manual Mods to inspect the configured mod folder.":UnmanagedFileCount==0?"No unmanaged mod files found":$"{UnmanagedFileCount} manual mod file(s) can be brought into the manager";
        }
    }
    public bool SupportsLiveAdoption=>s.Paths.Game.IsMonsterHunterWorld||!string.IsNullOrWhiteSpace(s.Paths.Game.ModRootRelativePath);
    public bool HasSemanticCoverage=>s.Paths.Game.SupportsSemanticCoverage;
    public string ActiveGameDisplayName
    {
        get
        {
            using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
            return s.Paths.Game.DisplayName;
        }
    }
    public string WindowTitle=>$"Universal Mod Manager — {s.Paths.Game.DisplayName}";
    public string GameSupportText
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return s.Paths.Game.SupportTier==GameSupportTier.AdapterEnhanced?"Enhanced game support":"Standard folder-based support";
        }
    }
    public string CoverageTabLabel=>HasSemanticCoverage?"Outfits":"Coverage";
    public string CoverageTitle=>HasSemanticCoverage?"Outfit coverage":"Game coverage";
    public string CoverageSubtitle
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return HasSemanticCoverage?"See which mods provide each armor model and which one the game will use.":"Detailed game-specific coverage is not available for this game yet. Use Mods and Shared Files to inspect file-level results.";
        }
    }

    public string HeaderSummary
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return $"{EnabledCount} enabled • {FullyEffectiveCount+ComposedCount} effective in plan • {BlockerCount} need attention • {UpdateCount} update(s)";
        }
    }
    public string GamePathText=>$"{s.Paths.Game.DisplayName}: {s.Paths.GameRoot}";
    public string ModLibraryPathText { get { using var __mhwTrace=MasterDebugLog.BeginMethod(); return $"Installed mods: {s.Paths.ModsRoot}"; } }
    public string GameDownloadsPathText { get { using var __mhwTrace=MasterDebugLog.BeginMethod(); return $"Downloaded archives: {s.Paths.DownloadsRoot}"; } }
    public int InstalledCount
    {
        get
        {
            using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
            return libraryRows.Count;
        }
    }
    public string InstalledCountLabel
    {
        get
        {
            using var __mhwTrace=MasterDebugLog.BeginMethod();
            return CheckingDiscoveredLibrary && InstalledCount == 0 ? "Checking for mods…" : $"{InstalledCount} {(InstalledCount==1?"mod":"mods")}";
        }
    }
    public int SourcePackageCount=>Mods.Sum(x=>x.MemberCount);
    public int EnabledCount
    {
        get
        {
            using var __mhwTrace=MasterDebugLog.BeginMethod();
            return Mods.Count(x=>x.AppliedEnabled);
        }
    }
    public int StagedCount=>Mods.Count(x=>x.HasStagedChanges);
    public int BlockerCount=>Conflicts.Count;
    public int FullyEffectiveCount=>Mods.Count(x=>x.EffectiveState==EffectiveModState.FullyEffective);
    public int ComposedCount=>Mods.Count(x=>x.EffectiveState==EffectiveModState.PartiallyOverridden);
    public int RevalidationCount=>Mods.Count(x=>x.EffectiveState==EffectiveModState.NeedsRevalidation);
    public int LayoutReviewCount
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            return Mods.Count(row => row.Members.Any(member => member.RequiresLayoutReview));
        }
    }
    public string LayoutReviewLabel
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            return $"Review mod layouts ({LayoutReviewCount})";
        }
    }
    public int IssueCount=>IssueSuspects.Count;
    public int UpdateCount=>Mods.Count(x=>x.HasUpdate);
    public string FamilySuggestionsViewLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return $"Review families ({Mods.Count(x=>x.HasSuggestedParents)})";
        }
    }
    public int SupersededCount=>Mods.Count(x=>x.EffectiveState==EffectiveModState.FullySuperseded);
    public int VisibleModCount=>ModsView.Cast<object>().Count();
    public bool HasVisibleMods
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return VisibleModCount>0;
        }
    }
    public string EnableVisibleLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return $"Enable {VisibleModCount} visible {(VisibleModCount==1?"mod":"mods")}";
        }
    }
    public string DisableVisibleLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return $"Disable {VisibleModCount} visible {(VisibleModCount==1?"mod":"mods")}";
        }
    }
    public string RefreshVisibleLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return $"Rebuild index for {VisibleModCount} visible {(VisibleModCount==1?"mod":"mods")}";
        }
    }
    public string VisibleBulkScopeHelp
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return $"{VisibleModCount} managed mod(s) shown. Select All selects visible managed rows; bulk staging affects only the currently selected visible managed rows.";
        }
    }

    public int StagedEnableCount=>Mods.Count(x=>x.WillEnable);
    public int StagedDisableCount=>Mods.Count(x=>x.WillDisable);
    public bool HasStagedChanges
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return StagedCount>0;
        }
    }
    public string PendingActionsHelp
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            if (RulesNeedApply) return $"{StagedCount} activation change(s). Saved deployment choices are pending Apply.";
            return HasStagedChanges
                ? $"{StagedCount} pending {(StagedCount==1?"mod change":"mod changes")}. Preview the plan or discard changes. Apply checks the current setup."
                : "No pending mod changes to preview, discard, or apply.";
        }
    }
    public int OverlapCount=>OverlapRows.Count;
    public string StagedSummary
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return (StagedCount==0?"No pending activation changes":$"{StagedCount} pending • {StagedEnableCount} turning on • {StagedDisableCount} turning off") + (RulesNeedApply?" • saved choices pending":"");
        }
    }
    public string AllViewLabel
    {
        get
        {
            using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
            return $"All ({InstalledCount})";
        }
    }
    public string EnabledViewLabel=>$"Enabled ({EnabledCount})";
    public string DisabledViewLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return $"Disabled ({Mods.Count(row=>!row.AppliedEnabled)})";
        }
    }
    public string StagedViewLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return $"Pending ({StagedCount})";
        }
    }
    public string UpdatesViewLabel=>$"Updates ({UpdateCount})";
    public string IssuesViewLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return $"Problems ({IssueCount})";
        }
    }
    public string RevalidateViewLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return $"Needs check ({RevalidationCount})";
        }
    }
    public string SupersededViewLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return $"Not used ({SupersededCount})";
        }
    }

    public MainWindowViewModel(AppServices services)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        s=services;
        var settings=s.Settings.Current;
        LoadLibraryPreferences();
        autoUpdateEnabled=settings.AutoUpdateEnabled;
        uiAnimationsEnabled=settings.UiAnimationsEnabled;
        rememberLastTab=settings.RememberLastTab;
        confirmBeforeApply=settings.ConfirmBeforeApply;
        confirmBeforeDiscardStaged=settings.ConfirmBeforeDiscardStaged;
        backgroundMetadataRefreshEnabled=settings.BackgroundMetadataRefreshEnabled;
        autoEnableDiscoveredMods=settings.AutoEnableDiscoveredMods;
        selectedTab=rememberLastTab?Math.Clamp(settings.LastSelectedTab,0,9):0;
        UiMotion.AnimationsEnabled=uiAnimationsEnabled;
        CurrentProgramBuildText=s.BuildIdentity.BuildNumber>0
            ? $"v{s.BuildIdentity.ProductVersion} · build {s.BuildIdentity.BuildNumber} · {s.BuildIdentity.ShortSha}"
            : $"v{s.BuildIdentity.ProductVersion} · development";
        ProgramUpdateStatus=!UpdateClientService.CanSelfUpdate(UpdateClientService.GetInstallRoot())
            ? "Self-update is disabled for this development/unmanaged installation."
            : autoUpdateEnabled
                ? "Automatic program updates are ready."
                : "Automatic program updates are off. Manual checks remain available.";
        Activity=new ActivityPageViewModel(s.PresentationReads);
        ActivityRows=Activity.Rows;
        Coverage=new CoveragePageViewModel(s.PresentationReads);
        OutfitRows=Coverage.Rows;
        ProfilesPage=new ProfilesPageViewModel(s.Profiles);
        Profiles=ProfilesPage.Rows;
        GamesPage=new GamesPageViewModel(s.GameRegistry);
        GamesPage.PropertyChanged+=(_,args)=>{if(args.PropertyName==nameof(GamesPage.Selected)) OnPropertyChanged(nameof(SelectedGame));};
        Games=GamesPage.Rows;
        var detailedDiagnostics=MasterDebugLog.DetailedDiagnosticsEnabled;
        if(detailedDiagnostics)
        {
            PropertyChanged += (_, args) => MasterDebugLog.Write("VM-PROPERTY", $"MainWindowViewModel property changed: {args.PropertyName ?? "<unknown>"}");
            Mods.CollectionChanged += (_, args) => MasterDebugLog.Write("VM-COLLECTION", $"Mods change={args.Action}; count={Mods.Count}");
            OutfitRows.CollectionChanged += (_, args) => MasterDebugLog.Write("VM-COLLECTION", $"OutfitRows change={args.Action}; count={OutfitRows.Count}");
            Profiles.CollectionChanged += (_, args) => MasterDebugLog.Write("VM-COLLECTION", $"Profiles change={args.Action}; count={Profiles.Count}");
            ActivityRows.CollectionChanged += (_, args) => MasterDebugLog.Write("VM-COLLECTION", $"ActivityRows change={args.Action}; count={ActivityRows.Count}");
            IssueSuspects.CollectionChanged += (_, args) => MasterDebugLog.Write("VM-COLLECTION", $"IssueSuspects change={args.Action}; count={IssueSuspects.Count}");
            OverlapRows.CollectionChanged += (_, args) => MasterDebugLog.Write("VM-COLLECTION", $"OverlapRows change={args.Action}; count={OverlapRows.Count}");
        }
        Conflicts.CollectionChanged += (_, args) =>
        {
            if(detailedDiagnostics)MasterDebugLog.Write("VM-COLLECTION", $"Conflicts change={args.Action}; count={Conflicts.Count}");
            NotifyConflictDerivedState();
        };
        ModsView=CollectionViewSource.GetDefaultView(Mods);
        ModsView.Filter=FilterMod;
        LibraryView=CollectionViewSource.GetDefaultView(libraryRows);
        LibraryView.Filter=FilterLibraryItem;
        s.ChangeHints.HintsAvailable+=OnManagedLibraryHint;
        GamesPage.Refresh();
        SelectedGame=Games.FirstOrDefault(x=>x.Id.Equals(s.Paths.Game.Id,StringComparison.OrdinalIgnoreCase));
    }

    private void NotifyConflictDerivedState()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        OnPropertyChanged(nameof(BlockerCount));
        OnPropertyChanged(nameof(HeaderSummary));
    }

    public async Task InitializeAsync()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunBusy("startup.ui","Loading library","Reading installed mod records…",false,async ct=>
        {
            await RestoreDiscoveredLibraryAsync(ct);
            MasterDebugLog.Write("STARTUP-UI","stage=reload-mods");
            var reloadStarted = Stopwatch.GetTimestamp();
            try { await ReloadMods(ct); }
            finally
            {
                var ms = Stopwatch.GetElapsedTime(reloadStarted).TotalMilliseconds;
                MasterDebugLog.Write("STARTUP-UI-PHASE",
                    $"phase=reload-mods; elapsedMs={ms.ToString("F2", CultureInfo.InvariantCulture)}");
            }
            // No mod graph or full-game manual-file scan is required for an empty library.
            // Manual adoption is an explicit action: it can traverse/hash an entire game root.
            if(Mods.Count>0)
            {
                MasterDebugLog.Write("STARTUP-UI","stage=conflict-analysis");
                var analysisStarted = Stopwatch.GetTimestamp();
                try { await RefreshAnalysis(ct); }
                finally
                {
                    var ms = Stopwatch.GetElapsedTime(analysisStarted).TotalMilliseconds;
                    MasterDebugLog.Write("STARTUP-UI-PHASE",
                        $"phase=conflict-analysis; elapsedMs={ms.ToString("F2", CultureInfo.InvariantCulture)}");
                }
            }
            MasterDebugLog.Write("STARTUP-UI","stage=ready");
        },rethrowOnFailure:true);
        periodicMetadata=AutoMetadataLoopAsync(backgroundCts.Token);
        StartAutoSorting();
        lastInventoryVisit=Stopwatch.GetTimestamp();
        if (SelectedTab != 9) _ = RefreshLocalModInventoryAsync(backgroundCts.Token);
        StartPageVisit(SelectedTab);
    }

    partial void OnSelectedTabChanged(int value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"tab={value}");
        if(RememberLastTab)s.Settings.Update(settings=>settings.LastSelectedTab=Math.Clamp(value,0,9));
        StartPageVisit(value);
    }

    private async Task RefreshSelectedPageAsync(int tab,CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"tab={tab}");
        if (!refreshingPages.Add(tab))
        {
            if (tab==1)
            {
                // The inner shelf read can finish before the outer page visit
                // releases this tab. Join a running read or start the next one.
                managedVisitRequested=true;
                await ReconcileManagedPageAsync(ct);
            }
            return;
        }
        try
        {
            switch(tab)
            {
                case 0:
                    GamesPage.Refresh();
                    break;
                case 1:
                    await ReconcileManagedPageAsync(ct);
                    if (disposed || SelectedTab!=1) return;
                    if (BackgroundMetadataRefreshEnabled && !initialMetadataRefreshCompleted && !initialMetadataRefreshStarted && BusyVisibility!=Visibility.Visible)
                    {
                        initialMetadataRefreshStarted=true;
                        pageMetadata = EnsureInitialMetadataLoadedAsync(ct);
                    }
                    break;
                case 2:
                    await LoadOutfits(ct);
                    break;
                case 3:
                    await RefreshIssueSuspects(ct);
                    await RefreshAnalysis(ct);
                    break;
                case 4:
                    await RefreshProfiles(ct);
                    break;
                case 5:
                    await RefreshActivity(ct);
                    break;
                case 6:
                    await RefreshAnalysis(ct);
                    break;
                case 7:
                    await EnsureStorageUsageLoadedAsync(ct);
                    break;
                case 8:
                    await EnsureCatalogLoadedAsync(ct);
                    break;
            }
            if (tab == 1 && (lastInventoryVisit==0 || Stopwatch.GetElapsedTime(lastInventoryVisit)>=TimeSpan.FromMinutes(1)))
            {
                lastInventoryVisit=Stopwatch.GetTimestamp();
                _ = RefreshLocalModInventoryAsync(ct);
            }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(Exception ex)
        {
            MasterDebugLog.Write("DEFERRED-PAGE",$"Page refresh failed. tab={tab}",ex);
        }
        finally { refreshingPages.Remove(tab); }
    }

    private async Task EnsureInitialMetadataLoadedAsync(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var completed=false;
        try
        {
            if(ct.IsCancellationRequested)return;
            await RunBusy("metadata.initial-refresh","Refreshing mod information","Checking lineage, artwork, and update metadata now that the Mods page is in use…",true,async innerCt=>
            {
                await metadataGate.WaitAsync(innerCt);
                try
                {
                    var result=await s.Nexus.RefreshAsync(false,innerCt);
                    await ReloadMods(innerCt,preserveStagedChanges:true);
                    await RefreshAnalysis(innerCt);
                    completed=true;
                    MasterDebugLog.Write("AUTO-METADATA",$"Demand-loaded metadata refresh: nexus={result.ApiRecords}; apiVisuals={result.VisualsRefreshed}; localVisuals={result.LocalVisuals}; declaredVisuals={result.DeclaredVisuals}; publicVisuals={result.PublicVisuals}; updates={result.UpdatesAvailable}");
                }
                finally{metadataGate.Release();}
            });
        }
        finally
        {
            if(completed)initialMetadataRefreshCompleted=true;
            initialMetadataRefreshStarted=false;
        }
    }

    private async Task AutoMetadataLoopAsync(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        try
        {
            using var timer=new PeriodicTimer(TimeSpan.FromHours(4));
            while(await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    if(!BackgroundMetadataRefreshEnabled)
                    {
                        MasterDebugLog.Write("AUTO-METADATA","Periodic refresh skipped because background metadata refresh is disabled in Settings.");
                        continue;
                    }
                    if(BusyVisibility==Visibility.Visible||CriticalOperation)
                    {
                        MasterDebugLog.Write("AUTO-METADATA","Periodic refresh skipped because a foreground/critical operation is active.");
                        continue;
                    }
                    if(!await metadataGate.WaitAsync(0,ct))
                    {
                        MasterDebugLog.Write("AUTO-METADATA","Periodic refresh skipped because another metadata refresh is already running.");
                        continue;
                    }
                    try
                    {
                        var result=await s.Nexus.RefreshAsync(false,ct);
                        if(!result.LiveSyncRan)continue;
                        await ReloadMods(ct,preserveStagedChanges:true);
                        await RefreshAnalysis(ct);
                        MasterDebugLog.Write("AUTO-METADATA",$"Periodic refresh: nexus={result.ApiRecords}; apiVisuals={result.VisualsRefreshed}; localVisuals={result.LocalVisuals}; declaredVisuals={result.DeclaredVisuals}; publicVisuals={result.PublicVisuals}; updates={result.UpdatesAvailable}");
                    }
                    finally{metadataGate.Release();}
                }
                catch(Exception ex) when(ex is HttpRequestException or IOException or UnauthorizedAccessException)
                {
                    MasterDebugLog.Write("AUTO-METADATA","Periodic metadata refresh failed; keeping cached metadata.",ex);
                }
            }
        }
        catch(OperationCanceledException){}
    }

    partial void OnUnmanagedFileCountChanged(int value)=>OnPropertyChanged(nameof(UnmanagedAdoptionLabel));
    partial void OnManualFileScanCompletedChanged(bool value)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod();
        OnPropertyChanged(nameof(UnmanagedAdoptionLabel));
    }
    partial void OnSelectedModChanged(ModRowViewModel? value)
    {
        using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
        OnPropertyChanged(nameof(SelectedLibraryItem));
        CustomCategoryText=value?.CustomCategory ?? "";
        OnPropertyChanged(nameof(FavoriteActionLabel));
        if(value is null)return;
        _=LoadModVisualsAsync(value);
    }

    private async Task LoadModVisualsAsync(ModRowViewModel row)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"logicalMod={row.Id}");
        try
        {
            var paths=await s.Visuals.GetGalleryAsync(row.Members,16);
            await viewDispatcher.InvokeAsync(()=>row.SetVisuals(paths));
        }
        catch(IOException ex){MasterDebugLog.Write("VISUALS",$"Gallery scan failed logicalMod={row.Id}",ex);}
        catch(UnauthorizedAccessException ex){MasterDebugLog.Write("VISUALS",$"Gallery scan denied logicalMod={row.Id}",ex);}
    }


    partial void OnModViewModeChanged(string value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        MasterDebugLog.Write("UI-FILTER",$"Mod smart view changed to {value}");
        if (suppressLibraryFilterRefresh) return;
        RefreshLibraryFilters();
        NotifyVisibleModState();
    }

    partial void OnSearchTextChanged(string value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        searchCts?.Cancel();
        searchCts?.Dispose();
        if (suppressLibraryFilterRefresh) { searchCts=null; return; }
        var cts=searchCts=new CancellationTokenSource();
        _=DebounceSearchAsync(cts.Token);
    }

    [RelayCommand]
    private void SubmitModSearch()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        searchCts?.Cancel();
        RefreshLibraryFilters();
        NotifyVisibleModState();
        if (!string.IsNullOrWhiteSpace(SearchText) &&
            (SelectedLibraryItem is null || !LibraryView.Contains(SelectedLibraryItem)))
            SelectedLibraryItem = LibraryView.Cast<object>().FirstOrDefault();
    }

    private async Task DebounceSearchAsync(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        try
        {
            await Task.Delay(160,ct);
            ct.ThrowIfCancellationRequested();
            await viewDispatcher.InvokeAsync(()=>
            {
                if (ct.IsCancellationRequested) return;
                RefreshLibraryFilters();
                NotifyVisibleModState();
            });
        }
        catch(OperationCanceledException){}
    }

    private bool FilterMod(object o)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(o is not ModRowViewModel m)return false;
        var modeMatch=ModViewMode switch
        {
            "Enabled"=>m.AppliedEnabled,
            "Disabled"=>!m.AppliedEnabled,
            "Favorites"=>m.IsFavorite,
            "Staged"=>m.HasStagedChanges,
            "Updates"=>m.HasUpdate,
            "FamilyLinks"=>m.HasSuggestedParents,
            "Issues"=>m.HasIssue,
            "Revalidate"=>m.EffectiveState==EffectiveModState.NeedsRevalidation,
            "LayoutReview"=>m.Members.Any(member=>member.RequiresLayoutReview),
            "Superseded"=>m.EffectiveState==EffectiveModState.FullySuperseded,
            _=>true
        };
        if(!modeMatch)return false;
        if (!PathRules.Comparer.Equals(CategoryFilter, AllCategories) &&
            !PathRules.Comparer.Equals(CategoryFilter, m.DisplayCategory)) return false;
        if (!PathRules.Comparer.Equals(FrameworkFilter, AllFrameworks) &&
            !m.Frameworks.Contains(FrameworkFilter, PathRules.Comparer)) return false;
        if(string.IsNullOrWhiteSpace(SearchText))return true;
        var q=SearchText.Trim();
        return m.DisplayName.Contains(q,StringComparison.OrdinalIgnoreCase)||
               m.Name.Contains(q,StringComparison.OrdinalIgnoreCase)||
               m.PartsLabel.Contains(q,StringComparison.OrdinalIgnoreCase)||
               m.Members.Any(x=>x.DisplayName.Contains(q,StringComparison.OrdinalIgnoreCase)||x.Name.Contains(q,StringComparison.OrdinalIgnoreCase)||x.SourcePath.Contains(q,StringComparison.OrdinalIgnoreCase))||
               m.DisplayCategory.Contains(q,StringComparison.OrdinalIgnoreCase)||
               m.Frameworks.Any(framework => framework.Contains(q, StringComparison.OrdinalIgnoreCase))||
               (m.IssueBadge?.Contains(q,StringComparison.OrdinalIgnoreCase)??false)||
               (m.IssueReason?.Contains(q,StringComparison.OrdinalIgnoreCase)??false);
    }

    private void NotifyVisibleModState()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        OnPropertyChanged(nameof(VisibleModCount));
        OnPropertyChanged(nameof(VisibleLibraryCount));
        OnPropertyChanged(nameof(HasVisibleMods));
        OnPropertyChanged(nameof(EnableVisibleLabel));
        OnPropertyChanged(nameof(DisableVisibleLabel));
        OnPropertyChanged(nameof(RefreshVisibleLabel));
        OnPropertyChanged(nameof(VisibleBulkScopeHelp));
        OnPropertyChanged(nameof(BulkSelectionSummary));
    }

    private void Changed()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(suppressChanged)return;
        // A completed analysis of an older staged setup must not reintroduce a pending flag.
        unchecked { conflictPreviewGeneration++; }
        InvalidatePendingReview();
        if(!HasPendingDeployment)ReviewRetryVisibility=Visibility.Collapsed;
        s.Database.SetPendingModIds(Mods.Where(row=>row.HasStagedChanges).SelectMany(row=>row.StagedChanges()).Select(pair=>pair.Key));
        OnPropertyChanged(nameof(EnabledCount));
        OnPropertyChanged(nameof(StagedCount));
        OnPropertyChanged(nameof(StagedEnableCount));
        OnPropertyChanged(nameof(StagedDisableCount));
        OnPropertyChanged(nameof(StagedSummary));
        OnPropertyChanged(nameof(HasStagedChanges));
        OnPropertyChanged(nameof(HasPendingDeployment));
        OnPropertyChanged(nameof(PendingActionsHelp));
        OnPropertyChanged(nameof(UpdateCount));
        OnPropertyChanged(nameof(AllViewLabel));
        OnPropertyChanged(nameof(LayoutReviewCount));
        OnPropertyChanged(nameof(LayoutReviewLabel));
        OnPropertyChanged(nameof(EnabledViewLabel));
        OnPropertyChanged(nameof(DisabledViewLabel));
        NotifyBulkSelection();
        OnPropertyChanged(nameof(StagedViewLabel));
        OnPropertyChanged(nameof(UpdatesViewLabel));
        OnPropertyChanged(nameof(InstalledCount));
        OnPropertyChanged(nameof(InstalledCountLabel));
        OnPropertyChanged(nameof(IssuesViewLabel));
        OnPropertyChanged(nameof(RevalidateViewLabel));
        OnPropertyChanged(nameof(SupersededViewLabel));
        OnPropertyChanged(nameof(HeaderSummary));
        if(!StringComparer.OrdinalIgnoreCase.Equals(ModViewMode,"All")||!string.IsNullOrWhiteSpace(SearchText))RefreshLibraryFilters();
        NotifyVisibleModState();
        FooterText=StagedCount==0?"No pending changes":$"{StagedCount} change(s) awaiting verification";
    }

    private async Task ReloadMods(CancellationToken ct, bool preserveStagedChanges = false)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var readGeneration=Volatile.Read(ref committedStageGeneration);
        var loaded=await Task.Run(async ()=>
        {
            var models=await s.Database.GetModsAsync(ct);
            var files=await s.Database.GetModFilesAsync(ct);
            var updateSettings=await s.Database.GetSettingsByPrefixAsync("update:",ct);
            // Compute topology off the WPF Dispatcher; only update bound rows on the UI thread.
            var logical=LogicalModFamilies.Build(models,files,s.Paths.Game);
            var suggestions=ModRelationshipInference.Suggest(models,files);
            var packageSizes=files.GroupBy(file=>file.ModId,PathRules.Comparer)
                .ToDictionary(group=>group.Key,group=>group.Sum(file=>file.Length),PathRules.Comparer);
            var cnsPackages=files.Where(file=>CnsPackageLayout.IsSidecarTarget(s.Paths.Game,file.Path))
                .Select(file=>file.ModId).ToHashSet(StringComparer.Ordinal);
            var pathsByMod=files.ToLookup(file=>file.ModId,file=>file.Path,StringComparer.Ordinal);
            var frameworks=new Dictionary<string,string[]>(StringComparer.Ordinal);
            var unavailableSources = models.Where(mod => !Directory.Exists(mod.SourcePath) && !File.Exists(mod.SourcePath))
                .Select(mod => mod.Id).ToHashSet(StringComparer.Ordinal);
            foreach(var mod in models)
            {
                ct.ThrowIfCancellationRequested();
                frameworks.Add(mod.Id,await ModFrameworkEvidence.ForPackageAsync(
                    s.Paths.Game,mod,pathsByMod[mod.Id].ToArray(),ct));
            }
            return (models,updateSettings,logical,suggestions,packageSizes,cnsPackages,frameworks,unavailableSources);
        },ct);
        var (models,updateSettings,logical,suggestions,packageSizes,cnsPackages,frameworks,unavailableSources)=loaded;
        var published=false;
        await viewDispatcher.InvokeAsync(()=>
        {
            // A background library refresh can start before Apply commits.
            // Never replace the committed UI with that older database snapshot.
            if(readGeneration!=Volatile.Read(ref committedStageGeneration))
            {
                managedReadDeferred=true;
                return;
            }
            var pending = preserveStagedChanges
                ? Mods.Where(row => row.HasStagedChanges).SelectMany(row => row.StagedChanges())
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase)
                : null;
            if (pending is not null && discoveryUserEdits is not null)
                foreach(var edit in discoveryUserEdits) pending[edit.Key]=edit.Value;
            // Row selection belongs to the current visible collection. Do not
            // recreate hidden selection from rows replaced by a refresh.
            var rows=logical.Select(m=>new ModRowViewModel(m,Changed,pending,RecordUserChoice,NotifyBulkSelection)
            {
                HasUnavailableSource=m.Members.Any(member=>unavailableSources.Contains(member.Id)),
                HasIndexedCnsContent=m.Members.Any(member=>cnsPackages.Contains(member.Id)),
                Frameworks=m.Members.SelectMany(member=>frameworks[member.Id]).Distinct(PathRules.Comparer).ToArray(),
                IndexedSizeBytes=m.Members.All(member=>packageSizes.ContainsKey(member.Id))
                    ? m.Members.Sum(member=>packageSizes[member.Id]) : null
            }).ToArray();
            ModRowViewModel.DisambiguateSources(rows);
            var rowsByMember=rows.SelectMany(row=>row.Members.Select(member=>(member.Id,row)))
                .ToDictionary(x=>x.Id,x=>x.row,StringComparer.OrdinalIgnoreCase);
            foreach(var group in suggestions.GroupBy(s=>s.ChildModId,StringComparer.OrdinalIgnoreCase))
            {
                if(!rowsByMember.TryGetValue(group.Key,out var row))continue;
                row.SetSuggestedParents(group.Where(s=>rowsByMember.TryGetValue(s.ParentModId,out var parent) && !ReferenceEquals(parent,row))
                    .Select(s=>new ModFamilySuggestionRow(s.ParentModId,s.ChildModId,
                        rowsByMember[s.ParentModId].DisplayName,s.Score,s.Evidence)));
            }
            foreach(var row in rows)
            {
                var latest=row.Members.Select(m=>updateSettings.TryGetValue("update:"+m.Id,out var value)?value:null).FirstOrDefault(v=>!string.IsNullOrWhiteSpace(v));
                if(latest is not null&&DateTimeOffset.TryParse(latest,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var when))
                    row.SetUpdateBadge($"Update available • {when:yyyy-MM-dd}");
            }
            var identities = models.Select(m=>(m.Id,m.SourcePath,m.DisplayName)).ToHashSet();
            var sourcesChanged = catalogInventoryIdentities != null && !catalogInventoryIdentities.SetEquals(identities);
            catalogInventoryIdentities = identities;
            var selected=SelectedLibraryItem;
            observedCatalog=models;
            foreach (var row in rows) ApplyLibraryPreferences(row);
            Mods.ReplaceAll(rows);
            RefreshLibraryCategories();
            if (sourcesChanged) InvalidateLocalInventory();
            RebuildLibraryRows();
            RefreshLibraryFilters();
            if (preserveStagedChanges && selected is ModRowViewModel previous && rowsByMember.TryGetValue(previous.Members[0].Id,out var replacement) && LibraryView.Contains(replacement))
                SelectedLibraryItem=replacement;
            else if (preserveStagedChanges && selected is ExternalLibraryReference external && LibraryView.Contains(external))
                SelectedLibraryItem=external;
            OnPropertyChanged(nameof(FamilySuggestionsViewLabel));
            Changed();
            published=true;
        });
        if(!published)return;
        RequestDiscoveryCheck();
        await RefreshIssueSuspects(ct);
    }

    private Dictionary<string,(bool enabled,int priority)> CaptureStage()=>
        Mods.SelectMany(x=>x.ExpandStage()).ToDictionary(x=>x.Key,x=>x.Value,StringComparer.OrdinalIgnoreCase);

    private async Task<DependencyStatus[]> GetDependencyBlockersAsync(
        Dictionary<string,(bool enabled,int priority)> stage,
        DeploymentPlan? effectivePlan,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var enabled = stage.Where(x => x.Value.enabled).Select(x => x.Key).ToHashSet(PathRules.Comparer);
        var statuses = await s.Dependencies.ScanStageAsync(enabled, effectivePlan, ct);
        return statuses.Where(x => !x.Ready)
            .OrderBy(x => x.ModName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ModId, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string DescribeDependencyBlockers(DependencyStatus[] blockers)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var details = blockers.Take(3).Select(x =>
        {
            var missing = x.Missing.Take(3).ToArray();
            var suffix = x.Missing.Count > missing.Length ? $" (+{x.Missing.Count-missing.Length} more)" : string.Empty;
            return $"{x.ModName}: {string.Join(", ", missing)}{suffix}";
        });
        var summary = string.Join(" | ", details);
        if (blockers.Length > 3) summary += $" | +{blockers.Length-3} more mod(s)";
        return summary;
    }

    private async Task<(DeploymentPlan plan,ConflictRow[] rows,List<EffectiveModSummary> summaries)> BuildAnalysisAsync(
        Dictionary<string,(bool enabled,int priority)> stage,CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var logicalRows=Mods.Select(row=>new LogicalRowIdentity(
            row.Id,row.DisplayName,row.StagedEnabled!=false,
            row.Members.Any(m=>m.NeedsRevalidation),row.Members.Select(m=>m.PreviewPath).FirstOrDefault(p=>!string.IsNullOrWhiteSpace(p)))).ToArray();
        var logicalByMember=Mods
            .SelectMany(row=>row.Members.Select(member=>new LogicalMemberIdentity(member.Id,row.Id,row.DisplayName,member.PreviewPath)))
            .ToDictionary(x=>x.MemberId,StringComparer.OrdinalIgnoreCase);
        var logicalMemberIds=Mods.ToDictionary(row=>row.Id,row=>(IReadOnlyList<string>)row.Members.Select(m=>m.Id).ToArray(),StringComparer.OrdinalIgnoreCase);
        var enabledIds=stage.Where(x=>x.Value.enabled).Select(x=>x.Key).ToArray();
        return await Task.Run(async () =>
        {
            var snap=await s.PlannerSnapshots.LoadAsync(enabledIds,ct);
            ct.ThrowIfCancellationRequested();
            var staged=snap.Mods.Select(m=>stage.TryGetValue(m.Id,out var v)?m with{Enabled=v.enabled,Priority=v.priority}:m).ToArray();
            var stagedSnap=snap with{Mods=staged};
            var plan=s.Planner.Build(stagedSnap);
            var enabledById=staged.Where(m=>m.Enabled).ToDictionary(m=>m.Id,StringComparer.OrdinalIgnoreCase);
            var filesByPath=new Dictionary<string,List<ModDescriptor>>(StringComparer.OrdinalIgnoreCase);
            foreach(var f in snap.Files)
            {
                if(!enabledById.TryGetValue(f.ModId,out var mod))continue;
                if(!filesByPath.TryGetValue(f.Path,out var list))filesByPath[f.Path]=list=[];
                if(!list.Any(x=>PathRules.Comparer.Equals(x.Id,mod.Id)))list.Add(mod);
            }

            var choices=new Dictionary<string,ChoiceAccumulator>(StringComparer.OrdinalIgnoreCase);
            foreach(var conflict in plan.Conflicts.Where(x=>x.Blocking&&x.Path!="<rules>"))
            {
                List<ModDescriptor>? providers;
                IReadOnlyList<string> conflictPaths=[conflict.Path];
                if(conflict.ReasonCode=="bundle-mixed-providers"&&s.Paths.Game.IsMonsterHunterWorld)
                {
                    var bundleKey=AssetBundles.KeyForPath(conflict.Path);
                    var bundleFiles=snap.Files
                        .Where(file=>enabledById.ContainsKey(file.ModId)&&
                                     file.FileClass==FileClass.Structural&&
                                     StringComparer.OrdinalIgnoreCase.Equals(AssetBundles.KeyForPath(file.Path),bundleKey))
                        .ToArray();
                    conflictPaths=bundleFiles.Select(file=>file.Path).Distinct(PathRules.Comparer).Order(StringComparer.OrdinalIgnoreCase).ToArray();
                    providers=bundleFiles.Select(file=>enabledById[file.ModId])
                        .GroupBy(mod=>mod.Id,PathRules.Comparer)
                        .Select(group=>group.First())
                        .ToList();
                }
                else
                {
                    filesByPath.TryGetValue(conflict.Path,out providers);
                }
                if(providers is null||providers.Count<2)continue;
                var logicalGroups=providers
                    .Select(provider=>logicalByMember.TryGetValue(provider.Id,out var identity)
                        ?(provider:provider,identity:identity)
                        :(provider:provider,identity:new LogicalMemberIdentity(provider.Id,"member:"+provider.Id,provider.DisplayName,provider.PreviewPath)))
                    .GroupBy(x=>x.identity.LogicalId,StringComparer.OrdinalIgnoreCase)
                    .Select(g=>new
                    {
                        LogicalId=g.Key,
                        LogicalName=g.First().identity.LogicalName,
                        Preview=g.Select(x=>x.identity.PreviewPath).FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x)),
                        Members=g.Select(x=>x.provider).ToArray()
                    })
                    .OrderBy(x=>x.LogicalId,StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                var options=new List<ConflictOptionRow>();
                if(logicalGroups.Length>=2)
                {
                    foreach(var g in logicalGroups)
                    {
                        var memberIds=logicalMemberIds.TryGetValue(g.LogicalId,out var allIds)?allIds:g.Members.Select(x=>x.Id).ToArray();
                        options.Add(new(g.LogicalId,g.LogicalName,g.Preview,$"{memberIds.Count} source package(s) in this logical mod",memberIds));
                    }
                }
                else
                {
                    var logicalName=logicalGroups[0].LogicalName;
                    foreach(var member in providers.OrderBy(x=>x.Id,StringComparer.OrdinalIgnoreCase))
                        options.Add(new("member:"+member.Id,member.DisplayName,member.PreviewPath,$"Currently shown under '{logicalName}'; shared grouping does not prove a parent/add-on or variant relationship.",new[]{member.Id},CanSeparate:true));
                }

                var bundle=s.Paths.Game.IsMonsterHunterWorld?AssetBundles.KeyForPath(conflict.Path):"file:"+PathRules.Normalize(conflict.Path).ToLowerInvariant();
                // Independent logical alternatives within the same atomic MHW asset bundle collapse
                // into one one-of-N choice. Internal mutually-exclusive members stay scoped to their
                // own logical family so an external choice cannot accidentally re-enable all parts.
                var key=logicalGroups.Length>=2?bundle:$"{bundle}|internal:{logicalGroups[0].LogicalId}";
                if(!choices.TryGetValue(key,out var acc))choices[key]=acc=new ChoiceAccumulator(bundle);
                acc.Paths.UnionWith(conflictPaths);
                acc.Conflicts.Add(conflict);
                foreach(var option in options)acc.Options[option.Token]=option;
            }

            var rows=choices.Values.Select(acc=>
            {
                var paths=acc.Paths.Order(StringComparer.OrdinalIgnoreCase).ToArray();
                var options=acc.Options.Values.OrderBy(x=>x.DisplayName,StringComparer.OrdinalIgnoreCase).ToArray();
                var first=acc.Conflicts[0];
                var score=Math.Max(95,acc.Conflicts.Max(x=>x.ResolverScore));
                var evidence=string.Join(" • ",acc.Conflicts.Select(x=>x.Evidence).Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase));
                if(string.IsNullOrWhiteSpace(evidence))evidence=s.Paths.Game.IsMonsterHunterWorld?"Independent logical mods provide different bytes inside the same atomic MHW asset bundle.":"Independent logical mods provide different bytes for the same game path.";
                var explanation=first.ReasonCode=="bundle-mixed-providers"
                    ?first.Explanation+" Choose one coherent provider/family for the entire bundle; the manager will not mix structural siblings."
                    :options.Length==2
                        ?"These two logical mods provide different bytes for the same effective game asset/path. Choose one; the other logical mod is staged OFF as a whole."
                        :$"{options.Length} logical mods provide different bytes for the same effective game asset/path. Choose one winner; every other alternative is staged OFF as a whole.";
                return new ConflictRow(acc.BundleKey,paths[0],paths,paths.Length,first.Kind,
                    explanation,
                    Confidence.High,score,evidence,options);
            }).OrderBy(x=>x.Scope,StringComparer.OrdinalIgnoreCase).ToArray();

            var totalPaths=logicalRows.ToDictionary(x=>x.Id,_=>new HashSet<string>(StringComparer.OrdinalIgnoreCase),StringComparer.OrdinalIgnoreCase);
            var winningPaths=logicalRows.ToDictionary(x=>x.Id,_=>new HashSet<string>(StringComparer.OrdinalIgnoreCase),StringComparer.OrdinalIgnoreCase);
            var shadowedPaths=logicalRows.ToDictionary(x=>x.Id,_=>new HashSet<string>(StringComparer.OrdinalIgnoreCase),StringComparer.OrdinalIgnoreCase);
            foreach(var f in snap.Files)
            {
                if(!stage.TryGetValue(f.ModId,out var state)||!state.enabled)continue;
                if(logicalByMember.TryGetValue(f.ModId,out var identity)&&totalPaths.TryGetValue(identity.LogicalId,out var set))set.Add(f.Path);
            }

            // Count the actual effective provider for every staged path, including paths with no
            // conflict at all. This is the effective-mod view, not merely a conflict counter.
            var decisionByPath=plan.Conflicts.ToLookup(d=>d.Path,StringComparer.OrdinalIgnoreCase);
            foreach(var (path,providers) in filesByPath)
            {
                var logicalProviders=providers
                    .Select(p=>logicalByMember.TryGetValue(p.Id,out var id)?id.LogicalId:null)
                    .Where(id=>id is not null)
                    .Cast<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if(logicalProviders.Length==0)continue;

                string? winnerLogical=null;
                if(decisionByPath[path].FirstOrDefault() is { Blocking: false, WinnerModId: not null } decision && logicalByMember.TryGetValue(decision.WinnerModId,out var winnerIdentity))winnerLogical=winnerIdentity.LogicalId;

                if(winnerLogical is null)continue;
                if(winningPaths.TryGetValue(winnerLogical,out var wins))wins.Add(path);
                foreach(var losingLogical in logicalProviders.Where(id=>!StringComparer.OrdinalIgnoreCase.Equals(id,winnerLogical)))
                    if(shadowedPaths.TryGetValue(losingLogical,out var shadows))shadows.Add(path);
            }
            var blockedLogical=rows.SelectMany(r=>r.Options).Select(o=>o.Token)
                .Select(token=>token.StartsWith("member:",StringComparison.OrdinalIgnoreCase)
                    ?(logicalByMember.TryGetValue(token["member:".Length..],out var id)?id.LogicalId:null)
                    :token)
                .Where(x=>x is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // A global safety check can stop the planner before any path is evaluated.
            // Preserve the actual reason rather than implying each independent mod is faulty.
            var blockingDecisions=plan.Conflicts.Where(decision=>decision.Blocking).ToArray();
            var blockedReason=blockingDecisions.Length==0
                ?"The deployment planner could not evaluate every file for this mod. Preview Mod Changes for details."
                :$"The deployment planner stopped: {blockingDecisions[0].Explanation} ({blockingDecisions[0].ReasonCode})."
                    +(blockingDecisions.Length>1?$" {blockingDecisions.Length-1} more blocking decision(s).":"")
                    +" Preview Mod Changes for full details.";
            var summaries=new List<EffectiveModSummary>(logicalRows.Length);
            foreach(var row in logicalRows)
            {
                var total=totalPaths[row.Id].Count;var wins=winningPaths[row.Id].Count;var shadows=shadowedPaths[row.Id].Count;
                EffectiveModState state;string reason;
                if(!row.Enabled){state=EffectiveModState.Disabled;reason="This mod is turned off in the pending setup.";}
                else if(row.NeedsRevalidation){state=EffectiveModState.NeedsRevalidation;reason="The game was updated or changed, so this mod should be checked again before use.";}
                else if(blockedLogical.Contains(row.Id)){state=EffectiveModState.NeedsChoice;reason="A pending file or family choice is unresolved. Review the exact planner evidence.";}
                else if(total==0){state=EffectiveModState.NeedsRevalidation;reason="No indexed target files are available to prove this mod is effective.";}
                else if(plan.IsBlocked&&wins+shadows<total){state=EffectiveModState.PlanBlocked;reason=blockedReason;}
                else if(total>0&&wins==0){state=EffectiveModState.FullySuperseded;reason="Another enabled mod currently provides every game file from this mod.";}
                else if(shadows>0){state=EffectiveModState.PartiallyOverridden;reason=$"{shadows} file(s) are replaced by another enabled add-on or update; the rest are still used.";}
                else{state=EffectiveModState.FullyEffective;reason="All files from this mod will be used in the current setup.";}
                summaries.Add(new(row.Id,state,wins,shadows,total,reason));
            }
            return (plan,rows,summaries);
        },ct);
    }

    private async Task RefreshAnalysis(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var generation=unchecked(++conflictPreviewGeneration);
        var stage=CaptureStage();
        var analysis=await BuildAnalysisAsync(stage,ct);
        var shouldEnrich=SelectedTab==3;
        var displayRows=shouldEnrich?await EnrichConflictPreviewsAsync(analysis.rows,ct):analysis.rows;
        await viewDispatcher.InvokeAsync(()=>
        {
            if (generation!=conflictPreviewGeneration || ct.IsCancellationRequested) return;
            // A plan for the saved choices can become current after discovery,
            // Undo, or a restore. Keep this observation separate from a user request.
            var savedPlanDiffers = analysis.plan.Changes.Count > 0;
            if (!HasStagedChanges && !analysis.plan.IsBlocked && savedDeploymentDiffers != savedPlanDiffers)
            {
                savedDeploymentDiffers = savedPlanDiffers;
                if (!HasPendingDeployment) ReviewRetryVisibility=Visibility.Collapsed;
                OnPropertyChanged(nameof(HasPendingDeployment));
                OnPropertyChanged(nameof(PendingActionsHelp));
                OnPropertyChanged(nameof(StagedSummary));
            }
            PublishPlannedEffects(displayRows,analysis.summaries);
        });
        if(SelectedTab==6 && generation==conflictPreviewGeneration)await RefreshOverlaps(ct);
    }

    private void PublishPlannedEffects(ConflictRow[] choices,IReadOnlyList<EffectiveModSummary> summaries)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var selected=SelectedConflict;
        Conflicts.ReplaceAll(choices);
        if(selected is not null)
            SelectedConflict=choices.FirstOrDefault(row=>PathRules.Comparer.Equals(row.BundleKey,selected.BundleKey)
                &&PathRules.Comparer.Equals(row.Path,selected.Path));
        var summaryById=summaries.ToDictionary(summary=>summary.LogicalModId,StringComparer.OrdinalIgnoreCase);
        foreach(var row in Mods)if(summaryById.TryGetValue(row.Id,out var summary))row.SetEffective(summary);
        RefreshLibraryFilters();
        OnPropertyChanged(nameof(FullyEffectiveCount));
        OnPropertyChanged(nameof(ComposedCount));
        OnPropertyChanged(nameof(RevalidationCount));
        OnPropertyChanged(nameof(SupersededCount));
        NotifyVisibleModState();
        OnPropertyChanged(nameof(RevalidateViewLabel));
        OnPropertyChanged(nameof(SupersededViewLabel));
        OnPropertyChanged(nameof(HeaderSummary));
    }

    private async Task<ConflictRow[]> EnrichConflictPreviewsAsync(ConflictRow[] rows,CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(rows.Length==0)return rows;
        var modsById=Mods.SelectMany(r=>r.Members).ToDictionary(m=>m.Id,StringComparer.OrdinalIgnoreCase);
        var logicalById=Mods.ToDictionary(r=>r.Id,StringComparer.OrdinalIgnoreCase);
        var output=new List<ConflictRow>(rows.Length);
        foreach(var row in rows)
        {
            var options=new List<ConflictOptionRow>(row.Options.Count);
            foreach(var option in row.Options)
            {
                if(!string.IsNullOrWhiteSpace(option.PreviewPath)){options.Add(option);continue;}
                ModDescriptor? mod=null;
                if(option.Token.StartsWith("member:",StringComparison.OrdinalIgnoreCase))modsById.TryGetValue(option.Token["member:".Length..],out mod);
                else if(logicalById.TryGetValue(option.Token,out var logical))
                {
                    for(var i=0;i<logical.Members.Count;i++)
                    {
                        if(!logical.Members[i].Enabled)continue;
                        mod=logical.Members[i];
                        break;
                    }
                    if(mod is null&&logical.Members.Count>0)mod=logical.Members[0];
                }
                var preview=mod is null?null:await s.TexturePreviews.GetPreviewAsync(mod,row.Path,ct);
                options.Add(option with{PreviewPath=preview});
            }
            output.Add(row with{Options=options});
        }
        return output.ToArray();
    }

    [RelayCommand]
    private void SetModView(string? mode)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"mode={mode}");
        ModViewMode=string.IsNullOrWhiteSpace(mode)?"All":mode;
        SelectedTab=1;
    }

    [RelayCommand]
    private void ShowLibraryReviews()
    {
        using var trace = MasterDebugLog.BeginMethod();
        ClearModFilters();
        SetModView("LayoutReview");
    }

    [RelayCommand]
    private void ClearModFilters()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        suppressLibraryFilterRefresh = true;
        try { SearchText=string.Empty; ModViewMode="All"; CategoryFilter=AllCategories; FrameworkFilter=AllFrameworks; }
        finally { suppressLibraryFilterRefresh = false; }
        RefreshLibraryFilters();
        NotifyVisibleModState();
        SelectedTab=1;
    }

    [RelayCommand]
    private void DiscardStaged()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(StagedCount==0){StatusText="There are no pending changes to discard.";return;}
        if(ConfirmBeforeDiscardStaged&&MessageBox.Show(
            $"Discard {StagedCount} pending mod change(s)? Your installed game files will not be changed.",
            "Discard pending changes",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question)!=MessageBoxResult.Yes)
        {
            StatusText="Discard cancelled. Pending changes were kept.";
            return;
        }
        suppressChanged=true;
        try{foreach(var row in Mods)row.DiscardStaged();}
        finally{suppressChanged=false;Changed();}
        PlanPreviewText="No change preview yet.";
        StatusText=RulesNeedApply
            ? "Discarded staged activation changes. Saved deployment choices are still pending Apply. No game files changed."
            : "Discarded all pending changes. Your installed game files were not changed.";
        ScheduleAutomaticChanges();
    }

    private void InvalidatePendingReview()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        pendingReviewGeneration = unchecked(pendingReviewGeneration + 1);
        pendingIoStoreReview = null;
        IoStoreReviewDetail = null;
        if (!HasPendingReview) return;
        HasPendingReview = false;
        PendingReviewRows = [];
        PlanPreviewText = "Setup changed. Preview again.";
    }

    private string PresentCaptureBlockers(IReadOnlyList<PackageCaptureBlocker> blockers)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // No new plan has been certified. Clear the previous interactive
        // choices and publish only the current capture blockers, not stale
        // file winners or an executable partial deployment.
        InvalidatePendingReview();
        Conflicts.ReplaceAll([]);
        PendingReviewRows = blockers.Select(blocker => new DeploymentReviewRow(
            "Source capture blocked", blocker.ModName, blocker.ModId, "Not evaluated",
            null, null, blocker.ReasonCode, blocker.Detail)).ToArray();
        HasPendingReview = true;
        PlanPreviewText = $"Blocked • {blockers.Count} source package(s) need attention • no files would be written";
        SelectedTab = 0;
        var summary = string.Join(" | ", blockers.Take(3).Select(blocker => $"{blocker.ModName}: {blocker.Detail}"));
        if (blockers.Count > 3) summary += $" | +{blockers.Count - 3} more source package(s) in review";
        return summary;
    }

    [RelayCommand]
    private async Task PreviewApply()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunBusy("deployment.preview","Previewing Mod Changes","Checking exactly what will change without editing game files…",true,async ct=>
        {
            InvalidatePendingReview();
            var generation = pendingReviewGeneration;
            var stage=CaptureStage();
            var current=await s.Database.GetModsAsync(ct);
            var enabling=current.Where(m=>stage.TryGetValue(m.Id,out var v)&&v.enabled&&(!m.Enabled || m.FamilyId?.StartsWith("authored:",StringComparison.Ordinal)==true)).Select(m=>m with{Enabled=true}).ToArray();
            var captureBlockers=await s.Catalog.CaptureForDeploymentAsync(enabling,ct);
            if (generation != pendingReviewGeneration)
            {
                StatusText="Setup changed during preview. Preview again; no game files changed.";
                return;
            }
            if (captureBlockers.Count>0)
            {
                var details=PresentCaptureBlockers(captureBlockers);
                StatusText=PlanPreviewText+" "+details;
                return;
            }
            var analysis=await BuildAnalysisAsync(stage,ct);
            var dependencyBlockers = analysis.plan.IsBlocked ? [] : await GetDependencyBlockersAsync(stage,analysis.plan,ct);
            var rows = await Task.Run(() => DeploymentReview.Project(analysis.plan, current)
                .Concat(dependencyBlockers.Select(block => new DeploymentReviewRow("Dependency blocker", block.ModName,
                    block.ModId, "Unsatisfied requirement", null, null, "dependency", string.Join("; ",block.Missing))))
                .ToArray(), ct);
            if (generation != pendingReviewGeneration)
            {
                StatusText="Setup changed during preview. Preview again; no game files changed.";
                return;
            }
            // Older reads can lack the source evidence captured by this preview.
            unchecked { conflictPreviewGeneration++; }
            PublishPlannedEffects(analysis.rows,analysis.summaries);
            var changes=analysis.plan.Changes;
            if(analysis.plan.IsBlocked)
            {
                PlanPreviewText=$"Blocked • {analysis.plan.Conflicts.Count(x=>x.Blocking)} blocking decision(s) • no files would be written";
                StatusText=PlanPreviewText+" Review Needs attention or compatibility rules for resolution.";
            }
            else if(dependencyBlockers.Length>0)
            {
                PlanPreviewText=$"Blocked • {dependencyBlockers.Length} mod(s) have unsatisfied effective requirements • no files would be written";
                StatusText="Dependency validation blocked deployment. "+DescribeDependencyBlockers(dependencyBlockers);
            }
            else
            {
                PlanPreviewText=$"Ready • {changes.Count} file change(s): {changes.Count(x=>x.Kind==ChangeKind.Add)} add • {changes.Count(x=>x.Kind==ChangeKind.Replace)} replace • {changes.Count(x=>x.Kind==ChangeKind.Remove)} remove • {changes.Count(x=>x.Kind==ChangeKind.RestoreOriginal)} restore";
                var coverage = analysis.plan.Conflicts.FirstOrDefault(decision =>
                    decision.ReasonCode is "unreal-pak-coverage-incomplete" or "sideloader-identity-coverage-incomplete" or
                        "unreal-iostore-coverage-incomplete" or "unreal-iostore-export-overlap");
                StatusText = coverage is null ? "Dry run passed. " + PlanPreviewText + "." : PlanPreviewText + ". " + coverage.Explanation;
            }
            if (!analysis.plan.IsBlocked && dependencyBlockers.Length == 0 &&
                analysis.plan.Conflicts.FirstOrDefault(IsIoStoreReview) is { } ioStoreWarning)
            {
                foreach (var mod in current) stage.TryAdd(mod.Id, (mod.Enabled, mod.Priority));
                PresentIoStoreReview(analysis.plan, stage, current, ioStoreWarning);
                return;
            }
            PendingReviewRows=rows;
            HasPendingReview=true;
            SelectedTab=0;
        });
    }

    [RelayCommand]
    private void ReviewModChoice(ModRowViewModel? mod)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(mod?.EffectiveState!=EffectiveModState.NeedsChoice)return;
        var members=mod.Members.Select(member=>member.Id).ToHashSet(PathRules.Comparer);
        SelectedTab=3;
        SelectedConflict=Conflicts.FirstOrDefault(conflict=>conflict.Options.Any(option=>option.MemberIds.Any(members.Contains)));
    }

    [RelayCommand]
    private async Task RefreshAnalysisNow()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var inventory = RefreshLocalModInventoryAsync(backgroundCts.Token);
        await RunBusy("analysis.refresh","Refreshing Mod Status","Checking which mods and files will be used and whether anything needs your attention…",true,RefreshAnalysis);
        await inventory;
    }

    [RelayCommand]
    private Task Apply()
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod();
        return ApplyStagedChangesAsync(confirm:true);
    }

    private static bool IsIoStoreReview(ConflictDecision decision)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return decision.ReasonCode is "unreal-iostore-export-overlap" or "unreal-iostore-coverage-incomplete";
    }

    private void PresentIoStoreReview(DeploymentPlan plan, Dictionary<string, (bool enabled, int priority)> stage,
        IReadOnlyList<ModDescriptor> current, ConflictDecision warning)
    {
        using var trace = MasterDebugLog.BeginMethod();
        pendingIoStoreReview = (plan, stage);
        IoStoreReviewDetail = warning.Explanation;
        PendingReviewRows = DeploymentReview.Project(plan, current);
        HasPendingReview = true;
        PlanPreviewText = "Review required • no game files have changed";
        SelectedTab = 0;
        StatusText = "Review the IoStore files before applying the pending changes.";
    }

    [RelayCommand]
    private Task ApplyReviewedIoStore()
    {
        using var trace = MasterDebugLog.BeginMethod();
        return pendingIoStoreReview is null ? Task.CompletedTask : ApplyStagedChangesAsync(confirm: true, fromIoStoreReview: true);
    }

    private async Task ApplyStagedChangesAsync(bool confirm, bool forceConfirm = false, bool fromIoStoreReview = false)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();

        void ReportOutcome(string message)
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            if(confirm)ReportForegroundFeedback(ForegroundFeedback.Apply,message);
            else StatusText=message;
        }

        var reviewed = fromIoStoreReview ? pendingIoStoreReview : null;
        var reviewGeneration = pendingReviewGeneration;
        if(confirm&&!fromIoStoreReview&&(ConfirmBeforeApply||forceConfirm)&&HasPendingDeployment&&MessageBox.Show(
            $"Apply all {StagedCount} pending mod change(s) and saved overwrite choices to {s.Paths.Game.DisplayName}?",
            "Apply mod changes",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question)!=MessageBoxResult.Yes)
        {
            ReportForegroundFeedback(ForegroundFeedback.Apply,"Apply cancelled. Your choices are still pending.");
            return;
        }
        ReviewRetryVisibility=Visibility.Collapsed;
        await RunBusy("deployment.apply","Applying Mod Changes","Checking the setup, creating recovery information, and safely updating the game files…",false,async ct=>
    {
        var blockers=s.ProcessGuard.GetKnownBlockers();
        if(blockers.Count>0)
        {
            throw new InvalidOperationException($"{s.Paths.Game.DisplayName} is running. Close it before deployment.");
        }

        var stage=CaptureStage();
        var explicitIds=Mods.SelectMany(row=>row.StagedChanges()).Select(pair=>pair.Key).ToArray();
        var current=await s.Database.GetModsAsync(ct);
        var currentIds=current.Select(mod=>mod.Id).ToHashSet(PathRules.Comparer);
        if(explicitIds.Any(id=>!currentIds.Contains(id)))
            throw new InvalidOperationException("A pending package is no longer in the current catalog. Refresh the library and review your choices before applying.");
        // Include freshly discovered catalog rows in the complete plan without
        // inventing a pending activation or removing their existing files.
        foreach(var id in stage.Keys.Where(id=>!currentIds.Contains(id)).ToArray())stage.Remove(id);
        foreach(var mod in current)stage.TryAdd(mod.Id,(mod.Enabled,mod.Priority));
        var enabling=current.Where(m=>stage.TryGetValue(m.Id,out var v)&&v.enabled&&(!m.Enabled || m.FamilyId?.StartsWith("authored:",StringComparison.Ordinal)==true)).Select(m=>m with{Enabled=true}).ToArray();
        var captureBlockers=await s.Catalog.CaptureForDeploymentAsync(enabling,ct);
        if(captureBlockers.Count>0)
        {
            var details=PresentCaptureBlockers(captureBlockers);
            ReportOutcome("Apply blocked before deployment. "+details+" Your choices are still pending.");
            MasterDebugLog.Write("DEPLOYMENT-RESULT", "Apply blocked before commit: source capture.");
            return;
        }

        var analysis=await BuildAnalysisAsync(stage,ct);
        var displayRows=analysis.plan.IsBlocked?await EnrichConflictPreviewsAsync(analysis.rows,ct):analysis.rows;
        await viewDispatcher.InvokeAsync(()=>Conflicts.ReplaceAll(displayRows));
        if(analysis.plan.IsBlocked)
        {
            InvalidatePendingReview();
            var blockingCount=analysis.plan.Conflicts.Count(x=>x.Blocking);
            if(analysis.rows.Length>0)
            {
                SelectedTab=3;
                ReportOutcome($"Apply blocked. Review {analysis.rows.Length} conflict choice(s). Your changes are still pending.");
            }
            else
            {
                // Global blockers do not necessarily produce interactive conflict cards.
                // Show the read-only planner decisions instead of navigating to an empty page.
                PendingReviewRows=DeploymentReview.Project(analysis.plan,current);
                HasPendingReview=true;
                PlanPreviewText=$"Blocked • {blockingCount} blocking decision(s) • no files would be written";
                SelectedTab=0;
                ReportOutcome($"Apply blocked. Review {blockingCount} resolver or rule safety issue(s) in the deployment preview. Your changes are still pending.");
            }
            MasterDebugLog.Write("DEPLOYMENT-RESULT", "Apply blocked before commit: conflict resolution.");
            return;
        }

        var dependencyBlockers=await GetDependencyBlockersAsync(stage,analysis.plan,ct);
        if(dependencyBlockers.Length>0)
        {
            InvalidatePendingReview();
            ReportOutcome("Apply blocked. Your changes are still pending. "+DescribeDependencyBlockers(dependencyBlockers));
            MasterDebugLog.Write("DEPLOYMENT-RESULT", "Apply blocked before commit: dependency preflight.");
            SelectedTab=1;
            return;
        }

        var ioStoreWarning = analysis.plan.Conflicts.FirstOrDefault(IsIoStoreReview);
        if (fromIoStoreReview && (reviewed is null || reviewGeneration != pendingReviewGeneration))
        {
            ReportOutcome("The setup changed during review. Preview the pending changes again.");
            return;
        }
        if (ioStoreWarning is not null && (reviewed is not { } acknowledged ||
            !analysis.plan.Changes.SequenceEqual(acknowledged.Plan.Changes) ||
            !analysis.plan.Conflicts.Where(IsIoStoreReview).SequenceEqual(acknowledged.Plan.Conflicts.Where(IsIoStoreReview)) ||
            stage.Count != acknowledged.Stage.Count ||
            stage.Any(entry => !acknowledged.Stage.TryGetValue(entry.Key, out var choice) || choice != entry.Value)))
        {
            PresentIoStoreReview(analysis.plan, stage, current, ioStoreWarning);
            return;
        }
        if (fromIoStoreReview && ioStoreWarning is null)
        {
            InvalidatePendingReview();
            ReportOutcome("The IoStore review changed. Preview the pending changes again.");
            return;
        }

        if (!confirm && analysis.plan.Changes.Any(change =>
            change.Kind==ChangeKind.Add && File.Exists(s.Executor.Destination(change.Path))))
        {
            StatusText="An existing game file would be replaced. Review the pending changes before continuing.";
            return;
        }
        if (analysis.plan.Changes.Count == 0 && explicitIds.Length == 0)
        {
            ClearPendingRuleApply();
            Changed();
            ReportOutcome("Game files already match your choices.");
            MasterDebugLog.Write("DEPLOYMENT-RESULT", "Apply had no deployment changes to commit.");
            return;
        }
        if(explicitIds.Length>0)await s.Database.FinishDiscoveryAsync(explicitIds,ct);
        var audits=analysis.plan.Conflicts.Where(d=>d.Inferred&&d.ResolverScore>0)
            .Select(d=>new ResolverAudit(d.Path,d.WinnerModId,d.ResolverScore,d.ReasonCode,d.Explanation,d.Evidence??string.Empty)).ToArray();
        if(audits.Length>0)await s.Database.RecordResolverAuditAsync(audits,ct);

        var verifiedPlan=confirm ? analysis.plan : analysis.plan with
        {
            Changes=analysis.plan.Changes.Select(change=>change.Kind==ChangeKind.Add ? change with {RequireAbsent=true} : change).ToArray()
        };
        var result=await s.Executor.ApplyAsync(verifiedPlan,$"Apply {StagedCount} staged mod-state change(s)",stage,ct:ct);
        if(!result.Success)
            throw new InvalidOperationException($"{result.Message} Rollback completed: {result.RollbackCompleted}.",result.Exception);

        MasterDebugLog.Write("DEPLOYMENT-RESULT", $"Apply committed; deployment journal ID={result.OperationId}.");

        // Executor success means files, manifest and mod state already crossed
        // the durable commit boundary. Settle pending rows before any optional
        // revalidation/history refresh; retain edits made after this submission.
        var committedMessage=$"{result.Message} Committed {explicitIds.Length} pending package choice(s).";
        try
        {
            await viewDispatcher.InvokeAsync(()=>
            {
                Interlocked.Increment(ref committedStageGeneration);
                ClearPendingRuleApply();
                foreach(var row in Mods)row.CommitApplied(stage);
                Changed();
                PlanPreviewText="Last deployment applied.";
                ReportOutcome(committedMessage);
            });
            var enabledAfter=stage.Where(x=>x.Value.enabled).Select(x=>x.Key).ToArray();
            if(enabledAfter.Length>0)await s.Database.MarkRevalidationAsync(enabledAfter,"Validated by a successful deployment after the current game build was observed.",false,ct);
            await RefreshAnalysis(ct);
            await RefreshActivity(ct);
        }
        catch(Exception ex)
        {
            // This is not a failed deployment or a reason to replay its writes.
            s.Log.Warning(ex,"Deployment committed; follow-up status refresh failed.");
            ReportOutcome(committedMessage+" Status refresh failed; use Refresh Mod Status to retry the read.");
        }
    },feedback:confirm?ForegroundFeedback.Apply:ForegroundFeedback.None);
        if(HasPendingDeployment)ReviewRetryVisibility=Visibility.Visible;
    }

    [RelayCommand]
    private async Task AutoPopulate()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        AutoPopulateResult? result = null;
        var completed = false;
        await RunBusy(
            "mods.auto-populate",
            "Selecting Compatible Mods",
            "Finding newly downloaded packages, indexing the active game's Inbox, then staging a safe compatible set for review…",
            true,
            async ct =>
            {
                // Auto Populate is a discovery + configuration action, not just a planner.
                // The designated-folder sorter routes by game independently of the active profile.
                EnsureGameIntake();
                if (gameIntake!.LoadSources().Count > 0)
                {
                    await intakeScanGate.WaitAsync(ct);
                    try
                    {
                        await Task.Run(() => gameIntake.ScanAsync(archiveRoutedSources: true, ct), ct);
                    }
                    finally
                    {
                        intakeScanGate.Release();
                    }
                }

                // Smart Inbox is the existing safe importer; do not duplicate its
                // publication/rollback semantics or write directly into game files.
                var stagedBeforeImport = CaptureStage();
                var inboxResult = await ProcessInboxWithProgressAsync(ct);
                BusyDetail = "Computing safe mod enablement and dependencies…";
                BusyItemProgressVisibility = Visibility.Collapsed;
                BusyProgressIndeterminate = true;
                if (inboxResult.Imported > 0)
                {
                    await ReloadMods(ct);
                    await viewDispatcher.InvokeAsync(() =>
                    {
                        suppressChanged = true;
                        try
                        {
                            // Preserve the user's pending edits while newly imported mods
                            // begin disabled and become eligible for Auto Populate.
                            foreach (var row in Mods)
                                row.ApplyProfileState(stagedBeforeImport);
                        }
                        finally { suppressChanged = false; Changed(); }
                    });
                }

                if (Mods.Count == 0)
                {
                    StatusText = "No installed mods are available to populate for this game. " +
                        "Add a designated mod download folder on Dashboard, or import an archive. " +
                        $"Inbox skipped {inboxResult.Skipped} package(s), if any; see Inbox for details.";
                    return;
                }

                var preferredModIds = Mods
                    .SelectMany(row => row.ExpandStage().Where(x => x.Value.enabled).Select(x => x.Key))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var service = new AutoPopulateService(
                    s.PlannerSnapshots, s.Planner, s.Dependencies, s.Paths.GameRoot, s.Paths.Game, s.Blobs, s.Scanner);
                var excluded = Mods.SelectMany(row => row.StagedChanges()).Where(change => !change.Value.enabled)
                    .Select(change => change.Key).ToArray();
                result = await RunAutoPopulateBuildAsync(
                    innerCt => service.BuildAsync(preferredModIds, excluded, innerCt),
                    ct);
                var stage = result.State.ToDictionary(
                    x => x.Key,
                    x => (x.Value.Enabled, x.Value.Priority),
                    StringComparer.OrdinalIgnoreCase);

                // The explicit selector has reviewed these package IDs. Do not
                // replay their discovery auto-enable policy after staging.
                await s.Database.FinishDiscoveryAsync(stage.Keys,ct);
                await viewDispatcher.InvokeAsync(() =>
                {
                    suppressChanged = true;
                    try { foreach (var row in Mods) row.ApplyProfileState(stage); }
                    finally { suppressChanged = false; Changed(); }
                });
                StatusText = result.Summary + " Ready to apply the safe setup.";
                await s.Timeline.RecordAsync(
                    "mods.auto-populate",
                    AutomationSeverity.Info,
                    result.Summary,
                    new
                    {
                        result.EnabledMods,
                        result.SkippedConflicts,
                        result.SkippedRequirements,
                        result.PlannerPasses,
                        result.PlannerFastPathCandidates,
                        result.PlannerMilliseconds,
                        Decisions = result.Decisions,
                        NewlyImported = inboxResult.Imported
                    },
                    ct);
                completed = true;
            });

        if (!completed || result is null) return;
        StatusText = result.Summary + (HasPendingDeployment
            ? " Compatible choices are staged. Review them, then Apply Mod Changes."
            : " No changes were necessary; the current setup is already applied.");
    }

    internal static Task<T> RunAutoPopulateBuildAsync<T>(
        Func<CancellationToken,Task<T>> build,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(build);
        return Task.Run(()=>build(ct),ct);
    }

    [RelayCommand]
    private async Task ReindexVisible()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunBusy("catalog.reindex","Refreshing Mod Info","Re-reading the installed mod packages without changing game files…",true,async ct=>
    {
        var visible=ModsView.Cast<ModRowViewModel>().ToArray();
        var target=visible
            .SelectMany(x=>x.Members)
            .Where(mod=>!mod.RequiresLayoutReview)
            .DistinctBy(x=>x.Id,StringComparer.OrdinalIgnoreCase)
            .ToArray();
        await s.Catalog.EnsureCapturedAsync(target,ct);
        var held=visible.Count(row=>!row.CanStage);
        StatusText=$"Re-indexed {target.Length} source package(s). {held} visible row(s) require layout review.";
    });
    }

    [RelayCommand]
    private async Task SyncMetadata()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunBusy("metadata.sync","Checking Mod Information","Reading available mod metadata and update information, then refreshing known relationships…",true,async ct=>
    {
        await metadataGate.WaitAsync(ct);
        try
        {
            var result=await s.Nexus.RefreshAsync(true,ct);
            await ReloadMods(ct);await RefreshAnalysis(ct);
            var visualTotal=result.LocalVisuals+result.DeclaredVisuals+result.PublicVisuals+result.VisualsRefreshed;
            StatusText=result.ApiEnabled
                ?$"Metadata refreshed: {result.ApiRecords} Nexus record(s), {visualTotal} visual(s) discovered/refreshed ({result.LocalVisuals} local, {result.DeclaredVisuals} Vortex/sidecar, {result.PublicVisuals} public Nexus, {result.VisualsRefreshed} API), {result.UpdatesAvailable} update(s) available."
                :$"Visual sync: {visualTotal} visual(s) discovered/refreshed ({result.LocalVisuals} local, {result.DeclaredVisuals} Vortex/sidecar, {result.PublicVisuals} public Nexus). API key is optional for basic artwork; add one only for richer Nexus metadata and update checks.";
        }
        finally{metadataGate.Release();}
    });
    }

    [RelayCommand]
    private async Task AdoptManualFiles()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunBusy("catalog.adopt","Bringing In Manual Mods","Copying existing manual mod files into the library without deleting or changing the files currently used by the game…",true,async ct=>
    {
        if(!SupportsLiveAdoption){StatusText="This game setup does not support importing already-installed manual mod files.";return;}
        var result=await s.Adoption.AdoptAsync(ct);
        ManualFileScanCompleted=true;
        if(!result.Created){StatusText=result.Message;return;}
        await s.Catalog.RefreshFoldersAsync(ct);
        await metadataGate.WaitAsync(ct);
        try{await s.Nexus.RefreshAsync(ct);}
        finally{metadataGate.Release();}
        await ReloadMods(ct);UnmanagedFileCount=SupportsLiveAdoption?await s.Adoption.CountAsync(ct):0;await RefreshAnalysis(ct);
        StatusText=result.Message+" The imported mod stays disabled until you enable it and apply your changes.";
    });
    }

    [RelayCommand]private void CancelBusy()=>busyCts?.Cancel();

    [RelayCommand]
    private async Task Health()=>await RunBusy("health.scan","Health check","Verifying database, blobs, managed live files, and rule invariants…",true,async ct=>
    {
        var issues=await s.Health.ScanAsync(ct);
        StatusText=issues.Count==0?"Health check passed.":$"Health check found {issues.Count} issue(s). Export a support bundle for details.";
    });

    [RelayCommand]
    private void OpenGameModFolder() { using var __mhwTrace=MasterDebugLog.BeginMethod(); OpenScopedFolder(s.Paths.ModsRoot); }

    [RelayCommand]
    private void OpenGameDownloadsFolder() { using var __mhwTrace=MasterDebugLog.BeginMethod(); OpenScopedFolder(s.Paths.DownloadsRoot); }

    private void OpenScopedFolder(string path)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod();
        try
        {
            if(Directory.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("The selected game storage path is a reparse point.");
            Directory.CreateDirectory(path);
            using var process=ProcessDebug.Start(new ProcessStartInfo(path){UseShellExecute=true},"open-game-scoped-folder");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MasterDebugLog.Write("GAME-LIBRARY","Could not open the game-scoped storage directory.",ex);
            StatusText="Could not open this game's storage folder: "+ex.Message;
        }
    }

    [RelayCommand]
    private void CaptureDiagnostics()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var script=Path.Combine(AppContext.BaseDirectory, "scripts", "diagnostics", "Capture-Diagnostics.ps1");
        if(!File.Exists(script)){StatusText="Capture-Diagnostics.ps1 is not present in this installation.";return;}
        try
        {
            var capture = Path.Combine(s.Paths.ToolRoot, "diagnostics",
                $"capture-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-pid{Environment.ProcessId}");
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,
                "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                WorkingDirectory = s.Paths.ToolRoot,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script,
                "-ProcessId", Environment.ProcessId.ToString(CultureInfo.InvariantCulture), "-OutputDirectory", capture })
                start.ArgumentList.Add(arg);
            using var diagnosticProcess = ProcessDebug.Start(start, "capture-diagnostics");
            StatusText=$"Diagnostic capture started. Keep the manager running while it records. Output: {capture}";
        }
        catch(Exception ex){StatusText="Could not start diagnostic capture: "+ex.Message;}
    }

    [RelayCommand]
    private async Task ExportSupport()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunBusy("diagnostics.bundle","Creating Support Bundle","Collecting recent logs and small diagnostic details that can help troubleshoot a problem…",true,async ct=>
    {
        var path=await s.Support.CreateAsync(Path.Combine(s.Paths.ToolRoot,"Support Bundles"),ct);
        StatusText=$"Support bundle: {path}";
    });
    }

    [RelayCommand]
    private void OpenMasterLog()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var path = MasterDebugLog.FilePath;
        try
        {
            if (!File.Exists(path))
            {
                StatusText = "The master diagnostic log has not been created yet.";
                return;
            }
            using var process = ProcessDebug.Start(
                new ProcessStartInfo(path) { UseShellExecute = true }, "open-master-debug-log");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MasterDebugLog.Write("DIAGNOSTICS", "Failed to open the existing master log.", ex);
            StatusText = "Could not open diagnostic log: " + path + ". " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task ExportPerformanceReport()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        string? reportPath = null;
        await RunBusy("diagnostics.performance-report", "Creating Performance Report",
            "Summarizing recorded operation latency, CPU and allocations from the past seven days…",
            true, async ct =>
            {
                var reports = Path.Combine(s.Paths.StateRoot, "Next", "Reports");
                reportPath = await Task.Run(() =>
                    new OperationLatencyReportService(s.Database).GenerateAsync(reports, ct), ct);
                StatusText = "Performance report: " + reportPath;
            });
        if (reportPath is null) return;
        try
        {
            using var process = ProcessDebug.Start(
                new ProcessStartInfo(reportPath) { UseShellExecute = true },
                "open-performance-report");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MasterDebugLog.Write("PERFORMANCE-REPORT", "Could not open generated performance report.", ex);
            StatusText = "Performance report saved: " + reportPath;
        }
    }

    [RelayCommand]
    private async Task StageProfile()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(SelectedProfile is null){StatusText="Select a profile first.";return;}
        await RunBusy("profile.stage","Preparing Profile","Loading this profile as pending changes without editing game files…",true,async ct=>
        {
            var state=await s.Profiles.LoadAsync(SelectedProfile.Id,ct);
            await Application.Current.Dispatcher.InvokeAsync(()=>
            {
                suppressChanged=true;
                try
                {
                    foreach(var row in Mods)row.ApplyProfileState(state);
                }
                finally{suppressChanged=false;Changed();OnModChoiceChanged();}
            });
            StatusText=$"Profile '{SelectedProfile.Name}' selected.";
        });
    }

    [RelayCommand]
    private async Task SaveProfile()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(string.IsNullOrWhiteSpace(NewProfileName)){StatusText="Enter a profile name first.";return;}
        await RunBusy("profile.save","Saving Profile","Saving the current enabled mods and load order…",true,async ct=>
        {
            await s.Profiles.SaveCurrentAsync(NewProfileName.Trim(),ct);
            await RefreshProfiles(ct);
            StatusText=$"Saved profile '{NewProfileName.Trim()}'.";
        });
    }

    private async Task RefreshIssueSuspects(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var suspects=await Task.Run(()=>s.Issues.GetActiveAsync(ct),ct);
        static string IssueKindLabel(ModIssueKind kind)=>kind switch
        {
            ModIssueKind.GpuGraphicsCrash=>"GPU / graphics crash",
            ModIssueKind.StartupCrash=>"Startup crash",
            ModIssueKind.BisectIsolated=>"Crash bisector isolated",
            _=>"Game crash"
        };
        var rows=suspects.Select(x=>new ModIssueRow(x.ModId,x.DisplayName,IssueKindLabel(x.Kind),x.Score,x.Reason,x.LastSeen.LocalDateTime.ToString("g",CultureInfo.CurrentCulture),x.FailureCount,x.Confirmed)).ToArray();
        await viewDispatcher.InvokeAsync(()=>
        {
            IssueSuspects.ReplaceAll(rows);
            var byMember=suspects.GroupBy(x=>x.ModId,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.OrderByDescending(x=>x.Confirmed).ThenByDescending(x=>x.Score).First(),StringComparer.OrdinalIgnoreCase);
            foreach(var mod in Mods)
            {
                var matches=mod.Members.Select(m=>byMember.TryGetValue(m.Id,out var issue)?issue:null).Where(x=>x is not null).Cast<ModIssueSuspect>().OrderByDescending(x=>x.Confirmed).ThenByDescending(x=>x.Score).ToArray();
                if(matches.Length==0)mod.SetIssue(null,0,null);
                else
                {
                    var top=matches[0];
                    mod.SetIssue(top.Confirmed?$"⚠ ISOLATED • {IssueKindLabel(top.Kind)}":$"⚠ {top.Score}% • {IssueKindLabel(top.Kind)}",top.Score,top.Reason);
                }
            }
            RefreshLibraryFilters();
            OnPropertyChanged(nameof(IssueCount));
            OnPropertyChanged(nameof(IssuesViewLabel));
            NotifyVisibleModState();
            OnPropertyChanged(nameof(HeaderSummary));
        });
    }

    [RelayCommand]
    private async Task ReportGpuGraphicsCrash()=>await RunBusy("diagnosis.gpu-report","Reporting GPU/graphics crash","Comparing the last modded launch with the previous successful launch and ranking suspect mods…",true,async ct=>
    {
        var result=await s.Issues.AnalyzeLatestLaunchAsync(ModIssueKind.GpuGraphicsCrash,ct);
        await RefreshIssueSuspects(ct);
        SelectedTab=3;
        StatusText=result.Message;
    });

    [RelayCommand]
    private async Task ReportGameCrash()=>await RunBusy("diagnosis.game-report","Reporting game crash","Comparing the last modded launch with the previous successful launch and ranking suspect mods…",true,async ct=>
    {
        var result=await s.Issues.AnalyzeLatestLaunchAsync(ModIssueKind.GameCrash,ct);
        await RefreshIssueSuspects(ct);
        SelectedTab=3;
        StatusText=result.Message;
    });

    [RelayCommand]
    private async Task ClearIssueSuspect(string? modId)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(string.IsNullOrWhiteSpace(modId))return;
        await RunBusy("diagnosis.issue-clear","Clearing Problem Mark","Removing this warning without changing the mod or installed game files…",true,async ct=>
        {
            await s.Issues.ClearAsync(modId,ct);
            await RefreshIssueSuspects(ct);
            StatusText="Cleared the issue mark. No mod files or enabled state were changed.";
        });
    }

    [RelayCommand]
    private async Task Undo()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunBusy("deployment.undo","Undo Last Change","Restoring the mod setup from before the last applied change…",false,async ct=>
    {
        var result=await s.Executor.UndoLastAsync(ct);
        if(!result.Success)throw new InvalidOperationException($"{result.Message} Rollback completed: {result.RollbackCompleted}.",result.Exception);
        await ReloadMods(ct);await RefreshAnalysis(ct);await RefreshActivity(ct);StatusText=result.Message;
    });
    }

    [RelayCommand]
    private async Task LaunchModded()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!File.Exists(s.Paths.Game.ExecutablePath))
        {
            ReportForegroundFeedback(ForegroundFeedback.Launch,"Launch blocked. The registered game executable is unavailable. Review the game installation path.");
            return;
        }
        if(HasStagedChanges || explicitRuleApplyRequested)
        {
            ReportForegroundFeedback(ForegroundFeedback.Launch,explicitRuleApplyRequested
                ? "Launch blocked. Apply saved deployment choices before launching."
                : "Launch blocked. Apply or discard pending mod changes before launching.");
            SelectedTab=1;
            return;
        }
        await RunBusy("game.just-play","Launch Game","Backing up your save, checking the mod setup, and then launching the game…",true,async ct=>
        {
            if (savedDeploymentDiffers)
            {
                await RefreshAnalysis(ct);
                if (HasPendingDeployment)
                {
                    ReportForegroundFeedback(ForegroundFeedback.Launch,"Launch blocked. Review and apply pending deployment choices before launching.");
                    SelectedTab=1;
                    return;
                }
            }
            var dependencyBlockers=await GetDependencyBlockersAsync(CaptureStage(),null,ct);
            if(dependencyBlockers.Length>0)
            {
                ReportForegroundFeedback(ForegroundFeedback.Launch,"Launch blocked because enabled mods have unsatisfied requirements. "+DescribeDependencyBlockers(dependencyBlockers));
                return;
            }
            var observation=await s.Automation.LaunchAndObserveAsync(LaunchMode.Modded,TimeSpan.FromSeconds(15),ct);
            ReportForegroundFeedback(ForegroundFeedback.Launch,observation.Message);
            try
            {
                await RefreshActivity(ct);
                await RefreshIssueSuspects(ct);
            }
            catch(Exception ex)
            {
                s.Log.Warning(ex,"Launch diagnostics refresh did not complete after the launch outcome was observed.");
                ReportForegroundFeedback(ForegroundFeedback.Launch,observation.Message+" Diagnostics refresh did not complete. Use History to retry the read.");
            }
            if(!observation.StartupSurvived&&observation.Started)SelectedTab=3;
        },feedback:ForegroundFeedback.Launch);
    }

    internal WorkspaceLayout ReadWorkspaceLayout()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return WorkspaceLayout.Normalize(s.Settings.Current.Workspace);
    }

    internal void SaveWorkspaceLayout(WorkspaceLayout layout)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        s.Settings.Update(settings=>settings.Workspace=WorkspaceLayout.Normalize(layout));
    }

    private async Task<InboxRunResult> ProcessInboxWithProgressAsync(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var accepting = true;
        // Capture the WPF synchronization context so the worker never touches bound properties.
        var updates = new Progress<InboxRunProgress>(state =>
        {
            if (!accepting || BusyVisibility != Visibility.Visible) return;
            BusyDetail = string.IsNullOrWhiteSpace(state.CurrentItem)
                ? state.Stage : $"{state.Stage}: {state.CurrentItem}";
            // The progress bar represents completed Inbox packages, not a fabricated
            // percentage for filesystem indexing, network metadata, or classification.
            var postImportPhase = state.Stage is "Indexing catalog" or
                "Capturing imported mods" or "Refreshing metadata" or "Assigning categories";
            BusyProgressIndeterminate = state.Total == 0 || postImportPhase;
            BusyProgressPercent = state.Total > 0
                ? Math.Clamp(100d * state.Completed / state.Total, 0, 100)
                : 0;
            BusyProgressSummary = $"{state.Completed}/{state.Total} packages processed";
            if (state.TotalFiles > 0)
                BusyProgressSummary += $" • current package: {state.ExtractedFiles}/{state.TotalFiles} files";
            if (state.TotalBytes > 0)
                BusyProgressSummary += $" • {state.ExtractedBytes / 1048576d:F1}/{state.TotalBytes / 1048576d:F1} MiB";
            if (postImportPhase)
                BusyProgressSummary += " • finalization in progress";
            // A second bar tracks measured bytes/files within the *current* package.
            // Unknown-duration phases never receive fabricated percentages.
            if ((state.Stage is "Copying folder" or "Extracting archive") &&
                (state.TotalBytes > 0 || state.TotalFiles > 0))
            {
                BusyItemProgressVisibility = Visibility.Visible;
                BusyItemProgressPercent = state.TotalBytes > 0
                    ? Math.Clamp(100d * state.ExtractedBytes / state.TotalBytes, 0, 100)
                    : Math.Clamp(100d * state.ExtractedFiles / state.TotalFiles, 0, 100);
                BusyItemProgressLabel = state.TotalBytes > 0
                    ? $"Current archive: {state.ExtractedBytes / 1048576d:F1} of {state.TotalBytes / 1048576d:F1} MiB"
                    : $"Current folder: {state.ExtractedFiles} of {state.TotalFiles} files";
            }
            else BusyItemProgressVisibility = Visibility.Collapsed;
        });
        try
        {
            // Folder enumeration, classification, publication and some archive operations
            // are synchronous; offload the entire Inbox service to preserve WPF rendering.
            return await Task.Run(() => s.Inbox.ProcessAsync(updates, ct), ct);
        }
        finally { accepting = false; }
    }

    [RelayCommand]
    private async Task ProcessInbox()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunBusy("automation.inbox","Installing Mods from Inbox","Checking each package, importing safe mods, and handling obvious duplicates automatically…",true,async ct=>
        {
            var result = await ProcessInboxWithProgressAsync(ct);
            BusyDetail = "Refreshing the visible mod list…";
            await ReloadMods(ct,preserveStagedChanges:true);
            BusyDetail = "Recalculating mod conflicts and compatibility…";
            await RefreshAnalysis(ct);
            StatusText = $"Inbox finished: {result.Imported} installed, {result.Skipped} skipped, " +
                $"Exact copies remain in their original folders. You can add ZIP/RAR/7z files or folders to '{s.Paths.InboxRoot}'.";
        });
    }

    [RelayCommand]
    private async Task RestoreLastGood()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunBusy("automation.restore-lkg","Restoring Last Working Setup","Restoring the most recent setup that successfully started the game…",false,async ct=>
        {
        var known=await s.LastGood.LoadAsync(ct)??throw new InvalidOperationException("No last-known-good launch exists yet.");
        var snap=await s.PlannerSnapshots.LoadAsync(ct);
        var stage=LastKnownGoodService.RestoreState(known,snap.Mods);
        var staged=snap.Mods.Select(m=>m with{Enabled=stage[m.Id].Enabled,Priority=stage[m.Id].Priority}).ToArray();
        var plan=await Task.Run(()=>s.Planner.Build(snap with{Mods=staged}),ct);
        if(plan.IsBlocked)throw new InvalidOperationException("The saved setup now has a blocking conflict under the current files; nothing was changed.");
        var dependencyBlockers=await GetDependencyBlockersAsync(stage,plan,ct);
        if(dependencyBlockers.Length>0)
            throw new InvalidOperationException("The saved setup no longer satisfies its effective requirements, so it was not restored: "+DescribeDependencyBlockers(dependencyBlockers));
        var result=await s.Executor.ApplyAsync(plan,"Restore last known good",stage,ct:ct);
        if(!result.Success)throw result.Exception??new InvalidOperationException(result.Message);
        await ReloadMods(ct);await RefreshAnalysis(ct);await RefreshActivity(ct);
            StatusText="Restored last known good from "+known.RecordedAt.LocalDateTime.ToString("g",CultureInfo.CurrentCulture)+".";
        });
    }

    [RelayCommand]
    private async Task ExportRecipe()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunBusy("automation.recipe","Exporting Mod List","Saving the mod list, enabled state, load order, and source references without copying the mod files themselves…",true,async ct=>
    {
        var dir=Path.Combine(s.Paths.ToolRoot,"Collection Recipes");Directory.CreateDirectory(dir);
        var path=Path.Combine(dir,GameProfile.NormalizeId(s.Paths.Game.DisplayName)+"-collection-"+DateTime.Now.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+".json");
        await s.Recipe.ExportAsync(path,ct);StatusText="Collection recipe exported: "+path;
    });
    }

    [RelayCommand]
    private async Task SmartCleanup()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunBusy("automation.cleanup","Cleaning Up Duplicate Mods","Moving only safe disabled duplicates and older replaced packages into the archive. Nothing is permanently deleted…",true,async ct=>
    {
        var analysis=await s.Duplicates.AnalyzeAsync(ct);var moved=await s.Duplicates.ArchiveSafeAsync(ct);
        await s.Catalog.RefreshFoldersAsync(ct);await ReloadMods(ct);
        StatusText=$"Cleanup archived {moved} folder(s). "+(analysis.ReclaimableBytes/1024d/1024d/1024d).ToString("F2",CultureInfo.CurrentCulture)+" GB of duplicate or older replaced data was identified before cleanup.";
    });
    }

    [RelayCommand]
    private async Task AutoDiagnoseCrash()=>await RunBusy("automation.bisect","Automatic crash diagnosis","Bisecting changed mods or persisted issue suspects against a safe baseline. The game may launch several times and surviving probes will be closed automatically…",false,async ct=>
    {
        var known=await s.LastGood.LoadAsync(ct)??throw new InvalidOperationException("No last-known-good launch exists yet. Launch successfully once before using automatic bisect.");
        var current=await s.Database.GetModsAsync(ct);
        var suspects=current.Where(m=>m.Enabled&&(!known.Mods.TryGetValue(m.Id,out var old)||!old.Enabled)).Select(m=>m.Id).ToArray();
        if(suspects.Length==0)
        {
            var marked=await s.Issues.GetActiveAsync(ct);
            var enabled=current.Where(m=>m.Enabled).Select(m=>m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            suspects=marked.Where(x=>enabled.Contains(x.ModId)).OrderByDescending(x=>x.Confirmed).ThenByDescending(x=>x.Score).Select(x=>x.ModId).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray();
            if(suspects.Length==0)throw new InvalidOperationException("No newly enabled mods or active issue suspects are available to bisect. Report the game/GPU crash first so the fallback can build a suspect set.");
            var baseline=known.Mods.ToDictionary(x=>x.Key,x=>x.Value,StringComparer.OrdinalIgnoreCase);
            foreach(var id in suspects)
            {
                if(baseline.TryGetValue(id,out var oldState))baseline[id]=oldState with{Enabled=false};
                else if(current.FirstOrDefault(m=>StringComparer.OrdinalIgnoreCase.Equals(m.Id,id)) is { } mod)baseline[id]=new ModState(false,mod.Priority);
            }
            known=known with{Mods=baseline};
            MasterDebugLog.Write("MOD-ISSUE",$"Crash bisector fallback is using {suspects.Length} persisted issue suspect(s) as the removable test set.");
        }
        var currentState=current.ToDictionary(m=>m.Id,m=>(m.Enabled,m.Priority),StringComparer.OrdinalIgnoreCase);
        try
        {
            var result=await s.Bisector.RunAsync(suspects,async (subset,token)=>await ProbeCrashSubsetAsync(known,currentState,subset,token),ct);
            StatusText=result.Isolated?$"Crash bisector isolated: {string.Join(", ",result.Suspects)} after {result.Probes} probe(s).":result.Message;
            await s.Timeline.RecordAsync("diagnosis.bisect",result.Isolated?AutomationSeverity.Warning:AutomationSeverity.Info,StatusText,new{result.Suspects,result.Probes},ct);
            if(result.Isolated)await s.Issues.MarkBisectResultAsync(result.Suspects,ct:ct);
            await RefreshIssueSuspects(ct);
        }
        finally
        {
            await ApplyStateDirectAsync(currentState,"Restore setup after crash diagnosis",ct);
            await ReloadMods(ct);await RefreshAnalysis(ct);
        }
    });

    private async Task<bool> ProbeCrashSubsetAsync(LastKnownGoodState known,Dictionary<string,(bool enabled,int priority)> current,IReadOnlySet<string> subset,CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var stage=known.Mods.ToDictionary(x=>x.Key,x=>(x.Value.Enabled,x.Value.Priority),StringComparer.OrdinalIgnoreCase);
        foreach(var id in subset)if(current.TryGetValue(id,out var now))stage[id]=now;
        await ApplyStateDirectAsync(stage,"Crash diagnosis probe",ct);
        var exe=s.Paths.ExecutablePath;
        using var process=ProcessDebug.Start(new ProcessStartInfo(exe){WorkingDirectory=s.Paths.GameRoot,UseShellExecute=true}, "game-crash-probe");
        var delay=Task.Delay(TimeSpan.FromSeconds(12),ct);var exit=process.WaitForExitAsync(ct);var completed=await Task.WhenAny(delay,exit);
        if(completed==exit)return true;
        try{process.Kill(true);await process.WaitForExitAsync(ct);}catch(InvalidOperationException){}
        return false;
    }

    private async Task ApplyStateDirectAsync(Dictionary<string,(bool enabled,int priority)> state,string description,CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var snap=await s.PlannerSnapshots.LoadAsync(ct);
        var staged=snap.Mods.Select(m=>state.TryGetValue(m.Id,out var v)?m with{Enabled=v.enabled,Priority=v.priority}:m with{Enabled=false}).ToArray();
        var plan=await Task.Run(()=>s.Planner.Build(snap with{Mods=staged}),ct);
        if(plan.IsBlocked)throw new InvalidOperationException("Automatic diagnosis hit a blocking structural conflict and stopped without guessing.");
        var dependencyBlockers=await GetDependencyBlockersAsync(state,plan,ct);
        if(dependencyBlockers.Length>0)
            throw new InvalidOperationException(description+" blocked by dependency preflight before any game file was changed. "+DescribeDependencyBlockers(dependencyBlockers));
        var result=await s.Executor.ApplyAsync(plan,description,state,ct:ct);
        if(!result.Success)throw result.Exception??new InvalidOperationException(result.Message);
    }

    [RelayCommand]
    private async Task LaunchSafeMode()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunBusy("game.safe-mode","Safe mode",$"Temporarily removing manager-controlled mods, launching {s.Paths.Game.DisplayName}, then restoring your applied configuration after the game exits…",false,async ct=>
        {
            if(s.ProcessGuard.GetKnownBlockers().Count>0)throw new InvalidOperationException($"{s.Paths.Game.DisplayName} is already running.");
            if (!File.Exists(s.Paths.ExecutablePath))
                throw new FileNotFoundException("The registered game executable is unavailable.", s.Paths.ExecutablePath);
            await s.Backups.CreateAsync("pre-vanilla-launch",ct);
            var snap=await s.PlannerSnapshots.LoadAsync(ct);
            var none=snap.Mods.Select(m=>m with{Enabled=false}).ToArray();
            var offPlan=await Task.Run(()=>s.Planner.Build(snap with{Mods=none}),ct);
            var off=await s.Executor.ApplyAsync(offPlan,"Enter safe mode",ct:ct);
            if(!off.Success)throw off.Exception??new InvalidOperationException(off.Message);

            Process process;
            try
            {
                process = ProcessDebug.Start(new ProcessStartInfo(s.Paths.ExecutablePath)
                    { WorkingDirectory = s.Paths.GameRoot, UseShellExecute = true }, "game-safe-mode-launch");
            }
            catch (Exception launchError) when (launchError is System.ComponentModel.Win32Exception
                or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                try
                {
                    await RestoreSafeModeFilesAsync(snap, offPlan, CancellationToken.None);
                }
                catch (Exception restoreError)
                {
                    throw new AggregateException("The game could not start and the applied setup could not be restored.",
                        launchError, restoreError);
                }
                throw new InvalidOperationException("The game could not start. The applied setup was restored. " +
                    launchError.Message, launchError);
            }
            using (process) await process.WaitForExitAsync(ct);
            await ValidateSafeModeRestoreAsync(ct);
            await RestoreSafeModeFilesAsync(snap, offPlan, ct);
            StatusText="Safe mode ended and the applied mod configuration was restored.";
        });
    }

    private async Task ValidateSafeModeRestoreAsync(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var restoreSnap=await s.PlannerSnapshots.LoadAsync(ct);
        var restore=await Task.Run(()=>s.Planner.Build(restoreSnap),ct);
        if(restore.IsBlocked)throw new InvalidOperationException("The previous mod configuration now has a blocking conflict; safe-mode restore stopped without guessing.");
        var restoreState=restoreSnap.Mods.ToDictionary(m=>m.Id,m=>(m.Enabled,m.Priority),StringComparer.OrdinalIgnoreCase);
        var restoreDependencyBlockers=await GetDependencyBlockersAsync(restoreState,restore,ct);
        if(restoreDependencyBlockers.Length>0)
            throw new InvalidOperationException("Restore after safe mode blocked by dependency preflight. "+DescribeDependencyBlockers(restoreDependencyBlockers));
    }

    private async Task RestoreSafeModeFilesAsync(PlannerSnapshot before, DeploymentPlan removed, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // Reverse just the temporary removals. Other enabled packages may never
        // have been applied, and their saved choices must survive a failed launch.
        var changes = removed.Changes.Select(change =>
        {
            var previous = before.CurrentManifest[change.Path];
            return new DeploymentChange(change.Sequence,
                change.AfterBlobSha256 is null ? ChangeKind.Add : ChangeKind.Replace, change.Path,
                change.AfterBlobSha256, previous.BlobSha256, null, previous.ProviderModId,
                change.AfterBlobSha256, previous.RuleId) { RequireAbsent = change.AfterBlobSha256 is null };
        }).ToArray();
        var restore = new DeploymentPlan(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, changes, [], []);
        var restored = await s.Executor.ApplyAsync(restore, "Restore after safe mode",
            parentOperationId: removed.Id, ct: ct);
        if (!restored.Success) throw restored.Exception ?? new InvalidOperationException(restored.Message);
    }

    [RelayCommand]
    private async Task ChooseConflictOption(string? winnerToken)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var conflict=SelectedConflict;
        if(conflict is null||string.IsNullOrWhiteSpace(winnerToken)){StatusText="Select a direct replacement and a winner first.";return;}
        if(!conflict.Options.Any(o=>StringComparer.OrdinalIgnoreCase.Equals(o.Token,winnerToken))){StatusText="That option is no longer part of the selected conflict.";return;}

        suppressChanged=true;
        try
        {
            foreach(var option in conflict.Options)SetConflictToken(option.Token,StringComparer.OrdinalIgnoreCase.Equals(option.Token,winnerToken));
        }
        finally{suppressChanged=false;Changed();}

        await RefreshAnalysis(CancellationToken.None);
        var chosen=conflict.Options.First(o=>StringComparer.OrdinalIgnoreCase.Equals(o.Token,winnerToken));
        StatusText=$"Selected '{chosen.DisplayName}' for this conflict.";
        OnModChoiceChanged();
        await s.Timeline.RecordAsync("choice.conflict",AutomationSeverity.Info,$"User chose {chosen.DisplayName} for {conflict.Scope}.",new{conflict.BundleKey,chosen.Token,chosen.DisplayName},CancellationToken.None);
    }

    [RelayCommand]
    private async Task ChainConflictFamily(string? mainToken)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"mainToken={mainToken ?? "<null>"}");
        var conflict=SelectedConflict;
        if(conflict is null||string.IsNullOrWhiteSpace(mainToken)){StatusText="Select a conflict and the package that should be the family main first.";return;}
        var mainOption=conflict.Options.FirstOrDefault(o=>StringComparer.OrdinalIgnoreCase.Equals(o.Token,mainToken));
        if(mainOption is null){StatusText="That package is no longer part of the selected conflict.";return;}
        var memberPriority=Mods.SelectMany(x=>x.Members).ToDictionary(x=>x.Id,x=>x.Priority,StringComparer.OrdinalIgnoreCase);
        var childOptions=conflict.Options
            .Where(o=>!StringComparer.OrdinalIgnoreCase.Equals(o.Token,mainToken))
            .OrderBy(o=>o.MemberIds.Select(id=>memberPriority.GetValueOrDefault(id)).DefaultIfEmpty().Max())
            .ThenBy(o=>o.DisplayName,StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var childGroups=childOptions.Select(o=>(IReadOnlyList<string>)o.MemberIds.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()).ToArray();
        var childIds=childGroups.SelectMany(x=>x).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(childIds.Length==0){StatusText="There are no other conflicting packages to chain under this main mod.";return;}

        var mainIds=mainOption.MemberIds.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var descriptors=Mods.SelectMany(x=>x.Members).Where(m=>mainIds.Contains(m.Id,StringComparer.OrdinalIgnoreCase)).ToArray();
        var mainMemberId=descriptors
            .OrderBy(LogicalModFamilies.CompositionRank)
            .ThenBy(x=>x.Id,StringComparer.OrdinalIgnoreCase)
            .Select(x=>x.Id)
            .FirstOrDefault()??mainIds.First();
        var staged=CaptureStage();

        await RunBusy("family.manual-chain","Saving Mod Relationship",$"Treating '{mainOption.DisplayName}' as the main mod and attaching {childIds.Length} package(s) as add-ons…",true,async ct=>
        {
            var familyId=await s.Database.ChainManualFamilyAsync(mainMemberId,mainIds,childGroups,mainOption.DisplayName,ct);
            await ReloadMods(ct);

            // Family regrouping rebuilds the logical rows; restore the user's pending enable/disable
            // state so manually correcting a relationship never discards unrelated staged work.
            suppressChanged=true;
            try
            {
                foreach(var row in Mods)row.ApplyProfileState(staged);
            }
            finally{suppressChanged=false;Changed();}

            await RefreshAnalysis(ct);
            StatusText=$"Saved '{mainOption.DisplayName}' as the main mod with {childIds.Length} add-on package(s). The manager will remember this relationship for future conflict checks.";
            RequestRuleApply();
            await s.Timeline.RecordAsync("family.manual-chain",AutomationSeverity.Info,$"User chained conflicting packages under {mainOption.DisplayName}.",new{conflict.BundleKey,familyId,mainMemberId,mainIds,childGroups},ct);
        });
    }

    [RelayCommand]
    private async Task SeparateConflictFamily(string? memberToken)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"memberToken={memberToken ?? "<null>"}");
        var conflict = SelectedConflict;
        if (conflict is null || string.IsNullOrWhiteSpace(memberToken))
        {
            StatusText = "Select a source package to separate from the incorrect grouping.";
            return;
        }
        var option = conflict.Options.FirstOrDefault(o =>
            o.CanSeparate && StringComparer.OrdinalIgnoreCase.Equals(o.Token, memberToken));
        if (option is null || !memberToken.StartsWith("member:", StringComparison.OrdinalIgnoreCase))
        {
            StatusText = "Separation is available only for individual packages currently grouped together.";
            return;
        }
        var memberId = memberToken["member:".Length..];
        var group = Mods.FirstOrDefault(row => row.IsComposite && row.ContainsMember(memberId));
        if (group is null)
        {
            StatusText = "That family has changed. Refresh and review the packages again.";
            return;
        }

        if (MessageBox.Show(
                $"Separate '{option.DisplayName}' from '{group.DisplayName}'?\n\n" +
                "This only corrects the saved grouping and its generated family overlay rules. " +
                "Other explicit conflict rules, source archives, installed files and pending toggles remain intact. " +
                "If the packages really target the same assets, a conflict may still need your choice.",
                "Separate incorrectly grouped mods", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var staged = CaptureStage();
        await RunBusy("family.separate", "Separating Mod Packages",
            $"Separating '{option.DisplayName}' from its saved logical family…", true, async ct =>
            {
                // Never apply a stale UI selection after the family changed in storage.
                var currentMods = await s.Database.GetModsAsync(ct);
                var currentFiles = await s.Database.GetModFilesAsync(ct);
                var currentGroup = LogicalModFamilies.Build(currentMods, currentFiles, s.Paths.Game)
                    .FirstOrDefault(family => family.Members.Count > 1 &&
                        family.Members.Any(member =>
                            member.Id.Equals(memberId, StringComparison.OrdinalIgnoreCase)));
                if (currentGroup is null ||
                    !currentGroup.Members.Select(member => member.Id).ToHashSet(StringComparer.OrdinalIgnoreCase)
                        .SetEquals(group.Members.Select(member => member.Id)))
                    throw new InvalidOperationException("The saved family members changed during review. Refresh before separating them.");

                await s.Database.SeparateLogicalMemberAsync(memberId, ct);
                await ReloadMods(ct);
                suppressChanged = true;
                try
                {
                    foreach (var row in Mods) row.ApplyProfileState(staged);
                }
                finally { suppressChanged = false; Changed(); }

                await RefreshAnalysis(ct);
                StatusText = $"Separated '{option.DisplayName}' from its logical family. Review any remaining actual file conflicts before applying changes.";
                RequestRuleApply();
            await s.Timeline.RecordAsync("family.manual-separate", AutomationSeverity.Info,
                    $"User separated incorrectly grouped source package '{option.DisplayName}'.",
                    new { conflict.BundleKey, memberId }, ct);
            });
    }

    private void SetConflictToken(string token,bool enabled)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(token.StartsWith("member:",StringComparison.OrdinalIgnoreCase))
        {
            var memberId=token["member:".Length..];
            var row=Mods.FirstOrDefault(x=>x.ContainsMember(memberId));
            row?.SetMemberEnabled(memberId,enabled);
            return;
        }
        var logical=Mods.FirstOrDefault(x=>StringComparer.OrdinalIgnoreCase.Equals(x.Id,token));
        if(logical is not null)logical.StagedEnabled=enabled;
    }

    private sealed record LogicalMemberIdentity(string MemberId,string LogicalId,string LogicalName,string? PreviewPath);
    private sealed record LogicalRowIdentity(string Id,string Name,bool Enabled,bool NeedsRevalidation,string? PreviewPath);
    private sealed class ChoiceAccumulator(string bundleKey)
    {
        public string BundleKey{get;}=bundleKey;
        public HashSet<string> Paths{get;}=new(StringComparer.OrdinalIgnoreCase);
        public List<ConflictDecision> Conflicts{get;}=[];
        public Dictionary<string,ConflictOptionRow> Options{get;}=new(StringComparer.OrdinalIgnoreCase);
    }

    private enum ForegroundFeedback { None, Apply, Launch }

    private void ReportForegroundFeedback(ForegroundFeedback feedback,string message)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(feedback==ForegroundFeedback.Apply)ApplyFeedback=message;
        else if(feedback==ForegroundFeedback.Launch)LaunchFeedback=message;
        StatusText=message;
        FooterText=string.Empty;
    }

    private void ReportForegroundRefusal(ForegroundFeedback feedback,string reason)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(feedback==ForegroundFeedback.None)return;
        var pending=feedback==ForegroundFeedback.Apply?" Your changes are still pending.":string.Empty;
        ReportForegroundFeedback(feedback,$"{feedback} blocked. {reason}{pending}");
    }

    private async Task RunBusy(string operationName,string title,string detail,bool cancellable,Func<CancellationToken,Task> action,bool rethrowOnFailure=false,ForegroundFeedback feedback=ForegroundFeedback.None)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"operation={operationName}; title={title}; cancellable={cancellable}");
        if(!programUpdateHandoffGate.TryBeginForeground())
        {
            PreserveDeniedAutomaticChange(operationName);
            MasterDebugLog.Write("UI-COMMAND", $"IGNORED operation={operationName}; updater handoff or another foreground operation owns the gate");
            ReportForegroundRefusal(feedback,"Wait for the current operation or program update to finish, then retry.");
            if(rethrowOnFailure)throw new InvalidOperationException($"Startup operation {operationName} could not acquire the foreground gate.");
            return;
        }
        if(BusyVisibility==Visibility.Visible)
        {
            programUpdateHandoffGate.EndForeground();
            PreserveDeniedAutomaticChange(operationName);
            MasterDebugLog.Write("UI-COMMAND", $"IGNORED operation={operationName}; another operation is already busy");
            ReportForegroundRefusal(feedback,"Wait for the current operation to finish, then retry.");
            if(rethrowOnFailure)throw new InvalidOperationException($"Startup operation {operationName} was blocked by an existing foreground operation.");
            return;
        }
        busyCts=new CancellationTokenSource();
        BusyTitle=title;BusyDetail=detail;
        if(feedback==ForegroundFeedback.Apply)ReportForegroundFeedback(feedback,$"Checking {StagedCount} pending mod change(s)…");
        else if(feedback==ForegroundFeedback.Launch)ReportForegroundFeedback(feedback,"Checking game and mod readiness…");
        BusyProgressIndeterminate=true;BusyProgressPercent=0;BusyProgressSummary=string.Empty;
        BusyItemProgressVisibility=Visibility.Collapsed;BusyItemProgressPercent=0;BusyItemProgressLabel=string.Empty;
        BusyElapsedText="Elapsed: 0s";BusyOperationId=string.Empty;
        CancelVisibility=cancellable?Visibility.Visible:Visibility.Collapsed;CriticalOperation=!cancellable;BusyVisibility=Visibility.Visible;
        var sw=Stopwatch.StartNew();
        var ticker=new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
        ticker.Tick+=(_,_) =>
        {
            BusyElapsedText=$"Elapsed: {sw.Elapsed.TotalSeconds:F0}s";
            if ((int)sw.Elapsed.TotalSeconds % 10 == 0)
                MasterDebugLog.Write("UI-PROGRESS",
                    $"operation={operationName}; elapsedMs={sw.Elapsed.TotalMilliseconds:F0}; phase={BusyDetail}; percent={(BusyProgressIndeterminate ? "unknown" : BusyProgressPercent.ToString("F1",CultureInfo.InvariantCulture))}");
        };
        var startingFileRevision = s.Executor.CommittedFileRevision;
        ticker.Start();
        try
        {
            await s.Telemetry.TrackAsync(operationName,async(id,ct)=>
            {
                BusyOperationId="Operation ID: "+id;
                MasterDebugLog.Write("UI-CORRELATION",
                    $"operation={operationName}; telemetryId={id}; masterTraceId={MasterDebugLog.CurrentOperationId}");
                await action(ct);
            },new Dictionary<string,object?>{{"title",title},{"stagedMods",StagedCount}},busyCts.Token);
            if(feedback==ForegroundFeedback.None)FooterText=$"{title} finished in {sw.Elapsed.TotalSeconds:F1}s";
        }
        catch(OperationCanceledException)
        {
            var message=feedback==ForegroundFeedback.Launch
                ?"Launch check cancelled. Check whether the game is running before retrying."
                :$"{title} cancelled.";
            if(feedback!=ForegroundFeedback.None)ReportForegroundFeedback(feedback,message);
            else StatusText=FooterText=message;
            if(rethrowOnFailure)throw;
        }
        catch(Exception ex)
        {
            var assessment=ExceptionPolicy.Assess(ex);
            var message=$"{assessment.UserSummary} {ex.Message}";
            if(feedback!=ForegroundFeedback.None)ReportForegroundFeedback(feedback,message);
            else
            {
                StatusText=message;
                FooterText=$"{title} failed — {assessment.Category}";
            }
            s.Log.Error(ex,"UI operation {Operation} failed with category {Category}",operationName,assessment.Category);
            if(rethrowOnFailure)throw;
        }
        finally
        {
            ticker.Stop();
            if (s.Executor.CommittedFileRevision != startingFileRevision) InvalidateLocalInventory();
            BusyVisibility=Visibility.Collapsed;CancelVisibility=Visibility.Collapsed;CriticalOperation=false;
            busyCts?.Dispose();busyCts=null;OnPropertyChanged(nameof(HeaderSummary));
            programUpdateHandoffGate.EndForeground();
            ScheduleAutomaticChanges();
        }
    }

    public void Dispose()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if(disposed)return;
        disposed=true;
        s.ChangeHints.HintsAvailable-=OnManagedLibraryHint;
        DisposeAutoSorting();
        backgroundCts.Cancel();
        backgroundCts.Dispose();
        busyCts?.Cancel();
        busyCts?.Dispose();
        busyCts=null;
        searchCts?.Cancel();
        searchCts?.Dispose();
        searchCts=null;
        DisposeCatalogRuntime();
        GC.SuppressFinalize(this);
    }

}
