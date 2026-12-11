using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MhwModManager.Core;
using MhwModManager.Filesystem;

namespace MhwModManager.Automation;

public enum GameModIntakeStatus { Routed, AlreadyPresent, NeedsReview, Skipped }

public sealed record ArchiveReviewMember(string RelativePath, ModBoundaryKind Kind);
public sealed record ArchiveReviewIdentity(string ArchivePath, string Sha256, IReadOnlyList<ArchiveReviewMember> Members);
public sealed record FolderReviewIdentity(string FolderPath, string Sha256);
public sealed record SharedLoaderArchiveReview(string ArchivePath, string Sha256, string GameId, int IncludedFiles);

public sealed record GameModIntakeItem(
    string SourcePath, string? GameId, GameModIntakeStatus Status, string Reason)
{
    public string? ArchivedSourcePath { get; init; }
    public ArchiveReviewIdentity? ArchiveReview { get; init; }
    public ArchiveReviewIdentity? AuthoredArchiveReview { get; init; }
    public FolderReviewIdentity? AuthoredFolderReview { get; init; }
    public SharedLoaderArchiveReview? SharedLoaderReview { get; init; }
    public ModLayoutGroup? LayoutReview { get; init; }
    public bool RequiresLayoutReview { get { using var __mhwTrace = MasterDebugLog.BeginMethod(); return LayoutReview is not null; } }
    public bool CanSupplyAuthorInstructions
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return AuthoredArchiveReview is not null || AuthoredFolderReview is not null;
        }
    }
}

public sealed record GameModIntakeProgress(int Completed, int Total, string CurrentPath, string Stage);

public sealed record GameModIntakeScan(IReadOnlyList<GameModIntakeItem> Items)
{
    public int ArchivedSources { get { using var __mhwTrace = MasterDebugLog.BeginMethod(); return Items.Count(item => item.ArchivedSourcePath is not null); } }
    public int Routed { get { using var __mhwTrace = MasterDebugLog.BeginMethod(); return Items.Count(item => item.Status == GameModIntakeStatus.Routed); } }
    public int AlreadyPresent { get { using var __mhwTrace = MasterDebugLog.BeginMethod(); return Items.Count(item => item.Status == GameModIntakeStatus.AlreadyPresent); } }
    public int NeedsReview { get { using var __mhwTrace = MasterDebugLog.BeginMethod(); return Items.Count(item => item.Status == GameModIntakeStatus.NeedsReview); } }
    public int Skipped { get { using var __mhwTrace = MasterDebugLog.BeginMethod(); return Items.Count(item => item.Status == GameModIntakeStatus.Skipped); } }
}

