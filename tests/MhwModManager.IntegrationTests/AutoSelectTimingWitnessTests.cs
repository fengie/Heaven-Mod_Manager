using Microsoft.Data.Sqlite;
using MhwModManager.Testing;
using Xunit;

namespace MhwModManager.IntegrationTests;

internal static class AutoSelectTimingWitness
{
    internal static SqliteConnection OpenObserver(string databasePath) => new(new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        Mode = SqliteOpenMode.ReadOnly,
        Pooling = false,
        DefaultTimeout = 1
    }.ToString());

    internal static long ReadWatermark(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(MAX(id), 0) FROM diagnostics";
        return (long)command.ExecuteScalar()!;
    }

    internal static long? ReadCompletion(SqliteConnection connection, long watermark)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id FROM diagnostics
            WHERE id > $watermark AND kind = 'operation.completed' AND length(operation_id) > 0
              AND (CASE WHEN json_valid(data_json) THEN json_extract(data_json, '$.operation') END) = 'mods.auto-populate'
            ORDER BY id LIMIT 1
            """;
        command.Parameters.AddWithValue("$watermark", watermark);
        return command.ExecuteScalar() is long id ? id : null;
    }
}

public sealed class AutoSelectTimingWitnessTests
{
    [Fact]
    public async Task OnlyANewDurableAutoSelectCompletionCanSatisfyTheProbe()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("mhw-auto-select-witness-").FullName;
        var fixtures = new FixtureDatabases();
        try
        {
            var database = await fixtures.CreateAsync(Path.Combine(root, "manager.db"), ct);
            await using var observer = AutoSelectTimingWitness.OpenObserver(database.DatabasePath);
            await observer.OpenAsync(ct);
            await Add("operation.completed", "{\"operation\":\"mods.auto-populate\"}");
            var watermark = AutoSelectTimingWitness.ReadWatermark(observer);
            Assert.True(watermark > 0);
            Assert.Null(AutoSelectTimingWitness.ReadCompletion(observer, watermark));
            await Add("operation.completed", "{\"operation\":\"mods.refresh\"}");
            await Add("operation.failed", "{\"operation\":\"mods.auto-populate\"}");
            await Add("operation.completed", "{");
            Assert.Null(AutoSelectTimingWitness.ReadCompletion(observer, watermark));
            await Add("operation.completed", "{\"operation\":\"mods.auto-populate\"}");
            Assert.Equal(AutoSelectTimingWitness.ReadWatermark(observer),
                AutoSelectTimingWitness.ReadCompletion(observer, watermark));

            Task Add(string kind, string json) => database.ExecuteAsync(
                "INSERT INTO diagnostics(time, operation_id, kind, data_json) VALUES('fixture', 'fixture', $kind, $json)",
                new Dictionary<string, object?> { ["$kind"] = kind, ["$json"] = json }, ct);
        }
        finally
        {
            await fixtures.DeleteFixtureAsync(root);
        }
    }
}
