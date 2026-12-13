using MhwModManager.Core;

namespace MhwModManager.Automation;

/// <summary>
/// Game identity evidence for an untrusted mod package. Unlike AutoCategoryService this
/// never classifies the *type* of mod, and never assumes the active game is the owner.
/// Generic .dll/.pak/.dds files are deliberately insufficient for game assignment.
/// </summary>
public enum GameModIntakeKind { Identified, Ambiguous, Unknown }

public sealed record GameModIntakeDetection(
    GameModIntakeKind Kind, string? GameId, string Reason, IReadOnlyList<string> CandidateGameIds);

public static class GameModIntakeClassifier
{
    public static GameModIntakeDetection Classify(
        IReadOnlyList<GameProfile> registeredGames,
        string sourceName,
        IReadOnlyList<string> relativePaths,
        string? declaredGame = null)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(registeredGames);
        ArgumentNullException.ThrowIfNull(relativePaths);

        var games = registeredGames.Where(game => GameProfile.IsCanonicalId(game.Id))
            .DistinctBy(game => game.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        if (games.Length == 0)
            return new(GameModIntakeKind.Unknown, null, "No registered game profiles.", []);

        // The intake inventory is capped at 50,000 entries. Never classify from
        // just the first 512 files: a later conflicting game identity could turn
        // an ambiguous bundle into a wrongly routed package.
        if (relativePaths.Count > 50_000)
            return new(GameModIntakeKind.Unknown, null,
                "Package identity inventory exceeds 50,000 paths; review smaller groups.", []);

        if (ManagerDistributionLayout.Directories(relativePaths).Any())
            return new(GameModIntakeKind.Unknown, null, ManagerDistributionLayout.Reason, []);

        if (string.IsNullOrWhiteSpace(declaredGame) && PlatinumPlayerPairLayout.Read(relativePaths) is not null)
            return new(GameModIntakeKind.Unknown, null,
                "Found a paired player asset package. Select the game installation before importing.", []);

        // A familiar archive title must never override a different game's strongly
        // characteristic payload, even if that game is not registered locally.
        // Documentation and screenshots may quote another game's directory layout.
        // They are not deployable payload evidence for automatic game routing.
        var payloadPaths = relativePaths.Where(IsDeployablePayloadEvidencePath).ToArray();
        var hasNativePcSignature = payloadPaths.Any(HasNativePcSegment) || MhwNativePcArmorLayout.IsPackage(payloadPaths);
        var hasStellarBladeSignature = payloadPaths.Any(HasStellarBladeSignature);
        var movies = UnrealMovieLayout.Read(relativePaths);
        var mounts = payloadPaths.Where(UnrealPakLayout.IsMember)
            .Select(UnrealPakLayout.ProjectMount).OfType<string>()
            .Concat(movies is null ? [] : [movies.PakMount])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var mountedGames = games.Where(game => (movies is null || movies.Matches(game)) && mounts.Contains(
            UnrealPakLayout.ProjectMount(game.ModRootRelativePath ?? ""), StringComparer.OrdinalIgnoreCase)).ToArray();
        var scriptMounts = payloadPaths.Select(Ue4ssPackageLayout.ProjectModRoot).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // Modern and legacy UE4SS roots can name the same Unreal project.
        var scriptProjects = scriptMounts.Select(root => root[..root.IndexOf('/')])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var scriptGames = games.Where(game => Ue4ssPackageLayout.ModRoots(game)
            .Any(root => scriptMounts.Contains(root, StringComparer.OrdinalIgnoreCase))).ToArray();
        // One project's Content/Paks and UE4SS directories corroborate each
        // other even when neither layout matches a registered game.
        var sameProject = scriptProjects.Length == 1 && mounts.Length == 1 &&
            scriptProjects[0].Equals(mounts[0][..mounts[0].IndexOf('/')], StringComparison.OrdinalIgnoreCase);
        var sameUnregisteredProject = sameProject && scriptGames.Length == 0 &&
            mountedGames.Length == 0 && string.IsNullOrWhiteSpace(declaredGame);
        if (scriptProjects.Length > 1 || scriptGames.Length > 1 ||
            (scriptMounts.Length > 0 && (hasNativePcSignature ||
                (mounts.Length > 0 && !sameUnregisteredProject && (!sameProject || scriptGames.Length != 1 || mountedGames.Length != 1 ||
                    scriptGames[0].Id != mountedGames[0].Id)))))
            return new(GameModIntakeKind.Ambiguous, null, "Conflicting project-qualified UE4SS and other loader identities.",
                scriptGames.Concat(mountedGames).Select(game => game.Id)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray());
        if (scriptMounts.Length > 0 && scriptGames.Length == 0)
            return new(GameModIntakeKind.Unknown, null, "The project UE4SS layout does not match a registered game.", []);
        if (mounts.Length > 1 || mountedGames.Length > 1 ||
            (mountedGames.Length > 0 && (hasNativePcSignature ||
                (hasStellarBladeSignature && !IsStellarBladeProfile(mountedGames[0])))))
            return new(GameModIntakeKind.Ambiguous, null, "Conflicting project loader identities.",
                mountedGames.Select(game => game.Id).ToArray());

        if (hasNativePcSignature && hasStellarBladeSignature)
            return new(GameModIntakeKind.Ambiguous,null,
                "Package mixes distinct MHW and Stellar Blade layouts; split or review.",[]);

        // A declared game from a local/package manifest must resolve to exactly one
        // registered game; an unknown declaration must not silently fall through to a guess.
        if (!string.IsNullOrWhiteSpace(declaredGame))
        {
            var declared = ResolveDeclaredGame(games, declaredGame);
            if (declared is null)
                return new(GameModIntakeKind.Unknown, null, "Package game metadata is not unique among registered games.", []);

            if (scriptMounts.Length > 0 && !scriptGames.Contains(declared))
                return new(GameModIntakeKind.Ambiguous, null,
                    "Declared game conflicts with the project UE4SS layout.", [declared.Id]);
            if (mounts.Length > 0 && !hasStellarBladeSignature && !mountedGames.Contains(declared))
                return new(GameModIntakeKind.Ambiguous, null,
                    "Declared game conflicts with the project Paks layout.", [declared.Id]);
            // A manifest can be mislabeled. Contradictory strong file signatures must
            // require review instead of overriding the contents or the declaration.
            if (hasNativePcSignature && !declared.IsMonsterHunterWorld)
                return new(GameModIntakeKind.Ambiguous, null,
                    "Declared game conflicts with Monster Hunter: World package files.",
                    games.FirstOrDefault(game => game.IsMonsterHunterWorld) is { } registeredMhw
                        ? [declared.Id, registeredMhw.Id] : [declared.Id]);
            if (hasStellarBladeSignature && !IsStellarBladeProfile(declared))
            {
                var stellarProfile = games.FirstOrDefault(IsStellarBladeProfile);
                return new(GameModIntakeKind.Ambiguous, null,
                    "Declared game conflicts with Stellar Blade package files.",
                    stellarProfile is null ? [declared.Id] : [declared.Id, stellarProfile.Id]);
            }
            // Game-root labels do not prove installation compatibility, but an
            // explicitly game-scoped payload for *another* registered game is
            // contradictory evidence. Require review rather than trusting the
            // package's unverified manifest over that concrete layout.
            var scopedConflicts = FindContradictoryGameScopes(games, declared, payloadPaths);
            if (scopedConflicts.Length > 0)
                return new(GameModIntakeKind.Ambiguous, null,
                    "Declared game conflicts with another registered game's scoped payload directory.",
                    new[] { declared.Id }.Concat(scopedConflicts).ToArray());

            return new(GameModIntakeKind.Identified, declared.Id,
                "Package manifest identifies a registered game.", [declared.Id]);
        }

        if (hasNativePcSignature && !games.Any(game => game.IsMonsterHunterWorld))
            return new(GameModIntakeKind.Unknown,null,
                "Package has an MHW nativePC layout, but Monster Hunter: World is not registered.",[]);
        if (hasStellarBladeSignature && !games.Any(IsStellarBladeProfile))
            return new(GameModIntakeKind.Unknown,null,
                "Package has a Stellar Blade layout, but Stellar Blade is not registered.",[]);

        if (mounts.Length > 0 && mountedGames.Length == 0 && !hasStellarBladeSignature)
            return new(GameModIntakeKind.Unknown, null, "The project Paks layout does not match a registered game.", []);

        var normalizedName = GameProfile.NormalizeId(sourceName);
        var normalizedEntries = payloadPaths.Select(GameProfile.NormalizeId).ToArray();
        var scores = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in games)
        {
            var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                game.Id,
                GameProfile.NormalizeId(game.DisplayName),
                GameProfile.NormalizeId(Path.GetFileNameWithoutExtension(game.ExecutableRelativePath))
            };
            if (!string.IsNullOrWhiteSpace(game.NexusGameDomain))
                aliases.Add(GameProfile.NormalizeId(game.NexusGameDomain));
            // Distinct, well-known game-family alias; a lone "nier" is accepted only
            // when it identifies exactly one registered game.
            if (game.Id.Equals("nier-automata", StringComparison.OrdinalIgnoreCase)
                && games.Count(other => other.Id.Contains("nier", StringComparison.OrdinalIgnoreCase)) == 1)
                aliases.Add("nier");
            if (game.IsMonsterHunterWorld) aliases.Add("mhw");
            if (game.Id.Equals("wuchang-fallen-feathers", StringComparison.OrdinalIgnoreCase))
                aliases.Add("wuchang");

