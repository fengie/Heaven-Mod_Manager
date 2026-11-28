using Xunit;
using MhwModManager.Testing;

namespace MhwModManager.AutomationTests;

public sealed class FixtureDatabaseCleanupTests
{
    [Fact]
    public async Task DisposingFixtureReleasesEveryOwnedDatabaseFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "MhwAutomationTests-" + Guid.NewGuid().ToString("N"));
        var databases = new FixtureDatabases();
        var token = TestContext.Current.CancellationToken;
        try
        {
            await databases.CreateAsync(Path.Combine(root, "first.db"), token);
            await databases.CreateAsync(Path.Combine(root, "second.db"), token);
        }
        finally
        {
            await databases.DeleteFixtureAsync(root);
        }

        Assert.False(Directory.Exists(root));
    }
}
