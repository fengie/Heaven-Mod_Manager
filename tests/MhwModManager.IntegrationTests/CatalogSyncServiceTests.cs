using MhwModManager.Core;
using MhwModManager.Storage;
using MhwModManager.Testing;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class CatalogSyncServiceTests : IAsyncDisposable
{
    private readonly FixtureDatabases databases = new();
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;
    private readonly string root = Path.Combine(
        Path.GetTempPath(),
        "mhwmm-catalog-sync-" + Guid.NewGuid().ToString("N"));

    public CatalogSyncServiceTests() => Directory.CreateDirectory(root);

    [Fact]
    public async Task Partial_search_files_never_replace_a_dedicated_file_list()
    {
        var repository = await CreateRepositoryAsync("partial-files");
        var service = new CatalogSyncService(repository);
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-partial"));
        var provider = new FakeProvider();
        var file = provider.HydratedFiles.Single();
        provider.HydratedFiles = [file, file with { ProviderFileId = "file-2" }];
        var mod = CreateMod("fixture", "mod-1") with
        {
            Files = [file with { ProviderFileId = "latest-only" }]
        };
        provider.SearchResults = [mod];
        var metadata = new CatalogSyncOptions(TimeSpan.FromMinutes(30), HydrateFiles: false);

        await service.SyncAsync(provider, new CatalogBrowseRequest(game, "first"), metadata, TestToken);
        var initial = await repository.GetAsync("fixture:mod-1", TestToken);
        Assert.NotNull(initial);
        Assert.Empty(initial.Mod.Files);
        Assert.Equal(0, provider.FileHydrationCalls);

        await service.SyncAsync(provider, new CatalogBrowseRequest(game),
            new CatalogSyncOptions(TimeSpan.FromMinutes(30), HydrateFiles: true), TestToken);
        Assert.Equal(1, provider.FileHydrationCalls);
        var full = await repository.GetAsync("fixture:mod-1", TestToken);
        Assert.NotNull(full);
        Assert.Equal(["file-1", "file-2"], full.Mod.Files.Select(f => f.ProviderFileId).Order().ToArray());

        provider.SearchResults = [mod with { Version = "2.0.0" }];
        await service.SyncAsync(provider, new CatalogBrowseRequest(game, "next"), metadata, TestToken);
        var refreshed = await repository.GetAsync("fixture:mod-1", TestToken);
        Assert.NotNull(refreshed);
        Assert.Equal("2.0.0", refreshed.Mod.Version);
        Assert.Equal(["file-1", "file-2"], refreshed.Mod.Files.Select(f => f.ProviderFileId).Order().ToArray());
        Assert.Equal(1, provider.FileHydrationCalls);
    }

    [Fact]
    public async Task Search_preserves_inline_files_for_providers_without_a_file_endpoint()
    {
        var repository = await CreateRepositoryAsync("inline-files");
        var provider = new FakeProvider { Capabilities = CatalogProviderCapabilities.Search };
        provider.SearchResults = [CreateMod("fixture", "mod-1") with { Files = provider.HydratedFiles }];
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-inline"));

        await new CatalogSyncService(repository).SyncAsync(provider, new CatalogBrowseRequest(game, "first"),
            new CatalogSyncOptions(TimeSpan.FromMinutes(30), HydrateFiles: false), TestToken);

        var stored = await repository.GetAsync("fixture:mod-1", TestToken);
        Assert.NotNull(stored);
        Assert.Equal("file-1", Assert.Single(stored.Mod.Files).ProviderFileId);
        Assert.Equal(0, provider.FileHydrationCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Late_browse_attempt_cannot_replace_a_newer_page_or_rate_state(bool lateProviderFailure)
    {
        var repository = await CreateRepositoryAsync("late-browse");
        var now = new DateTimeOffset(2026, 9, 30, 4, 20, 0, TimeSpan.Zero);
        var service = new CatalogSyncService(repository, new FixedTimeProvider(now));
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "late-browse-game"));
        var request = new CatalogBrowseRequest(game);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stale = new FakeProvider
        {
            AsyncBrowsePageFactory = async (_, ct) =>
            {
                entered.SetResult();
                await release.Task.WaitAsync(ct);
                if (lateProviderFailure) throw new HttpRequestException("Fixture late failure.");
                return new CatalogBrowsePage([CreateMod("fixture", "late")], "old-cursor");
            }
        };
        var fresh = new FakeProvider
        {
            BrowsePageFactory = _ => new CatalogBrowsePage([CreateMod("fixture", "current")], "new-cursor"),
            Health = stale.Health with { RateLimit = stale.Health.RateLimit! with { HourlyRemaining = 81 } }
        };

        var oldAttempt = service.SyncAsync(stale, request, ct: TestToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestToken);
        CatalogSyncResult current;
        try { current = await service.SyncAsync(fresh, request, ct: TestToken); }
        finally { release.TrySetResult(); }

        if (lateProviderFailure)
            await Assert.ThrowsAsync<HttpRequestException>(() => oldAttempt);
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => oldAttempt);

        var stored = await repository.GetSyncStateAsync("fixture", current.ScopeKey, TestToken);
        Assert.NotNull(stored);
        Assert.Equal("new-cursor", stored.Cursor);
        Assert.Equal(CatalogSyncFailureKind.None, stored.LastFailureKind);
        var rate = await repository.GetRateStateAsync("fixture", current.ScopeKey, TestToken);
        Assert.Equal(81, rate?.RateLimit.HourlyRemaining);
        Assert.Null(await repository.GetAsync(CreateMod("fixture", "late").CanonicalId, TestToken));
        Assert.NotNull(await repository.GetAsync(CreateMod("fixture", "current").CanonicalId, TestToken));
    }

    // Release only this fixture's SQLite pools before removing its files on Windows.
    public ValueTask DisposeAsync() => databases.DeleteFixtureAsync(root);

    [Fact]
    public async Task Sync_hydrates_files_and_persists_cache_sync_and_rate_state()
    {
        var repository = await CreateRepositoryAsync("success");
        var now = new DateTimeOffset(2026, 9, 30, 4, 15, 0, TimeSpan.Zero);
        var provider = new FakeProvider();
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game"));
        var service = new CatalogSyncService(repository, new FixedTimeProvider(now));

        var result = await service.SyncAsync(
            provider,
            new CatalogBrowseRequest(game, "dragon blade", CatalogBrowseMode.Trending, 25),
            new CatalogSyncOptions(TimeSpan.FromMinutes(20)),
            TestToken);

        Assert.Equal("fixture", result.ProviderId);
        Assert.Equal(1, result.ItemCount);
        Assert.DoesNotContain("dragon blade", result.ScopeKey, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, provider.FileHydrationCalls);

        var stored = await repository.GetAsync("fixture:mod-1", TestToken);
        Assert.NotNull(stored);
        Assert.Equal(now, stored!.Cache.FetchedAt);
        Assert.Equal(now.AddMinutes(20), stored.Cache.ExpiresAt);
        Assert.StartsWith("sha256:", stored.Cache.SourceFingerprint, StringComparison.Ordinal);
        Assert.Single(stored.Mod.Files);

        var sync = await repository.GetSyncStateAsync("fixture", result.ScopeKey, TestToken);
        Assert.NotNull(sync);
        Assert.Equal(CatalogSyncFailureKind.None, sync!.LastFailureKind);
        Assert.Equal(now, sync.LastSuccessAt);
        Assert.Equal(now, sync.LastAttemptAt);

        var rate = await repository.GetRateStateAsync("fixture", result.ScopeKey, TestToken);
        Assert.NotNull(rate);
        Assert.Equal(42, rate!.RateLimit.HourlyRemaining);
    }

    [Fact]
    public async Task Metadata_only_sync_preserves_previously_hydrated_file_identities()
    {
        var repository = await CreateRepositoryAsync("metadata-preserves-files");
        var now = new DateTimeOffset(2026, 9, 30, 4, 20, 0, TimeSpan.Zero);
        var provider = new FakeProvider();
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-metadata-preserves"));
        var service = new CatalogSyncService(repository, new FixedTimeProvider(now));

        await service.SyncAsync(
            provider,
            new CatalogBrowseRequest(game),
            new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: true),
            TestToken);
        Assert.Equal(1, provider.FileHydrationCalls);
        Assert.Single((await repository.GetAsync("fixture:mod-1", TestToken))!.Mod.Files);

        await service.SyncAsync(
            provider,
            new CatalogBrowseRequest(game),
            new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: false),
            TestToken);

        Assert.Equal(1, provider.FileHydrationCalls);
        var stored = await repository.GetAsync("fixture:mod-1", TestToken);
        Assert.NotNull(stored);
        var file = Assert.Single(stored!.Mod.Files);
        Assert.Equal("file-1", file.ProviderFileId);
    }

    [Fact]
    public async Task Authoritative_hydration_can_clear_previously_cached_files()
    {
        var repository = await CreateRepositoryAsync("hydration-clears-files");
        var now = new DateTimeOffset(2026, 9, 30, 4, 25, 0, TimeSpan.Zero);
        var provider = new FakeProvider();
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-hydration-clears"));
        var service = new CatalogSyncService(repository, new FixedTimeProvider(now));

        await service.SyncAsync(
            provider,
            new CatalogBrowseRequest(game),
            new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: true),
            TestToken);
        Assert.Single((await repository.GetAsync("fixture:mod-1", TestToken))!.Mod.Files);

        provider.HydratedFiles = [];
        await service.SyncAsync(
            provider,
            new CatalogBrowseRequest(game),
            new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: true),
            TestToken);

        Assert.Equal(2, provider.FileHydrationCalls);
        var stored = await repository.GetAsync("fixture:mod-1", TestToken);
        Assert.NotNull(stored);
        Assert.Empty(stored!.Mod.Files);
    }

    [Fact]
    public async Task Invalid_batch_is_rejected_before_any_catalog_item_is_written()
    {
        var repository = await CreateRepositoryAsync("invalid-batch");
        var now = new DateTimeOffset(2026, 9, 30, 4, 30, 0, TimeSpan.Zero);
        var provider = new FakeProvider
        {
            SearchResults =
            [
                CreateMod("fixture", "mod-1"),
                CreateMod("wrong-provider", "mod-2")
            ]
        };
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-invalid"));
        var service = new CatalogSyncService(repository, new FixedTimeProvider(now));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.SyncAsync(
                provider,
                new CatalogBrowseRequest(game),
                new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: false),
                TestToken));

        Assert.Empty(await repository.SearchAsync(
            query: null,
            providerId: "fixture",
            gameId: game.Id,
            ct: TestToken));

        Assert.NotNull(provider.LastRequest);
        var scope = BuildExpectedScope(game, CatalogBrowseMode.Trending, null);
        var state = await repository.GetSyncStateAsync("fixture", scope, TestToken);
        Assert.NotNull(state);
        Assert.Equal(CatalogSyncFailureKind.SchemaDrift, state!.LastFailureKind);
        Assert.Null(state.LastSuccessAt);
    }

    [Fact]
    public async Task Paged_sync_persists_cursor_and_resumes_without_restarting_provider()
    {
        var repository = await CreateRepositoryAsync("paged-resume");
        var now = new DateTimeOffset(2026, 9, 30, 4, 40, 0, TimeSpan.Zero);
        var provider = new FakeProvider
        {
            BrowsePageFactory = cursor => cursor switch
            {
                null => new CatalogBrowsePage([CreateMod("fixture", "mod-1")], "cursor-2"),
                "cursor-2" => new CatalogBrowsePage([CreateMod("fixture", "mod-2")]),
                _ => throw new InvalidDataException($"Unexpected cursor '{cursor}'.")
            }
        };
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-paged-resume"));
        var service = new CatalogSyncService(repository, new FixedTimeProvider(now));
        var request = new CatalogBrowseRequest(game);

        var first = await service.SyncAsync(
            provider,
            request,
            new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: false),
            TestToken);

        Assert.True(first.HasMore);
        Assert.Equal("cursor-2", first.NextCursor);
        var state = await repository.GetSyncStateAsync("fixture", first.ScopeKey, TestToken);
        Assert.Equal("cursor-2", state?.Cursor);

        var second = await service.SyncNextPageAsync(
            provider,
            request,
            new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: false),
            TestToken);

        Assert.False(second.HasMore);
        Assert.Null(second.NextCursor);
        Assert.Equal("cursor-2", provider.LastCursor);
        Assert.Equal(2, provider.BrowsePageCalls);
        Assert.NotNull(await repository.GetAsync("fixture:mod-1", TestToken));
        Assert.NotNull(await repository.GetAsync("fixture:mod-2", TestToken));

        state = await repository.GetSyncStateAsync("fixture", first.ScopeKey, TestToken);
        Assert.NotNull(state);
        Assert.Null(state!.Cursor);
        Assert.Equal(CatalogSyncFailureKind.None, state.LastFailureKind);
    }

    [Fact]
    public async Task Exhaustive_sync_seeds_first_page_and_reaches_three_page_end()
    {
        var repository = await CreateRepositoryAsync("paged-exhaustive-first-run");
        var provider = new FakeProvider
        {
            BrowsePageFactory = cursor => cursor switch
            {
                null => new CatalogBrowsePage([CreateMod("fixture", "mod-1")], "cursor-2"),
                "cursor-2" => new CatalogBrowsePage([CreateMod("fixture", "mod-2")], "cursor-3"),
                "cursor-3" => new CatalogBrowsePage([CreateMod("fixture", "mod-3")]),
                _ => throw new InvalidDataException($"Unexpected cursor '{cursor}'.")
            }
        };
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-paged-exhaustive"));
        var service = new CatalogSyncService(repository);
        var request = new CatalogBrowseRequest(game);

        var total = await service.SyncAllAvailablePagesAsync(
            provider,
            request,
            new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: false),
            TestToken);

        Assert.Equal(3, total);
        Assert.Equal(3, provider.BrowsePageCalls);
        Assert.NotNull(await repository.GetAsync("fixture:mod-1", TestToken));
        Assert.NotNull(await repository.GetAsync("fixture:mod-2", TestToken));
        Assert.NotNull(await repository.GetAsync("fixture:mod-3", TestToken));
        var state = await repository.GetSyncStateAsync(
            "fixture",
            BuildExpectedScope(game, CatalogBrowseMode.Trending, null),
            TestToken);
        Assert.NotNull(state);
        Assert.Null(state!.Cursor);
    }

    [Fact]
    public async Task Exhaustive_sync_rejects_repeated_cursor_without_looping()
    {
        var repository = await CreateRepositoryAsync("paged-cursor-loop");
        var provider = new FakeProvider
        {
            BrowsePageFactory = cursor => cursor switch
            {
                null => new CatalogBrowsePage([CreateMod("fixture", "mod-1")], "loop"),
                "loop" => new CatalogBrowsePage([CreateMod("fixture", "mod-2")], "loop"),
                _ => throw new InvalidDataException($"Unexpected cursor '{cursor}'.")
            }
        };
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-paged-loop"));
        var service = new CatalogSyncService(repository);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.SyncAllAvailablePagesAsync(
                provider,
                new CatalogBrowseRequest(game),
                new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: false),
                TestToken));

        Assert.Equal(2, provider.BrowsePageCalls);
    }

    [Fact]
    public async Task Repeated_next_cursor_does_not_persist_the_invalid_page()
    {
        var repository = await CreateRepositoryAsync("paged-repeat-admission");
        var provider = new FakeProvider
        {
            BrowsePageFactory = cursor => cursor is null
                ? new CatalogBrowsePage([CreateMod("fixture", "mod-1")], "loop")
                : new CatalogBrowsePage([CreateMod("fixture", "mod-2")], "loop")
        };
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-repeat-admission"));
        var service = new CatalogSyncService(repository);
        var request = new CatalogBrowseRequest(game);
        var options = new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: false);

        var first = await service.SyncAsync(provider, request, options, TestToken);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.SyncNextPageAsync(provider, request, options, TestToken));

        Assert.NotNull(await repository.GetAsync("fixture:mod-1", TestToken));
        Assert.Null(await repository.GetAsync("fixture:mod-2", TestToken));
        var state = await repository.GetSyncStateAsync("fixture", first.ScopeKey, TestToken);
        Assert.NotNull(state);
        Assert.Equal("loop", state!.Cursor);
        Assert.Equal(first.FetchedAt, state.LastSuccessAt);
        Assert.Equal(CatalogSyncFailureKind.SchemaDrift, state.LastFailureKind);
    }

    [Fact]
    public async Task Empty_page_with_continuation_is_not_recorded_as_successful()
    {
        var repository = await CreateRepositoryAsync("paged-empty-admission");
        var provider = new FakeProvider
        {
            BrowsePageFactory = _ => new CatalogBrowsePage([], "unproven")
        };
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-empty-admission"));
        var service = new CatalogSyncService(repository);
        var request = new CatalogBrowseRequest(game);

        await Assert.ThrowsAsync<InvalidDataException>(() => service.SyncAsync(
            provider, request, new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: false), TestToken));

        var state = await repository.GetSyncStateAsync("fixture",
            BuildExpectedScope(game, CatalogBrowseMode.Trending, null), TestToken);
        Assert.NotNull(state);
        Assert.Null(state!.Cursor);
        Assert.Null(state.LastSuccessAt);
        Assert.Equal(CatalogSyncFailureKind.SchemaDrift, state.LastFailureKind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Exhaustive_cursor_cycle_preserves_last_valid_continuation_and_cache(bool resume)
    {
        var repository = await CreateRepositoryAsync("paged-cycle-" + resume);
        var provider = new FakeProvider
        {
            BrowsePageFactory = cursor => cursor switch
            {
                null => new CatalogBrowsePage([CreateMod("fixture", "mod-1")], "a"),
                "a" => new CatalogBrowsePage([CreateMod("fixture", "mod-2")], "b"),
                "b" => new CatalogBrowsePage([CreateMod("fixture", "mod-3")], "a"),
                _ => throw new InvalidDataException("Unexpected continuation.")
            }
        };
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-cycle-" + resume));
        var service = new CatalogSyncService(repository);
        var request = new CatalogBrowseRequest(game);
        var options = new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: false);
        if (resume)
            await service.SyncAsync(provider, request, options, TestToken);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.SyncAllAvailablePagesAsync(provider, request, options, TestToken));

        Assert.Equal(3, provider.BrowsePageCalls);
        Assert.NotNull(await repository.GetAsync("fixture:mod-1", TestToken));
        Assert.NotNull(await repository.GetAsync("fixture:mod-2", TestToken));
        Assert.Null(await repository.GetAsync("fixture:mod-3", TestToken));
        var state = await repository.GetSyncStateAsync("fixture",
            BuildExpectedScope(game, CatalogBrowseMode.Trending, null), TestToken);
        Assert.NotNull(state);
        Assert.Equal("b", state!.Cursor);
        Assert.Equal(CatalogSyncFailureKind.SchemaDrift, state.LastFailureKind);

        provider.BrowsePageFactory = cursor => cursor == "b"
            ? new CatalogBrowsePage([CreateMod("fixture", "mod-3")])
            : throw new InvalidDataException("Retry lost its continuation.");
        Assert.Equal(1, await service.SyncAllAvailablePagesAsync(provider, request, options, TestToken));
        Assert.NotNull(await repository.GetAsync("fixture:mod-3", TestToken));
    }

    [Fact]
    public async Task Failed_next_page_preserves_previous_cursor_for_retry()
    {
        var repository = await CreateRepositoryAsync("paged-failure");
        var now = new DateTimeOffset(2026, 9, 30, 4, 45, 0, TimeSpan.Zero);
        var provider = new FakeProvider
        {
            BrowsePageFactory = cursor =>
                new CatalogBrowsePage([CreateMod("fixture", "mod-1")], "cursor-2")
        };
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-paged-failure"));
        var service = new CatalogSyncService(repository, new FixedTimeProvider(now));
        var request = new CatalogBrowseRequest(game);

        var first = await service.SyncAsync(
            provider,
            request,
            new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: false),
            TestToken);
        Assert.Equal("cursor-2", first.NextCursor);

        provider.SearchException = new HttpRequestException("continuation offline");
        provider.Health = new CatalogProviderHealth(
            "fixture",
            CatalogProviderState.Offline,
            "Fixture provider offline.",
            CheckedAt: now.AddMinutes(1));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.SyncNextPageAsync(
                provider,
                request,
                new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: false),
                TestToken));

        var state = await repository.GetSyncStateAsync("fixture", first.ScopeKey, TestToken);
        Assert.NotNull(state);
        Assert.Equal("cursor-2", state!.Cursor);
        Assert.Equal(CatalogSyncFailureKind.Offline, state.LastFailureKind);
    }

    [Fact]
    public async Task Next_page_without_saved_cursor_is_local_noop()
    {
        var repository = await CreateRepositoryAsync("paged-exhausted");
        var now = new DateTimeOffset(2026, 9, 30, 4, 50, 0, TimeSpan.Zero);
        var provider = new FakeProvider();
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-paged-exhausted"));
        var service = new CatalogSyncService(repository, new FixedTimeProvider(now));
        var request = new CatalogBrowseRequest(game);

        var first = await service.SyncAsync(
            provider,
            request,
            new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: false),
            TestToken);
        Assert.False(first.HasMore);
        Assert.Equal(1, provider.BrowsePageCalls);

        var next = await service.SyncNextPageAsync(
            provider,
            request,
            new CatalogSyncOptions(TimeSpan.FromMinutes(20), HydrateFiles: false),
            TestToken);

        Assert.Equal(0, next.ItemCount);
        Assert.False(next.HasMore);
        Assert.Equal(1, provider.BrowsePageCalls);
    }

    [Fact]
    public async Task Provider_failure_preserves_existing_cache_and_records_failure()
    {
        var repository = await CreateRepositoryAsync("stale-preserved");
        var now = new DateTimeOffset(2026, 9, 30, 5, 0, 0, TimeSpan.Zero);
        var time = new FixedTimeProvider(now);
        var provider = new FakeProvider();
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-offline"));
        var service = new CatalogSyncService(repository, time);

        var first = await service.SyncAsync(
            provider,
            new CatalogBrowseRequest(game),
            new CatalogSyncOptions(TimeSpan.FromMinutes(1), HydrateFiles: false),
            TestToken);

        provider.SearchException = new HttpRequestException("offline");
        provider.Health = new CatalogProviderHealth(
            "fixture",
            CatalogProviderState.Offline,
            "Fixture provider offline.",
            CheckedAt: now.AddMinutes(2));
        time.SetUtcNow(now.AddMinutes(2));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.SyncAsync(
                provider,
                new CatalogBrowseRequest(game),
                new CatalogSyncOptions(TimeSpan.FromMinutes(1), HydrateFiles: false),
                TestToken));

        var cached = await repository.GetAsync("fixture:mod-1", TestToken);
        Assert.NotNull(cached);
        Assert.True(cached!.IsStale(time.GetUtcNow()));

        var state = await repository.GetSyncStateAsync("fixture", first.ScopeKey, TestToken);
        Assert.NotNull(state);
        Assert.Equal(CatalogSyncFailureKind.Offline, state!.LastFailureKind);
        Assert.Equal(now, state.LastSuccessAt);
        Assert.Equal(now.AddMinutes(2), state.LastAttemptAt);
    }

    private async Task<CatalogRepository> CreateRepositoryAsync(string name)
    {
        var db = await databases.CreateAsync(Path.Combine(root, name, "manager.db"), TestToken);
        return new CatalogRepository(db);
    }

    internal static CatalogMod CreateMod(string providerId, string providerModId)
    {
        var canonicalId = CatalogMod.BuildCanonicalId(providerId, providerModId);
        return new CatalogMod(
            canonicalId,
            providerId,
            providerModId,
            "monster-hunter-world",
            "Fixture Dragon Blade",
            "Fixture summary",
            "Fixture description",
            "Fixture Author",
            "1.0.0",
            "Weapons",
            ["fixture", "weapon"],
            null,
            [],
            DateTimeOffset.Parse("2026-09-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset.Parse("2026-09-29T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            100,
            10,
            4.5,
            [],
            $"https://mods.example.test/{providerModId}",
            []);
    }

    private static string BuildExpectedScope(
        GameProfile game,
        CatalogBrowseMode mode,
        string? query)
    {
        if (!string.IsNullOrWhiteSpace(query))
            throw new NotSupportedException("This fixture only predicts the no-query scope.");
        return $"{game.Id}:{mode.ToString().ToLowerInvariant()}:all";
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset value = now;

        public override DateTimeOffset GetUtcNow() => value;

        public void SetUtcNow(DateTimeOffset next) => value = next;
    }

    internal sealed class FakeProvider : IModCatalogProvider, IPagedModCatalogProvider
    {
        public string ProviderId => "fixture";
        public string DisplayName => "Fixture Catalog";
        public CatalogProviderCapabilities Capabilities { get; init; } =
            CatalogProviderCapabilities.Search |
            CatalogProviderCapabilities.Browse |
            CatalogProviderCapabilities.Metadata |
            CatalogProviderCapabilities.FileList;

        public CatalogProviderCompliance Compliance =>
            CatalogComplianceFixture.Active(ProviderId);

        public IReadOnlyList<CatalogMod> SearchResults { get; set; } =
            [CreateMod("fixture", "mod-1")];

        public Exception? SearchException { get; set; }
        public Exception? FileException { get; set; }
        public CatalogAcquisitionResolution? Acquisition { get; set; }

        public Func<string?, CatalogBrowsePage>? BrowsePageFactory { get; set; }
        public Func<string?, CancellationToken, Task<CatalogBrowsePage>>? AsyncBrowsePageFactory { get; set; }

        public int BrowsePageCalls { get; private set; }

        public string? LastCursor { get; private set; }

        public CatalogProviderHealth Health { get; set; } = new(
            "fixture",
            CatalogProviderState.Connected,
            "Fixture provider connected.",
            new CatalogRateLimit(100, 42, 1000, 420, null, DateTimeOffset.Parse("2026-09-30T04:00:00Z", System.Globalization.CultureInfo.InvariantCulture)),
            DateTimeOffset.Parse("2026-09-30T04:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

        public CatalogBrowseRequest? LastRequest { get; private set; }

        public int FileHydrationCalls { get; private set; }

        public IReadOnlyList<CatalogModFile> HydratedFiles { get; set; } =
        [
            new(
                "fixture",
                "mod-1",
                "file-1",
                "Main File",
                "fixture.zip",
                CatalogFileCategory.Main,
                "1.0.0",
                12345,
                "Fixture archive",
                DateTimeOffset.Parse("2026-09-29T01:00:00Z", System.Globalization.CultureInfo.InvariantCulture))
        ];

        public Task<IReadOnlyList<CatalogGame>> GetGamesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CatalogGame>>(
                [new("monster-hunter-world", "Monster Hunter: World", "fixture-game")]);

        public Task<IReadOnlyList<CatalogMod>> SearchModsAsync(
            CatalogBrowseRequest request,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            LastRequest = request;
            if (SearchException is not null)
                return Task.FromException<IReadOnlyList<CatalogMod>>(SearchException);
            return Task.FromResult(SearchResults);
        }

        public Task<CatalogBrowsePage> BrowsePageAsync(
            CatalogBrowseRequest request,
            string? cursor = null,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            LastRequest = request;
            LastCursor = cursor;
            BrowsePageCalls++;
            if (SearchException is not null)
                return Task.FromException<CatalogBrowsePage>(SearchException);
            if (AsyncBrowsePageFactory is not null) return AsyncBrowsePageFactory(cursor, ct);
            return Task.FromResult(
                BrowsePageFactory?.Invoke(cursor)
                ?? new CatalogBrowsePage(SearchResults));
        }

        public Task<CatalogMod?> GetModAsync(
            GameProfile game,
            string providerModId,
            CancellationToken ct = default) =>
            Task.FromResult<CatalogMod?>(SearchResults.FirstOrDefault(
                mod => mod.ProviderModId == providerModId));

        public Task<IReadOnlyList<CatalogModFile>> GetModFilesAsync(
            GameProfile game,
            string providerModId,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            FileHydrationCalls++;
            if (FileException is not null) return Task.FromException<IReadOnlyList<CatalogModFile>>(FileException);
            return Task.FromResult<IReadOnlyList<CatalogModFile>>(
                HydratedFiles
                    .Select(file => file with { ProviderModId = providerModId })
                    .ToArray());
        }

        public Task<CatalogAcquisitionResolution> ResolveAcquisitionAsync(
            CatalogAcquisitionRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(Acquisition ?? new CatalogAcquisitionResolution(
                CatalogAcquisitionKind.Assisted,
                null,
                new Uri(request.Mod.SourceUrl),
                null,
                "Fixture assisted acquisition."));

        public Task<CatalogProviderHealth> GetHealthAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Health);
        }
    }
}
