using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;
using MhwModManager.Testing;

namespace MhwModManager.AutomationTests;

public sealed class AutomationServiceTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions TestJsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string root=Path.Combine(Path.GetTempPath(),"MhwAutomationTests-"+Guid.NewGuid().ToString("N"));
    private readonly FixtureDatabases databases = new();
    public AutomationServiceTests()=>Directory.CreateDirectory(root);

    [Fact]
    public async Task SaveSnapshotCopiesExplicitSaveAndState()
    {
        var db=await CreateDbAsync("backup.db");
        var save=Path.Combine(root,"SAVEDATA1000");await File.WriteAllTextAsync(save,"save",TestContext.Current.CancellationToken);
        var old=Environment.GetEnvironmentVariable("MHW_SAVE_PATH");
        var generic=Environment.GetEnvironmentVariable("MOD_MANAGER_SAVE_PATH");
        try
        {
            Environment.SetEnvironmentVariable("MHW_SAVE_PATH",save);
            Environment.SetEnvironmentVariable("MOD_MANAGER_SAVE_PATH",null);
            Assert.Null(SaveBackupService.FindSaveFile(GameProfile.Generic("other","Other",Path.Combine(root,"other"),"game.exe","mods")));
            var result=await new SaveBackupService(db,Path.Combine(root,"state"),GameProfile.MonsterHunterWorld(Path.Combine(root,"game"))).CreateAsync("test",TestContext.Current.CancellationToken);
            Assert.True(result.Success);Assert.Equal(1,result.FilesCopied);Assert.True(File.Exists(Path.Combine(result.SnapshotRoot,"snapshot.json")));
        }
        finally{Environment.SetEnvironmentVariable("MHW_SAVE_PATH",old); Environment.SetEnvironmentVariable("MOD_MANAGER_SAVE_PATH",generic);}
    }

    [Fact]
    public async Task SaveSnapshotStableCopyRetriesAfterConcurrentMutation()
    {
        var source=Path.Combine(root,"stable-source.bin");
        var destination=Path.Combine(root,"stable-copy.bin");
        await File.WriteAllTextAsync(source,"version-one",TestContext.Current.CancellationToken);
        var mutationCount=0;

        await SaveBackupService.CopyStableFileAsync(
            source,
            destination,
            TestContext.Current.CancellationToken,
            async (attempt,ct) =>
            {
                if(attempt!=1)return;
                mutationCount++;
                await File.WriteAllTextAsync(source,"version-two",ct);
                File.SetLastWriteTimeUtc(source,DateTime.UtcNow.AddSeconds(1));
            });

        Assert.Equal(1,mutationCount);
        Assert.Equal("version-two",await File.ReadAllTextAsync(destination,TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SaveSnapshotStableCopyRejectsSameLengthSameTimestampMutation()
    {
        var source=Path.Combine(root,"unstable-source.bin");
        var destination=Path.Combine(root,"unstable-copy.bin");
        var baseline=new string('A',4096);
        await File.WriteAllTextAsync(source,baseline,TestContext.Current.CancellationToken);
        var fixedTimestamp=DateTime.UtcNow.AddMinutes(-5);
        File.SetLastWriteTimeUtc(source,fixedTimestamp);
        var mutationCount=0;

        await Assert.ThrowsAsync<IOException>(() => SaveBackupService.CopyStableFileAsync(
            source,
            destination,
            TestContext.Current.CancellationToken,
            async (attempt,ct) =>
            {
                mutationCount++;
                var replacement=new string((char)('B'+attempt),baseline.Length);
                await File.WriteAllTextAsync(source,replacement,ct);
                File.SetLastWriteTimeUtc(source,fixedTimestamp);
            }));

        Assert.Equal(3,mutationCount);
        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.EnumerateFiles(root,"unstable-copy.bin.partial-*"));
    }

    [Fact]
    public async Task SaveSnapshotCancellationDoesNotRecordSuccess()
    {
        var db=await CreateDbAsync("backup-cancel.db");
        var save=Path.Combine(root,"SAVEDATA1000-cancel");
        await File.WriteAllTextAsync(save,"save",TestContext.Current.CancellationToken);
        var old=Environment.GetEnvironmentVariable("MHW_SAVE_PATH");
        try
        {
            Environment.SetEnvironmentVariable("MHW_SAVE_PATH",save);
            var service=new SaveBackupService(db,Path.Combine(root,"cancel-state"),GameProfile.MonsterHunterWorld(Path.Combine(root,"game")));
            using var cts=new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CreateAsync("cancelled",cts.Token));

            await using var c=await db.OpenAsync(TestContext.Current.CancellationToken);
            await using var cmd=c.CreateCommand();
            cmd.CommandText="SELECT COUNT(*) FROM save_snapshots";
            Assert.Equal(0L,(long)(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
            if(Directory.Exists(service.SnapshotRoot))
                Assert.Empty(Directory.EnumerateDirectories(service.SnapshotRoot));
        }
        finally{Environment.SetEnvironmentVariable("MHW_SAVE_PATH",old);}
    }

    [Fact]
    public async Task SaveSnapshotPruneKeepsDatabaseIndexAlignedWithPayloads()
    {
        var db=await CreateDbAsync("backup-prune.db");
        var stateRoot=Path.Combine(root,"backup-prune-state");
        var game=GameProfile.Generic("backup-prune","Backup Prune",Path.Combine(root,"backup-prune-game"),"game.exe","");
        var service=new SaveBackupService(db,stateRoot,game);
        Directory.CreateDirectory(service.SnapshotRoot);
        var seeded=new List<(string Id,string Root)>();
        var start=DateTimeOffset.UtcNow.AddHours(-3);
        for(var i=0;i<30;i++)
        {
            var created=start.AddMinutes(i);
            var id=created.ToString("yyyyMMdd-HHmmss-fff",System.Globalization.CultureInfo.InvariantCulture);
            var snapshotRoot=Path.Combine(service.SnapshotRoot,id);
            Directory.CreateDirectory(snapshotRoot);
            await File.WriteAllTextAsync(Path.Combine(snapshotRoot,"snapshot.json"),"{}",TestContext.Current.CancellationToken);
            await InsertSaveSnapshotAsync(db,id,created,snapshotRoot,TestContext.Current.CancellationToken);
            seeded.Add((id,snapshotRoot));
        }

        var staleCreated=DateTimeOffset.UtcNow.AddMinutes(-1);
        var staleId=staleCreated.ToString("yyyyMMdd-HHmmss-fff",System.Globalization.CultureInfo.InvariantCulture);
        var staleRoot=Path.Combine(service.SnapshotRoot,staleId);
        await InsertSaveSnapshotAsync(db,staleId,staleCreated,staleRoot,TestContext.Current.CancellationToken);

        var result=await service.CreateAsync("prune-integrity",TestContext.Current.CancellationToken);
        Assert.True(result.Success);

        var indexed=new List<(string Id,string Root)>();
        await using(var c=await db.OpenAsync(TestContext.Current.CancellationToken))
        {
            await using var cmd=c.CreateCommand();
            cmd.CommandText="SELECT id,root_path FROM save_snapshots ORDER BY created_at DESC,id DESC";
            await using var reader=await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while(await reader.ReadAsync(TestContext.Current.CancellationToken))
                indexed.Add((reader.GetString(0),reader.GetString(1)));
        }

        Assert.Equal(30,indexed.Count);
        Assert.DoesNotContain(indexed,x=>x.Id==staleId);
        Assert.DoesNotContain(indexed,x=>x.Id==seeded[0].Id);
        Assert.False(Directory.Exists(seeded[0].Root));
        Assert.All(indexed,x=>Assert.True(Directory.Exists(x.Root),$"Indexed snapshot payload is missing: {x.Root}"));
    }

    [Fact]
    public async Task SaveSnapshotPruneRemovesUnindexedOrphanDirectory()
    {
        var db=await CreateDbAsync("backup-prune-orphan.db");
        var stateRoot=Path.Combine(root,"backup-prune-orphan-state");
        var game=GameProfile.Generic("backup-prune-orphan","Backup Prune Orphan",Path.Combine(root,"backup-prune-orphan-game"),"game.exe","");
        var service=new SaveBackupService(db,stateRoot,game);
        Directory.CreateDirectory(service.SnapshotRoot);
        var orphan=Path.Combine(service.SnapshotRoot,"orphan");
        Directory.CreateDirectory(orphan);
        await File.WriteAllTextAsync(Path.Combine(orphan,"partial.bin"),"partial",TestContext.Current.CancellationToken);

        await service.PruneAsync(30,TestContext.Current.CancellationToken);

        Assert.False(Directory.Exists(orphan));
    }

    [Fact]
    public async Task SaveSnapshotPruneOrphanCleanupFailureDoesNotAbortPruning()
    {
        if(!OperatingSystem.IsWindows()) return;
        var db=await CreateDbAsync("backup-prune-orphan-retry.db");
        var stateRoot=Path.Combine(root,"backup-prune-orphan-retry-state");
        var game=GameProfile.Generic("backup-prune-orphan-retry","Backup Prune Orphan Retry",Path.Combine(root,"backup-prune-orphan-retry-game"),"game.exe","");
        var service=new SaveBackupService(db,stateRoot,game);
        Directory.CreateDirectory(service.SnapshotRoot);
        var external=Path.Combine(root,"backup-prune-orphan-retry-external");
        Directory.CreateDirectory(external);
        var sentinel=Path.Combine(external,"sentinel.txt");
        await File.WriteAllTextAsync(sentinel,"preserve",TestContext.Current.CancellationToken);
        var orphan=Path.Combine(service.SnapshotRoot,"orphan-link");
        CreateDirectoryJunction(orphan,external);

        await service.PruneAsync(
            30,
            TestContext.Current.CancellationToken,
            _=>throw new IOException("simulated orphan unlink failure"));

        Assert.True(Directory.Exists(orphan));
        Assert.True(File.Exists(sentinel));
    }

    [Fact]
    public async Task SaveSnapshotPruneUnlinksUnindexedOrphanReparsePointWithoutTraversingTarget()
    {
        if(!OperatingSystem.IsWindows()) return;
        var db=await CreateDbAsync("backup-prune-orphan-reparse.db");
        var stateRoot=Path.Combine(root,"backup-prune-orphan-reparse-state");
        var game=GameProfile.Generic("backup-prune-orphan-reparse","Backup Prune Orphan Reparse",Path.Combine(root,"backup-prune-orphan-reparse-game"),"game.exe","");
        var service=new SaveBackupService(db,stateRoot,game);
        Directory.CreateDirectory(service.SnapshotRoot);
        var external=Path.Combine(root,"backup-prune-orphan-reparse-external");
        Directory.CreateDirectory(external);
        var sentinel=Path.Combine(external,"sentinel.txt");
        await File.WriteAllTextAsync(sentinel,"preserve",TestContext.Current.CancellationToken);
        var orphan=Path.Combine(service.SnapshotRoot,"orphan-link");
        CreateDirectoryJunction(orphan,external);

        await service.PruneAsync(30,TestContext.Current.CancellationToken);

        Assert.False(Directory.Exists(orphan));
        Assert.True(Directory.Exists(external));
        Assert.Equal("preserve",await File.ReadAllTextAsync(sentinel,TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SaveSnapshotPruneNeverDeletesDatabasePathsOutsideSnapshotRoot()
    {
        var db=await CreateDbAsync("backup-prune-containment.db");
        var stateRoot=Path.Combine(root,"backup-prune-containment-state");
        var game=GameProfile.Generic("backup-prune-containment","Backup Prune Containment",Path.Combine(root,"backup-prune-containment-game"),"game.exe","");
        var service=new SaveBackupService(db,stateRoot,game);
        var outside=Path.Combine(root,"outside-snapshot-root");
        Directory.CreateDirectory(outside);
        var sentinel=Path.Combine(outside,"sentinel.txt");
        await File.WriteAllTextAsync(sentinel,"keep",TestContext.Current.CancellationToken);
        var created=DateTimeOffset.UtcNow.AddDays(-1);
        var id=created.ToString("yyyyMMdd-HHmmss-fff",System.Globalization.CultureInfo.InvariantCulture);
        await InsertSaveSnapshotAsync(db,id,created,outside,TestContext.Current.CancellationToken);

        var result=await service.CreateAsync("containment",TestContext.Current.CancellationToken);
        Assert.True(result.Success);
        Assert.True(Directory.Exists(outside));
        Assert.True(File.Exists(sentinel));

        await using var c=await db.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd=c.CreateCommand();
        cmd.CommandText="SELECT COUNT(*) FROM save_snapshots WHERE id=$i";
        cmd.Parameters.AddWithValue("$i",id);
        Assert.Equal(0L,(long)(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
    }

    [Fact]
    public async Task SaveSnapshotPruneUnlinksReparsePointWithoutTraversingTarget()
    {
        if(!OperatingSystem.IsWindows()) return;
        var db=await CreateDbAsync("backup-prune-reparse.db");
        var stateRoot=Path.Combine(root,"backup-prune-reparse-state");
        var game=GameProfile.Generic("backup-prune-reparse","Backup Prune Reparse",Path.Combine(root,"backup-prune-reparse-game"),"game.exe","");
        var service=new SaveBackupService(db,stateRoot,game);
        Directory.CreateDirectory(service.SnapshotRoot);
        var external=Path.Combine(root,"backup-prune-reparse-external");
        Directory.CreateDirectory(external);
        var sentinel=Path.Combine(external,"sentinel.txt");
        await File.WriteAllTextAsync(sentinel,"preserve",TestContext.Current.CancellationToken);
        var id="20000101-000000-000";
        var linkedRoot=Path.Combine(service.SnapshotRoot,id);
        CreateDirectoryJunction(linkedRoot,external);
        await InsertSaveSnapshotAsync(db,id,DateTimeOffset.UtcNow.AddDays(-1),linkedRoot,TestContext.Current.CancellationToken);

        Assert.True((await service.CreateAsync("reparse-prune",TestContext.Current.CancellationToken)).Success);

        Assert.False(Directory.Exists(linkedRoot));
        Assert.True(Directory.Exists(external));
        Assert.Equal("preserve",await File.ReadAllTextAsync(sentinel,TestContext.Current.CancellationToken));
        await using var c=await db.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd=c.CreateCommand();
        cmd.CommandText="SELECT COUNT(*) FROM save_snapshots WHERE id=$i";
        cmd.Parameters.AddWithValue("$i",id);
        Assert.Equal(0L,(long)(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
    }

    [Fact]
    public async Task SaveSnapshotPruneRetainsReparsePointIndexWhenUnlinkFails()
    {
        if(!OperatingSystem.IsWindows()) return;
        var db=await CreateDbAsync("backup-prune-reparse-retry.db");
        var stateRoot=Path.Combine(root,"backup-prune-reparse-retry-state");
        var game=GameProfile.Generic("backup-prune-reparse-retry","Backup Prune Reparse Retry",Path.Combine(root,"backup-prune-reparse-retry-game"),"game.exe","");
        var service=new SaveBackupService(db,stateRoot,game);
        Directory.CreateDirectory(service.SnapshotRoot);
        var external=Path.Combine(root,"backup-prune-reparse-retry-external");
        Directory.CreateDirectory(external);
        var sentinel=Path.Combine(external,"sentinel.txt");
        await File.WriteAllTextAsync(sentinel,"preserve",TestContext.Current.CancellationToken);
        var id="20000101-000000-001";
        var linkedRoot=Path.Combine(service.SnapshotRoot,id);
        CreateDirectoryJunction(linkedRoot,external);
        await InsertSaveSnapshotAsync(db,id,DateTimeOffset.UtcNow.AddDays(-1),linkedRoot,TestContext.Current.CancellationToken);

        await service.PruneAsync(
            0,
            TestContext.Current.CancellationToken,
            _=>throw new IOException("simulated unlink failure"));

        Assert.True(Directory.Exists(linkedRoot));
        Assert.True(Directory.Exists(external));
        Assert.Equal("preserve",await File.ReadAllTextAsync(sentinel,TestContext.Current.CancellationToken));
        await using var c=await db.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd=c.CreateCommand();
        cmd.CommandText="SELECT COUNT(*) FROM save_snapshots WHERE id=$i";
        cmd.Parameters.AddWithValue("$i",id);
        Assert.Equal(1L,(long)(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
    }

    [Fact]
    public async Task LastKnownGoodPreservesObservedLaunchInsteadOfLaterCatalogState()
    {
        var ct = TestContext.Current.CancellationToken;
        var db = await CreateDbAsync("observed-lkg.db");
        await db.UpsertModAsync(new("original", "Original", "Original", Path.Combine(root, "observed-original"), true, 7), ct);
        var service = new LastKnownGoodService(db);
        var preflight = Path.Combine(root, "observed-snapshot");
        var started = DateTimeOffset.UtcNow.AddSeconds(-15);
        var state = new Dictionary<string, ModState>(StringComparer.OrdinalIgnoreCase)
        {
            ["original"] = new(true, 7)
        };
        var observation = new LaunchObservationRecord("observed-launch", started, started.AddSeconds(15),
            LaunchMode.Modded, "observed-build", true, null, true, state, "Observed startup");

        // The game already started. A later library edit must not become part
        // of the recovered working setup or its recorded game build.
        await db.UpsertModAsync(new("original", "Original", "Original", Path.Combine(root, "observed-original"), false, 99), ct);
        await db.UpsertModAsync(new("later", "Later", "Later", Path.Combine(root, "observed-later"), true, 11), ct);
        await service.RecordObservedLaunchAsync(observation, preflight);
        state["original"] = new(false, 100);

        var known = Assert.IsType<LastKnownGoodState>(await service.LoadAsync(ct));
        Assert.Equal(observation.EndedAt, known.RecordedAt);
        Assert.Equal(preflight, known.SnapshotRoot);
        Assert.Equal("observed-build", known.GameBuildSha256);
        var saved = Assert.Single(known.Mods);
        Assert.Equal("original", saved.Key);
        Assert.Equal(new ModState(true, 7), saved.Value);
        var restore = LastKnownGoodService.RestoreState(known, await db.GetModsAsync(ct));
        Assert.Equal((true, 7), restore["original"]);
        Assert.Equal((false, 11), restore["later"]);
    }

    [Theory]
    [InlineData(LaunchMode.Modded, false, false)]
    [InlineData(LaunchMode.Modded, true, false)]
    [InlineData(LaunchMode.Vanilla, true, true)]
    [InlineData(LaunchMode.Diagnostic, true, true)]
    public async Task LastKnownGoodRejectsUnverifiedOrNonModdedObservations(LaunchMode mode, bool success, bool survived)
    {
        var ct = TestContext.Current.CancellationToken;
        var db = await CreateDbAsync("invalid-observed-lkg.db");
        var service = new LastKnownGoodService(db);
        await SeedModAsync(db, "prior", "Prior");
        await service.RecordAsync("prior-snapshot", ct);
        var started = DateTimeOffset.UtcNow.AddSeconds(-15);
        var observation = new LaunchObservationRecord("invalid-launch", started, started.AddSeconds(15),
            mode, "unverified-build", success, null, survived,
            new Dictionary<string, ModState> { ["later"] = new(true, 10) }, "Unverified setup");

        await Assert.ThrowsAsync<ArgumentException>(() => service.RecordObservedLaunchAsync(observation, "other-snapshot"));

        var known = Assert.IsType<LastKnownGoodState>(await service.LoadAsync(ct));
        Assert.Equal("prior-snapshot", known.SnapshotRoot);
        Assert.Equal("prior", Assert.Single(known.Mods).Key);
    }

    [Fact]
    public async Task LastKnownGoodChangedSinceReportsRemovedAndChangedModsSymmetrically()
    {
        var db=await CreateDbAsync("last-known-good-changes.db");
        await db.UpsertModAsync(new("a","A","A",Path.Combine(root,"lkg-a"),true,1),TestContext.Current.CancellationToken);
        await db.UpsertModAsync(new("b","B","B",Path.Combine(root,"lkg-b"),true,2),TestContext.Current.CancellationToken);
        await db.UpsertModAsync(new("case-id","Case","Case",Path.Combine(root,"lkg-case"),false,3),TestContext.Current.CancellationToken);
        var service=new LastKnownGoodService(db);
        await service.RecordAsync(null,TestContext.Current.CancellationToken);

        await db.ExecuteAsync("DELETE FROM mods WHERE id IN ('b','case-id')",ct:TestContext.Current.CancellationToken);
        await db.UpsertModAsync(new("a","A","A",Path.Combine(root,"lkg-a"),false,1),TestContext.Current.CancellationToken);
        await db.UpsertModAsync(new("CASE-ID","Case","Case",Path.Combine(root,"lkg-case"),false,3),TestContext.Current.CancellationToken);
        await db.UpsertModAsync(new("c","C","C",Path.Combine(root,"lkg-c"),true,4),TestContext.Current.CancellationToken);

        var changed=await service.ChangedSinceLastGoodAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a","b","c"],changed);
    }

    [Fact]
    public async Task LastKnownGoodRestoreDisablesModsAddedAfterBaseline()
    {
        var db=await CreateDbAsync("last-known-good-restore-added.db");
        await db.UpsertModAsync(new("baseline","Baseline","Baseline",Path.Combine(root,"lkg-baseline"),true,7),TestContext.Current.CancellationToken);
        var service=new LastKnownGoodService(db);
        await service.RecordAsync(null,TestContext.Current.CancellationToken);

        await db.UpsertModAsync(new("baseline","Baseline","Baseline",Path.Combine(root,"lkg-baseline"),false,99),TestContext.Current.CancellationToken);
        await db.UpsertModAsync(new("added","Added","Added",Path.Combine(root,"lkg-added"),true,11),TestContext.Current.CancellationToken);

        Assert.Equal(2,await service.StageRestoreAsync(TestContext.Current.CancellationToken));

        var restored=(await db.GetModsAsync(TestContext.Current.CancellationToken)).ToDictionary(x=>x.Id,StringComparer.OrdinalIgnoreCase);
        Assert.True(restored["baseline"].Enabled);
        Assert.Equal(7,restored["baseline"].Priority);
        Assert.False(restored["added"].Enabled);
        Assert.Equal(11,restored["added"].Priority);
    }

    [Fact]
    public async Task LastKnownGoodChangedSinceReturnsEmptyForUnchangedStateAndWithoutBaseline()
    {
        var db=await CreateDbAsync("last-known-good-unchanged.db");
        var service=new LastKnownGoodService(db);
        Assert.Empty(await service.ChangedSinceLastGoodAsync(TestContext.Current.CancellationToken));
        await SeedModAsync(db,"stable-lkg","Stable");
        await service.RecordAsync(null,TestContext.Current.CancellationToken);
        Assert.Empty(await service.ChangedSinceLastGoodAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UpdateMigrationPreviewTreatsModIdentityCaseInsensitivelyAndReturnsCanonicalIds()
    {
        var db=await CreateDbAsync("migration-id-case.db");
        await db.UpsertModAsync(new("old-pack","Old Pack","Old Pack",Path.Combine(root,"old-pack"),true,7,FamilyId:"family-a",FamilyRole:"main"),TestContext.Current.CancellationToken);
        await db.UpsertModAsync(new("new-pack","New Pack","New Pack",Path.Combine(root,"new-pack"),false,2),TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("old-pack",[ModFile("old-pack",@"nativePC\mod_shared\shared.tex","old-hash",FileClass.Texture)],TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("new-pack",[ModFile("new-pack",@"nativePC\mod_shared\shared.tex","new-hash",FileClass.Texture)],TestContext.Current.CancellationToken);
        await db.ExecuteAsync("INSERT INTO resource_providers(namespace,mod_id) VALUES('nativepc\\mod_shared','old-pack')",ct:TestContext.Current.CancellationToken);

        var planner=new DeploymentPlanner(new ConflictEngine());
        var executor=new DeploymentExecutor(db,new BlobStore(Path.Combine(root,"migration-state","blobs"),db),new HashingService(),Path.Combine(root,"migration-live"));
        var service=new UpdateMigrationService(db,planner,executor);

        var preview=await service.PreviewAsync("OLD-PACK","NEW-PACK",TestContext.Current.CancellationToken);

        Assert.Equal("old-pack",preview.OlderId);
        Assert.Equal("new-pack",preview.NewerId);
        Assert.Equal("new-pack",preview.Snapshot.ResourceProviders[@"nativepc\mod_shared"]);
        var old=Assert.Single(preview.Snapshot.Mods,m=>PathRules.Comparer.Equals(m.Id,"old-pack"));
        var replacement=Assert.Single(preview.Snapshot.Mods,m=>PathRules.Comparer.Equals(m.Id,"new-pack"));
        Assert.True(old.IsSuperseded);
        Assert.False(old.Enabled);
        Assert.Equal("new-pack",old.SupersededByModId);
        Assert.True(replacement.Enabled);
        Assert.Equal(7,replacement.Priority);
        Assert.Equal("family-a",replacement.FamilyId);
    }


    [Fact]
    public async Task UpdateMigrationRejectsSameLogicalPackageWhenOnlyCaseDiffers()
    {
        var db=await CreateDbAsync("migration-same-id-case.db");
        var service=new UpdateMigrationService(
            db,
            new DeploymentPlanner(new ConflictEngine()),
            new DeploymentExecutor(db,new BlobStore(Path.Combine(root,"migration-same-state","blobs"),db),new HashingService(),Path.Combine(root,"migration-same-live")));

        await Assert.ThrowsAsync<InvalidDataException>(()=>
            service.PreviewAsync("same-pack","SAME-PACK",TestContext.Current.CancellationToken));
    }


    [Fact]
    public async Task UpdateDiffCountsStructuralAndTextureChanges()
    {
        var db=await CreateDbAsync("diff.db");
        await SeedModAsync(db,"old","Old");await SeedModAsync(db,"new","New");
        await db.ReplaceModFilesAsync("old",[
            ModFile("old",@"nativePC\x.mod3","a",FileClass.Structural),ModFile("old",@"nativePC\x.tex","b",FileClass.Texture)],TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("new",[
            ModFile("new",@"nativePC\x.mod3","c",FileClass.Structural),ModFile("new",@"nativePC\x.tex","d",FileClass.Texture),ModFile("new",@"nativePC\extra.tex","e",FileClass.Texture)],TestContext.Current.CancellationToken);
        var diff=await new UpdateDiffService(db).CompareAsync("old","new",TestContext.Current.CancellationToken);
        Assert.Equal(1,diff.Added);Assert.Equal(2,diff.Changed);Assert.Equal(1,diff.StructuralChanged);Assert.Equal(1,diff.TextureChanged);
    }

    [Fact]
    public async Task DuplicateAnalysisFindsExactPayloads()
    {
        var db=await CreateDbAsync("dupes.db");var a=Path.Combine(root,"A");var b=Path.Combine(root,"B");Directory.CreateDirectory(a);Directory.CreateDirectory(b);
        await db.UpsertModAsync(new("a","A","A",a,false,1),TestContext.Current.CancellationToken);await db.UpsertModAsync(new("b","B","B",b,false,2),TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("a",[ModFile("a",@"nativePC\same.tex","hash",FileClass.Texture)],TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("b",[ModFile("b",@"nativePC\same.tex","hash",FileClass.Texture)],TestContext.Current.CancellationToken);
        var result=await new DuplicateCleanupService(db,Path.Combine(root,"archive")).AnalyzeAsync(TestContext.Current.CancellationToken);
        Assert.Single(result.ExactDuplicates);
    }

    [Fact]
    public async Task DuplicateArchiveDeleteFailureRestoresSourceAndKeepsRow()
    {
        var db=await CreateDbAsync("dupes-delete-failure.db");
        var a=Path.Combine(root,"Failure A");
        var b=Path.Combine(root,"Failure B");
        var archive=Path.Combine(root,"archive-delete-failure");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        var marker=Path.Combine(a,"marker.txt");
        await File.WriteAllTextAsync(marker,"preserve-me",TestContext.Current.CancellationToken);
        File.Copy(marker,Path.Combine(b,"marker.txt"));

        await db.UpsertModAsync(new("a","A","A",a,false,1),TestContext.Current.CancellationToken);
        await db.UpsertModAsync(new("b","B","B",b,false,2),TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("a",[ModFile("a",@"nativePC\same.tex","hash",FileClass.Texture)],TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("b",[ModFile("b",@"nativePC\same.tex","hash",FileClass.Texture)],TestContext.Current.CancellationToken);
        await db.ExecuteAsync(
            """
            CREATE TRIGGER fail_duplicate_delete
            BEFORE DELETE ON mods
            WHEN OLD.id='a'
            BEGIN
                SELECT RAISE(ABORT,'injected duplicate cleanup delete failure');
            END;
            """,
            ct:TestContext.Current.CancellationToken);

        var service=new DuplicateCleanupService(db,archive);

        await Assert.ThrowsAnyAsync<Exception>(async()=>await service.ArchiveSafeAsync(TestContext.Current.CancellationToken));

        Assert.True(Directory.Exists(a));
        Assert.Equal("preserve-me",await File.ReadAllTextAsync(marker,TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateDirectories(archive));
        Assert.Contains(await db.GetModsAsync(TestContext.Current.CancellationToken),m=>m.Id=="a");
        Assert.True(Directory.Exists(b));
    }

    [Fact]
    public async Task DuplicateArchiveRetiresLiveSemanticReferencesButPreservesHistory()
    {
        var db=await CreateDbAsync("dupes-retirement-references.db");
        var a=Path.Combine(root,"Retire A");
        var b=Path.Combine(root,"Retire B");
        var archive=Path.Combine(root,"archive-retirement-references");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        File.WriteAllText(Path.Combine(a,"same.tex"),"same");
        File.Copy(Path.Combine(a,"same.tex"),Path.Combine(b,"same.tex"));
        await db.UpsertModAsync(new("a","A","A",a,false,1),TestContext.Current.CancellationToken);
        await db.UpsertModAsync(new("b","B","B",b,false,2),TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("a",[ModFile("a",@"nativePC\same.tex","hash",FileClass.Texture)],TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("b",[ModFile("b",@"nativePC\same.tex","hash",FileClass.Texture)],TestContext.Current.CancellationToken);
        await db.ExecuteAsync(
            """
            INSERT INTO conflict_rules(id,kind,scope,left_mod_id,right_mod_id,winner_mod_id,path_pattern,reason,explicit,created_at)
            VALUES('stale-rule','Overlay','ModPair','a','b','a',NULL,'retirement regression',1,$t);
            INSERT INTO resource_providers(namespace,mod_id) VALUES('retirement:test','a');
            INSERT INTO deployment_manifest(path,provider_mod_id,blob_sha256,expected_live_sha256,rule_id,deployed_at)
            VALUES('nativePC\manifest-only.tex','b','manifest-hash','manifest-hash','stale-rule',$t);
            INSERT INTO settings(key,value) VALUES('preview:a','preview');
            INSERT INTO settings(key,value) VALUES('visuals:a','[]');
            INSERT INTO settings(key,value) VALUES('update:a','2026-09-29T00:00:00Z');
            INSERT INTO settings(key,value) VALUES('visual-public-last:a','2026-09-29T00:00:00Z');
            INSERT INTO resolver_audit(time,path,winner_mod_id,score,reason_code,explanation,evidence)
            VALUES($t,'nativePC\same.tex','a',100,'historical','historical retirement evidence','{}');
            """,
            new Dictionary<string,object?>{{"$t",DateTimeOffset.UtcNow.ToString("O",System.Globalization.CultureInfo.InvariantCulture)}},
            TestContext.Current.CancellationToken);

        var moved=await new DuplicateCleanupService(db,archive).ArchiveSafeAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1,moved);
        Assert.DoesNotContain(await db.GetModsAsync(TestContext.Current.CancellationToken),m=>m.Id=="a");
        Assert.Null(await db.GetSettingAsync("preview:a",TestContext.Current.CancellationToken));
        Assert.Null(await db.GetSettingAsync("visuals:a",TestContext.Current.CancellationToken));
        Assert.Null(await db.GetSettingAsync("update:a",TestContext.Current.CancellationToken));
        Assert.Null(await db.GetSettingAsync("visual-public-last:a",TestContext.Current.CancellationToken));

        await using(var c=await db.OpenAsync(TestContext.Current.CancellationToken))
        {
            foreach(var sql in new[]
            {
                "SELECT COUNT(*) FROM conflict_rules WHERE left_mod_id='a' OR right_mod_id='a' OR winner_mod_id='a'",
                "SELECT COUNT(*) FROM resource_providers WHERE mod_id='a'"
            })
            {
                await using var cmd=c.CreateCommand();
                cmd.CommandText=sql;
                Assert.Equal(0L,(long)(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
            }

            await using var manifest=c.CreateCommand();
            manifest.CommandText="SELECT provider_mod_id,rule_id FROM deployment_manifest WHERE path='nativePC\\manifest-only.tex'";
            await using(var reader=await manifest.ExecuteReaderAsync(TestContext.Current.CancellationToken))
            {
                Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
                Assert.Equal("b",reader.GetString(0));
                Assert.True(reader.IsDBNull(1));
            }

            await using var history=c.CreateCommand();
            history.CommandText="SELECT COUNT(*) FROM resolver_audit WHERE winner_mod_id='a'";
            Assert.Equal(1L,(long)(await history.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
        }

        var reused=Path.Combine(root,"Retire A Reused");
        Directory.CreateDirectory(reused);
        await db.UpsertModAsync(new("a","A2","A2",reused,false,3),TestContext.Current.CancellationToken);
        var snapshot=await db.LoadPlannerSnapshotAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(snapshot.Rules,r=>r.LeftModId=="a"||r.RightModId=="a"||r.WinnerModId=="a");
    }

    [Fact]
    public async Task DuplicateArchiveRefusesToRetireCurrentDeploymentProvider()
    {
        var db=await CreateDbAsync("dupes-retirement-manifest.db");
        var a=Path.Combine(root,"Manifest A");
        var b=Path.Combine(root,"Manifest B");
        var archive=Path.Combine(root,"archive-retirement-manifest");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        await File.WriteAllTextAsync(Path.Combine(a,"marker.txt"),"A",TestContext.Current.CancellationToken);
        File.Copy(Path.Combine(a,"marker.txt"),Path.Combine(b,"marker.txt"));
        await db.UpsertModAsync(new("a","A","A",a,false,1),TestContext.Current.CancellationToken);
        await db.UpsertModAsync(new("b","B","B",b,false,2),TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("a",[ModFile("a",@"nativePC\same.tex","hash",FileClass.Texture)],TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("b",[ModFile("b",@"nativePC\same.tex","hash",FileClass.Texture)],TestContext.Current.CancellationToken);
        await db.ExecuteAsync(
            "INSERT INTO deployment_manifest(path,provider_mod_id,blob_sha256,expected_live_sha256,rule_id,deployed_at) VALUES($p,$m,$b,$e,NULL,$t)",
            new Dictionary<string,object?>{{"$p",@"nativePC\same.tex"},{"$m","a"},{"$b","hash"},{"$e","hash"},{"$t",DateTimeOffset.UtcNow.ToString("O",System.Globalization.CultureInfo.InvariantCulture)}},
            TestContext.Current.CancellationToken);

        var service=new DuplicateCleanupService(db,archive);
        var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>service.ArchiveSafeAsync(TestContext.Current.CancellationToken));

        Assert.Contains("deployment manifest",error.Message,StringComparison.OrdinalIgnoreCase);
        Assert.Contains(await db.GetModsAsync(TestContext.Current.CancellationToken),m=>m.Id=="a");
        Assert.True(Directory.Exists(a));
        Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(a,"marker.txt"),TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateDirectories(archive));
    }

    [Fact]
    public async Task EffectiveInspectorShowsWinnerAndShadowedProvider()
    {
        var db=await CreateDbAsync("inspect.db");await SeedModAsync(db,"a","A");await SeedModAsync(db,"b","B");
        await db.ReplaceModFilesAsync("a",[ModFile("a",@"nativePC\same.tex","a1",FileClass.Texture)],TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("b",[ModFile("b",@"nativePC\same.tex","b1",FileClass.Texture)],TestContext.Current.CancellationToken);
        await db.ExecuteAsync("INSERT INTO deployment_manifest(path,provider_mod_id,blob_sha256,expected_live_sha256,rule_id,deployed_at) VALUES($p,$m,$b,$e,NULL,$t)",new Dictionary<string,object?>{{"$p",@"nativePC\same.tex"},{"$m","b"},{"$b","b1"},{"$e","b1"},{"$t",DateTimeOffset.UtcNow.ToString("O",System.Globalization.CultureInfo.InvariantCulture)}},TestContext.Current.CancellationToken);
        var result=await new EffectiveInspectorService(new PlannerSnapshotRepository(db)).ExplainAsync(@"nativePC\same.tex",TestContext.Current.CancellationToken);
        Assert.NotNull(result);Assert.Equal("b",result!.EffectiveModId);Assert.Contains("a",result.ShadowedModIds);
    }

    [Fact]
    public async Task ExplainWhyUsesPlannerDecisionAndHumanRuleEvidence()
    {
        var db=await CreateDbAsync("explain-why.db");
        await SeedModAsync(db,"a","Base Provider");
        await SeedModAsync(db,"b","Chosen Provider");
        await db.ReplaceModFilesAsync("a",[ModFile("a",@"nativePC\same.tex","a1",FileClass.Texture)],TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("b",[ModFile("b",@"nativePC\same.tex","b1",FileClass.Texture)],TestContext.Current.CancellationToken);
        var now=DateTimeOffset.UtcNow.ToString("O",System.Globalization.CultureInfo.InvariantCulture);
        await db.ExecuteAsync(
            "INSERT INTO conflict_rules(id,kind,scope,left_mod_id,right_mod_id,winner_mod_id,path_pattern,reason,explicit,created_at) VALUES('exact-b','ExactWinner','ExactPath',NULL,NULL,'b',$p,'User selected B',1,$t)",
            new Dictionary<string,object?>{{"$p",@"nativePC\same.tex"},{"$t",now}},
            TestContext.Current.CancellationToken);
        await db.ExecuteAsync(
            "INSERT INTO deployment_manifest(path,provider_mod_id,blob_sha256,expected_live_sha256,rule_id,deployed_at) VALUES($p,'b','b1','b1','exact-b',$t)",
            new Dictionary<string,object?>{{"$p",@"nativePC\same.tex"},{"$t",now}},
            TestContext.Current.CancellationToken);

        var planner=new DeploymentPlanner(new ConflictEngine());
        var result=await new EffectiveInspectorService(new PlannerSnapshotRepository(db),planner).ExplainWhyAsync(@"nativePC\same.tex",TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.False(result!.Blocking);
        Assert.Equal("b",result.PlannedWinnerModId);
        Assert.Equal("Chosen Provider",result.PlannedWinnerName);
        Assert.Equal("exact-file-winner",result.ReasonCode);
        Assert.Equal("Explicit human rule",result.RuleSource);
        Assert.True(result.AppliedMatchesPlan);
        Assert.Equal(2,result.Providers.Count);
        Assert.Single(result.Providers,x=>x.PlannedWinner&&x.AppliedProvider&&x.ModId=="b");
        Assert.Contains("saved exact-file winner",result.Explanation,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PresentationReadRepositoryCombinesAutomationActivity()
    {
        var db=await CreateDbAsync("presentation-read.db");
        var when=DateTimeOffset.UtcNow.ToString("O",System.Globalization.CultureInfo.InvariantCulture);
        await db.ExecuteAsync(
            "INSERT INTO automation_events(id,time,kind,severity,message,data_json) VALUES('event-1',$t,'test','Info','Readable activity',NULL)",
            new Dictionary<string,object?>{{"$t",when}},
            TestContext.Current.CancellationToken);

        var rows=await new PresentationReadRepository(db).GetRecentActivityAsync(10,TestContext.Current.CancellationToken);

        var row=Assert.Single(rows);
        Assert.Equal("event-1",row.Id);
        Assert.Equal("Info",row.State);
        Assert.Equal("Readable activity",row.Description);
    }

    [Fact]
    public void OutfitPresetsCollapseCommonOptionParts()
    {
        var family=new LogicalModFamily("f","HPN Test","HPN Test",[
            new("main","HPN Test","HPN Test","x",false,1),new("waist","HPN Test - Skimpy Waist","HPN Test - Skimpy Waist","y",false,2),new("cape","HPN Test - No Cape","HPN Test - No Cape","z",false,3)],null);
        var presets=new OutfitPresetService().Build(family);
        Assert.Contains(presets,x=>x.Name=="Skimpy");Assert.Contains(presets,x=>x.Name=="No Cape");
    }

    [Fact]
    public async Task DependencyDoctorFlagsNativePluginWithoutLoader()
    {
        var db=await CreateDbAsync("deps.db");var game=Path.Combine(root,"game");Directory.CreateDirectory(game);var modRoot=Path.Combine(root,"plugin");Directory.CreateDirectory(modRoot);
        await db.UpsertModAsync(new("p","Plugin","Plugin",modRoot,true,1),TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("p",[ModFile("p",@"nativePC\plugins\thing.dll","h",FileClass.Plugin)],TestContext.Current.CancellationToken);
        var result=await new DependencyDoctorService(db,game).ScanAsync(TestContext.Current.CancellationToken);
        Assert.Single(result);Assert.False(result[0].Ready);Assert.NotEmpty(result[0].Missing);
    }

    [Fact]
    public async Task ModTrustAccumulatesLaunchHistory()
    {
        var db=await CreateDbAsync("trust.db");await SeedModAsync(db,"a","A");var trust=new ModTrustService(db);
        await trust.RecordLaunchAsync(["a"],true,false,TestContext.Current.CancellationToken);await trust.RecordLaunchAsync(["a"],false,true,TestContext.Current.CancellationToken);
        var state=await trust.GetAsync("a",TestContext.Current.CancellationToken);Assert.NotNull(state);Assert.Equal(1,state!.SuccessfulLaunches);Assert.Equal(1,state.FailedLaunches);Assert.Equal(1,state.Rollbacks);
    }


    [Fact]
    public async Task AutoCategoryStartupScanToleratesRootDocumentationBeforeCapture()
    {
        var db = await CreateDbAsync("category-startup.db");
        var source = Path.Combine(root, "Uncaptured Armor");
        var armorDir = Path.Combine(source, "nativePC", "pl", "f_equip", "pl001_0000");
        Directory.CreateDirectory(armorDir);
        await File.WriteAllTextAsync(Path.Combine(source, "Troubleshootings.txt"), "notes", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(armorDir, "f_body.mod3"), "model", TestContext.Current.CancellationToken);
        await db.UpsertModAsync(new("uncaptured", "Uncaptured Armor", "Uncaptured Armor", source, true, 1), TestContext.Current.CancellationToken);

        var assigned = await new AutoCategoryService(db).AssignMissingAsync(TestContext.Current.CancellationToken);
        var mod = Assert.Single(await db.GetModsAsync(TestContext.Current.CancellationToken), x => x.Id == "uncaptured");

        Assert.Equal(1, assigned);
        Assert.Equal(AutomationCategory.Armor.ToString(), mod.Category);
    }


    [Fact]
    public async Task ManagerLogicalFileNameGroupsPackagesWithoutBrandSpecificRules()
    {
        var db=await CreateDbAsync("manager-family.db");
        var state=Path.Combine(root,"manager-family-state");Directory.CreateDirectory(state);
        var a=Path.Combine(root,"Generic Pack Base");var b=Path.Combine(root,"Generic Pack Component");
        Directory.CreateDirectory(a);Directory.CreateDirectory(b);
        await File.WriteAllTextAsync(Path.Combine(a,"meta.ini"),"logicalFileName=Generic Outfit Suite\nversion=1.0",TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(b,"meta.ini"),"logicalFileName=Generic Outfit Suite\nversion=1.0",TestContext.Current.CancellationToken);
        await db.UpsertModAsync(new("generic-a","Generic Pack Base","Generic Pack Base",a,true,1),TestContext.Current.CancellationToken);
        await db.UpsertModAsync(new("generic-b","Generic Pack Component","Generic Pack Component",b,true,2),TestContext.Current.CancellationToken);

        await new MhwModManager.Filesystem.NexusMetadataService(db,new PlannerSnapshotRepository(db),state).RefreshAsync(TestContext.Current.CancellationToken);
        var mods=await db.GetModsAsync(TestContext.Current.CancellationToken);
        var first=Assert.Single(mods,m=>m.Id=="generic-a");var second=Assert.Single(mods,m=>m.Id=="generic-b");
        Assert.False(string.IsNullOrWhiteSpace(first.FamilyId));
        Assert.Equal(first.FamilyId,second.FamilyId);
        Assert.StartsWith("manager:",first.FamilyId!,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SmartInboxImportsDirectoryAndLeavesProcessedCopy()
    {
        var db=await CreateDbAsync("inbox.db");var mods=Path.Combine(root,"Mods");var inbox=Path.Combine(root,"Inbox");var state=Path.Combine(root,"state");Directory.CreateDirectory(inbox);
        var source=Path.Combine(inbox,"Sample Armor");Directory.CreateDirectory(Path.Combine(source,"nativePC","pl","f_equip"));await File.WriteAllTextAsync(Path.Combine(source,"Troubleshootings.txt"),"notes",TestContext.Current.CancellationToken);await File.WriteAllTextAsync(Path.Combine(source,"nativePC","pl","f_equip","x.mod3"),"x",TestContext.Current.CancellationToken);
        var hash=new MhwModManager.Filesystem.HashingService();var blobs=new MhwModManager.Filesystem.BlobStore(Path.Combine(state,"Blobs"),db);var scanner=new MhwModManager.Filesystem.ModScanner(db,blobs,hash);var catalog=new MhwModManager.Filesystem.CatalogService(db,scanner,mods);
        var categories=new AutoCategoryService(db);var nexus=new MhwModManager.Filesystem.NexusMetadataService(db,new PlannerSnapshotRepository(db),state);
        var service=new SmartInboxService(db,new MhwModManager.Filesystem.ArchiveInspector(),catalog,nexus,categories,inbox,mods);
        var result=await service.ProcessAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1,result.Imported);Assert.True(Directory.Exists(Path.Combine(mods,"Sample Armor")));Assert.True(Directory.Exists(Path.Combine(inbox,"Processed")));
    }

    [Fact]
    public async Task SmartInboxRequestedCancellationStopsBeforeLaterItemsAfterRecoverableIoFailure()
    {
        var db=await CreateDbAsync("inbox-cancel-dominance.db");
        var mods=Path.Combine(root,"Mods-cancel-dominance");
        var inbox=Path.Combine(root,"Inbox-cancel-dominance");
        var state=Path.Combine(root,"state-cancel-dominance");
        Directory.CreateDirectory(inbox);

        var first=Path.Combine(inbox,"A-first.zip");
        using(var zip=ZipFile.Open(first,ZipArchiveMode.Create))
        {
            var entry=zip.CreateEntry("nativePC/first.bin",CompressionLevel.NoCompression);
            await using var stream=entry.Open();
            await stream.WriteAsync(new byte[256*1024],TestContext.Current.CancellationToken);
        }

        var later=Path.Combine(inbox,"B-later");
        Directory.CreateDirectory(Path.Combine(later,"nativePC"));
        await File.WriteAllTextAsync(Path.Combine(later,"nativePC","later.tex"),"LATER",TestContext.Current.CancellationToken);

        using var cts=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var inspector=new MhwModManager.Filesystem.ArchiveInspector((point,_)=>
        {
            if(point==MhwModManager.Filesystem.ArchiveExtractionFaultPoint.BeforePayloadWrite)
            {
                cts.Cancel();
                throw new IOException("injected recoverable I/O after cancellation");
            }
        });
        var hash=new MhwModManager.Filesystem.HashingService();
        var blobs=new MhwModManager.Filesystem.BlobStore(Path.Combine(state,"Blobs"),db);
        var scanner=new MhwModManager.Filesystem.ModScanner(db,blobs,hash);
        var catalog=new MhwModManager.Filesystem.CatalogService(db,scanner,mods);
        var categories=new AutoCategoryService(db);
        var nexus=new MhwModManager.Filesystem.NexusMetadataService(db,new PlannerSnapshotRepository(db),state);
        var service=new SmartInboxService(db,inspector,catalog,nexus,categories,inbox,mods);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>service.ProcessAsync(cts.Token));

        Assert.True(File.Exists(first));
        Assert.True(Directory.Exists(later));
        Assert.False(Directory.Exists(Path.Combine(mods,"B-later")));
        Assert.False(Directory.Exists(Path.Combine(inbox,"Processed")));
    }

    [Fact]
    public async Task SmartInboxDirectDirectoryRejectsDescendantJunctionWithoutPublishingPartialMod()
    {
        var db=await CreateDbAsync("inbox-reparse.db");
        var mods=Path.Combine(root,"Mods-reparse");
        var inbox=Path.Combine(root,"Inbox-reparse");
        var state=Path.Combine(root,"state-reparse");
        Directory.CreateDirectory(inbox);
        var source=Path.Combine(inbox,"Unsafe Pack");
        Directory.CreateDirectory(Path.Combine(source,"nativePC"));
        await File.WriteAllTextAsync(Path.Combine(source,"nativePC","safe.tex"),"SAFE",TestContext.Current.CancellationToken);
        var external=Path.Combine(root,"inbox-reparse-external");
        Directory.CreateDirectory(external);
        var sentinel=Path.Combine(external,"outside.tex");
        await File.WriteAllTextAsync(sentinel,"OUTSIDE",TestContext.Current.CancellationToken);
        CreateDirectoryJunction(Path.Combine(source,"escape"),external);

        var hash=new MhwModManager.Filesystem.HashingService();
        var blobs=new MhwModManager.Filesystem.BlobStore(Path.Combine(state,"Blobs"),db);
        var scanner=new MhwModManager.Filesystem.ModScanner(db,blobs,hash);
        var catalog=new MhwModManager.Filesystem.CatalogService(db,scanner,mods);
        var categories=new AutoCategoryService(db);
        var nexus=new MhwModManager.Filesystem.NexusMetadataService(db,new PlannerSnapshotRepository(db),state);
        var service=new SmartInboxService(db,new MhwModManager.Filesystem.ArchiveInspector(),catalog,nexus,categories,inbox,mods);

        var result=await service.ProcessAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0,result.Imported);
        Assert.Equal(1,result.Skipped);
        Assert.True(Directory.Exists(source));
        Assert.False(Directory.Exists(Path.Combine(mods,"Unsafe Pack")));
        Assert.Empty(await db.GetModsAsync(TestContext.Current.CancellationToken));
        Assert.Equal("OUTSIDE",await File.ReadAllTextAsync(sentinel,TestContext.Current.CancellationToken));
    }


    [Fact]
    public async Task SmartInboxRejectsTopLevelReparseItemWithoutPublishing()
    {
        var db=await CreateDbAsync("inbox-root-reparse.db");
        var mods=Path.Combine(root,"Mods-root-reparse");
        var inbox=Path.Combine(root,"Inbox-root-reparse");
        var state=Path.Combine(root,"state-root-reparse");
        Directory.CreateDirectory(inbox);
        var external=Path.Combine(root,"inbox-root-reparse-external");
        Directory.CreateDirectory(Path.Combine(external,"nativePC"));
        var sentinel=Path.Combine(external,"nativePC","outside.tex");
        await File.WriteAllTextAsync(sentinel,"OUTSIDE",TestContext.Current.CancellationToken);
        var source=Path.Combine(inbox,"Linked Pack");
        CreateDirectoryJunction(source,external);

        var hash=new MhwModManager.Filesystem.HashingService();
        var blobs=new MhwModManager.Filesystem.BlobStore(Path.Combine(state,"Blobs"),db);
        var scanner=new MhwModManager.Filesystem.ModScanner(db,blobs,hash);
        var catalog=new MhwModManager.Filesystem.CatalogService(db,scanner,mods);
        var categories=new AutoCategoryService(db);
        var nexus=new MhwModManager.Filesystem.NexusMetadataService(db,new PlannerSnapshotRepository(db),state);
        var service=new SmartInboxService(db,new MhwModManager.Filesystem.ArchiveInspector(),catalog,nexus,categories,inbox,mods);

        var result=await service.ProcessAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0,result.Imported);
        Assert.Equal(1,result.Skipped);
        Assert.True(Directory.Exists(source));
        Assert.False(Directory.Exists(Path.Combine(mods,"Linked Pack")));
        Assert.Empty(await db.GetModsAsync(TestContext.Current.CancellationToken));
        Assert.Equal("OUTSIDE",await File.ReadAllTextAsync(sentinel,TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SmartInboxReparseCycleFailsBoundedWithoutPublishing()
    {
        var db=await CreateDbAsync("inbox-cycle.db");
        var mods=Path.Combine(root,"Mods-cycle");
        var inbox=Path.Combine(root,"Inbox-cycle");
        var state=Path.Combine(root,"state-cycle");
        Directory.CreateDirectory(inbox);
        var source=Path.Combine(inbox,"Cyclic Pack");
        Directory.CreateDirectory(Path.Combine(source,"nativePC"));
        await File.WriteAllTextAsync(Path.Combine(source,"nativePC","safe.tex"),"SAFE",TestContext.Current.CancellationToken);
        CreateDirectoryJunction(Path.Combine(source,"loop"),source);

        var hash=new MhwModManager.Filesystem.HashingService();
        var blobs=new MhwModManager.Filesystem.BlobStore(Path.Combine(state,"Blobs"),db);
        var scanner=new MhwModManager.Filesystem.ModScanner(db,blobs,hash);
        var catalog=new MhwModManager.Filesystem.CatalogService(db,scanner,mods);
        var categories=new AutoCategoryService(db);
        var nexus=new MhwModManager.Filesystem.NexusMetadataService(db,new PlannerSnapshotRepository(db),state);
        var service=new SmartInboxService(db,new MhwModManager.Filesystem.ArchiveInspector(),catalog,nexus,categories,inbox,mods);

        var result=await service.ProcessAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5),TestContext.Current.CancellationToken);

        Assert.Equal(0,result.Imported);
        Assert.Equal(1,result.Skipped);
        Assert.True(Directory.Exists(source));
        Assert.False(Directory.Exists(Path.Combine(mods,"Cyclic Pack")));
        Assert.Empty(await db.GetModsAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SmartInboxSafeTreePreservesLegacyClassificationOrder()
    {
        var db=await CreateDbAsync("inbox-order.db");
        var mods=Path.Combine(root,"Mods-order");
        var inbox=Path.Combine(root,"Inbox-order");
        var state=Path.Combine(root,"state-order");
        Directory.CreateDirectory(inbox);
        var source=Path.Combine(inbox,"Ordering Pack");
        Directory.CreateDirectory(Path.Combine(source,"A"));
        Directory.CreateDirectory(Path.Combine(source,"B"));
        await File.WriteAllTextAsync(Path.Combine(source,"A","one.tex"),"ONE",TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(source,"A","two.tex"),"TWO",TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(source,"B","npc.bin"),"NPC",TestContext.Current.CancellationToken);

        var dbCategories=new AutoCategoryService(db);
        var legacyCategory=dbCategories.Classify(
            Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories)
                .Select(x=>Path.GetRelativePath(source,x)));
        Assert.Equal(AutomationCategory.Texture,legacyCategory);

        var hash=new MhwModManager.Filesystem.HashingService();
        var blobs=new MhwModManager.Filesystem.BlobStore(Path.Combine(state,"Blobs"),db);
        var scanner=new MhwModManager.Filesystem.ModScanner(db,blobs,hash);
        var catalog=new MhwModManager.Filesystem.CatalogService(db,scanner,mods);
        var nexus=new MhwModManager.Filesystem.NexusMetadataService(db,new PlannerSnapshotRepository(db),state);
        var service=new SmartInboxService(db,new MhwModManager.Filesystem.ArchiveInspector(),catalog,nexus,dbCategories,inbox,mods);

        var result=await service.ProcessAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1,result.Imported);
        Assert.Equal(legacyCategory,Assert.Single(result.Items).Category);
    }

    [Fact]
    public async Task GpuIssueFallbackRanksNewTextureModFromLastLaunch()
    {
        var db=await CreateDbAsync("gpu-issues.db");
        await SeedModAsync(db,"stable","Stable Armor");
        await SeedModAsync(db,"skin","New Skin Pack");
        await db.ReplaceModFilesAsync("stable",[ModFile("stable",@"nativePC\pl\f_equip\x.mod3","a",FileClass.Structural)],TestContext.Current.CancellationToken);
        await db.ReplaceModFilesAsync("skin",Enumerable.Range(0,12).Select(i=>ModFile("skin",$@"nativePC\pl\f_equip\mod_body\skin{i}.tex","t{i}",FileClass.Texture)).ToArray(),TestContext.Current.CancellationToken);
        var previous=DateTimeOffset.UtcNow.AddMinutes(-10);var latest=DateTimeOffset.UtcNow.AddMinutes(-1);
        await InsertLaunchAsync(db,"good",previous,true,new Dictionary<string,ModState>{{"stable",new(true,1)},{"skin",new(false,2)}});
        await InsertLaunchAsync(db,"gpu",latest,true,new Dictionary<string,ModState>{{"stable",new(true,1)},{"skin",new(true,2)}});
        var trust=new ModTrustService(db);for(var i=0;i<4;i++)await trust.RecordLaunchAsync(["stable"],true,false,TestContext.Current.CancellationToken);
        var service=new ModIssueFallbackService(db,new ChangeTimelineService(db),trust);
        var result=await service.AnalyzeLatestLaunchAsync(ModIssueKind.GpuGraphicsCrash,TestContext.Current.CancellationToken);
        var suspect=Assert.Single(result.Suspects);
        Assert.Equal("skin",suspect.ModId);
        Assert.True(suspect.Score>=70);
        Assert.Contains("texture",suspect.Reason,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StartupFailureMarksNewPluginAndSuccessfulLaunchClearsUnconfirmedMark()
    {
        var db=await CreateDbAsync("startup-issues.db");
        await SeedModAsync(db,"base","Base");await SeedModAsync(db,"plugin","New Plugin");
        await db.ReplaceModFilesAsync("plugin",[ModFile("plugin",@"nativePC\plugins\thing.dll","p",FileClass.Plugin)],TestContext.Current.CancellationToken);
        var previous=DateTimeOffset.UtcNow.AddMinutes(-10);var failed=DateTimeOffset.UtcNow.AddMinutes(-1);
        await InsertLaunchAsync(db,"good2",previous,true,new Dictionary<string,ModState>{{"base",new(true,1)},{"plugin",new(false,2)}});
        await InsertLaunchAsync(db,"bad2",failed,false,new Dictionary<string,ModState>{{"base",new(true,1)},{"plugin",new(true,2)}});
        var trust=new ModTrustService(db);var service=new ModIssueFallbackService(db,new ChangeTimelineService(db),trust);
        var result=await service.RecordLaunchFailureAsync("bad2",ModIssueKind.StartupCrash,TestContext.Current.CancellationToken);
        Assert.Equal("plugin",Assert.Single(result.Suspects).ModId);
        Assert.Single(await service.GetActiveAsync(TestContext.Current.CancellationToken));
        await service.RecordSuccessfulLaunchAsync(["base","plugin"],TestContext.Current.CancellationToken);
        Assert.Empty(await service.GetActiveAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BisectIssueMarkRemainsConfirmedAcrossNormalStartupSuccess()
    {
        var db=await CreateDbAsync("bisect-issues.db");await SeedModAsync(db,"culprit","Culprit");
        var service=new ModIssueFallbackService(db,new ChangeTimelineService(db),new ModTrustService(db));
        await service.MarkBisectResultAsync(["culprit"],"launch-x",TestContext.Current.CancellationToken);
        await service.RecordSuccessfulLaunchAsync(["culprit"],TestContext.Current.CancellationToken);
        var issue=Assert.Single(await service.GetActiveAsync(TestContext.Current.CancellationToken));
        Assert.True(issue.Confirmed);Assert.Equal(99,issue.Score);
    }

    [Fact]
    public async Task RulesEditorRejectsPathPrefixWithoutPatternBeforePersistence()
    {
        var db=await CreateDbAsync("rules-prefix.db");
        var service=new RulesEditorService(db);
        var malformed=new ConflictRule("prefix-missing",(RuleKind)999,RuleScope.PathPrefix,null,null,null,null,"missing prefix",true,DateTimeOffset.UtcNow);

        await Assert.ThrowsAsync<InvalidDataException>(() => service.SaveAsync(malformed,TestContext.Current.CancellationToken));

        await using var c=await db.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd=c.CreateCommand();
        cmd.CommandText="SELECT COUNT(*) FROM conflict_rules WHERE id='prefix-missing'";
        Assert.Equal(0L,(long)(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
    }


    private static async Task InsertSaveSnapshotAsync(ManagerDatabase db,string id,DateTimeOffset created,string snapshotRoot,CancellationToken ct)
    {
        await db.ExecuteAsync(
            "INSERT INTO save_snapshots(id,created_at,reason,root_path,save_source,mod_state_json,game_build_sha256,manifest_json,success) VALUES($i,$t,'seed',$p,NULL,'{}',NULL,'{}',1)",
            new Dictionary<string,object?>{{"$i",id},{"$t",created.ToString("O",System.Globalization.CultureInfo.InvariantCulture)},{"$p",snapshotRoot}},
            ct);
    }

    private static async Task InsertLaunchAsync(ManagerDatabase db,string id,DateTimeOffset started,bool success,IReadOnlyDictionary<string,ModState> state)
    {
        var json=JsonSerializer.Serialize(state,TestJsonOptions);
        await db.ExecuteAsync("INSERT INTO launch_history(id,started_at,ended_at,mode,success,startup_survived,state_json,details) VALUES($i,$s,$e,'Modded',$ok,$ok,$j,'test')",new Dictionary<string,object?>{{"$i",id},{"$s",started.ToString("O",System.Globalization.CultureInfo.InvariantCulture)},{"$e",started.AddSeconds(15).ToString("O",System.Globalization.CultureInfo.InvariantCulture)},{"$ok",success?1:0},{"$j",json}},TestContext.Current.CancellationToken);
    }

    private void CreateDirectoryJunction(string link,string target)
    {
        var info=new ProcessStartInfo("cmd.exe",$"/d /c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute=false,
            RedirectStandardOutput=true,
            RedirectStandardError=true,
            CreateNoWindow=true
        };
        using var process=Process.Start(info)??throw new InvalidOperationException("Could not start cmd.exe to create junction.");
        process.WaitForExit();
        if(process.ExitCode!=0)
            throw new IOException($"Could not create test junction '{link}' -> '{target}'. Exit={process.ExitCode}; stdout={process.StandardOutput.ReadToEnd()}; stderr={process.StandardError.ReadToEnd()}");
        databases.TrackJunction(link);
        Assert.True((File.GetAttributes(link)&FileAttributes.ReparsePoint)!=0);
    }

    private Task<ManagerDatabase> CreateDbAsync(string name) =>
        databases.CreateAsync(Path.Combine(root, name), TestContext.Current.CancellationToken);
    private async Task SeedModAsync(ManagerDatabase db,string id,string name)=>await db.UpsertModAsync(new(id,name,name,Path.Combine(root,id),true,1),TestContext.Current.CancellationToken);
    private static ModFileDescriptor ModFile(string mod,string path,string sha,FileClass cls)=>new(mod,path,sha,null,1,DateTimeOffset.UtcNow,cls);
    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public ValueTask DisposeAsync() => databases.DeleteFixtureAsync(root);
}
