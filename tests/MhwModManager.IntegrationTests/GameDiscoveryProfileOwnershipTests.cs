using MhwModManager.Core;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class GameDiscoveryProfileOwnershipTests : IDisposable
{
    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("manager-discovery-owner-");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DiscoveryAtAnotherRootCannotReplaceSavedCanonicalProfile(bool originalExecutableExists)
    {
        var original = GameProfile.MonsterHunterWorld(Path.Combine(workspace.FullName, "chosen")) with
        {
            DisplayName = "Owner chosen label",
            SavePath = Path.Combine(workspace.FullName, "chosen-save"),
            Store = "Manual"
        };
        Directory.CreateDirectory(original.GameRoot);
        if (originalExecutableExists) File.WriteAllBytes(original.ExecutablePath, [0x4d, 0x5a]);
        var discovered = CreateDiscoveredProfile();
        var state = Path.Combine(workspace.FullName, "state");
        GameDiscoveryCandidate[] Candidates() => [Candidate(discovered)];
        var registry = new GameProfileRegistry(state, Candidates);
        registry.Upsert(original);
        registry.SetActive(original.Id);
        var before = File.ReadAllBytes(Path.Combine(state, "games.json"));

        Assert.False(registry.DiscoverAndRegisterInstalledGamesDetailed().HasChanges);
        var restarted = new GameProfileRegistry(state, Candidates);
        Assert.False(restarted.DiscoverAndRegisterInstalledGamesDetailed().HasChanges);
        Assert.Equal(original, Assert.Single(restarted.Load()));
        Assert.Equal(original.Id, restarted.GetActive()?.Id);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(state, "games.json")));
    }

    [Fact]
    public void FirstDiscoveryStillRegistersCanonicalProfile()
    {
        var discovered = CreateDiscoveredProfile();
        var registry = new GameProfileRegistry(Path.Combine(workspace.FullName, "state"),
            () => [Candidate(discovered)]);
        var result = registry.DiscoverAndRegisterInstalledGamesDetailed();
        Assert.Equal(discovered, Assert.Single(result.Added));
        Assert.Equal(discovered, Assert.Single(registry.Load()));
        Assert.False(registry.DiscoverAndRegisterInstalledGamesDetailed().HasChanges);
    }

    [Fact]
    public void ExplicitRelinkStillMovesTheRegisteredProfileWithoutLosingSavedChoices()
    {
        var original = GameProfile.MonsterHunterWorld(Path.Combine(workspace.FullName, "chosen")) with
        {
            DisplayName = "Owner chosen label",
            SavePath = Path.Combine(workspace.FullName, "chosen-save")
        };
        var discovered = CreateDiscoveredProfile();
        var registry = new GameProfileRegistry(Path.Combine(workspace.FullName, "state"),
            () => [Candidate(discovered)]);
        registry.Upsert(original);
        registry.SetActive(original.Id);
        var repaired = registry.RepairFromExecutable(original, discovered.ExecutablePath);
        Assert.Equal(original.Id, repaired.Id);
        Assert.Equal(original.DisplayName, repaired.DisplayName);
        Assert.Equal(original.SavePath, repaired.SavePath);
        Assert.Equal(discovered.GameRoot, repaired.GameRoot);
        Assert.False(registry.DiscoverAndRegisterInstalledGamesDetailed().HasChanges);
        Assert.Equal(repaired, Assert.Single(registry.Load()));
    }

    private GameProfile CreateDiscoveredProfile()
    {
        var profile = GameProfile.MonsterHunterWorld(Path.Combine(workspace.FullName, "discovered"));
        Directory.CreateDirectory(profile.GameRoot);
        File.WriteAllBytes(profile.ExecutablePath, [0x4d, 0x5a]);
        return profile;
    }

    private static GameDiscoveryCandidate Candidate(GameProfile profile) =>
        new("Monster Hunter: World", profile.GameRoot, profile.ExecutablePath, "Steam", "582010");

    public void Dispose() => workspace.Delete(recursive: true);
}
