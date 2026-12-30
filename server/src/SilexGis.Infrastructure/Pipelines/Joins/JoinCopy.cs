// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Immutable;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Domain.Surveys;
using Therion.Syntax;
using Therion.Workspace.Editing;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>A check stopped by one finding, from inside a step that cannot go on.</summary>
internal sealed class JoinStopped(JoinFinding finding) : Exception(finding.Code)
{
    public JoinFinding Finding { get; } = finding;
}

/// <summary>What the copy of a survey is changed in on its way into a project.</summary>
/// <param name="OwnFixes">What becomes of its own fixed points: comment, remove or keep.</param>
/// <param name="CoordinateSystem">The system they are said to be in instead; null to leave it.</param>
/// <param name="Declination">The declination written into every centreline with data, in degrees; null to leave it.</param>
/// <param name="Sketches">Whether its drawings come along.</param>
/// <param name="MissingSketches">The drawings its lines name and it did not bring.</param>
internal sealed record JoinCopyOptions(
    string OwnFixes, string? CoordinateSystem, string? Declination, bool Sketches, IReadOnlyCollection<string> MissingSketches);

/// <summary>
/// The changes a survey's copy gets before it becomes a file of the project. The upload itself is
/// never changed.
/// </summary>
/// <remarks>
/// Everything is done to whole commands as the parser marks them, a command continued over several
/// lines being one: with only the first line of a continued <c>fix</c> made a comment, its
/// coordinates would be left behind as a line of data. Lines keep their ends, and a line that is
/// added takes the end the file has.
/// </remarks>
internal static class JoinCopy
{
    /// <summary>The survey with the lines about its drawings live, as every reading for a join takes it.</summary>
    /// <exception cref="JoinStopped">The file cannot be written in its own encoding.</exception>
    /// <exception cref="JoinRefusal">The file is too large, or holds too long a line, to be looked at.</exception>
    public static JoinUploadFiles Drawn(JoinUploadFiles survey, string root, JoinLimits limits)
    {
        ArgumentNullException.ThrowIfNull(survey);
        var bytes = survey.Tree.Read(survey.Entry)!;
        var source = JoinScan.ReadText(JoinScan.FullOf(root, survey.Entry), survey.Entry, bytes, limits);
        var text = TherionCompileCopy.WithSketches(source.Text, [.. survey.Tree.Paths.Where(JoinScan.IsDrawing)]);
        return text == source.Text
            ? survey
            : survey with { Tree = survey.Tree.With(new Dictionary<string, byte[]> { [survey.Entry] = Encode(source, survey.Entry, text) }) };
    }

    /// <summary>The bytes of a file with <paramref name="text"/> in place of its own, in the encoding it has.</summary>
    /// <exception cref="JoinStopped">The encoding cannot hold a letter, or what the file holds now cannot be read whole.</exception>
    public static byte[] Encode(SourceFile source, string path, string text)
    {
        try
        {
            return SourceFileIo.EncodeForSave(source.Path, text, SourceFileIo.FormatOf(source)).Bytes;
        }
        catch (UndecodableBytesException)
        {
            throw new JoinStopped(JoinFindings.Of(JoinCodes.Encoding, file: path));
        }
        catch (UnrepresentableCharacterException e)
        {
            throw new JoinStopped(JoinFindings.Of(JoinCodes.Encoding, file: path, name: e.Character.ToString()));
        }
    }

