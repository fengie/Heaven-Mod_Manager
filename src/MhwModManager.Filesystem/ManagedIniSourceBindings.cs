using MhwModManager.Core;

namespace MhwModManager.Filesystem;

/// <summary>An explicitly reviewed source member of an identified mod/component.
/// The directory is the registered source, not an arbitrary extraction target.</summary>
public sealed record ManagedIniSourceSelection(string ModId, string SourceDirectory, string RelativeMember);

/// <summary>Owner-approved selections for one registered profile's managed INI
/// capability. Package contents cannot create or alter these selections.</summary>
public sealed class ManagedIniSourceBindings
{
    private readonly Dictionary<string, ManagedIniSourceSelection> selections = new(PathRules.Comparer);

    public ManagedIniSourceBindings(ManagedIniTarget target, IReadOnlyList<ManagedIniSourceSelection> sources)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(sources);
        Target = target;
        foreach (var source in sources)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentException.ThrowIfNullOrWhiteSpace(source.ModId);
            ArgumentException.ThrowIfNullOrWhiteSpace(source.SourceDirectory);
            ArgumentException.ThrowIfNullOrWhiteSpace(source.RelativeMember);
            if (!Path.IsPathFullyQualified(source.SourceDirectory))
                throw new ArgumentException("The approved source directory must be absolute.", nameof(sources));
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.SourceDirectory));
            var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            if (PathRules.Comparer.Equals(root, Path.GetPathRoot(root)) ||
                PathRules.Comparer.Equals(root, target.FullPath) ||
                target.FullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The configuration target must not be inside an original source directory.", nameof(sources));

            var relative = source.RelativeMember.Replace('\\', '/');
            if (!PathRules.IsSafeArchiveRelativePath(relative) ||
                relative.Split('/').Any(string.IsNullOrEmpty) ||
                !relative.Split('/')[^1].Equals("Engine.ini", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("An approved source must name one canonical relative Engine.ini member.", nameof(sources));
            if (!selections.TryAdd(source.ModId, source with { SourceDirectory = root, RelativeMember = relative }))
                throw new ArgumentException("Choose exactly one approved contribution per mod or authored component.", nameof(sources));
        }
    }

    public ManagedIniTarget Target { get; }

    internal (string File, string Key)? Resolve(ModDescriptor mod, GameProfile? game, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ct.ThrowIfCancellationRequested();
        if (!selections.TryGetValue(mod.Id, out var selected)) return null;
        if (game is null || !game.AdapterId.Equals("unreal-paks", StringComparison.OrdinalIgnoreCase) ||
            !PathRules.Comparer.Equals(ManagedIniTarget.Create(game, Target.FullPath).Key, Target.Key))
            throw new InvalidDataException("The approved INI belongs to a different registered game profile.");

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod.SourcePath));
        if (!PathRules.Comparer.Equals(root, selected.SourceDirectory))
            throw new InvalidDataException("The original INI source directory changed; review its binding again.");
        for (string? directory = root; directory is not null; directory = Path.GetDirectoryName(directory))
        {
            ct.ThrowIfCancellationRequested();
            SafeRecursiveTraversal.EnsureRootIsNotReparse(directory);
        }

        var current = root;
        var options = new EnumerationOptions
        {
            MatchType = MatchType.Simple,
            MatchCasing = MatchCasing.CaseInsensitive,
            AttributesToSkip = 0,
            IgnoreInaccessible = false
        };
        foreach (var component in selected.RelativeMember.Split('/'))
        {
            ct.ThrowIfCancellationRequested();
            SafeRecursiveTraversal.EnsureRootIsNotReparse(current);
            string? exact = null;
            foreach (var entry in Directory.EnumerateFileSystemEntries(current, component, options))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(entry);
                if (!name.Equals(component, StringComparison.OrdinalIgnoreCase)) continue;
                if (exact is not null || !name.Equals(component, StringComparison.Ordinal))
                    throw new InvalidDataException("The approved INI source spelling is ambiguous or changed.");
                exact = entry;
            }
            current = exact ?? throw new InvalidDataException("The approved original INI member is missing.");
        }
        var file = new FileInfo(current);
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
            file.Length > UnrealIniComposer.MaxDocumentBytes)
            throw new InvalidDataException("The approved original INI member is unavailable, redirected or too large.");
        return (file.FullName, Target.Key);
    }
}
