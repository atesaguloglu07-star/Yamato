namespace BorsaTakipUI.Models;

using System;

public class PortfolioItem
{
    public int Id { get; set; }
    public string Symbol { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal AveragePrice { get; set; }
    public DateTime PurchaseDate { get; set; } = DateTime.Now;
    
    // These will be updated dynamically
    public decimal CurrentPrice { get; set; }
    
    public decimal ProfitLoss => (CurrentPrice - AveragePrice) * Quantity;
    public decimal ProfitLossPercentage => AveragePrice > 0 ? ((CurrentPrice - AveragePrice) / AveragePrice) * 100 : 0;
    
    // UI Helpers
    public string ProfitLossFormatted => ProfitLoss >= 0 ? $"+$ {ProfitLoss:N2}" : $"-$ {Math.Abs(ProfitLoss):N2}";
    public string ProfitLossPercentageFormatted => ProfitLossPercentage >= 0 ? $"+{ProfitLossPercentage:F2}%" : $"{ProfitLossPercentage:F2}%";
    public string ProfitLossColor => ProfitLoss >= 0 ? "#10B981" : "#EF4444";
    public string ProfitLossBgColor => ProfitLoss >= 0 ? "#064E3B" : "#7F1D1D";
}
