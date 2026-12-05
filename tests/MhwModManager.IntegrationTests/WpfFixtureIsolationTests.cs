using System.Runtime.CompilerServices;
using System.Windows.Interop;
using System.Windows.Media;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class WpfFixtureIsolationTests
{
    [ModuleInitializer]
    internal static void ConfigureRendering()
    {
        // In-process fixtures exercise WPF layout and dispatch. Use a renderer that
        // works independently of the runner's interactive graphics session.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
    }

    [Fact]
    public async Task DispatcherFixtureUsesSoftwareRendering()
    {
        await IsolatedWpfSession.RunAsync((_, _) =>
        {
            Assert.Equal(RenderMode.SoftwareOnly, RenderOptions.ProcessRenderMode);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ConcurrentDefaultSessionsHaveDistinctGameProcessNames()
    {
        static async Task<string> GetProcessNameAsync()
        {
            var name = string.Empty;
            await IsolatedWpfSession.RunAsync((services, _) =>
            {
                name = services.Paths.Game.ProcessName;
                return Task.CompletedTask;
            });
            return name;
        }

        var names = await Task.WhenAll(GetProcessNameAsync(), GetProcessNameAsync());
        Assert.All(names, name => Assert.False(string.IsNullOrWhiteSpace(name)));
        Assert.NotEqual(names[0], names[1], StringComparer.OrdinalIgnoreCase);
    }
}
