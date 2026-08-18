using System;
using System.Linq;
using System.Threading.Tasks;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for saying how old a price is.
///
/// Not every market is quoted live. Yahoo delays Borsa Istanbul by around half an
/// hour while crypto, US equities and FX arrive immediately — so a screen refreshed
/// a second ago can be showing a BIST price from 36 minutes back. The app used to
/// present both with identical confidence, and the only way to find out was to
/// compare against a broker's screen and conclude the app was broken.
/// </summary>
public class PriceDelayTests
{
    [Fact]
    public void AQuoteWithNoTradedTimeReportsNoDelayRatherThanAGuess()
    {
        var quote = new Quote { Symbol = "X", Price = 10m };

        Assert.False(quote.HasMarketTime);
        Assert.Equal(0, quote.DelayMinutes);
    }

    [Fact]
    public void TheDelayIsMeasuredFromWhenItTradedNotWhenItWasFetched()
    {
        // The distinction is the entire point: fetching happens every ten seconds,
        // trading may have stopped half an hour ago.
        var quote = new Quote
        {
            Symbol = "THYAO.IS",
            Price = 300m,
            UpdatedAt = DateTime.Now,
            MarketTime = DateTime.Now.AddMinutes(-36)
        };

        Assert.Equal(36, quote.DelayMinutes);
    }

    [Fact]
    public void AClockAheadOfOursDoesNotProduceANegativeDelay()
    {
        var quote = new Quote { Symbol = "X", Price = 1m, MarketTime = DateTime.Now.AddSeconds(30) };

        Assert.Equal(0, quote.DelayMinutes);
    }

    // --- What the portfolio does with it -----------------------------------

    private static PortfolioItem Held(int delayMinutes, decimal price = 10m) => new()
    {
        Symbol = "THYAO.IS",
        Quantity = 1m,
        AveragePrice = 5m,
        CurrentPrice = price,
        PriceDelayMinutes = delayMinutes,
        PurchaseDate = DateTime.Now.AddDays(-10)
    };

    [Fact]
    public void AnOrdinaryLagIsNotWorthFlagging()
    {
        // Every quote is a minute or two behind. Flagging that puts a warning on
        // every row permanently, which is the same as flagging none.
        Assert.False(Held(0).IsPriceDelayed);
        Assert.False(Held(2).IsPriceDelayed);
        Assert.False(Held(PortfolioItem.DelayWorthMentioning - 1).IsPriceDelayed);
    }

    [Fact]
    public void HalfAnHourBehindIsFlagged()
    {
        var item = Held(36);

        Assert.True(item.IsPriceDelayed);
        Assert.Equal("36 min behind", item.PriceDelayNote);
    }

    [Fact]
    public void AVeryStalePriceIsReportedInHours()
    {
        // Over a weekend or a market holiday, "4230 min behind" is unreadable.
        Assert.Equal("2h 30m behind", Held(150).PriceDelayNote);
    }

    [Fact]
    public void AHandPricedHoldingIsNeverCalledDelayed()
    {
        // It has no feed to be behind. Its own marker already says it was typed in.
        var item = Held(999);
        item.IsManualPrice = true;

        Assert.False(item.IsPriceDelayed);
        Assert.Equal(string.Empty, item.PriceDelayNote);
    }

    [Fact]
    public void AnUnpricedHoldingIsNotCalledDelayedEither()
    {
        // "No price at all" and "an old price" are different problems, and the row
        // already carries the "!" for the first.
        Assert.False(Held(999, price: 0m).IsPriceDelayed);
    }

    [Fact]
    public void TheMarketListExplainsTheDelayInItsTooltip()
    {
        var item = new MarketItem { Symbol = "THYAO.IS", CurrentPrice = 300m, PriceDelayMinutes = 36 };

        Assert.True(item.IsPriceDelayed);
        Assert.Equal("36m", item.PriceDelayNote);
        Assert.Contains("36 minutes ago", item.StatusTooltip);
        Assert.Contains("broker", item.StatusTooltip);
    }

    [Fact]
    public void ALivePriceStillSaysItIsLive()
    {
        var item = new MarketItem { Symbol = "BTC-USD", CurrentPrice = 96000m, PriceDelayMinutes = 0 };

        Assert.False(item.IsPriceDelayed);
        Assert.Equal("Live price.", item.StatusTooltip);
    }

    // --- Rolled up onto the position --------------------------------------

    [Fact]
    public void ThePositionTakesTheStalestOfItsPurchases()
    {
        // Two buys of the same share, priced in the same pass; if they ever differ
        // the honest summary is the older one.
        var group = new PositionGroup("THYAO.IS");
        group.Refresh(new[] { Held(4), Held(36) });

        Assert.Equal(36, group.PriceDelayMinutes);
        Assert.True(group.IsPriceDelayed);
        Assert.Equal("⏱ 36 min late", group.PriceDelayNote);
    }

    [Fact]
    public void ALivePositionCarriesNoDelayMarker()
    {
        var group = new PositionGroup("BTC-USD");
        group.Refresh(new[] { Held(0) });

        Assert.False(group.IsPriceDelayed);
        Assert.Equal(string.Empty, group.PriceDelayNote);
    }

    [Fact]
    public void AHandPricedPositionIsNotJudgedOnDelay()
    {
        // It has no feed to be behind, and its own chip already says it was typed in.
        var manual = Held(999);
        manual.IsManualPrice = true;

        var group = new PositionGroup("AFA");
        group.Refresh(new[] { manual });

        Assert.Equal(0, group.PriceDelayMinutes);
        Assert.False(group.IsPriceDelayed);
    }

    [Fact]
    public void AVeryStalePositionReadsInHours()
    {
        var group = new PositionGroup("THYAO.IS");
        group.Refresh(new[] { Held(150) });

        Assert.Equal("⏱ 2h 30m late", group.PriceDelayNote);
    }

    // --- Against the real service -----------------------------------------

    [Fact]
    [Trait("Category", "Network")]
    public async Task TheServiceRecordsWhenEachPriceActuallyTraded()
    {
        // Crypto trades continuously and Borsa Istanbul is published late, so a pass
        // covering both must not report the same freshness for the two. This is the
        // assertion that would have caught the original complaint.
        var service = new MarketDataService();

        if (!await service.RefreshAsync(new[] { "BTC-USD", "THYAO.IS" })) return; // no network

        var crypto = service.GetQuote("BTC-USD");
        var turkish = service.GetQuote("THYAO.IS");

        if (crypto == null || turkish == null) return;

        Assert.True(crypto.HasMarketTime, "The source states when Bitcoin last traded.");

        // Only checked when the Turkish market is actually open — outside its hours
        // the last trade is legitimately hours old and proves nothing about delay.
        if (turkish.HasMarketTime && turkish.DelayMinutes < 240)
            Assert.True(turkish.DelayMinutes >= crypto.DelayMinutes);
    }
}
