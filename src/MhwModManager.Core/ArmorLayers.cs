namespace MhwModManager.Core;

// Each layer is an independently journaled child of a specific captured base.
// A legacy model key alone never grants permission to activate an overlay.
public static class ArmorLayers
{
    public static string Prefix(string model)
    {
        using var trace=MasterDebugLog.BeginMethod();
        return model+":layer:";
    }

    public static string Key(string model,string basis,string layer)
    {
        using var trace=MasterDebugLog.BeginMethod();
        return Prefix(model)+basis+":"+layer;
    }

    public static string? Resolve(PlannerSnapshot snapshot, HashSet<string> enabled,
        Dictionary<string,string> selectedPaths)
    {
        using var trace=MasterDebugLog.BeginMethod();
        var bases=new HashSet<string>(StringComparer.Ordinal);
        var claimed=new HashSet<string>(PathRules.Comparer);
        foreach(var (key,layer) in snapshot.ArmorOutfitChoices)
        {
            var split=key.IndexOf(":layer:",StringComparison.OrdinalIgnoreCase);
            if(split<0) continue;
            var model=key[..split];
            if(!snapshot.ArmorOutfitChoices.TryGetValue(model,out var basis) ||
                !PathRules.Comparer.Equals(key,Key(model,basis,layer)) ||
                !basis.StartsWith("outfit-",StringComparison.Ordinal) || !layer.StartsWith("outfit-",StringComparison.Ordinal) ||
                !enabled.Contains(basis) || !enabled.Contains(layer) || basis==layer)
                return "An outfit layer or its base is unavailable. Remove the layer or choose a new base.";
            bases.Add(basis);
            var files=snapshot.Files.Where(f=>f.ModId==layer).ToArray();
            if(files.Length==0 || files.Length>=snapshot.Files.Count(f=>f.ModId==basis))
                return "An outfit layer must replace only part of its base.";
            foreach(var file in files)
            {
                if(!PathRules.TryGetArmorComponent(file.Path,out var target,out _) ||
                    !PathRules.Comparer.Equals(model,target) || !claimed.Add(file.Path) ||
                    !selectedPaths.TryGetValue(file.Path,out var owner) || owner!=basis)
                    return "Outfit layers must replace distinct files in the selected base. Remove the conflicting layer first.";
                selectedPaths[file.Path]=layer;
            }
        }
        bases.ExceptWith(selectedPaths.Values);
        return bases.Count==0?null:"The layers replace the entire base. Remove a layer before adding another.";
    }
}