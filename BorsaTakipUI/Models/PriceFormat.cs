namespace BorsaTakipUI.Models;

/// <summary>
/// Fiyat biçimlendirme yardımcıları.
///
/// Katalog SHIB (0,00001 $) ile Bitcoin (100.000 $) arasında çok geniş bir aralığı
/// kapsadığı için sabit 2 basamak kullanılamaz: küçük fiyatlar "0,00" görünür.
/// Basamak sayısı büyüklüğe göre seçilir.
/// </summary>
public static class PriceFormat
{
    public static string Money(decimal value)
    {
        var magnitude = value < 0 ? -value : value;

        return magnitude switch
        {
            0 => "0,00",
            >= 1m => value.ToString("N2"),
            >= 0.01m => value.ToString("N4"),
            >= 0.0001m => value.ToString("N6"),
            _ => value.ToString("N8")
        };
    }
}
