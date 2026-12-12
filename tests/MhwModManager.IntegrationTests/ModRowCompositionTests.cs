using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class ModRowCompositionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Inferred_texture_is_not_an_activation_dependency(bool textureEnabled)
    {
        static ModDescriptor Source(string id, string title, bool enabled, int priority) =>
            new(id, title, title, "Installed/" + title + "-1234-1-0-1766850951-" + new string('a', 64), enabled, priority);
        var main = Source("armor", "Winter", false, 10) with { FamilyId = "manual:local-1", FamilyRole = "Main" };
        var texture = Source("overlay", "Winter-skin", textureEnabled, 20);
        const string skin = @"nativePC\pl\ST_Tex\skin_d.tex";
        var family = Assert.Single(LogicalModFamilies.Build([main, texture],
            [new(main.Id, @"nativePC\pl\f_equip\pl011_0001\body\mod\body.mod3", new string('a', 64), null, 1, DateTimeOffset.UnixEpoch, FileClass.Structural),
             new(main.Id, skin, new string('b', 64), null, 1, DateTimeOffset.UnixEpoch, FileClass.Texture),
             new(texture.Id, skin, new string('c', 64), null, 1, DateTimeOffset.UnixEpoch, FileClass.Texture)],
            GameProfile.MonsterHunterWorld(@"C:\Test")));
        var row = new ModRowViewModel(family, () => { });
        Assert.Empty(row.StagedChanges());
        Assert.Equal((false, 10), row.ExpandStage()[main.Id]);
        Assert.Equal((textureEnabled, 20), row.ExpandStage()[texture.Id]);
        row.StagedEnabled = true;
        Assert.True(row.ExpandStage()[main.Id].enabled);
        Assert.Equal(textureEnabled, row.ExpandStage()[texture.Id].enabled);
        row.StagedEnabled = false;
        row.SetMemberEnabled(texture.Id, true);
        Assert.False(row.ExpandStage()[main.Id].enabled);
        Assert.True(row.ExpandStage()[texture.Id].enabled);
        row.DiscardStaged();
        Assert.Empty(row.StagedChanges());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnavailableSourceIsVisibleWithoutChangingSavedActivation(bool enabled)
    {
        var mod = new ModDescriptor("unavailable", "Fixture", "Fixture", "missing", enabled, 10);
        var row = new ModRowViewModel(
            new LogicalModFamily("fixture", "Fixture", "Fixture", [mod], "Armor"), () => { })
        { HasUnavailableSource = true };

        Assert.Equal("Source unavailable", row.EffectLabel);
        Assert.Contains("restore the source folder or reconnect its drive", row.FamilyHint);
        Assert.Equal(enabled, row.AppliedEnabled);
        Assert.False(row.HasStagedChanges);
        Assert.True(row.CanStage);
        row.StagedEnabled = !enabled;
        Assert.Equal(enabled, row.AppliedEnabled);
        Assert.True(row.HasStagedChanges);
    }

    [Fact]
    public void AppliedLabelStaysStableUntilPendingChangesAreCommitted()
    {
        var members = new[]
        {
            new ModDescriptor("first", "First", "First", "first", true, 10),
            new ModDescriptor("second", "Second", "Second", "second", false, 20)
        };
        var row = new ModRowViewModel(new LogicalModFamily("test-family", "Fixture", "Fixture", members, "Armor"), () => { });

        Assert.Equal("Partially enabled 1/2", row.StateLabel);
        row.SetMemberEnabled("second", true);
        Assert.Equal("Pending enable", row.PendingStateLabel);
        Assert.Equal("Partially enabled 1/2", row.StateLabel);

        row.CommitApplied(row.ExpandStage());
        Assert.Empty(row.PendingStateLabel);
        Assert.Equal("Enabled", row.StateLabel);

        row.ApplyProfileState(new Dictionary<string, (bool, int)> { ["first"] = (true, 30), ["second"] = (true, 20) });
        Assert.Equal("Pending changes", row.PendingStateLabel);
        Assert.Equal("Enabled", row.StateLabel);
        row.SetMemberEnabled("first", false);
        Assert.Equal("Pending disable", row.PendingStateLabel);
        Assert.Equal("Enabled", row.StateLabel);
        row.DiscardStaged();
        Assert.Empty(row.PendingStateLabel);
        Assert.Equal("Enabled", row.StateLabel);
    }

    [Fact]
    public void Layout_review_stays_visible_and_cannot_be_enabled_by_bulk_parts_or_profile()
    {
        var review = new ModDescriptor("options","Options","Camera options","shelf/options",false,9) { RequiresLayoutReview = true };
        var row = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([review])), () => { });
        Assert.False(row.CanStage);
        row.StagedEnabled = true;
        row.SetMemberEnabled(review.Id, true);
        row.ApplyProfileState(new Dictionary<string,(bool,int)> { [review.Id] = (true,1) });
        Assert.False(row.StagedEnabled);
        Assert.False(row.HasStagedChanges);
        Assert.Equal("Needs layout review", row.StateLabel);
    }

    [Fact]
    public void Selecting_hpn_v42_stages_main_and_latest_legacy_3x_without_enabling_other_variants()
    {
        var members = new[]
        {
            new ModDescriptor(
                "main",
                "Main",
                "Main",
                "main",
                false,
                5,
                FamilyId: "nexus:1965",
                NexusModId: "1965"),
            new ModDescriptor(
                "v31",
                "Ver3.1 Highpoly Nude MOD with jiggle animation",
                "Ver3.1 Highpoly Nude MOD with jiggle animation",
                "v31",
                false,
                10,
                FamilyId: "nexus:1965",
                NexusModId: "1965"),
            new ModDescriptor(
                "v310",
                "Ver3.10 Beautiful_Tits_Highpoly Nude MOD with jiggle animation (Iceborne Compatible)",
                "Ver3.10 Beautiful_Tits_Highpoly Nude MOD with jiggle animation (Iceborne Compatible)",
                "v310",
                false,
                20,
                FamilyId: "nexus:1965",
                NexusModId: "1965"),
            new ModDescriptor(
                "v41",
                "Ver4.1 Normal_Highpoly Nude MOD with jiggle animation",
                "Ver4.1 Normal_Highpoly Nude MOD with jiggle animation",
                "v41",
                false,
                30,
                FamilyId: "nexus:1965",
                NexusModId: "1965"),
            new ModDescriptor(
                "v42-normal",
                "Ver4.2 Normal_Highpoly Nude MOD with jiggle animation",
                "Ver4.2 Normal_Highpoly Nude MOD with jiggle animation",
                "v42-normal",
                false,
                40,
                FamilyId: "nexus:1965",
                NexusModId: "1965"),
            new ModDescriptor(
                "v42-beautiful",
                "Ver4.2 Beautiful_Highpoly Nude MOD with jiggle animation",
                "Ver4.2 Beautiful_Highpoly Nude MOD with jiggle animation",
                "v42-beautiful",
                false,
                50,
                FamilyId: "nexus:1965",
                NexusModId: "1965")
        };
        var family = new LogicalModFamily(
            "logical:nexus:1965",
            "HPN",
            "HPN",
            members,
            "Armor");
        var row = new ModRowViewModel(family, static () => { });

        row.SetMemberEnabled("v42-normal", true);

        var staged = row.ExpandStage();
        Assert.True(staged["main"].enabled);
        Assert.False(staged["v31"].enabled);
        Assert.True(staged["v310"].enabled);
        Assert.False(staged["v41"].enabled);
        Assert.True(staged["v42-normal"].enabled);
        Assert.False(staged["v42-beautiful"].enabled);

        row.StagedEnabled = false;

        Assert.All(row.ExpandStage().Values, state => Assert.False(state.enabled));
    }

    [Fact]
    public void Similar_versions_on_an_unapproved_nexus_page_do_not_auto_stage_legacy_generation()
    {
        var members = new[]
        {
            new ModDescriptor(
                "v310",
                "Ver3.10 Highpoly Nude MOD with jiggle animation",
                "Ver3.10 Highpoly Nude MOD with jiggle animation",
                "v310",
                false,
                10,
                FamilyId: "nexus:9000",
                NexusModId: "9000"),
            new ModDescriptor(
                "v42",
                "Ver4.2 Highpoly Nude MOD with jiggle animation",
                "Ver4.2 Highpoly Nude MOD with jiggle animation",
                "v42",
                false,
                20,
                FamilyId: "nexus:9000",
                NexusModId: "9000")
        };
        var family = new LogicalModFamily(
            "logical:nexus:9000",
            "Other body",
            "Other body",
            members,
            "Armor");
        var row = new ModRowViewModel(family, static () => { });

        row.SetMemberEnabled("v42", true);

        var staged = row.ExpandStage();
        Assert.False(staged["v310"].enabled);
        Assert.True(staged["v42"].enabled);
    }
    [Fact]
    public void Selecting_no_bats_keeps_demon_lord_main_staged()
    {
        var members = new[]
        {
            new ModDescriptor(
                "main",
                "Main",
                "Main",
                "main",
                false,
                10,
                FamilyId: "nexus:4678",
                NexusModId: "4678"),
            new ModDescriptor(
                "no-bats",
                "No Bats",
                "No Bats",
                "no-bats",
                false,
                20,
                FamilyId: "nexus:4678",
                NexusModId: "4678")
        };
        var family = new LogicalModFamily(
            "logical:nexus:4678",
            "HPN Demon Lord",
            "HPN Demon Lord",
            members,
            "Armor");
        var row = new ModRowViewModel(family, static () => { });

        row.SetMemberEnabled("no-bats", true);

        Assert.True(row.ExpandStage()["main"].enabled);
        Assert.True(row.ExpandStage()["no-bats"].enabled);

        row.SetMemberEnabled("main", false);

        Assert.True(row.ExpandStage()["main"].enabled);
        Assert.True(row.ExpandStage()["no-bats"].enabled);
    }

}
