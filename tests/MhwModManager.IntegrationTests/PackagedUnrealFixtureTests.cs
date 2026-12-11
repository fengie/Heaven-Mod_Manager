using System.Security.Cryptography;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class PackagedUnrealFixtureTests
{
    [Theory]
    [InlineData(2, true)]
    [InlineData(6, true)]
    [InlineData(104, false)]
    [InlineData(1000, false)]
    public void PositiveAutomaticFixturesHaveCompleteNonconflictingContainerCoverage(int count, bool nested)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var game = GameProfile.Generic("e2e-game-a", "Fixture", root.FullName, "Fake.exe",
                "Quartz/Content/Paks", "unreal-paks");
            var blobs = new BlobStore(root.CreateSubdirectory("blobs").FullName,
                new ManagerDatabase(Path.Combine(root.FullName, "catalog.db")));
            var mods = new List<ModDescriptor>();
            var files = new List<ModFileDescriptor>();
            for (var index = 0; index < count; index++)
            {
                var id = $"package-{index}";
                mods.Add(new(id, id, id, root.FullName, true, index));
                var members = nested && index == 0 ? 3 : 1;
                for (var member = 0; member < members; member++)
                {
                    var bytes = nested ? UnrealPackageFixtures.NestedMember(index, member) :
                        InstalledWpfModLifecycleE2ETests.WarmPackagePayload(index, 1000);
                    var extension = member switch { 1 => "utoc", 2 => "ucas", _ => "pak" };
                    var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
                    File.WriteAllBytes(blobs.PathFor(digest), bytes);
                    files.Add(new(id, $@"root\Quartz\Content\Paks\~mods\{id}.{extension}",
                        digest, null, bytes.Length, DateTimeOffset.UnixEpoch, FileClass.Other));
                    using var stream = new MemoryStream(bytes);
                    if (member == 0) Assert.NotEmpty(UnrealPakAssetReader.Read(stream, TestContext.Current.CancellationToken)!);
                    if (member == 1) Assert.NotEmpty(UnrealIoStoreExportReader.Read(stream)!);
                }
            }
            var snapshot = new PlannerSnapshot(mods, files, [], new Dictionary<string, string>(),
                new Dictionary<string, string>(), new Dictionary<string, DeploymentManifestEntry>(),
                new Dictionary<string, string?>());
            var planner = new DeploymentPlanner(new ConflictEngine(game), game,
                pakAssets: new CapturedUnrealPakAssets(blobs).Read);
            var plan = planner.Build(snapshot);
            Assert.False(plan.IsBlocked);
            Assert.All(plan.Conflicts, decision => Assert.Equal(ConflictKind.None, decision.Kind));
            Assert.Equal(files.Count, plan.Changes.Count);
        }
        finally { root.Delete(true); }
    }
}
