using System.ComponentModel;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MhwModManager.App.ViewModels;

// A recycled cell can inherit the next item before the read-only row template replaces it.
// WPF calls CanExecute during that transition even when the review button is collapsed.
public sealed class ManagedChoiceParameterConverter : System.Windows.Data.IValueConverter
{
    public static ManagedChoiceParameterConverter Instance { get; } = new();

    public object? Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return value as ModRowViewModel;
    }

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        using var trace = MasterDebugLog.BeginMethod();
        throw new NotSupportedException("Review command parameters are one-way.");
    }
}

public sealed class ExternalLibraryItemConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return value is ExternalLibraryReference;
    }

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return System.Windows.Data.Binding.DoNothing;
    }
}

public sealed partial class MainWindowViewModel
{
    public IReadOnlyList<LocalModLocation> LocalModLocations { get; private set; } = [];
    public string LocalModInventoryStatus { get; private set; } = "Checking registered game folders and Workshop libraries…";

    [ObservableProperty] private LocalModLocation? selectedInstalledFile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleLocalModLocations))]
    private string localModQuery = "";

    public IEnumerable<LocalModLocation> VisibleLocalModLocations
    {
        get
        {
            using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
            var query = LocalModQuery.Trim();
            return query.Length == 0 ? LocalModLocations : LocalModLocations.Where(row =>
                row.Game.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.LibraryStatus.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.Evidence.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.Location.Contains(query, StringComparison.OrdinalIgnoreCase));
        }
    }

    private readonly ObservableRangeCollection<object> libraryRows = [];
    public ICollectionView LibraryView { get; }
    public string LibraryCountLabel
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            var references = libraryRows.Count - Mods.Count;
            var installed = libraryRows.OfType<ExternalLibraryReference>().Count(row => row.IsExternalInstall);
            if (installed > 0)
            {
                var remaining = references - installed;
                return $"{Mods.Count} managed · {installed} on disk" +
                    (remaining > 0 ? $" · {remaining} read-only" : string.Empty);
            }
            return references > 0 ? $"{Mods.Count} managed · {references} read-only" : InstalledCountLabel;
        }
    }
    public int VisibleLibraryCount
    {
        get
        {
            using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
            return LibraryView.Cast<object>().Count();
        }
    }
    private IReadOnlyList<CnsLibraryRow> cnsRows = [];
    private NestedReviewInventory[] nestedReviews = [];
    private IReadOnlyList<ExternalLibraryReference> localPackageRows = [];
    private IReadOnlyList<ExternalLibraryReference>? previousLibrary;
    public bool CheckingDiscoveredLibrary { get; private set; } = true;

    private async Task RestoreDiscoveredLibraryAsync(CancellationToken ct)
    {
        using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
        var previous = await Task.Run(() => s.GameRegistry.LoadDiscoveredLibrary(s.Paths.Game), ct);
        ct.ThrowIfCancellationRequested();
        if (!CheckingDiscoveredLibrary || previous.Count == 0) return;
        previousLibrary = previous.Select(row => row with { IsExternalInstall = false, OwnerLabel = "Previously discovered · checking source" }).ToArray();
        RebuildLibraryRows();
    }

    private ExternalLibraryReference? selectedExternal;
    public object? SelectedLibraryItem
    {
        get
        {
            using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
            return (object?)SelectedMod ?? selectedExternal;
        }
        set
        {
            using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
            if (ReferenceEquals(value, SelectedLibraryItem)) return;
            var previousMod = SelectedMod;
            selectedExternal = value as ExternalLibraryReference;
            SelectedMod = value as ModRowViewModel;
            if (previousMod == SelectedMod) OnPropertyChanged(nameof(SelectedLibraryItem));
        }
    }

    private void RebuildLibraryRows()
    {
        using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
        var sources = Mods.SelectMany(row => row.Members.Concat(row.ArchivedMembers)).Select(mod => mod.SourcePath).ToHashSet(PathRules.Comparer);
        var rows = (previousLibrary ?? localPackageRows).Where(row => !row.Locations.Any(sources.Contains));
        var outfits = CnsPackageLayout.SupportsProfile(s.Paths.Game) ? ProjectCnsRows(Mods, cnsRows) : [];
        var unindexed = s.Paths.Game.AdapterId.Equals("unreal-paks", StringComparison.OrdinalIgnoreCase)
            ? ProjectNestedReviews(Mods, nestedReviews) : [];
        var selection = SelectedLibraryItem as ExternalLibraryReference;
        libraryRows.ReplaceAll(Mods.Cast<object>().Concat(rows).Concat(outfits).Concat(unindexed));
        if (selection is not null)
        {
            // A rescan replaces the objects. Never leave stale details or select a different kind of entry.
            SelectedLibraryItem = LibraryView.OfType<ExternalLibraryReference>().FirstOrDefault(item =>
                item.GetType() == selection.GetType() && PathRules.Comparer.Equals(item.ItemId, selection.ItemId));
        }
        OnPropertyChanged(nameof(InstalledCount));
        OnPropertyChanged(nameof(InstalledCountLabel));
        OnPropertyChanged(nameof(LibraryCountLabel));
        OnPropertyChanged(nameof(AllViewLabel));
        OnPropertyChanged(nameof(VisibleLibraryCount));
    }

    internal static NestedReviewItem[] ProjectNestedReviews(IEnumerable<ModRowViewModel> mods,
        IReadOnlyList<NestedReviewInventory> inventory)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var sources = mods.SelectMany(m => m.Members).Select(m => NestedReviewInventory.SourceKey(m.SourcePath))
            .ToHashSet(PathRules.Comparer);
        var byParent = inventory.Where(i => i.Tracked.All(sources.Contains) &&
                sources.Count(p => p.StartsWith(i.Source + System.IO.Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase)) == i.Tracked.Length)
            .ToDictionary(i => i.Source, PathRules.Comparer);
        var items = new List<NestedReviewItem>();
        foreach (var mod in mods)
        {
            mod.NestedReview = mod.Members is [{ RequiresLayoutReview: true }] && !mod.HasUnavailableSource
                ? byParent.GetValueOrDefault(NestedReviewInventory.SourceKey(mod.SourcePath)) : null;
            if (mod.NestedReview is { } review) items.AddRange(review.Items);
        }
        return items.DistinctBy(i => i.Stem, PathRules.Comparer).ToArray();
    }

    private bool FilterLibraryItem(object item)
    {
        using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
        if (item is NestedReviewItem review)
            return MatchesNestedReview(review, FrameworkFilter, CategoryFilter, ModViewMode, SearchText);
        if (item is CnsLibraryRow outfit)
            return MatchesCnsRow(outfit, FrameworkFilter, CategoryFilter, ModViewMode, SearchText);
        if (item is ModRowViewModel package && !string.IsNullOrWhiteSpace(SearchText) &&
            package.CnsInventoryHint is not null && cnsRows.Any(row => row.BundledSource is not null &&
                package.Members.Any(member => PathRules.Comparer.Equals(member.SourcePath, row.BundledSource)) &&
                MatchesCnsRow(row, FrameworkFilter, CategoryFilter, ModViewMode, SearchText))) return true;
        if (item is not ExternalLibraryReference external) return FilterMod(item);
        if (!PathRules.Comparer.Equals(FrameworkFilter, AllFrameworks) &&
            !(FrameworkFilter == ModFrameworkEvidence.ReShade && external.ItemId == ModFrameworkEvidence.ReShade) &&
            !ModFrameworkEvidence.Classify(s.Paths.Game, external.Locations.Select(path =>
                System.IO.Path.GetRelativePath(s.Paths.Game.GameRoot, path))).Contains(FrameworkFilter, PathRules.Comparer))
            return false;
        var query = SearchText.Trim();
        var onDisk = external.IsExternalInstall;
        var cns = CategoryFilter == "CNS" && external.Locations.Any(path => System.IO.Path.IsPathFullyQualified(path) && CnsPackageLayout.IsSidecarTarget(s.Paths.Game,
            "root\\" + System.IO.Path.GetRelativePath(s.Paths.Game.GameRoot,path)));
        return (ModViewMode == "All" || (ModViewMode == "Enabled" && onDisk && !CheckingDiscoveredLibrary)) &&
            (PathRules.Comparer.Equals(CategoryFilter, AllCategories) || cns) && (external.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || external.ItemId.Contains(query, StringComparison.OrdinalIgnoreCase)
            || external.OwnerLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
            || external.SourceSummary.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    internal static CnsLibraryRow[] ProjectCnsRows(IEnumerable<ModRowViewModel> mods, IReadOnlyList<CnsLibraryRow> inventory)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var managed = mods.SelectMany(row => row.Members).Select(m => m.SourcePath).ToHashSet(PathRules.Comparer);
        var leaves = mods.SelectMany(row => row.Members).Where(CnsLeafPackage.IsLeaf).ToArray();
        var parts = leaves.Where(m => m.Id.StartsWith(CnsLeafPackage.PartPrefix,StringComparison.Ordinal))
            .Select(m => m.SourcePath).ToHashSet(PathRules.Comparer);
        var folders = leaves.Select(m => m.SourcePath).ToHashSet(PathRules.Comparer);
        var bundles = inventory.Where(row => row.BundledSource is not null && managed.Contains(row.BundledSource))
            .ToLookup(row => row.BundledSource!, PathRules.Comparer);
        var outfits = inventory.Where(row => row.Sources.All(managed.Contains) &&
            (row.BundledSource is null || !bundles.Contains(row.BundledSource)) &&
            (row.NeedsReview && !row.TrailingCommasOnly || !row.Files.All(file => parts.Contains(file) ||
                !row.NeedsReview && folders.Contains(System.IO.Path.GetDirectoryName(file)!)))).ToArray();
        var bySource = outfits.SelectMany(row => row.Sources.Select(path => (path, row)))
            .ToLookup(pair => pair.path, pair => pair.row, PathRules.Comparer);
        foreach (var mod in mods)
        {
            var count = mod.Members.SelectMany(member => bySource[member.SourcePath]).Distinct().Count();
            var bundled = mod.Members.Sum(member => bundles[member.SourcePath].Count());
            mod.CnsInventoryHint = bundled > 0 ? $"CNS - {bundled} definitions included in this package" :
                count == 0 ? null : $"CNS collection · {count} entries";
        }
        return outfits;
    }

    internal static bool MatchesNestedReview(NestedReviewItem item, string framework, string category, string mode, string search)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (mode is not ("All" or "Issues" or "LayoutReview") || framework != AllFrameworks ||
            category is not (AllCategories or "Needs layout review")) return false;
        var query = search.Trim();
        return query.Length == 0 || item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Reason.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Files.Any(file => file.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool MatchesCnsRow(CnsLibraryRow row, string framework, string category, string mode, string search)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (mode != "All" && !(mode == "Issues" && row.NeedsReview)) return false;
        if (framework != AllFrameworks && !PathRules.Comparer.Equals(framework, AutoCategoryService.CnsCategoryName)) return false;
        if (category != AllCategories && !PathRules.Comparer.Equals(category, AutoCategoryService.CnsCategoryName)) return false;
        var query = search.Trim();
        return query.Length == 0 || row.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.ItemId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.OwnerLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Locations.Any(file => file.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    internal static IReadOnlyList<CnsLibraryRow> DiscoverCnsRows(string home, GameProfile game,
        IReadOnlyList<GameProfile> registered, IEnumerable<string> paths, CancellationToken ct,
        Action<Exception>? onFailure = null)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!CnsPackageLayout.SupportsProfile(game)) return [];
        var roots = new HashSet<string>(PathRules.Comparer);
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                _ = ModLayoutPreview.InspectionRoot(home, path, game, registered);
                roots.Add(path);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or
                System.IO.InvalidDataException or ArgumentException or InvalidOperationException)
            {
                // Unavailable and external sources stay with their original owning rows.
            }
        }
        // Scan each tracked tree once. A nested catalog entry may also be the only tracked source.
        var outer = roots.Where(path =>
        {
            for (var parent = System.IO.Directory.GetParent(path); parent is not null; parent = parent.Parent)
                if (roots.Contains(parent.FullName)) return false;
            return true;
        });
        return CnsLibraryInventory.Read(outer, ct, onFailure);
    }

    private void RefreshLibraryFilters()
    {
        using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
        ModsView.Refresh();
        LibraryView.Refresh();
    }

    private HashSet<(string Id,string Path,string Name)>? catalogInventoryIdentities;
    private Task? localInventoryScan;
    private bool localInventoryChanged;
    private bool fullInventoryRequested;

    internal void RefreshAfterReturningToManager()
    {
        using var trace = MasterDebugLog.BeginMethod();
        // Reuse the queued current-game scan. Do not request imports or change pending state.
        // The first scan may already have passed the changed file. Invalidation
        // ignores pre-start activation and coalesces visits during any scan.
        InvalidateLocalInventory();
    }

    private void InvalidateLocalInventory()
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (disposed || localInventoryScan == null || backgroundCts.IsCancellationRequested) return;
        localInventoryChanged = true;
        _ = RefreshLocalModInventoryAsync(backgroundCts.Token);
    }

    private Task RefreshLocalModInventoryAsync(CancellationToken ct, bool fullVisit = false)
    {
        using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
        // A user may have added a file after the running scan enumerated its directory.
        // Multiple visits before that scan finishes share a single full follow-up pass.
        if (fullVisit) fullInventoryRequested = true;
        if (localInventoryScan is { IsCompleted: false }) return localInventoryScan;
        localInventoryScan = ScanUntilCurrentAsync(ct);
        return localInventoryScan;
    }

    private async Task ScanUntilCurrentAsync(CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        do
        {
            var currentOnly = localInventoryChanged && !fullInventoryRequested && !CheckingDiscoveredLibrary;
            fullInventoryRequested = false;
            localInventoryChanged = false;
            await ScanLocalModInventoryAsync(currentOnly,ct);
        } while ((localInventoryChanged || fullInventoryRequested) && !ct.IsCancellationRequested);
    }

    private async Task ScanLocalModInventoryAsync(bool currentOnly,CancellationToken ct)
    {
        using var __mhwTrace = MhwModManager.Core.MasterDebugLog.BeginMethod();
        try
        {
            // Keep readable rows and report once per scan, even when a whole directory is locked.
            Exception? firstFailure = null;
            Action<Exception> recordFailure = error => firstFailure ??= error;
            var (result, packages, outfits, reviews) = await Task.Run(async () =>
            {
                var result = currentOnly ? LocalModInventory.RefreshCurrentInstallation(LocalModLocations,s.Paths.Game,ct) : s.GameRegistry.ScanLocalMods(ct);
                var sources = await s.Database.GetModsAsync(ct);
                var paths = sources.Select(mod => mod.SourcePath).ToArray();
                var titles = new Dictionary<string,string>(PathRules.Comparer);
                var represented = await s.Adoption.RepresentedInventoryPathsAsync(result,sources,s.Executor.Destination,ct,titles);
                var sourceTitles = sources.GroupBy(mod=>mod.SourcePath,PathRules.Comparer)
                    .ToDictionary(group=>group.Key,group=>string.Join(", ",group.Select(mod=>mod.DisplayName)),PathRules.Comparer);
                var packages = LocalModInventory.RegisteredPackageLibrary(result, s.Paths.Game, paths, sourceTitles, titles, ct);
                represented.UnionWith(titles.Keys);
                var installed = LocalModInventory.InstalledPackages(result,s.Paths.Game,represented,ct);
                var workshop = LocalModInventory.WorkshopLibrary(result, s.Paths.Game.SteamAppId, paths);
                ct.ThrowIfCancellationRequested();
                var library = s.GameRegistry.ReconcileDiscoveredLibrary(s.Paths.Game,
                    workshop.Cast<ExternalLibraryReference>().Concat(packages).Concat(installed).ToArray(), result);
                try
                {
                    s.GameRegistry.SaveDiscoveredLibrary(s.Paths.Game, library);
                }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                {
                    await s.Telemetry.ReportBackgroundFailureAsync("Saving the discovered library for next startup", ex);
                }
                var references = library.SelectMany(row => row.Locations.Select(path => (path,row.DisplayName))).ToLookup(item=>item.path,item=>item.DisplayName,PathRules.Comparer);
                var annotated = result.Select(entry => entry with
                {
                    LibraryStatus = represented.Contains(entry.Location) ? "Managed deployment or package · " + titles.GetValueOrDefault(entry.Location) :
                        entry.PreviousProfileId == s.Paths.Game.Id ? "Previous installation" :
                        references.Contains(entry.Location) ? "External reference · " + string.Join(", ",references[entry.Location].Distinct()) :
                        entry.RegisteredProfileId != null && entry.RegisteredProfileId != s.Paths.Game.Id ? "Other game" : "Evidence only"
                }).ToArray();
                var unreal = s.Paths.Game.AdapterId.Equals("unreal-paks", StringComparison.OrdinalIgnoreCase);
                var registered = unreal || CnsPackageLayout.SupportsProfile(s.Paths.Game)
                    ? s.GameRegistry.Load().ToArray() : Array.Empty<GameProfile>();
                var children = DiscoverCnsRows(s.Paths.ToolRoot, s.Paths.Game, registered, paths, ct, recordFailure);
                var nested = unreal && sources.Any(m => m.RequiresLayoutReview)
                    ? NestedReviewInventory.Read(s.Paths.ToolRoot, s.Paths.Game, registered, sources,
                        await s.Database.GetModsAsync(true, ct), ct, recordFailure) : Array.Empty<NestedReviewInventory>();
                return (annotated, library, children, nested);
            }, ct);
            ct.ThrowIfCancellationRequested();
            CheckingDiscoveredLibrary = false;
            previousLibrary = null;
            OnPropertyChanged(nameof(CheckingDiscoveredLibrary));
            LocalModLocations = result;
            localPackageRows = packages;
            cnsRows = outfits;
            nestedReviews = reviews;
            RebuildLibraryRows();
            OnPropertyChanged(nameof(LocalModLocations));
            OnPropertyChanged(nameof(VisibleLocalModLocations));
            if (firstFailure is null)
                LocalModInventoryStatus = $"{result.Length:N0} inventory entries · checked {DateTime.Now:t}";
            else
            {
                var id = await s.Telemetry.ReportBackgroundFailureAsync("Checking installed files", firstFailure);
                if (ct.IsCancellationRequested) return;
                LocalModInventoryStatus = $"ERROR · Some files could not be inspected. Reopen Installed files to retry. Reference {id}";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException
            or System.Text.Json.JsonException or System.Data.Common.DbException or System.IO.InvalidDataException)
        {
            var id = await s.Telemetry.ReportBackgroundFailureAsync("Checking installed files", ex);
            if (ct.IsCancellationRequested) return;
            if (selectedExternal is CnsLibraryRow or NestedReviewItem) SelectedLibraryItem = null;
            cnsRows = [];
            nestedReviews = [];
            previousLibrary = (previousLibrary ?? localPackageRows).Select(row => row with { IsExternalInstall = false, OwnerLabel = "Previously discovered · verification unavailable" }).ToArray();
            CheckingDiscoveredLibrary = false;
            OnPropertyChanged(nameof(CheckingDiscoveredLibrary));
            RebuildLibraryRows();
            LocalModInventoryStatus = $"ERROR · Inventory scan incomplete. Reopen Installed files to retry. Reference {id}";
        }
        OnPropertyChanged(nameof(LocalModInventoryStatus));
    }
}
