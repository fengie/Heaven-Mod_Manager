using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Linq;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class UnrealPakAssetCompatibilityTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OnePackageCannotConflictWithItsOwnPaks(bool includeOtherMod, bool matchesFirstPak)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var game = GameProfile.Generic("sifu", "Sifu", root.FullName, "Sifu.exe",
                "Sifu/Content/Paks", "unreal-paks");
            ModDescriptor bundle = new("bundle", "bundle", "Multi-pak package", root.FullName, true, 0);
            ModDescriptor other = new("other", "other", "Other package", root.FullName, includeOtherMod, 1);
            var blobRoot = root.CreateSubdirectory("blobs");
            var blobs = new BlobStore(blobRoot.FullName, new ManagerDatabase(Path.Combine(root.FullName, "catalog.db")));
            ModFileDescriptor Capture(ModDescriptor owner, string label, byte value)
            {
                var bytes = WritePak("Sifu/Content/", "Test/Thing.uasset", [value]);
                var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
                File.WriteAllBytes(blobs.PathFor(digest), bytes);
                return new(owner.Id, @"root\Sifu\Content\Paks\~mods\" + label + ".pak",
                    digest, null, bytes.Length, DateTimeOffset.UnixEpoch, FileClass.Other);
            }
            var files = new[] { Capture(bundle, "alpha", 1), Capture(bundle, "beta", 2),
                Capture(other, "gamma", matchesFirstPak ? (byte)1 : (byte)2) };
            var planner = new DeploymentPlanner(new ConflictEngine(game), game,
                pakAssets: new CapturedUnrealPakAssets(blobs).Read);
            var snapshot = new PlannerSnapshot([bundle, other], files, [],
                new Dictionary<string, string>(), new Dictionary<string, string>(),
                new Dictionary<string, DeploymentManifestEntry>(), new Dictionary<string, string?>());
            var plan = planner.Build(snapshot);
            Assert.Equal(includeOtherMod, plan.IsBlocked);
            Assert.DoesNotContain(plan.Conflicts, decision => decision.ReasonCode == "unreal-pak-coverage-incomplete");
            if (includeOtherMod)
            {
                Assert.Empty(plan.Changes);
                var decision = Assert.Single(plan.Conflicts, item => item.Blocking);
                Assert.Equal("unreal-pak-asset-conflict", decision.ReasonCode);
                Assert.Contains(bundle.Name, decision.Explanation);
                Assert.Contains(other.Name, decision.Explanation);
            }
            else
            {
                Assert.Equal(2, plan.Changes.Count);
                Assert.DoesNotContain(plan.Conflicts, decision => decision.ReasonCode == "unreal-pak-asset-conflict");
            }
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlannerLooksPastDifferentContainerNames(bool differentPayload)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var game = GameProfile.Generic("sifu", "Sifu", root.FullName, "Sifu.exe",
                "Sifu/Content/Paks", "unreal-paks");
            ModDescriptor left = new("left", "left", "Left pak", root.FullName, true, 0);
            ModDescriptor right = new("right", "right", "Right pak", root.FullName, true, 1);
            var blobRoot = root.CreateSubdirectory("blobs");
            var blobs = new BlobStore(blobRoot.FullName, new ManagerDatabase(Path.Combine(root.FullName, "catalog.db")));
            ModFileDescriptor Capture(ModDescriptor owner, string label, byte[] bytes)
            {
                var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
                File.WriteAllBytes(blobs.PathFor(digest), bytes);
                return new(owner.Id, @"root\Sifu\Content\Paks\~mods\" + label + ".pak",
                    digest, null, bytes.Length, DateTimeOffset.UnixEpoch, FileClass.Other);
            }
            var sourceBytes = WritePak("Sifu/Content/", "Test/Thing.uasset", [1, 2, 3]);
            var equivalentOrChanged = WritePak("Sifu/Content/Test/", "Thing.uasset",
                differentPayload ? [1, 2, 4] : [1, 2, 3]);
            var a = Capture(left, "alpha", sourceBytes);
            var b = Capture(right, "beta", equivalentOrChanged);
            var planner = new DeploymentPlanner(new ConflictEngine(game), game,
                pakAssets: new CapturedUnrealPakAssets(blobs).Read);
            var snapshot = new PlannerSnapshot([left, right], [a, b], [],
                new Dictionary<string, string>(), new Dictionary<string, string>(),
                new Dictionary<string, DeploymentManifestEntry>(), new Dictionary<string, string?>());
            var candidate = planner.Build(snapshot);
            Assert.Equal(differentPayload, candidate.IsBlocked);
            Assert.DoesNotContain(candidate.Conflicts, decision => decision.ReasonCode == "unreal-pak-coverage-incomplete");
            if (differentPayload)
            {
                Assert.Empty(candidate.Changes);
                var choice = Assert.Single(candidate.Conflicts, decision => decision.Blocking);
                Assert.Equal("unreal-pak-asset-conflict", choice.ReasonCode);
                Assert.Contains("Sifu/Content/Test/Thing.uasset", choice.Explanation);
            }
            else
            {
                Assert.Equal(2, candidate.Changes.Count);
                Assert.DoesNotContain(candidate.Conflicts, choice => choice.ReasonCode == "unreal-pak-asset-conflict");
            }

            // An already present pair can be removed, and unrelated work needs no
            // new Pak decision when the selected container bytes are unchanged.
            var baseline = new[] { a, b }.ToDictionary(file => file.Path, file =>
                new DeploymentManifestEntry(file.Path, file.ModId, file.BlobSha256, file.BlobSha256,
                    null, DateTimeOffset.UnixEpoch), PathRules.Comparer);
            var keep = planner.Build(snapshot with { CurrentManifest = baseline });
            Assert.False(keep.IsBlocked);
            var remove = planner.Build(snapshot with { CurrentManifest = baseline, Mods = [left, right with { Enabled = false }] });
            Assert.False(remove.IsBlocked);
            Assert.Equal(ChangeKind.Remove, Assert.Single(remove.Changes).Kind);

            // An unsupported container reports missing coverage without pretending
            // that the remainder proves compatibility.
            var opaque = Capture(right, "beta", [1, 2, 3]);
            var partial = planner.Build(snapshot with { Files = [a, opaque] });
            Assert.False(partial.IsBlocked);
            Assert.Contains(DeploymentReview.Project(partial, [left, right]), row =>
                row.Action == "Coverage incomplete" && row.ReasonCode == "unreal-pak-coverage-incomplete");
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void SelectAllReviewCountsAssetsAndIdentifiesExactPackagesEvenWithMatchingNames()
    {
        var game = GameProfile.Generic("sifu", "Sifu", Path.GetTempPath(), "Sifu.exe",
            "Sifu/Content/Paks", "unreal-paks");
        var mods = "abc".Select(c => c.ToString()).Select((id,index) =>
            new ModDescriptor(id,id,"Same name",Path.GetTempPath(),true,index)).ToArray();
        var files = mods.Select(m => new ModFileDescriptor(m.Id,
            @"root\Sifu\Content\Paks\~mods\" + m.Id + ".pak", new string(m.Id[0],64),
            null,100,DateTimeOffset.UnixEpoch,FileClass.Other)).ToArray();
        var planner = new DeploymentPlanner(new ConflictEngine(game), game, pakAssets: file =>
            Enumerable.Range(0,82).ToDictionary(i => $"Test/{i:D2}.uasset", _ => file.BlobSha256));
        var snapshot = new PlannerSnapshot(mods,files,[],new Dictionary<string,string>(),
            new Dictionary<string,string>(),new Dictionary<string,DeploymentManifestEntry>(),new Dictionary<string,string?>());
        var plan = planner.Build(snapshot);
        Assert.True(plan.IsBlocked);
        Assert.Empty(plan.Changes);
        var pair = Assert.IsType<PakConflictReview>(Assert.Single(DeploymentReview.Project(plan,mods)).PakReview);
        Assert.Equal(82,pair.TargetCount);
        Assert.Equal("Test/00.uasset",pair.ExampleAsset);
        Assert.Equal(2,pair.Options.Select(x => x.ModId).Distinct().Count());
        Assert.All(pair.Options,x => Assert.EndsWith(x.ModId + ".pak",x.PackagePath));
    }

    [Fact]
    public Task PreviewAndApplyReportEmbeddedConflictAndPreserveThePendingSelection()
    {
        var profile = GameProfile.Generic("sifu", "Sifu", Path.Combine(Path.GetTempPath(), "unused-sifu-fixture"),
            "Sifu.exe", "Sifu/Content/Paks", "unreal-paks");
        return IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            services.Settings.Update(settings => settings.BackgroundMetadataRefreshEnabled = false);
            var initial = new[] { (Name: "Alpha package", Leaf: "alpha", Payload: (byte)1),
                (Name: "Beta package", Leaf: "beta", Payload: (byte)2) };
            foreach (var item in initial)
            {
                var package = Directory.CreateDirectory(Path.Combine(services.Paths.ModsRoot, item.Name));
                await File.WriteAllBytesAsync(Path.Combine(package.FullName, item.Leaf + ".pak"),
                    WritePak("Sifu/Content/", "Test/Thing.uasset", [item.Payload]), ct);
                await File.WriteAllBytesAsync(Path.Combine(package.FullName, item.Leaf + ".sig"), [3], ct);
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
                Assert.Equal(0, vm.SelectedTab);
                Assert.True(vm.HasPendingReview);
                var blocker = Assert.Single(vm.PendingReviewRows);
                Assert.Equal("unreal-pak-asset-conflict", blocker.ReasonCode);
                Assert.Contains("Alpha package", blocker.Detail);
                Assert.Contains("Beta package", blocker.Detail);

                await vm.ApplyCommand.ExecuteAsync(null);
                Assert.Equal(0, vm.SelectedTab);
                Assert.Equal("unreal-pak-asset-conflict", Assert.Single(vm.PendingReviewRows).ReasonCode);
                Assert.All(vm.Mods, row => Assert.True(row.StagedEnabled == true));
                Assert.All(await services.Database.GetModsAsync(ct), row => Assert.False(row.Enabled));
                Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);

                var review = Assert.IsType<PakConflictReview>(vm.PakConflict);
                Assert.True(review.TargetCount > 0);
                Assert.Contains("Thing.uasset", review.ExampleAsset, StringComparison.OrdinalIgnoreCase);
                var beta = Assert.Single(review.Options, item => item.Name == "Beta package");
                var alpha = Assert.Single(review.Options, item => item.Name == "Alpha package");
                Assert.EndsWith("beta.pak", beta.PackagePath, StringComparison.OrdinalIgnoreCase);
                var root = new DirectoryInfo(AppContext.BaseDirectory);
                while (root is not null && !File.Exists(Path.Combine(root.FullName,"MhwModManager.sln"))) root = root.Parent;
                Assert.NotNull(root);
                var template = XDocument.Load(Path.Combine(root.FullName,"src","MhwModManager.App","MainWindow.xaml"))
                    .Descendants().Single(e => (string?)e.Attribute("ItemsSource") == "{Binding PakConflict.Options}");
                var panel = (ItemsControl)System.Windows.Markup.XamlReader.Parse(template.ToString());
                var host = new Window { Content = panel, DataContext = vm, Width = 450, Height = 250,
                    ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                try
                {
                    host.Show();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    host.UpdateLayout();
                    Assert.Equal(2,panel.Items.Count);
                    var presenter = Assert.IsType<ContentPresenter>(panel.ItemContainerGenerator.ContainerFromItem(beta));
                    var dock = Assert.IsType<DockPanel>(System.Windows.Media.VisualTreeHelper.GetChild(presenter,0));
                    var button = Assert.IsType<Button>(dock.Children[0]);
                    Assert.Same(vm.StageOffPakCommand,button.Command);
                    Assert.Same(beta,button.CommandParameter);
                    var peer = new ButtonAutomationPeer(button);
                    Assert.Equal("Stage off Beta package",peer.GetName());
                    ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!).Invoke();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.NotNull(vm.StageOffPakCommand.ExecutionTask);
                    await vm.StageOffPakCommand.ExecutionTask;
                }
                finally { host.Close(); }
                Assert.Null(vm.PakConflict);
                await vm.StageOffPakCommand.ExecuteAsync(alpha); // A stale action cannot change the survivor.
                Assert.True(Assert.Single(vm.Mods, row => row.ContainsMember(alpha.ModId)).StagedEnabled);
                Assert.False(Assert.Single(vm.Mods, row => row.ContainsMember(beta.ModId)).StagedEnabled);
                Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);
                Assert.DoesNotContain(vm.PendingReviewRows, row => row.ReasonCode == "unreal-pak-asset-conflict");
                await vm.ApplyCommand.ExecuteAsync(null);
                var manifest = (await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest;
                Assert.Equal(2, manifest.Count);
                Assert.All(manifest.Keys, path => Assert.Contains("alpha.", path, StringComparison.OrdinalIgnoreCase));
                Assert.All(manifest.Values, entry => Assert.True(File.Exists(services.Executor.Destination(entry.Path))));
            }
            finally
            {
                await vm.StopPageReadsAsync();
            }
        }, profile);
    }

    [Fact]
    public Task AutomaticDiscoveryRequiresCompleteCoverageWhenAddingToAnExistingPak() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            async Task<string> Discover(string name, byte[] bytes)
            {
                var package = Directory.CreateDirectory(Path.Combine(services.Paths.ModsRoot, name));
                await File.WriteAllBytesAsync(Path.Combine(package.FullName, name + ".pak"), bytes, ct);
                await services.Catalog.RefreshFoldersAsync(ct);
                return Assert.Single((await services.Database.GetSettingsByPrefixAsync("discovery.pending:", ct)).Values);
            }

            var first = await Discover("baseline", WritePak("Sifu/Content/", "Test/One.uasset", [1]));
            Assert.Equal(1, await MainWindowViewModel.ApplyDiscoveredAsync(services, [first], ct));
            var approved = await Discover("compatible", WritePak("Sifu/Content/", "Test/Two.uasset", [2]));
            Assert.Equal(1, await MainWindowViewModel.ApplyDiscoveredAsync(services, [approved], ct));
            var before = await services.PlannerSnapshots.LoadAsync(ct);
            Assert.Equal(2, before.CurrentManifest.Count);

            var opaque = await Discover("opaque", [1, 2, 3]);
            Assert.Equal(0, await MainWindowViewModel.ApplyDiscoveredAsync(services, [opaque], ct));
            var after = await services.PlannerSnapshots.LoadAsync(ct);
            Assert.False(Assert.Single(after.Mods, mod => mod.Id == opaque).Enabled);
            Assert.Empty(await services.Database.GetSettingsByPrefixAsync("discovery.pending:", ct));
            Assert.Equal(before.CurrentManifest.OrderBy(entry => entry.Key), after.CurrentManifest.OrderBy(entry => entry.Key));

            var explicitPlan = services.Planner.Build(after with
            {
                Mods = after.Mods.Select(mod => mod.Id == opaque ? mod with { Enabled = true } : mod).ToArray()
            });
            Assert.False(explicitPlan.IsBlocked);
            Assert.Contains(explicitPlan.Conflicts, decision => decision.ReasonCode == "unreal-pak-coverage-incomplete");
            Assert.Equal(ChangeKind.Add, Assert.Single(explicitPlan.Changes).Kind);
        }, DiscoveredGameProfiles.Load().Single(game => game.Id == "sifu"));

    [Fact]
    public void LargeSifuReplacementsUseEmbeddedMeshBytesAcrossDistinctPakNames()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var game = GameProfile.Generic("sifu", "Sifu", root.FullName, "Sifu.exe",
                "Sifu/Content/Paks", "unreal-paks");
            ModDescriptor left = new("a", "a", "First outfit", root.FullName, true, 0);
            ModDescriptor right = new("b", "b", "Second outfit", root.FullName, true, 1);
            var blobs = new BlobStore(root.CreateSubdirectory("blobs").FullName,
                new ManagerDatabase(Path.Combine(root.FullName, "catalog.db")));
            ModFileDescriptor Capture(ModDescriptor owner, byte value, string slot)
            {
                var (bytes, start) = WriteLegacyPak([value], false,
                    asset: $"Characters/MainChar/{slot}/Meshes/SK_{slot}_MainChar_01.uasset");
                // Relocate the small index without allocating a container-sized buffer.
                const int indexOffset = 65 * 1024 * 1024;
                System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(bytes.Length - 36), indexOffset);
                var temp = Path.Combine(root.FullName, "padded.pak");
                string digest;
                long length;
                using (var output = File.Create(temp))
                {
                    output.Write(bytes.AsSpan(0, start + 1));
                    output.Position = indexOffset;
                    output.Write(bytes.AsSpan(start + 1));
                    length = output.Length;
                    output.Position = 0;
                    digest = Convert.ToHexStringLower(SHA256.HashData(output));
                }
                File.Move(temp, blobs.PathFor(digest));
                return new(owner.Id, @"root\Sifu\Content\Paks\~mods\" + owner.Id + ".pak",
                    digest, null, length, DateTimeOffset.UnixEpoch, FileClass.Other);
            }
            var a = Capture(left, 1, "W");
            var b = Capture(right, 2, "W");
            var planner = new DeploymentPlanner(new ConflictEngine(game), game,
                pakAssets: new CapturedUnrealPakAssets(blobs).Read);
            var snapshot = new PlannerSnapshot([left, right], [a, b], [],
                new Dictionary<string, string>(), new Dictionary<string, string>(),
                new Dictionary<string, DeploymentManifestEntry>(), new Dictionary<string, string?>());
            var conflict = planner.Build(snapshot);
            Assert.True(conflict.IsBlocked);
            Assert.Empty(conflict.Changes);
            Assert.Equal("unreal-pak-asset-conflict", Assert.Single(conflict.Conflicts, x => x.Blocking).ReasonCode);
            foreach (var compatible in new[] { a with { ModId = right.Id, Path = b.Path }, Capture(right, 2, "M") })
            {
                var plan = planner.Build(snapshot with { Files = [a, compatible] });
                Assert.False(plan.IsBlocked);
                Assert.DoesNotContain(plan.Conflicts, x => x.ReasonCode == "unreal-pak-coverage-incomplete");
            }
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void ReaderRejectsEncryptedIndexesAndInvalidIndexDigest()
    {
        var bytes = WritePak("Sifu/Content/", "Test/Asset.uasset", [1, 2, 3]);
        var hash = Convert.ToHexStringLower(SHA256.HashData(new byte[] {1,2,3}));
        var ct = TestContext.Current.CancellationToken;
        using var correct = new MemoryStream(bytes);
        Assert.Equal(hash, Assert.Single(UnrealPakAssetReader.Read(correct, ct)!).Value);

        var footerStart = bytes.Length - 221;
        var encrypted = bytes.ToArray();
        encrypted[footerStart + 16] = 1;
        Assert.Null(UnrealPakAssetReader.Read(new MemoryStream(encrypted), ct));
        var corrupt = bytes.ToArray();
        corrupt[footerStart + 41] ^= 0xff;
        Assert.Null(UnrealPakAssetReader.Read(new MemoryStream(corrupt), ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsLegacyAssetBytesAndRejectsDamagedBlocks(bool compressed)
    {
        byte[] payload = [2, 4, 6, 8, 10];
        var (archive, dataStart) = WriteLegacyPak(payload, compressed);
        var ct = TestContext.Current.CancellationToken;
        using var input = new MemoryStream(archive);
        var asset = Assert.Single(UnrealPakAssetReader.Read(input, ct)!);
        Assert.Equal("Sifu/Content/Test/Legacy.uasset", asset.Key);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(payload)), asset.Value);

        archive[dataStart] ^= 0xff;
        Assert.Null(UnrealPakAssetReader.Read(input, ct));
    }

    [Theory]
    [InlineData(6000, true)]
    [InlineData(0, false)]
    public void SmallCompressedMapsHaveBoundedExpansion(int entropyBytes, bool supported)
    {
        var payload = new byte[65536];
        new Random(1180).NextBytes(payload.AsSpan(0, entropyBytes));
        var (archive, _) = WriteLegacyPak(payload, compressed: true);
        Assert.True(archive.Length * 8 < payload.Length);
        using var input = new MemoryStream(archive);
        var assets = UnrealPakAssetReader.Read(input, TestContext.Current.CancellationToken);
        if (supported)
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(payload)), Assert.Single(assets!).Value);
        else
            Assert.Null(assets);
    }

    [Fact]
    public void LegacyReaderRejectsOutputBeyondDeclaredSize()
    {
        var (archive, _) = WriteLegacyPak([2, 4, 6, 8, 10], compressed: true, declaredLength: 4);
        using var input = new MemoryStream(archive);
        Assert.Null(UnrealPakAssetReader.Read(input, TestContext.Current.CancellationToken));
    }

    private static (byte[] Archive, int DataStart) WriteLegacyPak(byte[] payload, bool compressed,
        int? declaredLength = null, string asset = "Test/Legacy.uasset")
    {
        var blockSize = payload.Length > 1024 ? 65536 : 3;
        var blocks = compressed ? payload.Chunk(blockSize).Select(block =>
        {
            using var output = new MemoryStream();
            using (var codec = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
                codec.Write(block);
            return output.ToArray();
        }).ToArray() : [];
        var stored = compressed ? blocks.SelectMany(block => block).ToArray() : payload;
        var dataStart = 53 + (compressed ? 4 + 16 * blocks.Length : 0);
        void Entry(BinaryWriter writer)
        {
            writer.Write(0L);
            writer.Write((long)stored.Length);
            writer.Write((long)(declaredLength ?? payload.Length));
            writer.Write(compressed ? 1 : 0);
#pragma warning disable CA5350 // Unreal requires SHA-1 fields in the PAK format.
            writer.Write(SHA1.HashData(stored));
            if (compressed)
            {
                writer.Write(blocks.Length);
                var position = (long)dataStart;
                foreach (var block in blocks)
                {
                    writer.Write(position);
                    position += block.Length;
                    writer.Write(position);
                }
            }
            writer.Write((byte)0);
            writer.Write(compressed ? blockSize : 0);
        }
        var index = Encode(writer =>
        {
            FString(writer, "../../../Sifu/Content/");
            writer.Write(1);
            FString(writer, asset);
            Entry(writer);
        });
        return (Encode(writer =>
        {
            Entry(writer);
            writer.Write(stored);
            var indexOffset = writer.BaseStream.Position;
            writer.Write(index);
            writer.Write(0x5a6f12e1u);
            writer.Write(3);
            writer.Write(indexOffset);
            writer.Write((long)index.Length);
            writer.Write(SHA1.HashData(index));
#pragma warning restore CA5350
        }), dataStart);
    }

    private static void FString(BinaryWriter writer, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value + "\0");
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static byte[] Encode(Action<BinaryWriter> body)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        body(writer);
        return stream.ToArray();
    }

    internal static byte[] WritePak(string mount, string relative, byte[] payload)
    {
        // Independent fixture writer for the uncompressed version 11 data header,
        // compact entry offset, directory list and footer. Assets are inert bytes.

        var directory = Encode(writer =>
        {
            var split = relative.LastIndexOf('/');
            writer.Write(1);
            FString(writer, split < 0 ? "/" : "/" + relative[..(split + 1)]);
            writer.Write(1);
            FString(writer, relative[(split + 1)..]);
            writer.Write(0);
        });
        return Encode(writer =>
        {
            writer.Write(0L);
            writer.Write((long)payload.Length);
            writer.Write((long)payload.Length);
            writer.Write(0);
#pragma warning disable CA5350 // Unreal requires SHA-1 fields in the PAK format.
            writer.Write(SHA1.HashData(payload));
            writer.Write((byte)0);
            writer.Write(0);
            writer.Write(payload);
            var directoryOffset = writer.BaseStream.Position;
            writer.Write(directory);
            var indexOffset = writer.BaseStream.Position;
            var index = Encode(primary =>
            {
                FString(primary, "../../../" + mount);
                primary.Write(1);
                primary.Write(0UL);
                primary.Write(0);
                primary.Write(1);
                primary.Write(directoryOffset);
                primary.Write((long)directory.Length);
                primary.Write(SHA1.HashData(directory));
                primary.Write(12);
                primary.Write(0xc0000000u);
                primary.Write(0);
                primary.Write(payload.Length);
                primary.Write(0);
            });
            writer.Write(index);
            writer.Write(new byte[17]);
            writer.Write(0x5a6f12e1u);
            writer.Write(11);
            writer.Write(indexOffset);
            writer.Write((long)index.Length);
            writer.Write(SHA1.HashData(index));
#pragma warning restore CA5350
            writer.Write(new byte[160]);
        });
    }
}
