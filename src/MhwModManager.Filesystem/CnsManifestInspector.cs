using System.Security.Cryptography;
using System.Text.Json;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

/// <summary>Bounded inspection of exact captured CNS data bytes. This establishes
/// supported record identities, not asset existence, DLC ownership or loader startup.</summary>
public static class CnsManifestInspector
{
    public static int CountOutfits(string path, long length, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var ids = ReadIdentities(path, false, length, null, ct);
        if (ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Count)
            throw new InvalidDataException("Duplicate CNS outfit identity.");
        return ids.Count;
    }

    internal const int MaxBytes = 1024 * 1024;

    internal static IReadOnlyList<string> ReadIdentities(string path, bool animation, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return ReadIdentities(path, animation, null, null, ct);
    }

    internal static IReadOnlyList<string> ReadIdentities(string path, bool animation,
        long? expectedLength, string? expectedSha256, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return ReadRecords(path, animation, expectedLength, expectedSha256, null, false, ct);
    }

    internal static void ReadLibrary(string path, long length,
        List<(string Id, string Title)> names, bool previewTrailingCommas, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        ReadRecords(path, false, length, null, names, previewTrailingCommas, ct);
    }

    private static List<string> ReadRecords(string path, bool animation,
        long? expectedLength, string? expectedSha256,
        List<(string Id, string Title)>? library, bool previewTrailingCommas, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ct.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(path);
        var length = stream.Length;
        if (length <= 0 || length > MaxBytes)
            throw new InvalidDataException("CNS data file exceeds the supported bounded manifest format.");
        if (expectedLength.HasValue && expectedLength.Value != length)
            throw new InvalidDataException("Captured CNS data length does not match its indexed identity.");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.Length != length)
            throw new InvalidDataException("CNS data file changed while it was being inspected.");
        if (expectedSha256 is not null && !Convert.ToHexString(SHA256.HashData(bytes))
            .Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Captured CNS data bytes do not match their indexed SHA-256.");
        var offset = (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf) ? 3 : 0;
        try
        {
            using var document = JsonDocument.Parse(bytes.AsMemory(offset), new JsonDocumentOptions { MaxDepth = 64, AllowTrailingCommas = library is not null && previewTrailingCommas });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
                throw new InvalidDataException("CNS data must contain a nonempty array of records.");
            var result = new List<string>();
            foreach (var record in root.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                if (record.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("CNS record must be an object.");
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (record.EnumerateObject().Any(property => !keys.Add(property.Name)))
                    throw new InvalidDataException("CNS record contains ambiguous duplicate property names.");
                if (animation)
                {
                    var asset = RequiredString(record, "AniFilePath");
                    var id = record.TryGetProperty("UniqueAniID", out _)
                        ? RequiredString(record, "UniqueAniID") : asset;
                    result.Add("animation:" + id);
                }
                else
                {
                    var id = RequiredString(record, "UniqueFitID");
                    if (!HasNonemptyArray(record, "OutfitPaths") && !HasNonemptyArray(record, "OutfitDatas"))
                        throw new InvalidDataException("CNS outfit has no recognized nonempty asset-reference array.");
                    result.Add("outfit:" + id);
                    if (library is not null)
                    {
                        var title = record.TryGetProperty("DisplayName", out var name) && name.ValueKind == JsonValueKind.String
                            ? name.GetString()?.Trim() : null;
                        library.Add((id, string.IsNullOrWhiteSpace(title) ? id : title));
                    }
                }
            }
            return result;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("CNS data is not supported valid JSON.", ex);
        }
    }

    private static string RequiredString(JsonElement record, string property)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (record.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String &&
            value.GetString() is { } text && !string.IsNullOrWhiteSpace(text))
            return text;
        throw new InvalidDataException("CNS record lacks required nonempty " + property + ".");
    }

    private static bool HasNonemptyArray(JsonElement record, string property)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return record.TryGetProperty(property, out var value) &&
            value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0;
    }
}

/// <summary>Read only content-addressed CNS evidence from the current game
/// store. The selected file's length and SHA-256 are verified before parsing.</summary>
public sealed class CnsCapturedContentReader(BlobStore blobs)
{
    public IReadOnlyList<string> ReadIdentities(ModFileDescriptor file)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (file.BlobSha256.Length != 64 || !file.BlobSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Captured CNS data has no valid content address.");
        SafeRecursiveTraversal.EnsureRootIsNotReparse(blobs.Root);
        var path = blobs.PathFor(file.BlobSha256);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Captured CNS evidence cannot be a redirected file.");
        return CnsManifestInspector.ReadIdentities(path,
            file.Path.EndsWith(".dekani.json", StringComparison.OrdinalIgnoreCase),
            file.Length, file.BlobSha256, CancellationToken.None);
    }
}
