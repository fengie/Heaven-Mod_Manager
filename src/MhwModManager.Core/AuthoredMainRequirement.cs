namespace MhwModManager.Core;

/// <summary>
/// Shared authored-family prerequisite evidence. A genuinely independent
/// Optional helper has no recorded main; retiring or deleting a verified main
/// must not transform a dependent overlay into such a helper.
/// </summary>
public sealed record AuthoredMainRequirement(
    bool Required,
    IReadOnlyList<ModDescriptor> RecordedMains,
    IReadOnlyList<ModDescriptor> CurrentMains)
{
    public static AuthoredMainRequirement Describe(IEnumerable<ModDescriptor> family)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var members = family.ToArray();
        var recorded = members.Where(mod => mod.FamilyRole == "Main")
            .OrderBy(mod => mod.Id, StringComparer.Ordinal).ToArray();
        return new(recorded.Length > 0 || members.Any(mod => mod.HasAuthoredMainEvidence),
            recorded, recorded.Where(mod => !mod.IsSuperseded).ToArray());
    }
}
