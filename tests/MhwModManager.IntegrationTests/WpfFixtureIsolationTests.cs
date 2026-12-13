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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentSessionsHaveDistinctGameProcessNames(bool useRegisteredProfile)
    {
        var profile = useRegisteredProfile
            ? DiscoveredGameProfiles.Load().Single(game => game.IsMonsterHunterWorld)
            : null;
        async Task<string> GetProcessNameAsync()
        {
            var name = string.Empty;
            await IsolatedWpfSession.RunAsync((services, _) =>
            {
                name = services.Paths.Game.ProcessName;
                return Task.CompletedTask;
            }, profile);
            return name;
        }

        var names = await Task.WhenAll(GetProcessNameAsync(), GetProcessNameAsync());
        Assert.All(names, name => Assert.False(string.IsNullOrWhiteSpace(name)));
        if (profile is not null)
            Assert.All(names, name => Assert.NotEqual(profile.ProcessName, name, StringComparer.OrdinalIgnoreCase));
        Assert.NotEqual(names[0], names[1], StringComparer.OrdinalIgnoreCase);
    }
}
