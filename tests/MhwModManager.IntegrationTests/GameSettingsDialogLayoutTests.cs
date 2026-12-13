using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using MhwModManager.App;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class GameSettingsDialogLayoutTests
{
    [Theory]
    [InlineData(14d)]
    [InlineData(18d)]
    [InlineData(22d)]
    public Task Every_discovered_profile_keeps_actions_inside_compact_client_and_form_reachable(double fontSize) => RunSta(()=>
    {
        foreach(var profile in DiscoveredGameProfiles.Load())
        {
            var window=new GameProfileEditorWindow(profile with { DisplayName=profile.DisplayName+" with a long descriptive name" });
            try
            {
                window.Resources.MergedDictionaries.Add(Theme());
                window.FontSize=fontSize;
                var client=Assert.IsAssignableFrom<FrameworkElement>(window.Content);
                Arrange(client);
                var buttons=Children<Button>(client).ToArray();
                var save=Assert.Single(buttons,button=>Equals(button.Content,"Save settings"));
                var cancel=Assert.Single(buttons,button=>Equals(button.Content,"Cancel"));
                foreach(var action in new[]{save,cancel})
                {
                    var bounds=action.TransformToAncestor(client).TransformBounds(new Rect(action.RenderSize));
                    Assert.True(bounds.Bottom<=440.5 && bounds.Top>=0 && bounds.Right<=620.5 && bounds.Left>=0,
                        $"{profile.Id} at {fontSize}: {action.Content} is outside client: {bounds}");
                }
                Assert.True(save.IsDefault);
                Assert.True(cancel.IsCancel);
                var form=Assert.Single(Children<ScrollViewer>(client),view=>view.Content is Grid);
                Assert.True(form.ScrollableHeight>0,$"{profile.Id}: compact form must overflow through its scroller");
                form.ScrollToEnd();
                Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                client.UpdateLayout();
                Assert.True(form.VerticalOffset>0);
                Assert.True(form.VerticalOffset>=form.ScrollableHeight-.5);
                Assert.Null(window.Result);
            }
            finally { window.Close(); }
        }
    });

    [Fact]
    public Task Derived_dialog_uses_the_canonical_window_palette() => RunSta(()=>
    {
        var window=new GameProfileEditorWindow(DiscoveredGameProfiles.Load()[0]);
        try
        {
            window.Resources.MergedDictionaries.Add(Theme());
            Arrange((FrameworkElement)window.Content);
            Assert.Equal(((SolidColorBrush)window.FindResource("Bg")).Color,Assert.IsType<SolidColorBrush>(window.Background).Color);
            Assert.Equal(((SolidColorBrush)window.FindResource("Text")).Color,Assert.IsType<SolidColorBrush>(window.Foreground).Color);
        }
        finally { window.Close(); }
    });

    private static void Arrange(FrameworkElement element)
    {
        element.Measure(new Size(620,440));
        element.Arrange(new Rect(0,0,620,440));
        element.UpdateLayout();
    }

    private static ResourceDictionary Theme()
    {
        var folder=new DirectoryInfo(AppContext.BaseDirectory);
        while(folder is not null && !File.Exists(Path.Combine(folder.FullName,"MhwModManager.sln"))) folder=folder.Parent;
        var source=XDocument.Load(Path.Combine(folder!.FullName,"src","MhwModManager.App","App.xaml"));
        XNamespace w="http://schemas.microsoft.com/winfx/2006/xaml/presentation",x="http://schemas.microsoft.com/winfx/2006/xaml";
        var entries=source.Root!.Element(w+"Application.Resources")!.Elements().Where(element=>
            element.Name.LocalName is "Color" or "SolidColorBrush" || element.Name==w+"Style" &&
            ((string?)element.Attribute("TargetType") is "Window" or "TextBox" or "Button" ||
             (string?)element.Attribute(x+"Key") is "BaseButton" or "PrimaryButton")).Select(element=>new XElement(element)).ToArray();
        // Shell icon loading and motion are outside this layout-only fixture.
        foreach(var setter in entries.SelectMany(entry=>entry.Descendants(w+"Setter")).Where(setter=>
            (string?)setter.Attribute("Property")=="Icon" || ((string?)setter.Attribute("Property"))?.Contains(':')==true).ToArray()) setter.Remove();
        return (ResourceDictionary)XamlReader.Parse(new XElement(w+"ResourceDictionary",new XAttribute(XNamespace.Xmlns+"x",x),entries).ToString());
    }

    private static IEnumerable<T> Children<T>(DependencyObject root) where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T typed) yield return typed;
            foreach(var nested in Children<T>(child)) yield return nested;
        }
    }

    private static async Task RunSta(Action action)
    {
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{ try { action();completion.SetResult(); } catch(Exception ex){ completion.SetException(ex); } });
        thread.SetApartmentState(ApartmentState.STA);thread.IsBackground=true;thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromMinutes(1),TestContext.Current.CancellationToken);
    }
}
