using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

public sealed partial class GameProfileRegistry
{
    private readonly string stateRoot;
    private readonly string registryPath;
    private readonly string activePath;
    private readonly Func<IReadOnlyList<GameDiscoveryCandidate>>? discoveryOverride;
    private readonly bool registeredInventoryOnly;
    private readonly object mutationGate=new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web){WriteIndented=true};

    public GameProfileRegistry(string stateRoot):this(stateRoot,null)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod();
    }

    internal GameProfileRegistry(string stateRoot,Func<IReadOnlyList<GameDiscoveryCandidate>>? discoveryOverride,bool registeredInventoryOnly=false)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod();
        this.stateRoot=Path.GetFullPath(stateRoot);
        registryPath=Path.Combine(this.stateRoot,"games.json");
        activePath=Path.Combine(this.stateRoot,"active-game.txt");
        this.discoveryOverride=discoveryOverride;
        this.registeredInventoryOnly=registeredInventoryOnly;
    }

    public string RegistryPath=>registryPath;

    public IReadOnlyList<GameProfile> Load()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        try
        {
            if(!File.Exists(registryPath))return Array.Empty<GameProfile>();
            var parsed=JsonSerializer.Deserialize<GameProfile[]>(File.ReadAllText(registryPath),JsonOptions)??Array.Empty<GameProfile>();
            return parsed.Where(IsUsable).DistinctBy(x=>x.Id,StringComparer.OrdinalIgnoreCase).OrderBy(x=>x.DisplayName,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException)
        { MasterDebugLog.Write("GAME-REGISTRY","Could not read game registry; leaving it untouched.",ex);return Array.Empty<GameProfile>(); }
    }

    public GameProfile? GetActive()
    {
        var all=Load();if(all.Count==0)return null;
        try
        {
            if(File.Exists(activePath))
            {
                var id=File.ReadAllText(activePath).Trim();
                var active=all.FirstOrDefault(x=>x.Id.Equals(id,StringComparison.OrdinalIgnoreCase));
                if(active is not null)return active;
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){MasterDebugLog.Write("GAME-REGISTRY","Could not read active-game marker.",ex);}
        return all[0];
    }

    public GameProfile EnsureMonsterHunterWorld(string root)
    {
        var profile=GameProfile.MonsterHunterWorld(root);
        var existing=Load().FirstOrDefault(x=>x.IsMonsterHunterWorld&&Path.GetFullPath(x.GameRoot).Equals(Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase));
        if(existing is not null&&File.Exists(existing.ExecutablePath))return existing;
        Upsert(profile);return profile;
    }

    public GameProfile AddGenericFromExecutable(string executablePath, bool activate = true)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod();
        lock(mutationGate)
        {
            var full = ValidateExecutablePath(executablePath);
            var profile = Load().FirstOrDefault(game => PathRules.Comparer.Equals(game.ExecutablePath, full));
            if (profile is null)
            {
                profile = CreateGenericProfile(InferGameRoot(full), full, null, null, null);
                Upsert(profile);
            }
            // Existing callers still activate by default. In-place switching registers
            // a candidate without changing the active marker before its session commits.
            if(activate)SetActive(profile.Id);
            return profile;
        }
    }

    public GameProfile RepairFromExecutable(GameProfile existing,string executablePath,bool activate = true)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"game={existing.Id}");
        var full=Path.GetFullPath(executablePath);
        if(!File.Exists(full)||!full.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))throw new FileNotFoundException("Select the game's Windows executable.",full);
        if(existing.IsMonsterHunterWorld&&!Path.GetFileName(full).Equals("MonsterHunterWorld.exe",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The Monster Hunter: World profile must point to MonsterHunterWorld.exe.",nameof(executablePath));
        var selectedCrimson = Path.GetFileName(full).Equals("CrimsonDesert.exe", StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFileName(Path.GetDirectoryName(full)), "bin64", StringComparison.OrdinalIgnoreCase);
        if(CrimsonDesertGameAdapter.Matches(existing)&&!selectedCrimson)
            throw new ArgumentException("The Crimson Desert profile must point to bin64\\CrimsonDesert.exe.",nameof(executablePath));
        var registeredRelative = GameProfile.NormalizeRelative(existing.ExecutableRelativePath, false);
        var root = InferGameRoot(full);
        // A moved install keeps its registered executable and loader paths relative to the installation.
        if (!selectedCrimson && full.EndsWith(Path.DirectorySeparatorChar + registeredRelative, StringComparison.OrdinalIgnoreCase))
        {
            root = full;
            foreach (var _ in registeredRelative.Split(Path.DirectorySeparatorChar))
                root = Path.GetDirectoryName(root)!;
        }
        var repaired=existing with
        {
            GameRoot=Path.GetFullPath(root),
            ExecutableRelativePath=GameProfile.NormalizeRelative(Path.GetRelativePath(root,full).Replace('/','\\'),false),
            ProcessName=Path.GetFileNameWithoutExtension(full)
        };
        if (selectedCrimson)
        {
            // Restore the actual installation root without carrying forward a
            // guessed loader mount. Preserve the user's profile identity and
            // explicitly configured save path across the relink.
            repaired = CrimsonDesertGameAdapter.HasGameLayout(root)
                ? GameProfile.CrimsonDesert(root, existing.Store) with
                {
                    Id = existing.Id,
                    DisplayName = existing.DisplayName,
                    SavePath = existing.SavePath
                }
                : repaired with { ModRootRelativePath = string.Empty };
        }
        Upsert(repaired);
        // The candidate game may be relinked during an in-process switch. Keep
        // the original active marker until the new session is initialized.
        if(activate)SetActive(repaired.Id);
        MasterDebugLog.Write("GAME-REGISTRY",$"Repaired profile id={repaired.Id}; root={repaired.GameRoot}; exe={repaired.ExecutableRelativePath}");
        return repaired;
    }

    public IReadOnlyList<GameProfile> DiscoverAndRegisterInstalledGames()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return DiscoverAndRegisterInstalledGamesDetailed().Changed;
    }

    public GameDiscoveryRegistrationResult DiscoverAndRegisterInstalledGamesDetailed()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var candidates=discoveryOverride?.Invoke()??DiscoverInstalledGameCandidates();
        lock(mutationGate)return RegisterDiscoveredGamesDetailed(candidates);
    }

    internal IReadOnlyList<GameProfile> RegisterDiscoveredGames(IEnumerable<GameDiscoveryCandidate> candidates)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return RegisterDiscoveredGamesDetailed(candidates).Changed;
    }

    internal GameDiscoveryRegistrationResult RegisterDiscoveredGamesDetailed(IEnumerable<GameDiscoveryCandidate> candidates)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(candidates);
        var candidateList=candidates
            .Where(x=>!string.IsNullOrWhiteSpace(x.Root))
            .DistinctBy(x=>Path.GetFullPath(x.Root),StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var existing=Load().ToList();
        var added=new List<GameProfile>();
        var repaired=new List<GameProfile>();

        foreach(var item in candidateList)
        {
            try
            {
                var candidateRoot=Path.GetFullPath(item.Root);
                var sameRootProfiles=existing
                    .Where(x=>Path.GetFullPath(x.GameRoot).Equals(candidateRoot,StringComparison.OrdinalIgnoreCase))
                    .ToArray();

                var exe=item.Executable;
                if(string.IsNullOrWhiteSpace(exe)||!File.Exists(exe))exe=FindLikelyExecutable(candidateRoot,item.Name);
                if(string.IsNullOrWhiteSpace(exe)||!File.Exists(exe))continue;

                var fullExecutable=Path.GetFullPath(exe);
                var executableName=Path.GetFileName(fullExecutable);
                var executableRelative=GameProfile.NormalizeRelative(
                    Path.GetRelativePath(candidateRoot,fullExecutable).Replace('/','\\'),
                    false);
                var candidateIsMonsterHunterWorld=
                    string.Equals(item.SteamAppId,"582010",StringComparison.OrdinalIgnoreCase)
                    || executableName.Equals("MonsterHunterWorld.exe",StringComparison.OrdinalIgnoreCase);

                if(sameRootProfiles.Length>0)
                {
                    var liveProfiles=sameRootProfiles
                        .Where(x=>File.Exists(x.ExecutablePath))
                        .ToArray();
                    if(liveProfiles.Length>0)
                    {
                        var owner=liveProfiles
                            .OrderByDescending(x=>Path.GetFullPath(x.ExecutablePath).Equals(fullExecutable,StringComparison.OrdinalIgnoreCase))
                            .ThenByDescending(x=>candidateIsMonsterHunterWorld
                                && (x.IsMonsterHunterWorld||string.Equals(x.SteamAppId,"582010",StringComparison.OrdinalIgnoreCase)))
                            .ThenByDescending(x=>!string.IsNullOrWhiteSpace(item.SteamAppId)
                                && string.Equals(x.SteamAppId,item.SteamAppId,StringComparison.OrdinalIgnoreCase))
                            .ThenBy(x=>x.Id,StringComparer.OrdinalIgnoreCase)
                            .First();

                        if(candidateIsMonsterHunterWorld
                            && executableName.Equals("MonsterHunterWorld.exe",StringComparison.OrdinalIgnoreCase)
                            && !owner.IsMonsterHunterWorld)
                        {
                            var canonical=GameProfile.MonsterHunterWorld(candidateRoot);
                            owner=canonical with
                            {
                                Id=owner.Id,
                                DisplayName=owner.DisplayName,
                                SavePath=owner.SavePath,
                                Store=string.IsNullOrWhiteSpace(owner.Store)
                                    ? (string.IsNullOrWhiteSpace(item.Store)?canonical.Store:item.Store)
                                    : owner.Store
                            };
                            PersistAuthoritativeRootOwner(existing,candidateRoot,sameRootProfiles,owner);
                            repaired.Add(owner);
                            MasterDebugLog.Write(
                                "GAME-DISCOVERY",
                                $"Canonicalized live generic MHW profile id={owner.Id}; root={owner.GameRoot}; removedDuplicates={sameRootProfiles.Length-1}");
                        }
                        else if(sameRootProfiles.Length>1)
                        {
                            PersistAuthoritativeRootOwner(existing,candidateRoot,sameRootProfiles,owner);
                            repaired.Add(owner);
                            MasterDebugLog.Write(
                                "GAME-DISCOVERY",
                                $"Reconciled duplicate same-root profiles to live owner id={owner.Id}; root={owner.GameRoot}; removed={sameRootProfiles.Length-1}");
                        }
                        continue;
                    }

                    var repairTarget=sameRootProfiles
                        .OrderByDescending(x=>candidateIsMonsterHunterWorld
                            && (x.IsMonsterHunterWorld||string.Equals(x.SteamAppId,"582010",StringComparison.OrdinalIgnoreCase)))
                        .ThenByDescending(x=>!string.IsNullOrWhiteSpace(item.SteamAppId)
                            && string.Equals(x.SteamAppId,item.SteamAppId,StringComparison.OrdinalIgnoreCase))
                        .ThenBy(x=>x.Id,StringComparer.OrdinalIgnoreCase)
                        .First();

                    var repairAsMonsterHunterWorld=
                        candidateIsMonsterHunterWorld
                        || repairTarget.IsMonsterHunterWorld
                        || string.Equals(repairTarget.SteamAppId,"582010",StringComparison.OrdinalIgnoreCase);

                    if(repairAsMonsterHunterWorld
                        && !executableName.Equals("MonsterHunterWorld.exe",StringComparison.OrdinalIgnoreCase))
                    {
                        MasterDebugLog.Write(
                            "GAME-DISCOVERY",
                            $"Refused to auto-repair MHW profile '{repairTarget.Id}' with non-MHW executable '{fullExecutable}'.");
                        continue;
                    }

                    GameProfile repairedProfile;
                    if(repairAsMonsterHunterWorld)
                    {
                        var canonical=GameProfile.MonsterHunterWorld(candidateRoot);
                        repairedProfile=canonical with
                        {
                            Id=repairTarget.Id,
                            DisplayName=repairTarget.DisplayName,
                            SavePath=repairTarget.SavePath,
                            Store=string.IsNullOrWhiteSpace(repairTarget.Store)
                                ? (string.IsNullOrWhiteSpace(item.Store)?canonical.Store:item.Store)
                                : repairTarget.Store
                        };
                    }
                    else
                    {
                        repairedProfile=repairTarget with
                        {
                            GameRoot=candidateRoot,
                            ExecutableRelativePath=executableRelative,
                            ProcessName=Path.GetFileNameWithoutExtension(fullExecutable),
                            SteamAppId=string.IsNullOrWhiteSpace(repairTarget.SteamAppId)?item.SteamAppId:repairTarget.SteamAppId,
                            Store=string.IsNullOrWhiteSpace(repairTarget.Store)?item.Store:repairTarget.Store
                        };
                    }

                    PersistAuthoritativeRootOwner(existing,candidateRoot,sameRootProfiles,repairedProfile);
                    repaired.Add(repairedProfile);
                    MasterDebugLog.Write(
                        "GAME-DISCOVERY",
                        $"Repaired stale discovered profile id={repairedProfile.Id}; root={repairedProfile.GameRoot}; exe={repairedProfile.ExecutableRelativePath}; canonicalMhw={repairedProfile.IsMonsterHunterWorld}; removedDuplicates={sameRootProfiles.Length-1}");
                    continue;
                }

                GameProfile profile;
                if(candidateIsMonsterHunterWorld)
                {
                    if(!executableName.Equals("MonsterHunterWorld.exe",StringComparison.OrdinalIgnoreCase))
                    {
                        MasterDebugLog.Write(
                            "GAME-DISCOVERY",
                            $"Refused to register MHW candidate with non-MHW executable '{fullExecutable}'.");
                        continue;
                    }
                    profile=GameProfile.MonsterHunterWorld(candidateRoot);
                }
                else profile=CreateFromDiscoveredGame(item with{Root=candidateRoot},fullExecutable);
                // Discovery may find a second installation with the same canonical
                // identity (notably MHW). It must not replace a saved root, label,
                // or save location. Same-root repairs were handled above; moving
                // a registered identity requires the existing explicit relink path.
                if(existing.Any(x=>x.Id.Equals(profile.Id,StringComparison.OrdinalIgnoreCase)))
                {
                    MasterDebugLog.Write("GAME-DISCOVERY",
                        $"Kept registered profile '{profile.Id}'; a different discovered root requires explicit relinking.");
                    continue;
                }
                Upsert(profile);
                existing.Add(profile);
                added.Add(profile);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException or System.Security.SecurityException)
            { MasterDebugLog.Write("GAME-DISCOVERY",$"Skipped discovered game '{item.Name}' at '{item.Root}'.",ex); }
        }

        MasterDebugLog.Write(
            "GAME-DISCOVERY",
            $"Discovered={candidateList.Length}; added={added.Count}; repaired={repaired.Count}");
        return new(added.ToArray(),repaired.ToArray());
    }

    internal static List<GameDiscoveryCandidate> DiscoverInstalledGameCandidates()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var candidates=new List<GameDiscoveryCandidate>();
        AddDiscoverySource(candidates,"Steam",DiscoverSteam);
        AddDiscoverySource(candidates,"Epic",DiscoverEpic);
        AddDiscoverySource(candidates,"GOG",DiscoverGog);
        AddDiscoverySource(candidates,"Xbox",DiscoverXbox);
        return candidates;
    }

    private static void AddDiscoverySource(List<GameDiscoveryCandidate> candidates,string source,Func<List<GameDiscoveryCandidate>> discover)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"source={source}");
        try{candidates.AddRange(discover());}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or System.Security.SecurityException)
        {MasterDebugLog.Write("GAME-DISCOVERY",$"{source} discovery failed; continuing with other installed-game sources.",ex);}
    }

    private void PersistAuthoritativeRootOwner(
        List<GameProfile> existing,
        string candidateRoot,
        IReadOnlyList<GameProfile> sameRootProfiles,
        GameProfile owner)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod($"owner={owner.Id}");
        if(!IsUsable(owner))throw new ArgumentException("Authoritative game profile is invalid.",nameof(owner));

        RememberInstallRoot(owner, existing.FirstOrDefault(x => PathRules.Comparer.Equals(x.Id, owner.Id)));
        var removedIds=sameRootProfiles
            .Where(x=>!x.Id.Equals(owner.Id,StringComparison.OrdinalIgnoreCase))
            .Select(x=>x.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if(removedIds.Count>0&&File.Exists(activePath))
        {
            // Repoint the active marker before deleting duplicate owners. If this write
            // fails, propagate the error so the outer discovery transaction leaves the
            // existing registry untouched and a later scan can retry deterministically.
            var activeId=File.ReadAllText(activePath).Trim();
            if(removedIds.Contains(activeId))
            {
                Directory.CreateDirectory(stateRoot);
                AtomicWrite(activePath,System.Text.Encoding.UTF8.GetBytes(owner.Id+Environment.NewLine));
            }
        }

        existing.RemoveAll(x=>Path.GetFullPath(x.GameRoot).Equals(candidateRoot,StringComparison.OrdinalIgnoreCase));
        existing.Add(owner);
        var persisted=existing
            .OrderBy(x=>x.DisplayName,StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Directory.CreateDirectory(stateRoot);
        AtomicWrite(registryPath,JsonSerializer.SerializeToUtf8Bytes(persisted,JsonOptions));
    }

    internal Dictionary<string,string[]> ReadInstallHistory()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var file = Path.Combine(stateRoot, "previous-game-folders.json");
        if (!File.Exists(file)) return new(StringComparer.OrdinalIgnoreCase);
        return JsonSerializer.Deserialize<Dictionary<string,string[]>>(File.ReadAllBytes(file), JsonOptions)
            ?? new(StringComparer.OrdinalIgnoreCase);
    }

    private void RememberInstallRoot(GameProfile profile, GameProfile? previous)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (previous is null || PathRules.Comparer.Equals(Path.GetFullPath(profile.GameRoot),
                Path.GetFullPath(previous.GameRoot))) return;
        var history = ReadInstallHistory();
        history[profile.Id] = (history.GetValueOrDefault(profile.Id) ?? []).Append(previous.GameRoot)
            .Distinct(PathRules.Comparer).TakeLast(16).ToArray();
        AtomicWrite(Path.Combine(stateRoot, "previous-game-folders.json"), JsonSerializer.SerializeToUtf8Bytes(history, JsonOptions));
    }

    public IReadOnlyList<LocalModLocation> ScanLocalMods(CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // Isolated integration sessions must not scan unrelated host installations.
        return registeredInventoryOnly
            ? LocalModInventory.Scan(Load(), steamLibraries: [], standaloneLibraries: [], previousRoots: ReadInstallHistory(), ct: ct)
            : LocalModInventory.Scan(Load(), previousRoots: ReadInstallHistory(), ct: ct);
    }

    public void Upsert(GameProfile profile)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod($"game={profile.Id}");
        lock(mutationGate)
        {
            if(!IsUsable(profile))throw new ArgumentException("Game profile is invalid or points outside its game root.",nameof(profile));
            var existing = Load();
            var previous = existing.FirstOrDefault(x => x.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase));
            RememberInstallRoot(profile, previous);
            var list=existing.Where(x=>!x.Id.Equals(profile.Id,StringComparison.OrdinalIgnoreCase)).Append(profile).OrderBy(x=>x.DisplayName,StringComparer.OrdinalIgnoreCase).ToArray();
            Directory.CreateDirectory(stateRoot);AtomicWrite(registryPath,JsonSerializer.SerializeToUtf8Bytes(list,JsonOptions));
        }
    }

    public void SetActive(string id)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod($"game={id}");
        lock(mutationGate)
        {
            if(!Load().Any(x=>x.Id.Equals(id,StringComparison.OrdinalIgnoreCase)))throw new KeyNotFoundException($"Unknown game profile '{id}'.");
            Directory.CreateDirectory(stateRoot);AtomicWrite(activePath,System.Text.Encoding.UTF8.GetBytes(id.Trim()+Environment.NewLine));
        }
    }

    public static bool IsUsable(GameProfile profile)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        try
        {
            if(!GameProfile.IsCanonicalId(profile.Id)||string.IsNullOrWhiteSpace(profile.DisplayName)||string.IsNullOrWhiteSpace(profile.GameRoot)||!Path.IsPathRooted(profile.GameRoot))return false;
            _=GameProfile.NormalizeRelative(profile.ExecutableRelativePath,false);_=GameProfile.NormalizeRelative(profile.ModRootRelativePath,true);
            var root=Path.GetFullPath(profile.GameRoot).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            var exe=Path.GetFullPath(Path.Combine(profile.GameRoot,profile.ExecutableRelativePath));var live=Path.GetFullPath(profile.LiveModRoot);
            return exe.StartsWith(root,StringComparison.OrdinalIgnoreCase)&&(live+Path.DirectorySeparatorChar).StartsWith(root,StringComparison.OrdinalIgnoreCase);
        }
        catch(Exception ex) when(ex is ArgumentException or NotSupportedException or PathTooLongException){return false;}
    }

    private GameProfile CreateFromExecutable(string executablePath,string? displayName,string? store,string? steamAppId)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod();
        var full = ValidateExecutablePath(executablePath);
        return CreateGenericProfile(InferGameRoot(full), full, displayName, store, steamAppId);
    }

    private static string ValidateExecutablePath(string executablePath)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var full = Path.GetFullPath(executablePath);
        if (!File.Exists(full) || !full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("Select the game's Windows executable.", full);
        return full;
    }

    private GameProfile CreateFromDiscoveredGame(GameDiscoveryCandidate item,string executablePath)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"store={item.Store}; name={item.Name}");
        var root=Path.GetFullPath(item.Root);
        var full=Path.GetFullPath(executablePath);
        var prefix=root.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
        if(!full.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
            return CreateFromExecutable(full,item.Name,item.Store,item.SteamAppId);
        return CreateGenericProfile(root,full,item.Name,item.Store,item.SteamAppId);
    }

    private GameProfile CreateGenericProfile(string root,string executablePath,string? displayName,string? store,string? steamAppId)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var exe=Path.GetRelativePath(root,executablePath).Replace('/','\\');var name=string.IsNullOrWhiteSpace(displayName)?Path.GetFileNameWithoutExtension(executablePath):displayName.Trim();
        var baseId=GameProfile.NormalizeId(name);var ids=Load().Select(x=>x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);var id=baseId;var suffix=2;while(ids.Contains(id))id=$"{baseId}-{suffix++}";
        // A verified engine identity selects the staging-only Crimson adapter.
        // The installer may use Steam, Epic or another store; title/Steam ID alone
        // never authorizes a loader or archive rewrite.
        if (exe.Equals(@"bin64\CrimsonDesert.exe", StringComparison.OrdinalIgnoreCase)
            && CrimsonDesertGameAdapter.HasGameLayout(root))
        {
            var crimsonId = "crimson-desert";
            var candidate = crimsonId;
            var next = 2;
            while (ids.Contains(candidate)) candidate = $"{crimsonId}-{next++}";
            return GameProfile.CrimsonDesert(root, store) with { Id = candidate };
        }
        var layout=InferLayout(root);
        return GameProfile.Generic(id,name,root,exe,layout.ModRoot,layout.Adapter,steamAppId,null,store);
    }

    private static (string Adapter,string ModRoot) InferLayout(string root)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod();
        if(Directory.Exists(Path.Combine(root,"BepInEx","plugins")))return("bepinex",@"BepInEx\plugins");
        var unreal=FindExisting(root,@"Content\Paks\~mods");if(unreal is not null)return("unreal-paks",unreal);
        try
        {
            foreach(var child in Directory.EnumerateDirectories(root))
            {
                var rel=Path.GetFileName(child);var nested=Path.Combine(rel,"Content","Paks","~mods");
                if(Directory.Exists(Path.Combine(root,nested)))return("unreal-paks",nested);
                var paks=Path.Combine(rel,"Content","Paks");if(Directory.Exists(Path.Combine(root,paks)))return("unreal-paks",paks);
            }
        }catch(UnauthorizedAccessException){}
        var paksRoot=FindExisting(root,@"Content\Paks");if(paksRoot is not null)return("unreal-paks",paksRoot);
        var mods=FindExisting(root,"Mods","mods");if(mods is not null)return("mods-folder",mods);
        if(Directory.Exists(Path.Combine(root,"reframework")))return("reframework","reframework");
        // Data is normally a base-game asset directory, not proof of an installable mod root.
        // Keep manually configured Data profiles intact, but do not infer them for new games.
        return("inferred-unverified-root",string.Empty);
    }

    private static string InferGameRoot(string executable)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var parent=Directory.GetParent(executable)?.FullName??throw new InvalidOperationException("The selected executable has no parent directory.");
        var dir=new DirectoryInfo(parent);
        // Crimson Desert ships its executable directly below bin64. Using
        // bin64 as GameRoot would hide the real meta/PAZ files and saves.
        if (dir.Name.Equals("bin64", StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(executable).Equals("CrimsonDesert.exe", StringComparison.OrdinalIgnoreCase)
            && dir.Parent is not null)
            return dir.Parent.FullName;
        if(dir.Name.Equals("Win64",StringComparison.OrdinalIgnoreCase)&&dir.Parent?.Name.Equals("Binaries",StringComparison.OrdinalIgnoreCase)==true&&dir.Parent.Parent is not null)
            return dir.Parent.Parent.FullName;
        if(dir.Name.Equals("Win32",StringComparison.OrdinalIgnoreCase)&&dir.Parent?.Name.Equals("Binaries",StringComparison.OrdinalIgnoreCase)==true&&dir.Parent.Parent is not null)
            return dir.Parent.Parent.FullName;
        return parent;
    }

    private static string? FindExisting(string root,params string[] relative)=>relative.FirstOrDefault(x=>Directory.Exists(Path.Combine(root,x)));

    private static List<GameDiscoveryCandidate> DiscoverSteam()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return DiscoverSteamFromRoots(SteamClientRoots());
    }

    private static HashSet<string> SteamClientRoots()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
        {
            foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
            {
                try
                {
                    using var baseKey=RegistryKey.OpenBaseKey(hive,view);
                    using var h=baseKey.OpenSubKey(@"Software\Valve\Steam");
                    foreach(var valueName in new[]{"SteamPath","InstallPath"})
                    {
                        if(h?.GetValue(valueName) is string p&&Directory.Exists(p))roots.Add(p.Replace('/','\\'));
                    }
                }
                catch(System.Security.SecurityException){}
            }
        }
        var pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);if(!string.IsNullOrWhiteSpace(pf)){var p=Path.Combine(pf,"Steam");if(Directory.Exists(p))roots.Add(p);}
        return roots;
    }

    internal static List<GameDiscoveryCandidate> DiscoverSteamFromRoots(IEnumerable<string> steamRoots)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(steamRoots);
        var libraries=SteamLibraries(steamRoots);
        var result=new List<GameDiscoveryCandidate>();
        foreach(var lib in libraries)
        {
            var apps=Path.Combine(lib,"steamapps");if(!Directory.Exists(apps))continue;
            IEnumerable<string> manifests;
            try{manifests=Directory.EnumerateFiles(apps,"appmanifest_*.acf",SearchOption.TopDirectoryOnly).ToArray();}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){MasterDebugLog.Write("GAME-DISCOVERY",$"Could not enumerate Steam manifests at '{apps}'.",ex);continue;}
            foreach(var manifest in manifests)
            {
                try
                {
                    var text=File.ReadAllText(manifest);var id=VdfValue(text,"appid");var name=VdfValue(text,"name");var dir=VdfValue(text,"installdir");
                    if(string.IsNullOrWhiteSpace(dir))continue;var root=Path.Combine(apps,"common",dir);if(!Directory.Exists(root))continue;
                    result.Add(new(name??dir,root,null,"Steam",id));
                }catch(IOException){}
            }
        }
        return result;
    }

    internal static HashSet<string> SteamLibraries(IEnumerable<string>? steamRoots = null)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        steamRoots ??= SteamClientRoots();
        var roots=steamRoots.Where(Directory.Exists).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var libraries=new HashSet<string>(roots,StringComparer.OrdinalIgnoreCase);
        foreach(var steam in roots)
        {
            var vdf=Path.Combine(steam,"steamapps","libraryfolders.vdf");if(!File.Exists(vdf))continue;
            try{foreach(Match m in Regex.Matches(File.ReadAllText(vdf),"\\\"path\\\"\\s+\\\"(?<p>[^\\\"]+)\\\""))libraries.Add(m.Groups["p"].Value.Replace("\\\\","\\"));}catch(IOException){}
        }
        return libraries;
    }

    private static List<GameDiscoveryCandidate> DiscoverEpic()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"Epic","EpicGamesLauncher","Data","Manifests");
        if(!Directory.Exists(dir))return [];var result=new List<GameDiscoveryCandidate>();
        foreach(var file in Directory.EnumerateFiles(dir,"*.item",SearchOption.TopDirectoryOnly))
        {
            try
            {
                using var doc=JsonDocument.Parse(File.ReadAllText(file));var root=doc.RootElement;
                var name=GetJson(root,"DisplayName")??GetJson(root,"AppName")??"Epic game";var install=GetJson(root,"InstallLocation");var launch=GetJson(root,"LaunchExecutable");
                if(string.IsNullOrWhiteSpace(install)||!Directory.Exists(install))continue;string? exe=null;if(!string.IsNullOrWhiteSpace(launch)){var p=Path.Combine(install,launch.Replace('/','\\'));if(File.Exists(p))exe=p;}
                result.Add(new(name,install,exe,"Epic",null));
            }catch(Exception ex) when(ex is IOException or JsonException){}
        }
        return result;
    }

    private static List<GameDiscoveryCandidate> DiscoverGog()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var result=new List<GameDiscoveryCandidate>();
        foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
        {
            try
            {
                using var baseKey=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);using var games=baseKey.OpenSubKey(@"SOFTWARE\GOG.com\Games");if(games is null)continue;
                foreach(var id in games.GetSubKeyNames())using(var k=games.OpenSubKey(id))
                {
                    var root=k?.GetValue("PATH") as string;if(string.IsNullOrWhiteSpace(root)||!Directory.Exists(root))continue;var name=k?.GetValue("GAMENAME") as string??Path.GetFileName(root);string? exe=null;
                    var info=Directory.EnumerateFiles(root,$"goggame-{id}.info",SearchOption.TopDirectoryOnly).FirstOrDefault();
                    if(info is not null)exe=ReadGogExecutable(info,root);
                    result.Add(new(name,root,exe,"GOG",null));
                }
            }catch(Exception ex) when(ex is System.Security.SecurityException or IOException or UnauthorizedAccessException){}
        }
        return result;
    }

    private static string? ReadGogExecutable(string info,string root)
    {
        try
        {
            using var doc=JsonDocument.Parse(File.ReadAllText(info));if(!doc.RootElement.TryGetProperty("playTasks",out var tasks)||tasks.ValueKind!=JsonValueKind.Array)return null;
            foreach(var task in tasks.EnumerateArray())if(task.TryGetProperty("path",out var p)&&p.ValueKind==JsonValueKind.String){var full=Path.Combine(root,p.GetString()!.Replace('/','\\'));if(File.Exists(full))return full;}
        }catch(Exception ex) when(ex is IOException or JsonException){}
        return null;
    }

    internal static string? FindLikelyExecutable(string root,string name)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        try
        {
            var fullRoot=Path.GetFullPath(root);
            if(!Directory.Exists(fullRoot))return null;
            var normalized=GameProfile.NormalizeId(name).Replace("-",string.Empty,StringComparison.Ordinal);
            var queue=new Queue<(string Directory,int Depth)>();
            queue.Enqueue((fullRoot,0));
            var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var candidates=new List<string>();
            const int maxDepth=4;
            const int maxDirectories=384;
            while(queue.Count>0&&visited.Count<maxDirectories)
            {
                var current=queue.Dequeue();
                if(!visited.Add(current.Directory))continue;
                string[] localExecutables;
                try{localExecutables=Directory.EnumerateFiles(current.Directory,"*.exe",SearchOption.TopDirectoryOnly).ToArray();}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){MasterDebugLog.Write("GAME-DISCOVERY",$"Could not inspect executables in '{current.Directory}'.",ex);localExecutables=[];}
                candidates.AddRange(localExecutables);
                var strongMatch=localExecutables
                    .Where(x=>!IsHelperExecutable(Path.GetFileNameWithoutExtension(x)))
                    .Select(x=>(Path:x,Normalized:GameProfile.NormalizeId(Path.GetFileNameWithoutExtension(x)).Replace("-",string.Empty,StringComparison.Ordinal)))
                    .Where(x=>x.Normalized.Equals(normalized,StringComparison.OrdinalIgnoreCase)
                        ||(normalized.Length>=5&&(x.Normalized.Contains(normalized,StringComparison.OrdinalIgnoreCase)||normalized.Contains(x.Normalized,StringComparison.OrdinalIgnoreCase))))
                    .OrderByDescending(x=>x.Normalized.Equals(normalized,StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(x=>SafeFileLength(x.Path))
                    .Select(x=>x.Path)
                    .FirstOrDefault();
                if(strongMatch is not null)return strongMatch;
                if(current.Depth>=maxDepth)continue;
                string[] children;
                try{children=Directory.EnumerateDirectories(current.Directory).ToArray();}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){MasterDebugLog.Write("GAME-DISCOVERY",$"Could not inspect game subdirectories in '{current.Directory}'.",ex);continue;}
                foreach(var child in children
                    .Where(x=>!ShouldSkipExecutableSearchDirectory(Path.GetFileName(x)))
                    .OrderByDescending(x=>ExecutableSearchDirectoryPriority(Path.GetFileName(x))))
                {
                    try
                    {
                        if((new DirectoryInfo(child).Attributes&FileAttributes.ReparsePoint)!=0)continue;
                    }
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){continue;}
                    queue.Enqueue((child,current.Depth+1));
                }
            }
            return candidates
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(x=>!IsHelperExecutable(Path.GetFileNameWithoutExtension(x)))
                .OrderByDescending(x=>GameProfile.NormalizeId(Path.GetFileNameWithoutExtension(x)).Replace("-",string.Empty,StringComparison.Ordinal).Contains(normalized,StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(x=>ExecutableSearchDirectoryPriority(Path.GetFileName(Path.GetDirectoryName(x)??string.Empty)))
                .ThenBy(x=>Path.GetRelativePath(fullRoot,x).Count(ch=>ch==Path.DirectorySeparatorChar||ch==Path.AltDirectorySeparatorChar))
                .ThenByDescending(x=>SafeFileLength(x))
                .FirstOrDefault();
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException){return null;}
    }

    private static bool ShouldSkipExecutableSearchDirectory(string name)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod();
        return name.Equals("_CommonRedist",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("redist",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("redistributable",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("installer",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("installers",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("support",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("directx",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("dotnet",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("easyanticheat",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("battleye",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("saved",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("mods",StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsHelperExecutable(string name)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod();
        return name.StartsWith("unins",StringComparison.OrdinalIgnoreCase)
            ||name.StartsWith("uninstall",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("CrashReportClient",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("CrashReporter",StringComparison.OrdinalIgnoreCase)
            ||name.StartsWith("UnityCrashHandler",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("crashpad_handler",StringComparison.OrdinalIgnoreCase)
            ||name.Contains("reportclient",StringComparison.OrdinalIgnoreCase)
            ||name.Contains("easyanticheat",StringComparison.OrdinalIgnoreCase)
            ||name.Contains("battleye",StringComparison.OrdinalIgnoreCase)
            ||name.Contains("redist",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("setup",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("installer",StringComparison.OrdinalIgnoreCase);
    }

    private static int ExecutableSearchDirectoryPriority(string name)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod();
        return name.Equals("Win64",StringComparison.OrdinalIgnoreCase)?6:
            name.Equals("Win32",StringComparison.OrdinalIgnoreCase)?5:
            name.Equals("Binaries",StringComparison.OrdinalIgnoreCase)?4:
            name.Equals("bin",StringComparison.OrdinalIgnoreCase)?3:
            name.Equals("x64",StringComparison.OrdinalIgnoreCase)?2:
            name.Equals("x86",StringComparison.OrdinalIgnoreCase)?1:0;
    }

    private static long SafeFileLength(string path)
    {
        using var __mhwTrace=MasterDebugLog.BeginMethod();
        try{return new FileInfo(path).Length;}catch(IOException){return 0;}catch(UnauthorizedAccessException){return 0;}
    }

    private static List<GameDiscoveryCandidate> DiscoverXbox()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var roots=new List<string>();
        foreach(var drive in DriveInfo.GetDrives())
        {
            try
            {
                if(drive.DriveType!=DriveType.Fixed||!drive.IsReady)continue;
                var xbox=Path.Combine(drive.RootDirectory.FullName,"XboxGames");
                if(Directory.Exists(xbox))roots.Add(xbox);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        }
        return DiscoverXboxRoots(roots);
    }

    internal static List<GameDiscoveryCandidate> DiscoverXboxRoots(IEnumerable<string> xboxRoots)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(xboxRoots);
        var result=new List<GameDiscoveryCandidate>();
        foreach(var xboxRoot in xboxRoots.Where(Directory.Exists))
        {
            string[] gameDirectories;
            try{gameDirectories=Directory.EnumerateDirectories(xboxRoot).ToArray();}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){continue;}
            foreach(var gameDirectory in gameDirectories)
            {
                try
                {
                    var name=Path.GetFileName(gameDirectory);
                    if(string.IsNullOrWhiteSpace(name)||name.StartsWith('.'))continue;
                    var content=Path.Combine(gameDirectory,"Content");
                    var installRoot=Directory.Exists(content)?content:gameDirectory;
                    var exe=FindLikelyExecutable(installRoot,name);
                    if(string.IsNullOrWhiteSpace(exe))continue;
                    result.Add(new(name,installRoot,exe,"Xbox",null));
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){}
            }
        }
        return result;
    }

    private static string? VdfValue(string text,string key){var m=Regex.Match(text,$"\\\"{Regex.Escape(key)}\\\"\\s+\\\"(?<v>[^\\\"]*)\\\"",RegexOptions.IgnoreCase);return m.Success?m.Groups["v"].Value:null;}
    private static string? GetJson(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    private static void AtomicWrite(string path,byte[] bytes){var dir=Path.GetDirectoryName(path)!;Directory.CreateDirectory(dir);var temp=path+".tmp-"+Guid.NewGuid().ToString("N");File.WriteAllBytes(temp,bytes);File.Move(temp,path,true);}
}

public sealed record GameDiscoveryRegistrationResult(
    IReadOnlyList<GameProfile> Added,
    IReadOnlyList<GameProfile> Repaired)
{
    public IReadOnlyList<GameProfile> Changed
    {
        get
        {
            using var __mhwTrace=MasterDebugLog.BeginMethod();
            return Added.Concat(Repaired).ToArray();
        }
    }

    public int AddedCount
    {
        get
        {
            using var __mhwTrace=MasterDebugLog.BeginMethod();
            return Added.Count;
        }
    }

    public int RepairedCount
    {
        get
        {
            using var __mhwTrace=MasterDebugLog.BeginMethod();
            return Repaired.Count;
        }
    }

    public bool HasChanges
    {
        get
        {
            using var __mhwTrace=MasterDebugLog.BeginMethod();
            return AddedCount>0||RepairedCount>0;
        }
    }
}

internal sealed record GameDiscoveryCandidate(string Name,string Root,string? Executable,string Store,string? SteamAppId);
