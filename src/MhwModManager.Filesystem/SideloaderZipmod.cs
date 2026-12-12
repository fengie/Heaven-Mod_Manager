using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using MhwModManager.Core;

namespace MhwModManager.Filesystem;

/// <summary>Reads only the root metadata of an intact Sideloader package.</summary>
public sealed record SideloaderZipmod(string Id, string? Version, IReadOnlyList<string> Games)
{
    private const int MaximumManifestBytes = 64 * 1024;
    public const long MaximumContainerBytes = 128L * 1024 * 1024;

    public static bool IsContainerPath(string path)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return PathRules.Comparer.Equals(Path.GetExtension(path), ".zipmod");
    }

    public static bool HasArchiveExtension(string path)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return IsContainerPath(path) || PathRules.Comparer.Equals(Path.GetExtension(path), ".zip");
    }

    // Plain ZIPs used as zipmods share the root manifest and the loader's own payload layout.
    // An ordinary archive with a manifest or an outer transport with a nested manifest is insufficient.
    public static bool HasArchiveLayout(ArchiveInspection inspection)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return !inspection.HasSuspiciousPaths &&
            inspection.Entries.Any(entry => !entry.IsDirectory &&
                PathRules.Comparer.Equals(entry.Key, "manifest.xml")) &&
            inspection.Entries.Where(entry => !entry.IsDirectory).Select(entry => entry.Key.Replace('/', '\\'))
                .Any(path => path.StartsWith(@"abdata\", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(@"list\characustom\", StringComparison.OrdinalIgnoreCase));
    }

    public static bool SupportsProfile(GameProfile game)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return GameName(game) is not null;
    }

    public bool Matches(GameProfile game)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var name = GameName(game);
        return name is not null && (Games.Count == 0 || Games.Contains(name, PathRules.Comparer));
    }

    internal static void VerifyForProfile(Stream input, GameProfile? game)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (game is null || !SupportsProfile(game) || !Read(input).Matches(game))
            throw new InvalidDataException("The Sideloader manifest does not support this registered game.");
    }

    public static SideloaderZipmod Read(Stream input)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!input.CanRead || !input.CanSeek || input.Length is <= 0 or > MaximumContainerBytes)
            throw new InvalidDataException("The Sideloader archive exceeds the supported inspection size.");
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count is < 2 or > 4096)
            throw new InvalidDataException("The Sideloader archive has an unsupported member count.");
        var paths = new HashSet<string>(PathRules.Comparer);
        ZipArchiveEntry? manifest = null;
        foreach (var entry in archive.Entries)
        {
            var path = entry.FullName.Replace('\\', '/').TrimEnd('/');
            if (!PathRules.IsSafeArchiveRelativePath(path) || !paths.Add(path))
                throw new InvalidDataException("The Sideloader archive has unsafe or colliding paths.");
            if (PathRules.Comparer.Equals(entry.FullName, "manifest.xml")) manifest = entry;
        }
        if (manifest is null || manifest.Length is <= 0 or > MaximumManifestBytes)
            throw new InvalidDataException("The Sideloader archive needs one bounded root manifest.xml.");

        // The planner sees only the intact container, so inspect its members here.
        if (ManagerDistributionLayout.Directories(archive.Entries
            .Where(entry => !entry.FullName.EndsWith('/') && !entry.FullName.EndsWith('\\'))
            .Select(entry => entry.FullName)).Any())
            throw new InvalidDataException("A Sideloader mod cannot include a Manager distribution.");

        using var metadata = manifest.Open();
        using var reader = XmlReader.Create(metadata, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumManifestBytes
        });
        XElement? root;
        try { root = XDocument.Load(reader).Root; }
        catch (XmlException error) { throw new InvalidDataException("The Sideloader manifest XML is invalid.", error); }
        if (root?.Attribute("schema-ver")?.Value != "1")
            throw new InvalidDataException("This Sideloader manifest schema is unsupported.");
        var id = root?.Element("guid")?.Value.Trim();
        if (root?.Name != "manifest" || string.IsNullOrWhiteSpace(id) || id.Length > 512)
            throw new InvalidDataException("The Sideloader manifest needs a mod identifier.");
        return new(id, root.Element("version")?.Value.Trim(),
            root.Elements("game").Select(game => game.Value.Trim()).Where(name => name.Length > 0)
                .Select(NormalizeName).Distinct(PathRules.Comparer).ToArray());
    }

    private static string? GameName(GameProfile game)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!PathRules.Comparer.Equals(game.AdapterId, "bepinex")) return null;
        return NormalizeName(Path.GetFileNameWithoutExtension(game.ExecutableRelativePath)) switch
        {
            "honeyselect2" => "honeyselect2",
            "koikatsu" => "koikatsu",
            _ => null
        };
    }

    private static string NormalizeName(string name)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var normalized = string.Concat(name.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
        return normalized switch
        {
            "koikatu" or "kk" => "koikatsu",
            "hs2" => "honeyselect2",
            _ => normalized
        };
    }
}
