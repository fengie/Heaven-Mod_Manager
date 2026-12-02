using System.Text.Json;
using MhwModManager.Core;

namespace MhwModManager.Updater;

public sealed record UpdateStorageCleanupResult(
    int DeletedStagingAttempts,
    int DeletedTransactions,
    int DeferredEntries);

public static class UpdateStorageMaintenance
{
    public static readonly TimeSpan DefaultMinimumAge = TimeSpan.FromHours(1);
    public const int DefaultMaxTerminalTransactions = 2;

    public static Task<UpdateStorageCleanupResult> RunAsync(
        Action<string>? log,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return CleanupRootAsync(
            UpdatePackageStager.GetUpdaterRoot(),
            DateTimeOffset.UtcNow,
            DefaultMinimumAge,
            log,
            ct);
    }

    public static async Task<UpdateStorageCleanupResult> CleanupRootAsync(
        string updaterRoot,
        DateTimeOffset nowUtc,
        TimeSpan minimumAge,
        Action<string>? log,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"root={updaterRoot}");
        if (minimumAge < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(
                nameof(minimumAge),
                "Updater cleanup minimum age may not be negative.");

        var fullRoot = NormalizeDirectory(updaterRoot);
        EnsureCleanupRootAllowed(fullRoot);

        string? protectedStagingAttempt;
        try
        {
            protectedStagingAttempt = await ReadPendingStagingAttemptAsync(fullRoot, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Unreadable pending state may be the only pointer to recoverable data.
            log?.Invoke(
                $"update storage cleanup preserved all updater state because pending state could not be validated type={ex.GetType().Name}");
            return new UpdateStorageCleanupResult(0, 0, 1);
        }

        var deletedStaging = 0;
        var deletedTransactions = 0;
        var deferred = 0;

        {
            var stagingRoot = Path.Combine(fullRoot, "staging");
            if (Directory.Exists(stagingRoot))
            {
                UpdatePathSafety.EnsureExistingComponentsNotReparse(
                    fullRoot,
                    stagingRoot);
                foreach (var attempt in Directory.EnumerateDirectories(
                             stagingRoot,
                             "*",
                             SearchOption.TopDirectoryOnly))
                {
                    ct.ThrowIfCancellationRequested();
                    if (SamePath(attempt, protectedStagingAttempt))
                        continue;
                    if (!TryParseStagingAttemptName(
                            Path.GetFileName(attempt),
                            out _))
                    {
                        deferred++;
                        continue;
                    }

                    try
                    {
                        var newestWriteUtc = InspectSafeTreeNewestWriteUtc(
                            fullRoot,
                            attempt,
                            ct);
                        if (!IsOldEnough(
                                newestWriteUtc,
                                nowUtc,
                                minimumAge))
                        {
                            deferred++;
                            continue;
                        }

                        using var stagingLease = UpdateMutexLease.Acquire(attempt, TimeSpan.Zero);
                        // The stager may have published pending and released its lease
                        // since the first read. Recheck while we own the same attempt.
                        if (SamePath(attempt, await ReadPendingStagingAttemptAsync(fullRoot, ct)))
                            continue;

                        DeleteSafeTree(fullRoot, attempt, ct);
                        deletedStaging++;
                        log?.Invoke(
                            $"update storage cleanup removed orphan staging attempt={Path.GetFileName(attempt)}");
                    }
                    catch (Exception ex) when (
                        ex is IOException
                            or UnauthorizedAccessException
                            or InvalidDataException
                            or JsonException)
                    {
                        deferred++;
                        log?.Invoke(
                            $"update storage cleanup deferred staging attempt={Path.GetFileName(attempt)} type={ex.GetType().Name}");
                    }
                }
            }
        }

        var transactionsRoot = Path.Combine(fullRoot, "transactions");
        if (Directory.Exists(transactionsRoot))
        {
            UpdatePathSafety.EnsureExistingComponentsNotReparse(
                fullRoot,
                transactionsRoot);
            foreach (var transaction in Directory.EnumerateDirectories(
                         transactionsRoot,
                         "*",
                         SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (!TryParseTransactionBuild(
                            Path.GetFileName(transaction),
                            out var transactionBuild))
                    {
                        deferred++;
                        continue;
                    }

                    var journalPath = Path.Combine(
                        transaction,
                        "journal.json");
                    if (!File.Exists(journalPath))
                    {
                        var preparedLeasePath = Path.Combine(
                            transaction,
                            UpdatePreparedTransactionLeaseStore.FileName);
                        if (!File.Exists(preparedLeasePath))
                        {
                            deferred++;
                            continue;
                        }

                        UpdatePathSafety.EnsureExistingComponentsNotReparse(
                            fullRoot,
                            preparedLeasePath);
                        var preparedLease =
                            await UpdatePreparedTransactionLeaseStore.ReadAsync(
                                preparedLeasePath,
                                ct);
                        preparedLease.ValidateFor(
                            transaction,
                            transactionBuild);

                        var preparedNewestWriteUtc =
                            InspectSafeTreeNewestWriteUtc(
                                fullRoot,
                                transaction,
                                ct);
                        if (!IsOldEnough(
                                preparedNewestWriteUtc,
                                nowUtc,
                                minimumAge))
                        {
                            deferred++;
                            continue;
                        }

                        var ownerState =
                            UpdatePreparedTransactionLeaseStore.GetOwnerState(
                                preparedLease);
                        if (ownerState
                            is not UpdatePreparedTransactionOwnerState.Exited)
                        {
                            deferred++;
                            log?.Invoke(
                                $"update storage cleanup preserved prepared transaction={Path.GetFileName(transaction)} owner={ownerState}");
                            continue;
                        }

                        DeleteSafeTree(
                            fullRoot,
                            transaction,
                            ct);
                        deletedTransactions++;
                        log?.Invoke(
                            $"update storage cleanup removed abandoned prepared transaction={Path.GetFileName(transaction)}");
                        continue;
                    }

                    UpdatePathSafety.EnsureExistingComponentsNotReparse(
                        fullRoot,
                        journalPath);
                    var journal = JsonSerializer.Deserialize<UpdateJournal>(
                                      await File.ReadAllTextAsync(
                                          journalPath,
                                          ct),
                                      UpdateProtocol.Json)
                                  ?? throw new InvalidDataException(
                                      "Updater recovery journal is empty.");
                    if (journal.TargetBuildNumber != transactionBuild
                        || journal.Phase is not (
                            UpdateJournalPhase.Confirmed
                                or UpdateJournalPhase.RolledBack))
                    {
                        deferred++;
                        continue;
                    }

                    var newestWriteUtc = InspectSafeTreeNewestWriteUtc(
                        fullRoot,
                        transaction,
                        ct);
                    if (!IsOldEnough(
                            newestWriteUtc,
                            nowUtc,
                            minimumAge))
                    {
                        deferred++;
                        continue;
                    }

                    if (!await IsTerminalTransactionOwnerReleasedAsync(
                            fullRoot,
                            transaction,
                            transactionBuild,
                            ct))
                    {
                        deferred++;
                        log?.Invoke(
                            $"update storage cleanup preserved terminal transaction={Path.GetFileName(transaction)} because its owner is active or unknown");
                        continue;
                    }

                    DeleteSafeTree(fullRoot, transaction, ct);
                    deletedTransactions++;
                    log?.Invoke(
                        $"update storage cleanup removed terminal transaction={Path.GetFileName(transaction)} phase={journal.Phase}");
                }
                catch (Exception ex) when (
                    ex is IOException
                        or UnauthorizedAccessException
                        or InvalidDataException
                        or JsonException)
                {
                    deferred++;
                    log?.Invoke(
                        $"update storage cleanup deferred transaction={Path.GetFileName(transaction)} type={ex.GetType().Name}");
                }
            }
        }

        deletedTransactions += await ReclaimExcessTerminalTransactionsAsync(
            fullRoot,
            DefaultMaxTerminalTransactions,
            log,
            ct);

        if (deletedStaging > 0 || deletedTransactions > 0)
            log?.Invoke(
                $"update storage cleanup completed staging={deletedStaging} transactions={deletedTransactions} deferred={deferred}");

        return new UpdateStorageCleanupResult(
            deletedStaging,
            deletedTransactions,
            deferred);
    }

    private static async Task<string?> ReadPendingStagingAttemptAsync(string updaterRoot, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var pendingPath = Path.Combine(updaterRoot, UpdateProtocol.PendingFileName);
        UpdatePathSafety.EnsureExistingComponentsNotReparse(updaterRoot, pendingPath);
        string json;
        try
        {
            json = await File.ReadAllTextAsync(pendingPath, ct);
        }
        catch (FileNotFoundException)
        {
            return null;
        }

        var pending = JsonSerializer.Deserialize<StagedUpdate>(json, UpdateProtocol.Json)
            ?? throw new InvalidDataException("Pending update state is empty.");
        pending.Manifest.Validate();
        var attempt = GetCanonicalStagingAttemptRoot(updaterRoot, pending.StagingRoot, pending.Manifest.BuildNumber);
        UpdatePathSafety.EnsureExistingComponentsNotReparse(updaterRoot, pending.StagingRoot);
        return attempt;
    }

    private static async Task<int> ReclaimExcessTerminalTransactionsAsync(
        string updaterRoot,
        int maxRetained,
        Action<string>? log,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"maxRetained={maxRetained}");
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetained);

