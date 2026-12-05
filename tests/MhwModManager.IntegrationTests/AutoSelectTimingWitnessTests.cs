using Microsoft.Data.Sqlite;
using MhwModManager.Testing;
using Xunit;

namespace MhwModManager.IntegrationTests;

internal sealed record AutoSelectCompletion(long Id, double AppElapsedMs);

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

    internal static AutoSelectCompletion? ReadCompletion(SqliteConnection connection, long watermark)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, elapsed_ms FROM diagnostics
            WHERE id > $watermark AND kind = 'operation.completed' AND length(operation_id) > 0
              AND (CASE WHEN json_valid(data_json) THEN json_extract(data_json, '$.operation') END) = 'mods.auto-populate'
            ORDER BY id LIMIT 1
            """;
        command.Parameters.AddWithValue("$watermark", watermark);
        using var row = command.ExecuteReader();
        if (!row.Read()) return null;
        var elapsed = row.GetValue(1) switch
        {
            double milliseconds => milliseconds,
            long milliseconds => milliseconds,
            _ => double.NaN
        };
        if (!double.IsFinite(elapsed) || elapsed < 0)
            throw new InvalidDataException("The Auto Select completion has no valid app duration.");
        return new(row.GetInt64(0), elapsed);
    }

    internal static (double P50, double P95) NearestRank(IEnumerable<double> samples)
    {
        var sorted = samples.Order().ToArray();
        if (sorted.Length == 0 || sorted.Any(sample => !double.IsFinite(sample) || sample < 0))
            throw new ArgumentException("At least one finite, non-negative timing sample is required.", nameof(samples));

        double AtPercentile(double fraction) => sorted[(int)Math.Ceiling(sorted.Length * fraction) - 1];
        return (AtPercentile(0.50), AtPercentile(0.95));
    }
}

public sealed class AutoSelectTimingWitnessTests
{
    [Fact]
    public void WarmTimingUsesNearestRankOnUnsortedSamples()
    {
        var samples = Enumerable.Range(1, 20).Reverse().Select(value => (double)value);
        Assert.Equal((10.0, 19.0), AutoSelectTimingWitness.NearestRank(samples));
        Assert.Equal((7.0, 7.0), AutoSelectTimingWitness.NearestRank([7.0]));
        Assert.Throws<ArgumentException>(() => AutoSelectTimingWitness.NearestRank([]));
        Assert.Throws<ArgumentException>(() => AutoSelectTimingWitness.NearestRank([double.NaN]));
    }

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
            await Add("operation.completed", "{\"operation\":\"mods.auto-populate\"}", 38.25);
            var completed = AutoSelectTimingWitness.ReadWatermark(observer);
            Assert.Equal(new AutoSelectCompletion(completed, 38.25), AutoSelectTimingWitness.ReadCompletion(observer, watermark));
            await Add("operation.completed", "{\"operation\":\"mods.auto-populate\"}", -1);
            Assert.Throws<InvalidDataException>(() => AutoSelectTimingWitness.ReadCompletion(observer, completed));

            Task Add(string kind, string json, double elapsed = 10) => database.ExecuteAsync(
                "INSERT INTO diagnostics(time, operation_id, kind, data_json, elapsed_ms) VALUES('fixture', 'fixture', $kind, $json, $elapsed)",
                new Dictionary<string, object?> { ["$kind"] = kind, ["$json"] = json, ["$elapsed"] = elapsed }, ct);
        }
        finally
        {
            await fixtures.DeleteFixtureAsync(root);
        }
    }
}
