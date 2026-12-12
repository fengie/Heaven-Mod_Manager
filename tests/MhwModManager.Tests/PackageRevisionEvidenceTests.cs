using MhwModManager.Core;
using Xunit;

namespace MhwModManager.Tests;

public sealed class PackageRevisionEvidenceTests
{
    private static readonly int[] ExplicitVersion = [5, 6];
    [Theory]
    [InlineData(@"C:\Manager-v8.8.178\Mods\Armor")]
    [InlineData("/library/v9.4/Armor/")]
    [InlineData(@"\\server\v7.2\Armor\")]
    public void Library_ancestors_are_not_package_revision_evidence(string source)
    {
        var mod = new ModDescriptor("armor", "Armor", "Armor", source, true, 1);
        Assert.False(AutoCompatibility.TryGetPackageVersion(mod, out var version));
        Assert.Empty(version);
    }

    [Theory]
    [InlineData(@"C:\Manager-v8.8.178\Mods\Armor v2.3", 2, 3)]
    [InlineData("/library/v9.4/Armor v2.3/", 2, 3)]
    [InlineData(@"C:\Manager-v8.8.178\Downloads\Armor v2.3.zip", 2, 3)]
    public void Package_leaf_still_supplies_its_own_version(string source, int major, int minor)
    {
        var mod = new ModDescriptor("armor", "Armor", "Armor", source, true, 1);
        Assert.True(AutoCompatibility.TryGetPackageVersion(mod, out var version));
        Assert.Equal(new[] { major, minor }, version);
    }

    [Fact]
    public void Explicit_package_metadata_retains_precedence_over_labels_and_location()
    {
        var mod = new ModDescriptor("armor", "Armor v4.1", "Armor v3.2",
            @"C:\Manager-v8.8.178\Armor v2.3", true, 1, NexusVersion: "v5.6");
        Assert.True(AutoCompatibility.TryGetPackageVersion(mod, out var version));
        Assert.Equal(ExplicitVersion, version);
    }

    [Theory]
    [InlineData("v1.2", "v9.4")]
    [InlineData("Manager v1.2 library", "Manager v9.4 library")]
    [InlineData("20240101", "20251212")]
    [InlineData("2024-01-01", "2025-12-12")]
    [InlineData("1600000000", "1700000000")]
    public void Moving_unchanged_packages_does_not_reorder_texture_lineage(string firstParent, string secondParent)
    {
        var mods = new[]
        {
            new ModDescriptor("a", "Aurora Skin", "Aurora Skin", $"/library/{firstParent}/First", true, 100),
            new ModDescriptor("b", "Aurora Skin", "Aurora Skin", $"/library/{secondParent}/Second", true, 1)
        };
        const string path = @"nativePC\pl\shared\skin.tex";
        var now = DateTimeOffset.UnixEpoch;
        var candidates = mods.Select(mod => new ProviderCandidate(mod.Id, mod.Name, mod.Priority,
            new ModFileDescriptor(mod.Id, path, mod.Id, null, 1, now, FileClass.Texture))).ToArray();
        var statistics = mods.ToDictionary(mod => mod.Id, _ => new ModContentStats(1, 1, 0, 0, now));
        var before = AutoCompatibility.SelectTextureProvider(path, candidates,
            mods.ToDictionary(mod => mod.Id), statistics);
        var relocated = mods.Select(mod => mod with { SourcePath = $"/plain/{mod.Id}" }).ToDictionary(mod => mod.Id);
        var after = AutoCompatibility.SelectTextureProvider(path, candidates, relocated, statistics);
        Assert.Equal("a", after.WinnerModId);
        Assert.Equal(after, before);
    }
}
