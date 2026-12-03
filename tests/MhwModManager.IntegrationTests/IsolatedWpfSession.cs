using System.Reflection;
using System.Windows.Threading;
using MhwModManager.App;
using MhwModManager.Core;
using MhwModManager.Diagnostics;
using MhwModManager.Filesystem;
using Xunit;

namespace MhwModManager.IntegrationTests;

internal static class IsolatedWpfSession
{
    internal const string ScratchPrefix = "manager-wpf-session-";

    internal static async Task RunAsync(Func<AppServices,CancellationToken,Task> run, GameProfile? profile = null)
    {
        var token = TestContext.Current.CancellationToken;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () => {
                var root = Directory.CreateTempSubdirectory(ScratchPrefix);
                AppServices? services = null;
                Exception? failure = null;
                try
                {
                    // The production guard identifies running games by process name.
                    // Use the unique session name so a parallel launch probe cannot block this session.
                    var game = profile is null
                        ? GameProfile.Generic("catalog-fixture", "Catalog fixture", Path.Combine(root.FullName, "game"),
                            root.Name + ".exe", "Mods")
                        : DiscoveredGameProfiles.Isolate(profile, root.FullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(game.ExecutablePath)!);
                    File.WriteAllBytes(game.ExecutablePath, [1, 2, 3]);
                    string Folder(string name) => Directory.CreateDirectory(Path.Combine(root.FullName,name)).FullName;
                    var paths = new AppPaths(root.FullName,Folder("workspace"),Folder("mods"),Folder("inbox"),Folder("archives"),
                        Folder("state"),Folder("next"),Path.Combine(root.FullName,"session.db"),Folder("blobs"),game.GameRoot,game,DownloadsRoot:Folder("downloads"));
                    var bootstrap = typeof(App.App).GetMethod("LoadGameSessionAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
                    // Startup diagnostics configure the process-wide writer. Keep its existing
                    // destination independent of the disposable per-game data and lifetime.
                    var diagnosticRoot = MasterDebugLog.RootDirectory;
                    var startup = StartupDiagnosticSession.Start(diagnosticRoot);
                    Assert.Equal(diagnosticRoot, MasterDebugLog.RootDirectory);
                    services = await (Task<AppServices>)bootstrap.Invoke(null,
                        [paths, startup, Array.Empty<string>(), null, null, null, null])!;
                    // These dispatcher fixtures drive commands directly. A live file watcher
                    // also schedules independent telemetry writes to this session database.
                    services.ChangeHints.Dispose();
                    // Restrict inventory discovery to disposable game roots. Production sessions
                    // retain full host discovery; fixture timing must not depend on installed games.
                    services = services with { GameRegistry = new GameProfileRegistry(paths.StateRoot, () => [], registeredInventoryOnly: true) };
                    await run(services, token);
                }
                catch (Exception ex) { failure = ex; }
                finally
                {
                    try
                    {
                        if (services is not null)
                        {

                            (services.Log as IDisposable)?.Dispose();
                            await using var pool = await services.Database.OpenAsync(CancellationToken.None);
                            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(pool);
                        }
                        await DeleteOwnedRootAsync(root);
                    }
                    catch (Exception ex) { failure = failure is null ? ex : new AggregateException(failure, ex); }
                    if (failure is null) finished.SetResult();
                    else finished.SetException(failure);
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromMinutes(3), token);
    }

    internal static async Task DeleteOwnedRootAsync(DirectoryInfo root)
    {
        var path = Path.GetFullPath(root.FullName);
        var temporaryDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        if (!string.Equals(Path.GetDirectoryName(path), temporaryDirectory, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(path).StartsWith(ScratchPrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Expected an owned WPF session scratch directory.");
        }

        // The disposable launch probe has exited and its process handle is closed.
        // Windows can still deny deletion briefly while the executable is released.
        const int attempts = 8;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new InvalidOperationException("Expected an ordinary WPF session scratch directory.");

                Directory.Delete(path, recursive: true);
                return;
            }
            catch (IOException ex) when ((ex is DirectoryNotFoundException or FileNotFoundException) && !Directory.Exists(path))
            {
                return;
            }
            catch (Exception ex) when (attempt < attempts && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), CancellationToken.None);
            }
        }
    }
}
