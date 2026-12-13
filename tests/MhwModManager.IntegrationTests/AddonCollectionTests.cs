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
