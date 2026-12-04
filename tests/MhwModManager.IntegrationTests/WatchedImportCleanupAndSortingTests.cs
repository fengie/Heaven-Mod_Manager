using System.ComponentModel;
using System.IO.Compression;
using System.Reflection;
using MhwModManager.App.ViewModels;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class WatchedImportCleanupAndSortingTests
{
    [Fact]
    public Task PageShutdownWaitsForAFormerIntakeWatcherStillStopping() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled = false };
            using var lifetime = new CancellationTokenSource();
            var workerExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            var watchers = (IDictionary<string, (CancellationTokenSource, Task)>)
                typeof(MainWindowViewModel).GetField("intakeWatchers", privateInstance)!.GetValue(vm)!;
            var folder = services.Paths.ToolRoot;
            watchers.Add(folder, (lifetime, workerExited.Task));
            var removedWatcher = (Task)typeof(MainWindowViewModel).GetMethod("StopIntakeWatcherAsync", privateInstance)!
                .Invoke(vm, [folder])!;
            Assert.True(lifetime.IsCancellationRequested);
            Assert.Empty(watchers);

            var stopped = vm.StopPageReadsAsync();
            try
            {
                Assert.False(stopped.IsCompleted);
            }
            finally
            {
                workerExited.TrySetResult();
                await removedWatcher.WaitAsync(ct);
                await stopped.WaitAsync(ct);
            }
        });

    [Fact]
    public async Task WatchedPackagesAreMovedOnlyAfterTheirCopiesAreRouted()
    {
        var ct = TestContext.Current.CancellationToken;
        using var lifetime = new IntakeFixture();
        var zip = lifetime.CreateArchive("World Armor.zip", "nativePC/pl/world-armor.bin");
        var original = File.ReadAllBytes(zip);
        var unpacked = Directory.CreateDirectory(Path.Combine(lifetime.Watched, "Unpacked World Armor"));
        var payload = CreatePayload(unpacked.FullName, "nativePC/pl/unpacked.bin");
        var ambiguous = lifetime.CreateArchive("Unknown.zip", "unrecognized/file.bin");
        var unrelated = CreatePayload(lifetime.Watched, "README unrelated.txt");
        var workshop = Path.Combine(lifetime.Watched, "SteamLibrary", "steamapps", "workshop", "content");
        var steamPayload = CreatePayload(workshop, "582010/123/nativePC/pl/steam.bin");
        Assert.Throws<InvalidDataException>(() => lifetime.Sorter.AddSource(workshop));

        var scan = await lifetime.Sorter.ScanAsync(archiveRoutedSources: true, ct);
        Assert.True(scan.Routed == 2, string.Join(Environment.NewLine, scan.Items));
        Assert.Equal(2, scan.ArchivedSources);
        Assert.True(File.Exists(ambiguous));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(steamPayload));
        Assert.False(File.Exists(zip));
        Assert.False(Directory.Exists(unpacked.FullName));

        var recoveredArchive = Assert.Single(scan.Items, item => item.SourcePath == zip).ArchivedSourcePath!;
        var recoveredFolder = Assert.Single(scan.Items, item => item.SourcePath == unpacked.FullName).ArchivedSourcePath!;
        Assert.Equal(original, File.ReadAllBytes(recoveredArchive));
        Assert.Equal(new byte[] { 4, 8, 15 }, File.ReadAllBytes(Path.Combine(recoveredFolder,
            Path.GetRelativePath(unpacked.FullName, payload))));
        var inbox = GameModStorage.Resolve(lifetime.ManagerHome, lifetime.Game).InboxRoot;
        Assert.Equal(original, File.ReadAllBytes(Assert.Single(Directory.EnumerateFiles(inbox, "*.zip"))));
        var copiedFolder = Assert.Single(Directory.EnumerateDirectories(inbox),
            directory => Path.GetFileName(directory).StartsWith("Unpacked World Armor", StringComparison.Ordinal));
        Assert.Equal(new byte[] { 4, 8, 15 }, File.ReadAllBytes(Path.Combine(copiedFolder,
            Path.GetRelativePath(unpacked.FullName, payload))));

        var second = await lifetime.Sorter.ScanAsync(archiveRoutedSources: true, ct);
        Assert.Equal(0, second.Routed);
        Assert.Equal(0, second.ArchivedSources);
        Assert.Equal(0, second.AlreadyPresent);
        Assert.Equal(original, File.ReadAllBytes(recoveredArchive));
    }

    [Fact]
    public async Task ABlockedMovePreservesTheSourceAndRetriesAfterItsReceiptExists()
    {
        var ct = TestContext.Current.CancellationToken;
        using var lifetime = new IntakeFixture();
        var zip = lifetime.CreateArchive("Retry World.zip", "nativePC/pl/retry.bin");
        var original = File.ReadAllBytes(zip);
        var archiveRoot = CreatePayload(lifetime.Watched, GameModIntakeService.ProcessedSourceFolder);

        var blocked = await lifetime.Sorter.ScanAsync(archiveRoutedSources: true, ct);
        Assert.Equal(1, blocked.Routed);
        Assert.Equal(0, blocked.ArchivedSources);
        Assert.Contains(blocked.Items, item => item.Status == GameModIntakeStatus.NeedsReview &&
            item.SourcePath == zip && item.Reason.Contains("original could not be moved", StringComparison.Ordinal));
        Assert.Equal(original, File.ReadAllBytes(zip));

        File.Delete(archiveRoot);
        var recovered = await lifetime.Sorter.ScanAsync(archiveRoutedSources: true, ct);
        Assert.Equal(0, recovered.Routed);
        Assert.Equal(1, recovered.AlreadyPresent);
        Assert.Equal(1, recovered.ArchivedSources);
        Assert.False(File.Exists(zip));
        Assert.Equal(original, File.ReadAllBytes(Assert.Single(recovered.Items).ArchivedSourcePath!));
    }

    [Fact]
    public async Task ManualIntakeAndWatchedRootsRetainTheirOriginals()
    {
        var ct = TestContext.Current.CancellationToken;
        using var lifetime = new IntakeFixture();
        var zip = lifetime.CreateArchive("Manual World.zip", "nativePC/pl/manual.bin");
        var manual = await lifetime.Sorter.ImportPathAsync(zip, ct);
        Assert.Equal(1, manual.Routed);
        Assert.Equal(0, manual.ArchivedSources);
        Assert.True(File.Exists(zip));
        File.Delete(zip);

        var rootPayload = CreatePayload(lifetime.Watched, "nativePC/pl/root.bin");
        var scan = await lifetime.Sorter.ScanAsync(archiveRoutedSources: true, ct);
        Assert.Equal(1, scan.Routed);
        Assert.Equal(0, scan.ArchivedSources);
        Assert.True(File.Exists(rootPayload));
    }

    [Fact]
    public Task ModsViewSortsDatabaseDatesAndNumericSizesIndependentlyOfLoadOrder() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var older = new ModDescriptor("older", "Zed", "Zed", Path.Combine(services.Paths.ModsRoot, "older"), false, 12);
            var newer = new ModDescriptor("newer", "Alpha", "Alpha", Path.Combine(services.Paths.ModsRoot, "newer"), true, 4);
            await services.Database.UpsertModAsync(older, ct);
            await services.Database.UpsertModAsync(newer, ct);
            await using (var database = await services.Database.OpenAsync(ct))
            await using (var command = database.CreateCommand())
            {
                command.CommandText = """
                    UPDATE mods SET imported_at=CASE id
                        WHEN 'older' THEN '2022-11-02T00:00:00Z'
                        WHEN 'newer' THEN '2025-01-10T00:00:00Z'
                    END WHERE id IN ('older', 'newer')
                    """;
                Assert.Equal(2, await command.ExecuteNonQueryAsync(ct));
            }
            // Upserting an existing catalog entry preserves the original import time.
            await services.Database.UpsertModAsync(older, ct);
            await services.Database.ReplaceModFilesAsync(older.Id,
                [new(older.Id, @"nativePC\pl\big.bin", new string('a', 64), null, 10240, DateTimeOffset.UtcNow, FileClass.GameData)], ct);
            await services.Database.ReplaceModFilesAsync(newer.Id,
                [new(newer.Id, @"nativePC\pl\small.bin", new string('b', 64), null, 999, DateTimeOffset.UtcNow, FileClass.GameData)], ct);

            using var vm = new MainWindowViewModel(services);
            vm.BackgroundMetadataRefreshEnabled = false;
            try
            {
                var reload = typeof(MainWindowViewModel).GetMethod("ReloadMods", BindingFlags.Instance | BindingFlags.NonPublic)!;
                await (Task)reload.Invoke(vm, [ct, true])!;
                void VerifyOrder(string property, ListSortDirection direction, params string[] expected)
                {
                    using (vm.LibraryView.DeferRefresh())
                    {
                        vm.LibraryView.SortDescriptions.Clear();
                        vm.LibraryView.SortDescriptions.Add(new SortDescription(property, direction));
                    }
                    Assert.Equal(expected, vm.LibraryView.OfType<ModRowViewModel>().Select(row => row.DisplayName));
                }

                VerifyOrder(nameof(ModRowViewModel.DisplayName), ListSortDirection.Ascending, "Alpha", "Zed");
                VerifyOrder(nameof(ModRowViewModel.ImportedAt), ListSortDirection.Ascending, "Zed", "Alpha");
                VerifyOrder(nameof(ModRowViewModel.ImportedAt), ListSortDirection.Descending, "Alpha", "Zed");
                VerifyOrder(nameof(ModRowViewModel.IndexedSizeBytes), ListSortDirection.Ascending, "Alpha", "Zed");
                VerifyOrder(nameof(ModRowViewModel.IndexedSizeBytes), ListSortDirection.Descending, "Zed", "Alpha");
                Assert.Equal(0, vm.StagedCount);
                var stored = (await services.Database.GetModsAsync(ct)).ToDictionary(mod => mod.Id);
                Assert.Equal((older.Enabled, older.Priority), (stored[older.Id].Enabled, stored[older.Id].Priority));
                Assert.Equal((newer.Enabled, newer.Priority), (stored[newer.Id].Enabled, stored[newer.Id].Priority));
                Assert.Equal(2022, stored[older.Id].ImportedAt?.Year);
            }
            finally { await vm.StopPageReadsAsync(); }
        });

    private static string CreatePayload(string parent, string relative)
    {
        var path = Path.Combine(parent, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [4, 8, 15]);
        return path;
    }

    private sealed class IntakeFixture : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("manager-watched-cleanup-");
        public string ManagerHome { get; }
        public string Watched { get; }
        public GameProfile Game { get; }
        public GameModIntakeService Sorter { get; }

        public IntakeFixture()
        {
            ManagerHome = Path.Combine(root.FullName, "Manager");
            Game = GameProfile.MonsterHunterWorld(Path.Combine(root.FullName, "World"));
            Watched = Directory.CreateDirectory(Path.Combine(root.FullName, "Downloads")).FullName;
            Sorter = new GameModIntakeService(ManagerHome, Path.Combine(ManagerHome, "State"), () => [Game]);
            Sorter.AddSource(Watched);
        }

        public string CreateArchive(string name, string entry)
        {
            var path = Path.Combine(Watched, name);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using var payload = zip.CreateEntry(entry).Open();
            payload.Write(new byte[] { 4, 8, 15 });
            return path;
        }

        public void Dispose() => root.Delete(recursive: true);
    }
}