    /// <summary>The survey's text with everything asked of it done.</summary>
    public static string Edited(JoinSource survey, JoinCopyOptions options)
    {
        ArgumentNullException.ThrowIfNull(survey);
        ArgumentNullException.ThrowIfNull(options);
        var lines = new JoinLines(survey.Text.Text);
        var commands = Commands(survey.Ast.Children).ToList();
        var edits = new List<TextEdit>();
        if (options.OwnFixes == JoinRequest.OwnFixesKeep)
        {
            if (options.CoordinateSystem is { } system)
            {
                foreach (var centreline in commands.OfType<CentrelineCommand>())
                {
                    Rename(centreline, system, lines, edits);
                }
            }
        }
        else if (options.OwnFixes == JoinRequest.OwnFixesRemove)
        {
            // What a field device wrote as a comment is as readable as what it wrote as a command. By
            // lines, since a comment may stand between the lines of a command.
            edits.AddRange(commands.OfType<StationFix>().SelectMany(f => lines.LinesOf(f.Span))
                .Concat(TherionCompileCopy.CommentedFixes(survey.Text.Text)).Distinct().Select(lines.Removed));
        }
        else
        {
            edits.AddRange(commands.OfType<StationFix>().SelectMany(f => lines.Commented(f.Span)));
        }

        if (options.Declination is { } declination)
        {
            foreach (var centreline in commands.OfType<CentrelineCommand>().Where(c => Commands(c.Children).Any(n => n is DataRow)))
            {
                edits.Add(lines.InsertedAfter(centreline.Span.StartOffset, "  declination " + declination + " degrees"));
            }

            foreach (var said in commands.OfType<DeclinationCommand>())
            {
                edits.AddRange(lines.Commented(said.Span));
            }
        }

        foreach (var input in commands.OfType<InputCommand>())
        {
            var name = JoinReads.NameOf(input, survey.Path);
            var drawing = JoinScan.IsDrawing(name) ? name : name + ".th2";
            if (options.MissingSketches.Contains(drawing) || (!options.Sketches && survey.Reads.Contains(drawing, StringComparer.Ordinal)))
            {
                edits.AddRange(lines.Commented(input.Span));
            }
        }

        if (!options.Sketches)
        {
            // A map comes down to drawings, which are not there.
            foreach (var map in commands.OfType<MapCommand>())
            {
                edits.AddRange(lines.CommentedTo(map.Span, "endmap"));
            }
        }

        // The same change can be asked for twice and is made once; where a line is added before one that
        // is taken out, it is added first.
        var ordered = edits.Distinct().OrderBy(e => e.Start).ThenBy(e => e.Length > 0).ToList();
        return TextSplicer.Splice(survey.Text.Text, ordered) ?? throw new JoinRefusal(JoinCodes.Unexpected, survey.Path);
    }

    /// <summary>
    /// Whether what is written still says where on the earth something is, in a way a reader of commands
    /// does not see: a fixed point that was made a comment, however it was written, or was one before.
    /// </summary>
    public static bool HoldsHiddenPosition(JoinSource survey, string edited, string ownFixes) =>
        TherionCompileCopy.CommentedFixes(edited).Count > 0
        || Commands(survey.Ast.Children).Any(c => c is SurfaceCommand || (c is StationFix && ownFixes == JoinRequest.OwnFixesComment));

    /// <summary>
    /// The first file of the survey, itself or a drawing it brings in, with a live line that would read a
    /// file it did not bring, or that ends in the middle of a line, with which the compiler would go on in
    /// the project's file; null when there is none. A drawing the survey names and does not have is not
    /// such a file. Where it is a picture's name that cannot be accepted, the finding is about the picture.
    /// </summary>
    /// <param name="text">The survey's own file as it would go into the project.</param>
    /// <param name="drawings">Whether its drawings are to go there too; those that stay behind may name what they like.</param>
    public static JoinFinding? OutsideReference(JoinScan survey, string text, bool drawings, IReadOnlyCollection<string> missingSketches)
    {
        ArgumentNullException.ThrowIfNull(survey);
        var files = survey.Tree.Paths;
        var first = TherionCompileCopy.UnsafeReferences(survey.Entry, text, [.. files, .. missingSketches])
            .Concat((drawings ? survey.Drawings : []).SelectMany(d => TherionCompileCopy.UnsafeReferences(d, TextOf(d), files)))
            .FirstOrDefault();
        return first switch
        {
            null => null,
            { Picture: { } picture } => JoinFindings.Of(JoinCodes.PictureName, file: picture),
            _ => JoinFindings.Of(JoinCodes.OutsideReference, file: first.File),
        };

        string TextOf(string drawing) => JoinScan.Decode(JoinScan.FullOf(survey.Root, drawing), drawing, survey.Tree.Read(drawing)!).Text;
    }

    /// <summary>The drawings the survey's lines name by a plain name and it did not bring.</summary>
    public static IReadOnlyList<string> MissingSketches(JoinScan scan) =>
        [.. scan.Missing.Where(m => JoinScan.IsDrawing(m) && !m.Contains('/', StringComparison.Ordinal))];

    /// <summary>Every command of a file, whatever block it is in, in the order of the text.</summary>
    private static IEnumerable<TherionNode> Commands(ImmutableArray<TherionNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            if (node is BlockCommand block)
            {
                foreach (var inner in Commands(block.Children))
                {
                    yield return inner;
                }
            }
        }
    }

    /// <summary>Every system a centreline names is renamed; one that fixes points and names none is given one.</summary>
    private static void Rename(CentrelineCommand centreline, string system, JoinLines lines, List<TextEdit> edits)
    {
        var inside = Commands(centreline.Children).ToList();
        var named = false;
        foreach (var node in inside)
        {
            switch (node)
            {
                case CsCommand cs:
                    edits.Add(lines.Replaced(cs.Span, "cs " + system));
                    named = true;
                    break;
                case StationFix fix when !named:
                    edits.Add(lines.InsertedBefore(fix.Span.StartOffset, "cs " + system));
                    named = true;
                    break;
            }
        }
    }
}

