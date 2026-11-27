using System.Globalization;
using System.Text;

namespace Jellyfin.Plugin.JellySuggest.Search;

/// <summary>
/// Turns titles and queries into comparable lowercase words: accents removed
/// ("Mátrix" → "matrix"), apostrophes dropped ("Ocean's" → "oceans"), everything
/// else that isn't a letter, digit or vowel sign becomes a word break.
/// </summary>
public static class TextNormalizer
{
    public static string[] Tokenize(string? text)
    {
        var norm = Normalize(text);
        return norm.Length == 0 ? Array.Empty<string>() : norm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string decomposed;
        try
        {
            decomposed = text.Normalize(NormalizationForm.FormD);
        }
        catch (ArgumentException)
        {
            // A lone half of an emoji (e.g. a query cut mid-character): drop those and retry.
            var clean = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    clean.Append(text[i]).Append(text[++i]);
                }
                else if (!char.IsSurrogate(text[i]))
                {
                    clean.Append(text[i]);
                }
            }

            decomposed = clean.ToString().Normalize(NormalizationForm.FormD);
        }

        var sb = new StringBuilder(decomposed.Length);
        var lastSpace = true;
        foreach (var raw in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(raw);
            if (cat == UnicodeCategory.NonSpacingMark)
            {
                continue; // accent marks
            }

            if (raw is '\'' or '’' or '`' or '´')
            {
                continue; // keep "ocean's" as one word
            }

            var c = char.ToLowerInvariant(raw);
            switch (c)
            {
                case 'ß': sb.Append("ss"); lastSpace = false; continue;
                case 'æ': sb.Append("ae"); lastSpace = false; continue;
                case 'œ': sb.Append("oe"); lastSpace = false; continue;
                case 'ø': c = 'o'; break;
                case 'đ': c = 'd'; break;
                case 'ł': c = 'l'; break;
                case 'ı': c = 'i'; break;
            }

            if (char.IsLetterOrDigit(c) || cat == UnicodeCategory.SpacingCombiningMark)
            {
                sb.Append(c);
                lastSpace = false;
            }
            else if (!lastSpace)
            {
                sb.Append(' ');
                lastSpace = true;
            }
        }

        // Put back together what decomposing split apart and isn't an accent (Korean syllables).
        return sb.ToString().Trim().Normalize(NormalizationForm.FormC);
    }
}
