// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;

namespace SilexGis.Domain.Pipelines;

/// <summary>The scale a configuration's own layout draws its maps at, and the line that says so.</summary>
/// <param name="Scale">The scale, as 1 to this.</param>
/// <param name="Line">The line its <c>scale</c> command starts on, from one.</param>
public sealed record TherionLayoutScale(int Scale, int Line);

/// <summary>A line of a Therion configuration that a build will not run.</summary>
/// <param name="Line">Its number, from one.</param>
/// <param name="Command">The command it gives.</param>
public sealed record TherionConfigRefusal(int Line, string Command);

/// <summary>
/// Reads and rewrites a repository's Therion configuration for a build, line by line, without
/// understanding more of the language than where a command starts.
/// </summary>
/// <remarks>
/// <para>
/// A configuration is a script Therion runs, and one of its commands, <c>system</c>, hands a line
/// to the operating system's shell. A build refuses a configuration that has one rather than
/// dropping the line, so its owner learns why the build differs from theirs. This is a courtesy,
/// not the boundary: repository builds are compiled only inside a sandbox.
/// </para>
/// <para>
/// Lines are cut into words the way Therion cuts them, so the two cannot disagree about which
/// command a line gives: every character up to a space is a separator, a NUL ends the line, and a
/// line ending in a backslash is joined to the next with nothing between them. A <c>system</c> or
/// an <c>input</c> is looked for on every line, inside blocks too, so a block whose end the two
/// read differently cannot hide one.
/// </para>
/// <para>
/// The project's own <c>export</c> commands are turned into comments in the copy that is built,
/// because a build writes the outputs it takes itself. Those are looked for only outside the
/// configuration's multi-line blocks (<c>layout</c> … <c>endlayout</c>, a bare <c>source</c> …
/// <c>endsource</c>, <c>lookup</c> … <c>endlookup</c>), whose lines are not configuration
/// commands. Everything else — sources, selections, layouts and their code — is kept as written.
/// </para>
/// </remarks>
public static class TherionConfigText
{
    public const string SystemCommand = "system";

    private const string ExportCommand = "export";

    private const string InputCommand = "input";

    /// <summary>Lines giving a command a build will not run, in order.</summary>
    public static IReadOnlyList<TherionConfigRefusal> Refusals(string text) =>
        [.. Commands(text)
            .Where(c => string.Equals(c.Word, SystemCommand, StringComparison.OrdinalIgnoreCase))
            .Select(c => new TherionConfigRefusal(c.FirstLine, SystemCommand))];

    /// <summary>The files the configuration inputs, as written, in order.</summary>
    public static IReadOnlyList<string> Inputs(string text) =>
        [.. Commands(text)
            .Where(c => string.Equals(c.Word, InputCommand, StringComparison.OrdinalIgnoreCase))
            .Select(c => FirstArgument(c.Rest))
            .Where(a => a.Length > 0)];

    /// <summary>The files the configuration's <c>export</c> commands name to write, as written, in order.</summary>
    public static IReadOnlyList<string> ExportOutputs(string text) =>
        [.. OutsideBlocks(Commands(text))
            .Where(c => c.Word == ExportCommand)
            .Select(c => Option(Words(c.Rest), "-o", "-output"))
            .OfType<string>()
            .Where(o => o.Length > 0)];

    /// <summary>The configuration with every <c>export</c> command turned into a comment.</summary>
    public static string WithoutExports(string text)
    {
        var lines = Split(text);
        var exports = OutsideBlocks(Commands(text))
            .Where(c => string.Equals(c.Word, ExportCommand, StringComparison.OrdinalIgnoreCase))
            .SelectMany(c => Enumerable.Range(c.FirstLine, c.LastLine - c.FirstLine + 1))
            .ToHashSet();

        var built = new StringBuilder(text.Length + exports.Count * 2);
        for (var i = 0; i < lines.Count; i++)
        {
            if (exports.Contains(i + 1))
            {
                built.Append("# ");
            }

            built.Append(lines[i]);
            if (i < lines.Count - 1)
            {
                built.Append('\n');
            }
        }

        return built.ToString();
    }

    /// <summary>
    /// The scale the configuration draws its own maps at, as 1 to this: that of the layout its first
    /// export of a drawing for reading names — a map before an atlas — else that of its first
    /// layout giving a scale; null when no layout gives one this reads, or when the scale is outside
    /// what a build draws at.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A drawing for reading is a PDF, an SVG or an XHTML page. A KML, a shapefile or a DXF holds no
    /// page, so the layout such an export names gives the scale only when no drawing does. An
    /// <c>.xvi</c> is a background to sketch over, drawn large whatever the cave's size: a layout
    /// that only such exports name never gives it.
    /// </para>
    /// <para>
    /// A layout's <c>scale</c> is read in the two forms projects write it: <c>scale 1 500</c>, two
    /// numbers, and <c>scale 1 cm 5 m</c>, two lengths with their units. A layout that only copies
    /// another's scale is not followed.
    /// </para>
    /// </remarks>
    public static int? LayoutScale(string text) => LayoutScaleAt(text)?.Scale;

