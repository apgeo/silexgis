// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Features;

/// <summary>
/// The one reading of a cave's discovery date as a year.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Cave.DiscoveryDate"/> is free text, because what is known about an old discovery is
/// often a year, a season or "the seventies". A chart needs a number, so the year is read off the
/// text here and kept beside it; the text stays the record.
/// </para>
/// <para>
/// <b>It answers only where the text names one year outright.</b> The text must hold exactly one
/// year of four digits, and everything else in it must be a word this reader knows to be part of a
/// date: a day, a month (as a number, a name or a Roman numeral), a season, "in" or "year". A decade, a
/// span of years, "about 1960", "before 1950" or a question mark are all somebody saying the year
/// is not known, and any other word may be saying so too. Each is unknown rather than guessed at,
/// because a guessed year is a bar on a chart that looks the same as a recorded one.
/// </para>
/// </remarks>
public static class DiscoveryYear
{
    /// <summary>
    /// The earliest year read. Four digits below it are far likelier a length or a register number
    /// typed into the wrong field than a date of discovery.
    /// </summary>
    public const int Earliest = 1000;

    /// <summary>
    /// The latest year read. Whether a year still lies ahead is for whoever draws it: this reading
    /// is stored, so it may not depend on the day it was made.
    /// </summary>
    public const int Latest = 2199;

    // English and Romanian, without their accents: the text is folded before it is compared.
    private static readonly HashSet<string> Words = new(StringComparer.Ordinal)
    {
        "january", "february", "march", "april", "may", "june", "july", "august", "september",
        "october", "november", "december",
        "jan", "feb", "mar", "apr", "jun", "jul", "aug", "sep", "sept", "oct", "nov", "dec",
        "ianuarie", "februarie", "martie", "aprilie", "mai", "iunie", "iulie", "septembrie",
        "octombrie", "noiembrie", "decembrie", "ian", "iun", "iul", "noi",
        "spring", "summer", "autumn", "winter",
        "primavara", "vara", "toamna", "iarna",
        "i", "ii", "iii", "iv", "v", "vi", "vii", "viii", "ix", "x", "xi", "xii",
        "in", "year", "anul", "luna", "the", "of",
    };

    /// <summary>The year the text names, or null where it names none, several, or only roughly one.</summary>
    public static int? Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var folded = Fold(text);
        if (folded[0] == '-' || folded[^1] == '-')
        {
            // "1978-" is since then and "-1978" is until then: a span with one end missing.
            return null;
        }

        int? year = null;
        var token = new StringBuilder();
        foreach (var c in folded.Append(' '))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                // "1970s" and "12th" are one word each, and neither is a number.
                token.Append(c);
                continue;
            }

            // What stands between the parts of a date. A question mark, a tilde, a bracket or an
            // apostrophe is something else being said about it.
            if (c is not (' ' or '.' or ',' or '/' or '-'))
            {
                return null;
            }

            if (token.Length > 0 && !Accept(token.ToString(), ref year))
            {
                return null;
            }

            token.Clear();
        }

        return year;
    }

    private static bool Accept(string token, ref int? year)
    {
        if (!token.All(char.IsAsciiDigit))
        {
            return Words.Contains(token);
        }

        if (token.Length <= 2)
        {
            // A day or a month. The span "1978-80" is caught by the same rule: 80 is neither.
            return int.Parse(token, CultureInfo.InvariantCulture) is >= 1 and <= 31;
        }

        if (token.Length != 4 || year is not null)
        {
            return false;
        }

        var value = int.Parse(token, CultureInfo.InvariantCulture);
        if (value is < Earliest or > Latest)
        {
            return false;
        }

        year = value;
        return true;
    }

    /// <summary>Lower case, accents dropped, every kind of white space an ordinary space.</summary>
    private static string Fold(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (var c in text.Trim().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            folded.Append(char.IsWhiteSpace(c) ? ' ' : char.ToLowerInvariant(c));
        }

        return folded.ToString();
    }
}
