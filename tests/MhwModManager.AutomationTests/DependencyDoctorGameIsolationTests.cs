using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Storage;
using MhwModManager.Testing;
using Xunit;

namespace MhwModManager.AutomationTests;

public sealed class DependencyDoctorGameIsolationTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "manager-loader-isolation-" + Guid.NewGuid().ToString("N"));
    private readonly FixtureDatabases databases = new();

    [Theory]
    [InlineData("mhw", "dinput8.dll", true)]
    [InlineData("mhw", "loader.dll", true)]
    [InlineData("legacy", "dinput8.dll", true)]
    [InlineData("generic-files", "dinput8.dll", false)]
    [InlineData("generic-files", "loader.dll", false)]
    [InlineData("unreal-paks", "dinput8.dll", false)]
    [InlineData("unreal-paks", "loader.dll", false)]
    public async Task Native_loader_pair_requirement_belongs_to_Mhw_only(
        string adapter, string filename, bool expectMissing)
    {
        var ct = TestContext.Current.CancellationToken;
        var db = await databases.CreateAsync(Path.Combine(root, "state.db"), ct);
        var gameRoot = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
        var source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        GameProfile? game = adapter switch
        {
            "legacy" => null,
            "mhw" => GameProfile.MonsterHunterWorld(gameRoot),
            _ => GameProfile.Generic("fixture", "Fixture", gameRoot, "fixture.exe",
                adapter == "unreal-paks" ? "Project/Content/Paks" : "Mods", adapter)
        };
        await db.UpsertModAsync(new("fixture", "Fixture proxy", "Fixture proxy", source, false, 0), ct);
        await db.ReplaceModFilesAsync("fixture",
            [new("fixture", @"root\" + filename, new string('a', 64), null, 1,
                DateTimeOffset.UnixEpoch, FileClass.Plugin)], ct);
        var snapshots = new PlannerSnapshotRepository(db);
        var planner = new DeploymentPlanner(new ConflictEngine(game), game);
        var doctor = new DependencyDoctorService(db, gameRoot, game);
        var selected = new HashSet<string>(PathRules.Comparer) { "fixture" };
        var snapshot = await snapshots.LoadAsync(ct);
        var plan = planner.Build(snapshot with
        {
            Mods = snapshot.Mods.Select(mod => mod with { Enabled = true }).ToArray()
        });
        Assert.False(plan.IsBlocked);

        foreach (var effectivePlan in new DeploymentPlan?[] { null, plan })
        {
            var statuses = await doctor.ScanStageAsync(selected, effectivePlan, ct);
            if (expectMissing)
            {
                var failed = Assert.Single(statuses, status => !status.Ready);
                Assert.Equal("fixture", failed.ModId);
                Assert.Contains(failed.Missing, missing =>
                    missing.Contains("dinput8.dll and loader.dll", StringComparison.Ordinal));
            }
            else
            {
                Assert.DoesNotContain(statuses, status => !status.Ready);
            }
        }

        if (game is not null)
        {
            var result = await new AutoPopulateService(snapshots, planner, doctor, gameRoot, game).BuildAsync(ct);
            Assert.Equal(!expectMissing, result.State["fixture"].Enabled);
        }

        // This validates only the dependency boundary, not loader compatibility
        // or permission to deploy executable code to a real installation.
        Assert.False(Assert.Single(await db.GetModsAsync(ct)).Enabled);
        Assert.Empty((await snapshots.LoadAsync(ct)).CurrentManifest);
        Assert.Empty(Directory.EnumerateFileSystemEntries(gameRoot));
    }

    [Theory]
    [InlineData("generic-files")]
    [InlineData("unreal-paks")]
    public async Task Non_Mhw_declared_hard_dependencies_still_block(string adapter)
    {
        var ct = TestContext.Current.CancellationToken;
        var db = await databases.CreateAsync(Path.Combine(root, "state.db"), ct);
        var gameRoot = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
        var source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        var game = GameProfile.Generic("fixture", "Fixture", gameRoot, "fixture.exe",
            adapter == "unreal-paks" ? "Project/Content/Paks" : "Mods", adapter);
        await db.UpsertModAsync(new("fixture", "Fixture proxy", "Fixture proxy", source, false, 0), ct);
        await db.ReplaceModFilesAsync("fixture",
            [new("fixture", @"root\dinput8.dll", new string('a', 64), null, 1,
                DateTimeOffset.UnixEpoch, FileClass.Plugin)], ct);
        await File.WriteAllTextAsync(Path.Combine(source, "mod-manager.requirements.json"),
            """{"mods":["missing-dependency"]}""", ct);

        var doctor = new DependencyDoctorService(db, gameRoot, game);
        var status = Assert.Single(await doctor.ScanStageAsync(
            new HashSet<string>(PathRules.Comparer) { "fixture" }, ct), value => !value.Ready);
        Assert.Contains(status.Missing, missing => missing.Contains("missing-dependency", StringComparison.Ordinal));
        Assert.DoesNotContain(status.Missing, missing =>
            missing.Contains("dinput8.dll and loader.dll", StringComparison.Ordinal));
        Assert.False(Assert.Single(await db.GetModsAsync(ct)).Enabled);
        Assert.Empty(Directory.EnumerateFileSystemEntries(gameRoot));
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public ValueTask DisposeAsync() => databases.DeleteFixtureAsync(root);
}
