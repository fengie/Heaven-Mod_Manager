using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

public sealed record ArchiveEntryInfo(string Key,long Size,bool IsDirectory);
public sealed record ArchiveInspection(IReadOnlyList<ArchiveEntryInfo> Entries,bool HasNativePc,bool HasGameRoot,bool HasSuspiciousPaths,long ExpandedBytes,string? CommonWrapper);
public sealed record ArchiveExtractionLimits(long MaxDeclaredExpandedBytes,long MaxActualOutputBytes);
public sealed record ArchiveExtractionProgress(int CompletedFiles,int TotalFiles,long CompletedBytes,long TotalBytes);

public enum ArchiveExtractionFaultPoint
{
    BeforePayloadWrite,
    BeforeOwnedOutputCleanup
}

public sealed class ArchiveInspector
{
    private readonly Action<ArchiveExtractionFaultPoint,string> injectFault;
    private readonly int maxEntries;

    public ArchiveInspector(Action<ArchiveExtractionFaultPoint,string>? faultInjector=null,int maxEntries=MaxEntries)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxEntries,MaxEntries);
        this.maxEntries=maxEntries;
        injectFault=faultInjector??((_,_)=>{});
    }

    public const int MaxEntries = 200_000;
    public const long MaxExpandedBytes = 200L * 1024 * 1024 * 1024;

    public Task<ArchiveInspection> InspectAsync(string archivePath, CancellationToken ct=default) =>
        Task.Run(() => Inspect(archivePath,ct), ct);

    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "ArchiveInspector is intentionally an injectable instance service used by the application and integration tests.")]
    public ArchiveInspection Inspect(string archivePath, CancellationToken ct=default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"archive={archivePath}");
        using var archive=OpenArchiveOrThrowInvalidData(archivePath);
        var entries=new List<ArchiveEntryInfo>();
        long total=0;
        bool bad=false;
        var top=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var e in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var key=(e.Key??"").Replace('/','\\');
            bad |= !PathRules.IsSafeArchiveRelativePath(key);
            if(!e.IsDirectory)
            {
                if(e.Size<0 || e.Size>MaxExpandedBytes-total)
                    throw new InvalidDataException("Archive expanded-size safety limit exceeded.");
                total+=e.Size;
            }
            var first=key.Split('\\',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if(first is not null)top.Add(first);
            entries.Add(new(key,e.Size,e.IsDirectory));
            if(entries.Count>maxEntries)throw new InvalidDataException("Archive contains an excessive number of entries.");
        }
        var hasNative=entries.Any(x=>x.Key.Split('\\').Any(s=>s.Equals("nativePC",StringComparison.OrdinalIgnoreCase)));
        var hasRoot=entries.Any(x=>x.Key.Split('\\').Any(s=>s.Equals("GameRoot",StringComparison.OrdinalIgnoreCase)));
        return new(entries,hasNative,hasRoot,bad,total,top.Count==1?top.First():null);
    }

    public async Task ExtractSafelyAsync(string archivePath,string destination,string trustedRoot,CancellationToken ct=default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"archive={archivePath}; destination={destination}; trustedRoot={trustedRoot}");
        await ExtractSafelyAsync(
            archivePath,
            destination,
            trustedRoot,
            new ArchiveExtractionLimits(MaxExpandedBytes,MaxExpandedBytes),
            ct).ConfigureAwait(false);
    }

    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "ArchiveInspector is intentionally an injectable instance service used by the application and integration tests.")]
    public Task ExtractSafelyAsync(
        string archivePath,
        string destination,
        string trustedRoot,
        ArchiveExtractionLimits limits,
        CancellationToken ct=default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return ExtractSafelyAsync(archivePath,destination,trustedRoot,limits,null,ct);
    }

    public Task ExtractSafelyAsync(
        string archivePath,
        string destination,
        string trustedRoot,
        ArchiveExtractionLimits limits,
        IProgress<ArchiveExtractionProgress>? progress,
        CancellationToken ct=default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return ExtractCoreAsync(archivePath, destination, trustedRoot, limits, progress, null, ct);
    }

    public Task<long> ExtractReviewedMemberAsync(
        string archivePath, string destination, string trustedRoot, ArchiveExtractionLimits limits,
        string memberPath, bool isDirectory, CancellationToken ct=default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!PathRules.IsSafeArchiveRelativePath(memberPath))
            throw new InvalidDataException("Invalid reviewed archive member path.");
        return ExtractCoreAsync(archivePath, destination, trustedRoot, limits, null, (memberPath, isDirectory), ct);
    }

    private async Task<long> ExtractCoreAsync(
        string archivePath, string destination, string trustedRoot, ArchiveExtractionLimits limits,
        IProgress<ArchiveExtractionProgress>? progress, (string MemberPath, bool IsDirectory)? selection,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"archive={archivePath}; destination={destination}; trustedRoot={trustedRoot}");
        ArgumentNullException.ThrowIfNull(limits);
        if(limits.MaxDeclaredExpandedBytes<=0)throw new ArgumentOutOfRangeException(nameof(limits),"Declared expansion budget must be positive.");
        if(limits.MaxActualOutputBytes<=0)throw new ArgumentOutOfRangeException(nameof(limits),"Actual output budget must be positive.");

        var trusted=Path.GetFullPath(trustedRoot).TrimEnd(Path.DirectorySeparatorChar);
        var destinationFull=Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar);
        var trustedPrefix=trusted+Path.DirectorySeparatorChar;
        if(!destinationFull.Equals(trusted,StringComparison.OrdinalIgnoreCase) && !destinationFull.StartsWith(trustedPrefix,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Extraction destination is outside the trusted root.");
        if(!Directory.Exists(trusted))throw new InvalidDataException("Trusted extraction root does not exist.");
        var root=destinationFull+Path.DirectorySeparatorChar;
        using var archive=OpenArchiveOrThrowInvalidData(archivePath);

        var selected = selection is { } reviewed
            ? Path.GetFullPath(Path.Combine(destinationFull, reviewed.MemberPath.Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar)))
            : null;
        var selectedPrefix = selected + Path.DirectorySeparatorChar;

        // Validate the whole file manifest before creating any destination path or
        // writing a payload. A late traversal, duplicate, or size violation must not
        // leave earlier extracted files behind as an apparently usable mod.
        var files=new List<(IArchiveEntry Entry,string Destination,bool WriteMember)>();
        var outputs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long declaredTotal=0;
        var entryCount=0;
        foreach(var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            // Directory entries consume inventory too, even though they do not
            // produce payload bytes. Bound and validate the entire manifest.
            if(++entryCount>maxEntries)
                throw new InvalidDataException("Archive expansion safety limit exceeded.");
            var key=(entry.Key??"").Replace('/',Path.DirectorySeparatorChar).Replace('\\',Path.DirectorySeparatorChar);
            if(!PathRules.IsSafeArchiveRelativePath(key))
                throw new InvalidDataException($"Unsafe archive path: {entry.Key}");
            var dest=Path.GetFullPath(Path.Combine(destinationFull,key));
            if(!dest.StartsWith(root,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Archive path traversal detected.");
            if(entry.IsDirectory)
            {
                directories.Add(Path.TrimEndingDirectorySeparator(dest));
                continue;
            }
            if(entry.Size<0||entry.Size>limits.MaxDeclaredExpandedBytes-declaredTotal)
                throw new InvalidDataException("Archive expansion safety limit exceeded.");
            declaredTotal+=entry.Size;
            if(!outputs.Add(dest))
                throw new InvalidDataException($"Archive contains a duplicate output path: {entry.Key}");
            // Destination safety is case-insensitive on Windows, but a reviewed
            // archive member is an exact original identity. Do not select a
            // differently spelled sibling subtree or accept a case alias.
            var writeMember = selected is null || (selection?.IsDirectory == true
                ? dest.StartsWith(selectedPrefix, StringComparison.Ordinal)
                : dest.Equals(selected, StringComparison.Ordinal));
            files.Add((entry,dest,writeMember));
        }

        // A file cannot also be an ancestor directory of another output.
        // Reject these collisions before writing the first byte, regardless of
        // archive entry order or Windows filename casing.
        if(outputs.Overlaps(directories))
            throw new InvalidDataException("Archive contains a file and directory destination collision.");
        foreach (var path in outputs.Concat(directories))
        {
            ct.ThrowIfCancellationRequested();
            var ancestor = Path.GetDirectoryName(path);
            while (ancestor is not null && ancestor.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                if (outputs.Contains(ancestor))
                    throw new InvalidDataException("Archive contains a file and directory destination collision.");
                ancestor = Path.GetDirectoryName(ancestor);
            }
        }

        if (selected is not null)
        {
            if (!files.Exists(file => file.WriteMember))
                throw new InvalidDataException("The reviewed archive member is missing.");
            // Solid members still need the decoder and byte checks, even when discarded.
            if (!archive.IsSolid)
                files.RemoveAll(file => !file.WriteMember);
        }

        EnsureSafeDirectoryPath(trusted,destinationFull);
        long actualTotal=0;
        var completedFiles=0;
        var lastProgress=Stopwatch.StartNew();
        progress?.Report(new ArchiveExtractionProgress(0,files.Count,0,declaredTotal));
        // A solid 7z block has one decoder dictionary. Random entry streams restart that
        // dictionary and decompress all preceding members again for every file.
        using var solid = archive.Type == ArchiveType.SevenZip && archive.IsSolid ? archive.ExtractAllEntries() : null;
        foreach(var (e,dest,writeMember) in files)
        {
            ct.ThrowIfCancellationRequested();
            if (writeMember)
                EnsureSafeDirectoryPath(trusted, Path.GetDirectoryName(dest)!);

            var createdOutput=false;
            try
            {
                if (solid is not null && (!NextSolidFile(solid,ct) ||
                    !string.Equals(solid.Entry.Key,e.Key,StringComparison.Ordinal) || solid.Entry.Size != e.Size))
                    throw new InvalidDataException("The solid archive reader did not match the verified entry manifest.");
                using var source = solid is null ? await e.OpenEntryStreamAsync(ct).ConfigureAwait(false) : solid.OpenEntryStream();
                try
                {
                    await using var output = writeMember ? new FileStream(
                        dest,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        128*1024,
                        FileOptions.Asynchronous|FileOptions.SequentialScan) : null;
                    createdOutput = output is not null;
                    var buffer=ArrayPool<byte>.Shared.Rent(128*1024);
                    try
                    {
                        while(true)
                        {
                            ct.ThrowIfCancellationRequested();
                            var read=await source.ReadAsync(buffer.AsMemory(0,buffer.Length),ct).ConfigureAwait(false);
                            if(read==0)break;
                            if(read>limits.MaxActualOutputBytes-actualTotal)
                                throw new InvalidDataException("Archive actual-output safety limit exceeded.");
                            if (output is not null)
                            {
                                injectFault(ArchiveExtractionFaultPoint.BeforePayloadWrite,dest);
                                await output.WriteAsync(buffer.AsMemory(0,read),ct).ConfigureAwait(false);
                            }
                            actualTotal+=read;
                            if(progress is not null && lastProgress.ElapsedMilliseconds>=250)
                            {
                                progress.Report(new ArchiveExtractionProgress(completedFiles,files.Count,actualTotal,declaredTotal));
                                lastProgress.Restart();
                            }
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }
                catch
                {
                    // EntryStream.Dispose otherwise drains the unfinished decoder after cancellation or a budget failure.
                    solid?.Cancel();
                    throw;
                }
            }
            catch(Exception primaryFailure) when(createdOutput)
            {
                TryDeleteOwnedOutput(dest,primaryFailure);
                throw;
            }
            completedFiles++;
            if(progress is not null && (completedFiles==files.Count || lastProgress.ElapsedMilliseconds>=250))
            {
                progress.Report(new ArchiveExtractionProgress(completedFiles,files.Count,actualTotal,declaredTotal));
                lastProgress.Restart();
            }
        }
        if (solid is not null && NextSolidFile(solid,ct))
            throw new InvalidDataException("The solid archive contains a file outside its verified manifest.");
        return actualTotal;
    }

    private static bool NextSolidFile(IReader reader,CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!reader.MoveToNextEntry()) return false;
            if (!reader.Entry.IsDirectory) return true;
        }
    }

    private static IArchive OpenArchiveOrThrowInvalidData(string archivePath)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        try
        {
            return ArchiveFactory.OpenArchive(archivePath);
        }
        catch (ArchiveOperationException ex)
        {
            throw new InvalidDataException(
                "The selected mod archive is corrupt, unsupported, or cannot be inspected safely.", ex);
        }
    }

    private void TryDeleteOwnedOutput(string path,Exception primaryFailure)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"path={path}; primary={primaryFailure.GetType().Name}");
        try
        {
            injectFault(ArchiveExtractionFaultPoint.BeforeOwnedOutputCleanup,path);
            File.Delete(path);
        }
        catch(Exception cleanupFailure)
        {
            MasterDebugLog.Write(
                "ARCHIVE-CLEANUP",
                $"Failed to remove owned partial archive output '{path}'. The primary {primaryFailure.GetType().Name} remains authoritative.",
                cleanupFailure);
        }
    }

    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "ArchiveInspector is intentionally an injectable instance service used by the application and integration tests.")]
    public void ExtractSafely(string archivePath,string destination,string trustedRoot,CancellationToken ct=default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"archive={archivePath}; destination={destination}; trustedRoot={trustedRoot}");
        ExtractSafelyAsync(archivePath,destination,trustedRoot,ct).GetAwaiter().GetResult();
    }
    private static void EnsureSafeDirectoryPath(string root,string directory)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var stop=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var target=Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        var stopPrefix=stop+Path.DirectorySeparatorChar;
        if(!target.Equals(stop,StringComparison.OrdinalIgnoreCase) && !target.StartsWith(stopPrefix,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Extraction directory is outside the trusted root.");

        if(IsReparsePoint(stop))throw new InvalidDataException($"Extraction path traverses a reparse point: {stop}");
        if(target.Equals(stop,StringComparison.OrdinalIgnoreCase))return;

        var relative=Path.GetRelativePath(stop,target);
        var current=stop;
        foreach(var segment in relative.Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries))
        {
            current=Path.Combine(current,segment);
            if(Directory.Exists(current))
            {
                if(IsReparsePoint(current))throw new InvalidDataException($"Extraction path traverses a reparse point: {current}");
                continue;
            }

            Directory.CreateDirectory(current);
            if(IsReparsePoint(current))throw new InvalidDataException($"Extraction path traverses a reparse point: {current}");
        }
    }

    private static bool IsReparsePoint(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }
}
