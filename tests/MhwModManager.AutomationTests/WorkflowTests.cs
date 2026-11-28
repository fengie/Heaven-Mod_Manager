using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;
using MhwModManager.Testing;

namespace MhwModManager.AutomationTests;

public sealed class WorkflowTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "umm-workflows-" + Guid.NewGuid().ToString("N"));
    private readonly FixtureDatabases databases = new();
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public WorkflowTests() => Directory.CreateDirectory(root);
    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public ValueTask DisposeAsync() => databases.DeleteFixtureAsync(root);
    private Task<ManagerDatabase> DatabaseAsync() =>
        databases.CreateAsync(Path.Combine(root, Guid.NewGuid().ToString("N") + ".db"), Token);
    private async Task SeedAsync(ManagerDatabase db, string id, bool enabled = false, string? nexusFile = null)
    {
        await db.UpsertModAsync(new(id, id, id, Path.Combine(root, id), enabled, 1, NexusModId: "42", NexusFileId: nexusFile, NexusVersion: "1"), Token);
        await db.ReplaceModFilesAsync(id, [new(id, @"nativePC\a.tex", new string('a', 64), null, 1, DateTimeOffset.UtcNow, FileClass.Texture)], Token);
    }
    private void CreateDirectoryJunction(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var info = new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start cmd.exe to create junction.");
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            var error = process.StandardError.ReadToEnd();
            var output = process.StandardOutput.ReadToEnd();
            throw new IOException($"Could not create test junction '{link}' -> '{target}'. Exit={process.ExitCode}; stdout={output}; stderr={error}");
        }
        databases.TrackJunction(link);
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
    }

    [Fact]
    public async Task RecipeRoundTripRemapsNexusIdentityWithoutEnablingLiveMods()
    {
        var source = await DatabaseAsync(); await SeedAsync(source, "old-pc-id", true, "7");
        var path = Path.Combine(root, "setup.mhwrecipe");
        await new CollectionRecipeService(source).ExportAsync(path, Token);
        var target = await DatabaseAsync(); await SeedAsync(target, "new-pc-id", false, "7");
        var service = new CollectionRecipeService(target);
        var preview = await service.PreviewAsync(path, Token);
        Assert.Equal(RecipeMatchKind.FoundThroughNexusIdentity, Assert.Single(preview.Matches).Kind);
        var profile = await service.ImportAsync(path, "Imported", Token);
        Assert.True((await new ProfileRepository(target).LoadAsync(profile, Token))["new-pc-id"].enabled);
        Assert.False(Assert.Single(await target.GetModsAsync(Token)).Enabled);
    }
    [Fact]
    public async Task RecipeHashMismatchCannotRestore()
    {
        var db = await DatabaseAsync(); await SeedAsync(db, "a", true);
        var path = Path.Combine(root, "hash.ummpack"); var service = new CollectionRecipeService(db);
        await service.ExportAsync(path, Token);
        await db.ReplaceModFilesAsync("a", [new("a", @"nativePC\a.tex", new string('b', 64), null, 1, DateTimeOffset.UtcNow, FileClass.Texture)], Token);
        Assert.Equal(RecipeMatchKind.HashMismatch, Assert.Single((await service.PreviewAsync(path, Token)).Matches).Kind);
        var profile = await service.ImportAsync(path, "Mismatch", Token);
        Assert.False((await new ProfileRepository(db).LoadAsync(profile, Token))["a"].enabled);
    }
    [Fact]
    public async Task RecipeRejectsDuplicateIdsAndWrongGame()
    {
        var db = await DatabaseAsync(); var path = Path.Combine(root, "bad.json");
        var recipe = new CollectionRecipe(2, DateTimeOffset.UtcNow, [new("a", "a", true, 1), new("A", "b", true, 2)]);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(recipe, Json), Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => new CollectionRecipeService(db).PreviewAsync(path, Token));
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(recipe with { Mods = [], GameId = "other-game" }, Json), Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => new CollectionRecipeService(db, GameProfile.MonsterHunterWorld(root)).PreviewAsync(path, Token));
    }
    [Fact]
    public async Task ProfilesStoreDeltasAndFollowParentEdits()
    {
        var db = await DatabaseAsync(); await SeedAsync(db, "a"); await SeedAsync(db, "b");
        var profiles = new ProfileRepository(db);
        var parent = await profiles.SaveAsync("Base", new Dictionary<string, (bool, int)> { ["a"] = (true, 1), ["b"] = (false, 2) }, ct: Token);
        var child = await profiles.SaveAsync("Child", new Dictionary<string, (bool, int)> { ["a"] = (true, 1), ["b"] = (true, 2) }, parent, Token);
        await using (var c = await db.OpenAsync(Token))
        {
            await using var cmd = c.CreateCommand(); cmd.CommandText = "SELECT COUNT(*) FROM profile_mods WHERE profile_id=$p"; cmd.Parameters.AddWithValue("$p", child);
            Assert.Equal(1L, await cmd.ExecuteScalarAsync(Token));
        }
        await profiles.SaveAsync("Base", new Dictionary<string, (bool, int)> { ["a"] = (true, 9), ["b"] = (false, 2) }, ct: Token);
        var resolved = await profiles.LoadAsync(child, Token);
        Assert.Equal((true, 9), resolved["a"]); Assert.Equal((true, 2), resolved["b"]);
        Assert.Equal(2, (await profiles.ListAsync(Token)).Single(p => p.Id == child).EnabledMods);
    }
    [Fact]
    public async Task ProfileCycleIsRejectedWithoutLosingPriorState()
    {
        var db = await DatabaseAsync(); await SeedAsync(db, "a"); var profiles = new ProfileRepository(db);
        var state = new Dictionary<string, (bool, int)> { ["a"] = (true, 1) };
        var a = await profiles.SaveAsync("a", state, ct: Token); var b = await profiles.SaveAsync("b", state, a, Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => profiles.SaveAsync("a", state, b, Token));
        Assert.Equal((true, 1), (await profiles.LoadAsync(a, Token))["a"]);
    }
    [Fact]
    public async Task RulesRejectCyclesAndInvalidExactProviders()
    {
        var db = await DatabaseAsync(); await SeedAsync(db, "a"); await SeedAsync(db, "b");
        var service = new RulesEditorService(db);
        await service.SaveAsync(new("ab", RuleKind.Overlay, RuleScope.ModPair, "a", "b", "b", null, "b overlays a", true, DateTimeOffset.UtcNow), Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.SaveAsync(new("ba", RuleKind.Overlay, RuleScope.ModPair, "b", "a", "a", null, "cycle", true, DateTimeOffset.UtcNow), Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.SaveAsync(new("exact", RuleKind.ExactWinner, RuleScope.ExactPath, null, null, "b", @"nativePC\missing.tex", "bad", true, DateTimeOffset.UtcNow), Token));
        Assert.Single((await db.LoadPlannerSnapshotAsync(Token)).Rules);
    }
    [Fact]
    public async Task InspectorAndProfileDiffUseActualPlannerWinner()
    {
        var db = await DatabaseAsync(); await SeedAsync(db, "a", true); await SeedAsync(db, "b", true);
        await new RulesEditorService(db).SaveAsync(new("exact", RuleKind.ExactWinner, RuleScope.ExactPath, null, null, "a", @"nativePC\a.tex", "explicit choice", true, DateTimeOffset.UtcNow), Token);
        var snapshot = await db.LoadPlannerSnapshotAsync(Token); var planner = new DeploymentPlanner(new ConflictEngine());
        var asset = Assert.Single(WorkflowAnalysis.Explore(snapshot, planner));
        Assert.Equal("a", asset.WinnerId); Assert.Contains(asset.Evidence, e => e.Decisive && e.Source == "Manual rule");
        var diff = WorkflowAnalysis.Compare(snapshot, planner, new Dictionary<string, (bool, int)> { ["a"] = (true, 1) }, new Dictionary<string, (bool, int)> { ["b"] = (true, 2) });
        Assert.Single(diff.ProviderChanges); Assert.Equal(2, diff.Mods.Count);
    }
    [Fact]
    public async Task PendingFileInspectionUsesStagedChoicesWithoutWritingCatalog()
    {
        var db = await DatabaseAsync();
        await SeedAsync(db, "a", true);
        await SeedAsync(db, "b");
        var planner = new DeploymentPlanner(new ConflictEngine());
        var inspector = new EffectiveInspectorService(new PlannerSnapshotRepository(db), planner);
        var staged = new Dictionary<string, (bool enabled, int priority)>(PathRules.Comparer)
        {
            ["a"] = (false, 1), ["b"] = (true, 2)
        };
        var explanation = await inspector.ExplainWhyAsync(@"nativePC\a.tex", staged, Token);
        Assert.NotNull(explanation);
        Assert.Equal("b", explanation.PlannedWinnerModId);
        Assert.False(explanation.AppliedMatchesPlan);
        Assert.Null(explanation.AppliedProviderModId);
        staged["a"] = (true, 1);
        var shared = Assert.Single(await inspector.HeatmapAsync(staged, Token));
        Assert.Equal(2, shared.ProviderCount);
        Assert.False(shared.NeedsChoice);
        Assert.True(Assert.Single(await db.GetModsAsync(Token), mod => mod.Id == "a").Enabled);
        Assert.False(Assert.Single(await db.GetModsAsync(Token), mod => mod.Id == "b").Enabled);
    }

    [Fact]
    public async Task ProfileComparisonShowsUnavailableEnabledIdentityAndExactProviderNames()
    {
        var db = await DatabaseAsync();
        await SeedAsync(db, "a", true);
        await SeedAsync(db, "b");
        var snapshot = await db.LoadPlannerSnapshotAsync(Token);
        var planner = new DeploymentPlanner(new ConflictEngine());
        var left = new Dictionary<string, (bool, int)> { ["a"] = (true, 1), ["missing-local-package"] = (true, 4) };
        var right = new Dictionary<string, (bool, int)> { ["b"] = (true, 2) };
        var diff = WorkflowAnalysis.Compare(snapshot, planner, left, right);
        var unavailable = Assert.Single(diff.UnavailableMods);
        Assert.Equal("missing-local-package", unavailable.ModId);
        Assert.True(unavailable.BeforeEnabled);
        Assert.False(unavailable.AfterEnabled);
        var transition = Assert.Single(diff.ProviderTransitions);
        Assert.Equal("a", transition.BeforeId);
        Assert.Equal("b", transition.AfterId);
        Assert.Equal(@"nativePC\a.tex", transition.Path);
    }

    [Fact]
    public async Task CrashMinimizerFindsCrossPartitionPairAndRejectsBadBaseline()
    {
        var engine = new CrashBisectorEngine();
        var result = await engine.RunAsync(["a", "b", "c", "d", "e", "f"], (set, _) => Task.FromResult(set.Contains("a") && set.Contains("f")), Token);
        Assert.False(result.Isolated); Assert.Equal(["a", "f"], result.Suspects); Assert.Contains("interacting", result.Message, StringComparison.OrdinalIgnoreCase);
        var baseline = await engine.RunAsync(["a"], (_, _) => Task.FromResult(true), Token); Assert.False(baseline.Isolated);
        var absent = await engine.RunAsync(["a"], (_, _) => Task.FromResult(false), Token); Assert.False(absent.Isolated);
    }
    [Fact]
    public async Task CrashProbeCancellationIsNotReportedAsAnIsolatedFailure()
    {
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new CrashBisectorEngine().RunAsync(["a"], (_, _) => { cts.Cancel(); return Task.FromResult(false); }, cts.Token));
    }
    [Fact]
    public async Task FomodSelectsOnlyChosenPayloadAndConditionalFiles()
    {
        var package = Path.Combine(root, "package"); Directory.CreateDirectory(Path.Combine(package, "fomod"));
        await File.WriteAllTextAsync(Path.Combine(package, "a.tex"), "A", Token); await File.WriteAllTextAsync(Path.Combine(package, "b.tex"), "B", Token);
        await File.WriteAllTextAsync(Path.Combine(package, "fomod", "ModuleConfig.xml"), """
        <config><moduleName>Test</moduleName><installSteps><installStep name="Body"><optionalFileGroups><group name="Texture" type="SelectExactlyOne"><plugins>
        <plugin name="A"><files><file source="a.tex" destination="body.tex"/></files><conditionFlags><flag name="body">a</flag></conditionFlags><typeDescriptor><type name="Optional"/></typeDescriptor></plugin>
        <plugin name="B"><files><file source="b.tex" destination="body.tex"/></files><typeDescriptor><type name="Optional"/></typeDescriptor></plugin>
        </plugins></group></optionalFileGroups></installStep></installSteps><conditionalFileInstalls><patterns><pattern><dependencies><flagDependency flag="body" value="a"/></dependencies><files><file source="a.tex" destination="bonus.tex"/></files></pattern></patterns></conditionalFileInstalls></config>
        """, Token);
        var service = new FomodInstallerService(package); var game = GameProfile.MonsterHunterWorld(root);
        Assert.Throws<InvalidDataException>(() => service.Plan(new HashSet<string>(), game));
        Assert.Throws<InvalidDataException>(() => service.Plan(new HashSet<string> { "0/0/0", "0/0/1" }, game));
        var selected = new HashSet<string> { "0/0/0" }; var destination = Path.Combine(root, "installed");
        await service.InstallAsync(selected, game, destination, Token);
        Assert.Equal("A", await File.ReadAllTextAsync(Path.Combine(destination, "nativePC", "body.tex"), Token));
        Assert.Equal(2, Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Length);
        Assert.Equal(64, service.Remember(selected).ConfigSha256.Length);
    }
    [Theory]
    [InlineData("<moduleDependencies><gameDependency version=\"1\"/></moduleDependencies>")]
    [InlineData("<requiredInstallFiles><file source=\"../outside.tex\" destination=\"a.tex\"/></requiredInstallFiles>")]
    [InlineData("<requiredInstallFiles><file source=\"a.tex\" destination=\"../../escape.tex\"/></requiredInstallFiles>")]
    public async Task FomodRejectsUnsupportedDependenciesAndTraversal(string content)
    {
        var package = Path.Combine(root, "unsafe"); Directory.CreateDirectory(Path.Combine(package, "fomod"));
        await File.WriteAllTextAsync(Path.Combine(package, "a.tex"), "A", Token);
        await File.WriteAllTextAsync(Path.Combine(package, "fomod", "ModuleConfig.xml"), "<config>" + content + "</config>", Token);
        Assert.Throws<InvalidDataException>(() => new FomodInstallerService(package).Plan(new HashSet<string>(), GameProfile.MonsterHunterWorld(root)));
    }
    [Fact]
    public async Task SmartInboxSourceArchiveFailureRollsBackPublishedMod()
    {
        var db = await DatabaseAsync();
        var mods = Path.Combine(root, "inbox-source-archive-failure-mods");
        var inbox = Path.Combine(root, "inbox-source-archive-failure-inbox");
        var state = Path.Combine(root, "inbox-source-archive-failure-state");
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(inbox);

        var source = Path.Combine(inbox, "Pack");
        Directory.CreateDirectory(Path.Combine(source, "nativePC"));
        await File.WriteAllTextAsync(Path.Combine(source, "nativePC", "item.tex"), "ITEM", Token);
        await File.WriteAllTextAsync(Path.Combine(inbox, "Processed"), "blocks Processed directory creation", Token);

        var blobs = new BlobStore(Path.Combine(state, "Blobs"), db);
        var catalog = new CatalogService(db, new ModScanner(db, blobs, new HashingService()), mods);
        var categories = new AutoCategoryService(db);
        var nexus = new NexusMetadataService(db, new PlannerSnapshotRepository(db), state);
        var service = new SmartInboxService(db, new ArchiveInspector(), catalog, nexus, categories, inbox, mods);

        var result = await service.ProcessAsync(Token);

        Assert.Equal(0, result.Imported);
        Assert.Equal(1, result.Skipped);
        Assert.True(Directory.Exists(source));
        Assert.False(Directory.Exists(Path.Combine(mods, "Pack")));
        await catalog.RefreshFoldersAsync(Token);
        Assert.Empty(await db.GetModsAsync(Token));
    }

    [Fact]
    public async Task SmartInboxRollbackFailureDoesNotReportCleanSkip()
    {
        if (!OperatingSystem.IsWindows()) return;
        var db = await DatabaseAsync();
        var mods = Path.Combine(root, "inbox-rollback-failure-mods");
        var inbox = Path.Combine(root, "inbox-rollback-failure-inbox");
        var state = Path.Combine(root, "inbox-rollback-failure-state");
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(inbox);

        var source = Path.Combine(inbox, "Pack");
        Directory.CreateDirectory(Path.Combine(source, "nativePC"));
        await File.WriteAllTextAsync(Path.Combine(source, "nativePC", "item.tex"), "ITEM", Token);
        await File.WriteAllTextAsync(Path.Combine(inbox, "Processed"), "blocks Processed directory creation", Token);

        var blobs = new BlobStore(Path.Combine(state, "Blobs"), db);
        var catalog = new CatalogService(db, new ModScanner(db, blobs, new HashingService()), mods);
        var categories = new AutoCategoryService(db);
        var nexus = new NexusMetadataService(db, new PlannerSnapshotRepository(db), state);
        string? blockedFile = null;
        var service = new SmartInboxService(
            db,
            new ArchiveInspector(),
            catalog,
            nexus,
            categories,
            inbox,
            mods,
            faultInjector: (point, destination) =>
            {
                if (point != SmartInboxFaultPoint.AfterPublishBeforeSourceArchive) return;
                blockedFile = Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories).Single();
                File.SetAttributes(blockedFile, File.GetAttributes(blockedFile) | FileAttributes.ReadOnly);
            });

        try
        {
            var failure = await Assert.ThrowsAsync<IOException>(() => service.ProcessAsync(Token));

            Assert.Contains("rollback", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(Directory.Exists(source));
            Assert.True(Directory.Exists(Path.Combine(mods, "Pack")));
            Assert.Empty(await db.GetModsAsync(Token));
        }
        finally
        {
            if (blockedFile is not null && File.Exists(blockedFile))
                File.SetAttributes(blockedFile, File.GetAttributes(blockedFile) & ~FileAttributes.ReadOnly);
        }
    }

    [Fact]
    public async Task SmartInboxFailedArchiveIsNeverCatalogedWhenLaterItemSucceeds()
    {
        var db = await DatabaseAsync();
        var mods = Path.Combine(root, "inbox-isolation-mods");
        var inbox = Path.Combine(root, "inbox-isolation-inbox");
        var state = Path.Combine(root, "inbox-isolation-state");
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(inbox);

        var failedArchive = Path.Combine(inbox, "A-first.zip");
        await WriteZipAsync(failedArchive, new Dictionary<string, string> { ["nativePC/first.bin"] = "FIRST" });
        var later = Path.Combine(inbox, "B-later");
        Directory.CreateDirectory(Path.Combine(later, "nativePC"));
        await File.WriteAllTextAsync(Path.Combine(later, "nativePC", "later.tex"), "LATER", Token);

        var failOnce = true;
        var inspector = new ArchiveInspector((point, _) =>
        {
            if (point == ArchiveExtractionFaultPoint.BeforePayloadWrite && failOnce)
            {
                failOnce = false;
                throw new IOException("injected partial archive failure");
            }
        });
        var blobs = new BlobStore(Path.Combine(state, "Blobs"), db);
        var catalog = new CatalogService(db, new ModScanner(db, blobs, new HashingService()), mods);
        var categories = new AutoCategoryService(db);
        var nexus = new NexusMetadataService(db, new PlannerSnapshotRepository(db), state);
        var service = new SmartInboxService(db, inspector, catalog, nexus, categories, inbox, mods);

        var result = await service.ProcessAsync(Token);

        Assert.Equal(1, result.Imported);
        Assert.Equal(1, result.Skipped);
        Assert.False(Directory.Exists(Path.Combine(mods, "A-first")));
        Assert.True(Directory.Exists(Path.Combine(mods, "B-later")));
        var rows = await db.GetModsAsync(Token);
        Assert.Equal(Path.GetFullPath(Path.Combine(mods, "B-later")), Path.GetFullPath(Assert.Single(rows).SourcePath));
    }

    [Fact]
    public async Task ArchiveImportFailureCannotBecomeCatalogVisible()
    {
        var db = await DatabaseAsync();
        var mods = Path.Combine(root, "manual-import-isolation-mods");
        var state = Path.Combine(root, "manual-import-isolation-state");
        Directory.CreateDirectory(mods);
        var archivePath = Path.Combine(root, "Manual Failure.zip");
        await WriteZipAsync(archivePath, new Dictionary<string, string> { ["nativePC/fail.bin"] = "FAIL" });

        var inspector = new ArchiveInspector((point, _) =>
        {
            if (point == ArchiveExtractionFaultPoint.BeforePayloadWrite)
                throw new IOException("injected manual import failure");
        });
        var blobs = new BlobStore(Path.Combine(state, "Blobs"), db);
        var catalog = new CatalogService(db, new ModScanner(db, blobs, new HashingService()), mods);
        var service = new ArchiveImportService(inspector, catalog, mods);

        await Assert.ThrowsAsync<IOException>(() => service.ImportAsync(archivePath, Token));
        await catalog.RefreshFoldersAsync(Token);

        Assert.Empty(Directory.EnumerateDirectories(mods));
        Assert.Empty(await db.GetModsAsync(Token));
    }

    [Fact]
    public async Task FomodPreparationStaysOutsideCatalogVisibleModsRoot()
    {
        var db = await DatabaseAsync();
        var mods = Path.Combine(root, "fomod-isolation-mods");
        var state = Path.Combine(root, "fomod-isolation-state");
        Directory.CreateDirectory(mods);
        var archivePath = Path.Combine(root, "Fomod Choice.zip");
        await WriteZipAsync(archivePath, new Dictionary<string, string>
        {
            ["a.tex"] = "A",
            ["fomod/ModuleConfig.xml"] = "<config><moduleName>Choice</moduleName><requiredInstallFiles><file source=\"a.tex\" destination=\"a.tex\"/></requiredInstallFiles></config>"
        });

        var blobs = new BlobStore(Path.Combine(state, "Blobs"), db);
        var catalog = new CatalogService(db, new ModScanner(db, blobs, new HashingService()), mods);
        var service = new ArchiveImportService(new ArchiveInspector(), catalog, mods);

        var preparation = await service.PrepareFomodAsync(archivePath, Token);
        try
        {
            var modsPrefix = Path.GetFullPath(mods).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Assert.False(Path.GetFullPath(preparation.StagingPath).StartsWith(modsPrefix, StringComparison.OrdinalIgnoreCase));
            await catalog.RefreshFoldersAsync(Token);
            Assert.Empty(await db.GetModsAsync(Token));
        }
        finally
        {
            await service.CancelFomodAsync(preparation);
        }
        Assert.False(Directory.Exists(preparation.StagingPath));
    }

    [Fact]
    public async Task FomodCancelRefusesToDeleteOutsideImportWorkspace()
    {
        var db = await DatabaseAsync();
        var mods = Path.Combine(root, "fomod-cancel-containment-mods");
        Directory.CreateDirectory(mods);
        var outside = Path.Combine(root, "must-survive-fomod-cancel");
        Directory.CreateDirectory(outside);
        var sentinel = Path.Combine(outside, "sentinel.txt");
        await File.WriteAllTextAsync(sentinel, "KEEP", Token);

        var package = Path.Combine(root, "fomod-cancel-package");
        Directory.CreateDirectory(Path.Combine(package, "fomod"));
        await File.WriteAllTextAsync(Path.Combine(package, "payload.bin"), "payload", Token);
        await File.WriteAllTextAsync(
            Path.Combine(package, "fomod", "ModuleConfig.xml"),
            "<config><moduleName>Test</moduleName><requiredInstallFiles><file source=\"payload.bin\" destination=\"payload.bin\"/></requiredInstallFiles></config>",
            Token);

        var importer = new ArchiveImportService(
            new ArchiveInspector(),
            new CatalogService(db, null!, mods),
            mods);
        var forged = new FomodImportPreparation(
            outside,
            Path.Combine(mods, "destination"),
            "forged",
            new FomodInstallerService(package));

        await importer.CancelFomodAsync(forged);

        Assert.True(Directory.Exists(outside));
        Assert.Equal("KEEP", await File.ReadAllTextAsync(sentinel, Token));
    }

    [Fact]
    public async Task ArchiveImportRejectsDescendantReparsePointBeforePublication()
    {
        if (!OperatingSystem.IsWindows()) return;

        var db = await DatabaseAsync();
        var mods = Path.Combine(root, "import-descendant-reparse-mods");
        var state = Path.Combine(root, "import-descendant-reparse-state");
        var external = Path.Combine(root, "import-descendant-reparse-external");
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(external);
        var sentinel = Path.Combine(external, "sentinel.txt");
        await File.WriteAllTextAsync(sentinel, "KEEP", Token);

        var archivePath = Path.Combine(root, "Nested Reparse.zip");
        await WriteZipAsync(archivePath, new Dictionary<string, string> { ["nativePC/item.bin"] = "ITEM" });

        var injected = false;
        string? redirect = null;
        var inspector = new ArchiveInspector((point, destination) =>
        {
            if (point != ArchiveExtractionFaultPoint.BeforePayloadWrite || injected) return;
            injected = true;
            var parent = Path.GetDirectoryName(destination)
                ?? throw new InvalidOperationException("Archive destination has no parent.");
            var staging = Directory.GetParent(parent)?.FullName
                ?? throw new InvalidOperationException("Archive staging path has no parent.");
            redirect = Path.Combine(staging, "redirect");
            CreateDirectoryJunction(redirect, external);
        });
        var blobs = new BlobStore(Path.Combine(state, "Blobs"), db);
        var catalog = new CatalogService(db, new ModScanner(db, blobs, new HashingService()), mods);
        var importer = new ArchiveImportService(inspector, catalog, mods);

        try
        {
            var failure = await Assert.ThrowsAsync<IOException>(() => importer.ImportAsync(archivePath, Token));

            Assert.True(injected);
            Assert.Contains("reparse point", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("KEEP", await File.ReadAllTextAsync(sentinel, Token));
            Assert.Empty(Directory.EnumerateDirectories(mods));

            var workspace = Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(mods))!,
                $".{Path.GetFileName(Path.GetFullPath(mods))}.import-work");
            var residue = Assert.Single(Directory.EnumerateDirectories(workspace));
            Assert.Equal(Path.Combine(residue, "redirect"), redirect);
            Assert.True(Directory.Exists(redirect));
        }
        finally
        {
            if (redirect is not null && Directory.Exists(redirect))
                Directory.Delete(redirect);
        }
    }

    [Fact]
    public async Task SmartInboxRollbackRefusesDescendantReparsePoint()
    {
        if (!OperatingSystem.IsWindows()) return;

        var db = await DatabaseAsync();
        var mods = Path.Combine(root, "inbox-descendant-reparse-mods");
        var inbox = Path.Combine(root, "inbox-descendant-reparse-inbox");
        var state = Path.Combine(root, "inbox-descendant-reparse-state");
        var external = Path.Combine(root, "inbox-descendant-reparse-external");
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(inbox);
        Directory.CreateDirectory(external);
        var sentinel = Path.Combine(external, "sentinel.txt");
        await File.WriteAllTextAsync(sentinel, "KEEP", Token);

        var source = Path.Combine(inbox, "Pack");
        Directory.CreateDirectory(Path.Combine(source, "nativePC"));
        await File.WriteAllTextAsync(Path.Combine(source, "nativePC", "item.tex"), "ITEM", Token);

        var blobs = new BlobStore(Path.Combine(state, "Blobs"), db);
        var catalog = new CatalogService(db, new ModScanner(db, blobs, new HashingService()), mods);
        var categories = new AutoCategoryService(db);
        var nexus = new NexusMetadataService(db, new PlannerSnapshotRepository(db), state);
        string? redirect = null;
        var service = new SmartInboxService(
            db,
            new ArchiveInspector(),
            catalog,
            nexus,
            categories,
            inbox,
            mods,
            faultInjector: (point, destination) =>
            {
                if (point != SmartInboxFaultPoint.AfterPublishBeforeSourceArchive) return;
                redirect = Path.Combine(destination, "redirect");
                CreateDirectoryJunction(redirect, external);
                throw new IOException("injected source archival failure after descendant reparse substitution");
            });

        try
        {
            var failure = await Assert.ThrowsAsync<IOException>(() => service.ProcessAsync(Token));

            Assert.Contains("rollback", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("KEEP", await File.ReadAllTextAsync(sentinel, Token));
            Assert.True(Directory.Exists(source));
            Assert.True(Directory.Exists(Path.Combine(mods, "Pack")));
            Assert.Empty(await db.GetModsAsync(Token));
        }
        finally
        {
            if (redirect is not null && Directory.Exists(redirect))
                Directory.Delete(redirect);
        }
    }

    [Fact]
    public async Task MigrationCommitAndUndoRestoreMetadataAndFilesTogether()
    {
        var db = await DatabaseAsync(); await SeedAsync(db, "old", true); await SeedAsync(db, "new");
        var game = Path.Combine(root, "game"); Directory.CreateDirectory(game);
        var blobs = new BlobStore(Path.Combine(root, "blobs"), db); var hash = new HashingService();
        foreach (var id in new[] { "old", "new" })
        {
            var source = Path.Combine(root, id + ".tex"); await File.WriteAllTextAsync(source, id, Token); var sha = await blobs.CaptureAsync(source, Token);
            await db.ReplaceModFilesAsync(id, [new(id, @"nativePC\a.tex", sha, null, id.Length, DateTimeOffset.UtcNow, FileClass.Texture)], Token);
        }
        await db.SetFamilyIdAsync("old", "family", Token);
        await new RulesEditorService(db).SaveAsync(new("pin", RuleKind.ExactWinner, RuleScope.ExactPath, null, null, "old", @"nativePC\a.tex", "pin", true, DateTimeOffset.UtcNow), Token);
        var planner = new DeploymentPlanner(new ConflictEngine()); var executor = new DeploymentExecutor(db, blobs, hash, game);
        Assert.True((await executor.ApplyAsync(planner.Build(await db.LoadPlannerSnapshotAsync(Token)), "initial", ct: Token)).Success);
        var migration = new UpdateMigrationService(db, planner, executor);
        var result = await migration.UpgradeAsync("old", "new", Token); Assert.True(result.Success, result.Exception?.ToString());
        var updated = await db.LoadPlannerSnapshotAsync(Token);
        Assert.True(updated.Mods.Single(m => m.Id == "old").IsSuperseded); Assert.Equal("family", updated.Mods.Single(m => m.Id == "new").FamilyId);
        Assert.Equal("new", Assert.Single(updated.Rules).WinnerModId);
        Assert.True((await executor.UndoLastAsync(Token)).Success);
        var restored = await db.LoadPlannerSnapshotAsync(Token);
        Assert.False(restored.Mods.Single(m => m.Id == "old").IsSuperseded); Assert.Null(restored.Mods.Single(m => m.Id == "new").FamilyId);
        Assert.Equal("old", Assert.Single(restored.Rules).WinnerModId);
        Assert.Equal("old", restored.CurrentManifest[@"nativePC\a.tex"].ProviderModId);
    }
    [Theory]
    [InlineData("after-file-write", false)]
    [InlineData("before-db-commit", false)]
    [InlineData("after-db-commit", true)]
    public async Task MigrationCrashRecoveryKeepsFilesAndMetadataOnSameSideOfCommit(string fault, bool committed)
    {
        var db = await DatabaseAsync(); await SeedAsync(db, "old", true); await SeedAsync(db, "new");
        var game = Path.Combine(root, "crash-game"); Directory.CreateDirectory(game);
        var blobs = new BlobStore(Path.Combine(root, "crash-blobs"), db); var hashing = new HashingService();
        foreach (var id in new[] { "old", "new" })
        {
            var source = Path.Combine(root, id + ".bin"); await File.WriteAllTextAsync(source, id, Token);
            await db.ReplaceModFilesAsync(id, [new(id, @"nativePC\a.tex", await blobs.CaptureAsync(source, Token), null, id.Length, DateTimeOffset.UtcNow, FileClass.Texture)], Token);
        }
        var planner = new DeploymentPlanner(new ConflictEngine()); var normal = new DeploymentExecutor(db, blobs, hashing, game);
        Assert.True((await normal.ApplyAsync(planner.Build(await db.LoadPlannerSnapshotAsync(Token)), "baseline", ct: Token)).Success);
        var crashing = new DeploymentExecutor(db, blobs, hashing, game, (step, _) => { if (step == fault) throw new SimulatedCrashException("test crash"); });
        await Assert.ThrowsAsync<SimulatedCrashException>(() => new UpdateMigrationService(db, planner, crashing).UpgradeAsync("old", "new", Token));
        await normal.RecoverIncompleteAsync(Token);
        var snapshot = await db.LoadPlannerSnapshotAsync(Token);
        Assert.Equal(committed, snapshot.Mods.Single(m => m.Id == "old").IsSuperseded);
        Assert.Equal(committed ? "new" : "old", snapshot.CurrentManifest[@"nativePC\a.tex"].ProviderModId);
        Assert.Equal(committed ? "new" : "old", await File.ReadAllTextAsync(normal.Destination(@"nativePC\a.tex"), Token));
    }

    [Fact]
    public async Task MigrationStaleMetadataRollsBackFilesWithoutOverwritingExternalEdit()
    {
        var db = await DatabaseAsync(); await SeedAsync(db, "old", true); await SeedAsync(db, "new");
        var game = Path.Combine(root, "stale-game"); Directory.CreateDirectory(game);
        var blobs = new BlobStore(Path.Combine(root, "stale-blobs"), db); var hashing = new HashingService();
        foreach (var id in new[] { "old", "new" })
        {
            var source = Path.Combine(root, id + ".bin"); await File.WriteAllTextAsync(source, id, Token);
            await db.ReplaceModFilesAsync(id, [new(id, @"nativePC\a.tex", await blobs.CaptureAsync(source, Token), null, id.Length, DateTimeOffset.UtcNow, FileClass.Texture)], Token);
        }
        await db.SetFamilyIdAsync("old", "original-family", Token);
        var planner = new DeploymentPlanner(new ConflictEngine()); var executor = new DeploymentExecutor(db, blobs, hashing, game);
        Assert.True((await executor.ApplyAsync(planner.Build(await db.LoadPlannerSnapshotAsync(Token)), "baseline", ct: Token)).Success);
        var preview = await new UpdateMigrationService(db, planner, executor).PreviewAsync("old", "new", Token);
        await db.SetFamilyIdAsync("new", "external-edit", Token);
        var result = await executor.ApplyWithMetadataAsync(preview.Plan, "stale migration", preview.Metadata, preview.Snapshot.Mods.ToDictionary(m => m.Id, m => (m.Enabled, m.Priority)), ct: Token);
        Assert.False(result.Success); Assert.True(result.RollbackCompleted);
        var snapshot = await db.LoadPlannerSnapshotAsync(Token);
        Assert.Equal("external-edit", snapshot.Mods.Single(m => m.Id == "new").FamilyId);
        Assert.False(snapshot.Mods.Single(m => m.Id == "old").IsSuperseded);
        Assert.Equal("old", await File.ReadAllTextAsync(executor.Destination(@"nativePC\a.tex"), Token));
    }

    [Fact]
    public async Task RecipeFamiliesRestoreOnlyAfterExplicitAction()
    {
        var source = await DatabaseAsync(); await SeedAsync(source, "a", true, "1"); await SeedAsync(source, "b", true, "2");
        await source.ChainManualFamilyAsync("a", ["a"], [["b"]], "Outfit", Token);
        var recipe = Path.Combine(root, "family.mhwrecipe"); await new CollectionRecipeService(source).ExportAsync(recipe, Token);
        var target = await DatabaseAsync(); await SeedAsync(target, "local-a", false, "1"); await SeedAsync(target, "local-b", false, "2");
        var importer = new CollectionRecipeService(target); await importer.ImportAsync(recipe, "family profile", Token);
        Assert.All(await target.GetModsAsync(Token), m => Assert.Null(m.FamilyId));
        Assert.Equal(1, await importer.RestoreFamiliesAsync(recipe, Token));
        Assert.Equal(0, await importer.RestoreFamiliesAsync(recipe, Token));
        var mods = await target.GetModsAsync(Token); Assert.Single(mods.Select(m => m.FamilyId).Distinct());
        Assert.Equal("Optional", mods.Single(m => m.Id == "local-b").FamilyRole);
        Assert.All(mods, m => Assert.False(m.Enabled));
    }

    [Fact]
    public async Task IncompatibilityBlocksDisjointPackages()
    {
        var db = await DatabaseAsync(); await SeedAsync(db, "a", true); await SeedAsync(db, "b", true);
        await db.ReplaceModFilesAsync("b", [new("b", @"nativePC\other.tex", new string('b', 64), null, 1, DateTimeOffset.UtcNow, FileClass.Texture)], Token);
        await new RulesEditorService(db).SaveAsync(new("no", RuleKind.Incompatible, RuleScope.ModPair, "a", "b", null, null, "Known interaction", true, DateTimeOffset.UtcNow), Token);
        var plan = new DeploymentPlanner(new ConflictEngine()).Build(await db.LoadPlannerSnapshotAsync(Token));
        Assert.True(plan.IsBlocked); Assert.Empty(plan.Changes); Assert.Contains(plan.Conflicts, d => d.Blocking && d.RuleId == "no");
    }

    [Fact]
    public void AdapterRegistryKeepsUnknownGamesConservative()
    {
        var unknown = GameProfile.Generic("test", "Test", root, "game.exe", "Mods", adapterId: "unregistered");
        Assert.False(GameAdapters.Resolve(unknown).SupportsMhwConflictSemantics);
        Assert.True(GameAdapters.Resolve(GameProfile.MonsterHunterWorld(root)).SupportsMhwConflictSemantics);
        Assert.Throws<InvalidOperationException>(() => GameAdapters.Register(new MonsterHunterWorldAdapter()));
    }

    private static async Task WriteZipAsync(string path, IReadOnlyDictionary<string, string> entries)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, contents) in entries)
        {
            var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
            await using var stream = entry.Open();
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(contents);
        }
    }

}
