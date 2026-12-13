using MhwModManager.Core;
using MhwModManager.Filesystem;

namespace MhwModManager.Automation;

/// <summary>
/// Keeps incomplete import work structurally outside the catalog-visible Mods root.
/// A completed package becomes discoverable only through the final same-volume directory move.
/// </summary>
public static class ImportPublicationWorkspace
{
    /// <summary>
    /// Resolves the catalog-invisible sibling import workspace without creating it.
    /// Settings diagnostics can measure abandoned work without changing the import lifecycle.
    /// </summary>
    public static string LocationFor(string modsRoot)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var fullModsRoot = Path.GetFullPath(modsRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(fullModsRoot)
            ?? throw new InvalidOperationException("Mods root must have a parent directory.");
        var leaf = Path.GetFileName(fullModsRoot);
        if (string.IsNullOrWhiteSpace(leaf))
            throw new InvalidOperationException("Mods root must have a directory name.");

        return Path.Combine(parent, $".{leaf}.import-work");
    }

    public static string RootFor(string modsRoot)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var workspace = LocationFor(modsRoot);
        RejectReparseAncestors(workspace);
        Directory.CreateDirectory(workspace);
        RejectReparseAncestors(workspace);
        if ((File.GetAttributes(workspace) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Import workspace cannot be a symbolic link or reparse point: {workspace}");
        return workspace;
    }

    public static string Allocate(string modsRoot, string kind)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return ImportWorkspaceMaintenance.Reserve(modsRoot, kind);
    }

    public static void Publish(string modsRoot, string staging, string destination)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var fullModsRoot = Path.GetFullPath(modsRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var workspaceRoot = Path.GetFullPath(RootFor(modsRoot)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var stagingFull = Path.GetFullPath(staging).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var destinationFull = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        RejectReparseAncestors(fullModsRoot);
        RejectReparseAncestors(stagingFull);
        if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(stagingFull), workspaceRoot))
            throw new InvalidDataException("Import staging path is not a direct child of the manager-owned import workspace.");
        if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(destinationFull), fullModsRoot))
            throw new InvalidDataException("Import destination is not a direct child of ModsRoot.");
        if (!Directory.Exists(stagingFull))
            throw new DirectoryNotFoundException($"Import staging directory is missing: {stagingFull}");
        if ((File.GetAttributes(stagingFull) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Import staging directory cannot be a symbolic link or reparse point: {stagingFull}");
        if (Directory.Exists(destinationFull) || File.Exists(destinationFull))
            throw new IOException($"Import destination already exists: {destinationFull}");
        if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetPathRoot(stagingFull), Path.GetPathRoot(destinationFull)))
            throw new IOException("Import staging and destination must be on the same volume.");

        ImportWorkspaceMaintenance.RequireOwnLease(workspaceRoot, stagingFull);
        SafeRecursiveTraversal.EnsureNoReparsePoints(stagingFull);
        Directory.CreateDirectory(fullModsRoot);
        RejectReparseAncestors(fullModsRoot);
        RejectReparseAncestors(stagingFull);
        Directory.Move(stagingFull, destinationFull);
        // Publication is the ownership transition: the payload has moved into
        // durable Mods, so retire its sibling scratch lease here. Smart Inbox
        // intentionally clears its staging variable after this call.
        try
        {
            ImportWorkspaceMaintenance.ReleaseOwnLease(workspaceRoot, stagingFull);
        }
        catch (Exception ex) when (ex is IOException
                                  or UnauthorizedAccessException
                                  or InvalidDataException
                                  or System.Text.Json.JsonException)
        {
            MasterDebugLog.Write(
                "IMPORT-LEASE",
                "Published import succeeded; scratch lease release was deferred for safe maintenance.",
                ex);
        }
    }

    public static Exception? RollbackPublished(string modsRoot, string? destination)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (string.IsNullOrWhiteSpace(destination)) return null;
        try
        {
            var fullModsRoot = Path.GetFullPath(modsRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var candidate = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(candidate), fullModsRoot))
                throw new InvalidDataException($"Refusing to delete non-ModsRoot published path: {candidate}");
            RejectReparseAncestors(candidate);
            if (!Directory.Exists(candidate)) return null;
            if ((File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Refusing recursive rollback of reparse published path: {candidate}");
            SafeRecursiveTraversal.EnsureNoReparsePoints(candidate);
            RejectReparseAncestors(candidate);
            Directory.Delete(candidate, true);
            return null;
        }
        catch (Exception ex)
        {
            MasterDebugLog.Write(
                "IMPORT-ROLLBACK",
                $"Failed to roll back published import '{destination}' after source archival failed.",
                ex);
            return ex;
        }
    }

    public static void Cleanup(string modsRoot, string? staging)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (string.IsNullOrWhiteSpace(staging)) return;
        try
        {
            var workspaceRoot = Path.GetFullPath(RootFor(modsRoot)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var candidate = Path.GetFullPath(staging).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(candidate), workspaceRoot))
            {
                MasterDebugLog.Write("IMPORT-CLEANUP", $"Refusing to delete non-workspace import path: {candidate}");
                return;
            }
            if (!Directory.Exists(candidate))
            {
                ImportWorkspaceMaintenance.ReleaseOwnLease(workspaceRoot, candidate);
                return;
            }
            if ((File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
            {
                MasterDebugLog.Write("IMPORT-CLEANUP", $"Refusing recursive cleanup of reparse import workspace: {candidate}");
                return;
            }
            ImportWorkspaceMaintenance.RequireOwnLease(workspaceRoot, candidate);
            SafeRecursiveTraversal.EnsureNoReparsePoints(candidate);
            RejectReparseAncestors(candidate);
            Directory.Delete(candidate, true);
            ImportWorkspaceMaintenance.ReleaseOwnLease(workspaceRoot, candidate);
        }
        catch (Exception ex)
        {
            MasterDebugLog.Write(
                "IMPORT-CLEANUP",
                $"Failed to remove catalog-invisible import workspace '{staging}'. It remains outside ModsRoot and cannot be cataloged.",
                ex);
        }
    }

    internal static void RejectReparseAncestors(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        for (DirectoryInfo? directory = new(Path.GetFullPath(path));
             directory is not null;
             directory = directory.Parent)
        {
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(directory.FullName);
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (DirectoryNotFoundException)
            {
                continue;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(
                    $"Import path has a reparse ancestor: {directory.FullName}");
        }
    }
}
