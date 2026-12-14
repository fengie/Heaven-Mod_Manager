using System.IO.Compression;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.App.ViewModels;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class ManagerDistributionTests
{
    private static readonly string[] Product =
    [
        "MHW Mod Manager.exe", "MHW Mod Manager.dll", "MhwModManager.Core.dll",
        "MhwModManager.Storage.dll", "MhwModManager.Filesystem.dll"
    ];

    [Fact]
    public void IntactSideloaderChecksFilesBeforeAcceptingTheManifest()
    {
        foreach (var bundled in new[] { false, true })
        {
            using var input = new MemoryStream();
            using (var zip = new ZipArchive(input, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var writer = new StreamWriter(zip.CreateEntry("manifest.xml").Open()))
                    writer.Write("<manifest schema-ver='1'><guid>outfit</guid></manifest>");
                zip.CreateEntry("abdata/outfit");
                foreach (var name in Product)
                    zip.CreateEntry("tools/" + name + (bundled ? "" : "/"));
            }
            input.Position = 0;
            if (bundled)
                Assert.Contains("Manager distribution", Assert.Throws<InvalidDataException>(() => SideloaderZipmod.Read(input)).Message);
            else
                Assert.Equal("outfit", SideloaderZipmod.Read(input).Id);
        }
    }

    [Fact]
    public void DistributionIsNotAnAutomaticFolderOrDeclaredGameMod()
    {
        var game = GameProfile.MonsterHunterWorld(Path.GetTempPath());
        var files = Product.Select(name => "wrapper/NativePC/plugins/" + name.ToUpperInvariant()).ToArray();
        var result = ModBoundaryDiscovery.Discover(files);
        Assert.Equal(ModBoundaryKind.Review, Assert.Single(result.Candidates).Kind);
        Assert.Equal(files.Length, result.FileInventory!.Count);
        var detection = GameModIntakeClassifier.Classify([game], "Plugin", files, game.Id);
        Assert.Null(detection.GameId);
        Assert.Contains("Manager distribution", detection.Reason);
    }

    [Fact]
    public void SingleArchiveCannotUseInstallerOrNamedLoaderShortcut()
    {
        var game = GameProfile.MonsterHunterWorld(Path.GetTempPath()) with { AdapterId = "unreal-paks" };
        foreach (var installer in new[] { false, true })
        {
            string[] ordinary = installer ? ["Tool/fomod/ModuleConfig.xml"] :
                ["Tool/enabled.txt", "Tool/Scripts/main.lua"];
            var inspection = new ArchiveInspection(ordinary.Select(name => new ArchiveEntryInfo(name, 1, false)).ToArray(),
                false, false, false, ordinary.Length, "Tool");
            Assert.False(ModBoundaryDiscovery.RequiresGlobalArchiveIntake(inspection, "Download", game, installer));
            var mixed = inspection with
            {
                Entries = [.. inspection.Entries, .. Product.Select(name => new ArchiveEntryInfo("Tool/" + name, 1, false))],
                ExpandedBytes = ordinary.Length + Product.Length
            };
            Assert.True(ModBoundaryDiscovery.RequiresGlobalArchiveIntake(mixed, "Download", game, installer));
        }
    }

    [Fact]
    public void UnrelatedModBesideManagerStillHasItsOwnBoundary()
    {
        var files = Product.Select(name => "Tool/nativePC/plugins/" + name)
            .Append("Armor/nativePC/pl/model.mod3").ToArray();
        var result = ModBoundaryDiscovery.Discover(files.Reverse());
        Assert.Contains(result.Candidates, c => c.RelativePath == "Armor" && c.Kind == ModBoundaryKind.Folder);
        Assert.Contains(result.Candidates, c => c.RelativePath == "Tool" && c.Kind == ModBoundaryKind.Review);
    }

    [Fact]
    public void RootDistributionRequiresAllDistinctMarkersEvenWithDuplicateNames()
    {
        Assert.Equal("", Assert.Single(ManagerDistributionLayout.Directories(Product.Reverse())));
        Assert.Empty(ManagerDistributionLayout.Directories(Product.Skip(1).Concat(Product.Skip(1))));
    }

    [Fact]
    public void DisabledHistoricalCopyIsHarmlessButEnablingItStopsWrites()
    {
        var files = Product.Select(name => @"nativePC\plugins\" + name).ToArray();
        Assert.False(Plan(files, false).IsBlocked);
        var blocked = Plan(files, true);
        Assert.Contains(blocked.Conflicts, item => item.ReasonCode == "manager-distribution");
        Assert.Empty(blocked.Changes);
    }

    [Fact]
    public void SeparateDirectoriesAndPairedBootstrapsRemainEligible()
    {
        var files = Product.Select((name, i) => "nativePC/" + (i < 2 ? "one/" : "two/") + name).ToArray();
        Assert.False(Plan(files, true).IsBlocked);
        Assert.False(Plan(files[..2], true).IsBlocked);
    }

    [Fact]
    public Task StageAllSkipsHistoricalApplicationAndKeepsOtherChoices() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            using var vm = new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled = false };
            var app = new ModDescriptor("app", "Plugin", "Plugin", "source", false, 1);
            var mod = new ModDescriptor("armor", "Armor", "Armor", "armor", false, 2);
            var files = Product.Select(name => new ModFileDescriptor(app.Id, "nativePC/" + name,
                "digest", null, 1, DateTimeOffset.UnixEpoch, FileClass.Plugin)).ToArray();
            foreach (var family in LogicalModFamilies.Build([app, mod], files))
                vm.Mods.Add(new ModRowViewModel(family, () => { },
                    new Dictionary<string,(bool,int)> { [app.Id] = (true, 1) }));
            var excluded = Assert.Single(vm.Mods, row => row.IsManagerDistribution);
            Assert.False(excluded.CanEditParts);
            Assert.Contains("Manager", excluded.FamilyHint);
            await vm.EnableSelectedCommand.ExecuteAsync(vm.Mods.ToArray());
            Assert.False(excluded.StagedEnabled);
            Assert.True(vm.Mods.Single(row => !row.IsManagerDistribution).StagedEnabled);
            var old = new ModRowViewModel(LogicalModFamilies.Build([app with { Enabled = true }], files).Single(), () => { });
            Assert.True(old.CanStage);
            old.StagedEnabled = false;
            Assert.False(old.StagedEnabled);
            Assert.False(LogicalModFamilies.Build([app], files[..4]).Single().IsManagerDistribution);
        });

    private static DeploymentPlan Plan(string[] paths, bool enabled)
    {
        var mod = new ModDescriptor("fixture", "Plugin", "Plugin", "source", enabled, 1);
        var files = paths.Select(path => new ModFileDescriptor(mod.Id, path, "digest", null, 1,
            DateTimeOffset.UnixEpoch, FileClass.Plugin)).ToArray();
        return new DeploymentPlanner(new ConflictEngine()).Build(new PlannerSnapshot([mod], files, [],
            new Dictionary<string,string>(), new Dictionary<string,string>(),
            new Dictionary<string,DeploymentManifestEntry>(), new Dictionary<string,string?>()));
    }
}
