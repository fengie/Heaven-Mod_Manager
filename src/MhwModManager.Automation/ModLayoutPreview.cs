using MhwModManager.Core;
using MhwModManager.Filesystem;

namespace MhwModManager.Automation;

public enum ModLayoutGroupKind
{
    CompanionPattern,
    PartialCompanionPattern,
    PackageReview,
    ArchiveReview,
    Unclassified
}

public sealed record ModLayoutGroup(
    string RelativePath, ModLayoutGroupKind Kind, IReadOnlyList<string> Files, string Reason)
{
    public IReadOnlyList<string> SharedDestinations { get; init; } = [];
}

public sealed record ModLayoutInspection(
    string ProfileId, int FileCount, IReadOnlyList<ModLayoutGroup> Groups);

/// <summary>
/// Read-only, game-contextual inspection of an already bounded file inventory.
/// A companion pattern is a container-level grouping, not proof of an independent
/// mod, compatible selection, correct game identity, or permission to import it.
/// Every observed file belongs to exactly one result, including unknown files.
/// </summary>
public static class ModLayoutPreview
{
    private sealed record LayoutProfile(string Id, string[] GameKeys, string[] Companions);
    private sealed record Bucket(string RelativePath, ModLayoutGroupKind Kind, string Reason, List<string> Files);

    // These are versioned structural conventions, not universal validity rules.
    // Additional games reuse a profile or add a small data entry, not another scanner.
    private static readonly LayoutProfile[] Profiles =
    [
        new("unreal-pak-signature/v1", ["sifu"], [".pak", ".sig"]),
        new("unreal-iostore-companions/v1", ["stellar-blade", "stellarblade"], [".pak", ".utoc", ".ucas"])
    ];

