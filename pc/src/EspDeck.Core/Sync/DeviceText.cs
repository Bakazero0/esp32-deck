using System.Globalization;
using System.Text;

namespace EspDeck.Core.Sync;

/// <summary>Caractères que les polices de l'appareil savent afficher (latin de base et Latin-1, plus quelques signes).</summary>
public static class DeviceText
{
    private static readonly HashSet<char> Extras = ['–', '—', '’', '“', '”', '…', '€', '−'];

    public static bool IsSupported(char c) => c is >= ' ' and <= '~' or >= '\u00a0' and <= '\u00ff' || Extras.Contains(c);

    /// <summary>
    /// Texte affichable : une lettre inconnue perd son accent (ł → l, ő → o), les autres caractères
    /// (autres alphabets, emojis) disparaissent. Vide s'il ne reste rien.
    /// </summary>
    public static string Clean(string text)
    {
        var result = new StringBuilder(text.Length);
        // Par caractère Unicode complet : un emoji tient sur deux « char »
        foreach (var rune in text.Replace('‘', '’').Replace("œ", "oe").Replace("Œ", "OE").Replace('ł', 'l').Replace('Ł', 'L').EnumerateRunes())
        {
            if (rune.IsBmp && IsSupported((char)rune.Value))
            {
                result.Append((char)rune.Value);
                continue;
            }
            if (Rune.IsWhiteSpace(rune))
            {
                result.Append(' ');
                continue;
            }
            var bare = rune.ToString().Normalize(NormalizationForm.FormD)
                .Where(d => CharUnicodeInfo.GetUnicodeCategory(d) != UnicodeCategory.NonSpacingMark).ToArray();
            if (bare.Length > 0 && bare.All(IsSupported)) result.Append(bare);
        }
        return string.Join(' ', result.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
