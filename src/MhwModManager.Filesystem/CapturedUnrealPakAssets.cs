using System.Security.Cryptography;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

/// <summary>Reuses bounded inventories of exact, captured Unreal containers during repeated planner passes.</summary>
public sealed class CapturedUnrealPakAssets(BlobStore blobs)
{
    private readonly object gate = new();
    private readonly Dictionary<string, IReadOnlyDictionary<string, string>?> inventory = new(PathRules.Comparer);
    private const int MaximumCachedAssets = 65_536;
    private int cachedAssets;

    public IReadOnlyDictionary<string, string>? Read(ModFileDescriptor file)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var isToc = file.Path.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase);
        var maximumBytes = isToc ? UnrealIoStoreExportReader.MaximumTocBytes : UnrealPakAssetReader.MaximumContainerBytes;
        if (file.Length <= 0 || file.Length > maximumBytes ||
            file.BlobSha256.Length != 64 || !file.BlobSha256.All(char.IsAsciiHexDigit)) return null;
        var cacheKey = (isToc ? "utoc:" : "pak:") + file.BlobSha256;
        lock (gate)
            if (inventory.TryGetValue(cacheKey, out var cached)) return cached;

        IReadOnlyDictionary<string, string>? assets;
        try
        {
            SafeRecursiveTraversal.EnsureRootIsNotReparse(blobs.Root);
            var path = blobs.PathFor(file.BlobSha256);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            using var input = File.OpenRead(path);
            if (input.Length != file.Length || !PathRules.Comparer.Equals(
                    Convert.ToHexStringLower(SHA256.HashData(input)), file.BlobSha256)) return null;
            assets = isToc ? UnrealIoStoreExportReader.Read(input) : UnrealPakAssetReader.Read(input);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        lock (gate)
        {
            if (inventory.TryGetValue(cacheKey, out var cached)) return cached;
            if (inventory.Count >= 64 || cachedAssets + (assets?.Count ?? 0) > MaximumCachedAssets)
            {
                inventory.Clear();
                cachedAssets = 0;
            }
            inventory.Add(cacheKey, assets);
            cachedAssets += assets?.Count ?? 0;
            return assets;
        }
    }
}
