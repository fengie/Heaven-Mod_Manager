using Microsoft.Data.Sqlite;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class RealLibraryPlannerTests(ITestOutputHelper output)
{
    private static string? StateDirectory => Environment.GetEnvironmentVariable("MHW_REAL_LIBRARY_STATE");
    public static bool HasRealLibrary => !string.IsNullOrWhiteSpace(StateDirectory);

    [Theory(Skip = "Run on the owning host with its real Manager State directory", SkipUnless = nameof(HasRealLibrary))]
    [InlineData("wuchang-fallen-feathers")]
    [InlineData("sifu")]
    [InlineData("stellar-blade")]
    [InlineData("monster-hunter-world")]
    public async Task RegisteredLibraryProducesTheSamePlanWhenInventoryOrderChanges(string gameId)
    {
        var ct = TestContext.Current.CancellationToken;
        var state = Path.GetFullPath(StateDirectory!);
        var game = new GameProfileRegistry(state).Load().SingleOrDefault(game => game.Id == gameId);
        Assert.True(game is not null, "The selected game is missing from the installed Manager registry.");
        var next = game.IsMonsterHunterWorld ? Path.Combine(state, "Next") :
            Path.Combine(state, "Games", gameId, "Next");
        var path = Path.Combine(next, "manager.db");
        Assert.True(File.Exists(path), "The registered game is missing its existing Manager database.");
        var snapshot = await ReadDatabaseSnapshotAsync(path, ct);
        Assert.True(snapshot.Mods.Count > 0 && snapshot.Files.Count > 0,
            "The registered library has no indexed mod corpus for planning.");

        var plan = VerifyStablePlan(game, snapshot);
        output.WriteLine($"[real-library-plan] game={gameId} mods={snapshot.Mods.Count} indexedFiles={snapshot.Files.Count} " +
            $"enabled={snapshot.Mods.Count(mod => mod.Enabled)} blocked={plan.IsBlocked} " +
            $"blockingDecisions={plan.Conflicts.Count(decision => decision.Blocking)} plannedWrites={plan.Changes.Count}");
    }

    [Fact]
    public async Task SnapshotIncludesCommittedLibraryRowsAndPreservesTheOriginalDatabase()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("manager-library-snapshot-");
        var path = Path.Combine(root.FullName, "manager.db");
        var db = new ManagerDatabase(path);
        try
        {
            await db.InitializeAsync(ct);
            await using var writer = await db.OpenAsync(ct);
            await db.UpsertModAsync(new("fixture", "Fixture", "Fixture", root.FullName, true, 1), ct);
            await db.ReplaceModFilesAsync("fixture", [
                new("fixture", @"root\mods\example.bin", new string('a', 64), null, 7, DateTimeOffset.UnixEpoch, FileClass.Other)
            ], ct);
            var snapshot = await ReadDatabaseSnapshotAsync(path, ct);
            Assert.Equal("fixture", Assert.Single(snapshot.Mods).Id);
            Assert.Equal(@"root\mods\example.bin", Assert.Single(snapshot.Files).Path);
            var game = GameProfile.Generic("local-fixture", "Local fixture", root.FullName, "fixture.exe", "mods");
            var change = Assert.Single(VerifyStablePlan(game, snapshot).Changes);
            Assert.Equal(ChangeKind.Add, change.Kind);
            Assert.Equal("fixture", change.ProviderAfter);
            Assert.Equal("fixture", Assert.Single(await db.GetModsAsync(ct)).Id);
        }
        finally
        {
            db.ClearConnectionPool();
            root.Delete(recursive: true);
        }
    }

    private static DeploymentPlan VerifyStablePlan(GameProfile game, PlannerSnapshot snapshot)
    {
        var planner = new DeploymentPlanner(new ConflictEngine(game), game);
        var plan = planner.Build(snapshot);
        var reverse = planner.Build(snapshot with
        {
            Mods = snapshot.Mods.Reverse().ToArray(),
            Files = snapshot.Files.Reverse().ToArray()
        });
        Assert.True(plan.IsBlocked == reverse.IsBlocked &&
            plan.Conflicts.OrderBy(decision => decision.Path, StringComparer.Ordinal)
                .ThenBy(decision => decision.ReasonCode, StringComparer.Ordinal)
                .SequenceEqual(reverse.Conflicts.OrderBy(decision => decision.Path, StringComparer.Ordinal)
                    .ThenBy(decision => decision.ReasonCode, StringComparer.Ordinal)) &&
            plan.Changes.SequenceEqual(reverse.Changes),
            "Planner outcomes changed when the same library inventory was enumerated in reverse order.");
        return plan;
    }

    private static async Task<PlannerSnapshot> ReadDatabaseSnapshotAsync(string path, CancellationToken ct)
    {
        var scratch = Directory.CreateTempSubdirectory("manager-library-plan-");
        var copyPath = Path.Combine(scratch.FullName, "snapshot.db");
        var copy = new ManagerDatabase(copyPath);
        try
        {
            await using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString()))
            await using (var target = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = copyPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false
            }.ToString()))
            {
                await source.OpenAsync(ct);
                await target.OpenAsync(ct);
                source.BackupDatabase(target);
            }
            await copy.InitializeAsync(ct);
            return await new PlannerSnapshotRepository(copy).LoadAsync(ct);
        }
        finally
        {
            copy.ClearConnectionPool();
            scratch.Delete(recursive: true);
        }
    }
}
