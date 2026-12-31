using Microsoft.Data.Sqlite;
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

    [Fact]
    public async Task CleanupSurvivesASharingViolationReleasedAfterTheFirstAttempt()
    {
        var root = Directory.CreateTempSubdirectory("MhwAutomationTests-");
        try
        {
            ValueTask cleanup;
            using (File.Create(Path.Combine(root.FullName, "session.db")))
                cleanup = new FixtureDatabases().DeleteFixtureAsync(root.FullName);
            await cleanup;
            Assert.False(Directory.Exists(root.FullName));
        }
        finally
        {
            if (Directory.Exists(root.FullName))
                root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task LockedFirstDatabaseDoesNotKeepTheSecondOwnedPoolOpen()
    {
        var root = Path.Combine(Path.GetTempPath(), "MhwAutomationTests-" + Guid.NewGuid().ToString("N"));
        var firstPath = Path.Combine(root, "first.db");
        var secondPath = Path.Combine(root, "second.db");
        var databases = new FixtureDatabases();
        var token = TestContext.Current.CancellationToken;
        try
        {
            var first = await databases.CreateAsync(firstPath, token);
            await databases.CreateAsync(secondPath, token);
            await using (var connection = await first.OpenAsync(token))
                SqliteConnection.ClearPool(connection);

            using (File.Open(firstPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var error = await Assert.ThrowsAsync<AggregateException>(() => databases.DeleteFixtureAsync(root).AsTask());
                Assert.Contains(error.InnerExceptions, failure => failure is IOException or UnauthorizedAccessException);

                if (File.Exists(secondPath))
                {
                    using var released = File.Open(secondPath, FileMode.Open, FileAccess.Read, FileShare.None);
                    Assert.True(released.Length > 0);
                }
            }
        }
        finally
        {
            await databases.DeleteFixtureAsync(root);
        }

        Assert.False(Directory.Exists(root));
    }
}
