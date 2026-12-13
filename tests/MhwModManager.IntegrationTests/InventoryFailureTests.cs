using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using MhwModManager.App;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using MhwModManager.Diagnostics;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class InventoryFailureTests
{
    [Fact]
    public Task FailedRescanHidesStaleOutfitsReportsTheFailureAndRecovers() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var game = services.Paths.Game;
            var folder = Directory.CreateDirectory(Path.Combine(
                GameModStorage.Resolve(services.Paths.ToolRoot, game).InstalledRoot, "Collection"));
            File.WriteAllText(Path.Combine(folder.FullName, "blue.dekcns.json"),
                """[{"UniqueFitID":"Ocean","DisplayName":"Blue","OutfitPaths":["x"]}]""");
            var mod = new ModDescriptor("collection", "Collection", "Collection", folder.FullName, false, 1);
            await services.Database.UpsertModAsync(mod, ct);
            using var vm = new MainWindowViewModel(services);
            var row = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([mod])), () => { });
            vm.Mods.Add(row);
            using var host = new HwndSource(new HwndSourceParameters("Inventory failure")
                { Width = 620, Height = 220, WindowStyle = 0 });
            var alert = new OperationFailureAlert();
            var surface = new Grid { Children = { alert } };
            host.RootVisual = surface;
            alert.Observe(services.Telemetry);
            var failures = new List<OperationFailure>();
            services.Telemetry.OperationFailed += failures.Add;
            var scan = typeof(MainWindowViewModel).GetMethod("ScanLocalModInventoryAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            Task Refresh(CancellationToken token) => (Task)scan.Invoke(vm, [true, token])!;
            await Refresh(ct);
            Assert.Single(vm.LibraryView.OfType<CnsLibraryRow>());
            Assert.Equal("1 managed · 1 read-only", vm.LibraryCountLabel);
            await Refresh(new CancellationToken(true));
            Assert.Empty(failures);
            Assert.Single(vm.LibraryView.OfType<CnsLibraryRow>());

            vm.SelectedLibraryItem = Assert.Single(vm.LibraryView.OfType<CnsLibraryRow>());
            File.WriteAllText(Path.Combine(folder.FullName, "blue.dekcns.json"),
                """[{"UniqueFitID":"Ocean","DisplayName":"Azure","OutfitPaths":["x"]}]""");
            var lockedPath = Path.Combine(folder.FullName, "locked.dekcns.json");
            var secondPath = Path.Combine(folder.FullName, "second.dekcns.json");
            using (File.Open(secondPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (File.Open(lockedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await Refresh(ct);
                var partial = Assert.Single(failures);
                Assert.True(partial.ReportSaved);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                surface.Measure(new Size(620, 220));
                surface.Arrange(new Rect(0, 0, 620, 220));
                surface.UpdateLayout();
                Assert.True(alert.IsVisible);
                Assert.True(alert.Details.ActualHeight > 0);
                Assert.Contains("Checking installed files failed", alert.Details.Text);
                Assert.Contains(partial.Id, alert.Details.Text);
                Assert.DoesNotContain(folder.FullName, alert.Details.Text);
                Assert.Contains("ERROR", vm.LocalModInventoryStatus);
                Assert.Contains(partial.Id, vm.LocalModInventoryStatus);
                var updated = Assert.Single(vm.LibraryView.OfType<CnsLibraryRow>(), item => item.Key == "Ocean");
                Assert.Equal("Azure", updated.Title);
                Assert.Same(updated, vm.SelectedLibraryItem);
                vm.SelectedLibraryItem = Assert.Single(vm.LibraryView.OfType<CnsLibraryRow>(), item => item.Key == lockedPath);
                Assert.Equal(2, vm.LibraryView.OfType<CnsLibraryRow>().Count(item => item.NeedsReview));
            }
            File.Delete(lockedPath);
            File.Delete(secondPath);
            await Refresh(ct);
            Assert.DoesNotContain("ERROR", vm.LocalModInventoryStatus);
            Assert.Null(vm.SelectedLibraryItem);
            Assert.Single(failures);
            failures.Clear();

            vm.SelectedLibraryItem = Assert.Single(vm.LibraryView.OfType<CnsLibraryRow>());
            await using var connection = await services.Database.OpenAsync(ct);
            await using var sql = connection.CreateCommand();
            sql.CommandText = "ALTER TABLE mod_provenance RENAME TO offline_provenance";
            await sql.ExecuteNonQueryAsync(ct);
            await Refresh(ct);
            var failure = Assert.Single(failures);
            Assert.True(failure.ReportSaved);
            Assert.Contains(failure.Id, vm.LocalModInventoryStatus);
            Assert.Empty(vm.LibraryView.OfType<CnsLibraryRow>());
            Assert.Null(vm.SelectedLibraryItem);
            Assert.Equal("1 mod", vm.LibraryCountLabel);
            Assert.DoesNotContain("CNS collection", row.FamilyHint);
            Assert.Same(row, Assert.Single(vm.LibraryView.OfType<ModRowViewModel>()));
            sql.CommandText = "SELECT operation_id FROM error_reports WHERE operation_id = $id";
            sql.Parameters.AddWithValue("$id", failure.Id);
            Assert.Equal(failure.Id, await sql.ExecuteScalarAsync(ct));

            sql.Parameters.Clear();
            sql.CommandText = "ALTER TABLE offline_provenance RENAME TO mod_provenance";
            await sql.ExecuteNonQueryAsync(ct);
            await Refresh(ct);
            Assert.Single(failures);
            Assert.Single(vm.LibraryView.OfType<CnsLibraryRow>());
            Assert.Equal("1 managed · 1 read-only", vm.LibraryCountLabel);
            Assert.DoesNotContain(failure.Id, vm.LocalModInventoryStatus);
            Assert.False(row.StagedEnabled);
            Assert.False(vm.HasStagedChanges);
        }, GameProfile.Generic("stellar-blade", "Stellar Blade", Path.GetTempPath(), "Game.exe", "mods",
            nexusGameDomain: "stellarblade") with { AdapterId = "unreal-paks", ModRootRelativePath = @"SB\Content\Paks" });
}
