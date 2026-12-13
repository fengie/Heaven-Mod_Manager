using MhwModManager.Core;
using MhwModManager.Storage;
using MhwModManager.Testing;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class CatalogDiscoveryServiceTests : IAsyncDisposable
{
    private readonly FixtureDatabases databases = new();
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;
    private readonly string root = Path.Combine(Path.GetTempPath(), "mhwmm-discovery-" + Guid.NewGuid().ToString("N"));

    public CatalogDiscoveryServiceTests() => Directory.CreateDirectory(root);

    // Release only this fixture's SQLite pools before removing its files on Windows.
    public ValueTask DisposeAsync() => databases.DeleteFixtureAsync(root);

    [Fact]
    public async Task One_provider_failure_does_not_block_other_providers()
    {
        var repository = await CreateRepositoryAsync("partial");
        var service = new CatalogDiscoveryService(new CatalogSyncService(repository));
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game"));
        var offline = new FakeProvider("alpha")
        {
            SearchException = new HttpRequestException("offline"),
            Health = new("alpha", CatalogProviderState.Offline, "offline")
        };
        var healthy = new FakeProvider("beta");

        var result = await service.RefreshAsync(
            [healthy, offline],
            new CatalogBrowseRequest(game),
            new CatalogSyncOptions(TimeSpan.FromMinutes(10), HydrateFiles: false),
            TestToken);

        Assert.Equal(1, result.SuccessfulProviders);
        Assert.Equal(1, result.FailedProviders);
        Assert.Equal(1, result.ItemCount);
        Assert.Equal(["alpha", "beta"], result.Providers.Select(x => x.ProviderId).ToArray());
        Assert.Equal(CatalogSyncFailureKind.Offline, result.Providers[0].FailureKind);
        Assert.True(result.Providers[1].Succeeded);
        Assert.NotNull(await repository.GetAsync("beta:mod-1", TestToken));
    }

    [Fact]
    public async Task Duplicate_provider_ids_fail_before_any_provider_runs()
    {
        var repository = await CreateRepositoryAsync("duplicates");
        var service = new CatalogDiscoveryService(new CatalogSyncService(repository));
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-dup"));
        var first = new FakeProvider("same");
        var second = new FakeProvider("SAME");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.RefreshAsync(
                [first, second],
                new CatalogBrowseRequest(game),
                ct: TestToken));

        Assert.Equal(0, first.SearchCalls);
        Assert.Equal(0, second.SearchCalls);
    }

    [Fact]
    public async Task Caller_cancellation_stops_before_later_provider_runs()
    {
        var repository = await CreateRepositoryAsync("cancel");
        var service = new CatalogDiscoveryService(new CatalogSyncService(repository));
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-cancel"));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var first = new FakeProvider("alpha")
        {
            OnSearch = () => cts.Cancel()
        };
        var second = new FakeProvider("beta");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RefreshAsync(
                [first, second],
                new CatalogBrowseRequest(game),
                new CatalogSyncOptions(TimeSpan.FromMinutes(10), HydrateFiles: false),
                cts.Token));

        Assert.Equal(1, first.SearchCalls);
        Assert.Equal(0, second.SearchCalls);
    }


    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Caller_cancellation_during_failure_health_probe_is_not_a_normal_refresh_result(
        int cancelAtHealthCall)
    {
        var repository = await CreateRepositoryAsync("cancel-health-" + cancelAtHealthCall);
        var service = new CatalogDiscoveryService(new CatalogSyncService(repository));
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-cancel-health"));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var provider = new FakeProvider("alpha")
        {
            SearchException = new HttpRequestException("offline")
        };
        provider.OnHealth = () =>
        {
            if (provider.HealthCalls == cancelAtHealthCall)
                cts.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RefreshAsync(
                [provider],
                new CatalogBrowseRequest(game),
                new CatalogSyncOptions(TimeSpan.FromMinutes(10), HydrateFiles: false),
                cts.Token));

        Assert.Equal(1, provider.SearchCalls);
        Assert.Equal(cancelAtHealthCall, provider.HealthCalls);
    }

    [Fact]
    public async Task Caller_cancellation_during_sync_failure_diagnostic_reaches_direct_sync_caller()
    {
        var repository = await CreateRepositoryAsync("cancel-direct-health");
        var service = new CatalogSyncService(repository);
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-cancel-direct-health"));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var provider = new FakeProvider("alpha")
        {
            SearchException = new HttpRequestException("offline"),
            OnHealth = () => cts.Cancel()
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.SyncAsync(
                provider,
                new CatalogBrowseRequest(game),
                new CatalogSyncOptions(TimeSpan.FromMinutes(10), HydrateFiles: false),
                cts.Token));

        Assert.Equal(1, provider.HealthCalls);
    }


    [Fact]
    public async Task Provider_health_timeout_does_not_cancel_uncancelled_refresh()
    {
        var repository = await CreateRepositoryAsync("provider-health-timeout");
        var service = new CatalogDiscoveryService(new CatalogSyncService(repository));
        var game = GameProfile.MonsterHunterWorld(Path.Combine(root, "game-health-timeout"));
        var first = new FakeProvider("alpha")
        {
            SearchException = new HttpRequestException("offline"),
            OnHealth = () => throw new TaskCanceledException("provider-local health timeout")
        };
        var second = new FakeProvider("beta");

        var result = await service.RefreshAsync(
            [first, second],
            new CatalogBrowseRequest(game),
            new CatalogSyncOptions(TimeSpan.FromMinutes(10), HydrateFiles: false),
            TestToken);

        Assert.Equal(1, result.SuccessfulProviders);
        Assert.Equal(1, result.FailedProviders);
        Assert.Equal(CatalogSyncFailureKind.Offline, result.Providers[0].FailureKind);
        Assert.Null(result.Providers[0].Health);
        Assert.Equal(1, second.SearchCalls);
    }

    private async Task<CatalogRepository> CreateRepositoryAsync(string name)
    {
        var db = await databases.CreateAsync(Path.Combine(root, name, "manager.db"), TestToken);
        return new CatalogRepository(db);
    }

    private sealed class FakeProvider(string providerId) : IModCatalogProvider
    {
        public string ProviderId => providerId;
        public string DisplayName => providerId;
        public CatalogProviderCapabilities Capabilities =>
            CatalogProviderCapabilities.Search | CatalogProviderCapabilities.Browse | CatalogProviderCapabilities.Metadata;
        public CatalogProviderCompliance Compliance =>
            CatalogComplianceFixture.Active(providerId);
        public Exception? SearchException { get; set; }
        public Action? OnSearch { get; set; }
        public int SearchCalls { get; private set; }
        public Action? OnHealth { get; set; }
        public int HealthCalls { get; private set; }
        public CatalogProviderHealth Health { get; set; } =
            new(providerId, CatalogProviderState.Connected, "connected");

        public Task<IReadOnlyList<CatalogGame>> GetGamesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CatalogGame>>([]);

        public Task<IReadOnlyList<CatalogMod>> SearchModsAsync(CatalogBrowseRequest request, CancellationToken ct = default)
        {
            SearchCalls++;
            OnSearch?.Invoke();
            ct.ThrowIfCancellationRequested();
            if (SearchException is not null)
                return Task.FromException<IReadOnlyList<CatalogMod>>(SearchException);

            IReadOnlyList<CatalogMod> mods =
            [
                new(
                    CatalogMod.BuildCanonicalId(providerId, "mod-1"),
                    providerId,
                    "mod-1",
                    request.Game.Id,
                    $"{providerId} fixture mod",
                    "summary",
                    "description",
                    "author",
                    "1.0",
                    "Utility",
                    [],
                    null,
                    [],
                    null,
                    null,
                    1,
                    null,
                    null,
                    [],
                    $"https://mods.example.test/{providerId}/mod-1",
                    [])
            ];
            return Task.FromResult(mods);
        }

        public Task<CatalogMod?> GetModAsync(GameProfile game, string providerModId, CancellationToken ct = default) =>
            Task.FromResult<CatalogMod?>(null);

        public Task<IReadOnlyList<CatalogModFile>> GetModFilesAsync(GameProfile game, string providerModId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CatalogModFile>>([]);

        public Task<CatalogAcquisitionResolution> ResolveAcquisitionAsync(CatalogAcquisitionRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CatalogProviderHealth> GetHealthAsync(CancellationToken ct = default)
        {
            HealthCalls++;
            OnHealth?.Invoke();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Health);
        }
    }
}
