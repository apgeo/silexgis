// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;

namespace SilexGis.Domain.Trips;

/// <summary>
/// What a write-up the application generated for a trip is called, and how it is told apart from
/// one a club wrote and uploaded by hand.
/// </summary>
/// <remarks>
/// <para>
/// The name is read by people: it says what the file is in the reader's language, which trip it
/// is (its title) and when the trip was (its date) — <c>Trip report - Pestera X - 2026-11-26 -
/// 01a10f36.docx</c>, or <c>Raport de tură - …</c> in Romanian. The Romanian word was once
/// <c>Raportul turei</c>; a copy filed under it still ends in the mark, so it is still recognised.
/// </para>
/// <para>
/// The name is also the only mark the generated document carries — it is filed through the same
/// ingest as any upload, so no column says where it came from — and two things hang on it.
/// Regenerating a write-up replaces the earlier generated one in the report slot and nothing else
/// there, so a club's own report is never swept out by somebody pressing the button. And deleting
/// the trip takes the generated one with it, because it is a derivative of the trip and means
/// nothing once the trip is gone, while a hand-written report in the same slot is library
/// material and stays. The title, the date and the language can all change between one
/// generation and the next, so none of them can be the mark: the mark is the leading characters
/// of the trip's identifier, last before the extension, which never change. A file named the way
/// earlier versions named a generated write-up (<c>trip-report-01a10f36-20261006.docx</c>) is
/// recognised too, so a write-up filed before the name changed is still replaced and still goes
/// with its trip.
/// </para>
/// </remarks>
public static class TripReportNaming
{
    /// <summary>How long the title part of a name may run, so the whole name stays well inside what every system takes.</summary>
    public const int MaxTitleLength = 80;

    private const string Separator = " - ";

    /// <summary>
    /// The file name of a generated write-up: what it is in <paramref name="language"/>, the trip's
    /// title, the trip's date, and the trip's mark.
    /// </summary>
    /// <param name="language">The reader's language; Romanian for <c>ro</c>, English for anything else.</param>
    /// <param name="extension">The file's extension without its dot, e.g. <c>docx</c>.</param>
    public static string FileName(Guid tripId, string? title, DateOnly tripDate, string? language, string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);

        var parts = new List<string>(4) { Word(language) };
        if (SafeTitle(title) is { Length: > 0 } safe)
        {
            parts.Add(safe);
        }

        parts.Add(tripDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        parts.Add(Mark(tripId));
        return $"{string.Join(Separator, parts)}.{extension}";
    }

    /// <summary>
    /// Whether <paramref name="fileName"/> is a write-up the application generated for this trip —
    /// named either way it has been named — rather than a report somebody filed by hand.
    /// </summary>
    public static bool IsGenerated(Guid tripId, string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        if (fileName.StartsWith(LegacyPrefix(tripId), StringComparison.Ordinal))
        {
            return true;
        }

        var dot = fileName.LastIndexOf('.');
        var stem = dot < 0 ? fileName : fileName[..dot];
        return stem.EndsWith(Separator + Mark(tripId), StringComparison.Ordinal);
    }

    private static string Word(string? language) =>
        string.Equals(language, "ro", StringComparison.OrdinalIgnoreCase) ? "Raport de tură" : "Trip report";

    private static string Mark(Guid tripId) => tripId.ToString("N")[..8];

    /// <summary>How earlier versions named a generated write-up: still recognised, never written.</summary>
    private static string LegacyPrefix(Guid tripId) => $"trip-report-{Mark(tripId)}-";

    /// <summary>
    /// The title as it can stand in a file name on every system: the characters one or another
    /// system refuses in a name become a space, runs of spaces become one, and the name neither
    /// starts with a dot (a hidden file on some systems) nor ends in a dot or a space (which
    /// Windows drops). A long title is cut at a word where one is near.
    /// </summary>
    private static string SafeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var cleaned = new StringBuilder(title.Length);
        var lastWasSpace = false;
        foreach (var c in title.Normalize(NormalizationForm.FormC))
        {
            var refused = char.IsControl(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|';
            if (refused || char.IsWhiteSpace(c))
            {
                if (!lastWasSpace && cleaned.Length > 0)
                {
                    cleaned.Append(' ');
                }

                lastWasSpace = true;
                continue;
            }

            cleaned.Append(c);
            lastWasSpace = false;
        }

        var safe = cleaned.ToString();
        if (safe.Length > MaxTitleLength)
        {
            var cut = safe.LastIndexOf(' ', MaxTitleLength);
            safe = cut > MaxTitleLength / 2 ? safe[..cut] : safe[..MaxTitleLength];
            if (char.IsHighSurrogate(safe[^1]))
            {
                safe = safe[..^1];
            }
        }

        return safe.Trim().Trim('.').Trim();
    }
}
