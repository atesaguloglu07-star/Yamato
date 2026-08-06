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
        ";
        connection.Execute(createTableSql);
    }

    public List<PortfolioItem> GetPortfolio()
    {
        using var connection = new SqliteConnection(_connectionString);
        return connection.Query<PortfolioItem>("SELECT Id, Symbol, CompanyName, Quantity, CAST(AveragePrice AS REAL) AS AveragePrice, PurchaseDate FROM Portfolio").ToList();
    }

    public void AddPortfolioItem(PortfolioItem item)
    {
        using var connection = new SqliteConnection(_connectionString);
        var insertSql = "INSERT INTO Portfolio (Symbol, CompanyName, Quantity, AveragePrice, PurchaseDate) VALUES (@Symbol, @CompanyName, @Quantity, @AveragePrice, @PurchaseDate)";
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
}