    private static readonly HashSet<string> MetadataNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "mod-intake.json", "mod.json", "manifest.json", "meta.json",
        "manifest.toml", "thunderstore.toml"
    };

    private static readonly HashSet<string> SharedLoaderRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "UE4SS", "BepInEx", "reframework", "MelonLoader", "nativePC", "LogicMods"
    };

    public static ModLayoutInspection Inspect(
        ModBoundaryResult discovery, GameProfile game, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return InspectCore(discovery, game, null, ct);
    }

    // A catalog member can be several folders below its installed package.
    // Only inspection groups these siblings. The intake service must still validate
    // each resulting top-level package before discovering any of its contents.
    public static string InspectionRoot(string home, string sourcePath, GameProfile game,
        IReadOnlyList<GameProfile> registered)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var library = GameModStorage.Resolve(home, game);
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath));
        foreach (var root in new[] { library.InstalledRoot, library.LegacyInstalledRoot })
        {
            var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
            if (!source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var package = Path.Combine(root, source[prefix.Length..].Split(Path.DirectorySeparatorChar)[0]);
            foreach (var profile in registered)
            {
                var live = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile.GameRoot));
                if (live.Equals(package, StringComparison.OrdinalIgnoreCase) ||
                    live.StartsWith(package + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    package.StartsWith(Path.EndsInDirectorySeparator(live) ? live : live + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("A managed package overlaps a live game folder.");
            }
            GameModIntakeService.RefuseReparseComponents(source);
            if (!Directory.Exists(source)) throw new DirectoryNotFoundException("Tracked source folder is missing.");
            return package;
        }
        throw new InvalidDataException("This source is outside the registered installed folders.");
    }

    public static ModLayoutInspection PreviewManagedCollectionLayoutWithEvidence(
        this GameModIntakeService intake, string sourcePath, GameProfile game, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var root = Path.GetFullPath(sourcePath);
        var inventory = intake.PreviewManagedCollection(root, game, ct);
        return InspectCore(inventory, game, root, ct);
    }

    private static ModLayoutInspection InspectCore(ModBoundaryResult discovery, GameProfile game,
        string? managedRoot, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(game);
        var files = discovery.FileInventory ?? throw new InvalidOperationException(
            "The boundary result has no observed file inventory; inspection cannot claim completeness.");
        var held = discovery.Candidates.Where(candidate => candidate.RequiresLayoutReview).Select(DescribeHeldGroup).ToArray();
        var heldFiles = held.SelectMany(group => group.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (heldFiles.Count != held.Sum(group => group.Files.Count) || !heldFiles.IsSubsetOf(files))
            throw new InvalidOperationException("The held layout groups do not match the observed file inventory.");
        var profile = ResolveProfile(game);
        var unrealAdapter = string.Equals(game.AdapterId, "unreal-paks", StringComparison.OrdinalIgnoreCase);
        var useUnrealAdapter = profile is null && unrealAdapter;
        var (scopes, looseUe4ssScopes) = ReviewScopes(files, discovery.SourceName, unrealAdapter, ct);
        var buckets = new Dictionary<string, Bucket>(StringComparer.OrdinalIgnoreCase);
        var mount = unrealAdapter ? UnrealPakLayout.ProjectMount(game.ModRootRelativePath) : null;
        var project = mount?[..mount.IndexOf('/')];
        var wrapper = project is null ? string.Empty : SharedTransportWrapper(files, project);

        if (CnsPackageLayout.SupportsProfile(game))
            AddLooseOutfitScopes(game, files, scopes, heldFiles, wrapper, managedRoot, ct);

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (heldFiles.Contains(file)) continue;
            var gamePath = wrapper.Length == 0 ? file : file[wrapper.Length..];
            if (project is not null && Ue4ssPackageLayout.IsProjectSharedSettingsPath(gamePath, project))
            {
                Add(buckets, file, ModLayoutGroupKind.PackageReview,
                    "Shared UE4SS settings. Compare with the installed loader's settings; other mods may share this file.", file);
                continue;
            }

            var targetKey = @"root\" + gamePath;
            if (CnsPackageLayout.IsLegacySidecarTarget(game, targetKey))
            {
                Add(buckets, Parent(file), ModLayoutGroupKind.PackageReview,
                    "Legacy CNS companion data. Keep the original path and verify the installed CNS version; older definitions can conflict with newer layouts.", file);
                continue;
            }

            if (CnsPackageLayout.IsSidecarTarget(game, targetKey))
            {
                Add(buckets, wrapper + CnsPackageLayout.CategoryRoot(gamePath)!.TrimEnd('/'), ModLayoutGroupKind.PackageReview,
                    "CNS companion data for the selected Stellar Blade profile. Review it with its owning package, required runtime and asset companions.", file);
                continue;
            }

            var scope = FindReviewScope(file, scopes);
            if (scope is not null)
            {
                Add(buckets, scope, ModLayoutGroupKind.PackageReview, scopes[scope], file);
                continue;
            }

            var directory = Parent(file);
            var leaf = file[(file.LastIndexOf('/') + 1)..];
            var dot = leaf.LastIndexOf('.');
            var extension = dot > 0 ? leaf[dot..] : string.Empty;
            if (dot > 0 && (useUnrealAdapter
                    ? UnrealPakLayout.IsMember(leaf)
                    : profile?.Companions.Contains(extension, StringComparer.OrdinalIgnoreCase) == true))
            {
                var stem = leaf[..dot];
                var key = directory.Length == 0 ? stem : directory + "/" + stem;
                Add(buckets, key, ModLayoutGroupKind.CompanionPattern, string.Empty, file);
            }
            else if (IsArchiveExtension(extension))
            {
                Add(buckets, file, ModLayoutGroupKind.ArchiveReview,
                    "Archive boundary only. Its contents were not expanded by this read-only folder preview; use the existing bounded archive importer.", file);
            }
            else if (FindReviewScope(file, looseUe4ssScopes, preferNearest: true) is { } looseScope)
            {
                Add(buckets, looseScope, ModLayoutGroupKind.PackageReview, looseUe4ssScopes[looseScope], file);
            }
            else
            {
                Add(buckets, directory, ModLayoutGroupKind.Unclassified,
                    "Observed files not assigned to a supported companion pattern. They remain visible and unchanged; they are not discarded or declared non-mod files.", file);
            }
        }

        var groups = new List<ModLayoutGroup>(buckets.Count + held.Length);
        groups.AddRange(held);
        foreach (var bucket in buckets.Values)
        {
            ct.ThrowIfCancellationRequested();
            var kind = bucket.Kind;
            var reason = bucket.Reason;
            if (kind == ModLayoutGroupKind.CompanionPattern && profile is not null)
            {
                var extensions = bucket.Files.Select(Path.GetExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = profile.Companions.Where(extension => !extensions.Contains(extension)).ToArray();
                kind = missing.Length == 0 ? ModLayoutGroupKind.CompanionPattern : ModLayoutGroupKind.PartialCompanionPattern;
                reason = missing.Length == 0
                    ? $"Complete filename companion pattern ({profile.Id}). This is not proof of an independently installable mod; variants, shared files and dependencies still require review."
                    : $"Partial filename companion pattern ({profile.Id}); this profile did not observe {string.Join(", ", missing)}. This is not proof that the package is invalid: other supported layouts may differ. Review without guessing or dropping files.";
            }
            else if (kind == ModLayoutGroupKind.CompanionPattern && useUnrealAdapter)
            {
                var complete = UnrealPakLayout.Complete(bucket.Files, singleStem: true);
                kind = complete ? ModLayoutGroupKind.CompanionPattern : ModLayoutGroupKind.PartialCompanionPattern;
                reason = complete
                    ? "The observed filenames form a complete Unreal container pattern. Check dependencies and variants before installing."
                    : "The observed filenames form an incomplete Unreal container pattern. Check the source for the required companion files.";
            }
            groups.Add(new ModLayoutGroup(
                bucket.RelativePath.Length == 0 ? "." : bucket.RelativePath,
                kind, Array.AsReadOnly(bucket.Files.Order(StringComparer.OrdinalIgnoreCase).ToArray()), reason));
        }

        if (groups.Sum(group => group.Files.Count) != files.Count)
            throw new InvalidOperationException("The layout preview did not account for every observed file.");
        return new ModLayoutInspection(profile?.Id ?? (useUnrealAdapter ? "unreal-container-members/v1" : "generic/v1"), files.Count,
            Array.AsReadOnly(groups.OrderBy(group => group.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.Kind).ToArray()));
    }

    internal static ModLayoutGroup DescribeHeldGroup(ModBoundaryCandidate candidate)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var members = candidate.Files ?? throw new InvalidOperationException("A held layout must list its exact members.");
        var transport = members.Count == 1 && members[0] == candidate.RelativePath &&
            IsArchiveExtension(Path.GetExtension(candidate.RelativePath));
        return new(candidate.RelativePath, transport ? ModLayoutGroupKind.ArchiveReview : ModLayoutGroupKind.PackageReview,
            members, candidate.Evidence) { SharedDestinations = candidate.SharedDestinations };
    }

    // A loose CNS definition and one complete trio are a placement candidate.
    // Only the registered managed-source action can read a manifest. No asset is opened.
    private static void AddLooseOutfitScopes(GameProfile game, IReadOnlyList<string> files,
        Dictionary<string, string> scopes, HashSet<string> heldFiles, string wrapper, string? managedRoot, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        const string suffix = ".dekcns.json";
        if (!files.Any(file => file.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))) return;

        var nonLeaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in files)
        {
            ct.ThrowIfCancellationRequested();
            var last = path.LastIndexOf('/');
            if (last < 0) continue;
            nonLeaves.Add(string.Empty);
            for (var slash = path.IndexOf('/'); slash < last; slash = path.IndexOf('/', slash + 1))
                nonLeaves.Add(path[..slash]);
        }

        long remaining = 32L * 1024 * 1024;
        foreach (var leaf in files.GroupBy(Parent, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (nonLeaves.Contains(leaf.Key) || leaf.Count() != 4 ||
                leaf.Any(file => heldFiles.Contains(file) || !Parent(file).Equals(leaf.Key, StringComparison.Ordinal))) continue;
            var assets = leaf.Where(UnrealPakLayout.IsMember).ToArray();
            if (assets.Length != 3 || !UnrealPakLayout.Complete(assets, singleStem: true) ||
                !assets.Any(file => file.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)) ||
                !assets.Any(file => file.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)) ||
                !assets.Any(file => file.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase)) ||
                !leaf.Any(file => file.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(file).Length > suffix.Length)) continue;
            // A wrapper can share a project or framework name without supplying
            // the actual mounted target. Preserve all recognized target layouts.
            var manifest = leaf.Single(file => file.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            if (CnsPackageLayout.IsSidecarTarget(game, @"root\" + manifest[wrapper.Length..]) ||
                FindReviewScope(manifest, scopes) is not null) continue;
            var mounted = ("/" + manifest).LastIndexOf("/SB/Content/Paks/", StringComparison.OrdinalIgnoreCase);
            var hasTarget = mounted >= 0 && CnsPackageLayout.IsSidecarTarget(game, @"root\" + manifest[mounted..]);
            var reason = "Possible CNS outfit. Inspect the managed source to verify the definition.";
            if (managedRoot is not null)
            {
                var file = Path.GetFullPath(Path.Combine(managedRoot, manifest));
                try
                {
                    ct.ThrowIfCancellationRequested();
                    GameModIntakeService.RefuseReparseComponents(file);
                    var length = new FileInfo(file).Length;
                    if (length > remaining)
                        reason = "CNS definition exceeds the remaining inspection budget. Review separately.";
                    else
                    {
                        remaining -= length;
                        var count = CnsManifestInspector.CountOutfits(file, length, ct);
                        reason = $"CNS outfit IDs: {count}. Keep all four files together. " +
                            (hasTarget ? "Keep the original CNS path. " :
                                "Suggested folder: SB/Content/Paks/~mods/CustomNanosuitSystem/Cosmetics. ") +
                            "Check the runtime, assets and conflicts before installing.";
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    reason = "CNS definition unreadable or invalid. Check the original package before choosing a destination.";
                }
            }
            scopes.TryAdd(leaf.Key, reason);
        }
    }

    private static bool IsArchiveExtension(string extension)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".rar", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".7z", StringComparison.OrdinalIgnoreCase);
    }

    private static string SharedTransportWrapper(IReadOnlyList<string> files, string project)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (files.Count == 0) return string.Empty;
        var firstSlash = files[0].IndexOf('/');
        if (firstSlash <= 0 || files[0][..firstSlash].Equals(project, StringComparison.OrdinalIgnoreCase))
            return string.Empty;

        var prefix = files[0][..(firstSlash + 1)];
        return files.All(path => path.StartsWith(prefix, StringComparison.Ordinal) && path.Length > prefix.Length)
            ? prefix : string.Empty;
    }

    private static LayoutProfile? ResolveProfile(GameProfile game)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // The registered game supplies context. Never infer it from a random PAK
        // extension or from the source folder name, and never change routing here.
        var keys = new[] { game.Id, game.NexusGameDomain ?? string.Empty };
        return Profiles.FirstOrDefault(profile => keys.Any(key =>
            profile.GameKeys.Contains(key, StringComparer.OrdinalIgnoreCase)));
    }

    private static (Dictionary<string, string> Explicit, Dictionary<string, string> LooseUe4ss) ReviewScopes(
        IReadOnlyList<string> files, string? sourceName, bool includeLooseUe4ss, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var scopes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var looseUe4ssScopes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var activationRoots = includeLooseUe4ss
            ? files.Where(file => Path.GetFileName(file).Equals("enabled.txt", StringComparison.OrdinalIgnoreCase))
                .Select(Parent).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;
        const string fomod = "fomod/ModuleConfig.xml";
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var leaf = file[(file.LastIndexOf('/') + 1)..];
            if (MetadataNames.Contains(leaf))
                scopes.TryAdd(Parent(file),
                    "Package metadata requires semantic review. Its presence is not permission to split dependent components; the complete subtree is retained together.");
            if (file.Equals(fomod, StringComparison.OrdinalIgnoreCase)
                || file.EndsWith("/" + fomod, StringComparison.OrdinalIgnoreCase))
                scopes[file[..^fomod.Length].TrimEnd('/')] =
                    "FOMOD options and conditional files must be reviewed together; no installer choice was executed or inferred.";

            var package = Parent(Parent(file));
            if (activationRoots?.Contains(package) == true)
            {
                var member = package.Length == 0 ? file : file[(package.Length + 1)..];
                var name = package.Length == 0 ? sourceName ?? string.Empty : Path.GetFileName(package);
                if (Ue4ssPackageLayout.IsEntrypoint(name, member))
                    looseUe4ssScopes.TryAdd(package,
                        "UE4SS entrypoint and activation marker. Keep these files together and verify the game's loader requirements before installing.");
            }

            var parts = file.Split('/');
            for (var index = 0; index < parts.Length - 1; index++)
            {
                if (!SharedLoaderRoots.Contains(parts[index])) continue;
                scopes.TryAdd(string.Join("/", parts.Take(index + 1)),
                    "Shared loader or deployment subtree. Keep its files together for review rather than treating each script, DLL or resource as an independent mod.");
                break;
            }
        }
        return (scopes, looseUe4ssScopes);
    }

    private static string? FindReviewScope(string file, Dictionary<string, string> scopes, bool preferNearest = false)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (scopes.Count == 0) return null;
        // Explicit packages keep their outermost boundary. Loose loader evidence is a
        // fallback, so a nested loose package takes precedence over its ancestor.
        var match = scopes.ContainsKey(string.Empty) ? string.Empty : null;
        if (match is not null && !preferNearest) return match;
        for (var slash = file.IndexOf('/'); slash >= 0; slash = file.IndexOf('/', slash + 1))
        {
            var prefix = file[..slash];
            if (!scopes.ContainsKey(prefix)) continue;
            if (!preferNearest) return prefix;
            match = prefix;
        }
        return match;
    }

    private static string Parent(string file)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var slash = file.LastIndexOf('/');
        return slash < 0 ? string.Empty : file[..slash];
    }

    private static void Add(Dictionary<string, Bucket> buckets, string path,
        ModLayoutGroupKind kind, string reason, string file)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var key = ((int)kind).ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + path;
        if (!buckets.TryGetValue(key, out var bucket))
            buckets.Add(key, bucket = new Bucket(path, kind, reason, []));
        bucket.Files.Add(file);
    }
}
