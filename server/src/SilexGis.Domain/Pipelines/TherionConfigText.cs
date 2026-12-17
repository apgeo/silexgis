// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;

namespace SilexGis.Domain.Pipelines;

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

    private sealed record Command(string Word, string Rest, int FirstLine, int LastLine);

    private static List<string> Split(string text) => [.. text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')];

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
