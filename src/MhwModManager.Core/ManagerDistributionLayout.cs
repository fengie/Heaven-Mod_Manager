namespace MhwModManager.Core;

/// <summary>Recognize a Manager install inside a single source, independent of wrappers.</summary>
public static class ManagerDistributionLayout
{
    public const string Reason = "Manager distribution detected. Keep the application outside the mod library and select the mod files separately.";

    public static IEnumerable<string> Directories(IEnumerable<string> paths)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var masks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var start = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1;
            var name = path.AsSpan(start);
            if (!name.StartsWith("Mhw", StringComparison.OrdinalIgnoreCase)) continue;
            var bit = name.Equals("MHW Mod Manager.exe", StringComparison.OrdinalIgnoreCase) ? 1 :
                name.Equals("MHW Mod Manager.dll", StringComparison.OrdinalIgnoreCase) ? 2 :
                name.Equals("MhwModManager.Core.dll", StringComparison.OrdinalIgnoreCase) ? 4 :
                name.Equals("MhwModManager.Storage.dll", StringComparison.OrdinalIgnoreCase) ? 8 :
                name.Equals("MhwModManager.Filesystem.dll", StringComparison.OrdinalIgnoreCase) ? 16 : 0;
            if (bit == 0) continue;
            var directory = path[..start].Replace('\\', '/');
            var prior = masks.GetValueOrDefault(directory);
            if (prior == 31) continue;
            masks[directory] = prior | bit;
            if (masks[directory] == 31) yield return directory;
        }
    }
}
