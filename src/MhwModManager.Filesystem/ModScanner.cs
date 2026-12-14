using System.Collections.Concurrent;
using System.Globalization;
using MhwModManager.Core;
using MhwModManager.Storage;

namespace MhwModManager.Filesystem;

public sealed class ModScanner(ManagerDatabase db, BlobStore blobs, HashingService hashing, GameProfile? game = null,
    ManagedIniSourceBindings? managedIni = null)
{
    private readonly int maxParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
    private static readonly string[] KnownAdditionalLoaderRoots =
        [@"BepInEx\plugins", @"Content\Paks", @"reframework\plugins", @"reframework\autorun"];

    internal GameProfile? Profile
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            return game;
        }
    }

    internal bool IsArchiveTargetRoot(DirectoryInfo directory)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var name = directory.Name;
        if (PathRules.Comparer.Equals(name, "GameRoot")) return true;
        if ((game is null || game.IsMonsterHunterWorld) && PathRules.Comparer.Equals(name, "pl"))
        {
            var files = SafeRecursiveTraversal.Snapshot(directory.FullName, CancellationToken.None).Files;
            if (MhwNativePcArmorLayout.IsPackage(files.Select(file => "pl/" + Path.GetRelativePath(directory.FullName, file))))
                return true;
        }
        var target = game?.ModRootRelativePath ?? "";
        var separator = target.IndexOfAny(['/', '\\']);
        // For a one-component mount the scanner reconstructs the whole target from the
        // profile. Preserve the existing flattened source layout for those packages.
        return separator > 0 && PathRules.Comparer.Equals(name, target[..separator]);
    }

    internal bool IsNamedUe4ssArchiveRoot(DirectoryInfo directory)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return game?.AdapterId == "unreal-paks" && HasNamedUe4ssLayout(directory);
    }

    internal void ValidateStagedInboxPackage(string root, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (game is not null && SideloaderZipmod.SupportsProfile(game) && Directory.Exists(Path.Combine(root, "mods")))
        {
            ResolveRoots(root, game, boundSource: null, ct);
            return;
        }
        if (PlatinumPlayerPairLayout.IsNierLooseDataProfile(game))
        {
            if (!Directory.Exists(Path.Combine(root, "GameRoot"))) ReadNierPlayerPair(root, ct);
            return;
        }
        if (game?.AdapterId != "unreal-paks") return;
        if (UnrealMovieTargets.ReadPackage(root, game, ct) is not null) return;
        // Resolve the same explicit loader layout before publishing as capture
        // would resolve afterward. The project root may hide the UE4SS marker.
        if (Ue4ssModRoots(game).Any(relative => Directory.Exists(Path.Combine(root, relative))))
        {
            ResolveRoots(root, game, boundSource: null, ct);
            return;
        }

        var children = new DirectoryInfo(root).EnumerateFileSystemInfos()
            .Where(entry => entry is not FileInfo file || !IsIgnored(file)).Take(2).ToArray();
        if (children is [DirectoryInfo child] && HasNamedUe4ssLayout(child))
            ResolveRoots(root, game, boundSource: null, ct);
    }

    private static bool HasNamedUe4ssLayout(DirectoryInfo directory)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0 ||
            !File.Exists(Path.Combine(directory.FullName, "enabled.txt")))
            return false;
        return File.Exists(Path.Combine(directory.FullName, "Scripts", "main.lua")) ||
            File.Exists(Path.Combine(directory.FullName, "dlls", "main.dll")) ||
            File.Exists(Path.Combine(directory.FullName, "dlls", directory.Name + ".dll"));
    }

    public Task<IReadOnlyList<ModFileDescriptor>> CaptureAsync(ModDescriptor mod, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return CaptureAsync(mod, false, false, ct);
    }

    public Task<IReadOnlyList<ModFileDescriptor>> CaptureForAutoPopulateAsync(ModDescriptor mod, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return CaptureAsync(mod, false, true, ct);
    }

    internal Task<IReadOnlyList<ModFileDescriptor>> CaptureShelfPackageAsync(ModDescriptor mod, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return CaptureAsync(mod, true, false, ct);
    }

    internal bool ShelfIndexMatchesSource(ModDescriptor mod, IReadOnlyList<ModFileDescriptor> files, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var cache = files.ToDictionary(file => file.Path, PathRules.Comparer);
        var observed = EnumerateCandidates(mod, cache, true, ct);
        return observed.Count == files.Count && observed.All(item =>
            item.Cached is not null && File.Exists(blobs.PathFor(item.Cached.BlobSha256)));
    }

    internal FileInfo[] ReadStandalonePakPayload(ModDescriptor mod, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (game?.AdapterId != "unreal-paks" || UnrealPakLayout.ProjectMount(game.ModRootRelativePath) is not { } mount)
            return [];
        var prefix = PathRules.Normalize("root/" + mount + "/~mods/").TrimEnd('\\') + "\\";
        var candidates = EnumerateCandidates(mod, new(PathRules.Comparer), true, ct);
        if (candidates.Any(candidate => !PathRules.Comparer.Equals(candidate.Key, prefix + Path.GetFileName(candidate.File))) ||
            !UnrealPakLayout.Complete(candidates.Select(candidate => candidate.Key), singleStem: true))
            return [];
        return candidates.Select(candidate => new FileInfo(candidate.File)).OrderBy(file => file.Name, PathRules.Comparer).ToArray();
    }

    private async Task<IReadOnlyList<ModFileDescriptor>> CaptureAsync(ModDescriptor mod, bool managedPackage, bool automatic, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"modId={mod.Id}; source={mod.SourcePath}");
        // The same capability decision governs both capture and deployment
        // planning. An unknown or staging-only game must never gain a generic
        // game-root write path through an already indexed package.
        var admission = GameAdapters.DirectFileAdmission(game);
        if (!admission.Allowed)
            throw new InvalidDataException(admission.Reason);
        if ((!managedPackage && mod.RequiresLayoutReview) || mod.FamilyRole=="Review")
            throw new InvalidDataException($"Review the package layout of '{mod.DisplayName}' before applying.");
        var role = await db.ShelfRoleAsync(mod.Id, ct);
        if (!managedPackage && role is "review" or "wrapper")
            throw new InvalidDataException($"Review the package layout of '{mod.DisplayName}' before applying.");
        HashSet<string>? subset = null;
        if (mod.AuthoredPartLabel is not null || mod.FamilyId?.StartsWith("authored:", StringComparison.Ordinal) == true)
        {
            await using var connection = await db.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT package_root,source_directory,files_json FROM authored_component_sources WHERE mod_id=$m AND verified=1";
            command.Parameters.AddWithValue("$m",mod.Id);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                throw new InvalidDataException("Manager could not verify this authored package. Refresh the library and review its instructions before applying.");
            var root = reader.GetString(0);
            var directory = reader.GetString(1);
            if (!PathRules.Comparer.Equals(root,directory) && !directory.StartsWith(root + Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Component source is outside the package.");
            for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
            {
                SafeRecursiveTraversal.EnsureRootIsNotReparse(current.FullName);
                if (PathRules.Comparer.Equals(current.FullName,root)) break;
            }
            var currentParts=await Task.Run(()=>AuthoredPackageFamily.Read(root,game,ct),ct);
            var declaredFiles=reader.IsDBNull(2) ? null : System.Text.Json.JsonSerializer.Deserialize<string[]>(reader.GetString(2));
            if (!currentParts.Any(part=>PathRules.Comparer.Equals(part.SourceDirectory,directory) && part.Role==mod.FamilyRole &&
                part.ChoiceGroup==mod.ChoiceGroup && (part.Files is null ? declaredFiles is null :
                declaredFiles is not null && part.Files.ToHashSet(PathRules.Comparer).SetEquals(declaredFiles))))
                throw new InvalidDataException("Manager could not verify the saved component layout. Refresh and review the package before applying.");
            mod = mod with { SourcePath = directory };
            subset=declaredFiles?.ToHashSet(PathRules.Comparer);
        }
        var packageOnly = managedPackage || role is "package" or "duplicate";
        var cache = await LoadCacheAsync(mod.Id, ct);
        List<ScanCandidate> candidates;
        try
        {
            candidates = await Task.Run(() => EnumerateCandidates(mod, cache, packageOnly, ct, subset), ct);
        }
        catch (IOException ex) when (automatic)
        {
            throw new InvalidDataException($"Source could not be inspected: {ex.Message}", ex);
        }
        if (automatic)
        {
            if(WuchangLayout.Matches(game) && candidates.Any(item=>item.Key.EndsWith(@"\dsound.dll",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Select the WUCHANG loader explicitly before applying it.");
            if (candidates.Any(item => Path.GetExtension(item.File).ToLowerInvariant() is ".zip" or ".7z" or ".rar"))
                throw new InvalidDataException("Contains a transport archive; import its contents before activation.");
            if (game?.AdapterId == "unreal-paks")
            {
                var mount = "root" + Path.DirectorySeparatorChar + game.ModRootRelativePath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var mounted = candidates.Where(item => item.Key.StartsWith(mount, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (mounted.Length > 0 && !CompleteMountedPayload(mounted, game))
                    throw new InvalidDataException("The loader folder contains incomplete or unrelated Unreal payloads.");
            }
        }
        var output = new ConcurrentBag<ModFileDescriptor>();

        await Parallel.ForEachAsync(candidates,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallelism, CancellationToken = ct },
            async (item, token) =>
            {
                // Metadata alone is not treated as authoritative. A fast XXH3 pass catches
                // same-size/same-timestamp edits without paying SHA-256 + CAS copy cost.
                if (!ManagedIniTarget.IsManagedKey(item.Key) && item.Cached is not null && item.Cached.FastHash is not null
                    && File.Exists(blobs.PathFor(item.Cached.BlobSha256)))
                {
                    var fast = await hashing.HashFileAsync(item.File, authoritative:false, ct:token);
                    if (StringComparer.OrdinalIgnoreCase.Equals(fast.Xxh3,item.Cached.FastHash) &&
                        fast.Length == item.Cached.Length && fast.LastWriteUtc.UtcDateTime == item.Cached.LastWriteUtc.UtcDateTime)
                    {
                        output.Add(item.Cached);
                        return;
                    }
                }

                var captured = item.Definition is null
                    ? await blobs.CaptureWithHashAsync(item.File, registerInDatabase:false, ct:token)
                    : await CaptureDefinitionAsync(item.Definition, token);
                var isConfiguration = ManagedIniTarget.IsManagedKey(item.Key);
                if (isConfiguration && captured.Length > UnrealIniComposer.MaxDocumentBytes)
                    throw new InvalidDataException("Original INI contribution exceeds its supported byte budget.");
                output.Add(new(mod.Id, item.Key, captured.Sha256, captured.Xxh3, captured.Length, captured.LastWriteUtc,
                    isConfiguration ? FileClass.GameData : PathRules.ClassifyFile(item.Key)));
            });

        var ordered = output.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        if (ordered.Length == 0) throw new InvalidDataException($"No deployable files were found in '{mod.SourcePath}'.");
        ValidateCapturedCnsData(ordered, ct);
        await db.ReplaceModFilesAsync(mod.Id, ordered, ct);
        return ordered;
    }

    private async Task<HashResult> CaptureDefinitionAsync(string definition, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var temporary = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(temporary, definition, ct);
            return await blobs.CaptureWithHashAsync(temporary, registerInDatabase:false, ct:ct);
        }
        finally { File.Delete(temporary); }
    }

    private List<ScanCandidate> EnumerateCandidates(ModDescriptor mod, Dictionary<string,ModFileDescriptor> cache, bool packageOnly, CancellationToken ct, HashSet<string>? subset = null)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var result = new List<ScanCandidate>();
        if (CnsLeafPackage.IsLeaf(mod))
        {
            var split = mod.Id.StartsWith(CnsLeafPackage.PartPrefix, StringComparison.Ordinal);
            var folder = split ? Path.GetDirectoryName(mod.SourcePath) : mod.SourcePath;
            if (game is null || !CnsPackageLayout.SupportsProfile(game) || subset is not null || folder is null ||
                CnsLeafPackage.Inspect(folder, ct) is not { } leaf || (!split && (leaf.Id != mod.Id || leaf.Selections.Length != 0)))
                throw new InvalidDataException("The CNS definition or package layout changed. Review its original files before applying.");
            if (split)
            {
                var part = leaf.Selections.SingleOrDefault(p => p.Id == mod.Id && PathRules.Comparer.Equals(p.Manifest,mod.SourcePath))
                    ?? throw new InvalidDataException("CNS selection changed. Review the source package again.");
                foreach (var path in part.Containers)
                    result.Add(new(path, PathRules.Normalize("root/" + leaf.Mount + Path.GetFileName(path)), null));
                result.Add(new(part.Manifest, PathRules.Normalize("root/" + leaf.Mount + part.Id + ".dekcns.json"), null, part.Json));
                return result;
            }
            return leaf.Files.Select(path => new ScanCandidate(path,
                PathRules.Normalize("root/" + leaf.Mount + Path.GetFileName(path)), null)).ToList();
        }
        SafeRecursiveTraversal.EnsureRootIsNotReparse(mod.SourcePath);
        var bound = managedIni?.Resolve(mod, game, ct);
        var boundKey = bound?.Key;
        var boundPath = bound?.File;
        if (cache.Keys.Any(key => ManagedIniTarget.IsManagedKey(key) &&
                !PathRules.Comparer.Equals(key, boundKey)))
            throw new InvalidDataException("Restore or explicitly reconcile the approved INI source binding before refreshing this package.");
        if (subset is null && bound is null && WuchangLayout.Loader(mod.SourcePath,game,ct) is { } loader)
            return loader.Select(member=>new ScanCandidate(Path.Combine(mod.SourcePath,member),
                PathRules.Normalize("root/"+member),null)).ToList();
        if (game is not null && subset is null && bound is null && UnrealMovieTargets.ReadPackage(mod.SourcePath, game, ct) is { } movies)
        {
            return movies.Members.Select(member =>
            {
                var key = PathRules.Normalize("root/" + member);
                var source = new FileInfo(Path.Combine(mod.SourcePath, member));
                cache.TryGetValue(key, out var saved);
                if (saved is not null && (saved.Length != source.Length || saved.LastWriteUtc.UtcDateTime != source.LastWriteTimeUtc))
                    saved = null;
                return new ScanCandidate(source.FullName, key, saved);
            }).ToList();
        }
        if (bound is { } ini)
        {
            if (subset is not null && !subset.Contains(Path.GetRelativePath(mod.SourcePath, ini.File)))
                throw new InvalidDataException("The approved INI is not a member of the selected authored component.");
            var file = new FileInfo(ini.File);
            cache.TryGetValue(ini.Key, out var cached);
            if (cached is not null && (cached.Length != file.Length || cached.LastWriteUtc.UtcDateTime != file.LastWriteTimeUtc))
                cached = null;
            result.Add(new(ini.File, ini.Key, cached));
        }
        var looseBootstrap = game is null || game.IsMonsterHunterWorld
            ? ReadLooseMhwBootstrap(mod.SourcePath) : [];
        foreach (var file in looseBootstrap)
        {
            ct.ThrowIfCancellationRequested();
            if (subset is not null && !subset.Contains(file.Name)) continue;
            var key = PathRules.Normalize(@"root\" + file.Name);
            cache.TryGetValue(key, out var cached);
            if (cached is not null && (cached.Length != file.Length || cached.LastWriteUtc.UtcDateTime != file.LastWriteTimeUtc)) cached = null;
            result.Add(new(file.FullName, key, cached));
        }
        var pakMount = game is null ? null : UnrealPakLayout.ProjectMount(game.ModRootRelativePath);
        if (game?.AdapterId == "unreal-paks" && pakMount is null &&
            (game.ModRootRelativePath.Equals(@"Content\Paks", StringComparison.OrdinalIgnoreCase) ||
             game.ModRootRelativePath.Equals(@"Content\Paks\~mods", StringComparison.OrdinalIgnoreCase)))
            pakMount = @"Content\Paks";
        foreach (var (diskRoot, prefix) in ResolveRoots(mod.SourcePath, game, boundPath, ct))
        {
            var snapshot = SafeRecursiveTraversal.Snapshot(diskRoot, ct).Files
                .Where(file => !PathRules.Comparer.Equals(file, boundPath)).ToArray();
            var bundledProject = pakMount is not null &&
                snapshot.Any(file => file.EndsWith(".uproject", StringComparison.OrdinalIgnoreCase)) &&
                UnrealPakLayout.HasBundledEditorProject(snapshot.Select(file => Path.GetRelativePath(diskRoot, file)).ToArray());
            foreach (var file in snapshot)
            {
                ct.ThrowIfCancellationRequested();
                if (subset is not null && !subset.Contains(Path.GetRelativePath(mod.SourcePath,file))) continue;
                var fi = new FileInfo(file);
                if (IsIgnored(fi)) continue;
                var rel = Path.GetRelativePath(diskRoot, file).Replace('/', '\\');
                if ((packageOnly || bundledProject) && !UnrealPakLayout.IsMember(rel) &&
                    (ManagedCollectionNotes.IsNote(rel) || (bundledProject && rel.Contains(Path.DirectorySeparatorChar)))) continue;
                if (pakMount is not null && !rel.Contains('\\') &&
                    (ManagedCollectionNotes.IsNote(rel) || rel.Equals("mod-intake.json", StringComparison.OrdinalIgnoreCase) ||
                     Path.GetExtension(rel).Equals(".md", StringComparison.OrdinalIgnoreCase))) continue;
                if ((game is null || game.IsMonsterHunterWorld) &&
                    PathRules.Comparer.Equals(diskRoot, mod.SourcePath) &&
                    (rel.StartsWith("GameRoot\\", StringComparison.OrdinalIgnoreCase) ||
                     rel.StartsWith("nativePC\\", StringComparison.OrdinalIgnoreCase) ||
                     looseBootstrap.Any(bootstrap => PathRules.Comparer.Equals(rel, bootstrap.Name))))
                    continue;

                var key = PathRules.Normalize(prefix + rel);
                if (game?.AdapterId == "unreal-paks" &&
                    prefix.Equals("root\\" + game.ModRootRelativePath + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    if (game.ModRootRelativePath.EndsWith(@"Content\Paks", StringComparison.OrdinalIgnoreCase) &&
                        !rel.Contains('\\') && UnrealPakLayout.IsMember(rel))
                        key = PathRules.Normalize(prefix + @"~mods\" + rel);
                    else if (game.ModRootRelativePath.EndsWith(@"Content\Paks\~mods", StringComparison.OrdinalIgnoreCase) &&
                        rel.StartsWith(@"~mods\", StringComparison.OrdinalIgnoreCase))
                        key = PathRules.Normalize(prefix + rel[6..]);
                }
                cache.TryGetValue(key, out var cached);
                if (cached is not null && (cached.Length != fi.Length || cached.LastWriteUtc.UtcDateTime != fi.LastWriteTimeUtc)) cached = null;
                result.Add(new(file,key,cached));
            }
        }
        if (subset is not null && result.Count != subset.Count) throw new InvalidDataException("A required component file is missing. Refresh the package.");
        if (game is not null && pakMount is not null && !Directory.Exists(Path.Combine(mod.SourcePath, "GameRoot")))
            ValidatePakTargets(result, mod.SourcePath, game, pakMount);
        return result;
    }

    private static FileInfo[] ReadLooseMhwBootstrap(string folder)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // A GameRoot directory is the explicit mapping. Stracker's ordinary archive instead
        // places its bootstrap pair beside nativePC. Only the paired layout implies root files.
        if (Directory.Exists(Path.Combine(folder, "GameRoot"))) return [];
        var proxy = new FileInfo(Path.Combine(folder, "dinput8.dll"));
        var loader = new FileInfo(Path.Combine(folder, "loader.dll"));
        if (!proxy.Exists || !loader.Exists) return [];
        var config = new FileInfo(Path.Combine(folder, "loader-config.json"));
        FileInfo[] files = config.Exists ? [proxy, loader, config] : [proxy, loader];
        foreach (var file in files)
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Recursive source traversal rejected reparse point: {file.FullName}");
        return files;
    }

    private static void ValidatePakTargets(List<ScanCandidate> result, string sourceFolder,
        GameProfile profile, string pakMount)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var mount = "root\\" + pakMount.Replace('/', '\\') + "\\";
        var members = result.Where(item => item.Key.StartsWith(mount, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (members.Length > 0 && !CompleteMountedPayload(members, profile))
            throw new InvalidDataException("Incomplete or unrecognized Unreal Paks content. Review the package before applying.");
        var mirrored = Directory.Exists(Path.Combine(sourceFolder, profile.ModRootRelativePath));
        var additionalLoaderRoots = KnownAdditionalLoaderRoots.Concat(Ue4ssModRoots(profile)).ToArray();
        foreach (var item in result)
        {
            // This key is generated only by the explicit, profile-bound source
            // selection above; it is never a guessed Paks or game-root path.
            if (ManagedIniTarget.IsManagedKey(item.Key)) continue;
            var rel = Path.GetRelativePath(sourceFolder, item.File).Replace('\\', '/');
            if (!item.Key.StartsWith(mount, StringComparison.OrdinalIgnoreCase))
            {
                if (!additionalLoaderRoots.Any(loader => item.Key.StartsWith(
                    "root\\" + loader + "\\", StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(Path.Combine(profile.GameRoot, loader))))
                    throw new InvalidDataException($"'{rel}' is outside the configured loader. Review the package before applying.");
            }
            else if (!mirrored && rel.Contains('/') && !rel.StartsWith("~mods/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unrecognized Paks folder '{rel}'. Review its intended destination before applying.");
        }
        if (result.Select(item => item.Key).Distinct(PathRules.Comparer).Count() != result.Count)
            throw new InvalidDataException("Multiple package files map to the same destination. Review the package before applying.");
    }

    private static bool CompleteMountedPayload(IReadOnlyList<ScanCandidate> members, GameProfile profile)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var containers = members.Where(item => !CnsPackageLayout.IsSidecarTarget(profile, item.Key))
            .Select(item => item.Key).ToArray();
        return containers.Length == 0 ? members.Count > 0 : UnrealPakLayout.Complete(containers);
    }

    private void ValidateCapturedCnsData(IReadOnlyList<ModFileDescriptor> files, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (game is null) return;
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (!CnsPackageLayout.IsSidecarTarget(game, file.Path)) continue;
            var animation = file.Path.EndsWith(".dekani.json", StringComparison.OrdinalIgnoreCase);
            foreach (var identity in CnsManifestInspector.ReadIdentities(blobs.PathFor(file.BlobSha256), animation, ct))
                if (!identities.Add(identity))
                    throw new InvalidDataException("Duplicate CNS record identities within one captured package require review.");
        }
    }

    private async Task<Dictionary<string, ModFileDescriptor>> LoadCacheAsync(string modId, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var result = new Dictionary<string, ModFileDescriptor>(StringComparer.OrdinalIgnoreCase);
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT path,blob_sha256,fast_hash,length,last_write_utc,file_class FROM mod_files WHERE mod_id=$m";
        cmd.Parameters.AddWithValue("$m", modId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var item = new ModFileDescriptor(modId, r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                r.GetInt64(3), DateTimeOffset.Parse(r.GetString(4), CultureInfo.InvariantCulture), Enum.Parse<FileClass>(r.GetString(5)));
            result[item.Path] = item;
        }
        return result;
    }

    private static List<(string root, string prefix)> ResolveRoots(
        string folder, GameProfile? gameProfile, string? boundSource, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"Mod source folder is missing: {folder}");
        var list = new List<(string, string)>();
        if (gameProfile is null || gameProfile.IsMonsterHunterWorld)
        {
            var native = Path.Combine(folder, "nativePC");
            var gameRoot = Path.Combine(folder, "GameRoot");
            if (Directory.Exists(native)) list.Add((native, "nativePC\\"));
            else list.Add((folder, "nativePC\\"));
            if (Directory.Exists(gameRoot)) list.Add((gameRoot, "root\\"));
            return list;
        }

        var explicitRoot=Path.Combine(folder,"GameRoot");
        if(Directory.Exists(explicitRoot))
        {
            list.Add((explicitRoot,"root\\"));
            return list;
        }

        var target=gameProfile.ModRootRelativePath;
        if(string.IsNullOrWhiteSpace(target))
        {
            var package = PlatinumPlayerPairLayout.IsNierLooseDataProfile(gameProfile)
                ? ReadNierPlayerPair(folder, ct) : null;
            list.Add(package is null
                ? (folder,"root\\")
                : (Path.Combine(folder, package.Directory), @"root\data\pl\"));
            return list;
        }

        var targetInPackage=Path.Combine(folder,target);
        var targetIsMirrored=Directory.Exists(targetInPackage);

        // A game can have both a BepInEx plugin loader and an Unreal PAK
        // directory, even when its preferred profile target names just one.
        // Only use another loader root if that same directory is installed in
        // this game's own root. Otherwise refuse the package instead of quietly
        // nesting its payload under an unrelated loader path.
        var ue4ssRoots = Ue4ssModRoots(gameProfile);
        var sideloader = SideloaderZipmod.SupportsProfile(gameProfile) &&
            VerifySideloaderDirectory(Path.Combine(folder, "mods"), gameProfile, ct);
        var additional = KnownAdditionalLoaderRoots.Concat(ue4ssRoots).Concat(sideloader ? ["mods"] : [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(relative => !relative.Equals(target, StringComparison.OrdinalIgnoreCase) &&
                // Never scan both a configured nested target and its ancestor
                // (e.g. Content\\Paks and Content\\Paks\\~mods) as separate providers.
                (!targetIsMirrored ||
                    (!target.StartsWith(relative + "\\", StringComparison.OrdinalIgnoreCase) &&
                     !relative.StartsWith(target + "\\", StringComparison.OrdinalIgnoreCase))) &&
                Directory.Exists(Path.Combine(folder, relative)))
            .ToArray();
        if (additional.Length > 0)
        {
            var scriptRoots = additional.Where(relative =>
                ue4ssRoots.Contains(relative, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (scriptRoots.Length > 1)
                throw new InvalidDataException("Multiple UE4SS working roots in one package require review.");
            var mappedRoots = new List<string>(additional);
            if (targetIsMirrored) mappedRoots.Add(target);

            foreach (var relative in additional)
            {
                if (!(sideloader && PathRules.Comparer.Equals(relative, "mods")) &&
                    !Directory.Exists(Path.Combine(gameProfile.GameRoot, relative)))
                    throw new InvalidDataException(
                        $"Package targets '{relative}', but the registered game does not expose that loader root. Review the game/loader assignment.");
            }

            // Never silently discard a second required payload or deploy an
            // unrecognized companion at game root. The bounded safe traversal
            // validates all components (including reparse points) first.
            var sourceFiles = new List<string>();
            foreach (var file in SafeRecursiveTraversal.Snapshot(folder, ct).Files)
            {
                ct.ThrowIfCancellationRequested();
                if (PathRules.Comparer.Equals(file, boundSource) || IsIgnored(new FileInfo(file))) continue;
                var relativeFile = Path.GetRelativePath(folder, file).Replace('/', '\\');
                if (!mappedRoots.Any(relative => relativeFile.StartsWith(
                        relative + "\\", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException(
                        $"Package contains '{relativeFile}' outside recognized installed loader targets. Review the package layout before deployment.");
                sourceFiles.Add(relativeFile);
            }

            foreach (var scriptRoot in scriptRoots)
                ValidateExplicitUe4ssPackage(gameProfile, scriptRoot, sourceFiles, ct);

            foreach (var relative in mappedRoots)
                list.Add((Path.Combine(folder, relative),
                    "root\\" + GameProfile.NormalizeRelative(relative, false) + "\\"));
            return list;
        }

        if (targetIsMirrored)
        {
            // Preserve the legacy game-relative package layout when no other
            // independently recognized loader root requires validation.
            list.Add((folder, "root\\"));
            return list;
        }

        if (ue4ssRoots.Length > 0)
        {
            var children = new DirectoryInfo(folder).EnumerateFileSystemInfos()
                .Where(entry => !PathRules.Comparer.Equals(entry.FullName, boundSource) &&
                    (entry is not FileInfo file || !IsIgnored(file))).Take(2).ToArray();
            if (children is [DirectoryInfo child] && HasNamedUe4ssLayout(child))
            {
                var installed = ue4ssRoots.Where(root => HasInstalledUe4ssLayout(
                    Path.Combine(gameProfile.GameRoot, root))).ToArray();
                if (installed.Length != 1)
                    throw new InvalidDataException(
                        "This UE4SS package needs exactly one installed loader for the selected game. Check the game's UE4SS installation.");
                var scriptRoot = installed[0];
                var sourceFiles = SafeRecursiveTraversal.Snapshot(child.FullName, ct).Files
                    .Select(file => scriptRoot + "\\" + child.Name + "\\" +
                        Path.GetRelativePath(child.FullName, file).Replace('/', '\\')).ToArray();
                ValidateExplicitUe4ssPackage(gameProfile, scriptRoot, sourceFiles, ct);
                list.Add((child.FullName, "root\\" + scriptRoot + "\\" + child.Name + "\\"));
                return list;
            }
        }

        list.Add((folder,"root\\"+GameProfile.NormalizeRelative(target,true)+"\\"));
        return list;
    }

    private static bool VerifySideloaderDirectory(string folder, GameProfile profile, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!Directory.Exists(folder)) return false;
        var files = SafeRecursiveTraversal.Snapshot(folder, 50_000, ct).Files
            .Where(file => !IsIgnored(new FileInfo(file))).ToArray();
        if (!files.Any(SideloaderZipmod.HasArchiveExtension)) return false;
        if (!files.All(SideloaderZipmod.HasArchiveExtension))
            throw new InvalidDataException("The Sideloader directory mixes intact zipmods with other payloads.");
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            using var input = File.OpenRead(file);
            SideloaderZipmod.VerifyForProfile(input, profile);
        }
        return true;
    }

    /// <summary>
    /// Recognize explicitly mirrored executable-relative UE4SS layouts, not a
    /// bare Mods directory of unknown origin. This is target mapping only:
    /// custom working roots, registration, runtime compatibility and loading
    /// require separate evidence. Never install or replace the framework here.
    /// </summary>
    private static string[] Ue4ssModRoots(GameProfile profile)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return Ue4ssPackageLayout.ModRoots(profile).Select(root => root.Replace('/', '\\')).ToArray();
    }

    private static void ValidateExplicitUe4ssPackage(GameProfile profile, string scriptRoot,
        IReadOnlyList<string> sourceFiles, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var installedMods = Path.Combine(profile.GameRoot, scriptRoot);
        var workingRoot = Path.GetDirectoryName(installedMods)!;
        SafeRecursiveTraversal.EnsureRootIsNotReparse(installedMods);
        SafeRecursiveTraversal.EnsureRootIsNotReparse(workingRoot);
        if (!HasInstalledUe4ssLayout(installedMods))
            throw new InvalidDataException("The explicitly targeted UE4SS directory has no verified framework file layout.");

        // A mod may provide its own enabled.txt, scripts, config and DLLs.
        // A shared Mods/mods.txt (or other loose loader-level file) is not an
        // individual package and cannot be copied over unmanaged registrations.
        var prefix = scriptRoot + "\\";
        var identities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var entrypoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in sourceFiles)
        {
            ct.ThrowIfCancellationRequested();
            if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var relative = file[prefix.Length..];
            var separator = relative.IndexOf('\\');
            if (separator <= 0)
                throw new InvalidDataException("A shared UE4SS registration or loader-level file requires semantic review.");
            var mod = relative[..separator];
            if (!identities.TryAdd(mod, mod) && !identities[mod].Equals(mod, StringComparison.Ordinal))
                throw new InvalidDataException("Case-colliding UE4SS mod identities require review.");
            var member = relative[(separator + 1)..];
            if (Ue4ssPackageLayout.IsSeparatePayload(member))
                throw new InvalidDataException("This UE4SS package contains a separate package payload. Review its layout before import or deployment.");
            if (Ue4ssPackageLayout.IsEntrypoint(mod, member))
                entrypoints.Add(mod);
        }

        if (identities.Count == 0 || identities.Keys.Any(mod => !entrypoints.Contains(mod)))
            throw new InvalidDataException("A UE4SS package has no recognizable entrypoint for one or more mod directories.");
    }

    private static bool HasInstalledUe4ssLayout(string modsRoot)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var workingRoot = Path.GetDirectoryName(modsRoot)!;
        return Directory.Exists(modsRoot) &&
            File.Exists(Path.Combine(workingRoot, "UE4SS.dll")) &&
            File.Exists(Path.Combine(workingRoot, "UE4SS-settings.ini"));
    }

    private static PlatinumPlayerPairLayout? ReadNierPlayerPair(string source, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var files = SafeRecursiveTraversal.Snapshot(source, ct).Files;
        var layout = PlatinumPlayerPairLayout.Read(files.Select(file => Path.GetRelativePath(source, file)));
        if (layout is null) return null;
        Span<byte> header = stackalloc byte[4];
        foreach (var member in new[] { layout.DataFile, layout.TextureFile })
        {
            using var stream = File.OpenRead(Path.Combine(source, member));
            if (stream.Length < header.Length)
                throw new InvalidDataException("A player asset is missing its DAT container header.");
            stream.ReadExactly(header);
            if (!header.SequenceEqual("DAT\0"u8))
                throw new InvalidDataException("A player asset is missing its DAT container header.");
        }
        return layout;
    }

    private static bool IsIgnored(FileInfo f) =>
        f.Name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase) ||
        f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
        f.Name.Equals("readme.txt", StringComparison.OrdinalIgnoreCase) ||
        f.Name.Equals("README.md", StringComparison.OrdinalIgnoreCase) ||
        f.FullName.Contains(Path.DirectorySeparatorChar + "__MACOSX" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
        f.FullName.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private sealed record ScanCandidate(string File,string Key,ModFileDescriptor? Cached, string? Definition = null);
}
