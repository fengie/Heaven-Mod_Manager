using MhwModManager.App.ViewModels;
using MhwModManager.Core;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class PendingFileReviewTests
{
    private static readonly string[] Sources = ["Amber", "Blue"];
    [Fact]
    public Task StructuralWinnersRequireOneCompleteSourceAndUndo() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            const string target = @"nativePC\npc\sample\body\mod\body.mod3";
            const string second = @"nativePC\npc\sample\body\mod\body.mrl3";
            using var vm = new MainWindowViewModel(services) { BackgroundMetadataRefreshEnabled = false, ConfirmBeforeApply = false };
            foreach (var id in Sources)
            {
                var folder = Path.Combine(services.Paths.ModsRoot, id);
                foreach (var path in (string[])[target, second])
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, path))!);
                    await File.WriteAllTextAsync(Path.Combine(folder, path), id, ct);
                }
                var mod = new ModDescriptor(id, id, id, folder, false, id == "Amber" ? 10 : 20);
                await services.Database.UpsertModAsync(mod, ct);
                await services.Scanner.CaptureAsync(mod, ct);
                vm.Mods.Add(new ModRowViewModel(LogicalModFamilies.Build([mod]).Single(), () => { }));
            }
            await vm.EnableSelectedCommand.ExecuteAsync(vm.Mods.ToArray());
            await vm.PreviewApplyCommand.ExecuteAsync(null);
            Assert.True(vm.CanReviewOutfits, vm.PlanPreviewText + vm.StatusText);
            await vm.ReviewOutfitsCommand.ExecuteAsync(null);
            var row = Assert.Single(vm.PendingOutfits);
            Assert.True(vm.ReviewingFiles);
            Assert.Equal(2, row.Paths.Length);
            Assert.Equal(2, row.Options.Length);
            await vm.SuggestOutfitWinnersCommand.ExecuteAsync(null);
            Assert.Null(row.Choice);
            row.Choice = row.Options.Single(o => o.Id == "Amber");
            await vm.SaveOutfitWinnersCommand.ExecuteAsync(null);
            Assert.StartsWith("Saved 2", vm.OutfitReviewResult + vm.StatusText);
            Assert.All(vm.Mods, m => Assert.True(m.StagedEnabled));
            Assert.All(await services.Database.GetModsAsync(ct), m => Assert.False(m.Enabled));
            Assert.False(File.Exists(Path.Combine(services.Paths.GameRoot, target)));
            Assert.DoesNotContain(vm.PendingReviewRows, r => r.Action == "Blocked");
            var pending = vm.Mods.SelectMany(m => m.StagedChanges()).OrderBy(p => p.Key).ToArray();
            Assert.Equal(2, pending.Length);
            await vm.UndoKeepingStageCommand.ExecuteAsync(null);
            Assert.False(vm.HasPendingReview);
            Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).ExactWinners);
            Assert.Equal(pending, vm.Mods.SelectMany(m => m.StagedChanges()).OrderBy(p => p.Key).ToArray());
            await vm.PreviewApplyCommand.ExecuteAsync(null);
            await vm.ReviewOutfitsCommand.ExecuteAsync(null);
            row = Assert.Single(vm.PendingOutfits);
            row.Choice = row.Options.Single(o => o.Id == "Amber");
            await vm.SaveOutfitWinnersCommand.ExecuteAsync(null);
            await vm.ApplyCommand.ExecuteAsync(null);
            Assert.Equal("Amber", await File.ReadAllTextAsync(Path.Combine(services.Paths.GameRoot, target), ct));
            Assert.Equal("Amber", await File.ReadAllTextAsync(Path.Combine(services.Paths.GameRoot, second), ct));
            var plan = await services.PlannerSnapshots.LoadAsync(ct);
            Assert.Equal(2, plan.ExactWinners.Count);
            var partialRules = plan.Rules.Where(r => r.PathPattern != second).ToArray();
            var mixed = plan.Rules.Select(r => r.PathPattern == second ? r with { WinnerModId = "Blue" } : r).ToArray();
            foreach (var rules in new[] { partialRules, mixed })
            {
                var incomplete = plan with { Rules = rules, ExactWinners = rules.ToDictionary(r => r.PathPattern!, r => r.WinnerModId!, PathRules.Comparer) };
                Assert.Contains(services.Planner.Build(incomplete).Conflicts, c => c.Blocking && c.ReasonCode == "bundle-mixed-providers");
            }
            Assert.DoesNotContain(vm.Mods, m => m.HasStagedChanges);
            await vm.UndoKeepingStageCommand.ExecuteAsync(null);
            Assert.DoesNotContain(vm.Mods, m => m.HasStagedChanges);
            Assert.False(File.Exists(Path.Combine(services.Paths.GameRoot, target)));
            Assert.True((await services.Executor.UndoLastAsync(ct)).Success);
            Assert.Empty((await services.PlannerSnapshots.LoadAsync(ct)).ExactWinners);
        }, GameProfile.MonsterHunterWorld(Path.GetTempPath()));
}
