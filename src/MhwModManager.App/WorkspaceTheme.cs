using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using MhwModManager.Core;

namespace MhwModManager.App;

// One preference per installation. Changing games must not reset the workspace.
internal sealed class WorkspaceTheme
{
    private readonly ResourceDictionary resources;
    private readonly Dictionary<string, SolidColorBrush> dark = new(StringComparer.Ordinal);
    private readonly string path;
    private readonly Func<bool> deviceLight;
    internal string Mode { get; private set; } = "Dark";
    internal bool IsLight { get; private set; }

    internal WorkspaceTheme(ResourceDictionary resources, string path, Func<bool>? deviceLight = null)
    {
        using var trace = MasterDebugLog.BeginMethod();
        this.resources = resources;
        this.path = path;
        this.deviceLight = deviceLight ?? ReadDevice;
        foreach (var key in resources.Keys.OfType<string>().Where(k => k.StartsWith("Light", StringComparison.Ordinal)))
            if (resources[key] is SolidColorBrush && resources[key[5..]] is SolidColorBrush brush)
                dark.Add(key[5..], brush);
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= 64)
            {
                var saved = File.ReadAllText(path).Trim();
                if (saved is "Light" or "Device" or "Dark") Mode = saved;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MasterDebugLog.Write("THEME", "Using default appearance.", ex);
        }
        Refresh();
    }

    private static bool ReadDevice()
    {
        using var trace = MasterDebugLog.BeginMethod();
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 0) is 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            MasterDebugLog.Write("THEME", "Device appearance unavailable.", ex);
            return false;
        }
    }

    internal void Refresh()
    {
        using var trace = MasterDebugLog.BeginMethod();
        var light = Mode == "Light" || (Mode == "Device" && deviceLight());
        if (light == IsLight) return;
        foreach (var (key, original) in dark)
            resources[key] = light ? resources["Light" + key] : original;
        IsLight = light;
    }

    internal bool Save(string mode)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (mode is not ("Light" or "Dark" or "Device")) return false;
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporary, mode);
            File.Move(temporary, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MasterDebugLog.Write("THEME", "Could not save appearance.", ex);
            return false;
        }
        Mode = mode;
        Refresh();
        return true;
    }
}
