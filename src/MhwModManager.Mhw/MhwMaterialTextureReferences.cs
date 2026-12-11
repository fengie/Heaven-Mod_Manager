using System.Buffers.Binary;
using System.Text;
using MhwModManager.Core;

namespace MhwModManager.Mhw;

/// <summary>Reads the texture paths named by MHW material resource bindings.</summary>
public static class MhwMaterialTextureReferences
{
    public const int MaximumFileBytes = 1024 * 1024;
    private const int HeaderBytes = 40;
    private const int TextureBytes = 272;
    private const int MaterialBytes = 56;
    private const int BindingBytes = 16;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // World and Iceborne MRL3 table layout. See Material-Editing's
    // MaterialMrl3.py and the MHW modding wiki's MRL3 reference-list guide.
    public static IReadOnlyList<string> Read(ReadOnlySpan<byte> content)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (content.Length is < HeaderBytes or > MaximumFileBytes ||
            BinaryPrimitives.ReadUInt32LittleEndian(content) != 0x004c524d ||
            BinaryPrimitives.ReadUInt32LittleEndian(content[4..]) is not (11 or 12))
            throw new InvalidDataException("Unsupported or incomplete MHW material header.");

        var materialCount = BinaryPrimitives.ReadUInt32LittleEndian(content[16..]);
        var textureCount = BinaryPrimitives.ReadUInt32LittleEndian(content[20..]);
        var textures = BinaryPrimitives.ReadUInt64LittleEndian(content[24..]);
        var materials = BinaryPrimitives.ReadUInt64LittleEndian(content[32..]);
        var length = (ulong)content.Length;
        if (textures < HeaderBytes || textures > materials || materials > length ||
            textureCount * (ulong)TextureBytes > materials - textures ||
            materialCount * (ulong)MaterialBytes > length - materials)
            throw new InvalidDataException("MHW material tables are outside the file.");

        var materialEnd = materials + materialCount * (ulong)MaterialBytes;
        var referencedSlots = new HashSet<uint>();
        for (var i = 0; i < materialCount; i++)
        {
            var material = content.Slice((int)materials + i * MaterialBytes, MaterialBytes);
            var bindingStart = (ulong)BinaryPrimitives.ReadUInt32LittleEndian(material[48..]);
            var bindingLength = material[22] * 8;
            if (bindingLength == 0) continue;
            if (bindingLength % BindingBytes != 0 || bindingStart < materialEnd ||
                bindingStart > length || (ulong)bindingLength > length - bindingStart)
                throw new InvalidDataException("MHW material bindings are outside the file.");
            for (var offset = 0; offset < bindingLength; offset += BindingBytes)
            {
                var binding = content.Slice((int)bindingStart + offset, BindingBytes);
                if ((binding[0] & 15) != 2) continue;
                var slot = BinaryPrimitives.ReadUInt32LittleEndian(binding[8..]);
                if (slot > textureCount)
                    throw new InvalidDataException("MHW material binding selects an invalid texture slot.");
                if (slot != 0)
                    referencedSlots.Add(slot);
            }
        }

        var paths = new HashSet<string>(PathRules.Comparer);
        foreach (var slot in referencedSlots)
        {
            var pathField = content.Slice((int)textures + (int)(slot - 1) * TextureBytes + 16, 256);
            var end = pathField.IndexOf((byte)0);
            if (end == 0) throw new InvalidDataException("MHW material refers to an empty texture path.");
            if (end < 0) end = pathField.Length;
            string path;
            try
            {
                path = StrictUtf8.GetString(pathField[..end]).Replace('\\', '/');
            }
            catch (DecoderFallbackException ex)
            {
                throw new InvalidDataException("MHW material texture path is not valid UTF-8.", ex);
            }
            if (!PathRules.IsSafeArchiveRelativePath(path) ||
                path.Split('/').Any(string.IsNullOrEmpty))
                throw new InvalidDataException("MHW material refers to an unsafe texture path.");
            paths.Add(path.EndsWith(".tex", StringComparison.OrdinalIgnoreCase) ? path : path + ".tex");
        }
        return paths.Order(PathRules.Comparer).ToArray();
    }
}
