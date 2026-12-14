using System.Globalization;
using MhwModManager.Core;
using MhwModManager.Storage;

namespace MhwModManager.Filesystem;

public enum UnmanagedAdoptionFaultPoint
{
    AfterPackageRootCreated,
    BeforeCopy,
    AfterCopy
}

public sealed class UnmanagedAdoptionService(ManagerDatabase db,PlannerSnapshotRepository plannerSnapshots,HashingService hashing,string modsRoot,GameProfile game,Action<UnmanagedAdoptionFaultPoint,string>? faultInjector=null)
{
    public async Task<int> CountAsync(CancellationToken ct=default)=>(await FindCandidatesAsync(ct)).Count;

    public async Task<AdoptionResult> AdoptAsync(CancellationToken ct=default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"game={game.Id}");
        var live=game.LiveModRoot;
        if(!Directory.Exists(live))return new(false,null,0,$"The configured live mod folder does not exist: {live}");
        var candidates=await FindCandidatesAsync(ct);
        if(candidates.Count==0)return new(false,null,0,$"No unmanaged files were found in {game.ManagedDescription}.");

        var stamp=DateTimeOffset.Now.ToString("yyyy-MM-dd HHmmss",CultureInfo.InvariantCulture);
        // The random run identity makes the package root invocation-owned from the
        // moment it is created. Cleanup can therefore never delete another run's work.
        var folder=Path.Combine(modsRoot,$"Imported Manual Install {stamp} {Guid.NewGuid():N}");
        var sourceRoot=game.IsMonsterHunterWorld?Path.Combine(folder,"nativePC"):Path.Combine(folder,"GameRoot",game.ModRootRelativePath);
        try
        {
            Directory.CreateDirectory(sourceRoot);
            faultInjector?.Invoke(UnmanagedAdoptionFaultPoint.AfterPackageRootCreated,folder);
            var adopted=new List<(string path,string sha256)>(candidates.Count);
            foreach(var item in candidates)
            {
                ct.ThrowIfCancellationRequested();
                faultInjector?.Invoke(UnmanagedAdoptionFaultPoint.BeforeCopy,item.File);
                var relative=ValidateLiveCandidate(live,item.File);
                var dest=Path.Combine(sourceRoot,relative);Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(item.File,dest,false);
                faultInjector?.Invoke(UnmanagedAdoptionFaultPoint.AfterCopy,item.File);
                // Revalidate topology after the copy and certify the exact bytes that
                // will become managed source material. Any concurrent replacement of
                // the source or one of its ancestors fails closed before DB publication.
                ValidateLiveCandidate(live,item.File);
                var copied=await hashing.HashFileAsync(dest,true,ct);
                if(!StringComparer.OrdinalIgnoreCase.Equals(copied.Sha256,item.Sha256))
                    throw new IOException($"Unmanaged file changed while it was being adopted: {relative}");
                adopted.Add((item.Key,item.Sha256));
            }
            await RecordAdoptionAsync(live,folder,adopted,ct);
            return new(true,folder,candidates.Count,$"Copied {candidates.Count} unmanaged live file(s) into a new tracked source package for {game.DisplayName}. The live game tree was not modified.");
        }
        catch
        {
            TryCleanupOwnedPackage(folder);
            throw;
        }
    }

    private static void TryCleanupOwnedPackage(string folder)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"folder={folder}");
        try
        {
            if(!Directory.Exists(folder))return;
            SafeRecursiveTraversal.EnsureNoReparsePoints(folder);
            Directory.Delete(folder,true);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            MasterDebugLog.Write("ADOPTION-CLEANUP",$"Failed to remove owned adoption package '{folder}'.",ex);
        }
    }

    private string ManagedKey(string file)
    {
        var rel=Path.GetRelativePath(game.LiveModRoot,file).Replace('/','\\');
        if(game.IsMonsterHunterWorld)return PathRules.Normalize("nativePC\\"+rel);
        var prefix=string.IsNullOrWhiteSpace(game.ModRootRelativePath)?"root\\":"root\\"+game.ModRootRelativePath.Trim('\\')+"\\";
        return PathRules.Normalize(prefix+rel);
    }

    private async Task<List<Candidate>> FindCandidatesAsync(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"game={game.Id}");
        var live=game.LiveModRoot;
        if(string.IsNullOrWhiteSpace(game.ModRootRelativePath)||!Directory.Exists(live))return [];
        var snapshot=await plannerSnapshots.LoadAsync(ct);
        var managed=snapshot.CurrentManifest.Keys.Select(PathRules.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var adopted=await LoadAdoptedAsync(ct);
        var files=await Task.Run(()=>FindModFiles(live,ct)
            .Select(f=>(File:f,Key:ManagedKey(f))).Where(x=>!managed.Contains(x.Key)).ToArray(),ct);
        var result=new List<Candidate>();
        foreach(var item in files)
        {
            ct.ThrowIfCancellationRequested();var current=await hashing.HashFileAsync(item.File,true,ct);
            if(adopted.TryGetValue(item.Key,out var known)&&Directory.Exists(known.SourceFolder)&&StringComparer.OrdinalIgnoreCase.Equals(current.Sha256,known.Sha256))continue;
            result.Add(new(item.File,item.Key,current.Sha256));
        }
        return result;
    }

    private IEnumerable<string> FindModFiles(string live, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!game.AdapterId.Equals("unreal-paks", StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(live.TrimEnd(Path.DirectorySeparatorChar)).Equals("Paks", StringComparison.OrdinalIgnoreCase))
            return SafeRecursiveTraversal.Snapshot(live, ct).Files;

        // The shared Paks folder also contains the shipped game. Only inspect the loader's
        // dedicated mod directories, retaining complete packages and their own companions.
        SafeRecursiveTraversal.EnsureRootIsNotReparse(live);
        var files = new List<string>();
        foreach (var directory in new[] { "~mods", "LogicMods" })
        {
            var root = Path.Combine(live, directory);
            if (!Directory.Exists(root)) continue;
            var members = SafeRecursiveTraversal.Snapshot(root, ct).Files.Where(UnrealPakLayout.IsMember);
            foreach (var package in members.GroupBy(path => Path.ChangeExtension(path, null), StringComparer.OrdinalIgnoreCase))
                if (UnrealPakLayout.Complete(package)) files.AddRange(package);
        }
        return files;
    }

    // Display-only cache, scoped to this game session. Never used to authorize a write or adoption.
    private sealed record Observation(long Length, DateTime Created, DateTime Modified, string Hash);
    private Dictionary<string,Observation> lastObservations = new(PathRules.Comparer);

    private async Task<bool> MatchesInstalledFileAsync(FileInfo file, string expected,
        Dictionary<string,Observation> current, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!lastObservations.TryGetValue(file.FullName,out var saved) ||
            saved.Length != file.Length || saved.Created != file.CreationTimeUtc || saved.Modified != file.LastWriteTimeUtc)
        {
            var digest = await hashing.HashFileAsync(file.FullName,true,ct);
            saved = new(file.Length,file.CreationTimeUtc,file.LastWriteTimeUtc,digest.Sha256);
        }
        current[file.FullName] = saved;
        return PathRules.Comparer.Equals(expected,saved.Hash);
    }

    public async Task<HashSet<string>> RepresentedInventoryPathsAsync(IReadOnlyList<LocalModLocation> inventory,
        IReadOnlyList<ModDescriptor> mods, Func<string,string> destination, CancellationToken ct, Dictionary<string,string>? titles = null)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var paths = new HashSet<string>(PathRules.Comparer);
        var byId = mods.ToDictionary(m => m.Id,StringComparer.OrdinalIgnoreCase);
        var current = new Dictionary<string,Observation>(PathRules.Comparer);
        var observed = new HashSet<string>(PathRules.Comparer);
        var changed = new HashSet<string>(PathRules.Comparer);
        foreach (var entry in inventory.Where(e => e.RegisteredProfileId == game.Id &&
            PathRules.Comparer.Equals(e.InstallationRoot,game.GameRoot)))
        {
            observed.Add(entry.Location);
            if (entry.FileEvidence == InstalledEvidenceKind.UnrealContainer)
                foreach (var extension in new[] { ".ucas",".utoc",".sig" })
                    observed.Add(Path.ChangeExtension(entry.Location,extension));
        }
        await using (var connection = await db.OpenAsync(ct))
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT d.path,d.provider_mod_id,COALESCE(NULLIF(d.expected_live_sha256,''),d.blob_sha256),b.size,d.deployed_at
                FROM deployment_manifest d LEFT JOIN blobs b ON b.sha256=COALESCE(NULLIF(d.expected_live_sha256,''),d.blob_sha256)
                WHERE d.provider_mod_id IS NOT NULL
                """;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var path = destination(reader.GetString(0));
                if (observed.Contains(path))
                {
                    var file = new FileInfo(path);
                    if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    // Avoid streaming untouched multi-GB assets on every focus change.
                    // A later creation/write or missing metadata requires a full comparison.
                    var knownSize = !reader.IsDBNull(3);
                    var unchangedLarge = file.Length > 8 * 1024 * 1024 && knownSize &&
                        DateTimeOffset.TryParse(reader.GetString(4),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var deployed) &&
                        file.LastWriteTimeUtc <= deployed.UtcDateTime && file.CreationTimeUtc <= deployed.UtcDateTime;
                    if (reader.IsDBNull(2) || (knownSize && file.Length != reader.GetInt64(3)) ||
                        (!unchangedLarge && !await MatchesInstalledFileAsync(file,reader.GetString(2),current,ct)))
                    {
                        changed.Add(path);
                        continue;
                    }
                }
                paths.Add(path);
                if (titles != null && byId.TryGetValue(reader.GetString(1),out var mod)) titles[path] = mod.DisplayName;
            }
        }
        lastObservations = current;
        var sources = mods.ToLookup(mod => Path.TrimEndingDirectorySeparator(mod.SourcePath),PathRules.Comparer);
        var adopted = await LoadAdoptedAsync(ct);
        foreach (var entry in inventory.Where(e => e.RegisteredProfileId == game.Id || e.PreviousProfileId == game.Id))
        {
            ct.ThrowIfCancellationRequested();
            var file = entry.Location;
            if (paths.Contains(file) || changed.Contains(file)) continue;
            for (var dir = Path.GetDirectoryName(file); dir != null && !PathRules.Comparer.Equals(dir,entry.InstallationRoot);
                 dir = Path.GetDirectoryName(dir))
            {
                if (!sources.Contains(dir) || PathRules.Comparer.Equals(dir,game.LiveModRoot)) continue;
                paths.Add(file);
                if (titles != null) titles[file] = string.Join(", ",sources[dir].Select(m=>m.DisplayName));
                break;
            }
            if (!paths.Contains(file) && LocalModInventory.ManagedLoaderPairOwner(entry,mods,ct) is { } owner)
            {
                paths.Add(file);
                paths.Add(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(file))!,"dsound.dll"));
                if (titles != null) titles[file] = owner;
            }
            if (paths.Contains(file) || adopted.Count == 0 || entry.RegisteredProfileId != game.Id ||
                !file.StartsWith(Path.TrimEndingDirectorySeparator(game.LiveModRoot)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) continue;
            var key = ManagedKey(file);
            if (adopted.TryGetValue(key,out var copy) && sources.Contains(copy.SourceFolder) && Directory.Exists(copy.SourceFolder) &&
                StringComparer.OrdinalIgnoreCase.Equals(copy.Sha256,(await hashing.HashFileAsync(file,true,ct)).Sha256))
            {
                paths.Add(file);
                if (titles != null) titles[file] = string.Join(", ",sources[copy.SourceFolder].Select(m=>m.DisplayName));
            }
        }
        return paths;
    }

    private async Task<Dictionary<string,AdoptedRecord>> LoadAdoptedAsync(CancellationToken ct)
    {
        var result=new Dictionary<string,AdoptedRecord>(StringComparer.OrdinalIgnoreCase);
        await using var c=await db.OpenAsync(ct);await using var cmd=c.CreateCommand();cmd.CommandText="SELECT path,sha256,source_folder FROM adopted_live_files";
        await using var r=await cmd.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))result[r.GetString(0)]=new(r.GetString(1),r.GetString(2));return result;
    }

    private async Task RecordAdoptionAsync(string live,string folder,List<(string path,string sha256)> adopted,CancellationToken ct)
    {
        var id=Guid.NewGuid().ToString("N");var now=DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture);
        await using var c=await db.OpenAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);
        await using(var run=c.CreateCommand()){run.Transaction=(Microsoft.Data.Sqlite.SqliteTransaction)tx;run.CommandText="INSERT INTO adoption_runs(id,created_mod_id,source_root,file_count,created_at,status) VALUES($i,NULL,$r,$c,$t,'Copied')";run.Parameters.AddWithValue("$i",id);run.Parameters.AddWithValue("$r",live);run.Parameters.AddWithValue("$c",adopted.Count);run.Parameters.AddWithValue("$t",now);await run.ExecuteNonQueryAsync(ct);}
        await using(var insert=c.CreateCommand())
        {
            insert.Transaction=(Microsoft.Data.Sqlite.SqliteTransaction)tx;insert.CommandText="INSERT INTO adopted_live_files(path,sha256,source_folder,adopted_at) VALUES($p,$s,$f,$t) ON CONFLICT(path) DO UPDATE SET sha256=excluded.sha256,source_folder=excluded.source_folder,adopted_at=excluded.adopted_at";
            var pp=insert.Parameters.Add("$p",Microsoft.Data.Sqlite.SqliteType.Text);var ps=insert.Parameters.Add("$s",Microsoft.Data.Sqlite.SqliteType.Text);var pf=insert.Parameters.Add("$f",Microsoft.Data.Sqlite.SqliteType.Text);var pt=insert.Parameters.Add("$t",Microsoft.Data.Sqlite.SqliteType.Text);
            foreach(var item in adopted){pp.Value=item.path;ps.Value=item.sha256;pf.Value=folder;pt.Value=now;await insert.ExecuteNonQueryAsync(ct);}
        }
        await tx.CommitAsync(ct);
    }

    private static string ValidateLiveCandidate(string liveRoot,string candidate)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"candidate={candidate}");
        var root=Path.GetFullPath(liveRoot).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        var file=Path.GetFullPath(candidate);
        var relative=Path.GetRelativePath(root,file);
        if(relative=="."||Path.IsPathRooted(relative)||relative==".."||relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal)||relative.StartsWith(".."+Path.AltDirectorySeparatorChar,StringComparison.Ordinal))
            throw new IOException($"Unmanaged adoption source escaped the configured live mod root: {candidate}");

        var current=root;
        if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
            throw new IOException($"Unmanaged adoption refuses a reparse-point live root: {current}");
        var parts=relative.Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.RemoveEmptyEntries);
        foreach(var part in parts)
        {
            current=Path.Combine(current,part);
            if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                throw new IOException($"Unmanaged adoption refuses reparse-point source paths: {current}");
        }
        if(!File.Exists(file))
            throw new IOException($"Unmanaged adoption source disappeared before copy: {file}");
        return relative;
    }

    private sealed record Candidate(string File,string Key,string Sha256);
    private sealed record AdoptedRecord(string Sha256,string SourceFolder);
    public sealed record AdoptionResult(bool Created,string? SourceFolder,int FileCount,string Message);
}
