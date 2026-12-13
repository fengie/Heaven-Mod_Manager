using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Data;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class OutfitCommandTests
{
    [Fact]
    public Task Missing_captured_bytes_report_the_real_failure_without_activating_or_deploying() =>
        IsolatedWpfSession.RunAsync(async (services,ct)=>
        {
            const string target=@"nativePC\pl\f_equip\pl046_0000\body\mod\body.mod3";
            var source=Path.Combine(services.Paths.ModsRoot,"collection");
            var path=Path.Combine(source,target);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path,"preserved original outfit",ct);
            var original=new ModDescriptor("collection","collection","Original source",source,false,10);
            await services.Database.UpsertModAsync(original,ct);
            await services.Scanner.CaptureAsync(original,ct);
            var captured=Assert.Single(await services.Database.GetModFilesAsync(ct));
            var blob=services.Blobs.PathFor(captured.BlobSha256);
            File.Delete(blob);
            using var vm=new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled=false,ConfirmBeforeApply=false };
            await vm.Coverage.RefreshAsync(true,ct);
            var row=vm.OutfitRows.First(item=>item.ModelId=="pl046_0000");
            vm.SelectedOutfit=row;
            var feedback=new TextBox { DataContext=vm };
            feedback.SetBinding(TextBox.TextProperty,new Binding(nameof(MainWindowViewModel.OutfitFeedback)) { Mode=BindingMode.OneWay });
            await vm.ChooseOutfitCommand.ExecuteAsync(Assert.Single(row.Options));
            Assert.StartsWith("Outfit operation failed.",vm.OutfitFeedback);
            Assert.Contains(Path.GetFileName(blob),vm.OutfitFeedback,StringComparison.OrdinalIgnoreCase);
            Assert.Equal(vm.OutfitFeedback,feedback.Text);
            Assert.Same(row,vm.SelectedOutfit);
            Assert.False(Assert.Single(await services.Database.GetModsAsync(true,ct)).Enabled);
            Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).CurrentManifest);
            Assert.False(File.Exists(services.Executor.Destination(target)));
            Assert.Equal("preserved original outfit",await File.ReadAllTextAsync(path,ct));
        },DiscoveredGameProfiles.Load().Single(profile=>profile.IsMonsterHunterWorld));

    [Fact]
    public Task Real_captured_outfit_switches_both_ways_and_undo_restores_independent_answers()
    {
        var fixture=Environment.GetEnvironmentVariable("MHW_REAL_OUTFIT_FIXTURE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(fixture),"Owner-local captured outfit answer key was not supplied.");
        return IsolatedWpfSession.RunAsync(async (services,ct)=>
        {
            using var document=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(fixture!,"fixture.json"),ct));
            var data=document.RootElement;
            var model=data.GetProperty("model").GetString()!;
            var original=data.GetProperty("originalSource").GetString()!;
            var answers=new Dictionary<string,Dictionary<string,string>>(StringComparer.Ordinal);
            var baseline=new Dictionary<string,string>(PathRules.Comparer);
            foreach(var source in data.GetProperty("mods").EnumerateArray())
            {
                var id=source.GetProperty("key").GetString()!;
                Assert.Matches("^source-[0-9]+$",id);
                var folder=Path.Combine(services.Paths.ModsRoot,id);
                var expected=new Dictionary<string,string>(PathRules.Comparer);
                foreach(var file in source.GetProperty("files").EnumerateArray())
                {
                    var target=PathRules.Normalize(file.GetProperty("target").GetString()!);
                    var name=file.GetProperty("payload").GetString()!;
                    Assert.Equal(Path.GetFileName(name),name);
                    var payload=await File.ReadAllBytesAsync(Path.Combine(fixture!,name),ct);
                    var hash=Convert.ToHexStringLower(SHA256.HashData(payload));
                    Assert.Equal(file.GetProperty("sha256").GetString(),hash,ignoreCase:true);
                    var destination=target.StartsWith("root\\",StringComparison.OrdinalIgnoreCase)
                        ?Path.Combine(folder,"GameRoot",target[5..]):Path.Combine(folder,target);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    await File.WriteAllBytesAsync(destination,payload,ct);
                    expected.Add(target,hash);
                    if(source.GetProperty("enabled").GetBoolean()) baseline[target]=hash;
                }
                answers.Add(id,expected);
                var mod=new ModDescriptor(id,id,id,folder,source.GetProperty("enabled").GetBoolean(),source.GetProperty("priority").GetInt32());
                await services.Database.UpsertModAsync(mod,ct);
                await services.Scanner.CaptureAsync(mod,ct);
            }
            var initial=await services.PlannerSnapshots.LoadAsync(ct);
            var initialPlan=services.Planner.Build(initial);
            Assert.False(initialPlan.IsBlocked);
            Assert.True((await services.Executor.ApplyAsync(initialPlan,"private real baseline",ct:ct)).Success);
            using var vm=new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled=false,ConfirmBeforeApply=false };
            foreach(var family in LogicalModFamilies.Build(initial.Mods,initial.Files,services.Paths.Game))
                vm.Mods.Add(new ModRowViewModel(family,()=>{}));
            await vm.Coverage.RefreshAsync(true,ct);
            var row=vm.OutfitRows.First(row=>row.ModelId==model);
            vm.SelectedOutfit=row;
            var replacement=row.Options.Single(option=>option.ModId!=original && option.WinningFiles>0);
            var normal=new Dictionary<string,string>(baseline,PathRules.Comparer);
            foreach(var choice in new[]{original,replacement.ModId})
            {
                var option = row.Options.Single(o => o.ModId == choice);
                var targets = answers[choice].Where(file =>
                    PathRules.TryGetArmorComponent(file.Key,out var id,out _) && id==model).ToArray();
                Assert.NotEmpty(targets);
                var identical = targets.All(file => normal.TryGetValue(file.Key,out var previous) &&
                    StringComparer.OrdinalIgnoreCase.Equals(previous,file.Value));
                await vm.ChooseOutfitCommand.ExecuteAsync(option);
                Assert.Equal(identical
                    ? $"Provider changed to {option.DisplayName}. The outfit files have identical contents."
                    : "Outfit applied.",vm.OutfitFeedback);
                Assert.Same(row,vm.SelectedOutfit);
                Assert.Equal(2,row.Available);
                Assert.True(row.Options.Single(option=>option.ModId==choice).IsPreferred);
                foreach(var file in answers[choice].Where(file=>PathRules.TryGetArmorComponent(file.Key,out var id,out _) && id==model))
                    normal[file.Key]=file.Value;
                await VerifyAsync(normal);
                Assert.False((await services.Database.GetModsAsync(ct)).Single(mod=>mod.Id==original).Enabled);
            }
            await vm.ClearOutfitChoiceCommand.ExecuteAsync(row);
            Assert.Equal("Armor uses the normal load order.",vm.OutfitFeedback);
            Assert.False(row.HasPreference);
            await VerifyAsync(baseline);
            Assert.True((await services.Executor.UndoLastAsync(ct)).Success);
            await VerifyAsync(normal);
            Assert.True((await services.Executor.UndoLastAsync(ct)).Success);
            var originalState=new Dictionary<string,string>(baseline,PathRules.Comparer);
            foreach(var file in answers[original].Where(file=>PathRules.TryGetArmorComponent(file.Key,out var id,out _) && id==model))
                originalState[file.Key]=file.Value;
            await VerifyAsync(originalState);
            Assert.True((await services.Executor.UndoLastAsync(ct)).Success);
            await VerifyAsync(baseline);
            Console.WriteLine($"[real-outfit-command] sources={answers.Count} capturedFiles={answers.Sum(pair=>pair.Value.Count)} modelFiles={answers[original].Count(file=>PathRules.TryGetArmorComponent(file.Key,out var id,out _) && id==model)} bidirectional=true clear=true undo=true originalDisabled=true unrelatedPreserved=true");

            async Task VerifyAsync(IReadOnlyDictionary<string,string> expected)
            {
                foreach(var file in expected)
                {
                    await using var stream=File.OpenRead(services.Executor.Destination(file.Key));
                    Assert.Equal(file.Value,Convert.ToHexStringLower(await SHA256.HashDataAsync(stream,ct)),ignoreCase:true);
                }
                Assert.Equal(expected.Count,Directory.EnumerateFiles(services.Paths.Game.GameRoot,"*",SearchOption.AllDirectories)
                    .Count(path=>!PathRules.Comparer.Equals(path,services.Paths.Game.ExecutablePath)));
            }
        },DiscoveredGameProfiles.Load().Single(profile=>profile.IsMonsterHunterWorld));
    }

    [Fact]
    public Task Bidirectional_choice_and_normal_order_refresh_selected_row_without_enabling_unrelated_source_files() =>
        IsolatedWpfSession.RunAsync(async (services,ct)=>
        {
            const string model="pl046_0000";
            const string target=@"nativePC\pl\f_equip\pl046_0000\body\mod\body.mod3";
            const string other=@"nativePC\npc\npc002\mod\npc.mod3";
            foreach(var (id,enabled,body) in new[]{("collection",false,"original"),("outfit",true,"replacement"),("npc",true,"npc replacement")})
            {
                var source=Path.Combine(services.Paths.ModsRoot,id);
                var path=Path.Combine(source,id=="npc"?other:target);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path,body,ct);
                if(id=="collection")
                {
                    var extra=Path.Combine(source,other);
                    Directory.CreateDirectory(Path.GetDirectoryName(extra)!);
                    await File.WriteAllTextAsync(extra,"unrelated old npc",ct);
                }
                var mod=new ModDescriptor(id,id,id,source,enabled,10);
                await services.Database.UpsertModAsync(mod,ct);
                await services.Scanner.CaptureAsync(mod,ct);
            }
            var initial=await services.PlannerSnapshots.LoadAsync(ct);
            Assert.True((await services.Executor.ApplyAsync(services.Planner.Build(initial),"baseline",ct:ct)).Success);
            using var vm=new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled=false,ConfirmBeforeApply=false };
            foreach(var family in LogicalModFamilies.Build(initial.Mods,initial.Files,services.Paths.Game))
                vm.Mods.Add(new ModRowViewModel(family,()=>{}));
            await vm.Coverage.RefreshAsync(true,ct);
            var row=vm.OutfitRows.First(row=>row.ModelId==model);
            vm.SelectedOutfit=row;
            var original=row.Options.Single(option=>option.ModId=="collection");
            var replacement=row.Options.Single(option=>option.ModId=="outfit");
            await vm.ChooseOutfitCommand.ExecuteAsync(original);
            Assert.True(vm.OutfitFeedback=="Outfit applied.",vm.OutfitFeedback);
            Assert.Same(row,vm.SelectedOutfit);
            Assert.True(row.HasPreference);
            Assert.Equal("original",await File.ReadAllTextAsync(services.Executor.Destination(target),ct));
            Assert.Equal("npc replacement",await File.ReadAllTextAsync(services.Executor.Destination(other),ct));
            Assert.False((await services.Database.GetModsAsync(ct)).Single(mod=>mod.Id=="collection").Enabled);
            Assert.True(row.Options.Single(option=>option.ModId=="collection").IsPreferred);
            Assert.Equal(2,row.Available);
            await vm.ChooseOutfitCommand.ExecuteAsync(replacement);
            Assert.True(vm.OutfitFeedback=="Outfit applied.",vm.OutfitFeedback);
            Assert.Same(row,vm.SelectedOutfit);
            Assert.Equal("replacement",await File.ReadAllTextAsync(services.Executor.Destination(target),ct));
            Assert.True(row.Options.Single(option=>option.ModId=="outfit").IsPreferred);
            await vm.ClearOutfitChoiceCommand.ExecuteAsync(row);
            Assert.Equal("Armor uses the normal load order.",vm.OutfitFeedback);
            Assert.False(row.HasPreference);
            Assert.Equal("replacement",await File.ReadAllTextAsync(services.Executor.Destination(target),ct));
            Assert.Equal("npc replacement",await File.ReadAllTextAsync(services.Executor.Destination(other),ct));
            Assert.False((await services.Database.GetModsAsync(ct)).Single(mod=>mod.Id=="collection").Enabled);
            var beforeRevision=services.Executor.CommittedFileRevision;
            System.Collections.Specialized.NotifyCollectionChangedEventHandler? failRefresh=null;
            failRefresh=(_,_)=>
            {
                if(services.Executor.CommittedFileRevision<=beforeRevision) return;
                vm.Mods.CollectionChanged-=failRefresh;
                throw new IOException("Synthetic postcommit view refresh failure");
            };
            vm.Mods.CollectionChanged+=failRefresh;
            await vm.ChooseOutfitCommand.ExecuteAsync(original);
            vm.Mods.CollectionChanged-=failRefresh;
            Assert.StartsWith("Outfit change saved, but refreshing the view failed.",vm.OutfitFeedback);
            Assert.Contains("Synthetic postcommit",vm.OutfitFeedback);
            Assert.Equal("original",await File.ReadAllTextAsync(services.Executor.Destination(target),ct));
            Assert.Equal("npc replacement",await File.ReadAllTextAsync(services.Executor.Destination(other),ct));
            Assert.Empty(services.Database.GetPendingModIds());
        },DiscoveredGameProfiles.Load().Single(profile=>profile.IsMonsterHunterWorld));
}
