// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SilexGis.Domain.Surveys;

/// <summary>
/// The survey file as it is compiled — a copy of what a field device uploaded, never the archived
/// file itself — and what the copy had to be changed in to compile what was sent.
/// </summary>
/// <param name="Text">The text to compile.</param>
/// <param name="SketchesDrawn">The uploaded sketches the copy now reads and draws, in the order the survey names them.</param>
/// <param name="FixUncommented">Whether the survey's own fixed station, written as a comment, was made live.</param>
public sealed record TherionCompileText(string Text, IReadOnlyList<string> SketchesDrawn, bool FixUncommented);

/// <summary>
/// A line of an uploaded Therion file that would make the compiler read a file other than the
/// upload's own. Names the uploaded file, the line and the command, never the path it gave: the
/// path is the uploader's text, and a crafted one is exactly what a status message must not repeat.
/// </summary>
/// <param name="Picture">The uploaded file that is named as a picture and has a name no picture may have; null for any other reason.</param>
public sealed record TherionUnsafeReference(string File, int Line, string Command, string? Picture = null);

/// <summary>
/// The rules for turning an uploaded Therion survey into the copy the compiler reads.
/// </summary>
/// <remarks>
/// <para>
/// TopoDroid writes a survey's sketches and its fixed station as comments unless its user ticked
/// an export option: <c># input "&lt;survey&gt;-1p.th2"</c>, a commented <c>map … -projection …</c>
/// block per sketch, and <c># fix &lt;station&gt; &lt;long&gt; &lt;lat&gt; &lt;alt&gt;</c> under a live
/// <c>cs</c>. Compiled as written, such a survey has no drawings and no position even when the
/// sketches came with it. So the copy makes live exactly those lines — an <c>input</c> of a sketch
/// that was uploaded, a <c>map</c> block every scrap of which comes from a sketch that is now read,
/// and the first commented <c>fix</c> when a coordinate system is live and no live <c>fix</c>
/// exists (a second fix would bend the survey into a loop Therion compiles without complaint).
/// Nothing else written as a comment is touched.
/// </para>
/// <para>
/// The compiler opens any path a survey names and quotes what it read into its log, so before it
/// runs every live line that reads another file has to name one of the upload's own files by its
/// bare name. A sandbox stands behind this; this is the line in front of it.
/// </para>
/// <para>
/// A picture's name goes further than the compiler: it is written into the command line of the program
/// that measures the picture, and into the typesetter's own text, without anything in it being marked
/// as a name. It is the only name of an uploaded file that leaves the compiler, so of a picture the
/// name is held to letters, digits and a few harmless signs, while a survey or a drawing may be called
/// whatever its owner likes.
/// </para>
/// <para>
/// The Romanian letters with a comma below are printed by the compiler's default fonts as plain
/// letters, so the copy uses the cedilla forms, which those fonts do carry.
/// </para>
/// </remarks>
public static class TherionCompileCopy
{
    /// <summary>
    /// The commands with which a Therion file reads another file: the five that read survey data,
    /// and a surface's <c>bitmap</c>, which opens an image to texture the surface with and carries
    /// it into the compiled model.
    /// </summary>
    public static readonly IReadOnlyList<string> ReadingCommands = ["input", "source", "import", "load", "include", BitmapCommand];

