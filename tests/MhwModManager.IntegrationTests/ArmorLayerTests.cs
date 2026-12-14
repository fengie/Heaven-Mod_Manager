using System.Windows.Controls;
using System.Windows.Markup;
using System.Xml.Linq;
using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class ArmorLayerTests
{
    [Fact]
    public Task Independent_layers_preserve_siblings_and_undo_even_after_reload() =>
        IsolatedWpfSession.RunAsync(async (services,ct)=>
        {
            const string model="pl046_0000";
            const string root=@"nativePC\pl\f_equip\pl046_0000\";
            string[] paths=[@"body\mod\body.mod3",@"body\mod\extra.mod3",@"leg\mod\leg.mod3",@"wst\mod\wst.mod3"];
            foreach(var (id,indices) in new (string,int[])[]{
                ("base",[0,1,2,3]),("copy",[0,1,2,3]),("top",[0]),("other",[0]),("belt",[3])})
            {
                var source=Path.Combine(services.Paths.ModsRoot,id);
                foreach(var i in indices)
                {
                    var file=Path.Combine(source,root+paths[i]);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    await File.WriteAllTextAsync(file,(id=="copy"?"base":id)+i,ct);
                }
                if(id=="copy")
                {
                    var extra=Path.Combine(source,root.Replace(model,"pl047_0000",StringComparison.Ordinal)+paths[0]);
                    Directory.CreateDirectory(Path.GetDirectoryName(extra)!);
                    await File.WriteAllTextAsync(extra,"unrelated",ct);
                }
                var mod=new ModDescriptor(id,id,id,source,false,10);
                await services.Database.UpsertModAsync(mod,ct);
                await services.Scanner.CaptureAsync(mod,ct);
            }
            var initial=await services.PlannerSnapshots.LoadAsync(ct);
            using var vm=new MainWindowViewModel(services){BackgroundMetadataRefreshEnabled=false,ConfirmBeforeApply=false};
            foreach(var family in LogicalModFamilies.Build(initial.Mods,initial.Files,services.Paths.Game))
                vm.Mods.Add(new ModRowViewModel(family,()=>{}));
            await vm.Coverage.RefreshAsync(true,ct);
            var row=vm.OutfitRows.First(r=>r.ModelId==model);
            vm.SelectedOutfit=row;
            Assert.True(row.Options.Count==5,string.Join(",",row.Options.Select(o=>o.ModId+o.FileCount)));
            Assert.Equal(5,row.Available);
            Assert.Equal(4,row.PickerOptions.Count);
            Assert.Equal("Outfits (4)",row.OptionsLabel);
            Assert.True(row.PickerOptions.Single(o=>o.ModId=="top").IsPartial);
            await vm.ChooseOutfitCommand.ExecuteAsync(row.PickerOptions.Single(o=>o.ModId=="base"));
            Assert.True(row.Options.Any(o=>o.IsPreferred),vm.OutfitFeedback);
            foreach(var id in (string[])["top","belt"])
            {
                var option=row.PickerOptions.Single(o=>o.ModId==id);
                Assert.True(option.FitsBase);
                await vm.ToggleArmorLayerCommand.ExecuteAsync(option);
                Assert.True(row.Options.Single(o=>o.ModId==id).IsLayer,vm.OutfitFeedback);
            }
            Assert.Equal("Layered",row.Status);
            void Check(string body)
            {
                Assert.Equal(new[]{body,"base1","base2","belt3"},
                    paths.Select(p=>File.ReadAllText(services.Executor.Destination(root+p))).ToArray());
            }
            Check("top0");
            var saved=await services.PlannerSnapshots.LoadAsync(ct);
            Assert.Equal(3,saved.ArmorOutfitChoices.Count);
            Assert.Empty(services.Planner.Build(saved).Changes);
            await vm.ToggleArmorLayerCommand.ExecuteAsync(row.Options.Single(o=>o.ModId=="other"));
            Assert.Contains("distinct",vm.OutfitFeedback);
            Check("top0");
            await vm.ToggleArmorLayerCommand.ExecuteAsync(row.Options.Single(o=>o.ModId=="top"));
            Check("base0");
            Assert.True((await services.Executor.UndoLastAsync(ct)).Success);
            Check("top0");
            Assert.Equal(3,(await services.PlannerSnapshots.LoadAsync(ct)).ArmorOutfitChoices.Count);
            Assert.Empty(services.Database.GetPendingModIds());
            await vm.Coverage.RefreshAsync(true,ct);
            await vm.ClearOutfitChoiceCommand.ExecuteAsync(row);
            Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).ArmorOutfitChoices);
            Assert.False(row.HasPreference);
            Assert.DoesNotContain(row.Options,o=>o.IsLayer);
            Assert.All(paths,p=>Assert.False(File.Exists(services.Executor.Destination(root+p))));
            Assert.True((await services.Executor.UndoLastAsync(ct)).Success);
            Check("top0");
        },DiscoveredGameProfiles.Load().Single(profile=>profile.IsMonsterHunterWorld));

    [Fact]
    public async Task Private_layer_cases_keep_every_non_replaced_file_and_undo()
    {
        var root=Environment.GetEnvironmentVariable("MHW_PRIVATE_LAYER_FIXTURE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(root),"No private layer cases supplied.");
        var ct=TestContext.Current.CancellationToken;
        var cases=System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,Dictionary<string,string>[]>>(
            await File.ReadAllTextAsync(Path.Combine(root!,"cases.json"),ct))!;
        Assert.InRange(cases.Count,1,32);
        foreach(var (model,packs) in cases)
        {
            Assert.InRange(packs.Length,2,16);
            await IsolatedWpfSession.RunAsync(async (services,token)=>
            {
                for(var i=0;i<packs.Length;i++)
                {
                    var id="source-"+i;
                    var folder=Path.Combine(services.Paths.ModsRoot,id);
                    Assert.InRange(packs[i].Count,1,512);
                    foreach(var (target,digest) in packs[i])
                    {
                        Assert.True(PathRules.IsSafeArchiveRelativePath(target));
                        Assert.True(PathRules.TryGetArmorComponent(target,out var armor,out _) && armor==model);
                        Assert.True(digest.Length==64 && digest.All(Uri.IsHexDigit));
                        var path=Path.GetFullPath(Path.Combine(folder,target));
                        Assert.StartsWith(folder+Path.DirectorySeparatorChar,path,StringComparison.OrdinalIgnoreCase);
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        File.Copy(Path.Combine(root!,digest),path);
                        Assert.True(await Matches(path,digest));
                    }
                    var mod=new ModDescriptor(id,id,id,folder,false,10);
                    await services.Database.UpsertModAsync(mod,token);
                    await services.Scanner.CaptureAsync(mod,token);
                }
                var initial=await services.PlannerSnapshots.LoadAsync(token);
                using var vm=new MainWindowViewModel(services){BackgroundMetadataRefreshEnabled=false,ConfirmBeforeApply=false};
                foreach(var family in LogicalModFamilies.Build(initial.Mods,initial.Files,services.Paths.Game))
                    vm.Mods.Add(new ModRowViewModel(family,()=>{}));
                await vm.Coverage.RefreshAsync(true,token);
                var row=vm.OutfitRows.First(r=>r.ModelId==model);
                vm.SelectedOutfit=row;
                var expected=new Dictionary<string,string>(packs[0],PathRules.Comparer);
                for(var i=0;i<packs.Length;i++)
                {
                    var choice=row.PickerOptions.Single(o=>o.ModId=="source-"+i);
                    if(i==0)await vm.ChooseOutfitCommand.ExecuteAsync(choice);
                    else
                    {
                        Assert.True(choice.FitsBase);
                        await vm.ToggleArmorLayerCommand.ExecuteAsync(choice);
                        foreach(var (target,digest) in packs[i])expected[target]=digest;
                    }
                    await Verify();
                }
                Assert.Equal("Layered",row.Status);
                for(var i=packs.Length-1;i>=1;i--)
                {
                    Assert.True((await services.Executor.UndoLastAsync(token)).Success);
                    foreach(var target in packs[i].Keys)expected[target]=packs[0][target];
                    await Verify();
                }
                async Task Verify()
                {
                    var snapshot=await services.PlannerSnapshots.LoadAsync(token);
                    Assert.Equal(expected.Count,snapshot.CurrentManifest.Count);
                    foreach(var (target,digest) in expected)
                        Assert.True(await Matches(services.Executor.Destination(target),digest));
                }
                async Task<bool> Matches(string path,string digest)
                {
                    await using var file=File.OpenRead(path);
                    return Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(file,token))==digest;
                }
            },DiscoveredGameProfiles.Load().Single(profile=>profile.IsMonsterHunterWorld));
        }
    }
    [Fact]
    public Task Zoom_and_duplicate_controls_change_only_the_visible_workspace() =>
        IsolatedWpfSession.RunAsync(async (_,ct)=>
        {
            var root=new DirectoryInfo(AppContext.BaseDirectory);
            while(root is not null && !File.Exists(Path.Combine(root.FullName,"MhwModManager.sln")))root=root.Parent;
            Assert.NotNull(root);
            var xml=XDocument.Load(Path.Combine(root.FullName,"src","MhwModManager.App","MainWindow.xaml"));
            XNamespace w="http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
            var slider=xml.Descendants(w+"Slider").Single(e=>(string?)e.Attribute(x+"Name")=="WorkspaceZoom");
            var scale=xml.Descendants().Single(e=>e.Name.LocalName=="WorkspaceNavigationTabs.LayoutTransform").Elements().Single();
            var check=xml.Descendants(w+"CheckBox").Single(e=>(string?)e.Attribute(x+"Name")=="ShowCopies");
            var style=xml.Descendants(w+"ItemsControl.Style").Single(e=>e.ToString().Contains("PickerOptions",StringComparison.Ordinal));
            var panel=(StackPanel)XamlReader.Parse(new XElement(w+"StackPanel",new XAttribute(XNamespace.Xmlns+"x",x),
                new XElement(w+"Border",new XAttribute("Width","1000"),new XElement(w+"Border.LayoutTransform",scale)),
                slider,check,new XElement(w+"ItemsControl",style)).ToString());
            var border=(Border)panel.Children[0];
            var zoom=(Slider)panel.Children[1];
            var copies=(CheckBox)panel.Children[2];
            var items=(ItemsControl)panel.Children[3];
            panel.DataContext=new {PickerOptions=(int[])[1],Options=(int[])[1,2]};
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            Assert.Single(items.Items.Cast<object>());
            copies.IsChecked=true;
            Assert.Equal(2,items.Items.Count);
            foreach(var value in new[]{zoom.Minimum,zoom.Maximum,1d})
            {
                zoom.Value=value;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                panel.Measure(new System.Windows.Size(2000,1000));
                Assert.Equal(1000*value,border.DesiredSize.Width,3);
            }
        },DiscoveredGameProfiles.Load().Single(profile=>profile.IsMonsterHunterWorld));
    [Fact]
    public async Task Private_picker_matches_independent_per_model_payload_sets()
    {
        var root=Environment.GetEnvironmentVariable("MHW_PRIVATE_LAYER_FIXTURE");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(root) || !File.Exists(Path.Combine(root,"snapshot.db")),"No disposable catalog supplied.");
        var ct=TestContext.Current.CancellationToken;
        var db=new MhwModManager.Storage.ManagerDatabase(Path.Combine(root!,"snapshot.db"));
        var options=await new MhwModManager.Storage.PresentationReadRepository(db).GetArmorOptionsAsync(ct);
        var snapshot=await new MhwModManager.Storage.PlannerSnapshotRepository(db).LoadAsync(ct);
        var raw=0;
        var displayed=0;
        var models=0;
        foreach(var group in options)
        {
            var row=new OutfitRow("",group.Key,group.Count(),"","",null,""){Options=group.ToArray()};
            var fingerprints=group.ToDictionary(o=>o.ModId,o=>string.Join("\n",snapshot.Files
                .Where(f=>f.ModId==o.ModId && PathRules.TryGetArmorComponent(f.Path,out var model,out _) && model==group.Key)
                .Select(f=>f.Path.ToLowerInvariant()+"="+f.BlobSha256.ToLowerInvariant()).Order(StringComparer.Ordinal)));
            foreach(var set in group.GroupBy(o=>fingerprints[o.ModId]))
            {
                var visible=set.Where(row.PickerOptions.Contains).ToArray();
                Assert.Equal(Math.Max(1,set.Count(o=>o.WinningFiles>0 || o.IsPreferred || o.IsLayer)),visible.Length);
                Assert.True(set.All(o=>o.Copies==set.Count()));
            }
            raw+=group.Count();
            displayed+=row.PickerOptions.Count;
            models++;
        }
        Console.WriteLine($"Armor models {models}, source options {raw}, visible {displayed}, grouped {raw-displayed}");
        Assert.True(displayed<raw);
    }
}
