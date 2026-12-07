using MhwModManager.Core;
using MhwModManager.Filesystem;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class Ue4ssExplicitLoaderRoutingTests
{
    [Theory]
    [InlineData("SB", true)]
    [InlineData("Project_Plague", false)]
    public async Task Explicit_ue4ss_script_mods_capture_under_the_installed_loader_not_paks(
        string project, bool modern)
    {
        var files = await CaptureAsync(project, modern, installed: true, includePak: false,
            includeGlobalRegistration: false);
        var loader = project + @"\Binaries\Win64\" + (modern ? @"ue4ss\" : "");
        Assert.Equal(@"root\" + loader + @"Mods\Example\Scripts\main.lua",
            Assert.Single(files).Path);
    }

    [Fact]
    public async Task Explicit_script_and_asset_components_keep_their_separate_roots()
    {
        var files = await CaptureAsync("SB", modern: true, installed: true, includePak: true,
            includeGlobalRegistration: false);
        Assert.Equal(2, files.Count);
        Assert.Contains(files, file => file.Path ==
            @"root\SB\Binaries\Win64\ue4ss\Mods\Example\Scripts\main.lua");
        Assert.Contains(files, file => file.Path ==
            @"root\SB\Content\Paks\~mods\costume.pak");
    }

    [Fact]
    public async Task An_uninstalled_loader_root_is_not_silently_nested_under_paks()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CaptureAsync("SB", modern: true, installed: false, includePak: false,
                includeGlobalRegistration: false));
    }

    [Fact]
    public async Task A_shared_loader_registration_file_is_not_treated_as_an_ordinary_mod_file()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CaptureAsync("SB", modern: true, installed: true, includePak: true,
                includeGlobalRegistration: true));
    }

    private static async Task<IReadOnlyList<ModFileDescriptor>> CaptureAsync(
        string project, bool modern, bool installed, bool includePak, bool includeGlobalRegistration)
    {
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("manager-ue4ss-route-");
        ManagerDatabase? db = null;
        try
        {
            var gameRoot = Directory.CreateDirectory(Path.Combine(home.FullName, "game")).FullName;
            var source = Directory.CreateDirectory(Path.Combine(home.FullName, "source")).FullName;
            var exeRoot = project + @"\Binaries\Win64";
            var loaderRoot = modern ? Path.Combine(exeRoot, "ue4ss") : exeRoot;
            var modsRoot = Path.Combine(loaderRoot, "Mods");
            var pakRoot = project + @"\Content\Paks\~mods";
            Directory.CreateDirectory(Path.Combine(gameRoot, pakRoot));
            await WriteAsync(gameRoot, Path.Combine(exeRoot, "Game.exe"), ct);
            if (installed)
            {
                Directory.CreateDirectory(Path.Combine(gameRoot, modsRoot));
                await WriteAsync(gameRoot, Path.Combine(loaderRoot, "UE4SS.dll"), ct);
                await WriteAsync(gameRoot, Path.Combine(loaderRoot, "UE4SS-settings.ini"), ct);
            }

            await WriteAsync(source, Path.Combine(modsRoot, @"Example\Scripts\main.lua"), ct);
            if (includePak)
                await WriteAsync(source, Path.Combine(pakRoot, "costume.pak"), ct);
            if (includeGlobalRegistration)
                await WriteAsync(source, Path.Combine(modsRoot, "mods.txt"), ct);
            var profile = GameProfile.Generic("ue-game", project, gameRoot,
                Path.Combine(exeRoot, "Game.exe"), pakRoot, "unreal-paks");
            db = new ManagerDatabase(Path.Combine(home.FullName, "state", "manager.db"));
            await db.InitializeAsync(ct);
            var mod = new ModDescriptor("mod", "Example", "Example", source, false, 0);
            await db.UpsertModAsync(mod, ct);
            var blobs = new BlobStore(Path.Combine(home.FullName, "state", "blobs"), db);
            var files = await new ModScanner(db, blobs, new HashingService(), profile)
                .CaptureAsync(mod, ct);
            Assert.Empty(Directory.GetFiles(Path.Combine(gameRoot, pakRoot), "*", SearchOption.AllDirectories));
            if (installed)
                Assert.Empty(Directory.GetFiles(Path.Combine(gameRoot, modsRoot), "*", SearchOption.AllDirectories));
            return files;
        }
        finally
        {
            db?.ClearConnectionPool();
            home.Delete(recursive: true);
        }
    }

    private static async Task WriteAsync(string root, string relative, CancellationToken ct)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "synthetic fixture", ct);
    }
}
