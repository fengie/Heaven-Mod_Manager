using MhwModManager.App.ViewModels;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class NestedReviewInventoryTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("nested-review-").FullName;
    private readonly GameProfile game = GameProfile.Generic("stellar-blade","Test",Path.Combine(Path.GetTempPath(),"elsewhere"),
        "Game.exe","mods",nexusGameDomain:"stellarblade") with { AdapterId="unreal-paks",ModRootRelativePath=@"SB\Content\Paks" };

    private ModDescriptor Source(string name, bool review, params string[] files)
    {
        var path = Path.Combine(GameModStorage.Resolve(home,game).InstalledRoot,name);
        Directory.CreateDirectory(path);
        foreach (var file in files) File.WriteAllText(Path.Combine(path,file),"fixture");
        return new ModDescriptor(name,name,name,path,!review,1) { RequiresLayoutReview = review };
    }

    private static ModRowViewModel Row(ModDescriptor mod) =>
        new(new LogicalModFamily(mod.Id,mod.Name,mod.Name,[mod],null),() => { });

    [Fact]
    public Task DashboardReviewShowsUnindexedSetsAlongsideTheirCollection() =>
        IsolatedWpfSession.RunAsync(async (services, _) =>
        {
            services.Settings.Update(settings => settings.BackgroundMetadataRefreshEnabled = false);
            using var vm = new MainWindowViewModel(services);
            try
            {
                var held = Row(Source("collection", true));
                var tracked = Row(Source("collection/active", false, "live.pak"));
                var rows = (System.Collections.IList)vm.LibraryView.SourceCollection;
                foreach (var row in new[] { held, tracked })
                {
                    vm.Mods.Add(row);
                    rows.Add(row);
                }
                var pair = new NestedReviewItem("path", "coat", "Review · missing PAK", ["coat.utoc", "coat.ucas"], false);
                rows.Add(pair);
                vm.SearchText = "old query";
                vm.ShowLibraryReviewsCommand.Execute(null);

                Assert.Equal("LayoutReview", vm.ModViewMode);
                Assert.Equal(1, vm.LayoutReviewCount);
                Assert.Equal(new object[] { held, pair }, vm.LibraryView.Cast<object>());
                vm.SearchText = "coat";
                vm.SubmitModSearchCommand.Execute(null);
                Assert.Same(pair, vm.SelectedLibraryItem);
                Assert.Same(pair, Assert.Single(vm.LibraryView.Cast<object>()));
                vm.ModViewMode = "Enabled";
                Assert.Empty(vm.LibraryView.Cast<object>());
                Assert.False(vm.HasStagedChanges);
            }
            finally { await vm.StopPageReadsAsync(); }
        });

    [Fact]
    public void MixedParentReportsLeftoversWithoutDuplicatingTrackedOrHiddenChildren()
    {
        var parent = Source("New folder",true,"coat.pak","coat.utoc","coat.ucas","notes.txt");
        var active = Source("New folder/group/tracked",false,"coat.pak","coat.utoc","coat.ucas");
        var hidden = Source("New folder/held",false,"copy.pak");
        Source("New folder/loose",false,"coat.utoc","coat.ucas");
        var found = NestedReviewInventory.Read(home,game,[game],[parent,active],[parent,active,hidden],TestContext.Current.CancellationToken);
        var review = Assert.Single(found);
        Assert.Equal(1,review.OtherFiles);
        var row = Row(parent);
        var child = Row(active);
        var items = MainWindowViewModel.ProjectNestedReviews([row,child],found);
        Assert.Equal(2,items.Length);
        Assert.Contains("1 tracked",row.DisplayName);
        Assert.Contains("2 sets",row.FamilyHint);
        Assert.False(row.CanStage);
        Assert.True(child.StagedEnabled);
        Assert.False(child.HasStagedChanges);
        Assert.Equal(3,Assert.Single(items,i=>i.Complete).Files.Length);
        var pair = Assert.Single(items,i=>!i.Complete);
        Assert.Contains("missing PAK",pair.Reason);
        Assert.True(MainWindowViewModel.MatchesNestedReview(pair,"All frameworks","All categories","Issues","coat"));
        Assert.False(MainWindowViewModel.MatchesNestedReview(pair,"CNS","All categories","All",""));
        var newlyTracked = Row(Source("New folder/loose",false));
        Assert.Empty(MainWindowViewModel.ProjectNestedReviews([row,child,newlyTracked],found));
        Assert.Empty(MainWindowViewModel.ProjectNestedReviews([row],found));
        Assert.Equal("New folder",row.DisplayName);
    }

    [Fact]
    public void SeparateBranchesWithSameStemRemainSeparateAndDoNotCrossGameRoots()
    {
        var parent = Source("Collection",true);
        var active = Source("Collection/active",false,"x.pak");
        Source("Collection/A",false,"sample.pak");
        Source("Collection/B",false,"sample.ucas","sample.utoc");
        var ct = TestContext.Current.CancellationToken;
        var rows = NestedReviewInventory.Read(home,game,[game],[parent,active],[],ct);
        Assert.Equal(2,Assert.Single(rows).Items.Length);
        Assert.Empty(NestedReviewInventory.Read(home,game,[game with { GameRoot=parent.SourcePath }],[parent,active],[],ct));
        Assert.Empty(NestedReviewInventory.Read(home,game,[game],[parent],[],ct));
    }

    public void Dispose() => Directory.Delete(home,true);
}
