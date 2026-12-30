using System.Collections.Specialized;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using MhwModManager.App.ViewModels;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class SearchAcrossRefreshTests
{
    private static readonly string[] Names = ["Traveller Outfit", "Expedition Kit"];
    [Fact]
    public Task RebuildingLibraryRowsPreservesTheSecondSearchAndItsResult() =>
        IsolatedWpfSession.RunAsync(async (services, ct) =>
        {
            services.Settings.Update(settings => settings.BackgroundMetadataRefreshEnabled = false);
            using var vm = new MainWindowViewModel(services);
            foreach (var name in Names)
            {
                var source = Directory.CreateDirectory(Path.Combine(services.Paths.ModsRoot, name));
                File.WriteAllText(Path.Combine(source.FullName, "fixture.txt"), name);
            }
            var box = new TextBox { DataContext = vm };
            box.SetBinding(TextBox.TextProperty, new Binding(nameof(vm.SearchText)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            var peer = (IValueProvider)new TextBoxAutomationPeer(box);
            try
            {
                vm.SelectedTab = 1;
                await WaitForRowsAsync(vm.Mods, 2, ct);
                peer.SetValue("Traveller Outfit");
                vm.SubmitModSearchCommand.Execute(null);
                var first = Assert.IsType<ModRowViewModel>(vm.SelectedLibraryItem);
                first.StagedEnabled = true;
                vm.SelectedTab = 4;
                var third = Directory.CreateDirectory(Path.Combine(services.Paths.ModsRoot, "Refresh witness"));
                File.WriteAllText(Path.Combine(third.FullName, "fixture.txt"), "unrelated");
                vm.SelectedTab = 1;
                peer.SetValue("Expedition Kit");
                await WaitForRowsAsync(vm.Mods, 3, ct);
                AssertSearchResult();

                // Publishing rows precedes analysis and inventory reads. Verify both
                // the immediate result and the settled page before ending the session.
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                while (vm.PageReadsInProgress) await Task.Delay(10, deadline.Token);
                AssertSearchResult();

                void AssertSearchResult()
                {
                    Assert.NotSame(first, Assert.Single(vm.Mods, row => row.Id == first.Id));
                    Assert.Equal("Expedition Kit", vm.SearchText);
                    Assert.Equal("Expedition Kit", box.Text);
                    Assert.Equal("Expedition Kit", Assert.IsType<ModRowViewModel>(Assert.Single(vm.LibraryView.Cast<object>())).DisplayName);
                }
            }
            finally
            {
                await vm.StopPageReadsAsync();
            }
        });

    private static async Task WaitForRowsAsync(
        ObservableRangeCollection<ModRowViewModel> rows, int count, CancellationToken ct)
    {
        if (rows.Count == count) return;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs args)
        {
            if (rows.Count == count) ready.TrySetResult();
        }

        rows.CollectionChanged += OnRowsChanged;
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException($"The library held {rows.Count} rows while waiting for {count}.", ex);
        }
        finally
        {
            rows.CollectionChanged -= OnRowsChanged;
        }
    }
}
