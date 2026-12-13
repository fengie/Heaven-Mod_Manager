using System.Security.Cryptography;
using System.Text;
using MhwModManager.Core;
using MhwModManager.Storage;

namespace MhwModManager.Filesystem;

/// <summary>Materialize an explicit armor choice without enabling its source collection.</summary>
public sealed class ArmorOutfitComponentService(ManagerDatabase db, BlobStore blobs, CatalogService catalog, string modsRoot)
{
    public async Task<ModDescriptor> PrepareAsync(PlannerSnapshot snapshot, string sourceId, string modelId, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        sourceId=await db.GetSettingAsync(ArmorOutfitPreference.ComponentSourcePrefix+sourceId,ct) ?? sourceId;
        var source=snapshot.Mods.SingleOrDefault(mod=>mod.Id==sourceId)
            ?? throw new InvalidOperationException("This outfit source is no longer registered.");
        if (source.IsSuperseded || source.RequiresLayoutReview || source.NeedsRevalidation)
            throw new InvalidOperationException("Review this source package before choosing its outfit.");
        if(source.FamilyRole=="Optional" && source.FamilyId?.StartsWith("authored:",StringComparison.Ordinal)==true)
        {
            var requirement=AuthoredMainRequirement.Describe(snapshot.Mods.Where(mod=>mod.FamilyId==source.FamilyId));
            if(requirement.Required && (requirement.CurrentMains.Count!=1 || !requirement.CurrentMains[0].Enabled))
                throw new InvalidOperationException("Enable the required main package before choosing its optional outfit.");
        }
        var files=snapshot.Files.Where(file=>file.ModId==sourceId &&
            PathRules.TryGetArmorComponent(file.Path,out var model,out _) && PathRules.Comparer.Equals(model,modelId))
            .OrderBy(file=>file.Path,PathRules.Comparer).ToArray();
        if (files.Length==0 || files.Length>4096 || files.Sum(file=>file.Length)>512L*1024*1024)
            throw new InvalidOperationException("This armor's captured files are missing or exceed the safe outfit-copy limit.");
        if (files.Select(file=>file.Path).Distinct(PathRules.Comparer).Count()!=files.Length)
            throw new InvalidDataException("The captured outfit contains duplicate targets.");
        if(files.Select(file=>file.Path.StartsWith("root\\",StringComparison.OrdinalIgnoreCase)?file.Path[5..]:file.Path)
            .Distinct(PathRules.Comparer).Count()!=files.Length)
            throw new InvalidDataException("The captured outfit contains aliases for the same game target.");
        var identity=sourceId+"\n"+modelId+"\n"+string.Join("\n",files.Select(file=>file.Path.ToLowerInvariant()+"\t"+file.BlobSha256));
        var fingerprint=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        var destination=Path.Combine(modsRoot,"Outfit "+modelId+" "+fingerprint);
        var componentId="outfit-"+fingerprint;
        var custodyKey=ArmorOutfitPreference.ComponentSourcePrefix+componentId;
        OrdinaryAncestors(modsRoot);
        Directory.CreateDirectory(modsRoot);
        var existed=Directory.Exists(destination);
        if(existed && await db.GetSettingAsync(custodyKey,ct)!=sourceId)
            throw new IOException("The existing outfit folder has no matching Manager ownership record.");
        if (!existed)
        {
            // A partial copy is outside the watched library and belongs only to this invocation.
            var stagingPath=Path.Combine(Path.GetDirectoryName(modsRoot)!,".outfit-copy-"+Guid.NewGuid().ToString("N"));
            if(Directory.Exists(stagingPath)||File.Exists(stagingPath)) throw new IOException("Outfit staging is already occupied.");
            var staging=Directory.CreateDirectory(stagingPath);
            try
            {
                Directory.CreateDirectory(Path.Combine(stagingPath,"nativePC"));
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var input=blobs.PathFor(file.BlobSha256);
                    await VerifyAsync(input,file,ct);
                    var output=Target(staging.FullName,file.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                    File.Copy(input,output,false);
                    await VerifyAsync(output,file,ct);
                }
                await RegisterAsync();
                staging.MoveTo(destination);
            }
            finally
            {
                // Only the original private staging path belongs to this cleanup.
                // DirectoryInfo may retain cached path/existence data after a move.
                if (Directory.Exists(stagingPath)) Directory.Delete(stagingPath,true);
            }
        }
        OrdinaryAncestors(destination);
        var observed=new List<string>();
        var pending=new Stack<string>(); pending.Push(destination);
        var directories=0;
        while(pending.TryPop(out var directory))
        {
            if(++directories>4096) throw new IOException("The outfit copy has too many directories.");
            foreach(var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if ((entry.Attributes&FileAttributes.ReparsePoint)!=0) throw new IOException("The outfit copy contains a redirected entry.");
                if (entry is DirectoryInfo) pending.Push(entry.FullName);
                else observed.Add(Path.GetRelativePath(destination,entry.FullName));
                if (observed.Count>files.Length || pending.Count>4096) throw new IOException("The outfit copy has unexpected members.");
            }
        }
        var expected=files.Select(file=>Path.GetRelativePath(destination,Target(destination,file.Path))).ToHashSet(PathRules.Comparer);
        if (!expected.SetEquals(observed)) throw new IOException("The existing outfit copy does not match its captured members.");
        foreach(var file in files) await VerifyAsync(Target(destination,file.Path),file,ct);
        var component=(await db.GetModsAsync(true,ct)).SingleOrDefault(mod=>mod.Id==componentId && PathRules.Comparer.Equals(mod.SourcePath,destination))
            ?? throw new InvalidOperationException("The captured outfit copy was not registered in the library.");
        if (!existed && component.Enabled) throw new InvalidOperationException("A new outfit component unexpectedly became enabled.");
        await catalog.EnsureCapturedAsync([component],ct);
        var captured=(await db.GetModFilesAsync(ct)).Where(file=>file.ModId==component.Id).ToDictionary(file=>file.Path,PathRules.Comparer);
        if(captured.Count!=files.Length || files.Any(file=>!captured.TryGetValue(file.Path,out var actual) ||
            actual.Length!=file.Length || !PathRules.Comparer.Equals(actual.BlobSha256,file.BlobSha256)))
            throw new IOException("The captured outfit index does not match its verified source members.");
        return component;

        async Task RegisterAsync()
        {
            using var trace = MasterDebugLog.BeginMethod();
            // Register a disabled, explicitly owned source before publication.
            // The ordinary watcher must never mistake it for an automatic import.
            await db.InsertDiscoveredModAsync(componentId,Path.GetFileName(destination),
                source.DisplayName+" · "+modelId+" outfit",destination,source.Priority,ct);
            var registered=(await db.GetModsAsync(true,ct)).SingleOrDefault(mod=>mod.Id==componentId);
            if(registered is null || !PathRules.Comparer.Equals(registered.SourcePath,destination))
                throw new IOException("The outfit component identity is already owned by another source.");
            if(registered.Enabled)
                throw new InvalidOperationException("The active outfit copy is missing. Restore or disable it before preparing a replacement.");
            await db.SetSettingAsync(custodyKey,sourceId,ct);
            await db.FinishDiscoveryAsync([componentId],ct);
        }
    }

    private static string Target(string root,string relative)
    {
        using var trace = MasterDebugLog.BeginMethod();
        if (!PathRules.IsSafeArchiveRelativePath(relative)) throw new InvalidDataException("Unsafe captured outfit target.");
        var key=PathRules.Normalize(relative);
        return key.StartsWith("root\\",StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(root,"GameRoot",key[5..]) : Path.Combine(root,key);
    }

    private static async Task VerifyAsync(string path,ModFileDescriptor file,CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        OrdinaryAncestors(path);
        await using var input=File.OpenRead(path);
        if(input.Length!=file.Length || !PathRules.Comparer.Equals(Convert.ToHexStringLower(await SHA256.HashDataAsync(input,ct)),file.BlobSha256))
            throw new IOException("The captured outfit bytes failed verification.");
    }

    private static void OrdinaryAncestors(string path)
    {
        using var trace = MasterDebugLog.BeginMethod();
        for(var current=Path.GetFullPath(path);!string.IsNullOrEmpty(current);current=Path.GetDirectoryName(current))
            if((File.Exists(current)||Directory.Exists(current)) && (File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("The outfit path contains a redirected component.");
    }
}
