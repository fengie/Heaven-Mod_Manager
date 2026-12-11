using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed partial class InstalledWpfModLifecycleE2ETests
{
    [Fact(Skip = "Requires the disposable hosted Windows acceptance workflow", SkipUnless = nameof(IsOptedIn))]
    [Trait("Category", "InstalledWpf")]
    public async Task WarmAutoSelectPreservesAppliedUnrealPackages()
    {
        var packageCount = Environment.GetEnvironmentVariable("MHW_WARM_AUTOSELECT_PACKAGE_COUNT") switch
        {
            null or "100" => 100,
            "1000" => 1000,
            _ => throw new InvalidOperationException("The warm fixture supports only 100 or 1000 packages.")
        };
        var suffix = packageCount == 100 ? "" : "-1000";
        const int minimumPollMilliseconds = 12;
        const int measuredInvocations = 20;
        const string busyPhaseName = "Current operation phase";
        const string idlePendingName = "Pending (0)";
        const string autoSelectName = "Auto Select Mods";
        using var run = new DisposableWpfRun(seedInbox: false, unreal: true);
        var payloads = new Dictionary<string, byte[]>();
        for (var index = 0; index < packageCount; index++)
        {
            var folder = Directory.CreateDirectory(Path.Combine(run.InstalledRoot, $"Outfit {index:D3}"));
            var filename = $"outfit_{index:D3}_P.pak";
            var payload = WarmPackagePayload(index, packageCount);
            File.WriteAllBytes(Path.Combine(folder.FullName, filename), payload);
            payloads.Add(Path.Combine(run.FirstGame.LiveModRoot, "~mods", filename), payload);
        }

        var window = await WaitForMainWindowAsync(run.Launch(), TestToken);
        await SelectModsTabAsync(window, TestToken);
        var readinessFilter = new OrCondition(
            new PropertyCondition(AutomationElement.NameProperty, busyPhaseName),
            new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new OrCondition(new PropertyCondition(AutomationElement.NameProperty, idlePendingName),
                    new PropertyCondition(AutomationElement.NameProperty, autoSelectName))));
        var readinessCache = new CacheRequest();
        readinessCache.Add(AutomationElement.NameProperty);
        readinessCache.Add(AutomationElement.IsOffscreenProperty);
        readinessCache.Add(AutomationElement.IsEnabledProperty);
        AutomationElement? ReadyButton()
        {
            AutomationElement? autoSelect = null;
            var idlePending = false;
            using (readinessCache.Activate())
            {
                foreach (AutomationElement element in window.FindAll(TreeScope.Descendants, readinessFilter))
                {
                    var cached = element.Cached;
                    if (cached.Name == busyPhaseName && !cached.IsOffscreen) return null;
                    if (cached.Name == idlePendingName) idlePending = true;
                    if (cached.Name == autoSelectName && cached.IsEnabled) autoSelect ??= element;
                }
            }
            return idlePending ? autoSelect : null;
        }

        await WaitForAsync(() => payloads.Keys.All(File.Exists) && ReadyButton() is not null,
            TimeSpan.FromMinutes(3), $"all {packageCount} Unreal packages applied and Mods ready", TestToken);
        VerifyPayloads();
        await using var connection = AutoSelectTimingWitness.OpenObserver(run.OpenCatalog().DatabasePath);
        await connection.OpenAsync(TestToken);
        var evidenceDirectory = Environment.GetEnvironmentVariable("MHW_GAME_UI_EVIDENCE");
        Assert.False(string.IsNullOrWhiteSpace(evidenceDirectory), "The hosted evidence directory is required.");
        var first = await MeasureInvocationAsync();
        var evidence = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            packageCount,
            minimumPollMilliseconds,
            invokeReturnedMs = first.InvokeReturnedMs,
            durableObservedMs = first.DurableObservedMs,
            uiReadyObservedMs = first.UiReadyObservedMs,
            watermark = first.Watermark,
            completionRow = first.CompletionRow,
            processorCount = Environment.ProcessorCount,
            osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            runnerImage = Environment.GetEnvironmentVariable("ImageOS"),
            imageVersion = Environment.GetEnvironmentVariable("ImageVersion")
        });
        File.WriteAllText(Path.Combine(evidenceDirectory!, $"auto-select-warm-timing{suffix}.json"), evidence);
        Console.WriteLine(evidence);

        var samples = new WarmAutoSelectSample[measuredInvocations];
        for (var index = 0; index < samples.Length; index++)
            samples[index] = await MeasureInvocationAsync();

        var distribution = new
        {
            schemaVersion = 1,
            packageCount,
            minimumPollMilliseconds,
            sampleCount = samples.Length,
            warmupInvocations = 1,
            percentileMethod = "nearest-rank",
            uiProbeStrategy = "filtered-cached-snapshot",
            invokeReturnedMs = Percentiles(samples.Select(sample => sample.InvokeReturnedMs)),
            appElapsedMs = Percentiles(samples.Select(sample => sample.AppElapsedMs)),
            plannerWorkMs = Percentiles(samples.Select(sample => sample.Planner.ElapsedMs)),
            plannerPasses = Percentiles(samples.Select(sample => (double)sample.Planner.Passes)),
            plannerFastPathCandidates = Percentiles(samples.Select(sample => (double)sample.Planner.FastPathCandidates)),
            durableObservedMs = Percentiles(samples.Select(sample => sample.DurableObservedMs)),
            uiReadyObservedMs = Percentiles(samples.Select(sample => sample.UiReadyObservedMs)),
            uiProbeElapsedMs = Percentiles(samples.Select(sample => sample.UiProbeElapsedMs)),
            processorCount = Environment.ProcessorCount,
            osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            runnerImage = Environment.GetEnvironmentVariable("ImageOS"),
            imageVersion = Environment.GetEnvironmentVariable("ImageVersion"),
            samples
        };
        File.WriteAllText(Path.Combine(evidenceDirectory!, $"auto-select-warm-distribution{suffix}.json"),
            JsonSerializer.Serialize(distribution, JsonSerializerOptions.Web));

        async Task<WarmAutoSelectSample> MeasureInvocationAsync()
        {
            var button = await WaitForElementAsync(ReadyButton, UiTimeout, "ready Auto Select Mods", TestToken);
            var watermark = AutoSelectTimingWitness.ReadWatermark(connection);
            var plannerWatermark = AutoSelectTimingWitness.ReadPlannerWatermark(connection);
            var timer = Stopwatch.StartNew();
            Invoke(button);
            var invokeReturnedMs = timer.Elapsed.TotalMilliseconds;
            AutoSelectCompletion? completion = null;
            double? durableObservedMs = null;
            double? uiReadyObservedMs = null;
            double uiProbeElapsedMs = 0;
            while (timer.Elapsed < UiTimeout)
            {
                TestToken.ThrowIfCancellationRequested();
                if (completion is null)
                {
                    completion = AutoSelectTimingWitness.ReadCompletion(connection, watermark);
                    if (completion is not null) durableObservedMs = timer.Elapsed.TotalMilliseconds;
                }
                if (completion is not null)
                {
                    var probeStarted = Stopwatch.GetTimestamp();
                    try
                    {
                        if (ReadyButton() is not null)
                        {
                            uiReadyObservedMs = timer.Elapsed.TotalMilliseconds;
                            break;
                        }
                    }
                    catch (Exception error) when (IsTransientAutomationQueryFailure(error)) { }
                    finally { uiProbeElapsedMs += Stopwatch.GetElapsedTime(probeStarted).TotalMilliseconds; }
                }
                await Task.Delay(minimumPollMilliseconds, TestToken);
            }

            Assert.True(completion is not null && completion.Id > watermark,
                "No fresh SQLite mods.auto-populate completion followed the UI invocation.");
            Assert.True(uiReadyObservedMs.HasValue, "The Mods page never returned to enabled, idle Pending (0).");
            var planner = AutoSelectTimingWitness.ReadPlannerMeasurement(connection, plannerWatermark);
            Assert.NotNull(planner);
            VerifyPayloads();
            return new(invokeReturnedMs, durableObservedMs!.Value, uiReadyObservedMs!.Value,
                completion!.AppElapsedMs, uiProbeElapsedMs, watermark, completion.Id, planner);
        }

        void VerifyPayloads()
        {
            foreach (var (path, payload) in payloads)
                Assert.Equal(payload, File.ReadAllBytes(path));
            Assert.Equal(run.BaselineBytes, File.ReadAllBytes(run.SentinelPath));
        }
    }

    internal static byte[] WarmPackagePayload(int index, int packageCount) =>
        UnrealPackageFixtures.Pak($"Acceptance/Outfit{index:D4}", packageCount == 100
            ? [31, (byte)index, 90]
            : [31, (byte)(index >> 8), (byte)(index & byte.MaxValue), 90]);

    private static object Percentiles(IEnumerable<double> samples)
    {
        var (p50, p95) = AutoSelectTimingWitness.NearestRank(samples);
        return new { p50, p95 };
    }

    private sealed record WarmAutoSelectSample(double InvokeReturnedMs, double DurableObservedMs,
        double UiReadyObservedMs, double AppElapsedMs, double UiProbeElapsedMs, long Watermark, long CompletionRow,
        AutoSelectPlannerMeasurement Planner);
}
