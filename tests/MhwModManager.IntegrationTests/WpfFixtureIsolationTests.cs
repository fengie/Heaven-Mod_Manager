using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class WpfFixtureIsolationTests
{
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
