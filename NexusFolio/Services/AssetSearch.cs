using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NexusFolio.Services;

/// <summary>
/// Search over the asset catalog. Both the filter on the Markets screen and the
/// picker in the add-transaction dialog use this, so search behaves the same
/// everywhere.
/// </summary>
public static class AssetSearch
{
    /// <summary>
    /// Builds an accent-insensitive search key: diacritics are flattened and the
    /// dotted/dotless I pair (I/İ/ı/i) collapses to a single letter.
    ///
    /// This is not about the interface language — it is about keyboard input.
    /// Many catalog entries are Turkish companies whose real names carry
    /// diacritics, and people type them without: "sisecam" has to find "Şişecam",
    /// "altin" has to find "Altın", "isbank" has to find "İş Bankası". Drop this
    /// and those searches return nothing.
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

    /// <summary>Does the normalized text contain the search term?</summary>
    public static bool Matches(string haystack, string normalizedNeedle) =>
        normalizedNeedle.Length == 0 || Normalize(haystack).Contains(normalizedNeedle, StringComparison.Ordinal);

    /// <summary>
    /// Searches the catalog and orders by relevance:
    /// 0 = symbol starts with the term, 1 = name starts with it, 2 = matches anywhere.
    /// An empty search preserves catalog order (browse mode).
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
