using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NexusFolio.Models;

namespace NexusFolio.Services;

/// <summary>
/// Turns the portfolio and the closed trades into CSV.
///
/// Two reasons this exists. A backup is a database file, which is only useful to
/// this app — CSV is what opens in Excel, goes to an accountant, or gets checked
/// against a broker statement. And a year's transactions typed in by hand are worth
/// being able to take somewhere else; a tracker you cannot export from is a tracker
/// you cannot leave.
///
/// Pure string building, no file access, so the shape of the output is testable
/// without touching a disk.
/// </summary>
public static class CsvExport
{
    /// <summary>
    /// Everything is written in the invariant culture: 1234.56, never 1.234,56.
    ///
    /// The app already pins its display formatting this way, but here it matters for
    /// a second reason — a CSV is read by another program, and a decimal comma inside
    /// a comma-separated file splits one number into two columns.
    /// </summary>
    private static readonly CultureInfo Format = CultureInfo.InvariantCulture;

    /// <summary>
    /// Excel picks the column separator from the machine's regional settings, so a
    /// comma-separated file opens as a single column of text on a Turkish install.
    /// This line is the documented way to tell it otherwise, and other readers treat
    /// it as a stray first row rather than choking on it.
    /// </summary>
    private const string SeparatorHint = "sep=,";

    /// <summary>Dates are ISO. "03/04/2026" is two different days depending on who reads it.</summary>
    private const string DateFormat = "yyyy-MM-dd";

    public static string Portfolio(IEnumerable<PortfolioItem> items)
    {
        var builder = new StringBuilder();
        builder.AppendLine(SeparatorHint);

        Row(builder,
            "Symbol", "Name", "Quantity", "BuyPrice", "Fee", "Cost", "PurchaseDate", "HeldDays",
            "CurrentPrice", "Value", "Dividend", "ProfitLoss", "ProfitLossPercent", "PriceSource", "Note");

        foreach (var item in items.OrderBy(i => i.Symbol, StringComparer.OrdinalIgnoreCase)
                                  .ThenBy(i => i.PurchaseDate))
        {
            Row(builder,
                item.Symbol,
                item.CompanyName,
                Quantity(item.Quantity),
                Money(item.AveragePrice),
                Money(item.Fee),

                // Cost is price × quantity plus the commission, which is why the fee
                // has its own column: the two together have to reconcile, and a total
                // that silently absorbed a fee could not be checked against anything.
                Money(item.TotalCost),
                item.PurchaseDate.ToString(DateFormat, Format),
                item.HoldingDays.ToString(Format),

                // An unpriced holding leaves these blank rather than writing a zero.
                // A spreadsheet sums a column of zeroes into a confident total that
                // understates the portfolio, and nothing in the file would say why.
                item.HasPrice ? Money(item.CurrentPrice) : string.Empty,
                item.HasPrice ? Money(item.CurrentValue) : string.Empty,
                Money(item.DividendIncome),
                item.HasPrice ? Money(item.ProfitLoss) : string.Empty,
                item.HasPrice ? Percent(item.ProfitLossPercentage) : string.Empty,
                PriceSourceOf(item),

                // Last column on purpose: it is the only free-text field, and a long
                // one pushes nothing else out of view when it sits at the end.
                item.Note);
        }

        return builder.ToString();
    }

    public static string Sales(IEnumerable<SaleItem> sales)
    {
        var builder = new StringBuilder();
        builder.AppendLine(SeparatorHint);

        Row(builder,
            "Symbol", "Name", "Quantity", "BuyPrice", "SellPrice", "BuyFee", "SellFee",
            "CostBasis", "Proceeds", "Realized", "RealizedPercent",
            "PurchaseDate", "SaleDate", "HeldDays");

        foreach (var sale in sales.OrderBy(s => s.SaleDate).ThenBy(s => s.Id))
        {
            Row(builder,
                sale.Symbol,
                sale.CompanyName,
                Quantity(sale.Quantity),
                Money(sale.BuyPrice),
                Money(sale.SellPrice),
                Money(sale.BuyFee),
                Money(sale.SellFee),
                Money(sale.CostBasis),
                Money(sale.Proceeds),
                Money(sale.RealizedProfitLoss),
                Percent(sale.RealizedProfitLossPercentage),
                sale.PurchaseDate.ToString(DateFormat, Format),
                sale.SaleDate.ToString(DateFormat, Format),
                sale.HoldingDays.ToString(Format));
        }

        return builder.ToString();
    }

    /// <summary>
    /// Which rows carry a price nobody fetched. Spelled out in the export because
    /// once the file leaves the app the amber "!" does not travel with it, and a
    /// hand-typed price sitting in a column of live ones is indistinguishable.
    /// </summary>
    private static string PriceSourceOf(PortfolioItem item) =>
        item.IsManualPrice ? "hand-priced"
        : item.HasPrice ? "live"
        : "no feed";

    private static string Money(decimal value) => value.ToString("0.00", Format);

    private static string Percent(decimal value) => value.ToString("0.00", Format);

    /// <summary>Up to 8 places, trailing zeros dropped — 0.0025 BTC and 3 shares both read plainly.</summary>
    private static string Quantity(decimal value) =>
        Math.Round(value, PriceFormat.QuantityDecimals, MidpointRounding.AwayFromZero)
            .ToString("0.########", Format);

    private static void Row(StringBuilder builder, params string?[] fields)
    {
        builder.AppendLine(string.Join(",", fields.Select(Escape)));
    }

    /// <summary>
    /// RFC 4180 quoting. Company names are the reason: "Coca-Cola İçecek A.Ş." is
    /// harmless, but plenty in the Borsa Istanbul catalog carry a comma, and one of
    /// those shifts every column after it by one for that row alone — the kind of
    /// corruption that is invisible until someone sums the wrong column.
    /// </summary>
    internal static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        var needsQuotes = value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0;

        return needsQuotes ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }
}
