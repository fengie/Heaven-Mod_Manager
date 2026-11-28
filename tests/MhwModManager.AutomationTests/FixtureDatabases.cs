using Microsoft.Data.Sqlite;
using MhwModManager.Storage;

namespace MhwModManager.AutomationTests;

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
        foreach (var database in databases)
        {
            if (!File.Exists(database.DatabasePath))
                continue;

            await using var connection = await database.OpenAsync(CancellationToken.None);
            SqliteConnection.ClearPool(connection);
        }

        for (var index = junctions.Count - 1; index >= 0; index--)
        {
            var junction = junctions[index];
            FileAttributes attributes;
            try { attributes = File.GetAttributes(junction); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }

            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) ==
                (FileAttributes.Directory | FileAttributes.ReparsePoint))
                Directory.Delete(junction, recursive: false);
        }

        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }
}
