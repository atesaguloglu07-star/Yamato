using NexusFolio.Models;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Number parsing tests. The point of these: when a value like "0.0025" is pasted
/// from a crypto exchange it has to read as 0.0025, not 25.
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
    public void SingleSeparatorIsTreatedAsDecimalMark(string input, double expected)
    {
        Assert.True(NumberInput.TryParse(input, out var value));
        Assert.Equal((decimal)expected, value);
    }

    [Theory]
    [InlineData("1.234,56", 1234.56)]   // European style
    [InlineData("1,234.56", 1234.56)]   // English style
    [InlineData("1.234.567,89", 1234567.89)]
    [InlineData("1,234,567.89", 1234567.89)]
    public void WithBothSeparatorsTheRightmostWins(string input, double expected)
    {
        Assert.True(NumberInput.TryParse(input, out var value));
        Assert.Equal((decimal)expected, value);
    }

    [Theory]
    [InlineData("  0,5  ", 0.5)]
    [InlineData("1 234,5", 1234.5)]
    public void WhitespaceIsStripped(string input, double expected)
    {
        Assert.True(NumberInput.TryParse(input, out var value));
        Assert.Equal((decimal)expected, value);
    }

    [Theory]
    [InlineData("-5", -5)]
    [InlineData("-0,25", -0.25)]
    public void NegativeValuesParse(string input, double expected)
    {
        // They parse; enforcing "greater than zero" is the UI's job.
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
    public void InvalidInputIsRejected(string? input)
    {
        Assert.False(NumberInput.TryParse(input, out var value));
        Assert.Equal(0m, value);
    }

    [Fact]
    public void LargeNumbersParseWithoutLoss()
    {
        Assert.True(NumberInput.TryParse("123456789,12345678", out var value));
        Assert.Equal(123456789.12345678m, value);
    }
}
