using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using MhwModManager.Storage;
using MhwModManager.Filesystem;
using MhwModManager.Automation;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class StellarLibraryWorkflowTests
{
    private static readonly string[] Extensions = [".pak", ".utoc", ".ucas"];

    [Theory]
    [InlineData(1)]
    [InlineData(25)]
    public Task OptionalOutfitsRequireChoiceEvenDuringPartialDiscovery(int count) =>
        IsolatedWpfSession.RunAsync(async (s, ct) =>
        {
            s.Settings.Update(settings => settings.BackgroundMetadataRefreshEnabled = false);
            // The generic session uses a scratch mods directory. Real shelf inspection
            // requires the registered per-game installed root, even for a disposable game.
            var game = s.Paths.Game;
            var installed = GameModStorage.Resolve(s.Paths.ToolRoot,game).InstalledRoot;
            var intake = new GameModIntakeService(s.Paths.ToolRoot,s.Paths.StateRoot,()=>[game]);
            var catalog = new CatalogService(s.Database,s.Scanner,installed,
                inspectShelf:(dir,token)=>intake.InspectManagedShelf(dir,game,token),
                discoverChildren:(dir,token)=>intake.SelectableManagedFolders(dir,game,token));
            s = s with { Catalog = catalog, Paths = s.Paths with { ModsRoot = installed } };
            for (var i = 0; i < count; i++)
            {
                var dir = Directory.CreateDirectory(Path.Combine(s.Paths.ModsRoot, "Collection", $"Option{i}", "Set_01_Addons"));
                for (var j = 0; j < Extensions.Length; j++)
                    await File.WriteAllBytesAsync(Path.Combine(dir.FullName,$"costume{i}_P" + Extensions[j]),
                        UnrealPackageFixtures.NestedMember(i + 1,j),ct);
            }
            await s.Catalog.RefreshFoldersAsync(ct);
            var pending = (await s.Database.GetSettingsByPrefixAsync("discovery.pending:",ct)).Values.ToArray();
            Assert.NotEmpty(pending);
            Assert.Equal(0,await MainWindowViewModel.ApplyDiscoveredAsync(s,pending,ct));
            Assert.Empty((await s.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);
            await s.Catalog.RefreshFoldersAsync(ct);
            Assert.Empty(await new ManagerDatabase(s.Paths.DatabasePath).GetSettingsByPrefixAsync("discovery.pending:",ct));
            Assert.Equal(0,await MainWindowViewModel.ApplyDiscoveredAsync(s,pending,ct));
            var mods = await s.Database.GetModsAsync(ct);
            Assert.Equal(count,mods.Count);
            Assert.All(mods, m => Assert.False(m.Enabled));
            // Exercise the selector's existing exclusion contract independently of the UI command.
            // A retained explicit choice is allowed. Other optional packages cannot be inferred.
            var selector = new AutoPopulateService(s.PlannerSnapshots, s.Planner, s.Dependencies,
                s.Paths.GameRoot, game, s.Blobs, s.Scanner);
            foreach (var preferred in new[] { Array.Empty<string>(), new[] { mods[^1].Id } })
            {
                var excluded = mods.Where(m => LogicalModFamilies.RequiresAddonChoice(game, m) &&
                    !preferred.Contains(m.Id, PathRules.Comparer)).Select(m => m.Id).ToArray();
                var preview = await selector.BuildAsync(preferred, excluded, ct);
                Assert.Equal(preferred, preview.State.Where(pair => pair.Value.Enabled).Select(pair => pair.Key));
                Assert.All(mods, m => Assert.Equal(m.Priority, preview.State[m.Id].Priority));
                Assert.Empty((await s.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);
            }
            var files = await s.Database.GetModFilesAsync(ct);
            var families = LogicalModFamilies.Build(mods,files,s.Paths.Game);
            var family = Assert.Single(families);
            var row = new ModRowViewModel(family,()=>{});
            Assert.False(row.HasStagedChanges);
            row.Parts[0].Enabled=true;
            Assert.Single(row.StagedChanges());
            row.DiscardStaged();
            Assert.False(row.HasStagedChanges);
            using var vm = new MainWindowViewModel(s) { RememberLastTab = false, ConfirmBeforeApply = false };
            try
            {
                vm.Mods.Add(row);
                row.Parts[^1].Enabled=true;
                await vm.PreviewApplyCommand.ExecuteAsync(null);
                Assert.Empty((await s.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);
                await vm.ApplyCommand.ExecuteAsync(null);
                var deployed = (await s.PlannerSnapshots.LoadAsync(ct)).CurrentManifest;
                Assert.Equal(3,deployed.Count);
                Assert.All(deployed.Keys, path=>Assert.True(File.Exists(s.Executor.Destination(path))));
                var undo = await s.Executor.UndoLastAsync(ct);
                Assert.True(undo.Success,undo.Message);
                Assert.All(deployed.Keys,path=>Assert.False(File.Exists(s.Executor.Destination(path))));
                Assert.Equal(count * 3,Directory.EnumerateFiles(s.Paths.ModsRoot,"*_P.*",SearchOption.AllDirectories).Count());
            }
            finally { await vm.StopPageReadsAsync(); }
        }, DiscoveredGameProfiles.Load().Single(game=>game.Id=="stellar-blade"));
}
