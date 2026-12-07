using MhwModManager.Automation;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class NestedProjectCollectionTests
{
    [Theory]
    [InlineData("SB")]
    [InlineData("Project_Plague")]
    public void Project_qualified_collection_retains_mount_and_separates_complete_nested_children(string project)
    {
        var mount = project + "/Content/Paks/~mods/";
        string[] members =
        [
            mount + "Cloak/cloth.pak", mount + "Cloak/cloth.sig",
            mount + "Mask/inner/mask.pak", mount + "Mask/inner/mask.utoc", mount + "Mask/inner/mask.ucas",
            mount + "Broken/lost.ucas",
            mount + "Unassigned/unknown.pak", mount + "Unassigned/Engine.ini"
        ];
        var result = ModBoundaryDiscovery.Discover(members, "Collection");
        var good = result.Candidates.Where(candidate => candidate.Kind == ModBoundaryKind.FileSet).ToArray();
        Assert.Equal(2, good.Length);
        Assert.Equal(mount + "Cloak", good[0].RelativePath);
        Assert.Equal(mount + "Mask", good[1].RelativePath);
        Assert.Equal(members.Take(2).Order(StringComparer.OrdinalIgnoreCase), good[0].Files!);
        Assert.Equal(members.Skip(2).Take(3).Order(StringComparer.OrdinalIgnoreCase), good[1].Files!);
        Assert.All(good, candidate => Assert.Null(candidate.SourcePrefix));
        Assert.Equal(2, result.Candidates.Count(candidate => candidate.Kind == ModBoundaryKind.Review));
        Assert.Equal(members.Order(StringComparer.OrdinalIgnoreCase),
            result.Candidates.SelectMany(candidate => candidate.Files!).Order(StringComparer.OrdinalIgnoreCase));

        var reverse = ModBoundaryDiscovery.Discover(members.Reverse(), "Collection");
        Assert.Equal(result.Candidates.Select(candidate => (candidate.RelativePath, candidate.Kind)),
            reverse.Candidates.Select(candidate => (candidate.RelativePath, candidate.Kind)));
    }

    [Fact]
    public void Related_variants_and_case_colliding_children_are_not_automatically_split()
    {
        const string mount = "SB/Content/Paks/~mods/";
        var result = ModBoundaryDiscovery.Discover([
            mount + "Armor/armor.pak", mount + "armor/armor.sig",
            mount + "Costume/costume.pak", mount + "Costume Addon/addon.pak",
            mount + "Hat/hat.pak"
        ], "Collection");
        var routed = Assert.Single(result.Candidates, candidate => candidate.Kind == ModBoundaryKind.FileSet);
        Assert.Equal(mount + "Hat", routed.RelativePath);
        Assert.Equal(3, result.Candidates.Count(candidate => candidate.Kind == ModBoundaryKind.Review));
    }

    [Fact]
    public void Named_authored_package_and_ambiguous_multi_stem_child_remain_under_review()
    {
        const string mount = "SB/Content/Paks/~mods/";
        string[] members = [mount + "First/first.pak", mount + "Second/second.pak"];
        Assert.Equal(ModBoundaryKind.Review,
            Assert.Single(ModBoundaryDiscovery.Discover(members, "Author Outfit").Candidates).Kind);

        var collection = ModBoundaryDiscovery.Discover([
            mount + "First/first.pak", mount + "First/second.pak", mount + "Second/hat.pak"
        ], "Collection");
        Assert.Equal(mount + "First", Assert.Single(collection.Candidates,
            candidate => candidate.Kind == ModBoundaryKind.Review).RelativePath);
        Assert.Equal(mount + "Second", Assert.Single(collection.Candidates,
            candidate => candidate.Kind == ModBoundaryKind.FileSet).RelativePath);
    }

    [Fact]
    public void Nested_collection_wrapper_removal_keeps_the_project_mount()
    {
        const string wrapper = "Batch/Collection/";
        const string mount = "Project_Plague/Content/Paks/~mods/";
        var result = ModBoundaryDiscovery.Discover([
            wrapper + mount + "Cloak/cloak.pak", wrapper + mount + "Mask/mask.pak"
        ], "Batch");
        Assert.Equal(2, result.Candidates.Count);
        Assert.All(result.Candidates, candidate =>
        {
            Assert.Equal(ModBoundaryKind.FileSet, candidate.Kind);
            Assert.Equal("Batch/Collection", candidate.SourcePrefix);
            Assert.StartsWith(wrapper + mount, Assert.Single(candidate.Files!), StringComparison.Ordinal);
        });
    }
}
