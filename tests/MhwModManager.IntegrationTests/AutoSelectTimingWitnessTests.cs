using Microsoft.Data.Sqlite;
using MhwModManager.Testing;
using Xunit;

namespace MhwModManager.IntegrationTests;

internal sealed record AutoSelectCompletion(long Id, double AppElapsedMs);
internal sealed record AutoSelectPlannerMeasurement(long RowId, double ElapsedMs, long Passes, long FastPathCandidates);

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
        var elapsed = ReadMilliseconds(row.GetValue(1));
        if (!double.IsFinite(elapsed) || elapsed < 0)
            throw new InvalidDataException("The Auto Select completion has no valid app duration.");
        return new(row.GetInt64(0), elapsed);
    }

    internal static long ReadPlannerWatermark(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(MAX(rowid), 0) FROM automation_events";
        return (long)command.ExecuteScalar()!;
    }

    internal static AutoSelectPlannerMeasurement? ReadPlannerMeasurement(SqliteConnection connection, long watermark)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            WITH planner_events AS (
              SELECT rowid, CASE WHEN json_valid(data_json) THEN data_json END AS valid_json
              FROM automation_events
              WHERE rowid > $watermark AND kind = 'mods.auto-populate'
              ORDER BY rowid LIMIT 2
            )
            SELECT rowid,
              CASE WHEN json_type(valid_json, '$.plannerMilliseconds') IN ('integer', 'real')
                THEN json_extract(valid_json, '$.plannerMilliseconds') END,
              CASE WHEN json_type(valid_json, '$.plannerPasses') = 'integer'
                THEN json_extract(valid_json, '$.plannerPasses') END,
              CASE WHEN json_type(valid_json, '$.plannerFastPathCandidates') = 'integer'
                THEN json_extract(valid_json, '$.plannerFastPathCandidates') END
            FROM planner_events ORDER BY rowid
            """;
        command.Parameters.AddWithValue("$watermark", watermark);
        using var row = command.ExecuteReader();
        if (!row.Read()) return null;
        var elapsed = ReadMilliseconds(row.GetValue(1));
        if (!double.IsFinite(elapsed) || elapsed < 0 ||
            row.GetValue(2) is not long passes || passes < 0 ||
            row.GetValue(3) is not long fastPathCandidates || fastPathCandidates < 0)
            throw new InvalidDataException("The Auto Select timeline event has invalid planner measurements.");
        var measurement = new AutoSelectPlannerMeasurement(row.GetInt64(0), elapsed, passes, fastPathCandidates);
        if (row.Read()) throw new InvalidDataException("More than one Auto Select timeline event followed the invocation.");
        return measurement;
    }

    private static double ReadMilliseconds(object value) => value switch
    {
        double milliseconds => milliseconds,
        long milliseconds => milliseconds,
        _ => double.NaN
    };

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
    public async Task PlannerEvidenceRequiresOneNewWellFormedAutoSelectTimelineEvent()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("mhw-auto-select-planner-").FullName;
        var fixtures = new FixtureDatabases();
        try
        {
            var database = await fixtures.CreateAsync(Path.Combine(root, "manager.db"), ct);
            await using var observer = AutoSelectTimingWitness.OpenObserver(database.DatabasePath);
            await observer.OpenAsync(ct);
            const string valid = """{"plannerMilliseconds":12.5,"plannerPasses":2,"plannerFastPathCandidates":75}""";
            await Add("mods.auto-populate", valid);
            var watermark = AutoSelectTimingWitness.ReadPlannerWatermark(observer);
            await Add("mods.refresh", valid);
            Assert.Null(AutoSelectTimingWitness.ReadPlannerMeasurement(observer, watermark));
            await Add("mods.auto-populate", valid);
            var current = AutoSelectTimingWitness.ReadPlannerWatermark(observer);
            Assert.Equal(new AutoSelectPlannerMeasurement(current, 12.5, 2, 75),
                AutoSelectTimingWitness.ReadPlannerMeasurement(observer, watermark));
            await Add("mods.auto-populate", valid);
            Assert.Throws<InvalidDataException>(() => AutoSelectTimingWitness.ReadPlannerMeasurement(observer, watermark));
            var beforeInvalid = AutoSelectTimingWitness.ReadPlannerWatermark(observer);
            await Add("mods.auto-populate", """{"plannerMilliseconds":-1,"plannerPasses":2,"plannerFastPathCandidates":75}""");
            Assert.Throws<InvalidDataException>(() => AutoSelectTimingWitness.ReadPlannerMeasurement(observer, beforeInvalid));
            foreach (var invalid in new[]
            {
                """{"plannerMilliseconds":true,"plannerPasses":2,"plannerFastPathCandidates":75}""",
                """{"plannerMilliseconds":12.5,"plannerPasses":true,"plannerFastPathCandidates":75}""",
                """{"plannerMilliseconds":12.5,"plannerPasses":2,"plannerFastPathCandidates":false}""",
                "{"
            })
            {
                var beforeMalformed = AutoSelectTimingWitness.ReadPlannerWatermark(observer);
                await Add("mods.auto-populate", invalid);
                Assert.Throws<InvalidDataException>(() => AutoSelectTimingWitness.ReadPlannerMeasurement(observer, beforeMalformed));
            }

            Task Add(string kind, string json) => database.ExecuteAsync(
                "INSERT INTO automation_events(id,time,kind,severity,message,data_json) VALUES($id,'fixture',$kind,'Info','fixture',$json)",
                new Dictionary<string, object?> { ["$id"] = Guid.NewGuid().ToString("N"), ["$kind"] = kind, ["$json"] = json }, ct);
        }
        finally
        {
            await fixtures.DeleteFixtureAsync(root);
        }
    }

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
