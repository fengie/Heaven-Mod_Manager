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
    private static readonly string[] Sources = ["Amber", "Blue"];
    [Fact]
    public Task StageAllGroupsByModelAndPreservesBothPackagesUntilApply() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            const string target = @"nativePC\pl\f_equip\pl046_0000\body\mod\body.mod3";
            const string second = @"nativePC\pl\f_equip\pl007_0000\body\mod\body.mod3";
            using var vm = new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled = false, ConfirmBeforeApply = false };
            foreach (var id in Sources)
            {
                var folder = Path.Combine(services.Paths.ModsRoot, id);
                foreach (var path in (string[])[target, second])
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, path))!);
                    await File.WriteAllTextAsync(Path.Combine(folder, path), id, ct);
                }
                var mod = new ModDescriptor(id, id, id, folder, false, id == "Amber" ? 10 : 20);
                await services.Database.UpsertModAsync(mod, ct);
                await services.Scanner.CaptureAsync(mod, ct);
                vm.Mods.Add(new ModRowViewModel(LogicalModFamilies.Build([mod]).Single(), () => { }));
            }
            await vm.EnableSelectedCommand.ExecuteAsync(vm.Mods.ToArray());
            await vm.PreviewApplyCommand.ExecuteAsync(null);
            Assert.True(vm.CanReviewOutfits, vm.PlanPreviewText + vm.StatusText);
            await vm.ReviewOutfitsCommand.ExecuteAsync(null);
            Assert.Equal(2, vm.PendingOutfits.Length);
            Assert.True(vm.HasFileDecisions);
            await vm.SuggestOutfitWinnersCommand.ExecuteAsync(null);
            Assert.All(vm.PendingOutfits, row => Assert.Equal("Blue", row.Choice?.Id));
            Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).ArmorOutfitChoices);
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName,"MhwModManager.sln"))) root = root.Parent;
            Assert.NotNull(root);
            var template = XDocument.Load(Path.Combine(root.FullName,"src","MhwModManager.App","MainWindow.xaml"))
                .Descendants().Single(e => (string?)e.Attribute("ItemsSource") == "{Binding PendingOutfits}");
            var panel = (ItemsControl)System.Windows.Markup.XamlReader.Parse(template.ToString());
            var host = new Window { Content = panel, DataContext = vm, Width = 500, Height = 300,
                ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            try
            {
                host.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                host.UpdateLayout();
                foreach (var row in vm.PendingOutfits)
                {
                    var presenter = Assert.IsType<ContentPresenter>(panel.ItemContainerGenerator.ContainerFromItem(row));
                    var stack = Assert.IsType<StackPanel>(System.Windows.Media.VisualTreeHelper.GetChild(presenter, 0));
                    var picker = Assert.IsType<ComboBox>(stack.Children[1]);
                    Assert.Equal(2, picker.Items.Count);
                    picker.SelectedItem = row.Options.Single(o => o.Id == (row.Model == "pl046_0000" ? "Amber" : "Blue"));
                    Assert.Same(row.Choice, picker.SelectedItem);
                }
            }
            finally { host.Close(); }
            await vm.SaveOutfitWinnersCommand.ExecuteAsync(null);
            Assert.StartsWith("Saved 2", vm.OutfitReviewResult + vm.StatusText);
            Assert.All(vm.Mods, m => Assert.True(m.StagedEnabled));
            Assert.All(await services.Database.GetModsAsync(ct), m => Assert.False(m.Enabled));
            Assert.False(File.Exists(Path.Combine(services.Paths.GameRoot, target)));
            Assert.DoesNotContain(vm.PendingReviewRows, r => r.Action == "Blocked");
            await vm.ApplyCommand.ExecuteAsync(null);
            Assert.Equal("Amber", await File.ReadAllTextAsync(Path.Combine(services.Paths.GameRoot, target), ct));
            Assert.Equal("Blue", await File.ReadAllTextAsync(Path.Combine(services.Paths.GameRoot, second), ct));
            Assert.True((await services.Executor.UndoLastAsync(ct)).Success);
            Assert.False(File.Exists(Path.Combine(services.Paths.GameRoot, target)));
            Assert.True((await services.Executor.UndoLastAsync(ct)).Success);
            Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).ArmorOutfitChoices);
        }, GameProfile.MonsterHunterWorld(Path.GetTempPath()));
}
