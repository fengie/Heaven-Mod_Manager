using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using CommunityToolkit.Mvvm.Input;
using MhwModManager.App;
using MhwModManager.App.ViewModels;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class CatalogActionsTests
{
    [Fact]
    public Task ModsEnterSelectsFilteredResultsWithoutStagingAcrossRegisteredProfiles() =>
        IsolatedWpfSession.RunAsync((services, ct) =>
        {
            foreach (var game in DiscoveredGameProfiles.Load())
            {
                ct.ThrowIfCancellationRequested();
                var paths = services.Paths with { Game = DiscoveredGameProfiles.Isolate(game, services.Paths.ToolRoot) };
                using var vm = new MainWindowViewModel(services with { Paths = paths }, new HttpClient(new NoNetwork()));
                var rows = (System.Collections.IList)vm.LibraryView.SourceCollection;
                var mod = new ModDescriptor("managed", "Managed", "Managed", paths.ModsRoot, false, 0);
                var managed = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => { });
                var external = new MhwModManager.Filesystem.ExternalLibraryReference("142", "Shared outfit", "Workshop", []);
                var second = external with { ItemId = "143" };
                rows.Add(managed);
                rows.Add(external);
                rows.Add(second);
                var (field, enter) = EnterBinding(vm, "SearchText");
                var changes = 0;
                vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.SelectedLibraryItem)) changes++; };
                field.Text = "Shared outfit";
                enter.Execute(null);
                Assert.Equal(2, vm.VisibleLibraryCount);
                Assert.Same(external, vm.SelectedLibraryItem);
                field.Text = "143";
                enter.Execute(null);
                Assert.Same(second, vm.SelectedLibraryItem);
                field.Text = "Managed";
                enter.Execute(null);
                Assert.Same(managed, vm.SelectedLibraryItem);
                field.Text = "absent-fixture";
                enter.Execute(null);
                Assert.Null(vm.SelectedLibraryItem);
                Assert.Equal(0, vm.VisibleLibraryCount);
                Assert.Equal(4, changes);
                Assert.False(managed.StagedEnabled);
                Assert.False(vm.HasStagedChanges);
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task AllRegisteredProfilesSearchTheirOwnCacheAndClearWithoutContactingAProvider() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var repository = new CatalogRepository(services.Database);
            await repository.UpsertSourceAsync("Fixture", CatalogComplianceFixture.Active("fixture"), ct);
            var games = DiscoveredGameProfiles.Load();
            var stored = games.SelectMany(game => new[] { Item(game, "Crimson"), Item(game, "Azure") }).ToArray();
            await repository.UpsertBatchAsync(stored.Select(mod => (Cached(mod), true)).ToArray(), ct);
            foreach (var game in games)
            {
                var paths = services.Paths with { Game = DiscoveredGameProfiles.Isolate(game, services.Paths.ToolRoot) };
                var transport = new NoNetwork();
                using var vm = new MainWindowViewModel(services with { Paths = paths, StartupArguments = ["--offline-catalog"] }, new HttpClient(transport));
                await vm.RefreshCatalogCommand.ExecuteAsync(null);
                Assert.Equal(2, vm.CatalogItems.Count);
                Assert.All(vm.CatalogItems, row => Assert.Equal(game.Id, row.Mod.GameId));
                Assert.Equal(Visibility.Collapsed, vm.CatalogLoadMoreVisibility);
                vm.CatalogQuery = "Crimson";
                await Assert.IsAssignableFrom<IAsyncRelayCommand>(EnterBinding(vm, "CatalogQuery").Command).ExecuteAsync(null);
                Assert.Equal(Item(game, "Crimson").CanonicalId, Assert.Single(vm.CatalogItems).Mod.CanonicalId);
                Assert.Contains("cached", vm.CatalogProviderSummary, StringComparison.OrdinalIgnoreCase);
                vm.CatalogQuery = "no-such-catalog-fixture";
                await vm.SearchCatalogCommand.ExecuteAsync(null);
                Assert.Empty(vm.CatalogItems);
                await vm.ClearCatalogSearchCommand.ExecuteAsync(null);
                Assert.Empty(vm.CatalogQuery);
                Assert.Equal(0, transport.Requests);
                Assert.Equal(2, vm.CatalogItems.Count);
            }
        });

    [Fact]
    public Task SharedBrowseCommandsPageLocalResultsAndRecoverProviderFailure() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var game = services.Paths.Game;
            var repository = new CatalogRepository(services.Database);
            await repository.UpsertSourceAsync("Fixture", CatalogComplianceFixture.Active("fixture"), ct);
            var items = Enumerable.Range(0, 1001)
                .Select(i => Cached(Item(game, $"Cache {i:D4}") with { Downloads = i }))
                .ToArray();
            await repository.UpsertBatchAsync(items.Select(item => (item,true)).ToArray(), ct);
            var first = Item(game, "Amber");
            var second = Item(game, "Jade");
            var last = Item(game, "Topaz");
            var provider = new CatalogSyncServiceTests.FakeProvider {
                SearchException = new HttpRequestException("offline fixture"),
                SearchResults = [first],
                BrowsePageFactory = cursor => cursor switch {
                    null => new([first], "next"), "next" => new([second], "last"), _ => new([last])
                }
            };
            using var vm = new MainWindowViewModel(services, new HttpClient(new NoNetwork()), [provider]);
            await vm.RefreshCatalogCommand.ExecuteAsync(null);
            Assert.Equal(1000, vm.CatalogItems.Count);
            Assert.Equal(Visibility.Visible, vm.CatalogProviderRetryVisibility);
            Assert.Equal(Visibility.Visible, vm.CatalogLoadMoreCachedVisibility);
            var before = provider.BrowsePageCalls;
            var sort = (ComboBox)XamlReader.Parse(
                MainWindowControl(element => element.Name.LocalName == "ComboBox" &&
                    element.Attribute("AutomationProperties.Name")?.Value == "Sort cached catalog results").ToString());
            sort.DataContext = vm;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind, ct);
            Assert.Equal(CatalogSortOrder.Default, sort.SelectedValue);
            sort.SelectedItem = Assert.Single(sort.Items.OfType<CatalogSortChoice>(), choice => choice.Order == CatalogSortOrder.Downloads);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind, ct);
            Assert.Equal(CatalogSortOrder.Downloads, vm.CatalogSort);
            for (var tick = 0; tick < 100 && vm.CatalogItems.FirstOrDefault()?.Name != "Cache 1000"; tick++)
                await Task.Delay(25, ct);
            Assert.Equal("Cache 1000", vm.CatalogItems[0].Name);
            await vm.LoadMoreCachedCatalogCommand.ExecuteAsync(null);
            Assert.Equal(before, provider.BrowsePageCalls);
            Assert.Equal(1001, vm.CatalogItems.Select(row => row.Mod.CanonicalId).Distinct().Count());
            Assert.Equal("Cache 0000", vm.CatalogItems[^1].Name);
            Assert.Equal(Visibility.Collapsed, vm.CatalogLoadMoreCachedVisibility);
            provider.SearchException = null;
            await vm.RefreshCatalogCommand.ExecuteAsync(null);
            Assert.Equal(Visibility.Collapsed, vm.CatalogProviderRetryVisibility);
            Assert.Equal(Visibility.Visible, vm.CatalogLoadMoreVisibility);
            await vm.LoadMoreCatalogCommand.ExecuteAsync(null);
            Assert.Equal("next", provider.LastCursor);
            Assert.NotNull(await repository.GetAsync(second.CanonicalId, ct));
            await vm.IndexAllAvailableModsCommand.ExecuteAsync(null);
            Assert.Equal("last", provider.LastCursor);
            Assert.NotNull(await repository.GetAsync(last.CanonicalId, ct));
            Assert.Equal(Visibility.Collapsed, vm.CatalogLoadMoreVisibility);
            vm.CatalogQuery = "Topaz";
            for (var tick = 0; tick < 100 && (vm.CatalogItems.Count != 1 || vm.CatalogItems[0].Mod.CanonicalId != last.CanonicalId); tick++)
                await Task.Delay(25, ct);
            Assert.Equal(last.CanonicalId, Assert.Single(vm.CatalogItems).Mod.CanonicalId);
            vm.CatalogQuery = "Amber";
            await Assert.IsAssignableFrom<IAsyncRelayCommand>(EnterBinding(vm, "CatalogQuery").Command).ExecuteAsync(null);
            Assert.Equal("Amber", provider.LastRequest?.Query);
            vm.SelectedCatalogItem = Assert.Single(vm.CatalogItems);
            provider.FileException = new HttpRequestException("offline file-list fixture");
            await vm.LoadCatalogFilesCommand.ExecuteAsync(null);
            Assert.Equal(Visibility.Visible, vm.CatalogFileRetryVisibility);
            Assert.Equal(first.CanonicalId, vm.SelectedCatalogItem!.Mod.CanonicalId);
            provider.FileException = null;
            await vm.LoadCatalogFilesCommand.ExecuteAsync(null);
            Assert.Equal("file-1", Assert.Single(vm.CatalogFiles).File.ProviderFileId);
            Assert.Null(vm.SelectedCatalogFile);
            await vm.InstallCatalogFileCommand.ExecuteAsync(null);
            Assert.Empty(await services.Database.GetModsAsync(ct));
            await vm.CheckCatalogUpdatesCommand.ExecuteAsync(null);
            Assert.Empty(vm.CatalogOriginStatuses);
        });

    [Fact]
    public Task BrowseProviderCategoryAndResetBindingsFilterOnlyTheLocalCache() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var game = services.Paths.Game;
            var repository = new CatalogRepository(services.Database);
            await repository.UpsertSourceAsync("Fixture Source", CatalogComplianceFixture.Active("fixture"), ct);
            await repository.UpsertSourceAsync("Offline Source", CatalogComplianceFixture.Active("offline"), ct);
            var armor = Item(game, "Armor") with { Category = "Heavy Armor" };
            var weapons = Item(game, "Weapons") with { Category = "Weapons" };
            var offline = CatalogSyncServiceTests.CreateMod("offline", "armored") with
                { GameId = game.Id, Name = "Offline Armor", Category = "Heavy Armor" };
            foreach (var mod in new[] { armor, weapons, offline })
                await repository.UpsertAsync(Cached(mod), ct);
            var noNetwork = new NoNetwork();
            using var vm = new MainWindowViewModel(services, new HttpClient(noNetwork), []);
            await vm.RefreshCatalogCommand.ExecuteAsync(null);
            Assert.Equal(3, vm.CatalogItems.Count);
            var source = (ComboBox)XamlReader.Parse(MainWindowControl(element =>
                element.Attribute("AutomationProperties.Name")?.Value == "Filter cached mods by provider").ToString());
            var category = (TextBox)XamlReader.Parse(MainWindowControl(element =>
                element.Attribute("AutomationProperties.Name")?.Value == "Category contains").ToString());
            var resetSource = MainWindowControl(element =>
                element.Attribute("AutomationProperties.Name")?.Value == "Reset catalog provider and category filters");
            resetSource.Attribute("Style")!.Remove();
            var reset = (Button)XamlReader.Parse(resetSource.ToString());
            source.DataContext = category.DataContext = reset.DataContext = vm;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind, ct);
            Assert.Equal("", source.SelectedValue);
            Assert.False(reset.IsEnabled);
            source.SelectedItem = Assert.Single(source.Items.OfType<KeyValuePair<string, string>>(), choice =>
                choice.Key == "offline" && choice.Value == "Offline Source");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind, ct);
            Assert.Equal("offline", vm.CatalogProviderId);
            for (var tick = 0; tick < 100 && vm.CatalogItems.Count != 1; tick++)
                await Task.Delay(25, ct);
            Assert.Equal(offline.CanonicalId, Assert.Single(vm.CatalogItems).Mod.CanonicalId);
            category.SetCurrentValue(TextBox.TextProperty, "Weapons");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind, ct);
            Assert.Equal("Weapons", vm.CatalogCategory);
            for (var tick = 0; tick < 100 && vm.CatalogItems.Count != 0; tick++)
                await Task.Delay(25, ct);
            Assert.Empty(vm.CatalogItems);
            Assert.Equal("No cached mods match these filters", vm.CatalogEmptyTitle);
            Assert.True(reset.IsEnabled);
            await Assert.IsAssignableFrom<IAsyncRelayCommand>(reset.Command).ExecuteAsync(null);
            Assert.Equal(3, vm.CatalogItems.Count);
            Assert.Equal("", source.SelectedValue);
            Assert.Equal("", category.Text);
            Assert.False(reset.IsEnabled);
            Assert.Equal(0, noNetwork.Requests);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RepeatedBrowseClicksRefuseAStoredCycleAndRetryAfterInterruptedWrite(bool interruptWrite) =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var game = services.Paths.Game;
            var seed = Item(game, "Seed");
            var accepted = Item(game, "Accepted");
            var invalid = Item(game, "Invalid cycle");
            var recovered = Item(game, "Recovered");
            var requestCursors = new List<string?>();
            var corrected = false;
            var provider = new CatalogSyncServiceTests.FakeProvider
            {
                BrowsePageFactory = cursor =>
                {
                    requestCursors.Add(cursor);
                    return cursor switch
                    {
                        null => new CatalogBrowsePage([seed], "a"),
                        "a" => new CatalogBrowsePage([accepted], "b"),
                        "b" when corrected => new CatalogBrowsePage([recovered]),
                        "b" => new CatalogBrowsePage([invalid], "a"),
                        _ => throw new InvalidDataException("Unexpected fixture cursor.")
                    };
                }
            };
            var transport = new NoNetwork();
            using var http = new HttpClient(transport);
            using var vm = new MainWindowViewModel(services, http, [provider]);
            await vm.RefreshCatalogCommand.ExecuteAsync(null);
            Assert.Equal(Visibility.Visible, vm.CatalogLoadMoreVisibility);
            Assert.Equal(seed.CanonicalId, Assert.Single(vm.CatalogItems).Mod.CanonicalId);

            var reopened = new CatalogRepository(new ManagerDatabase(services.Paths.DatabasePath));
            provider.Health = provider.Health with { RateLimit = provider.Health.RateLimit! with { HourlyRemaining = 30 } };
            if (interruptWrite)
            {
                await ExecuteSqlAsync("""
                    CREATE TRIGGER fixture_cursor_write_fault BEFORE UPDATE OF cursor ON catalog_sync_state
                    WHEN NEW.cursor = 'b'
                    BEGIN SELECT RAISE(ABORT, 'fixture interrupted cursor write'); END;
                    """);
                await vm.LoadMoreCatalogCommand.ExecuteAsync(null);
                Assert.Equal("a", await ReadCursorAsync());
                Assert.Null(await reopened.GetAsync(accepted.CanonicalId, ct));
                Assert.Equal(42, await ReadRateAsync());
                Assert.Contains("retry available", vm.CatalogStatusText, StringComparison.Ordinal);
                await ExecuteSqlAsync("DROP TRIGGER fixture_cursor_write_fault");
            }

            await vm.LoadMoreCatalogCommand.ExecuteAsync(null);
            Assert.Equal("b", await ReadCursorAsync());
            Assert.Equal(30, await ReadRateAsync());
            Assert.Contains(vm.CatalogItems, row => row.Mod.CanonicalId == accepted.CanonicalId);

            provider.Health = provider.Health with { RateLimit = provider.Health.RateLimit! with { HourlyRemaining = 20 } };
            await vm.LoadMoreCatalogCommand.ExecuteAsync(null);
            Assert.Equal("b", await ReadCursorAsync());
            Assert.Equal(30, await ReadRateAsync());
            Assert.Null(await reopened.GetAsync(invalid.CanonicalId, ct));
            Assert.DoesNotContain(vm.CatalogItems, row => row.Mod.CanonicalId == invalid.CanonicalId);
            Assert.Equal(Visibility.Visible, vm.CatalogLoadMoreVisibility);
            Assert.Contains("retry available", vm.CatalogStatusText, StringComparison.Ordinal);

            corrected = true;
            await vm.LoadMoreCatalogCommand.ExecuteAsync(null);
            Assert.Null(await ReadCursorAsync());
            Assert.Equal(20, await ReadRateAsync());
            Assert.Contains(vm.CatalogItems, row => row.Mod.CanonicalId == recovered.CanonicalId);
            Assert.Equal(Visibility.Collapsed, vm.CatalogLoadMoreVisibility);
            string?[] expectedCursors = interruptWrite ? [null, "a", "a", "b", "b"] : [null, "a", "b", "b"];
            Assert.Equal(expectedCursors, requestCursors);
            Assert.Equal(0, transport.Requests);

            async Task ExecuteSqlAsync(string sql)
            {
                await using var db = await services.Database.OpenAsync(ct);
                await using var command = db.CreateCommand();
                command.CommandText = sql;
                await command.ExecuteNonQueryAsync(ct);
            }

            async Task<string?> ReadCursorAsync()
            {
                await using var db = await new ManagerDatabase(services.Paths.DatabasePath).OpenAsync(ct);
                await using var command = db.CreateCommand();
                command.CommandText = "SELECT cursor FROM catalog_sync_state WHERE provider_id = 'fixture'";
                await using var rows = await command.ExecuteReaderAsync(ct);
                Assert.True(await rows.ReadAsync(ct));
                var cursor = rows.IsDBNull(0) ? null : rows.GetString(0);
                Assert.False(await rows.ReadAsync(ct));
                return cursor;
            }

            async Task<int> ReadRateAsync()
            {
                await using var db = await new ManagerDatabase(services.Paths.DatabasePath).OpenAsync(ct);
                await using var command = db.CreateCommand();
                command.CommandText = "SELECT hourly_remaining FROM catalog_rate_state WHERE provider_id = 'fixture'";
                await using var rows = await command.ExecuteReaderAsync(ct);
                Assert.True(await rows.ReadAsync(ct));
                var remaining = rows.GetInt32(0);
                Assert.False(await rows.ReadAsync(ct));
                return remaining;
            }
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task ExactFileAcquisitionPreservesIdentityAndRejectsUnexpectedSize(bool incorrectSize, bool incorrectHeader) =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var game = services.Paths.Game;
            var mod = Item(game, "Chosen");
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var entry = zip.CreateEntry("Mods/fixture-payload.bin").Open();
                entry.Write([3, 2, 1]);
            }
            var archive = buffer.ToArray();
            var file = new CatalogModFile("fixture",mod.ProviderModId,"exact-id","Chosen file","chosen.zip",
                CatalogFileCategory.Main,"1",archive.Length + (incorrectSize ? 9 : 0));
            var transport = new ArchiveTransport(archive, incorrectHeader);
            using var http = new HttpClient(transport);
            var origins = new InstalledCatalogOriginRepository(services.Database);
            var importer = new CatalogAcquisitionService(http, services.Importer, origins, services.Database,
                services.Hashing, Path.Combine(services.Paths.NextStateRoot, "DownloadTemp"), savedArchiveRoot: services.Paths.DownloadsRoot);
            var provider = new CatalogSyncServiceTests.FakeProvider();
            var assisted = await importer.AcquireAsync(provider,game,mod,file,ct);
            Assert.Equal(CatalogImportOutcomeKind.Assisted, assisted.Kind);
            Assert.Equal(new Uri(mod.SourceUrl), assisted.AssistedUri);
            Assert.Equal(0, transport.Requests);
            Assert.Empty(await origins.GetAllAsync(ct));
            provider.Acquisition = new(CatalogAcquisitionKind.Direct, new Uri("https://fixture.example.test/chosen.zip"), null, null, "fixture");
            await Assert.ThrowsAsync<InvalidDataException>(() => importer.AcquireAsync(provider,game,mod,file with { ProviderModId="other" },ct));
            Assert.Equal(0, transport.Requests);
            if (incorrectSize || incorrectHeader)
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => importer.AcquireAsync(provider,game,mod,file,ct));
                Assert.Empty(await services.Database.GetModsAsync(ct));
                Assert.Empty(await origins.GetAllAsync(ct));
                Assert.Empty(Directory.GetFiles(Path.Combine(services.Paths.NextStateRoot, "DownloadTemp"), "catalog-*"));
                Assert.Empty(Directory.GetFiles(services.Paths.DownloadsRoot, "*", SearchOption.AllDirectories));
                return;
            }
            var outcome = await importer.AcquireAsync(provider,game,mod,file,ct);
            Assert.Equal(CatalogImportOutcomeKind.Imported, outcome.Kind);
            var origin = Assert.Single(await origins.GetAllAsync(ct));
            Assert.Equal(file.ProviderFileId, origin.ProviderFileId);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(archive)), origin.ArchiveSha256, ignoreCase: true);
            var recorded = Assert.Single(await services.Database.GetModsAsync(ct));
            Assert.Equal(recorded.Id, origin.ModId);
            Assert.False(recorded.Enabled);
            Assert.Equal(1, transport.Requests);
        });

    [Fact]
    public Task Catalog_download_preflight_refuses_known_payload_before_staging_when_disk_space_is_insufficient() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var game = services.Paths.Game;
            var mod = Item(game, "Capacity guard");
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var entry = zip.CreateEntry("Mods/fixture.bin").Open();
                entry.Write([1, 2, 3]);
            }

            var archive = buffer.ToArray();
            var file = new CatalogModFile("fixture", mod.ProviderModId, "capacity-file",
                "Capacity guard archive", "chosen.zip", CatalogFileCategory.Main, "1", archive.Length);
            var provider = new CatalogSyncServiceTests.FakeProvider
            {
                Acquisition = new(CatalogAcquisitionKind.Direct,
                    new Uri("https://fixture.example.test/chosen.zip"), null, null, "fixture")
            };
            var transport = new ArchiveTransport(archive, incorrectHeader: false);
            using var http = new HttpClient(transport);
            var origins = new InstalledCatalogOriginRepository(services.Database);
            var stagingRoot = Path.Combine(services.Paths.NextStateRoot, "DownloadTemp");
            var importer = new CatalogAcquisitionService(
                http, services.Importer, origins, services.Database, services.Hashing,
                stagingRoot, savedArchiveRoot: services.Paths.DownloadsRoot,
                availableSpaceProvider: _ => 0);

            var error = await Assert.ThrowsAsync<IOException>(
                () => importer.AcquireAsync(provider, game, mod, file, ct));

            Assert.Contains("Not enough free disk space", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, transport.Requests);
            Assert.Empty(await services.Database.GetModsAsync(ct));
            Assert.Empty(await origins.GetAllAsync(ct));
            Assert.Empty(Directory.GetFiles(stagingRoot, "catalog-*"));
            Assert.Empty(Directory.GetFiles(services.Paths.DownloadsRoot, "*", SearchOption.AllDirectories));
        });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    public Task Unknown_length_catalog_stream_preserves_free_space_and_cleans_failed_staging(int allowedWrites) =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var game = services.Paths.Game;
            var mod = Item(game, "Unknown length capacity");
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var entry = zip.CreateEntry("Mods/fixture.bin", CompressionLevel.NoCompression).Open();
                entry.Write(new byte[256 * 1024]);
            }

            var archive = buffer.ToArray();
            var file = new CatalogModFile("fixture", mod.ProviderModId, "stream-capacity-file",
                "Unknown length archive", "chosen.zip", CatalogFileCategory.Main, "1", null);
            var provider = new CatalogSyncServiceTests.FakeProvider
            {
                Acquisition = new(CatalogAcquisitionKind.Direct,
                    new Uri("https://fixture.example.test/chosen.zip"), null, null, "fixture")
            };
            var transport = new ArchiveTransport(archive, incorrectHeader: false, omitLength: true);
            using var http = new HttpClient(transport);
            var origins = new InstalledCatalogOriginRepository(services.Database);
            var stagingRoot = Path.Combine(services.Paths.NextStateRoot, "DownloadTemp");
            var queries = 0;
            var importer = new CatalogAcquisitionService(
                http, services.Importer, origins, services.Database, services.Hashing,
                stagingRoot, savedArchiveRoot: services.Paths.DownloadsRoot,
                availableSpaceProvider: _ => ++queries <= allowedWrites || allowedWrites < 0
                    ? 256L * 1024 * 1024 + 128 * 1024
                    : 256L * 1024 * 1024);

            if (allowedWrites < 0)
            {
                var outcome = await importer.AcquireAsync(provider, game, mod, file, ct);
                Assert.Equal(CatalogImportOutcomeKind.Imported, outcome.Kind);
                // The source returns short fragments; capacity queries are bounded
                // by the 128 KiB output chunks, not the number of network reads.
                Assert.Equal((archive.Length + 128 * 1024 - 1) / (128 * 1024), queries);
                Assert.Single(await services.Database.GetModsAsync(ct));
                var origin = Assert.Single(await origins.GetAllAsync(ct));
                Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(archive)), origin.ArchiveSha256, ignoreCase: true);
                var saved = Assert.Single(Directory.GetFiles(services.Paths.DownloadsRoot, "*", SearchOption.AllDirectories));
                Assert.Equal(archive, await File.ReadAllBytesAsync(saved, ct));
            }
            else
            {
                var error = await Assert.ThrowsAsync<IOException>(
                    () => importer.AcquireAsync(provider, game, mod, file, ct));
                Assert.Contains("Not enough free disk space", error.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(allowedWrites + 1, queries);
                Assert.Empty(await services.Database.GetModsAsync(ct));
                Assert.Empty(await origins.GetAllAsync(ct));
                Assert.Empty(Directory.GetFiles(services.Paths.DownloadsRoot, "*", SearchOption.AllDirectories));
            }

            Assert.Equal(1, transport.Requests);
            Assert.Empty(Directory.GetFiles(stagingRoot, "catalog-*"));
        });

    private sealed class UnknownLengthArchiveStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override bool CanSeek => false;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 4093)], cancellationToken);
    }

    private sealed class ArchiveTransport(byte[] bytes, bool incorrectHeader, bool omitLength = false) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://fixture.example.test/chosen.zip",request.RequestUri!.AbsoluteUri);
            Requests++;
            HttpContent content = omitLength
                ? new StreamContent(new UnknownLengthArchiveStream(bytes))
                : new ByteArrayContent(bytes);
            if (omitLength) Assert.Null(content.Headers.ContentLength);
            if (incorrectHeader) content.Headers.ContentLength = bytes.Length + 3;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage=request, Content=content });
        }
    }

    private static CachedCatalogMod Cached(CatalogMod mod) => new(mod, new(DateTimeOffset.UtcNow));
    private static CatalogMod Item(GameProfile game, string name) =>
        CatalogSyncServiceTests.CreateMod("fixture", game.Id + "-" + name.Replace(' ', '-')) with { GameId = game.Id, Name = name };

    private static XElement MainWindowControl(Func<XElement, bool> predicate)
    {
        var path = new DirectoryInfo(AppContext.BaseDirectory);
        while (path is not null && !File.Exists(Path.Combine(path.FullName, "MhwModManager.sln"))) path = path.Parent;
        var source = XDocument.Load(Path.Combine(path!.FullName, "src", "MhwModManager.App", "MainWindow.xaml"));
        return source.Descendants().Single(predicate);
    }

    private static (TextBox Field, ICommand Command) EnterBinding(MainWindowViewModel vm, string property)
    {
        var input = MainWindowControl(e => e.Name.LocalName == "TextBox" &&
            ((string?)e.Attribute("Text"))?.StartsWith("{Binding " + property + ",", StringComparison.Ordinal) == true);
        var field = (TextBox)XamlReader.Parse(input.ToString());
        field.DataContext = vm;
        var enter = Assert.Single(field.InputBindings.OfType<KeyBinding>());
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        Assert.Equal(Key.Enter, enter.Key);
        Assert.Equal(ModifierKeys.None, enter.Modifiers);
        return (field, Assert.IsAssignableFrom<ICommand>(enter.Command));
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            throw new InvalidOperationException("Unexpected external request from isolated catalog test");
        }
    }
}
