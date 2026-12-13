using System.Globalization;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.Tests;

public sealed class PlannerInvariantTests
{
    [Fact]
    public void Family_blockers_cover_all_current_choices_in_stable_order()
    {
        ModDescriptor Mod(string id, string family, bool enabled = true, string? role = null, string? choice = null) =>
            new(id, id, id, id, enabled, 0, FamilyId: family, FamilyRole: role) { ChoiceGroup = choice };

        ModDescriptor[] mods =
        [
            Mod("Zulu overlay", "authored:zulu", role: "Optional") with { RequiresLayoutReview = true },
            Mod("Zulu base", "authored:zulu", enabled: false, role: "Main"),
            Mod("Archived Zulu base", "authored:zulu", enabled: false, role: "Main") with { IsSuperseded = true },
            Mod("Alpha overlay", "authored:alpha", role: "Optional"),
            Mod("Alpha base", "authored:alpha", enabled: false, role: "Main"),
            Mod("Wide", "variant", choice: "Width"),
            Mod("Narrow", "variant", choice: "Width"),
            Mod("Unused", "variant", enabled: false, choice: "Width")
        ];
        var snapshot = new PlannerSnapshot(mods, [], [], new Dictionary<string, string>(),
            new Dictionary<string, string>(), new Dictionary<string, DeploymentManifestEntry>(),
            new Dictionary<string, string?>());
        var planner = new DeploymentPlanner(new ConflictEngine());

        var forward = planner.Build(snapshot);
        var reversed = planner.Build(snapshot with { Mods = mods.Reverse().ToArray() });

        Assert.True(forward.IsBlocked);
        Assert.Empty(forward.Changes);
        Assert.Equal(forward.Conflicts, reversed.Conflicts);
        Assert.Collection(forward.Conflicts,
            conflict => Assert.Equal("Enable the main package 'Alpha base' with its optional overlay.", conflict.Explanation),
            conflict => Assert.Equal("Enable the main package 'Zulu base' with its optional overlay.", conflict.Explanation),
            conflict =>
            {
                Assert.Equal("changed-package-layout", conflict.ReasonCode);
                Assert.Equal("Manager could not verify the saved layout for Zulu overlay. Review the current package files and author instructions before applying.", conflict.Explanation);
            },
            conflict => Assert.Equal("Choose one option in 'Width': Narrow, Wide.", conflict.Explanation));
    }

