using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using MhwModManager.Updater;
using Xunit;

namespace MhwModManager.IntegrationTests;

[Collection(UpdaterGlobalStateFixture.Name)]
public sealed class UpdaterStorageMaintenanceTests : IDisposable
{
    private readonly UpdatePackageStager.FixtureProfile profile = new();
    private readonly string root = Path.Combine(
        UpdatePackageStager.GetUpdaterRoot(),
        "tests",
        "storage-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch { }
        profile.Dispose();
    }

    [Fact]
    public async Task Cleanup_does_not_create_a_missing_updater_directory()
    {
        Assert.False(Directory.Exists(root));
        var messages = new List<string>();
        var result = await UpdateStorageMaintenance.CleanupRootAsync(root, DateTimeOffset.UtcNow,
            UpdateStorageMaintenance.DefaultMinimumAge, messages.Add, TestContext.Current.CancellationToken);

        Assert.Equal(new UpdateStorageCleanupResult(0, 0, 0), result);
        Assert.False(Directory.Exists(root));
        Assert.Empty(messages);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, "update storage preflight passed")]
    [InlineData(true, "update download started")]
    [InlineData(true, "update staging discarded verified archive")]
    [InlineData(true, "update staging completed")]
    public async Task Cleanup_preserves_a_live_staging_attempt_until_it_can_publish(
        bool hasOldPending, string? failingStatusPrefix)
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var pendingPath = Path.Combine(root, UpdateProtocol.PendingFileName);
        var orphan = CreateStagingAttempt(101, now, "abandoned");
        var unrelated = Directory.CreateDirectory(Path.Combine(root, "staging", "unrelated"));
        var sentinel = Path.Combine(unrelated.FullName, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "untouched", ct);
        byte[]? priorPending = null;
        string? priorPayload = null;
        if (hasOldPending)
        {
            priorPayload = CreateStagingAttempt(102, now, "previous pending payload");
            priorPending = JsonSerializer.SerializeToUtf8Bytes(new StagedUpdate(Manifest(102), priorPayload,
                Path.Combine(priorPayload, UpdateProtocol.ProductManifestFileName)), UpdateProtocol.Json);
            await File.WriteAllBytesAsync(pendingPath, priorPending, ct);
        }

        var app = "new synthetic updater payload"u8.ToArray();
        var product = JsonSerializer.SerializeToUtf8Bytes(
            new ProductFileManifest(1, [new("app.exe", app.Length, Convert.ToHexString(SHA256.HashData(app)))]),
            UpdateProtocol.Json);
        using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry("app.exe", app);
            WriteEntry(UpdateProtocol.ProductManifestFileName, product);
            WriteEntry(UpdateProtocol.InstallMarkerFileName, "fixture"u8);

            void WriteEntry(string name, ReadOnlySpan<byte> bytes)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(bytes);
            }
        }

        var artifact = archive.ToArray();
        var manifest = Manifest(103) with { ArtifactSize = artifact.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(artifact)),
            ProductManifestSha256 = Convert.ToHexString(SHA256.HashData(product)) };
        var uri = new Uri("https://api.github.com/repos/fixture/disposable/releases/assets/103");
        using var handler = new PausedArtifact(artifact);
        using var http = new HttpClient(handler);
        var injectedLogFailure = false;
        var stager = new UpdatePackageStager(new GitHubUpdateSource(http), message =>
        {
            if (failingStatusPrefix is not null && message.StartsWith(failingStatusPrefix, StringComparison.Ordinal))
            {
                injectedLogFailure = true;
                throw new InvalidOperationException("Synthetic staging log failure.");
            }
        });
        var stage = stager.StageInUpdaterRootAsync(new UpdateCandidate(manifest, uri, uri), null, root,
            m => UpdateStorageCapacityPolicy.EnsureCanStage(m, long.MaxValue), ct);
        string active;
        UpdateStorageCleanupResult result;
        bool activeSurvived;
        byte[]? pendingAfterCleanup;
        StagedUpdate? staged = null;
        Exception? stageError;
        try
        {
            var paused = handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            if (await Task.WhenAny(paused, stage) == stage)
                await stage;
            await paused;
            active = Assert.Single(Directory.EnumerateDirectories(Path.Combine(root, "staging"), "103-*"));
            result = await UpdateStorageMaintenance.CleanupRootAsync(root, now.AddHours(3), TimeSpan.FromHours(1), null, ct);
            activeSurvived = Directory.Exists(active);
            pendingAfterCleanup = File.Exists(pendingPath) ? await File.ReadAllBytesAsync(pendingPath, ct) : null;
        }
        finally
        {
            handler.Resume.TrySetResult();
            stageError = await Record.ExceptionAsync(async () => { staged = await stage; });
        }

        Assert.True(activeSurvived,
            $"Cleanup removed the in-flight attempt and the same attempt returned {stageError?.GetType().Name ?? "success"}.");
        Assert.Null(stageError);
        Assert.Equal(failingStatusPrefix is not null, injectedLogFailure);
        Assert.NotNull(staged);
        Assert.Equal(Path.Combine(active, "payload"), staged.StagingRoot);
        Assert.False(File.Exists(Path.Combine(active, manifest.ArtifactName)));
        Assert.Equal(app, File.ReadAllBytes(Path.Combine(staged.StagingRoot, "app.exe")));
        Assert.Equal(staged, JsonSerializer.Deserialize<StagedUpdate>(await File.ReadAllTextAsync(pendingPath, ct), UpdateProtocol.Json));
        Assert.Equal(priorPending, pendingAfterCleanup);
        if (priorPayload is not null)
            Assert.Equal("previous pending payload", await File.ReadAllTextAsync(Path.Combine(priorPayload, "app.exe"), ct));
        Assert.False(Directory.Exists(orphan));
        Assert.Equal(1, result.DeletedStagingAttempts);
        Assert.Equal(hasOldPending ? 3 : 2, result.DeferredEntries);
        Assert.Equal("untouched", await File.ReadAllTextAsync(sentinel, ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cleanup_keeps_its_result_when_diagnostic_sink_throws(bool corruptPending)
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var first = CreateStagingAttempt(301, now.AddHours(-3), "first");
        var second = CreateStagingAttempt(302, now.AddHours(-3), "second");
        var expectedBytes = new FileInfo(Path.Combine(first, "app.exe")).Length
            + new FileInfo(Path.Combine(second, "app.exe")).Length;
        if (corruptPending)
            await File.WriteAllTextAsync(Path.Combine(root, UpdateProtocol.PendingFileName), "invalid", ct);
        var reported = 0;

        var result = await UpdateStorageMaintenance.CleanupRootAsync(root, now, TimeSpan.FromHours(1), _ =>
        {
            reported++;
            throw new IOException("Synthetic cleanup diagnostic failure.");
        }, ct);

        Assert.True(reported > 0);
        Assert.Equal(corruptPending ? 0 : 2, result.DeletedStagingAttempts);
        Assert.Equal(corruptPending ? 0 : expectedBytes, result.ReclaimedBytes);
        Assert.Equal(corruptPending, Directory.Exists(first));
        Assert.Equal(corruptPending, Directory.Exists(second));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelled_staging_reclaims_only_when_pending_state_is_readable(bool corruptPending)
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var prior = CreateStagingAttempt(201, now, "pending payload");
        var pendingPath = Path.Combine(root, UpdateProtocol.PendingFileName);
        var previousPending = corruptPending ? "unreadable pending state"u8.ToArray()
            : JsonSerializer.SerializeToUtf8Bytes(
                new StagedUpdate(Manifest(201), prior, Path.Combine(prior, UpdateProtocol.ProductManifestFileName)),
                UpdateProtocol.Json);
        await File.WriteAllBytesAsync(pendingPath, previousPending, ct);
        using var handler = new PausedArtifact([]);
        using var http = new HttpClient(handler);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var messages = new List<string>();
        var stager = new UpdatePackageStager(new GitHubUpdateSource(http), messages.Add);
        var uri = new Uri("https://api.github.com/repos/fixture/disposable/releases/assets/202");
        var stage = stager.StageInUpdaterRootAsync(new UpdateCandidate(Manifest(202), uri, uri), null, root,
            m => UpdateStorageCapacityPolicy.EnsureCanStage(m, long.MaxValue), cancel.Token);
        try
        {
            var paused = handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            if (await Task.WhenAny(paused, stage) == stage)
                await stage;
            await paused;
            Assert.Single(Directory.EnumerateDirectories(Path.Combine(root, "staging"), "202-*"));
        }
        finally
        {
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stage);
        }
        var remainingAttempts = Directory.EnumerateDirectories(Path.Combine(root, "staging"), "202-*");
        if (corruptPending)
        {
            Assert.Single(remainingAttempts);
            Assert.Contains(messages, message => message.Contains("cleanup deferred", StringComparison.Ordinal));
        }
        else
        {
            Assert.Empty(remainingAttempts);
            Assert.Contains(messages, message => message.EndsWith("removed=True", StringComparison.Ordinal));
        }
        Assert.Equal(previousPending, await File.ReadAllBytesAsync(pendingPath, ct));
        Assert.Equal("pending payload", await File.ReadAllTextAsync(Path.Combine(prior, "app.exe"), ct));
    }

    private sealed class PausedArtifact(byte[] artifact) : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.SetResult();
            await Resume.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(artifact) };
        }
    }

    [Fact]
    public async Task Cleanup_preserves_pending_published_after_its_initial_read()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var attempts = new[] { (Build: 104L, Payload: CreateStagingAttempt(104, now, "first")),
            (Build: 105L, Payload: CreateStagingAttempt(105, now, "second")) };
        var pendingPath = Path.Combine(root, UpdateProtocol.PendingFileName);
        string? expectedPending = null;
        string? publishedPayload = null;

        var result = await UpdateStorageMaintenance.CleanupRootAsync(root, now.AddHours(3),
            TimeSpan.FromHours(1), message =>
            {
                if (expectedPending is not null || !message.StartsWith(
                        "update storage cleanup removed orphan staging attempt=", StringComparison.Ordinal))
                    return;
                var survivor = Assert.Single(attempts, attempt => Directory.Exists(attempt.Payload));
                publishedPayload = survivor.Payload;
                expectedPending = JsonSerializer.Serialize(new StagedUpdate(Manifest(survivor.Build), survivor.Payload,
                    Path.Combine(survivor.Payload, UpdateProtocol.ProductManifestFileName)), UpdateProtocol.Json);
                File.WriteAllText(pendingPath, expectedPending);
            }, ct);

        Assert.Equal(1, result.DeletedStagingAttempts);
        Assert.Equal(1, result.DeferredEntries);
        Assert.NotNull(expectedPending);
        Assert.Equal(expectedPending, await File.ReadAllTextAsync(pendingPath, ct));
        Assert.True(Directory.Exists(publishedPayload));
    }

    [Fact]
    public async Task Cleanup_preserves_pending_and_recovery_state_but_removes_old_orphans_and_terminal_transactions()
    {
        var now = DateTimeOffset.UtcNow;
        var old = now - TimeSpan.FromHours(3);
        var protectedPayload = CreateStagingAttempt(102, old, "protected");
        var orphanPayload = CreateStagingAttempt(101, old, "orphan");

        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(
            Path.Combine(root, UpdateProtocol.PendingFileName),
            JsonSerializer.Serialize(
                new StagedUpdate(
                    Manifest(102),
                    protectedPayload,
                    Path.Combine(
                        protectedPayload,
                        UpdateProtocol.ProductManifestFileName)),
                UpdateProtocol.Json),
            TestContext.Current.CancellationToken);

        var terminal = CreateTransaction(
            100,
            UpdateJournalPhase.Confirmed,
            old,
            legacyName: true);
        var recovery = CreateTransaction(
            99,
            UpdateJournalPhase.RollbackRequired,
            old,
            legacyName: false);
        var expectedBytes = MeasureFiles(orphanPayload) + MeasureFiles(terminal);

        var result = await UpdateStorageMaintenance.CleanupRootAsync(
            root,
            now,
            TimeSpan.FromHours(1),
            log: null,
            CancellationToken.None);

        Assert.True(Directory.Exists(Path.GetDirectoryName(protectedPayload)!));
        Assert.False(Directory.Exists(Path.GetDirectoryName(orphanPayload)!));
        Assert.False(Directory.Exists(terminal));
        Assert.True(Directory.Exists(recovery));
        Assert.Equal(1, result.DeletedStagingAttempts);
        Assert.Equal(1, result.DeletedTransactions);
        Assert.Equal(2, result.DeferredEntries);
        Assert.Equal(expectedBytes, result.ReclaimedBytes);
    }

    [Fact]
    public async Task Malformed_pending_state_preserves_staging_and_terminal_recovery_transactions()
    {
        var now = DateTimeOffset.UtcNow;
        var old = now - TimeSpan.FromHours(3);
        var orphanPayload = CreateStagingAttempt(103, old, "orphan");
        var terminal = CreateTransaction(
            104,
            UpdateJournalPhase.Confirmed,
            old,
            legacyName: true);

        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(
            Path.Combine(root, UpdateProtocol.PendingFileName),
            "{ definitely-not-json",
            TestContext.Current.CancellationToken);

        var result = await UpdateStorageMaintenance.CleanupRootAsync(
            root,
            now,
            TimeSpan.FromHours(1),
            log: null,
            CancellationToken.None);

        Assert.True(Directory.Exists(Path.GetDirectoryName(orphanPayload)!));
        Assert.True(Directory.Exists(terminal));
        Assert.Equal(0, result.DeletedStagingAttempts);
        Assert.Equal(0, result.DeletedTransactions);
        Assert.True(result.DeferredEntries >= 1);
    }

    [Fact]
    public async Task Recent_orphan_is_preserved_by_cleanup_grace_period()
    {
        var now = DateTimeOffset.UtcNow;
        var recentPayload = CreateStagingAttempt(
            104,
            now - TimeSpan.FromMinutes(5),
            "recent");

        var result = await UpdateStorageMaintenance.CleanupRootAsync(
            root,
            now,
            TimeSpan.FromHours(1),
            log: null,
            CancellationToken.None);

        Assert.True(Directory.Exists(Path.GetDirectoryName(recentPayload)!));
        Assert.Equal(0, result.DeletedStagingAttempts);
    }

    [Fact]
    public async Task Cleanup_reports_files_removed_before_a_locked_staging_file_defers_the_attempt()
    {
        var now = DateTimeOffset.UtcNow;
        var ct = TestContext.Current.CancellationToken;
        var payloadDirectory = CreateStagingAttempt(105, now, "will be locked");
        var attempt = Path.GetDirectoryName(payloadDirectory)!;
        var removableFile = Path.Combine(attempt, "loose.bin");
        await File.WriteAllBytesAsync(removableFile, [4, 5, 6, 7], ct);
        var blockedFile = Path.Combine(payloadDirectory, "app.exe");
        await File.WriteAllBytesAsync(blockedFile, [1, 2, 3], ct);

        using (File.Open(blockedFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var partial = await UpdateStorageMaintenance.CleanupRootAsync(root, now.AddHours(2),
                TimeSpan.FromHours(1), log: null, ct);
            Assert.False(File.Exists(removableFile));
            Assert.True(File.Exists(blockedFile));
            Assert.Equal(0, partial.DeletedStagingAttempts);
            Assert.Equal(1, partial.DeferredEntries);
            Assert.Equal(4, partial.ReclaimedBytes);
        }

        var retry = await UpdateStorageMaintenance.CleanupRootAsync(root, now.AddHours(2),
            TimeSpan.FromHours(1), log: null, ct);
        Assert.False(Directory.Exists(attempt));
        Assert.Equal(1, retry.DeletedStagingAttempts);
        Assert.Equal(0, retry.DeferredEntries);
        Assert.Equal(3, retry.ReclaimedBytes);
    }

    [Fact]
    public async Task Cleanup_never_deletes_reparse_target()
    {
        var now = DateTimeOffset.UtcNow;
        Directory.CreateDirectory(Path.Combine(root, "staging"));
        var external = Path.Combine(
            Path.GetTempPath(),
            "mhwmm-updater-storage-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(external);
        await File.WriteAllTextAsync(
            Path.Combine(external, "keep.txt"),
            "KEEP",
            TestContext.Current.CancellationToken);

        var link = Path.Combine(
            root,
            "staging",
            "105-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateSymbolicLink(link, external);
        }
        catch (Exception ex) when (
            ex is UnauthorizedAccessException
                or IOException
                or PlatformNotSupportedException)
        {
            try { Directory.Delete(external, true); } catch { }
            return;
        }

        try
        {
            var result = await UpdateStorageMaintenance.CleanupRootAsync(
                root,
                now,
                TimeSpan.FromHours(1),
                log: null,
                CancellationToken.None);

            Assert.True(File.Exists(Path.Combine(external, "keep.txt")));
            Assert.True(Directory.Exists(link));
            Assert.Equal(0, result.DeletedStagingAttempts);
        }
        finally
        {
            try { Directory.Delete(link); } catch { }
            try { Directory.Delete(external, true); } catch { }
        }
    }

    [Fact]
    public async Task Cleanup_reclaims_repeated_old_prepared_transactions_when_lease_owner_is_gone()
    {
        var now = DateTimeOffset.UtcNow;
        var old = now - TimeSpan.FromHours(3);
        var transactions = Enumerable.Range(0, 3)
            .Select(index => CreatePreparedTransaction(
                106 + index,
                old,
                int.MaxValue - index,
                old))
            .ToArray();

        var result = await UpdateStorageMaintenance.CleanupRootAsync(
            root,
            now,
            TimeSpan.FromHours(1),
            log: null,
            CancellationToken.None);

        Assert.All(transactions, transaction => Assert.False(Directory.Exists(transaction)));
        Assert.Equal(3, result.DeletedTransactions);
    }

    [Fact]
    public async Task Cleanup_bounds_recent_terminal_generations_but_preserves_newest_recovery_history()
    {
        var now = DateTimeOffset.UtcNow;
        var terminals = Enumerable.Range(0, 4)
            .Select(index => CreateTransaction(
                200 + index,
                index % 2 == 0
                    ? UpdateJournalPhase.Confirmed
                    : UpdateJournalPhase.RolledBack,
                now - TimeSpan.FromMinutes(20 - index),
                legacyName: false))
            .ToArray();
        var recovery = CreateTransaction(
            199,
            UpdateJournalPhase.RollbackRequired,
            now - TimeSpan.FromMinutes(30),
            legacyName: false);
        var expectedBytes = MeasureFiles(terminals[0]) + MeasureFiles(terminals[1]);

        var result = await UpdateStorageMaintenance.CleanupRootAsync(
            root,
            now,
            TimeSpan.FromHours(1),
            log: null,
            CancellationToken.None);

        Assert.False(Directory.Exists(terminals[0]));
        Assert.False(Directory.Exists(terminals[1]));
        Assert.True(Directory.Exists(terminals[2]));
        Assert.True(Directory.Exists(terminals[3]));
        Assert.True(Directory.Exists(recovery));
        Assert.Equal(2, result.DeletedTransactions);
        Assert.Equal(3, result.DeferredEntries);
        Assert.Equal(expectedBytes, result.ReclaimedBytes);
    }

    [Fact]
    public async Task Cleanup_preserves_old_terminal_journal_while_its_recorded_owner_is_alive()
    {
        var now = DateTimeOffset.UtcNow;
        var old = now - TimeSpan.FromHours(3);
        var transaction = CreateTransaction(
            115,
            UpdateJournalPhase.Confirmed,
            old,
            legacyName: false);
        await UpdatePreparedTransactionLeaseStore.WriteAsync(
            transaction,
            115,
            Environment.ProcessId,
            TestContext.Current.CancellationToken);
        // Old mtimes do not override a certified live process lease, even if
        // the terminal journal has already been written.
        SetTreeLastWriteUtc(transaction, old);

        var result = await UpdateStorageMaintenance.CleanupRootAsync(
            root,
            now,
            TimeSpan.FromHours(1),
            log: null,
            TestContext.Current.CancellationToken);

        Assert.True(Directory.Exists(transaction));
        Assert.Equal(0, result.DeletedTransactions);
        Assert.True(result.DeferredEntries >= 1);
    }

    [Theory]
    [InlineData(180)]
    [InlineData(20)]
    public async Task Cleanup_preserves_terminal_transaction_with_obstructed_owner_lease(int minutesOld)
    {
        var now = DateTimeOffset.UtcNow;
        var modified = now.AddMinutes(-minutesOld);
        var transaction = CreateTransaction(250, UpdateJournalPhase.Confirmed, modified, legacyName: false);
        var obstruction = Directory.CreateDirectory(Path.Combine(transaction, UpdatePreparedTransactionLeaseStore.FileName));
        var payload = Path.Combine(obstruction.FullName, "owner-state.txt");
        File.WriteAllText(payload, "preserve");
        SetTreeLastWriteUtc(transaction, modified);
        for (var index = 0; index < 3; index++)
            CreateTransaction(251 + index, UpdateJournalPhase.Confirmed, now.AddMinutes(-5 + index), legacyName: false);

        await UpdateStorageMaintenance.CleanupRootAsync(root, now, TimeSpan.FromHours(1), log: null,
            TestContext.Current.CancellationToken);

        Assert.Equal("preserve", File.ReadAllText(payload));
    }

    [Fact]
    public async Task Cleanup_preserves_prepared_transaction_with_obstructed_journal()
    {
        var now = DateTimeOffset.UtcNow;
        var old = now.AddHours(-3);
        var transaction = CreatePreparedTransaction(254, old, int.MaxValue, old);
        var obstruction = Directory.CreateDirectory(Path.Combine(transaction, "journal.json"));
        var payload = Path.Combine(obstruction.FullName, "recovery-state.txt");
        File.WriteAllText(payload, "preserve");
        SetTreeLastWriteUtc(transaction, old);

        await UpdateStorageMaintenance.CleanupRootAsync(root, now, TimeSpan.FromHours(1), log: null,
            TestContext.Current.CancellationToken);

        Assert.Equal("preserve", File.ReadAllText(payload));
    }

    [Fact]
    public async Task Cleanup_generation_cap_does_not_delete_recent_terminal_with_live_owner()
    {
        var now = DateTimeOffset.UtcNow;
        var terminals = Enumerable.Range(0, 4)
            .Select(index => CreateTransaction(
                210 + index,
                UpdateJournalPhase.RolledBack,
                now - TimeSpan.FromMinutes(20 - index),
                legacyName: false))
            .ToArray();
        await UpdatePreparedTransactionLeaseStore.WriteAsync(
            terminals[0],
            210,
            Environment.ProcessId,
            TestContext.Current.CancellationToken);
        SetTreeLastWriteUtc(
            terminals[0],
            now - TimeSpan.FromMinutes(20));

        var result = await UpdateStorageMaintenance.CleanupRootAsync(
            root,
            now,
            TimeSpan.FromHours(1),
            log: null,
            TestContext.Current.CancellationToken);

        Assert.True(Directory.Exists(terminals[0]));
        Assert.False(Directory.Exists(terminals[1]));
        Assert.True(Directory.Exists(terminals[2]));
        Assert.True(Directory.Exists(terminals[3]));
        Assert.Equal(1, result.DeletedTransactions);
        Assert.Equal(3, result.DeferredEntries);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cleanup_generation_cap_preserves_a_transaction_changed_after_scan(bool corruptLease)
    {
        var now = DateTimeOffset.UtcNow;
        var terminals = Enumerable.Range(0, 5)
            .Select(index => CreateTransaction(
                230 + index,
                UpdateJournalPhase.RolledBack,
                now - TimeSpan.FromMinutes(20 - index),
                legacyName: false))
            .ToArray();
        var changedTransaction = terminals[1];
        var firstRemoval = $"update storage generation cap removed excess terminal transaction={Path.GetFileName(terminals[2])}";
        var mutationObserved = false;

        var result = await UpdateStorageMaintenance.CleanupRootAsync(
            root,
            now,
            TimeSpan.FromHours(1),
            message =>
            {
                if (!string.Equals(message, firstRemoval, StringComparison.Ordinal))
                    return;

                mutationObserved = true;
                if (corruptLease)
                {
                    File.WriteAllText(
                        Path.Combine(changedTransaction, UpdatePreparedTransactionLeaseStore.FileName),
                        "{");
                    return;
                }

                File.WriteAllText(
                    Path.Combine(changedTransaction, "journal.json"),
                    JsonSerializer.Serialize(
                        new UpdateJournal(UpdateJournalPhase.RollbackRequired, 231, "source-sha", now),
                        UpdateProtocol.Json));
            },
            TestContext.Current.CancellationToken);

        Assert.True(mutationObserved);
        Assert.True(File.Exists(Path.Combine(changedTransaction, "backup", "large.bin")));
        Assert.False(Directory.Exists(terminals[0]));
        Assert.False(Directory.Exists(terminals[2]));
        Assert.True(Directory.Exists(terminals[3]));
        Assert.True(Directory.Exists(terminals[4]));
        Assert.Equal(2, result.DeletedTransactions);
        Assert.Equal(3, result.DeferredEntries);
    }

    [Fact]
    public async Task Cleanup_preserves_old_prepared_transaction_while_recorded_owner_is_alive()
    {
        var now = DateTimeOffset.UtcNow;
        var old = now - TimeSpan.FromHours(3);
        using var current = System.Diagnostics.Process.GetCurrentProcess();
        var ownerStartUtc = new DateTimeOffset(
            current.StartTime.ToUniversalTime());
        var transaction = CreatePreparedTransaction(
            109,
            old,
            Environment.ProcessId,
            ownerStartUtc);

        var result = await UpdateStorageMaintenance.CleanupRootAsync(
            root,
            now,
            TimeSpan.FromHours(1),
            log: null,
            CancellationToken.None);

        Assert.True(Directory.Exists(transaction));
        Assert.Equal(0, result.DeletedTransactions);
        Assert.True(result.DeferredEntries >= 1);
    }

    [Fact]
    public async Task Cleanup_reclaims_legacy_prepared_transaction_with_missing_start_after_owner_exits()
    {
        var now = DateTimeOffset.UtcNow;
        var old = now - TimeSpan.FromHours(3);
        var transaction = CreatePreparedTransaction(
            110,
            old,
            int.MaxValue,
            ownerProcessStartUtc: null);

        var result = await UpdateStorageMaintenance.CleanupRootAsync(
            root,
            now,
            TimeSpan.FromHours(1),
            log: null,
            CancellationToken.None);

        Assert.False(Directory.Exists(transaction));
        Assert.Equal(1, result.DeletedTransactions);
    }

    [Fact]
    public async Task Cleanup_preserves_legacy_prepared_transaction_with_missing_start_while_pid_exists()
    {
        var now = DateTimeOffset.UtcNow;
        var old = now - TimeSpan.FromHours(3);
        var transaction = CreatePreparedTransaction(
            111,
            old,
            Environment.ProcessId,
            ownerProcessStartUtc: null);

        var result = await UpdateStorageMaintenance.CleanupRootAsync(
            root,
            now,
            TimeSpan.FromHours(1),
            log: null,
            CancellationToken.None);

        Assert.True(Directory.Exists(transaction));
        Assert.Equal(0, result.DeletedTransactions);
        Assert.True(result.DeferredEntries >= 1);
    }

    [Fact]
    public async Task Prepared_lease_write_requires_and_records_process_start_identity()
    {
        var build = 112L;
        var transaction = Path.Combine(
            root,
            "transactions",
            $"{build}-{new string('D', 24)}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(transaction);

        await UpdatePreparedTransactionLeaseStore.WriteAsync(
            transaction,
            build,
            Environment.ProcessId,
            TestContext.Current.CancellationToken);

        var lease = await UpdatePreparedTransactionLeaseStore.ReadAsync(
            Path.Combine(
                transaction,
                UpdatePreparedTransactionLeaseStore.FileName),
            TestContext.Current.CancellationToken);

        Assert.NotNull(lease.OwnerProcessStartUtc);
        Assert.Equal(
            UpdatePreparedTransactionOwnerState.Active,
            UpdatePreparedTransactionLeaseStore.GetOwnerState(lease));
    }

    [Fact]
    public async Task Cleanup_preserves_legacy_journal_less_transaction_without_explicit_lease()
    {
        var now = DateTimeOffset.UtcNow;
        var old = now - TimeSpan.FromHours(3);
        var transaction = Path.Combine(
            root,
            "transactions",
            $"113-{new string('C', 24)}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(transaction, "helper"));
        File.WriteAllText(
            Path.Combine(transaction, "apply-request.json"),
            "{}");
        SetTreeLastWriteUtc(transaction, old);

        var result = await UpdateStorageMaintenance.CleanupRootAsync(
            root,
            now,
            TimeSpan.FromHours(1),
            log: null,
            CancellationToken.None);

        Assert.True(Directory.Exists(transaction));
        Assert.Equal(0, result.DeletedTransactions);
    }

    [Fact]
    public void Confirmed_staging_cleanup_removes_entire_attempt()
    {
        var updaterRoot = UpdatePackageStager.GetUpdaterRoot();
        UpdatePackageStager.EnsureUpdaterRoot(updaterRoot);
        var build = 987654321L;
        var attempt = Path.Combine(
            updaterRoot,
            "staging",
            $"{build}-{Guid.NewGuid():N}");
        var payload = Path.Combine(attempt, "payload");
        Directory.CreateDirectory(payload);
        File.WriteAllText(
            Path.Combine(attempt, "release.zip"),
            "ARCHIVE");
        File.WriteAllText(
            Path.Combine(payload, "app.exe"),
            "PAYLOAD");

        try
        {
            Assert.True(
                UpdateStorageMaintenance.DeleteConfirmedStagingBestEffort(
                    payload,
                    build));
            Assert.False(Directory.Exists(attempt));
        }
        finally
        {
            try { Directory.Delete(attempt, true); } catch { }
        }
    }

    private string CreatePreparedTransaction(
        long build,
        DateTimeOffset writeUtc,
        int ownerProcessId,
        DateTimeOffset? ownerProcessStartUtc)
    {
        var transactionId =
            $"{build}-{new string('B', 24)}-{Guid.NewGuid():N}";
        var transaction = Path.Combine(
            root,
            "transactions",
            transactionId);
        Directory.CreateDirectory(Path.Combine(transaction, "helper"));
        File.WriteAllText(
            Path.Combine(transaction, "apply-request.json"),
            "{}");
        File.WriteAllText(
            Path.Combine(
                transaction,
                UpdatePreparedTransactionLeaseStore.FileName),
            JsonSerializer.Serialize(
                new UpdatePreparedTransactionLease(
                    UpdatePreparedTransactionLease.CurrentSchemaVersion,
                    build,
                    transactionId,
                    ownerProcessId,
                    ownerProcessStartUtc,
                    writeUtc),
                UpdateProtocol.Json));
        SetTreeLastWriteUtc(transaction, writeUtc);
        return transaction;
    }

    private static long MeasureFiles(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Sum(path => new FileInfo(path).Length);

    private string CreateStagingAttempt(
        long build,
        DateTimeOffset writeUtc,
        string contents)
    {
        var attempt = Path.Combine(
            root,
            "staging",
            $"{build}-{Guid.NewGuid():N}");
        var payload = Path.Combine(attempt, "payload");
        Directory.CreateDirectory(payload);
        File.WriteAllText(
            Path.Combine(payload, "app.exe"),
            contents);
        SetTreeLastWriteUtc(attempt, writeUtc);
        return Path.GetFullPath(payload);
    }

    private string CreateTransaction(
        long build,
        UpdateJournalPhase phase,
        DateTimeOffset writeUtc,
        bool legacyName)
    {
        var name = legacyName
            ? $"{build}-{Guid.NewGuid():N}"
            : $"{build}-{new string('A', 24)}-{Guid.NewGuid():N}";
        var transaction = Path.Combine(
            root,
            "transactions",
            name);
        var backup = Path.Combine(transaction, "backup");
        Directory.CreateDirectory(backup);
        File.WriteAllText(
            Path.Combine(backup, "large.bin"),
            "OLD-BACKUP");
        File.WriteAllText(
            Path.Combine(transaction, "journal.json"),
            JsonSerializer.Serialize(
                new UpdateJournal(
                    phase,
                    build,
                    "source-sha",
                    writeUtc),
                UpdateProtocol.Json));
        SetTreeLastWriteUtc(transaction, writeUtc);
        return transaction;
    }

    private static UpdateManifest Manifest(long build) =>
        new(
            UpdateProtocol.ManifestSchemaVersion,
            UpdateProtocol.Channel,
            "8.8.82",
            "abcdef0123456789abcdef0123456789abcdef01",
            build,
            "release.zip",
            1,
            new string('A', 64),
            new string('B', 64),
            "app.exe",
            UpdateProtocol.UpdaterProtocolVersion,
            DateTimeOffset.UtcNow);

    private static void SetTreeLastWriteUtc(
        string path,
        DateTimeOffset value)
    {
        if (File.Exists(path))
        {
            File.SetLastWriteTimeUtc(path, value.UtcDateTime);
            return;
        }

        foreach (var file in Directory.EnumerateFiles(
                     path,
                     "*",
                     SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(
                file,
                value.UtcDateTime);
        foreach (var directory in Directory.EnumerateDirectories(
                     path,
                     "*",
                     SearchOption.AllDirectories)
                     .OrderByDescending(x => x.Length))
            Directory.SetLastWriteTimeUtc(
                directory,
                value.UtcDateTime);
        Directory.SetLastWriteTimeUtc(
            path,
            value.UtcDateTime);
    }
}
