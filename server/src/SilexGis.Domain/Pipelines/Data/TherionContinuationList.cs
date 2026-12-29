// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Text;

namespace SilexGis.Domain.Pipelines.Data;

/// <summary>A row of the list of continuations: what is written beside it and the station it stands at.</summary>
/// <param name="Text">What the surveyor wrote, as plain text on one line; never empty.</param>
/// <param name="ExploredM">How far it was explored without being surveyed, in metres; null when not said.</param>
/// <param name="Survey">The station's survey as the list labels it: its title, or its full name when it has none.</param>
/// <param name="Station">The station's name within its survey; empty when the list gives none.</param>
public sealed record ContinuationRow(string Text, decimal? ExploredM, string Survey, string Station);

/// <summary>The rows of a list in its order, and how many of its lines looked like a row and could not be read; or the code it was refused with.</summary>
public sealed record ContinuationListResult(IReadOnlyList<ContinuationRow> Rows, int Unreadable, string? Code)
{
    public static ContinuationListResult Refused(string code) => new([], 0, code);
}

/// <summary>How much of a list of continuations is read before it is refused.</summary>
public sealed record ContinuationListLimits
{
    public static ContinuationListLimits Default { get; } = new();

    public int MaxBytes { get; init; } = 8 * 1024 * 1024;

    public int MaxRows { get; init; } = 5_000;

    /// <summary>The longest text kept; a longer one is cut, being a note and not a key of anything.</summary>
    public int MaxTextLength { get; init; } = 500;

    /// <summary>The longest survey label or station name read; a longer one is of no survey.</summary>
    public int MaxNameLength { get; init; } = 400;
}

/// <summary>
/// Reads the HTML list of continuations Therion writes of a project: one row for each continuation
/// drawn on a map with a text, then one for each station flagged as a continuation with a comment.
/// </summary>
/// <remarks>
/// <para>
/// It is the one file Therion writes that has the text of a drawn continuation beside the station it
/// stands at. The survey export has no drawn points, and the shapes of a map have the point and not
/// its text. A drawn point has no station of its own unless the drawing names one, and Therion then
/// writes the nearest station of the drawing; so the place it gives is a station and approximate.
/// </para>
/// <para>
/// The file comes from a repository whose committers can make it anything, and Therion writes the
/// texts into it as they are, markup and all. So it is not read as a page: a row is a line that
/// starts and ends as Therion writes one, taken apart from its end, where the columns no surveyor
/// writes prose in are. Whatever is before them is the text, of which only plain characters are
/// kept. A line that starts as a row and cannot be taken apart is counted and left out; a file with
/// no table of this kind is refused.
/// </para>
/// </remarks>
public static class TherionContinuationList
{
    private const string Head = "<tr><th align=\"left\">Comment</th>";
    private const string RowStart = "<tr id=\"";
    private const string RowEnd = "</td></tr>";
    private const string CellEnd = "</td>";
    private const string LeftCell = "<td align=\"left\">";
    private const string RightCell = "<td align=\"right\">";

