using MhwModManager.Core;

namespace MhwModManager.Filesystem;

/// <summary>Visibility only. Raw identities and recovery history remain untouched.</summary>
public static class MissingEmptySourceVisibility
{
    public const string SettingPrefix="catalog-hidden-empty-source:";

    public static IReadOnlySet<string> Find(IEnumerable<ModDescriptor> mods,
        IReadOnlySet<string> indexedIds,IReadOnlySet<string> protectedIds,
        IEnumerable<string> managedRoots,CancellationToken ct=default)
    {
        using var trace=MasterDebugLog.BeginMethod();
        var roots=managedRoots.Where(root=>!string.IsNullOrWhiteSpace(root))
            .Select(Canonical).OfType<string>()
            .Where(ReadableOrdinaryRoot).ToHashSet(PathRules.Comparer);
        var hidden=new HashSet<string>(PathRules.Comparer);
        foreach(var mod in mods)
        {
            ct.ThrowIfCancellationRequested();
            if(mod.Enabled || indexedIds.Contains(mod.Id) || protectedIds.Contains(mod.Id) ||
                mod.IsSuperseded || mod.NeedsRevalidation || mod.RequiresLayoutReview ||
                !string.IsNullOrWhiteSpace(mod.FamilyId) || !string.IsNullOrWhiteSpace(mod.SourceUrl) ||
                !string.IsNullOrWhiteSpace(mod.NexusModId) || !string.IsNullOrWhiteSpace(mod.NexusFileId) ||
                !string.IsNullOrWhiteSpace(mod.NexusModUuid) || !string.IsNullOrWhiteSpace(mod.NexusVersionId) ||
                mod.ProvenanceScore>0 || mod.ProvenanceSource!=ProvenanceSource.Unknown ||
                !Path.IsPathFullyQualified(mod.SourcePath)) continue;
            var source=Canonical(mod.SourcePath);
            if(source is null) continue;
            var parent=Path.GetDirectoryName(source);
            if(parent is null || !roots.Contains(parent)) continue;
            try { _=File.GetAttributes(source); }
            catch(FileNotFoundException) { if(ReadableOrdinaryRoot(parent)) hidden.Add(mod.Id); }
            catch(DirectoryNotFoundException) { if(ReadableOrdinaryRoot(parent)) hidden.Add(mod.Id); }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
        }
        return hidden;
    }

    private static string? Canonical(string path)
    {
        using var trace=MasterDebugLog.BeginMethod();
        try { return Path.IsPathFullyQualified(path)?Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)):null; }
        catch(ArgumentException) { return null; }
        catch(NotSupportedException) { return null; }
    }

    private static bool ReadableOrdinaryRoot(string root)
    {
        using var trace=MasterDebugLog.BeginMethod();
        try
        {
            if(root.StartsWith(@"\\",StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(root)!).DriveType==DriveType.Network) return false;
            for(var path=root;!string.IsNullOrEmpty(path);path=Path.GetDirectoryName(path))
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) return false;
            if((File.GetAttributes(root)&FileAttributes.Directory)==0) return false;
            using var entries=Directory.EnumerateFileSystemEntries(root).GetEnumerator();
            _=entries.MoveNext();
            return true;
        }
        catch(IOException) { return false; }
        catch(UnauthorizedAccessException) { return false; }
        catch(ArgumentException) { return false; }
        catch(NotSupportedException) { return false; }
    }
}
