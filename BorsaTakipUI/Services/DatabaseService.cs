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
    private readonly string _connectionString;

    public DatabaseService()
    {
        string dbFileName = "Test.db";
        string currentDir = AppDomain.CurrentDomain.BaseDirectory;
        string dbPath = Path.Combine(currentDir, dbFileName);

        for (int i = 0; i < 5; i++)
        {
            if (File.Exists(dbPath))
                break;
            var parent = Directory.GetParent(currentDir);
            if (parent == null) break;
            currentDir = parent.FullName;
            dbPath = Path.Combine(currentDir, dbFileName);
        }

        _connectionString = $"Data Source={dbPath}";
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
                Quantity INTEGER NOT NULL,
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

        // Mevcut veritabanında kolonlar yoksa ekler (hata vermez)
        try { connection.Execute("ALTER TABLE Portfolio ADD COLUMN PurchaseDate DATETIME DEFAULT CURRENT_TIMESTAMP"); } catch { }
        try { connection.Execute("ALTER TABLE Portfolio ADD COLUMN DividendIncome DECIMAL DEFAULT 0"); } catch { }
    }

    public List<PortfolioItem> GetPortfolio()
    {
        using var connection = new SqliteConnection(_connectionString);
        return connection.Query<PortfolioItem>("SELECT Id, Symbol, CompanyName, Quantity, CAST(AveragePrice AS REAL) AS AveragePrice, PurchaseDate, CAST(IFNULL(DividendIncome, 0) AS REAL) AS DividendIncome FROM Portfolio").ToList();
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
