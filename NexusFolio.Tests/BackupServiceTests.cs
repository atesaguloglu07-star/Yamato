using System;
using System.IO;
using System.Linq;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for copying the portfolio database somewhere safe and putting it back.
///
/// This is the one part of the app whose data cannot be fetched again from
/// anywhere: prices come back on the next refresh, but a year of hand-typed
/// transactions does not. The restore path gets the most attention here, because it
/// is also the only operation in the app that can destroy that data outright.
/// </summary>
public class BackupServiceTests
{
    /// <summary>A database with one position in it, so a restore has something to prove.</summary>
    private static DatabaseService SeededDatabase(string path, string symbol, decimal quantity)
    {
        var database = new DatabaseService(path);
        database.InitializeDatabase();
        database.AddPortfolioItem(new PortfolioItem
        {
            Symbol = symbol,
            CompanyName = symbol,
            Quantity = quantity,
            AveragePrice = 10m,
            PurchaseDate = DateTime.Now.AddDays(-10)
        });
        return database;
    }

    [Fact]
    public void ACopyIsAReadableDatabaseWithTheSameContents()
    {
        using var workspace = new TempWorkspace();
        var live = workspace.Combine("portfolio.db");
        SeededDatabase(live, "BTC-USD", 2m);

        var copy = workspace.Combine("copy.db");
        new BackupService(live).WriteTo(copy);

        Assert.True(File.Exists(copy));

        // Opened as a database rather than compared byte for byte: VACUUM INTO writes
        // a compacted file, so an identical copy is the wrong thing to assert.
        var restored = new DatabaseService(copy);
        var item = Assert.Single(restored.GetPortfolio());
        Assert.Equal("BTC-USD", item.Symbol);
        Assert.Equal(2m, item.Quantity);
    }

    [Fact]
    public void WritingOverAnExistingCopyReplacesIt()
    {
        // Re-picking the same filename in a save dialog means "replace this". VACUUM
        // INTO refuses to overwrite, so the old file has to be cleared out first.
        using var workspace = new TempWorkspace();
        var live = workspace.Combine("portfolio.db");
        SeededDatabase(live, "ETH-USD", 1m);

        var copy = workspace.Combine("copy.db");
        var service = new BackupService(live);

        service.WriteTo(copy);
        service.WriteTo(copy);

        Assert.Single(new DatabaseService(copy).GetPortfolio());
    }

    [Fact]
    public void TheDailyBackupIsTakenOncePerDay()
    {
        using var workspace = new TempWorkspace();
        var live = workspace.Combine("portfolio.db");
        SeededDatabase(live, "SOL-USD", 3m);

        var service = new BackupService(live);
        var day = new DateTime(2026, 8, 17, 9, 0, 0);

        Assert.NotNull(service.RunDailyBackup(day));

        // Opening the app again the same day must not churn the folder.
        Assert.Null(service.RunDailyBackup(day.AddHours(6)));
        Assert.Single(service.ListFiles());

        Assert.NotNull(service.RunDailyBackup(day.AddDays(1)));
        Assert.Equal(2, service.ListFiles().Count);
    }

    [Fact]
    public void OnlyTheMostRecentDailyBackupsAreKept()
    {
        using var workspace = new TempWorkspace();
        var live = workspace.Combine("portfolio.db");
        SeededDatabase(live, "XAU-GRAM", 0.5m);

        var service = new BackupService(live);
        var start = new DateTime(2026, 1, 1);

        for (var day = 0; day < BackupService.KeepDailyBackups + 4; day++)
            service.RunDailyBackup(start.AddDays(day));

        Assert.Equal(BackupService.KeepDailyBackups, service.ListFiles().Count);
    }

    [Fact]
    public void ACopyTakenBeforeARestoreIsNeverPrunedAway()
    {
        // It exists precisely because something was about to be overwritten, which
        // makes it the last file that should be tidied away to make room.
        using var workspace = new TempWorkspace();
        var live = workspace.Combine("portfolio.db");
        SeededDatabase(live, "A", 1m);

        var service = new BackupService(live);

        var older = workspace.Combine("older.db");
        service.WriteTo(older);
        service.RestoreFrom(older);   // writes a before-restore copy

        for (var day = 0; day < BackupService.KeepDailyBackups + 5; day++)
            service.RunDailyBackup(new DateTime(2026, 3, 1).AddDays(day));

        Assert.Contains(service.ListFiles(), f => f.Name.StartsWith("before-restore-", StringComparison.Ordinal));
    }

