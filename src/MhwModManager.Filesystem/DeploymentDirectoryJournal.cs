using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MhwModManager.Core;
using MhwModManager.Storage;

namespace MhwModManager.Filesystem;

/// <summary>Records the identity of a new directory before publishing it into the game tree.</summary>
internal sealed class DeploymentDirectoryJournal(ManagerDatabase db, string gameRoot, Action<string> ensureSafePath)
{
    private const string StagePrefix = ".mhw-deployment-directory-";

    internal async Task CreateParentsAsync(string operationId, string destination, Action<string> checkpoint, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var parent = Path.GetDirectoryName(destination)!;
        if (Directory.Exists(parent)) return;

        // A filesystem that cannot supply stable directory identities can still deploy
        // files. It cannot authorize removing directories during recovery.
        // Honor the executor's existing contract for an unmaterialized game root.
        // Journal only its descendants so recovery cannot retire the configured root.
        if (!Directory.Exists(gameRoot)) Directory.CreateDirectory(gameRoot);
        var volume = Path.GetPathRoot(gameRoot);
        if (!OperatingSystem.IsWindows() || volume is not { Length: 3 } || volume[1] != Path.VolumeSeparatorChar)
        {
            Directory.CreateDirectory(parent);
            return;
        }
        var drive = new DriveInfo(volume);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || drive.DriveFormat is not ("NTFS" or "ReFS"))
        {
            Directory.CreateDirectory(parent);
            return;
        }

