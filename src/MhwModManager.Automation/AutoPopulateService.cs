using System.Diagnostics;
using System.Text.Json;
using MhwModManager.Core;
using MhwModManager.Storage;

namespace MhwModManager.Automation;

public sealed record AutoPopulateDecision(string ModId, string ModName, bool Enabled, string Reason);

public sealed record AutoPopulateResult(
    IReadOnlyDictionary<string,ModState> State,
    IReadOnlyList<AutoPopulateDecision> Decisions,
    int EnabledMods,
    int SkippedConflicts,
    int SkippedRequirements,
    string Summary,
    int PlannerPasses = 0,
    int PlannerFastPathCandidates = 0,
    double PlannerMilliseconds = 0)
{
    public IReadOnlyCollection<string> SharedExportIds { get; init; } = [];
}

internal sealed record ModDependencyRequirement(
    string Token,
    bool Required = true,
    string? ExactVersion = null,
    string? MinVersion = null,
    string? MaxVersion = null);

internal sealed record ModRequirementSpec(
    string ModId,
    IReadOnlyList<ModDependencyRequirement> ModRequirements,
    IReadOnlyList<string> RequiredPaths,
    IReadOnlyList<string> RequiredTexturePaths,
    bool RequiresNativeLoader,
    IReadOnlyList<string> Evidence,
    IReadOnlyList<string> Errors);

internal static class ModRequirementReader
{
    private static readonly string[] SidecarNames = ["mod-manager.requirements.json", "mhw-manager.requirements.json"];
    private const int MaxSidecarBytes = 256 * 1024;

