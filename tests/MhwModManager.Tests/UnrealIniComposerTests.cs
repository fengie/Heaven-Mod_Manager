using System.Text;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.Tests;

public sealed class UnrealIniComposerTests
{
    private const string Loader = UnrealIniComposer.WuchangBlueprintSection;

    [Fact]
    public void Compose_keeps_unrelated_lines_comments_and_line_endings()
    {
        var baseline = Bytes("; user configuration\r\n[SystemSettings]\r\nr.Foo = 1\r\n; preserve\r\nr.Bar=9\n[Other]\r\nName=User");
        UnrealIniContribution[] mods =
        [
            Mod("first", 10, "[SystemSettings]\nr.Foo=2\n"),
            Mod("second", 20, "[SystemSettings]\nr.Baz=3\n[New]\nEnabled=True\n")
        ];
        var result = UnrealIniComposer.Compose(baseline, mods);
        Assert.Empty(result.Blockers);
        Assert.Equal("; user configuration\r\n[SystemSettings]\r\nr.Foo =2\r\n; preserve\r\nr.Bar=9\nr.Baz=3\r\n[Other]\r\nName=User\r\n[New]\r\nEnabled=True\r\n",
            Text(result));
        Assert.Equal("; user configuration\r\n[SystemSettings]\r\nr.Foo = 1\r\n; preserve\r\nr.Bar=9\n[Other]\r\nName=User",
            Encoding.UTF8.GetString(baseline));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    public void New_sections_cannot_capture_additions_to_the_existing_final_section(string ending)
    {
        var baseline = Bytes("[Existing]\nKeep=1" + ending);
        UnrealIniContribution[] mods =
        [
            Mod("first", 10, "[New]\nNewValue=2\n[Existing]\nAdded=3\n"),
            Mod("second", 20, "[Another]\nOtherValue=4\n[Existing]\nLater=5\n")
        ];

        var result = UnrealIniComposer.Compose(baseline, mods.Reverse().ToArray());
        Assert.Empty(result.Blockers);
        Assert.Equal("[Existing]\nKeep=1\nAdded=3\nLater=5\n[New]\nNewValue=2\n[Another]\nOtherValue=4\n", Text(result));
        Assert.Equal(result.Bytes, UnrealIniComposer.Compose(baseline, mods).Bytes);
        Assert.Equal("[Existing]\nKeep=1" + ending, Encoding.UTF8.GetString(baseline));
    }

    [Fact]
    public void New_section_cannot_capture_a_final_Wuchang_registry_contribution()
    {
        var baseline = Bytes($"[Other]\r\nKeep=9\r\n[{Loader}]\r\nMods=Existing\r\n");
        UnrealIniContribution[] mods =
        [
            Mod("first", 10, "[New]\nEnabled=True\n"),
            Mod("second", 20, $"[{Loader}]\nMods=NewMod\n")
        ];

        var result = UnrealIniComposer.Compose(baseline, mods, UnrealIniProfile.WuchangBlueprintLoader);
        Assert.Empty(result.Blockers);
        Assert.Equal($"[Other]\r\nKeep=9\r\n[{Loader}]\r\nMods=Existing\r\nMods=NewMod\r\n[New]\r\nEnabled=True\r\n", Text(result));
        Assert.Equal(baseline, UnrealIniComposer.Compose(baseline, [], UnrealIniProfile.WuchangBlueprintLoader).Bytes);
    }

    [Fact]
    public void Wuchang_registry_adds_independent_repeated_entries_and_preserves_unmanaged_entries()
    {
        var baseline = Bytes($"[{Loader}]\r\nMods=Existing\r\nMods=UserExtra\r\n[Other]\r\nValue=9\r\n");
        UnrealIniContribution[] mods =
        [
            Mod("a", 10, $"[{Loader}]\nMods=Alpha\nMods=Existing\nMods=Alpha\n"),
            Mod("b", 20, $"[{Loader}]\nMods=Beta\n")
        ];
        var result = UnrealIniComposer.Compose(baseline, mods, UnrealIniProfile.WuchangBlueprintLoader);
        Assert.Empty(result.Blockers);
        Assert.Equal($"[{Loader}]\r\nMods=Existing\r\nMods=UserExtra\r\nMods=Alpha\r\nMods=Beta\r\n[Other]\r\nValue=9\r\n", Text(result));
        var reordered = UnrealIniComposer.Compose(baseline, mods.Reverse().ToArray(), UnrealIniProfile.WuchangBlueprintLoader);
        Assert.Equal(result.Bytes, reordered.Bytes);
        var disabled = UnrealIniComposer.Compose(baseline, [mods[1]], UnrealIniProfile.WuchangBlueprintLoader);
        Assert.DoesNotContain("Mods=Alpha", Text(disabled), StringComparison.Ordinal);
        Assert.Contains("Mods=Existing\r\nMods=UserExtra\r\nMods=Beta", Text(disabled), StringComparison.Ordinal);
        Assert.Equal(baseline, UnrealIniComposer.Compose(baseline, [], UnrealIniProfile.WuchangBlueprintLoader).Bytes);
    }

    [Fact]
    public void Repeated_bare_keys_without_a_known_registry_contract_are_not_guessed_to_be_arrays()
    {
        var result = UnrealIniComposer.Compose(Bytes("[Other]\nMods=Existing\n"),
            [Mod("a", 1, "[Other]\nMods=Alpha\nMods=Beta\n")], UnrealIniProfile.WuchangBlueprintLoader);
        Assert.Null(result.Bytes);
        Assert.Equal("ambiguous-repeated-key", Assert.Single(result.Blockers).Code);
        var generic = UnrealIniComposer.Compose([], [Mod("a", 1, $"[{Loader}]\nMods=Alpha\nMods=Beta\n")]);
        Assert.Null(generic.Bytes);
        Assert.Equal("ambiguous-repeated-key", Assert.Single(generic.Blockers).Code);
    }

    [Fact]
    public void Conflicting_scalar_assignments_block_without_emitting_a_partial_file()
    {
        var result = UnrealIniComposer.Compose(Bytes("[SystemSettings]\nKeep=1\n"),
            [Mod("first", 1, "[SystemSettings]\nr.Foo=2\nr.Baz=4\n"),
             Mod("second", 2, "[SystemSettings]\nr.Foo=3\n")]);
        Assert.Null(result.Bytes);
        var blocker = Assert.Single(result.Blockers);
        Assert.Equal("conflicting-scalar", blocker.Code);
        Assert.Equal("r.Foo", blocker.Key);
        Assert.Equal(["first", "second"], blocker.SourceIds);
    }

    [Fact]
    public void Identical_scalar_assignments_are_coalesced_and_no_op_keeps_exact_bytes()
    {
        var baseline = Bytes("[SystemSettings]\r\nr.Foo = 2\r\n");
        var result = UnrealIniComposer.Compose(baseline,
            [Mod("first", 1, "[SystemSettings]\nr.Foo=2\n"), Mod("second", 2, "[SystemSettings]\nr.Foo=2\n")]);
        Assert.Empty(result.Blockers);
        Assert.Equal(baseline, result.Bytes);
    }

    [Fact]
    public void Explicit_unreal_array_operations_keep_their_authored_order()
    {
        var baseline = Bytes("[Example]\n+Items=Original\n");
        UnrealIniContribution[] mods =
        [
            Mod("first", 1, "[Example]\n+Items=A\n.Items=A\n"),
            Mod("second", 2, "[Example]\n+Items=B\n")
        ];
        var result = UnrealIniComposer.Compose(baseline, mods.Reverse().ToArray());
        Assert.Empty(result.Blockers);
        Assert.Equal("[Example]\n+Items=Original\n+Items=A\n.Items=A\n+Items=B\n", Text(result));
        var single = UnrealIniComposer.Compose(baseline,
            [Mod("first", 1, "[Example]\n!Items=ClearArray\n+Items=A\n-Items=Original\n")]);
        Assert.Empty(single.Blockers);
        Assert.Equal("[Example]\n+Items=Original\n!Items=ClearArray\n+Items=A\n-Items=Original\n", Text(single));
    }

    [Fact]
    public void Destructive_array_operations_from_competing_mods_require_review()
    {
        var result = UnrealIniComposer.Compose(Bytes("[Example]\n+Items=Original\n"),
            [Mod("first", 1, "[Example]\n!Items=ClearArray\n+Items=A\n"),
             Mod("second", 2, "[Example]\n+Items=B\n")]);
        Assert.Null(result.Bytes);
        Assert.Equal("conflicting-array-operations", Assert.Single(result.Blockers).Code);
    }

    [Fact]
    public void Repeated_existing_sections_and_existing_arrays_cannot_be_overwritten_as_scalars()
    {
        var repeated = UnrealIniComposer.Compose(Bytes("[Example]\nKeep=1\n[Example]\nKeep=2\n"),
            [Mod("a", 1, "[Example]\nNew=3\n")]);
        Assert.Null(repeated.Bytes);
        Assert.Equal("ambiguous-section", Assert.Single(repeated.Blockers).Code);
        var array = UnrealIniComposer.Compose(Bytes("[Example]\n+Items=A\n+Items=B\n"),
            [Mod("a", 1, "[Example]\nItems=C\n")]);
        Assert.Null(array.Bytes);
        Assert.Equal("ambiguous-existing-key", Assert.Single(array.Blockers).Code);
    }

    [Theory]
    [InlineData("MissingSection=1")]
    [InlineData("[Section]\n@Unsupported=1")]
    [InlineData("[Section]\nUnterminated")]
    [InlineData("[Section]\nKey=one\0two")]
    public void Unsupported_syntax_is_not_silently_discarded(string source)
    {
        var result = UnrealIniComposer.Compose([], [Mod("a", 1, source)]);
        Assert.Null(result.Bytes);
        Assert.Equal("unsupported-ini-syntax", Assert.Single(result.Blockers).Code);
    }

    [Fact]
    public void Registry_refuses_non_names_and_case_colliding_identities()
    {
        var baseline = Bytes($"[{Loader}]\nMods=UserMod\n");
        var collision = UnrealIniComposer.Compose(baseline, [Mod("a", 1, $"[{Loader}]\nMods=usermod\n")],
            UnrealIniProfile.WuchangBlueprintLoader);
        Assert.Null(collision.Bytes);
        Assert.Equal("ambiguous-registry-identity", Assert.Single(collision.Blockers).Code);
        var path = UnrealIniComposer.Compose(baseline, [Mod("a", 1, $"[{Loader}]\nMods=../Other.pak\n")],
            UnrealIniProfile.WuchangBlueprintLoader);
        Assert.Null(path.Bytes);
        Assert.Equal("unsupported-registry-value", Assert.Single(path.Blockers).Code);
    }

    [Fact]
    public void Utf16_baseline_bom_and_unrelated_unicode_survive_composition()
    {
        var encoding = new UnicodeEncoding(false, true, true);
        byte[] baseline = [.. encoding.GetPreamble(), .. encoding.GetBytes("[User]\r\nName=玩家\r\n")];
        var result = UnrealIniComposer.Compose(baseline, [Mod("a", 1, "[User]\nEnabled=True\n")]);
        Assert.Empty(result.Blockers);
        byte[] expected = [.. encoding.GetPreamble(), .. encoding.GetBytes("[User]\r\nName=玩家\r\nEnabled=True\r\n")];
        Assert.Equal(expected, result.Bytes);
    }

    [Fact]
    public void Duplicate_explicit_order_and_oversized_input_are_refused()
    {
        var duplicate = UnrealIniComposer.Compose([], [Mod("a", 1, "[A]\nX=1"), Mod("b", 1, "[B]\nY=2")]);
        Assert.Null(duplicate.Bytes);
        Assert.Equal("ambiguous-load-order", Assert.Single(duplicate.Blockers).Code);
        var oversized = UnrealIniComposer.Compose([], [new("a", 1, new byte[UnrealIniComposer.MaxDocumentBytes + 1])]);
        Assert.Null(oversized.Bytes);
        Assert.Equal("ini-budget-exceeded", Assert.Single(oversized.Blockers).Code);
    }

    private static UnrealIniContribution Mod(string id, int order, string text) => new(id, order, Bytes(text));
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
    private static string Text(UnrealIniComposition result) => Encoding.UTF8.GetString(Assert.IsType<byte[]>(result.Bytes));
}
