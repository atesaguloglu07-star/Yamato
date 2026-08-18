using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for the CSV export.
///
/// A CSV is read by another program, which is what makes the edge cases matter: a
/// company name containing a comma shifts every column after it by one for that row
/// alone, and a decimal comma splits one number into two fields. Both corrupt the
/// file in ways that are invisible until someone sums the wrong column.
/// </summary>
public class CsvExportTests
{
    private static PortfolioItem Lot(
        string symbol, string name, decimal quantity, decimal cost, decimal current) => new()
    {
        Symbol = symbol,
        CompanyName = name,
        Quantity = quantity,
        AveragePrice = cost,
        CurrentPrice = current,
        PurchaseDate = new DateTime(2026, 3, 4)
    };

    private static List<string> Lines(string csv) =>
        csv.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();

    [Fact]
    public void HoldingsCarryTheirFiguresAsPlainNumbers()
    {
        var csv = CsvExport.Portfolio(new[] { Lot("BTC-USD", "Bitcoin", 0.5m, 100m, 150m) });
        var row = Lines(csv).Last();

        // No currency symbols and no thousands separators: this column has to be
        // summable by whatever opens it.
        Assert.Contains("BTC-USD,Bitcoin,0.5,100.00,0.00,50.00,2026-03-04", row);
        Assert.DoesNotContain("$", row);
    }

    [Fact]
    public void TheCommissionGetsItsOwnColumnAndIsIncludedInTheCost()
    {
        // Both have to be present: a total that silently absorbed a fee could not be
        // reconciled against a broker statement, and a fee with no total would leave
        // the reader doing the arithmetic.
        var lot = Lot("THYAO.IS", "Turkish Airlines", 100m, 5m, 6m);
        lot.Fee = 2.50m;

        var fields = Split(Lines(CsvExport.Portfolio(new[] { lot })).Last());

        Assert.Equal("2.50", fields[4]);      // fee
        Assert.Equal("502.50", fields[5]);    // cost = 500 + 2.50
        Assert.Equal("600.00", fields[9]);    // value
        Assert.Equal("97.50", fields[11]);    // profit is measured after the fee
    }

    [Fact]
    public void ANameContainingACommaIsQuoted()
    {
        var csv = CsvExport.Portfolio(new[] { Lot("KO", "Coca-Cola, Inc.", 1m, 10m, 12m) });
        var row = Lines(csv).Last();

        Assert.Contains("\"Coca-Cola, Inc.\"", row);

        // The row still has the same number of fields as the header.
        Assert.Equal(FieldCount(Lines(csv)[1]), FieldCount(row));
    }

    [Fact]
    public void AQuoteInsideANameIsDoubled()
    {
        var csv = CsvExport.Portfolio(new[] { Lot("X", "The \"Big\" Co", 1m, 10m, 12m) });

        Assert.Contains("\"The \"\"Big\"\" Co\"", csv);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("line\nbreak", "\"line\nbreak\"")]
    public void EscapingFollowsTheCsvRules(string? input, string expected)
    {
        Assert.Equal(expected, CsvExport.Escape(input));
    }

    [Fact]
    public void AnUnpricedHoldingLeavesTheValueColumnsEmptyRatherThanZero()
    {
        // A spreadsheet sums a column of zeroes into a confident total that
        // understates the portfolio, and nothing in the file would say why.
        var csv = CsvExport.Portfolio(new[] { Lot("AFA", "A Fund", 100m, 2m, 0m) });
        var fields = Split(Lines(csv).Last());

        Assert.Equal("200.00", fields[5]);        // cost is known
        Assert.Equal(string.Empty, fields[8]);    // current price is not
        Assert.Equal(string.Empty, fields[9]);    // nor value

        // Second from the end: the note is the last column, and it is empty here.
        Assert.Equal("no feed", fields[^2]);
    }

