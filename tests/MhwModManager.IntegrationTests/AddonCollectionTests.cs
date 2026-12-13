using MhwModManager.App;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Data;
using System.Xml.Linq;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class AddonCollectionTests
{
    private static readonly GameProfile Game = GameProfile.Generic("stellar-blade","Stellar Blade",Path.GetTempPath(),
        "Game.exe","mods",nexusGameDomain:"stellarblade") with { AdapterId="unreal-paks",ModRootRelativePath=@"SB\Content\Paks" };

    private static ModDescriptor Package(int n, string root = "Set") =>
        new($"id{n}", "Set_01_Addons", "Set_01_Addons",
            Path.Combine(Path.GetTempPath(),root,$"Option{n}","Set_01_Addons"),n%2==0,n);

    private static readonly string[] Extensions = ["pak","utoc","ucas"];
    private static IEnumerable<ModFileDescriptor> Trio(ModDescriptor m) =>
        Extensions.Select(ext => new ModFileDescriptor(m.Id,
            $@"root\SB\Content\Paks\~mods\{m.Id}_P.{ext}","",null,10,DateTimeOffset.UnixEpoch,FileClass.Other));

    [Fact]
    public void RepeatedAddonFoldersExposeNamedIndependentOptionsWithNoImplicitStage()
    {
        var mods = Enumerable.Range(1,25).Select(i => Package(i)).ToArray();
        var family = Assert.Single(LogicalModFamilies.Build(mods,mods.SelectMany(Trio).ToArray(),Game));
        var row = new ModRowViewModel(family,()=>{});
        Assert.Equal(25,row.Parts.Select(p=>p.Label).Distinct().Count());
        Assert.False(row.CanStage);
        Assert.True(row.CanEditParts);
        Assert.Equal(12,row.AppliedEnabledMembers);
        row.StagedEnabled = true;
        Assert.False(row.HasStagedChanges);
        var part = Assert.Single(row.Parts,p=>p.Label=="Option1");
        part.Enabled=true;
        Assert.Equal("id1",Assert.Single(row.StagedChanges()).Key);
        var restored = new ModRowViewModel(family,()=>{},row.ExpandStage());
        Assert.Equal("id1",Assert.Single(restored.StagedChanges()).Key);
        restored.DiscardStaged();
        Assert.False(restored.HasStagedChanges);
        Assert.Equal(12,restored.StagedEnabledMembers);
    }

    private static IEnumerable<DependencyObject> VisualChildren(DependencyObject parent)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent,i);
            yield return child;
            foreach (var descendant in VisualChildren(child)) yield return descendant;
        }
    }

    [Fact]
    public Task RevealClippedSearchMatchKeepsAllChoices() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            var mods = Enumerable.Range(1,25).Select(i => Package(i)).ToArray();
            var family = Assert.Single(LogicalModFamilies.Build(mods,mods.SelectMany(Trio).ToArray(),Game));
            var row = new ModRowViewModel(family,()=>{});
            row.Parts.First().Enabled = !row.Parts.First().Enabled;
            var before = row.ExpandStage().ToArray();
            Assert.Null(MainWindow.MatchingPart(row,"   "));
            Assert.Null(MainWindow.MatchingPart(row,"absent"));
            Assert.Equal("Option2",MainWindow.MatchingPart(row," option2 ")?.Label);
            var last = row.Parts.Last();
            var match = MainWindow.MatchingPart(row,last.Label);
            Assert.Same(last,match);
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName,"MhwModManager.sln"))) root = root.Parent;
            Assert.NotNull(root);
            var template = XDocument.Load(Path.Combine(root.FullName,"src","MhwModManager.App","MainWindow.xaml"))
                .Descendants().Single(e => (string?)e.Attribute("ItemsSource") == "{Binding Parts}");
            template.SetAttributeValue(XNamespace.Xmlns+"x","http://schemas.microsoft.com/winfx/2006/xaml");
            var panel = (ItemsControl)System.Windows.Markup.XamlReader.Parse(template.ToString());
            panel.DataContext = row;
            using var host = new HwndSource(new HwndSourceParameters("Component search",350,100)
                { WindowStyle = unchecked((int)0x80000000) });
            var viewer = new ScrollViewer { Content = panel, Height = 100, Width = 350 };
            host.RootVisual = viewer;
            viewer.UpdateLayout();
            var target = Assert.IsType<ContentPresenter>(panel.ItemContainerGenerator.ContainerFromItem(last));
            Assert.True(target.TranslatePoint(new Point(),viewer).Y > viewer.ActualHeight);
            MainWindow.RevealPart(panel,last);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            viewer.UpdateLayout();
            var box = Assert.Single(VisualChildren(target).OfType<CheckBox>());
            const double rounding = 1e-6;
            Assert.InRange(box.TranslatePoint(new Point(),viewer).Y,-rounding,viewer.ActualHeight-box.ActualHeight+rounding);
            Assert.Equal(before,row.ExpandStage().ToArray());
        });

    [Fact]
    public Task SelectedCollectionReportsActualPackageChangesWithoutBulkEnablingParts() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled = false };
            var mods = Enumerable.Range(1,25).Select(i => Package(i)).ToArray();
            var family = Assert.Single(LogicalModFamilies.Build(mods,mods.SelectMany(Trio).ToArray(),Game));
            var row = new ModRowViewModel(family,()=>{});
            vm.Mods.Add(row);
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName,"MhwModManager.sln"))) root = root.Parent;
            Assert.NotNull(root);
            var button = XDocument.Load(Path.Combine(root.FullName,"src","MhwModManager.App","MainWindow.xaml"))
                .Descendants().Single(e => (string?)e.Attribute("Click") == "OnDeselectAllMods");
            Assert.Equal("{Binding HasLibrarySelection}",(string?)button.Attribute("IsEnabled"));
            var deselect = new Button { DataContext = vm };
            deselect.SetBinding(Button.IsEnabledProperty,new Binding(nameof(vm.HasLibrarySelection)));
            Assert.False(deselect.IsEnabled);
            vm.ReplaceBulkSelection(new[] { row });
            Assert.Contains("1 selected",vm.BulkSelectionSummary);
            Assert.Contains("Choose parts",vm.BulkSelectionSummary);
            Assert.True(deselect.IsEnabled);
            Assert.True(vm.HasLibrarySelection);
            Assert.False(vm.HasBulkSelection);
            await vm.EnableSelectedCommand.ExecuteAsync(new[] { row });
            Assert.False(row.HasStagedChanges);
            row.SetMemberEnabled("id1",true);
            row.SetMemberEnabled("id2",false);
            Assert.Equal(row.AppliedEnabledMembers,row.StagedEnabledMembers);
            Assert.Contains("2 packages pending",vm.BulkSelectionSummary);
            vm.ReplaceBulkSelection(Array.Empty<object>());
            Assert.False(vm.HasLibrarySelection);
            Assert.False(deselect.IsEnabled);
            Assert.Contains("0 selected",vm.BulkSelectionSummary);
            Assert.Contains("2 packages pending",vm.BulkSelectionSummary);
            row.DiscardStaged();
            Assert.DoesNotContain("packages pending",vm.BulkSelectionSummary);
            var staged = row.ExpandStage().ToDictionary(pair => pair.Key,pair => pair.Value);
            staged["id2"] = (true,99);
            row.ApplyProfileState(staged);
            Assert.Contains("1 package pending",vm.BulkSelectionSummary);
            row.ApplyProfileState(mods.ToDictionary(mod => mod.Id,mod => (!mod.Enabled,mod.Priority)));
            Assert.Contains("25 packages pending",vm.BulkSelectionSummary);
            row.DiscardStaged();
            var single = new ModDescriptor("single","single","Single",services.Paths.ModsRoot,false,5);
            var eligible = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([single])),()=>{});
            vm.Mods.Add(eligible);
            var mixed = new object[] { row, eligible, new MhwModManager.Filesystem.ExternalLibraryReference("ref","Ref","External",[]) };
            await vm.EnableSelectedCommand.ExecuteAsync(mixed);
            Assert.Contains("3 selected",vm.BulkSelectionSummary);
            Assert.Contains("1 read-only",vm.BulkSelectionSummary);
            Assert.Contains("1 eligible for bulk changes",vm.BulkSelectionSummary);
            Assert.Contains("1 package pending",vm.BulkSelectionSummary);
            Assert.False(row.HasStagedChanges);
            Assert.True(eligible.HasStagedChanges);
            ct.ThrowIfCancellationRequested();
        });

    [Fact]
    public void SimilarNamesDoNotMergeAcrossCollectionsOrOverrideExplicitChoices()
    {
        var mods = new[] {Package(1),Package(2,"Other"),Package(3) with { FamilyId="owned" },
            Package(4) with { RequiresLayoutReview=true },Package(5) with { ChoiceGroup="one" }};
        Assert.DoesNotContain(LogicalModFamilies.Build(mods,mods.SelectMany(Trio).ToArray(),Game),f=>f.AddonLabels!=null);
    }

    [Fact]
    public void IncompleteSetsOrCollidingTargetsStaySeparate()
    {
        var mods = new[] {Package(1),Package(2)};
        var files = mods.SelectMany(Trio).ToArray();
        Assert.DoesNotContain(LogicalModFamilies.Build(mods,files[..^1],Game),f=>f.AddonLabels!=null);
        var same = files.Select(f=>f with {Path=f.Path.Replace("id2","id1",StringComparison.Ordinal)}).ToArray();
        Assert.DoesNotContain(LogicalModFamilies.Build(mods,same,Game),f=>f.AddonLabels!=null);
    }
}