/// <summary>
/// Safe, repeatable intake from explicitly designated directories, independent of the
/// currently active game. Copies high-confidence packages into the owning game's Inbox;
/// SmartInbox remains the sole importer. Watched scans can move routed originals
/// into a recoverable directory on the same volume.
/// </summary>
public sealed class GameModIntakeService
{
    public const string ProcessedSourceFolder = ".mhw-manager-processed";
    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };
    private const int MaxSources = 12;
    private const int MaxEntriesPerSource = 50_000;
    private const int MaxReceiptEntries = 50_000;
    private const int MaxFolderFiles = 50_000;
    private const int MaxContainerDepth = 64;
    private const int MaxNestedArchiveDepth = 4;
    private const long MaxArchiveBytes = 8L * 1024 * 1024 * 1024;
    private const int MaxGameManifestBytes = 16 * 1024;
    // Generic mod metadata is often larger than an app-owned game declaration.
    // Inspect it within a separate capped budget instead of rejecting ordinary mods.
    private const int MaxThirdPartyManifestBytes = 256 * 1024;
    private const int MaxArchiveManifestScanBytes = 4 * 1024 * 1024;
    private const int IoBufferSize = 128 * 1024;
    private const string CollectionCopyLimitError =
        "Mod intake exceeded its cumulative selected-collection byte budget; import a smaller batch.";
    private readonly string managerHome;
    private readonly string stateRoot;
    private readonly string settingsPath;
    private readonly Func<IReadOnlyList<GameProfile>> loadGames;
    private readonly ArchiveInspector archive;
    private readonly long collectionCopyBudget;
    private readonly int inventoryEntryBudget;

    public string ReportPath
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return Path.Combine(stateRoot, "last-mod-intake-report.json");
        }
    }

    public GameModIntakeService(
        string managerHome, string stateRoot, Func<IReadOnlyList<GameProfile>> loadGames,
        ArchiveInspector? archive = null, long collectionCopyBudget = MaxArchiveBytes,
        int inventoryEntryBudget = MaxFolderFiles)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(managerHome);
        ArgumentException.ThrowIfNullOrWhiteSpace(stateRoot);
        ArgumentNullException.ThrowIfNull(loadGames);
        if (collectionCopyBudget <= 0 || collectionCopyBudget > MaxArchiveBytes)
            throw new ArgumentOutOfRangeException(nameof(collectionCopyBudget),
                "The collection copy budget must be between 1 byte and 8 GiB.");
        if (inventoryEntryBudget <= 0 || inventoryEntryBudget > MaxFolderFiles)
            throw new ArgumentOutOfRangeException(nameof(inventoryEntryBudget),
                "The filesystem inventory budget must be between 1 and 50,000 entries.");
        this.collectionCopyBudget = collectionCopyBudget;
        this.inventoryEntryBudget = inventoryEntryBudget;
        this.managerHome = Path.GetFullPath(managerHome);
        this.stateRoot = Path.GetFullPath(stateRoot);
        this.loadGames = loadGames;
        this.archive = archive ?? new ArchiveInspector();
        settingsPath = Path.Combine(this.stateRoot, "mod-intake-folders.json");
    }

    public IReadOnlyList<string> LoadSources()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!File.Exists(settingsPath)) return [];
        RefuseReparseComponents(settingsPath);
        using var reader = new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (reader.Length > 16 * 1024)
            throw new InvalidDataException("Auto-sort source configuration exceeds its 16 KiB limit.");
        using var textReader = new StreamReader(reader, Encoding.UTF8, true, 1024, leaveOpen: true);
        string[] sources;
        try
        {
            sources = JsonSerializer.Deserialize<string[]>(textReader.ReadToEnd())
                ?? throw new InvalidDataException("Auto-sort source configuration is null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Auto-sort source configuration is malformed.", ex);
        }
        if (sources.Length > MaxSources || sources.Any(path => string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)))
            throw new InvalidDataException("Auto-sort source configuration contains an invalid path.");
        return sources.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public void AddSource(string sourceFolder)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var full = ValidateWatchedSource(sourceFolder);
        var old = LoadSources();
        if (old.Contains(full, StringComparer.OrdinalIgnoreCase)) return;
        if (old.Count >= MaxSources)
            throw new InvalidDataException("At most 12 intake folders can be watched.");
        SaveSources([.. old, full]);
    }

    public void RemoveSource(string sourceFolder)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolder);
        var full = Path.GetFullPath(sourceFolder);
        var existing = LoadSources();
        SaveSources(existing.Where(path => !path.Equals(full, StringComparison.OrdinalIgnoreCase)).ToArray());
    }

    public Task<GameModIntakeScan> ScanAsync(CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return ScanAsync(archiveRoutedSources: false, ct);
    }

    public async Task<GameModIntakeScan> ScanAsync(bool archiveRoutedSources, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var result = new List<GameModIntakeItem>();
        var receipts = LoadReceipts();
        var games = loadGames().Where(game => GameProfile.IsCanonicalId(game.Id))
            .DistinctBy(game => game.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        var watchedRoots = LoadSources();
        foreach (var source in watchedRoots)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                ValidateWatchedSource(source);
                await ScanSourceAsync(source, games, result, receipts, ct, watchedScan: true,
                    watchedRootsForCleanup: archiveRoutedSources ? watchedRoots : null).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                result.Add(new(source, null, GameModIntakeStatus.NeedsReview, ex.Message));
            }
        }

        var report = new GameModIntakeScan(result);
        try
        {
            Directory.CreateDirectory(stateRoot);
            SaveAtomic(ReportPath, JsonSerializer.Serialize(report, PrettyJson));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MasterDebugLog.Write("MOD-INTAKE", "Could not save local auto-sort review report.", ex);
        }
        return report;
    }

    /// <summary>
    /// One-shot intake of a selected folder or archive, without registering a watcher.
    /// The bulk overload shares game discovery, receipts, and report publication across
    /// a selection rather than restarting that work for each archive.
    /// </summary>
    public async Task<GameModIntakeScan> ImportPathAsync(string inputPath, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        var full = Path.GetFullPath(inputPath);
        if (!Directory.Exists(full) && !File.Exists(full))
            throw new FileNotFoundException("Selected mod input does not exist.", full);
        return await ImportPathsCoreAsync([full], null, false, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Explicit bulk selections can independently stage each downloaded archive; legacy
    /// one-path collection imports retain their original shared physical-copy budget.
    /// Progress events are advisory and never authorize installation or bypass safety review.
    /// All source paths remain unchanged. The owning game's Inbox stages accepted candidates.
    /// </summary>
    public async Task<GameModIntakeScan> ImportPathsAsync(
        IEnumerable<string> inputPaths, IProgress<GameModIntakeProgress>? progress = null,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return await ImportPathsCoreAsync(inputPaths, progress, true, ct).ConfigureAwait(false);
    }

    private async Task<GameModIntakeScan> ImportPathsCoreAsync(
        IEnumerable<string> inputPaths, IProgress<GameModIntakeProgress>? progress,
        bool independentArchiveFolder, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(inputPaths);
        var inputs = inputPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (inputs.Length == 0)
            return new GameModIntakeScan([]);
        if (inputs.Length > 2048)
            throw new InvalidDataException("Import at most 2,048 selected items at a time.");

        var games = loadGames().Where(game => GameProfile.IsCanonicalId(game.Id))
            .DistinctBy(game => game.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        var receipts = LoadReceipts();
        var items = new List<GameModIntakeItem>();
        for (var index = 0; index < inputs.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var input = inputs[index];
            progress?.Report(new(index, inputs.Length, input ?? "", "Inspecting"));
            try
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(input);
                var full = Path.GetFullPath(input);
                var isDirectory = Directory.Exists(full);
                if (!isDirectory && !File.Exists(full))
                    throw new FileNotFoundException("Selected mod input does not exist.", full);
                if (isDirectory)
                {
                    ValidateSource(full);
                    // A directory containing only downloaded archives is a batch of
                    // independent user-selected packages, not one nested mod pack.
                    // Give each archive its own existing 8 GiB bounded intake budget:
                    // otherwise the old collection-wide limit rejects unrelated
                    // large archives after the first few files.
                    var topEntries = Directory.EnumerateFileSystemEntries(full)
                        .Take(MaxEntriesPerSource + 1).ToArray();
                    if (topEntries.Length > MaxEntriesPerSource)
                        throw new InvalidDataException("The selected folder exceeds the safe entry limit.");
                    if (independentArchiveFolder && topEntries.Length > 0 && topEntries.All(path =>
                            File.Exists(path) && IsSupportedArchive(path)))
                    {
                        // An explicitly selected folder named for exactly one
                        // registered game is a bounded game context for its
                        // independent archive children. Do not infer from
                        // active-game state or arbitrary ancestor directories.
                        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(full));
                        var normalizedFolder = GameProfile.NormalizeId(folderName);
                        var matched = games.Where(game => normalizedFolder.Equals(game.Id, StringComparison.OrdinalIgnoreCase)
                            || normalizedFolder.Equals(GameProfile.NormalizeId(game.DisplayName),
                                StringComparison.OrdinalIgnoreCase)).ToArray();
                        var exactGameContext = matched.Length == 1 ? folderName : null;
                        for (var archiveIndex = 0; archiveIndex < topEntries.Length; archiveIndex++)
                        {
                            ct.ThrowIfCancellationRequested();
                            var archivePath = topEntries[archiveIndex];
                            progress?.Report(new(index, inputs.Length, archivePath,
                                $"Archive {archiveIndex + 1}/{topEntries.Length}"));
                            try
                            {
                                RefuseReparseComponents(archivePath);
                                await ClassifyAndRouteAsync(full, archivePath, false,
                                    games, items, receipts, ct, gameContextHint: exactGameContext,
                                    copyProgress: (copied, length) => progress?.Report(new(
                                        index, inputs.Length, archivePath,
                                        $"Copying {copied / 1048576d:F1} / {length / 1048576d:F1} MiB")),
                                    extractionProgress: CreateExtractionProgress(progress, index, inputs.Length, archivePath),
                                    publicationWait: () => progress?.Report(new(index, inputs.Length, archivePath,
                                        "Waiting to save imported mods")),
                                    reviewArchive: new ArchiveReviewContext(archivePath))
                                    .ConfigureAwait(false);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                or InvalidDataException or JsonException)
                            {
                                items.Add(new(archivePath, null, GameModIntakeStatus.NeedsReview, ex.Message));
                            }
                        }
                    }
                    else
                    {
                        await ScanSourceAsync(full, games, items, receipts, ct,
                            progressCandidate: (completed, total, candidate) =>
                                progress?.Report(new(index, inputs.Length, candidate,
                                    $"Scanning folder {completed}/{total}")),
                            independentSelectedArchives: independentArchiveFolder).ConfigureAwait(false);
                    }
                }
                else
                {
                    // A manual selection is a read-only source. Never interpret the
                    // selected path as authorization to install into a live game.
                    RefuseReparseComponents(full);
                    foreach (var game in games)
                        if (ContainsPath(game.GameRoot, full))
                            throw new InvalidDataException("Cannot import directly from a live game installation.");
                    if (IsSupportedArchive(full) || SideloaderZipmod.IsContainerPath(full))
                        await ClassifyAndRouteAsync(Path.GetDirectoryName(full)!, full, false,
                            games, items, receipts, ct,
                            copyProgress: (copied, length) => progress?.Report(new(
                                index, inputs.Length, full,
                                $"Copying {copied / 1048576d:F1} / {length / 1048576d:F1} MiB")),
                            extractionProgress: CreateExtractionProgress(progress, index, inputs.Length, full),
                            publicationWait: () => progress?.Report(new(index, inputs.Length, full,
                                "Waiting to save imported mods")),
                            reviewArchive: new ArchiveReviewContext(full))
                            .ConfigureAwait(false);
                    else
                        items.Add(new(full, null, GameModIntakeStatus.NeedsReview,
                            "Select a folder or a ZIP, RAR or 7z archive."));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or InvalidDataException or JsonException or ArgumentException or NotSupportedException)
            {
                items.Add(new(input ?? "", null, GameModIntakeStatus.NeedsReview, ex.Message));
            }
            progress?.Report(new(index + 1, inputs.Length, input ?? "", "Completed"));
        }

        var report = new GameModIntakeScan(items);
        try
        {
            Directory.CreateDirectory(stateRoot);
            SaveAtomic(ReportPath, JsonSerializer.Serialize(report, PrettyJson));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MasterDebugLog.Write("MOD-INTAKE", "Could not save bulk mod-intake report.", ex);
        }
        return report;
    }

    /// <summary>
    /// Explicit user assignment of one independently packaged, review-only
    /// filesystem source. This is not an override for multi-mod bundles,
    /// FOMOD options, verified game evidence, or archive-child virtual paths.
    /// No live game installation is touched; the existing safe Inbox path owns publication.
    /// </summary>
    public async Task<GameModIntakeScan> AssignReviewedPackageAsync(
        string inputPath, string gameId, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        if (inputPath.Contains("!/", StringComparison.Ordinal))
            throw new InvalidDataException("Nested archive children need separate package review; do not assign the outer archive.");

        var source = Path.GetFullPath(inputPath);
        ValidateManualSource(source);
        return await AssignPhysicalPackageAsync(source, gameId, ct).ConfigureAwait(false);
    }

    public async Task<GameModIntakeScan> AssignReviewedPackageAsync(
        GameModIntakeItem candidate, string gameId, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.Status != GameModIntakeStatus.NeedsReview)
            throw new InvalidDataException("Select a package that still requires review.");
        if (candidate.RequiresLayoutReview)
            throw new InvalidDataException("Resolve the shared loader package layout before assigning a game.");
        if (candidate.CanSupplyAuthorInstructions)
            throw new InvalidDataException("Review the author instructions before staging the main and optional files.");
        if (candidate.SharedLoaderReview is { } loaderReview)
            return await StageWithoutSharedSettingsAsync(loaderReview, gameId, ct).ConfigureAwait(false);
        if (candidate.ArchiveReview is not { } review)
            return await AssignReviewedPackageAsync(candidate.SourcePath, gameId, ct).ConfigureAwait(false);

        var reviewedGame = ReadManualAssignmentGame(gameId, out _);
        return await WithReviewedArchivePackageAsync(review, false, async (member, budget) =>
        {
            var result = await AssignPhysicalPackageAsync(member, gameId, ct, budget, reviewedGame).ConfigureAwait(false);
            return new GameModIntakeScan([result.Items.Single() with { SourcePath = candidate.SourcePath }]);
        }, ct).ConfigureAwait(false);
    }

    public async Task<GameModIntakeScan> StageWithAuthorInstructionsAsync(
        GameModIntakeItem candidate, string instructions, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);
        if (candidate.Status != GameModIntakeStatus.NeedsReview || !candidate.CanSupplyAuthorInstructions)
            throw new InvalidDataException("Select a package with main and optional files awaiting author instructions.");
        if (instructions.Length > 65536 || instructions.Contains('\0'))
            throw new InvalidDataException("Author instructions must be plain text up to 64 KiB.");
        var note = Encoding.UTF8.GetBytes(instructions.Trim().ReplaceLineEndings("\n"));
        if (note.Length > 65536)
            throw new InvalidDataException("Author instructions must be plain text up to 64 KiB.");

        if (candidate.AuthoredArchiveReview is { } archiveReview)
            return await WithReviewedArchivePackageAsync(archiveReview, true, (member, budget) =>
                StageAuthoredPackageAsync(candidate, member, Path.GetFileName(archiveReview.ArchivePath) + " " +
                    archiveReview.Members[^1].RelativePath, note, budget, ct), ct).ConfigureAwait(false);

        var reviewed = candidate.AuthoredFolderReview!;
        var suppliedRoot = Path.GetFullPath(reviewed.FolderPath);
        ValidateSource(suppliedRoot);
        var scratch = CreateScratchPath();
        try
        {
            var packageName = SafeDisplayStem(suppliedRoot);
            var snapshot = Path.Combine(scratch, packageName);
            var budget = new IntakeBudget(collectionCopyBudget);
            var digest = await CaptureAuthoredFolderAsync(suppliedRoot, snapshot, budget, ct).ConfigureAwait(false);
            if (!string.Equals(digest, reviewed.Sha256, StringComparison.Ordinal))
                throw new InvalidDataException("The folder changed since review. Rescan it before adding instructions.");
            var files = SnapshotFolderFiles(snapshot, ct).Select(file => Path.GetRelativePath(snapshot, file));
            if (!ModBoundaryDiscovery.Discover(files).Candidates.Any(row => row.RelativePath == "." && row.AcceptsAuthorInstructions))
                throw new InvalidDataException("The reviewed folder no longer identifies one main and optional package.");
            return await StageAuthoredPackageAsync(candidate, snapshot, packageName, note, budget, ct).ConfigureAwait(false);
        }
        finally
        {
            if (Directory.Exists(scratch))
            {
                SafeRecursiveTraversal.EnsureNoReparsePoints(scratch, CancellationToken.None);
                Directory.Delete(scratch, recursive: true);
            }
        }
    }

    private async Task<GameModIntakeScan> StageAuthoredPackageAsync(GameModIntakeItem candidate, string member,
        string context, byte[] note, IntakeBudget budget, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var games = loadGames();
        var paths = SnapshotFolderFiles(member, ct).Select(file => Path.GetRelativePath(member, file)).ToArray();
        var detection = GameModIntakeClassifier.Classify(games, context, paths, ReadFolderGameHint(member, games));
        if (detection.Kind != GameModIntakeKind.Identified)
            throw new InvalidDataException("The package layout does not identify one registered game.");
        var game = ReadManualAssignmentGame(detection.GameId!, out _);
        var notePath = Path.Combine(member, "Manager supplied author instructions.txt");
        await using (var output = new FileStream(notePath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            IoBufferSize, FileOptions.Asynchronous))
            await output.WriteAsync(note, ct).ConfigureAwait(false);
        if (AuthoredPackageFamily.Read(member, game, ct).Count < 2)
            throw new InvalidDataException("The supplied instructions and file layout do not confirm how the optional files use the main package.");

        var library = GameModStorage.Resolve(managerHome, game);
        GameModStorage.EnsureDirectories(library);
        var created = await CopyDirectoryIntoInboxAsync(member, library.InboxRoot, game.Id, LoadReceipts(),
            budget, false, null, () => ConfirmManualGameRegistration(game), ct).ConfigureAwait(false);
        return new GameModIntakeScan([new(candidate.SourcePath, game.Id,
            created ? GameModIntakeStatus.Routed : GameModIntakeStatus.AlreadyPresent,
            "Main and optional files are available together in the game's Inbox.")]);
    }

    private async Task<GameModIntakeScan> WithReviewedArchivePackageAsync(
        ArchiveReviewIdentity review, bool authoredFamily,
        Func<string, IntakeBudget, Task<GameModIntakeScan>> usePackage, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var source = Path.GetFullPath(review.ArchivePath);
        ValidateManualSource(source, allowLibraryOriginal: authoredFamily);
        var members = review.Members.ToArray();
        if (!File.Exists(source) || !IsSupportedArchive(source) || members.Length is < 1 or > MaxNestedArchiveDepth)
            throw new InvalidDataException("The selected archive review no longer identifies an independent package.");

        await using var input = OpenReviewArchive(source);
        var actualDigest = Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false));
        if (!string.Equals(actualDigest, review.Sha256, StringComparison.Ordinal))
            throw new InvalidDataException("The outer archive changed since review. Rescan it before assigning a package.");

        var scratch = CreateScratchPath();
        var trustedRoot = Path.GetDirectoryName(scratch)!;
        var budget = new IntakeBudget(collectionCopyBudget);
        try
        {
            for (var index = 0; index < members.Length; index++)
            {
                ct.ThrowIfCancellationRequested();
                var member = members[index];
                var last = index == members.Length - 1;
                var familyMember = authoredFamily && last;
                var rootFamily = familyMember && member.RelativePath == ".";
                if ((!rootFamily && !PathRules.IsSafeArchiveRelativePath(member.RelativePath)) ||
                    (!last && member.Kind != ModBoundaryKind.Archive) ||
                    (familyMember ? member.Kind != ModBoundaryKind.Review
                        : member.Kind is not (ModBoundaryKind.Archive or ModBoundaryKind.Folder)))
                    throw new InvalidDataException("Invalid archive package identity. Rescan the outer archive.");

                var inspection = await archive.InspectAsync(source, ct).ConfigureAwait(false);
                if (inspection.HasSuspiciousPaths)
                    throw new InvalidDataException("Unsafe archive paths cannot be manually assigned.");
                budget.Account(inspection);
                var discovery = ModBoundaryDiscovery.Discover(inspection.Entries
                    .Where(entry => !entry.IsDirectory).Select(entry => entry.Key), Path.GetFileNameWithoutExtension(source));
                if (discovery.Candidates.Count(row => row.Kind == member.Kind &&
                    string.Equals(row.RelativePath, member.RelativePath, StringComparison.Ordinal) &&
                    (!familyMember || row.AcceptsAuthorInstructions)) != 1)
                    throw new InvalidDataException("The selected archive member is no longer an independent package.");
                if (budget.RemainingActualBytes <= 0)
                    throw new InvalidDataException("Nested mod-pack output exhausted its cumulative byte budget.");
                var extracted = Path.Combine(scratch, index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                var limits = new ArchiveExtractionLimits(MaxArchiveBytes, budget.RemainingActualBytes);
                var isDirectory = member.Kind != ModBoundaryKind.Archive;
                if (rootFamily)
                {
                    await archive.ExtractSafelyAsync(source, extracted, trustedRoot, limits, ct).ConfigureAwait(false);
                    var expanded = SnapshotFolderFiles(extracted, ct);
                    budget.AccountActual(expanded.Sum(file => new FileInfo(file).Length));
                }
                else
                {
                    var decoded = await archive.ExtractReviewedMemberAsync(source, extracted, trustedRoot,
                        limits, member.RelativePath, isDirectory, ct).ConfigureAwait(false);
                    budget.AccountActual(decoded);
                }
                source = rootFamily ? extracted :
                    Path.GetFullPath(Path.Combine(extracted, member.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                if (!ContainsPath(extracted, source) || (member.Kind == ModBoundaryKind.Archive
                    ? !File.Exists(source) || !(IsSupportedArchive(source) || last && SideloaderZipmod.IsContainerPath(source))
                    : !Directory.Exists(source)))
                    throw new InvalidDataException("The reviewed archive member could not be materialized safely.");
                RefuseReparseComponents(source);
                if (familyMember)
                {
                    var prefix = rootFamily ? "" : member.RelativePath + "/";
                    var expected = discovery.FileInventory!.Where(path => path.StartsWith(prefix, StringComparison.Ordinal))
                        .Select(path => path[prefix.Length..]).ToHashSet(StringComparer.Ordinal);
                    var observed = SnapshotFolderFiles(source, ct)
                        .Select(file => Path.GetRelativePath(source, file).Replace('\\', '/'));
                    if (!expected.SetEquals(observed))
                        throw new InvalidDataException("The reviewed package files differ from the original archive.");
                }
            }
            return await usePackage(source, budget).ConfigureAwait(false);
        }
        finally
        {
            if (Directory.Exists(scratch))
            {
                SafeRecursiveTraversal.EnsureNoReparsePoints(scratch, CancellationToken.None);
                Directory.Delete(scratch, recursive: true);
            }
        }
    }


    private async Task<GameModIntakeScan> StageWithoutSharedSettingsAsync(
        SharedLoaderArchiveReview review, string gameId, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var game = ReadManualAssignmentGame(gameId, out var games);
        if (!PathRules.Comparer.Equals(game.Id, review.GameId))
            throw new InvalidDataException("Choose the game identified in this archive review.");
        var source = Path.GetFullPath(review.ArchivePath);
        var library = GameModStorage.Resolve(managerHome, game);
        var sourceParent = Path.GetDirectoryName(source);
        // An explicitly selected original can already belong to this game's
        // Downloads or Installed collection. Inbox and scratch are never inputs.
        if (PathRules.Comparer.Equals(sourceParent, library.DownloadsRoot) ||
            PathRules.Comparer.Equals(sourceParent, library.InstalledRoot))
        {
            RefuseReparseComponents(source);
            if (games.Any(registered => ContainsPath(registered.GameRoot, source)))
                throw new InvalidDataException("Cannot read this package directly from a live game installation.");
        }
        else ValidateManualSource(source);
        await using var input = OpenReviewArchive(source);
        if (input.Length > MaxComponentArchiveBytes ||
            !string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false)),
                review.Sha256, StringComparison.Ordinal))
            throw new InvalidDataException("The archive changed. Scan it again before staging the package files.");

        var inspection = await archive.InspectAsync(source, ct).ConfigureAwait(false);
        var subset = InspectSharedLoaderSubset(inspection, Path.GetFileName(source), games,
            () => ReadArchiveGameHint(source, games));
        if (subset is null || subset.Game != game || subset.IncludedFiles != review.IncludedFiles)
            throw new InvalidDataException("The archive layout or selected game changed since review.");

        var loader = Path.Combine(game.GameRoot, subset.LoaderRoot.Replace('/', Path.DirectorySeparatorChar));
        RefuseReparseComponents(loader);
        foreach (var file in new[] { "UE4SS.dll", "UE4SS-settings.ini" })
        {
            var target = Path.Combine(loader, file);
            RefuseReparseComponents(target);
            if (!File.Exists(target))
                throw new InvalidDataException("The selected game needs its matching UE4SS loader and existing settings before staging this package.");
        }
        var mods = Path.Combine(loader, "Mods");
        RefuseReparseComponents(mods);
        if (!Directory.Exists(mods)) throw new InvalidDataException("The selected game has no matching UE4SS Mods folder.");

        var budget = new IntakeBudget(collectionCopyBudget);
        budget.Account(inspection);
        var scratch = CreateScratchPath();
        try
        {
            var expanded = Path.Combine(scratch, SafePackageName(Path.GetFileNameWithoutExtension(source)));
            await archive.ExtractSafelyAsync(source, expanded, Path.GetDirectoryName(scratch)!,
                new ArchiveExtractionLimits(MaxComponentExpandedBytes, Math.Min(MaxComponentExpandedBytes, budget.RemainingActualBytes)),
                ct).ConfigureAwait(false);
            var observed = SnapshotFolderFiles(expanded, ct).ToDictionary(
                file => Path.GetRelativePath(expanded, file).Replace('\\', '/'), PathRules.Comparer);
            if (observed.Count != subset.Members.Count ||
                subset.Members.Any(member => !observed.TryGetValue(member.Key, out var file) ||
                    !Path.GetRelativePath(expanded, file).Replace('\\', '/').Equals(member.Key, StringComparison.Ordinal) ||
                    new FileInfo(file).Length != member.Value))
                throw new InvalidDataException("Extracted files differ from the reviewed archive.");
            budget.AccountActual(observed.Values.Sum(file => new FileInfo(file).Length));
            // Only remove the withheld copy in our scratch. Its bytes stay in the held original ZIP.
            File.Delete(observed[subset.Settings]);
            var package = subset.Wrapper.Length == 0 ? expanded : Path.Combine(expanded, subset.Wrapper);
            GameModStorage.EnsureDirectories(library);
            var created = await CopyDirectoryIntoInboxAsync(package, library.InboxRoot, game.Id, LoadReceipts(),
                budget, false, null, () => ConfirmManualGameRegistration(game), ct).ConfigureAwait(false);
            return new([new(source, game.Id, created ? GameModIntakeStatus.Routed : GameModIntakeStatus.AlreadyPresent,
                $"Staged {subset.IncludedFiles} package files. Shared UE4SS settings remain in the original ZIP.")]);
        }
        finally
        {
            if (Directory.Exists(scratch))
            {
                SafeRecursiveTraversal.EnsureNoReparsePoints(scratch, CancellationToken.None);
                Directory.Delete(scratch, recursive: true);
            }
        }
    }

    private const long MaxComponentArchiveBytes = 128L * 1024 * 1024;
    private const long MaxComponentExpandedBytes = 256L * 1024 * 1024;

    private sealed record SharedLoaderSubset(GameProfile Game, string Wrapper, string Settings,
        string LoaderRoot, Dictionary<string,long> Members)
    {
        public int IncludedFiles
        {
            get
            {
                using var __mhwTrace = MasterDebugLog.BeginMethod();
                return Members.Count - 1;
            }
        }
    }

    private static SharedLoaderSubset? InspectSharedLoaderSubset(ArchiveInspection inspection,
        string archiveName, IReadOnlyList<GameProfile> games, Func<string?> readDeclaredGame)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!archiveName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            inspection.HasSuspiciousPaths || inspection.Entries.Count > 2048 ||
            inspection.ExpandedBytes > MaxComponentExpandedBytes) return null;
        var entries = inspection.Entries.Where(entry => !entry.IsDirectory).ToArray();
        var keys = entries.Select(entry => entry.Key.Replace('\\', '/')).ToArray();
        if (keys.Length < 3 || keys.Distinct(PathRules.Comparer).Count() != keys.Length) return null;
        // Only read metadata as one package after excluding multi-package
        // archives. A sibling's manifest must be interpreted in its own scope.
        const string settingsSuffix = "/Binaries/Win64/ue4ss/UE4SS-settings.ini";
        var settings = keys.Where(path => path.EndsWith(settingsSuffix, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (settings.Length != 1) return null;
        var projectScope = settings[0][..^settingsSuffix.Length];
        var scopeParts = projectScope.Split('/');
        if (scopeParts.Length is < 1 or > 2 ||
            !keys.All(path => path.StartsWith(projectScope + "/", StringComparison.OrdinalIgnoreCase) &&
                PathRules.IsSafeArchiveRelativePath(path)))
            return null;
        var detection = GameModIntakeClassifier.Classify(games, archiveName, keys, readDeclaredGame());
        if (detection.Kind != GameModIntakeKind.Identified) return null;
        var game = games.Single(item => item.Id == detection.GameId);
        if (!game.AdapterId.Equals("unreal-paks", StringComparison.OrdinalIgnoreCase) ||
            UnrealPakLayout.ProjectMount(game.ModRootRelativePath) is not { } mount) return null;
        var project = mount[..mount.IndexOf('/')];
        if (!PathRules.Comparer.Equals(project, scopeParts[^1])) return null;
        var wrapper = scopeParts.Length == 1 ? string.Empty : scopeParts[0];
        var prefix = wrapper.Length == 0 ? string.Empty : wrapper + "/";
        var settingsPath = settings[0][prefix.Length..];
        var loaderRoot = settingsPath[..settingsPath.LastIndexOf('/')];
        var modRoot = loaderRoot + "/Mods/";
        var pakRoot = mount.TrimEnd('/') + "/";
        var retained = keys.Where(path => !PathRules.Comparer.Equals(path, settings[0]))
            .Select(path => path[prefix.Length..]).ToArray();
        var scripts = retained.Where(path => path.StartsWith(modRoot, StringComparison.OrdinalIgnoreCase)).ToArray();
        var paks = retained.Except(scripts, PathRules.Comparer).ToArray();
        if (scripts.Length == 0 || paks.Length == 0 ||
            !paks.All(path => path.StartsWith(pakRoot, StringComparison.OrdinalIgnoreCase) &&
                (UnrealPakLayout.IsMember(path) || CnsPackageLayout.IsSidecarTarget(game, @"root\" + path))) ||
            !UnrealPakLayout.Complete(paks.Where(UnrealPakLayout.IsMember))) return null;

        var relativeScripts = scripts.Select(path => path[modRoot.Length..]).ToArray();
        var modName = relativeScripts[0].Split('/')[0];
        var modPrefix = modName + "/";
        if (!relativeScripts.All(path => path.StartsWith(modPrefix, StringComparison.Ordinal) &&
                !Ue4ssPackageLayout.IsSeparatePayload(path)) ||
            !relativeScripts.Any(path => Ue4ssPackageLayout.IsEntrypoint(modName, path[modPrefix.Length..])))
            return null;
        var sizes = entries.ToDictionary(entry => entry.Key.Replace('\\', '/'), entry => entry.Size, PathRules.Comparer);
        return new(game, wrapper, settings[0], loaderRoot, sizes);
    }

    private static FileStream OpenReviewArchive(string source)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            IoBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length <= MaxArchiveBytes) return stream;
        stream.Dispose();
        throw new InvalidDataException("Archive review exceeds the source byte budget.");
    }

    private void ValidateManualSource(string source, bool allowLibraryOriginal = false)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (Directory.Exists(source))
        {
            ValidateSource(source);
            return;
        }
        RefuseReparseComponents(source);
        var inLibrary = ContainsPath(managerHome, source);
        if (inLibrary && (!allowLibraryOriginal || !loadGames().Any(game =>
        {
            var library = GameModStorage.Resolve(managerHome, game);
            var parent = Path.GetDirectoryName(source);
            return PathRules.Comparer.Equals(parent, library.DownloadsRoot) ||
                PathRules.Comparer.Equals(parent, library.InstalledRoot);
        })))
            throw new InvalidDataException("Cannot assign a package from the manager's own library.");
        foreach (var registered in loadGames())
            if (ContainsPath(registered.GameRoot, source))
                throw new InvalidDataException("Cannot import directly from a live game installation.");
    }

    private GameProfile ReadManualAssignmentGame(string gameId, out GameProfile[] games)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        games = loadGames().Where(game => GameProfile.IsCanonicalId(game.Id))
            .DistinctBy(game => game.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        return games.SingleOrDefault(candidate => candidate.Id.Equals(gameId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Select a currently registered game before assigning this package.");
    }

    private void ConfirmManualGameRegistration(GameProfile selected)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (ReadManualAssignmentGame(selected.Id, out _) != selected)
            throw new InvalidDataException("The selected game registration changed during archive review. Select the game again.");
    }

    private async Task<GameModIntakeScan> AssignPhysicalPackageAsync(
        string source, string gameId, CancellationToken ct, IntakeBudget? budget = null,
        GameProfile? reviewedGame = null)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var isDirectory = Directory.Exists(source);
        var isZipmod = !isDirectory && SideloaderZipmod.IsContainerPath(source);
        if (!IsManualAssignmentSource(source))
            throw new InvalidDataException("Manual assignment requires one existing folder or ZIP/RAR/7z package.");

        var game = ReadManualAssignmentGame(gameId, out var games);
        if (reviewedGame is not null && game != reviewedGame)
            throw new InvalidDataException("The selected game registration changed during archive review. Select the game again.");
        if (isZipmod)
            return new GameModIntakeScan([await RouteZipmodAsync(source, source, games, game.Id, LoadReceipts(),
                budget ?? new IntakeBudget(collectionCopyBudget), null, null, ct).ConfigureAwait(false)]);

        // Reinspect the selected physical source at confirmation time. A report
        // row is not a trusted filesystem capability and may have become stale.
        string[] files;
        if (isDirectory)
        {
            files = SnapshotFolderFiles(source, ct)
                .Select(path => Path.GetRelativePath(source, path)).ToArray();
        }
        else
        {
            var inspection = await archive.InspectAsync(source, ct).ConfigureAwait(false);
            if (inspection.HasSuspiciousPaths)
                throw new InvalidDataException("Unsafe archive paths cannot be manually assigned.");
            if (SideloaderZipmod.HasArchiveExtension(source) && SideloaderZipmod.HasArchiveLayout(inspection))
                return new GameModIntakeScan([await RouteZipmodAsync(source, source, games, game.Id, LoadReceipts(),
                    budget ?? new IntakeBudget(collectionCopyBudget), null, null, ct).ConfigureAwait(false)]);
            new IntakeBudget(collectionCopyBudget).Account(inspection);
            files = inspection.Entries.Where(entry => !entry.IsDirectory)
                .Select(entry => entry.Key).ToArray();
        }

        var boundaries = ModBoundaryDiscovery.Discover(files, isDirectory ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source));
        if (!(isDirectory && AuthoredPackageFamily.Read(source,game,ct).Count > 1) &&
            (boundaries.Candidates.Count != 1 || boundaries.Candidates[0].Kind != ModBoundaryKind.Folder ||
             boundaries.Candidates[0].RelativePath != "."))
            throw new InvalidDataException(
                "Manual game assignment requires one independent package. Split or review nested mods and installer options separately.");

        var output = new List<GameModIntakeItem>();
        var sourceRoot = isDirectory ? source : Path.GetDirectoryName(source)!;
        await ClassifyAndRouteAsync(sourceRoot, source, isDirectory, games, output,
            LoadReceipts(), ct, budget: budget, manualGameId: game.Id).ConfigureAwait(false);
        if (output.Count != 1 ||
            output[0].Status is not (GameModIntakeStatus.Routed or GameModIntakeStatus.AlreadyPresent))
            throw new InvalidDataException("The source changed or could not be safely assigned; no manual route was confirmed.");
        return new GameModIntakeScan(output);
    }

    private sealed class ArchiveReviewContext(string path, bool allowAuthoredInstructions = true)
    {
        public string Path { get; } = path;
        public FileStream? RootStream { get; set; }
        public bool AllowAuthoredInstructions { get; } = allowAuthoredInstructions;
        private string? digest;

        public async Task<ArchiveReviewIdentity> BindAsync(
            IReadOnlyList<ArchiveReviewMember> members, CancellationToken ct)
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            if (digest is null)
            {
                var source = RootStream ?? throw new InvalidDataException("The archive review source was not held.");
                source.Position = 0;
                digest = Convert.ToHexString(await SHA256.HashDataAsync(source, ct).ConfigureAwait(false));
            }
            return new ArchiveReviewIdentity(Path, digest, Array.AsReadOnly(members.ToArray()));
        }
    }

    private sealed class IntakeBudget
    {
        public IntakeBudget(long copyBudget)
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            RemainingActualBytes = copyBudget;
        }

        public long RemainingExpandedBytes { get; private set; } = MaxArchiveBytes;
        public int RemainingEntries { get; private set; } = MaxEntriesPerSource;
        public long RemainingActualBytes { get; private set; }

        public void AccountActual(long bytes)
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            if (bytes < 0 || bytes > RemainingActualBytes)
                throw new InvalidDataException(CollectionCopyLimitError);
            RemainingActualBytes -= bytes;
        }

        public void Account(ArchiveInspection inspection)
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            if (inspection.ExpandedBytes > RemainingExpandedBytes ||
                inspection.Entries.Count > RemainingEntries)
                throw new InvalidDataException("Nested mod-pack inspection exceeded its cumulative safety budget.");
            RemainingExpandedBytes -= inspection.ExpandedBytes;
            RemainingEntries -= inspection.Entries.Count;
        }
    }

    private bool VerifiedFamily(string folder, string context, IReadOnlyList<GameProfile> games, CancellationToken ct, string[]? paths=null)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!Directory.Exists(folder)) return false;
        paths ??= SnapshotFolderFiles(folder,ct).Select(path=>Path.GetRelativePath(folder,path)).ToArray();
        if (!paths.Any(path=>Path.GetDirectoryName(path) is null or "" &&
            AuthoredPackageFamily.IsInstructionNote(path))) return false;
        var detection = GameModIntakeClassifier.Classify(games,context,paths,ReadFolderGameHint(folder,games));
        var game = games.FirstOrDefault(entry=>entry.Id==detection.GameId);
        return game is not null && detection.Kind==GameModIntakeKind.Identified &&
            AuthoredPackageFamily.Read(folder,game,ct).Count>1;
    }

    // Any file identity lost during extraction invalidates authored-family
    // proof at that directory and its ancestors, not at unrelated siblings.
    private static void MarkChangedArchiveScopes(string relative, HashSet<string> scopes)
    {
        using var trace = MasterDebugLog.BeginMethod();
        scopes.Add(".");
        for (var slash = relative.LastIndexOf('/'); slash > 0; slash = relative.LastIndexOf('/', slash - 1))
            if (!scopes.Add(relative[..slash])) break;
    }

    private async Task ScanSourceAsync(
        string root, IReadOnlyList<GameProfile> games, List<GameModIntakeItem> output,
        HashSet<string> receipts, CancellationToken ct, bool requireMultipleBoundaries = false,
        Action<int, int, string>? progressCandidate = null, bool watchedScan = false,
        IReadOnlyList<string>? watchedRootsForCleanup = null, bool independentSelectedArchives = false)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var paths = SnapshotFolderFiles(root, ct, watchedScan).Select(path => Path.GetRelativePath(root, path)).ToArray();
        var rootName = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        if (!requireMultipleBoundaries && VerifiedFamily(root,rootName,games,ct,paths))
        {
            await ClassifyAndRouteAsync(root, root, true, games, output, receipts, ct,
                gameContextHint: rootName, skipArchivedSources: watchedScan);
            return;
        }
        var discovered = ModBoundaryDiscovery.Discover(paths, Path.GetFileName(root));
        // Reanalyzing an existing tracked package must never copy its whole root as
        // a duplicate when structural evidence no longer proves several child mods.
        if (requireMultipleBoundaries &&
            discovered.Candidates.Count(candidate => candidate.Kind != ModBoundaryKind.Review) < 2)
        {
            output.Add(new(root, null, GameModIntakeStatus.Skipped,
                "The tracked source does not contain at least two independently identifiable mods."));
            return;
        }
        // Nested and unproven groups share the collection budget. Explicitly selected standalone
        // root archives receive their own existing per-download budget.
        var collectionBudget = new IntakeBudget(collectionCopyBudget);
        var reviewBudget = new IntakeBudget(collectionCopyBudget);
        var selectedScope = games.Any(game =>
            GameProfile.NormalizeId(rootName) == game.Id ||
            GameProfile.NormalizeId(rootName) == GameProfile.NormalizeId(game.DisplayName)) ? rootName : null;
        var candidateIndex = 0;
        foreach (var candidate in discovered.Candidates)
        {
            ct.ThrowIfCancellationRequested();
            var entry = candidate.RelativePath == "." ? root
                : Path.Combine(root, candidate.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            progressCandidate?.Invoke(++candidateIndex, discovered.Candidates.Count, entry);
            try
            {
                if (candidate.Kind == ModBoundaryKind.FileSet)
                {
                    await RouteFileSetAsync(root, candidate, games, output, receipts,
                        0, collectionBudget, entry, ct, selectedScope).ConfigureAwait(false);
                    continue;
                }

                var isDirectory = candidate.Kind != ModBoundaryKind.Archive;
                var hint = selectedScope;
                if (candidate.Kind == ModBoundaryKind.Review)
                {
                    hint = rootName + " " + Path.GetRelativePath(root, entry);
                    if (!candidate.RequiresSelection || !VerifiedFamily(entry, hint, games, ct))
                    {
                        var item = BoundaryReviewItem(entry, candidate);
                        if (candidate.AcceptsAuthorInstructions && !watchedScan && !requireMultipleBoundaries)
                            item = item with { AuthoredFolderReview = new(entry,
                                await CaptureAuthoredFolderAsync(entry, null, reviewBudget, ct).ConfigureAwait(false)) };
                        output.Add(item);
                        continue;
                    }
                }

                RefuseReparseComponents(entry);
                var firstItem = output.Count;
                var eligible = watchedRootsForCleanup is not null &&
                    watchedRootsForCleanup.All(watch => !ContainsPath(entry, watch));
                var stamp = eligible ? ReadSourceStamp(entry, isDirectory, ct) : null;
                var candidateBudget = independentSelectedArchives && candidate.Kind == ModBoundaryKind.Archive &&
                    !candidate.RelativePath.Contains('/') ? new IntakeBudget(collectionCopyBudget) : collectionBudget;
                await ClassifyAndRouteAsync(root, entry, isDirectory, games, output, receipts, ct,
                    0, candidateBudget, gameContextHint: hint, skipArchivedSources: watchedScan,
                    reviewArchive: isDirectory ? null : new ArchiveReviewContext(entry, !watchedScan)).ConfigureAwait(false);
                if (stamp is not null && output.Count > firstItem &&
                    output.Skip(firstItem).All(item => item.Status is GameModIntakeStatus.Routed or GameModIntakeStatus.AlreadyPresent))
                    ArchiveRoutedSource(root, entry, isDirectory, stamp, output, firstItem, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                output.Add(new(entry, null, GameModIntakeStatus.NeedsReview, ex.Message));
            }
        }
    }

    private sealed record IntakeFileStamp(string RelativePath, long Length, DateTime CreatedUtc, DateTime ModifiedUtc);

    // Bind names, boundaries and bytes when presenting the review. At confirmation,
    // fingerprint the exact copy to be staged so later source writes cannot affect it.
    private async Task<string> CaptureAuthoredFolderAsync(string source, string? snapshot, IntakeBudget budget,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        using var folderDigest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var fileDigest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[IoBufferSize];
        foreach (var file in SnapshotFolderFiles(source, ct).Order(StringComparer.Ordinal))
        {
            RefuseReparseComponents(file);
            var relative = Path.GetRelativePath(source, file).Replace('\\', '/');
            if (!PathRules.IsSafeArchiveRelativePath(relative))
                throw new InvalidDataException("The reviewed folder contains an invalid member path.");
            folderDigest.AppendData(Encoding.UTF8.GetBytes(relative + "\0"));
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                IoBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (input.Length > budget.RemainingActualBytes)
                throw new InvalidDataException(CollectionCopyLimitError);
            var target = snapshot is null ? null : Path.Combine(snapshot, relative);
            if (target is not null) Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var output = target is null ? null : new FileStream(target, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, IoBufferSize, FileOptions.Asynchronous);
            int count;
            while ((count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                budget.AccountActual(count);
                fileDigest.AppendData(buffer.AsSpan(0, count));
                if (output is not null)
                    await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            }
            folderDigest.AppendData(fileDigest.GetHashAndReset());
        }
        return Convert.ToHexString(folderDigest.GetHashAndReset());
    }

    private IntakeFileStamp[] ReadSourceStamp(string source, bool isDirectory, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        RefuseReparseComponents(source);
        var files = isDirectory ? SnapshotFolderFiles(source, ct, checkForProtectedFolders: true) : [source];
        return files.Select(file =>
        {
            var info = new FileInfo(file);
            return new IntakeFileStamp(isDirectory ? Path.GetRelativePath(source, file) : string.Empty,
                info.Length, info.CreationTimeUtc, info.LastWriteTimeUtc);
        }).ToArray();
    }

    private void ArchiveRoutedSource(string root, string source, bool isDirectory, IntakeFileStamp[] stamp,
        List<GameModIntakeItem> output, int firstItem, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ct.ThrowIfCancellationRequested();
        try
        {
            RefuseReparseComponents(root);
            var archiveRoot = Path.Combine(root, ProcessedSourceFolder);
            RefuseReparseComponents(archiveRoot);
            var slot = Path.Combine(archiveRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(slot);
            RefuseReparseComponents(slot);
            // The watched source may have been replaced while the managed copy was made.
            if (!stamp.SequenceEqual(ReadSourceStamp(source, isDirectory, ct)))
                throw new IOException("The source changed while its managed copy was being made.");
            ct.ThrowIfCancellationRequested();
            var destination = Path.Combine(slot, Path.GetFileName(source));
            if (isDirectory) Directory.Move(source, destination);
            else File.Move(source, destination);
            output[firstItem] = output[firstItem] with { ArchivedSourcePath = destination };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            output.Add(new(source, null, GameModIntakeStatus.NeedsReview,
                "The original could not be moved to the processed folder. " + ex.Message));
        }
    }

    /// <summary>
    /// Read-only structural preview for one existing tracked, direct-child library package.
    /// Unlike normal designated-folder intake this narrowly permits manager-owned sources,
    /// but never scans the library root or a live game installation.
    /// </summary>
    public ModBoundaryResult PreviewManagedCollection(
        string sourcePath, GameProfile game, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var source = ValidateManagedCollectionSource(sourcePath, game);
        return ModBoundaryDiscovery.Discover(SnapshotFolderFiles(source, ct)
            .Select(file => Path.GetRelativePath(source, file)), Path.GetFileName(source));
    }

    public ManagedCollectionLayout InspectManagedShelf(string source, GameProfile game, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var preview = PreviewManagedCollection(source, game, ct);
        if (preview.Candidates is [{ RelativePath: ".", RequiresSelection: true }])
            return new([new(source, true)], true);
        var files = (preview.FileInventory ?? []).Where(path => !ManagedCollectionNotes.IsNote(path)).ToArray();
        if (files.Length == 0)
            return new([], false);

        // A bare config has no game-relative destination. Keeping it as a reviewed source
        // preserves both its bytes and its identity without mapping it into Content/Paks.
        if (game.AdapterId == "unreal-paks" && files.All(path => !path.Contains('/')) &&
            files.Any(path => Path.GetExtension(path).Equals(".ini", StringComparison.OrdinalIgnoreCase)))
            return new([new(source, true)], true);
        var choices = preview.Candidates.Where(candidate => candidate.RequiresSelection)
            .Select(candidate => Path.GetFullPath(Path.Combine(source, candidate.RelativePath)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var comparePakCopies = game.AdapterId == "unreal-paks" && PathRules.Comparer.Equals(Path.GetFileName(source), "~mods");
        string[] notes = comparePakCopies
            ? (preview.FileInventory ?? []).Where(path => ManagedCollectionNotes.IsNote(path) && !ManagedCollectionNotes.IsShellMetadata(path))
                .Select(path => Path.GetFullPath(Path.Combine(source, path))).ToArray() : [];
        var hardChoices = preview.Candidates.Where(candidate => candidate.RequiresSelection && !candidate.IsUnattributedContainerGroup)
            .Select(candidate => Path.GetFullPath(Path.Combine(source, candidate.RelativePath)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return PartitionShelf(source, files, game, choices, hardChoices, comparePakCopies, notes, ct);
    }

    private static ManagedCollectionLayout PartitionShelf(string source, string[] files, GameProfile game, HashSet<string> choices,
        HashSet<string> hardChoices, bool comparePakCopies, string[] notes, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        while (files.Length > 0 && files.All(path => path.Contains('/')))
        {
            var prefix = files[0][..(files[0].IndexOf('/') + 1)];
            if (!files.All(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) break;
            // Never unwrap a shared loader, installer, manifest or project-qualified root.
            var enclosing = ModBoundaryDiscovery.Discover(files).Candidates;
            if (enclosing.Count < 2 || enclosing.Any(c => c.RelativePath == ".")) return new([], false);
            source = Path.Combine(source, prefix.TrimEnd('/'));
            files = files.Select(path => path[prefix.Length..]).ToArray();
        }
        if (files.Any(path => !path.Contains('/')))
        {
            var discovery = ModBoundaryDiscovery.Discover(files, Path.GetFileName(source));
            if (!discovery.Candidates.Any(c => c.Kind == ModBoundaryKind.Review && c.RelativePath == ".") ||
                !discovery.Candidates.Any(c => c.Kind == ModBoundaryKind.Folder && c.RelativePath != "."))
                return new([], false);
            var nested = PartitionShelf(source, files.Where(path => path.Contains('/')).ToArray(), game, choices, hardChoices, comparePakCopies, notes, ct);
            return nested.FullyAccounted
                ? new([.. nested.Units, ReviewShelfUnit(source, files.Where(path => !path.Contains('/')).ToArray(),
                    comparePakCopies, notes)], true)
                : new([], false);
        }
        var branches = files.GroupBy(path => path[..path.IndexOf('/')], StringComparer.OrdinalIgnoreCase).ToArray();
        var boundaries = ModBoundaryDiscovery.Discover(files);
        if (branches.Length < 2 || boundaries.Candidates.All(candidate => candidate.RelativePath == "."))
            return new([], false);
        var units = new List<ManagedCollectionUnit>();
        foreach (var branch in branches)
        {
            ct.ThrowIfCancellationRequested();
            var relative = branch.Select(path => path[(branch.Key.Length + 1)..]).ToArray();
            var branchPath = Path.Combine(source, branch.Key);
            var containers = relative.Where(UnrealPakLayout.IsMember).ToArray();
            // A project source tree may accompany a finished package. Its editor files
            // are attributable only when the same subtree contains a project descriptor.
            var clean = relative.All(UnrealPakLayout.IsMember) || UnrealPakLayout.HasBundledEditorProject(relative);
            var protectedChoice = choices.Contains(branchPath) || boundaries.Candidates.Any(c => c.Kind == ModBoundaryKind.Review &&
                c.RelativePath.Equals(branch.Key, StringComparison.OrdinalIgnoreCase) &&
                c.RequiresSelection);
            if (!protectedChoice && UnrealMovieLayout.Read(relative) is { } movies && movies.Matches(game))
            {
                try
                {
                    var verified = UnrealMovieTargets.ReadPackage(branchPath, game, ct);
                    units.Add(new(branchPath, verified is null));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    units.Add(new(branchPath, true));
                }
            }
            else if (clean && !protectedChoice && UnrealPakLayout.Complete(containers, singleStem: true))
            {
                var parent = Path.GetDirectoryName(containers[0]) ?? "";
                if (parent.EndsWith("~mods", StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(parent).Equals("~mods", StringComparison.OrdinalIgnoreCase))
                    parent = Path.GetDirectoryName(parent) ?? "";
                units.Add(new(Path.GetFullPath(Path.Combine(branchPath, parent)), false));
            }
            else
            {
                // Only descend through proven independent siblings. Reused output names
                // are commonly alternate versions that must stay together for review.
                var distinctOutputs = containers.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == containers.Length;
                var children = !protectedChoice && clean && containers.Length > 1 && distinctOutputs &&
                    relative.All(path => path.Contains('/')) ? PartitionShelf(branchPath, relative, game, choices, hardChoices, comparePakCopies, notes, ct) : new([], false);
                if (children.FullyAccounted) units.AddRange(children.Units);
                else
                {
                    var explicitChoice = hardChoices.Contains(branchPath) || boundaries.Candidates.Any(c => c.RequiresSelection &&
                        !c.IsUnattributedContainerGroup && c.RelativePath.Equals(branch.Key, StringComparison.OrdinalIgnoreCase));
                    units.Add(ReviewShelfUnit(branchPath, relative, comparePakCopies && !explicitChoice, notes));
                }
            }
        }
        return units.Any(unit => !unit.NeedsReview) ? new(units, true) : new([], false);
    }

    private static ManagedCollectionUnit ReviewShelfUnit(string source, string[] files, bool comparePakCopies, string[] notes)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var prefix = Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar;
        return new(source, true)
        {
            PakCopyCandidates = comparePakCopies && files.All(UnrealPakLayout.IsMember) &&
                UnrealPakLayout.Complete(files) && !notes.Any(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    ? files : []
        };
    }

    /// <summary>Return physical, independently selectable Unreal packages in the registered library.
    /// Discovery reads filenames only. Capturing the bytes belongs to selection and Preview.</summary>
    public IReadOnlyList<string> SelectableManagedFolders(string source, GameProfile game, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (game.AdapterId != "unreal-paks") return [];
        var preview = PreviewManagedCollection(source, game, ct);
        var inventory = preview.FileInventory ?? [];
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var members = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in inventory)
        {
            ct.ThrowIfCancellationRequested();
            var dir = Path.GetDirectoryName(file)?.Replace('\\', '/') ?? "";
            if (!members.TryGetValue(dir, out var group)) members[dir] = group = [];
            group.Add(file);
            // Ancestor counts ensure a package with unrelated sidecars never becomes selectable.
            while (dir.Length > 0)
            {
                counts[dir] = counts.GetValueOrDefault(dir) + 1;
                var separator = dir.LastIndexOf('/');
                if (separator < 0) break;
                dir = dir[..separator];
            }
        }
        var boundaries = preview.Candidates;
        // An unattributed PAK at the shelf root remains unselected. Re-evaluate only
        // its nested siblings with the same manifest, variant and package checks.
        var loose = inventory.Where(file => !file.Contains('/')).ToArray();
        if (boundaries.All(candidate => candidate.Kind == ModBoundaryKind.Review) &&
            loose.Length > 0 && loose.All(UnrealPakLayout.IsMember))
            boundaries = ModBoundaryDiscovery.Discover(inventory.Where(file => file.Contains('/'))).Candidates;
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in boundaries.Where(c => c.Kind == ModBoundaryKind.Folder))
        {
            var leaf = candidate.RelativePath.Replace('\\', '/');
            if (!members.TryGetValue(leaf, out var files) || !UnrealPakLayout.Complete(files, singleStem: true)) continue;
            var name = leaf.EndsWith("/~mods", StringComparison.OrdinalIgnoreCase) ? leaf[..^6] : leaf;
            if (name == "." || name.Equals("~mods", StringComparison.OrdinalIgnoreCase) ||
                !counts.TryGetValue(name, out var total) || total != files.Count) continue;
            selected.Add(Path.GetFullPath(Path.Combine(source, name)));
        }
        return selected.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// Read-only complete file-accounting preview of a managed package. Unlike
    /// automatic import this reports even one, incomplete, ambiguous or unknown
    /// companion group. It never writes to Inbox, State or a live game tree.
    /// </summary>
    public ModLayoutInspection PreviewManagedCollectionLayout(
        string sourcePath, GameProfile game, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var inventory = PreviewManagedCollection(sourcePath, game, ct);
        return ModLayoutPreview.Inspect(inventory, game, ct);
    }

    /// <summary>
    /// Copies only proven independent children of an already tracked source to their
    /// registered game Inboxes. The original package, database ID, activation and
    /// live-game files are never modified or retired by reanalysis.
    /// </summary>
    public async Task<GameModIntakeScan> ImportManagedCollectionAsync(
        string sourcePath, GameProfile game, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var source = ValidateManagedCollectionSource(sourcePath, game);
        var boundaries = PreviewManagedCollection(source, game, ct);
        if (boundaries.Candidates.Count(candidate => candidate.Kind != ModBoundaryKind.Review) < 2)
            return new GameModIntakeScan([
                new GameModIntakeItem(source, null, GameModIntakeStatus.Skipped,
                    "The tracked source is not a proven multi-mod collection; nothing was copied.")
            ]);

        var games = loadGames().Where(candidate => GameProfile.IsCanonicalId(candidate.Id))
            .DistinctBy(candidate => candidate.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        var items = new List<GameModIntakeItem>();
        await ScanSourceAsync(source, games, items, LoadReceipts(), ct,
            requireMultipleBoundaries: true).ConfigureAwait(false);
        var report = new GameModIntakeScan(items);
        try
        {
            Directory.CreateDirectory(stateRoot);
            SaveAtomic(ReportPath, JsonSerializer.Serialize(report, PrettyJson));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MasterDebugLog.Write("MOD-INTAKE", "Could not persist the managed-collection reanalysis report.", ex);
        }
        return report;
    }

    private string ValidateManagedCollectionSource(string sourcePath, GameProfile game)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(game);
        var registeredGames = loadGames().Where(candidate => GameProfile.IsCanonicalId(candidate.Id))
            .ToArray();
        var registered = registeredGames.SingleOrDefault(candidate =>
            candidate.Id.Equals(game.Id, StringComparison.OrdinalIgnoreCase));
        if (registered is null)
            throw new InvalidDataException("Reanalysis requires the current registered game profile.");

        var source = Path.GetFullPath(sourcePath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException("Tracked mod source directory is unavailable: " + source);

        var library = GameModStorage.Resolve(managerHome, registered);
        var parent = Path.GetDirectoryName(source);
        var isDirectPackage = new[] { library.InstalledRoot, library.LegacyInstalledRoot }
            .Any(root => string.Equals(parent,
                Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase));
        if (!isDirectPackage)
            throw new InvalidDataException(
                "Only an existing direct-child installed library package can be reanalyzed.");

        if (registeredGames.Any(candidate => ContainsPath(candidate.GameRoot, source)))
            throw new InvalidDataException("Live game files cannot be reanalyzed as managed packages.");

        RefuseReparseComponents(source);
        return source;
    }

    /// <summary>
    /// Materialize one exact, verified companion group into dedicated catalog-invisible
    /// scratch storage. Reuse the existing folder classifier, digest/receipts and Inbox
    /// publication contract rather than adding a second importer.
    /// </summary>
    private async Task RouteFileSetAsync(
        string sourceDirectory, ModBoundaryCandidate candidate, IReadOnlyList<GameProfile> games,
        List<GameModIntakeItem> output, HashSet<string> receipts,
        int nestedDepth, IntakeBudget budget, string provenance, CancellationToken ct, string? gameContextHint = null)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (candidate.Kind != ModBoundaryKind.FileSet || candidate.Files is not { Count: > 0 })
            throw new InvalidDataException("A virtual package must identify its exact source files.");

        var scratch = CreateScratchPath();
        var package = Path.Combine(scratch, SafePackageName(candidate.RelativePath));
        try
        {
            Directory.CreateDirectory(package);
            long copiedBytes = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var buffer = new byte[IoBufferSize];
            foreach (var relative in candidate.Files)
            {
                ct.ThrowIfCancellationRequested();
                var normalized = relative.Replace('\\', '/');
                if (normalized.StartsWith('/') || normalized.Split('/').Any(part =>
                        part is "" or "." or ".." || part.Contains(':')) || !seen.Add(normalized))
                    throw new InvalidDataException("An unsafe or duplicate virtual mod-package path was refused.");

                var gameRelative = normalized;
                if (!string.IsNullOrWhiteSpace(candidate.SourcePrefix))
                {
                    var wrapper = candidate.SourcePrefix.Replace('\\', '/').TrimEnd('/');
                    if (!normalized.StartsWith(wrapper + "/", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("A virtual mod-package member did not belong to its source wrapper.");
                    gameRelative = normalized[(wrapper.Length + 1)..];
                }
                var input = Path.GetFullPath(Path.Combine(sourceDirectory,
                    normalized.Replace('/', Path.DirectorySeparatorChar)));
                var destination = Path.GetFullPath(Path.Combine(package,
                    gameRelative.Replace('/', Path.DirectorySeparatorChar)));
                if (!ContainsPath(sourceDirectory, input) || !ContainsPath(package, destination))
                    throw new InvalidDataException("A virtual mod-package path escaped its staging boundary.");
                RefuseReparseComponents(input);
                RefuseReparseComponents(destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                RefuseReparseComponents(destination);

                await using var reader = new FileStream(input, FileMode.Open, FileAccess.Read,
                    FileShare.Read, IoBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using var writer = new FileStream(destination, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, IoBufferSize, FileOptions.Asynchronous);
                int count;
                while ((count = await reader.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    if (count > MaxArchiveBytes - copiedBytes)
                        throw new InvalidDataException("A virtual mod package exceeded its 8 GiB staging budget.");
                    copiedBytes += count;
                    budget.AccountActual(count);
                    await writer.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                }
            }
            await ClassifyAndRouteAsync(sourceDirectory, package, true, games, output,
                receipts, ct, nestedDepth, budget, provenance, gameContextHint).ConfigureAwait(false);
        }
        finally
        {
            if (Directory.Exists(scratch))
            {
                // Cleanup must still check the full owned scratch tree even when
                // the requested import was cancelled.
                SafeRecursiveTraversal.EnsureNoReparsePoints(scratch, CancellationToken.None);
                Directory.Delete(scratch, recursive: true);
            }
        }
    }

    private static IntakeExtractionProgress? CreateExtractionProgress(
        IProgress<GameModIntakeProgress>? progress, int completed, int total, string source)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return progress is null ? null : new IntakeExtractionProgress(progress, completed, total, source);
    }

    private sealed class IntakeExtractionProgress(
        IProgress<GameModIntakeProgress> progress, int completed, int total, string source)
        : IProgress<ArchiveExtractionProgress>
    {
        public void Report(ArchiveExtractionProgress update)
        {
            using var trace = MasterDebugLog.BeginMethod();
            progress.Report(new(completed, total, source,
                FormattableString.Invariant($"Extracting {update.CompletedBytes} / {update.TotalBytes} bytes")));
        }
    }

    private static GameModIntakeItem BoundaryReviewItem(string source, ModBoundaryCandidate candidate)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return new(source, null, GameModIntakeStatus.NeedsReview, candidate.Evidence)
        {
            LayoutReview = candidate.RequiresLayoutReview ? ModLayoutPreview.DescribeHeldGroup(candidate) : null
        };
    }

    private static async Task<GameModIntakeItem> ArchiveBoundaryReviewItemAsync(string source,
        ModBoundaryCandidate candidate, ArchiveReviewContext? review, IReadOnlyList<ArchiveReviewMember>? members,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var item = BoundaryReviewItem(source, candidate);
        if (!candidate.AcceptsAuthorInstructions || review is not { AllowAuthoredInstructions: true })
            return item;
        var identity = await review.BindAsync([.. members ?? [], new(candidate.RelativePath, candidate.Kind)], ct)
            .ConfigureAwait(false);
        return item with { AuthoredArchiveReview = identity };
    }

    private static string AppendArchiveMemberLabel(string source, string relativePath)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // Keep the display separator distinct from text in a literal member name.
        return source + "!/" + relativePath.Replace("%", "%25", StringComparison.Ordinal)
            .Replace("!", "%21", StringComparison.Ordinal);
    }

    private async Task ClassifyAndRouteAsync(
        string sourceRoot, string source, bool isDirectory, IReadOnlyList<GameProfile> games,
        List<GameModIntakeItem> output, HashSet<string> receipts, CancellationToken ct,
        int nestedDepth = 0, IntakeBudget? budget = null, string? provenance = null,
        string? gameContextHint = null, string? manualGameId = null,
        Action<long, long>? copyProgress = null,
        IProgress<ArchiveExtractionProgress>? extractionProgress = null, bool skipArchivedSources = false,
        Action? publicationWait = null, ArchiveReviewContext? reviewArchive = null,
        IReadOnlyList<ArchiveReviewMember>? reviewMembers = null)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        budget ??= new IntakeBudget(collectionCopyBudget);
        var reportSource = provenance ?? source;
        await using var reviewSource = reviewArchive is not null && reviewMembers is null
            ? OpenReviewArchive(source) : null;
        if (reviewSource is not null)
            reviewArchive!.RootStream = reviewSource;
        if (nestedDepth > MaxNestedArchiveDepth)
        {
            output.Add(new(reportSource, null, GameModIntakeStatus.NeedsReview,
                "Nested mod archives exceed the safe depth limit."));
            return;
        }
        if (!isDirectory && SideloaderZipmod.IsContainerPath(source))
        {
            output.Add(await RouteZipmodAsync(source, reportSource, games, manualGameId, receipts, budget,
                reviewArchive, reviewMembers, ct).ConfigureAwait(false));
            return;
        }

        var context = Path.GetRelativePath(sourceRoot, source);
        if (Path.IsPathRooted(context) || context.StartsWith(".." + Path.DirectorySeparatorChar,
                StringComparison.Ordinal))
            context = Path.GetFileName(source);
        if (!string.IsNullOrWhiteSpace(gameContextHint))
            context = gameContextHint + " " + context;

        string[] paths;
        GameModIntakeDetection? detection = null;
        if (isDirectory)
        {
            paths = SnapshotFolderFiles(source, ct, skipArchivedSources).Select(path => Path.GetRelativePath(source, path)).ToArray();
            if (paths.Any(path => path.Replace('\\', '/')
                .EndsWith("fomod/ModuleConfig.xml", StringComparison.OrdinalIgnoreCase)))
            {
                output.Add(new(reportSource, null, GameModIntakeStatus.NeedsReview,
                    "FOMOD installer options need manual selection; source left untouched."));
                return;
            }
        }
        else
        {
            var info = await archive.InspectAsync(source, ct).ConfigureAwait(false);
            if (info.HasSuspiciousPaths)
                throw new InvalidDataException("Unsafe archive paths require manual review.");
            if (SideloaderZipmod.HasArchiveExtension(source) && SideloaderZipmod.HasArchiveLayout(info))
            {
                output.Add(await RouteZipmodAsync(source, reportSource, games, manualGameId, receipts, budget,
                    reviewArchive, reviewMembers, ct).ConfigureAwait(false));
                return;
            }
            budget.Account(info);
            paths = info.Entries.Where(entry => !entry.IsDirectory).Select(entry => entry.Key).ToArray();
            var discovery = ModBoundaryDiscovery.Discover(paths, Path.GetFileNameWithoutExtension(source));
            if (nestedDepth == 0 && reviewSource is not null && reviewSource.Length <= MaxComponentArchiveBytes &&
                InspectSharedLoaderSubset(info, Path.GetFileName(source), games, () => ReadArchiveGameHint(source, games)) is { } subset)
            {
                reviewSource.Position = 0;
                var digest = Convert.ToHexString(await SHA256.HashDataAsync(reviewSource, ct).ConfigureAwait(false));
                output.Add(new GameModIntakeItem(reportSource, subset.Game.Id, GameModIntakeStatus.NeedsReview,
                    $"Stage {subset.IncludedFiles} package files separately. Keep the shared UE4SS settings in the original ZIP.")
                {
                    SharedLoaderReview = new(source, digest, subset.Game.Id, subset.IncludedFiles)
                });
                return;
            }
            var soleBoundary = discovery.Candidates.Count == 1 ? discovery.Candidates[0] : null;
            var singlePackage = soleBoundary is { Kind: ModBoundaryKind.Folder, RelativePath: "." };
            if (!singlePackage && soleBoundary is
                { RequiresSelection: false, Kind: ModBoundaryKind.Folder or ModBoundaryKind.Review })
            {
                detection = GameModIntakeClassifier.Classify(games, context, paths, ReadArchiveGameHint(source, games));
                var identifiedGame = detection.Kind == GameModIntakeKind.Identified
                    ? games.Single(game => game.Id.Equals(detection.GameId, StringComparison.OrdinalIgnoreCase))
                    : null;
                // The authored directory is the loader identity. Splitting would remove it.
                singlePackage = identifiedGame is not null &&
                    ModBoundaryDiscovery.CanImportNamedUe4ssArchive(info, identifiedGame, paths);
            }
            // No extraction is necessary when every candidate requires review.
            // Preserve each incomplete group as a separate evidence-bearing row.
            if (!singlePackage && discovery.Candidates.Count > 0 &&
                discovery.Candidates.All(candidate => candidate.Kind == ModBoundaryKind.Review) &&
                !(discovery.Candidates.Any(candidate=>candidate.RequiresSelection) &&
                    info.Entries.Any(entry=>!entry.IsDirectory && AuthoredPackageFamily.IsInstructionNote(entry.Key))))
            {
                foreach (var candidate in discovery.Candidates)
                {
                    var childProvenance = candidate.RelativePath == "." ? reportSource
                        : AppendArchiveMemberLabel(reportSource, candidate.RelativePath);
                    output.Add(await ArchiveBoundaryReviewItemAsync(childProvenance, candidate, reviewArchive,
                        reviewMembers, ct).ConfigureAwait(false));
                }
                return;
            }

            if (!singlePackage)
            {
                if (discovery.Candidates.Count == 0)
                {
                    output.Add(new(reportSource, null, GameModIntakeStatus.NeedsReview,
                        "Archive has no safely identifiable mod packages."));
                    return;
                }
                if (nestedDepth >= MaxNestedArchiveDepth)
                {
                    output.Add(new(reportSource, null, GameModIntakeStatus.NeedsReview,
                        "Nested mod archives exceed the safe depth limit."));
                    return;
                }

                var scratch = CreateScratchPath();
                var trustedRoot = Path.GetDirectoryName(scratch)!;
                try
                {
                    if (budget.RemainingActualBytes <= 0)
                        throw new InvalidDataException("Nested mod-pack output exhausted its cumulative byte budget.");
                    var extracted = Path.Combine(scratch,SafePackageName(Path.GetFileNameWithoutExtension(source)));
                    await archive.ExtractSafelyAsync(source, extracted, trustedRoot,
                        new ArchiveExtractionLimits(MaxArchiveBytes, budget.RemainingActualBytes),
                        extractionProgress, ct)
                        .ConfigureAwait(false);
                    // Authored relationships must be proven against the original
                    // member inventory, not names collapsed by Windows extraction.
                    var remainingOriginal = (discovery.FileInventory ??
                        throw new InvalidDataException("Original archive inventory is unavailable."))
                        .ToHashSet(StringComparer.Ordinal);
                    var changedScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    long expandedBytes = 0;
                    foreach (var file in SnapshotFolderFiles(extracted, ct))
                    {
                        var relative = Path.GetRelativePath(extracted, file).Replace('\\', '/');
                        if (!remainingOriginal.Remove(relative))
                            MarkChangedArchiveScopes(relative, changedScopes);
                        var length = new FileInfo(file).Length;
                        if (length > budget.RemainingActualBytes - expandedBytes)
                            throw new InvalidDataException("Nested mod-pack actual expansion exceeded its budget.");
                        expandedBytes += length;
                    }
                    foreach (var missing in remainingOriginal)
                    {
                        ct.ThrowIfCancellationRequested();
                        MarkChangedArchiveScopes(missing, changedScopes);
                    }
                    budget.AccountActual(expandedBytes);
                    var archiveContext=(gameContextHint ?? "")+" "+Path.GetFileName(source);
                    if (!changedScopes.Contains(".") && VerifiedFamily(extracted,archiveContext,games,ct))
                    {
                        await ClassifyAndRouteAsync(extracted,extracted,true,games,output,receipts,ct,nestedDepth+1,budget,reportSource,archiveContext);
                        return;
                    }
                    foreach (var candidate in discovery.Candidates)
                    {
                        ct.ThrowIfCancellationRequested();
                        var child = candidate.RelativePath == "." ? extracted
                            : Path.Combine(extracted, candidate.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                        var childProvenance = AppendArchiveMemberLabel(reportSource, candidate.RelativePath);
                        var childGameContextHint = discovery.Candidates.Count == 1
                            && candidate.Kind == ModBoundaryKind.Folder
                            ? gameContextHint ?? Path.GetFileName(source) : gameContextHint;
                        try
                        {
                            if (candidate.Kind == ModBoundaryKind.Review)
                            {
                                var hint = (gameContextHint ?? Path.GetFileName(source)) + " " + candidate.RelativePath;
                                if (candidate.RequiresSelection && changedScopes.Contains(candidate.RelativePath))
                                {
                                    output.Add(new(childProvenance, null, GameModIntakeStatus.NeedsReview,
                                        "Original archive member names changed during extraction; case-colliding or changed paths require review."));
                                    continue;
                                }
                                if (candidate.RequiresSelection && VerifiedFamily(child,hint,games,ct))
                                {
                                    await ClassifyAndRouteAsync(extracted,child,true,games,output,receipts,ct,nestedDepth+1,budget,childProvenance,hint);
                                    continue;
                                }
                                output.Add(await ArchiveBoundaryReviewItemAsync(childProvenance, candidate, reviewArchive,
                                    reviewMembers, ct).ConfigureAwait(false));
                                continue;
                            }
                            if (candidate.Kind == ModBoundaryKind.FileSet)
                                await RouteFileSetAsync(extracted, candidate, games, output, receipts,
                                    nestedDepth + 1, budget, childProvenance, ct, childGameContextHint).ConfigureAwait(false);
                            else
                            {
                                RefuseReparseComponents(child);
                                await ClassifyAndRouteAsync(extracted, child,
                                    candidate.Kind == ModBoundaryKind.Folder,
                                    games, output, receipts, ct, nestedDepth + 1, budget, childProvenance,
                                    childGameContextHint, extractionProgress: extractionProgress,
                                    publicationWait: publicationWait, reviewArchive: reviewArchive,
                                    reviewMembers: reviewArchive is null ? null :
                                        [.. reviewMembers ?? [], new(candidate.RelativePath, candidate.Kind)])
                                    .ConfigureAwait(false);
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                        {
                            output.Add(new(childProvenance, null, GameModIntakeStatus.NeedsReview, ex.Message));
                        }
                    }
                }
                finally
                {
                    // Only delete our dedicated scratch; never traverse a substituted reparse point.
                    if (Directory.Exists(scratch))
                    {
                        SafeRecursiveTraversal.EnsureNoReparsePoints(scratch);
                        Directory.Delete(scratch, recursive: true);
                    }
                }
                return;
            }

        }

        detection ??= GameModIntakeClassifier.Classify(games, context, paths,
            isDirectory ? ReadFolderGameHint(source, games) : ReadArchiveGameHint(source, games));
        if (manualGameId is not null && detection.Kind == GameModIntakeKind.Identified)
            throw new InvalidDataException(
                "This package already has a supported game identity; rescan instead of overriding strong evidence.");
        if (manualGameId is null && detection.Kind != GameModIntakeKind.Identified)
        {
            var review = reviewArchive is not null && reviewMembers is { Count: > 0 }
                ? await reviewArchive.BindAsync(reviewMembers, ct).ConfigureAwait(false) : null;
            output.Add(new(reportSource, null, GameModIntakeStatus.NeedsReview, detection.Reason)
                { ArchiveReview = review });
            return;
        }
        var resolvedGameId = manualGameId ?? detection.GameId!;
        var owner = games.Single(game => game.Id.Equals(resolvedGameId, StringComparison.OrdinalIgnoreCase));
        if (UnrealMovieLayout.Read(paths) is { } movies)
            UnrealMovieTargets.VerifyReplacements(movies, owner, ct);
        var library = GameModStorage.Resolve(managerHome, owner);
        GameModStorage.EnsureDirectories(library);
        RefuseReparseComponents(library.InboxRoot);
        Action? confirmRegistration = manualGameId is null ? null : () => ConfirmManualGameRegistration(owner);
        var wasCreated = isDirectory
            ? await CopyDirectoryIntoInboxAsync(source, library.InboxRoot, owner.Id, receipts, budget,
                skipArchivedSources, publicationWait, confirmRegistration, ct).ConfigureAwait(false)
            : await CopyArchiveIntoInboxAsync(source, library.InboxRoot, owner.Id, receipts, budget,
                copyProgress, publicationWait, confirmRegistration, ct).ConfigureAwait(false);
        output.Add(new(reportSource, owner.Id,
            wasCreated ? GameModIntakeStatus.Routed : GameModIntakeStatus.AlreadyPresent,
            wasCreated
                ? manualGameId is null ? detection.Reason
                    : "Manually assigned to the selected registered game after explicit review; original source preserved."
                : "Identical mod already exists in this game's Inbox or processed receipts."));
    }

    private async Task<GameModIntakeItem> RouteZipmodAsync(string source, string reportSource,
        IReadOnlyList<GameProfile> games, string? selectedId, HashSet<string> receipts, IntakeBudget budget,
        ArchiveReviewContext? reviewArchive, IReadOnlyList<ArchiveReviewMember>? reviewMembers, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        RefuseReparseComponents(source);
        await using var input = File.OpenRead(source);
        var manifest = SideloaderZipmod.Read(input);
        var candidates = games.Where(manifest.Matches).ToArray();
        var selected = selectedId is not null
            ? candidates.SingleOrDefault(game => PathRules.Comparer.Equals(game.Id, selectedId))
            : manifest.Games.Count > 0 && candidates.Length == 1 ? candidates[0] : null;
        if (selected is null)
        {
            if (selectedId is not null)
                throw new InvalidDataException("The selected game is incompatible with this Sideloader manifest.");
            var review = reviewArchive is not null && reviewMembers is { Count: > 0 }
                ? await reviewArchive.BindAsync(reviewMembers, ct).ConfigureAwait(false) : null;
            return new GameModIntakeItem(reportSource, null, GameModIntakeStatus.NeedsReview,
                "Select the registered Sideloader game for this intact zipmod.")
                { ArchiveReview = review };
        }

        if (input.Length > budget.RemainingActualBytes / 2)
            throw new InvalidDataException(CollectionCopyLimitError);
        var library = GameModStorage.Resolve(managerHome, selected);
        GameModStorage.EnsureDirectories(library);
        var scratch = CreateScratchPath();
        var package = Path.Combine(scratch, SafeDisplayStem(source));
        try
        {
            var mods = Directory.CreateDirectory(Path.Combine(package, "mods"));
            input.Position = 0;
            var target = Path.Combine(mods.FullName, Path.GetFileName(source));
            await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                await input.CopyToAsync(output, ct).ConfigureAwait(false);
            budget.AccountActual(input.Length);
            var created = await CopyDirectoryIntoInboxAsync(package, library.InboxRoot, selected.Id, receipts,
                budget, false, null, () => ConfirmManualGameRegistration(selected), ct).ConfigureAwait(false);
            return new(reportSource, selected.Id, created ? GameModIntakeStatus.Routed : GameModIntakeStatus.AlreadyPresent,
                "Sideloader archive staged intact for the selected game.");
        }
        finally
        {
            if (Directory.Exists(scratch))
            {
                SafeRecursiveTraversal.EnsureNoReparsePoints(scratch, CancellationToken.None);
                Directory.Delete(scratch, recursive: true);
            }
        }
    }

    private async Task<bool> CopyArchiveIntoInboxAsync(string source, string inboxRoot, string gameId,
        HashSet<string> receipts, IntakeBudget budget, Action<long, long>? copyProgress,
        Action? publicationWait, Action? confirmRegistration, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var inputBytes = new FileInfo(source).Length;
        if (inputBytes > MaxArchiveBytes)
            throw new InvalidDataException("Archive exceeds the automatic intake 8 GiB copy limit.");
        if (inputBytes > budget.RemainingActualBytes)
            throw new InvalidDataException(CollectionCopyLimitError);
        var scratch = CreateScratchPath();
        try
        {
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                IoBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(scratch, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                IoBufferSize, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                var buffer = new byte[IoBufferSize];
                int count;
                long total = 0;
                long nextProgress = 0;
                while ((count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += count;
                    if (total > MaxArchiveBytes) throw new InvalidDataException("Archive grew beyond the intake copy budget.");
                    budget.AccountActual(count);
                    digest.AppendData(buffer.AsSpan(0, count));
                    await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                    // Report copied bytes, not just archive count. Synchronous progress
                    // callbacks may cancel; never publish a partially copied package.
                    if (copyProgress is not null && (total >= nextProgress || total == inputBytes))
                    {
                        copyProgress(total, inputBytes);
                        ct.ThrowIfCancellationRequested();
                        nextProgress = total + 4L * 1024 * 1024;
                    }
                }
                await output.FlushAsync(ct).ConfigureAwait(false);
            }
            var sha = Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
            var receiptKey = ReceiptKey(gameId, sha, isDirectory: false);
            if (receipts.Contains(receiptKey))
            {
                confirmRegistration?.Invoke();
                return false;
            }
            // A second manager process may have published a receipt since this import
            // loaded its initial snapshot. Serialize only final publication, not I/O.
            await using var receiptLease = await AcquireReceiptWriterLockAsync(publicationWait, ct).ConfigureAwait(false);
            confirmRegistration?.Invoke();
            var durableReceipts = LoadReceipts();
            if (durableReceipts.Contains(receiptKey))
            {
                receipts.UnionWith(durableReceipts);
                return false;
            }
            // Capacity is part of publication admission, not a post-move check.
            // Hold the same receipt lease from this check through persistence.
            EnsureReceiptCapacity(durableReceipts);
            var filename = SafeDisplayStem(source) + "-" + sha + Path.GetExtension(source).ToLowerInvariant();
            var destination = Path.Combine(inboxRoot, filename);
            RefuseReparseComponents(inboxRoot);
            if (File.Exists(destination))
            {
                RefuseReparseComponents(destination);
                await using var existing = File.OpenRead(destination);
                var existingSha = Convert.ToHexString(await SHA256.HashDataAsync(existing, ct).ConfigureAwait(false));
                if (!existingSha.Equals(sha, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("An existing auto-sorted package is corrupt; it was not overwritten.");
                confirmRegistration?.Invoke();
                RememberReceipt(receipts, durableReceipts, receiptKey);
                return false;
            }
            File.Move(scratch, destination);
            RememberReceipt(receipts, durableReceipts, receiptKey);
            return true;
        }
        finally
        {
            if (File.Exists(scratch)) File.Delete(scratch);
        }
    }

    private async Task<bool> CopyDirectoryIntoInboxAsync(string source, string inboxRoot, string gameId,
        HashSet<string> receipts, IntakeBudget budget, bool skipArchivedSources, Action? publicationWait, Action? confirmRegistration,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var files = SnapshotFolderFiles(source, ct, skipArchivedSources);
        // Reject a too-large candidate before allocating scratch or spending the
        // shared budget, so a smaller unrelated sibling can still be imported.
        long plannedBytes = 0;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            RefuseReparseComponents(file);
            var bytes = new FileInfo(file).Length;
            if (bytes < 0 || bytes > budget.RemainingActualBytes - plannedBytes)
                throw new InvalidDataException(CollectionCopyLimitError);
            plannedBytes += bytes;
        }
        var scratch = CreateScratchPath();
        Directory.CreateDirectory(scratch);
        try
        {
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                RefuseReparseComponents(file);
                var relative = Path.GetRelativePath(source, file);
                digest.AppendData(Encoding.UTF8.GetBytes(relative.Replace('\\', '/').ToLowerInvariant() + "\n"));
                var target = Path.Combine(scratch, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                    IoBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    IoBufferSize, FileOptions.Asynchronous);
                var buffer = new byte[IoBufferSize];
                int count;
                while ((count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += count;
                    if (total > MaxArchiveBytes) throw new InvalidDataException("Folder exceeds the 8 GiB intake copy budget.");
                    budget.AccountActual(count);
                    digest.AppendData(buffer.AsSpan(0, count));
                    await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                }
            }
            var sha = Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
            var receiptKey = ReceiptKey(gameId, sha, isDirectory: true);
            if (receipts.Contains(receiptKey))
            {
                confirmRegistration?.Invoke();
                return false;
            }
            // A second manager process may have published a receipt since this import
            // loaded its initial snapshot. Serialize only final publication, not I/O.
            await using var receiptLease = await AcquireReceiptWriterLockAsync(publicationWait, ct).ConfigureAwait(false);
            confirmRegistration?.Invoke();
            var durableReceipts = LoadReceipts();
            if (durableReceipts.Contains(receiptKey))
            {
                receipts.UnionWith(durableReceipts);
                return false;
            }
            // Capacity is part of publication admission, not a post-move check.
            // Hold the same receipt lease from this check through persistence.
            EnsureReceiptCapacity(durableReceipts);
            var destination = Path.Combine(inboxRoot, SafeDisplayStem(source) + "-" + sha);
            RefuseReparseComponents(inboxRoot);
            if (Directory.Exists(destination))
            {
                RefuseReparseComponents(destination);
                var other = await HashDirectoryAsync(destination, ct).ConfigureAwait(false);
                if (!other.Equals(sha, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("An existing auto-sorted folder is corrupt; it was not overwritten.");
                confirmRegistration?.Invoke();
                RememberReceipt(receipts, durableReceipts, receiptKey);
                return false;
            }
            Directory.Move(scratch, destination);
            RememberReceipt(receipts, durableReceipts, receiptKey);
            return true;
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
    }

    private async Task<string> HashDirectoryAsync(string directory, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in SnapshotFolderFiles(directory, ct))
        {
            var relative = Path.GetRelativePath(directory, file);
            digest.AppendData(Encoding.UTF8.GetBytes(relative.Replace('\\', '/').ToLowerInvariant() + "\n"));
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, IoBufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var buffer = new byte[IoBufferSize];
            int count;
            while ((count = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                digest.AppendData(buffer.AsSpan(0, count));
        }
        return Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
    }

    private string[] SnapshotFolderFiles(string folder, CancellationToken ct, bool skipArchivedSources = false,
        bool checkForProtectedFolders = false)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var files = new List<string>();
        var queue = new Queue<(string Folder, int Depth)>();
        var visitedEntries = 0;
        queue.Enqueue((folder, 0));
        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (current, depth) = queue.Dequeue();
            RefuseReparseComponents(current);
            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                ct.ThrowIfCancellationRequested();
                if ((skipArchivedSources || checkForProtectedFolders) && IsProtectedWatchFolder(Path.GetFileName(entry)))
                {
                    if (checkForProtectedFolders)
                        throw new InvalidDataException("A package cannot be moved across a Steam or processed folder.");
                    continue;
                }
                // Count each enumerated file or directory once, including empty
                // directories removed from the queue on earlier iterations.
                // Queue size + file count alone does not bound total traversal.
                if (++visitedEntries > inventoryEntryBudget)
                    throw new InvalidDataException($"Mod intake exceeded its {inventoryEntryBudget:N0}-file-and-folder safety budget; import a smaller collection.");
                RefuseReparseComponents(entry);
                if (Directory.Exists(entry))
                {
                    if (depth >= MaxContainerDepth)
                        throw new InvalidDataException("Mod intake exceeded the safe 64-directory-level traversal limit; use a shallower selected collection.");
                    queue.Enqueue((entry, depth + 1));
                }
                else if (File.Exists(entry)) files.Add(entry);
            }
        }
        return files.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static bool IsManualAssignmentSource(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return Directory.Exists(path) || File.Exists(path) &&
            (IsSupportedArchive(path) || SideloaderZipmod.IsContainerPath(path));
    }

    private static bool IsSupportedArchive(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".rar" or ".7z";
    }

    private static string SafePackageName(string source)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var name = Directory.Exists(source) ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        var slug = GameProfile.NormalizeId(name);
        return slug[..Math.Min(slug.Length, 48)];
    }

    // Retain the original human title separately from SHA-based receipt identity.
    // Keep the original letter case and readable spaces; the suffix still makes
    // archived downloads unique. Unsafe or excessive names use the safe slug.
    private static string SafeDisplayStem(string source)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var name = Directory.Exists(source)
            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(source))
            : Path.GetFileNameWithoutExtension(source);
        name = name.Length > 80 ? name[..80].TrimEnd(' ', '.') : name;
        return PathRules.IsSafeArchiveRelativePath(name) ? name : SafePackageName(source);
    }

    private string CreateScratchPath()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var root = Path.Combine(stateRoot, "ModIntakeScratch");
        RefuseReparseComponents(stateRoot);
        if (Directory.Exists(root)) RefuseReparseComponents(root);
        Directory.CreateDirectory(root);
        return Path.Combine(root, "intake-" + Guid.NewGuid().ToString("N"));
    }

    private static string? ReadFolderGameHint(string folder, IReadOnlyList<GameProfile> games)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        string? declared = null;
        // Match archive intake: all recognized game declarations must agree.
        // Returning the first file permits a later conflicting manifest to
        // silently route an unpacked mod to the wrong registered game.
        foreach (var name in new[] { "mod-intake.json", "mod.json", "manifest.json", "meta.json" })
        {
            var path = Path.Combine(folder, name);
            if (!File.Exists(path)) continue;
            RefuseReparseComponents(path);
            var appOwned = name.Equals("mod-intake.json", StringComparison.OrdinalIgnoreCase);
            var maxBytes = appOwned ? MaxGameManifestBytes : MaxThirdPartyManifestBytes;
            if (new FileInfo(path).Length > maxBytes)
                throw new InvalidDataException(appOwned
                    ? "App-owned game manifest exceeds the 16 KiB metadata budget; manual review required."
                    : "Third-party game metadata exceeds the bounded 256 KiB inspection limit; manual review required.");
            using var input = File.OpenRead(path);
            var hint = ReadBoundedManifestGame(input, maxBytes, games, inspectV3Json: true);
            if (string.IsNullOrWhiteSpace(hint)) continue;
            if (declared is not null &&
                !GameProfile.NormalizeId(hint).Equals(GameProfile.NormalizeId(declared),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Folder declares conflicting target games; manual review required.");
            declared = hint;
        }
        // Field-JSON is a game-specific authoring manifest, not a loadable
        // game file. Inspect top-level files only; copied docs/examples never
        // establish game identity. All declarations must agree.
        var inspectedFields = 0;
        foreach (var fieldPath in Directory.EnumerateFiles(folder, "*.field.json", SearchOption.TopDirectoryOnly))
        {
            if (++inspectedFields > CrimsonDesertFieldManifestInspector.MaxTargets)
                throw new InvalidDataException("Too many Field-JSON manifests in one package; review the collection.");
            RefuseReparseComponents(fieldPath);
            if (new FileInfo(fieldPath).Length > MaxThirdPartyManifestBytes)
                throw new InvalidDataException("Field-JSON manifest exceeds the 256 KiB inspection budget.");
            using var fieldInput = File.OpenRead(fieldPath);
            var hint = ReadBoundedManifestGame(fieldInput, MaxThirdPartyManifestBytes, games, isFieldJson: true);
            if (string.IsNullOrWhiteSpace(hint))
                throw new InvalidDataException("Field-JSON did not identify a supported game; manual review required.");
            if (declared is not null && !GameProfile.NormalizeId(hint).Equals(
                    GameProfile.NormalizeId(declared), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Folder declares conflicting target games; manual review required.");
            declared = hint;
        }
        // DMM v3 files may be named mycoolmod.json rather than *.field.json.
        // Inspect only the user-selected package root, not recursive doc trees.
        var candidateJsonCount = 0;
        foreach (var jsonPath in Directory.EnumerateFiles(folder, "*.json", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(jsonPath);
            if (name.EndsWith(".field.json", StringComparison.OrdinalIgnoreCase) ||
                new[] { "mod-intake.json", "mod.json", "manifest.json", "meta.json" }
                    .Contains(name, StringComparer.OrdinalIgnoreCase))
                continue;
            if (++candidateJsonCount > CrimsonDesertFieldManifestInspector.MaxTargets)
                throw new InvalidDataException("Too many JSON manifest candidates in one package; review the collection.");
            RefuseReparseComponents(jsonPath);
            if (new FileInfo(jsonPath).Length > MaxThirdPartyManifestBytes)
                throw new InvalidDataException("JSON source exceeds the bounded 256 KiB manifest budget.");
            using var jsonInput = File.OpenRead(jsonPath);
            var hint = ReadBoundedManifestGame(jsonInput, MaxThirdPartyManifestBytes, games,
                inspectV3Json: true, allowMetadataGameHint: false);
            if (string.IsNullOrWhiteSpace(hint)) continue;
            if (declared is not null && !GameProfile.NormalizeId(hint).Equals(
                    GameProfile.NormalizeId(declared), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Folder declares conflicting target games; manual review required.");
            declared = hint;
        }
        return declared;
    }

    private static string? ReadArchiveGameHint(string archive, IReadOnlyList<GameProfile> games)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!Path.GetExtension(archive).Equals(".zip", StringComparison.OrdinalIgnoreCase)) return null;
        using var zip = ZipFile.OpenRead(archive);
        // The archive has already passed the bounded ArchiveInspector scan.
        // Do not silently ignore game declarations after the first 1,024
        // entries: large mod packages can otherwise be routed by filename
        // despite having explicit (or contradictory) game metadata later.
        if (zip.Entries.Count > MaxEntriesPerSource)
            throw new InvalidDataException("ZIP game metadata exceeds the 50,000-entry intake limit.");
        string? declared = null;
        long inspectedMetadataBytes = 0;
        foreach (var entry in zip.Entries)
        {
            var filename = Path.GetFileName(entry.FullName.Replace('\\', '/'));
            var isFieldJson = filename?.EndsWith(".field.json", StringComparison.OrdinalIgnoreCase) == true;
            if (filename is null || !filename.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            // A bundled documentation sample is not the actual package. Only
            // a payload manifest may identify Crimson Desert automatically.
            var entryPath = entry.FullName.Replace('\\', '/');
            if (entryPath.Split('/').Any(part =>
                    part.Equals("docs", StringComparison.OrdinalIgnoreCase)
                    || part.Equals("examples", StringComparison.OrdinalIgnoreCase)
                    || part.Equals("screenshots", StringComparison.OrdinalIgnoreCase)))
                continue;
            var appOwned = filename.Equals("mod-intake.json", StringComparison.OrdinalIgnoreCase);
            var maxBytes = appOwned ? MaxGameManifestBytes : MaxThirdPartyManifestBytes;
            if (entry.Length < 0 || entry.CompressedLength < 0 ||
                entry.Length > maxBytes || entry.CompressedLength > maxBytes)
                throw new InvalidDataException(appOwned
                    ? "App-owned game manifest exceeds the 16 KiB metadata budget; manual review required."
                    : "Third-party game metadata exceeds the bounded 256 KiB inspection limit; manual review required.");
            if (entry.Length > MaxArchiveManifestScanBytes - inspectedMetadataBytes)
                throw new InvalidDataException("Archive game metadata exceeds the cumulative 4 MiB inspection limit; manual review required.");
            inspectedMetadataBytes += entry.Length;
            using var input = entry.Open();
            var recognizedManifest = new[] { "mod-intake.json", "mod.json", "manifest.json", "meta.json" }
                .Contains(filename, StringComparer.OrdinalIgnoreCase);
            var hint = ReadBoundedManifestGame(input, maxBytes, games, isFieldJson,
                inspectV3Json: !isFieldJson, allowMetadataGameHint: recognizedManifest);
            if (string.IsNullOrWhiteSpace(hint)) continue;
            if (declared is not null &&
                !GameProfile.NormalizeId(hint).Equals(GameProfile.NormalizeId(declared),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Archive declares conflicting target games; manual review required.");
            declared = hint;
        }
        return declared;
    }

    private static string? ReadBoundedManifestGame(Stream input, int maxBytes, IReadOnlyList<GameProfile> games,
        bool isFieldJson = false, bool inspectV3Json = false, bool allowMetadataGameHint = true)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // Advertised sizes in untrusted compressed headers are not an actual-output limit.
        // The same decoded-content ceiling applies even if an archive underreports its sizes.
        using var reader = new StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, 1024, leaveOpen: true);
        var buffer = new char[maxBytes + 1];
        var length = reader.ReadBlock(buffer, 0, buffer.Length);
        if (length > maxBytes)
            throw new InvalidDataException("Game metadata exceeds its bounded decoded-content inspection limit; manual review required.");
        var text = new string(buffer, 0, length);
        if (isFieldJson)
        {
            var inspection = CrimsonDesertFieldManifestInspector.Inspect(text);
            if (!inspection.IsValid)
                throw new InvalidDataException("Field-JSON manifest requires review: " + inspection.Reason);
            // Recognized source format authorizes only a game-scoped Inbox
            // classification. The Crimson deploy planner still forbids writes.
            return "crimson-desert";
        }
        if (inspectV3Json)
        {
            // Author-facing DMM v3 accepts any .json file name and JSONC.
            // Only a real format:3 + target(s) shape identifies Crimson.
            // Incomplete claimed intents fail closed instead of becoming
            // authoritative generic game metadata.
            try
            {
                using var candidate = JsonDocument.Parse(text, new JsonDocumentOptions
                {
                    MaxDepth = 32,
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });
                var root = candidate.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("format", out var version) &&
                    version.ValueKind == JsonValueKind.Number &&
                    version.TryGetInt32(out var major) && major == 3 &&
                    (root.TryGetProperty("targets", out _) || root.TryGetProperty("target", out _)))
                {
                    var inspection = CrimsonDesertFieldManifestInspector.Inspect(text);
                    if (!inspection.IsValid)
                        throw new InvalidDataException("Field-JSON requires review: " + inspection.Reason);
                    return "crimson-desert";
                }
            }
            catch (JsonException) { } // An unrelated malformed config is not Crimson identity.
        }
        // Only the established recognized game-manifest filenames may provide
        // arbitrary gameId/game fields. Settings.json and unrelated payload
        // configs are not authoritative for cross-game staging.
        return allowMetadataGameHint ? TryReadJsonGame(text,games) : null;
    }

    private static string? TryReadJsonGame(string text, IReadOnlyList<GameProfile> games)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            string? declared = null;
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (!new[] { "gameId", "nexusGameDomain", "gameDomain", "game" }
                    .Contains(property.Name, StringComparer.OrdinalIgnoreCase) ||
                    property.Value.ValueKind != JsonValueKind.String ||
                    property.Value.GetString() is not { } hint || string.IsNullOrWhiteSpace(hint)) continue;
                var candidate = GameModIntakeClassifier.ResolveDeclaredGame(games, hint)?.Id ?? hint;
                if (declared is not null && !GameProfile.NormalizeId(candidate).Equals(
                        GameProfile.NormalizeId(declared), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Manifest declares conflicting target games; manual review required.");
                declared = candidate;
            }
            return declared;
        }
        catch (JsonException) { }
        return null;
    }

    private string ValidateWatchedSource(string sourceFolder)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var full = ValidateSource(sourceFolder);
        if (full.Split(Path.DirectorySeparatorChar).Any(IsProtectedWatchFolder))
            throw new InvalidDataException("Choose a download folder outside Steam and the Manager's processed folders.");
        return full;
    }

    private static bool IsProtectedWatchFolder(string name)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return name.Equals(ProcessedSourceFolder, StringComparison.OrdinalIgnoreCase) ||
            name.Equals("steamapps", StringComparison.OrdinalIgnoreCase);
    }

    private string ValidateSource(string sourceFolder)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolder);
        var full = Path.GetFullPath(sourceFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var volume = Path.GetPathRoot(full);
        if (string.IsNullOrWhiteSpace(volume) || full.Equals(volume.TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select a dedicated downloads/mods folder, not a drive root.");
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException("Auto-sort source folder does not exist: " + full);
        if (ContainsPath(managerHome, full) || ContainsPath(full, managerHome))
        {
            // The manager root itself, its ancestors, and generated mod folders must not
            // become scan sources; this prevents re-import loops and accidental whole-tree scans.
            throw new InvalidDataException("Auto-sort sources cannot contain or be inside the manager's own library.");
        }
        foreach (var game in loadGames())
            if (ContainsPath(game.GameRoot, full) || ContainsPath(full, game.GameRoot))
                throw new InvalidDataException("Cannot auto-sort from or across a live game installation directory.");
        RefuseReparseComponents(full);
        return full;
    }

    private static bool ContainsPath(string root, string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var canonicalRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var canonical = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return canonical.Equals(canonicalRoot, StringComparison.OrdinalIgnoreCase)
            || canonical.StartsWith(canonicalRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static void RefuseReparseComponents(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? throw new InvalidDataException("Path has no filesystem root.");
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if ((File.Exists(current) || Directory.Exists(current))
                && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Auto-sort refuses linked/junction source or destination paths.");
        }
    }

    private HashSet<string> LoadReceipts()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var path = Path.Combine(stateRoot, "mod-intake-receipts.json");
        RefuseReparseComponents(path);
        string[] entries;
        try
        {
            // Share-delete lets a reader finish its snapshot across an atomic replacement.
            using var reader = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            entries = JsonSerializer.Deserialize<string[]>(reader)
                ?? throw new InvalidDataException("Mod intake receipt index was empty.");
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // An open can also report a missing path when a file obstructs a parent directory.
            for (var parent = new DirectoryInfo(stateRoot); parent is not null; parent = parent.Parent)
            {
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(parent.FullName);
                }
                catch (IOException parentError) when (parentError is FileNotFoundException or DirectoryNotFoundException)
                {
                    continue;
                }
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new InvalidDataException("The mod intake receipt index requires an unlinked state directory.");

                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
            throw;
        }
        if (entries.Length > MaxReceiptEntries || entries.Any(entry => entry is null || entry.Length != 64 || entry.Any(ch => !Uri.IsHexDigit(ch))))
            throw new InvalidDataException("Mod intake receipt index is malformed or exceeds its supported limit.");
        return new HashSet<string>(entries, StringComparer.OrdinalIgnoreCase);
    }

    private static string ReceiptKey(string gameId, string sha, bool isDirectory)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var token = gameId + "|" + (isDirectory ? "folder" : "archive") + "|" + sha;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
    }

    /// <summary>
    /// The caller holds the permanent Windows file-share lease across receipt
    /// reread, Inbox publication and durable index replacement. The lease file
    /// must not be deleted: unlink/recreate would allow two independent owners.
    /// </summary>
    private async Task<FileStream> AcquireReceiptWriterLockAsync(Action? publicationWait, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        RefuseReparseComponents(stateRoot);
        Directory.CreateDirectory(stateRoot);
        var lockPath = Path.Combine(stateRoot, "mod-intake-receipts.lock");
        for (var retry = 0; ; retry++)
        {
            ct.ThrowIfCancellationRequested();
            RefuseReparseComponents(lockPath);
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
            }
            catch (IOException ex) when (
                ((ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33) && retry < 120)
            {
                if (retry == 0) publicationWait?.Invoke();
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }
    }

    private static void EnsureReceiptCapacity(HashSet<string> durableReceipts)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (durableReceipts.Count >= MaxReceiptEntries)
            throw new InvalidDataException("Mod intake receipt index has reached its 50,000-entry safety limit; new packages require review.");
    }

    private void RememberReceipt(HashSet<string> receipts, HashSet<string> durableReceipts, string key)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!durableReceipts.Contains(key))
        {
            EnsureReceiptCapacity(durableReceipts);
            durableReceipts.Add(key);
            var path = Path.Combine(stateRoot, "mod-intake-receipts.json");
            RefuseReparseComponents(path);
            SaveAtomic(path, JsonSerializer.Serialize(
                durableReceipts.Order(StringComparer.OrdinalIgnoreCase).ToArray()));
        }
        receipts.UnionWith(durableReceipts);
    }

    private void SaveSources(IReadOnlyList<string> sources)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        Directory.CreateDirectory(stateRoot);
        SaveAtomic(settingsPath, JsonSerializer.Serialize(sources, PrettyJson), replaceExistingSnapshot: true);
    }

    private static void SaveAtomic(string path, string contents, bool replaceExistingSnapshot = false)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var temp = path + ".intake-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, contents);
            // A scan can keep reading its open configuration snapshot during an update.
            if (replaceExistingSnapshot && File.Exists(path))
                File.Replace(temp, path, destinationBackupFileName: null);
            else
                File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