    [Theory]
    [InlineData("retired-only", "required-package-base")]
    [InlineData("two-current", "ambiguous-package-base")]
    [InlineData("two-current-one-enabled", "ambiguous-package-base")]
    [InlineData("replacement-disabled", "required-package-base")]
    [InlineData("replacement-enabled", null)]
    [InlineData("independent-helper", null)]
    [InlineData("retired-only-disabled-overlay", null)]
    public void Authored_prerequisites_require_one_usable_main_without_blocking_independent_helpers(
        string shape, string? expectedBlocker)
    {
        const string family = "authored:fixture";
        ModDescriptor Member(string id, string role, bool enabled, bool superseded = false) =>
            new(id, id, id, id, enabled, 0, FamilyId: family, FamilyRole: role)
                { IsSuperseded = superseded };

        var overlay = Member("overlay", "Optional", shape != "retired-only-disabled-overlay");
        var retired = Member("retired-main", "Main", true, superseded: true);
        var current = Member("current-main", "Main", shape != "replacement-disabled");
        var second = Member("second-main", "Main", shape != "two-current-one-enabled");
        ModDescriptor[] familyMembers = shape switch
        {
            "retired-only" or "retired-only-disabled-overlay" => [overlay, retired],
            "two-current" or "two-current-one-enabled" => [overlay, current, second],
            "replacement-disabled" or "replacement-enabled" => [overlay, retired, current],
            "independent-helper" => [overlay, Member("room-option", "Option", false)],
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
        var unrelated = new ModDescriptor("unrelated", "unrelated", "unrelated", "unrelated", true, 0);
        var mods = familyMembers.Append(unrelated).ToArray();
        var files = mods.Select((mod, index) => new ModFileDescriptor(mod.Id,
            $@"nativePC\fixture\{mod.Id}.bin", new string((char)('a' + index), 64),
            null, 1, DateTimeOffset.UnixEpoch, FileClass.GameData)).ToArray();
        var snapshot = new PlannerSnapshot(mods, files, [], new Dictionary<string, string>(),
            new Dictionary<string, string>(), new Dictionary<string, DeploymentManifestEntry>(),
            new Dictionary<string, string?>());
        var planner = new DeploymentPlanner(new ConflictEngine());

        var plan = planner.Build(snapshot);
        var reversed = planner.Build(snapshot with { Mods = mods.Reverse().ToArray(), Files = files.Reverse().ToArray() });

        if (expectedBlocker is not null)
        {
            Assert.True(plan.IsBlocked);
            Assert.Empty(plan.Changes);
            Assert.Equal(expectedBlocker, Assert.Single(plan.Conflicts).ReasonCode);
            Assert.Equal(plan.Conflicts, reversed.Conflicts);
            Assert.True(reversed.IsBlocked);
            Assert.Empty(reversed.Changes);
        }
        else
        {
            Assert.False(plan.IsBlocked);
            Assert.False(reversed.IsBlocked);
            Assert.Contains(plan.Changes, change => change.ProviderAfter == unrelated.Id);
            Assert.DoesNotContain(plan.Changes, change => change.ProviderAfter == retired.Id);
            Assert.Equal(overlay.Enabled, plan.Changes.Any(change => change.ProviderAfter == overlay.Id));
            Assert.Equal(plan.Changes.Select(change => change.Path).Order(StringComparer.Ordinal),
                reversed.Changes.Select(change => change.Path).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void Randomized_ambiguous_family_texture_graphs_are_deterministic_and_never_guess_winners()
    {
        var random = new Random(0x51A7);
        var planner = new DeploymentPlanner(new ConflictEngine());

        for (var iteration = 0; iteration < 75; iteration++)
        {
            var modCount = random.Next(2, 24);
            var pathCount = random.Next(4, 80);
            var mods = Enumerable.Range(0, modCount)
                .Select(i =>
                {
                    var label = ((char)('A' + i)).ToString();
                    return new ModDescriptor($"m{i}", $"Fixture Texture {label}", $"Fixture Texture {label}", $"M{i}", true, i, FamilyId: "fixture-shared-texture");
                })
                .ToArray();
            var files = new List<ModFileDescriptor>();
            var now = DateTimeOffset.UnixEpoch;

            for (var p = 0; p < pathCount; p++)
            {
                // This invariant specifically exercises collisions. Require at least two providers per generated path
                // so the seeded generator cannot produce a no-collision graph and fail before ambiguity is tested.
                var providers = random.Next(2, Math.Min(8, modCount) + 1);
                foreach (var i in Enumerable.Range(0, modCount).OrderBy(_ => random.Next()).Take(providers))
                {
                    var path = $@"nativePC\fixture\shared{p}.tex";
                    var hash = $"{i:X8}{p:X8}".PadRight(64, '0');
                    files.Add(new($"m{i}", path, hash, null, 10, now, FileClass.Texture));
                }
            }

            var snapshot = new PlannerSnapshot(mods, files, [],
                new Dictionary<string,string>(), new Dictionary<string,string>(),
                new Dictionary<string,DeploymentManifestEntry>(), new Dictionary<string,string?>());
            var a = planner.Build(snapshot);
            var b = planner.Build(snapshot);

            var collisions = files.GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Select(x => x.ModId).Distinct(PathRules.Comparer).Count() > 1)
                .ToArray();
            Assert.NotEmpty(collisions);
            Assert.True(a.IsBlocked);
            Assert.Equal(
                a.Conflicts.Select(x => (x.Path,x.Kind,x.WinnerModId,x.ReasonCode,x.Blocking)),
                b.Conflicts.Select(x => (x.Path,x.Kind,x.WinnerModId,x.ReasonCode,x.Blocking)));
            Assert.Empty(a.Changes);
            Assert.Empty(b.Changes);

            foreach (var group in collisions)
            {
                var decision = a.Conflicts.Single(x => PathRules.Comparer.Equals(x.Path, group.Key));
                Assert.True(decision.Blocking);
                Assert.Null(decision.WinnerModId);
                Assert.Equal("family-texture-choice", decision.ReasonCode);
            }
        }
    }

    [Fact]
    public void Large_shared_namespace_with_sparse_incompatibility_still_blocks()
    {
        const string path = @"nativePC\pl\f_equip\mod_hepsy\f_skin_NM.tex";
        var candidates = Enumerable.Range(0, 160)
            .Select(i => new ProviderCandidate($"m{i}", $"Mod {i}", i,
                new ModFileDescriptor($"m{i}", path, i.ToString("X64", CultureInfo.InvariantCulture), null, 100,
                    DateTimeOffset.UnixEpoch, FileClass.Texture)))
            .ToArray();
        var rule = new ConflictRule("bad", RuleKind.Incompatible, RuleScope.ModPair,
            "m3", "m151", null, null, "fixture", true, DateTimeOffset.UnixEpoch);

        var decision = new ConflictEngine().Decide(path, candidates, [rule],
            new Dictionary<string,string>(), new Dictionary<string,string>(),
            new Dictionary<(string,string),PairStats>());

        Assert.True(decision.Blocking);
        Assert.Equal(ConflictKind.Incompatible, decision.Kind);
    }
}
