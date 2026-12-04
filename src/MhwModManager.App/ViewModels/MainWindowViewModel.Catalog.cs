using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Diagnostics;
using MhwModManager.Storage;

namespace MhwModManager.App.ViewModels;

public sealed record CatalogSortChoice(CatalogSortOrder Order, string Label);

public sealed record CatalogModRow(CatalogMod Mod, bool IsStale)
{
    public string Name
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return Mod.Name;
        }
    }
    public string Author
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return string.IsNullOrWhiteSpace(Mod.Author) ? "Unknown" : Mod.Author;
        }
    }
    public string Provider
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return Mod.ProviderId.Trim().ToLowerInvariant() switch
            {
                "nexus" => "Nexus Mods",
                "gamebanana" => "GameBanana",
                "curseforge" => "CurseForge",
                _ => Mod.ProviderId
            };
        }
    }
    public string Version
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return string.IsNullOrWhiteSpace(Mod.Version) ? "—" : Mod.Version;
        }
    }
    public string Category
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return string.IsNullOrWhiteSpace(Mod.Category) ? "Uncategorized" : Mod.Category;
        }
    }
    public string Summary
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return Mod.Summary;
        }
    }
    public string Updated
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return Mod.UpdatedAt?.LocalDateTime.ToString("g", System.Globalization.CultureInfo.CurrentCulture) ?? "—";
        }
    }
    public string Downloads
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return Mod.Downloads?.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) ?? "—";
        }
    }
    public string CacheState
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return IsStale ? "Cached · refresh recommended" : "Current cache";
        }
    }
    public Uri? ThumbnailUri
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            if (!Uri.TryCreate(Mod.Thumbnail, UriKind.Absolute, out var uri)) return null;
            if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return null;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return null;
            if (!uri.IsDefaultPort && uri.Port != 443) return null;
            return uri;
        }
    }
}

public sealed record CatalogFileRow(CatalogModFile File)
{
    public string Name
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return File.Name;
        }
    }
    public string FileName
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return File.FileName;
        }
    }
    public string Version
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return string.IsNullOrWhiteSpace(File.Version) ? "—" : File.Version;
        }
    }
    public string Category
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return File.Category.ToString();
        }
    }
    public string Size
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return File.SizeBytes is long bytes ? FormatBytes(bytes) : "—";
        }
    }
    public string Uploaded
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return File.UploadedAt?.LocalDateTime.ToString("g", System.Globalization.CultureInfo.CurrentCulture) ?? "—";
        }
    }

    private static string FormatBytes(long value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (value < 1024) return $"{value} B";
        if (value < 1024L * 1024L) return $"{value / 1024d:F1} KiB";
        if (value < 1024L * 1024L * 1024L) return $"{value / 1024d / 1024d:F1} MiB";
        return $"{value / 1024d / 1024d / 1024d:F1} GiB";
    }
}

public sealed record CatalogOriginStatusRow(
    string ModId,
    string Provider,
    string ProviderModId,
    string ProviderFileId,
    string State,
    string Message);

public sealed record CatalogBrowseResultState(
    bool HasQuery,
    bool HasResults,
    string Title,
    string Detail)
{
    public static string FormatResultCountLabel(int visibleCount, bool hasAdditional)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentOutOfRangeException.ThrowIfNegative(visibleCount);
        return hasAdditional
            ? $"{visibleCount:N0}+ cached matches (first {visibleCount:N0} shown; use More Cached to browse others)"
            : $"{visibleCount} {(visibleCount == 1 ? "result" : "results")}";
    }

    public static CatalogBrowseResultState From(string? query, int resultCount, bool hasFilters = false)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var hasQuery = !string.IsNullOrWhiteSpace(query);
        var hasResults = resultCount > 0;
        if (hasResults) return new CatalogBrowseResultState(hasQuery, true, string.Empty, string.Empty);
        if (hasFilters)
            return new CatalogBrowseResultState(hasQuery, false, "No cached mods match these filters",
                "Change the provider or category, or use Reset Filters to show more cached results.");

        return hasQuery
            ? new CatalogBrowseResultState(
                true,
                false,
                "No mods match this search",
                "No matching results are in the local cache. Typing filters cached results; choose Search to query configured providers that support text search, or clear the search to return to all cached mods.")
            : new CatalogBrowseResultState(
                false,
                false,
                "No catalog mods yet",
                "Configured providers are checked automatically when you browse. Provider errors and configuration problems are reported separately.");
    }
}

public enum CatalogPresentationKind
{
    Idle,
    Loading,
    Fresh,
    Stale,
    PartialFailure,
    Unavailable,
    CachedOnly
}

public sealed record CatalogPresentationState(
    CatalogPresentationKind Kind,
    string Title,
    string Detail,
    bool CanRetry)
{
    public static CatalogPresentationState From(
        bool isLoading,
        bool providerAttempted,
        int configuredProviderCount,
        int successfulProviderCount,
        int failedProviderCount,
        int resultCount,
        int staleResultCount)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (isLoading)
        {
            return new CatalogPresentationState(
                CatalogPresentationKind.Loading,
                "Refreshing providers",
                "Keeping cached results visible while provider data refreshes.",
                false);
        }

        if (!providerAttempted)
        {
            return resultCount > 0
                ? new CatalogPresentationState(
                    CatalogPresentationKind.CachedOnly,
                    "Cached results ready",
                    staleResultCount > 0
                        ? $"{staleResultCount} cached result(s) may be stale. Providers are checked automatically on return."
                        : "Cached results are ready. Providers are checked automatically on return.",
                    false)
                : new CatalogPresentationState(
                    CatalogPresentationKind.Idle,
                    "Provider status not checked yet",
                    "Configured providers are checked automatically when you browse.",
                    false);
        }

        if (configuredProviderCount == 0)
        {
            return new CatalogPresentationState(
                CatalogPresentationKind.CachedOnly,
                "Cached-only mode",
                resultCount > 0
                    ? "No live catalog provider is configured for this game; cached results remain available."
                    : "No live catalog provider is configured for this game and no cached results are available yet.",
                false);
        }

        if (failedProviderCount > 0 && successfulProviderCount == 0)
        {
            return new CatalogPresentationState(
                CatalogPresentationKind.Unavailable,
                "Live providers unavailable",
                resultCount > 0
                    ? "Showing cached results because no configured provider refreshed successfully. Retry when provider access is available."
                    : "No configured provider refreshed successfully and there are no cached results to show. Retry when provider access is available.",
                true);
        }

        if (failedProviderCount > 0)
        {
            return new CatalogPresentationState(
                CatalogPresentationKind.PartialFailure,
                "Some providers unavailable",
                "Showing results from working providers and the local cache. Retry to check the failed sources.",
                true);
        }

        if (staleResultCount > 0)
        {
            return new CatalogPresentationState(
                CatalogPresentationKind.Stale,
                "Cached results may be stale",
                $"{staleResultCount} of {resultCount} visible result(s) are older than the refresh window. Providers are checked automatically on return.",
                false);
        }

        return new CatalogPresentationState(
            CatalogPresentationKind.Fresh,
            "Providers current",
            "The latest provider refresh completed without isolated failures.",
            false);
    }
}

