using System.Text;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.Tests;

public sealed class Ue4ssRegistrationComposerTests
{
    private const string Baseline = "; user's list\r\nExisting : 0\nDependency : 1\r\n\r\n; Built-in keybinds\r\nKeybinds : 1\r\n";

    [Fact]
    public void Independent_original_registrations_keep_baseline_bytes_and_explicit_order()
    {
        var baseline = Bytes(Baseline);
        Ue4ssRegistrationContribution[] inputs =
        [
            Mod("second", "Beta", 20, "Beta : 0\n"),
            Mod("first", "Alpha", 10, "Dependency : 1\nAlpha : 1\nKeybinds : 1\n")
        ];
        var result = Ue4ssRegistrationComposer.Compose(baseline, inputs);
        Assert.Null(result.BlockerCode);
        Assert.Equal(Baseline.Replace("\r\n\r\n; Built-in", "\r\nAlpha : 1\r\nBeta : 0\r\n\r\n; Built-in", StringComparison.Ordinal), Text(result));
        Assert.Equal(result.Bytes, Ue4ssRegistrationComposer.Compose(baseline, inputs.Reverse().ToArray()).Bytes);
        var withoutFirst = Ue4ssRegistrationComposer.Compose(baseline, [inputs[0]]);
        Assert.DoesNotContain("Alpha", Text(withoutFirst), StringComparison.Ordinal);
        Assert.Contains("Beta : 0", Text(withoutFirst), StringComparison.Ordinal);
        Assert.Equal(baseline, Ue4ssRegistrationComposer.Compose(baseline, []).Bytes);
        Assert.Equal(Baseline, Encoding.UTF8.GetString(baseline));
    }

    [Theory]
    [InlineData("Existing : 1\nAlpha : 1\n")]
    [InlineData("Unexpected : 1\nAlpha : 1\n")]
    [InlineData("dependency : 1\nAlpha : 1\n")]
    [InlineData("Keybinds : 0\nAlpha : 1\n")]
    public void Full_source_list_cannot_modify_unowned_baseline_entries(string original)
    {
        var result = Ue4ssRegistrationComposer.Compose(Bytes(Baseline), [Mod("a", "Alpha", 1, original)]);
        Assert.Null(result.Bytes);
        Assert.Equal("unowned-registration", result.BlockerCode);
        Assert.Equal("a", result.SourceId);
    }

    [Theory]
    [InlineData("Existing")]
    [InlineData("existing")]
    public void Baseline_identity_is_not_claimed_by_matching_a_name(string name)
    {
        var result = Ue4ssRegistrationComposer.Compose(Bytes(Baseline), [Mod("a", name, 1, name + " : 1")]);
        Assert.Null(result.Bytes);
        Assert.Equal("existing-registration", result.BlockerCode);
    }

    [Fact]
    public void Duplicate_names_and_load_positions_are_not_guessed()
    {
        var duplicate = Ue4ssRegistrationComposer.Compose(Bytes(Baseline),
            [Mod("a", "Alpha", 1, "Alpha : 1"), Mod("b", "alpha", 2, "alpha : 1")]);
        Assert.Null(duplicate.Bytes);
        Assert.Equal("ambiguous-contributions", duplicate.BlockerCode);
        var tied = Ue4ssRegistrationComposer.Compose(Bytes(Baseline),
            [Mod("a", "Alpha", 1, "Alpha : 1"), Mod("b", "Beta", 1, "Beta : 1")]);
        Assert.Null(tied.Bytes);
        Assert.Equal("ambiguous-contributions", tied.BlockerCode);
    }

    [Theory]
    [InlineData("Alpha : 1\nalpha : 0", "ambiguous-registration")]
    [InlineData("Alpha : 2", "unsupported-registration-syntax")]
    [InlineData("Alpha : 1 ; comment", "unsupported-registration-syntax")]
    [InlineData("Other : 1", "missing-owned-registration")]
    [InlineData("alpha : 1", "missing-owned-registration")]
    public void Original_source_needs_one_unambiguous_exact_registration(string original, string reason)
    {
        var result = Ue4ssRegistrationComposer.Compose(Bytes(Baseline), [Mod("a", "Alpha", 1, original)]);
        Assert.Null(result.Bytes);
        Assert.Equal(reason, result.BlockerCode);
    }

    [Theory]
    [InlineData("Other : 1\n")]
    [InlineData("Keybinds : 1\nOther : 1\n")]
    [InlineData("keybinds : 1\n")]
    public void No_registration_is_written_without_a_verified_terminal_insertion_anchor(string baseline)
    {
        var result = Ue4ssRegistrationComposer.Compose(Bytes(baseline), [Mod("a", "Alpha", 1, "Alpha : 1")]);
        Assert.Null(result.Bytes);
        Assert.Equal("unsupported-keybinds-anchor", result.BlockerCode);
    }

    [Fact]
    public void Duplicate_baseline_names_are_not_silently_collapsed()
    {
        var result = Ue4ssRegistrationComposer.Compose(Bytes("Existing : 1\nexisting : 0\nKeybinds : 1"),
            [Mod("a", "Alpha", 1, "Alpha : 1")]);
        Assert.Null(result.Bytes);
        Assert.Equal("ambiguous-registration", result.BlockerCode);
        Assert.Null(result.SourceId);
    }

    [Fact]
    public void Unsupported_encoding_and_oversized_input_fail_closed()
    {
        var invalid = Ue4ssRegistrationComposer.Compose(Bytes(Baseline), [new("a", "Alpha", 1, [0xff])]);
        Assert.Null(invalid.Bytes);
        Assert.Equal("unsupported-registration-encoding", invalid.BlockerCode);
        var oversized = Ue4ssRegistrationComposer.Compose(Bytes(Baseline),
            [new("a", "Alpha", 1, new byte[Ue4ssRegistrationComposer.MaxDocumentBytes + 1])]);
        Assert.Null(oversized.Bytes);
        Assert.Equal("registration-budget-exceeded", oversized.BlockerCode);
    }

    [Fact]
    public void Protected_anchor_is_not_a_mod_contribution()
    {
        var result = Ue4ssRegistrationComposer.Compose(Bytes(Baseline), [Mod("a", "Keybinds", 1, "Keybinds : 0")]);
        Assert.Null(result.Bytes);
        Assert.Equal("ambiguous-contributions", result.BlockerCode);
    }

    private static Ue4ssRegistrationContribution Mod(string id, string name, int order, string text) =>
        new(id, name, order, Bytes(text));

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static string Text(Ue4ssRegistrationResult result) =>
        Encoding.UTF8.GetString(Assert.IsType<byte[]>(result.Bytes));
}
