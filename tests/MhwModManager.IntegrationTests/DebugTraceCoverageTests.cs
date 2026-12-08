using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class DebugTraceCoverageTests
{
    [Fact]
    public void ExternalProcessesCannotBypassMasterProcessTrace()
    {
        var root = FindRepositoryRoot();
        var src = Path.Combine(root, "src");
        var offenders = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.EndsWith(Path.Combine("MhwModManager.Core", "MasterDebugLog.cs"), StringComparison.OrdinalIgnoreCase))
            .Where(path => File.ReadAllText(path).Contains("Process.Start(", StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(offenders);
    }

    [Fact]
    public void CriticalLayersContainMasterTraceMarkers()
    {
        var root = FindRepositoryRoot();
        var required = new[]
        {
            Path.Combine("src", "MhwModManager.Storage", "ManagerDatabase.cs"),
            Path.Combine("src", "MhwModManager.Filesystem", "DeploymentExecutor.cs"),
            Path.Combine("src", "MhwModManager.Filesystem", "AtomicFileOps.cs"),
            Path.Combine("src", "MhwModManager.Automation", "AutomationCoordinator.cs"),
            Path.Combine("src", "MhwModManager.App", "ViewModels", "MainWindowViewModel.cs")
        };
        foreach (var relative in required)
        {
            var text = File.ReadAllText(Path.Combine(root, relative));
            Assert.Contains("MasterDebugLog", text, StringComparison.Ordinal);
        }
    }


    [Fact]
    public void MethodTraceScopesCannotBePlacedInsideObjectOrCollectionInitializers()
    {
        var root = FindRepositoryRoot();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var lines = File.ReadAllLines(path);
            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("using var __mhwTrace = MasterDebugLog.BeginMethod();", StringComparison.Ordinal)) continue;
                var open = i - 1;
                while (open >= 0 && string.IsNullOrWhiteSpace(lines[open])) open--;
                if (open < 0 || !StringComparer.Ordinal.Equals(lines[open].Trim(), "{")) continue;
                var header = open - 1;
                while (header >= 0 && string.IsNullOrWhiteSpace(lines[header])) header--;
                if (header < 0) continue;
                var declaration = lines[header].Trim();
                Assert.False(
                    declaration.Contains("= new", StringComparison.Ordinal) || declaration.Contains("=new", StringComparison.Ordinal),
                    $"Method trace was inserted inside an initializer at {Path.GetRelativePath(root, path)}:{i + 1}. Header: {declaration}");
            }
        }
    }


    [Fact]
    public void FunctionVerificationPipelineIsFailClosed()
    {
        var root = FindRepositoryRoot();
        var verifier = File.ReadAllText(Path.Combine(root, "tests", "MhwModManager.FunctionVerifier", "Program.cs"));
        var verifyScript = File.ReadAllText(Path.Combine(root, "scripts", "release", "Verify-Release.ps1"));
        var buildScript = File.ReadAllText(Path.Combine(root, "scripts", "build", "Build-Release.ps1"));

        Assert.Contains("CSharpSyntaxTree.ParseText", verifier, StringComparison.Ordinal);
        Assert.Contains("exact-function-cache", verifier, StringComparison.Ordinal);
        Assert.Contains("changed-or-new", verifier, StringComparison.Ordinal);
        Assert.Contains("TraceRequired", verifier, StringComparison.Ordinal);
        Assert.Contains("Promote verified function fingerprints", verifyScript, StringComparison.Ordinal);
        Assert.Contains("Function cache promotion safely skipped", verifyScript, StringComparison.Ordinal);
        Assert.Contains("Promote verified function fingerprints", buildScript, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(root, ".verification", "function-status.json")));
        Assert.True(File.Exists(Path.Combine(root, ".verification", "trusted-v8.7.0-files.json")));
        Assert.True(File.Exists(Path.Combine(root, ".verification", "trusted-v8.7.0-src.zip")));
    }

    [Fact]
    public void MasterTracePropagatesObservedCallErrorsWithoutSwallowingThem()
    {
        var root = FindRepositoryRoot();
        var text = File.ReadAllText(Path.Combine(root, "src", "MhwModManager.Core", "MasterDebugLog.cs"));
        Assert.Contains("AsyncLocal<OperationScope?>", text, StringComparison.Ordinal);
        Assert.Contains("MarkExceptionObserved(ex)", text, StringComparison.Ordinal);
        Assert.Contains("scope.ObserveException(exception)", text, StringComparison.Ordinal);
        Assert.Contains("PASS-CHECK", text, StringComparison.Ordinal);
        Assert.Contains("PASS-WITH-ERROR-CHECK", text, StringComparison.Ordinal);
        Assert.Contains("ERROR-CHECK", text, StringComparison.Ordinal);
        Assert.Contains("exception-may-have-been-handled", text, StringComparison.Ordinal);
        Assert.Contains("Stopwatch.GetTimestamp()", text, StringComparison.Ordinal);
        Assert.Contains("Stopwatch.GetElapsedTime(startedTimestamp)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Stopwatch stopwatch = Stopwatch.StartNew()", text, StringComparison.Ordinal);
        Assert.Contains("if (verbose) CurrentOperation.Value = previousOperation;", text, StringComparison.Ordinal);
    }


    [Fact]
    public void FunctionVerifierRejectsGeneratedSourceAndValidatesTrustedSnapshot()
    {
        var root = FindRepositoryRoot();
        var verifier = File.ReadAllText(Path.Combine(root, "tests", "MhwModManager.FunctionVerifier", "Program.cs"));
        Assert.Contains("IsGeneratedBuildPath", verifier, StringComparison.Ordinal);
        Assert.Contains("part.Equals(\"obj\"", verifier, StringComparison.Ordinal);
        Assert.Contains("part.Equals(\"bin\"", verifier, StringComparison.Ordinal);
        Assert.Contains("Trusted source snapshot hash mismatch", verifier, StringComparison.Ordinal);
        Assert.Contains("Trusted source snapshot is missing", verifier, StringComparison.Ordinal);
        Assert.Contains("UncoveredExplicitCallSiteCount", verifier, StringComparison.Ordinal);
        Assert.Contains("ExplicitInterface", verifier, StringComparison.Ordinal);
    }

    [Fact]
    public void AgentHandoffContinuityIsFailClosedAndPropagating()
    {
        var root = FindRepositoryRoot();
        var start = File.ReadAllText(Path.Combine(root, "NEXT-AGENT-START-HERE.md"));
        var protocol = File.ReadAllText(Path.Combine(root, "_AGENT_CONTEXT", "CONTINUITY_PROTOCOL.md"));
        var preflight = File.ReadAllText(Path.Combine(root, "scripts", "testing", "Test-AgentHandoff.ps1"));
        var packager = File.ReadAllText(Path.Combine(root, "scripts", "build", "Build-Source-Handoff.ps1"));
        Assert.Contains("Do not break the chain", start, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Do not break the chain", protocol, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("propagateToNextAgent", preflight, StringComparison.Ordinal);
        Assert.Contains("SOURCE_HANDOFF_MANIFEST.json", packager, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(root, "_AGENT_CONTEXT", "handoff-manifest.json")));
    }

    [Fact]
    public void FirstChanceDetailLoggingIsOptInButScopeObservationRemainsActive()
    {
        var root = FindRepositoryRoot();
        var text = File.ReadAllText(Path.Combine(root, "src", "MhwModManager.Core", "MasterDebugLog.cs"));
        Assert.Contains("MHW_FIRST_CHANCE_DETAIL", text, StringComparison.Ordinal);
        Assert.Contains("MarkExceptionObserved(ex)", text, StringComparison.Ordinal);
        Assert.Contains("FirstChanceDetailEnabled", text, StringComparison.Ordinal);
        Assert.Contains("handlingFirstChance", text, StringComparison.Ordinal);
        Assert.Contains("firstChanceExceptions=", text, StringComparison.Ordinal);
    }


    [Fact]
    public void HighVolumeViewModelTracingIsOptIn()
    {
        var root = FindRepositoryRoot();
        var trace = File.ReadAllText(Path.Combine(root, "src", "MhwModManager.Core", "MasterDebugLog.cs"));
        var viewModel = File.ReadAllText(Path.Combine(root, "src", "MhwModManager.App", "ViewModels", "MainWindowViewModel.cs"));
        Assert.Contains("DetailedDiagnosticsEnabled", trace, StringComparison.Ordinal);
        Assert.Contains("if(detailedDiagnostics)", viewModel, StringComparison.Ordinal);
        Assert.Contains("NotifyConflictDerivedState();", viewModel, StringComparison.Ordinal);
    }

    [Fact]
    public void WpfInternalTracingIsDiagnosticOnly()
    {
        var root = FindRepositoryRoot();
        var text = File.ReadAllText(Path.Combine(root, "src", "MhwModManager.App", "WpfMasterTraceListener.cs"));
        Assert.Contains("MasterDebugLog.DetailedDiagnosticsEnabled", text, StringComparison.Ordinal);
        Assert.Contains("MHW_WPF_TRACE_DETAIL", text, StringComparison.Ordinal);
        Assert.Contains("disabled in normal mode", text, StringComparison.Ordinal);
        Assert.Contains("SourceLevels.All", text, StringComparison.Ordinal);
    }

    [Fact]
    public void NormalApplicationLoggingDoesNotBuildDebugEvents()
    {
        var root = FindRepositoryRoot();
        var text = File.ReadAllText(Path.Combine(root, "src", "MhwModManager.Diagnostics", "AppLogging.cs"));
        Assert.Contains("var detailed=MasterDebugLog.DetailedDiagnosticsEnabled;", text, StringComparison.Ordinal);
        Assert.Contains("MinimumLevel.Is(detailed ? LogEventLevel.Debug : LogEventLevel.Information)", text, StringComparison.Ordinal);
        Assert.Contains("detailed ? LogEventLevel.Debug : LogEventLevel.Information", text, StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindowIsShownBeforeStartupAnalysisFinishes()
    {
        var root = FindRepositoryRoot();
        var app = File.ReadAllText(Path.Combine(root, "src", "MhwModManager.App", "App.xaml.cs"));
        var show = app.IndexOf("startup.Run(\"ui.main-window.show\",window.Show)", StringComparison.Ordinal);
        var awaitInitialization = app.IndexOf("await initialization;", StringComparison.Ordinal);
        Assert.True(show >= 0);
        Assert.True(awaitInitialization > show);
        Assert.Contains("DispatcherPriority.Render", app, StringComparison.Ordinal);
    }


    [Fact]
    public void StartupDatabaseReadsDoNotStayOnTheWpfDispatcher()
    {
        var root = FindRepositoryRoot();
        var viewModel = File.ReadAllText(Path.Combine(root, "src", "MhwModManager.App", "ViewModels", "MainWindowViewModel.cs"));
        var initializeStart = viewModel.IndexOf("public async Task InitializeAsync()", StringComparison.Ordinal);
        var initializeEnd = viewModel.IndexOf("partial void OnSelectedTabChanged", initializeStart, StringComparison.Ordinal);
        Assert.True(initializeStart >= 0 && initializeEnd > initializeStart);
        Assert.DoesNotContain("s.Adoption.CountAsync", viewModel[initializeStart..initializeEnd], StringComparison.Ordinal);
        // The manual-adoption scan is explicitly invoked on demand, not on startup.
        Assert.Contains("await s.Adoption.AdoptAsync(ct);", viewModel, StringComparison.Ordinal);
        Assert.Contains("var loaded=await Task.Run(async ()=>", viewModel, StringComparison.Ordinal);
        var analysisStart = viewModel.IndexOf("private async Task<(DeploymentPlan plan,ConflictRow[] rows,List<EffectiveModSummary> summaries)> BuildAnalysisAsync(", StringComparison.Ordinal);
        Assert.True(analysisStart >= 0);
        var analysis = viewModel[analysisStart..];
        // The first staged snapshot load must remain inside the background task,
        // rather than merely appearing somewhere in the view model.
        var workerStart = analysis.IndexOf("return await Task.Run(async () =>", StringComparison.Ordinal);
        var snapshotLoad = analysis.IndexOf("var snap=await s.PlannerSnapshots.LoadStagedAsync(stage,ct);", StringComparison.Ordinal);
        Assert.True(workerStart >= 0 && snapshotLoad > workerStart);
        Assert.Contains("return await Task.Run(async () => { var snap=await s.PlannerSnapshots.LoadStagedAsync(stage,ct);",
            string.Join(" ", analysis.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
        Assert.Contains("var suspects=await Task.Run(()=>s.Issues.GetActiveAsync(ct),ct)", viewModel, StringComparison.Ordinal);
        Assert.Contains("Application.Current.Dispatcher.InvokeAsync", viewModel, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "MhwModManager.sln"))) return current.FullName;
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root from test base directory.");
    }
}
