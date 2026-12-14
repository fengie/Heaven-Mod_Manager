using System.IO;
using System.Text.Json;
using MhwModManager.Core;
using MhwModManager.Diagnostics;

namespace MhwModManager.App;

public sealed record SavedLibraryView(string Name, string Mode, string Query, string Category, string? Framework = null);

public sealed class ManagerSettings
{
    public bool AutoUpdateEnabled { get; set; } = true;
    public bool UiAnimationsEnabled { get; set; } = true;
    public bool RememberLastTab { get; set; } = true;
    public int LastSelectedTab { get; set; }
    public WorkspaceLayout? Workspace { get; set; }
    public bool ConfirmBeforeApply { get; set; } = true;
    public bool ConfirmBeforeDiscardStaged { get; set; } = true;
    public bool BackgroundMetadataRefreshEnabled { get; set; } = true;
    public bool AutoEnableDiscoveredMods { get; set; } = true;
    public IReadOnlyList<SavedLibraryView> SavedLibraryViews { get; set; } = [];
    public IReadOnlyList<string> FavoriteLibraryKeys { get; set; } = [];
    public IReadOnlyDictionary<string, string> CustomLibraryCategories { get; set; } =
        new Dictionary<string, string>(PathRules.Comparer);
}

public sealed class ManagerSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly object sync = new();
    private readonly string path;
    private bool loadedFile;
    private Exception? restoreError;
    private DiagnosticTelemetry? telemetry;
    private Exception? saveError;

    internal Task ObserveFailuresAsync(DiagnosticTelemetry observer)
    {
        using var trace = MasterDebugLog.BeginMethod();
        lock (sync)
        {
            telemetry = observer;
            if (restoreError != null)
                return observer.ReportBackgroundFailureAsync(
                    "Settings are temporary. Automatic mod activation is off. Check settings.json and reopen Manager. Loading settings",
                    restoreError);
            return saveError == null ? Task.CompletedTask : ReportSaveFailureAsync(saveError);
        }
    }

    private Task ReportSaveFailureAsync(Exception error)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return telemetry?.ReportBackgroundFailureAsync(
            "Changes are in memory only. Check settings.json access before closing Manager. Saving settings", error)
            ?? Task.CompletedTask;
    }

    private ManagerSettingsStore(string path, ManagerSettings current)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        this.path = path;
        Current = current;
    }

    public ManagerSettings Current { get; }

    public static ManagerSettingsStore Load(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var current = JsonSerializer.Deserialize<ManagerSettings>(reader.ReadToEnd(), JsonOptions)
                ?? throw new JsonException();
            return new ManagerSettingsStore(path, current) { loadedFile = true };
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new ManagerSettingsStore(path, new ManagerSettings());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Never let an automatic layout save replace settings we could not restore.
            Exception safe = ex switch
            {
                JsonException => new InvalidDataException("Invalid settings document."),
                UnauthorizedAccessException => new UnauthorizedAccessException("Settings access denied."),
                _ => new IOException("Settings could not be opened.", ex.HResult)
            };
            MasterDebugLog.Write("SETTINGS", "Settings unavailable. Using temporary settings.", safe);
            return new ManagerSettingsStore(path, new ManagerSettings { AutoEnableDiscoveredMods = false })
                { restoreError = safe };
        }
    }

    public void Update(Action<ManagerSettings> update)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(update);
        lock (sync)
        {
            update(Current);
            if (restoreError == null) SaveCurrent();
        }
    }

    private void SaveCurrent()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var directory = Path.GetDirectoryName(path);
        var tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(tempPath, JsonSerializer.Serialize(Current, JsonOptions));
            // A cooperative reader can finish reading its snapshot after replacement.
            if (loadedFile) File.Replace(tempPath, path, destinationBackupFileName: null);
            else File.Move(tempPath, path, overwrite: false);
            loadedFile = true;
            saveError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (saveError != null) return;
            saveError = ex is UnauthorizedAccessException
                ? new UnauthorizedAccessException("Settings access denied.")
                : new IOException("Settings could not be saved.", ex.HResult);
            MasterDebugLog.Write("SETTINGS", "Settings save failed. Keeping session changes.", saveError);
            _ = ReportSaveFailureAsync(saveError);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MasterDebugLog.Write("SETTINGS", $"Could not clean a temporary settings file. path={tempPath}", ex);
            }
        }
    }
}
