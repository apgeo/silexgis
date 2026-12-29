// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Immutable;
using Therion.Syntax;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// How deep the parsers of Therion's files would go into one text, worked out without going there.
/// </summary>
/// <remarks>
/// <para>
/// The survey parser calls itself for every block opened inside another and has no limit of its own.
/// A stack that runs out ends the whole process, and nothing can catch it: a file of a hundred
/// thousand lines that each open a survey would take the application down. So the depth is counted
/// first, over the tokenizer's words, which are read in a loop.
/// </para>
/// <para>
/// What opens and closes a block is copied from the parser word for word, its oddities with it: a
/// closing word that closes nothing open closes nothing; one that closes an outer block closes
/// everything inside it; the body of a map, a layout, a surface, a scan and a comment is passed
/// over whole, so an <c>endsurvey</c> written there does not close a survey. Taking one of those for
/// a real closing word would count too little, and too little is the one mistake that matters.
/// </para>
/// </remarks>
internal static class JoinBlockDepth
{
    private static readonly HashSet<string> Terminators = new(StringComparer.OrdinalIgnoreCase)
    {
        "endsurvey", "endcentreline", "endcenterline", "endgroup", "endmap", "endsurface",
        "endscan", "endlayout", "endgrade", "endcomment", "endscrap", "endline", "endarea",
        "endlookup", "endcode", "endsource",
    };

    /// <summary>One line's first word, and where it begins.</summary>
    /// <param name="Words">How many words the line has, for the forms that are blocks only when they stand alone.</param>
    internal readonly record struct Head(string Keyword, int Offset, int Words);

    /// <summary>The first word of every line that has one, a line running on over a <c>\</c> at its end.</summary>
    public static List<Head> Heads(ImmutableArray<TherionToken> tokens)
    {
        var heads = new List<Head>();
        string? keyword = null;
        var offset = 0;
        var words = 0;
        foreach (var token in tokens)
        {
            switch (token.Kind)
            {
                case TherionTokenKind.Whitespace:
                case TherionTokenKind.LineContinuation:
                case TherionTokenKind.LineComment:
                    break;
                case TherionTokenKind.NewLine:
                    Flush();
                    break;
                default:
                    if (keyword is null)
                    {
                        keyword = token.Text;
                        offset = token.Span.StartOffset;
                    }

                    words++;
                    break;
            }
        }

        Flush();
        return heads;

        void Flush()
        {
            if (keyword is not null)
            {
                heads.Add(new Head(keyword, offset, words));
            }

            keyword = null;
            words = 0;
        }
    }

    /// <summary>The most blocks open at once as the survey parser reads the lines.</summary>
    public static int OfSurvey(IReadOnlyList<Head> lines)
    {
        var open = new List<string>();
        var deepest = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var word = lines[i].Keyword;
            if (open.Count > 0 && Terminators.Contains(word))
            {
                var closes = open.FindLastIndex(o => string.Equals(o, OneSpelling(word), StringComparison.OrdinalIgnoreCase));
                if (closes >= 0)
                {
                    open.RemoveRange(closes, open.Count - closes);
                }

                continue;
            }

            switch (word.ToLowerInvariant())
            {
                case "survey":
                    open.Add("endsurvey");
                    break;
                case "centreline" or "centerline":
                    open.Add("endcentreline");
                    break;
                case "group":
                    open.Add("endgroup");
                    break;
                case "surface":
                    i = Past(lines, i, "endsurface", toEnd: true);
                    break;
                case "scan":
                    i = Past(lines, i, "endscan", toEnd: true);
                    break;
                case "map":
                    i = Past(lines, i, "endmap", toEnd: true);
                    break;
                case "layout":
                    i = Past(lines, i, "endlayout", toEnd: true);
                    break;
                case "comment":
                    i = Past(lines, i, "endcomment", toEnd: false);
                    break;
                case "grade":
                    i = PastGrade(lines, i);
                    break;
            }

            deepest = Math.Max(deepest, open.Count);
        }

        return deepest;
    }

    /// <summary>
    /// How many characters the parsers would pass over looking for the end of blocks: each opening
    /// word's distance to its closing word, or to the end of the text when it has none. A text of
    /// opening words with no closing word is looked through once for each of them.
    /// </summary>
    public static long Looking(IReadOnlyList<Head> lines, int length)
    {
        var next = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var nextTerminator = length;
        long sum = 0;
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var (word, offset, words) = lines[i];
            if (Terminators.Contains(word))
            {
                next[word] = offset;
                nextTerminator = offset;
                continue;
            }

            var end = word.ToLowerInvariant() switch
            {
                "surface" or "scan" or "map" or "layout" or "comment" or "lookup" or "code" => next.GetValueOrDefault("end" + word.ToLowerInvariant(), length),
                "source" when words == 1 => next.GetValueOrDefault("endsource", length),
                "grade" => nextTerminator,
                _ => offset,
            };
            sum += end - offset;
        }

        return sum;
    }

    private static int Past(IReadOnlyList<Head> lines, int from, string terminator, bool toEnd)
    {
        for (var i = from + 1; i < lines.Count; i++)
        {
            if (lines[i].Keyword.Equals(terminator, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return toEnd ? lines.Count : from;
    }

    /// <summary>A grade is a block only when the next closing word of any kind is its own.</summary>
    private static int PastGrade(IReadOnlyList<Head> lines, int from)
    {
        for (var i = from + 1; i < lines.Count; i++)
        {
            if (Terminators.Contains(lines[i].Keyword))
            {
                return lines[i].Keyword.Equals("endgrade", StringComparison.OrdinalIgnoreCase) ? i : from;
            }
        }

        return from;
    }

    private static string OneSpelling(string word) => word.Replace("centerline", "centreline", StringComparison.OrdinalIgnoreCase);
}
