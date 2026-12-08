using System.Text;

namespace MhwModManager.Core;

public enum UnrealIniProfile
{
    Standard,
    WuchangBlueprintLoader
}

public sealed record UnrealIniContribution(string SourceId, int LoadOrder, byte[] Bytes);
public sealed record UnrealIniBlocker(string Code, string Section, string Key, IReadOnlyList<string> SourceIds);
public sealed record UnrealIniComposition(byte[]? Bytes, IReadOnlyList<UnrealIniBlocker> Blockers);

/// <summary>
/// Pure, conservative composition of original Unreal INI bytes against an immutable
/// baseline. No filesystem, deployment authority or game-specific path discovery.
/// Recompute from the original baseline for every selected contribution set.
/// </summary>
public static class UnrealIniComposer
{
    public const int MaxDocumentBytes = 1024 * 1024;
    public const int MaxTotalBytes = 16 * 1024 * 1024;
    public const int MaxContributions = 128;
    public const string WuchangBlueprintSection =
        "/Game/Mods/WFF_BPLoader/WBP_WFF_BPLoader.WBP_WFF_BPLoader_C";

    public static UnrealIniComposition Compose(byte[] baseline,
        IReadOnlyList<UnrealIniContribution> contributions, UnrealIniProfile profile = UnrealIniProfile.Standard)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(contributions);
        if (!Enum.IsDefined(profile))
            throw new ArgumentOutOfRangeException(nameof(profile));

        if (baseline.Length > MaxDocumentBytes || contributions.Count > MaxContributions ||
            contributions.Any(mod => mod.Bytes.Length > MaxDocumentBytes) ||
            baseline.LongLength + contributions.Sum(mod => mod.Bytes.LongLength) > MaxTotalBytes)
            return Failure("ini-budget-exceeded", "", "", []);
        if (contributions.Count == 0) return new(baseline.ToArray(), []);

        if (contributions.Any(mod => string.IsNullOrWhiteSpace(mod.SourceId)) ||
            contributions.Select(mod => mod.SourceId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != contributions.Count ||
            contributions.Select(mod => mod.LoadOrder).Distinct().Count() != contributions.Count)
            return Failure("ambiguous-load-order", "", "", []);

        ParsedIni original;
        try { original = Parse(baseline, ""); }
        catch (Exception ex) when (ex is InvalidDataException or DecoderFallbackException)
        {
            return Failure("unsupported-ini-syntax", "", "", []);
        }
        var incoming = new List<IniEntry>();
        foreach (var mod in contributions.OrderBy(item => item.LoadOrder))
        {
            ParsedIni parsed;
            try { parsed = Parse(mod.Bytes, mod.SourceId); }
            catch (Exception ex) when (ex is InvalidDataException or DecoderFallbackException)
            {
                return Failure("unsupported-ini-syntax", "", "", [mod.SourceId]);
            }

            var repeated = parsed.Sections.GroupBy(section => section.Name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (repeated is not null)
                return Failure("ambiguous-section", repeated.Key, "", [mod.SourceId]);
            incoming.AddRange(parsed.Entries);
        }

        var sections = original.Sections.ToLookup(section => section.Name, StringComparer.OrdinalIgnoreCase);
        var originalEntries = original.Entries.ToLookup(entry => entry.Section, StringComparer.OrdinalIgnoreCase);
        var replacements = new Dictionary<int, string>();
        var insertions = new Dictionary<int, List<string>>();
        var appendedSections = new List<string>();
        var blockers = new List<UnrealIniBlocker>();

        // Preserve authored load order within a key. Different keys are independent;
        // use first occurrence in the explicit contribution order to order new keys.
        foreach (var section in incoming.GroupBy(entry => entry.Section, StringComparer.OrdinalIgnoreCase))
        {
            var originalSections = sections[section.Key].ToArray();
            if (originalSections.Length > 1 ||
                section.Select(entry => entry.Section).Distinct(StringComparer.Ordinal).Skip(1).Any() ||
                (originalSections.Length == 1 &&
                    !originalSections[0].Name.Equals(section.Key, StringComparison.Ordinal)))
            {
                blockers.Add(new("ambiguous-section", section.Key, "", SourceIds(section)));
                continue;
            }

            var existing = originalEntries[section.Key].ToLookup(entry => entry.Key, StringComparer.OrdinalIgnoreCase);
            var additions = new List<string>();
            foreach (var key in section.GroupBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
            {
                var changes = key.ToArray();
                var before = existing[key.Key].ToArray();
                var sources = SourceIds(changes);
                if (changes.Select(entry => entry.Key).Concat(before.Select(entry => entry.Key))
                    .Distinct(StringComparer.Ordinal).Skip(1).Any())
                {
                    blockers.Add(new("ambiguous-key-casing", section.Key, key.Key, sources));
                    continue;
                }

                var registry = profile == UnrealIniProfile.WuchangBlueprintLoader &&
                    section.Key.Equals(WuchangBlueprintSection, StringComparison.Ordinal) &&
                    key.Key.Equals("Mods", StringComparison.Ordinal);
                var code = registry
                    ? AddRegistry(before, changes, additions)
                    : ComposeKey(before, changes, sources.Length, original.Lines, replacements, additions);
                if (code is not null)
                    blockers.Add(new(code, section.Key, key.Key, sources));
            }

            if (additions.Count == 0) continue;
            if (originalSections.Length == 0)
            {
                appendedSections.Add("[" + section.Key + "]");
                appendedSections.AddRange(additions);
                continue;
            }
            var index = originalSections[0].EndIndex;
            if (!insertions.TryGetValue(index, out var lines))
                insertions.Add(index, lines = []);
            lines.AddRange(additions);
        }

        if (blockers.Count != 0) return new(null, blockers);
        // Existing-section additions must precede every new section header
        // at EOF, regardless of the order in which contributors mention them.
        if (appendedSections.Count != 0)
        {
            if (!insertions.TryGetValue(original.Lines.Count, out var tail))
                insertions.Add(original.Lines.Count, tail = []);
            tail.AddRange(appendedSections);
        }
        if (replacements.Count == 0 && insertions.Count == 0) return new(baseline.ToArray(), []);

        var text = Render(original.Lines, replacements, insertions);
        if ((long)original.Encoding.GetByteCount(text) + original.PreambleLength > MaxTotalBytes)
            return Failure("ini-budget-exceeded", "", "", []);
        var payload = original.Encoding.GetBytes(text);
        byte[] bytes = [.. baseline.AsSpan(0, original.PreambleLength), .. payload];
        return new(bytes, []);
    }

    private static UnrealIniComposition Failure(string code, string section, string key, string[] sources)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return new(null, [new(code, section, key, sources)]);
    }

    private static string[] SourceIds(IEnumerable<IniEntry> entries)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return entries.Select(entry => entry.SourceId).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static string? AddRegistry(IniEntry[] before, IniEntry[] changes, List<string> additions)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in before.Concat(changes))
        {
            if (entry.Operator != '\0' || !ValidRegistryName(entry.Value))
                return "unsupported-registry-value";
            if (names.TryGetValue(entry.Value, out var known) &&
                !known.Equals(entry.Value, StringComparison.Ordinal))
                return "ambiguous-registry-identity";
            names[entry.Value] = entry.Value;
        }