    /// <summary>The endings of the pictures the compiler draws, lower-case.</summary>
    private static readonly HashSet<string> PictureEndings =
        new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".tif", ".tiff", ".bmp", ".pbm", ".pgm", ".ppm", ".pnm" };

    private const string BitmapCommand = "bitmap";

    private const string SketchOption = "-sketch";

    /// <summary>
    /// The command that opens a block of typesetting code (TeX or MetaPost) in a layout. That code
    /// runs in the compiler's typesetters, which can open any file by name, and no check of a name
    /// can follow it there; the server writes the layout a compile uses itself, so an uploaded
    /// file has no need of one.
    /// </summary>
    public const string CodeCommand = "code";

    /// <summary>
    /// What stands for the command of a file that ends before its last statement does: the backslash it
    /// ends in. The compiler takes the line that follows in the file reading this one for the rest of
    /// the statement, so no look at either file alone shows what is read.
    /// </summary>
    public const string UnfinishedLine = "\\";

    // A line is as long as its writer made it, and one of a few megabytes took a search that goes
    // back and tries again a time that grows with the square of its length or worse. These expressions
    // are matched without ever going back, in one pass over the line.
    private const RegexOptions OnePass = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    private static readonly Regex CommentedInput = new(
        @"^(?<indent>\s*)#\s*(?<command>input\s+(?:""(?<quoted>[^""]+)""|(?<bare>\S+)))\s*$", OnePass);

    private static readonly Regex CommentedMapStart = new(
        @"^(?<indent>\s*)#\s*(?<command>map\s+\S+.*-projection\s+\S+.*)$", OnePass);

    private static readonly Regex CommentedMapEnd = new(@"^(?<indent>\s*)#\s*(?<command>endmap)\s*$", OnePass);

    private static readonly Regex CommentedMember = new(@"^(?<indent>\s*)#\s*(?<member>\S+)\s*$", OnePass);

    // A station and whatever begins like a number, in quotes or brackets or without, or a line that goes
    // on before it came to one.
    private static readonly Regex AnyCommentedFix = new(
        @"^[#\s]*fix(\s*\\|\s+\S+\s*\\|\s+\S+\s+(\[\s*)?[-+.""0-9])", OnePass | RegexOptions.IgnoreCase);

    private static readonly Regex CommentedFix = new(
        @"^(?<indent>\s*)#\s*(?<command>fix\s+\S+\s+[-+]?[0-9][0-9.]*\s+[-+]?[0-9][0-9.]*.*)$", OnePass);

    /// <summary>
    /// The copy of the uploaded survey <paramref name="surveyText"/> to compile, given the bare
    /// names of the sketches uploaded with it.
    /// </summary>
    public static TherionCompileText ForCompile(string surveyText, IReadOnlyCollection<string> uploadedSketches)
    {
        var lines = SplitLines(surveyText);
        var drawn = MakeSketchesLive(lines, uploadedSketches);

        var fixUncommented = false;
        var statements = TherionStatements.Read(lines).ToList();
        var system = statements.Find(s => TherionStatements.Words(s.Text) is ["cs", ..]);
        if (system is not null && !statements.Any(s => TherionStatements.Words(s.Text) is ["fix", ..]))
        {
            foreach (var i in statements.Where(s => s.First > system.Last && IsWhole(s)).Select(s => s.First))
            {
                var match = CommentedFix.Match(lines[i]);
                if (match.Success)
                {
                    lines[i] = match.Groups["indent"].Value + match.Groups["command"].Value.TrimEnd();
                    fixUncommented = true;
                    break;
                }
            }
        }

        return new TherionCompileText(Normalise(string.Join('\n', lines)), drawn, fixUncommented);
    }

    /// <summary>
    /// The survey with the lines about its sketches made live, and nothing else of it changed — neither
    /// its letters nor its line ends: what becomes a file of somebody's project, where the rules that
    /// only help the server's own compile do not belong.
    /// </summary>
    public static string WithSketches(string surveyText, IReadOnlyCollection<string> uploadedSketches)
    {
        var before = SplitLines(surveyText);
        var lines = before.ToList();
        MakeSketchesLive(lines, uploadedSketches);
        var text = new StringBuilder(surveyText.Length);
        var at = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            // Each line keeps the end it had, a file with both kinds included.
            text.Append(lines[i]);
            at += before[i].Length;
            var end = Math.Min(at + (at < surveyText.Length && surveyText[at] == '\r' ? 2 : 1), surveyText.Length);
            text.Append(surveyText, at, end - at);
            at = end;
        }

        return text.ToString();
    }

    /// <summary>
    /// The comments of the survey that hold a fixed point, by their place among its lines: the compiler
    /// passes over them, and anyone who reads the file reads the position. However the numbers are
    /// written, and with the comments below that go on with them — this looks for what a person can
    /// read, where a line to be made live has to be one the compiler reads.
    /// </summary>
    /// <remarks>
    /// A comment is a line that begins with a <c>#</c>, or any line between <c>comment</c> and
    /// <c>endcomment</c>. Lines are those a person sees (<see cref="LinesSeen"/>).
    /// </remarks>
    public static IReadOnlyList<int> CommentedFixes(string surveyText)
    {
        var lines = LinesSeen(surveyText).Select(l => surveyText.Substring(l.Start, l.Length)).ToList();
        var found = new List<int>();
        var within = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var word = TherionStatements.Words(lines[i]).FirstOrDefault()?.ToLowerInvariant();
            if (word is "comment" or "endcomment")
            {
                within = word == "comment";
                continue;
            }

            if (!IsComment(lines[i]) || !AnyCommentedFix.IsMatch(lines[i]))
            {
                continue;
            }

            found.Add(i);
            while (lines[i].AsSpan().TrimEnd().EndsWith("\\") && i + 1 < lines.Count && IsComment(lines[i + 1]))
            {
                found.Add(++i);
            }
        }

        return found;

        bool IsComment(string line) => within || line.AsSpan().TrimStart().StartsWith("#");
    }

    /// <summary>
    /// Where the lines of a text begin and how long they are without their ends, as a person sees them:
    /// a carriage return alone ends one as well, which for the compiler is a blank like any other.
    /// </summary>
    public static IEnumerable<(int Start, int Length)> LinesSeen(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var start = 0;
        while (text.AsSpan(start).IndexOfAny('\r', '\n') is var length and >= 0)
        {
            yield return (start, length);
            start += length;
            start += text[start] == '\r' && start + 1 < text.Length && text[start + 1] == '\n' ? 2 : 1;
        }

        yield return (start, text.Length - start);
    }

    /// <summary>
    /// The names of the survey files the file's lines bring in, in their order: with <c>input</c>, and with
    /// <c>source</c> and <c>load</c>, which can name several.
    /// </summary>
    public static IEnumerable<string> FilesNamed(string text) =>
        TherionStatements.Read(TherionStatements.LinesOf(text))
            .Select(s => TherionStatements.Words(s.Text))
            .SelectMany(w => w.Count < 2 ? [] : w[0].ToLowerInvariant() switch
            {
                "input" => w.Skip(1).Take(1),
                "source" or "load" => w.Skip(1),
                _ => [],
            });

    /// <summary>
    /// The live lines of <paramref name="text"/> that the compiler does not read as lines of their own.
    /// A comment that ends in a backslash goes on with the next line as a command does, so the compiler
    /// never reads that line, while whoever ends a comment with its line does. A line after a lone
    /// carriage return is for the compiler more words of the line before it, and so is one after a
    /// backslash that is only the last letter it counts, with an accented one behind it.
    /// </summary>
    public static IReadOnlyList<string> SwallowedLines(string text)
    {
        var lines = TherionStatements.LinesOf(text);
        var swallowed = new List<string>();
        foreach (var statement in TherionStatements.Read(lines))
        {
            var comment = TherionStatements.CommentAt(statement.Text);
            for (var i = 0; i < statement.Parts.Count; i++)
            {
                var line = lines[statement.First + i];

                // Whether something before it holds it, which a person would not see.
                var held = i > 0 && (statement.Parts[i] > comment || !lines[statement.First + i - 1].AsSpan().TrimEnd(" \t\r").EndsWith("\\"));
                foreach (var (start, length) in LinesSeen(line))
                {
                    var part = line.AsSpan(start, length).Trim();
                    if (part.Length > 0 && part[0] != '#' && held)
                    {
                        swallowed.Add(part.ToString());
                    }

                    held |= part.Length > 0;
                }
            }
        }

        return swallowed;
    }

    /// <summary>Makes live the inputs of the uploaded sketches and the maps drawn from them; answers the sketches then read, in their order.</summary>
    private static List<string> MakeSketchesLive(List<string> lines, IReadOnlyCollection<string> uploadedSketches)
    {
        var sketches = uploadedSketches.ToHashSet(StringComparer.Ordinal);
        var liveInputs = new HashSet<string>(StringComparer.Ordinal);
        var drawn = new List<string>();
        foreach (var path in Inputs(lines).Where(sketches.Contains))
        {
            liveInputs.Add(path);
        }

        // Only a line that is a statement of its own can be made live: one below a backslash is a part
        // of the line above it, whatever it looks like.
        var whole = TherionStatements.Read(lines).Where(IsWhole).Select(s => s.First).ToHashSet();

        // The sketches' inputs first, so a map block can be judged on what is read in the end.
        for (var i = 0; i < lines.Count; i++)
        {
            var match = CommentedInput.Match(lines[i]);
            if (!match.Success || !whole.Contains(i))
            {
                continue;
            }

            var path = match.Groups["quoted"].Success ? match.Groups["quoted"].Value : match.Groups["bare"].Value;
            if (sketches.Contains(SketchName(path)) && liveInputs.Add(SketchName(path)))
            {
                lines[i] = match.Groups["indent"].Value + match.Groups["command"].Value;
            }
        }

        foreach (var path in Inputs(lines).Where(liveInputs.Contains))
        {
            if (!drawn.Contains(path))
            {
                drawn.Add(path);
            }
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var start = CommentedMapStart.Match(lines[i]);
            if (!start.Success || !whole.Contains(i))
            {
                continue;
            }

            var end = -1;
            var members = new List<int>();
            for (var j = i + 1; j < lines.Count; j++)
            {
                if (CommentedMapEnd.IsMatch(lines[j]))
                {
                    end = whole.Contains(j) ? j : -1;
                    break;
                }

                if (!CommentedMember.IsMatch(lines[j]) || !whole.Contains(j))
                {
                    break;
                }

                members.Add(j);
            }

            var drawable = end > 0 && members.Count > 0 && members.All(m =>
                liveInputs.Contains(CommentedMember.Match(lines[m]).Groups["member"].Value + ".th2"));
            if (!drawable)
            {
                continue;
            }

            lines[i] = start.Groups["indent"].Value + start.Groups["command"].Value.TrimEnd();
            foreach (var m in members)
            {
                var member = CommentedMember.Match(lines[m]);
                lines[m] = member.Groups["indent"].Value + "  " + member.Groups["member"].Value;
            }

            var close = CommentedMapEnd.Match(lines[end]);
            lines[end] = close.Groups["indent"].Value + close.Groups["command"].Value;
            i = end;
        }

        return drawn;
    }

    /// <summary>
    /// <paramref name="text"/> with the comma-below letters <c>ș ț Ș Ț</c> written as their cedilla
    /// forms <c>ş ţ Ş Ţ</c>. Applied to every compiled copy, never to an archived file.
    /// </summary>
    public static string Normalise(string text) =>
        text.Replace('ș', 'ş').Replace('ț', 'ţ').Replace('Ș', 'Ş').Replace('Ț', 'Ţ');

    /// <summary>
    /// The live lines of the uploaded file <paramref name="fileName"/> that would read a file other
    /// than one of <paramref name="uploadedFiles"/> (bare names): a reading command, or a scrap's
    /// <c>-sketch</c> image, whose path is rooted, climbs (<c>..</c>), has any directory part, or
    /// names nothing that was uploaded. A name may leave out the <c>.th</c> or <c>.th2</c> it has. An
    /// image has to be a picture by its ending and to have a plain name
    /// (<see cref="TherionUnsafeReference.Picture"/>). A file that ends before its last statement does
    /// is one of them, with <see cref="UnfinishedLine"/>.
    /// </summary>
    /// <remarks>
    /// Every statement is read in three ways and each has to pass: as the compiler puts it together and
    /// takes it apart, and in the two ways of <see cref="Statements"/>, which find more. The first is
    /// what the compiler runs; the others stand beside it for what another version of it, or a reader of
    /// the same files, may make of them.
    /// </remarks>
    public static IReadOnlyList<TherionUnsafeReference> UnsafeReferences(
        string fileName, string text, IReadOnlyCollection<string> uploadedFiles)
    {
        var uploaded = uploadedFiles.ToHashSet(StringComparer.Ordinal);
        var found = new List<TherionUnsafeReference>();
        var compiled = TherionStatements.Read(TherionStatements.LinesOf(text)).ToList();
        if (compiled is [.., { RunsOn: true } last])
        {
            found.Add(new TherionUnsafeReference(fileName, last.Last + 1, UnfinishedLine));
        }

        foreach (var (tokens, number) in Statements(text).Select(s => (Tokens(s.Line), s.Number))
            .Concat(compiled.Select(s => (TherionStatements.Words(s.Text), s.First + 1))))
        {
            if (tokens.Count == 0)
            {
                continue;
            }

            var command = tokens[0].ToLowerInvariant();
            if (command == CodeCommand)
            {
                found.Add(new TherionUnsafeReference(fileName, number, command));
                continue;
            }

            if (command == BitmapCommand)
            {
                Picture(command, 1);
                continue;
            }

            if (ReadingCommands.Contains(command) && (tokens.Count < 2 || !Names(tokens[1], uploaded)))
            {
                found.Add(new TherionUnsafeReference(fileName, number, command));
                continue;
            }

            for (var t = 1; t < tokens.Count; t++)
            {
                if (OptionAt(tokens, command, t) is { } option)
                {
                    Picture(option, t + 1);
                }
            }

            void Picture(string by, int at)
            {
                var name = at < tokens.Count ? tokens[at] : "";
                if (uploaded.Contains(name) && !IsPlainName(name))
                {
                    found.Add(new TherionUnsafeReference(fileName, number, by, name));
                }
                else if (!uploaded.Contains(name) || !PictureEndings.Contains(Path.GetExtension(name)))
                {
                    found.Add(new TherionUnsafeReference(fileName, number, by));
                }
            }
        }

        return found.Distinct().OrderBy(f => f.Line).ToList();
    }

    /// <summary>
    /// The live statements of a file as the check reads them, each with the number of the line it
    /// starts on — read the way that finds the most commands rather than the way any one reader
    /// would, because a statement the check reads differently from the compiler is a way past it.
    /// A lone carriage return ends a line as a line feed does. A line ending in a backslash goes on
    /// to the next one, and since it is not certain whether the two are joined with or without a
    /// space between them, the statement is read both ways and each is checked.
    /// </summary>
    private static IEnumerable<(string Line, int Number)> Statements(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', '\r');
        for (var i = 0; i < lines.Length; i++)
        {
            var number = i + 1;
            var line = WithoutComment(lines[i]).Trim();
            if (!line.EndsWith('\\'))
            {
                if (line.Length > 0)
                {
                    yield return (line, number);
                }

                continue;
            }

            // Added to in place: a statement may go on over as many lines as the file has. Whether it
            // goes on is asked of the last line alone, as the compiler does: with two backslashes at
            // the end of one and nothing on the next, what is joined ends in a backslash and is whole.
            var joined = new StringBuilder(line);
            var spaced = new StringBuilder(line);
            var next = line;
            while (next.EndsWith('\\') && i + 1 < lines.Length)
            {
                next = WithoutComment(lines[++i]).Trim();
                joined.Length--;
                joined.Append(next);
                spaced.Length--;
                spaced.Append(' ').Append(next);
            }

            if (joined.Length > 0)
            {
                yield return (joined.ToString(), number);
                if (spaced.Length != joined.Length)
                {
                    yield return (spaced.ToString(), number);
                }
            }
        }
    }

    /// <summary>
    /// The option that names a picture, when the word at <paramref name="at"/> is one. The compiler does
    /// not look at the first letter of an option, a dash by custom, so in the commands that have such an
    /// option (and in <c>revise</c>, which gives any object its options again) every first letter counts.
    /// The first word after <c>scrap</c> and <c>revise</c> is the object's own name.
    /// </summary>
    private static string? OptionAt(List<string> tokens, string command, int at)
    {
        var word = tokens[at];
        if (string.Equals(word, SketchOption, StringComparison.OrdinalIgnoreCase))
        {
            return SketchOption;
        }

        if (word.Length < 2 || !(command == "surface" || (command is "scrap" or "revise" && at > 1)))
        {
            return null;
        }

        return word[1..].ToLowerInvariant() switch
        {
            "sketch" => SketchOption,
            BitmapCommand => BitmapCommand,
            _ => null,
        };
    }

    /// <summary>
    /// Whether a name says nothing to a shell or a typesetter: letters of any language with their
    /// accents, digits, dots, dashes, underscores and blanks, which the compiler puts in quotes.
    /// </summary>
    private static bool IsPlainName(string name) =>
        name.EnumerateRunes().All(r => r.Value is ' ' or '.' or '-' or '_' || Rune.IsLetterOrDigit(r)
            || Rune.GetUnicodeCategory(r) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark);

    private static bool Names(string path, HashSet<string> uploaded)
    {
        var p = path.Trim();
        if (p.Length == 0 || p is "." or ".." || p.IndexOfAny(['/', '\\', ':']) >= 0 || p.Any(char.IsControl))
        {
            return false;
        }

        return uploaded.Contains(p) || uploaded.Contains(p + ".th") || uploaded.Contains(p + ".th2");
    }

    private static string SketchName(string path)
    {
        var p = path.Trim();
        return p.EndsWith(".th2", StringComparison.Ordinal) ? p : p + ".th2";
    }

    private static List<string> SplitLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();

    /// <summary>The drawings the live inputs name, by the names they would have, in the order of the text.</summary>
    private static IEnumerable<string> Inputs(IReadOnlyList<string> lines) =>
        TherionStatements.Read(lines)
            .Select(s => TherionStatements.Words(s.Text))
            .Where(w => w is ["input", _, ..])
            .Select(w => SketchName(w[1]));

    /// <summary>Whether a statement is one line and ends with it.</summary>
    private static bool IsWhole(TherionStatement statement) => statement.First == statement.Last && !statement.RunsOn;

    // A comment runs from a '#' outside double quotes to the end of the line.
    private static string WithoutComment(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                quoted = !quoted;
            }
            else if (line[i] == '#' && !quoted)
            {
                return line[..i];
            }
        }

        return line;
    }

    // Whitespace-separated words, a double-quoted string being one word without its quotes; a
    // doubled quote inside one stands for a quote, as Therion writes it.
    private static List<string> Tokens(string line)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < line.Length)
        {
            if (char.IsWhiteSpace(line[i]))
            {
                i++;
                continue;
            }

            var word = new StringBuilder();
            if (line[i] == '"')
            {
                i++;
                while (i < line.Length)
                {
                    if (line[i] == '"' && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        word.Append('"');
                        i += 2;
                    }
                    else if (line[i] == '"')
                    {
                        i++;
                        break;
                    }
                    else
                    {
                        word.Append(line[i++]);
                    }
                }
            }
            else
            {
                while (i < line.Length && !char.IsWhiteSpace(line[i]))
                {
                    word.Append(line[i++]);
                }
            }

            tokens.Add(word.ToString());
        }

        return tokens;
    }
}
