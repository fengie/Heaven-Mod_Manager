using System.Globalization;
using MhwModManager.Core;

namespace MhwModManager.Storage;

/// <summary>
/// Read-only planner input projection. Mod state is intentionally loaded through ManagerDatabase
/// first, then the remaining planner tables are read through a second connection to preserve the
/// pre-extraction connection semantics.
/// </summary>
public sealed class PlannerSnapshotRepository(ManagerDatabase db)
{
    public Task<PlannerSnapshot> LoadAsync(CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return LoadAsync(null, ct);
    }

    public async Task<IReadOnlyList<(string Family,string Group,string Id,string? Selected)>> LoadExclusiveChoicesAsync(CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using var connection = await db.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.family_id,m.choice_group,m.mod_id,p.selected_mod_id
            FROM mod_family_members m LEFT JOIN family_preferences p
            ON p.family_id=m.family_id AND p.choice_group=m.choice_group
            WHERE m.choice_group IS NOT NULL AND m.choice_group<>''
            """;
        var entries = new List<(string,string,string,string?)>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            entries.Add((reader.GetString(0),reader.GetString(1),reader.GetString(2),reader.IsDBNull(3) ? null : reader.GetString(3)));
        return entries;
    }

    /// <summary>Loads all planner input, optionally restricting mod_files to the supplied mod IDs.</summary>
    public Task<PlannerSnapshot> LoadAsync(IReadOnlyCollection<string>? fileModIds, CancellationToken ct = default)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return LoadAsync(fileModIds,null,ct);
    }

    public Task<PlannerSnapshot> LoadAsync(IReadOnlyCollection<string>? fileModIds, ArmorOutfitSelection? selection, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return LoadCoreAsync(fileModIds, selection, null, ct);
    }

    /// <summary>Resolve staged overrides against the complete catalog before
    /// selecting file rows. Entries absent from the UI stage retain their
    /// persisted state; their enabled files must still participate in planning.</summary>
    public Task<PlannerSnapshot> LoadStagedAsync(
        IReadOnlyDictionary<string, (bool enabled, int priority)> stage, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(stage);
        var overrides = new Dictionary<string, (bool enabled, int priority)>(stage, PathRules.Comparer);
        return LoadCoreAsync(null, null, overrides, ct);
    }

    private async Task<PlannerSnapshot> LoadCoreAsync(IReadOnlyCollection<string>? fileModIds,
        ArmorOutfitSelection? selection, IReadOnlyDictionary<string, (bool enabled, int priority)>? stage,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();

        var mods = await db.GetModsAsync(ct);
        if (stage is not null)
        {
            mods = mods.Select(mod => stage.TryGetValue(mod.Id, out var value)
                ? mod with { Enabled = value.enabled, Priority = value.priority } : mod).ToArray();
            // Select canonical database IDs, not caller spellings or just the
            // entries whose UI rows have already been published.
            fileModIds = mods.Where(mod => mod.Enabled && !mod.IsSuperseded).Select(mod => mod.Id).ToArray();
        }
        var files = new List<ModFileDescriptor>();
        var rules = new List<ConflictRule>();
        var exact = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var resources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var manifest = new Dictionary<string, DeploymentManifestEntry>(StringComparer.OrdinalIgnoreCase);
        var originals = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        await using var c = await db.OpenAsync(ct);

        if (fileModIds is not { Count: 0 })
        {
            await using var cmd = c.CreateCommand();
            if (fileModIds is null)
            {
                cmd.CommandText = "SELECT mod_id,path,blob_sha256,fast_hash,length,last_write_utc,file_class FROM mod_files";
            }
            else
            {
                var ids = fileModIds.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var names = new string[ids.Length];
                for (var i = 0; i < ids.Length; i++)
                {
                    names[i] = "$m" + i.ToString(CultureInfo.InvariantCulture);
                    cmd.Parameters.AddWithValue(names[i], ids[i]);
                }
                cmd.CommandText = $"SELECT mod_id,path,blob_sha256,fast_hash,length,last_write_utc,file_class FROM mod_files WHERE mod_id IN ({string.Join(',', names)})";
            }

            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                files.Add(new(
                    r.GetString(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.GetInt64(4),
                    DateTimeOffset.Parse(r.GetString(5), CultureInfo.InvariantCulture),
                    Enum.Parse<FileClass>(r.GetString(6))));
        }

        await using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT id,kind,scope,left_mod_id,right_mod_id,winner_mod_id,path_pattern,reason,explicit,created_at FROM conflict_rules";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var rule = new ConflictRule(
                    r.GetString(0),
                    Enum.Parse<RuleKind>(r.GetString(1)),
                    Enum.Parse<RuleScope>(r.GetString(2)),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    r.IsDBNull(5) ? null : r.GetString(5),
                    r.IsDBNull(6) ? null : r.GetString(6),
                    r.GetString(7),
                    r.GetInt64(8) != 0,
                    DateTimeOffset.Parse(r.GetString(9), CultureInfo.InvariantCulture));
                rules.Add(rule);
                if (rule.Kind == RuleKind.ExactWinner && rule.PathPattern is not null && rule.WinnerModId is not null)
                    exact[rule.PathPattern] = rule.WinnerModId;
            }
        }

        var armorChoices = new Dictionary<string,string>(PathRules.Comparer);
        await using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT model_id,mod_id FROM armor_outfit_choices";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) armorChoices.Add(reader.GetString(0),reader.GetString(1));
        }
        if (selection is { ModId: { } modId }) armorChoices[selection.ModelId] = modId;
        else if (selection is not null) armorChoices.Remove(selection.ModelId);

        await using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT namespace,mod_id FROM resource_providers";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                resources[r.GetString(0)] = r.GetString(1);
        }

        await using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT path,provider_mod_id,blob_sha256,expected_live_sha256,rule_id,deployed_at FROM deployment_manifest";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var entry = new DeploymentManifestEntry(
                    r.GetString(0),
                    r.IsDBNull(1) ? null : r.GetString(1),
                    r.IsDBNull(2) ? null : r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    DateTimeOffset.Parse(r.GetString(5), CultureInfo.InvariantCulture));
                manifest[entry.Path] = entry;
            }
        }

        await using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT path,blob_sha256 FROM original_files";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                originals[r.GetString(0)] = r.IsDBNull(1) ? null : r.GetString(1);
        }

        return new(mods, files, rules, exact, resources, manifest, originals) { ArmorOutfitChoices=armorChoices };
    }
}