            aliases.RemoveWhere(alias => alias.Length < 4 && alias != "mhw");
            var matchedName = aliases.Any(alias => HasTokenSequence(normalizedName, alias));
            var matchedEntries = normalizedEntries.Any(path => aliases.Any(alias => HasTokenSequence(path, alias)));
            var nativePc = game.IsMonsterHunterWorld && hasNativePcSignature;
            var stellarBlade = IsStellarBladeProfile(game) && hasStellarBladeSignature;

            var score = nativePc || stellarBlade || mountedGames.Contains(game) || scriptGames.Contains(game) ? 95 : 0;
            if (matchedName || matchedEntries) score = Math.Max(score, 85);
            if (score > 0) scores.Add(game.Id, score);
        }

        if (scores.Count == 0)
            return new(GameModIntakeKind.Unknown, null, "No game-specific identity evidence; generic mod files cannot be routed safely.", []);

        var ordered = scores.OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        if (ordered.Length > 1 && ordered[1].Value >= ordered[0].Value - 15)
            return new(GameModIntakeKind.Ambiguous, null, "Package matches multiple registered games.",
                ordered.Where(pair => pair.Value >= ordered[0].Value - 15).Select(pair => pair.Key).ToArray());

        return new(GameModIntakeKind.Identified, ordered[0].Key,
            "Package name or game-specific internal path matches a registered game.", [ordered[0].Key]);
    }

    /// <summary>
    /// Negative evidence only: a distinct registered game's folder below a
    /// known collection wrapper (or at the package root) contradicts a declared
    /// game. It never positively identifies a game or authorizes installation.
    /// Scan all paths once; ignore documentation trees and non-directory names.
    /// </summary>
    internal static GameProfile? ResolveDeclaredGame(IReadOnlyList<GameProfile> games, string declaration)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var key = GameProfile.NormalizeId(declaration);
        var matches = games.Where(game => GameProfile.IsCanonicalId(game.Id))
            .DistinctBy(game => game.Id, StringComparer.OrdinalIgnoreCase)
            .Where(game => game.Id.Equals(key, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(game.NexusGameDomain)
                    && GameProfile.NormalizeId(game.NexusGameDomain).Equals(key, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(game.SteamAppId)
                    && game.SteamAppId.Equals(declaration, StringComparison.OrdinalIgnoreCase)))
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static string[] FindContradictoryGameScopes(
        GameProfile[] games, GameProfile declared, IReadOnlyList<string> relativePaths)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var gameIdsByAlias = new Dictionary<string,HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in games)
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(game.Id, declared.Id)) continue;
            foreach (var alias in new[] { game.Id, game.DisplayName, game.NexusGameDomain, game.SteamAppId })
            {
                if (string.IsNullOrWhiteSpace(alias)) continue;
                var normalized = GameProfile.NormalizeId(alias);
                if (normalized.Length < 4) continue;
                if (!gameIdsByAlias.TryGetValue(normalized, out var ids))
                    gameIdsByAlias[normalized] = ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                ids.Add(game.Id);
            }
        }
        if (gameIdsByAlias.Count == 0) return [];

        var conflicting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in relativePaths)
        {
            var segments = path.Replace('\\', '/')
                .Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2 || IsDocumentationFolder(segments[0])) continue;

            var first = GameProfile.NormalizeId(segments[0]);
            if (gameIdsByAlias.TryGetValue(first, out var rootIds))
                conflicting.UnionWith(rootIds);
            for (var i = 0; i + 2 < segments.Length; i++)
            {
                if (!IsCollectionWrapper(segments[i])) continue;
                var scoped = GameProfile.NormalizeId(segments[i + 1]);
                if (gameIdsByAlias.TryGetValue(scoped, out var ids))
                    conflicting.UnionWith(ids);
            }
        }
        return conflicting.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// Supporting files are not proof that their example paths are installable assets.
    /// Preserve ordinary configuration/payload files (including .txt) and the full
    /// bounded inventory; this filter only affects consequential game identity.
    /// </summary>
    private static bool IsDeployablePayloadEvidencePath(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (string.IsNullOrWhiteSpace(path)) return false;
        var segments = path.Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return false;
        for (var i = 0; i < segments.Length - 1; i++)
            if (IsDocumentationFolder(segments[i])) return false;

        var filename = segments[^1];
        if (filename.StartsWith("readme", StringComparison.OrdinalIgnoreCase) ||
            filename.StartsWith("license", StringComparison.OrdinalIgnoreCase) ||
            filename.StartsWith("changelog", StringComparison.OrdinalIgnoreCase) ||
            filename.StartsWith("credits", StringComparison.OrdinalIgnoreCase) ||
            filename.StartsWith("screenshot", StringComparison.OrdinalIgnoreCase) ||
            filename.StartsWith("preview", StringComparison.OrdinalIgnoreCase) ||
            filename.StartsWith("thumbnail", StringComparison.OrdinalIgnoreCase) ||
            filename.StartsWith("thumb", StringComparison.OrdinalIgnoreCase) ||
            filename.Equals("cover.jpg", StringComparison.OrdinalIgnoreCase) ||
            filename.Equals("cover.png", StringComparison.OrdinalIgnoreCase))
            return false;
        return !Path.GetExtension(filename).Equals(".md", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDocumentationFolder(string name)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return name.Equals("docs", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("documentation", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("screenshots", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("images", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("readme", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("licenses", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCollectionWrapper(string name)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return name.Equals("mods", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("games", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("game", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("modpacks", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("mod-packs", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("downloads", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Only a canonical Stellar Blade deployment tree is distinctive;
    /// a generic .pak, .utoc or .ucas extension never identifies its game.</summary>
    private static bool HasStellarBladeSignature(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var segments = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 3 < segments.Length; i++)
            if (segments[i].Equals("SB", StringComparison.OrdinalIgnoreCase)
                && segments[i + 1].Equals("Content", StringComparison.OrdinalIgnoreCase)
                && segments[i + 2].Equals("Paks", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static bool IsStellarBladeProfile(GameProfile game)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return game.Id.Equals("stellar-blade", StringComparison.OrdinalIgnoreCase)
            || GameProfile.NormalizeId(game.DisplayName).Equals("stellar-blade", StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(game.NexusGameDomain)
                && GameProfile.NormalizeId(game.NexusGameDomain).Equals("stellarblade", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasNativePcSegment(string path)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Any(part => part.Equals("nativePC", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasTokenSequence(string normalized, string token)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(normalized)) return false;
        return ("-" + normalized + "-").Contains("-" + token + "-", StringComparison.OrdinalIgnoreCase);
    }
}
