using MhwModManager.Automation;
using MhwModManager.Core;
using MhwModManager.Storage;
using Xunit;

namespace MhwModManager.AutomationTests;

/// <summary>
/// An exception rollback is not enough when the process terminates between
/// directory publication to Archive and its SQLite retirement transaction.
/// The durable pending intent must make the next startup lossless.
/// </summary>
public sealed class DuplicateArchiveRecoveryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "umm-archive-recovery-" + Guid.NewGuid().ToString("N"));
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public DuplicateArchiveRecoveryTests() => Directory.CreateDirectory(root);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CrashAfterDirectoryMoveRestoresSourceBeforeCatalogRefresh(bool hideCopy)
    {
        var (db, source, keeper, archive) = await SeedDuplicatePairAsync("moved-before-retirement.db", hideCopy);
        var interrupted = new DuplicateCleanupService(db, archive, (point, _) =>
        {
            if (point == DuplicateArchiveFaultPoint.AfterMoveBeforeDatabaseRetirement)
                throw new InvalidOperationException("simulated process termination");
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => interrupted.ArchiveSafeAsync(Token));
        Assert.False(Directory.Exists(source));
        Assert.True(Directory.Exists(keeper));
        Assert.Equal(2, (await db.GetModsAsync(includeShelfSources: true, includeExactCopies: true, Token)).Count);
        Assert.Single(Directory.GetFiles(archive, ".duplicate-archive-*.pending.json"));

        var recovered = await new DuplicateCleanupService(db, archive).RecoverInterruptedArchivesAsync(Token);
        Assert.Equal(1, recovered);
        Assert.Equal("preserve-source", await File.ReadAllTextAsync(Path.Combine(source, "sentinel.txt"), Token));
        Assert.True(Directory.Exists(keeper));
        Assert.Equal(2, (await db.GetModsAsync(includeShelfSources: true, includeExactCopies: true, Token)).Count);
        Assert.Equal(hideCopy ? 1 : 2, (await db.GetModsAsync(Token)).Count);
        Assert.Empty(Directory.GetFiles(archive, ".duplicate-archive-*.pending.json"));
        Assert.Equal(0, await new DuplicateCleanupService(db, archive).RecoverInterruptedArchivesAsync(Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CrashAfterDatabaseRetirementKeepsArchiveAndClearsPendingIntent(bool hideCopy)
    {
        var (db, source, keeper, archive) = await SeedDuplicatePairAsync("retired-before-cleanup.db", hideCopy);
        var interrupted = new DuplicateCleanupService(db, archive, (point, _) =>
        {
            if (point == DuplicateArchiveFaultPoint.AfterDatabaseRetirementBeforeJournalCleanup)
                throw new InvalidOperationException("simulated process termination");
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => interrupted.ArchiveSafeAsync(Token));
        Assert.False(Directory.Exists(source));
        Assert.Equal("preserve-source", await File.ReadAllTextAsync(Path.Combine(keeper, "sentinel.txt"), Token));
        Assert.Single(await db.GetModsAsync(includeShelfSources: true, includeExactCopies: true, Token));
        Assert.Single(Directory.GetFiles(archive, ".duplicate-archive-*.pending.json"));

        var recovered = await new DuplicateCleanupService(db, archive).RecoverInterruptedArchivesAsync(Token);
        Assert.Equal(0, recovered);
        Assert.Empty(Directory.GetFiles(archive, ".duplicate-archive-*.pending.json"));
        var moved = Assert.Single(Directory.GetDirectories(archive));
        Assert.Equal("preserve-source", await File.ReadAllTextAsync(Path.Combine(moved, "sentinel.txt"), Token));
    }

    [Fact]
    public async Task RecoveryRefusesToOverwriteSourceCreatedAfterInterruptedMove()
    {
        var (db, source, _, archive) = await SeedDuplicatePairAsync("conflicting-recovery.db");
        var interrupted = new DuplicateCleanupService(db, archive, (point, _) =>
        {
            if (point == DuplicateArchiveFaultPoint.AfterMoveBeforeDatabaseRetirement)
                throw new InvalidOperationException("simulated process termination");
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => interrupted.ArchiveSafeAsync(Token));
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "sentinel.txt"), "new-independent-data", Token);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new DuplicateCleanupService(db, archive).RecoverInterruptedArchivesAsync(Token));

        Assert.Equal("new-independent-data", await File.ReadAllTextAsync(Path.Combine(source, "sentinel.txt"), Token));
        Assert.Equal("preserve-source",
            await File.ReadAllTextAsync(Path.Combine(Assert.Single(Directory.GetDirectories(archive)), "sentinel.txt"), Token));
        Assert.Single(Directory.GetFiles(archive, ".duplicate-archive-*.pending.json"));
        Assert.Equal(2, (await db.GetModsAsync(Token)).Count);
    }

    [Fact]
    public async Task SuccessfulArchiveLeavesNoPendingIntent()
    {
        var (db, source, _, archive) = await SeedDuplicatePairAsync("successful-archive.db");
        Assert.Equal(1, await new DuplicateCleanupService(db, archive).ArchiveSafeAsync(Token));
        Assert.False(Directory.Exists(source));
        Assert.Single(await db.GetModsAsync(Token));
        Assert.Empty(Directory.GetFiles(archive, ".duplicate-archive-*.pending.json"));
    }

    [Theory]
    [InlineData("enabled")]
    [InlineData("relinked")]
    [InlineData("reprioritized")]
    public async Task CatalogEditDuringArchivePreservesTheLatestRowAndRestoresTheMovedPackage(string edit)
    {
        var (db, source, keeper, archive) = await SeedDuplicatePairAsync("edited-during-archive.db");
        var old = (await db.GetModsAsync(Token)).Single(mod => mod.Id == "old");
        var changed = edit switch
        {
            "enabled" => old with { Enabled = true },
            "relinked" => old with { SourcePath = Directory.CreateDirectory(Path.Combine(root, "relinked")).FullName },
            "reprioritized" => old with { Priority = 42 },
            _ => throw new ArgumentOutOfRangeException(nameof(edit))
        };
        if (edit == "relinked")
            await File.WriteAllTextAsync(Path.Combine(changed.SourcePath, "new-source.txt"), "separate source", Token);
        await db.SetSettingAsync("preview:old", "preserve-selected-preview", Token);

        var service = new DuplicateCleanupService(db, archive, (point, id) =>
        {
            if (point != DuplicateArchiveFaultPoint.AfterMoveBeforeDatabaseRetirement) return;
            Assert.Equal("old", id);
            Assert.False(Directory.Exists(source));
            db.UpsertModAsync(changed, Token).GetAwaiter().GetResult();
        });

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ArchiveSafeAsync(Token));
        Assert.Contains("changed", failure.Message, StringComparison.OrdinalIgnoreCase);
        var current = (await db.GetModsAsync(Token)).Single(mod => mod.Id == "old");
        Assert.Equal((changed.Enabled, changed.SourcePath, changed.Priority),
            (current.Enabled, current.SourcePath, current.Priority));
        Assert.Equal("preserve-selected-preview", await db.GetSettingAsync("preview:old", Token));
        Assert.Equal("preserve-source", await File.ReadAllTextAsync(Path.Combine(source, "sentinel.txt"), Token));
        Assert.Equal("preserve-source", await File.ReadAllTextAsync(Path.Combine(keeper, "sentinel.txt"), Token));
        if (edit == "relinked")
            Assert.Equal("separate source", await File.ReadAllTextAsync(Path.Combine(changed.SourcePath, "new-source.txt"), Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(archive));
    }

    private async Task<(ManagerDatabase Db, string Source, string Keeper, string Archive)> SeedDuplicatePairAsync(
        string fileName, bool hideCopy = false)
    {
        var db = new ManagerDatabase(Path.Combine(root, fileName));
        await db.InitializeAsync(Token);
        var source = Path.Combine(root, Path.GetFileNameWithoutExtension(fileName) + "-old");
        var keeper = Path.Combine(root, Path.GetFileNameWithoutExtension(fileName) + "-new");
        var archive = Path.Combine(root, Path.GetFileNameWithoutExtension(fileName) + "-archive");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(keeper);
        await File.WriteAllTextAsync(Path.Combine(source, "sentinel.txt"), "preserve-source", Token);
        await File.WriteAllTextAsync(Path.Combine(keeper, "sentinel.txt"), "preserve-source", Token);
        await db.UpsertModAsync(new("old", "Older", "Older", source, false, 1), Token);
        await db.UpsertModAsync(new("new", "Newer", "Newer", keeper, hideCopy, 2), Token);
        await db.ReplaceModFilesAsync("old",
            [new ModFileDescriptor("old", @"nativePC\shared.tex", "identical", null, 1, DateTimeOffset.UtcNow, FileClass.Texture)], Token);
        await db.ReplaceModFilesAsync("new",
            [new ModFileDescriptor("new", @"nativePC\shared.tex", "identical", null, 1, DateTimeOffset.UtcNow, FileClass.Texture)], Token);
        if (hideCopy)
        {
            await db.ReconcileExactCopiesAsync([["old", "new"]], Token);
            Assert.Equal("new", Assert.Single(await db.GetModsAsync(Token)).Id);
        }
        return (db, source, keeper, archive);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }
}
