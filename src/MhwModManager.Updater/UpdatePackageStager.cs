using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using MhwModManager.Core;

namespace MhwModManager.Updater;

public sealed class UpdatePackageStager(GitHubUpdateSource source, Action<string>? log = null)
{
    private readonly GitHubUpdateSource updateSource = source;

    public async Task<StagedUpdate> StageAsync(UpdateCandidate candidate, string? token, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"build={candidate.Manifest.BuildNumber}");
        candidate.Manifest.Validate();
        var updaterRoot = GetUpdaterRoot();
        EnsureUpdaterRoot(updaterRoot);
        return await StageInUpdaterRootAsync(candidate, token, updaterRoot,
            manifest => UpdateStorageCapacityPolicy.EnsureCanStage(manifest, updaterRoot), ct);
    }

    internal async Task<StagedUpdate> StageInUpdaterRootAsync(
        UpdateCandidate candidate, string? token, string updaterRoot,
        Func<UpdateManifest, UpdateStorageCapacityEstimate> checkCapacity, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod($"build={candidate.Manifest.BuildNumber}");
        var capacity = checkCapacity(candidate.Manifest);
        UpdateStorageMaintenance.ReportStatus(log,
            $"update storage preflight passed build={candidate.Manifest.BuildNumber} "
            + $"available={capacity.AvailableBytes} required={capacity.RequiredAvailableBytes}");
        var stageRoot = Path.Combine(updaterRoot, "staging",
            $"{candidate.Manifest.BuildNumber}-{Guid.NewGuid():N}");
        // Cleanup must not reclaim this attempt before its pending pointer is published.
        using var stagingLease = UpdateMutexLease.Acquire(stageRoot, TimeSpan.Zero);
        UpdatePathSafety.CreateDirectorySafely(updaterRoot, stageRoot);
        var archivePath = Path.Combine(stageRoot, candidate.Manifest.ArtifactName);
        var payloadRoot = Path.Combine(stageRoot, "payload");
        var staged = new StagedUpdate(candidate.Manifest, payloadRoot,
            Path.Combine(payloadRoot, UpdateProtocol.ProductManifestFileName));
        try
        {
            UpdateStorageMaintenance.ReportStatus(log, $"update download started build={candidate.Manifest.BuildNumber}");
            await updateSource.DownloadArtifactAsync(candidate, token, archivePath, ct);
            await ExtractSafelyAsync(archivePath, payloadRoot, ct);
            await UpdatePackageVerifier.VerifyAsync(
                payloadRoot, candidate.Manifest.ProductManifestSha256, ct);
            try
            {
                File.Delete(archivePath);
                UpdateStorageMaintenance.ReportStatus(log, $"update staging discarded verified archive build={candidate.Manifest.BuildNumber}");
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException)
            {
                UpdateStorageMaintenance.ReportStatus(log,
                    $"update staging archive cleanup deferred build={candidate.Manifest.BuildNumber} type={ex.GetType().Name}");
            }
            var pending = Path.Combine(updaterRoot, UpdateProtocol.PendingFileName);
            using (AcquirePendingStateLease(pending))
            {
                UpdatePathSafety.EnsureExistingComponentsNotReparse(updaterRoot, pending);
                await WriteJsonAtomicallyAsync(pending, staged, ct);
            }
        }
        catch
        {
            try
            {
                var removed = await UpdateStorageMaintenance.RemoveFailedStagingAsync(
                    updaterRoot, payloadRoot, candidate.Manifest.BuildNumber);
                UpdateStorageMaintenance.ReportStatus(log, $"update failed staging cleanup build={candidate.Manifest.BuildNumber} removed={removed}");
            }
            catch (Exception cleanupError)
            {
                UpdateStorageMaintenance.ReportStatus(log, $"update failed staging cleanup deferred build={candidate.Manifest.BuildNumber} "
                    + $"type={cleanupError.GetType().Name}");
            }
            throw;
        }

        // The pending pointer owns this payload now. A diagnostic failure
        // cannot turn the committed staging operation into a failed attempt.
        UpdateStorageMaintenance.ReportStatus(log, $"update staging completed build={candidate.Manifest.BuildNumber}");
        return staged;
    }

    // Publish and compare-before-delete operations share this path across processes.
    internal static UpdateMutexLease AcquirePendingStateLease(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return UpdateMutexLease.Acquire(path, TimeSpan.FromSeconds(5));
    }

    internal static async Task<StagedUpdate?> ReadPendingStateAsync(string path, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var fullPath = Path.GetFullPath(path);
        UpdatePathSafety.EnsureExistingComponentsNotReparse(Path.GetDirectoryName(fullPath)!, fullPath);
        string json;
        try
        {
            json = await File.ReadAllTextAsync(fullPath, ct);
        }
        catch (FileNotFoundException)
        {
            return null;
        }

        var pending = JsonSerializer.Deserialize<StagedUpdate>(json, UpdateProtocol.Json)
            ?? throw new InvalidDataException("Pending update state is empty.");
        pending.Manifest.Validate();
        return pending;
    }

    // Synthetic tests run in the same profile as installed clients. Only allow
    // a newly allocated local directory, never a path from a request or setting.
    private static readonly AsyncLocal<FixtureProfile?> CurrentFixture = new();

    internal sealed class FixtureProfile : IDisposable
    {
        private readonly DirectoryInfo directory;
        private bool disposed;

        internal FixtureProfile()
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            if (CurrentFixture.Value is not null)
                throw new InvalidOperationException("An updater fixture is already active.");
            directory = Directory.CreateTempSubdirectory("mhwmm-update-");
            CurrentFixture.Value = this;
        }

        internal string Local
        {
            get
            {
                using var __mhwTrace = MasterDebugLog.BeginMethod();
                ObjectDisposedException.ThrowIf(disposed, this);
                return directory.FullName;
            }
        }

        public void Dispose()
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            if (disposed) return;
            disposed = true;
            CurrentFixture.Value = null;
            directory.Delete(recursive: true);
        }
    }

    internal static string LocalData
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return CurrentFixture.Value?.Local ??
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }
    }

    public static string GetUpdaterRoot()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var local = LocalData;
        if (string.IsNullOrWhiteSpace(local))
            throw new InvalidOperationException("Local application data directory is unavailable.");
        return Path.Combine(local, "MhwModManager", "Updater");
    }

    public static void EnsureUpdaterRoot(string updaterRoot)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"root={updaterRoot}");
        var local = LocalData;
        if (!Directory.Exists(local))
            throw new DirectoryNotFoundException($"Local application data root is missing: {local}");
        var productRoot = Path.Combine(local, "MhwModManager");
        if (Directory.Exists(productRoot) &&
            (File.GetAttributes(productRoot) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Updater root parent is a reparse point: {productRoot}");
        Directory.CreateDirectory(productRoot);
        if ((File.GetAttributes(productRoot) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Updater root parent is a reparse point: {productRoot}");
        if (Directory.Exists(updaterRoot) &&
            (File.GetAttributes(updaterRoot) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Updater root is a reparse point: {updaterRoot}");
        Directory.CreateDirectory(updaterRoot);
        if ((File.GetAttributes(updaterRoot) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Updater root is a reparse point: {updaterRoot}");
    }

    private static async Task ExtractSafelyAsync(string archivePath, string payloadRoot, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"archive={archivePath}");
        var stageRoot = Path.GetDirectoryName(payloadRoot)
                        ?? throw new InvalidOperationException("Payload root has no parent.");
        UpdatePathSafety.CreateDirectorySafely(stageRoot, payloadRoot);
        await using var archiveStream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: false);
        if (archive.Entries.Count > UpdateProtocol.MaxArchiveEntries)
            throw new InvalidDataException($"Update archive has too many entries: {archive.Entries.Count}.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalOutput = 0;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (IsSymlink(entry))
                throw new InvalidDataException($"Update archive symbolic-link entry rejected: {entry.FullName}");
            var isDirectory = string.IsNullOrEmpty(entry.Name);
            var normalized = UpdatePathSafety.NormalizeRelativeFilePath(entry.FullName.TrimEnd('/', '\\'));
            if (!seen.Add(normalized))
                throw new InvalidDataException($"Duplicate/case-colliding update archive entry: {entry.FullName}");
            var destination = UpdatePathSafety.CombineUnderRoot(payloadRoot, normalized);
            if (isDirectory)
            {
                UpdatePathSafety.CreateDirectorySafely(payloadRoot, destination);
                continue;
            }

            var parent = Path.GetDirectoryName(destination)
                         ?? throw new InvalidDataException($"Archive entry has no destination parent: {entry.FullName}");
            UpdatePathSafety.CreateDirectorySafely(payloadRoot, parent);
            UpdatePathSafety.EnsureExistingComponentsNotReparse(payloadRoot, parent);
            await using var input = entry.Open();
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
            try
            {
                while (true)
                {
                    var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                    if (read == 0) break;
                    if (totalOutput > UpdateProtocol.MaxExtractedBytes - read)
                        throw new InvalidDataException("Update archive exceeded the extracted-output resource budget.");
                    totalOutput += read;
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                await output.FlushAsync(ct);
                output.Flush(true);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    private static bool IsSymlink(ZipArchiveEntry entry)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"entry={entry.FullName}");
        const int UnixFileTypeMask = 0xF000;
        const int UnixSymlink = 0xA000;
        return ((entry.ExternalAttributes >> 16) & UnixFileTypeMask) == UnixSymlink;
    }

    internal static async Task WriteJsonAtomicallyAsync<T>(string path, T value, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"path={path}");
        var parent = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("JSON path has no parent.");
        Directory.CreateDirectory(parent);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(value, UpdateProtocol.Json), ct);
            File.Move(temp, path, true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }
}

public static class UpdatePackageVerifier
{
    public static async Task<ProductFileManifest> VerifyAsync(
        string payloadRoot,
        string expectedProductManifestSha256,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"payload={payloadRoot}");
        if (!Directory.Exists(payloadRoot)) throw new DirectoryNotFoundException(payloadRoot);
        if ((File.GetAttributes(payloadRoot) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Staged payload root is a reparse point: {payloadRoot}");
        var manifestPath = Path.Combine(payloadRoot, UpdateProtocol.ProductManifestFileName);
        if (!File.Exists(manifestPath)) throw new InvalidDataException("Staged payload is missing product-files.json.");
        var manifestHash = await HashFileAsync(manifestPath, ct);
        if (!string.Equals(manifestHash, expectedProductManifestSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                $"Product manifest SHA-256 mismatch. Expected {expectedProductManifestSha256}, actual {manifestHash}.");
        var manifest = JsonSerializer.Deserialize<ProductFileManifest>(
                           await File.ReadAllTextAsync(manifestPath, ct), UpdateProtocol.Json)
                       ?? throw new InvalidDataException("Product manifest is empty.");
        manifest.Validate();

        var expected = new HashSet<string>(
            manifest.Files.Select(f => UpdatePathSafety.NormalizeRelativeFilePath(f.Path)),
            StringComparer.OrdinalIgnoreCase)
        {
            UpdateProtocol.ProductManifestFileName
            , UpdateProtocol.InstallMarkerFileName
        };
        var actual = EnumerateFilesSafely(payloadRoot, ct)
            .Select(f => UpdatePathSafety.NormalizeRelativeFilePath(Path.GetRelativePath(payloadRoot, f)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!actual.SetEquals(expected))
        {
            var unexpected = actual.Except(expected, StringComparer.OrdinalIgnoreCase).Take(5);
            var missing = expected.Except(actual, StringComparer.OrdinalIgnoreCase).Take(5);
            throw new InvalidDataException(
                $"Staged payload file set does not match product manifest. Unexpected=[{string.Join(", ", unexpected)}] Missing=[{string.Join(", ", missing)}]");
        }

        foreach (var entry in manifest.Files)
        {
            ct.ThrowIfCancellationRequested();
            var path = UpdatePathSafety.CombineUnderRoot(payloadRoot, entry.Path);
            UpdatePathSafety.EnsureExistingComponentsNotReparse(payloadRoot, path);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != entry.Size)
                throw new InvalidDataException($"Staged product file size mismatch: {entry.Path}");
            var hash = await HashFileAsync(path, ct);
            if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Staged product file SHA-256 mismatch: {entry.Path}");
        }
        return manifest;
    }

    public static async Task<string> HashFileAsync(string path, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"path={path}");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }

    private static IEnumerable<string> EnumerateFilesSafely(string root, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"root={root}");
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(current, "*", SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Staged payload contains a reparse point: {entry}");
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                else yield return entry;
            }
        }
    }
}