    internal static string? FindSidecar(string source)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return SidecarNames.Select(name => Path.Combine(source, name)).FirstOrDefault(File.Exists);
    }

    public static async Task<ModRequirementSpec> ReadAsync(
        ModDescriptor mod,
        IReadOnlyList<ModFileDescriptor> files,
        bool isMonsterHunterWorld,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var modRequirements = new Dictionary<string,ModDependencyRequirement>(StringComparer.OrdinalIgnoreCase);
        var requiredPaths = new HashSet<string>(PathRules.Comparer);
        var requiredTextures = new HashSet<string>(PathRules.Comparer);
        var evidence = new List<string>();
        var errors = new List<string>();

        var requiresLoader = isMonsterHunterWorld && files.Any(f =>
            (f.FileClass == FileClass.Plugin || f.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) &&
            !IsLoaderPath(f.Path));
        if (requiresLoader)
            evidence.Add("Contains an MHW native plugin/DLL and therefore requires a native plugin loader.");

        var sidecar = FindSidecar(mod.SourcePath);
        if (sidecar is not null)
        {
            try
            {
                await using var stream = new FileStream(sidecar, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
                if (stream.Length is <= 0 or > MaxSidecarBytes)
                    throw new JsonException("Requirements sidecar is empty or exceeds the 256 KiB inspection budget.");
                using var doc = await JsonDocument.ParseAsync(stream,
                    new JsonDocumentOptions { AllowDuplicateProperties = false }, ct);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new JsonException("Requirements sidecar must be a JSON object.");

                ReadPathArray(root, "files", requiredPaths, errors);
                ReadPathArray(root, "textures", requiredTextures, errors);
                ReadDependencyArray(root, "mods", modRequirements, errors);
                ReadDependencyArray(root, "dependencies", modRequirements, errors);
                ReadDependencyArray(root, "requires", modRequirements, errors);

                if (requiredPaths.Count > 0)
                    evidence.Add($"Explicit sidecar file requirements: {string.Join(", ", requiredPaths)}");
                if (requiredTextures.Count > 0)
                    evidence.Add($"Explicit sidecar texture requirements: {string.Join(", ", requiredTextures)}");
                var hardRequirements = modRequirements.Values.Where(x => x.Required).OrderBy(x => x.Token, StringComparer.OrdinalIgnoreCase).ToArray();
                var optionalRequirements = modRequirements.Values.Where(x => !x.Required).OrderBy(x => x.Token, StringComparer.OrdinalIgnoreCase).ToArray();
                if (hardRequirements.Length > 0)
                    evidence.Add($"Explicit hard mod requirements: {string.Join(", ", hardRequirements.Select(DescribeRequirement))}");
                if (optionalRequirements.Length > 0)
                    evidence.Add($"Optional mod relationships: {string.Join(", ", optionalRequirements.Select(DescribeRequirement))}");
            }
            catch (JsonException ex)
            {
                errors.Add("Invalid requirements sidecar: " + ex.Message);
            }
            catch (IOException ex)
            {
                errors.Add("Could not read requirements sidecar: " + ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                errors.Add("Could not read requirements sidecar: " + ex.Message);
            }
        }

        return new(
            mod.Id,
            modRequirements.Values.OrderBy(x => x.Token, StringComparer.OrdinalIgnoreCase).ToArray(),
            requiredPaths.Order(PathRules.Comparer).ToArray(),
            requiredTextures.Order(PathRules.Comparer).ToArray(),
            requiresLoader,
            evidence,
            errors);
    }

    public static bool MatchesToken(ModDescriptor mod, string token)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (StringComparer.OrdinalIgnoreCase.Equals(mod.Id, token) ||
            StringComparer.OrdinalIgnoreCase.Equals(mod.NexusModId, token) ||
            StringComparer.OrdinalIgnoreCase.Equals(mod.NexusModUuid, token))
            return true;

        if (token.StartsWith("nexus:", StringComparison.OrdinalIgnoreCase))
        {
            var value = token["nexus:".Length..];
            return StringComparer.OrdinalIgnoreCase.Equals(mod.NexusModId, value) ||
                   StringComparer.OrdinalIgnoreCase.Equals(mod.NexusModUuid, value);
        }

        return false;
    }

    public static string LivePath(string gameRoot, string normalized)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var relative = normalized.StartsWith("root\\", StringComparison.OrdinalIgnoreCase)
            ? normalized["root\\".Length..]
            : normalized;
        return Path.Combine(gameRoot, relative.Replace('\\', Path.DirectorySeparatorChar));
    }

    public static bool IsLoaderPath(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        string normalized;
        try { normalized = PathRules.Normalize(path); }
        catch (ArgumentException) { return false; }

        return normalized.Equals(@"root\dinput8.dll", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals(@"root\loader.dll", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals(@"root\loader-config.json", StringComparison.OrdinalIgnoreCase);
    }

    private static void ReadPathArray(JsonElement root, string propertyName, HashSet<string> output, List<string> errors)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!TryReadRequirementArray(root, propertyName, errors, out var value))
            return;

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                errors.Add($"Requirement '{propertyName}' contains a non-string entry.");
                continue;
            }

            var raw = item.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                errors.Add($"Invalid requirements sidecar: '{propertyName}' contains a blank path.");
                continue;
            }

            try
            {
                output.Add(NormalizeRequirementPath(raw));
            }
            catch (ArgumentException ex)
            {
                errors.Add($"Unsafe requirement path '{raw}': {ex.Message}");
            }
        }
    }

    private static string NormalizeRequirementPath(string value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var normalized = value.Replace('/', '\\').Trim();
        if (!normalized.StartsWith("nativePC\\", StringComparison.OrdinalIgnoreCase) &&
            !normalized.StartsWith("root\\", StringComparison.OrdinalIgnoreCase))
            normalized = "root\\" + normalized.TrimStart('\\');
        return PathRules.Normalize(normalized);
    }

    public static bool VersionSatisfies(ModDescriptor mod, ModDependencyRequirement requirement, out string reason)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(requirement.ExactVersion) &&
            string.IsNullOrWhiteSpace(requirement.MinVersion) &&
            string.IsNullOrWhiteSpace(requirement.MaxVersion))
            return true;

        var actualExact = NormalizeExactVersionText(mod.NexusVersion);
        if (actualExact is null)
        {
            reason = $"Installed provider '{mod.DisplayName}' has no trustworthy version metadata for requirement {DescribeRequirement(requirement)}.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(requirement.ExactVersion) &&
            !StringComparer.OrdinalIgnoreCase.Equals(actualExact, NormalizeExactVersionText(requirement.ExactVersion)))
        {
            reason = $"Installed provider '{mod.DisplayName}' is version '{mod.NexusVersion}', but {DescribeRequirement(requirement)} is required.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(requirement.MinVersion))
        {
            if (HasPrerelease(actualExact) || HasPrerelease(requirement.MinVersion!))
            {
                reason = $"Cannot safely evaluate prerelease version '{mod.NexusVersion}' against minimum version '{requirement.MinVersion}' for '{requirement.Token}'. Use an exact version requirement for prerelease builds.";
                return false;
            }
            if (!TryParseComparableVersion(actualExact, out var actualVersion) ||
                !TryParseComparableVersion(requirement.MinVersion!, out var minimum))
            {
                reason = $"Cannot safely compare installed version '{mod.NexusVersion}' with minimum version '{requirement.MinVersion}' for '{requirement.Token}'.";
                return false;
            }
            if (actualVersion < minimum)
            {
                reason = $"Installed provider '{mod.DisplayName}' is version '{mod.NexusVersion}', below required minimum '{requirement.MinVersion}'.";
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(requirement.MaxVersion))
        {
            if (HasPrerelease(actualExact) || HasPrerelease(requirement.MaxVersion!))
            {
                reason = $"Cannot safely evaluate prerelease version '{mod.NexusVersion}' against maximum version '{requirement.MaxVersion}' for '{requirement.Token}'. Use an exact version requirement for prerelease builds.";
                return false;
            }
            if (!TryParseComparableVersion(actualExact, out var actualVersion) ||
                !TryParseComparableVersion(requirement.MaxVersion!, out var maximum))
            {
                reason = $"Cannot safely compare installed version '{mod.NexusVersion}' with maximum version '{requirement.MaxVersion}' for '{requirement.Token}'.";
                return false;
            }
            if (actualVersion > maximum)
            {
                reason = $"Installed provider '{mod.DisplayName}' is version '{mod.NexusVersion}', above supported maximum '{requirement.MaxVersion}'.";
                return false;
            }
        }

        return true;
    }

    public static string DescribeRequirement(ModDependencyRequirement requirement)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(requirement.ExactVersion)) clauses.Add($"version={requirement.ExactVersion}");
        if (!string.IsNullOrWhiteSpace(requirement.MinVersion)) clauses.Add($"minVersion={requirement.MinVersion}");
        if (!string.IsNullOrWhiteSpace(requirement.MaxVersion)) clauses.Add($"maxVersion={requirement.MaxVersion}");
        return clauses.Count == 0 ? requirement.Token : $"{requirement.Token} ({string.Join(", ", clauses)})";
    }

    private static void ReadDependencyArray(
        JsonElement root,
        string propertyName,
        Dictionary<string,ModDependencyRequirement> output,
        List<string> errors)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!TryReadRequirementArray(root, propertyName, errors, out var value))
            return;

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var stringToken = item.GetString();
                if (string.IsNullOrWhiteSpace(stringToken))
                    errors.Add($"Invalid requirements sidecar: '{propertyName}' contains a blank mod identity.");
                else
                    MergeRequirement(output, new(stringToken.Trim()), errors);
                continue;
            }

            if (item.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"Requirement '{propertyName}' contains an unsupported dependency entry.");
                continue;
            }

            string? token = null;
            foreach (var key in new[] { "modId", "id", "nexusModId", "nexusModUuid" })
            {
                if (!item.TryGetProperty(key, out var tokenValue) || tokenValue.ValueKind != JsonValueKind.String)
                    continue;
                token = tokenValue.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(token))
                    break;
            }

            if (string.IsNullOrWhiteSpace(token))
            {
                errors.Add($"Requirement '{propertyName}' contains a dependency object without a supported mod identity.");
                continue;
            }

            var hasRequired = item.TryGetProperty("required", out var requiredValue);
            if (hasRequired && requiredValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                errors.Add("Invalid requirements sidecar: dependency 'required' must be a boolean.");
                continue;
            }
            var required = !hasRequired || requiredValue.ValueKind == JsonValueKind.True;
            var version = ReadVersionConstraint(item, "version", errors);
            var exactVersion = ReadVersionConstraint(item, "exactVersion", errors);
            if (version is not null && exactVersion is not null &&
                !StringComparer.OrdinalIgnoreCase.Equals(NormalizeExactVersionText(version), NormalizeExactVersionText(exactVersion)))
                errors.Add($"Invalid requirements sidecar: dependency '{token}' declares conflicting version and exactVersion.");
            var minVersion = ReadVersionConstraint(item, "minVersion", errors);
            var maxVersion = ReadVersionConstraint(item, "maxVersion", errors);
            MergeRequirement(output, new(token, required, version ?? exactVersion, minVersion, maxVersion), errors);
        }
    }

    private static bool TryReadRequirementArray(JsonElement root, string propertyName,
        List<string> errors, out JsonElement value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!root.TryGetProperty(propertyName, out value))
            return false;
        if (value.ValueKind == JsonValueKind.Array)
            return true;
        errors.Add($"Invalid requirements sidecar: '{propertyName}' must be an array when present.");
        return false;
    }

    private static string? ReadVersionConstraint(JsonElement item, string propertyName, List<string> errors)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!item.TryGetProperty(propertyName, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
            return value.GetString()!.Trim();
        errors.Add($"Invalid requirements sidecar: dependency '{propertyName}' must be a nonblank string when present.");
        return null;
    }

    private static void MergeRequirement(
        Dictionary<string,ModDependencyRequirement> output,
        ModDependencyRequirement incoming,
        List<string> errors)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!output.TryGetValue(incoming.Token, out var existing))
        {
            output[incoming.Token] = incoming;
            return;
        }

        static string? MergeConstraint(string token, string label, string? left, string? right, List<string> targetErrors)
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            if (string.IsNullOrWhiteSpace(left)) return right;
            if (string.IsNullOrWhiteSpace(right)) return left;
            if (StringComparer.OrdinalIgnoreCase.Equals(left, right)) return left;
            targetErrors.Add($"Dependency '{token}' declares conflicting {label} constraints '{left}' and '{right}'.");
            return left;
        }

        output[incoming.Token] = new(
            incoming.Token,
            existing.Required || incoming.Required,
            MergeConstraint(incoming.Token, "exact-version", existing.ExactVersion, incoming.ExactVersion, errors),
            MergeConstraint(incoming.Token, "minimum-version", existing.MinVersion, incoming.MinVersion, errors),
            MergeConstraint(incoming.Token, "maximum-version", existing.MaxVersion, incoming.MaxVersion, errors));
    }

    private static string? NormalizeExactVersionText(string? value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = value.Trim();
        if (normalized.StartsWith('v') || normalized.StartsWith('V')) normalized = normalized[1..];
        return normalized.Trim();
    }

    private static bool HasPrerelease(string value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var normalized = NormalizeExactVersionText(value);
        return normalized is not null && normalized.Contains('-', StringComparison.Ordinal);
    }

    private static string? NormalizeVersionText(string? value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var normalized = NormalizeExactVersionText(value);
        if (normalized is null) return null;
        var separator = normalized.IndexOfAny(['-', '+']);
        if (separator >= 0) normalized = normalized[..separator];
        return normalized.Trim();
    }

    private static bool TryParseComparableVersion(string value, out Version version)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var normalized = NormalizeVersionText(value);
        if (normalized is null)
        {
            version = new Version(0, 0);
            return false;
        }

        return Version.TryParse(normalized, out version!);
    }
}