        var existing = before.Select(entry => entry.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in changes)
            if (existing.Add(entry.Value))
                additions.Add(entry.Raw);
        return null;
    }

    private static bool ValidRegistryName(string value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return value.Length is > 0 and <= 255 &&
            !value.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) &&
            !value.Any(ch => ch is '/' or '\\' or '[' or ']' or ';' or '#' or '=' or '"' or '\'' ||
                char.IsControl(ch)) &&
            PathRules.IsSafeArchiveRelativePath(value);
    }

    private static string? ComposeKey(IniEntry[] before, IniEntry[] changes, int providers,
        List<RawLine> original, Dictionary<int, string> replacements, List<string> additions)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (changes.Where(entry => entry.Operator == '\0')
            .GroupBy(entry => entry.SourceId, StringComparer.Ordinal).Any(group => group.Count() > 1))
            return "ambiguous-repeated-key";

        if (changes.All(entry => entry.Operator == '\0'))
        {
            if (before.Length > 1 || before.Any(entry => entry.Operator != '\0'))
                return "ambiguous-existing-key";
            if (changes.Select(entry => entry.Value).Distinct(StringComparer.Ordinal).Skip(1).Any())
                return "conflicting-scalar";

            var change = changes[0];
            if (before.Length == 0)
                additions.Add(change.Raw);
            else if (!before[0].Value.Equals(change.Value, StringComparison.Ordinal))
            {
                var index = before[0].LineIndex;
                var raw = original[index].Text;
                replacements[index] = raw[..(raw.IndexOf('=') + 1)] + change.Value;
            }
            return null;
        }

        // Preserve explicit UE operators and their order rather than reducing
        // array entries to a dictionary. Multiple independent contributors may
        // only combine additive operations; reset/removal/replacement is a review
        // boundary when another mod also contributes to the same key.
        if (before.Count(entry => entry.Operator == '\0') > 1)
            return "ambiguous-existing-key";
        if (providers > 1 && changes.Any(entry => entry.Operator is not ('+' or '.')))
            return "conflicting-array-operations";
        additions.AddRange(changes.Select(entry => entry.Raw));
        return null;
    }

    private static string Render(List<RawLine> lines, Dictionary<int, string> replacements,
        Dictionary<int, List<string>> insertions)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var newline = lines.FirstOrDefault(line => line.Ending.Length > 0)?.Ending ?? "\r\n";
        var result = new StringBuilder();
        for (var index = 0; index <= lines.Count; index++)
        {
            if (insertions.TryGetValue(index, out var added))
            {
                if (result.Length > 0 && result[^1] is not ('\r' or '\n'))
                    result.Append(newline);
                foreach (var text in added)
                    result.Append(text).Append(newline);
            }
            if (index == lines.Count) break;
            var line = lines[index];
            result.Append(replacements.GetValueOrDefault(index, line.Text)).Append(line.Ending);
        }
        return result.ToString();
    }

    private static ParsedIni Parse(byte[] bytes, string sourceId)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var (encoding, preamble) = DetectEncoding(bytes);
        var text = encoding.GetString(bytes, preamble, bytes.Length - preamble);
        var lines = SplitLines(text);
        var sections = new List<SectionSpan>();
        var entries = new List<IniEntry>();
        string? section = null;
        for (var index = 0; index < lines.Count; index++)
        {
            var raw = lines[index].Text;
            if (raw.Any(ch => char.IsControl(ch) && ch != '\t'))
                throw new InvalidDataException("INI contains unsupported control characters.");
            var trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed[0] is ';' or '#') continue;
            if (trimmed[0] == '[')
            {
                if (trimmed.Length < 3 || trimmed[^1] != ']')
                    throw new InvalidDataException("Invalid INI section.");
                var name = trimmed[1..^1].Trim();
                if (name.Length == 0 || name.IndexOfAny(['[', ']']) >= 0)
                    throw new InvalidDataException("Invalid INI section name.");
                if (sections.Count > 0)
                    sections[^1] = sections[^1] with { EndIndex = index };
                section = name;
                sections.Add(new(name, lines.Count));
                continue;
            }

            var separator = raw.IndexOf('=');
            if (section is null || separator <= 0)
                throw new InvalidDataException("INI assignment requires a section and key.");
            var token = raw[..separator].Trim();
            var op = token.Length > 0 && token[0] is '+' or '-' or '.' or '!' ? token[0] : '\0';
            var key = op == '\0' ? token : token[1..];
            if (key.Length == 0 || !char.IsLetterOrDigit(key[0]) && key[0] != '_' ||
                key.Any(ch => !char.IsLetterOrDigit(ch) && ch is not ('_' or '.' or '-')))
                throw new InvalidDataException("INI uses an unsupported key syntax.");
            entries.Add(new(section, key, op, raw[(separator + 1)..].Trim(), raw, index, sourceId));
        }
        return new(encoding, preamble, lines, sections, entries);
    }

    private static (Encoding Encoding, int PreambleLength) DetectEncoding(byte[] bytes)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (bytes.Length >= 4 &&
            ((bytes[0] == 0xff && bytes[1] == 0xfe && bytes[2] == 0 && bytes[3] == 0) ||
             (bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0xfe && bytes[3] == 0xff)))
            throw new InvalidDataException("UTF-32 INI is not supported.");
        if (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf)
            return (new UTF8Encoding(false, true), 3);
        if (bytes.Length >= 2 && bytes[0] == 0xff && bytes[1] == 0xfe)
            return (new UnicodeEncoding(false, false, true), 2);
        if (bytes.Length >= 2 && bytes[0] == 0xfe && bytes[1] == 0xff)
            return (new UnicodeEncoding(true, false, true), 2);
        return (new UTF8Encoding(false, true), 0);
    }

    private static List<RawLine> SplitLines(string text)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var result = new List<RawLine>();
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] is not ('\r' or '\n')) continue;
            var end = index;
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                index++;
            result.Add(new(text[start..end], text[end..(index + 1)]));
            start = index + 1;
        }
        if (start < text.Length) result.Add(new(text[start..], ""));
        return result;
    }

    private sealed record RawLine(string Text, string Ending);
    private sealed record SectionSpan(string Name, int EndIndex);
    private sealed record IniEntry(string Section, string Key, char Operator, string Value,
        string Raw, int LineIndex, string SourceId);
    private sealed record ParsedIni(Encoding Encoding, int PreambleLength, List<RawLine> Lines,
        List<SectionSpan> Sections, List<IniEntry> Entries);
}
