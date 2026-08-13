using System.Globalization;
using System.Threading;
using NexusFolio.Models;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Formatting tests. For quantities the goal is that whole numbers stay plain
/// ("3", not "3.00000000") while fractions survive intact.
/// </summary>
public class PriceFormatTests
{
    [Theory]
    [InlineData(3, "3")]
    [InlineData(42, "42")]
    [InlineData(0, "0")]
    public void Quantity_ShowsNoDecimalsForWholeNumbers(decimal input, string expected)
    {
        Assert.Equal(expected, PriceFormat.Quantity(input));
    }

    [Fact]
    public void Quantity_KeepsCryptoFractions()
    {
        Assert.Equal("0.0025", PriceFormat.Quantity(0.0025m));
        Assert.Equal("0.00000001", PriceFormat.Quantity(0.00000001m));
    }

    [Fact]
    public void Quantity_DropsTrailingZeros()
    {
        Assert.Equal("0.0025", PriceFormat.Quantity(0.00250000m));
        Assert.Equal("1.5", PriceFormat.Quantity(1.50m));
    }

    [Fact]
    public void Quantity_RoundsBeyondEightDecimals()
    {
        // 8 decimals is the crypto exchange standard; nothing beyond that is stored.
        Assert.Equal("0.00000001", PriceFormat.Quantity(0.000000014m));
        Assert.Equal("0.00000002", PriceFormat.Quantity(0.000000015m));
    }

    [Fact]
    public void Quantity_UsesGroupSeparators()
    {
        Assert.Equal("1,000", PriceFormat.Quantity(1000m));
        Assert.Equal("1,234.5", PriceFormat.Quantity(1234.5m));
    }

    [Fact]
    public void Money_PicksDigitsFromMagnitude()
    {
        Assert.Equal("1,234.56", PriceFormat.Money(1234.5612m));
        Assert.Equal("0.0500", PriceFormat.Money(0.05m));
        Assert.Equal("0.00001000", PriceFormat.Money(0.00001m));
    }

    [Fact]
    public void FormattingIgnoresTheMachineCulture()
    {
        // On a Turkish Windows install the default would be "96.000,00". Formatting is
        // pinned to the invariant culture so an English UI never shows European
        // separators — and so these values are identical on every machine.
        var original = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("tr-TR");

            Assert.Equal("96,000.00", PriceFormat.Money(96000m));
            Assert.Equal("0.0025", PriceFormat.Quantity(0.0025m));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = original;
        }
    }
}
