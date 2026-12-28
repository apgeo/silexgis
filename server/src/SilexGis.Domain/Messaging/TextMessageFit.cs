// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;

namespace SilexGis.Domain.Messaging;

/// <summary>
/// Shortens the one value of a text message that may give way, so that the message as a whole
/// stays within the parts the installation means to pay for.
/// </summary>
/// <remarks>
/// <para>
/// Judged on the whole rendered message rather than on the value: which alphabet a message is
/// carried in is decided by every character in it, so how much of a title fits depends on the
/// wording, the language and the link around it, and on whether the title itself brings in the one
/// letter that halves the room.
/// </para>
/// <para>
/// The cut falls between characters as a reader counts them, so a letter is never parted from its
/// combining mark nor a pair of code units broken. What marks it is an ellipsis where the message
/// is carried wide anyway, and three full stops where it is not: the ellipsis is outside the
/// narrow alphabet, and would itself turn a message that fits into one that costs double.
/// </para>
/// </remarks>
public static class TextMessageFit
{
    /// <summary>The most parts a message with a value that may be shortened is sent in.</summary>
    public const int MaxSegments = 3;

    /// <summary>
    /// The fewest characters of the value that are kept. A message whose fixed text alone fills
    /// the parts — an installation at a very long address, a wording an operator made longer — goes
    /// out dearer rather than without saying what it is about.
    /// </summary>
    public const int LeastKept = 20;

    private const string Ellipsis = "…";
    private const string NarrowEllipsis = "...";

    /// <summary>
    /// The value to render with: <paramref name="value"/> itself where the message fits, or the
    /// longest beginning of it that does.
    /// </summary>
    /// <param name="value">The value as it was recorded.</param>
    /// <param name="render">The whole message, given what to put in the value's place.</param>
    public static string Shorten(string value, Func<string, string> render)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(render);

        if (Fits(render(value)))
        {
            return value;
        }

        // Where each character a reader would count begins; cutting at one leaves those before it.
        var starts = StringInfo.ParseCombiningCharacters(value);
        var shortest = value;
        for (var kept = starts.Length - 1; kept >= Math.Min(LeastKept, starts.Length - 1) && kept > 0; kept--)
        {
            var head = value[..starts[kept]].TrimEnd();

            // Asked of the message with the head alone in it: only what is left decides which of
            // the two marks costs nothing extra.
            shortest = head + (TextMessageSegments.IsNarrow(render(head)) ? NarrowEllipsis : Ellipsis);
            if (Fits(render(shortest)))
            {
                return shortest;
            }
        }

        return shortest;
    }

    private static bool Fits(string message) => TextMessageSegments.Count(message) <= MaxSegments;
}
