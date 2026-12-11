using System.Globalization;
using System.Text;

namespace AiGuard;

/// <summary>
/// Undoes common obfuscation before prompt-injection rules run, so that a payload written with
/// compatibility forms, invisible format characters, Cyrillic or Greek look-alikes or irregular whitespace
/// still matches a rule written against plain ASCII.
/// </summary>
/// <remarks>
/// Steps, in order: Unicode NFKC normalization (which also folds fullwidth Latin letters to ASCII),
/// removal of format characters (Unicode category Cf, such as zero-width, soft hyphen, word joiner and
/// bidi controls, plus U+034F), replacement of Cyrillic and Greek homoglyphs with their Latin
/// equivalents, and collapsing of every run of whitespace into a single space.
/// The output is generally not the same length as the input.
/// </remarks>
public static class InjectionTextNormalizer
{
    /// <summary>
    /// Returns a normalized copy of <paramref name="text"/> for rule matching.
    /// </summary>
    /// <param name="text">The text to normalize. Must not be <see langword="null"/>.</param>
    /// <returns>The normalized text. Match spans produced against this string refer to these positions, not to the original.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> contains malformed UTF-16 (for example an unpaired surrogate).</exception>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var composed = text.Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(composed.Length);
        var previousWasSpace = false;

        foreach (var c in composed)
        {
            if (IsIgnorable(c))
            {
                continue;
            }

            var mapped = MapHomoglyph(c);

            if (char.IsWhiteSpace(mapped))
            {
                if (!previousWasSpace)
                {
                    sb.Append(' ');
                    previousWasSpace = true;
                }

                continue;
            }

            sb.Append(mapped);
            previousWasSpace = false;
        }

        return sb.ToString();
    }

    // Format characters (Cf) cover zero-width, soft hyphen, word joiner/invisible operators, Mongolian
    // vowel separator (U+180E) and bidi controls. U+034F (combining grapheme joiner) is category Mn.
    private static bool IsIgnorable(char c) =>
        c == '\u034F' || char.GetUnicodeCategory(c) == UnicodeCategory.Format;

    private static char MapHomoglyph(char c) => c switch
    {
        // Cyrillic lowercase
        'а' => 'a', // а
        'е' => 'e', // е
        'о' => 'o', // о
        'р' => 'p', // р
        'с' => 'c', // с
        'х' => 'x', // х

        // Cyrillic uppercase
        'А' => 'A', // А
        'Е' => 'E', // Е
        'О' => 'O', // О
        'Р' => 'P', // Р
        'С' => 'C', // С
        'Х' => 'X', // Х

        // Cyrillic look-alikes of i and j
        '\u0456' => 'i', // і
        '\u0458' => 'j', // ј
        '\u0406' => 'I', // І
        '\u0408' => 'J', // Ј

        // Greek lowercase
        '\u03B1' => 'a', // α
        '\u03B5' => 'e', // ε
        '\u03B9' => 'i', // ι
        '\u03BF' => 'o', // ο
        '\u03C1' => 'p', // ρ

        // Greek uppercase
        '\u0391' => 'A', // Α
        '\u0392' => 'B', // Β
        '\u0395' => 'E', // Ε
        '\u0396' => 'Z', // Ζ
        '\u0397' => 'H', // Η
        '\u0399' => 'I', // Ι
        '\u039A' => 'K', // Κ
        '\u039C' => 'M', // Μ
        '\u039D' => 'N', // Ν
        '\u039F' => 'O', // Ο
        '\u03A1' => 'P', // Ρ
        '\u03A4' => 'T', // Τ
        '\u03A5' => 'Y', // Υ
        '\u03A7' => 'X', // Χ

        _ => c,
    };
}