        var missing = new Stack<string>();
        while (!Directory.Exists(parent))
        {
            missing.Push(parent);
            parent = Path.GetDirectoryName(parent) ?? throw new IOException("Deployment directory has no existing parent.");
        }
        foreach (var directory in missing)
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(directory)) continue;
            ensureSafePath(directory);
            var relative = Path.GetRelativePath(gameRoot, directory);
            var stageName = StagePrefix + Guid.NewGuid().ToString("N");
            var stage = Path.Combine(Path.GetDirectoryName(directory)!, stageName);
            if (Path.Exists(stage)) throw new IOException("A deployment scratch name is already in use.");
            // Reserve an empty scratch name before touching the filesystem. The game
            // destination becomes eligible for cleanup only after its identity is durable.
            await db.ExecuteAsync("""
                INSERT INTO operation_created_directories(operation_id,relative_path,stage_name,identity)
                VALUES($operation,$relative,$stage,NULL)
                """, new Dictionary<string, object?>
                {
                    ["$operation"] = operationId, ["$relative"] = relative, ["$stage"] = stageName
                }, ct);
            checkpoint("after-directory-reservation");
            ensureSafePath(stage);
            if (!CreateDirectory(NativePath(stage), IntPtr.Zero))
            {
                var error = Marshal.GetLastPInvokeError();
                await ForgetAsync(operationId, relative, CancellationToken.None);
                throw new IOException("Could not reserve a deployment directory.", error);
            }

            checkpoint("before-directory-identity");
            string? identity;
            using (var stagedHandle = OpenDirectory(stage, false))
                identity = ReadIdentity(stagedHandle);
            if (identity is null) throw new IOException("Could not identify a staged deployment directory.");
            await db.ExecuteAsync("""
                UPDATE operation_created_directories SET identity=$identity
                WHERE operation_id=$operation AND relative_path=$relative
                """, new Dictionary<string, object?>
                {
                    ["$operation"] = operationId, ["$relative"] = relative, ["$identity"] = identity
                }, ct);

            checkpoint("after-directory-intent");
            ensureSafePath(directory);
            Directory.Move(stage, directory);
            using var published = OpenDirectory(directory, false);
            if (ReadIdentity(published) != identity)
                throw new IOException("Deployment directory changed while it was being published.");
        }
    }

    internal async Task ScheduleEmptyParentsAsync(string operationId, IEnumerable<string> destinations, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var parents = new HashSet<string>(PathRules.Comparer);
        foreach (var destination in destinations)
        {
            var relative = Path.GetRelativePath(gameRoot, Path.GetDirectoryName(destination)!);
            for (string? parent = relative; !string.IsNullOrEmpty(parent) && parent != "." && parents.Add(parent);
                parent = Path.GetDirectoryName(parent)) { }
        }
        if (parents.Count == 0) return;

        await db.InTransactionAsync<object?>(async (connection, transaction, token) =>
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE operation_created_directories SET cleanup_after_operation=$operation
                WHERE relative_path=$path
                """;
            command.Parameters.AddWithValue("$operation", operationId);
            var path = command.Parameters.AddWithValue("$path", "");
            foreach (var parent in parents)
            {
                path.Value = parent;
                await command.ExecuteNonQueryAsync(token);
            }
            return null;
        }, ct);
    }

    internal async Task CleanupAsync(string? rollbackOperation, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        // If cleanup is interrupted, leave the record for the next recovery.
        // An unrelated, replaced or nonempty directory is deliberately preserved.
        var records = new List<(string Operation, string Relative, string Stage, string? Identity, bool Retired)>();
        await using (var connection = await db.OpenAsync(ct))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                WITH candidates AS (
                    SELECT d.*, removal.state AS removal_state,
                           ($rollback IS NOT NULL OR original.state='RolledBack'
                            OR EXISTS (SELECT 1 FROM operations undo
                                       WHERE undo.parent_operation_id=d.operation_id AND undo.state='Committed'
                                         AND undo.description='Undo ' || d.operation_id)) AS retired
                    FROM operation_created_directories d
                    JOIN operations original ON original.id=d.operation_id
                    LEFT JOIN operations removal ON removal.id=d.cleanup_after_operation
                    WHERE $rollback IS NULL OR d.operation_id=$rollback
                )
                SELECT operation_id,relative_path,stage_name,identity,retired FROM candidates
                WHERE retired OR removal_state='Committed' ORDER BY length(relative_path) DESC
                """;
            command.Parameters.AddWithValue("$rollback", (object?)rollbackOperation ?? DBNull.Value);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                records.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetBoolean(4)));
        }

        foreach (var record in records)
        {
            ct.ThrowIfCancellationRequested();
            if (!PathRules.IsSafeArchiveRelativePath(record.Relative) ||
                !record.Stage.StartsWith(StagePrefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(record.Stage[StagePrefix.Length..], "N", out _))
                throw new InvalidDataException("Deployment directory journal contains an invalid path.");
            var directory = Path.Combine(gameRoot, record.Relative);
            var stage = Path.Combine(Path.GetDirectoryName(directory)!, record.Stage);
            // A reservation alone cannot distinguish our scratch directory from
            // a replacement after a crash, even when the name is unique.
            if (record.Identity is null)
            {
                MasterDebugLog.Write("DEPLOYMENT", "Skipped scratch cleanup because the journal has no directory identity.");
                await ForgetAsync(record.Operation, record.Relative, ct);
                continue;
            }
            var destination = TryRemove(directory, record.Identity);
            var staging = TryRemove(stage, record.Identity);
            if (destination == Removal.Retry || staging == Removal.Retry) continue;
            if (destination == Removal.NotEmpty && !record.Retired)
                await db.ExecuteAsync("""
                    UPDATE operation_created_directories SET cleanup_after_operation=NULL
                    WHERE operation_id=$operation AND relative_path=$relative
                    """, new Dictionary<string, object?> { ["$operation"] = record.Operation, ["$relative"] = record.Relative }, ct);
            else
                await ForgetAsync(record.Operation, record.Relative, ct);
        }
    }

    private Task ForgetAsync(string operation, string relative, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return db.ExecuteAsync("""
            DELETE FROM operation_created_directories WHERE operation_id=$operation AND relative_path=$relative
            """, new Dictionary<string, object?> { ["$operation"] = operation, ["$relative"] = relative }, ct);
    }

    private enum Removal { Settled, NotEmpty, Retry }

    private Removal TryRemove(string directory, string identity)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!OperatingSystem.IsWindows()) return Removal.Retry;
        try { ensureSafePath(directory); }
        catch (IOException) { return Removal.Settled; }
        using var handle = OpenDirectory(directory, true);
        if (handle.IsInvalid)
            return Marshal.GetLastPInvokeError() is 2 or 3 ? Removal.Settled : Removal.Retry;
        if (ReadIdentity(handle) is not { } actual) return Removal.Retry;
        if (actual != identity) return Removal.Settled;
        var removed = SetFileInformationByHandle(handle, 4, new Disposition { DeleteFile = 1 }, 1);
        if (removed) return Removal.Settled;
        return Marshal.GetLastPInvokeError() == 145 ? Removal.NotEmpty : Removal.Retry;
    }

    private static SafeFileHandle OpenDirectory(string path, bool forDeletion)
    {
        using var trace = MasterDebugLog.BeginMethod();
        const uint readAttributes = 0x80, delete = 0x10000, shareReadWrite = 3, shareDelete = 4;
        const uint openExisting = 3, openReparsePoint = 0x00200000, backupSemantics = 0x02000000;
        return CreateFile(NativePath(path), readAttributes | (forDeletion ? delete : 0),
            forDeletion ? shareReadWrite : shareReadWrite | shareDelete, IntPtr.Zero,
            openExisting, openReparsePoint | backupSemantics, IntPtr.Zero);
    }

    private static string? ReadIdentity(SafeFileHandle handle)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (handle.IsInvalid || !GetBasic(handle, 0, out var basic, 40) ||
            (basic.Attributes & ((uint)FileAttributes.Directory | (uint)FileAttributes.ReparsePoint)) != (uint)FileAttributes.Directory ||
            !GetIdentity(handle, 18, out var identity, 24) || (identity.Low == 0 && identity.High == 0))
            return null;
        return FormattableString.Invariant($"{identity.Volume:x16}{identity.Low:x16}{identity.High:x16}{basic.Created:x16}");
    }

    private static string NativePath(string path)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return @"\\?\" + Path.GetFullPath(path);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Basic { public long Created, Access, Write, Changed; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Identity { public ulong Volume, Low, High; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Disposition { public byte DeleteFile; }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, IntPtr attributes);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr attributes,
        uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetBasic(SafeFileHandle handle, int info, out Basic value, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIdentity(SafeFileHandle handle, int info, out Identity value, uint size);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int info, in Disposition value, uint size);
}
