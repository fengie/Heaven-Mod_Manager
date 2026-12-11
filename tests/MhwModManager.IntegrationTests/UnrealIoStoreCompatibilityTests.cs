using System.Buffers.Binary;
using System.Security.Cryptography;
using MhwModManager.App.ViewModels;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class UnrealIoStoreCompatibilityTests
{
    [Theory]
    [InlineData(0, 42, false)]
    [InlineData(0, 43, true)]
    [InlineData(1, 43, false)]
    public void PreviewComparesExactExportChunkAcrossDifferentContainerNames(
        byte secondChunkIndex, byte secondHash, bool expectsReview)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var game = GameProfile.Generic("stellar-blade", "Stellar Blade", root.FullName,
                "SB.exe", "SB/Content/Paks", "unreal-paks");
            var blobRoot = root.CreateSubdirectory("blobs");
            var store = new BlobStore(blobRoot.FullName, new ManagerDatabase(Path.Combine(root.FullName, "catalog.db")));
            ModDescriptor first = new("a", "a", "First package", root.FullName, true, 0);
            ModDescriptor second = new("b", "b", "Second package", root.FullName, true, 1);

            ModFileDescriptor Capture(ModDescriptor mod, byte[] table)
            {
                var digest = Convert.ToHexStringLower(SHA256.HashData(table));
                File.WriteAllBytes(store.PathFor(digest), table);
                return new(mod.Id, $@"root\SB\Content\Paks\~mods\{mod.Id}.utoc",
                    digest, null, table.Length, DateTimeOffset.UnixEpoch, FileClass.Other);
            }

            var a = Capture(first, WriteTable(0, 42));
            var b = Capture(second, WriteTable(secondChunkIndex, secondHash));
            var planner = new DeploymentPlanner(new ConflictEngine(game), game,
                pakAssets: new CapturedUnrealPakAssets(store).Read);
            var snapshot = new PlannerSnapshot([first, second], [a, b], [], new Dictionary<string, string>(),
                new Dictionary<string, string>(), new Dictionary<string, DeploymentManifestEntry>(),
                new Dictionary<string, string?>());
            var proposal = planner.Build(snapshot);
            Assert.False(proposal.IsBlocked);
            Assert.Equal(2, proposal.Changes.Count);
            var review = DeploymentReview.Project(proposal, snapshot.Mods);
            Assert.Equal(expectsReview, review.Any(row => row.Action == "Review overlap" &&
                row.ReasonCode == "unreal-iostore-export-overlap" &&
                row.Detail.Contains("First package", StringComparison.Ordinal) &&
                row.Detail.Contains("Second package", StringComparison.Ordinal)));
            Assert.DoesNotContain(review, row => row.Action == "Coverage incomplete");

            var baseline = new[] { a, b }.ToDictionary(file => file.Path, file =>
                new DeploymentManifestEntry(file.Path, file.ModId, file.BlobSha256, file.BlobSha256,
                    null, DateTimeOffset.UnixEpoch), PathRules.Comparer);
            var keep = planner.Build(snapshot with { CurrentManifest = baseline });
            Assert.DoesNotContain(keep.Conflicts, decision => decision.ReasonCode == "unreal-iostore-export-overlap");

            var invalid = WriteTable(0, 43);
            invalid[16] = 3;
            var partial = planner.Build(snapshot with { Files = [a, Capture(second, invalid)] });
            Assert.Contains(DeploymentReview.Project(partial, snapshot.Mods),
                row => row.Action == "Coverage incomplete" && row.ReasonCode == "unreal-iostore-coverage-incomplete");
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void ReaderRejectsTruncatedSignedAndEmptyDigestTables()
    {
        var valid = WriteTable(0, 42);
        Assert.Single(UnrealIoStoreExportReader.Read(new MemoryStream(valid))!);
        Assert.Null(UnrealIoStoreExportReader.Read(new MemoryStream(valid[..^1])));
        var signed = valid.ToArray();
        signed[80] |= 4;
        Assert.Null(UnrealIoStoreExportReader.Read(new MemoryStream(signed)));
        Assert.Null(UnrealIoStoreExportReader.Read(new MemoryStream(WriteTable(0, 0))));
    }

    private static string? RealReplayDirectory => Environment.GetEnvironmentVariable("MHW_REAL_IOSTORE_REPLAY");
    public static bool HasRealReplay => !string.IsNullOrWhiteSpace(RealReplayDirectory);

    [Fact(Skip = "Provide two verified local Stellar Blade triplets on the owning host",
        SkipUnless = nameof(HasRealReplay))]
    public Task RealStellarBladeOverlapSurfacesInPreviewAndUndoRestoresOriginalBytes() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            services.Settings.Update(settings => settings.BackgroundMetadataRefreshEnabled = false);
            var gameRoot = services.Paths.Game.GameRoot;
            const string targetFolder = @"SB\Content\Paks\~mods";
            var modsTarget = Directory.CreateDirectory(Path.Combine(gameRoot, targetFolder));
            await File.WriteAllBytesAsync(Path.Combine(modsTarget.FullName, "unmanaged.txt"), [4, 7, 1], ct);
            var originalGame = CaptureGame();

            var expectedDeployment = new Dictionary<string, string>(PathRules.Comparer);
            string[] labels = ["first", "second"];
            foreach (var label in labels)
            {
                var source = Path.Combine(Path.GetFullPath(RealReplayDirectory!), label);
                GameModIntakeService.RefuseReparseComponents(source);
                var files = Directory.GetFiles(source, "*", SearchOption.TopDirectoryOnly);
                Assert.Equal(3, files.Length);
                Assert.Equal(3, files.Select(Path.GetExtension).Distinct(PathRules.Comparer).Count());
                Assert.Single(files.Select(Path.GetFileNameWithoutExtension).Distinct(PathRules.Comparer));
                var package = Directory.CreateDirectory(Path.Combine(services.Paths.ModsRoot, label));
                foreach (var file in files)
                {
                    GameModIntakeService.RefuseReparseComponents(file);
                    Assert.True(Path.GetExtension(file).ToLowerInvariant() is ".pak" or ".utoc" or ".ucas");
                    Assert.InRange(new FileInfo(file).Length, 1, 2 * 1024 * 1024);
                    var name = Path.GetFileName(file);
                    expectedDeployment.Add(Path.Combine(targetFolder, name), HashFile(file));
                    File.Copy(file, Path.Combine(package.FullName, name));
                }
            }

            await services.Catalog.RefreshFoldersAsync(ct);
            var mods = await services.Database.GetModsAsync(ct);
            Assert.Equal(2, mods.Count);
            using var vm = new MainWindowViewModel(services) { RememberLastTab = false, ConfirmBeforeApply = false };
            try
            {
                foreach (var family in LogicalModFamilies.Build(mods, game: services.Paths.Game))
                    vm.Mods.Add(new ModRowViewModel(family, () => { }) { StagedEnabled = true });

                await vm.PreviewApplyCommand.ExecuteAsync(null);
                Assert.True(vm.HasPendingReview);
                Assert.Contains(vm.PendingReviewRows, row => row.ReasonCode == "unreal-iostore-export-overlap" &&
                    row.Action == "Review overlap");
                Assert.True(originalGame.SequenceEqual(CaptureGame()), "Preview changed the disposable game files.");

                await vm.ApplyCommand.ExecuteAsync(null);
                Assert.NotNull(vm.IoStoreReviewDetail);
                Assert.True(originalGame.SequenceEqual(CaptureGame()), "Direct Apply bypassed review.");
                Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);

                var changed = Assert.Single(vm.Mods, row => row.Members.Any(member => member.Name == "second"));
                changed.StagedEnabled = false;
                await vm.ApplyReviewedIoStoreCommand.ExecuteAsync(null);
                Assert.True(originalGame.SequenceEqual(CaptureGame()), "An earlier review authorized a changed selection.");
                Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);

                changed.StagedEnabled = true;
                await vm.ApplyCommand.ExecuteAsync(null);
                Assert.NotNull(vm.IoStoreReviewDetail);
                await vm.ApplyReviewedIoStoreCommand.ExecuteAsync(null);
                var applied = CaptureGame();
                Assert.Equal(originalGame.Length + expectedDeployment.Count, applied.Length);
                Assert.True(originalGame.All(applied.Contains), "Apply changed an unrelated baseline file.");
                Assert.True(expectedDeployment.All(applied.Contains), "Apply omitted or changed a triplet member.");
                var manifest = (await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest;
                Assert.Equal(expectedDeployment.Count, manifest.Count);
                Assert.All(await services.Database.GetModsAsync(ct), row => Assert.True(row.Enabled));

                await vm.UndoCommand.ExecuteAsync(null);
                Assert.True(originalGame.SequenceEqual(CaptureGame()), "Undo left files or changed the baseline.");
                Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);
                Assert.All(await services.Database.GetModsAsync(ct), row => Assert.False(row.Enabled));
            }
            finally
            {
                await vm.StopPageReadsAsync();
            }

            KeyValuePair<string, string>[] CaptureGame() =>
                Directory.GetFiles(gameRoot, "*", SearchOption.AllDirectories)
                    .Select(path => KeyValuePair.Create(Path.GetRelativePath(gameRoot, path), HashFile(path)))
                    .OrderBy(file => file.Key, StringComparer.OrdinalIgnoreCase).ToArray();

            static string HashFile(string path)
            {
                using var stream = File.OpenRead(path);
                return Convert.ToHexStringLower(SHA256.HashData(stream));
            }
        }, DiscoveredGameProfiles.Load().Single(game => game.Id == "stellar-blade"));

    internal static byte[] WriteTable(byte chunkIndex, byte hash)
    {
        // Version 2 header, one export ID, offset/length, one compression
        // block and one metadata record storing the declared digest.
        const int headerBytes = 144;
        const int metadataOffset = headerBytes + 12 + 10 + 12;
        var table = new byte[metadataOffset + 33];
        "-==--==--==--==-"u8.CopyTo(table);
        table[16] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(20), headerBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(24), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(28), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(32), 12);
        table[headerBytes] = 0xA5;
        table[headerBytes + 8] = chunkIndex;
        table[headerBytes + 11] = 2;
        table[metadataOffset] = hash;
        return table;
    }
}
