using MhwModManager.Core;
using MhwModManager.Filesystem;

namespace MhwModManager.Automation;

/// <summary>
/// A filesystem-free, conservative detector of independently installable package boundaries.
/// Names and extensions alone never prove that two loose payload files are separate mods.
/// </summary>
public enum ModBoundaryKind { Folder, Archive, Review, FileSet }

/// <param name="Files">Exact source-relative members for a virtual package; null for physical roots.</param>
/// <param name="SourcePrefix">Collection wrapper to remove from staged game-relative files.</param>
public sealed record ModBoundaryCandidate(
    string RelativePath, ModBoundaryKind Kind, string Evidence, IReadOnlyList<string>? Files = null,
    string? SourcePrefix = null, bool RequiresSelection = false)
{
    public bool RequiresLayoutReview { get; init; }
    public IReadOnlyList<string> SharedDestinations { get; init; } = [];
    public bool AcceptsAuthorInstructions { get; init; }
    internal bool IsUnattributedContainerGroup { get; init; }
}

public sealed record ModBoundaryResult(IReadOnlyList<ModBoundaryCandidate> Candidates)
{
    /// <summary>All observed normalized files, including unresolved and supplementary files.
    /// Null means the caller supplied no inventory; an observed empty folder uses an empty list.</summary>
    public IReadOnlyList<string>? FileInventory { get; init; }
    internal string? SourceName { get; init; }

    public bool NeedsReview
    {
        get
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return Candidates.Any(candidate => candidate.Kind == ModBoundaryKind.Review);
        }
    }
}