    [Fact]
    public void ThePriceSourceTravelsWithTheFile()
    {
        // Once the file leaves the app the amber "!" does not go with it, and a
        // hand-typed price sitting in a column of live ones is indistinguishable.
        var manual = Lot("AFA", "A Fund", 10m, 2m, 3m);
        manual.IsManualPrice = true;

        Assert.Contains("hand-priced", CsvExport.Portfolio(new[] { manual }));
        Assert.Contains("live", CsvExport.Portfolio(new[] { Lot("BTC-USD", "Bitcoin", 1m, 1m, 2m) }));
    }

    [Fact]
    public void TheFileOpensAsColumnsRatherThanOneStringOfText()
    {
        // Excel picks its separator from the machine's regional settings, so a
        // comma-separated file lands in a single column on a Turkish install.
        Assert.StartsWith("sep=,", CsvExport.Portfolio(Array.Empty<PortfolioItem>()));
        Assert.StartsWith("sep=,", CsvExport.Sales(Array.Empty<SaleItem>()));
    }

    [Fact]
    public void AnEmptyPortfolioStillProducesAUsableFile()
    {
        var lines = Lines(CsvExport.Portfolio(Array.Empty<PortfolioItem>()));

        Assert.Equal(2, lines.Count);              // separator hint + header
        Assert.Contains("Symbol", lines[1]);
    }

    [Fact]
    public void SalesRecordWhatWasBankedAndWhenItWasHeld()
    {
        var sale = new SaleItem
        {
            Symbol = "THYAO.IS",
            CompanyName = "Turkish Airlines",
            Quantity = 100m,
            BuyPrice = 5m,
            SellPrice = 8m,
            PurchaseDate = new DateTime(2026, 1, 1),
            SaleDate = new DateTime(2026, 3, 2)
        };

        var fields = Split(Lines(CsvExport.Sales(new[] { sale })).Last());

        Assert.Equal("500.00", fields[7]);   // cost basis
        Assert.Equal("800.00", fields[8]);   // proceeds
        Assert.Equal("300.00", fields[9]);   // realized
        Assert.Equal("60.00", fields[10]);   // percent
        Assert.Equal("2026-03-02", fields[12]);
        Assert.Equal("60", fields[13]);      // days held
    }

    [Fact]
    public void BothSidesOfASaleCarryTheirCommission()
    {
        var sale = new SaleItem
        {
            Symbol = "THYAO.IS",
            Quantity = 100m,
            BuyPrice = 5m,
            SellPrice = 8m,
            BuyFee = 2.50m,
            SellFee = 4m,
            PurchaseDate = new DateTime(2026, 1, 1),
            SaleDate = new DateTime(2026, 3, 2)
        };

        var fields = Split(Lines(CsvExport.Sales(new[] { sale })).Last());

        Assert.Equal("2.50", fields[5]);     // buy fee
        Assert.Equal("4.00", fields[6]);     // sell fee
        Assert.Equal("502.50", fields[7]);   // cost basis includes the buy fee
        Assert.Equal("796.00", fields[8]);   // proceeds are net of the sell fee
        Assert.Equal("293.50", fields[9]);   // and the realized figure is what was kept
    }

    [Fact]
    public void HoldingsAreGroupedBySymbolSoTheFileReadsInOrder()
    {
        var csv = CsvExport.Portfolio(new[]
        {
            Lot("ETH-USD", "Ethereum", 1m, 1m, 1m),
            Lot("BTC-USD", "Bitcoin", 1m, 1m, 1m)
        });

        var rows = Lines(csv).Skip(2).ToList();

        Assert.StartsWith("BTC-USD", rows[0]);
        Assert.StartsWith("ETH-USD", rows[1]);
    }

    /// <summary>Splits a row on commas that sit outside quotes.</summary>
    private static List<string> Split(string row)
    {
        var fields = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < row.Length; i++)
        {
            var character = row[i];

            if (character == '"')
            {
                if (inQuotes && i + 1 < row.Length && row[i + 1] == '"') { current.Append('"'); i++; }
                else inQuotes = !inQuotes;
            }
            else if (character == ',' && !inQuotes)
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else current.Append(character);
        }

        fields.Add(current.ToString());
        return fields;
    }

    private static int FieldCount(string row) => Split(row).Count;
}
