using MhwModManager.Core;
using Xunit;

namespace MhwModManager.Tests;

public sealed class MhwTextureFamilyTests
{
    private static readonly GameProfile Game = GameProfile.MonsterHunterWorld(@"C:\Test");
    private const string Skin = @"nativePC\pl\ST_Tex\skin_d.tex";
    private const string Armor = @"nativePC\pl\f_equip\pl011_0001\body\mod\body.mod3";

    private static ModDescriptor Mod(string id, string title, string page)
    {
        var receipt = $"{title}-{page}-1-0-1766850951";
        var leaf = receipt[..Math.Min(48, receipt.Length)] + "-" + new string('a', 64);
        return new(id, leaf, title, "Installed/" + leaf, false, 1);
    }

    private static ModFileDescriptor File(string id, string path, char digest = 'a') =>
        new(id, path, new string(digest, 64), null, 1, DateTimeOffset.UnixEpoch,
            path.EndsWith(".tex", StringComparison.Ordinal) ? FileClass.Texture : FileClass.Structural);

    [Fact]
    public void Same_named_overlays_follow_their_own_armor_even_with_a_clipped_receipt()
    {
        ModDescriptor[] mods = [Mod("a", "northern-winter-special-armor-set", "1234"), Mod("b", "summer-armor", "5678"),
            Mod("x", "tattoo-skin-texture-overlay", "1234"), Mod("y", "tattoo-skin-texture-overlay", "5678")];
        ModFileDescriptor[] files = [File("a", Armor), File("a", Skin), File("b", Armor), File("b", Skin),
            File("x", Skin, 'b'), File("y", Skin, 'c')];
        foreach (var order in new[] { mods, mods.Reverse().ToArray() })
        {
            var rows = LogicalModFamilies.Build(order, files, Game);
            Assert.Equal(2, rows.Count);
            Assert.Contains(rows, r => r.Members.Select(m => m.Id).SequenceEqual(["a", "x"]));
            Assert.Contains(rows, r => r.Members.Select(m => m.Id).SequenceEqual(["b", "y"]));
        }
    }

    [Fact]
    public void Preserves_existing_main_and_optional_and_partial_identical_overlay()
    {
        var main = Mod("a", "winter-armor", "1234") with { FamilyId = "manual:local-1", FamilyRole = "Main" };
        var other = Mod("b", "variant", "1234") with { FamilyId = main.FamilyId, FamilyRole = "Optional" };
        var overlay = Mod("x", "effect-texture", "1234");
        var normal = Skin.Replace("_d.", "_n.", StringComparison.Ordinal);
        var row = Assert.Single(LogicalModFamilies.Build([main, other, overlay],
            [File("a", Armor), File("a", Skin), File("a", normal), File("b", Armor), File("x", Skin, 'b'), File("x", normal)], Game));
        Assert.Equal(main.DisplayName, row.DisplayName);
        Assert.Equal(3, row.Members.Count);
        Assert.Equal(0, row.EnabledMembers);
        Assert.NotNull(row.Members[^1].ChoiceGroup);
        Assert.Null(row.Members[^1].PreferredChoiceId);
        Assert.Null(row.Members[^1].FamilyId);
        Assert.Null(overlay.ChoiceGroup);
    }

    [Fact]
    public void Two_possible_replacements_do_not_invent_a_choice_or_lose_members()
    {
        var rows = LogicalModFamilies.Build([Mod("a", "winter-armor", "1234"), Mod("x", "effect-texture", "1234"),
            Mod("y", "new-skin", "1234")], [File("a", Armor), File("a", Skin), File("x", Skin, 'b'), File("y", Skin, 'c')], Game);
        Assert.Equal(3, rows.Count);
        Assert.Equal("axy", string.Concat(rows.Select(r => Assert.Single(r.Members).Id).Order(StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData("ambiguous")]
    [InlineData("different-page")]
    [InlineData("unchanged")]
    [InlineData("extra-target")]
    [InlineData("review")]
    [InlineData("manual-split")]
    [InlineData("other-game")]
    [InlineData("no-model")]
    [InlineData("conflicting-id")]
    [InlineData("wrong-category")]
    [InlineData("parent-split")]
    [InlineData("ancestor-only")]
    [InlineData("non-armor")]
    public void Weak_evidence_cannot_attach(string reason)
    {
        var main = Mod("a", "winter-armor", "1234");
        if (reason == "parent-split") main = main with { FamilyId = "manual:split:a" };
        if (reason == "ancestor-only") main = main with { SourcePath = main.SourcePath + "/plain" };
        var child = Mod("x", "effect-texture", reason == "different-page" ? "5678" : "1234") with
        {
            RequiresLayoutReview = reason == "review", FamilyId = reason == "manual-split" ? "manual:split:x" : null,
            NexusCategory = reason == "wrong-category" ? NexusFileCategory.Main : NexusFileCategory.Unknown,
            NexusModId = reason == "conflicting-id" ? "8888" : null
        };
        List<ModDescriptor> mods = [main, child];
        List<ModFileDescriptor> files = [File("a", Skin), File("x", Skin, reason == "unchanged" ? 'a' : 'b')];
        if (reason != "no-model") files.Add(File("a", reason == "non-armor" ? @"nativePC\pl\hair\hair.mod3" : Armor));
        if (reason == "ambiguous")
        {
            mods.Add(Mod("b", "alternate-armor", "1234"));
            files.AddRange([File("b", Armor), File("b", Skin)]);
        }
        if (reason == "extra-target") files.Add(File("x", "other.tex"));
        var rows = LogicalModFamilies.Build(mods, files, reason == "other-game" ? null : Game);
        Assert.Single(Assert.Single(rows, r => r.Members.Contains(child)).Members);
    }
}
