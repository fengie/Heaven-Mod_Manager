using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class MhwArchiveOverlayTests
{
    private static readonly GameProfile Game = GameProfile.MonsterHunterWorld(@"C:\Test");
    private const string Root = @"nativePC\pl\f_equip\pl014_0000\";
    private const string Waist = Root + @"wst\mod\waist.mod3";
    private const string Leg = Root + @"leg\mod\leg.mod3";
    private const string Head = Root + @"helm\mod\head.mod3";
    private const string Body = Root + @"body\mod\body.mod3";

    private static ModDescriptor Mod(string id, string name, int priority = 1, string page = "1234")
    {
        var receipt = $"{name}-{page}-1-0-1766850951";
        return new(id, receipt, name, "Installed/" + receipt + "-" + new string('a', 64), false, priority);
    }

    private static ModFileDescriptor File(string id, string path, char digest) =>
        new(id, path, new string(digest, 64), null, 1, DateTimeOffset.UnixEpoch, PathRules.ClassifyFile(path));

    private static readonly ModDescriptor[] Mods =
        [Mod("legs", "Winter legs"), Mod("base", "Winter Armor", 900), Mod("belt", "Winter waist")];
    private static readonly ModFileDescriptor[] Files =
        [File("legs", Leg, 'e'), File("base", Waist, 'a'), File("base", Leg, 'b'), File("base", Body, 'c'), File("base", Head, 'f'),
         File("belt", Waist, 'd')];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Independent_parts_override_only_their_files_and_restore_the_base(bool reverse)
    {
        var mods = reverse ? Mods.Reverse().ToArray() : Mods;
        var files = reverse ? Files.Reverse().ToArray() : Files;
        var family = Assert.Single(LogicalModFamilies.Build(mods, files, Game));
        Assert.Equal("base", family.Members[0].Id);
        var row = new ModRowViewModel(family, () => { });
        Assert.Empty(row.StagedChanges());
        row.StagedEnabled = true;
        Assert.Single(row.StagedChanges());
        row.StagedEnabled = false;
        row.SetMemberEnabled("belt", true);
        Check("belt", "base");
        row.SetMemberEnabled("legs", true);
        Check("belt", "legs");
        row.SetMemberEnabled("belt", false);
        Check("base", "legs");
        row.SetMemberEnabled("legs", false);
        Check("base", "base");
        row.DiscardStaged();
        Assert.Empty(row.StagedChanges());

        void Check(string waist, string leg)
        {
            var stage = row.ExpandStage();
            var snapshot = new PlannerSnapshot(mods.Select(m => m with { Enabled = stage[m.Id].enabled }).ToArray(),
                files, [], new Dictionary<string,string>(), new Dictionary<string,string>(),
                new Dictionary<string,DeploymentManifestEntry>(), new Dictionary<string,string?>());
            var plan = new DeploymentPlanner(new ConflictEngine(), Game).Build(snapshot);
            Assert.False(plan.IsBlocked, string.Join(", ", plan.Conflicts.Where(c => c.Blocking)));
            Assert.Equal(4, plan.Changes.Count);
            foreach (var (path, owner) in new[] { (Waist, waist), (Leg, leg), (Body, "base") })
            {
                var change = Assert.Single(plan.Changes, c => PathRules.Comparer.Equals(c.Path, path));
                Assert.Equal(owner, change.ProviderAfter);
                Assert.Equal(files.Single(f => f.Path == path && f.ModId == owner).BlobSha256, change.AfterBlobSha256);
            }
        }
    }

    [Fact]
    public void Competing_children_switch_only_the_conflicting_option()
    {
        ModDescriptor[] mods = [..Mods, Mod("alt", "Winter alternate waist")];
        var row = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build(mods,
            [..Files, File("alt", Waist, 'f')], Game)), () => { });
        row.SetMemberEnabled("legs", true);
        row.SetMemberEnabled("belt", true);
        row.SetMemberEnabled("alt", true);
        Assert.False(row.ExpandStage()["belt"].enabled);
        Assert.True(row.ExpandStage()["alt"].enabled);
        Assert.True(row.ExpandStage()["legs"].enabled);
        row.SetMemberEnabled("base", false);
        Assert.Empty(row.StagedChanges());
    }

    [Theory]
    [InlineData("a", "Winter Armor (manual copy)")]
    [InlineData("d", "Winter Armor + Winter waist (manual copy)")]
    [InlineData("9", "Mixed or unverified outfit")]
    public void Generic_capture_titles_require_every_byte(string digest, string expected)
    {
        var copy = Mod("outfit-copy", "Imported Manual Install 2026-12-01 120000");
        var files = Files.Concat(Files.Where(f => f.ModId == "base").Select(f => f with
            { ModId = copy.Id, BlobSha256 = f.Path == Waist ? new string(digest[0],64) : f.BlobSha256 })).ToArray();
        var other = copy with { Id = "another", DisplayName = "Imported Manual Install 2026-12-02 120000" };
        var rows = LogicalModFamilies.Build([copy, other, ..Mods], [..files,
            File(other.Id, Body, '1'), File(other.Id, Body.Replace("pl014","pl015",StringComparison.Ordinal),'2')], Game);
        var capture = Assert.Single(rows, f => f.Members.Any(m => m.Id == copy.Id));
        var collection = Assert.Single(rows, f => f.Members.Any(m => m.Id == other.Id));
        Assert.Contains("2 armor sets", collection.DisplayName, StringComparison.Ordinal);
        Assert.Contains("pl015_0000", new ModRowViewModel(collection, () => {}).PartsLabel, StringComparison.Ordinal);
        Assert.Equal(expected + " · pl014_0000", capture.DisplayName);
        Assert.Equal(copy, Assert.Single(capture.Members));
    }

    [Fact]
    public void Other_pages_partial_sets_and_explicit_splits_do_not_become_children()
    {
        foreach (var child in new[] { Mod("legs","Winter legs",page:"9999"),
            Mods[0] with { FamilyId = "manual:split:123" }, Mods[0] with { RequiresLayoutReview = true } })
            Assert.DoesNotContain(LogicalModFamilies.Build([child, Mods[1]], Files, Game),
                f => f.ArmorAlternatives != null);
        Assert.DoesNotContain(LogicalModFamilies.Build([Mods[0], Mods[1]],
            [..Files, File("legs", @"nativePC\pl\ST_Tex\skin.tex", '4')], Game), f => f.ArmorAlternatives != null);
    }

    [Fact]
    public void Same_page_bases_require_unique_containment_and_never_use_old_or_optional_as_main()
    {
        var other = Mod("second","Winter beta");
        var disjoint = Files.Where(f => f.ModId == "base").Select(f =>
            f with { ModId = "second", Path = f.Path.Replace("pl014", "pl015", StringComparison.Ordinal) }).ToArray();
        var rows = LogicalModFamilies.Build([..Mods, other], [..Files, ..disjoint], Game);
        Assert.Equal(2, rows.Count);
        Assert.Equal("base", Assert.Single(rows, r => r.ArmorAlternatives != null).Members[0].Id);
        Assert.DoesNotContain(LogicalModFamilies.Build([..Mods, other],
            [..Files, ..Files.Where(f => f.ModId == "base").Select(f => f with { ModId = "second" })], Game),
            r => r.ArmorAlternatives != null);
        foreach (var category in new[] { NexusFileCategory.OldVersion, NexusFileCategory.Optional, NexusFileCategory.Miscellaneous })
            Assert.DoesNotContain(LogicalModFamilies.Build([Mods[0], Mods[1] with { NexusCategory = category }], Files, Game),
                r => r.ArmorAlternatives != null);
    }

    [Fact]
    public void Saved_unrelated_armor_stays_visible_and_independent_of_bulk_staging()
    {
        const string family = "manual:local-example";
        var main = Mods[1] with { FamilyId = family, FamilyRole = "Main" };
        var child = Mods[0] with { FamilyId = family, FamilyRole = "Optional" };
        var peer = Mod("other", "Another outfit", page:"4321") with { FamilyId = family, FamilyRole = "Optional", Enabled = true };
        var group = Assert.Single(LogicalModFamilies.Build([peer, main, child],
            [..Files, File(peer.Id, Body.Replace("pl014", "pl015", StringComparison.Ordinal), '1')], Game));
        var previous = new ModRowViewModel(Assert.Single(LogicalModFamilies.Build([main, peer],
            [..Files, File(peer.Id, Body.Replace("pl014", "pl015", StringComparison.Ordinal), '1')], Game)), () => {});
        previous.StagedEnabled = false;
        Assert.True(previous.ExpandStage()[peer.Id].enabled);
        Assert.Equal(child.Id, Assert.Single(group.ArmorAlternatives!).Key);
        var row = new ModRowViewModel(group, () => {});
        row.StagedEnabled = true;
        Assert.False(row.ExpandStage()[child.Id].enabled);
        row.SetMemberEnabled(child.Id,true);
        row.StagedEnabled = false;
        Assert.True(row.ExpandStage()[peer.Id].enabled);
        Assert.Empty(row.StagedChanges());
    }

    [Fact]
    public void A_pinned_main_keeps_a_selected_effect_but_respects_an_exact_file_rule()
    {
        var effect = Root + @"body\mod\fx.epv3";
        var mods = new[] { Mods[1] with { Enabled = true }, Mods[2] with { Enabled = true } };
        var files = Files.Where(f => f.ModId == "base").Append(File("base",effect,'2')).Append(File("belt",effect,'4')).ToArray();
        var winners = new Dictionary<string,string>(PathRules.Comparer);
        var snapshot = new PlannerSnapshot(mods, files, [], winners, new Dictionary<string,string>(),
            new Dictionary<string,DeploymentManifestEntry>(), new Dictionary<string,string?>())
            { ArmorOutfitChoices = new Dictionary<string,string> { ["pl014_0000"]="base" } };
        var planner = new DeploymentPlanner(new ConflictEngine(),Game);
        Assert.Equal("belt", Assert.Single(planner.Build(snapshot).Changes, c => PathRules.Comparer.Equals(c.Path,effect)).ProviderAfter);
        winners[effect] = "base";
        Assert.Equal("base", Assert.Single(planner.Build(snapshot).Changes, c => PathRules.Comparer.Equals(c.Path,effect)).ProviderAfter);
    }
}
