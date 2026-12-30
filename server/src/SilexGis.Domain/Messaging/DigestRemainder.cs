// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;

namespace SilexGis.Domain.Messaging;

/// <summary>
/// The last line of a daily summary that holds more than it lists: how many more there are, and
/// where they can be read.
/// </summary>
/// <remarks>
/// Part of the list rather than a placeholder of the summary's wording, so an installation that
/// rewrote that wording says it as well. Its own text in each language because the count decides
/// the words around it: Romanian has a form for one, a form up to nineteen, and one with
/// <c>de</c> from twenty on, taken again from the last two digits.
/// </remarks>
public static class DigestRemainder
{
    public static string Line(string? locale, int more, string url)
    {
        var count = more.ToString(CultureInfo.InvariantCulture);
        return MessageTemplateCatalog.Normalise(locale) switch
        {
            "ro" => $"{RomanianCount(more, count)} — le găsești pe toate la {url}",
            _ => $"and {count} more — read them all at {url}",
        };
    }

    private static string RomanianCount(int more, string count) =>
        more == 1 ? "și încă o noutate"
        : more % 100 is >= 1 and <= 19 ? $"și încă {count} noutăți"
        : $"și încă {count} de noutăți";
}
