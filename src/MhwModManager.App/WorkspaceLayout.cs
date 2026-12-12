using System.Windows.Automation;
using System.Windows.Controls;
using MhwModManager.Core;

namespace MhwModManager.App;

public sealed record WorkspaceModColumn(string Id, double? Width = null, DataGridLengthUnitType Unit = DataGridLengthUnitType.Pixel);

public enum WorkspaceDetailsDock { Inline, Left, Right }

/// <summary>Presentation-only settings. The canonical tab indices and game/mod state do not move.</summary>
public sealed record WorkspaceLayout(IReadOnlyList<string> NavigationOrder, double SidebarWidth, double? ModToolsHeight)
{
    public const double DefaultSidebarWidth = 216;
    public const double MinimumSidebarWidth = 160;
    public const double MaximumSidebarWidth = 340;
    // Reserve room for the card chrome, search and first filter row on restored layouts.
    public const double MinimumToolsHeight = 152;
    public const double MaximumToolsHeight = 340;
    internal const double DefaultModDetailsWidth = 340;
    internal const double MinimumModDetailsWidth = 240;
    internal const double MaximumModDetailsWidth = 520;
    internal const double MinimumDockedLibraryWidth = 365;
    internal const double ModDetailsDividerWidth = 7;

    public IReadOnlyList<WorkspaceModColumn> ModColumns { get; init; } = [];
    public WorkspaceDetailsDock ModDetailsDock { get; init; }
    public double ModDetailsWidth { get; init; } = DefaultModDetailsWidth;

    private static readonly System.Collections.ObjectModel.ReadOnlyCollection<string> DefaultNavigation = Array.AsReadOnly(new[]
    {
        "DashboardTab", "ModsTab", "CoverageTab", "AttentionTab", "ProfilesTab",
        "HistoryTab", "SharedFilesTab", "SettingsTab", "BrowseModsTab", "InstalledFilesTab"
    });

    public static WorkspaceLayout Default
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return new(DefaultNavigation, DefaultSidebarWidth, null);
        }
    }

    public static WorkspaceLayout Normalize(WorkspaceLayout? saved)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var width = saved?.SidebarWidth ?? DefaultSidebarWidth;
        if (!double.IsFinite(width)) width = DefaultSidebarWidth;
        var tools = saved?.ModToolsHeight;
        if (tools is double value)
            tools = double.IsFinite(value) ? Math.Clamp(value, MinimumToolsHeight, MaximumToolsHeight) : null;
        return new(NormalizeOrder(saved?.NavigationOrder),
            Math.Clamp(width, MinimumSidebarWidth, MaximumSidebarWidth), tools)
        {
            ModColumns = saved?.ModColumns ?? [],
            ModDetailsDock = saved?.ModDetailsDock is WorkspaceDetailsDock.Left or WorkspaceDetailsDock.Right
                ? saved.ModDetailsDock : WorkspaceDetailsDock.Inline,
            ModDetailsWidth = NormalizeModDetailsWidth(saved?.ModDetailsWidth ?? DefaultModDetailsWidth)
        };
    }

    internal static double? FitModDetails(WorkspaceDetailsDock dock, double preferredWidth, double availableWidth, bool singleSelection)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!singleSelection || dock is not (WorkspaceDetailsDock.Left or WorkspaceDetailsDock.Right) ||
            !double.IsFinite(availableWidth)) return null;
        var maximum = availableWidth - MinimumDockedLibraryWidth - ModDetailsDividerWidth;
        return maximum >= MinimumModDetailsWidth ? Math.Min(NormalizeModDetailsWidth(preferredWidth), maximum) : null;
    }

    private static double NormalizeModDetailsWidth(double width)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return double.IsFinite(width) ? Math.Clamp(width, MinimumModDetailsWidth, MaximumModDetailsWidth) : DefaultModDetailsWidth;
    }

    public static IReadOnlyList<string> NormalizeOrder(IEnumerable<string>? saved)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var known = new HashSet<string>(DefaultNavigation, StringComparer.Ordinal);
        var result = new List<string>(DefaultNavigation.Count);
        foreach (var id in saved ?? [])
            if (id is not null && known.Remove(id)) result.Add(id);
        foreach (var id in DefaultNavigation)
            if (known.Remove(id)) result.Add(id);
        return result.AsReadOnly();
    }

    public static IReadOnlyList<string> Reorder(IEnumerable<string>? saved, string source, string target, bool after)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var result = NormalizeOrder(saved).ToList();
        if (StringComparer.Ordinal.Equals(source, target) ||
            !result.Contains(source, StringComparer.Ordinal) ||
            !result.Contains(target, StringComparer.Ordinal)) return result.AsReadOnly();
        result.Remove(source);
        var targetIndex = result.IndexOf(target);
        result.Insert(targetIndex + (after ? 1 : 0), source);
        return result.AsReadOnly();
    }
}

internal sealed class WorkspaceModColumns
{
    private readonly (DataGridColumn Column, string Id, DataGridLength Width)[] defaults;

    internal WorkspaceModColumns(DataGrid grid)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        defaults = grid.Columns.Select(column => (column, AutomationProperties.GetAutomationId(column), column.Width)).ToArray();
    }

    internal IReadOnlyList<WorkspaceModColumn> Capture()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var ordered = defaults.OrderBy(entry => entry.Column.DisplayIndex).ToArray();
        var saved = ordered.Select(entry =>
        {
            var width = entry.Column.Width;
            return width.Value == entry.Width.Value && width.UnitType == entry.Width.UnitType
                ? new WorkspaceModColumn(entry.Id)
                : new WorkspaceModColumn(entry.Id, width.Value, width.UnitType);
        }).ToArray();
        return ordered.SequenceEqual(defaults) && saved.All(column => column.Width is null) ? [] : saved;
    }

    internal void Apply(IReadOnlyList<WorkspaceModColumn>? preferences)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var remaining = defaults.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var nextIndex = 0;
        foreach (var preference in preferences ?? [])
        {
            if (preference?.Id is null || !remaining.Remove(preference.Id, out var entry)) continue;
            entry.Column.DisplayIndex = nextIndex++;
            entry.Column.Width = ReadWidth(preference, entry.Width);
        }

        // Append columns introduced since the settings were saved in their default order.
        foreach (var entry in defaults)
        {
            if (!remaining.ContainsKey(entry.Id)) continue;
            entry.Column.DisplayIndex = nextIndex++;
            entry.Column.Width = entry.Width;
        }
    }

    private static DataGridLength ReadWidth(WorkspaceModColumn preference, DataGridLength fallback)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (preference.Width is not double width || !double.IsFinite(width)) return fallback;
        return preference.Unit switch
        {
            DataGridLengthUnitType.Auto => DataGridLength.Auto,
            DataGridLengthUnitType.Pixel when width is >= 1 and <= 2048 => new DataGridLength(width),
            DataGridLengthUnitType.Star when width is > 0 and <= 64 => new DataGridLength(width, DataGridLengthUnitType.Star),
            _ => fallback
        };
    }
}
