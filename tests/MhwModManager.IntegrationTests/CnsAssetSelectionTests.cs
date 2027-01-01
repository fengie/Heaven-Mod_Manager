using System.Text;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class CnsAssetSelectionTests
{
    private static void Set(string folder, string stem, params string[] assets)
    {
        foreach (var ext in new[] {".ucas",".pak"})
            File.WriteAllBytes(Path.Combine(folder,stem+ext), [1]);
        using var data = new MemoryStream();
        using var index = new BinaryWriter(data,Encoding.UTF8,true);
        void Text(string value)
        {
            index.Write(value.Length+1);
            index.Write(Encoding.ASCII.GetBytes(value));
            index.Write((byte)0);
        }
        Text("../../../SB/Content/");
        index.Write(1);
        foreach (var i in new[] {-1,-1,-1,0}) index.Write(i);
        index.Write(assets.Length);
        for (var i=0;i<assets.Length;i++)
        {
            index.Write(i);
            index.Write(i+1==assets.Length ? -1 : i+1);
            index.Write(i);
        }
        index.Write(assets.Length);
        foreach(var name in assets) Text(name+".uasset");
        using var w=new BinaryWriter(File.Create(Path.Combine(folder,stem+".utoc")));
        w.Write("-==--==--==--==-"u8);
        w.Write(2);w.Write(144);w.Write(assets.Length);w.Write(0);w.Write(12);
        w.Write(0);w.Write(0);w.Write(65536);w.Write((int)data.Length);
        w.Write(new byte[28]);w.Write(8);w.Write(new byte[60]);
        foreach (var name in assets)
        {
            w.Write(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name)),0,11);
            w.Write((byte)2);
        }
        w.Write(new byte[10*assets.Length]);
        w.Write(data.ToArray());
        foreach (var name in assets)
        {
            w.Write(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name)));
            w.Write((byte)0);
        }
    }

    [Fact]
    public void ManyRecordsUseOnlyTheirReferencedSetsAndRevalidateOwnership()
    {
        var ct=TestContext.Current.CancellationToken;
        var home=Directory.CreateTempSubdirectory();
        try
        {
            Set(home.FullName,"Pack01","A","B");
            Set(home.FullName,"Pack02","C");
            var json=Path.Combine(home.FullName,"choices.dekcns.json");
            File.WriteAllText(json,"""
                [{"UniqueFitID":"first","OutfitPaths":["/Game/A.A"]},
                 {"UniqueFitID":"second","OutfitPaths":["/Game/B.B"]},
                 {"UniqueFitID":"third","OutfitPaths":["/Game/C.C"],"AnimationBP":"/Game/A.A"}]
                """);
            var leaf=Assert.IsType<CnsLeafPackage>(CnsLeafPackage.Inspect(home.FullName,ct));
            Assert.Equal([3,3,6],leaf.Selections.Select(s=>s.Containers.Length));
            Assert.Equal(leaf.Selections[0].Containers,leaf.Selections[1].Containers);
            Assert.All(leaf.Selections[0].Containers,p=>Assert.StartsWith("Pack01.",Path.GetFileName(p)));
            Set(home.FullName,"Pack01","B","A");
            Assert.NotEqual(leaf.Id,CnsLeafPackage.Inspect(home.FullName,ct)?.Id);
            Set(home.FullName,"Pack02","A","C");
            Assert.Null(CnsLeafPackage.Inspect(home.FullName,ct));
            Set(home.FullName,"Pack02","Other");
            Assert.Null(CnsLeafPackage.Inspect(home.FullName,ct));
            File.WriteAllBytes(Path.Combine(home.FullName,"Pack02.utoc"),[1]);
            Assert.Null(CnsLeafPackage.Inspect(home.FullName,ct));
        }
        finally {home.Delete(true);}
    }

    [Fact]
    public void ExcludesExplicitNonCnsAlternativeButHoldsUnexplainedCompanion()
    {
        var home=Directory.CreateTempSubdirectory();
        var ct=TestContext.Current.CancellationToken;
        try
        {
            Set(home.FullName,"Base_P","Body");
            Set(home.FullName,"Addon_For_NONCNS_P","Other");
            File.WriteAllText(Path.Combine(home.FullName,"README - Installation.txt"),"notes");
            File.WriteAllText(Path.Combine(home.FullName,"Choice.dekcns.json"),
                """[{"UniqueFitID":"one","OutfitPaths":["/Game/Body.Body"]}]""");
            var leaf=Assert.IsType<CnsLeafPackage>(CnsLeafPackage.Inspect(home.FullName,ct));
            var part=Assert.Single(leaf.Selections);
            Assert.Equal(3,part.Containers.Length);
            Assert.All(part.Containers,p=>Assert.StartsWith("Base_P.",Path.GetFileName(p)));
            Set(home.FullName,"Other_P","Unknown");
            Assert.Null(CnsLeafPackage.Inspect(home.FullName,ct));
        }
        finally {home.Delete(true);}
    }

    [Fact]
    public void LargeFolderDiscoversEachDefinitionWithoutBorrowingFromSiblings()
    {
        var home = Directory.CreateTempSubdirectory();
        var ct = TestContext.Current.CancellationToken;
        try
        {
            var folder = home.CreateSubdirectory("Collection/Pack").FullName;
            for (var i = 0; i < 3; i++) Set(folder, $"Pack{i}", $"Mesh{i}");
            for (var i = 0; i < 7; i++)
                File.WriteAllText(Path.Combine(folder, $"part{i}.dekcns.json"),
                    $$"""[{"UniqueFitID":"id{{i}}","OutfitPaths":["/Game/Mesh{{i%3}}"]}]""");
            var leaves = CnsLeafPackage.Discover([home.FullName], new() {home.FullName}, ct);
            var choices = Assert.Single(leaves).Selections;
            Assert.Equal(7, choices.Length);
            for (var i = 0; i < choices.Length; i++)
            {
                Assert.Equal(3, choices[i].Containers.Length);
                Assert.All(choices[i].Containers, file => Assert.StartsWith($"Pack{i%3}.", Path.GetFileName(file)));
            }
            File.Delete(Path.Combine(folder, "Pack1.pak"));
            Assert.Empty(CnsLeafPackage.Discover([home.FullName], new() {home.FullName}, ct));
        }
        finally { home.Delete(true); }
    }

    [Fact]
    public void PreservesNestedLegacyMountAndRejectsNonCnsOnlyAndUnknownSidecars()
    {
        var home = Directory.CreateTempSubdirectory();
        var ct = TestContext.Current.CancellationToken;
        try
        {
            const string mount = "SB/Content/Paks/~mods/CustomNanosuitSystem/";
            var folder = home.CreateSubdirectory("wrapper/" + mount).FullName;
            File.WriteAllText(Path.Combine(folder,"choice.dekcns.json"),
                """[{"UniqueFitID":"one","OutfitPaths":["/Game/Body.Body"]}]""");
            Set(folder,"Addon_NONCNS_P","Other");
            Assert.Null(CnsLeafPackage.Inspect(folder,ct));
            Set(folder,"Base_P","Body");
            Assert.Equal(mount,CnsLeafPackage.Inspect(folder,ct)?.Mount);
            File.WriteAllText(Path.Combine(folder,"requirements.txt"),"needs another package");
            Assert.Null(CnsLeafPackage.Inspect(folder,ct));
        }
        finally { home.Delete(true); }
    }
}
