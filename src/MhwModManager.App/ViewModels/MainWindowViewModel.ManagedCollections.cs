using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using MhwModManager.Automation;
using MhwModManager.Core;

namespace MhwModManager.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal static string[] InspectionSources(IEnumerable<ModRowViewModel> rows)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return rows.SelectMany(row => row.Members).Select(member => member.SourcePath)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static IReadOnlyList<ModLayoutReviewSource> PreviewManagedCollectionLayouts(
        GameModIntakeService intake, string home, GameProfile game, IReadOnlyList<GameProfile> registered,
        IEnumerable<string> sources, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var results = new List<ModLayoutReviewSource>();
        var packages = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var root = ModLayoutPreview.InspectionRoot(home, source, game, registered);
                packages[root] = packages.GetValueOrDefault(root) + 1;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or InvalidDataException or ArgumentException or InvalidOperationException)
            {
                results.Add(new ModLayoutReviewSource(source, null, ex.Message));
            }
        }
        foreach (var (root, count) in packages)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var snapshot = intake.PreviewManagedCollectionLayoutWithEvidence(root, game, ct);
                results.Add(new ModLayoutReviewSource(root, snapshot, null, count));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or InvalidDataException or ArgumentException or InvalidOperationException)
            {
                MasterDebugLog.Write("MOD-INTAKE", "Existing package layout could not be inspected.", ex);
                results.Add(new ModLayoutReviewSource(root, null, ex.Message, count));
            }
        }
        return results;
    }

    /// <summary>
    /// Inspect all existing tracked source packages, including one-package,
    /// enabled and pending-change items. This command never stages, enables,
    /// deletes, writes receipts or processes Inbox; inspection and import are
    /// deliberately separate user actions.
    /// </summary>
    [RelayCommand]
    private async Task InspectExistingModCollections()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var sources = InspectionSources(Mods);
        if (sources.Length == 0)
        {
            StatusText = "There are no tracked source packages to inspect.";
            return;
        }

        await RunBusy("mods.inspect-existing-layouts", "Inspecting Existing Mod Layouts",
            "Counting and grouping the files in existing packages without modifying them…",
            true, async ct =>
            {
                EnsureGameIntake();
                var intake = gameIntake!;
                var game = s.Paths.Game;
                var home = s.Paths.ToolRoot;
                var registered = s.GameRegistry.Load().ToArray();
                var inspections = await Task.Run(() =>
                    PreviewManagedCollectionLayouts(intake, home, game, registered, sources, ct), ct);

                var successes = inspections.Where(result => result.Inspection is not null).Sum(result => result.SourceCount);
                var fileCount = inspections.Sum(result => result.Inspection?.FileCount ?? 0);
                var groupCount = inspections.Sum(result => result.Inspection?.Groups.Count ?? 0);
                StatusText = $"Read-only layout inspection: {successes}/{sources.Length} tracked sources, " +
                    $"{fileCount:N0} files, {groupCount:N0} groups. No original files or state changed.";
                new ModLayoutReviewWindow(inspections)
                {
                    Owner = Application.Current.MainWindow
                }.ShowDialog();
            });
    }

    /// <summary>
    /// Explicit repair for previously imported collection wrappers. Never migrate,
    /// delete or change the identity of an existing package automatically.
    /// </summary>
    [RelayCommand]
    private async Task ReanalyzeManagedCollections()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var sources = Mods.Where(row => row.MemberCount == 1 && !row.AppliedEnabled &&
                !row.HasStagedChanges && Directory.Exists(row.SourcePath))
            .Select(row => row.SourcePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (sources.Length == 0)
        {
            StatusText = "No disabled, unchanged library packages can be safely reanalyzed. " +
                "Existing enabled or pending-change mods are intentionally left alone.";
            return;
        }

        await RunBusy("mods.reanalyze-collections", "Separating Existing Mod Collections",
            "Inspecting tracked folders recursively without changing original mods or game files…",
            true, async ct =>
            {
                EnsureGameIntake();
                var intake = gameIntake!;
                var inspected = new List<(string Source, ModBoundaryResult Boundaries)>();
                var unrecognized = 0;
                foreach (var source in sources)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var boundaries = await Task.Run(
                            () => intake.PreviewManagedCollection(source, s.Paths.Game, ct), ct);
                        if (boundaries.Candidates.Count(candidate =>
                                candidate.Kind != ModBoundaryKind.Review) >= 2)
                            inspected.Add((source, boundaries));
                        else
                            unrecognized++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                               or InvalidDataException or ArgumentException)
                    {
                        MasterDebugLog.Write("MOD-INTAKE",
                            "A tracked source could not be safely previewed for reanalysis.", ex);
                        unrecognized++;
                    }
                }

                var identifiable = inspected.Sum(item => item.Boundaries.Candidates.Count(
                    candidate => candidate.Kind != ModBoundaryKind.Review));
                if (identifiable == 0)
                {
                    StatusText = $"No provable multi-mod collections found across {sources.Length} " +
                        "disabled source packages. Nothing changed. Unknown or unsupported layouts " +
                        "remain intact and require manual review.";
                    return;
                }

                var uncertain = inspected.Sum(item => item.Boundaries.Candidates.Count(
                    candidate => candidate.Kind == ModBoundaryKind.Review));
                var example = string.Join(Environment.NewLine,
                    inspected.SelectMany(item => item.Boundaries.Candidates
                        .Where(candidate => candidate.Kind != ModBoundaryKind.Review)
                        .Take(4).Select(candidate => "• " + candidate.RelativePath))
                        .Take(8));
                var answer = MessageBox.Show(Application.Current.MainWindow,
                    $"Found {identifiable} independently identifiable mods in {inspected.Count} " +
                    $"existing collection(s), plus {uncertain} review-only groups." +
                    Environment.NewLine + Environment.NewLine + example +
                    Environment.NewLine + Environment.NewLine +
                    "Copy recognized child mods into their registered game Inboxes and import " +
                    "those Inbox packages? The original tracked collections, activation, " +
                    "load order and live game files remain unchanged. New packages start disabled. " +
                    "Existing pending Inbox packages will also be processed. " +
                    "Do not enable an old collection alongside its separated children.",
                    "Preview existing mod collection separation",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes)
                {
                    StatusText = "Collection separation canceled before importing; originals unchanged.";
                    return;
                }

                var items = new List<GameModIntakeItem>();
                foreach (var item in inspected)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var report = await Task.Run(
                            () => intake.ImportManagedCollectionAsync(item.Source, s.Paths.Game, ct), ct);
                        items.AddRange(report.Items);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                               or InvalidDataException or ArgumentException)
                    {
                        MasterDebugLog.Write("MOD-INTAKE",
                            "A managed source could not be reanalyzed without review.", ex);
                        items.Add(new GameModIntakeItem(item.Source, null,
                            GameModIntakeStatus.NeedsReview, ex.Message));
                    }
                }

                var intakeReport = new GameModIntakeScan(items);
                var imported = 0;
                var inboxSkipped = 0;
                if (intakeReport.Routed > 0)
                {
                    var inbox = await s.Inbox.ProcessAsync(ct);
                    imported = inbox.Imported;
                    inboxSkipped = inbox.Skipped;
                    if (imported > 0)
                    {
                        await ReloadMods(ct);
                        await RefreshAnalysis(ct);
                    }
                }

                StatusText = $"Reanalysis: {intakeReport.Routed} children staged, " +
                    $"{intakeReport.AlreadyPresent} already present, " +
                    $"{intakeReport.NeedsReview} require review, " +
                    $"{imported} Inbox packages imported, {inboxSkipped} Inbox entries skipped; " +
                    $"{unrecognized} original packages did not qualify. Original tracked packages " +
                    "and game installations remain unchanged.";
                if (items.Count > 0)
                    new ModIntakeReviewWindow(intakeReport)
                    {
                        Owner = Application.Current.MainWindow
                    }.ShowDialog();
            });
    }
}