    public static ContinuationListResult Parse(Stream file, ContinuationListLimits limits, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(limits);
        var bytes = new byte[81920];
        using var held = new MemoryStream();
        int read;
        while ((read = file.Read(bytes, 0, bytes.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (held.Length + read > limits.MaxBytes)
            {
                return ContinuationListResult.Refused(DataOutCodes.Data.DrawnTooLarge);
            }

            held.Write(bytes, 0, read);
        }

        held.Position = 0;
        using var lines = new StreamReader(held, Encoding.UTF8);
        var rows = new List<ContinuationRow>();
        var unreadable = 0;
        var table = false;
        while (lines.ReadLine() is { } line)
        {
            ct.ThrowIfCancellationRequested();
            if (!table)
            {
                table = line.StartsWith(Head, StringComparison.Ordinal);
                continue;
            }

            if (!line.StartsWith(RowStart, StringComparison.Ordinal))
            {
                continue;
            }

            if (Row(line, limits, out var row))
            {
                // A row with no text says only that a station is flagged, which the model says itself.
                if (row is not null)
                {
                    rows.Add(row);
                }
            }
            else
            {
                unreadable++;
            }

            if (rows.Count > limits.MaxRows)
            {
                return ContinuationListResult.Refused(DataOutCodes.Data.DrawnTooLarge);
            }
        }

        return table ? new ContinuationListResult(rows, unreadable, null) : ContinuationListResult.Refused(DataOutCodes.Data.DrawnUnreadable);
    }

    /// <summary>Takes one line apart from its end. False when it is no row; true with no row when it has no text.</summary>
    private static bool Row(string line, ContinuationListLimits limits, out ContinuationRow? row)
    {
        row = null;
        var rest = line.AsSpan().TrimEnd();
        if (!rest.EndsWith(RowEnd, StringComparison.Ordinal))
        {
            return false;
        }

        rest = rest[..^RowEnd.Length];
        if (!Cell(ref rest, RightCell, last: true, out var station)
            || !Cell(ref rest, LeftCell, last: false, out var survey)
            || !Cell(ref rest, RightCell, last: false, out var explored)
            || !rest.EndsWith(CellEnd, StringComparison.Ordinal))
        {
            return false;
        }

        rest = rest[..^CellEnd.Length];
        var start = rest.IndexOf(LeftCell, StringComparison.Ordinal);
        var name = Plain(station, limits.MaxNameLength + 1);
        var label = Plain(survey, limits.MaxNameLength + 1);
        var length = Plain(explored, limits.MaxNameLength);
        decimal metres = 0;
        if (start < 0 || name.Length > limits.MaxNameLength || label.Length > limits.MaxNameLength
            || (length.Length > 0
                && (!decimal.TryParse(length, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out metres) || metres >= 1_000_000m)))
        {
            return false;
        }

        var text = Plain(rest[(start + LeftCell.Length)..], limits.MaxTextLength);
        if (text.Length > 0)
        {
            row = new ContinuationRow(text, length.Length > 0 ? metres : null, label, name);
        }

        return true;
    }

    /// <summary>The last cell of what is left of a row, taken off it.</summary>
    private static bool Cell(ref ReadOnlySpan<char> rest, string opening, bool last, out ReadOnlySpan<char> value)
    {
        value = default;
        if (!last)
        {
            if (!rest.EndsWith(CellEnd, StringComparison.Ordinal))
            {
                return false;
            }

            rest = rest[..^CellEnd.Length];
        }

        var at = rest.LastIndexOf(opening, StringComparison.Ordinal);
        if (at < 0)
        {
            return false;
        }

        value = rest[(at + opening.Length)..];
        rest = rest[..at];
        return true;
    }

    /// <summary>
    /// What a reader of the page would see, on one line: markup dropped, entities read once, control
    /// and formatting characters and runs of white space made one space, cut at <paramref name="most"/>
    /// characters.
    /// </summary>
    private static string Plain(ReadOnlySpan<char> html, int most)
    {
        var shown = new StringBuilder(Math.Min(html.Length, 1024));
        var lastClose = html.LastIndexOf('>');
        for (var i = 0; i < html.Length; i++)
        {
            // A "<" that opens no tag is a sign somebody wrote.
            if (html[i] == '<' && i < lastClose && (char.IsAsciiLetter(html[i + 1]) || html[i + 1] is '/' or '!'))
            {
                var close = html[i..].IndexOf('>');
                shown.Append(' ');
                i += close;
                continue;
            }

            shown.Append(html[i]);
        }

        var text = new StringBuilder();
        foreach (var rune in WebUtility.HtmlDecode(shown.ToString()).EnumerateRunes())
        {
            var space = Rune.IsWhiteSpace(rune) || Rune.IsControl(rune)
                || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned
                || rune == Rune.ReplacementChar;
            if (space)
            {
                if (text.Length > 0 && text[^1] != ' ')
                {
                    text.Append(' ');
                }
            }
            else if (text.Length + rune.Utf16SequenceLength > most)
            {
                break;
            }
            else
            {
                text.Append(rune.ToString());
            }
        }

        return text.ToString().TrimEnd();
    }
}
