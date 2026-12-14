using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Linq;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class SelectiveFamilyTests
{
    private static readonly string[] Packages = ["Base", "Patch", "Independent"];

    [Fact]
    public Task MixedConflictOnlyLinksExplicitlyCheckedSources() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            const string path = @"nativePC\npc\sample\body\mod\body.mod3";
            using var vm = new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled = false };
            try
            {
                foreach (var id in Packages)
                {
                    var folder = Path.Combine(services.Paths.ModsRoot, id);
                    var file = Path.Combine(folder, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    await File.WriteAllTextAsync(file, id, ct);
                    var mod = new ModDescriptor(id, id, id, folder, false, vm.Mods.Count * 10);
                    await services.Database.UpsertModAsync(mod, ct);
                    await services.Scanner.CaptureAsync(mod, ct);
                    vm.Mods.Add(new ModRowViewModel(LogicalModFamilies.Build([mod]).Single(), () => { }));
                }
                await vm.EnableSelectedCommand.ExecuteAsync(vm.Mods.ToArray());
                var staged = vm.Mods.SelectMany(r => r.StagedChanges()).OrderBy(x => x.Key).ToArray();
                Assert.Equal(3, staged.Length);
                var main = new ConflictOptionRow("Base", "Base", null, "", ["Base"]);
                var peers = new ConflictOptionRow("Peers", "Peers", null, "", ["Patch", "Independent"]);
                var row = new ConflictRow(path, path, [path], 1, default, "", default, 0, "", [main, peers]);
                vm.Conflicts.ReplaceAll([row]);
                vm.SelectedConflict = row;
                vm.BeginChainConflictFamilyCommand.Execute(main);
                Assert.Equal(2, vm.AddonCandidates.Length);
                Assert.All(vm.AddonCandidates, option => Assert.False(option.Included));
                await vm.SaveFamilyLinksCommand.ExecuteAsync(null);
                Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).Rules);
                vm.AddonCandidates.Last().Included = true;
                vm.CancelFamilyPickerCommand.Execute(null);
                Assert.Empty(vm.AddonCandidates);
                vm.BeginChainConflictFamilyCommand.Execute(main);
                Assert.All(vm.AddonCandidates, option => Assert.False(option.Included));
                vm.AddonCandidates.Last().Included = true;
                vm.SelectedConflict = null;
                await vm.SaveFamilyLinksCommand.ExecuteAsync(null);
                Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).Rules);
                vm.SelectedConflict = row;
                vm.BeginChainConflictFamilyCommand.Execute(main);
                var root = new DirectoryInfo(AppContext.BaseDirectory);
                while (root != null && !File.Exists(Path.Combine(root.FullName, "MhwModManager.sln"))) root = root.Parent;
                Assert.NotNull(root);
                var xaml = XDocument.Load(Path.Combine(root.FullName, "src", "MhwModManager.App", "MainWindow.xaml"));
                var template = xaml.Descendants().Single(e => (string?)e.Attribute("ItemsSource") == "{Binding AddonCandidates}");
                var list = (ItemsControl)System.Windows.Markup.XamlReader.Parse(template.ToString());
                var host = new Window { DataContext = vm, Content = list, ShowActivated = false,
                    Width = 500, Height = 320, ShowInTaskbar = false, Opacity = 0 };
                try
                {
                    host.Show();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    host.UpdateLayout();
                    Assert.Equal(2, list.Items.Count);
                    foreach (var candidate in vm.AddonCandidates)
                    {
                        var presenter = Assert.IsType<ContentPresenter>(list.ItemContainerGenerator.ContainerFromItem(candidate));
                        var checkbox = Assert.IsType<CheckBox>(System.Windows.Media.VisualTreeHelper.GetChild(presenter, 0));
                        Assert.False(checkbox.IsChecked);
                        if (candidate.Package.Id == "Patch")
                            ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(checkbox)).Toggle();
                    }
                    Assert.Equal("Patch", Assert.Single(vm.AddonCandidates, o => o.Included).Package.Id);
                }
                finally { host.Close(); }
                await vm.SaveFamilyLinksCommand.ExecuteAsync(null);
                var snapshot = await services.PlannerSnapshots.LoadAsync(ct);
                var link = Assert.Single(snapshot.Rules);
                Assert.Equal("Patch", link.WinnerModId);
                Assert.Equal("manual:base", snapshot.Mods.Single(m => m.Id == "Base").FamilyId);
                Assert.Equal("manual:base", snapshot.Mods.Single(m => m.Id == "Patch").FamilyId);
                Assert.Null(snapshot.Mods.Single(m => m.Id == "Independent").FamilyId);
                Assert.All(snapshot.Mods, m => Assert.False(m.Enabled));
                Assert.Equal(staged, vm.Mods.SelectMany(r => r.StagedChanges()).OrderBy(x => x.Key).ToArray());
                await vm.PreviewApplyCommand.ExecuteAsync(null);
                Assert.Contains(vm.PendingReviewRows, r => r.Action == "Blocked");
                var patch = vm.Mods.SelectMany(r => r.Parts).Single(p => p.MemberId == "Patch");
                await vm.SeparateCheckedAddonAsync(patch);
                var restored = await services.PlannerSnapshots.LoadAsync(ct);
                Assert.Empty(restored.Rules);
                Assert.StartsWith("manual:split:", restored.Mods.Single(m => m.Id == "Patch").FamilyId);
                Assert.Null(restored.Mods.Single(m => m.Id == "Independent").FamilyId);
                Assert.Equal(staged, vm.Mods.SelectMany(r => r.StagedChanges()).OrderBy(x => x.Key).ToArray());
                Assert.False(File.Exists(Path.Combine(services.Paths.GameRoot, path)));
            }
            finally { await vm.StopPageReadsAsync(); }
        }, GameProfile.MonsterHunterWorld(Path.GetTempPath()));
}
