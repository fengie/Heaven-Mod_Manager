using System.Buffers.Binary;
using System.Text;
using MhwModManager.Mhw;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class MhwMaterialTextureReferencesTests
{
    private const int TextureStart = 40;
    private const int MaterialStart = TextureStart + 2 * 272;
    private const int BindingStart = MaterialStart + 56;

    [Theory]
    [InlineData(11u)]
    [InlineData(12u)]
    public void Reports_bound_texture_paths_only(uint version)
    {
        var content = Material(version, @"pl\Shared\Body", "pl/shared/unused");
        Assert.Equal(["pl/Shared/Body.tex"], MhwMaterialTextureReferences.Read(content));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData(@"pl\..\outside")]
    [InlineData(@"C:\fake\texture")]
    public void Refuses_unsafe_bound_paths(string path)
    {
        var content = Material(12, path, "pl/shared/unused");
        Assert.Throws<InvalidDataException>(() => MhwMaterialTextureReferences.Read(content));
    }

    [Theory]
    [InlineData(4, 13u)]
    [InlineData(20, uint.MaxValue)]
    [InlineData(24, uint.MaxValue)]
    [InlineData(MaterialStart + 48, TextureStart)]
    [InlineData(BindingStart + 8, 3u)]
    public void Refuses_unsupported_and_out_of_bounds_material_records(int offset, uint corruptValue)
    {
        var content = Material(12, "pl/shared/body", "pl/shared/unused");
        Write(content, offset, corruptValue);
        Assert.Throws<InvalidDataException>(() => MhwMaterialTextureReferences.Read(content));
    }

    private static byte[] Material(uint version, string activePath, string unusedPath)
    {
        var bytes = new byte[BindingStart + 32];
        Write(bytes, 0, 0x004c524d);
        Write(bytes, 4, version);
        Write(bytes, 16, 1);
        Write(bytes, 20, 2);
        Write(bytes, 24, TextureStart);
        Write(bytes, 32, MaterialStart);
        Encoding.UTF8.GetBytes(activePath, bytes.AsSpan(TextureStart + 16, 256));
        Encoding.UTF8.GetBytes(unusedPath, bytes.AsSpan(TextureStart + 272 + 16, 256));
        bytes[MaterialStart + 22] = 4;
        Write(bytes, MaterialStart + 48, BindingStart);
        bytes[BindingStart] = 2;
        Write(bytes, BindingStart + 8, 1);
        bytes[BindingStart + 16] = 1;
        Write(bytes, BindingStart + 24, 2);
        return bytes;
    }

    private static void Write(byte[] bytes, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset, 4), value);
}