internal sealed class AutoPopulateInteractionIndex
{
    private readonly HashSet<string> exactPaths = new(PathRules.Comparer);
    private readonly HashSet<string> directoryPrefixes = new(PathRules.Comparer);
    private readonly HashSet<string> structuralBundles = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool trackStructuralBundles;

    public AutoPopulateInteractionIndex(
        IReadOnlySet<string> selected,
        IReadOnlyDictionary<string,IReadOnlyList<ModFileDescriptor>> filesByMod,
        bool trackStructuralBundles)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        this.trackStructuralBundles = trackStructuralBundles;
        Add(selected, filesByMod);
    }

    public bool CanAcceptWithoutPlanner(
        IReadOnlySet<string> modIds,
        IReadOnlyDictionary<string,IReadOnlyList<ModFileDescriptor>> filesByMod)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var localExact = new HashSet<string>(PathRules.Comparer);
        var localPrefixes = new HashSet<string>(PathRules.Comparer);
        var localBundleOwners = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var fileCount = 0;

        foreach (var modId in modIds)
        {
            if (!filesByMod.TryGetValue(modId, out var files))
                continue;

            foreach (var file in files)
            {
                fileCount++;
                var path = PathRules.Normalize(file.Path);
                if (!localExact.Add(path) ||
                    exactPaths.Contains(path) ||
                    directoryPrefixes.Contains(path) ||
                    localPrefixes.Contains(path))
                    return false;

                foreach (var prefix in Ancestors(path))
                {
                    if (exactPaths.Contains(prefix) || localExact.Contains(prefix))
                        return false;
                    localPrefixes.Add(prefix);
                }

                if (!trackStructuralBundles || file.FileClass != FileClass.Structural)
                    continue;

                var bundle = AssetBundles.KeyForPath(path);
                if (structuralBundles.Contains(bundle))
                    return false;
                if (localBundleOwners.TryGetValue(bundle, out var owner) &&
                    !PathRules.Comparer.Equals(owner, modId))
                    return false;
                localBundleOwners[bundle] = modId;
            }
        }

        return fileCount > 0;
    }

    public void Add(
        IEnumerable<string> modIds,
        IReadOnlyDictionary<string,IReadOnlyList<ModFileDescriptor>> filesByMod)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        foreach (var modId in modIds)
        {
            if (!filesByMod.TryGetValue(modId, out var files))
                continue;

            foreach (var file in files)
            {
                var path = PathRules.Normalize(file.Path);
                exactPaths.Add(path);
                foreach (var prefix in Ancestors(path))
                    directoryPrefixes.Add(prefix);
                if (trackStructuralBundles && file.FileClass == FileClass.Structural)
                    structuralBundles.Add(AssetBundles.KeyForPath(path));
            }
        }
    }

    private static List<string> Ancestors(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var normalized = path.Replace('/', '\\');
        var output = new List<string>();
        var index = normalized.IndexOf('\\');
        while (index >= 0)
        {
            output.Add(normalized[..index]);
            index = normalized.IndexOf('\\', index + 1);
        }
        return output;
    }
}

