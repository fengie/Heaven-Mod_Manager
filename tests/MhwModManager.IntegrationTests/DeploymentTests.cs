using MhwModManager.Core;
using MhwModManager.Storage;
using MhwModManager.Testing;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class DeploymentTests : IAsyncDisposable
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;
    private readonly string root = Path.Combine(Path.GetTempPath(), "mhwmm-v8-test-" + Guid.NewGuid().ToString("N"));
    public DeploymentTests() => Directory.CreateDirectory(root);
    private readonly FixtureDatabases databases = new();

    public ValueTask DisposeAsync() => databases.DeleteFixtureAsync(root);

    private async Task<(string game, ManagerDatabase db, HashingService hashing, BlobStore blobs)> CreateAsync(string name)
    {
        var game = Path.Combine(root, name, "game");
        var state = Path.Combine(root, name, "state");
        Directory.CreateDirectory(Path.Combine(game, "nativePC"));
        var db = await databases.CreateAsync(Path.Combine(state, "m.db"), TestToken);
        var hashing = new HashingService();
        var blobs = new BlobStore(Path.Combine(state, "blobs"), db);
        return (game, db, hashing, blobs);
    }

    private async Task<string> BlobAsync(BlobStore blobs, string name, string contents)
    {
        var file = Path.Combine(root, name + "-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(file, contents, TestToken);
        return await blobs.CaptureAsync(file, TestToken);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "after-directory-reservation")]
    [InlineData(false, "after-directory-intent")]
    [InlineData(true, "after-file-write")]
    [InlineData(false, "before-db-commit")]
    public async Task Undo_and_recovery_preserve_the_exact_directory_baseline(bool keepExisting, string? interruption)
    {
        var (game, db, hashing, blobs) = await CreateAsync("directory-ownership");
        if (keepExisting)
            Directory.CreateDirectory(Path.Combine(game, "nativePC", "existing", "empty"));
        else
            Directory.Delete(Path.Combine(game, "nativePC"));
        var baseline = Directory.GetDirectories(game, "*", SearchOption.AllDirectories).Order().ToArray();
        var hash = await BlobAsync(blobs, "directory-mod", "PAYLOAD");
        var plan = new DeploymentPlan("directory-test", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, @"nativePC\existing\empty\file.tex", null, hash, null, "m", null, null),
             new(2, ChangeKind.Add, @"nativePC\fresh\nested\new.tex", null, hash, null, "m", null, null)], [], []);
        var executor = new DeploymentExecutor(db, blobs, hashing, game, (phase, _) =>
        {
            if (phase == interruption) throw new SimulatedCrashException("directory ownership test");
        });
        if (interruption is null)
        {
            Assert.True((await executor.ApplyAsync(plan, "Apply", ct: TestToken)).Success);
            Assert.True((await executor.UndoLastAsync(TestToken)).Success);
        }
        else
        {
            await Assert.ThrowsAsync<SimulatedCrashException>(() => executor.ApplyAsync(plan, "Apply", ct: TestToken));
            await new DeploymentExecutor(db, blobs, hashing, game).RecoverIncompleteAsync(TestToken);
        }
        Assert.Empty(Directory.GetFiles(game, "*", SearchOption.AllDirectories));
        Assert.Equal(baseline, Directory.GetDirectories(game, "*", SearchOption.AllDirectories).Order().ToArray());
    }

    [Theory]
    [InlineData("after-directory-reservation")]
    [InlineData("before-directory-identity")]
    [InlineData("after-directory-intent")]
    public async Task Recovery_preserves_an_empty_replacement_at_the_reserved_scratch_name(string interruption)
    {
        var (game, db, hashing, blobs) = await CreateAsync("scratch-replacement");
        var hash = await BlobAsync(blobs, "scratch", "PAYLOAD");
        var plan = new DeploymentPlan("scratch", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, @"nativePC\new\file.tex", null, hash, null, "m", null, null)], [], []);
        var crashing = new DeploymentExecutor(db, blobs, hashing, game, (phase, _) =>
        {
            if (phase == interruption) throw new SimulatedCrashException("reserved scratch");
        });
        await Assert.ThrowsAsync<SimulatedCrashException>(() => crashing.ApplyAsync(plan, "Apply", ct: TestToken));

        string stage;
        await using (var connection = await db.OpenAsync(TestToken))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT stage_name FROM operation_created_directories";
            var name = Assert.IsType<string>(await command.ExecuteScalarAsync(TestToken));
            Assert.StartsWith(".mhw-deployment-directory-", name, StringComparison.Ordinal);
            stage = Path.Combine(game, "nativePC", name);
        }
        Assert.Equal(interruption != "after-directory-reservation", Directory.Exists(stage));
        if (Directory.Exists(stage)) Directory.Move(stage, Path.Combine(root, "original-stage"));
        Directory.CreateDirectory(stage);

        var restarted = new DeploymentExecutor(db, blobs, hashing, game);
        await restarted.RecoverIncompleteAsync(TestToken);
        await restarted.RecoverIncompleteAsync(TestToken);
        Assert.True(Directory.Exists(stage));
        Assert.Empty(Directory.GetFileSystemEntries(stage));
        Assert.False(Directory.Exists(Path.Combine(game, "nativePC", "new")));
    }

    [Fact]
    public async Task Undo_does_not_remove_a_replaced_directory_even_if_its_managed_file_still_matches()
    {
        var (game, db, hashing, blobs) = await CreateAsync("directory-replacement");
        const string target = @"nativePC\new\file.tex";
        var live = Path.Combine(game, target);
        var directory = Path.GetDirectoryName(live)!;
        var hash = await BlobAsync(blobs, "directory-swap", "PAYLOAD");
        var executor = new DeploymentExecutor(db, blobs, hashing, game);
        var plan = new DeploymentPlan("directory-swap", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, target, null, hash, null, "m", null, null)], [], []);
        Assert.True((await executor.ApplyAsync(plan, "Apply", ct: TestToken)).Success);
        var outside = Path.Combine(root, "renamed-original-directory");
        Directory.Move(directory, outside);
        Directory.CreateDirectory(directory);
        File.Copy(Path.Combine(outside, "file.tex"), live);
        Assert.True((await executor.UndoLastAsync(TestToken)).Success);
        Assert.True(Directory.Exists(directory));
        Assert.False(File.Exists(live));
        Assert.True(File.Exists(Path.Combine(outside, "file.tex")));
    }

    [Fact]
    public async Task Startup_finishes_directory_cleanup_after_committed_undo()
    {
        var (game, db, hashing, blobs) = await CreateAsync("committed-undo-directories");
        Directory.Delete(Path.Combine(game, "nativePC"));
        var hash = await BlobAsync(blobs, "undo-directory", "PAYLOAD");
        var plan = new DeploymentPlan("undo-directory", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, @"nativePC\nested\file.tex", null, hash, null, "m", null, null)], [], []);
        var executor = new DeploymentExecutor(db, blobs, hashing, game);
        Assert.True((await executor.ApplyAsync(plan, "Apply", ct: TestToken)).Success);

        var crashing = new DeploymentExecutor(db, blobs, hashing, game, (phase, _) =>
        {
            if (phase == "before-cleanup") throw new SimulatedCrashException("committed undo");
        });
        await Assert.ThrowsAsync<SimulatedCrashException>(() => crashing.UndoLastAsync(TestToken));
        Assert.True(Directory.Exists(Path.Combine(game, "nativePC", "nested")));
        Assert.Empty(Directory.GetFiles(game, "*", SearchOption.AllDirectories));
        await executor.RecoverIncompleteAsync(TestToken);
        Assert.Empty(Directory.GetFileSystemEntries(game));
    }

    [Fact]
    public async Task ARecoveryExpectingAnAbsentFileLeavesANewUnmanagedFileUntouched()
    {
        var (game, db, hashing, blobs) = await CreateAsync("expected-absence");
        var file = Path.Combine(game, "nativePC", "same.tex");
        var hash = await BlobAsync(blobs, "mod", "MOD");
        await File.WriteAllTextAsync(file, "new user file", TestToken);
        var change = new DeploymentChange(1, ChangeKind.Add, @"nativePC\same.tex", null, hash,
            null, "mod", null, null) { RequireAbsent = true };
        var plan = new DeploymentPlan("restore", DateTimeOffset.UtcNow, [change], [], []);
        var executor = new DeploymentExecutor(db, blobs, hashing, game);
        await Assert.ThrowsAsync<IOException>(() => executor.ApplyAsync(plan, "Restore after safe mode", ct: TestToken));
        Assert.Equal("new user file", await File.ReadAllTextAsync(file, TestToken));
        Assert.Empty((await new PlannerSnapshotRepository(db).LoadAsync(TestToken)).CurrentManifest);
    }

    [Fact]
    public async Task First_takeover_restore_and_undo_preserve_ownership_semantics()
    {
        var (game, db, hashing, blobs) = await CreateAsync("ownership");
        var live = Path.Combine(game, "nativePC", "same.tex");
        await File.WriteAllTextAsync(live, "ORIGINAL", TestToken);
        var modHash = await BlobAsync(blobs, "mod", "MOD");
        var executor = new DeploymentExecutor(db, blobs, hashing, game);

        var add = new DeploymentPlan("add", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, @"nativePC\same.tex", null, modHash, null, "m", null, null)], [], []);
        var result = await executor.ApplyAsync(add, "take over", ct: TestToken);
        Assert.True(result.Success);
        Assert.Equal("MOD", await File.ReadAllTextAsync(live, TestToken));
        var snap = await new PlannerSnapshotRepository(db).LoadAsync(TestToken);
        Assert.Contains(@"nativePC\same.tex", snap.Originals.Keys);
        var original = snap.Originals[@"nativePC\same.tex"];

        var remove = new DeploymentPlan("restore", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.RestoreOriginal, @"nativePC\same.tex", modHash, original, "m", null, modHash, null)], [], []);
        var r2 = await executor.ApplyAsync(remove, "restore original", ct: TestToken);
        Assert.True(r2.Success);
        Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(live, TestToken));
        snap = await new PlannerSnapshotRepository(db).LoadAsync(TestToken);
        Assert.DoesNotContain(@"nativePC\same.tex", snap.Originals.Keys); // ownership released
        Assert.DoesNotContain(@"nativePC\same.tex", snap.CurrentManifest.Keys);

        var undo = await executor.UndoLastAsync(TestToken);
        Assert.True(undo.Success);
        Assert.Equal("MOD", await File.ReadAllTextAsync(live, TestToken));
        snap = await new PlannerSnapshotRepository(db).LoadAsync(TestToken);
        Assert.Contains(@"nativePC\same.tex", snap.Originals.Keys); // baseline re-registered
        Assert.Equal("m", snap.CurrentManifest[@"nativePC\same.tex"].ProviderModId);
    }

    [Fact]
    public async Task Startup_recovery_handles_crash_after_bytes_change_before_status_update()
    {
        var (game, db, hashing, blobs) = await CreateAsync("crash-after-write");
        var live = Path.Combine(game, "nativePC", "x.tex");
        await File.WriteAllTextAsync(live, "ORIGINAL", TestToken);
        var modHash = await BlobAsync(blobs, "crash-mod", "MOD");
        var plan = new DeploymentPlan("crash-op", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, @"nativePC\x.tex", null, modHash, null, "m", null, null)], [], []);

        var crashing = new DeploymentExecutor(db, blobs, hashing, game, (stage, seq) =>
        {
            if (stage == "after-file-write" && seq == 1) throw new SimulatedCrashException("boom");
        });
        await Assert.ThrowsAsync<SimulatedCrashException>(() => crashing.ApplyAsync(plan, "crash fixture", ct: TestToken));
        Assert.Equal("MOD", await File.ReadAllTextAsync(live, TestToken));

        var recovered = new DeploymentExecutor(db, blobs, hashing, game);
        await recovered.RecoverIncompleteAsync(TestToken);
        Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(live, TestToken));
        var snap = await new PlannerSnapshotRepository(db).LoadAsync(TestToken);
        Assert.DoesNotContain(@"nativePC\x.tex", snap.CurrentManifest.Keys);
        Assert.DoesNotContain(@"nativePC\x.tex", snap.Originals.Keys);
    }


    [Theory]
    [InlineData("after-file-write", 1)]
    [InlineData("before-db-commit", 0)]
    public async Task Interrupted_replacement_preserves_the_committed_winner_manifest(string phase, int sequence)
    {
        var (game, db, hashing, blobs) = await CreateAsync("preserve-winner-manifest");
        const string target = @"nativePC\winner.tex";
        var live = Path.Combine(game, target);
        var previous = await BlobAsync(blobs, "prior-provider", "PREVIOUS");
        var replacement = await BlobAsync(blobs, "next-provider", "NEXT");
        var executor = new DeploymentExecutor(db, blobs, hashing, game);
        var original = new DeploymentPlan("recorded-winner", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, target, null, previous, null, "prior-provider", null, "recorded-rule")], [], []);
        Assert.True((await executor.ApplyAsync(original, "record previous winner", ct: TestToken)).Success);
        var snapshots = new PlannerSnapshotRepository(db);
        var baseline = (await snapshots.LoadAsync(TestToken)).CurrentManifest[target];
        Assert.Equal("recorded-rule", baseline.RuleId);

        var change = new DeploymentPlan("interrupted-replacement", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Replace, target, previous, replacement, "prior-provider", "next-provider", previous, "new-rule")], [], []);
        var interrupted = new DeploymentExecutor(db, blobs, hashing, game, (stage, seq) =>
        {
            if (stage == phase && seq == sequence) throw new SimulatedCrashException("fixture interruption");
        });
        await Assert.ThrowsAsync<SimulatedCrashException>(() => interrupted.ApplyAsync(change, "replace winner", ct: TestToken));
        Assert.Equal("NEXT", await File.ReadAllTextAsync(live, TestToken));

        await new DeploymentExecutor(db, blobs, hashing, game).RecoverIncompleteAsync(TestToken);

        Assert.Equal("PREVIOUS", await File.ReadAllTextAsync(live, TestToken));
        Assert.Equal(baseline, (await snapshots.LoadAsync(TestToken)).CurrentManifest[target]);

        Assert.True((await executor.ApplyAsync(change with { Id = "committed-replacement" }, "replace winner", ct: TestToken)).Success);
        Assert.Equal("new-rule", (await snapshots.LoadAsync(TestToken)).CurrentManifest[target].RuleId);
        Assert.True((await executor.UndoLastAsync(TestToken)).Success);
        Assert.Equal("PREVIOUS", await File.ReadAllTextAsync(live, TestToken));
        var undone = (await snapshots.LoadAsync(TestToken)).CurrentManifest[target];
        Assert.Equal(baseline.RuleId, undone.RuleId);
        Assert.Equal(baseline.ProviderModId, undone.ProviderModId);
        Assert.Equal(baseline.BlobSha256, undone.BlobSha256);
    }

    [Fact]
    public async Task Startup_recovery_handles_crash_after_journal_before_any_write()
    {
        var (game, db, hashing, blobs) = await CreateAsync("crash-before-write");
        var live = Path.Combine(game, "nativePC", "x.tex");
        await File.WriteAllTextAsync(live, "ORIGINAL", TestToken);
        var modHash = await BlobAsync(blobs, "before-mod", "MOD");
        var plan = new DeploymentPlan("before-op", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, @"nativePC\x.tex", null, modHash, null, "m", null, null)], [], []);

        var crashing = new DeploymentExecutor(db, blobs, hashing, game, (stage, _) =>
        {
            if (stage == "after-journal") throw new SimulatedCrashException("boom");
        });
        await Assert.ThrowsAsync<SimulatedCrashException>(() => crashing.ApplyAsync(plan, "crash fixture", ct: TestToken));
        Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(live, TestToken));

        var recovered = new DeploymentExecutor(db, blobs, hashing, game);
        await recovered.RecoverIncompleteAsync(TestToken);
        Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(live, TestToken));
        var snap = await new PlannerSnapshotRepository(db).LoadAsync(TestToken);
        Assert.DoesNotContain(@"nativePC\x.tex", snap.Originals.Keys);
    }

    [Fact]
    public async Task Recovery_refuses_to_destroy_external_change()
    {
        var (game, db, hashing, blobs) = await CreateAsync("external-change");
        var live = Path.Combine(game, "nativePC", "x.tex");
        await File.WriteAllTextAsync(live, "ORIGINAL", TestToken);
        var modHash = await BlobAsync(blobs, "external-mod", "MOD");
        var plan = new DeploymentPlan("external-op", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, @"nativePC\x.tex", null, modHash, null, "m", null, null)], [], []);

        var crashing = new DeploymentExecutor(db, blobs, hashing, game, (stage, seq) =>
        {
            if (stage == "after-file-write" && seq == 1) throw new SimulatedCrashException("boom");
        });
        await Assert.ThrowsAsync<SimulatedCrashException>(() => crashing.ApplyAsync(plan, "crash fixture", ct: TestToken));
        await File.WriteAllTextAsync(live, "USER-EDIT-AFTER-CRASH", TestToken);

        var recovered = new DeploymentExecutor(db, blobs, hashing, game);
        var ex = await Assert.ThrowsAsync<IOException>(() => recovered.RecoverIncompleteAsync(TestToken));
        Assert.Contains("matches neither", ex.Message);
        var inner = Assert.IsType<IOException>(ex.InnerException);
        Assert.Contains("changed externally", inner.Message);
        Assert.Equal("USER-EDIT-AFTER-CRASH", await File.ReadAllTextAsync(live, TestToken));
    }

    [Fact]
    public async Task Empty_directory_pruning_never_deletes_nativepc_or_game_root()
    {
        var (game, db, hashing, blobs) = await CreateAsync("prune");
        var modHash = await BlobAsync(blobs, "prune-mod", "MOD");
        var executor = new DeploymentExecutor(db, blobs, hashing, game);
        var path = @"nativePC\nested\deeper\x.tex";
        var second = @"nativePC\nested\deeper\y.tex";
        var add = new DeploymentPlan("p-add", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, path, null, modHash, null, "m", null, null),
             new(2, ChangeKind.Add, second, null, modHash, null, "m", null, null)], [], []);
        Assert.True((await executor.ApplyAsync(add, "add", ct: TestToken)).Success);
        var remove = new DeploymentPlan("p-remove", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Remove, path, modHash, null, "m", null, modHash, null)], [], []);
        Assert.True((await executor.ApplyAsync(remove, "remove", ct: TestToken)).Success);
        Assert.True(File.Exists(Path.Combine(game, second)));
        var removeLast = new DeploymentPlan("p-remove-last", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Remove, second, modHash, null, "m", null, modHash, null)], [], []);
        Assert.True((await executor.ApplyAsync(removeLast, "remove last", ct: TestToken)).Success);
        Assert.True(Directory.Exists(game));
        Assert.True(Directory.Exists(Path.Combine(game, "nativePC")));
        Assert.False(Directory.Exists(Path.Combine(game, "nativePC", "nested")));
        Assert.True((await executor.UndoLastAsync(TestToken)).Success);
        Assert.True(File.Exists(Path.Combine(game, second)));
    }

    [Fact]
    public async Task Concurrent_recovery_cannot_let_older_executor_commit_stale_manifest()
    {
        var (game, db, hashing, blobs) = await CreateAsync("concurrent-recovery");
        var live = Path.Combine(game, "nativePC", "race.tex");
        var hashA = await BlobAsync(blobs, "race-a", "A");
        var hashB = await BlobAsync(blobs, "race-b", "B");
        const string path = @"nativePC\race.tex";

        using var aWroteLiveBytes = new ManualResetEventSlim(false);
        using var releaseA = new ManualResetEventSlim(false);
        var executorA = new DeploymentExecutor(db, blobs, hashing, game, (stage, sequence) =>
        {
            if (stage != "after-file-write" || sequence != 1) return;
            aWroteLiveBytes.Set();
            if (!releaseA.Wait(TimeSpan.FromSeconds(20), TestToken))
                throw new TimeoutException("Timed out waiting to resume the first deployment.");
        });
        var planA = new DeploymentPlan("race-a", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, path, null, hashA, null, "a", null, null)], [], []);
        var planB = new DeploymentPlan("race-b", DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, path, null, hashB, null, "b", null, null)], [], []);

        var taskA = executorA.ApplyAsync(planA, "first concurrent deployment", ct: TestToken);
        Assert.True(aWroteLiveBytes.Wait(TimeSpan.FromSeconds(20), TestToken), "First deployment never reached the post-write fault seam.");

        OperationResult resultB;
        try
        {
            var executorB = new DeploymentExecutor(db, blobs, hashing, game);
            var taskB = executorB.ApplyAsync(planB, "second concurrent deployment", ct: TestToken);
            await Task.Delay(150, TestToken);
            Assert.False(taskB.IsCompleted, "A second executor must wait for the active deployment lease.");
            releaseA.Set();
            resultB = await taskB;
        }
        finally
        {
            releaseA.Set();
        }

        var resultA = await taskA;
        Assert.True(resultA.Success);
        Assert.True(resultB.Success);

        var snapshot = await new PlannerSnapshotRepository(db).LoadAsync(TestToken);
        var manifest = snapshot.CurrentManifest[path];
        var liveHash = (await hashing.HashFileAsync(live, true, TestToken)).Sha256;
        Assert.True(
            StringComparer.OrdinalIgnoreCase.Equals(liveHash, manifest.ExpectedLiveSha256),
            $"Live bytes {liveHash} disagree with committed manifest {manifest.ExpectedLiveSha256} from provider {manifest.ProviderModId}.");
        Assert.Equal("b", manifest.ProviderModId);
    }


    [Fact]
    public async Task External_edit_of_an_untouched_owned_file_blocks_unrelated_deployment()
    {
        var (game, db, hashing, blobs) = await CreateAsync("external-owned-drift");
        var executor = new DeploymentExecutor(db, blobs, hashing, game);
        const string ownedPath = @"nativePC\owned.tex";
        const string otherPath = @"nativePC\other.tex";
        var ownedLive = Path.Combine(game, "nativePC", "owned.tex");
        var otherLive = Path.Combine(game, "nativePC", "other.tex");
        var owned = await BlobAsync(blobs, "owned", "MANAGED");
        var other = await BlobAsync(blobs, "other", "OTHER");

        var initial = new DeploymentPlan("owned-first-" + Guid.NewGuid().ToString("N"),
            DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, ownedPath, null, owned, null, "mod-a", null, null)],
            [], []);
        Assert.True((await executor.ApplyAsync(initial, "initial managed file", ct: TestToken)).Success);
        Assert.Equal("MANAGED", await File.ReadAllTextAsync(ownedLive, TestToken));
        var originalTimestamp = File.GetLastWriteTimeUtc(ownedLive);
        await File.WriteAllTextAsync(ownedLive, "OUTSIDE", TestToken); // same length
        File.SetLastWriteTimeUtc(ownedLive, originalTimestamp); // timestamp spoof

        var second = new DeploymentPlan("unrelated-second-" + Guid.NewGuid().ToString("N"),
            DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, otherPath, null, other, null, "mod-b", null, null)],
            [], []);
        var result = await executor.ApplyAsync(second, "unrelated update", ct: TestToken);

        Assert.False(result.Success);
        Assert.Equal(0, result.FilesChanged);
        Assert.Equal("OUTSIDE", await File.ReadAllTextAsync(ownedLive, TestToken));
        Assert.False(File.Exists(otherLive));
        var manifest = (await new PlannerSnapshotRepository(db).LoadAsync(TestToken)).CurrentManifest;
        Assert.Single(manifest);
        Assert.Contains(ownedPath, manifest.Keys);
    }

    [Fact]
    public async Task Missing_expected_live_hash_cannot_overwrite_an_externally_changed_known_before_image()
    {
        var (game, db, hashing, blobs) = await CreateAsync("missing-live-hash");
        var executor = new DeploymentExecutor(db, blobs, hashing, game);
        const string path = @"nativePC\managed.tex";
        var live = Path.Combine(game, "nativePC", "managed.tex");
        var before = await BlobAsync(blobs, "before", "MANAGED");
        var after = await BlobAsync(blobs, "after", "NEW-MOD");

        var add = new DeploymentPlan("known-before-" + Guid.NewGuid().ToString("N"),
            DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, path, null, before, null, "mod-a", null, null)],
            [], []);
        Assert.True((await executor.ApplyAsync(add, "take ownership", ct: TestToken)).Success);
        await File.WriteAllTextAsync(live, "OUTSIDE", TestToken);

        // Simulate an older/restored plan whose before image is known but the
        // explicit ExpectedLiveSha256 field is missing.
        var replace = new DeploymentPlan("missing-expected-" + Guid.NewGuid().ToString("N"),
            DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Replace, path, before, after, "mod-a", "mod-b", null, null)],
            [], []);
        var result = await executor.ApplyAsync(replace, "stale known-before", ct: TestToken);

        Assert.False(result.Success);
        Assert.Equal(0, result.FilesChanged);
        Assert.Equal("OUTSIDE", await File.ReadAllTextAsync(live, TestToken));
        var manifest = (await new PlannerSnapshotRepository(db).LoadAsync(TestToken)).CurrentManifest;
        Assert.Equal("mod-a", manifest[path].ProviderModId);
    }

    [Fact]
    public async Task Unmodified_owned_files_allow_independent_additions()
    {
        var (game, db, hashing, blobs) = await CreateAsync("owned-no-drift");
        var executor = new DeploymentExecutor(db, blobs, hashing, game);
        var first = await BlobAsync(blobs, "first", "MANAGED");
        var second = await BlobAsync(blobs, "second", "SECOND");
        var p1 = new DeploymentPlan("first-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, @"nativePC\a.tex", null, first, null, "a", null, null)], [], []);
        var p2 = new DeploymentPlan("second-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow,
            [new(1, ChangeKind.Add, @"nativePC\b.tex", null, second, null, "b", null, null)], [], []);
        Assert.True((await executor.ApplyAsync(p1, "first", ct: TestToken)).Success);
        Assert.True((await executor.ApplyAsync(p2, "second", ct: TestToken)).Success);
        var state = (await new PlannerSnapshotRepository(db).LoadAsync(TestToken)).CurrentManifest;
        Assert.Equal(2, state.Count);
        Assert.Equal("SECOND", await File.ReadAllTextAsync(
            Path.Combine(game, "nativePC", "b.tex"), TestToken));
    }

    [Fact]
    public void Archive_path_normalization_rejects_traversal() =>
        Assert.Throws<ArgumentException>(() => PathRules.Normalize(@"nativePC\..\evil.dll"));
}
