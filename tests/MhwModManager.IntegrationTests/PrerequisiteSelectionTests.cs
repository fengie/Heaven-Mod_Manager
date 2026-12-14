using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class PrerequisiteSelectionTests
{
    [Fact]
    public Task SteamPakIncludesOnlyTheCompleteEnablerAndDiscardRestoresBoth() =>
        IsolatedWpfSession.RunAsync(async (s,ct) =>
        {
            var loader=Path.Combine(s.Paths.ModsRoot,"numeric");
            var win=Path.Combine(loader,@"Project_Plague\Binaries\Win64");
            Directory.CreateDirectory(Path.Combine(win,"bitfix"));
            File.WriteAllText(Path.Combine(win,"dsound.dll"),"inert");
            var sig=Path.Combine(win,"bitfix","sig.lua");
            var pak=Directory.CreateDirectory(Path.Combine(s.Paths.ModsRoot,"Clothing")).FullName;
            File.WriteAllText(Path.Combine(pak,"fixture.pak"),"fixture");
            var a=new ModDescriptor("pak","pak","pak",pak,false,5);
            var b=new ModDescriptor("base","numeric","numeric",loader,false,8);
            foreach(var m in new[]{a,b}) await s.Database.UpsertModAsync(m,ct);
            using var vm=new MainWindowViewModel(s){BackgroundMetadataRefreshEnabled=false};
            foreach(var f in LogicalModFamilies.Build([a,b],[],s.Paths.Game))
                vm.Mods.Add(new ModRowViewModel(f,()=>{}));
            var row=vm.Mods.Single(r=>r.Members.Single().Id=="pak");
            row.StagedEnabled=true;
            await Assert.ThrowsAsync<InvalidDataException>(()=>vm.IncludePrerequisitesAsync(_=>false,ct));
            File.WriteAllText(sig,"inert");
            await vm.IncludePrerequisitesAsync(_=>false,ct);
            Assert.Equal(1,vm.StagedCount);
            await vm.IncludePrerequisitesAsync(text=>text.Contains("numeric"),ct);
            Assert.Equal(2,vm.StagedCount);
            Assert.All(await s.Database.GetModsAsync(ct),m=>Assert.False(m.Enabled));
            Assert.False(File.Exists(Path.Combine(s.Paths.GameRoot,@"Project_Plague\Binaries\Win64\dsound.dll")));
            foreach(var r in vm.Mods)r.DiscardStaged();
            Assert.Equal(0,vm.StagedCount);
            var live=Path.Combine(s.Paths.GameRoot,@"Project_Plague\Binaries\Win64");
            var proxy=Path.Combine(live,"dsound.dll");
            File.WriteAllText(proxy,"existing");
            var partial=await Assert.ThrowsAsync<InvalidDataException>(()=>
                s.Dependencies.FindPrerequisitesAsync(["pak"],["pak"],ct));
            Assert.Contains("incomplete",partial.Message);
            Assert.Equal("existing",File.ReadAllText(proxy));
            File.Delete(proxy);
            var other=Directory.CreateDirectory(Path.Combine(s.Paths.ModsRoot,"duplicate")).FullName;
            var second=Path.Combine(other,@"Project_Plague\Binaries\Win64");
            Directory.CreateDirectory(Path.Combine(second,"bitfix"));
            File.WriteAllText(Path.Combine(second,"dsound.dll"),"inert");
            File.WriteAllText(Path.Combine(second,"bitfix","sig.lua"),"inert");
            await s.Database.UpsertModAsync(b with {Id="second",Name="second",SourcePath=other},ct);
            Assert.Empty(await s.Dependencies.FindPrerequisitesAsync(["pak"],["pak"],ct));
        },DiscoveredGameProfiles.Load().Single(p=>p.Id=="wuchang-fallen-feathers"));

    [Fact]
    public Task ExplicitRequirementsAreTransitiveAndOptionalProvidersStayOff() =>
        IsolatedWpfSession.RunAsync(async (s,ct) =>
        {
            string[] names=["rootmod","dep","nested","extra"];
            foreach(var name in names)
            {
                var path=Directory.CreateDirectory(Path.Combine(s.Paths.ModsRoot,name)).FullName;
                if(name is "rootmod" or "dep")
                    File.WriteAllText(Path.Combine(path,"mod-manager.requirements.json"),name=="rootmod"
                        ? "{\"requires\":[\"dep\",{\"id\":\"extra\",\"required\":false}]}"
                        : "{\"requires\":[\"nested\"]}");
                await s.Database.UpsertModAsync(new ModDescriptor(name,name,name,path,false,4),ct);
            }
            var additions=await s.Dependencies.FindPrerequisitesAsync(["rootmod"],["rootmod"],ct);
            Assert.Equal(names[1..3],additions.Order().ToArray());
            Assert.Empty(await s.Dependencies.FindPrerequisitesAsync(["rootmod"],["rootmod","dep","nested"],ct));
        });

    [Fact]
    public Task CheckboxStagesDependencyAndOneApplyAndUndoCoverBoth() =>
        IsolatedWpfSession.RunAsync(async (s,ct)=>
        {
            string[] names=["Foundation","Dependent"];
            foreach(var name in names)
            {
                var folder=Path.Combine(s.Paths.ModsRoot,name,s.Paths.Game.ModRootRelativePath);
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder,name+".bin"),name);
            }
            await s.Catalog.RefreshFoldersAsync(ct);
            var mods=await s.Database.GetModsAsync(ct);
            var provider=mods.Single(m=>m.Name=="Foundation");
            var child=mods.Single(m=>m.Name=="Dependent");
            File.WriteAllText(Path.Combine(child.SourcePath,"mod-manager.requirements.json"),
                System.Text.Json.JsonSerializer.Serialize(new{requires=new[]{provider.Id}}));
            using var vm=new MainWindowViewModel(s){ConfirmBeforeApply=false,BackgroundMetadataRefreshEnabled=false,
                ConfirmPrerequisites=text=>text.Contains("Foundation")};
            var edit=typeof(MainWindowViewModel).GetMethod("RecordUserChoice",
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
                .CreateDelegate<Action<string,(bool enabled,int priority)>>(vm);
            foreach(var family in LogicalModFamilies.Build(mods))
                vm.Mods.Add(new ModRowViewModel(family,()=>{},userEdited:edit));
            vm.Mods.Single(r=>r.ContainsMember(child.Id)).StagedEnabled=true;
            await vm.PrerequisiteCheck.WaitAsync(ct);
            Assert.Equal(2,vm.StagedCount);
            await vm.ApplyCommand.ExecuteAsync(null);
            var root=s.Paths.Game.LiveModRoot;
            Assert.True(File.Exists(Path.Combine(root,"Foundation.bin")),vm.StatusText);
            Assert.True(File.Exists(Path.Combine(root,"Dependent.bin")),vm.StatusText);
            Assert.True((await s.Executor.UndoLastAsync(ct)).Success);
            Assert.False(File.Exists(Path.Combine(root,"Foundation.bin")));
            Assert.False(File.Exists(Path.Combine(root,"Dependent.bin")));
        });
}