/// <summary>Findings with the weight their code has.</summary>
internal static class JoinFindings
{
    public static JoinFinding Of(string code, string? field = null, string? file = null, string? name = null) =>
        new(code, JoinCodes.Findings[code], field, file, name);
}

/// <summary>The lines of a text as the parser counts them, for changes to whole lines at a time.</summary>
internal sealed class JoinLines
{
    private readonly string text;
    private readonly List<int> starts;

    public JoinLines(string text)
    {
        this.text = text;
        starts = [.. TherionCompileCopy.LinesSeen(text).Select(l => l.Start).Where(start => start == 0 || start < text.Length)];
        NewLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
    }

    /// <summary>The end the file's lines have.</summary>
    public string NewLine { get; }

    /// <summary>The lines a command is written on.</summary>
    public IEnumerable<int> LinesOf(Therion.Core.SourceSpan span)
    {
        var first = LineOf(span.StartOffset);
        return Enumerable.Range(first, LineOf(Math.Max(span.StartOffset, span.StartOffset + span.Length - 1)) - first + 1);
    }

    /// <summary>A <c>#</c> before every line a command is written on.</summary>
    public IEnumerable<TextEdit> Commented(Therion.Core.SourceSpan span) =>
        LinesOf(span).Select(line => TextEdit.Insert(FirstOf(line), "# "));

    /// <summary>A <c>#</c> before every line from a block's first to the one that begins with <paramref name="end"/>.</summary>
    public IEnumerable<TextEdit> CommentedTo(Therion.Core.SourceSpan span, string end)
    {
        for (var line = LineOf(span.StartOffset); line < starts.Count; line++)
        {
            var first = FirstOf(line);
            if (first < text.Length && text[first] != '#')
            {
                yield return TextEdit.Insert(first, "# ");
            }

            if (string.Compare(text, first, end, 0, end.Length, StringComparison.OrdinalIgnoreCase) == 0)
            {
                yield break;
            }
        }
    }

    /// <summary>
    /// A line taken out whole; one after a lone carriage return leaves its own end behind, or the line
    /// before it would run into the line below, for the compiler reads on over a carriage return.
    /// </summary>
    public TextEdit Removed(int line)
    {
        var after = line > 0 && text[starts[line] - 1] == '\r';
        var to = after ? EndOf(line) : line + 1 < starts.Count ? starts[line + 1] : text.Length;
        return new TextEdit(starts[line], to - starts[line], text[starts[line]..to], string.Empty);
    }

    /// <summary>Another command in place of one, from its first letter to the end of its last line.</summary>
    public TextEdit Replaced(Therion.Core.SourceSpan span, string command)
    {
        var from = span.StartOffset;
        var end = EndOf(LineOf(Math.Max(from, from + span.Length - 1)));
        return new TextEdit(from, end - from, text[from..end], command);
    }

    /// <summary>A line after the one <paramref name="offset"/> is on, indented as that one and by what the line itself begins with.</summary>
    public TextEdit InsertedAfter(int offset, string line)
    {
        var at = LineOf(offset);
        var indented = text[starts[at]..FirstOf(at)] + line + NewLine;
        while (at + 1 < starts.Count && text.AsSpan(starts[at], EndOf(at) - starts[at]).TrimEnd().EndsWith("\\", StringComparison.Ordinal))
        {
            at++;
        }

        var next = at + 1 < starts.Count ? starts[at + 1] : text.Length;
        return TextEdit.Insert(next, next == text.Length && !text.EndsWith('\n') ? NewLine + indented : indented);
    }

    /// <summary>A line before the one <paramref name="offset"/> is on, indented as that one.</summary>
    public TextEdit InsertedBefore(int offset, string line)
    {
        var at = LineOf(offset);
        return TextEdit.Insert(starts[at], text[starts[at]..FirstOf(at)] + line + NewLine);
    }

    /// <summary>What the line <paramref name="offset"/> is on begins with.</summary>
    public string IndentAt(int offset) => text[starts[LineOf(offset)]..FirstOf(LineOf(offset))];

    private int LineOf(int offset)
    {
        var at = starts.BinarySearch(offset);
        return at >= 0 ? at : ~at - 1;
    }

    private int FirstOf(int line)
    {
        var i = starts[line];
        while (i < text.Length && text[i] is ' ' or '\t')
        {
            i++;
        }

        return i;
    }

    /// <summary>Where a line's text ends, before its line end.</summary>
    private int EndOf(int line)
    {
        var end = line + 1 < starts.Count ? starts[line + 1] - 1 : text.Length;
        while (end > starts[line] && text[end - 1] is '\r' or '\n')
        {
            end--;
        }

        return end;
    }
}
