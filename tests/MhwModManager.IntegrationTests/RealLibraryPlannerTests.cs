using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class RealLibraryPlannerTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions AnswerJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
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
        var answerDirectory = Environment.GetEnvironmentVariable("MHW_REAL_LIBRARY_ANSWER_KEYS");
        if (!string.IsNullOrWhiteSpace(answerDirectory))
        {
            var answerPath = Path.Combine(Path.GetFullPath(answerDirectory), gameId + ".json");
            Assert.True(File.Exists(answerPath), "The selected game is missing its independent plan answer key.");
            await using var stream = File.OpenRead(answerPath);
            var answers = await JsonSerializer.DeserializeAsync<PlanAnswerKey>(stream, AnswerJson, ct);
            Assert.True(answers?.GameId == gameId &&
                (answers.Targets is { Length: > 0 } || answers.Families is { Length: > 0 }),
                "The answer key needs the registered game ID and at least one target or family.");
            if (answers.Families is { Length: > 0 } familyAnswers)
            {
                var families = LogicalModFamilies.Build(snapshot.Mods, snapshot.Files, game);
                var coverage = VerifyFamilyAnswers(families, familyAnswers);
                output.WriteLine($"[real-library-family-key] game={gameId} checkedFamilies={familyAnswers.Length} " +
                    $"checkedPackages={coverage.Checked} uncheckedActivePackages={coverage.Unchecked}");
            }
            if (answers.Targets is { Length: > 0 } targetAnswers)
            {
                var verified = VerifyTargetAnswers(snapshot, plan, targetAnswers);
                output.WriteLine($"[real-library-answer-key] game={gameId} checked={verified.Checked} " +
                    $"uncheckedIndexedTargets={verified.Unchecked}");
            }
        }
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

            var answer = JsonSerializer.Deserialize<PlanAnswerKey>(
                """
                {"gameId":"local-fixture","targets":[
                  {"path":"root\\mods\\example.bin","providers":[
                    {"modId":"fixture","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}
                  ],"winner":"fixture","evidence":"Fixture author identifies one enabled provider for this path."}
                ]}
                """, AnswerJson)!.Targets!;
            var plan = VerifyStablePlan(game, snapshot);
            Assert.Equal((1, 0), VerifyTargetAnswers(snapshot, plan, answer));
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
                VerifyTargetAnswers(snapshot, plan, [answer[0] with { Winner = null, BlockingReason = "independent-choice" }]));
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
                VerifyTargetAnswers(snapshot with { Files = [] }, plan, answer));
        }
        finally
        {
            db.ClearConnectionPool();
            root.Delete(recursive: true);
        }
    }

    private static (int Checked, int Unchecked) VerifyTargetAnswers(
        PlannerSnapshot snapshot, DeploymentPlan plan, IReadOnlyList<PlanTargetAnswer> answers)
    {
        var enabled = snapshot.Mods.Where(mod => mod.Enabled && !mod.IsSuperseded).Select(mod => mod.Id)
            .ToHashSet(PathRules.Comparer);
        var providers = snapshot.Files.Where(file => enabled.Contains(file.ModId)).ToLookup(file => file.Path, PathRules.Comparer);
        var decisions = plan.Conflicts.ToLookup(decision => decision.Path, PathRules.Comparer);
        var visited = new HashSet<string>(PathRules.Comparer);
        foreach (var target in answers)
        {
            Assert.True(target is not null && !string.IsNullOrWhiteSpace(target.Path) && visited.Add(target.Path) &&
                !string.IsNullOrWhiteSpace(target.Evidence) && target.Providers is { Length: > 0 } &&
                (string.IsNullOrWhiteSpace(target.Winner) != string.IsNullOrWhiteSpace(target.BlockingReason)),
                "Each answer key target requires unique input, evidence, and either a winner or a blocking reason.");
            Assert.All(target.Providers, provider => Assert.True(provider is not null &&
                !string.IsNullOrWhiteSpace(provider.ModId) && provider.Sha256 is { Length: 64 } &&
                provider.Sha256.All(Uri.IsHexDigit), "Each expected provider needs its exact mod ID and payload digest."));
            var expected = target.Providers.Select(provider => (Id:provider.ModId.ToUpperInvariant(), Sha:provider.Sha256.ToUpperInvariant()))
                .OrderBy(provider => provider.Id, StringComparer.Ordinal).ThenBy(provider => provider.Sha, StringComparer.Ordinal);
            var actual = providers[target.Path].Select(file => (Id:file.ModId.ToUpperInvariant(), Sha:file.BlobSha256.ToUpperInvariant()))
                .OrderBy(provider => provider.Id, StringComparer.Ordinal).ThenBy(provider => provider.Sha, StringComparer.Ordinal);
            Assert.True(actual.SequenceEqual(expected), "A target's enabled providers or payload digests differ from the answer key.");
            var rows = decisions[target.Path].ToArray();
            Assert.True(rows.Length == 1 && (target.BlockingReason is { Length: > 0 }
                ? rows[0].Blocking && string.Equals(rows[0].ReasonCode, target.BlockingReason, StringComparison.Ordinal)
                : !rows[0].Blocking && PathRules.Comparer.Equals(rows[0].WinnerModId, target.Winner)),
                "A target's planner outcome differs from the independent answer key.");
        }
        return (visited.Count, providers.Count - visited.Count);
    }

    [Fact]
    public void Family_answer_key_requires_complete_exclusive_membership()
    {
        ModDescriptor main = new("main", "Fixture", "Fixture", "main", true, 0, FamilyId: "fixture");
        ModDescriptor optional = new("overlay", "Fixture optional", "Fixture optional", "overlay", false, 0, FamilyId: "fixture");
        ModDescriptor unrelated = new("unrelated", "Unrelated", "Unrelated", "unrelated", false, 0);
        var answers = JsonSerializer.Deserialize<PlanAnswerKey>(
            """
            {"gameId":"local-fixture","families":[
              {"members":["main","overlay"],"evidence":"The author lists the overlay as an optional download for the main package."}
            ]}
            """, AnswerJson)!.Families!;

        Assert.Equal((2, 1), VerifyFamilyAnswers(LogicalModFamilies.Build([main, optional, unrelated]), answers));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            VerifyFamilyAnswers(LogicalModFamilies.Build([main, optional with { FamilyId = "separate" }, unrelated]), answers));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            VerifyFamilyAnswers(LogicalModFamilies.Build([main, optional, unrelated with { FamilyId = "fixture" }]), answers));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            VerifyFamilyAnswers(LogicalModFamilies.Build([main, optional]), [answers[0], answers[0]]));
    }

    private static (int Checked, int Unchecked) VerifyFamilyAnswers(
        IReadOnlyList<LogicalModFamily> families, IReadOnlyList<FamilyAnswer> answers)
    {
        var membersById = families.SelectMany(family => family.Members.Select(mod => (mod.Id, Family: family)))
            .ToDictionary(member => member.Id, member => member.Family, PathRules.Comparer);
        var checkedMembers = new HashSet<string>(PathRules.Comparer);
        foreach (var answer in answers)
        {
            Assert.True(answer is not null && !string.IsNullOrWhiteSpace(answer.Evidence) &&
                answer.Members is { Length: > 0 }, "A family answer requires evidence and at least one active package.");
            Assert.All(answer.Members, member => Assert.True(!string.IsNullOrWhiteSpace(member) &&
                checkedMembers.Add(member), "Each expected active package must occur once in the family answer key."));
            var expected = answer.Members.ToHashSet(PathRules.Comparer);
            Assert.True(membersById.TryGetValue(answer.Members[0], out var actual) &&
                expected.SetEquals(actual.Members.Select(mod => mod.Id)),
                "The logical family has missing or unexpected active packages.");
        }
        return (checkedMembers.Count, membersById.Count - checkedMembers.Count);
    }

    private sealed record PlanAnswerKey(string GameId, PlanTargetAnswer[]? Targets, FamilyAnswer[]? Families);
    private sealed record FamilyAnswer(string[] Members, string Evidence);
    private sealed record PlanTargetAnswer(string Path, PlanProviderAnswer[] Providers, string Evidence,
        string? Winner, string? BlockingReason);
    private sealed record PlanProviderAnswer(string ModId, string Sha256);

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
