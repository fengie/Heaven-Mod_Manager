using MhwModManager.Core;
using MhwModManager.Filesystem;

namespace MhwModManager.Automation;

public sealed partial class DependencyDoctorService
{
    // Suggestions only. The ordinary capture and final effective-plan checks remain mandatory.
    public async Task<string[]> FindPrerequisitesAsync(
        IReadOnlyCollection<string> requested, IReadOnlyCollection<string> enabled, CancellationToken ct)
    {
        using var trace=MasterDebugLog.BeginMethod();
        var mods=(await db.GetModsAsync(ct)).Where(m=>!m.IsSuperseded).ToArray();
        var byId=mods.ToDictionary(m=>m.Id,PathRules.Comparer);
        var files=(await db.GetModFilesAsync(ct)).ToLookup(f=>f.ModId,PathRules.Comparer);
        var selected=enabled.ToHashSet(PathRules.Comparer);
        var queue=new Queue<string>(requested.Where(selected.Contains));
        var seen=new HashSet<string>(PathRules.Comparer);
        var additions=new List<string>();

        void IncludeUnique(IEnumerable<ModDescriptor> candidates)
        {
            using var includeTrace=MasterDebugLog.BeginMethod();
            var matches=candidates.Take(2).ToArray();
            if(matches.Length!=1)return;
            var m=matches[0];
            if(selected.Contains(m.Id)||m.Enabled||m.ChoiceGroup is not null||
               m.RequiresLayoutReview||m.NeedsRevalidation||
               (!File.Exists(m.SourcePath)&&!Directory.Exists(m.SourcePath)))return;
            selected.Add(m.Id);
            additions.Add(m.Id);
            queue.Enqueue(m.Id);
        }

        var providers=files.SelectMany(group=>group).ToLookup(f=>f.Path,f=>f.ModId,PathRules.Comparer);
        bool Live(string path)
        {
            using var pathTrace=MasterDebugLog.BeginMethod();
            return File.Exists(ModRequirementReader.LivePath(gameRoot,path));
        }
        static bool IsPakSource(string source)
        {
            using var sourceTrace=MasterDebugLog.BeginMethod();
            if(File.Exists(source))return source.EndsWith(".pak",StringComparison.OrdinalIgnoreCase);
            if(!Directory.Exists(source)||(File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0)return false;
            return Directory.EnumerateFiles(source,"*.pak",SearchOption.TopDirectoryOnly).Any();
        }

        bool checkedWuchang=false;
        while(queue.TryDequeue(out var id))
        {
            ct.ThrowIfCancellationRequested();
            if(!seen.Add(id)||!byId.TryGetValue(id,out var mod)||mod.RequiresLayoutReview||mod.NeedsRevalidation)continue;
            var indexed=files[id].ToArray();
            var spec=await ModRequirementReader.ReadAsync(mod,indexed,game is null||game.IsMonsterHunterWorld,ct);
            if(spec.Errors.Count!=0)continue;
            foreach(var req in spec.ModRequirements.Where(r=>r.Required))
                IncludeUnique(mods.Where(m=>ModRequirementReader.MatchesToken(m,req.Token)&&
                    ModRequirementReader.VersionSatisfies(m,req,out _)));
            foreach(var path in spec.RequiredPaths.Concat(spec.RequiredTexturePaths))
                if(!Live(path))IncludeUnique(mods.Where(m=>providers[path].Contains(m.Id,PathRules.Comparer)));
            if(spec.RequiresNativeLoader&&!Live(LoaderProxyPath)&&!Live(LoaderCorePath))
                IncludeUnique(mods.Where(m=>providers[LoaderProxyPath].Contains(m.Id,PathRules.Comparer)&&providers[LoaderCorePath].Contains(m.Id,PathRules.Comparer)));
            if(!checkedWuchang&&game is not null&&WuchangLayout.Matches(game)&&
                (indexed.Any(f=>f.Path.EndsWith(".pak",StringComparison.OrdinalIgnoreCase))||
                 indexed.Length==0&&IsPakSource(mod.SourcePath)))
            {
                checkedWuchang=true;
                var hasProxy=Live(@"root\Project_Plague\Binaries\Win64\dsound.dll");
                var hasScript=Live(@"root\Project_Plague\Binaries\Win64\bitfix\sig.lua");
                if(hasProxy!=hasScript)
                    throw new InvalidDataException("WUCHANG Mod Enabler is incomplete. Review dsound.dll and bitfix/sig.lua in Win64 before applying mods.");
                if(!hasProxy)
                    IncludeUnique(mods.Where(m=>Directory.Exists(m.SourcePath)&&
                        WuchangLayout.Loader(m.SourcePath,game,ct) is not null));
            }
        }
        return additions.ToArray();
    }
}