public enum CatalogFilePresentationKind
{
    NotLoaded,
    Loading,
    Loaded,
    Empty,
    Failed
}

public sealed record CatalogFilePresentationState(
    CatalogFilePresentationKind Kind,
    string Title,
    string Detail,
    bool ShowFiles,
    bool CanRetry)
{
    public static CatalogFilePresentationState From(
        CatalogFilePresentationKind kind,
        int fileCount,
        string? failureDetail = null)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return kind switch
        {
            CatalogFilePresentationKind.Loading => new(
                kind,
                "Loading exact files",
                "Contacting the selected provider for current file identities. Installation stays unavailable until an exact file is selected.",
                false,
                false),
            CatalogFilePresentationKind.Loaded when fileCount > 0 => new(
                kind,
                $"{fileCount} exact provider file(s)",
                "Select the exact provider file you want to install.",
                true,
                false),
            CatalogFilePresentationKind.Empty => new(
                kind,
                "No installable files exposed",
                "This provider did not expose installable files for the selected mod. You can open the provider page for details or retry.",
                false,
                true),
            CatalogFilePresentationKind.Failed => new(
                kind,
                "Exact files could not be loaded",
                string.IsNullOrWhiteSpace(failureDetail)
                    ? "The provider request failed. Retry without losing the selected mod."
                    : failureDetail,
                false,
                true),
            _ => new(
                CatalogFilePresentationKind.NotLoaded,
                "Exact files not loaded",
                "Load exact files to choose what to install. The manager will not guess a provider file.",
                false,
                false)
        };
    }
}

public sealed partial class MainWindowViewModel
{
    private const int CatalogProviderRefreshLimit = 100;
    private const int CatalogVisibleResultLimit = 1000;

