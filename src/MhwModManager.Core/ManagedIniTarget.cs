using System.Security.Cryptography;
using System.Text;

namespace MhwModManager.Core;

/// <summary>One explicitly approved Engine.ini destination bound to a registered
/// game identity. This is a capability supplied by trusted application code,
/// never inferred from an archive path or an untrusted package manifest.</summary>
public sealed class ManagedIniTarget
{
    public const string CompositionRuleId = "managed-ini-composition-v1";

    private ManagedIniTarget(string gameRoot, string fullPath, string key)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        GameRoot = gameRoot;
        FullPath = fullPath;
        Key = key;
    }

    public string GameRoot { get; }
    public string FullPath { get; }
    public string Key { get; }

    public static ManagedIniTarget Create(GameProfile game, string approvedFile)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(approvedFile);
        if (!game.AdapterId.Equals("unreal-paks", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Engine.ini composition requires an explicitly configured Unreal game.", nameof(game));
        if (!Path.IsPathFullyQualified(approvedFile) || approvedFile.StartsWith(@"\\", StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(game.GameRoot))
            throw new ArgumentException("The approved INI target must be an absolute local file path.", nameof(approvedFile));

        var full = Path.GetFullPath(approvedFile);
        var root = Path.GetPathRoot(full)!;
        var relative = full[root.Length..];
        if (!Path.GetFileName(full).Equals("Engine.ini", StringComparison.OrdinalIgnoreCase) ||
            !PathRules.IsSafeArchiveRelativePath(relative) ||
            approvedFile.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).Any(part => part is "." or ".."))
            throw new ArgumentException("Only a canonical, explicitly approved Engine.ini file is supported.", nameof(approvedFile));
        var gameRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(game.GameRoot));
        var gamePrefix = Path.EndsInDirectorySeparator(gameRoot) ? gameRoot : gameRoot + Path.DirectorySeparatorChar;
        if (full.Equals(gameRoot, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(gamePrefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("An external INI binding cannot alias the game-root namespace.", nameof(approvedFile));
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            game.StorageKey + "\n" + full.ToUpperInvariant()))).ToLowerInvariant();
        return new(gameRoot, full, @"config\" + identity + @"\Engine.ini");
    }

    public static bool IsManagedKey(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return path.StartsWith("config\\", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("config/", StringComparison.OrdinalIgnoreCase);
    }
}
