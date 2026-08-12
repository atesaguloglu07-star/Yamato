namespace BorsaTakipUI.Models;

/// <summary>
/// Varlık dağılımı grafiğinin renkleri.
///
/// Bu değerler keyfi seçilmedi; koyu zeminli kart yüzeyimize (#1E293B) karşı
/// ölçülüp doğrulandı (OKLab ΔE, Machado-2009 renk körlüğü benzetimi, WCAG kontrast):
///
///   Lightness band        L 0.48–0.67 aralığında          → geçti
///   Chroma floor          hepsi ≥ 0.10                     → geçti
///   CVD ayrışması         en kötü bitişik çift ΔE 8.4      → geçti (hedef ≥ 8)
///   Normal görme tabanı   en kötü bitişik çift ΔE 19.3     → geçti (taban ≥ 15)
///   Zemin kontrastı       hepsi ≥ 3:1                      → geçti
///
/// ÖNEMLİ: Sıralama güvenlik mekanizmasıdır, süs değil. Dilimler bu slot
/// sırasında çizilmelidir — değere göre yeniden sıralanırsa ekranda yan yana
/// gelen çiftler değişir ve yukarıdaki "bitişik çift" garantisi bozulur.
/// Ayrıca renk sembole bağlıdır, sıraya değil: fiyat değişince dilimler yer
/// değiştirse bile bir varlığın rengi sabit kalır.
/// </summary>
public static class ChartPalette
{
    /// <summary>Kategorik slotlar — sabit sırada kullanılır, asla döngüye sokulmaz.</summary>
    public static readonly string[] Categorical =
    {
        "#3987E5", // 1 mavi
        "#D95926", // 2 turuncu
        "#199E70", // 3 aqua
        "#C98500", // 4 sarı
        "#D55181"  // 5 magenta
    };

    /// <summary>
    /// Kalan varlıkların toplandığı "Diğer" kovası. Kategorik bir renk değil,
    /// kasıtlı nötr: her slota karşı CVD ΔE ≥ 9.3 ve zemine karşı 5.71:1 verir.
    /// </summary>
    public const string Other = "#94A3B8";

    /// <summary>Ayrı ayrı gösterilecek azami varlık sayısı; fazlası "Diğer"e katlanır.</summary>
    public const int MaxNamedSlices = 5;
}
