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
}