    /// <summary>
    /// <see cref="LayoutScale"/> with the line its <c>scale</c> command starts on, from one: the line
    /// a person changes to draw the configuration's own maps at another scale.
    /// </summary>
    public static TherionLayoutScale? LayoutScaleAt(string text)
    {
        var scales = new Dictionary<string, TherionLayoutScale>(StringComparer.Ordinal);
        var inOrder = new List<string>();
        string? layout = null;
        foreach (var command in Commands(text))
        {
            if (layout is not null)
            {
                if (command.Word == "endlayout")
                {
                    layout = null;
                }
                else if (command.Word == "scale" && ScaleOf(command.Rest) is { } scale && !scales.ContainsKey(layout))
                {
                    scales[layout] = new TherionLayoutScale(scale, command.FirstLine);
                    inOrder.Add(layout);
                }

                continue;
            }

            if (command.Word == "layout")
            {
                layout = FirstArgument(command.Rest);
            }
        }

        var exports = OutsideBlocks(Commands(text))
            .Where(c => c.Word == ExportCommand)
            .Select(c => Words(c.Rest))
            .Where(w => w.Count > 0 && (Is(w[0], "map") || Is(w[0], "atlas")))
            .ToList();
        var drawings = exports.Where(IsDrawing).OrderBy(w => Is(w[0], "atlas")).ToList();
        if (drawings.Count > 0 && LayoutOf(drawings[0]) is { } named && scales.TryGetValue(named, out var drawn))
        {
            return drawn;
        }

        // The layouts passed over: with a drawing, every one that no drawing names; with none, only
        // those the backgrounds alone name.
        var backgrounds = exports.Where(IsBackground).ToList();
        var passedOver = (drawings.Count > 0 ? exports.Except(drawings) : backgrounds).Select(LayoutOf).ToHashSet(StringComparer.Ordinal);
        passedOver.ExceptWith((drawings.Count > 0 ? drawings : exports.Except(backgrounds)).Select(LayoutOf));
        var outline = drawings.Count > 0
            ? null
            : exports.Except(backgrounds).Select(LayoutOf).FirstOrDefault(l => l is not null && scales.ContainsKey(l));
        return (outline ?? inOrder.Find(l => !passedOver.Contains(l))) is { } first ? scales[first] : null;
    }

