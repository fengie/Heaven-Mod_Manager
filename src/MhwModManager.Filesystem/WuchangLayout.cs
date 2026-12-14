using MhwModManager.Core;

namespace MhwModManager.Filesystem;

public static class WuchangLayout
{
    private const string Runtime=@"Project_Plague\Binaries\Win64";
    private const string Mount="Project_Plague/Content/";
    public static bool IsMaterialPatch(ModDescriptor member)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!member.HasAuthoredMainEvidence || member.AuthoredPartLabel is null) return false;
        var file = Path.GetFileName(member.SourcePath);
        return file.Length == 14 && file[0] is 'X' or 'Z' or 'x' or 'z' &&
            file.AsSpan(1).StartsWith("cloth", StringComparison.OrdinalIgnoreCase) &&
            char.IsAsciiDigit(file[6]) && char.IsAsciiDigit(file[7]) &&
            file.EndsWith("_p.pak", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool Matches(GameProfile? game)
    {
        using var trace=MasterDebugLog.BeginMethod();
        return game is { Id:"wuchang-fallen-feathers", AdapterId:"unreal-paks" } &&
            PathRules.Comparer.Equals(game.ModRootRelativePath.Replace('/','\\'),@"Project_Plague\Content\Paks") &&
            PathRules.Comparer.Equals(game.ExecutableRelativePath.Replace('/','\\'),Runtime+@"\Project_Plague-Win64-Shipping.exe");
    }

    internal static string[]? Loader(string folder,GameProfile? game,CancellationToken ct)
    {
        using var trace=MasterDebugLog.BeginMethod();
        if(!Matches(game))return null;
        string[] pair=[Runtime+@"\dsound.dll",Runtime+@"\bitfix\sig.lua"];
        if(!pair.Any(path=>File.Exists(Path.Combine(folder,path))))return null;
        var contents=SafeRecursiveTraversal.Snapshot(folder,32,ct);
        var files=contents.Files.Select(path=>Path.GetRelativePath(folder,path)).Where(path=>
            !PathRules.Comparer.Equals(path,"LICENSE.txt") && !PathRules.Comparer.Equals(path,"mod-intake.json") &&
            !ManagedCollectionNotes.IsNote(path)).ToArray();
        if(files.Length!=2 || !files.ToHashSet(PathRules.Comparer).SetEquals(pair) ||
            files.Any(path=>new FileInfo(Path.Combine(folder,path)).Length==0))
            throw new InvalidDataException("WUCHANG Mod Enabler needs both dsound.dll and bitfix/sig.lua in the game's Win64 layout. Separate other payloads first.");
        var current=game!.GameRoot;
        foreach(var segment in Runtime.Split('\\'))
        {
            current=Path.Combine(current,segment);
            SafeRecursiveTraversal.EnsureRootIsNotReparse(current);
        }
        if(!File.Exists(game.ExecutablePath))
            throw new InvalidDataException("Verify the WUCHANG Steam installation before deploying its loader.");
        return pair;
    }

    internal static AuthoredPart[]? Clothing(string root,GameProfile? game,CancellationToken ct)
    {
        using var trace=MasterDebugLog.BeginMethod();
        if(!Matches(game))return null;
        var mains=Directory.EnumerateFiles(root,"cloth*_p.pak").Take(2).ToArray();
        if(mains.Length!=1)return null;
        var name=Path.GetFileName(mains[0]);
        if(name.Length!=13 || !char.IsAsciiDigit(name[5]) || !char.IsAsciiDigit(name[6]))return null;
        var direct=Directory.EnumerateFileSystemEntries(root).Take(6).ToArray();
        if(direct.Length>4 || direct.Any(p=>(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0))return null;
        var extras=direct.Where(p=>!PathRules.Comparer.Equals(p,mains[0]) &&
            !PathRules.Comparer.Equals(Path.GetFileName(p),"mod-intake.json")).ToArray();
        var patch=extras.SingleOrDefault(p=>PathRules.Comparer.Equals(Path.GetFileName(p),"Z"+name));
        if(patch is null || !File.Exists(patch) || extras.Length>2)return null;
        var parts=new List<AuthoredPart>{new("Main",root,"Main",null,[name])};
        var originals=Targets(mains[0]);
        if(originals is null || originals.Count<3 ||
            originals.Any(t=>!t.StartsWith(Mount,StringComparison.OrdinalIgnoreCase)))return null;
        var used=new HashSet<string>(PathRules.Comparer);
        if(!AddPatch(patch,root))return null;
        foreach(var dir in extras.Where(p=>p!=patch))
        {
            if(!Directory.Exists(dir) || !Path.GetFileName(dir).EndsWith(" addon",StringComparison.OrdinalIgnoreCase))return null;
            var members=Directory.EnumerateFileSystemEntries(dir).Take(2).ToArray();
            if(members.Length!=1 || !PathRules.Comparer.Equals(Path.GetFileName(members[0]),"X"+name) ||
                (File.GetAttributes(members[0])&FileAttributes.ReparsePoint)!=0 || !AddPatch(members[0],dir))return null;
        }
        return parts.ToArray();

        HashSet<string>? Targets(string path)
        {
            using var trace=MasterDebugLog.BeginMethod();
            using var stream=File.OpenRead(path);
            return UnrealPakAssetReader.ReadTargetNames(stream,ct);
        }

        bool AddPatch(string path,string directory)
        {
            using var trace=MasterDebugLog.BeginMethod();
            if(!File.Exists(path) || Targets(path) is not {Count:4} targets ||
                !targets.Remove(Mount+"label_2.uasset") || !targets.Remove(Mount+"label_2.uexp"))return false;
            var material=targets.FirstOrDefault(t=>t.EndsWith(".uasset",StringComparison.OrdinalIgnoreCase));
            if(material is null || !targets.Contains(Path.ChangeExtension(material,".uexp")) ||
                !material.StartsWith(Mount+"Assets/Character/",StringComparison.OrdinalIgnoreCase) ||
                !material.Contains("/cloth/"+name[..7]+"/Mat/",StringComparison.OrdinalIgnoreCase) ||
                !targets.IsSubsetOf(originals) || !used.Add(material))return false;
            parts.Add(new(Path.GetFileNameWithoutExtension(material),directory,"Optional",null,[Path.GetFileName(path)]));
            return true;
        }
    }
}
