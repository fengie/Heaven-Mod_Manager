namespace MhwModManager.IntegrationTests;

/// <summary>Inert, indexed containers for positive automatic-install acceptance.</summary>
internal static class UnrealPackageFixtures
{
    internal static byte[] Pak(string asset, byte[] payload) =>
        UnrealPakAssetCompatibilityTests.WritePak("Quartz/Content/", asset + ".uasset", payload);

    internal static byte[] NestedMember(int package, int member) => member switch
    {
        0 => Pak($"Acceptance/Nested{package}", [(byte)(package + 1), 1, 37]),
        1 => UnrealIoStoreCompatibilityTests.WriteTable((byte)package, 37),
        _ => [(byte)(package + 1), (byte)(member + 1), 37]
    };
}
