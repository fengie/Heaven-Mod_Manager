using System.Text.Json;
using System.Diagnostics;
using System.ComponentModel;
using MhwModManager.Filesystem;
using MhwModManager.Updater;
using Xunit;

namespace MhwModManager.IntegrationTests;

[Collection(UpdaterGlobalStateFixture.Name)]
public sealed class UpdateInstallerTests : IDisposable
{
    private readonly UpdatePackageStager.FixtureProfile profile = new();
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;
    private readonly string id = Guid.NewGuid().ToString("N");
    private readonly string installRoot;
    private string updaterTestRoot;

    public UpdateInstallerTests()
    {
        installRoot = Path.Combine(Path.GetTempPath(), "mhwmm-update-install-" + id);
        updaterTestRoot = Path.Combine(UpdatePackageStager.GetUpdaterRoot(), "tests", id);
    }

    public void Dispose()
    {
        try { Directory.Delete(installRoot, true); } catch { }
        try { Directory.Delete(updaterTestRoot, true); } catch { }
        profile.Dispose();
    }

    [Fact]
    public async Task Apply_preserves_user_and_unknown_files_and_retires_only_stale_owned_file()
    {
        var fixture = await CreateFixtureAsync();
        var installer = new UpdateInstaller();

        await installer.ApplyAsync(fixture.Request, TestToken);

        Assert.Equal("NEW-APP", await File.ReadAllTextAsync(Path.Combine(installRoot, "app.exe"), TestToken));
        Assert.Equal("NEW-LIB", await File.ReadAllTextAsync(Path.Combine(installRoot, "new.dll"), TestToken));
        Assert.False(File.Exists(Path.Combine(installRoot, "stale.dll")));
        Assert.Equal("USER-MOD", await File.ReadAllTextAsync(Path.Combine(installRoot, "Mods", "mine.mod"), TestToken));
        Assert.Equal("USER-DOWNLOAD", await File.ReadAllTextAsync(Path.Combine(installRoot, "Mods by Game", "nier-automata", "Downloads", "user.zip"), TestToken));
        Assert.Equal("USER-STATE", await File.ReadAllTextAsync(Path.Combine(installRoot, "State", "user.dat"), TestToken));
        Assert.Equal("UNKNOWN", await File.ReadAllTextAsync(Path.Combine(installRoot, "notes.txt"), TestToken));

        var marker = await ReadMarkerAsync(Path.Combine(installRoot, UpdateProtocol.InstallMarkerFileName));
        Assert.Equal(2, marker.Build.BuildNumber);
        var journal = await ReadJournalAsync(fixture.Request.JournalPath);
        Assert.Equal(UpdateJournalPhase.AppliedAwaitingHealth, journal.Phase);
        Assert.True(Directory.Exists(fixture.Request.BackupRoot));

        await installer.ConfirmAsync(fixture.Request, TestToken);

        journal = await ReadJournalAsync(fixture.Request.JournalPath);
        Assert.Equal(UpdateJournalPhase.Confirmed, journal.Phase);
        Assert.False(Directory.Exists(fixture.Request.BackupRoot));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public async Task Confirmation_consumes_only_its_pending_staging_attempt(
        bool sameAttempt, bool newerBuild, bool writerOwnsPending)
    {
        var fixture = await CreateFixtureAsync();
        var request = fixture.Request;
        var installer = new UpdateInstaller();
        await installer.ApplyAsync(request, TestToken);

        var manifest = newerBuild ? request.Manifest with { BuildNumber = request.Manifest.BuildNumber + 1 } : request.Manifest;
        var stagingRoot = sameAttempt ? request.StagingRoot : Path.Combine(updaterTestRoot, "staging",
            $"{manifest.BuildNumber}-{Guid.NewGuid():N}", "payload");
        var productPath = Path.Combine(stagingRoot, UpdateProtocol.ProductManifestFileName);
        if (!sameAttempt)
        {
            Directory.CreateDirectory(stagingRoot);
            foreach (var file in Directory.EnumerateFiles(request.StagingRoot))
                File.Copy(file, Path.Combine(stagingRoot, Path.GetFileName(file)));
            await UpdatePackageVerifier.VerifyAsync(stagingRoot, manifest.ProductManifestSha256, TestToken);
        }
        var pending = JsonSerializer.SerializeToUtf8Bytes(new StagedUpdate(manifest, stagingRoot, productPath), UpdateProtocol.Json);
        await File.WriteAllBytesAsync(request.PendingPath, pending, TestToken);

        using var pendingWriter = writerOwnsPending ? UpdateMutexLease.Acquire(request.PendingPath, TimeSpan.Zero) : null;
        await installer.ConfirmAsync(request, TestToken);

        Assert.Equal(UpdateJournalPhase.Confirmed, (await ReadJournalAsync(request.JournalPath)).Phase);
        if (sameAttempt && !writerOwnsPending)
            Assert.False(File.Exists(request.PendingPath));
        else
        {
            Assert.True(File.Exists(request.PendingPath), "Confirmation removed a pending marker it did not own.");
            Assert.Equal(pending, await File.ReadAllBytesAsync(request.PendingPath, TestToken));
            await UpdatePackageVerifier.VerifyAsync(stagingRoot, manifest.ProductManifestSha256, TestToken);
        }
    }

    [Fact]
    public async Task Repeated_successful_updates_keep_only_bounded_terminal_history()
    {
        var installer = new UpdateInstaller();
        var transactionRoot = Path.Combine(updaterTestRoot, "transactions");
        var terminalJournals = new List<string>();
        var now = DateTimeOffset.UtcNow;

        for (var build = 2; build <= 6; build++)
        {
            var attempt = Path.Combine(UpdatePackageStager.GetUpdaterRoot(), "staging", $"{build}-{Guid.NewGuid():N}");
            var staging = Path.Combine(attempt, "payload");
            try
            {
                var fixture = build == 2
                    ? await CreateFixtureAsync(stagingRoot: staging)
                    : await CreateStagedFixtureAsync("app.exe", staging, build, $"APP-{build}");
                var transactionId = UpdateRequestStore.CreateBoundTransactionId(
                    fixture.Request.Manifest, installRoot, staging, managerHomeRoot: null);
                var transaction = Path.Combine(transactionRoot, transactionId);
                Directory.CreateDirectory(transaction);
                var request = fixture.Request with
                {
                    BackupRoot = Path.Combine(transaction, "backup"),
                    JournalPath = Path.Combine(transaction, "journal.json")
                };
                var archive = Path.Combine(attempt, request.Manifest.ArtifactName);
                await File.WriteAllTextAsync(archive, "archive bytes", TestToken);
                await WriteJsonAsync(request.PendingPath, new StagedUpdate(request.Manifest, staging,
                    Path.Combine(staging, UpdateProtocol.ProductManifestFileName)));
                var stagedApp = await File.ReadAllBytesAsync(Path.Combine(staging, "app.exe"), TestToken);

                await installer.ApplyAsync(request, TestToken);
                Assert.Equal(UpdateJournalPhase.AppliedAwaitingHealth, (await ReadJournalAsync(request.JournalPath)).Phase);
                Assert.True(Directory.Exists(request.BackupRoot));
                await installer.ConfirmAsync(request, TestToken);

                Assert.Equal(UpdateJournalPhase.Confirmed, (await ReadJournalAsync(request.JournalPath)).Phase);
                Assert.Equal(build, (await ReadMarkerAsync(Path.Combine(installRoot, UpdateProtocol.InstallMarkerFileName))).Build.BuildNumber);
                Assert.Equal(stagedApp, await File.ReadAllBytesAsync(Path.Combine(installRoot, "app.exe"), TestToken));
                Assert.False(File.Exists(request.PendingPath));
                Assert.False(Directory.Exists(attempt));
                Assert.False(Directory.Exists(request.BackupRoot));

                // Establish generation order without sleeps or filesystem timestamp ties.
                var generationTime = now.AddMinutes(build - 10).UtcDateTime;
                File.SetLastWriteTimeUtc(request.JournalPath, generationTime);
                Directory.SetLastWriteTimeUtc(transaction, generationTime);
                terminalJournals.Add(request.JournalPath);
                await UpdateStorageMaintenance.CleanupRootAsync(updaterTestRoot, now, TimeSpan.FromHours(1), null, TestToken);

                var expectedJournals = terminalJournals.TakeLast(2).ToArray();
                Assert.Equal(expectedJournals.Select(Path.GetDirectoryName).Order(), Directory.EnumerateDirectories(transactionRoot).Order());
                Assert.Equal(expectedJournals.Order(),
                    Directory.EnumerateFiles(transactionRoot, "*", SearchOption.AllDirectories).Order());
                Assert.Equal("USER-MOD", await File.ReadAllTextAsync(Path.Combine(installRoot, "Mods", "mine.mod"), TestToken));
                Assert.Equal("USER-STATE", await File.ReadAllTextAsync(Path.Combine(installRoot, "State", "user.dat"), TestToken));
                Assert.Equal("UNKNOWN", await File.ReadAllTextAsync(Path.Combine(installRoot, "notes.txt"), TestToken));
            }
            finally
            {
                if (Directory.Exists(staging))
                    UpdateStorageMaintenance.DeleteConfirmedStagingBestEffort(staging, build);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Confirmation_preserves_staging_when_the_pending_path_is_obstructed(bool obstructed)
    {
        const long build = 2;
        var updaterRoot = UpdatePackageStager.GetUpdaterRoot();
        var attempt = Path.Combine(updaterRoot, "staging", $"{build}-{Guid.NewGuid():N}");
        var staging = Path.Combine(attempt, "payload");
        try
        {
            var fixture = await CreateFixtureAsync(stagingRoot: staging);
            var request = fixture.Request;
            var installer = new UpdateInstaller();
            await installer.ApplyAsync(request, TestToken);

            var sentinel = Path.Combine(request.PendingPath, "owned-fixture.txt");
            if (obstructed)
            {
                Directory.CreateDirectory(request.PendingPath);
                await File.WriteAllTextAsync(sentinel, "pending fixture bytes", TestToken);
            }

            await installer.ConfirmAsync(request, TestToken);

            Assert.Equal(UpdateJournalPhase.Confirmed, (await ReadJournalAsync(request.JournalPath)).Phase);
            if (obstructed)
            {
                Assert.Equal("pending fixture bytes", await File.ReadAllTextAsync(sentinel, TestToken));
                Assert.True(Directory.Exists(staging), "Confirmation removed staging while the pending path was obstructed.");
                await UpdatePackageVerifier.VerifyAsync(staging, request.Manifest.ProductManifestSha256, TestToken);
            }
            else
                Assert.False(Directory.Exists(attempt));
        }
        finally
        {
            if (Directory.Exists(staging))
                UpdateStorageMaintenance.DeleteConfirmedStagingBestEffort(staging, build);
        }
    }

    [Fact]
    public async Task Cancellation_after_first_replacement_restores_exact_previous_payload()
    {
        var fixture = await CreateFixtureAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var installer = new UpdateInstaller((point, _) =>
        {
            if (point == UpdateApplyFaultPoint.AfterFileApply) cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => installer.ApplyAsync(fixture.Request, cancellation.Token));

        await AssertOldInstallRestoredAsync();
        Assert.False(File.Exists(Path.Combine(installRoot, "new.dll")));
        Assert.Equal(UpdateJournalPhase.RolledBack, (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
    }

    [Fact]
    public async Task Incoming_file_collision_with_unknown_user_file_fails_before_mutation()
    {
        var fixture = await CreateFixtureAsync();
        await File.WriteAllTextAsync(Path.Combine(installRoot, "new.dll"), "USER-OWNED", TestToken);

        await Assert.ThrowsAsync<IOException>(() => new UpdateInstaller().ApplyAsync(fixture.Request, TestToken));

        await AssertOldInstallRestoredAsync();
        Assert.Equal("USER-OWNED", await File.ReadAllTextAsync(Path.Combine(installRoot, "new.dll"), TestToken));
        Assert.False(Directory.Exists(fixture.Request.BackupRoot));
    }

    [Fact]
    public async Task Unowned_file_created_after_preflight_is_never_overwritten()
    {
        var fixture = await CreateFixtureAsync();
        var raced = false;
        var installer = new UpdateInstaller((point, path) =>
        {
            if (!raced
                && point == UpdateApplyFaultPoint.BeforeFileApply
                && string.Equals(path, "new.dll", StringComparison.OrdinalIgnoreCase))
            {
                File.WriteAllText(Path.Combine(installRoot, "new.dll"), "USER-RACE");
                raced = true;
            }
        });

        await Assert.ThrowsAsync<IOException>(() => installer.ApplyAsync(fixture.Request, TestToken));

        Assert.True(raced);
        await AssertOldInstallRestoredAsync();
        Assert.Equal("USER-RACE",
            await File.ReadAllTextAsync(Path.Combine(installRoot, "new.dll"), TestToken));
        Assert.Equal(UpdateJournalPhase.RolledBack,
            (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
    }

    [Fact]
    public async Task Native_replace_1175_failure_rolls_back_to_previous_payload()
    {
        if (!OperatingSystem.IsWindows()) return;
        var fixture = await CreateFixtureAsync();
        var backend = new ScriptedReplaceBackend(1175, (_, _) => { });
        var installer = new UpdateInstaller(applyReplaceBackend: backend);

        var error = await Assert.ThrowsAsync<Win32Exception>(
            () => installer.ApplyAsync(fixture.Request, TestToken));

        Assert.Equal(1175, error.NativeErrorCode);
        await AssertOldInstallRestoredAsync();
        Assert.Equal(
            UpdateJournalPhase.RolledBack,
            (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
        Assert.Empty(Directory.EnumerateFiles(installRoot, ".app.exe.*.mhwmm.tmp"));
        Assert.True(File.Exists(Path.Combine(fixture.Request.BackupRoot, "app.exe")));
    }

    [Fact]
    public async Task Native_replace_1176_failure_preserves_ambiguous_state_for_recovery()
    {
        if (!OperatingSystem.IsWindows()) return;
        var fixture = await CreateFixtureAsync();
        var backend = new ScriptedReplaceBackend(
            1176,
            (replaced, _) => File.Delete(replaced));
        var installer = new UpdateInstaller(applyReplaceBackend: backend);

        var error = await Assert.ThrowsAsync<Win32Exception>(
            () => installer.ApplyAsync(fixture.Request, TestToken));

        Assert.Equal(1176, error.NativeErrorCode);
        Assert.False(File.Exists(Path.Combine(installRoot, "app.exe")));
        Assert.Equal(
            UpdateJournalPhase.RollbackRequired,
            (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
        Assert.True(File.Exists(Path.Combine(fixture.Request.BackupRoot, "app.exe")));
        var staged = Assert.Single(Directory.EnumerateFiles(installRoot, ".app.exe.*.mhwmm.tmp"));
        Assert.Equal("NEW-APP", await File.ReadAllTextAsync(staged, TestToken));
        Assert.Equal("USER-MOD", await File.ReadAllTextAsync(
            Path.Combine(installRoot, "Mods", "mine.mod"), TestToken));
    }

    [Fact]
    public async Task Native_replace_1177_failure_preserves_both_images_for_recovery()
    {
        if (!OperatingSystem.IsWindows()) return;
        var fixture = await CreateFixtureAsync();
        string? displaced = null;
        var backend = new ScriptedReplaceBackend(
            1177,
            (replaced, _) =>
            {
                displaced = replaced + ".1177-displaced";
                File.Move(replaced, displaced, false);
            });
        var installer = new UpdateInstaller(applyReplaceBackend: backend);

        var error = await Assert.ThrowsAsync<Win32Exception>(
            () => installer.ApplyAsync(fixture.Request, TestToken));

        Assert.Equal(1177, error.NativeErrorCode);
        Assert.False(File.Exists(Path.Combine(installRoot, "app.exe")));
        Assert.NotNull(displaced);
        Assert.True(File.Exists(displaced));
        Assert.Equal("OLD-APP", await File.ReadAllTextAsync(displaced!, TestToken));
        Assert.Equal(
            UpdateJournalPhase.RollbackRequired,
            (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
        Assert.True(File.Exists(Path.Combine(fixture.Request.BackupRoot, "app.exe")));
        var staged = Assert.Single(Directory.EnumerateFiles(installRoot, ".app.exe.*.mhwmm.tmp"));
        Assert.Equal("NEW-APP", await File.ReadAllTextAsync(staged, TestToken));
    }

    [Theory]
    [InlineData(1176)]
    [InlineData(1177)]
    public async Task Ambiguous_native_replace_failure_recovers_then_retries_on_next_apply(int nativeErrorCode)
    {
        if (!OperatingSystem.IsWindows()) return;
        var fixture = await CreateFixtureAsync();
        string? displaced = null;
        var backend = new ScriptedReplaceBackend(
            nativeErrorCode,
            (replaced, _) =>
            {
                if (nativeErrorCode == 1176)
                {
                    File.Delete(replaced);
                    return;
                }

                displaced = replaced + ".1177-displaced";
                File.Move(replaced, displaced, false);
            });
        var firstAttempt = new UpdateInstaller(applyReplaceBackend: backend);

        var error = await Assert.ThrowsAsync<Win32Exception>(
            () => firstAttempt.ApplyAsync(fixture.Request, TestToken));

        Assert.Equal(nativeErrorCode, error.NativeErrorCode);
        Assert.Equal(
            UpdateJournalPhase.RollbackRequired,
            (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
        var retainedReplacement = Assert.Single(
            Directory.EnumerateFiles(installRoot, ".app.exe.*.mhwmm.tmp"));
        Assert.Equal("NEW-APP", await File.ReadAllTextAsync(retainedReplacement, TestToken));

        await new UpdateInstaller().ApplyAsync(fixture.Request, TestToken);

        Assert.Equal("NEW-APP",
            await File.ReadAllTextAsync(Path.Combine(installRoot, "app.exe"), TestToken));
        Assert.Equal("NEW-LIB",
            await File.ReadAllTextAsync(Path.Combine(installRoot, "new.dll"), TestToken));
        Assert.Equal(
            UpdateJournalPhase.AppliedAwaitingHealth,
            (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
        Assert.True(File.Exists(retainedReplacement));
        Assert.Equal("NEW-APP", await File.ReadAllTextAsync(retainedReplacement, TestToken));
        Assert.Equal("OLD-APP",
            await File.ReadAllTextAsync(Path.Combine(fixture.Request.BackupRoot, "app.exe"), TestToken));
        if (nativeErrorCode == 1177)
        {
            Assert.NotNull(displaced);
            Assert.True(File.Exists(displaced));
            Assert.Equal("OLD-APP", await File.ReadAllTextAsync(displaced!, TestToken));
        }
    }

    [Fact]
    public async Task Native_replace_1176_product_manifest_failure_preserves_ambiguous_metadata_state()
    {
        if (!OperatingSystem.IsWindows()) return;
        var fixture = await CreateFixtureAsync();
        var backend = new ScriptedReplaceBackend(
            1176,
            (replaced, _) => File.Delete(replaced));
        var installer = new UpdateInstaller(metadataReplaceBackend: backend);

        var error = await Assert.ThrowsAsync<Win32Exception>(
            () => installer.ApplyAsync(fixture.Request, TestToken));

        Assert.Equal(1176, error.NativeErrorCode);
        var productPath = Path.Combine(installRoot, UpdateProtocol.ProductManifestFileName);
        Assert.False(File.Exists(productPath));
        Assert.Equal(UpdateJournalPhase.RollbackRequired,
            (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
        Assert.True(File.Exists(Path.Combine(
            fixture.Request.BackupRoot, UpdateProtocol.ProductManifestFileName)));
        var staged = Assert.Single(Directory.EnumerateFiles(
            installRoot, $".{UpdateProtocol.ProductManifestFileName}.*.mhwmm.tmp"));
        Assert.Equal(
            await File.ReadAllTextAsync(
                Path.Combine(fixture.Request.StagingRoot, UpdateProtocol.ProductManifestFileName), TestToken),
            await File.ReadAllTextAsync(staged, TestToken));
    }

    [Fact]
    public async Task Native_replace_1177_install_marker_failure_preserves_metadata_images()
    {
        if (!OperatingSystem.IsWindows()) return;
        var fixture = await CreateFixtureAsync();
        string? displaced = null;
        var backend = new SelectiveReplaceBackend(
            path => string.Equals(
                Path.GetFileName(path),
                UpdateProtocol.InstallMarkerFileName,
                StringComparison.OrdinalIgnoreCase),
            1177,
            (replaced, _) =>
            {
                displaced = replaced + ".1177-displaced";
                File.Move(replaced, displaced, false);
            });
        var installer = new UpdateInstaller(metadataReplaceBackend: backend);

        var error = await Assert.ThrowsAsync<Win32Exception>(
            () => installer.ApplyAsync(fixture.Request, TestToken));

        Assert.Equal(1177, error.NativeErrorCode);
        Assert.Equal(UpdateJournalPhase.RollbackRequired,
            (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
        Assert.NotNull(displaced);
        Assert.Equal(1, (await ReadMarkerAsync(displaced!)).Build.BuildNumber);
        var markerTemp = Assert.Single(Directory.EnumerateFiles(
            installRoot, $".{UpdateProtocol.InstallMarkerFileName}.*.mhwmm.tmp"));
        Assert.Equal(2, (await ReadMarkerAsync(markerTemp)).Build.BuildNumber);
        Assert.True(File.Exists(Path.Combine(
            fixture.Request.BackupRoot, UpdateProtocol.InstallMarkerFileName)));
    }

    [Fact]
    public async Task Native_replace_1176_during_explicit_rollback_marks_recovery_required()
    {
        if (!OperatingSystem.IsWindows()) return;
        var fixture = await CreateFixtureAsync();
        await new UpdateInstaller().ApplyAsync(fixture.Request, TestToken);
        var backend = new ScriptedReplaceBackend(
            1176,
            (replaced, _) => File.Delete(replaced));
        var installer = new UpdateInstaller(rollbackReplaceBackend: backend);

        var error = await Assert.ThrowsAsync<Win32Exception>(
            () => installer.RollbackAsync(fixture.Request, TestToken));

        Assert.Equal(1176, error.NativeErrorCode);
        Assert.Equal(UpdateJournalPhase.RollbackRequired,
            (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
        Assert.True(File.Exists(Path.Combine(fixture.Request.BackupRoot, "app.exe")));
        Assert.False(File.Exists(Path.Combine(installRoot, "app.exe")));
        var staged = Assert.Single(Directory.EnumerateFiles(
            installRoot, ".app.exe.*.mhwmm.tmp"));
        Assert.Equal("OLD-APP", await File.ReadAllTextAsync(staged, TestToken));
    }

    [Fact]
    public async Task Recovery_rejects_journal_for_a_different_update_before_mutation()
    {
        var fixture = await CreateFixtureAsync();
        await WriteJsonAsync(fixture.Request.JournalPath,
            new UpdateJournal(UpdateJournalPhase.Applying, 999, "other-source", DateTimeOffset.UtcNow));

        await Assert.ThrowsAsync<InvalidDataException>(() => new UpdateInstaller().ApplyAsync(fixture.Request, TestToken));
        await AssertOldInstallRestoredAsync();
        Assert.False(Directory.Exists(fixture.Request.BackupRoot));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interrupted_metadata_publication_recovers_before_install_validation(bool markerWasPublished)
    {
        var fixture = await CreateFixtureAsync();
        var interrupted = new UpdateInstaller((point, _) =>
        {
            if (point == UpdateApplyFaultPoint.AfterBackup)
                throw new InjectedUpdateFailureException("simulate process interruption after backup");
        });
        await Assert.ThrowsAsync<InjectedUpdateFailureException>(() => interrupted.ApplyAsync(fixture.Request, TestToken));
        File.Copy(Path.Combine(fixture.Request.StagingRoot, "app.exe"), Path.Combine(installRoot, "app.exe"), true);
        File.Copy(Path.Combine(fixture.Request.StagingRoot, UpdateProtocol.ProductManifestFileName),
            Path.Combine(installRoot, UpdateProtocol.ProductManifestFileName), true);
        if (markerWasPublished)
            File.Copy(Path.Combine(fixture.Request.StagingRoot, UpdateProtocol.InstallMarkerFileName),
                Path.Combine(installRoot, UpdateProtocol.InstallMarkerFileName), true);
        await WriteJsonAsync(fixture.Request.JournalPath,
            new UpdateJournal(UpdateJournalPhase.Applying, fixture.Request.Manifest.BuildNumber,
                fixture.Request.Manifest.SourceSha, DateTimeOffset.UtcNow));

        var resumed = new UpdateInstaller();
        await resumed.ApplyAsync(fixture.Request, TestToken);
        Assert.Equal(UpdateJournalPhase.AppliedAwaitingHealth, (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
        await resumed.RollbackAsync(fixture.Request, TestToken);
        await AssertOldInstallRestoredAsync();
    }

    [Fact]
    public async Task Corrupt_backup_blocks_rollback_before_any_live_file_changes()
    {
        var fixture = await CreateFixtureAsync();
        var installer = new UpdateInstaller();
        await installer.ApplyAsync(fixture.Request, TestToken);
        await File.WriteAllTextAsync(Path.Combine(fixture.Request.BackupRoot, "stale.dll"), "CORRUPT", TestToken);

        await Assert.ThrowsAsync<InvalidDataException>(() => installer.RollbackAsync(fixture.Request, TestToken));

        Assert.Equal("NEW-APP", await File.ReadAllTextAsync(Path.Combine(installRoot, "app.exe"), TestToken));
        Assert.Equal("NEW-LIB", await File.ReadAllTextAsync(Path.Combine(installRoot, "new.dll"), TestToken));
        Assert.Equal(UpdateJournalPhase.AppliedAwaitingHealth, (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
    }

    [Fact]
    public async Task Restart_failure_restores_previous_payload_and_attempts_previous_launch()
    {
        var fixture = await CreateFixtureAsync();
        var installer = new UpdateInstaller();
        await installer.ApplyAsync(fixture.Request, TestToken);
        var previousLaunched = false;
        string? previousExecutable = null;
        var coordinator = new UpdateRestartCoordinator(
            _ => throw new System.ComponentModel.Win32Exception("injected launch failure"),
            executable =>
            {
                previousLaunched = true;
                previousExecutable = executable;
                return Process.GetCurrentProcess();
            },
            _ => throw new InvalidOperationException("No target process was started."));

        Assert.Equal(5, await coordinator.RunAsync(installer, fixture.Request, TimeSpan.FromMilliseconds(100)));
        Assert.True(previousLaunched);
        Assert.Equal("app.exe", previousExecutable);
        await AssertOldInstallRestoredAsync();
    }

    [Fact]
    public async Task Restart_coordinator_reports_user_visible_stages_in_order()
    {
        var fixture = await CreateFixtureAsync();
        var installer = new UpdateInstaller();
        await installer.ApplyAsync(fixture.Request, TestToken);
        var stages = new List<UpdateRestartStage>();

        var coordinator = new UpdateRestartCoordinator(
            attemptId =>
            {
                File.WriteAllText(
                    fixture.Request.HealthFile,
                    JsonSerializer.Serialize(
                        new UpdateStartupHealth(
                            fixture.Request.HealthToken,
                            attemptId,
                            Environment.ProcessId,
                            fixture.Request.Manifest.BuildNumber,
                            fixture.Request.Manifest.SourceSha,
                            DateTimeOffset.UtcNow),
                        UpdateProtocol.Json));
                return Process.GetCurrentProcess();
            },
            _ => throw new InvalidOperationException(
                "Previous app must not restart after successful health."),
            _ => Task.FromResult(true),
            reportStage: stages.Add);

        Assert.Equal(
            0,
            await coordinator.RunAsync(
                installer,
                fixture.Request,
                TimeSpan.FromMilliseconds(250)));
        Assert.Equal(
            [
                UpdateRestartStage.LaunchingUpdatedApplication,
                UpdateRestartStage.VerifyingUpdatedApplication,
                UpdateRestartStage.ConfirmingUpdate
            ],
            stages);
    }

    [Fact]
    public async Task Progress_callback_failure_cannot_change_update_outcome()
    {
        var fixture = await CreateFixtureAsync();
        var installer = new UpdateInstaller();
        await installer.ApplyAsync(fixture.Request, TestToken);
        var progressAttempts = 0;
        var logs = new List<string>();

        var coordinator = new UpdateRestartCoordinator(
            attemptId =>
            {
                File.WriteAllText(
                    fixture.Request.HealthFile,
                    JsonSerializer.Serialize(
                        new UpdateStartupHealth(
                            fixture.Request.HealthToken,
                            attemptId,
                            Environment.ProcessId,
                            fixture.Request.Manifest.BuildNumber,
                            fixture.Request.Manifest.SourceSha,
                            DateTimeOffset.UtcNow),
                        UpdateProtocol.Json));
                return Process.GetCurrentProcess();
            },
            _ => throw new InvalidOperationException(
                "Previous app must not restart after successful health."),
            _ => Task.FromResult(true),
            logs.Add,
            _ =>
            {
                progressAttempts++;
                throw new InvalidOperationException("injected progress failure");
            });

        Assert.Equal(
            0,
            await coordinator.RunAsync(
                installer,
                fixture.Request,
                TimeSpan.FromMilliseconds(250)));
        Assert.Equal(3, progressAttempts);
        Assert.Contains(
            logs,
            line => line.Contains(
                "update progress reporting failed",
                StringComparison.Ordinal));
        Assert.Equal(
            UpdateJournalPhase.Confirmed,
            (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
    }

    [Fact]
    public async Task Rollback_restart_uses_restored_previous_executable_when_target_name_changed()
    {
        var fixture = await CreateFixtureAsync("old-manager.exe", "new-manager.exe");
        var installer = new UpdateInstaller();
        await installer.ApplyAsync(fixture.Request, TestToken);
        string? restartedExecutable = null;
        var coordinator = new UpdateRestartCoordinator(
            _ => throw new System.ComponentModel.Win32Exception("injected target launch failure"),
            executable =>
            {
                restartedExecutable = executable;
                return Process.GetCurrentProcess();
            },
            _ => throw new InvalidOperationException("No target process was started."));

        Assert.Equal(5, await coordinator.RunAsync(
            installer, fixture.Request, TimeSpan.FromMilliseconds(100)));

        Assert.Equal("old-manager.exe", restartedExecutable);
        Assert.Equal(
            "OLD-APP",
            await File.ReadAllTextAsync(Path.Combine(installRoot, "old-manager.exe"), TestToken));
        Assert.False(File.Exists(Path.Combine(installRoot, "new-manager.exe")));
        var restoredMarker = await ReleaseInstallMarker.LoadAsync(installRoot, TestToken);
        Assert.Equal("old-manager.exe", restoredMarker.ExecutableRelativePath);
        Assert.Equal(1, restoredMarker.Build.BuildNumber);
    }

    [Fact]
    public async Task Unproven_target_exit_blocks_rollback_and_preserves_recovery_material()
    {
        var fixture = await CreateFixtureAsync();
        var installer = new UpdateInstaller();
        await installer.ApplyAsync(fixture.Request, TestToken);
        var coordinator = new UpdateRestartCoordinator(
            _ => Process.GetCurrentProcess(),
            _ => throw new InvalidOperationException("Previous application must not launch while target exit is unproven."),
            _ => Task.FromResult(false));

        Assert.Equal(4, await coordinator.RunAsync(installer, fixture.Request, TimeSpan.FromMilliseconds(30)));
        Assert.Equal("NEW-APP", await File.ReadAllTextAsync(Path.Combine(installRoot, "app.exe"), TestToken));
        Assert.Equal(UpdateJournalPhase.AppliedAwaitingHealth, (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
        Assert.True(Directory.Exists(fixture.Request.BackupRoot));
    }

    [Fact]
    public async Task Resume_ambiguous_launch_with_matching_health_confirms_without_duplicate_start()
    {
        var fixture = await CreateFixtureAsync();
        var installer = new UpdateInstaller();
        await installer.ApplyAsync(fixture.Request, TestToken);
        var launch = await UpdateLaunchStateStore.BeginAsync(fixture.Request, TestToken);
        await WriteJsonAsync(
            fixture.Request.HealthFile,
            new UpdateStartupHealth(
                fixture.Request.HealthToken,
                launch.AttemptId,
                Environment.ProcessId,
                fixture.Request.Manifest.BuildNumber,
                fixture.Request.Manifest.SourceSha,
                DateTimeOffset.UtcNow));

        var targetLaunches = 0;
        var previousLaunches = 0;
        var coordinator = new UpdateRestartCoordinator(
            _ =>
            {
                targetLaunches++;
                return Process.GetCurrentProcess();
            },
            _ =>
            {
                previousLaunches++;
                return Process.GetCurrentProcess();
            },
            _ => Task.FromResult(true));

        Assert.Equal(
            0,
            await coordinator.ResumeAsync(installer, fixture.Request, TimeSpan.FromMilliseconds(250)));
        Assert.Equal(0, targetLaunches);
        Assert.Equal(0, previousLaunches);
        Assert.Equal(
            UpdateJournalPhase.Confirmed,
            (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
        Assert.False(Directory.Exists(fixture.Request.BackupRoot));
        Assert.False(File.Exists(UpdateLaunchStateStore.GetPath(fixture.Request)));
    }

    // Both gates run this child process in a dedicated Windows VM.
    [Fact(Explicit = true)]
    public async Task Helper_process_resume_confirms_existing_launch_without_duplicate_target()
    {
        // The real helper resolves its Windows profile in a separate process.
        // Require the installed-client test boundary before creating any files.
        Assert.Equal("github-hosted", Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT"));
        Assert.True(OperatingSystem.IsWindows());
        profile.Dispose();
        var installedRoot = UpdatePackageStager.GetUpdaterRoot();
        UpdaterInstalledClientE2ETests.RequireUnoccupiedUpdaterRoot(installedRoot);
        updaterTestRoot = Path.Combine(installedRoot, "tests", id);
        var fixture = await CreateFixtureAsync();
        var installer = new UpdateInstaller();
        var canonical = await CreateCanonicalHelperRequestAsync(fixture.Request);
        var helperRequest = canonical.Request;
        await installer.ApplyAsync(helperRequest, TestToken);
        var launch = await UpdateLaunchStateStore.BeginAsync(helperRequest, TestToken);
        await WriteJsonAsync(
            helperRequest.HealthFile,
            new UpdateStartupHealth(
                helperRequest.HealthToken,
                launch.AttemptId,
                Environment.ProcessId,
                helperRequest.Manifest.BuildNumber,
                helperRequest.Manifest.SourceSha,
                DateTimeOffset.UtcNow));
        var requestPath = canonical.RequestPath;
        await UpdateRequestStore.WriteAsync(requestPath, helperRequest, TestToken);

        var repositoryRoot = FindRepositoryRoot();
        var testOutput = new DirectoryInfo(AppContext.BaseDirectory);
        var helperOutput = testOutput.Parent is { Name: "MhwModManager.IntegrationTests", Parent: { Name: "bin" } artifacts }
            ? Path.Combine(artifacts.FullName, "MhwModManager.Updater.Helper", testOutput.Name)
            : Path.Combine(repositoryRoot, "src", "MhwModManager.Updater.Helper", "bin",
                testOutput.Parent?.Name ?? "Release", testOutput.Name);
        var helperDll = Path.Combine(helperOutput, "MHW Mod Manager Updater.dll");
        Assert.True(File.Exists(helperDll), $"Updater helper fixture is missing: {helperDll}");

        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            WorkingDirectory = repositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(helperDll);
        start.ArgumentList.Add("--request");
        start.ArgumentList.Add(requestPath);

        using var helper = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start updater helper fixture.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        await helper.WaitForExitAsync(timeout.Token);
        var stdout = await helper.StandardOutput.ReadToEndAsync(TestToken);
        var stderr = await helper.StandardError.ReadToEndAsync(TestToken);

        Assert.True(
            helper.ExitCode == 0,
            $"Updater helper exit={helper.ExitCode}{Environment.NewLine}stdout:{Environment.NewLine}{stdout}{Environment.NewLine}stderr:{Environment.NewLine}{stderr}");
        Assert.Equal(
            UpdateJournalPhase.Confirmed,
            (await ReadJournalAsync(helperRequest.JournalPath)).Phase);
        Assert.False(Directory.Exists(helperRequest.BackupRoot));
        Assert.False(File.Exists(UpdateLaunchStateStore.GetPath(helperRequest)));
        Assert.Equal("NEW-APP", await File.ReadAllTextAsync(Path.Combine(installRoot, "app.exe"), TestToken));
    }

    [Fact]
    public async Task Resume_ambiguous_launch_without_health_never_starts_duplicate_or_rolls_back()
    {
        var fixture = await CreateFixtureAsync();
        var installer = new UpdateInstaller();
        await installer.ApplyAsync(fixture.Request, TestToken);
        await UpdateLaunchStateStore.BeginAsync(fixture.Request, TestToken);

        var targetLaunches = 0;
        var previousLaunches = 0;
        var coordinator = new UpdateRestartCoordinator(
            _ =>
            {
                targetLaunches++;
                return Process.GetCurrentProcess();
            },
            _ =>
            {
                previousLaunches++;
                return Process.GetCurrentProcess();
            },
            _ => Task.FromResult(true));

        Assert.Equal(
            4,
            await coordinator.ResumeAsync(installer, fixture.Request, TimeSpan.FromMilliseconds(40)));
        Assert.Equal(0, targetLaunches);
        Assert.Equal(0, previousLaunches);
        Assert.Equal("NEW-APP", await File.ReadAllTextAsync(Path.Combine(installRoot, "app.exe"), TestToken));
        Assert.Equal(
            UpdateJournalPhase.AppliedAwaitingHealth,
            (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);
        Assert.True(Directory.Exists(fixture.Request.BackupRoot));
        Assert.True(File.Exists(UpdateLaunchStateStore.GetPath(fixture.Request)));
    }

    [Fact]
    public async Task Resume_tracked_live_process_uses_exact_attempt_without_relaunch()
    {
        var fixture = await CreateFixtureAsync();
        var installer = new UpdateInstaller();
        await installer.ApplyAsync(fixture.Request, TestToken);
        var launch = await UpdateLaunchStateStore.BeginAsync(fixture.Request, TestToken);
        using var target = Process.Start(new ProcessStartInfo(
            "powershell.exe",
            "-NoProfile -Command Start-Sleep -Seconds 5")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Could not start tracked target fixture.");
        launch = await UpdateLaunchStateStore.RecordStartedAsync(fixture.Request, launch, target, TestToken);
        await WriteJsonAsync(
            fixture.Request.HealthFile,
            new UpdateStartupHealth(
                fixture.Request.HealthToken,
                launch.AttemptId,
                target.Id,
                fixture.Request.Manifest.BuildNumber,
                fixture.Request.Manifest.SourceSha,
                DateTimeOffset.UtcNow));

        var targetLaunches = 0;
        var coordinator = new UpdateRestartCoordinator(
            _ =>
            {
                targetLaunches++;
                return Process.GetCurrentProcess();
            },
            _ => throw new InvalidOperationException("Previous app must not restart after successful health."),
            _ => Task.FromResult(true));

        Assert.Equal(
            0,
            await coordinator.ResumeAsync(installer, fixture.Request, TimeSpan.FromMilliseconds(250)));
        Assert.Equal(0, targetLaunches);
        Assert.Equal(
            UpdateJournalPhase.Confirmed,
            (await ReadJournalAsync(fixture.Request.JournalPath)).Phase);

        if (!target.HasExited) target.Kill(entireProcessTree: true);
    }

    [Fact]
    public async Task Modified_stale_owned_file_is_preserved_instead_of_deleted()
    {
        var fixture = await CreateFixtureAsync();
        await File.WriteAllTextAsync(Path.Combine(installRoot, "stale.dll"), "USER-MODIFIED", TestToken);
        var installer = new UpdateInstaller();

        await installer.ApplyAsync(fixture.Request, TestToken);

        Assert.Equal("USER-MODIFIED",
            await File.ReadAllTextAsync(Path.Combine(installRoot, "stale.dll"), TestToken));
    }

    [Fact]
    public async Task Failure_after_first_replacement_restores_exact_previous_payload()
    {
        var fixture = await CreateFixtureAsync();
        var injected = false;
        var installer = new UpdateInstaller((point, _) =>
        {
            if (point != UpdateApplyFaultPoint.AfterFileApply || injected) return;
            injected = true;
            throw new InjectedUpdateFailureException("after-first-file");
        });

        await Assert.ThrowsAsync<InjectedUpdateFailureException>(
            () => installer.ApplyAsync(fixture.Request, TestToken));

        await AssertOldInstallRestoredAsync();
        var journal = await ReadJournalAsync(fixture.Request.JournalPath);
        Assert.Equal(UpdateJournalPhase.RolledBack, journal.Phase);
    }

    [Fact]
    public async Task Failure_after_stale_owned_deletion_restores_deleted_and_replaced_files()
    {
        var fixture = await CreateFixtureAsync();
        var installer = new UpdateInstaller((point, _) =>
        {
            if (point == UpdateApplyFaultPoint.AfterStaleOwnedRemoval)
                throw new InjectedUpdateFailureException("after-stale-delete");
        });

        await Assert.ThrowsAsync<InjectedUpdateFailureException>(
            () => installer.ApplyAsync(fixture.Request, TestToken));

        await AssertOldInstallRestoredAsync();
        Assert.Equal("STALE", await File.ReadAllTextAsync(Path.Combine(installRoot, "stale.dll"), TestToken));
        Assert.False(File.Exists(Path.Combine(installRoot, "new.dll")));
    }

    [Fact]
    public async Task Missing_packaged_install_marker_blocks_apply_before_live_mutation()
    {
        var fixture = await CreateFixtureAsync();
        File.Delete(Path.Combine(installRoot, UpdateProtocol.InstallMarkerFileName));
        var installer = new UpdateInstaller();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => installer.ApplyAsync(fixture.Request, TestToken));

        Assert.Equal("OLD-APP", await File.ReadAllTextAsync(Path.Combine(installRoot, "app.exe"), TestToken));
        Assert.False(Directory.Exists(fixture.Request.BackupRoot));
    }

    [Fact]
    public async Task Same_or_older_target_build_is_rejected_before_live_mutation()
    {
        var fixture = await CreateFixtureAsync();
        var request = fixture.Request with
        {
            Manifest = fixture.Request.Manifest with { BuildNumber = 1, SourceSha = "sha-old-abcdef" }
        };
        var installer = new UpdateInstaller();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => installer.ApplyAsync(request, TestToken));

        Assert.Equal("OLD-APP", await File.ReadAllTextAsync(Path.Combine(installRoot, "app.exe"), TestToken));
    }

    [Fact]
    public async Task Staged_install_marker_must_match_target_manifest_before_apply()
    {
        var fixture = await CreateFixtureAsync();
        var markerPath = Path.Combine(fixture.Request.StagingRoot, UpdateProtocol.InstallMarkerFileName);
        var marker = await ReadMarkerAsync(markerPath);
        await WriteJsonAsync(markerPath, marker with
        {
            Build = marker.Build with { SourceSha = "different-sha-abcdef" }
        });
        var installer = new UpdateInstaller();

        await Assert.ThrowsAsync<InvalidDataException>(
            () => installer.ApplyAsync(fixture.Request, TestToken));

        Assert.Equal("OLD-APP", await File.ReadAllTextAsync(Path.Combine(installRoot, "app.exe"), TestToken));
    }

    [Fact]
    public async Task Staged_marker_product_version_disagreement_fails_before_backup()
    {
        var fixture = await CreateFixtureAsync();
        var markerPath = Path.Combine(fixture.Request.StagingRoot, UpdateProtocol.InstallMarkerFileName);
        var marker = await ReadMarkerAsync(markerPath);
        await WriteJsonAsync(markerPath, marker with
        {
            Build = marker.Build with { ProductVersion = "9.9.9" }
        });

        await Assert.ThrowsAsync<InvalidDataException>(
            () => new UpdateInstaller().ApplyAsync(fixture.Request, TestToken));

        Assert.Equal(
            "OLD-APP",
            await File.ReadAllTextAsync(Path.Combine(installRoot, "app.exe"), TestToken));
        Assert.False(Directory.Exists(fixture.Request.BackupRoot));
    }

    [Fact]
    public async Task Cryptographically_consistent_staged_identity_disagreement_fails_before_backup()
    {
        var fixture = await CreateFixtureAsync();
        var stage = fixture.Request.StagingRoot;
        var identityPath = Path.Combine(stage, UpdateProtocol.BuildIdentityFileName);
        var originalIdentity = JsonSerializer.Deserialize<UpdateBuildIdentity>(
            await File.ReadAllTextAsync(identityPath, TestToken), UpdateProtocol.Json)
            ?? throw new InvalidDataException("Identity fixture is empty.");
        var inconsistentIdentity = originalIdentity with { SourceSha = "different-source-abcdef" };
        await WriteJsonAsync(identityPath, inconsistentIdentity);

        var manifestPath = Path.Combine(stage, UpdateProtocol.ProductManifestFileName);
        var productManifest = JsonSerializer.Deserialize<ProductFileManifest>(
            await File.ReadAllTextAsync(manifestPath, TestToken), UpdateProtocol.Json)
            ?? throw new InvalidDataException("Product manifest fixture is empty.");
        var updatedFiles = new List<ProductFileEntry>();
        foreach (var entry in productManifest.Files)
        {
            updatedFiles.Add(string.Equals(
                UpdatePathSafety.NormalizeRelativeFilePath(entry.Path),
                UpdateProtocol.BuildIdentityFileName,
                StringComparison.OrdinalIgnoreCase)
                ? await EntryAsync(stage, UpdateProtocol.BuildIdentityFileName)
                : entry);
        }
        var updatedProductManifest = productManifest with { Files = updatedFiles };
        await WriteJsonAsync(manifestPath, updatedProductManifest);
        var updatedProductHash = await UpdatePackageVerifier.HashFileAsync(manifestPath, TestToken);

        var markerPath = Path.Combine(stage, UpdateProtocol.InstallMarkerFileName);
        var marker = await ReadMarkerAsync(markerPath);
        await WriteJsonAsync(markerPath, marker with
        {
            Build = inconsistentIdentity,
            ProductManifestSha256 = updatedProductHash
        });
        var request = fixture.Request with
        {
            Manifest = fixture.Request.Manifest with
            {
                ProductManifestSha256 = updatedProductHash
            }
        };

        await Assert.ThrowsAsync<InvalidDataException>(
            () => new UpdateInstaller().ApplyAsync(request, TestToken));

        Assert.Equal(
            "OLD-APP",
            await File.ReadAllTextAsync(Path.Combine(installRoot, "app.exe"), TestToken));
        Assert.False(Directory.Exists(request.BackupRoot));
    }

    [Fact]
    public async Task Staged_marker_nested_channel_disagreement_fails_before_backup()
    {
        var fixture = await CreateFixtureAsync();
        var markerPath = Path.Combine(fixture.Request.StagingRoot, UpdateProtocol.InstallMarkerFileName);
        var marker = await ReadMarkerAsync(markerPath);
        await WriteJsonAsync(markerPath, marker with
        {
            Build = marker.Build with { Channel = "other" }
        });

        await Assert.ThrowsAsync<InvalidDataException>(
            () => new UpdateInstaller().ApplyAsync(fixture.Request, TestToken));

        Assert.Equal(
            "OLD-APP",
            await File.ReadAllTextAsync(Path.Combine(installRoot, "app.exe"), TestToken));
        Assert.False(Directory.Exists(fixture.Request.BackupRoot));
    }

    private static async Task<CanonicalHelperFixture> CreateCanonicalHelperRequestAsync(
        UpdateApplyRequest source)
    {
        var updaterRoot = UpdatePackageStager.GetUpdaterRoot();
        UpdatePackageStager.EnsureUpdaterRoot(updaterRoot);

        var stagingAttemptRoot = Path.Combine(
            updaterRoot,
            "staging",
            $"{source.Manifest.BuildNumber}-{Guid.NewGuid():N}");
        var stagingRoot = Path.Combine(stagingAttemptRoot, "payload");
        Directory.CreateDirectory(stagingRoot);
        foreach (var sourceFile in Directory.EnumerateFiles(
                     source.StagingRoot,
                     "*",
                     SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source.StagingRoot, sourceFile);
            var destination = Path.Combine(stagingRoot, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(sourceFile, destination, overwrite: true);
        }

        var transactionId = UpdateRequestStore.CreateBoundTransactionId(
            source.Manifest,
            source.InstallRoot,
            stagingRoot,
            managerHomeRoot: null);
        var transactionRoot = Path.Combine(
            updaterRoot,
            "transactions",
            transactionId);
        Directory.CreateDirectory(transactionRoot);

        var pendingPath = Path.Combine(
            updaterRoot,
            UpdateProtocol.PendingFileName);
        var request = source with
        {
            StagingRoot = stagingRoot,
            BackupRoot = Path.Combine(transactionRoot, "backup"),
            JournalPath = Path.Combine(transactionRoot, "journal.json"),
            PendingPath = pendingPath,
            HealthFile = Path.Combine(transactionRoot, "health.json"),
            HealthToken = new string('A', 64),
            CurrentProcessId = int.MaxValue,
            ManagerHomeRoot = null
        };
        var staged = new StagedUpdate(
            request.Manifest,
            stagingRoot,
            Path.Combine(stagingRoot, UpdateProtocol.ProductManifestFileName));
        // A client outside the test lease could have staged since the initial check.
        await using (var output = new FileStream(pendingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await JsonSerializer.SerializeAsync(output, staged, UpdateProtocol.Json, TestToken);

        return new CanonicalHelperFixture(
            request,
            Path.Combine(transactionRoot, "apply-request.json"));
    }

    private async Task<UpdateFixture> CreateFixtureAsync(
        string oldExecutable = "app.exe",
        string newExecutable = "app.exe",
        string? stagingRoot = null)
    {
        UpdatePackageStager.EnsureUpdaterRoot(UpdatePackageStager.GetUpdaterRoot());
        Directory.CreateDirectory(updaterTestRoot);
        Directory.CreateDirectory(installRoot);
        Directory.CreateDirectory(Path.Combine(installRoot, "Mods"));
        Directory.CreateDirectory(Path.Combine(installRoot, "Mods by Game", "nier-automata", "Downloads"));
        Directory.CreateDirectory(Path.Combine(installRoot, "State"));

        await File.WriteAllTextAsync(Path.Combine(installRoot, oldExecutable), "OLD-APP", TestToken);
        await File.WriteAllTextAsync(Path.Combine(installRoot, "stale.dll"), "STALE", TestToken);
        await File.WriteAllTextAsync(Path.Combine(installRoot, "Mods", "mine.mod"), "USER-MOD", TestToken);
        await File.WriteAllTextAsync(Path.Combine(installRoot, "Mods by Game", "nier-automata", "Downloads", "user.zip"), "USER-DOWNLOAD", TestToken);
        await File.WriteAllTextAsync(Path.Combine(installRoot, "State", "user.dat"), "USER-STATE", TestToken);
        await File.WriteAllTextAsync(Path.Combine(installRoot, "notes.txt"), "UNKNOWN", TestToken);
        var oldIdentity = new UpdateBuildIdentity(1, UpdateProtocol.Channel, "8.8.0",
            "sha-old-abcdef", 1, DateTimeOffset.UtcNow.AddMinutes(-5));
        await WriteJsonAsync(Path.Combine(installRoot, UpdateProtocol.BuildIdentityFileName), oldIdentity);

        var oldManifest = new ProductFileManifest(1,
        [
            await EntryAsync(installRoot, oldExecutable),
            await EntryAsync(installRoot, "stale.dll"),
            await EntryAsync(installRoot, UpdateProtocol.BuildIdentityFileName)
        ]);
        var oldManifestPath = Path.Combine(installRoot, UpdateProtocol.ProductManifestFileName);
        await WriteJsonAsync(oldManifestPath, oldManifest);
        var oldProductHash = await UpdatePackageVerifier.HashFileAsync(oldManifestPath, TestToken);
        var oldMarker = new ReleaseInstallMarker(1, UpdateProtocol.ProductId, UpdateProtocol.Channel,
            oldIdentity, oldExecutable, oldProductHash);
        await WriteJsonAsync(Path.Combine(installRoot, UpdateProtocol.InstallMarkerFileName), oldMarker);

        return await CreateStagedFixtureAsync(newExecutable, stagingRoot ?? Path.Combine(updaterTestRoot, "stage"), 2, "NEW-APP");
    }

    private async Task<UpdateFixture> CreateStagedFixtureAsync(
        string newExecutable, string stage, int build, string executableContents)
    {
        Directory.CreateDirectory(stage);
        await File.WriteAllTextAsync(Path.Combine(stage, newExecutable), executableContents, TestToken);
        await File.WriteAllTextAsync(Path.Combine(stage, "new.dll"), "NEW-LIB", TestToken);
        var newIdentity = new UpdateBuildIdentity(1, UpdateProtocol.Channel, "8.8.0",
            "sha-new-abcdef", build, DateTimeOffset.UtcNow);
        await WriteJsonAsync(Path.Combine(stage, UpdateProtocol.BuildIdentityFileName), newIdentity);
        var newManifest = new ProductFileManifest(1,
        [
            await EntryAsync(stage, newExecutable),
            await EntryAsync(stage, "new.dll"),
            await EntryAsync(stage, UpdateProtocol.BuildIdentityFileName)
        ]);
        var newManifestPath = Path.Combine(stage, UpdateProtocol.ProductManifestFileName);
        await WriteJsonAsync(newManifestPath, newManifest);
        var newProductHash = await UpdatePackageVerifier.HashFileAsync(newManifestPath, TestToken);

        var newMarker = new ReleaseInstallMarker(1, UpdateProtocol.ProductId, UpdateProtocol.Channel,
            newIdentity, newExecutable, newProductHash);
        await WriteJsonAsync(Path.Combine(stage, UpdateProtocol.InstallMarkerFileName), newMarker);

        var updateManifest = new UpdateManifest(
            1,
            UpdateProtocol.Channel,
            "8.8.0",
            newIdentity.SourceSha,
            newIdentity.BuildNumber,
            "update.zip",
            123,
            new string('A', 64),
            newProductHash,
            newExecutable,
            1,
            DateTimeOffset.UtcNow);

        var request = new UpdateApplyRequest(
            updateManifest,
            installRoot,
            stage,
            Path.Combine(updaterTestRoot, "backup"),
            Path.Combine(updaterTestRoot, "journal.json"),
            Path.Combine(updaterTestRoot, "pending.json"),
            Path.Combine(updaterTestRoot, "health.txt"),
            Guid.NewGuid().ToString("N"),
            Environment.ProcessId,
            []);

        return new UpdateFixture(request);
    }

    private async Task AssertOldInstallRestoredAsync()
    {
        Assert.Equal("OLD-APP", await File.ReadAllTextAsync(Path.Combine(installRoot, "app.exe"), TestToken));
        Assert.Equal("USER-MOD", await File.ReadAllTextAsync(Path.Combine(installRoot, "Mods", "mine.mod"), TestToken));
        Assert.Equal("USER-DOWNLOAD", await File.ReadAllTextAsync(Path.Combine(installRoot, "Mods by Game", "nier-automata", "Downloads", "user.zip"), TestToken));
        Assert.Equal("USER-STATE", await File.ReadAllTextAsync(Path.Combine(installRoot, "State", "user.dat"), TestToken));
        Assert.Equal("UNKNOWN", await File.ReadAllTextAsync(Path.Combine(installRoot, "notes.txt"), TestToken));
        var marker = await ReadMarkerAsync(Path.Combine(installRoot, UpdateProtocol.InstallMarkerFileName));
        Assert.Equal(1, marker.Build.BuildNumber);
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "MhwModManager.sln")))
                return current.FullName;
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root from integration-test output.");
    }

    private static async Task<ProductFileEntry> EntryAsync(string root, string relative)
    {
        var path = Path.Combine(root, relative);
        var info = new FileInfo(path);
        return new ProductFileEntry(
            relative.Replace('\\', '/'),
            info.Length,
            await UpdatePackageVerifier.HashFileAsync(path, TestToken));
    }

    private static Task WriteJsonAsync<T>(string path, T value) =>
        File.WriteAllTextAsync(path, JsonSerializer.Serialize(value, UpdateProtocol.Json), TestToken);

    private static async Task<ReleaseInstallMarker> ReadMarkerAsync(string path) =>
        JsonSerializer.Deserialize<ReleaseInstallMarker>(
            await File.ReadAllTextAsync(path, TestToken), UpdateProtocol.Json)
        ?? throw new InvalidDataException("Marker fixture is empty.");

    private static async Task<UpdateJournal> ReadJournalAsync(string path) =>
        JsonSerializer.Deserialize<UpdateJournal>(
            await File.ReadAllTextAsync(path, TestToken), UpdateProtocol.Json)
        ?? throw new InvalidDataException("Journal fixture is empty.");

    private sealed record CanonicalHelperFixture(
        UpdateApplyRequest Request,
        string RequestPath);

    private sealed record UpdateFixture(UpdateApplyRequest Request);

    private sealed class ScriptedReplaceBackend(
        int nativeErrorCode,
        Action<string, string> materializeFailure) : IAtomicReplaceBackend
    {
        public bool TryReplace(
            string replaced,
            string replacement,
            string? backup,
            out int errorCode)
        {
            materializeFailure(replaced, replacement);
            errorCode = nativeErrorCode;
            return false;
        }
    }

    private sealed class SelectiveReplaceBackend(
        Func<string, bool> shouldFail,
        int nativeErrorCode,
        Action<string, string> materializeFailure) : IAtomicReplaceBackend
    {
        public bool TryReplace(
            string replaced,
            string replacement,
            string? backup,
            out int errorCode)
        {
            if (shouldFail(replaced))
            {
                materializeFailure(replaced, replacement);
                errorCode = nativeErrorCode;
                return false;
            }

            File.Move(replacement, replaced, true);
            errorCode = 0;
            return true;
        }
    }

    private sealed class InjectedUpdateFailureException(string message) : Exception(message);
}
