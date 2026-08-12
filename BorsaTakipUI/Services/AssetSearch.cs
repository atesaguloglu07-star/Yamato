using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BorsaTakipUI.Services;

/// <summary>
/// Varlık kataloğunda arama. Hem Piyasalar ekranındaki filtre hem de işlem ekleme
/// penceresindeki seçici bunu kullanır, böylece arama davranışı her yerde aynıdır.
/// </summary>
public static class AssetSearch
{
    /// <summary>
    /// Türkçe'ye duyarlı arama anahtarı üretir: aksanlı harfler sadeleştirilir ve
    /// I/İ/ı/i tek harfe indirgenir. Böylece "sisecam" → "Şişecam",
    /// "altin" → "Altın", "isbank" → "İş Bankası" eşleşir.
    /// </summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var builder = new StringBuilder(value.Length);
        foreach (var character in value.Trim())
        {
            builder.Append(character switch
            {
                'İ' or 'I' or 'ı' or 'i' => 'i',
                'Ş' or 'ş' => 's',
                'Ğ' or 'ğ' => 'g',
                'Ü' or 'ü' => 'u',
                'Ö' or 'ö' => 'o',
                'Ç' or 'ç' => 'c',
                _ => char.ToLowerInvariant(character)
            });
        }

        return builder.ToString();
    }

    /// <summary>Normalize edilmiş metin aramayı içeriyor mu?</summary>
    public static bool Matches(string haystack, string normalizedNeedle) =>
        normalizedNeedle.Length == 0 || Normalize(haystack).Contains(normalizedNeedle, StringComparison.Ordinal);

    /// <summary>
    /// Katalogda arar ve alaka sırasına dizer:
    /// 0 = sembol aramayla başlıyor, 1 = isim aramayla başlıyor, 2 = herhangi bir yerde geçiyor.
    /// Arama boşsa katalog sırası korunur (gezinme modu).
    /// </summary>
    public static List<AssetDefinition> Find(IEnumerable<AssetDefinition> source, string? query, int limit)
    {
        var needle = Normalize(query);

        if (needle.Length == 0) return source.Take(limit).ToList();

        return source
            .Select(definition => (definition, rank: RankOf(definition, needle)))
            .Where(x => x.rank >= 0)
            .OrderBy(x => x.rank)
            .ThenBy(x => x.definition.Symbol, StringComparer.Ordinal)
            .Take(limit)
            .Select(x => x.definition)
            .ToList();
    }

    private static int RankOf(AssetDefinition definition, string needle)
    {
        if (Normalize(definition.Symbol).StartsWith(needle, StringComparison.Ordinal)) return 0;
        if (Normalize(definition.Name).StartsWith(needle, StringComparison.Ordinal)) return 1;

        var haystack = Normalize($"{definition.Symbol} {definition.Name} {definition.Category}");
        return haystack.Contains(needle, StringComparison.Ordinal) ? 2 : -1;
    }
}
