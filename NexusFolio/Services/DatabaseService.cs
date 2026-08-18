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

            /* Small key/value store for preferences that belong to the portfolio
               rather than to the machine — an inflation rate, a benchmark choice, a
               target allocation. They travel with a backup, which is right: they
               describe how this portfolio is read, not how this computer is set up. */
            CREATE TABLE IF NOT EXISTS Settings (
                Key TEXT PRIMARY KEY,
                Value TEXT
            );

            CREATE TABLE IF NOT EXISTS Sales (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Symbol TEXT NOT NULL,
                CompanyName TEXT,
                Quantity DECIMAL NOT NULL,
                BuyPrice DECIMAL NOT NULL,
                SellPrice DECIMAL NOT NULL,
                PurchaseDate DATETIME,
                SaleDate DATETIME DEFAULT CURRENT_TIMESTAMP,
                DividendIncome DECIMAL DEFAULT 0,
                IsManualPrice INTEGER DEFAULT 0,
                ManualPrice DECIMAL DEFAULT 0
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

        // Alert direction. Defaulting to 0 ("above") keeps existing alerts behaving
        // exactly as they did before the option existed.
        AddColumnIfMissing(connection, "TriggerBelow", "INTEGER DEFAULT 0", "Alarms");
        connection.Execute("UPDATE Alarms SET TriggerBelow = 0 WHERE TriggerBelow IS NULL");

        // Which lot a sale came from, so undo can return the units to it.
        AddColumnIfMissing(connection, "PortfolioId", "INTEGER DEFAULT 0", "Sales");
        connection.Execute("UPDATE Sales SET PortfolioId = 0 WHERE PortfolioId IS NULL");

        // Snapshot of the fields that only live on the Portfolio row, so undoing a
        // sale that closed the position can put them back. Without them the row
        // returned stripped: a hand-priced fund came back as a live-priced one and
        // was then quoted against an unrelated ticker sharing its code.
        AddColumnIfMissing(connection, "DividendIncome", "DECIMAL DEFAULT 0", "Sales");
        connection.Execute("UPDATE Sales SET DividendIncome = 0 WHERE DividendIncome IS NULL");

        AddColumnIfMissing(connection, "IsManualPrice", "INTEGER DEFAULT 0", "Sales");
        connection.Execute("UPDATE Sales SET IsManualPrice = 0 WHERE IsManualPrice IS NULL");

        AddColumnIfMissing(connection, "ManualPrice", "DECIMAL DEFAULT 0", "Sales");
        connection.Execute("UPDATE Sales SET ManualPrice = 0 WHERE ManualPrice IS NULL");

        // Brokerage commission. Defaulting to 0 leaves every position recorded before
        // this existed reading exactly as it did — an unknown fee is not the same as a
        // fee of zero, but inventing one would be worse than admitting it was never
        // captured.
        AddColumnIfMissing(connection, "Fee", "DECIMAL DEFAULT 0");
        connection.Execute("UPDATE Portfolio SET Fee = 0 WHERE Fee IS NULL");

        AddColumnIfMissing(connection, "BuyFee", "DECIMAL DEFAULT 0", "Sales");
        connection.Execute("UPDATE Sales SET BuyFee = 0 WHERE BuyFee IS NULL");

        AddColumnIfMissing(connection, "SellFee", "DECIMAL DEFAULT 0", "Sales");
        connection.Execute("UPDATE Sales SET SellFee = 0 WHERE SellFee IS NULL");

        // Where a percentage alert was set from. 0 means it was set as a plain price,
        // which is how every alert recorded before this existed behaves.
        AddColumnIfMissing(connection, "BasePrice", "DECIMAL DEFAULT 0", "Alarms");
        connection.Execute("UPDATE Alarms SET BasePrice = 0 WHERE BasePrice IS NULL");

        // Why the position was bought. Empty rather than null so nothing downstream
        // has to keep checking for both.
        AddColumnIfMissing(connection, "Note", "TEXT DEFAULT ''");
        connection.Execute("UPDATE Portfolio SET Note = '' WHERE Note IS NULL");

        AddColumnIfMissing(connection, "Note", "TEXT DEFAULT ''", "Sales");
        connection.Execute("UPDATE Sales SET Note = '' WHERE Note IS NULL");
    }

    /// <summary>
    /// Adds a column if it is missing. This used to be done with an empty catch
    /// block, which swallowed a failing ALTER silently and left the app to crash
    /// on the next query.
    /// </summary>
    private static void AddColumnIfMissing(SqliteConnection connection, string column, string definition,
                                           string table = "Portfolio")
    {
        var existing = connection.Query<string>($"SELECT name FROM pragma_table_info('{table}')");

        if (existing.Contains(column, StringComparer.OrdinalIgnoreCase)) return;

        // Table, column and definition come from code, not from user input.
        connection.Execute($"ALTER TABLE {table} ADD COLUMN {column} {definition}");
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
            "CAST(IFNULL(ManualPrice, 0) AS REAL) AS ManualPrice, " +
            "CAST(IFNULL(Fee, 0) AS REAL) AS Fee, " +
            "IFNULL(Note, '') AS Note FROM Portfolio").ToList();
    }

    public void AddPortfolioItem(PortfolioItem item)
    {
        using var connection = new SqliteConnection(_connectionString);
        var insertSql = "INSERT INTO Portfolio (Symbol, CompanyName, Quantity, AveragePrice, PurchaseDate, DividendIncome, IsManualPrice, ManualPrice, Fee, Note) " +
                        "VALUES (@Symbol, @CompanyName, @Quantity, @AveragePrice, @PurchaseDate, @DividendIncome, @IsManualPrice, @ManualPrice, @Fee, @Note)";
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
            "ManualPrice = @ManualPrice, Fee = @Fee, Note = @Note WHERE Id = @Id",
            item);
    }

    // --- Sales -------------------------------------------------------------

    /// <summary>
    /// Shared projection for the Sales table. Reads go through one definition so a
    /// column added here cannot be picked up by the list and missed by undo.
    /// </summary>
    private const string SaleColumns =
        "SELECT Id, IFNULL(PortfolioId, 0) AS PortfolioId, Symbol, CompanyName, " +
        "CAST(Quantity AS REAL) AS Quantity, " +
        "CAST(BuyPrice AS REAL) AS BuyPrice, CAST(SellPrice AS REAL) AS SellPrice, " +
        "PurchaseDate, SaleDate, " +
        "CAST(IFNULL(DividendIncome, 0) AS REAL) AS DividendIncome, " +
        "IFNULL(IsManualPrice, 0) AS IsManualPrice, " +
        "CAST(IFNULL(ManualPrice, 0) AS REAL) AS ManualPrice, " +
        "CAST(IFNULL(BuyFee, 0) AS REAL) AS BuyFee, " +
        "CAST(IFNULL(SellFee, 0) AS REAL) AS SellFee, " +
        "IFNULL(Note, '') AS Note";

    public List<SaleItem> GetSales()
    {
        using var connection = new SqliteConnection(_connectionString);
        return connection.Query<SaleItem>(SaleColumns + " FROM Sales ORDER BY SaleDate DESC, Id DESC").ToList();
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
    /// <param name="sellFee">Commission paid to sell, in USD. Comes out of the proceeds.</param>
    public bool SellPortfolioItem(int portfolioId, decimal quantity, decimal sellPrice, DateTime saleDate,
                                  decimal sellFee = 0m)
    {
        if (quantity <= 0 || sellPrice < 0 || sellFee < 0) return false;

        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();

        // The hand-priced flag, the dividend and the purchase commission are read
        // along with the rest: selling the whole position deletes the row they live
        // on, so the sale record is the only place they survive for undo to restore
        // them from.
        var position = connection.QuerySingleOrDefault<PortfolioItem>(
            "SELECT Id, Symbol, CompanyName, CAST(Quantity AS REAL) AS Quantity, " +
            "CAST(AveragePrice AS REAL) AS AveragePrice, PurchaseDate, " +
            "CAST(IFNULL(DividendIncome, 0) AS REAL) AS DividendIncome, " +
            "IFNULL(IsManualPrice, 0) AS IsManualPrice, " +
            "CAST(IFNULL(ManualPrice, 0) AS REAL) AS ManualPrice, " +
            "CAST(IFNULL(Fee, 0) AS REAL) AS Fee, " +
            "IFNULL(Note, '') AS Note " +
            "FROM Portfolio WHERE Id = @Id",
            new { Id = portfolioId }, transaction);

        if (position == null || quantity > position.Quantity) return false;

        // Selling a third of a lot takes a third of what it cost to buy it. Charging
        // the whole purchase commission against the first partial sale would overstate
        // that trade's loss and leave the units still held looking free.
        var soldShare = position.Quantity > 0 ? quantity / position.Quantity : 1m;
        var buyFeeShare = position.Fee * soldShare;

        connection.Execute(
            "INSERT INTO Sales (PortfolioId, Symbol, CompanyName, Quantity, BuyPrice, SellPrice, " +
            "PurchaseDate, SaleDate, DividendIncome, IsManualPrice, ManualPrice, BuyFee, SellFee, Note) " +
            "VALUES (@PortfolioId, @Symbol, @CompanyName, @Quantity, @BuyPrice, @SellPrice, " +
            "@PurchaseDate, @SaleDate, @DividendIncome, @IsManualPrice, @ManualPrice, @BuyFee, @SellFee, @Note)",
            new
            {
                PortfolioId = portfolioId,
                position.Symbol,
                position.CompanyName,
                Quantity = quantity,
                BuyPrice = position.AveragePrice,
                SellPrice = sellPrice,
                position.PurchaseDate,
                SaleDate = saleDate,
                position.DividendIncome,
                position.IsManualPrice,
                position.ManualPrice,
                BuyFee = buyFeeShare,
                SellFee = sellFee,

                // Carried onto the sale so it survives closing the position out. The
                // reasoning behind a trade is worth more after it is finished than
                // during it, and deleting the row would take it with the units.
                position.Note
            }, transaction);

        var remaining = position.Quantity - quantity;

        if (remaining > 0)
        {
            // The commission that left with the sold units leaves the lot as well, or
            // the same fee would be counted twice — once in the closed trade and again
            // against what is still held.
            connection.Execute("UPDATE Portfolio SET Quantity = @Quantity, Fee = @Fee WHERE Id = @Id",
                new { Id = portfolioId, Quantity = remaining, Fee = position.Fee - buyFeeShare },
                transaction);
        }
        else
        {
            connection.Execute("DELETE FROM Portfolio WHERE Id = @Id",
                new { Id = portfolioId }, transaction);
        }

        transaction.Commit();
        return true;
    }

    /// <summary>
    /// Reverses a sale: removes the record and puts the units back in the portfolio.
    ///
    /// Deleting the row alone would be worse than useless — the units would stay
    /// gone and the portfolio would silently understate what is held. Someone who
    /// mistypes a sale wants it as though it never happened, so both halves are
    /// undone together.
    ///
    /// The units rejoin their original position when it still exists; when the sale
    /// closed the position entirely, the row is recreated from the sale record.
    /// </summary>
    /// <returns>False when the sale no longer exists.</returns>
    public bool UndoSale(int saleId)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();

        var sale = connection.QuerySingleOrDefault<SaleItem>(
            SaleColumns + " FROM Sales WHERE Id = @Id",
            new { Id = saleId }, transaction);

        if (sale == null) return false;

        // The lot is found by id, and the symbol is checked in case that id has since
        // been reused by a different position.
        var existingId = connection.QuerySingleOrDefault<int?>(
            "SELECT Id FROM Portfolio WHERE Id = @PortfolioId AND Symbol = @Symbol",
            new { sale.PortfolioId, sale.Symbol }, transaction);

        if (existingId.HasValue)
        {
            // The purchase commission that travelled out with the sold units comes
            // back with them. Returning the quantity alone would leave those units
            // looking as though they had cost nothing to buy.
            connection.Execute(
                "UPDATE Portfolio SET Quantity = Quantity + @Quantity, " +
                "Fee = IFNULL(Fee, 0) + @BuyFee WHERE Id = @Id",
                new { Id = existingId.Value, sale.Quantity, sale.BuyFee }, transaction);
        }
        else
        {
            // Restored from the snapshot taken at sale time, not from zeroes. A
            // hand-priced fund used to come back marked as live-priced, which then
            // sent its code to the price service — the exact mismatch (a fund code
            // that is also a listed ticker) the manual flag exists to prevent.
            connection.Execute(
                "INSERT INTO Portfolio (Symbol, CompanyName, Quantity, AveragePrice, PurchaseDate, " +
                "DividendIncome, IsManualPrice, ManualPrice, Fee, Note) " +
                "VALUES (@Symbol, @CompanyName, @Quantity, @BuyPrice, @PurchaseDate, " +
                "@DividendIncome, @IsManualPrice, @ManualPrice, @BuyFee, @Note)",
                new
                {
                    sale.Symbol,
                    sale.CompanyName,
                    sale.Quantity,
                    sale.BuyPrice,
                    sale.PurchaseDate,
                    sale.DividendIncome,
                    sale.IsManualPrice,
                    sale.ManualPrice,
                    sale.BuyFee,
                    sale.Note
                },
                transaction);
        }

        connection.Execute("DELETE FROM Sales WHERE Id = @Id", new { Id = saleId }, transaction);

        transaction.Commit();
        return true;
    }

    public void DeletePortfolioItem(int id)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute("DELETE FROM Portfolio WHERE Id = @Id", new { Id = id });
    }

    // --- Settings ----------------------------------------------------------

    /// <summary>
    /// Reads a stored preference, or <paramref name="fallback"/> when it was never set.
    ///
    /// Values are stored as text and parsed by the caller. A settings table with a
    /// column per preference would need a migration for every new one, and these are
    /// read once at startup — the parsing costs nothing worth optimising.
    /// </summary>
    public string GetSetting(string key, string fallback = "")
    {
        using var connection = new SqliteConnection(_connectionString);

        return connection.QuerySingleOrDefault<string>(
            "SELECT Value FROM Settings WHERE Key = @Key", new { Key = key }) ?? fallback;
    }

    public void SetSetting(string key, string value)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute(
            "INSERT INTO Settings (Key, Value) VALUES (@Key, @Value) " +
            "ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value",
            new { Key = key, Value = value });
    }

    /// <summary>
    /// Reads a numeric preference. Parsed with the invariant culture, because that is
    /// how it was written — a value stored on a Turkish machine as "65,5" must not
    /// come back as 655 somewhere else.
    /// </summary>
    public decimal GetDecimalSetting(string key, decimal fallback)
    {
        var raw = GetSetting(key);

        return decimal.TryParse(raw, System.Globalization.NumberStyles.Any,
                                System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }

    public void SetDecimalSetting(string key, decimal value) =>
        SetSetting(key, value.ToString(System.Globalization.CultureInfo.InvariantCulture));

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
        return connection.Query<AlarmItem>(
            "SELECT Id, Symbol, CAST(TargetPrice AS REAL) AS TargetPrice, IsTriggered, " +
            "IFNULL(TriggerBelow, 0) AS TriggerBelow, " +
            "CAST(IFNULL(BasePrice, 0) AS REAL) AS BasePrice FROM Alarms").ToList();
    }

    public void AddAlarm(AlarmItem alarm)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute(
            "INSERT INTO Alarms (Symbol, TargetPrice, IsTriggered, TriggerBelow, BasePrice) " +
            "VALUES (@Symbol, @TargetPrice, 0, @TriggerBelow, @BasePrice)", alarm);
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
