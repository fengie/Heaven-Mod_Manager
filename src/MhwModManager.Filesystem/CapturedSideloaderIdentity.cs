using System.Security.Cryptography;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

/// <summary>Reads the loader identity from exact captured zipmod bytes.</summary>
public sealed class CapturedSideloaderIdentity(BlobStore blobs)
{
    private readonly object gate = new();
    private readonly Dictionary<string, string> identities = new(PathRules.Comparer);

    public string? Read(ModFileDescriptor file)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (file.Length is <= 0 or > SideloaderZipmod.MaximumContainerBytes ||
            file.BlobSha256.Length != 64 || !file.BlobSha256.All(char.IsAsciiHexDigit)) return null;
        lock (gate)
            if (identities.TryGetValue(file.BlobSha256, out var cached)) return cached;

        string identity;
        try
        {
            SafeRecursiveTraversal.EnsureRootIsNotReparse(blobs.Root);
            var path = blobs.PathFor(file.BlobSha256);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            using var input = File.OpenRead(path);
            if (input.Length != file.Length || !PathRules.Comparer.Equals(
                Convert.ToHexStringLower(SHA256.HashData(input)), file.BlobSha256)) return null;
            input.Position = 0;
            identity = SideloaderZipmod.Read(input).Id;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }

        lock (gate)
        {
            if (identities.Count >= 512) identities.Clear();
            identities[file.BlobSha256] = identity;
        }
        return identity;
    }
}
