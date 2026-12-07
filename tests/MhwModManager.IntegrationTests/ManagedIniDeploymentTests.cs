using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class ManagedIniDeploymentTests
{
    private const string Registry = UnrealIniComposer.WuchangBlueprintSection;
    private const string Base = "[User]\r\nSetting=original\r\n";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Shared_configuration_uses_one_journal_and_recomposes_from_the_original_baseline(bool existing)
    {
        await WithFixtureAsync(existing, async (game, target, db, blobs, executor, snapshots) =>
        {
            var staged = await SeedAsync(game, target, db, blobs);
            var service = new ManagedIniDeploymentService(target, new DeploymentPlanner(new ConflictEngine(game), game), blobs);
            var both = await service.BuildAsync(WorkflowAnalysis.WithState(await snapshots.LoadAsync(Ct), staged),
                UnrealIniProfile.WuchangBlueprintLoader, Ct);
            Assert.False(both.IsBlocked);
            Assert.Equal(3, both.Changes.Count);
            Assert.Contains(both.Conflicts, x => x.ReasonCode == ManagedIniTarget.CompositionRuleId);
            Assert.Equal(existing, File.Exists(target.FullPath));
            if (existing) Assert.Equal(Base, await File.ReadAllTextAsync(target.FullPath, Ct));
            Assert.True((await executor.ApplyAsync(both, "Apply fixture contributions", staged, ct: Ct)).Success);
            var recorded = await snapshots.LoadAsync(Ct);
            Assert.True(recorded.Originals.TryGetValue(target.Key, out var originalDigest));
            Assert.Equal(existing, originalDigest is not null);
            var applied = await File.ReadAllTextAsync(target.FullPath, Ct);
            Assert.Contains("Mods=Alpha\r\nMods=Beta\r\n", applied, StringComparison.Ordinal);
            if (existing) Assert.StartsWith(Base, applied, StringComparison.Ordinal);
            Assert.Equal("Alpha asset", await File.ReadAllTextAsync(Path.Combine(game.LiveModRoot, "a.bin"), Ct));
            Assert.Equal("Beta asset", await File.ReadAllTextAsync(Path.Combine(game.LiveModRoot, "b.bin"), Ct));

            staged["a"] = (false, 1);
            var disable = await service.BuildAsync(WorkflowAnalysis.WithState(await snapshots.LoadAsync(Ct), staged),
                UnrealIniProfile.WuchangBlueprintLoader, Ct);
            Assert.False(disable.IsBlocked);
            Assert.True((await executor.ApplyAsync(disable, "Disable Alpha", staged, ct: Ct)).Success);
            var one = await File.ReadAllTextAsync(target.FullPath, Ct);
            Assert.DoesNotContain("Mods=Alpha", one, StringComparison.Ordinal);
            Assert.Contains("Mods=Beta", one, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(game.LiveModRoot, "a.bin")));
            Assert.True((await executor.UndoLastAsync(Ct)).Success);
            Assert.Equal(applied, await File.ReadAllTextAsync(target.FullPath, Ct));

            staged["b"] = (false, 2);
            var off = await service.BuildAsync(WorkflowAnalysis.WithState(await snapshots.LoadAsync(Ct), staged),
                UnrealIniProfile.WuchangBlueprintLoader, Ct);
            Assert.True((await executor.ApplyAsync(off, "Disable all", staged, ct: Ct)).Success);
            Assert.Equal(existing, File.Exists(target.FullPath));
            if (existing) Assert.Equal(Base, await File.ReadAllTextAsync(target.FullPath, Ct));
            Assert.True(Directory.Exists(Path.GetDirectoryName(target.FullPath)));
            Assert.Empty((await snapshots.LoadAsync(Ct)).CurrentManifest);
            Assert.True((await executor.UndoLastAsync(Ct)).Success);
            Assert.Equal(applied, await File.ReadAllTextAsync(target.FullPath, Ct));
        });
    }

    [Fact]
    public async Task Unbound_or_uncomposed_external_targets_are_refused()
    {
        await WithFixtureAsync(true, async (game, target, db, blobs, executor, snapshots) =>
        {
            var staged = await SeedAsync(game, target, db, blobs);
            var snapshot = WorkflowAnalysis.WithState(await snapshots.LoadAsync(Ct), staged);
            Assert.True(new DeploymentPlanner(new ConflictEngine(game), game).Build(snapshot).IsBlocked);
            var digest = snapshot.Files.First(file => file.Path == target.Key).BlobSha256;
            var plan = new DeploymentPlan("uncomposed", DateTimeOffset.UtcNow,
                [new(1, ChangeKind.Add, target.Key, null, digest, null, "a", null, null)], [], []);
            Assert.False((await executor.ApplyAsync(plan, "Refuse opaque config", staged, ct: Ct)).Success);
            var unbound = new DeploymentExecutor(db, blobs, new HashingService(), game.GameRoot);
            Assert.Throws<InvalidDataException>(() => unbound.Destination(target.Key));
            var elsewhere = Path.Combine(Path.GetDirectoryName(target.FullPath)!, "elsewhere", "Engine.ini");
            var other = ManagedIniTarget.Create(game, elsewhere);
            Assert.Throws<InvalidDataException>(() => executor.Destination(other.Key));
            Assert.Throws<ArgumentException>(() => ManagedIniTarget.Create(game, Path.Combine(
                Path.GetDirectoryName(target.FullPath)!, "Other.ini")));
            Assert.Throws<ArgumentException>(() => ManagedIniTarget.Create(game, Path.Combine(game.GameRoot, "Engine.ini")));
            Assert.Equal(Base, await File.ReadAllTextAsync(target.FullPath, Ct));
        });
    }

    [Fact]
    public async Task External_edit_after_preview_prevents_every_live_write()
    {
        await WithFixtureAsync(true, async (game, target, db, blobs, executor, snapshots) =>
        {
            var staged = await SeedAsync(game, target, db, blobs);
            var service = new ManagedIniDeploymentService(target, new DeploymentPlanner(new ConflictEngine(game), game), blobs);
            var plan = await service.BuildAsync(WorkflowAnalysis.WithState(await snapshots.LoadAsync(Ct), staged),
                UnrealIniProfile.WuchangBlueprintLoader, Ct);
            Assert.False(plan.IsBlocked);
            await File.WriteAllTextAsync(target.FullPath, "external edit", Ct);
            Assert.False((await executor.ApplyAsync(plan, "Stale preview", staged, ct: Ct)).Success);
            Assert.Equal("external edit", await File.ReadAllTextAsync(target.FullPath, Ct));
            Assert.False(Directory.Exists(game.LiveModRoot) && Directory.EnumerateFiles(game.LiveModRoot).Any());
            Assert.Empty((await snapshots.LoadAsync(Ct)).CurrentManifest);
        });
    }

    [Fact]
    public async Task Missing_original_baseline_is_not_treated_as_an_absent_original()
    {
        await WithFixtureAsync(true, async (game, target, db, blobs, executor, snapshots) =>
        {
            var staged = await SeedAsync(game, target, db, blobs);
            var service = new ManagedIniDeploymentService(target, new DeploymentPlanner(new ConflictEngine(game), game), blobs);
            var plan = await service.BuildAsync(WorkflowAnalysis.WithState(await snapshots.LoadAsync(Ct), staged),
                UnrealIniProfile.WuchangBlueprintLoader, Ct);
            Assert.True((await executor.ApplyAsync(plan, "Apply", staged, ct: Ct)).Success);
            var current = await File.ReadAllTextAsync(target.FullPath, Ct);
            var snapshot = await snapshots.LoadAsync(Ct);
            var damaged = snapshot with { Originals = new Dictionary<string, string?>() };
            staged["a"] = (false, 1);
            staged["b"] = (false, 2);
            var refused = await service.BuildAsync(WorkflowAnalysis.WithState(damaged, staged),
                UnrealIniProfile.WuchangBlueprintLoader, Ct);
            Assert.True(refused.IsBlocked);
            Assert.Contains(refused.Conflicts, decision => decision.ReasonCode == "managed-ini-baseline-missing");
            Assert.Empty(refused.Changes);
            Assert.Equal(current, await File.ReadAllTextAsync(target.FullPath, Ct));
        });
    }

    [Fact]
    public async Task Stale_configuration_ownership_blocks_even_when_live_bytes_are_unchanged()
    {
        await WithFixtureAsync(true, async (game, target, db, blobs, executor, snapshots) =>
        {
            var staged = await SeedAsync(game, target, db, blobs);
            var service = new ManagedIniDeploymentService(target, new DeploymentPlanner(new ConflictEngine(game), game), blobs);
            var both = await service.BuildAsync(WorkflowAnalysis.WithState(await snapshots.LoadAsync(Ct), staged),
                UnrealIniProfile.WuchangBlueprintLoader, Ct);
            Assert.True((await executor.ApplyAsync(both, "Apply", staged, ct: Ct)).Success);
            var previous = await File.ReadAllTextAsync(target.FullPath, Ct);
            staged["a"] = (false, 1);
            var plan = await service.BuildAsync(WorkflowAnalysis.WithState(await snapshots.LoadAsync(Ct), staged),
                UnrealIniProfile.WuchangBlueprintLoader, Ct);
            Assert.False(plan.IsBlocked);
            await db.ExecuteAsync("UPDATE deployment_manifest SET provider_mod_id = 'b' WHERE path = $path",
                new Dictionary<string, object?> { ["$path"] = target.Key }, Ct);
            Assert.False((await executor.ApplyAsync(plan, "Stale ownership", staged, ct: Ct)).Success);
            Assert.Equal(previous, await File.ReadAllTextAsync(target.FullPath, Ct));
            Assert.True(File.Exists(Path.Combine(game.LiveModRoot, "a.bin")));
        });
    }

    [Fact]
    public async Task A_crash_after_composed_config_write_recovers_the_whole_before_state()
    {
        await WithFixtureAsync(true, async (game, target, db, blobs, executor, snapshots) =>
        {
            var staged = await SeedAsync(game, target, db, blobs);
            var service = new ManagedIniDeploymentService(target, new DeploymentPlanner(new ConflictEngine(game), game), blobs);
            var plan = await service.BuildAsync(WorkflowAnalysis.WithState(await snapshots.LoadAsync(Ct), staged),
                UnrealIniProfile.WuchangBlueprintLoader, Ct);
            var config = Assert.Single(plan.Changes, change => change.Path == target.Key);
            var crashing = new DeploymentExecutor(db, blobs, new HashingService(), game.GameRoot,
                (stage, sequence) =>
                {
                    if (stage == "after-file-write" && sequence == config.Sequence)
                        throw new SimulatedCrashException("fixture");
                }, managedIniTarget: target);
            await Assert.ThrowsAsync<SimulatedCrashException>(() =>
                crashing.ApplyAsync(plan, "Crash fixture", staged, ct: Ct));
            await executor.RecoverIncompleteAsync(Ct);
            Assert.Equal(Base, await File.ReadAllTextAsync(target.FullPath, Ct));
            Assert.False(Directory.Exists(game.LiveModRoot) && Directory.EnumerateFiles(game.LiveModRoot).Any());
            Assert.Empty((await snapshots.LoadAsync(Ct)).CurrentManifest);
        });
    }

    private static async Task<Dictionary<string, (bool enabled, int priority)>> SeedAsync(
        GameProfile game, ManagedIniTarget target, ManagerDatabase db, BlobStore blobs)
    {
        var staged = new Dictionary<string, (bool enabled, int priority)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name, priority) in new[] { ("a", "Alpha", 1), ("b", "Beta", 2) })
        {
            var source = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(game.GameRoot)!, id)).FullName;
            var mod = new ModDescriptor(id, name, name, source, false, priority);
            await db.UpsertModAsync(mod, Ct);
            var ini = Path.Combine(source, "fragment.ini");
            var asset = Path.Combine(source, "asset.bin");
            await File.WriteAllTextAsync(ini, $"[{Registry}]\nMods={name}\n", Ct);
            await File.WriteAllTextAsync(asset, name + " asset", Ct);
            var configHash = await blobs.CaptureAsync(ini, Ct);
            var assetHash = await blobs.CaptureAsync(asset, Ct);
            await db.ReplaceModFilesAsync(id,
                [new(id, target.Key, configHash, null, new FileInfo(ini).Length, DateTimeOffset.UtcNow, FileClass.GameData),
                 new(id, @"root\Content\Paks\~mods\" + id + ".bin", assetHash, null,
                    new FileInfo(asset).Length, DateTimeOffset.UtcNow, FileClass.Other)], Ct);
            staged[id] = (true, priority);
        }
        return staged;
    }

    private static async Task WithFixtureAsync(bool existing,
        Func<GameProfile, ManagedIniTarget, ManagerDatabase, BlobStore, DeploymentExecutor, PlannerSnapshotRepository, Task> run)
    {
        var home = Directory.CreateTempSubdirectory("manager-config-journal-");
        ManagerDatabase? db = null;
        try
        {
            var game = GameProfile.Generic("fixture", "Fixture", Path.Combine(home.FullName, "game"),
                "Game.exe", "Content/Paks/~mods", "unreal-paks");
            Directory.CreateDirectory(game.LiveModRoot);
            var directory = Directory.CreateDirectory(Path.Combine(home.FullName, "external", "Saved", "Config", "Windows"));
            var target = ManagedIniTarget.Create(game, Path.Combine(directory.FullName, "Engine.ini"));
            if (existing) await File.WriteAllTextAsync(target.FullPath, Base, Ct);
            db = new ManagerDatabase(Path.Combine(home.FullName, "state", "manager.db"));
            await db.InitializeAsync(Ct);
            var blobs = new BlobStore(Path.Combine(home.FullName, "state", "blobs"), db);
            var executor = new DeploymentExecutor(db, blobs, new HashingService(), game.GameRoot, managedIniTarget: target);
            await run(game, target, db, blobs, executor, new PlannerSnapshotRepository(db));
        }
        finally
        {
            db?.ClearConnectionPool();
            home.Delete(recursive: true);
        }
    }
}
