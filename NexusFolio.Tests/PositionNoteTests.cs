using System;
using System.Linq;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for the note kept against a position.
///
/// The most expensive thing a portfolio loses is the reasoning. Six months on, a
/// position down 20% is either a thesis playing out slowly or a mistake, and the
/// numbers on the row cannot tell those apart — only the sentence written at the
/// time can. Which means the note has to survive everything the position goes
/// through, including being sold.
/// </summary>
public class PositionNoteTests
{
    private static PortfolioItem Lot(string note = "") => new()
    {
        Symbol = "THYAO.IS",
        CompanyName = "Turkish Airlines",
        Quantity = 100m,
        AveragePrice = 5m,
        CurrentPrice = 6m,
        PurchaseDate = DateTime.Now.AddDays(-30),
        Note = note
    };

    [Fact]
    public void APositionWithoutANoteSaysSo()
    {
        var item = Lot();

        Assert.False(item.HasNote);
        Assert.Equal(string.Empty, item.Note);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("")]
    public void WhitespaceIsNotANote(string note)
    {
        Assert.False(Lot(note).HasNote);
    }

    [Fact]
    public void ANullNoteBecomesEmptyRatherThanStayingNull()
    {
        // Nothing downstream should have to check for both.
        var item = Lot();
        item.Note = null!;

        Assert.Equal(string.Empty, item.Note);
        Assert.False(item.HasNote);
    }

    [Fact]
    public void TheNoteAppearsInThePositionsOwnSummary()
    {
        var item = Lot("Buying the dip after the fuel-cost scare.");

        Assert.Contains("Buying the dip", item.EarningsSentence);
    }

    [Fact]
    public void TheNoteIsSetApartFromTheFigures()
    {
        // What happened and what was expected to happen are different kinds of claim,
        // and running them together makes the note read as another measurement.
        var item = Lot("A thesis.");

        Assert.Contains("\n\n", item.EarningsSentence);
        Assert.EndsWith("“A thesis.”", item.EarningsSentence);
    }

    [Fact]
    public void ANoteSurvivesBeingWrittenAndReadBack()
    {
        using var workspace = new TempWorkspace();
        var database = new DatabaseService(workspace.Combine("portfolio.db"));
        database.InitializeDatabase();

        database.AddPortfolioItem(Lot("Cheap against book value."));

        Assert.Equal("Cheap against book value.", database.GetPortfolio().Single().Note);
    }

    [Fact]
    public void EditingAPositionKeepsTheNoteThatWasChanged()
    {
        using var workspace = new TempWorkspace();
        var database = new DatabaseService(workspace.Combine("portfolio.db"));
        database.InitializeDatabase();
        database.AddPortfolioItem(Lot("First thought."));

        var item = database.GetPortfolio().Single();
        item.Note = "Second thought.";
        database.UpdatePortfolioItem(item);

        Assert.Equal("Second thought.", database.GetPortfolio().Single().Note);
    }

    [Fact]
    public void SellingCarriesTheNoteOntoTheTrade()
    {
        // A closed position is the only kind whose reasoning can be checked against
        // an outcome, so the note is worth more after the sale than before it.
        using var workspace = new TempWorkspace();
        var database = new DatabaseService(workspace.Combine("portfolio.db"));
        database.InitializeDatabase();
        database.AddPortfolioItem(Lot("Expecting a recovery by summer."));

        var id = database.GetPortfolio().Single().Id;
        database.SellPortfolioItem(id, 100m, 8m, DateTime.Now);

        var sale = database.GetSales().Single();

        Assert.True(sale.HasNote);
        Assert.Equal("Expecting a recovery by summer.", sale.Note);
    }

    [Fact]
    public void UndoingASaleThatClosedThePositionRestoresTheNote()
    {
        using var workspace = new TempWorkspace();
        var database = new DatabaseService(workspace.Combine("portfolio.db"));
        database.InitializeDatabase();
        database.AddPortfolioItem(Lot("Expecting a recovery by summer."));

        var id = database.GetPortfolio().Single().Id;
        database.SellPortfolioItem(id, 100m, 8m, DateTime.Now);
        database.UndoSale(database.GetSales().Single().Id);

        Assert.Equal("Expecting a recovery by summer.", database.GetPortfolio().Single().Note);
    }

    [Fact]
    public void APartialSaleLeavesTheNoteOnBothSides()
    {
        using var workspace = new TempWorkspace();
        var database = new DatabaseService(workspace.Combine("portfolio.db"));
        database.InitializeDatabase();
        database.AddPortfolioItem(Lot("Trimming into strength."));

        var id = database.GetPortfolio().Single().Id;
        database.SellPortfolioItem(id, 25m, 8m, DateTime.Now);

        Assert.Equal("Trimming into strength.", database.GetSales().Single().Note);
        Assert.Equal("Trimming into strength.", database.GetPortfolio().Single().Note);
    }

    [Fact]
    public void TheNoteTravelsIntoTheExport()
    {
        var csv = CsvExport.Portfolio(new[] { Lot("Held for the dividend.") });

        Assert.Contains("Held for the dividend.", csv);
    }

    [Fact]
    public void ANoteContainingACommaDoesNotBreakTheExport()
    {
        // The one free-text field in the file, so the one most likely to carry a
        // separator — and a broken row shifts every column after it.
        var csv = CsvExport.Portfolio(new[] { Lot("Cheap, and out of favour.") });

        Assert.Contains("\"Cheap, and out of favour.\"", csv);
    }

    [Fact]
    public void ANoteContainingALineBreakIsQuoted()
    {
        var csv = CsvExport.Portfolio(new[] { Lot("Two reasons:\nfirst one, second one.") });

        Assert.Contains("\"Two reasons:\nfirst one, second one.\"", csv);
    }
}
