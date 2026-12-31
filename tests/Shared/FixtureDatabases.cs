using Microsoft.Data.Sqlite;
using MhwModManager.Storage;

namespace MhwModManager.Testing;

internal sealed class FixtureDatabases
{
    private readonly List<ManagerDatabase> databases = [];
    private readonly List<string> junctions = [];

    public void TrackJunction(string path) => junctions.Add(path);

    public async Task<ManagerDatabase> CreateAsync(string path, CancellationToken cancellationToken)
    {
        var database = new ManagerDatabase(path);
        databases.Add(database);
        await database.InitializeAsync(cancellationToken);
        return database;
    }

    public async ValueTask DeleteFixtureAsync(string root)
    {
        var failures = new List<Exception>();
        foreach (var database in databases)
            TryCleanup(database.ClearConnectionPool);

        for (var index = junctions.Count - 1; index >= 0; index--)
        {
            var junction = junctions[index];
            TryCleanup(() => UnlinkJunction(junction));
        }

        if (Directory.Exists(root))
        {
            try { await DeleteRootAsync(root); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures.Add(error);
            }
        }
        if (failures.Count > 0)
            throw new AggregateException($"Could not fully remove fixture '{root}'.", failures);

        void TryCleanup(Action cleanup)
        {
            try { cleanup(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException)
            {
                failures.Add(error);
            }
        }
    }

    internal static async ValueTask DeleteRootAsync(string root)
    {
        // Windows can briefly retain a handle after the fixture releases its pool.
        // Never retry access denials or suppress a persistent sharing/lock violation.
        for (var retry = 0; ; retry++)
        {
            try
            {
                Directory.Delete(root, recursive: true);
                return;
            }
            catch (IOException error) when (OperatingSystem.IsWindows() &&
                retry < 5 && (error.HResult & 0xffff) is 32 or 33)
            {
                await Task.Delay(25 << retry, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static void UnlinkJunction(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }

        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) ==
            (FileAttributes.Directory | FileAttributes.ReparsePoint))
            Directory.Delete(path, recursive: false);
    }
}
