using System.Globalization;
using MhwModManager.Core;

namespace MhwModManager.Storage;

/// <summary>
/// Read-only presentation projections. Keeping these queries outside WPF prevents views/viewmodels
/// from becoming a second persistence layer while leaving ManagerDatabase's connection/transaction
/// infrastructure authoritative.
/// </summary>
public sealed class PresentationReadRepository(ManagerDatabase db)
{
    public async Task<IReadOnlyList<ActivityEntry>> GetRecentActivityAsync(int limit = 300, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"limit={limit}");
        if (limit <= 0) return Array.Empty<ActivityEntry>();

        var rows = new List<ActivityEntry>();
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id,state,description,started_at FROM operations
            UNION ALL
            SELECT id,severity,message,time FROM automation_events
            ORDER BY started_at DESC LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            rows.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        return rows;
    }

    public async Task<ILookup<string, ArmorOutfitOption>> GetArmorOptionsAsync(CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var available = (await db.GetModsAsync(ct)).Where(m => !m.IsSuperseded && !m.RequiresLayoutReview)
            .ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        var options = new List<ArmorOutfitOption>();
        await using var connection = await db.OpenAsync(ct);
        await using var query = connection.CreateCommand();
        query.CommandText = """
            WITH sources AS (
                SELECT m.id, COALESCE(s.value,m.id) AS source_id
                FROM mods m LEFT JOIN settings s ON s.key=$prefix||m.id
            )
            SELECT f.model_id, s.source_id, GROUP_CONCAT(DISTINCT f.component),
                   COUNT(DISTINCT f.path), COUNT(DISTINCT d.path), MAX(c.mod_id IS NOT NULL)
            FROM mod_file_armor f
            JOIN sources s ON s.id=f.mod_id
            LEFT JOIN deployment_manifest d ON d.path=f.path AND d.provider_mod_id=f.mod_id
            LEFT JOIN armor_outfit_choices c ON c.model_id=f.model_id AND c.mod_id=f.mod_id
            GROUP BY f.model_id,s.source_id ORDER BY f.model_id,s.source_id
            """;
        query.Parameters.AddWithValue("$prefix",ArmorOutfitPreference.ComponentSourcePrefix);
        await using (var rows = await query.ExecuteReaderAsync(ct))
        {
            while (await rows.ReadAsync(ct))
                if (available.TryGetValue(rows.GetString(1),out var mod))
                    options.Add(new(rows.GetString(0),mod.Id,mod.DisplayName,rows.GetString(2),
                        rows.GetInt32(3),rows.GetInt32(4),rows.GetBoolean(5)));
        }
        await DescribeOutfitOptionsAsync(connection,options,ct);
        return options.OrderByDescending(o => o.WinningFiles)
            .ThenBy(o => o.DisplayName,StringComparer.OrdinalIgnoreCase)
            .ToLookup(o => o.ModelId,StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsManual(string name)
    {
        using var trace = MasterDebugLog.BeginMethod();
        const string prefix = "Imported Manual Install ";
        return name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) &&
            DateTime.TryParseExact(name.AsSpan(prefix.Length),"yyyy-MM-dd HHmmss",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out _);
    }

    // Adoption captures many unrelated models in one folder. Match one model at a
    // time, using only complete indexed path/digest sets from selectable sources.
    private static async Task DescribeOutfitOptionsAsync(Microsoft.Data.Sqlite.SqliteConnection connection,
        List<ArmorOutfitOption> options, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        var names = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var files = new Dictionary<(string Model,string Mod),HashSet<string>>();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT model_id,name FROM armor_catalog ORDER BY series_id;
            SELECT f.model_id,f.mod_id,f.path,m.blob_sha256
            FROM mod_file_armor f JOIN mod_files m ON m.mod_id=f.mod_id AND m.path=f.path;
            """;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            names.TryAdd(reader.GetString(0),reader.GetString(1));
        await reader.NextResultAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var key = (reader.GetString(0),reader.GetString(1));
            if (!files.TryGetValue(key,out var set))
                files[key] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var digest = reader.GetString(3);
            if (digest.Length == 64 && digest.All(Uri.IsHexDigit))
                set.Add(reader.GetString(2) + "\0" + digest);
        }

        var named = options.Where(o => !IsManual(o.DisplayName) && !string.IsNullOrWhiteSpace(o.DisplayName))
            .ToLookup(o => o.ModelId,StringComparer.OrdinalIgnoreCase);
        var manualIndices = new List<int>();
        for (var i=0;i<options.Count;i++)
        {
            var option = options[i];
            if (!IsManual(option.DisplayName)) continue;
            manualIndices.Add(i);
            var label = names.GetValueOrDefault(option.ModelId,option.ModelId) + " (manual)";
            if (files.TryGetValue((option.ModelId,option.ModId),out var actual) &&
                actual.Count == option.FileCount && actual.Count > 0)
            {
                var matches = named[option.ModelId].Where(candidate =>
                    candidate.FileCount == actual.Count &&
                    files.TryGetValue((candidate.ModelId,candidate.ModId),out var other) &&
                    actual.SetEquals(other)).Take(2).ToArray();
                if (matches.Length == 1)
                    label = matches[0].DisplayName + " (manual copy)";
            }
            options[i] = option with { DisplayName = label };
        }

        var layers=new Dictionary<(string,string),string>();
        await using var layerQuery=connection.CreateCommand();
        layerQuery.CommandText="""
            SELECT c.model_id,c.mod_id,s.value FROM armor_outfit_choices c
            JOIN settings s ON s.key=$prefix||c.mod_id WHERE instr(c.model_id,':layer:')>0
            """;
        layerQuery.Parameters.AddWithValue("$prefix",ArmorOutfitPreference.ComponentSourcePrefix);
        await using var layerReader=await layerQuery.ExecuteReaderAsync(ct);
        while(await layerReader.ReadAsync(ct))
        {
            var key=layerReader.GetString(0);
            layers[(key[..key.IndexOf(':')],layerReader.GetString(2))]=layerReader.GetString(1);
        }
        var targets=files.ToDictionary(p=>p.Key,p=>p.Value.Select(x=>x.Split('\0')[0]).ToHashSet(PathRules.Comparer));
        foreach(var group in options.Select((item,index)=>(item,index)).GroupBy(x=>x.item.ModelId))
        {
            var rows=group.ToArray();
            foreach(var (item,index) in rows)
            {
                var key=(item.ModelId,item.ModId);
                layers.TryGetValue(key,out var layerId);
                options[index]=item with { LayerId=layerId };
                if(!targets.TryGetValue(key,out var paths) || paths.Count!=item.FileCount || paths.Count==0)continue;
                var bases=rows.Where(x=>x.item.FileCount>item.FileCount &&
                    targets.TryGetValue((item.ModelId,x.item.ModId),out var other) && other.Count==x.item.FileCount &&
                    paths.IsProperSubsetOf(other)).ToArray();
                var same=rows.Where(x=>x.item.FileCount==item.FileCount &&
                    files.TryGetValue((item.ModelId,x.item.ModId),out var other) && files[key].SetEquals(other))
                    .OrderByDescending(x=>x.item.IsPreferred || layers.ContainsKey((item.ModelId,x.item.ModId)))
                    .ThenByDescending(x=>x.item.WinningFiles).ThenBy(x=>manualIndices.Contains(x.index))
                    .ThenBy(x=>x.item.ModId,StringComparer.Ordinal).ToArray();
                options[index]=options[index] with {
                    IsPartial=bases.Length>0, FitsBase=bases.Any(x=>x.item.IsPreferred),
                    CopyOf=same[0].item.ModId==item.ModId?null:same[0].item.ModId,
                    Copies=same.Length };
            }
        }

        // Different manual captures can cover the same armor. Keep their identities
        // distinct even when the two captures supply exactly the same pieces.
        foreach (var group in manualIndices.GroupBy(i => (options[i].ModelId,options[i].DisplayName)))
        {
            if (group.Count() < 2) continue;
            foreach (var sameSize in group.GroupBy(i => options[i].FileCount))
            {
                var sequence = 0;
                foreach (var index in sameSize.OrderBy(i => options[i].ModId,StringComparer.Ordinal))
                {
                    var item = options[index];
                    var number = sameSize.Count() > 1 ? $" \u00b7 #{++sequence}" : string.Empty;
                    var unit = item.FileCount == 1 ? "file" : "files";
                    options[index] = item with { DisplayName = $"{item.DisplayName} \u00b7 {item.FileCount} {unit}{number}" };
                }
            }
        }
    }

    public async Task<IReadOnlyList<OutfitCoverageEntry>> GetOutfitCoverageAsync(CancellationToken ct = default)
    {
        using var trace = MasterDebugLog.BeginMethod();
        return await GetOutfitCoverageAsync(await GetArmorOptionsAsync(ct),ct);
    }

    public async Task<IReadOnlyList<OutfitCoverageEntry>> GetOutfitCoverageAsync(
        ILookup<string,ArmorOutfitOption> options, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var rows = new List<OutfitCoverageEntry>();
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT a.name,a.model_id,
                   GROUP_CONCAT(DISTINCT CASE WHEN dm.path IS NOT NULL THEN mfa.component END),
                   (SELECT st.value
                    FROM mod_file_armor px
                    JOIN mods mx ON mx.id=px.mod_id
                    JOIN settings st ON st.key='preview:'||mx.id
                    WHERE px.model_id=a.model_id AND length(st.value)>0
                    ORDER BY mx.enabled DESC,mx.priority DESC
                    LIMIT 1)
            FROM armor_catalog a
            LEFT JOIN mod_file_armor mfa ON mfa.model_id=a.model_id
            LEFT JOIN deployment_manifest dm ON dm.path=mfa.path AND dm.provider_mod_id=mfa.mod_id
            GROUP BY a.name,a.model_id
            ORDER BY MIN(a.series_id),a.model_id
            """;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var model = r.GetString(1);
            var choices = options[model].ToArray();
            var pieces = r.IsDBNull(2) ? string.Empty : r.GetString(2);
            var shown = pieces.Length == 0 ? choices.Where(o=>o.CopyOf is null || o.IsPreferred || o.IsLayer) : choices.Where(o => o.WinningFiles > 0);
            rows.Add(new(r.GetString(0),model,choices.Length,pieces,
                string.Join(", ",shown.Select(o => o.DisplayName)),
                r.IsDBNull(3) ? null : r.GetString(3)));
        }
        return rows;
    }
}

