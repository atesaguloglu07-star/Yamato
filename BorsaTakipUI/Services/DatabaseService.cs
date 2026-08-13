using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dapper;
using Microsoft.Data.Sqlite;
using BorsaTakipUI.Models;

namespace BorsaTakipUI.Services;

public class DatabaseService
{
    private const string AppFolderName = "NexusFolio";
    private const string DatabaseFileName = "portfolio.db";
    private const string LegacyDatabaseFileName = "Test.db";

    private readonly string _connectionString;

    /// <summary>Veritabanının bulunduğu tam yol. Gizlilik için arayüzde gösterilir.</summary>
    public string DatabasePath { get; }

    /// <summary>Uygulamanın kullandığı kurucu: veritabanını kullanıcının kendi klasöründe açar.</summary>
    public DatabaseService() : this(ResolveDatabasePath())
    {
    }

    /// <summary>
    /// Veritabanı yolunu doğrudan alan kurucu. Testler bunu geçici bir klasörle
    /// çağırır, böylece testler kullanıcının gerçek portföyüne dokunmaz.
    /// </summary>
    public DatabaseService(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            throw new ArgumentException("Veritabanı yolu boş olamaz.", nameof(databasePath));

        DatabasePath = Path.GetFullPath(databasePath);

        var folder = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

        // Yolu elle birleştirmek yerine builder kullanılır: içinde noktalı virgül ya da
        // tırnak geçen bir klasör adı bağlantı dizesini bozamaz.
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();
    }

    /// <summary>
    /// Portföy verisi kullanıcının kendi uygulama klasöründe tutulur
    /// (%LOCALAPPDATA%\NexusFolio\portfolio.db), proje klasöründe DEĞİL.
    ///
    /// Bunun iki nedeni var:
    ///  1) Gizlilik — yatırımlarınız git deposunun içinde yer almaz, dolayısıyla
    ///     yanlışlıkla commit edilip herkese açık bir depoya gönderilemez.
    ///  2) Doğruluk — eski sürüm veritabanını proje klasöründen yukarı doğru arıyordu;
    ///     dosya bulunamazsa arama beş seviye yukarı çıkıp veritabanını Masaüstü gibi
    ///     alakasız bir yere yaratıyordu.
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
    /// Eski sürümlerde veritabanı proje klasöründe (Test.db) tutuluyordu.
    /// Mevcut verinin kaybolmaması için bir kereliğine yeni konuma kopyalanır.
    /// Kopyalanır, taşınmaz: bir sorun çıkarsa eski dosya yerinde durur.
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
                    // Kopyalanamazsa sorun değil: boş bir veritabanıyla devam edilir.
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
        ";
        connection.Execute(createTableSql);

        UpgradePortfolioTable(connection);
    }

    /// <summary>
    /// Eski sürümlerden gelen Portfolio tablosuna sonradan eklenen kolonları tamamlar.
    ///
    /// SQLite, ALTER TABLE ile eklenen bir kolona CURRENT_TIMESTAMP gibi sabit olmayan
    /// bir varsayılan vermeyi reddeder. Bu yüzden kolon varsayılansız eklenir, mevcut
    /// satırlar ayrı bir UPDATE ile doldurulur. (CREATE TABLE içinde aynı varsayılan
    /// geçerlidir; sorun yalnızca sonradan eklemede çıkar.)
    /// </summary>
    private static void UpgradePortfolioTable(SqliteConnection connection)
    {
        AddColumnIfMissing(connection, "PurchaseDate", "DATETIME");
        connection.Execute("UPDATE Portfolio SET PurchaseDate = CURRENT_TIMESTAMP WHERE PurchaseDate IS NULL");

        AddColumnIfMissing(connection, "DividendIncome", "DECIMAL DEFAULT 0");
        connection.Execute("UPDATE Portfolio SET DividendIncome = 0 WHERE DividendIncome IS NULL");
    }

    /// <summary>
    /// Kolon yoksa ekler. Eskiden bu iş boş bir catch bloğuyla yapılıyordu; o yüzden
    /// başarısız bir ALTER sessizce yutuluyor ve uygulama sonraki sorguda çöküyordu.
    /// </summary>
    private static void AddColumnIfMissing(SqliteConnection connection, string column, string definition)
    {
        var existing = connection.Query<string>("SELECT name FROM pragma_table_info('Portfolio')");

        if (existing.Contains(column, StringComparer.OrdinalIgnoreCase)) return;

        // Kolon adı ve tanımı koddan gelir, kullanıcıdan değil.
        connection.Execute($"ALTER TABLE Portfolio ADD COLUMN {column} {definition}");
    }

    public List<PortfolioItem> GetPortfolio()
    {
        using var connection = new SqliteConnection(_connectionString);
        // Miktar ve fiyat CAST ile REAL'e çevrilir: eski kayıtlar INTEGER, yeni
        // kayıtlar ondalık olarak yazıldığı için okuma tek tipe indirgenir.
        return connection.Query<PortfolioItem>(
            "SELECT Id, Symbol, CompanyName, CAST(Quantity AS REAL) AS Quantity, " +
            "CAST(AveragePrice AS REAL) AS AveragePrice, PurchaseDate, " +
            "CAST(IFNULL(DividendIncome, 0) AS REAL) AS DividendIncome FROM Portfolio").ToList();
    }

    public void AddPortfolioItem(PortfolioItem item)
    {
        using var connection = new SqliteConnection(_connectionString);
        var insertSql = "INSERT INTO Portfolio (Symbol, CompanyName, Quantity, AveragePrice, PurchaseDate, DividendIncome) VALUES (@Symbol, @CompanyName, @Quantity, @AveragePrice, @PurchaseDate, @DividendIncome)";
        connection.Execute(insertSql, item);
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
