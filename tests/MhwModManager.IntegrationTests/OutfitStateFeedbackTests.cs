using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class OutfitStateFeedbackTests
{
    private static readonly string[] Sources = ["A","B"];
    [Fact]
    public void SplitPartialAndUnavailableProvidersRemainDistinct()
    {
        var a = new MhwModManager.Storage.ArmorOutfitOption("model","a","A","body",2,1,true);
        var b = a with { ModId="b", IsPreferred=false };
        Assert.Equal("Mixed",CoveragePageViewModel.OutfitStatus([a,b]));
        Assert.Equal("Partial",CoveragePageViewModel.OutfitStatus([a]));
        Assert.Equal("Pick inactive",CoveragePageViewModel.OutfitStatus([a with { WinningFiles=0 },b]));
        Assert.Equal("Available / off",CoveragePageViewModel.OutfitStatus([b with { WinningFiles=0 }]));
        Assert.Equal("Unmodded",CoveragePageViewModel.OutfitStatus([]));
    }

    [Fact]
    public Task EqualBytesStillChangeTheRenderedWinnerAndPreference() =>
        IsolatedWpfSession.RunAsync(async (s,ct) =>
        {
            const string model = "pl007_0000";
            var copy = Environment.GetEnvironmentVariable("MHW_TEST_OUTFIT_COPY");
            var files = new Dictionary<string,byte[]>();
            if (copy is null)
                files.Add(@"nativePC\pl\f_equip\pl007_0000\body\mod\body.mod3", [1,2,3]);
            else
            {
                foreach (var file in Directory.EnumerateFiles(copy,"*",SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(copy,file);
                    Assert.True(PathRules.TryGetArmorComponent(relative,out var id,out _) && id==model);
                    files.Add(relative,await File.ReadAllBytesAsync(file,ct));
                }
                Assert.Equal(18,files.Count);
            }
            foreach (var id in Sources)
            {
                var source = Path.Combine(s.Paths.ModsRoot,id);
                foreach (var (target,bytes) in files)
                {
                    var path = Path.Combine(source,target);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await File.WriteAllBytesAsync(path,bytes,ct);
                }
                var mod = new ModDescriptor(id,id,id=="A"?"Named outfit":"Imported Manual Install 2026-09-29 110911",
                    source,id=="A",10);
                await s.Database.UpsertModAsync(mod,ct);
                await s.Scanner.CaptureAsync(mod,ct);
            }
            var initial = await s.PlannerSnapshots.LoadAsync(ct);
            Assert.True((await s.Executor.ApplyAsync(s.Planner.Build(initial),"baseline",ct:ct)).Success);
            using var vm = new MainWindowViewModel(s) { BackgroundMetadataRefreshEnabled=false,ConfirmBeforeApply=false };
            foreach (var family in LogicalModFamilies.Build(initial.Mods,initial.Files,s.Paths.Game))
                vm.Mods.Add(new ModRowViewModel(family,()=>{}));
            await vm.Coverage.RefreshAsync(true,ct);
            var row = vm.OutfitRows.First(r=>r.ModelId==model);
            vm.SelectedOutfit = row;
            var grid = ReadColumns();
            grid.ItemsSource = new[] { row };
            grid.SelectedItem = row;
            using var host = new HwndSource(new HwndSourceParameters("Outfit results")
                { Width=900,Height=180,WindowStyle=0 }) { RootVisual=grid };
            async Task Check(string status)
            {
                await grid.Dispatcher.InvokeAsync(grid.UpdateLayout,DispatcherPriority.ApplicationIdle,ct);
                Assert.Same(row,vm.SelectedOutfit);
                Assert.Same(row,grid.SelectedItem);
                var winner = Assert.Single(row.Options,o=>o.WinningFiles>0);
                Assert.Equal(files.Count,winner.WinningFiles);
                Assert.Equal(winner.DisplayName,Assert.IsType<TextBlock>(grid.Columns[0].GetCellContent(row)).Text);
                Assert.Equal(status,Assert.IsType<TextBlock>(grid.Columns[1].GetCellContent(row)).Text);
                foreach (var (target,bytes) in files)
                    Assert.Equal(bytes,await File.ReadAllBytesAsync(s.Executor.Destination(target),ct));
            }
            await Check("Load order");
            foreach (var id in Sources.Reverse())
            {
                await vm.ChooseOutfitCommand.ExecuteAsync(row.Options.Single(o=>o.ModId==id));
                Assert.Equal(id,Assert.Single(row.Options,o=>o.IsPreferred).ModId);
                Assert.Equal(id,Assert.Single(row.Options,o=>o.WinningFiles>0).ModId);
                Assert.Contains("identical",vm.OutfitFeedback);
                await Check(id=="B" ? "Preferred #2" : "Preferred #1");
                var revision = s.Executor.CommittedFileRevision;
                await vm.ChooseOutfitCommand.ExecuteAsync(row.Options.Single(o=>o.ModId==id));
                Assert.Contains("already preferred",vm.OutfitFeedback);
                Assert.Equal(revision,s.Executor.CommittedFileRevision);
            }
            await vm.ClearOutfitChoiceCommand.ExecuteAsync(row);
            Assert.False(row.HasPreference);
            await Check("Load order");

            // A stale selection may disappear during refresh even after the journal commits.
            vm.SelectedOutfit = new OutfitRow("Removed alias",model,2,"","",null,"");
            await vm.ChooseOutfitCommand.ExecuteAsync(row.Options.Single(o=>o.ModId=="B"));
            Assert.Contains("Could not confirm",vm.OutfitFeedback);
            Assert.Contains("History",vm.OutfitFeedback);
            Assert.DoesNotContain("Outfit applied",vm.OutfitFeedback);
            Assert.Contains("Could not confirm",vm.StatusText);
            Assert.StartsWith("Changing armor outfit failed",vm.FooterText);
            Assert.Empty(s.Database.GetPendingModIds());
            Assert.Equal("B",Assert.Single(row.Options,o=>o.IsPreferred).ModId);
        },DiscoveredGameProfiles.Load().Single(p=>p.IsMonsterHunterWorld));

    private static DataGrid ReadColumns()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName,"MhwModManager.sln"))) dir=dir.Parent;
        Assert.NotNull(dir);
        var doc = XDocument.Load(Path.Combine(dir.FullName,"src","MhwModManager.App","MainWindow.xaml"));
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var columns = doc.Descendants(w+"DataGrid.Columns").Single(c=>c.Elements().Any(e=>
            (string?)e.Attribute("Binding")=="{Binding WinningPieces}"));
        var grid = new XElement(w+"DataGrid",new XAttribute("IsReadOnly",true),
            new XAttribute("AutoGenerateColumns",false),new XElement(w+"DataGrid.Columns",
            columns.Elements().Where(e=>(string?)e.Attribute("Header") is "MODS" or "STATUS")));
        return (DataGrid)XamlReader.Parse(grid.ToString());
    }
}
