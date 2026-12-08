using System.Text;

namespace MhwModManager.Core;

public sealed record Ue4ssRegistrationContribution(string SourceId, string ModName, int LoadOrder, byte[] Bytes);
public sealed record Ue4ssRegistrationResult(byte[]? Bytes, string? BlockerCode, string? SourceId);

/// <summary>Conservative composition of one documented UE4SS mods.txt grammar
/// against immutable original bytes. The caller must establish exact loader
/// version, effective registry path, selected source identity and authority.
/// This class never opens a file, deploys a mod or infers runtime activation.</summary>
public static class Ue4ssRegistrationComposer
{
    public const int MaxDocumentBytes = 1024 * 1024;
    public const int MaxTotalBytes = 16 * 1024 * 1024;
    public const int MaxContributions = 256;
    private const string Keybinds = "Keybinds";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static Ue4ssRegistrationResult Compose(byte[] baseline,
        IReadOnlyList<Ue4ssRegistrationContribution> contributions)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(contributions);
        if (baseline.Length > MaxDocumentBytes || contributions.Count > MaxContributions ||
            contributions.Any(item => item.Bytes.Length > MaxDocumentBytes) ||
            baseline.LongLength + contributions.Sum(item => item.Bytes.LongLength) > MaxTotalBytes)
            return new(null, "registration-budget-exceeded", null);
        if (contributions.Count == 0) return new(baseline.ToArray(), null, null);
        if (contributions.Any(item => string.IsNullOrWhiteSpace(item.SourceId) || !ValidName(item.ModName) ||
                item.ModName.Equals(Keybinds, StringComparison.OrdinalIgnoreCase)) ||
            contributions.Select(item => item.SourceId).Distinct(PathRules.Comparer).Count() != contributions.Count ||
            contributions.Select(item => item.ModName).Distinct(PathRules.Comparer).Count() != contributions.Count ||
            contributions.Select(item => item.LoadOrder).Distinct().Count() != contributions.Count)
            return new(null, "ambiguous-contributions", null);

        var baselineError = Parse(baseline, out var original, out var originalText);
        if (baselineError is not null) return new(null, baselineError, null);
        var anchor = original.LastOrDefault();
        if (anchor is null || !anchor.Name.Equals(Keybinds, StringComparison.Ordinal))
            return new(null, "unsupported-keybinds-anchor", null);
        var known = original.ToDictionary(row => row.Name, PathRules.Comparer);
        var additions = new StringBuilder();
        var newline = originalText.IndexOf('\n') is var first && first >= 0 &&
            (first == 0 || originalText[first - 1] != '\r') ? "\n" : "\r\n";

        foreach (var item in contributions.OrderBy(item => item.LoadOrder))
        {
            if (known.ContainsKey(item.ModName))
                return new(null, "existing-registration", item.SourceId);
            var sourceError = Parse(item.Bytes, out var rows, out _);
            if (sourceError is not null) return new(null, sourceError, item.SourceId);
            var owned = rows.SingleOrDefault(row => row.Name.Equals(item.ModName, StringComparison.Ordinal));
            if (owned is null) return new(null, "missing-owned-registration", item.SourceId);

            // A full registry distributed in an archive may contain context,
            // but it cannot alter another mod or the built-in loader settings.
            foreach (var row in rows)
            {
                if (ReferenceEquals(row, owned)) continue;
                if (!known.TryGetValue(row.Name, out var existing) ||
                    !existing.Name.Equals(row.Name, StringComparison.Ordinal) || existing.Enabled != row.Enabled)
                    return new(null, "unowned-registration", item.SourceId);
            }
            additions.Append(owned.Name).Append(" : ").Append(owned.Enabled ? '1' : '0').Append(newline);
        }

        // Insert before the terminal Keybinds row AND its preceding comments,
        // so the original user's lines, ordering and trailing bytes survive.
        var text = originalText.Insert(anchor.StartBeforeTrivia, additions.ToString());
        if (StrictUtf8.GetByteCount(text) > MaxDocumentBytes)
            return new(null, "registration-budget-exceeded", null);
        return new(StrictUtf8.GetBytes(text), null, null);
    }

    private static string? Parse(byte[] bytes, out List<Registration> rows, out string text)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        rows = [];
        text = string.Empty;
        try { text = StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { return "unsupported-registration-encoding"; }
        // The narrow supported format is BOM-free UTF-8 with LF or CRLF.
        // Do not guess how an unknown loader handles a different encoding.
        if (text.Length != 0 && text[0] == '\ufeff')
            return "unsupported-registration-encoding";

        var names = new HashSet<string>(PathRules.Comparer);
        var start = 0;
        var triviaStart = 0;
        while (start < text.Length)
        {
            var lf = text.IndexOf('\n', start);
            var end = lf < 0 ? text.Length : lf;
            var next = lf < 0 ? end : end + 1;
            if (lf >= 0 && end > start && text[end - 1] == '\r') end--;
            var raw = text[start..end];
            if (raw.Any(character => char.IsControl(character) && character != '\t'))
                return "unsupported-registration-syntax";
            var line = raw.Trim(' ', '\t');
            if (line.Length != 0 && !line.StartsWith(';'))
            {
                var colon = line.IndexOf(':');
                if (colon <= 0) return "unsupported-registration-syntax";
                var name = line[..colon].Trim(' ', '\t');
                var state = line[(colon + 1)..].Trim(' ', '\t');
                if (!ValidName(name) || state is not ("0" or "1"))
                    return "unsupported-registration-syntax";
                if (!names.Add(name)) return "ambiguous-registration";
                rows.Add(new(name, state == "1", triviaStart));
                triviaStart = next;
            }
            start = next;
        }
        return null;
    }

    private static bool ValidName(string name)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return name.Length is > 0 and <= 255 &&
            name.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.') &&
            PathRules.IsSafeArchiveRelativePath(name);
    }

    private sealed record Registration(string Name, bool Enabled, int StartBeforeTrivia);
}
