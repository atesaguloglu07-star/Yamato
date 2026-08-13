using System;
using System.Globalization;

namespace NexusFolio.Models;

/// <summary>
/// Price and quantity formatting helpers.
///
/// The catalog spans a very wide range, from SHIB ($0.00001) to Bitcoin
/// ($100,000), so a fixed 2 decimal places will not do: small prices would all
/// render as "0.00". The number of digits is chosen from the magnitude instead.
/// </summary>
public static class PriceFormat
{
    /// <summary>
    /// Formatting is pinned to the invariant culture on purpose. It must not
    /// follow the machine's regional settings: the app reads in English, so a
    /// Turkish Windows install showing "$ 96.000,00" would be inconsistent —
    /// and it would make these values untestable across machines.
    /// </summary>
    private static readonly CultureInfo Format = CultureInfo.InvariantCulture;

    public static string Money(decimal value)
    {
        var magnitude = value < 0 ? -value : value;

        return magnitude switch
        {
            0 => "0.00",
            >= 1m => value.ToString("N2", Format),
            >= 0.01m => value.ToString("N4", Format),
            >= 0.0001m => value.ToString("N6", Format),
            _ => value.ToString("N8", Format)
        };
    }

    /// <summary>Maximum decimal places kept for a quantity. Crypto exchanges use 8.</summary>
    public const int QuantityDecimals = 8;

    /// <summary>
    /// Quantity formatting. Unlike prices, trailing zeros are dropped: 3 shares
    /// render as "3" while 0.0025 BTC renders as "0.0025" — "3.00000000" would
    /// just be noise.
    /// </summary>
    public static string Quantity(decimal value)
    {
        var rounded = Math.Round(value, QuantityDecimals, MidpointRounding.AwayFromZero);

        // "#" swallows redundant zeros; "0" keeps at least one digit for whole numbers.
        return rounded.ToString("#,##0.########", Format);
    }
}