/// <summary>
/// Finds package candidates from relative file paths (local folder snapshots or archive manifests).
/// Retains installation-root directories and installer options as one unit, but decomposes verified
/// sibling package roots and nested archives. This class does not read, extract, or mutate files.
/// </summary>
public static class ModBoundaryDiscovery
{
    private const int MaxLevels = 64;
    private const int MaxPaths = 50_000;
    private static readonly HashSet<string> VariantLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "optional", "option", "variant", "alternative", "low", "high", "resolution",
        "hd", "sd", "lite", "performance", "quality", "default"
    };
    private static readonly HashSet<string> LayoutRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "nativePC", "GameRoot", "BepInEx", "reframework", "mods", "plugins",
        "MelonLoader", "UE4SS", "Paks", "Data"
    };
    private static readonly HashSet<string> StrongLoaderRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "nativePC", "BepInEx", "reframework", "MelonLoader", "UE4SS", "GameRoot"
    };
    private static readonly HashSet<string> PackageManifests = new(StringComparer.OrdinalIgnoreCase)
    {
        "mod-intake.json", "mod.json", "manifest.json", "meta.json",
        "manifest.toml", "thunderstore.toml", "modinfo.json", "dmm_pack.json"
    };

    public static bool RequiresGlobalArchiveIntake(
        ArchiveInspection inspection, string sourceName, GameProfile game, bool hasFomod)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (SideloaderZipmod.HasArchiveLayout(inspection)) return true;
        var entries = inspection.Entries.Where(entry => !entry.IsDirectory).Select(entry => entry.Key).ToArray();
        // The local installer and named UE4SS shortcuts bypass the game classifier.
        if (ManagerDistributionLayout.Directories(entries).Any()) return true;
        var boundaries = Discover(entries, sourceName);
        if (boundaries.Candidates is [ { Kind: ModBoundaryKind.Folder } candidate ])
        {
            var prefix = candidate.RelativePath == "." ? "" : candidate.RelativePath + "/";
            var members = entries.Select(path => path.Replace('\\', '/'))
                .Where(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(path => path[prefix.Length..]).ToArray();
            // These layouts need the global route to verify the target or ask which game owns the package.
            if (UnrealMovieLayout.Read(members) is not null || PlatinumPlayerPairLayout.Read(members) is not null) return true;
            var payload = members.Where(path => !IsSupplementary(path)).ToArray();
            // The ordinary archive importer removes one wrapper and assumes the
            // active game. Use the discovered boundary for recognized layouts
            // whenever that shortcut would retain wrappers or choose the wrong game.
            var wrapped = prefix.Length != 0;
            if (payload.Any(path => path.StartsWith("nativePC/", StringComparison.OrdinalIgnoreCase)) ||
                MhwNativePcArmorLayout.IsPackage(payload))
                return wrapped || !game.IsMonsterHunterWorld;

            var projectMount = payload.Where(UnrealPakLayout.IsMember)
                .Select(UnrealPakLayout.ProjectMount).FirstOrDefault(mount => mount is not null);
            if (projectMount is not null)
                return wrapped || !PathRules.Comparer.Equals(projectMount,
                    UnrealPakLayout.ProjectMount(game.ModRootRelativePath));
        }
        return boundaries.Candidates.Count > 1 ||
            boundaries.Candidates.Any(candidate => candidate.Kind == ModBoundaryKind.Archive) ||
            (!hasFomod && boundaries.NeedsReview && !CanImportNamedUe4ssArchive(inspection, game, entries));
    }

    internal static bool CanImportNamedUe4ssArchive(
        ArchiveInspection inspection, GameProfile game, string[] entries)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (inspection.HasSuspiciousPaths || game.AdapterId != "unreal-paks" || entries.Length == 0)
            return false;

        var files = entries.Select(path => path.Replace('\\', '/')).ToArray();
        var separator = files[0].IndexOf('/');
        if (separator <= 0) return false;
        var root = files[0][..separator];
        var prefix = root + "/";
        if (LayoutRoots.Contains(root) || HasCaseCollidingDirectories(files) ||
            inspection.Entries.Where(entry => entry.IsDirectory)
                .Select(entry => entry.Key.Replace('\\', '/').TrimEnd('/'))
                .Any(path => path != root && !path.StartsWith(prefix, StringComparison.Ordinal)) ||
            files.Any(path => !path.StartsWith(prefix, StringComparison.Ordinal) ||
                Ue4ssPackageLayout.IsSeparatePayload(path)))
            return false;

        var members = files.Select(path => path[prefix.Length..]).ToArray();
        return members.Contains("enabled.txt", StringComparer.OrdinalIgnoreCase) &&
            members.Any(path => Ue4ssPackageLayout.IsEntrypoint(root, path));
    }

    public static ModBoundaryResult Discover(IEnumerable<string> relativeFilePaths, string? sourceName = null)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(relativeFilePaths);
        var paths = new List<string>();
        foreach (var original in relativeFilePaths)
        {
            if (string.IsNullOrWhiteSpace(original)) continue;
            var path = original.Replace('\\', '/').TrimEnd('/');
            if (path.StartsWith('/') || path.Split('/').Any(part =>
                    part is "" or "." or ".." || part.Contains(':')))
                throw new InvalidDataException("Invalid package-relative path in mod boundary discovery.");
            paths.Add(path);
            if (paths.Count > MaxPaths)
                throw new InvalidDataException("The mod discovery file-count budget was exceeded.");
        }
        var files = paths.Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length != paths.Count)
            throw new InvalidDataException("Duplicate or case-colliding mod file paths require review.");
        var candidates = Analyze(files, "", 0, sourceName);
        // Keep independent siblings available when one folder contains the application.
        var unsafeRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in ManagerDistributionLayout.Directories(files))
        {
            unsafeRoots.Add(".");
            var depth = 0;
            for (var i = 0; i < directory.Length && depth <= MaxLevels; i++)
            {
                if (directory[i] != '/') continue;
                unsafeRoots.Add(directory[..i]);
                depth++;
            }
        }
        if (unsafeRoots.Count > 0)
            candidates = candidates.Select(candidate =>
                candidate.Kind == ModBoundaryKind.Folder && unsafeRoots.Contains(candidate.RelativePath)
                    ? new ModBoundaryCandidate(candidate.RelativePath, ModBoundaryKind.Review,
                        ManagerDistributionLayout.Reason, RequiresSelection: true)
                    : candidate).ToArray();
        return new(candidates)
        {
            FileInventory = Array.AsReadOnly(files),
            SourceName = sourceName
        };
    }

    private static IReadOnlyList<ModBoundaryCandidate> Analyze(string[] relative, string prefix, int depth, string? sourceName)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (depth > MaxLevels)
            return Review(prefix, "Package nesting exceeds the safe discovery depth.");

        if (relative.Length == 0) return [];

        // Partition each directory's already-scoped paths once. Repeatedly searching
        // the entire original inventory for each sibling would become quadratic on
        // thousands of mods and would stall the WPF import of large collections.
        var directFiles = new List<string>();
        var children = new Dictionary<string, (string Name, List<string> Files, bool HasCaseVariants)>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var path in relative)
        {
            var slash = path.IndexOf('/');
            if (slash < 0)
            {
                directFiles.Add(path);
                continue;
            }
            var directory = path[..slash];
            if (!children.TryGetValue(directory, out var child))
                children.Add(directory, child = (directory, [], false));
            else if (!child.HasCaseVariants && !string.Equals(child.Name, directory, StringComparison.Ordinal))
            {
                child.HasCaseVariants = true;
                children[directory] = child;
            }
            child.Files.Add(path[(slash + 1)..]);
        }
        var directories = children.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray();

        // A PAZ/PAMT set is one transport unit only with its own matching
        // archive index. Keep its exact bytes together for staging; this is NOT
        // permission to rewrite vanilla archives or meta/0.papgt.
        if (IsPearlAbyssArchiveSet(relative))
            return [new(Display(prefix), ModBoundaryKind.Folder,
                "One PAZ/PAMT archive set; live loader compatibility requires review.")];

        if (relative.Any(path => path.StartsWith("fomod/", StringComparison.OrdinalIgnoreCase)
            && IsFomodConfiguration(path)))
            return Review(prefix, "Installer options must be selected; never split FOMOD variants.");

        // Leave an authored main/optional layout intact until intake can
        // validate its instructions and actual file relationships.
        if (directories.Any(directory => directory.StartsWith("Main File", StringComparison.OrdinalIgnoreCase)) &&
            directories.Any(directory => directory.StartsWith("Optional File", StringComparison.OrdinalIgnoreCase)) &&
            directories.All(directory => IsAuthoredPartDirectory(directory) || IsSupplementaryDirectory(directory)))
        {
            // Windows extraction can combine differently cased directories even
            // when every full entry path is unique. Check the original hierarchy.
            if (HasCaseCollidingDirectories(relative, authoredPartsOnly: true))
                return Review(prefix, "Authored component directory names collide by case. Review the original package.");
            return
            [
                new(Display(prefix), ModBoundaryKind.Review,
                    "Main and optional files require authored relationship verification.", RequiresSelection: true)
                {
                    AcceptsAuthorInstructions = directFiles.All(file =>
                        PathRules.Comparer.Equals(file, "mod-intake.json") || AuthoredPackageFamily.IsPackageNote(file))
                }
            ];
        }

        var opposites = directories.Select(directory => (directory, option: UnrealPakLayout.ContrastOption(directory)))
            .Where(pair => pair.option.HasValue)
            .GroupBy(pair => pair.option!.Value.Feature, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(pair => pair.option!.Value.Enabled).Distinct().Count() == 2)
            .SelectMany(group => group.Select(pair => pair.directory)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (opposites.Count > 1 && directories.All(directory =>
                opposites.Contains(directory) || IsSupplementaryDirectory(directory)))
            return Review(prefix, "Choose between complementary variants of one package.", requiresSelection: true);

        var archived = directFiles.Where(IsArchive).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var otherFiles = directFiles.Where(file => !IsArchive(file) && !IsSupplementary(file)).ToArray();
        if (relative.Any(SideloaderZipmod.IsContainerPath) &&
            relative.All(path => SideloaderZipmod.IsContainerPath(path) || IsSupplementary(path)))
            return relative.Where(SideloaderZipmod.IsContainerPath)
                .Select(path => new ModBoundaryCandidate(Join(prefix, path),
                    ModBoundaryKind.Archive, "One intact Sideloader package.")).ToArray();

        if (PlatinumPlayerPairLayout.Read(relative) is not null)
            return [new(Display(prefix), ModBoundaryKind.Folder, "One paired Platinum player-asset package.")];

        if (children.ContainsKey("pl") && MhwNativePcArmorLayout.IsPackage(relative.Where(path => !IsSupplementary(path))))
            return HasCaseCollidingDirectories(relative)
                ? Review(prefix, "Monster Hunter: World armor directories collide by case.")
                : [new(Display(prefix), ModBoundaryKind.Folder, "One Monster Hunter: World armor package relative to nativePC.")];

        // A project-qualified shared Paks folder can contain several complete
        // pak/utoc/ucas bundles. Carry the exact members as virtual package boundaries.
        // Never apply this split inside a named mod's own deployment layout.
        var scriptPackages = DiscoverProjectUe4ssPackages(relative, prefix, sourceName);
        if (scriptPackages is not null) return scriptPackages;

        var cnsPackages = DiscoverCnsPackages(relative, prefix, sourceName);
        if (cnsPackages is not null) return cnsPackages;

        var pakGroups = DiscoverSharedPakGroups(relative, prefix, sourceName);
        if (pakGroups is not null) return pakGroups;

        // A named mod containing SB/Content/Paks is one installable unit. In particular,
        // don't descend into Content or Paks and strip the required SB deployment prefix.
        if (HasStellarBladeLayout(relative))
        {
            if (relative.Any(IsArchive) || relative.Any(IsFomodConfiguration) ||
                directories.Any(directory => !directory.Equals("SB", StringComparison.OrdinalIgnoreCase)
                    && !IsSupplementaryDirectory(directory)))
                return Review(prefix, "Stellar Blade deployment layout conflicts with another package or installer.");
            return [new(Display(prefix), ModBoundaryKind.Folder, "One Stellar Blade deployment layout.")];
        }

        if (UnrealMovieLayout.ContainsMirror(relative))
            return UnrealMovieLayout.Read(relative) is not null && !HasCaseCollidingDirectories(relative)
                ? [new(Display(prefix), ModBoundaryKind.Folder, "One project-qualified Unreal movie replacement package.")]
                : Review(prefix, "Project Movies layout contains unmapped files, mixed payloads or colliding directories.");

        var mounts = relative.Where(UnrealPakLayout.IsMember)
            .Select(UnrealPakLayout.ProjectMount).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (mounts.Length > 0)
        {
            var payload = relative.Where(path => !IsSupplementary(path) || UnrealPakLayout.IsMember(path))
                .Where(path => !IsPackageManifest(path)).ToArray();
            if (mounts.Length != 1 || payload.Any(path =>
                    !path.StartsWith(mounts[0] + "/", StringComparison.OrdinalIgnoreCase)) ||
                !UnrealPakLayout.Complete(payload))
                return Review(prefix, "Project Paks layout has incomplete companions or conflicting files.");
            return [new(Display(prefix), ModBoundaryKind.Folder, "One project-qualified Unreal Paks layout.")];
        }

        // Known installation roots cannot safely be separated from another
        // explicitly packaged sibling. Keep that conflicting tree in review
        // rather than installing a partial nativePC/BepInEx/UE4SS payload.
        if (directories.Any(StrongLoaderRoots.Contains))
        {
            if (relative.Any(IsLoaderTransport))
                return ReviewLoaderAndTransport(relative, prefix);
            if (relative.Any(IsArchive))
                return Review(prefix, "Independent packages conflict with a shared loader root.");
            if (directories.Where(d => !StrongLoaderRoots.Contains(d)).Any(d => HasExplicitChildPackageEvidence(relative, d)))
                return ReviewNativePcRoots(relative, prefix) ??
                    Review(prefix, "Independent packages conflict with a shared loader root.");

            // Do not strip BepInEx/nativePC/UE4SS from nested child packages.
            // Re-rooting those packages safely needs a game-specific adapter;
            // preserve an unambiguous single root and review any multiple roots.
            if (HasAtLeastIndependentPackageRoots(relative, 2))
                return Review(prefix, "Multiple packages under one loader root require layout-preserving review.");
            return [new(Display(prefix), ModBoundaryKind.Folder, "One game installation root.")];
        }

        // A directory named Mods/Paks/etc can also be a wrapper around hundreds of
        // independently packaged mods. Inspect structural package evidence beneath
        // wrappers before collapsing the whole subtree into a single installation root.
        var independentRoots = HasAtLeastIndependentPackageRoots(relative, 2);
        var hasPackageRootEvidence = independentRoots || HasAtLeastIndependentPackageRoots(relative, 1);
        if (directories.Any(directory => LayoutRoots.Contains(directory)) && !hasPackageRootEvidence)
        {
            if (archived.Length > 0 ||
                directories.Where(directory => !LayoutRoots.Contains(directory))
                    .Any(directory => HasExplicitChildPackageEvidence(relative, directory)))
                return Review(prefix, "Independent package evidence conflicts with a shared loader root.");
            return [new(Display(prefix), ModBoundaryKind.Folder, "One game installation root.")];
        }

        // A declared target game does not establish whether several loose containers
        // are alternatives or co-required. Preserve the set as one reviewable source.
        if (directories.Length == 0 && archived.Length == 0)
        {
            var containers = otherFiles.Where(file => !IsPackageManifest(file)).ToArray();
            if (containers.Length > 1 && containers.All(UnrealPakLayout.IsMember) &&
                containers.Select(Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
                return [new(Display(prefix), ModBoundaryKind.Review, "Multiple container stems share one source; review their package choices.",
                    RequiresSelection: true) { IsUnattributedContainerGroup = true }];
        }

        if (directFiles.Any(file => IsPackageManifest(file)))
        {
            if (relative.Any(IsArchive))
                return Review(prefix, "Package manifest with nested archives needs review.");
            if (directFiles.Any(UnrealPakLayout.IsMember) &&
                relative.Any(path => path.Contains('/') && UnrealPakLayout.IsMember(path)))
                return Review(prefix, "The declared package combines root containers with nested components. Review the layout together.",
                    requiresSelection: true);
            return [new(Display(prefix), ModBoundaryKind.Folder, "One explicit package manifest.")];
        }

        // Anonymous loose DLL/PAK/DDS files cannot be confidently separated or auto-installed.
        // A stray file at a *collection* root must not conceal proven independent
        // package descendants. Keep the loose payload in review without publishing it.
        if (directories.Length > 0 && otherFiles.Any(UnrealPakLayout.IsMember) &&
            UnrealPakLayout.HasBundledEditorProject(relative))
            return [new(Display(prefix), ModBoundaryKind.Folder, "One finished Unreal package with its editor project.")];

        // A direct archive is itself an independent package. One proven child
        // root beside it must count toward the same collection boundary.
        var reviewUnattributedFiles = otherFiles.Length > 0 && directories.Length > 0
            && (independentRoots || (archived.Length > 0 && hasPackageRootEvidence));
        var discoverArchivesOnly = otherFiles.Length > 0 && !reviewUnattributedFiles;
        if (discoverArchivesOnly && directories.Length == 0 && archived.Length == 0)
        {
            if (otherFiles.Any(UnrealPakLayout.IsMember))
                return UnrealPakLayout.Complete(otherFiles, singleStem: true)
                    ? [new(Display(prefix), ModBoundaryKind.Folder, "One complete Unreal container set.")]
                    : Review(prefix, "Unreal container companions are incomplete or ambiguous.");

            if (otherFiles.Length == 1)
                return [new(Display(prefix), ModBoundaryKind.Folder, "One root-level payload.")];

            return Review(prefix, "Loose files have no proven independent mod boundaries.");
        }

        var meaningfulDirectories = directories.Where(directory => !IsSupplementaryDirectory(directory)
            || children[directory].Files.Any(path => !IsSupplementary(path))).ToArray();

        // Alternate settings for one authored package may each contain a complete
        // container. A documented set of sibling values for the same parameter is
        // a choice, even when additional companion folders share its package root.
        if (directFiles.Any(ManagedCollectionNotes.IsNote) &&
            meaningfulDirectories.Select(ChoiceParameter).OfType<string>()
                .GroupBy(parameter => parameter, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() >= 2) &&
            relative.All(path => ManagedCollectionNotes.IsNote(path) || IsSupplementary(path) || UnrealPakLayout.IsMember(path)))
            return Review(prefix, "Documented alternative settings need selection as one package.", requiresSelection: true);

        // Only siblings with matching package identity, after stripping known
        // variant tokens, are potential alternatives. One ordinary "High Heels"
        // mod must not suppress an unrelated hundred-mod collection.
        var ambiguousVariants = meaningfulDirectories
            .GroupBy(VariantFamily, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1 && group.Any(LooksLikeVariant))
            .SelectMany(group => group)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        ambiguousVariants.UnionWith(opposites);
        if (ambiguousVariants.Count == meaningfulDirectories.Length
            && meaningfulDirectories.Length > 1
            && meaningfulDirectories.Select(VariantFamily)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
            return Review(prefix, "Potential mutually exclusive variants need review as one package.", requiresSelection: true);

        var candidates = new List<ModBoundaryCandidate>();
        if (reviewUnattributedFiles)
        {
            var examples = string.Join(", ", otherFiles.Take(3).Select(file => file.Length <= 100 ? file : file[..100] + "..."));
            candidates.AddRange(Review(prefix, $"Unattributed collection-level loose files ({otherFiles.Length}): {examples}. Review their intended package."));
        }
        if (discoverArchivesOnly && archived.Length > 0 && otherFiles.Length == 1 && meaningfulDirectories.Length == 0)
            candidates.Add(new(Join(prefix, otherFiles[0]), ModBoundaryKind.Review,
                "Manager could not establish which mod this loose file belongs to. The recognized archives are handled separately."));
        else if (discoverArchivesOnly)
            candidates.AddRange(Review(prefix, "Unattributed loose files and unproven nested folders remain outside automatic import."));
        foreach (var archive in archived)
            candidates.Add(new(Join(prefix, archive), ModBoundaryKind.Archive, "Independent nested archive."));

        foreach (var directory in meaningfulDirectories)
        {
            var child = Join(prefix, directory);
            var inventory = children[directory];
            // A nested archive has its own byte boundary. Continue through
            // wrappers while keeping unresolved loose and extracted files in review.
            if (discoverArchivesOnly && !inventory.Files.Any(IsArchive))
                continue;
            if (inventory.HasCaseVariants)
            {
                candidates.AddRange(Review(child, "Sibling package directory names collide by case. Review the original files."));
                continue;
            }
            if (ambiguousVariants.Contains(directory))
            {
                candidates.AddRange(Review(child, "Package variants share an identity with a sibling; choose the intended option.", requiresSelection: true));
                continue;
            }
            var found = Analyze(inventory.Files.ToArray(), child, depth + 1, sourceName);
            // Preserve independent siblings when one child needs review. The review
            // candidate is reported separately and never auto-installed.
            candidates.AddRange(discoverArchivesOnly
                ? found.Where(candidate => candidate.Kind is ModBoundaryKind.Archive or ModBoundaryKind.Review)
                : found);
        }

        // A collection is only separated when each candidate is structurally independent.
        return candidates;
    }

    private static bool IsAuthoredPartDirectory(string directory)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return directory.StartsWith("Main File", StringComparison.OrdinalIgnoreCase) ||
            directory.StartsWith("Optional File", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasCaseCollidingDirectories(IEnumerable<string> relativePaths, bool authoredPartsOnly = false)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var observed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in relativePaths)
        {
            var firstSlash = path.IndexOf('/');
            if (firstSlash <= 0) continue;
            for (var slash = path.LastIndexOf('/'); slash >= firstSlash; slash = path.LastIndexOf('/', slash - 1))
            {
                var directory = path[..slash];
                if (observed.TryAdd(directory, directory)) continue;
                if (!string.Equals(observed[directory], directory, StringComparison.Ordinal) &&
                    (!authoredPartsOnly || IsAuthoredPartDirectory(path[..firstSlash])))
                    return true;
                // A previously visited directory already contributed its
                // ancestors. Do not walk them again for every leaf file.
                break;
            }
        }
        return false;
    }

    private static bool HasStellarBladeLayout(string[] relativePaths)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return relativePaths.Any(path =>
            path.StartsWith("SB/Content/Paks/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A loader-labelled collection wrapper is bypassed when one or more
    /// nested package roots have verified structural evidence. One nested
    /// package also must be unwrapped; otherwise its source collection
    /// wrapper becomes part of the installed deployment layout.
    /// </summary>
    private static bool HasAtLeastIndependentPackageRoots(string[] relativePaths, int minimumCount)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in relativePaths)
        {
            // Distinct archives nested below a loader-named collection are
            // independent inspectable packages. Do not classify their enclosing
            // Mods/Paks folder as one package before we reach these archives.
            if (path.Contains('/') && IsArchive(path))
            {
                roots.Add(path);
                if (roots.Count >= minimumCount) return true;
            }
            var segments = path.Split('/');
            // A container below a named child of a collection needs its own
            // inspection, including a review result for orphaned companions.
            if (segments.Length >= 2 && UnrealPakLayout.IsMember(path) &&
                !segments.Contains("Content", StringComparer.OrdinalIgnoreCase) &&
                !segments.Contains("~mods", StringComparer.OrdinalIgnoreCase) &&
                !segments.Any(StrongLoaderRoots.Contains))
            {
                roots.Add(string.Join("/", segments.Take(segments.Length - 1)));
                if (roots.Count >= minimumCount) return true;
            }
            if (segments.Length > 1 && IsPackageManifest(segments[^1]))
            {
                roots.Add(string.Join("/", segments.Take(segments.Length - 1)));
                if (roots.Count >= minimumCount) return true;
            }
            for (var i = 1; i < segments.Length - 1; i++)
            {
                var segment = segments[i];
                var isProjectMount = UnrealPakLayout.IsMember(path)
                    && i + 2 < segments.Length
                    && segments[i + 1].Equals("Content", StringComparison.OrdinalIgnoreCase)
                    && segments[i + 2].Equals("Paks", StringComparison.OrdinalIgnoreCase);
                var isLoader = segment.Equals("nativePC", StringComparison.OrdinalIgnoreCase)
                    || segment.Equals("BepInEx", StringComparison.OrdinalIgnoreCase)
                    || segment.Equals("reframework", StringComparison.OrdinalIgnoreCase)
                    || segment.Equals("MelonLoader", StringComparison.OrdinalIgnoreCase)
                    || segment.Equals("UE4SS", StringComparison.OrdinalIgnoreCase);
                if (!isProjectMount && !isLoader) continue;
                roots.Add(string.Join("/", segments.Take(i)));
                if (roots.Count >= minimumCount) return true;
                break;
            }
        }
        return false;
    }

    /// <summary>Recognize documented CNS data and its own container set together.
    /// Explicit collections can split independently named children, never infer
    /// an unbound association from a common category or container filename.</summary>
    private static IReadOnlyList<ModBoundaryCandidate>? DiscoverCnsPackages(
        string[] relativePaths, string prefix, string? sourceName)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (relativePaths.Any(IsPackageManifest)) return null;
        var payload = relativePaths.Where(path => !IsSupplementary(path) ||
            UnrealPakLayout.IsMember(path) || CnsPackageLayout.IsSidecarPath(path)).ToArray();
        if (!payload.Any(CnsPackageLayout.IsSidecarPath) ||
            payload.Any(path => CnsPackageLayout.CategoryRoot(path) is null)) return null;

        var collection = prefix.Length == 0
            ? sourceName is null || IsCollectionWrapper(sourceName)
            : IsCollectionWrapper(prefix);
        if (!collection)
            return CompleteCnsGroup(payload, singleStem: false)
                ? [new(Display(prefix), ModBoundaryKind.Folder, "One authored CNS data and asset package; validate its contents during capture.")]
                : Review(prefix, "CNS package includes incomplete, case-colliding or unsupported companions.");

        var groups = payload.Select(path =>
        {
            var category = CnsPackageLayout.CategoryRoot(path)!;
            var remainder = path[category.Length..];
            var slash = remainder.IndexOf('/');
            return (Path: path, Root: slash > 0 ? category + remainder[..slash] : category.TrimEnd('/'),
                Named: slash > 0);
        }).GroupBy(item => item.Root, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        var names = groups.Select(group => group.Key[(group.Key.LastIndexOf('/') + 1)..]).ToArray();
        var dependent = names.Where(LooksLikeDependentOrVariant).Select(PakFamily)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var choices = names.Select(name => (Name: name, Option: UnrealPakLayout.ContrastOption(name)))
            .Where(item => item.Option.HasValue)
            .GroupBy(item => item.Option!.Value.Feature, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(item => item.Option!.Value.Enabled).Distinct().Count() > 1)
            .SelectMany(group => group.Select(item => item.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var result = new List<ModBoundaryCandidate>();
        foreach (var group in groups)
        {
            var files = group.Select(item => item.Path).ToArray();
            var name = group.Key[(group.Key.LastIndexOf('/') + 1)..];
            var independent = group.All(item => item.Named && item.Root.Equals(group.Key, StringComparison.Ordinal)) &&
                !dependent.Contains(PakFamily(name)) && !choices.Contains(name) &&
                CompleteCnsGroup(files, singleStem: true);
            result.Add(new(Join(prefix, group.Key),
                independent ? ModBoundaryKind.FileSet : ModBoundaryKind.Review,
                independent ? "Named CNS child with attributable data and complete companions; validate actual data during capture."
                    : "Unbound, incomplete, related, case-colliding or unsupported CNS collection member needs review.",
                files.Select(path => Join(prefix, path)).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                prefix.Length == 0 ? null : prefix));
        }
        return result;
    }

    private static bool CompleteCnsGroup(string[] files, bool singleStem)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (HasCaseCollidingDirectories(files) || !files.Any(CnsPackageLayout.IsSidecarPath) ||
            files.Any(path => !CnsPackageLayout.IsSidecarPath(path) && !UnrealPakLayout.IsMember(path)))
            return false;
        var containers = files.Where(UnrealPakLayout.IsMember).ToArray();
        return containers.Length == 0 || UnrealPakLayout.Complete(containers, singleStem);
    }

    /// <summary>
    /// Only distinct complete IoStore sets immediately inside a project-qualified
    /// shared ~mods directory are individually staged. One mod wrapped in
    /// its own named folder is not decomposed, and non-triplet/variant packages
    /// remain under review rather than publishing incomplete pieces.
    /// </summary>
    private static IReadOnlyList<ModBoundaryCandidate>? DiscoverSharedPakGroups(
        string[] relativePaths, string prefix, string? sourceName)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // A root manifest declares one authored package, even in a folder called Collection.
        if (relativePaths.Any(IsPackageManifest)) return null;
        var mounts = relativePaths.Where(UnrealPakLayout.IsMember)
            .Select(UnrealPakLayout.ProjectMount).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if (mounts.Length != 1) return null;
        var sharedRoot = mounts[0] + "/~mods/";
        var pakPaths = relativePaths.Where(path =>
            path.StartsWith(sharedRoot, StringComparison.OrdinalIgnoreCase)
            && !IsSupplementary(path)).ToArray();
        if (pakPaths.Length < 2) return null;

        var nonSupplementary = relativePaths.Where(path => !IsSupplementary(path)).ToArray();

        // An explicit collection can preserve project-qualified named children
        // without stripping the loader mount or treating every container as a mod.
        if (pakPaths.Any(path => path[sharedRoot.Length..].Contains('/')))
            return DiscoverNestedSharedPakGroups(relativePaths, prefix, sourceName, sharedRoot);

        var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in pakPaths)
        {
            var leaf = path[sharedRoot.Length..];
            if (leaf.Length == 0)
                return Review(prefix, "Empty Unreal PAK member name requires review.");
            if (!UnrealPakLayout.IsMember(leaf))
                return Review(prefix, "Non-container payload is mixed with the Unreal bundle.");
            var stem = Path.GetFileNameWithoutExtension(leaf);
            if (!groups.TryGetValue(stem, out var members))
                groups.Add(stem, members = []);
            members.Add(path);
        }
        if (groups.Count < 2) return null;
        if (nonSupplementary.Any(path =>
                !path.StartsWith(sharedRoot, StringComparison.OrdinalIgnoreCase)))
            return Review(prefix, "Multiple PAK groups are coupled to unrelated package files and need review.");
        // A single incomplete group or a labelled patch/variant must not suppress
        // unrelated complete mods in a collection. Hold every member of a
        // potentially dependent family together, including its unlabelled base.
        var reviewFamilies = groups.Keys.Where(LooksLikeDependentOrVariant)
            .Select(PakFamily).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Multiple complete chunks inside a named mod can be co-required. Only
        // an explicit shared collection may decompose unrelated complete sets.
        var isExplicitCollection = prefix.Length == 0
            ? sourceName is null || IsCollectionWrapper(sourceName)
            : IsCollectionWrapper(prefix);
        if (!isExplicitCollection && prefix.Length == 0 && sourceName is not null)
        {
            if (groups.Values.All(members => UnrealPakLayout.Complete(members, singleStem: true)) &&
                groups.Values.All(members => members.Any(file => file.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase))) &&
                reviewFamilies.Count == 0)
                return [new(Display(prefix), ModBoundaryKind.Folder, "One authored multi-container package.")];
            return Review(prefix, "One authored package has incomplete or potentially alternative container sets.");
        }
        return groups.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair =>
            {
                var complete = pair.Value.Any(file => file.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)) &&
                    UnrealPakLayout.Complete(pair.Value, singleStem: true);
                var dependent = reviewFamilies.Contains(PakFamily(pair.Key));
                var kind = isExplicitCollection && complete && !dependent
                    ? ModBoundaryKind.FileSet : ModBoundaryKind.Review;
                var evidence = !complete ? "PAK bundle lacks a proven complete companion set."
                    : dependent ? "Related main, patch or variant PAK packages need manual selection."
                    : !isExplicitCollection ? "Multiple chunks in a named mod need dependency review before splitting."
                    : "Complete independent Unreal IoStore companion group.";
                return new ModBoundaryCandidate(Join(prefix, sharedRoot + pair.Key),
                    kind, evidence,
                    pair.Value.Select(path => Join(prefix, path))
                        .Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                    prefix.Length == 0 ? null : prefix);
            }).ToArray();
    }

    /// <summary>
    /// Explicit project-qualified collections can hold named children whose exact
    /// same-stem container sets remain atomic. Unknown sidecars, multiple stems,
    /// conflicting casing and variants remain reviewable without hiding siblings.
    /// No inference from these boundaries authorizes runtime compatibility.
    /// </summary>
    private static IReadOnlyList<ModBoundaryCandidate> DiscoverNestedSharedPakGroups(
        string[] relativePaths, string prefix, string? sourceName, string sharedRoot)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var isExplicitCollection = prefix.Length == 0
            ? sourceName is null || IsCollectionWrapper(sourceName)
            : IsCollectionWrapper(prefix);
        if (!isExplicitCollection)
            return Review(prefix, "Nested containers in a named mod require authored package-boundary review.");

        var payload = relativePaths.Where(path => UnrealPakLayout.IsMember(path) || !IsSupplementary(path)).ToArray();
        if (payload.Any(path => !path.StartsWith(sharedRoot, StringComparison.OrdinalIgnoreCase)))
            return Review(prefix, "Shared mod collection includes files outside its Unreal mount.");
        if (payload.Any(path => !path[sharedRoot.Length..].Contains('/') && !UnrealPakLayout.IsMember(path)))
            return Review(prefix, "Unattributed collection-level payload may be required by the nested mods.");

        var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in payload)
        {
            var member = path[sharedRoot.Length..];
            var slash = member.IndexOf('/');
            var key = slash >= 0 ? member[..slash] : Path.GetFileNameWithoutExtension(member);
            if (!groups.TryGetValue(key, out var files))
                groups.Add(key, files = []);
            files.Add(path);
        }
        // Both a folder identity and a container identity can express a variant
        // or an authored dependency. Hold potentially related groups together.
        var identities = groups.Keys.Concat(payload.Where(UnrealPakLayout.IsMember)
            .Select(path => Path.GetFileNameWithoutExtension(path)));
        var reviewFamilies = identities.Where(LooksLikeDependentOrVariant)
            .Select(PakFamily).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var oppositeChoices = groups.Keys.Select(name => (name, option: UnrealPakLayout.ContrastOption(name)))
            .Where(pair => pair.option.HasValue)
            .GroupBy(pair => pair.option!.Value.Feature, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(pair => pair.option!.Value.Enabled).Distinct().Count() == 2)
            .SelectMany(group => group.Select(pair => pair.name)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidates = new List<ModBoundaryCandidate>();
        foreach (var (name, files) in groups.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            var nested = files.All(path => path[sharedRoot.Length..].Contains('/'));
            var flat = files.All(path => !path[sharedRoot.Length..].Contains('/'));
            var stems = files.Where(UnrealPakLayout.IsMember)
                .Select(path => path[..^Path.GetExtension(path).Length]).Distinct(StringComparer.Ordinal).ToArray();
            var complete = (nested || flat) && stems.Length == 1 && UnrealPakLayout.Complete(files, singleStem: true);
            // Flat names alone are still insufficient evidence for standalone
            // PAKs in a shared folder; retain the existing IoStore requirement.
            var independentlyBounded = complete && (nested ||
                files.Any(path => path.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)));
            var dependent = oppositeChoices.Contains(name) || reviewFamilies.Contains(PakFamily(name)) ||
                files.Where(UnrealPakLayout.IsMember).Any(path =>
                    reviewFamilies.Contains(PakFamily(Path.GetFileNameWithoutExtension(path)))) ||
                files.Any(path => path[sharedRoot.Length..].Split('/').SkipLast(1)
                    .Any(segment => LooksLikeDependentOrVariant(segment) || UnrealPakLayout.ContrastOption(segment).HasValue));
            var kind = independentlyBounded && !dependent ? ModBoundaryKind.FileSet : ModBoundaryKind.Review;
            var evidence = kind == ModBoundaryKind.FileSet
                ? "Complete container group with an independent collection boundary."
                : dependent ? "Potentially related main, add-on or alternative container group needs review."
                : "Incomplete, ambiguous, case-colliding or unsupported nested container group needs review.";
            candidates.Add(new(Join(prefix, sharedRoot + name), kind, evidence,
                files.Select(path => Join(prefix, path)).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                prefix.Length == 0 ? null : prefix));
        }
        return candidates;
    }

    /// <summary>Keep the executable-relative loader mount, rather than treating
    /// its nested Mods directory as a transport wrapper. Only explicit collections
    /// of independent named script groups are separated.</summary>
    private static IReadOnlyList<ModBoundaryCandidate>? DiscoverProjectUe4ssPackages(
        string[] relativePaths, string prefix, string? sourceName)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var payload = relativePaths.Where(path => !IsSupplementary(path) ||
            UnrealPakLayout.IsMember(path) || Ue4ssPackageLayout.ProjectModRoot(path) is not null).ToArray();
        var roots = payload.Select(Ue4ssPackageLayout.ProjectModRoot).OfType<string>()
            .Distinct(StringComparer.Ordinal).ToArray();
        if (roots.Length == 0) return null;
        if (roots.Length != 1)
            return Review(prefix, "Multiple or case-colliding UE4SS working roots require review.");

        var root = roots[0];
        var rootPrefix = root + "/";
        var project = root[..root.IndexOf('/')];
        if (relativePaths.Any(path => Ue4ssPackageLayout.IsProjectSharedSettingsPath(path, project)))
            return Review(prefix, "This package includes shared UE4SS settings. Compare them with the installed loader settings before importing; other mods can use the same file.");

        var scriptFiles = payload.Where(path => path.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)).ToArray();
        var other = payload.Where(path => !path.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) &&
            !IsPackageManifest(path)).ToArray();
        if (other.Length > 0 &&
            (!other.All(path => path.StartsWith(project + "/Content/Paks/", StringComparison.OrdinalIgnoreCase) &&
                UnrealPakLayout.IsMember(path)) || !UnrealPakLayout.Complete(other)))
            return Review(prefix, "Project UE4SS layout has unrelated or incomplete required payload.");

        var named = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var loose = new List<string>();
        foreach (var path in scriptFiles)
        {
            var member = path[rootPrefix.Length..];
            var separator = member.IndexOf('/');
            if (separator <= 0)
            {
                loose.Add(path);
                continue;
            }
            var identity = member[..separator];
            if (!named.TryGetValue(identity, out var files))
                named.Add(identity, files = []);
            files.Add(path);
        }

        var valid = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (identity, files) in named)
        {
            var groupRoot = rootPrefix + identity + "/";
            var sameCase = files.All(path => path.StartsWith(groupRoot, StringComparison.Ordinal));
            var entrypoint = files.Any(path => Ue4ssPackageLayout.IsEntrypoint(identity,
                path[groupRoot.Length..]));
            valid.Add(identity, sameCase && entrypoint && !HasCaseCollidingDirectories(files) &&
                files.All(path => !IsArchive(path) && !IsFomodConfiguration(path)));
        }

        var collection = prefix.Length == 0
            ? sourceName is not null && IsCollectionWrapper(sourceName)
            : IsCollectionWrapper(prefix);
        // A mixed authored asset/script package must stay atomic. A manifest
        // or shared registration is not proof that separate children are independent.
        if (!collection || other.Length > 0 || relativePaths.Any(IsPackageManifest))
            return named.Count > 0 && valid.Values.All(value => value) && loose.Count == 0
                ? [new(Display(prefix), ModBoundaryKind.Folder, "One project-qualified UE4SS package; preserve the loader mount and authored members.")]
                : Review(prefix, "UE4SS package has a shared registration, unproven entrypoint, or ambiguous loader member.");

        var dependent = named.Keys.Where(LooksLikeDependentOrVariant).Select(PakFamily)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var choices = named.Keys.Select(name => (Name: name, Option: UnrealPakLayout.ContrastOption(name)))
            .Where(item => item.Option.HasValue)
            .GroupBy(item => item.Option!.Value.Feature, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(item => item.Option!.Value.Enabled).Distinct().Count() > 1)
            .SelectMany(group => group.Select(item => item.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<ModBoundaryCandidate>();
        foreach (var (name, files) in named.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            var independent = valid[name] && !dependent.Contains(PakFamily(name)) && !choices.Contains(name);
            candidates.Add(new(Join(prefix, rootPrefix + name),
                independent ? ModBoundaryKind.FileSet : ModBoundaryKind.Review,
                independent ? "Named UE4SS mod with an attributable entrypoint; preserve its exact loader-relative files."
                    : "Incomplete, related or case-colliding UE4SS mod needs review.",
                files.Select(path => Join(prefix, path)).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                prefix.Length == 0 ? null : prefix));
        }
        // Collection-level notes and registry files are retained in the source
        // inventory and explicit review, never silently copied into a mod.
        loose.AddRange(relativePaths.Where(path =>
            !path.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)));
        if (loose.Count > 0)
            candidates.Add(new(Join(prefix, root), ModBoundaryKind.Review,
                "Shared UE4SS registration or unassigned collection documentation requires review.",
                loose.Select(path => Join(prefix, path)).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                prefix.Length == 0 ? null : prefix));
        return candidates;
    }

    private static bool IsCollectionWrapper(string prefix)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var leaf = prefix.Split('/')[^1].Replace('_', ' ').Replace('-', ' ').ToLowerInvariant();
        return leaf is "mods" or "downloads" or "mod packs" or "mod library" or "archive vault"
            || leaf.Contains("collection", StringComparison.Ordinal);
    }

    private static bool LooksLikeDependentOrVariant(string stem)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var name = stem.EndsWith("_P", StringComparison.OrdinalIgnoreCase)
            ? stem[..^2] : stem;
        var normalized = name.Replace('_', ' ').Replace('-', ' ').ToLowerInvariant();
        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return LooksLikeVariant(name) || tokens.Any(token => token is "main" or "base"
            or "core" or "root" or "patch" or "update" or "updated" or "addon"
            or "add" or "fix" or "fixed" or "hotfix");
    }

    private static string PakFamily(string stem)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var name = stem.EndsWith("_P", StringComparison.OrdinalIgnoreCase)
            ? stem[..^2] : stem;
        // Use the same variant-family normalization as folder discovery; a
        // role-labelled sibling cannot silently be treated as an independent mod.
        var normalized = VariantFamily(name.Replace("add-on", "addon",
            StringComparison.OrdinalIgnoreCase));
        return string.Join(" ", normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token is not ("main" or "base" or "core" or "root"
                or "patch" or "update" or "updated" or "addon" or "add"
                or "fix" or "fixed" or "hotfix")));
    }

    private static IReadOnlyList<ModBoundaryCandidate> Review(string prefix, string reason, bool requiresSelection = false)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return [new(Display(prefix), ModBoundaryKind.Review, reason, RequiresSelection: requiresSelection)];
    }

    private static bool IsLoaderTransport(string relative)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var separator = relative.IndexOf('/');
        return separator > 0 && StrongLoaderRoots.Contains(relative[..separator]) && IsArchive(relative);
    }

    private static IReadOnlyList<ModBoundaryCandidate> ReviewLoaderAndTransport(string[] relative, string prefix)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var loaderFiles = new List<string>();
        var transports = new List<ModBoundaryCandidate>();
        foreach (var path in relative)
        {
            var member = Join(prefix, path);
            if (IsLoaderTransport(path))
                transports.Add(new(member, ModBoundaryKind.Review,
                    "Nested archive in a shared loader tree. Review how its contents relate to the surrounding files before importing.",
                    [member]) { RequiresLayoutReview = true });
            else
                loaderFiles.Add(member);
        }

        return
        [
            new(Display(prefix), ModBoundaryKind.Review,
                $"Shared loader tree with {loaderFiles.Count} other file(s). Review the package layout before importing.",
                loaderFiles.AsReadOnly()) { RequiresLayoutReview = true },
            .. transports
        ];
    }

    private static List<ModBoundaryCandidate>? ReviewNativePcRoots(string[] relative, string prefix)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        const string loader = "nativePC";
        var roots = new Dictionary<string, List<(string Source, string Target)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in relative)
        {
            var parts = path.Split('/', 3);
            var rootLength = parts.Length >= 2 && parts[0].Equals(loader, StringComparison.OrdinalIgnoreCase)
                ? parts[0].Length
                : parts.Length == 3 && parts[1].Equals(loader, StringComparison.OrdinalIgnoreCase)
                    ? parts[0].Length + 1 + parts[1].Length
                    : -1;
            if (rootLength < 0) return null;

            var root = path[..rootLength];
            if (!roots.TryGetValue(root, out var files))
                roots.Add(root, files = []);
            files.Add((Join(prefix, path), path[(rootLength + 1)..]));
        }
        if (roots.Count < 2 || !roots.ContainsKey(loader) || HasCaseCollidingDirectories(relative))
            return null;

        var sharedTargets = roots.Values.SelectMany(files => files).GroupBy(file => file.Target, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reviews = new List<ModBoundaryCandidate>(roots.Count);
        foreach (var (root, files) in roots)
        {
            var shared = files.Where(file => sharedTargets.Contains(file.Target))
                .Select(file => loader + "/" + file.Target).ToArray();
            reviews.Add(new(Join(prefix, root), ModBoundaryKind.Review,
                $"NativePC root with {files.Count} file(s) and {shared.Length} shared destination(s). Review how this root relates to the other layouts.",
                files.Select(file => file.Source).ToArray())
                {
                    RequiresLayoutReview = true, SharedDestinations = shared
                });
        }
        return reviews;
    }

    private static string Display(string prefix)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return prefix.Length == 0 ? "." : prefix;
    }

    private static string Join(string prefix, string child)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return prefix.Length == 0 ? child : prefix + "/" + child;
    }

    private static bool IsPackageManifest(string file)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // DMM v3/v3.1 files may be named "anything.field.json" and may
        // reference companion DDS/WEM files. Never split that authored set.
        return PackageManifests.Contains(file)
            || (!file.Contains('/') && !file.Contains('\\')
                && file.EndsWith(".field.json", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsPearlAbyssArchiveSet(string[] relativePaths)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var payload = relativePaths.Where(path => !IsSupplementary(path)).ToArray();
        if (payload.Length < 2 || payload.Length > 128) return false;
        if (payload.Any(path => !path.EndsWith(".paz", StringComparison.OrdinalIgnoreCase)
            && !path.EndsWith(".pamt", StringComparison.OrdinalIgnoreCase)))
            return false;

        var indices = payload.Where(path => path.EndsWith(".pamt", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (indices.Length != 1 || !Path.GetFileName(indices[0]).Equals("0.pamt", StringComparison.OrdinalIgnoreCase))
            return false;
        var parent = indices[0].Contains('/') ? indices[0][..indices[0].LastIndexOf('/')] : "";
        var archives = payload.Where(path => path.EndsWith(".paz", StringComparison.OrdinalIgnoreCase)).ToArray();
        return archives.Any(path => Path.GetFileName(path).Equals("0.paz", StringComparison.OrdinalIgnoreCase))
            && archives.All(path => (path.Contains('/') ? path[..path.LastIndexOf('/')] : "")
                .Equals(parent, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsArchive(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var extension = Path.GetExtension(path);
        return extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".rar", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".7z", StringComparison.OrdinalIgnoreCase) || SideloaderZipmod.IsContainerPath(path);
    }

    private static bool IsFomodConfiguration(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var normalized = path.Replace('\\', '/');
        return normalized.EndsWith("fomod/ModuleConfig.xml", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSupplementary(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var file = Path.GetFileName(path.Replace('\\', '/'));
        var extension = Path.GetExtension(file);
        return file.Equals("Installation Instructions.txt", StringComparison.OrdinalIgnoreCase) || file.StartsWith("readme", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("license", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("changelog", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("credits", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("screenshot", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("preview", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("thumb", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith("cover", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".md", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasExplicitChildPackageEvidence(string[] relativePaths, string directory)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var prefix = directory + "/";
        foreach (var path in relativePaths.Where(path =>
            path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            var child = path[prefix.Length..];
            if (IsPackageManifest(child) ||
                child.StartsWith("SB/Content/Paks/", StringComparison.OrdinalIgnoreCase) ||
                (UnrealPakLayout.IsMember(child) && UnrealPakLayout.ProjectMount(child) is not null)) return true;
            var slash = child.IndexOf('/');
            if (slash > 0 && LayoutRoots.Contains(child[..slash])) return true;
        }
        return false;
    }

    private static bool IsSupplementaryDirectory(string name)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return name.Equals("docs", StringComparison.OrdinalIgnoreCase)
            || name.Equals("screenshots", StringComparison.OrdinalIgnoreCase)
            || name.Equals("documentation", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ChoiceParameter(string directory)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var parts = directory.Replace('_', ' ').Replace('-', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2) return null;
        var unit = int.TryParse(parts[0], out _) ? parts[1] : int.TryParse(parts[1], out _) ? parts[0] : "";
        return unit.ToLowerInvariant() is "fov" or "fps" or "resolution" ? unit : null;
    }

    private static bool LooksLikeVariant(string name)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var normalized = name.Replace('_', ' ').Replace('-', ' ').ToLowerInvariant();
        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return tokens.Any(VariantLabels.Contains);
    }

    private static string VariantFamily(string name)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var normalized = name.Replace('_', ' ').Replace('-', ' ').ToLowerInvariant();
        return string.Join(" ", normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(token => !VariantLabels.Contains(token)));
    }
}
