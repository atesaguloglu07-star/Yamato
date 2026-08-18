using System;
using NexusFolio.Models;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for marking the assets no price can be fetched for.
///
/// The market catalog is priced in rotation — a slice of it per pass out of nearly a
/// thousand symbols — so an empty price cell means either "its turn has not come
/// round yet" or "there is no feed for this one, ever". Those two used to look
/// identical, which made a whole class of asset silently unusable: it could be
/// starred, added to a portfolio, and waited on indefinitely for a price that was
/// never coming. Everything here is about keeping the two states apart.
/// </summary>
public class PriceAvailabilityTests
{
    // --- Market list -------------------------------------------------------

    [Fact]
    public void AnAssetWithNoPriceYetIsWaiting_NotUnavailable()
    {
        var item = new MarketItem { Symbol = "THYAO.IS", Unit = "$" };

        Assert.False(item.HasPrice);
        Assert.True(item.IsAwaitingPrice);
        Assert.False(item.IsPriceUnavailable);
        Assert.Equal("-", item.CurrentPriceFormatted);
    }

    [Fact]
    public void AnAssetTheSourceDoesNotCarrySaysSoInsteadOfShowingADash()
    {
        var item = new MarketItem { Symbol = "AFA", Unit = "$", IsPriceUnavailable = true };

        Assert.False(item.IsAwaitingPrice);
        Assert.Equal("no feed", item.CurrentPriceFormatted);
        Assert.Contains("No price feed", item.StatusTooltip);
    }

    [Fact]
    public void APriceArrivingClearsTheWaitingState()
    {
        var item = new MarketItem { Symbol = "BTC-USD", Unit = "$", CurrentPrice = 96_000m };

        Assert.True(item.HasPrice);
        Assert.False(item.IsAwaitingPrice);
        Assert.Equal("$ 96,000.00", item.CurrentPriceFormatted);
    }

    [Fact]
    public void APriceWinsOverAStaleUnavailableFlag()
    {
        // A symbol can start unavailable and later resolve through the fallback
        // request. Reporting "no feed" over a price that is plainly there would be
        // the one thing worse than reporting nothing.
        var item = new MarketItem { Symbol = "TTE", Unit = "$", IsPriceUnavailable = true, CurrentPrice = 55m };

        Assert.Equal("$ 55.00", item.CurrentPriceFormatted);
    }

    [Fact]
    public void TheStatusFlagRaisesAChangeNotificationSoTheRowRedraws()
    {
        var item = new MarketItem { Symbol = "AFA" };
        var changed = new System.Collections.Generic.List<string>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        item.IsPriceUnavailable = true;

        Assert.Contains(nameof(MarketItem.CurrentPriceFormatted), changed);
        Assert.Contains(nameof(MarketItem.IsAwaitingPrice), changed);
    }

    // --- Direction as a shape, not only as a colour ------------------------

    [Fact]
    public void TheDailyChangeCarriesAnArrowAsWellAsAColour()
    {
        var up = new MarketItem { PreviousClose = 100m, CurrentPrice = 110m };
        var down = new MarketItem { PreviousClose = 100m, CurrentPrice = 90m };
        var unknown = new MarketItem { CurrentPrice = 100m };

        Assert.Equal("▲", up.DailyChangeArrow);
        Assert.Equal("▼", down.DailyChangeArrow);

        // No previous close means no direction to report — not a flat one.
        Assert.Equal(string.Empty, unknown.DailyChangeArrow);
    }

    // --- Portfolio holdings ------------------------------------------------

    private static PortfolioItem Held(decimal quantity, decimal cost, decimal current) => new()
    {
        Symbol = "AFA",
        Quantity = quantity,
        AveragePrice = cost,
        CurrentPrice = current,
        PurchaseDate = DateTime.Now.AddDays(-30)
    };

    [Fact]
    public void AHoldingWithNoFeedIsFlaggedForAManualPrice()
    {
        var item = Held(100m, 2m, 0m);
        item.IsPriceUnavailable = true;

        Assert.True(item.NeedsManualPrice);
    }

    [Fact]
    public void AHandPricedHoldingIsNotMissingAnything()
    {
        // A price was entered on purpose. Nothing is wrong, so nothing is flagged.
        var item = Held(100m, 2m, 3m);
        item.IsManualPrice = true;
        item.ManualPrice = 3m;
        item.IsPriceUnavailable = true;

        Assert.False(item.NeedsManualPrice);
    }

    [Fact]
    public void AnUnpricedHoldingReportsNoProfitRatherThanATotalLoss()
    {
        // Valued at zero the arithmetic says -100%, which is a confident wrong answer
        // stated in the same style as the right ones.
        var item = Held(100m, 2m, 0m);

        Assert.Equal("—", item.ProfitLossFormatted);
        Assert.Equal(string.Empty, item.ProfitLossPercentageFormatted);
        Assert.Contains("unknown", item.EarningsSentence);
    }

    [Fact]
    public void APricedHoldingSpellsOutWhatItCostAndWhatItIsWorth()
    {
        var item = Held(10m, 10m, 15m);

        Assert.Equal(150m, item.CurrentValue);
        Assert.Contains("Paid $ 10.00 × 10 = $ 100.00", item.EarningsSentence);
        Assert.Contains("Worth $ 150.00", item.EarningsSentence);
    }

    [Fact]
    public void TodaysMoveIsReportedInMoneyNotOnlyInPercent()
    {
        // "+2.00%" does not say whether that is two dollars or two hundred.
        var item = Held(10m, 10m, 11m);
        item.PreviousClose = 10m;

        Assert.Equal(10m, item.DailyChangeAmount);
        Assert.Equal("▲", item.DailyChangeArrow);
    }
}
