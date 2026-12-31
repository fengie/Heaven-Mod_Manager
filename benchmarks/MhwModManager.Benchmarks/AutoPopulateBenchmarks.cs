using System.Globalization;
using BenchmarkDotNet.Attributes;
using Microsoft.Data.Sqlite;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Storage;

namespace MhwModManager.Benchmarks;

/// <summary>
/// Stage compatible choices from an indexed, independent synthetic library.
/// The measurement includes the production snapshot and dependency reads.
/// </summary>
[MemoryDiagnoser]
public class AutoPopulateBenchmarks
{
    [Params(100, 1000, 10000)]
    public int ModCount { get; set; }

    private string root = "";
    private string gameRoot = "";
    private string[] modIds = [];
    private ManagerDatabase database = null!;
    private AutoPopulateService selector = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        root = Directory.CreateTempSubdirectory("umm-auto-populate-bench-").FullName;
        gameRoot = Path.Combine(root, "game");
        var game = GameProfile.Generic("benchmark", "Benchmark", gameRoot, "game.exe", "Mods", "generic-files");
        database = new ManagerDatabase(Path.Combine(root, "manager.db"));
        await database.InitializeAsync();
        modIds = Enumerable.Range(0, ModCount)
            .Select(index => "mod-" + index.ToString("D5", CultureInfo.InvariantCulture))
            .ToArray();

        // Explicitly seed an already indexed library. Setup work stays outside the measurement.
        await using var connection = await database.OpenAsync();
        await using var transaction = connection.BeginTransaction();
        await using var seed = connection.CreateCommand();
        seed.Transaction = transaction;
        seed.CommandText = """
            INSERT INTO mods(id,name,display_name,source_path,enabled,priority,imported_at,updated_at)
            VALUES ($id,$id,$id,$source,0,0,'1970-01-01T00:00:00Z','1970-01-01T00:00:00Z');
            INSERT INTO mod_files(mod_id,path,blob_sha256,length,last_write_utc,file_class)
            VALUES ($id,$path,$hash,1,'1970-01-01T00:00:00Z','GameData');
            """;
        var id = seed.Parameters.Add("$id", SqliteType.Text);
        var source = seed.Parameters.Add("$source", SqliteType.Text);
        var path = seed.Parameters.Add("$path", SqliteType.Text);
        var hash = seed.Parameters.Add("$hash", SqliteType.Text);
        for (var index = 0; index < modIds.Length; index++)
        {
            id.Value = modIds[index];
            source.Value = Path.Combine(root, "sources", modIds[index]);
            path.Value = $@"root\Mods\{modIds[index]}.bin";
            hash.Value = index.ToString("x64", CultureInfo.InvariantCulture);
            await seed.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();

        selector = new AutoPopulateService(new PlannerSnapshotRepository(database),
            new DeploymentPlanner(new ConflictEngine(game), game),
            new DependencyDoctorService(database, gameRoot, game), gameRoot, game);
    }

    [Benchmark(Baseline = true)]
    public Task<int> SelectFromDisabledLibraryAsync() => SelectAsync([]);

    [Benchmark]
    public Task<int> RecheckExplicitSelectionAsync() => SelectAsync(modIds);

    private async Task<int> SelectAsync(IReadOnlyCollection<string> preferred)
    {
        var result = await selector.BuildAsync(preferred);
        if (result.State.Count != ModCount || result.EnabledMods != ModCount ||
            result.SkippedConflicts != 0 || result.SkippedRequirements != 0)
            throw new InvalidDataException("Auto Populate did not accept the complete synthetic library.");
        return result.EnabledMods;
    }

    [GlobalCleanup]
    public async Task Cleanup()
    {
        try
        {
            if (database is not null &&
                ((await database.GetModsAsync()).Any(mod => mod.Enabled) || Directory.Exists(gameRoot)))
                throw new InvalidDataException("Auto Populate changed the stored selection or game directory.");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
