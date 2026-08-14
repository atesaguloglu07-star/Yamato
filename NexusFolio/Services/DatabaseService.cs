using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dapper;
using Microsoft.Data.Sqlite;
using NexusFolio.Models;

namespace NexusFolio.Services;

public class DatabaseService
{
    private const string AppFolderName = "NexusFolio";
    private const string DatabaseFileName = "portfolio.db";
    private const string LegacyDatabaseFileName = "Test.db";

    private readonly string _connectionString;

    /// <summary>Full path to the database file. Surfaced in the UI for transparency.</summary>
    public string DatabasePath { get; }

    /// <summary>Constructor used by the app: opens the database in the user's own folder.</summary>
    public DatabaseService() : this(ResolveDatabasePath())
    {
    }

    /// <summary>
    /// Constructor that takes the database path directly. Tests call this with a
    /// temporary folder so they never touch the user's real portfolio.
    /// </summary>
    public DatabaseService(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            throw new ArgumentException("Database path cannot be empty.", nameof(databasePath));

        DatabasePath = Path.GetFullPath(databasePath);

        var folder = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

        // A builder is used instead of string concatenation: a folder name containing
        // a semicolon or a quote cannot break the connection string this way.
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();
    }

    /// <summary>
    /// Portfolio data lives in the user's own application folder
    /// (%LOCALAPPDATA%\NexusFolio\portfolio.db), NOT in the project folder.
    ///
    /// Two reasons for this:
    ///  1) Privacy — your holdings are not inside the git repository, so they
    ///     cannot be committed by accident and pushed to a public repo.
    ///  2) Correctness — the old version searched upward from the project folder
    ///     for the database; when the file was missing the search climbed five
    ///     levels and created the database somewhere unrelated, such as the Desktop.
    /// </summary>
    private static string ResolveDatabasePath()
    {
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppFolderName);

        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, DatabaseFileName);

        if (!File.Exists(target))
            MigrateLegacyDatabase(target, AppDomain.CurrentDomain.BaseDirectory);

        return target;
    }

    /// <summary>
    /// Older versions kept the database in the project folder as Test.db. It is
    /// copied once to the new location so existing data is not lost. Copied, not
    /// moved: if anything goes wrong the old file is still sitting where it was.
    /// </summary>
    internal static void MigrateLegacyDatabase(string target, string? startDirectory)
    {
        var directory = startDirectory;

        for (var i = 0; i < 5 && directory != null; i++)
        {
            var legacy = Path.Combine(directory, LegacyDatabaseFileName);

            if (File.Exists(legacy))
            {
                try
                {
                    File.Copy(legacy, target, overwrite: false);
                }
                catch (IOException)
                {
                    // If the copy fails that is fine: the app carries on with an empty database.
                }
                return;
            }

            directory = Directory.GetParent(directory)?.FullName;
        }
    }

    public void InitializeDatabase()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        var createTableSql = @"
            CREATE TABLE IF NOT EXISTS Portfolio (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Symbol TEXT NOT NULL,
                CompanyName TEXT,
                Quantity DECIMAL NOT NULL,
                AveragePrice DECIMAL NOT NULL,
                PurchaseDate DATETIME DEFAULT CURRENT_TIMESTAMP
            );
            
            CREATE TABLE IF NOT EXISTS Favorites (
                Symbol TEXT PRIMARY KEY
            );
            
            CREATE TABLE IF NOT EXISTS Alarms (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Symbol TEXT NOT NULL,
                TargetPrice DECIMAL NOT NULL,
                IsTriggered INTEGER DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS Sales (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Symbol TEXT NOT NULL,
                CompanyName TEXT,
                Quantity DECIMAL NOT NULL,
                BuyPrice DECIMAL NOT NULL,
                SellPrice DECIMAL NOT NULL,
                PurchaseDate DATETIME,
                SaleDate DATETIME DEFAULT CURRENT_TIMESTAMP
            );
        ";
        connection.Execute(createTableSql);

        UpgradePortfolioTable(connection);
    }

    /// <summary>
    /// Fills in columns that were added after the fact to a Portfolio table coming
    /// from an older version.
    ///
    /// SQLite refuses to give a column added via ALTER TABLE a non-constant default
    /// such as CURRENT_TIMESTAMP. So the column is added without a default and
    /// existing rows are filled by a separate UPDATE. (The same default is legal
    /// inside CREATE TABLE; the restriction only applies when adding later.)
    /// </summary>
    private static void UpgradePortfolioTable(SqliteConnection connection)
    {
        AddColumnIfMissing(connection, "PurchaseDate", "DATETIME");
        connection.Execute("UPDATE Portfolio SET PurchaseDate = CURRENT_TIMESTAMP WHERE PurchaseDate IS NULL");

        AddColumnIfMissing(connection, "DividendIncome", "DECIMAL DEFAULT 0");
        connection.Execute("UPDATE Portfolio SET DividendIncome = 0 WHERE DividendIncome IS NULL");

        // Hand-entered prices, for assets the data source does not carry (TEFAS funds).
        // Both defaults are constants, so ALTER TABLE accepts them.
        AddColumnIfMissing(connection, "IsManualPrice", "INTEGER DEFAULT 0");
        connection.Execute("UPDATE Portfolio SET IsManualPrice = 0 WHERE IsManualPrice IS NULL");

        AddColumnIfMissing(connection, "ManualPrice", "DECIMAL DEFAULT 0");
        connection.Execute("UPDATE Portfolio SET ManualPrice = 0 WHERE ManualPrice IS NULL");
    }

    /// <summary>
    /// Adds a column if it is missing. This used to be done with an empty catch
    /// block, which swallowed a failing ALTER silently and left the app to crash
    /// on the next query.
    /// </summary>
    private static void AddColumnIfMissing(SqliteConnection connection, string column, string definition)
    {
        var existing = connection.Query<string>("SELECT name FROM pragma_table_info('Portfolio')");

        if (existing.Contains(column, StringComparer.OrdinalIgnoreCase)) return;

        // The column name and definition come from code, not from user input.
        connection.Execute($"ALTER TABLE Portfolio ADD COLUMN {column} {definition}");
    }

    public List<PortfolioItem> GetPortfolio()
    {
        using var connection = new SqliteConnection(_connectionString);
        // Quantity and price are CAST to REAL: old rows were written as INTEGER and
        // new ones as decimals, so this normalises reads to a single type.
        return connection.Query<PortfolioItem>(
            "SELECT Id, Symbol, CompanyName, CAST(Quantity AS REAL) AS Quantity, " +
            "CAST(AveragePrice AS REAL) AS AveragePrice, PurchaseDate, " +
            "CAST(IFNULL(DividendIncome, 0) AS REAL) AS DividendIncome, " +
            "IFNULL(IsManualPrice, 0) AS IsManualPrice, " +
            "CAST(IFNULL(ManualPrice, 0) AS REAL) AS ManualPrice FROM Portfolio").ToList();
    }

    public void AddPortfolioItem(PortfolioItem item)
    {
        using var connection = new SqliteConnection(_connectionString);
        var insertSql = "INSERT INTO Portfolio (Symbol, CompanyName, Quantity, AveragePrice, PurchaseDate, DividendIncome, IsManualPrice, ManualPrice) " +
                        "VALUES (@Symbol, @CompanyName, @Quantity, @AveragePrice, @PurchaseDate, @DividendIncome, @IsManualPrice, @ManualPrice)";
        connection.Execute(insertSql, item);
    }

    /// <summary>
    /// Updates the hand-entered price of a position. Used for assets the data source
    /// cannot price, where keeping the value current is the user's job.
    /// </summary>
    public void UpdateManualPrice(int id, decimal price)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute(
            "UPDATE Portfolio SET ManualPrice = @Price, IsManualPrice = 1 WHERE Id = @Id",
            new { Id = id, Price = price });
    }

    /// <summary>
    /// Corrects an existing position. Everything except the symbol can change — a
    /// mistyped quantity used to mean deleting the row and entering it again, which
    /// silently threw away the original purchase date.
    /// </summary>
    public void UpdatePortfolioItem(PortfolioItem item)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute(
            "UPDATE Portfolio SET CompanyName = @CompanyName, Quantity = @Quantity, " +
            "AveragePrice = @AveragePrice, PurchaseDate = @PurchaseDate, " +
            "DividendIncome = @DividendIncome, IsManualPrice = @IsManualPrice, " +
            "ManualPrice = @ManualPrice WHERE Id = @Id",
            item);
    }

    // --- Sales -------------------------------------------------------------

    public List<SaleItem> GetSales()
    {
        using var connection = new SqliteConnection(_connectionString);
        return connection.Query<SaleItem>(
            "SELECT Id, Symbol, CompanyName, CAST(Quantity AS REAL) AS Quantity, " +
            "CAST(BuyPrice AS REAL) AS BuyPrice, CAST(SellPrice AS REAL) AS SellPrice, " +
            "PurchaseDate, SaleDate FROM Sales ORDER BY SaleDate DESC, Id DESC").ToList();
    }

    /// <summary>
    /// Records a sale and takes the sold units out of the position.
    ///
    /// Both halves happen in one transaction: a sale recorded without reducing the
    /// holding (or the reverse) would leave the portfolio quietly wrong, and that is
    /// exactly the kind of error nobody notices until the numbers stop adding up.
    ///
    /// Selling the whole position removes its row — the record of it now lives in
    /// Sales, so nothing is lost.
    /// </summary>
    /// <returns>False when the position is gone or does not hold that many units.</returns>
    public bool SellPortfolioItem(int portfolioId, decimal quantity, decimal sellPrice, DateTime saleDate)
    {
        if (quantity <= 0 || sellPrice < 0) return false;

        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();

        var position = connection.QuerySingleOrDefault<PortfolioItem>(
            "SELECT Id, Symbol, CompanyName, CAST(Quantity AS REAL) AS Quantity, " +
            "CAST(AveragePrice AS REAL) AS AveragePrice, PurchaseDate " +
            "FROM Portfolio WHERE Id = @Id",
            new { Id = portfolioId }, transaction);

        if (position == null || quantity > position.Quantity) return false;

        connection.Execute(
            "INSERT INTO Sales (Symbol, CompanyName, Quantity, BuyPrice, SellPrice, PurchaseDate, SaleDate) " +
            "VALUES (@Symbol, @CompanyName, @Quantity, @BuyPrice, @SellPrice, @PurchaseDate, @SaleDate)",
            new
            {
                position.Symbol,
                position.CompanyName,
                Quantity = quantity,
                BuyPrice = position.AveragePrice,
                SellPrice = sellPrice,
                position.PurchaseDate,
                SaleDate = saleDate
            }, transaction);

        var remaining = position.Quantity - quantity;

        if (remaining > 0)
        {
            connection.Execute("UPDATE Portfolio SET Quantity = @Quantity WHERE Id = @Id",
                new { Id = portfolioId, Quantity = remaining }, transaction);
        }
        else
        {
            connection.Execute("DELETE FROM Portfolio WHERE Id = @Id",
                new { Id = portfolioId }, transaction);
        }

        transaction.Commit();
        return true;
    }

    public void DeleteSale(int id)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute("DELETE FROM Sales WHERE Id = @Id", new { Id = id });
    }

    public void DeletePortfolioItem(int id)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute("DELETE FROM Portfolio WHERE Id = @Id", new { Id = id });
    }

    public List<string> GetFavorites()
    {
        using var connection = new SqliteConnection(_connectionString);
        return connection.Query<string>("SELECT Symbol FROM Favorites").ToList();
    }

    public void AddFavorite(string symbol)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute("INSERT OR IGNORE INTO Favorites (Symbol) VALUES (@Symbol)", new { Symbol = symbol });
    }

    public void RemoveFavorite(string symbol)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute("DELETE FROM Favorites WHERE Symbol = @Symbol", new { Symbol = symbol });
    }

    public List<AlarmItem> GetAlarms()
    {
        using var connection = new SqliteConnection(_connectionString);
        return connection.Query<AlarmItem>("SELECT Id, Symbol, CAST(TargetPrice AS REAL) AS TargetPrice, IsTriggered FROM Alarms").ToList();
    }

    public void AddAlarm(AlarmItem alarm)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute("INSERT INTO Alarms (Symbol, TargetPrice, IsTriggered) VALUES (@Symbol, @TargetPrice, 0)", alarm);
    }

    public void MarkAlarmTriggered(int id)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute("UPDATE Alarms SET IsTriggered = 1 WHERE Id = @Id", new { Id = id });
    }

    public void DeleteAlarm(int id)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute("DELETE FROM Alarms WHERE Id = @Id", new { Id = id });
    }
}
