using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Linq;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class PendingOutfitReviewTests
{
    private static readonly string[] Sources = ["Amber", "Blue", "Copy"];
    [Fact]
    public Task CompatibleBulkSelectionKeepsTheLibraryOpen() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled = false };
            try
            {
                foreach (var id in Sources)
                {
                    var folder = Path.Combine(services.Paths.ModsRoot, id);
                    var path = Path.Combine(folder, "nativePC", "npc", id, "body.mod3");
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await File.WriteAllTextAsync(path, id, ct);
                    var mod = new ModDescriptor(id, id, id, folder, false, 10);
                    await services.Database.UpsertModAsync(mod, ct);
                    await services.Scanner.CaptureAsync(mod, ct);
                }
                // Opening Mods starts real folder discovery. Finish registering every
                // fixture first so discovery cannot claim a partially seeded source.
                vm.SelectedTab = 1;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                while (vm.PageReadsInProgress) await Task.Delay(10, deadline.Token);
                Assert.Equal(Sources.Length, vm.Mods.Count);
                await vm.EnableSelectedCommand.ExecuteAsync(vm.Mods.ToArray());
                Assert.Equal(1, vm.SelectedTab);
                Assert.False(vm.HasPendingReview);
                Assert.All(vm.Mods, row => Assert.True(row.StagedEnabled));
                Assert.All(await services.Database.GetModsAsync(ct), mod => Assert.False(mod.Enabled));
            }
            finally { await vm.StopPageReadsAsync(); }
        }, GameProfile.MonsterHunterWorld(Path.GetTempPath()));

    [Fact]
    public Task StageAllGroupsByModelAndPreservesBothPackagesUntilApply() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            const string target = @"nativePC\pl\f_equip\pl046_0000\body\mod\body.mod3";
            const string second = @"nativePC\pl\f_equip\pl007_0000\body\mod\body.mod3";
            const string npc = @"nativePC\npc\sample\body\mod\body.mod3";
            using var vm = new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled = false, ConfirmBeforeApply = false };
            foreach (var id in Sources)
            {
                var folder = Path.Combine(services.Paths.ModsRoot, id);
                foreach (var path in (string[])[target, second, npc])
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, path))!);
                    await File.WriteAllTextAsync(Path.Combine(folder, path), id == "Copy" ? "Amber" : id, ct);
                }
                var mod = new ModDescriptor(id, id, id, folder, false, id == "Copy" ? 5 : id == "Amber" ? 10 : 20);
                await services.Database.UpsertModAsync(mod, ct);
                await services.Scanner.CaptureAsync(mod, ct);
                vm.Mods.Add(new ModRowViewModel(LogicalModFamilies.Build([mod]).Single(), () => { }));
            }
            await vm.EnableSelectedCommand.ExecuteAsync(vm.Mods.ToArray());
            Assert.Equal(0, vm.SelectedTab);
            Assert.True(vm.CanReviewOutfits, vm.PlanPreviewText + vm.StatusText);
            Assert.True(vm.HasPendingReview);
            Assert.Equal(2, vm.PendingOutfits.Length);
            Assert.True(vm.HasFileDecisions);
            Assert.All(vm.PendingOutfits, row => { Assert.Null(row.Choice); Assert.Contains("Blue", row.Suggestion); });
            Assert.Contains("1 of 2", vm.DecisionProgress);
            await vm.SaveOutfitWinnersCommand.ExecuteAsync(null);
            Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).ArmorOutfitChoices);
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName,"MhwModManager.sln"))) root = root.Parent;
            Assert.NotNull(root);
            var template = XDocument.Load(Path.Combine(root.FullName,"src","MhwModManager.App","MainWindow.xaml"))
                .Descendants().Single(e => (string?)e.Attribute("ItemsSource") == "{Binding ActiveDecision.Options}");
            var panel = (ItemsControl)System.Windows.Markup.XamlReader.Parse(template.ToString());
            var host = new Window { Content = panel, DataContext = vm, Width = 500, Height = 300,
                ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            try
            {
                host.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                host.UpdateLayout();
                var stale = vm.ActiveDecision!.Options.First();
                foreach (var row in vm.PendingOutfits)
                {
                    Assert.Same(row, vm.ActiveDecision);
                    Assert.Equal(2, panel.Items.Count);
                    Assert.Contains("2 identical sources", row.Options.Single(o => o.Id == "Amber").Label);
                    var option = row.Options.Single(o => o.Id == (row.Model == "pl046_0000" ? "Amber" : "Blue"));
                    var presenter = Assert.IsType<ContentPresenter>(panel.ItemContainerGenerator.ContainerFromItem(option));
                    var button = Assert.IsType<Button>(System.Windows.Media.VisualTreeHelper.GetChild(presenter, 0));
                    Assert.Same(vm.ChooseProviderCommand, button.Command);
                    Assert.Same(option, button.CommandParameter);
                    ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(button)).Invoke();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    host.UpdateLayout();
                    Assert.Same(option, row.Choice);
                    vm.ChooseProviderCommand.Execute(stale);
                }
                Assert.True(vm.DecisionsComplete);
                Assert.Null(vm.ActiveDecision);
                vm.PreviousDecisionCommand.Execute(null);
                Assert.Same(vm.PendingOutfits.Last(), vm.ActiveDecision);
                Assert.False(vm.DecisionsComplete);
                vm.NextDecisionCommand.Execute(null);
                Assert.True(vm.DecisionsComplete);
                Assert.Contains("Amber", vm.DecisionSummary);
                Assert.Contains("Blue", vm.DecisionSummary);
                Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).ArmorOutfitChoices);
            }
            finally { host.Close(); }
            await vm.SaveOutfitWinnersCommand.ExecuteAsync(null);
            Assert.StartsWith("Saved 2", vm.OutfitReviewResult + vm.StatusText);
            Assert.All(vm.Mods, m => Assert.True(m.StagedEnabled));
            Assert.All(await services.Database.GetModsAsync(ct), m => Assert.False(m.Enabled));
            Assert.False(File.Exists(Path.Combine(services.Paths.GameRoot, target)));
            Assert.True(vm.ReviewingFiles, vm.OutfitReviewResult);
            Assert.Contains(npc, vm.ActiveDecision!.Paths);
            vm.ChooseProviderCommand.Execute(vm.ActiveDecision.Options.Single(o => o.Id == "Blue"));
            await vm.SaveOutfitWinnersCommand.ExecuteAsync(null);
            Assert.DoesNotContain(vm.PendingReviewRows, r => r.Action == "Blocked");
            await vm.ApplyCommand.ExecuteAsync(null);
            Assert.Equal("Amber", await File.ReadAllTextAsync(Path.Combine(services.Paths.GameRoot, target), ct));
            Assert.Equal("Blue", await File.ReadAllTextAsync(Path.Combine(services.Paths.GameRoot, second), ct));
            Assert.Equal("Blue", await File.ReadAllTextAsync(Path.Combine(services.Paths.GameRoot, npc), ct));
            Assert.True((await services.Executor.UndoLastAsync(ct)).Success);
            Assert.True((await services.Executor.UndoLastAsync(ct)).Success);
            Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).ExactWinners);
            Assert.False(File.Exists(Path.Combine(services.Paths.GameRoot, target)));
            Assert.True((await services.Executor.UndoLastAsync(ct)).Success);
            Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).ArmorOutfitChoices);
        }, GameProfile.MonsterHunterWorld(Path.GetTempPath()));
}