        var transactionsRoot = Path.Combine(updaterRoot, "transactions");
        if (!Directory.Exists(transactionsRoot))
            return 0;

        var terminal = new List<(string Path, long BuildNumber, DateTimeOffset NewestWriteUtc)>();
        foreach (var transaction in Directory.EnumerateDirectories(
                     transactionsRoot,
                     "*",
                     SearchOption.TopDirectoryOnly))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!TryParseTransactionBuild(Path.GetFileName(transaction), out var transactionBuild))
                    continue;

                var journalPath = Path.Combine(transaction, "journal.json");
                if (!File.Exists(journalPath))
                    continue;

                UpdatePathSafety.EnsureExistingComponentsNotReparse(updaterRoot, journalPath);
                var journal = JsonSerializer.Deserialize<UpdateJournal>(
                                  await File.ReadAllTextAsync(journalPath, ct),
                                  UpdateProtocol.Json)
                              ?? throw new InvalidDataException("Updater recovery journal is empty.");
                if (journal.TargetBuildNumber != transactionBuild
                    || journal.Phase is not (
                        UpdateJournalPhase.Confirmed
                            or UpdateJournalPhase.RolledBack))
                    continue;

                if (!await IsTerminalTransactionOwnerReleasedAsync(
                        updaterRoot,
                        transaction,
                        transactionBuild,
                        ct))
                {
                    log?.Invoke(
                        $"update storage generation cap preserved terminal transaction={Path.GetFileName(transaction)} because its owner is active or unknown");
                    continue;
                }

                terminal.Add((
                    transaction,
                    transactionBuild,
                    InspectSafeTreeNewestWriteUtc(updaterRoot, transaction, ct)));
            }
            catch (Exception ex) when (
                ex is IOException
                    or UnauthorizedAccessException
                    or InvalidDataException
                    or JsonException)
            {
                log?.Invoke(
                    $"update storage generation cap preserved transaction={Path.GetFileName(transaction)} type={ex.GetType().Name}");
            }
        }

        var deleted = 0;
        foreach (var candidate in terminal
                     .OrderByDescending(x => x.NewestWriteUtc)
                     .Skip(maxRetained))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // Recheck the lease immediately before deleting. A terminal
                // transaction may gain an active owner after candidate scan.
                if (!await IsTerminalTransactionOwnerReleasedAsync(
                        updaterRoot,
                        candidate.Path,
                        candidate.BuildNumber,
                        ct))
                {
                    log?.Invoke(
                        $"update storage generation cap preserved terminal transaction={Path.GetFileName(candidate.Path)} because its owner is active or unknown");
                    continue;
                }

                DeleteSafeTree(updaterRoot, candidate.Path, ct);
                deleted++;
                log?.Invoke(
                    $"update storage generation cap removed excess terminal transaction={Path.GetFileName(candidate.Path)}");
            }
            catch (Exception ex) when (
                ex is IOException
                    or UnauthorizedAccessException
                    or InvalidDataException)
            {
                log?.Invoke(
                    $"update storage generation cap preserved transaction={Path.GetFileName(candidate.Path)} type={ex.GetType().Name}");
            }
        }

        return deleted;
    }

    private static async Task<bool> IsTerminalTransactionOwnerReleasedAsync(
        string updaterRoot,
        string transaction,
        long transactionBuild,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod(
            $"transaction={transaction}; build={transactionBuild}");
        var leasePath = Path.Combine(
            transaction,
            UpdatePreparedTransactionLeaseStore.FileName);
        if (!File.Exists(leasePath))
            return true;

        UpdatePathSafety.EnsureExistingComponentsNotReparse(
            updaterRoot,
            leasePath);
        var lease = await UpdatePreparedTransactionLeaseStore.ReadAsync(
            leasePath,
            ct);
        lease.ValidateFor(transaction, transactionBuild);

        // Preserve ambiguous owners, including PID reuse/inspection failure.
        // Only a proven-exited owner permits reclaiming a terminal journal.
        return UpdatePreparedTransactionLeaseStore.GetOwnerState(lease)
            == UpdatePreparedTransactionOwnerState.Exited;
    }

    public static bool DeleteConfirmedStagingBestEffort(
        string stagingRoot,
        long buildNumber,
        Action<string>? log = null)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod(
            $"build={buildNumber}; staging={stagingRoot}");
        try
        {
            var updaterRoot = NormalizeDirectory(
                UpdatePackageStager.GetUpdaterRoot());
            UpdatePackageStager.EnsureUpdaterRoot(updaterRoot);
            var attemptRoot = GetCanonicalStagingAttemptRoot(
                updaterRoot,
                stagingRoot,
                buildNumber);
            _ = InspectSafeTreeNewestWriteUtc(
                updaterRoot,
                attemptRoot,
                CancellationToken.None);
            DeleteSafeTree(
                updaterRoot,
                attemptRoot,
                CancellationToken.None);
            log?.Invoke(
                $"update confirmed staging cleanup removed attempt={Path.GetFileName(attemptRoot)}");
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke(
                $"update confirmed staging cleanup deferred type={ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private static void EnsureCleanupRootAllowed(string updaterRoot)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var canonicalRoot = NormalizeDirectory(
            UpdatePackageStager.GetUpdaterRoot());
        UpdatePackageStager.EnsureUpdaterRoot(canonicalRoot);
        var relative = Path.GetRelativePath(
            canonicalRoot,
            updaterRoot);
        if (Path.IsPathRooted(relative)
            || relative.StartsWith("..", StringComparison.Ordinal))
            throw new InvalidDataException(
                "Updater cleanup root must be the canonical updater root or one of its descendants.");

        if (!Directory.Exists(updaterRoot))
            UpdatePathSafety.CreateDirectorySafely(
                canonicalRoot,
                updaterRoot);
        UpdatePathSafety.EnsureExistingComponentsNotReparse(
            canonicalRoot,
            updaterRoot);
    }

    private static string GetCanonicalStagingAttemptRoot(
        string updaterRoot,
        string stagingRoot,
        long buildNumber)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var fullStaging = NormalizeDirectory(stagingRoot);
        var trimmedInput = stagingRoot.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        if (!Path.IsPathFullyQualified(stagingRoot)
            || !string.Equals(
                trimmedInput,
                fullStaging,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "Updater staging root is not a canonical absolute path.");

        var relative = Path.GetRelativePath(
                updaterRoot,
                fullStaging)
            .Replace(
                Path.AltDirectorySeparatorChar,
                Path.DirectorySeparatorChar);
        var segments = relative.Split(
            Path.DirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 3
            || !string.Equals(
                segments[0],
                "staging",
                StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                segments[2],
                "payload",
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "Updater staging root does not match the canonical staging topology.");

        var attemptParts = segments[1].Split(
            '-',
            StringSplitOptions.None);
        if (attemptParts.Length != 2
            || !long.TryParse(
                attemptParts[0],
                out var stagedBuild)
            || stagedBuild != buildNumber
            || !Guid.TryParseExact(
                attemptParts[1],
                "N",
                out _))
            throw new InvalidDataException(
                "Updater staging identity is malformed or belongs to another build.");

        return Path.Combine(
            updaterRoot,
            "staging",
            segments[1]);
    }

    private static bool TryParseStagingAttemptName(
        string attemptName,
        out long buildNumber)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        buildNumber = 0;
        var parts = attemptName.Split(
            '-',
            StringSplitOptions.None);
        return parts.Length == 2
               && long.TryParse(
                   parts[0],
                   out buildNumber)
               && Guid.TryParseExact(
                   parts[1],
                   "N",
                   out _);
    }

    private static bool TryParseTransactionBuild(
        string transactionName,
        out long buildNumber)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        buildNumber = 0;
        var parts = transactionName.Split(
            '-',
            StringSplitOptions.None);
        if (parts.Length == 2)
        {
            return long.TryParse(
                       parts[0],
                       out buildNumber)
                   && Guid.TryParseExact(
                       parts[1],
                       "N",
                       out _);
        }

        return parts.Length == 3
               && long.TryParse(
                   parts[0],
                   out buildNumber)
               && parts[1].Length == 24
               && parts[1].All(Uri.IsHexDigit)
               && Guid.TryParseExact(
                   parts[2],
                   "N",
                   out _);
    }

    private static DateTimeOffset InspectSafeTreeNewestWriteUtc(
        string updaterRoot,
        string directory,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        UpdatePathSafety.EnsureExistingComponentsNotReparse(
            updaterRoot,
            directory);
        var rootAttributes = File.GetAttributes(directory);
        if ((rootAttributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException(
                $"Updater cleanup refuses reparse directory: {directory}");

        var newest = new DateTimeOffset(
            Directory.GetLastWriteTimeUtc(directory),
            TimeSpan.Zero);
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(
                         current,
                         "*",
                         SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(
                        $"Updater cleanup refuses reparse entry: {entry}");

                var writeUtc = new DateTimeOffset(
                    File.GetLastWriteTimeUtc(entry),
                    TimeSpan.Zero);
                if (writeUtc > newest)
                    newest = writeUtc;
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(entry);
            }
        }

        return newest;
    }

    private static void DeleteSafeTree(
        string updaterRoot,
        string directory,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // First validate the whole tree so a discovered reparse point cannot
        // cause a partial recursive cleanup.
        _ = InspectSafeTreeNewestWriteUtc(
            updaterRoot,
            directory,
            ct);

        var directories = new List<string>();
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = pending.Pop();
            directories.Add(current);
            foreach (var entry in Directory.EnumerateFileSystemEntries(
                         current,
                         "*",
                         SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(
                        $"Updater cleanup refuses reparse entry: {entry}");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                    continue;
                }

                File.Delete(entry);
            }
        }

        for (var i = directories.Count - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(directories[i]);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(
                    $"Updater cleanup refuses reparse directory: {directories[i]}");
            Directory.Delete(directories[i], recursive: false);
        }
    }

    private static bool IsOldEnough(
        DateTimeOffset newestWriteUtc,
        DateTimeOffset nowUtc,
        TimeSpan minimumAge)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return newestWriteUtc <= nowUtc - minimumAge;
    }

    private static bool SamePath(
        string left,
        string? right)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return right is not null
            && string.Equals(
                NormalizeDirectory(left),
                NormalizeDirectory(right),
                StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDirectory(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return Path.GetFullPath(path)
            .TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
    }
}
