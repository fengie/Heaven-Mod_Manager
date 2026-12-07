using System.Text.Json;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

/// <summary>Bounded inspection of exact captured CNS data bytes. This establishes
/// supported record identities, not asset existence, DLC ownership or loader startup.</summary>
internal static class CnsManifestInspector
{
    internal const int MaxBytes = 1024 * 1024;

    internal static IReadOnlyList<string> ReadIdentities(string path, bool animation, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ct.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(path);
        var length = stream.Length;
        if (length <= 0 || length > MaxBytes)
            throw new InvalidDataException("CNS data file exceeds the supported bounded manifest format.");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.Length != length)
            throw new InvalidDataException("CNS data file changed while it was being inspected.");
        var offset = (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf) ? 3 : 0;
        try
        {
            using var document = JsonDocument.Parse(bytes.AsMemory(offset), new JsonDocumentOptions { MaxDepth = 64 });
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