/// <summary>
/// Builds a deterministic maximal conflict-free installed setup around the user's current selection.
/// Preferred/currently selected mods are protected anchors: Auto Populate may add their required
/// dependency/resource closure and compatible mods, but it never silently replaces or disables an anchor.
/// Unresolved alternatives are skipped rather than guessed.
/// </summary>
public sealed class AutoPopulateService(
    PlannerSnapshotRepository plannerSnapshots,
    DeploymentPlanner planner,
    DependencyDoctorService dependencies,
    string gameRoot,
    GameProfile game,
    MhwModManager.Filesystem.BlobStore? blobs = null,
    MhwModManager.Filesystem.ModScanner? scanner = null)
{
    public async Task<AutoPopulateResult> BuildAsync(CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return await BuildAsync(null, ct);
    }

    public async Task<AutoPopulateResult> BuildAsync(
        IReadOnlyCollection<string>? preferredModIds,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return await BuildAsync(preferredModIds, Array.Empty<string>(), ct);
    }

    public async Task<AutoPopulateResult> BuildAsync(IReadOnlyCollection<string>? preferredModIds,
        IReadOnlyCollection<string> excludedModIds, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var snapshot = await plannerSnapshots.LoadAsync(ct);
        var preparationErrors = excludedModIds.Distinct(PathRules.Comparer)
            .ToDictionary(id => id, _ => "Explicitly staged off for this operation.", PathRules.Comparer);
        var anchors = (preferredModIds ?? snapshot.Mods.Where(mod => mod.Enabled).Select(mod => mod.Id).ToArray()).ToHashSet(PathRules.Comparer);
        var choices = await plannerSnapshots.LoadExclusiveChoicesAsync(ct);
        foreach (var group in choices.GroupBy(item => (item.Family,item.Group)))
        {
            var anchored = group.Where(item => anchors.Contains(item.Id)).ToArray();
            if (anchored.Length > 1)
                throw new InvalidOperationException($"Choose one member of '{group.Key.Group}' before Auto Populate.");
            var selectedMember = anchored.Length == 1 ? anchored[0].Id : group.First().Selected;
            foreach (var item in group.Where(item => !PathRules.Comparer.Equals(item.Id,selectedMember)))
                preparationErrors[item.Id] = $"Requires one explicit selection in '{group.Key.Group}'.";
        }
        var indexed = snapshot.Files.Select(file => file.ModId).ToHashSet(PathRules.Comparer);
        var filesForPlan = snapshot.Files.ToList();
        var sourceFolders = snapshot.Mods.Where(mod => !string.IsNullOrWhiteSpace(mod.SourcePath))
            .Select(mod => Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod.SourcePath))).ToHashSet(PathRules.Comparer);
        var containers = new HashSet<string>(PathRules.Comparer);
        foreach (var source in sourceFolders)
            for (var parent = Path.GetDirectoryName(source); parent is not null; parent = Path.GetDirectoryName(parent))
                if (sourceFolders.Contains(parent)) containers.Add(parent);

        foreach (var mod in snapshot.Mods.Where(mod => !mod.IsSuperseded))
        {
            ct.ThrowIfCancellationRequested();
            if (mod.RequiresLayoutReview) preparationErrors[mod.Id] = "Package layout needs review before activation.";
            if (preparationErrors.ContainsKey(mod.Id) || indexed.Contains(mod.Id)) continue;
            if (!string.IsNullOrWhiteSpace(mod.SourcePath) && containers.Contains(Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod.SourcePath))))
            {
                preparationErrors[mod.Id] = "Collection contains independently registered packages; evaluate its children.";
                continue;
            }
            if (scanner is null)
            {
                preparationErrors[mod.Id] = "Package has no indexed deployable files.";
                continue;
            }
            try
            {
                filesForPlan.AddRange(await scanner.CaptureForAutoPopulateAsync(mod, ct));
            }
            catch (Exception ex) when (ex is InvalidDataException or DirectoryNotFoundException or FileNotFoundException or UnauthorizedAccessException)
            {
                preparationErrors[mod.Id] = ex.Message;
            }
        }
        snapshot = snapshot with { Files = filesForPlan };
        // Use the full catalog, including retired mains and persisted evidence,
        // before filtering the selectable candidates. Match the planner's exact
        // authored family identity; Nexus/name similarity is not a substitute.
        var authoredMainRequirements = snapshot.Mods
            .Where(mod => mod.FamilyId?.StartsWith("authored:", StringComparison.Ordinal) == true)
            .GroupBy(mod => mod.FamilyId!, StringComparer.Ordinal)
            .ToDictionary(family => family.Key, family => AuthoredMainRequirement.Describe(family), StringComparer.Ordinal);
        var mods = snapshot.Mods.Where(m => !m.IsSuperseded).ToArray();
        var modsById = mods.ToDictionary(m => m.Id, PathRules.Comparer);
        var filesByMod = snapshot.Files
            .GroupBy(f => f.ModId, PathRules.Comparer)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<ModFileDescriptor>)g.ToArray(), PathRules.Comparer);
        var providersByPath = snapshot.Files
            .Where(f => modsById.ContainsKey(f.ModId))
            .GroupBy(f => f.Path, PathRules.Comparer)
            .ToDictionary(g => g.Key, g => g.ToArray(), PathRules.Comparer);
        var contentStats = BuildContentStats(filesByMod);

        var requestedPreferredIds = preferredModIds is null
            ? mods.Where(m => m.Enabled).Select(m => m.Id).ToArray()
            : preferredModIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(PathRules.Comparer)
                .ToArray();
        var unavailablePreferred = requestedPreferredIds
            .Where(id => !modsById.ContainsKey(id))
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (unavailablePreferred.Length > 0)
            throw new InvalidOperationException(
                $"Auto Populate cannot preserve the current selection because these selected packages are no longer available: {string.Join(", ", unavailablePreferred)}. Nothing was changed.");

        var preferred = requestedPreferredIds.ToHashSet(PathRules.Comparer);

        var requirements = new Dictionary<string,ModRequirementSpec>(PathRules.Comparer);
        var iceborne = game.IsMonsterHunterWorld && File.Exists(Path.Combine(gameRoot, "chunk", "chunkG0.bin"));
        var materialHeaders = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods)
        {
            ct.ThrowIfCancellationRequested();
            if (preparationErrors.TryGetValue(mod.Id, out var reason))
            {
                requirements[mod.Id] = new(mod.Id, [], [], [], false, [], [reason]);
                continue;
            }
            var files = filesByMod.GetValueOrDefault(mod.Id) ?? [];
            if (game.AdapterId == "unreal-paks")
            {
                var projectMount = UnrealPakLayout.ProjectMount(game.ModRootRelativePath) ?? game.ModRootRelativePath;
                var mountPrefix = @"root\" + projectMount.Replace('/','\\').TrimEnd('\\') + @"\";
                var mounted = files.Where(file => file.Path.StartsWith(mountPrefix,StringComparison.OrdinalIgnoreCase)).ToArray();
                if (mounted.Length > 0 && !UnrealPakLayout.Complete(mounted.Select(file => file.Path)))
                {
                    requirements[mod.Id] = new(mod.Id, [], [], [], false, [],
                        ["Indexed target contains incomplete or unrelated files inside the Unreal Paks directory. Review the package layout."]);
                    continue;
                }
            }
            var spec = await ModRequirementReader.ReadAsync(
                mod,
                files,
                game.IsMonsterHunterWorld,
                ct);
            if (iceborne && FindArmorMaterialIssue(files, materialHeaders, ct) is string issue)
                spec = spec with { Errors = [.. spec.Errors, issue] };
            requirements[mod.Id] = spec;
        }

        var selected = new HashSet<string>(preferred, PathRules.Comparer);
        var skipped = new Dictionary<string,AutoPopulateDecision>(PathRules.Comparer);
        var conflictSkips = 0;
        var requirementSkips = 0;
        var plannerPasses = 0;
        var plannerFastPathCandidates = 0;
        var plannerElapsed = TimeSpan.Zero;

        // First make the user's current staged selection immutable and complete its requirement closure.
        // If that baseline itself cannot be made safe, abort instead of "fixing" it by disabling a choice.
        var preferredInOrder = mods
            .Where(m => preferred.Contains(m.Id))
            .OrderBy(RoleRank)
            .ThenByDescending(m => m.ProvenanceScore)
            .ThenByDescending(m => m.Priority)
            .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var anchor in preferredInOrder)
        {
            ct.ThrowIfCancellationRequested();
            var alreadySelected = new HashSet<string>(selected, PathRules.Comparer);
            alreadySelected.Remove(anchor.Id);

            var closureResult = ResolveClosure(
                anchor.Id,
                alreadySelected,
                mods,
                modsById,
                filesByMod,
                providersByPath,
                snapshot.ResourceProviders,
                contentStats,
                requirements,
                authoredMainRequirements);

            if (!closureResult.Success)
                throw new InvalidOperationException(
                    $"Auto Populate cannot safely fill around selected mod '{anchor.DisplayName}': {closureResult.Reason} The current selection was left unchanged.");

            selected.UnionWith(closureResult.ModIds);
        }

        // Everything in this set is required to preserve the user's selected anchors. Never remove it
        // during later fixed-point cleanup even if the environment changes while Auto Populate is running.
        var protectedSelection = new HashSet<string>(selected, PathRules.Comparer);
        var protectedEffectiveProviders = new Dictionary<string,string>(PathRules.Comparer);
        if (selected.Count > 0)
        {
            var protectedPlan = BuildPlan(snapshot, selected, ref plannerPasses, ref plannerElapsed);
            if (protectedPlan.IsBlocked)
            {
                var blocker = protectedPlan.Conflicts.First(x => x.Blocking);
                throw new InvalidOperationException(
                    $"Auto Populate cannot safely fill around the current selection because the selected baseline conflicts: {blocker.Explanation} The current selection was left unchanged.");
            }

            var protectedDependencyStatus = await dependencies.ScanStageAsync(selected, protectedPlan, ct);
            var protectedFailure = protectedDependencyStatus.FirstOrDefault(x => !x.Ready);
            if (protectedFailure is not null)
                throw new InvalidOperationException(
                    $"Auto Populate cannot safely fill around the current selection because '{protectedFailure.ModId}' has unsatisfied requirements: {string.Join("; ", protectedFailure.Missing)} The current selection was left unchanged.");

            foreach (var decision in protectedPlan.Conflicts.Where(d =>
                         !d.Blocking &&
                         d.WinnerModId is not null &&
                         protectedSelection.Contains(d.WinnerModId)))
                protectedEffectiveProviders[decision.Path] = decision.WinnerModId!;
        }

        var interactionIndex = new AutoPopulateInteractionIndex(
            selected,
            filesByMod,
            game.IsMonsterHunterWorld);

        var ordered = mods
            .Where(m => !selected.Contains(m.Id))
            .OrderBy(RoleRank)
            .ThenByDescending(m => m.ProvenanceScore)
            .ThenByDescending(m => m.Priority)
            .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var candidate in ordered)
        {
            ct.ThrowIfCancellationRequested();
            if (selected.Contains(candidate.Id))
                continue;

            if (filesByMod.TryGetValue(candidate.Id, out var candidateFiles) && candidateFiles.Count > 0)
            {
                var byTarget = candidateFiles.ToDictionary(file => file.Path,PathRules.Comparer);
                var duplicate = providersByPath[candidateFiles[0].Path].Select(file => file.ModId)
                    .FirstOrDefault(id => selected.Contains(id) && filesByMod[id].Count == candidateFiles.Count &&
                        filesByMod[id].All(file => byTarget.TryGetValue(file.Path, out var matching) &&
                            matching.BlobSha256 == file.BlobSha256 && matching.Length == file.Length));
                if (duplicate is not null)
                {
                    conflictSkips++;
                    skipped[candidate.Id] = new(candidate.Id,candidate.DisplayName,false,
                        $"Exact installed copy of '{modsById[duplicate].DisplayName}' at every deployment target.");
                    continue;
                }
            }

            var closureResult = ResolveClosure(
                candidate.Id,
                selected,
                mods,
                modsById,
                filesByMod,
                providersByPath,
                snapshot.ResourceProviders,
                contentStats,
                requirements,
                authoredMainRequirements);

            if (!closureResult.Success)
            {
                requirementSkips++;
                skipped[candidate.Id] = new(candidate.Id, candidate.DisplayName, false, closureResult.Reason);
                continue;
            }

            var newlyAdded = closureResult.ModIds
                .Where(id => !selected.Contains(id))
                .ToHashSet(PathRules.Comparer);

            // Sparse libraries should not pay one full-library planner rebuild per isolated mod.
            // This fast path accepts only closures proven not to interact by path topology, MHW
            // structural bundle, CNS runtime identity, or an enabled explicit pair rule.
            // The final full plan remains mandatory.
            if (newlyAdded.Count > 0 &&
                !newlyAdded.Any(id => filesByMod.TryGetValue(id, out var proposedFiles) &&
                    proposedFiles.Any(file => CnsPackageLayout.IsSidecarTarget(game, file.Path))) &&
                interactionIndex.CanAcceptWithoutPlanner(newlyAdded, filesByMod) &&
                !HasEnabledPairRuleInteraction(snapshot.Rules, selected, newlyAdded))
            {
                selected.UnionWith(newlyAdded);
                interactionIndex.Add(newlyAdded, filesByMod);
                plannerFastPathCandidates++;
                continue;
            }

            var proposed = new HashSet<string>(selected, PathRules.Comparer);
            proposed.UnionWith(closureResult.ModIds);
            var plan = BuildPlan(snapshot, proposed, ref plannerPasses, ref plannerElapsed);
            if (plan.IsBlocked)
            {
                conflictSkips++;
                var blocker = plan.Conflicts.First(x => x.Blocking);
                skipped[candidate.Id] = new(
                    candidate.Id,
                    candidate.DisplayName,
                    false,
                    $"Skipped because enabling its complete requirement chain would conflict with the protected/current safe set: {blocker.Explanation}");
                continue;
            }

            var contributesEffectiveFile = plan.Conflicts.Any(decision =>
                decision.WinnerModId is not null &&
                newlyAdded.Contains(decision.WinnerModId));
            if (!contributesEffectiveFile)
            {
                conflictSkips++;
                skipped[candidate.Id] = new(
                    candidate.Id,
                    candidate.DisplayName,
                    false,
                    "Skipped because the candidate and its requirement closure are fully shadowed by the protected/current safe set and would contribute no effective file.");
                continue;
            }

            var protectedOverlap = plan.Conflicts.FirstOrDefault(decision =>
                protectedEffectiveProviders.ContainsKey(decision.Path) &&
                decision.Kind != ConflictKind.Identical &&
                decision.Confidence != Confidence.Explicit &&
                newlyAdded.Any(id =>
                    filesByMod.TryGetValue(id, out var addedFiles) &&
                    addedFiles.Any(file => PathRules.Comparer.Equals(file.Path, decision.Path))));
            if (protectedOverlap is not null)
            {
                conflictSkips++;
                skipped[candidate.Id] = new(
                    candidate.Id,
                    candidate.DisplayName,
                    false,
                    $"Skipped because it would introduce a non-identical overlap with protected selected content at '{protectedOverlap.Path}'. Select that alternative explicitly if the overlap is intended.");
                continue;
            }

            selected.UnionWith(closureResult.ModIds);
            interactionIndex.Add(newlyAdded, filesByMod);
        }

        // This should normally be prevented by ResolveClosure. Keep the final invariant strict if
        // a live-file requirement changes during the calculation. Removing one failed auto-filled
        // dependency can invalidate another dependent, so converge to a fixed point. The protected
        // baseline is never silently removed.
        DeploymentPlan finalPlan;
        while (true)
        {
            finalPlan = BuildPlan(snapshot, selected, ref plannerPasses, ref plannerElapsed);
            if (finalPlan.IsBlocked)
                throw new InvalidOperationException("Auto Populate invariant failed: dependency revalidation encountered a blocking file conflict.");
            var finalDependencyStatus = await dependencies.ScanStageAsync(selected, finalPlan, ct);
            var failed = finalDependencyStatus.Where(x => !x.Ready).ToArray();
            if (failed.Length == 0)
                break;

            var protectedFailed = failed.FirstOrDefault(x => protectedSelection.Contains(x.ModId));
            if (protectedFailed is not null)
                throw new InvalidOperationException(
                    $"Auto Populate stopped because protected selected mod/dependency '{protectedFailed.ModId}' became invalid during validation: {string.Join("; ", protectedFailed.Missing)} The current selection was left unchanged.");

            var removedAny = false;
            foreach (var status in failed)
            {
                if (!selected.Remove(status.ModId))
                    continue;
                removedAny = true;
                requirementSkips++;
                if (modsById.TryGetValue(status.ModId, out var mod))
                    skipped[status.ModId] = new(
                        status.ModId,
                        mod.DisplayName,
                        false,
                        "Skipped after final dependency validation: " + string.Join("; ", status.Missing));
            }

            if (!removedAny)
                throw new InvalidOperationException("Auto Populate dependency validation could not converge.");
        }

        var state = snapshot.Mods.ToDictionary(
            m => m.Id,
            m => new ModState(selected.Contains(m.Id) && !m.IsSuperseded, m.Priority),
            PathRules.Comparer);

        var decisions = mods.Select(m =>
            selected.Contains(m.Id)
                ? new AutoPopulateDecision(
                    m.Id,
                    m.DisplayName,
                    true,
                    preferred.Contains(m.Id)
                        ? "Kept selected as a protected preference; Auto Populate filled around it."
                        : protectedSelection.Contains(m.Id)
                            ? "Enabled because it is required by the protected current selection."
                            : "Enabled; the planned deployment and declared requirements permit it.")
                : skipped.GetValueOrDefault(m.Id) ??
                  new AutoPopulateDecision(m.Id, m.DisplayName, false, "Not selected because it was unnecessary or superseded by the completed safe set."))
            .OrderByDescending(x => x.Enabled)
            .ThenBy(x => x.ModName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var exports = game.AdapterId == "unreal-paks" ? IoStoreExportInventory.Read(selected, filesByMod, blobs, ct) : new(new Dictionary<string,string>(), new HashSet<string>());
        for (var i = 0; i < decisions.Length; i++)
        {
            var decision = decisions[i];
            var reason = decision.Reason;
            if (exports.SharedWith.TryGetValue(decision.ModId, out var other))
                reason += $" Shares an Unreal export ID with '{modsById[other].DisplayName}'.";
            if (exports.Unknown.Contains(decision.ModId))
                reason += " Internal asset coverage is unavailable for at least one container.";
            if (reason != decision.Reason) decisions[i] = decision with { Reason = reason };
        }
        var summary =
            $"Auto Populate preserved {preferred.Count} selected package(s) and selected an install-compatible set of {selected.Count} of {mods.Length} installed package(s); " +
            $"skipped {conflictSkips} for conflicts and {requirementSkips} for unsatisfied requirements; " +
            $"used {plannerPasses} full planner pass(es) with {plannerFastPathCandidates} isolated candidate(s) accepted without a rebuild.";

        if (exports.SharedWith.Count > 0 || exports.Unknown.Count > 0)
            summary += $" {exports.SharedWith.Count} selected package(s) share known Unreal export IDs. " +
                $"{exports.Unknown.Count} selected package(s) have a container without a supported export table. In-game precedence is unverified.";

        return new(
            state,
            decisions,
            selected.Count,
            conflictSkips,
            requirementSkips,
            summary,
            plannerPasses,
            plannerFastPathCandidates,
            plannerElapsed.TotalMilliseconds) { SharedExportIds = exports.SharedWith.Keys.ToArray() };
    }

    private ClosureResult ResolveClosure(
        string rootId,
        HashSet<string> alreadySelected,
        ModDescriptor[] mods,
        Dictionary<string,ModDescriptor> modsById,
        Dictionary<string,IReadOnlyList<ModFileDescriptor>> filesByMod,
        Dictionary<string,ModFileDescriptor[]> providersByPath,
        IReadOnlyDictionary<string,string> resourceProviders,
        Dictionary<string,ModContentStats> contentStats,
        Dictionary<string,ModRequirementSpec> requirements,
        Dictionary<string,AuthoredMainRequirement> authoredMainRequirements)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var closure = new HashSet<string>(PathRules.Comparer);
        var queue = new Queue<string>();
        queue.Enqueue(rootId);

        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (alreadySelected.Contains(id) || !closure.Add(id))
                continue;
            if (!modsById.TryGetValue(id, out var mod))
                return ClosureResult.Fail($"Required installed mod '{id}' is unavailable.");
            if (!requirements.TryGetValue(id, out var spec))
                return ClosureResult.Fail($"Requirements for '{mod.DisplayName}' could not be read.");
            if (spec.Errors.Count > 0)
                return ClosureResult.Fail($"'{mod.DisplayName}' cannot be selected: {string.Join("; ", spec.Errors)}");

            foreach (var requirement in spec.ModRequirements.Where(x => x.Required))
            {
                var alreadySatisfied = alreadySelected.Concat(closure)
                    .Select(selectedId => modsById.GetValueOrDefault(selectedId))
                    .Any(selectedMod =>
                        selectedMod is not null &&
                        ModRequirementReader.MatchesToken(selectedMod, requirement.Token) &&
                        ModRequirementReader.VersionSatisfies(selectedMod, requirement, out _));
                if (alreadySatisfied)
                    continue;

                var dependency = ChooseModTokenProvider(requirement, mods, requirements);
                if (dependency is null)
                    return ClosureResult.Fail($"'{mod.DisplayName}' requires {ModRequirementReader.DescribeRequirement(requirement)}, but no installed package satisfies that constraint.");
                queue.Enqueue(dependency.Id);
            }

            if (mod.FamilyRole == "Optional" && mod.FamilyId is { } family &&
                authoredMainRequirements.TryGetValue(family, out var authored))
            {
                if (authored.Required)
                {
                    if (authored.CurrentMains.Count == 0)
                        return ClosureResult.Fail($"'{mod.DisplayName}' has a required main package, but no current main is available.");
                    if (authored.CurrentMains.Count > 1)
                        return ClosureResult.Fail($"'{mod.DisplayName}' has competing current main packages; review the authored family before enabling its overlay.");
                    queue.Enqueue(authored.CurrentMains[0].Id);
                }
                // A documented independent authored helper has no required
                // main. Do not infer one from an unrelated Nexus package.
            }
            else
            {
                var inferredMain = FindRequiredMain(mod, mods, alreadySelected, closure);
                if (inferredMain is not null)
                    queue.Enqueue(inferredMain.Id);
            }

            foreach (var path in spec.RequiredPaths.Concat(spec.RequiredTexturePaths).Distinct(PathRules.Comparer))
            {
                if (IsPathSatisfiedBySelection(path, alreadySelected, closure, filesByMod))
                    continue;

                var provider = ChoosePathProvider(path, providersByPath, modsById, contentStats, resourceProviders);
                if (provider is not null)
                {
                    queue.Enqueue(provider.Id);
                    continue;
                }

                if (!File.Exists(ModRequirementReader.LivePath(gameRoot, path)))
                    return ClosureResult.Fail($"'{mod.DisplayName}' requires '{path}', but no unambiguous installed provider or live game file is available.");
            }

            if (spec.RequiresNativeLoader &&
                !HasLiveLoader() &&
                !HasSelectedLoader(alreadySelected, closure, filesByMod))
            {
                var loader = ChooseLoaderProvider(mods, filesByMod);
                if (loader is null)
                    return ClosureResult.Fail($"'{mod.DisplayName}' requires the MHW native plugin loader, but no loader is installed or available as a tracked package.");
                queue.Enqueue(loader.Id);
            }

            if (filesByMod.TryGetValue(id, out var modFiles))
            {
                foreach (var file in modFiles.Where(f => f.FileClass == FileClass.Texture))
                {
                    var resourceNamespace = PathRules.ResourceNamespace(file.Path);
                    if (resourceNamespace is null ||
                        !resourceProviders.TryGetValue(resourceNamespace, out var pinnedId) ||
                        PathRules.Comparer.Equals(pinnedId, id) ||
                        alreadySelected.Contains(pinnedId) ||
                        closure.Contains(pinnedId))
                        continue;
                    if (!modsById.ContainsKey(pinnedId))
                        return ClosureResult.Fail($"Pinned texture provider '{pinnedId}' for '{resourceNamespace}' is not installed.");
                    queue.Enqueue(pinnedId);
                }
            }
        }

        return ClosureResult.Ok(closure);
    }

    private string? FindArmorMaterialIssue(IReadOnlyList<ModFileDescriptor> files,
        Dictionary<string, bool> legacyByHash, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        Span<byte> header = stackalloc byte[16];
        ReadOnlySpan<byte> legacy = [0x4D, 0x52, 0x4C, 0, 11, 0, 0, 0, 0xA9, 0xBC, 0xBB, 0x59, 0, 0, 0, 0];
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (!file.Path.EndsWith(".mrl3", StringComparison.OrdinalIgnoreCase) ||
                !PathRules.TryGetArmorComponent(file.Path, out _, out _))
                continue;
            if (blobs is null || file.BlobSha256.Length != 64 || !file.BlobSha256.All(Uri.IsHexDigit))
                return $"Cannot verify the indexed armor material '{file.Path}'. Re-index the package.";
            if (!legacyByHash.TryGetValue(file.BlobSha256, out var isLegacy))
            {
                try
                {
                    using var stream = File.OpenRead(blobs.PathFor(file.BlobSha256));
                    stream.ReadExactly(header);
                    isLegacy = header.SequenceEqual(legacy);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return $"Cannot read the indexed armor material '{file.Path}'. Re-index the package.";
                }
                legacyByHash.Add(file.BlobSha256, isLegacy);
            }
            if (isLegacy)
                return $"'{file.Path}' uses a pre-Iceborne armor material. Deselect this package, review the deployment preview, then Apply. You can also install an Iceborne-compatible edition.";
        }
        return null;
    }

    private DeploymentPlan BuildPlan(
        PlannerSnapshot snapshot,
        HashSet<string> selected,
        ref int plannerPasses,
        ref TimeSpan plannerElapsed)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var started = Stopwatch.GetTimestamp();
        plannerPasses++;
        try
        {
            var staged = snapshot.Mods
                .Select(m => m with { Enabled = selected.Contains(m.Id) && !m.IsSuperseded })
                .ToArray();
            return planner.Build(snapshot with { Mods = staged });
        }
        finally
        {
            plannerElapsed += Stopwatch.GetElapsedTime(started);
        }
    }

    private static bool HasEnabledPairRuleInteraction(
        IReadOnlyList<ConflictRule> rules,
        HashSet<string> selected,
        HashSet<string> newlyAdded)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        foreach (var rule in rules)
        {
            if (rule.LeftModId is null || rule.RightModId is null)
                continue;
            if (!newlyAdded.Contains(rule.LeftModId) && !newlyAdded.Contains(rule.RightModId))
                continue;

            var leftEnabled = selected.Contains(rule.LeftModId) || newlyAdded.Contains(rule.LeftModId);
            var rightEnabled = selected.Contains(rule.RightModId) || newlyAdded.Contains(rule.RightModId);
            if (leftEnabled && rightEnabled)
                return true;
        }

        return false;
    }

    private bool HasLiveLoader()
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return File.Exists(Path.Combine(gameRoot, "dinput8.dll")) &&
               File.Exists(Path.Combine(gameRoot, "loader.dll"));
    }

    private static bool HasSelectedLoader(
        HashSet<string> selected,
        HashSet<string> closure,
        Dictionary<string,IReadOnlyList<ModFileDescriptor>> filesByMod)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return selected.Concat(closure).Any(id =>
            filesByMod.TryGetValue(id, out var files) && ProvidesCompleteLoader(files));
    }

    private static ModDescriptor? ChooseLoaderProvider(
        ModDescriptor[] mods,
        Dictionary<string,IReadOnlyList<ModFileDescriptor>> filesByMod)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return mods.Where(m => filesByMod.TryGetValue(m.Id, out var files) && ProvidesCompleteLoader(files))
            .OrderByDescending(m => m.Enabled)
            .ThenBy(RoleRank)
            .ThenByDescending(m => m.ProvenanceScore)
            .ThenByDescending(m => m.Priority)
            .ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static bool ProvidesCompleteLoader(IReadOnlyList<ModFileDescriptor> files)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return files.Any(f => PathRules.Comparer.Equals(f.Path, @"root\dinput8.dll")) &&
               files.Any(f => PathRules.Comparer.Equals(f.Path, @"root\loader.dll"));
    }

    private static bool IsPathSatisfiedBySelection(
        string path,
        HashSet<string> selected,
        HashSet<string> closure,
        Dictionary<string,IReadOnlyList<ModFileDescriptor>> filesByMod)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return selected.Concat(closure).Any(id =>
            filesByMod.TryGetValue(id, out var files) &&
            files.Any(f => PathRules.Comparer.Equals(f.Path, path)));
    }

    private static ModDescriptor? ChooseModTokenProvider(ModDependencyRequirement requirement,
        ModDescriptor[] mods, Dictionary<string,ModRequirementSpec> requirements)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        // Rank only providers that can participate in this operation. An
        // explicitly excluded, unreadable or incompatible package must not
        // mask another exact provider of the same versioned token.
        return mods.Where(m =>
                ModRequirementReader.MatchesToken(m, requirement.Token) &&
                !m.IsSuperseded &&
                requirements.TryGetValue(m.Id, out var spec) && spec.Errors.Count == 0 &&
                ModRequirementReader.VersionSatisfies(m, requirement, out _))
            .OrderBy(RoleRank)
            .ThenByDescending(m => m.Enabled)
            .ThenByDescending(m => m.ProvenanceScore)
            .ThenByDescending(m => m.NexusUploadedAt)
            .ThenByDescending(m => m.Priority)
            .ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static ModDescriptor? FindRequiredMain(
        ModDescriptor mod,
        ModDescriptor[] mods,
        HashSet<string> alreadySelected,
        HashSet<string> closure)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!IsDependentRole(mod))
            return null;

        var related = mods.Where(candidate =>
                !candidate.IsSuperseded &&
                !PathRules.Comparer.Equals(candidate.Id, mod.Id) &&
                ((!string.IsNullOrWhiteSpace(mod.FamilyId) &&
                  StringComparer.OrdinalIgnoreCase.Equals(candidate.FamilyId, mod.FamilyId)) ||
                 (!string.IsNullOrWhiteSpace(mod.NexusModUuid) &&
                  StringComparer.OrdinalIgnoreCase.Equals(candidate.NexusModUuid, mod.NexusModUuid)) ||
                 (!string.IsNullOrWhiteSpace(mod.NexusModId) &&
                  StringComparer.OrdinalIgnoreCase.Equals(candidate.NexusModId, mod.NexusModId))))
            .Where(IsMainRole)
            .OrderByDescending(m => alreadySelected.Contains(m.Id) || closure.Contains(m.Id))
            .ThenByDescending(m => m.Enabled)
            .ThenByDescending(m => m.ProvenanceScore)
            .ThenByDescending(m => m.Priority)
            .ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return related.FirstOrDefault();
    }

    private static bool IsDependentRole(ModDescriptor mod)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return mod.NexusCategory is NexusFileCategory.Optional or NexusFileCategory.Update ||
               ContainsRole(mod.FamilyRole, "optional", "update", "patch", "addon", "add-on", "child");
    }

    private static bool IsMainRole(ModDescriptor mod)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return mod.NexusCategory == NexusFileCategory.Main ||
               ContainsRole(mod.FamilyRole, "main", "base", "core", "root");
    }

    private static bool ContainsRole(string? value, params string[] roles)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return !string.IsNullOrWhiteSpace(value) &&
               roles.Any(role => value.Contains(role, StringComparison.OrdinalIgnoreCase));
    }

    private static int RoleRank(ModDescriptor mod)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (IsMainRole(mod))
            return 0;
        if (IsDependentRole(mod))
            return 2;
        return 1;
    }

    private static ModDescriptor? ChoosePathProvider(
        string path,
        Dictionary<string,ModFileDescriptor[]> providersByPath,
        Dictionary<string,ModDescriptor> modsById,
        Dictionary<string,ModContentStats> contentStats,
        IReadOnlyDictionary<string,string> resourceProviders)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!providersByPath.TryGetValue(path, out var providerFiles) || providerFiles.Length == 0)
            return null;

        var providers = providerFiles
            .Where(f => modsById.ContainsKey(f.ModId))
            .Select(f => new ProviderCandidate(f.ModId, modsById[f.ModId].DisplayName, modsById[f.ModId].Priority, f))
            .ToArray();
        if (providers.Length == 0)
            return null;

        var resourceNamespace = PathRules.ResourceNamespace(path);
        if (resourceNamespace is not null &&
            resourceProviders.TryGetValue(resourceNamespace, out var pinned) &&
            providers.Any(p => PathRules.Comparer.Equals(p.ModId, pinned)))
            return modsById[pinned];

        if (providers.Select(p => p.File.BlobSha256).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
            return providers.Select(p => modsById[p.ModId])
                .OrderByDescending(m => m.Enabled)
                .ThenBy(RoleRank)
                .ThenByDescending(m => m.Priority)
                .ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
                .First();

        if (PathRules.ClassifyFile(path) != FileClass.Texture)
            return providers.Length == 1 ? modsById[providers[0].ModId] : null;

        var selection = AutoCompatibility.SelectTextureProvider(path, providers, modsById, contentStats);
        return selection.WinnerModId is not null && modsById.TryGetValue(selection.WinnerModId, out var winner)
            ? winner
            : null;
    }

    private static Dictionary<string,ModContentStats> BuildContentStats(
        Dictionary<string,IReadOnlyList<ModFileDescriptor>> filesByMod)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return filesByMod.ToDictionary(
            pair => pair.Key,
            pair =>
            {
                var files = pair.Value;
                return new ModContentStats(
                    files.Count,
                    files.Count(f => f.FileClass == FileClass.Texture),
                    files.Count(f => f.FileClass == FileClass.Structural),
                    files.Count(f => f.FileClass is FileClass.GameData or FileClass.Plugin or FileClass.Executable),
                    files.Count == 0 ? DateTimeOffset.MinValue : files.Max(f => f.LastWriteUtc));
            },
            PathRules.Comparer);
    }

    private sealed record ClosureResult(bool Success, IReadOnlySet<string> ModIds, string Reason)
    {
        public static ClosureResult Ok(HashSet<string> ids)
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return new(true, ids, string.Empty);
        }

        public static ClosureResult Fail(string reason)
        {
            using var __mhwTrace = MasterDebugLog.BeginMethod();
            return new(false, new HashSet<string>(PathRules.Comparer), reason);
        }
    }
}