    private readonly System.Windows.Threading.Dispatcher catalogDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
    private HttpClient? catalogHttp;
    private CatalogRepository? catalogRepository;
    private CatalogSyncService? catalogSync;
    private InstalledCatalogOriginRepository? catalogOrigins;
    private InstalledCatalogOriginChecker? catalogOriginChecker;
    private CatalogAcquisitionService? catalogAcquisition;
    private IReadOnlyList<IModCatalogProvider>? catalogProviders;
    private DateTimeOffset lastCatalogRefresh;
    private bool CatalogIsFresh
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            return DateTimeOffset.UtcNow-lastCatalogRefresh<TimeSpan.FromMinutes(30);
        }
    }
    private readonly SemaphoreSlim catalogSyncGate = new(1, 1);
    private CancellationTokenSource? catalogQueryCts;
    private bool catalogProviderOperationInProgress;
    private bool catalogHasContinuation;
    private bool catalogHasMoreCachedMatches;
    private bool catalogProviderAttempted;
    private int catalogConfiguredProviderCount;
    private int catalogProviderSuccessCount;
    private int catalogProviderFailureCount;
    private string catalogProviderFailureDetails = string.Empty;
    private CatalogFilePresentationKind catalogFilePresentationKind = CatalogFilePresentationKind.NotLoaded;
    private string? catalogFileFailureDetail;

    public ObservableRangeCollection<CatalogModRow> CatalogItems { get; } = [];
    public ObservableRangeCollection<CatalogFileRow> CatalogFiles { get; } = [];
    public ObservableRangeCollection<CatalogOriginStatusRow> CatalogOriginStatuses { get; } = [];

    [ObservableProperty] private string catalogQuery = "";
    [ObservableProperty] private CatalogSortOrder catalogSort;
    [ObservableProperty] private string? catalogProviderId = "";
    [ObservableProperty] private string catalogCategory = "";
    private bool updatingCatalogFilters;
    private static readonly KeyValuePair<string, string> AllCatalogProviders = new("", "All providers");
    public ObservableRangeCollection<KeyValuePair<string, string>> CatalogProviderChoices { get; } = [AllCatalogProviders];

    public IReadOnlyList<CatalogSortChoice> CatalogSortChoices { get; } =
        Array.AsReadOnly<CatalogSortChoice>(
        [
            new(CatalogSortOrder.Default, "Default order"),
            new(CatalogSortOrder.Updated, "Recently updated"),
            new(CatalogSortOrder.Downloads, "Most downloaded"),
            new(CatalogSortOrder.Endorsements, "Most endorsed"),
            new(CatalogSortOrder.Name, "Name A–Z")
        ]);
    [ObservableProperty] private CatalogModRow? selectedCatalogItem;
    [ObservableProperty] private CatalogFileRow? selectedCatalogFile;
    [ObservableProperty] private string catalogStatusText = "Browse verified provider metadata without installing anything until you choose a file.";
    [ObservableProperty] private string catalogProviderSummary = "Providers not loaded yet.";

    public int CatalogItemCount
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CatalogItems.Count;
        }
    }
    public bool HasCatalogQuery
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CatalogBrowseResultState.From(CatalogQuery, CatalogItemCount).HasQuery;
        }
    }
    public bool HasCatalogResults
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CatalogBrowseResultState.From(CatalogQuery, CatalogItemCount).HasResults;
        }
    }
    public string CatalogEmptyTitle
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CatalogBrowseResultState.From(CatalogQuery, CatalogItemCount, HasCatalogFilters).Title;
        }
    }
    public string CatalogEmptyDetail
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CatalogBrowseResultState.From(CatalogQuery, CatalogItemCount, HasCatalogFilters).Detail;
        }
    }
    public bool HasCatalogFilters
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return !string.IsNullOrWhiteSpace(CatalogProviderId) || !string.IsNullOrWhiteSpace(CatalogCategory);
        }
    }
    public string CatalogCoverageSummary
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            var providers = catalogProviders ?? Array.Empty<IModCatalogProvider>();
            if (providers.Count == 0)
                return "Coverage: cached results only until a live provider is configured.";

            return "One-stop index coverage: " + string.Join(" · ", providers.Select(provider =>
            {
                var name = provider.DisplayName;
                if (string.Equals(provider.ProviderId, "nexus", StringComparison.OrdinalIgnoreCase))
                    return $"{name}: REST v3 trending feed only; full-catalog discovery requires a separately supported provider index";
                if (provider is IPagedModCatalogProvider)
                    return $"{name}: resumable browse pages indexed locally";
                if (provider.Capabilities.HasFlag(CatalogProviderCapabilities.Search))
                    return $"{name}: provider search indexed locally";
                return $"{name}: limited provider feed indexed locally";
            }));
        }
    }

    public string CatalogResultCountLabel
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CatalogBrowseResultState.FormatResultCountLabel(
                CatalogItemCount, catalogHasMoreCachedMatches);
        }
    }
    public Visibility CatalogResultsVisibility
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return HasCatalogResults ? Visibility.Visible : Visibility.Collapsed;
        }
    }
    public Visibility CatalogEmptyVisibility
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return HasCatalogResults ? Visibility.Collapsed : Visibility.Visible;
        }
    }
    public Visibility CatalogClearSearchVisibility
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return HasCatalogQuery ? Visibility.Visible : Visibility.Collapsed;
        }
    }
    public int CatalogStaleItemCount
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CatalogItems.Count(row => row.IsStale);
        }
    }

    private CatalogPresentationState CurrentCatalogPresentation
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CatalogPresentationState.From(
                catalogProviderOperationInProgress,
                catalogProviderAttempted,
                catalogConfiguredProviderCount,
                catalogProviderSuccessCount,
                catalogProviderFailureCount,
                CatalogItemCount,
                CatalogStaleItemCount);
        }
    }

    public string CatalogPresentationTitle
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CurrentCatalogPresentation.Title;
        }
    }

    public string CatalogPresentationDetail
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            var presentation = CurrentCatalogPresentation;
            if ((presentation.Kind == CatalogPresentationKind.Unavailable ||
                 presentation.Kind == CatalogPresentationKind.PartialFailure) &&
                !string.IsNullOrWhiteSpace(catalogProviderFailureDetails))
                return presentation.Detail + " " + catalogProviderFailureDetails;
            return presentation.Detail;
        }
    }

    public bool CanBrowseNexus
    {
        get { using var __mhwTrace = MasterDebugLog.BeginMethod(); return s.Paths.Game.NexusBrowseUri is not null; }
    }
    public bool CanBrowseGameBanana
    {
        get { using var __mhwTrace = MasterDebugLog.BeginMethod(); return s.Paths.Game.GameBananaBrowseUri is not null; }
    }
    public Visibility CatalogProviderWebLinksVisibility
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CanBrowseNexus || CanBrowseGameBanana ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public Visibility CatalogProviderRetryVisibility
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CurrentCatalogPresentation.CanRetry ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public Visibility CatalogLoadMoreVisibility
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return catalogHasContinuation && !HasCatalogQuery
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    public Visibility CatalogLoadMoreCachedVisibility
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return catalogHasMoreCachedMatches ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private CatalogFilePresentationState CurrentCatalogFilePresentation
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CatalogFilePresentationState.From(
                catalogFilePresentationKind,
                CatalogFiles.Count,
                catalogFileFailureDetail);
        }
    }

    public string CatalogFilePresentationTitle
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CurrentCatalogFilePresentation.Title;
        }
    }

    public string CatalogFilePresentationDetail
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CurrentCatalogFilePresentation.Detail;
        }
    }

    public Visibility CatalogFilesVisibility
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CurrentCatalogFilePresentation.ShowFiles ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public Visibility CatalogFileStateVisibility
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CurrentCatalogFilePresentation.ShowFiles ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public Visibility CatalogFileRetryVisibility
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CurrentCatalogFilePresentation.CanRetry ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public string CatalogInstallGuidance
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            if (SelectedCatalogItem is null) return "Select a mod before choosing an exact file to install.";
            if (SelectedCatalogFile is not null) return $"Ready to install {SelectedCatalogFile.Name}.";

            return catalogFilePresentationKind switch
            {
                CatalogFilePresentationKind.Loading => "Loading exact files. Installation will be available after you select one.",
                CatalogFilePresentationKind.Loaded => "Select one exact file above to enable installation.",
                CatalogFilePresentationKind.Empty => "No installable exact file is available. Retry loading files or open the provider page.",
                CatalogFilePresentationKind.Failed => "Exact files could not be loaded. Retry loading files before installing.",
                _ => "Load exact files first, then select the provider file you want to install."
            };
        }
    }

    private void SetCatalogFilePresentation(CatalogFilePresentationKind kind, string? failureDetail = null)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"kind={kind}");
        catalogFilePresentationKind = kind;
        catalogFileFailureDetail = failureDetail;
        OnPropertyChanged(nameof(CatalogFilePresentationTitle));
        OnPropertyChanged(nameof(CatalogFilePresentationDetail));
        OnPropertyChanged(nameof(CatalogFilesVisibility));
        OnPropertyChanged(nameof(CatalogFileStateVisibility));
        OnPropertyChanged(nameof(CatalogFileRetryVisibility));
        OnPropertyChanged(nameof(CatalogInstallGuidance));
    }

    public int CatalogOriginAttentionCount
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CatalogOriginStatuses.Count(row =>
                !string.Equals(row.State, InstalledCatalogOriginCheckState.Current.ToString(), StringComparison.OrdinalIgnoreCase));
        }
    }

    partial void OnCatalogQueryChanged(string value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        QueueCatalogCacheRefresh(debounce: true);
    }

    partial void OnCatalogSortChanged(CatalogSortOrder value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        QueueCatalogCacheRefresh(debounce: false);
    }

    partial void OnCatalogProviderIdChanged(string? value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!updatingCatalogFilters) QueueCatalogCacheRefresh(debounce: false);
    }

    partial void OnCatalogCategoryChanged(string value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!updatingCatalogFilters) QueueCatalogCacheRefresh(debounce: true);
    }

    private void QueueCatalogCacheRefresh(bool debounce)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // Cached continuation belongs to the previous selection until
        // the new first page finishes. Hide it immediately.
        catalogHasMoreCachedMatches = false;
        NotifyCatalogResultState();
        catalogQueryCts?.Cancel();
        catalogQueryCts?.Dispose();
        var cts = catalogQueryCts = new CancellationTokenSource();
        _ = DebounceCatalogQueryAsync(debounce, cts.Token);
    }

    private void NotifyCatalogResultState()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        OnPropertyChanged(nameof(CatalogItemCount));
        OnPropertyChanged(nameof(HasCatalogQuery));
        OnPropertyChanged(nameof(HasCatalogResults));
        OnPropertyChanged(nameof(HasCatalogFilters));
        OnPropertyChanged(nameof(CatalogEmptyTitle));
        OnPropertyChanged(nameof(CatalogEmptyDetail));
        OnPropertyChanged(nameof(CatalogResultCountLabel));
        OnPropertyChanged(nameof(CatalogResultsVisibility));
        OnPropertyChanged(nameof(CatalogEmptyVisibility));
        OnPropertyChanged(nameof(CatalogClearSearchVisibility));
        OnPropertyChanged(nameof(CatalogLoadMoreVisibility));
        OnPropertyChanged(nameof(CatalogLoadMoreCachedVisibility));
        NotifyCatalogPresentationState();
    }

    private void NotifyCatalogPresentationState()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        OnPropertyChanged(nameof(CatalogStaleItemCount));
        OnPropertyChanged(nameof(CatalogPresentationTitle));
        OnPropertyChanged(nameof(CatalogPresentationDetail));
        OnPropertyChanged(nameof(CatalogProviderRetryVisibility));
    }

    private void SetCatalogProviderOperationInProgress(bool value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"value={value}");
        if (catalogProviderOperationInProgress == value) return;
        catalogProviderOperationInProgress = value;
        NotifyCatalogPresentationState();
    }

    private void SetCatalogHasContinuation(bool value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"value={value}");
        if (catalogHasContinuation == value) return;
        catalogHasContinuation = value;
        OnPropertyChanged(nameof(CatalogLoadMoreVisibility));
    }

    private void SetCatalogProviderHealth(
        int configured,
        int successful,
        int failed,
        bool attempted)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod(
            $"configured={configured}; successful={successful}; failed={failed}; attempted={attempted}");
        catalogConfiguredProviderCount = Math.Max(0, configured);
        catalogProviderSuccessCount = Math.Max(0, successful);
        catalogProviderFailureCount = Math.Max(0, failed);
        catalogProviderAttempted = attempted;
        NotifyCatalogPresentationState();
    }

    partial void OnSelectedCatalogItemChanged(CatalogModRow? value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        SelectedCatalogFile = null;
        CatalogFiles.ReplaceAll(value?.Mod.Files.Select(file => new CatalogFileRow(file)) ?? []);
        SetCatalogFilePresentation(
            CatalogFiles.Count > 0 ? CatalogFilePresentationKind.Loaded : CatalogFilePresentationKind.NotLoaded);
    }

    partial void OnSelectedCatalogFileChanged(CatalogFileRow? value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        OnPropertyChanged(nameof(CatalogInstallGuidance));
    }

    private async Task DebounceCatalogQueryAsync(bool debounce, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        try
        {
            if (debounce) await Task.Delay(180, ct);
            await SearchCatalogCacheAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            MasterDebugLog.Write("CATALOG-UI", "Cached catalog search failed.", ex);
        }
    }

    internal MainWindowViewModel(AppServices services, HttpClient http, IReadOnlyList<IModCatalogProvider>? providers = null)
        : this(services)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        catalogHttp = http;
        catalogProviders = providers;
    }

    private void EnsureCatalogRuntime()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (catalogRepository is not null) return;

        catalogHttp ??= new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        catalogRepository = new CatalogRepository(s.Database);
        catalogSync = new CatalogSyncService(catalogRepository);
        catalogOrigins = new InstalledCatalogOriginRepository(s.Database);
        catalogOriginChecker = new InstalledCatalogOriginChecker();
        catalogAcquisition = new CatalogAcquisitionService(
            catalogHttp,
            s.Importer,
            catalogOrigins,
            s.Database,
            s.Hashing,
            Path.Combine(s.Paths.NextStateRoot, "CatalogDownloads"),
            savedArchiveRoot: s.Paths.DownloadsRoot);

        catalogProviders ??= CreateConfiguredCatalogProviders(catalogHttp);
        OnPropertyChanged(nameof(CatalogCoverageSummary));
    }

    private List<IModCatalogProvider> CreateConfiguredCatalogProviders(HttpClient http)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (s.StartupArguments.Contains("--offline-catalog", StringComparer.OrdinalIgnoreCase)) return [];
        var providers = new List<IModCatalogProvider>();
        if (s.Paths.Game.IsMonsterHunterWorld)
        {
            providers.Add(new NexusV3CatalogProvider(new NexusV3Transport(http)));
            providers.Add(new GameBananaCatalogProvider(new GameBananaTransport(http)));

            var curseForgeApiKey = Environment.GetEnvironmentVariable("MOD_MANAGER_CURSEFORGE_API_KEY");
            var curseForgeGameIdText = Environment.GetEnvironmentVariable("MOD_MANAGER_CURSEFORGE_GAME_ID");
            if (!string.IsNullOrWhiteSpace(curseForgeApiKey)
                && int.TryParse(
                    curseForgeGameIdText,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var curseForgeGameId)
                && curseForgeGameId > 0)
            {
                providers.Add(new CurseForgeCatalogProvider(
                    new CurseForgeTransport(http, curseForgeApiKey),
                    [new CurseForgeCatalogGameSource(
                        s.Paths.Game.Id,
                        s.Paths.Game.DisplayName,
                        curseForgeGameId)]));
            }
        }
        return providers;
    }

    private async Task EnsureCatalogLoadedAsync(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (CatalogIsFresh)
        {
            await SearchCatalogCacheAsync(ct);
            return;
        }

        SetCatalogProviderOperationInProgress(true);
        try
        {
            await catalogSyncGate.WaitAsync(ct);
            try
            {
                if (CatalogIsFresh)
                {
                    await SearchCatalogCacheAsync(ct);
                    return;
                }

                await RefreshCatalogCoreAsync(ct);
                await CheckCatalogUpdatesCoreAsync(false,ct);
                lastCatalogRefresh = DateTimeOffset.UtcNow;
            }
            finally
            {
                catalogSyncGate.Release();
            }
        }
        finally
        {
            SetCatalogProviderOperationInProgress(false);
        }
    }

    [RelayCommand]
    private async Task RefreshCatalog()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        SetCatalogProviderOperationInProgress(true);
        try
        {
            await RunBusy(
                "catalog.refresh",
                "Refreshing mod catalog",
                "Contacting supported providers independently, then updating the local searchable cache…",
                true,
                async ct =>
                {
                    await catalogSyncGate.WaitAsync(ct);
                    try
                    {
                        await RefreshCatalogCoreAsync(ct);
                        lastCatalogRefresh = DateTimeOffset.UtcNow;
                    }
                    finally
                    {
                        catalogSyncGate.Release();
                    }
                });
        }
        finally
        {
            SetCatalogProviderOperationInProgress(false);
        }
    }

    private async Task RefreshCatalogCoreAsync(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        EnsureCatalogRuntime();
        var sync = catalogSync ?? throw new InvalidOperationException("Catalog sync runtime is unavailable.");
        var providers = catalogProviders ?? Array.Empty<IModCatalogProvider>();

        var successes = 0;
        var failures = 0;
        var discovered = 0;
        var hasContinuation = false;
        var pagedFailures = 0;
        var details = new List<string>();
        var failureDetails = new List<string>();

        foreach (var provider in providers)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var mode = string.Equals(provider.ProviderId, "nexus", StringComparison.OrdinalIgnoreCase)
                    ? CatalogBrowseMode.Trending
                    : CatalogBrowseMode.RecentlyUpdated;
                var result = await sync.SyncAsync(
                    provider,
                    new CatalogBrowseRequest(s.Paths.Game, Query: null, Mode: mode, Limit: CatalogProviderRefreshLimit),
                    new CatalogSyncOptions(TimeSpan.FromMinutes(30), HydrateFiles: false),
                    ct);
                successes++;
                discovered += result.ItemCount;
                if (provider is IPagedModCatalogProvider)
                    hasContinuation |= result.HasMore;
                details.Add($"{provider.DisplayName}: {result.ItemCount}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures++;
                if (provider is IPagedModCatalogProvider)
                    pagedFailures++;
                details.Add($"{provider.DisplayName}: unavailable");
                failureDetails.Add($"{provider.DisplayName}: " +
                    CatalogProviderFailureExplanation.Describe(
                        provider.Compliance, ex, DateOnly.FromDateTime(DateTime.UtcNow)));
                MasterDebugLog.Write(
                    "CATALOG-UI",
                    $"Provider refresh failed without blocking other providers. provider={provider.ProviderId}",
                    ex);
            }
        }

        if (pagedFailures > 0)
            hasContinuation |= catalogHasContinuation;
        SetCatalogHasContinuation(hasContinuation);

        catalogProviderFailureDetails = string.Join(" ", failureDetails);
        await SearchCatalogCacheAsync(ct);
        SetCatalogProviderHealth(providers.Count, successes, failures, attempted: true);
        CatalogProviderSummary = providers.Count == 0
            ? "No live catalog provider is configured for this game yet; cached items remain searchable."
            : $"{successes}/{providers.Count} providers refreshed · {discovered} item(s) received" +
              (hasContinuation ? " · more browse results available" : "") +
              (failures > 0 ? $" · {failures} isolated failure(s)" : "");
        CatalogStatusText = details.Count == 0
            ? "Catalog cache loaded."
            : string.Join("  •  ", details);
    }

    [RelayCommand]
    private async Task IndexAllAvailableMods()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (HasCatalogQuery)
        {
            CatalogStatusText = "Clear the cached search before indexing all available provider pages.";
            return;
        }

        SetCatalogProviderOperationInProgress(true);
        try
        {
            await RunBusy(
                "catalog.index-all",
                "Indexing all available mods",
                "Following every supported provider continuation into the durable local catalogue…",
                true,
                async ct =>
                {
                    await catalogSyncGate.WaitAsync(ct);
                    try
                    {
                        EnsureCatalogRuntime();
                        var sync = catalogSync
                            ?? throw new InvalidOperationException("Catalog sync runtime is unavailable.");
                        var providers = (catalogProviders ?? Array.Empty<IModCatalogProvider>())
                            .Where(provider => provider is IPagedModCatalogProvider)
                            .ToArray();

                        var total = 0;
                        var completed = 0;
                        var failures = 0;
                        foreach (var provider in providers)
                        {
                            ct.ThrowIfCancellationRequested();
                            try
                            {
                                var mode = CatalogBrowseMode.RecentlyUpdated;
                                total += await sync.SyncAllAvailablePagesAsync(
                                    provider,
                                    new CatalogBrowseRequest(
                                        s.Paths.Game,
                                        Query: null,
                                        Mode: mode,
                                        Limit: CatalogProviderRefreshLimit),
                                    new CatalogSyncOptions(TimeSpan.FromMinutes(30), HydrateFiles: false),
                                    ct);
                                completed++;
                            }
                            catch (OperationCanceledException) when (ct.IsCancellationRequested)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                failures++;
                                MasterDebugLog.Write(
                                    "CATALOG-UI",
                                    $"Full provider indexing stopped safely. provider={provider.ProviderId}",
                                    ex);
                            }
                        }

                        SetCatalogHasContinuation(failures > 0);
                        if (total > 0 && catalogRepository is not null)
                            await catalogRepository.OptimizeSearchIndexAsync(ct);
                        await SearchCatalogCacheAsync(ct);
                        CatalogProviderSummary =
                            $"Indexed {total} additional item(s) · {completed}/{providers.Length} pageable provider(s) exhausted" +
                            (failures > 0 ? $" · {failures} provider(s) stopped safely and can resume" : "");
                        CatalogStatusText = providers.Length == 0
                            ? "No configured provider currently exposes exhaustive resumable browse pages."
                            : failures == 0
                                ? "All currently enumerable provider pages are indexed locally."
                                : "Indexing preserved completed pages and stopped failed providers without losing their continuation.";
                    }
                    finally
                    {
                        catalogSyncGate.Release();
                    }
                });
        }
        finally
        {
            SetCatalogProviderOperationInProgress(false);
        }
    }

    [RelayCommand]
    private async Task LoadMoreCachedCatalog()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!catalogHasMoreCachedMatches)
        {
            CatalogStatusText = "All matching locally cached mods are already shown.";
            return;
        }

        await RunBusy(
            "catalog.load-more-cached",
            "Loading more cached mods",
            "Reading the next indexed local page without contacting providers…",
            true,
            async ct =>
            {
                await catalogSyncGate.WaitAsync(ct);
                try
                {
                    if (!catalogHasMoreCachedMatches) return;
                    EnsureCatalogRuntime();
                    var repository = catalogRepository
                        ?? throw new InvalidOperationException("Catalog repository is unavailable.");
                    var selection = catalogQueryCts;
                    var query = CatalogQuery;
                    var sort = CatalogSort;
                    var providerId = CatalogProviderId;
                    var category = CatalogCategory;
                    var gameId = s.Paths.Game.Id;
                    var offset = CatalogItems.Count;
                    if (offset == 0)
                    {
                        await SearchCatalogCacheAsync(ct);
                        return;
                    }

                    // A provider refresh or another search can reorder the
                    // cache between clicks. Verify the previous page boundary,
                    // then refuse stale or duplicate append results.
                    var previousLastId = CatalogItems[offset - 1].Mod.CanonicalId;
                    var boundary = await repository.SearchPageAsync(
                        query, providerId: providerId, gameId: gameId, includeStale: true,
                        limit: 1, ct: ct, offset: offset - 1, sort: sort, category: category);
                    var page = await repository.SearchPageAsync(
                        query, providerId: providerId, gameId: gameId, includeStale: true,
                        limit: CatalogVisibleResultLimit, ct: ct, offset: offset, sort: sort, category: category);
                    var visibleCount = checked(offset + page.Count);
                    var hasMore = page.Count == CatalogVisibleResultLimit &&
                        await repository.HasAdditionalMatchesAsync(
                            query, gameId, visibleCount, providerId, category, ct);

                    var now = DateTimeOffset.UtcNow;
                    var projected = page
                        .Select(row => new CatalogModRow(row.Mod, row.IsStale(now)))
                        .ToArray();
                    var restart = false;
                    var obsolete = false;
                    await catalogDispatcher.InvokeAsync(() =>
                    {
                        if (!ReferenceEquals(selection, catalogQueryCts) || sort != CatalogSort ||
                            !string.Equals(query, CatalogQuery, StringComparison.Ordinal) ||
                            !string.Equals(gameId, s.Paths.Game.Id, StringComparison.OrdinalIgnoreCase))
                        {
                            obsolete = true;
                            return;
                        }

                        if (CatalogItems.Count != offset || boundary.Count != 1 ||
                            !string.Equals(
                                boundary[0].Mod.CanonicalId, previousLastId,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            restart = true;
                            return;
                        }

                        var identities = CatalogItems
                            .Select(row => row.Mod.CanonicalId)
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                        if (projected.Any(row => !identities.Add(row.Mod.CanonicalId)))
                        {
                            restart = true;
                            return;
                        }

                        // Materialize before ReplaceAll clears the collection.
                        var combined = CatalogItems.Concat(projected).ToArray();
                        CatalogItems.ReplaceAll(combined);
                        catalogHasMoreCachedMatches = hasMore;
                        NotifyCatalogResultState();
                    });

                    if (obsolete)
                        return;
                    if (restart)
                    {
                        await SearchCatalogCacheAsync(ct);
                        CatalogStatusText = "The cached catalog changed while paging; results were refreshed to prevent duplicates.";
                        return;
                    }

                    CatalogStatusText = projected.Length > 0
                        ? $"Showing {visibleCount:N0} matching cached mods" +
                            (hasMore ? " · More Cached loads the next page." : " · All cached matches shown.")
                        : "All matching locally cached mods are already shown.";
                }
                finally
                {
                    catalogSyncGate.Release();
                }
            });
    }

    [RelayCommand]
    private async Task LoadMoreCatalog()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (HasCatalogQuery)
        {
            CatalogStatusText = "Clear the cached search before loading more browse results.";
            return;
        }

        if (!catalogHasContinuation)
        {
            CatalogStatusText = "No additional provider browse page is available.";
            return;
        }

        SetCatalogProviderOperationInProgress(true);
        try
        {
            await RunBusy(
                "catalog.load-more",
                "Loading more mods",
                "Resuming provider browse cursors without repeating completed pages…",
                true,
                async ct =>
                {
                    await catalogSyncGate.WaitAsync(ct);
                    try
                    {
                        EnsureCatalogRuntime();
                        var sync = catalogSync
                            ?? throw new InvalidOperationException("Catalog sync runtime is unavailable.");
                        var providers = (catalogProviders ?? Array.Empty<IModCatalogProvider>())
                            .Where(provider => provider is IPagedModCatalogProvider)
                            .ToArray();

                        var successes = 0;
                        var failures = 0;
                        var discovered = 0;
                        var hasContinuation = false;
                        var details = new List<string>();

                        foreach (var provider in providers)
                        {
                            ct.ThrowIfCancellationRequested();
                            try
                            {
                                var mode = string.Equals(provider.ProviderId, "nexus", StringComparison.OrdinalIgnoreCase)
                                    ? CatalogBrowseMode.Trending
                                    : CatalogBrowseMode.RecentlyUpdated;
                                var result = await sync.SyncNextPageAsync(
                                    provider,
                                    new CatalogBrowseRequest(
                                        s.Paths.Game,
                                        Query: null,
                                        Mode: mode,
                                        Limit: CatalogProviderRefreshLimit),
                                    new CatalogSyncOptions(TimeSpan.FromMinutes(30), HydrateFiles: false),
                                    ct);
                                successes++;
                                discovered += result.ItemCount;
                                hasContinuation |= result.HasMore;
                                details.Add($"{provider.DisplayName}: +{result.ItemCount}");
                            }
                            catch (OperationCanceledException) when (ct.IsCancellationRequested)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                failures++;
                                // The sync layer preserves the prior cursor on failure,
                                // so keep the retry affordance available.
                                hasContinuation = true;
                                details.Add($"{provider.DisplayName}: retry available");
                                MasterDebugLog.Write(
                                    "CATALOG-UI",
                                    $"Provider continuation failed without discarding its cursor. provider={provider.ProviderId}",
                                    ex);
                            }
                        }

                        SetCatalogHasContinuation(hasContinuation);
                        await SearchCatalogCacheAsync(ct);
                        CatalogProviderSummary =
                            $"Loaded {discovered} additional item(s) from {successes}/{providers.Length} paged provider(s)" +
                            (hasContinuation ? " · more browse results available" : " · end of available pages") +
                            (failures > 0 ? $" · {failures} isolated failure(s)" : "");
                        CatalogStatusText = details.Count == 0
                            ? "No configured provider exposes resumable browse pages."
                            : string.Join("  •  ", details);
                    }
                    finally
                    {
                        catalogSyncGate.Release();
                    }
                });
        }
        finally
        {
            SetCatalogProviderOperationInProgress(false);
        }
    }

    [RelayCommand]
    private async Task ClearCatalogSearch()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (CatalogQuery.Length == 0) return;

        CatalogQuery = "";
        catalogQueryCts?.Cancel();
        catalogQueryCts?.Dispose();
        catalogQueryCts = null;
        await SearchCatalogCacheAsync(CancellationToken.None);
        CatalogStatusText = "Showing cached catalog results.";
    }

    [RelayCommand]
    private async Task ResetCatalogFilters()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!HasCatalogFilters) return;
        updatingCatalogFilters = true;
        try
        {
            CatalogProviderId = "";
            CatalogCategory = "";
        }
        finally
        {
            updatingCatalogFilters = false;
        }
        catalogHasMoreCachedMatches = false;
        NotifyCatalogResultState();
        catalogQueryCts?.Cancel();
        catalogQueryCts?.Dispose();
        catalogQueryCts = null;
        await SearchCatalogCacheAsync(CancellationToken.None);
    }

    [RelayCommand]
    private async Task SearchCatalog()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var query = CatalogQuery.Trim();
        if (query.Length == 0)
        {
            await SearchCatalogCacheAsync(CancellationToken.None);
            return;
        }

        SetCatalogProviderOperationInProgress(true);
        try
        {
            await RunBusy(
                "catalog.search",
                "Searching mod catalog",
                "Querying providers that advertise text search, then updating the local cache…",
                true,
                async ct =>
                {
                    await catalogSyncGate.WaitAsync(ct);
                    try
                    {
                        await SearchCatalogProvidersAsync(query, ct);
                    }
                    finally
                    {
                        catalogSyncGate.Release();
                    }
                });
        }
        finally
        {
            SetCatalogProviderOperationInProgress(false);
        }
    }

    private async Task SearchCatalogProvidersAsync(string query, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        EnsureCatalogRuntime();
        var sync = catalogSync ?? throw new InvalidOperationException("Catalog sync runtime is unavailable.");
        var providers = catalogProviders ?? Array.Empty<IModCatalogProvider>();
        var searchable = providers
            .Where(provider => provider.Capabilities.HasFlag(CatalogProviderCapabilities.Search))
            .ToArray();

        var successes = 0;
        var failures = 0;
        var discovered = 0;
        var details = new List<string>();
        var failureDetails = new List<string>();

        foreach (var provider in searchable)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var result = await sync.SyncAsync(
                    provider,
                    new CatalogBrowseRequest(
                        s.Paths.Game,
                        Query: query,
                        Limit: CatalogProviderRefreshLimit),
                    new CatalogSyncOptions(TimeSpan.FromMinutes(30), HydrateFiles: false),
                    ct);
                successes++;
                discovered += result.ItemCount;
                details.Add($"{provider.DisplayName}: {result.ItemCount}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures++;
                details.Add($"{provider.DisplayName}: unavailable");
                failureDetails.Add($"{provider.DisplayName}: " +
                    CatalogProviderFailureExplanation.Describe(
                        provider.Compliance, ex, DateOnly.FromDateTime(DateTime.UtcNow)));
                MasterDebugLog.Write(
                    "CATALOG-UI",
                    $"Provider search failed without blocking cache results. provider={provider.ProviderId}",
                    ex);
            }
        }

        await SearchCatalogCacheAsync(ct);

        // A local-only search must not erase the most recent refresh failure status.
        if (searchable.Length == 0)
        {
            CatalogProviderSummary =
                "No configured provider advertises remote text search; showing matching cached items only.";
            CatalogStatusText =
                "Cached search complete. Nexus Mods and GameBanana are not probed for unsupported full-catalog search.";
            return;
        }

        catalogProviderFailureDetails = string.Join(" ", failureDetails);
        SetCatalogProviderHealth(searchable.Length, successes, failures, attempted: true);
        CatalogProviderSummary =
            $"{successes}/{searchable.Length} search-capable provider(s) queried · {discovered} item(s) received" +
            (failures > 0 ? $" · {failures} isolated failure(s)" : "");
        CatalogStatusText = string.Join("  •  ", details);
    }

    private async Task SearchCatalogCacheAsync(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        EnsureCatalogRuntime();
        var repository = catalogRepository ?? throw new InvalidOperationException("Catalog repository is unavailable.");
        var selection = catalogQueryCts;
        var query = CatalogQuery;
        var sort = CatalogSort;
        var providerId = CatalogProviderId;
        var category = CatalogCategory;
        var gameId = s.Paths.Game.Id;
        var rows = await repository.SearchAsync(
            query,
            providerId: providerId,
            gameId: gameId,
            includeStale: true,
            limit: CatalogVisibleResultLimit,
            now: DateTimeOffset.UtcNow,
            ct: ct,
            sort: sort,
            category: category);
        var hasMoreCachedMatches = rows.Count == CatalogVisibleResultLimit &&
            await repository.HasAdditionalMatchesAsync(
                query, gameId, CatalogVisibleResultLimit, providerId, category, ct);
        var providers = await repository.GetBrowseProvidersAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var projected = rows
            .Select(row => new CatalogModRow(row.Mod, row.IsStale(now)))
            .ToArray();
        await catalogDispatcher.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested || !ReferenceEquals(selection, catalogQueryCts) || sort != CatalogSort ||
                !string.Equals(query, CatalogQuery, StringComparison.Ordinal) ||
                !string.Equals(gameId, s.Paths.Game.Id, StringComparison.OrdinalIgnoreCase))
                return;

            var selected = SelectedCatalogItem;
            UpdateCatalogProviderChoices(providers);
            catalogHasMoreCachedMatches = hasMoreCachedMatches;
            CatalogItems.ReplaceAll(projected);
            if (selected is not null)
            {
                SelectedCatalogItem = projected.FirstOrDefault(row =>
                    string.Equals(row.Mod.ProviderId, selected.Mod.ProviderId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(row.Mod.ProviderModId, selected.Mod.ProviderModId, StringComparison.OrdinalIgnoreCase));
            }
            NotifyCatalogResultState();
        });
    }

    private void UpdateCatalogProviderChoices(IReadOnlyList<KeyValuePair<string, string>> providers)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var choices = providers.Prepend(AllCatalogProviders).ToList();
        var selection = CatalogProviderId ?? "";
        if (!choices.Any(choice => choice.Key == selection))
            choices.Add(new(selection, selection));
        if (CatalogProviderChoices.SequenceEqual(choices)) return;

        // Replacing WPF selector items can momentarily clear its two-way binding.
        updatingCatalogFilters = true;
        try
        {
            CatalogProviderChoices.ReplaceAll(choices);
            CatalogProviderId = selection;
        }
        finally
        {
            updatingCatalogFilters = false;
        }
    }

    [RelayCommand]
    private async Task LoadCatalogFiles()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var selected = SelectedCatalogItem;
        if (selected is null)
        {
            CatalogStatusText = "Select a catalog mod first.";
            return;
        }

        SelectedCatalogFile = null;
        CatalogFiles.ReplaceAll([]);
        SetCatalogFilePresentation(CatalogFilePresentationKind.Loading);
        await RunBusy(
            "catalog.files",
            "Loading mod files",
            $"Loading provider file identities for {selected.Name}…",
            true,
            async ct =>
            {
                try
                {
                    EnsureCatalogRuntime();
                    var provider = FindCatalogProvider(selected.Mod.ProviderId)
                        ?? throw new InvalidOperationException(
                            $"Provider '{selected.Mod.ProviderId}' is not available in this app session.");
                    var files = await provider.GetModFilesAsync(
                        s.Paths.Game,
                        selected.Mod.ProviderModId,
                        ct);

                    var repository = catalogRepository
                        ?? throw new InvalidOperationException("Catalog repository is unavailable.");
                    var cached = await repository.GetAsync(selected.Mod.CanonicalId, ct)
                        ?? throw new InvalidOperationException("Selected catalog item is no longer present in the local cache.");
                    var hydratedMod = selected.Mod with { Files = files };
                    await repository.UpsertAsync(cached with { Mod = hydratedMod }, ct);

                    var hydratedRow = selected with { Mod = hydratedMod };
                    var rowIndex = CatalogItems.IndexOf(selected);
                    if (rowIndex >= 0)
                        CatalogItems[rowIndex] = hydratedRow;
                    SelectedCatalogItem = hydratedRow;
                    CatalogFiles.ReplaceAll(files.Select(file => new CatalogFileRow(file)));
                    SelectedCatalogFile = null;
                    SetCatalogFilePresentation(
                        files.Count == 0 ? CatalogFilePresentationKind.Empty : CatalogFilePresentationKind.Loaded);
                    CatalogStatusText = files.Count == 0
                        ? "This provider did not expose installable files for the selected mod."
                        : $"Loaded {files.Count} exact provider file(s). Select one before installing.";
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    SetCatalogFilePresentation(CatalogFilePresentationKind.NotLoaded);
                    throw;
                }
                catch (Exception)
                {
                    SetCatalogFilePresentation(
                        CatalogFilePresentationKind.Failed,
                        "The provider request failed. Retry loading exact files; the selected mod is preserved.");
                    CatalogStatusText = "Exact provider files could not be loaded. Retry or open the provider page.";
                    throw;
                }
            });
    }

    [RelayCommand]
    private async Task InstallCatalogFile()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var selected = SelectedCatalogItem;
        var selectedFile = SelectedCatalogFile;
        if (selected is null || selectedFile is null)
        {
            CatalogStatusText = "Select a catalog mod and an exact file first.";
            return;
        }

        await RunBusy(
            "catalog.install",
            "Installing catalog mod",
            "Resolving the provider-authorized download and routing the archive through the normal safety checks…",
            true,
            async ct =>
            {
                EnsureCatalogRuntime();
                var provider = FindCatalogProvider(selected.Mod.ProviderId)
                    ?? throw new InvalidOperationException(
                        $"Provider '{selected.Mod.ProviderId}' is not available in this app session.");
                var acquisition = catalogAcquisition
                    ?? throw new InvalidOperationException("Catalog acquisition service is unavailable.");

                var result = await acquisition.AcquireAsync(
                    provider,
                    s.Paths.Game,
                    selected.Mod,
                    selectedFile.File,
                    ct);

                if (result.Kind == CatalogImportOutcomeKind.Assisted)
                {
                    if (result.AssistedUri is null)
                        throw new InvalidDataException("Assisted catalog acquisition did not return a provider page.");
                    OpenExternalUri(result.AssistedUri);
                    CatalogStatusText = result.Message + " Put the downloaded archive in Inbox or use Install Mod; no provider identity is guessed.";
                    return;
                }

                CatalogStatusText = result.Message;
                if (result.Kind == CatalogImportOutcomeKind.Imported)
                {
                    await ReloadMods(ct);
                    await RefreshAnalysis(ct);
                    await CheckCatalogUpdatesCoreAsync(ct);
                }
            });
    }

    [RelayCommand]
    private void OpenCatalogSource()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var selected = SelectedCatalogItem;
        if (selected is null)
        {
            CatalogStatusText = "Select a catalog mod first.";
            return;
        }

        if (!Uri.TryCreate(selected.Mod.SourceUrl, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            CatalogStatusText = "The cached source URL is not a safe HTTPS provider page.";
            return;
        }

        OpenExternalUri(uri);
    }

    [RelayCommand]
    private async Task CheckCatalogUpdates()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await RunBusy(
            "catalog.installed-origin-check",
            "Checking exact mod origins",
            "Re-checking only recorded provider mod/file identities. Replacement files are never guessed…",
            true,
            ct => CheckCatalogUpdatesCoreAsync(ct));
    }

    private Task CheckCatalogUpdatesCoreAsync(CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return CheckCatalogUpdatesCoreAsync(true,ct);
    }

    private async Task CheckCatalogUpdatesCoreAsync(bool announce,CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        EnsureCatalogRuntime();
        var origins = catalogOrigins ?? throw new InvalidOperationException("Catalog origin repository is unavailable.");
        var checker = catalogOriginChecker ?? throw new InvalidOperationException("Catalog origin checker is unavailable.");
        var rows = new List<CatalogOriginStatusRow>();

        foreach (var origin in await origins.GetAllAsync(ct))
        {
            ct.ThrowIfCancellationRequested();
            var provider = FindCatalogProvider(origin.ProviderId);
            if (provider is null)
            {
                rows.Add(new CatalogOriginStatusRow(
                    origin.ModId,
                    origin.ProviderId,
                    origin.ProviderModId,
                    origin.ProviderFileId,
                    InstalledCatalogOriginCheckState.UpdatesUnsupported.ToString(),
                    "The recorded provider is not active for this game/session."));
                continue;
            }

            try
            {
                var result = await checker.CheckAsync(provider, s.Paths.Game, origin, ct);
                rows.Add(new CatalogOriginStatusRow(
                    origin.ModId,
                    origin.ProviderId,
                    origin.ProviderModId,
                    origin.ProviderFileId,
                    result.State.ToString(),
                    result.Message));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                rows.Add(new CatalogOriginStatusRow(
                    origin.ModId,
                    origin.ProviderId,
                    origin.ProviderModId,
                    origin.ProviderFileId,
                    "CheckFailed",
                    ex.Message));
                MasterDebugLog.Write(
                    "CATALOG-UI",
                    $"Installed-origin check failed without guessing a replacement. mod={origin.ModId}; provider={origin.ProviderId}",
                    ex);
            }
        }

        CatalogOriginStatuses.ReplaceAll(rows);
        OnPropertyChanged(nameof(CatalogOriginAttentionCount));
        if (announce) CatalogStatusText = rows.Count == 0
            ? "No installed catalog origins are recorded yet."
            : $"Checked {rows.Count} exact installed origin(s); {CatalogOriginAttentionCount} need review.";
    }

    [RelayCommand(CanExecute = nameof(CanBrowseNexus))]
    private void OpenNexusBrowse()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (s.Paths.Game.NexusBrowseUri is { } uri) OpenExternalUri(uri);
    }

    [RelayCommand(CanExecute = nameof(CanBrowseGameBanana))]
    private void OpenGameBananaBrowse()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (s.Paths.Game.GameBananaBrowseUri is { } uri) OpenExternalUri(uri);
    }

    private IModCatalogProvider? FindCatalogProvider(string providerId)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return catalogProviders?.FirstOrDefault(provider =>
            string.Equals(provider.ProviderId, providerId, StringComparison.OrdinalIgnoreCase));
    }

    private static void OpenExternalUri(Uri uri)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"host={uri.Host}");
        if (!uri.IsAbsoluteUri
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new InvalidDataException("Catalog links must be credential-free absolute HTTPS URLs.");
        }

        using var process = ProcessDebug.Start(
            new ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true
            },
            "catalog-provider-link");
    }

    private void DisposeCatalogRuntime()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        catalogQueryCts?.Cancel();
        catalogQueryCts?.Dispose();
        catalogQueryCts = null;
        catalogHttp?.Dispose();
        catalogHttp = null;
    }
}
