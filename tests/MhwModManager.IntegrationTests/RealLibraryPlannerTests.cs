using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class RealLibraryPlannerTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions AnswerJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<ModBoundaryKind>(allowIntegerValues: false) }
    };
    private static readonly JsonSerializerOptions StageJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private const int MaxStageBytes = 16 * 1024 * 1024;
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
        var registry = new GameProfileRegistry(state);
        var game = registry.Load().SingleOrDefault(game => game.Id == gameId);
        Assert.True(game is not null, "The selected game is missing from the installed Manager registry.");
        var next = game.IsMonsterHunterWorld ? Path.Combine(state, "Next") :
            Path.Combine(state, "Games", gameId, "Next");
        var path = Path.Combine(next, "manager.db");
        Assert.True(File.Exists(path), "The registered game is missing its existing Manager database.");
        var stageDirectory = Environment.GetEnvironmentVariable("MHW_REAL_LIBRARY_STAGES");
        var stage = string.IsNullOrWhiteSpace(stageDirectory) ? null :
            await ReadPrivateStageAsync(Path.Combine(Path.GetFullPath(stageDirectory), gameId + ".json"), gameId, ct);
        var (catalog, snapshot) = await ReadDatabaseSnapshotsAsync(path, stage, ct);
        Assert.True(catalog.Mods.Count > 0 && catalog.Files.Count > 0,
            "The registered library has no indexed mod corpus for planning.");

        var plan = VerifyStablePlan(game, snapshot);
        // Emit aggregate coverage even when an independent answer subsequently fails.
        output.WriteLine($"[real-library-input] game={gameId} selection={(stage is null ? "persisted" : "private-staged-replay")} " +
            $"catalogMods={catalog.Mods.Count} catalogFiles={catalog.Files.Count} stagedOverrides={stage?.Entries.Length ?? 0}");
        output.WriteLine(DescribePlanCoverage(gameId, snapshot, plan));
        var answerDirectory = Environment.GetEnvironmentVariable("MHW_REAL_LIBRARY_ANSWER_KEYS");
        if (!string.IsNullOrWhiteSpace(answerDirectory))
        {
            var answerPath = Path.Combine(Path.GetFullPath(answerDirectory), gameId + ".json");
            Assert.True(File.Exists(answerPath), "The selected game is missing its independent plan answer key.");
            await using var stream = File.OpenRead(answerPath);
            var answers = await JsonSerializer.DeserializeAsync<PlanAnswerKey>(stream, AnswerJson, ct);
            Assert.True(answers?.GameId == gameId &&
                (answers.Targets is { Length: > 0 } || answers.Families is { Length: > 0 } ||
                 answers.Collections is { Length: > 0 }),
                "The answer key needs the registered game ID and at least one target, family, or collection.");
            if (answers.Collections is { Length: > 0 } collectionAnswers)
            {
                var home = Environment.GetEnvironmentVariable("MHW_REAL_LIBRARY_HOME");
                Assert.False(string.IsNullOrWhiteSpace(home), "Collection checks require the installed Manager home.");
                var intake = new GameModIntakeService(home!, state, registry.Load);
                var verified = VerifyCollectionAnswers(game, catalog.Mods, intake, collectionAnswers, ct);
                output.WriteLine($"[real-library-collection-key] game={gameId} checkedCollections={collectionAnswers.Length} " +
                    $"checkedFiles={verified.Files} checkedBoundaries={verified.Boundaries}");
            }
            if (answers.Families is { Length: > 0 } familyAnswers)
            {
                var families = LogicalModFamilies.Build(catalog.Mods, catalog.Files, game);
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
            var (snapshot, _) = await ReadDatabaseSnapshotsAsync(path, null, ct);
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

    [Fact]
    public async Task PrivateStageReplayUsesTheSameCatalogProjectionAndDoesNotChangeTheSource()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("manager-staged-replay-");
        var path = Path.Combine(root.FullName, "manager.db");
        var db = new ManagerDatabase(path);
        try
        {
            await db.InitializeAsync(ct);
            foreach (var id in new[] { "retained", "staged-on", "staged-off" })
            {
                await db.UpsertModAsync(new(id, id, id, Path.Combine(root.FullName, id),
                    id != "staged-on", 1), ct);
                await db.ReplaceModFilesAsync(id, [
                    new(id, @"root\mods\" + id + ".bin", new string('a', 64), null,
                        7, DateTimeOffset.UnixEpoch, FileClass.Other)
                ], ct);
            }
            var stagePath = Path.Combine(root.FullName, "stage.json");
            await File.WriteAllTextAsync(stagePath,
                """{"gameId":"local-fixture","entries":[{"modId":"STAGED-ON","enabled":true,"priority":12},{"modId":"staged-off","enabled":false,"priority":1}]}""", ct);
            var stage = await ReadPrivateStageAsync(stagePath, "local-fixture", ct);
            var (catalog, snapshot) = await ReadDatabaseSnapshotsAsync(path, stage, ct);
            Assert.Equal(3, catalog.Files.Count);
            Assert.Equal(new[] { "retained", "staged-on" }, snapshot.Files.Select(file => file.ModId).Order().ToArray());
            Assert.Equal(12, Assert.Single(snapshot.Mods, mod => mod.Id == "staged-on").Priority);
            var game = GameProfile.Generic("local-fixture", "Local fixture", root.FullName, "fixture.exe", "mods");
            var plan = VerifyStablePlan(game, snapshot);
            Assert.False(plan.IsBlocked);
            Assert.Equal(2, plan.Changes.Count);
            var receipt = DescribePlanCoverage(game.Id, snapshot, plan);
            Assert.Contains("enabledIndexedTargets=2", receipt, StringComparison.Ordinal);
            Assert.Contains("undecidedTargets=0", receipt, StringComparison.Ordinal);
            Assert.DoesNotContain("staged-on", receipt, StringComparison.Ordinal);
            Assert.DoesNotContain(root.FullName, receipt, StringComparison.Ordinal);
            var persisted = await db.GetModsAsync(ct);
            Assert.False(Assert.Single(persisted, mod => mod.Id == "staged-on").Enabled);
            Assert.True(Assert.Single(persisted, mod => mod.Id == "staged-off").Enabled);
            Assert.Equal(1, Assert.Single(persisted, mod => mod.Id == "staged-on").Priority);
            Assert.Empty((await new PlannerSnapshotRepository(db).LoadAsync(ct)).CurrentManifest);
        }
        finally
        {
            db.ClearConnectionPool();
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"gameId":"another-game","entries":[]}""")]
    [InlineData("""{"gameId":"fixture","entries":[{"modId":"x","priority":1}]}""")]
    [InlineData("""{"gameId":"fixture","entries":[{"modId":"x","enabled":true,"enabled":false,"priority":1}]}""")]
    [InlineData("""{"gameId":"fixture","entries":null}""")]
    public async Task PrivateStageRejectsInvalidOrWrongGameRecords(string json)
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("manager-stage-invalid-");
        try
        {
            var path = Path.Combine(root.FullName, "stage.json");
            await File.WriteAllTextAsync(path, json, ct);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => ReadPrivateStageAsync(path, "fixture", ct));
            Assert.DoesNotContain(root.FullName, error.Message, StringComparison.Ordinal);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("FIXTURE")]
    public void PrivateStageRejectsUnknownAndDuplicateCatalogIdentities(string secondId)
    {
        var catalog = new[] { new ModDescriptor("fixture", "Fixture", "Fixture", "private-source", false, 1) };
        var stage = new PrivateStage("fixture", [new("fixture", true, 1), new(secondId, false, 2)]);
        Assert.Throws<InvalidDataException>(() => ValidateStage(stage, catalog));
    }

    [Fact]
    public void PlannerReceiptCountsGlobalBlockersWithoutExposingPrivateExplanations()
    {
        var catalog = new PlannerSnapshot(
            [new("private-package", "Private name", "Private display", @"C:\private\source", true, 1)],
            [new("private-package", @"root\mods\private.bin", new string('a', 64), null, 7, DateTimeOffset.UnixEpoch, FileClass.Other)],
            [], new Dictionary<string, string>(), new Dictionary<string, string>(),
            new Dictionary<string, DeploymentManifestEntry>(), new Dictionary<string, string?>());
        var plan = new DeploymentPlan("private-operation", DateTimeOffset.UnixEpoch, [],
            [new("<family>", ConflictKind.Incompatible, true, null, "required-package-base",
                @"Private package at C:\private\source", Confidence.Explicit)], []);
        var receipt = DescribePlanCoverage("fixture", catalog, plan);
        Assert.Contains("enabledIndexedTargets=1", receipt, StringComparison.Ordinal);
        Assert.Contains("undecidedTargets=1", receipt, StringComparison.Ordinal);
        Assert.Contains("required-package-base:1", receipt, StringComparison.Ordinal);
        Assert.DoesNotContain("private", receipt, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(new string('a', 64), receipt, StringComparison.Ordinal);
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

    [Fact]
    public void Collection_answer_key_rejects_wrong_boundaries_and_unlisted_files()
    {
        var root = Directory.CreateTempSubdirectory("manager-collection-key-");
        try
        {
            var game = GameProfile.Generic("local-fixture", "Local fixture", Path.Combine(root.FullName, "game"),
                "fixture.exe", "nativePC");
            var source = Path.Combine(GameModStorage.Resolve(root.FullName, game).InstalledRoot, "Shelf");
            string[] files = ["Armor/nativePC/pl/armor/first.tex", "Weapon/nativePC/pl/wp/second.tex"];
            foreach (var path in files)
            {
                var file = Path.Combine(source, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "synthetic fixture");
            }
            var mod = new ModDescriptor("shelf", "Shelf", "Shelf", source, false, 0);
            var intake = new GameModIntakeService(root.FullName, Path.Combine(root.FullName, "State"), () => [game]);
            var answers = JsonSerializer.Deserialize<PlanAnswerKey>(
                """
                {"gameId":"local-fixture","collections":[{
                  "modId":"shelf","evidence":"The two fixture authors declare separate game-root packages.",
                  "inventory":["Armor/nativePC/pl/armor/first.tex","Weapon/nativePC/pl/wp/second.tex"],
                  "boundaries":[{"relativePath":"Armor","kind":"Folder"},{"relativePath":"Weapon","kind":"Folder"}]
                }]}
                """, AnswerJson)!.Collections!;
            var ct = TestContext.Current.CancellationToken;
            Assert.Equal((2, 2), VerifyCollectionAnswers(game, [mod], intake, answers, ct));
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => VerifyCollectionAnswers(game, [mod], intake,
                [answers[0] with { Boundaries = [answers[0].Boundaries[0]] }], ct));
            File.WriteAllText(Path.Combine(source, "README.md"), "unlisted file");
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => VerifyCollectionAnswers(game, [mod], intake, answers, ct));
            Assert.False(Directory.Exists(game.GameRoot));
            Assert.False(Directory.Exists(Path.Combine(root.FullName, "State")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static (int Files, int Boundaries) VerifyCollectionAnswers(GameProfile game,
        IReadOnlyList<ModDescriptor> mods, GameModIntakeService intake, IReadOnlyList<CollectionAnswer> answers,
        CancellationToken ct)
    {
        var active = mods.Where(mod => !mod.IsSuperseded).ToDictionary(mod => mod.Id, PathRules.Comparer);
        var checkedIds = new HashSet<string>(PathRules.Comparer);
        var checkedFiles = 0;
        var checkedBoundaries = 0;
        foreach (var answer in answers)
        {
            Assert.True(answer is not null && !string.IsNullOrWhiteSpace(answer.ModId) &&
                checkedIds.Add(answer.ModId) && !string.IsNullOrWhiteSpace(answer.Evidence) &&
                answer.Inventory is { Length: > 0 } && answer.Boundaries is not null,
                "A collection answer needs a unique mod ID, evidence, and its complete inventory and boundaries.");
            Assert.True(active.TryGetValue(answer.ModId, out var mod), "The tracked collection is missing from the active index.");
            ModBoundaryResult preview;
            try
            {
                preview = intake.PreviewManagedCollection(mod.SourcePath, game, ct);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                throw new InvalidOperationException("The tracked collection could not be read inside its managed library.");
            }
            Assert.True(preview.FileInventory is { } files && files.Order(StringComparer.Ordinal)
                .SequenceEqual(answer.Inventory.Order(StringComparer.Ordinal)),
                "The tracked folder's complete file inventory differs from the independent answer key.");
            Assert.All(answer.Boundaries, row => Assert.True(row is not null && !string.IsNullOrWhiteSpace(row.RelativePath),
                "Each expected boundary requires a source-relative path."));
            var actual = preview.Candidates.OrderBy(row => row.RelativePath, StringComparer.Ordinal).ThenBy(row => row.Kind);
            var expected = answer.Boundaries.OrderBy(row => row.RelativePath, StringComparer.Ordinal).ThenBy(row => row.Kind);
            Assert.True(preview.Candidates.Count == answer.Boundaries.Length &&
                actual.Zip(expected).All(pair => pair.First.RelativePath == pair.Second.RelativePath &&
                    pair.First.Kind == pair.Second.Kind && pair.First.RequiresSelection == pair.Second.RequiresSelection &&
                    pair.First.SourcePrefix == pair.Second.SourcePrefix &&
                    (pair.First.Files ?? []).Order(StringComparer.Ordinal)
                        .SequenceEqual((pair.Second.Files ?? []).Order(StringComparer.Ordinal))),
                "The tracked folder's package boundaries differ from the independent answer key.");
            checkedFiles += answer.Inventory.Length;
            checkedBoundaries += answer.Boundaries.Length;
        }
        return (checkedFiles, checkedBoundaries);
    }

    private sealed record PrivateStage(
        [property: JsonRequired] string GameId,
        [property: JsonRequired] StageEntry[] Entries);
    private sealed record StageEntry(
        [property: JsonRequired] string ModId,
        [property: JsonRequired] bool Enabled,
        [property: JsonRequired] int Priority);

    private static async Task<PrivateStage> ReadPrivateStageAsync(string path, string gameId, CancellationToken ct)
    {
        if (!File.Exists(path))
            throw new InvalidDataException("The selected game is missing its private staged selection record.");
        await using var stream = File.OpenRead(path);
        if (stream.Length > MaxStageBytes)
            throw new InvalidDataException("The private staged selection exceeds the inspection budget.");
        try
        {
            using var document = await JsonDocument.ParseAsync(stream,
                new JsonDocumentOptions { AllowDuplicateProperties = false }, ct);
            var stage = document.RootElement.Deserialize<PrivateStage>(StageJson);
            if (stage is null || !StringComparer.Ordinal.Equals(stage.GameId, gameId) ||
                stage.Entries is null)
                throw new InvalidDataException("The staged selection does not identify the requested game and entries.");
            return stage;
        }
        catch (JsonException)
        {
            // The parser's path may contain private input. Keep the test output aggregate-only.
            throw new InvalidDataException("The private staged selection is not a valid stage record.");
        }
    }

    private static Dictionary<string, (bool enabled, int priority)> ValidateStage(
        PrivateStage stage, IReadOnlyList<ModDescriptor> catalog)
    {
        var ids = catalog.Select(mod => mod.Id).ToHashSet(PathRules.Comparer);
        var result = new Dictionary<string, (bool enabled, int priority)>(PathRules.Comparer);
        foreach (var entry in stage.Entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.ModId) || !ids.Contains(entry.ModId) ||
                !result.TryAdd(entry.ModId, (entry.Enabled, entry.Priority)))
                throw new InvalidDataException("The private stage contains an unknown, blank or duplicate catalog identity.");
        }
        return result;
    }

    private static string DescribePlanCoverage(string gameId, PlannerSnapshot snapshot, DeploymentPlan plan)
    {
        var enabled = snapshot.Mods.Where(mod => mod.Enabled && !mod.IsSuperseded)
            .Select(mod => mod.Id).ToHashSet(PathRules.Comparer);
        var indexed = snapshot.Files.Where(file => enabled.Contains(file.ModId)).ToArray();
        var targets = indexed.Select(file => file.Path).ToHashSet(PathRules.Comparer);
        var decided = plan.Conflicts.Select(decision => decision.Path).ToHashSet(PathRules.Comparer);
        var indexedMods = indexed.Select(file => file.ModId).ToHashSet(PathRules.Comparer);
        // Planner reason codes are stable machine tokens, not free-form explanations.
        // Never emit a path, provider ID, rule ID, hash or exception message here.
        var blockers = plan.Conflicts.Where(decision => decision.Blocking)
            .GroupBy(decision => decision.ReasonCode is { Length: > 0 and <= 64 } code &&
                code.All(ch => ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')
                ? code : "unclassified", StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => $"{group.Key}:{group.Count()}");
        return $"[real-library-plan] game={gameId} mods={snapshot.Mods.Count} indexedFiles={snapshot.Files.Count} " +
            $"enabled={enabled.Count} enabledWithoutIndexedFiles={enabled.Count(id => !indexedMods.Contains(id))} " +
            $"enabledIndexedTargets={targets.Count} undecidedTargets={targets.Count(path => !decided.Contains(path))} " +
            $"blocked={plan.IsBlocked} blockingDecisions={plan.Conflicts.Count(decision => decision.Blocking)} " +
            $"plannedWrites={plan.Changes.Count} blockerCodes={string.Join(",", blockers)}";
    }

    private sealed record PlanAnswerKey(string GameId, PlanTargetAnswer[]? Targets, FamilyAnswer[]? Families,
        CollectionAnswer[]? Collections);
    private sealed record CollectionAnswer(string ModId, string Evidence, string[] Inventory, CollectionBoundaryAnswer[] Boundaries);
    private sealed record CollectionBoundaryAnswer([property: JsonRequired] string RelativePath,
        [property: JsonRequired] ModBoundaryKind Kind,
        string[]? Files, string? SourcePrefix, bool RequiresSelection);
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

    private static async Task<(PlannerSnapshot Catalog, PlannerSnapshot PlanInput)> ReadDatabaseSnapshotsAsync(
        string path, PrivateStage? stage, CancellationToken ct)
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
            var repository = new PlannerSnapshotRepository(copy);
            var catalog = await repository.LoadAsync(ct);
            var planInput = stage is null ? catalog :
                await repository.LoadStagedAsync(ValidateStage(stage, catalog.Mods), ct);
            return (catalog, planInput);
        }
        finally
        {
            copy.ClearConnectionPool();
            scratch.Delete(recursive: true);
        }
    }
}
