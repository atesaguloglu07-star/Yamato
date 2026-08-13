using System.Globalization;

namespace NexusFolio.Models;

/// <summary>
/// Reads a number the way a user typed it.
///
/// The app formats numbers in English ("0.0025"), but people paste values from
/// all sorts of places and many keyboards produce a comma as the decimal mark.
/// A plain <c>decimal.Parse</c> cannot cover both: under a Turkish culture
/// "0.0025" is read as a group separator and becomes 25 — silently turning
/// 0.0025 BTC into 25 BTC.
///
/// Rules:
///  • Both separators present → the rightmost one is the decimal mark.
///    "1.234,56" and "1,234.56" both read as 1234.56
///  • A single separator → treated as the decimal mark. "0,0025" → 0.0025
///
/// The second rule is a deliberate trade-off: in this app a fractional quantity
/// (0.0025 BTC) is written far more often than a thousands separator. To remove
/// any doubt, the UI echoes back the value it understood.
/// </summary>
public static class NumberInput
{
    public static bool TryParse(string? text, out decimal value)
    {
        value = 0m;

        if (string.IsNullOrWhiteSpace(text)) return false;

        var cleaned = text.Trim().Replace(" ", string.Empty);

        var lastComma = cleaned.LastIndexOf(',');
        var lastDot = cleaned.LastIndexOf('.');

        string normalized;

        if (lastComma >= 0 && lastDot >= 0)
        {
            var decimalSeparator = lastComma > lastDot ? ',' : '.';
            var groupSeparator = decimalSeparator == ',' ? '.' : ',';

            normalized = cleaned
                .Replace(groupSeparator.ToString(), string.Empty)
                .Replace(decimalSeparator, '.');
        }
        else
        {
            normalized = cleaned.Replace(',', '.');
        }

        return decimal.TryParse(
            normalized,
            NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out value);
    }
}
