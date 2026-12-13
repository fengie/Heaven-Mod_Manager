using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class ParameterChoiceRowTests
{
    private static readonly string[] Ordered = ["low A","high A","low B","high B","Extra"];
    private static readonly string[] Selected = ["high A","low B","Extra"];

    private static ModDescriptor Part(string id, string? group, bool enabled = false) =>
        new(id, id, id, id + ".pak", enabled, 10, "authored:settings",
            FamilyRole: group is null ? "Optional" : "Option")
        { ChoiceGroup = group, AuthoredPartLabel = id };

    private static ModRowViewModel Row(params ModDescriptor[] members) =>
        new(new LogicalModFamily("set", "set", "Settings", members, null), () => { });

    [Fact]
    public void ParentCannotSilentlyStageOnlyTheExtra()
    {
        var row = Row(Part("low A","A"), Part("low B","B"), Part("high A","A"),
            Part("high B","B"), Part("Extra",null));
        row.StagedEnabled = true;
        Assert.Empty(row.StagedChanges());
        Assert.False(row.CanStage);
        Assert.True(row.CanEditParts);
        Assert.Contains("4 options", row.FamilyHint);
        Assert.Contains("2 groups", row.FamilyHint);
        Assert.Contains("1 extra", row.FamilyHint);
        Assert.Equal(Ordered, row.Parts.Select(p=>p.Label));
        row.Parts[0].Enabled = row.Parts[2].Enabled = row.Parts[4].Enabled = true;
        row.Parts[1].Enabled = true;
        Assert.Equal(Selected, row.Parts.Where(p=>p.Enabled).Select(p=>p.Label));
        row.DiscardStaged();
        Assert.Empty(row.StagedChanges());
        Assert.All(row.Parts, p=>Assert.False(p.Enabled));
    }

    [Fact]
    public void ExistingSelectionsSurviveParentClickAndDiscard()
    {
        var row = Row(Part("A","A",true), Part("B","B",true), Part("Extra",null));
        row.StagedEnabled = false;
        Assert.Empty(row.StagedChanges());
        row.Parts[^1].Enabled = true;
        Assert.Single(row.StagedChanges());
        row.DiscardStaged();
        Assert.Equal(2,row.StagedEnabledMembers);
        Assert.False(row.Parts[^1].Enabled);
    }

    [Fact]
    public void OrdinaryBaseAndOptionalPackageKeepTheirControls()
    {
        var row = Row(Part("Base",null) with { FamilyRole = "Main" }, Part("Extra",null));
        Assert.True(row.CanStage);
        row.StagedEnabled = true;
        Assert.Equal(2,row.StagedEnabledMembers);
    }
}
