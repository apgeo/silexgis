// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;

namespace SilexGis.Domain.Surveys;

/// <summary>One statement of a Therion file as the compiler puts it together.</summary>
/// <param name="Text">What it reads: the lines of the statement joined, without the backslashes between them.</param>
/// <param name="First">The place of its first line among the file's lines.</param>
/// <param name="Last">The place of its last line.</param>
/// <param name="Parts">Where in <paramref name="Text"/> what each of its lines gave begins.</param>
/// <param name="RunsOn">
/// Whether the file ends before the statement does. The compiler then goes on with it in the file that
/// reads this one, so that it ends in a line nobody who looks at this file alone can see.
/// </param>
internal sealed record TherionStatement(string Text, int First, int Last, IReadOnlyList<int> Parts, bool RunsOn);

/// <summary>
/// The statements and words of a Therion file, read by the compiler's own rules (those of its version
/// 6.3.4), for whatever has to know what the compiler will do with a file rather than what the file
/// looks like.
/// </summary>
/// <remarks>
/// <para>
/// The compiler reads lines that end in a line feed and in nothing else, and of each only what stands
/// before a NUL. Off its end come every blank, every control character and every byte outside ASCII; if
/// what is left ends in a backslash, the next line is added to it as it stands, blanks at its beginning
/// included. A comment is not looked for before that, so the backslash that counts is the last one of
/// the line, whatever comes before it. An empty line ends a statement that was to go on.
/// </para>
/// <para>
/// Every character up to the blank separates words. The first word is taken as it is, quotes included;
/// after it a word in double quotes or in square brackets is one word without them, and a <c>#</c> at
/// the beginning of a word begins a comment.
/// </para>
/// <para>
/// A character outside ASCII is in every encoding the compiler knows made of bytes outside ASCII and of
/// nothing else, so reading characters comes to the same as reading its bytes.
/// </para>
/// </remarks>
internal static class TherionStatements
{
    private const char Blank = ' ';

    /// <summary>The statements of a file given as its lines, each without its line feed; empty ones are left out.</summary>
    public static IEnumerable<TherionStatement> Read(IReadOnlyList<string> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var first = i;
            var length = LengthOf(lines[i]);
            if (length == 0)
            {
                continue;
            }

            if (lines[i][length - 1] != '\\')
            {
                yield return new TherionStatement(lines[i][..length], first, i, [0], false);
                continue;
            }

            // Added to in place: a statement may go on over as many lines as the file has.
            var text = new StringBuilder();
            var parts = new List<int>();
            var goesOn = true;
            while (true)
            {
                parts.Add(text.Length);
                goesOn = length > 0 && lines[i][length - 1] == '\\';
                text.Append(lines[i], 0, goesOn ? length - 1 : length);
                if (!goesOn || i + 1 == lines.Count)
                {
                    break;
                }

                length = LengthOf(lines[++i]);
            }

            yield return new TherionStatement(text.ToString(), first, i, parts, goesOn);
        }
    }

    /// <summary>The lines of a text as the compiler takes them apart: at line feeds, and at nothing else.</summary>
    public static string[] LinesOf(string text) => text.Split('\n');

    /// <summary>Whether the statement a line ends in goes on in the next line.</summary>
    public static bool GoesOn(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var length = LengthOf(line);
        return length > 0 && line[length - 1] == '\\';
    }

    /// <summary>The words of a statement up to its comment, its command first; none for one that is only a comment.</summary>
    public static List<string> Words(string statement) => Split(statement, out _);

    /// <summary>Where the comment of a statement begins; its length when it has none.</summary>
    public static int CommentAt(string statement)
    {
        Split(statement, out var comment);
        return comment;
    }

    private static int LengthOf(string line)
    {
        var length = line.IndexOf('\0', StringComparison.Ordinal) is var end and >= 0 ? end : line.Length;
        while (length > 0 && line[length - 1] is <= Blank or > '\u007f')
        {
            length--;
        }

        return length;
    }

    private static List<string> Split(string text, out int comment)
    {
        var words = new List<string>();
        comment = text.Length;
        var i = Past(text, 0);
        if (i == text.Length)
        {
            return words;
        }

        if (text[i] == '#')
        {
            comment = i;
            return words;
        }

        var end = EndOf(text, i);
        words.Add(text[i..end]);
        for (i = Past(text, end); i < text.Length; i = Past(text, i))
        {
            switch (text[i])
            {
                case '#':
                    comment = i;
                    return words;
                case '"':
                    words.Add(Quoted(text, ref i));
                    break;
                case '[':
                    words.Add(Bracketed(text, ref i));
                    break;
                default:
                    end = EndOf(text, i);
                    words.Add(text[i..end]);
                    i = end;
                    break;
            }
        }

        return words;
    }

    private static int Past(string text, int i)
    {
        while (i < text.Length && text[i] <= Blank)
        {
            i++;
        }

        return i;
    }

    private static int EndOf(string text, int i)
    {
        while (i < text.Length && text[i] > Blank)
        {
            i++;
        }

        return i;
    }

    /// <summary>A word in double quotes, two of them inside it standing for one; without its last quote it goes to the end.</summary>
    private static string Quoted(string text, ref int i)
    {
        var word = new StringBuilder();
        i++;
        while (i < text.Length)
        {
            if (text[i] != '"')
            {
                word.Append(text[i++]);
            }
            else if (i + 1 < text.Length && text[i + 1] == '"')
            {
                word.Append('"');
                i += 2;
            }
            else
            {
                i++;
                break;
            }
        }

        return word.ToString();
    }

    /// <summary>A word in square brackets, those inside it a part of it.</summary>
    private static string Bracketed(string text, ref int i)
    {
        var from = i + 1;
        var depth = 0;
        for (; i < text.Length; i++)
        {
            depth += text[i] switch { '[' => 1, ']' => -1, _ => 0 };
            if (depth == 0)
            {
                return text[from..i++];
            }
        }

        return text[from..];
    }
}
