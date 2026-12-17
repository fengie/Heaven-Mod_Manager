using System.Xml.Linq;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class InstalledWpfAcceptanceContractTests
{
    private static readonly string[] PackagedAcceptanceEvents =
        ["opened", "synchronize", "reopened", "ready_for_review", "converted_to_draft"];

    [Fact]
    public void InstalledWpfMatrixDefersDraftsAndStartsWhenTheyBecomeReady()
    {
        var workflow = File.ReadAllText(Path.Combine(FindRepositoryRoot(),
            ".github", "workflows", "installed-wpf-mod-lifecycle-e2e.yml"));
        var trigger = Regex.Match(workflow, @"(?m)^    types: \[(?<events>[^\]]+)\]\r?$");
        Assert.True(trigger.Success);
        var events = trigger.Groups["events"].Value.Split(',',
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(PackagedAcceptanceEvents, events);
        Assert.Contains("    if: ${{ github.event_name != 'pull_request' || (github.event.action != 'converted_to_draft' && (github.event.action == 'ready_for_review' || !github.event.pull_request.draft)) }}",
            workflow, StringComparison.Ordinal);
        var concurrency = Regex.Match(workflow, @"(?ms)^concurrency:\r?\n(?<body>.*?)(?=^jobs:)");
        Assert.True(concurrency.Success);
        Assert.Contains("github.event.pull_request.draft && github.event.action != 'ready_for_review' && github.event.action != 'converted_to_draft' && 'draft' || 'active'",
            concurrency.Groups["body"].Value, StringComparison.Ordinal);
        Assert.Contains("cancel-in-progress: true", concurrency.Groups["body"].Value, StringComparison.Ordinal);
    }

    [Fact]
    public void ModDetailsTemplateLivesOutsideTheLibraryRows()
    {
        var document = XDocument.Load(Path.Combine(FindRepositoryRoot(),
            "src", "MhwModManager.App", "MainWindow.xaml"));
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => document.Descendants().Single(element =>
            (string?)element.Attribute(xaml + "Name") == name);

        var library = Named("ModLibraryGrid");
        var pane = Named("ModDetailsPane");
        Assert.Equal("Collapsed", (string?)library.Attribute("RowDetailsVisibilityMode"));
        Assert.Null(library.Attribute("RowDetailsTemplate"));
        Assert.DoesNotContain(library.Elements(), element => element.Name.LocalName == "DataGrid.RowDetailsTemplate");
        Assert.Same(Named("ModDockGrid"), pane.Parent);
        Assert.Equal("1", (string?)pane.Attribute("Grid.Row"));
        Assert.Equal("{StaticResource ModDetailsTemplate}",
            (string?)Named("DockedModDetails").Attribute("ContentTemplate"));
    }

    [Fact]
    public void UndoIsReachableFromVisibleModsPageWithoutSynthesizedKeyboardInput()
    {
        var root = FindRepositoryRoot();
        var document = XDocument.Parse(File.ReadAllText(Path.Combine(root,
            "src", "MhwModManager.App", "MainWindow.xaml")));
        var mods = document.Descendants().Single(element =>
            element.Name.LocalName == "TabItem" &&
            (string?)element.Attribute("Header") == "Mods");
        var undo = Assert.Single(mods.Descendants(), element =>
            element.Name.LocalName == "Button" &&
            (string?)element.Attribute("Content") == "Undo");

        Assert.Contains(document.Descendants(), element => element.Name.LocalName == "KeyBinding" &&
            (string?)element.Attribute("Key") == "Z" && (string?)element.Attribute("Modifiers") == "Control" &&
            (string?)element.Attribute("Command") == "{Binding UndoKeepingStageCommand}");
        Assert.Equal("{Binding UndoKeepingStageCommand}", (string?)undo.Attribute("Command"));
        Assert.Equal("Undo Last Applied Change",
            (string?)undo.Attribute("AutomationProperties.Name"));
    }

    [Fact]
    public void InstalledWpfWorkflowCanNeverBeScheduledOrRunOnPersistentDesktop()
    {
        var root = FindRepositoryRoot();
        var workflow = File.ReadAllText(Path.Combine(root,
            ".github", "workflows", "installed-wpf-mod-lifecycle-e2e.yml"));
        Assert.Contains("runs-on: windows-2025", workflow, StringComparison.Ordinal);
        Assert.Contains("RUNNER_ENVIRONMENT -ne 'github-hosted'", workflow, StringComparison.Ordinal);
        Assert.Contains("MHW_RUN_INSTALLED_WPF_E2E: '1'", workflow, StringComparison.Ordinal);
        var caseCount = typeof(InstalledWpfModLifecycleE2ETests).GetMethods()
            .Where(method => method.IsDefined(typeof(FactAttribute), true))
            .Sum(method => Math.Max(1, method.GetCustomAttributes(typeof(InlineDataAttribute), true).Length));
        Assert.Contains($"$expectedCases = {caseCount}\n", workflow.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("succeeded:", workflow, StringComparison.Ordinal);
        Assert.Contains("skipped:", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("schedule:", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("self-hosted", workflow.Split("runs-on:").Last()
            .Split("timeout-minutes:")[0], StringComparison.Ordinal);
    }

    [Fact]
    public void WarmLibraryBenchmarkIsManualAndKeepsTheFullAcceptanceSeparate()
    {
        var workflow = File.ReadAllText(Path.Combine(FindRepositoryRoot(),
            ".github", "workflows", "installed-wpf-mod-lifecycle-e2e.yml"));
        Assert.Matches(@"(?ms)^      - name: Measure warm Auto Select at two library sizes\r?\n[^\n]*github\.event_name == 'workflow_dispatch' && inputs\.benchmark_warm_library", workflow);
        Assert.Matches(@"(?ms)^      - name: Verify four early package and Inbox cases\r?\n[^\n]*github\.event_name != 'workflow_dispatch' \|\| \(!inputs\.benchmark_warm_library && inputs\.diagnostic_profile == ''\)", workflow);
        Assert.Contains("steps.picker.outcome == 'success'", workflow, StringComparison.Ordinal);
        Assert.Contains("foreach ($count in @(100, 1000))", workflow, StringComparison.Ordinal);
        Assert.Contains(nameof(InstalledWpfModLifecycleE2ETests.WarmAutoSelectPreservesAppliedUnrealPackages),
            workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void EarlyAcceptanceAndRemainingMatrixPartitionAllCases()
    {
        var workflow = File.ReadAllText(Path.Combine(FindRepositoryRoot(),
            ".github", "workflows", "installed-wpf-mod-lifecycle-e2e.yml"));
        var early = Regex.Match(workflow,
            @"(?ms)^      - name: Verify four early package and Inbox cases\r?\n(?<body>.*?)(?=^      - name:)");
        var remaining = Regex.Match(workflow,
            @"(?ms)^      - name: Verify remaining lifecycle cases and all registered game receipts\r?\n(?<body>.*?)(?=^      - name:)");
        Assert.True(early.Success && remaining.Success);
        Assert.True(early.Index < remaining.Index);

        var picker = nameof(InstalledWpfModLifecycleE2ETests.NestedUnrealPackagesRemainSeparateThroughPreviewApplyAndUndo);
        var inbox = nameof(InstalledWpfModLifecycleE2ETests.InboxDropsAppearInOpenModsAndPreserveStagedSelections);
        var methods = $"$methods = @(\"$class.{picker}\", \"$class.{inbox}\")";
        var earlyBody = early.Groups["body"].Value;
        var remainingBody = remaining.Groups["body"].Value;
        Assert.Contains(methods, earlyBody, StringComparison.Ordinal);
        Assert.Contains(methods, remainingBody, StringComparison.Ordinal);
        Assert.Contains("$output = @(& $runner '--filter-method' @methods 2>&1)", earlyBody, StringComparison.Ordinal);
        Assert.Contains("$filters = @('--filter-class', $class, '--filter-not-method') + $methods + $profiles", remainingBody, StringComparison.Ordinal);
        Assert.Contains("$filters = @('--filter-method') + $profiles", remainingBody, StringComparison.Ordinal);
        Assert.Contains("& $runner @filters 2>&1 |", remainingBody, StringComparison.Ordinal);
        Assert.Contains("if ($env:PART -ne '0') { return }", earlyBody, StringComparison.Ordinal);
        Assert.Contains("$i = $index - 1; $i -lt $inventory.Count; $i += 8", remainingBody, StringComparison.Ordinal);
        Assert.Contains("'[0,1,2,3,4,5,6,7,8]'", workflow, StringComparison.Ordinal);
        var jobs = workflow.ReplaceLineEndings("\n").Split("\n  desktops:\n");
        Assert.Equal(2, jobs.Length);
        Assert.Contains("dotnet publish", jobs[0], StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet publish", jobs[1], StringComparison.Ordinal);
        Assert.Contains("needs: build", jobs[1], StringComparison.Ordinal);
        Assert.Contains("artifact-ids: ${{ needs.build.outputs.artifact }}", jobs[1], StringComparison.Ordinal);
        Assert.Contains("EXPECTED_DIGEST: ${{ needs.build.outputs.digest }}", jobs[1], StringComparison.Ordinal);
        Assert.Matches(@"(?s)Get-FileHash -LiteralPath \$zip -Algorithm SHA256.*Wrong test bundle.*ExtractToDirectory.*Wrong candidate.*Prepare disposable WPF", jobs[1]);

        var earlyCases = typeof(InstalledWpfModLifecycleE2ETests).GetMethods()
            .Where(method => method.IsDefined(typeof(FactAttribute), true) &&
                (method.Name == picker || method.Name == inbox))
            .Sum(method => Math.Max(1, method.GetCustomAttributes(typeof(InlineDataAttribute), true).Length));
        Assert.Equal(4, earlyCases);
        Assert.Contains($"'total:\\s+{earlyCases}\\b'", earlyBody, StringComparison.Ordinal);
        Assert.Contains($"'succeeded:\\s+{earlyCases}\\b'", earlyBody, StringComparison.Ordinal);
        Assert.Contains($"$remainingCases = $expectedCases - {earlyCases} - $profiles.Count", remainingBody, StringComparison.Ordinal);
        foreach (var body in new[] { earlyBody, remainingBody })
        {
            Assert.Contains(@"'failed:\s+0\b'", body, StringComparison.Ordinal);
            Assert.Contains(@"'skipped:\s+0\b'", body, StringComparison.Ordinal);
            Assert.Contains("$exit -ne 0", body, StringComparison.Ordinal);
            Assert.DoesNotContain("continue-on-error", body, StringComparison.Ordinal);
        }
        Assert.Contains("steps.picker.outcome == 'success'", remainingBody, StringComparison.Ordinal);
        Assert.DoesNotContain("proof.json", earlyBody, StringComparison.Ordinal);
        Assert.Contains("if (!$receiptSummary.complete)", remainingBody, StringComparison.Ordinal);
        Assert.Contains("succeeded = if ($index -eq 0) { $remainingCases + 4 } else { $remainingCases }", remainingBody, StringComparison.Ordinal);
        Assert.DoesNotContain("proof.json", remainingBody, StringComparison.Ordinal);
        Assert.Contains("needs.desktops.result != 'success'", workflow, StringComparison.Ordinal);
        Assert.True(workflow.IndexOf("Join-InstalledWpfProfiles.ps1 -InventoryPath", StringComparison.Ordinal) > early.Index);
        Assert.Contains("joined/proof.json", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void SingleProfileDiagnosticCannotProduceFullAcceptanceProof()
    {
        var workflow = File.ReadAllText(Path.Combine(FindRepositoryRoot(),
            ".github", "workflows", "installed-wpf-mod-lifecycle-e2e.yml"));
        var diagnostic = Regex.Match(workflow, @"(?ms)^      - name: Diagnose one registered game.*?(?=^      - name:)");
        Assert.True(diagnostic.Success);
        var step = diagnostic.Value;
        Assert.Contains("github.event_name == 'workflow_dispatch' && inputs.diagnostic_profile != ''", step, StringComparison.Ordinal);
        Assert.Contains("tests/fixtures/discovered-games/games.json", step, StringComparison.Ordinal);
        Assert.Contains("MHW_DISCOVERED_GAME_REGISTRY = $registry", step, StringComparison.Ordinal);
        Assert.Contains(nameof(InstalledWpfModLifecycleE2ETests.EveryDiscoveredGameRunsItsOwnInstalledModLifecycle), step, StringComparison.Ordinal);
        Assert.Contains(nameof(InstalledWpfModLifecycleE2ETests.EveryDiscoveredGameCanRelinkItsMovedExecutable), step, StringComparison.Ordinal);
        Assert.Contains("$receipts.expectedCount -ne 2 -or !$receipts.complete", step, StringComparison.Ordinal);
        Assert.Contains("diagnostic-profile.json", step, StringComparison.Ordinal);
        Assert.DoesNotContain("proof.json", step, StringComparison.Ordinal);
        Assert.Contains("$env:MHW_DIAGNOSTIC_PROFILE -and $env:MHW_BENCHMARK_REQUESTED -eq 'true'", workflow, StringComparison.Ordinal);
        Assert.Contains("'installed-wpf-profile-diagnostic' || inputs.benchmark_warm_library && 'installed-wpf-warm' || 'wpf-part'", workflow, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(workflow, "proof\\.json"));
    }

    [Fact]
    public void WarmLibraryFixtureKeepsDistinctPayloadsAcrossTheByteBoundary()
    {
        void AssertAsset(int index, int count, byte[] expected)
        {
            using var pak = new MemoryStream(InstalledWpfModLifecycleE2ETests.WarmPackagePayload(index, count));
            var assets = UnrealPakAssetReader.Read(pak, TestContext.Current.CancellationToken);
            Assert.NotNull(assets);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(expected)), Assert.Single(assets).Value);
        }
        AssertAsset(99, 100, [31, 99, 90]);
        AssertAsset(255, 1000, [31, 0, 255, 90]);
        AssertAsset(256, 1000, [31, 1, 0, 90]);
        Assert.Equal(1000, Enumerable.Range(0, 1000)
            .Select(index => Convert.ToHexString(InstalledWpfModLifecycleE2ETests.WarmPackagePayload(index, 1000)))
            .Distinct(StringComparer.Ordinal)
            .Count());
    }

    [Fact]
    public void InstalledWpfWorkflowWatchesAllProductDependencies()
    {
        var workflow = File.ReadAllText(Path.Combine(FindRepositoryRoot(),
            ".github", "workflows", "installed-wpf-mod-lifecycle-e2e.yml"));
        var trigger = Regex.Match(workflow, @"(?ms)^  pull_request:\r?\n(?<body>.*?)(?=^  workflow_dispatch:)");
        Assert.True(trigger.Success);
        string[] paths =
        [
            "src/**",
            "Directory.Build.props",
            "Directory.Packages.props",
            "global.json",
            "data/**",
            "tests/MhwModManager.IntegrationTests/InstalledWpfModLifecycleE2ETests.cs",
            "tests/MhwModManager.IntegrationTests/InstalledWpfModLifecycleE2ETests.*.cs",
            "tests/fixtures/discovered-games/**",
            "tests/fixtures/packaged-ui/**"
        ];
        foreach (var path in paths)
            Assert.Matches($@"(?m)^      - '{Regex.Escape(path)}'\r?$", trigger.Groups["body"].Value);
    }

    [Fact]
    public void InstalledWpfWorkflowRequiresExactDependencyNoticeEvidenceBeforePublishing()
    {
        var root = FindRepositoryRoot();
        var workflow = File.ReadAllText(Path.Combine(root,
            ".github", "workflows", "installed-wpf-mod-lifecycle-e2e.yml"));
        var ordered = Regex.Match(workflow,
            @"(?ms)^      - name: Build strict Windows integration runner\r?\n.*?^      - name: Verify dependency notices before packaging\r?\n(?<gate>.*?)^      - name: Publish candidate app to disposable runner\r?\n");
        Assert.True(ordered.Success);
        var gate = ordered.Groups["gate"].Value;
        Assert.Contains("id: dependency_notice", gate, StringComparison.Ordinal);
        Assert.Contains("github.event.pull_request.head.sha || github.sha", gate, StringComparison.Ordinal);
        Assert.Contains("Assert-PackagedDependencyNotices.ps1", gate, StringComparison.Ordinal);
        Assert.DoesNotContain("continue-on-error", gate, StringComparison.Ordinal);
        var publish = workflow[(ordered.Index + ordered.Length)..];
        Assert.StartsWith("        if: ${{ steps.dependency_notice.outcome == 'success' }}", publish, StringComparison.Ordinal);
        var runner = File.ReadAllText(Path.Combine(root, "scripts", "testing", "Assert-PackagedDependencyNotices.ps1"));
        Assert.Matches(@"(?ms)^Push-Location -LiteralPath \$repo\r?\ntry \{\r?\n    & \$runner .*?^\} finally \{\r?\n    Pop-Location\r?$", runner);
    }

    [Fact]
    public async Task MonsterHunterFailureRetainsItsDiagnosticBeforeStoppingTheLifecycle()
    {
        var directory = Directory.CreateTempSubdirectory("MhwLifecycleFailure-");
        var visits = new List<string>();
        try
        {
            var failure = await Assert.ThrowsAsync<Xunit.Sdk.TrueException>(() =>
                InstalledWpfModLifecycleE2ETests.VerifyAllGamesAsync("game", directory.FullName, (game, passed, _) =>
                {
                    visits.Add(game.Id);
                    passed.Add("startup");
                    if (game.IsMonsterHunterWorld) throw new InvalidOperationException("loader probe failed");
                    return Task.CompletedTask;
                }));
            Assert.Equal("monster-hunter-world", Assert.Single(visits));
            Assert.Contains("monster-hunter-world after startup: loader probe failed", failure.Message);
            var receipt = Assert.Single(directory.GetFiles());
            Assert.Equal("game-monster-hunter-world.json", receipt.Name);
            using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(receipt.FullName, TestContext.Current.CancellationToken));
            var record = json.RootElement;
            Assert.Equal("loader probe failed", record.GetProperty("error").GetString());
            Assert.Contains("InvalidOperationException", record.GetProperty("exceptionDetail").GetString());
            Assert.Equal("startup", Assert.Single(record.GetProperty("passed").EnumerateArray()).GetString());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void PreviouslyFailingLifecycleProfilesRunFirstAndEveryProfileRunsExactlyOnce()
    {
        var profiles = DiscoveredGameProfiles.Load();
        var lifecycle = InstalledWpfModLifecycleE2ETests.OrderAcceptanceProfiles(profiles, lifecycle: true);
        Assert.Equal("monster-hunter-world", lifecycle[0].Id);
        Assert.Collection(lifecycle.Skip(1).Take(2).Select(game => game.Id).Order(),
            id => Assert.Equal("bright-memory-infinite", id),
            id => Assert.Equal("sword-and-fairy-7", id));
        var expected = profiles.Select(game => game.Id).Order();
        Assert.Equal(expected, lifecycle.Select(game => game.Id).Order());

        var repair = InstalledWpfModLifecycleE2ETests.OrderAcceptanceProfiles(profiles, lifecycle: false);
        Assert.Equal(expected, repair.Select(game => game.Id).Order());
        Assert.Equal(repair[0].Id, profiles[0].Id);
    }

    [Fact]
    public void InstalledWpfMatrixHasBoundedInventoryBudgetAndStreamsEvidence()
    {
        var root = FindRepositoryRoot();
        var workflow = File.ReadAllText(Path.Combine(root,
            ".github", "workflows", "installed-wpf-mod-lifecycle-e2e.yml"));
        using var inventory = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root,
            "tests", "fixtures", "discovered-games", "games.json")));
        var profiles = inventory.RootElement.GetArrayLength();
        Assert.True(profiles > 0);
        var desktop = Regex.Match(workflow, @"(?ms)^  desktops:\r?\n(?<body>.*?)(?=^  installed-wpf:)");
        Assert.True(desktop.Success);
        var job = Regex.Match(desktop.Groups["body"].Value, @"(?m)^    timeout-minutes: (?<minutes>\d+)\r?$");
        var step = Regex.Match(workflow,
            @"(?ms)^      - name: Verify remaining lifecycle cases and all registered game receipts\r?\n(?<body>.*?)(?=^      - name:)");
        Assert.True(job.Success && step.Success);
        var matrix = Regex.Match(step.Groups["body"].Value, @"(?m)^        timeout-minutes: (?<minutes>\d+)\r?$");
        Assert.True(matrix.Success);
        var jobMinutes = int.Parse(job.Groups["minutes"].Value, System.Globalization.CultureInfo.InvariantCulture);
        var matrixMinutes = int.Parse(matrix.Groups["minutes"].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(matrixMinutes, profiles * 2, 100);
        Assert.InRange(jobMinutes, matrixMinutes + 15, 120);
        Assert.Contains("Tee-Object -Variable output", step.Groups["body"].Value, StringComparison.Ordinal);
        Assert.Contains("$exit = $LASTEXITCODE", step.Groups["body"].Value, StringComparison.Ordinal);
        Assert.Contains("if (!$receiptSummary.complete)", step.Groups["body"].Value, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "MhwModManager.sln")))
                return current.FullName;
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Repository checkout not found.");
    }
}