public sealed record ActivityEntry(string Id, string State, string Description, string StartedAt);
public sealed record OutfitCoverageEntry(string Armor, string ModelId, int AvailableProviders, string WinningPieces, string Providers, string? PreviewPath);

public sealed record ArmorOutfitSelection(string ModelId,string? ModId);
public sealed record ArmorOutfitOption(string ModelId,string ModId,string DisplayName,string Pieces,
    int FileCount,int WinningFiles,bool IsPreferred)
{
    public string? LayerId {get;init;}
    public bool IsLayer
    {
        get
        {
            using var trace=MasterDebugLog.BeginMethod();
            return LayerId is not null;
        }
    }
    public bool IsPartial {get;init;}
    public bool FitsBase {get;init;}
    public string? CopyOf {get;init;}
    public int Copies {get;init;}=1;
    public int SourceNumber {get;init;}
    public string LayerAction
    {
        get
        {
            using var trace=MasterDebugLog.BeginMethod();
            return IsLayer?"Remove layer":"Add layer";
        }
    }
    public string Summary
    {
        get
        {
            using var trace = MasterDebugLog.BeginMethod();
            return (SourceNumber>0?$"#{SourceNumber} | ":"") + (IsLayer?"Layer | ":IsPartial?"Partial replacement | ":"") +
                (Copies>1?$"{Copies} identical copies | ":"") + $"{Pieces} \u00b7 {WinningFiles} of {FileCount} files in use" + (IsPreferred ? " \u00b7 Preferred outfit" : "");
        }
    }
}