    /// <summary>
    /// The language the configuration sets for what comes after it — its last <c>language</c> outside
    /// a block, as Therion's code for it — or null when it sets none that reads as one.
    /// </summary>
    public static string? Language(string text) =>
        OutsideBlocks(Commands(text))
            .Where(c => c.Word is "language" or "lang")
            .Select(c => FirstArgument(c.Rest))
            .LastOrDefault(l => l.Length is > 0 and <= 16 && l.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'));

    private static bool Is(string word, string name) => string.Equals(word, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>The layout an export's words name, or null.</summary>
    private static string? LayoutOf(List<string> words) => Option(words, "-layout");

    /// <summary>
    /// Whether a map or atlas export makes a drawing for reading: by the format it gives, else by
    /// its output's ending as Therion tells it, which is a PDF for any ending it does not know.
    /// </summary>
    private static bool IsDrawing(List<string> words)
    {
        var format = Option(words, "-fmt", "-format");
        if (format is not null)
        {
            return DrawingFormats.Contains(format, StringComparer.OrdinalIgnoreCase);
        }

        var output = Option(words, "-o", "-output");
        return output is null || Is(words[0], "atlas") || !OtherMapEndings.Any(e => output.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether a map export makes an <c>.xvi</c>, the background a survey is sketched over.</summary>
    private static bool IsBackground(List<string> words) =>
        !IsDrawing(words)
        && (Option(words, "-fmt", "-format") is { } format
            ? Is(format, "xvi")
            : Option(words, "-o", "-output")?.EndsWith(".xvi", StringComparison.OrdinalIgnoreCase) == true);

    private static readonly string[] DrawingFormats = ["pdf", "svg", "xhtml"];

    private static readonly string[] OtherMapEndings = [".xvi", ".th2", ".3d", ".shp", ".kml", ".dxf", ".bbox"];

    /// <summary>The word after the last of an export's words that is one of <paramref name="names"/>, or null.</summary>
    private static string? Option(List<string> words, params string[] names)
    {
        var at = words.FindLastIndex(w => names.Any(n => Is(w, n)));
        return at >= 0 && at + 1 < words.Count ? words[at + 1] : null;
    }

    /// <summary>The words of a command's arguments up to a comment, quotes taken off.</summary>
    private static List<string> Words(string rest)
    {
        var words = new List<string>();
        var i = 0;
        while (i < rest.Length)
        {
            while (i < rest.Length && Separator(rest[i]))
            {
                i++;
            }

            if (i >= rest.Length || rest[i] == '#')
            {
                break;
            }

            var word = FirstArgument(rest[i..]);
            words.Add(word);
            i += rest[i] == '"' ? Math.Min(rest.Length - i, word.Length + 2) : Math.Max(1, word.Length);
        }

        return words;
    }

    /// <summary>A layout's <c>scale</c> as 1 to this, or null when it is not in a form read here or not in a build's range.</summary>
    private static int? ScaleOf(string rest)
    {
        var words = Words(rest);
        double? ratio = null;
        if (words.Count == 2 && Number(words[0]) is { } picture && Number(words[1]) is { } real && picture > 0)
        {
            ratio = real / picture;
        }
        else if (words.Count == 4 && Number(words[0]) is { } pictureLength && Metres(words[1]) is { } pictureUnit
            && Number(words[2]) is { } realLength && Metres(words[3]) is { } realUnit && pictureLength > 0)
        {
            ratio = realLength * realUnit / (pictureLength * pictureUnit);
        }

        if (ratio is not { } value || double.IsNaN(value) || double.IsInfinity(value))
        {
            return null;
        }

        var scale = Math.Round(value);
        return scale is >= Surveys.SurveyUploadRunOptions.MinMapScale and <= Surveys.SurveyUploadRunOptions.MaxMapScale ? (int)scale : null;
    }

    private static double? Number(string word) =>
        double.TryParse(word, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

    private static double? Metres(string unit) => unit.ToLowerInvariant() switch
    {
        "m" or "meter" or "meters" or "metre" or "metres" => 1,
        "cm" or "centimeter" or "centimeters" or "centimetre" or "centimetres" => 0.01,
        "mm" or "millimeter" or "millimeters" or "millimetre" or "millimetres" => 0.001,
        "in" or "inch" or "inches" => 0.0254,
        "ft" or "feet" => 0.3048,
        "yd" or "yard" or "yards" => 0.9144,
        _ => null,
    };

    private sealed record Command(string Word, string Rest, int FirstLine, int LastLine);

    /// <summary>
    /// The text's lines, each keeping a carriage return it ends with: a line is read without it, as
    /// Therion reads it, and a rewritten copy keeps the file's own line endings.
    /// </summary>
    private static List<string> Split(string text) => [.. text.Split('\n')];

    /// <summary>Therion's separators: every character up to and including a space.</summary>
    private static bool Separator(char c) => c <= ' ';

    /// <summary>A line as Therion reads it: cut at a NUL, without what trails its last word.</summary>
    private static string Read(string line)
    {
        var nul = line.IndexOf('\0', StringComparison.Ordinal);
        var cut = nul < 0 ? line : line[..nul];
        var end = cut.Length;
        while (end > 0 && Separator(cut[end - 1]))
        {
            end--;
        }

        return cut[..end];
    }

    /// <summary>Every command of the text, block or not, each with the lines it spans.</summary>
    private static IEnumerable<Command> Commands(string text)
    {
        var lines = Split(text);
        for (var i = 0; i < lines.Count; i++)
        {
            var first = i;
            var joined = new StringBuilder(Read(lines[i]));
            while (joined.Length > 0 && joined[^1] == '\\' && i + 1 < lines.Count)
            {
                joined.Length--;
                i++;
                joined.Append(Read(lines[i]));
            }

            var line = joined.ToString();
            var start = 0;
            while (start < line.Length && Separator(line[start]))
            {
                start++;
            }

            var end = start;
            while (end < line.Length && !Separator(line[end]))
            {
                end++;
            }

            var word = line[start..end];
            if (word.Length == 0 || word[0] == '#')
            {
                continue;
            }

            var restStart = end;
            while (restStart < line.Length && Separator(line[restStart]))
            {
                restStart++;
            }

            yield return new Command(word.ToLowerInvariant(), line[restStart..], first + 1, i + 1);
        }
    }

    /// <summary>The commands that are configuration commands, leaving out the lines of blocks.</summary>
    private static IEnumerable<Command> OutsideBlocks(IEnumerable<Command> commands)
    {
        string? block = null;
        foreach (var command in commands)
        {
            if (block is not null)
            {
                if (command.Word == block)
                {
                    block = null;
                }

                continue;
            }

            switch (command.Word)
            {
                case "layout":
                    block = "endlayout";
                    break;
                case "lookup":
                    block = "endlookup";
                    break;
                case "source" when command.Rest.Length == 0 || command.Rest[0] == '#':
                    block = "endsource";
                    break;
            }

            yield return command;
        }
    }

    private static string FirstArgument(string rest)
    {
        if (rest.Length == 0)
        {
            return string.Empty;
        }

        if (rest[0] == '"')
        {
            var end = rest.IndexOf('"', 1);
            return end < 0 ? rest[1..] : rest[1..end];
        }

        var stop = 0;
        while (stop < rest.Length && !Separator(rest[stop]) && rest[stop] != '#')
        {
            stop++;
        }

        return rest[..stop];
    }
}
