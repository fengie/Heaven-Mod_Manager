using MhwModManager.Core;

namespace MhwModManager.Filesystem;

public sealed partial class CatalogService
{
    public async Task<IReadOnlySet<string>> ReconcileMissingEmptySourcesAsync(
        IReadOnlySet<string>? preserveIds=null,CancellationToken ct=default)
    {
        using var trace=MasterDebugLog.BeginMethod();
        var models=await db.GetModsAsync(true,ct);
        var identities=await db.GetModCatalogSourceIdentitiesAsync(ct);
        var indexed=identities.Where(row=>!row.CanInspectCollection).Select(row=>row.Id).ToHashSet(PathRules.Comparer);
        var protectedIds=await db.GetDiscoveryProtectedIdsAsync(ct);
        protectedIds.UnionWith(identities.Where(row=>row.HasSavedReferences).Select(row=>row.Id));
        if(preserveIds is not null) protectedIds.UnionWith(preserveIds);
        var pending=await db.GetSettingsByPrefixAsync("discovery.pending:",ct);
        protectedIds.UnionWith(pending.Values);
        var roots=new[]{modsRoot,legacyModsRoot}.Where(root=>!string.IsNullOrWhiteSpace(root)).Select(root=>root!);
        var hidden=MissingEmptySourceVisibility.Find(models,indexed,protectedIds,roots,ct);
        var previous=await db.GetSettingsByPrefixAsync(MissingEmptySourceVisibility.SettingPrefix,ct);
        foreach(var model in models)
        {
            ct.ThrowIfCancellationRequested();
            var key=MissingEmptySourceVisibility.SettingPrefix+model.Id;
            var value=hidden.Contains(model.Id)?"1":"0";
            if(previous.TryGetValue(key,out var before)?before!=value:value=="1")
                await db.SetSettingAsync(key,value,ct);
        }
        return hidden;
    }
}