    [Fact]
    public void RestoringBringsBackWhatTheCopyHeld()
    {
        using var workspace = new TempWorkspace();
        var live = workspace.Combine("portfolio.db");
        var database = SeededDatabase(live, "BTC-USD", 2m);

        var service = new BackupService(live);
        var copy = workspace.Combine("copy.db");
        service.WriteTo(copy);

        // Something happens that the user wants undone.
        database.DeletePortfolioItem(database.GetPortfolio().Single().Id);
        Assert.Empty(database.GetPortfolio());

        service.RestoreFrom(copy);

        var item = Assert.Single(new DatabaseService(live).GetPortfolio());
        Assert.Equal("BTC-USD", item.Symbol);
    }

    [Fact]
    public void RestoringSetsTheReplacedDatabaseAsideFirst()
    {
        // Picking the wrong backup is the most destructive thing available here, and
        // the files differ only by a date in the name. This copy is what makes that
        // mistake survivable.
        using var workspace = new TempWorkspace();
        var live = workspace.Combine("portfolio.db");
        SeededDatabase(live, "OLD", 1m);

        var service = new BackupService(live);
        var copy = workspace.Combine("other.db");
        SeededDatabase(copy, "NEW", 5m);

        var safety = service.RestoreFrom(copy);

        Assert.True(File.Exists(safety));

        var setAside = Assert.Single(new DatabaseService(safety).GetPortfolio());
        Assert.Equal("OLD", setAside.Symbol);

        var now = Assert.Single(new DatabaseService(live).GetPortfolio());
        Assert.Equal("NEW", now.Symbol);
    }

    [Fact]
    public void AFileThatIsNotAPortfolioIsRefusedBeforeAnythingIsOverwritten()
    {
        using var workspace = new TempWorkspace();
        var live = workspace.Combine("portfolio.db");
        SeededDatabase(live, "KEEP-ME", 7m);

        var notABackup = workspace.Combine("holiday-photos.db");
        File.WriteAllText(notABackup, "this is not a database");

        var service = new BackupService(live);

        Assert.ThrowsAny<Exception>(() => service.RestoreFrom(notABackup));

        // The point of the check: the real portfolio is still there.
        var item = Assert.Single(new DatabaseService(live).GetPortfolio());
        Assert.Equal("KEEP-ME", item.Symbol);
    }

    [Fact]
    public void ARealDatabaseWithoutAPortfolioTableIsAlsoRefused()
    {
        using var workspace = new TempWorkspace();
        var live = workspace.Combine("portfolio.db");
        SeededDatabase(live, "KEEP-ME", 7m);

        // Valid SQLite, wrong application — the case a file filter cannot catch.
        var stranger = workspace.Combine("stranger.db");
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={stranger}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE Notes (Id INTEGER)";
            command.ExecuteNonQuery();
        }

        Assert.Throws<InvalidOperationException>(() => new BackupService(live).RestoreFrom(stranger));
        Assert.Equal("KEEP-ME", new DatabaseService(live).GetPortfolio().Single().Symbol);
    }

    [Fact]
    public void RestoringAMissingFileFails()
    {
        using var workspace = new TempWorkspace();
        var live = workspace.Combine("portfolio.db");
        SeededDatabase(live, "A", 1m);

        Assert.Throws<FileNotFoundException>(
            () => new BackupService(live).RestoreFrom(workspace.Combine("gone.db")));
    }

    [Fact]
    public void ThereIsNothingToBackUpBeforeTheDatabaseExists()
    {
        using var workspace = new TempWorkspace();

        var service = new BackupService(workspace.Combine("portfolio.db"));

        Assert.Null(service.RunDailyBackup(DateTime.Now));
        Assert.Empty(service.ListFiles());
    }

    [Fact]
    public void BackupsAreListedNewestFirst()
    {
        using var workspace = new TempWorkspace();
        var live = workspace.Combine("portfolio.db");
        SeededDatabase(live, "A", 1m);

        var service = new BackupService(live);
        service.RunDailyBackup(new DateTime(2026, 5, 1));
        service.RunDailyBackup(new DateTime(2026, 5, 2));

        var files = service.ListFiles();

        Assert.True(files[0].TakenAt >= files[^1].TakenAt);
    }

    [Fact]
    public void AnEmptyPathIsRejectedRatherThanGuessedAt()
    {
        Assert.Throws<ArgumentException>(() => new BackupService(""));

        using var workspace = new TempWorkspace();
        var live = workspace.Combine("portfolio.db");
        SeededDatabase(live, "A", 1m);

        Assert.Throws<ArgumentException>(() => new BackupService(live).WriteTo(""));
    }
}
