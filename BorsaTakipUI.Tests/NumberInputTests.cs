using BorsaTakipUI.Models;
using Xunit;

namespace BorsaTakipUI.Tests;

/// <summary>
/// Sayı okuma testleri. Asıl mesele: kullanıcı kripto borsasından "0.0025"
/// kopyalayıp yapıştırdığında bu 25 değil 0,0025 olarak okunmalı.
/// </summary>
public class NumberInputTests
{
    [Theory]
    [InlineData("0,0025", 0.0025)]
    [InlineData("0.0025", 0.0025)]
    [InlineData("3", 3)]
    [InlineData("42", 42)]
    [InlineData("0,00000001", 0.00000001)]
    [InlineData("0.00000001", 0.00000001)]
    [InlineData("1234,56", 1234.56)]
    [InlineData("1234.56", 1234.56)]
    public void TekAyiriciOndalikSayilir(string input, double expected)
    {
        Assert.True(NumberInput.TryParse(input, out var value));
        Assert.Equal((decimal)expected, value);
    }

    [Theory]
    [InlineData("1.234,56", 1234.56)]   // Türkçe yazım
    [InlineData("1,234.56", 1234.56)]   // İngilizce yazım
    [InlineData("1.234.567,89", 1234567.89)]
    [InlineData("1,234,567.89", 1234567.89)]
    public void IkiAyiriciVarsaSagdakiOndalikOlur(string input, double expected)
    {
        Assert.True(NumberInput.TryParse(input, out var value));
        Assert.Equal((decimal)expected, value);
    }

    [Theory]
    [InlineData("  0,5  ", 0.5)]
    [InlineData("1 234,5", 1234.5)]
    public void BosluklarTemizlenir(string input, double expected)
    {
        Assert.True(NumberInput.TryParse(input, out var value));
        Assert.Equal((decimal)expected, value);
    }

    [Theory]
    [InlineData("-5", -5)]
    [InlineData("-0,25", -0.25)]
    public void NegatifDegerlerOkunur(string input, double expected)
    {
        // Okunur; sıfırdan büyük olma kontrolü arayüzün işi.
        Assert.True(NumberInput.TryParse(input, out var value));
        Assert.Equal((decimal)expected, value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("1,2,3.4.5")]
    [InlineData("$25")]
    public void GecersizGirdiRedddedilir(string? input)
    {
        Assert.False(NumberInput.TryParse(input, out var value));
        Assert.Equal(0m, value);
    }

    [Fact]
    public void BuyukSayiKayipsizOkunur()
    {
        Assert.True(NumberInput.TryParse("123456789,12345678", out var value));
        Assert.Equal(123456789.12345678m, value);
    }
}
