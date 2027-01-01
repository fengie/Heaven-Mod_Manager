using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

// Read only the bounded, plain v2 directory. The directory is evidence for
// membership, never a source of filesystem paths or an activation request.
internal static class CnsAssetIndex
{
    internal static bool IsNonCns(string stem)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return stem.Split('_', '-').Contains("NONCNS", PathRules.Comparer);
    }

    internal static string[][]? Resolve(string[][] sets, List<(string Path,string Json)> records,
        StringBuilder identity, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var owners = new Dictionary<string,int>(PathRules.Comparer);
        var excluded = new HashSet<int>();
        var used = new HashSet<int>();
        var remaining = 4 * UnrealIoStoreExportReader.MaximumTocBytes;
        for (var i = 0; i < sets.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var toc = sets[i].Single(p => p.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
            if (IsNonCns(Path.GetFileNameWithoutExtension(toc)))
                excluded.Add(i);
            using var file = File.OpenRead(toc);
            if (file.Length is < 144 or > UnrealIoStoreExportReader.MaximumTocBytes) return null;
            remaining -= (int)file.Length;
            if (remaining < 0) return null;
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            identity.Append('\0').Append(Convert.ToHexString(SHA256.HashData(bytes)));
            var paths = DirectoryPaths(bytes);
            if (paths is null) return null;
            foreach (var path in paths)
                if (!owners.TryAdd(path, i)) owners[path] = -1;
        }
        var result = new List<string[]>();
        foreach (var record in records)
        {
            ct.ThrowIfCancellationRequested();
            using var document = JsonDocument.Parse(record.Json);
            var selected = new HashSet<int>();
            var primary = false;
            foreach (var prop in document.RootElement.EnumerateObject())
            {
                if (prop.Name is not ("OutfitPaths" or "OutfitDatas" or "UserConfigs" or "AnimationBP" or "OutfitImage")) continue;
                foreach (var path in References(prop.Value))
                {
                    if (!owners.TryGetValue(path, out var owner)) continue; // May be a base-game asset.
                    if (owner < 0 || excluded.Contains(owner)) return null;
                    if (prop.Name != "OutfitImage") primary = true;
                    selected.Add(owner);
                }
            }
            if (!primary) return null;
            used.UnionWith(selected);
            result.Add(selected.Order().SelectMany(index => sets[index]).ToArray());
        }
        return used.Count + excluded.Count == sets.Length ? result.ToArray() : null;
    }

    private static IEnumerable<string> References(JsonElement element)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
                foreach (var path in References(child)) yield return path;
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var pair in element.EnumerateObject())
                foreach (var path in References(pair.Value)) yield return path;
        }
        else if (element.ValueKind == JsonValueKind.String &&
                 element.GetString() is { } value && value.StartsWith("/Game/",StringComparison.OrdinalIgnoreCase))
        {
            var dot = value.IndexOf('.');
            yield return dot < 0 ? value : value[..dot];
        }
    }

    private static HashSet<string>? DirectoryPaths(byte[] bytes)
    {
        using var trace = MasterDebugLog.BeginMethod();
        using var input = new MemoryStream(bytes,false);
        if (UnrealIoStoreExportReader.Read(input) is null || (bytes[80] & 8) == 0) return null;
        var count = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24));
        var length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(48));
        if (length <= 0 || length > bytes.Length - 144 - 33 * count) return null;
        using var table = new MemoryStream(bytes,bytes.Length - 33 * count - length,length,false);
        using var reader = new BinaryReader(table);
        try
        {
            var mount = Text(reader);
            if (!mount.StartsWith("../../../",StringComparison.Ordinal) || !mount.EndsWith('/')) return null;
            var directories = new (int Name,int Child,int Next,int File)[Size(reader)];
            for (var i=0; i<directories.Length; i++)
                directories[i]=(reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32());
            var files = new (int Name,int Next,int Chunk)[Size(reader)];
            for (var i=0; i<files.Length; i++)
                files[i]=(reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32());
            var names = new string[Size(reader)];
            for (var i=0; i<names.Length; i++)
            {
                names[i]=Text(reader);
                if (!Component(names[i])) return null;
            }
            if (table.Position != table.Length || directories[0].Name != -1 || directories[0].Next != -1) return null;
            var seen = new HashSet<int>();
            var visited = new HashSet<int>();
            var chunks = new HashSet<int>();
            var paths = new HashSet<string>(PathRules.Comparer);
            var stack = new Stack<(int Index,string Parent)>();
            stack.Push((0,mount[9..]));
            while (stack.TryPop(out var node))
            {
                if (node.Index < 0 || node.Index >= directories.Length || !seen.Add(node.Index)) return null;
                var dir=directories[node.Index];
                if ((node.Index != 0 && dir.Name < 0) || dir.Name >= names.Length) return null;
                var prefix = node.Index==0 ? node.Parent : node.Parent + names[dir.Name] + "/";
                if (prefix.Length > 1024) return null;
                if (dir.Child != -1) stack.Push((dir.Child,prefix));
                if (dir.Next != -1) stack.Push((dir.Next,node.Parent));
                for (var i=dir.File; i!=-1; i=files[i].Next)
                {
                    if (i < 0 || i >= files.Length || !visited.Add(i)) return null;
                    var entry=files[i];
                    if (entry.Name < 0 || entry.Name >= names.Length || entry.Chunk < 0 || entry.Chunk >= count || !chunks.Add(entry.Chunk)) return null;
                    var name=names[entry.Name];
                    if (!name.EndsWith(".uasset",StringComparison.OrdinalIgnoreCase)) continue;
                    if (bytes[144+12*entry.Chunk+11]!=2) return null;
                    var segments=prefix.Split('/');
                    if (segments.Length<3 || !segments[1].Equals("Content",StringComparison.OrdinalIgnoreCase) ||
                        !segments[..^1].All(Component)) return null;
                    if (!paths.Add("/Game/" + prefix[(segments[0].Length+9)..] + name[..^7])) return null;
                }
            }
            return seen.Count==directories.Length && visited.Count==files.Length && paths.Count>0 ? paths : null;
        }
        catch (Exception error) when (error is EndOfStreamException or InvalidDataException or DecoderFallbackException)
        {
            return null;
        }
    }

    private static bool Component(string name)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return name.Length>0 && name is not ("." or "..") &&
            name.IndexOfAny(['/', '\\', '\0', ':']) < 0;
    }

    private static int Size(BinaryReader reader)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var value=reader.ReadInt32();
        return value is >0 and <=8192 ? value : throw new InvalidDataException();
    }

    private static string Text(BinaryReader reader)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var size=reader.ReadInt32();
        if (size is <2 or >1024) throw new InvalidDataException();
        var bytes=reader.ReadBytes(size);
        if (bytes.Length!=size || bytes[^1]!=0) throw new InvalidDataException();
        return new UTF8Encoding(false,true).GetString(bytes,0,size-1);
    }
}
