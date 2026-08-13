using System.Globalization;

namespace BorsaTakipUI.Models;

/// <summary>
/// Kullanıcının yazdığı sayıyı okur.
///
/// Türkçe klavyede ondalık ayırıcı virgüldür, ama borsa siteleri ve kripto
/// borsaları nokta kullanır ("0.0025 BTC"). Kullanıcı oradan kopyalayıp
/// yapıştırdığında da doğru okunmalı — <c>decimal.Parse</c> tek başına bunu
/// yapamaz: tr-TR kültüründe "0.0025" binlik ayırıcı sayılıp 25 olur.
///
/// Kural:
///  • İki ayırıcı da varsa sağdaki ondalıktır. "1.234,56" ve "1,234.56" → 1234,56
///  • Tek ayırıcı varsa ondalık kabul edilir. "0.0025" → 0,0025  ("1.234" → 1,234)
///
/// İkinci kural bilinçli bir tercih: bu uygulamada küsuratlı miktar (0,0025 BTC)
/// binlik ayırıcıdan çok daha sık yazılır. Belirsizliği gidermek için arayüz,
/// okunan değeri kullanıcıya geri gösterir.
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
