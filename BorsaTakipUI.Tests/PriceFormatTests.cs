using BorsaTakipUI.Models;
using Xunit;

namespace BorsaTakipUI.Tests;

/// <summary>
/// Biçimlendirme testleri. Miktar tarafında amaç: tam sayılar sade görünsün
/// ("3", "3,00000000" değil), küsurat ise kaybolmasın.
/// </summary>
public class PriceFormatTests
{
    [Theory]
    [InlineData(3, "3")]
    [InlineData(42, "42")]
    [InlineData(0, "0")]
    public void Quantity_TamSayilardaKusuratGostermez(decimal input, string expected)
    {
        Assert.Equal(expected, PriceFormat.Quantity(input));
    }

    [Fact]
    public void Quantity_KripkoKusuratiniKorur()
    {
        Assert.Equal("0,0025", PriceFormat.Quantity(0.0025m));
        Assert.Equal("0,00000001", PriceFormat.Quantity(0.00000001m));
    }

    [Fact]
    public void Quantity_SondakiGereksizSifirlariAtar()
    {
        Assert.Equal("0,0025", PriceFormat.Quantity(0.00250000m));
        Assert.Equal("1,5", PriceFormat.Quantity(1.50m));
    }

    [Fact]
    public void Quantity_SekizBasamaktanFazlasiniYuvarlar()
    {
        // 8 basamak kripto borsalarının standardı; ötesi saklanmıyor.
        Assert.Equal("0,00000001", PriceFormat.Quantity(0.000000014m));
        Assert.Equal("0,00000002", PriceFormat.Quantity(0.000000015m));
    }

    [Fact]
    public void Quantity_BinlikAyiriciKullanir()
    {
        Assert.Equal("1.000", PriceFormat.Quantity(1000m));
        Assert.Equal("1.234,5", PriceFormat.Quantity(1234.5m));
    }

    [Fact]
    public void Money_BuyuklugeGoreBasamakSecer()
    {
        Assert.Equal("1.234,56", PriceFormat.Money(1234.5612m));
        Assert.Equal("0,0500", PriceFormat.Money(0.05m));
        Assert.Equal("0,00001000", PriceFormat.Money(0.00001m));
    }
}
