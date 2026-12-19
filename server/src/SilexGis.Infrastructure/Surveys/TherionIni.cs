// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using SilexGis.Infrastructure.Files;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// Holds a project's own <c>therion.ini</c> to the settings that cannot make a compile run anything.
/// </summary>
/// <remarks>
/// <para>
/// Therion reads its initialisation file from the directory it runs in before it reads the system's
/// (the file name alone is tried first, then the search path), and every compile runs in the
/// project's own folder — so a <c>therion.ini</c> at the top of a repository, or of anything else
/// laid out for a compile, is read as Therion's settings. Some of those settings are the programs it
/// runs: <c>mpost-path</c>, <c>pdftex-path</c>, <c>cavern-path</c>, <c>convert-path</c>,
/// <c>identify-path</c>, the command <c>tmp-remove</c> runs, and the options <c>mpost-options</c>
/// hands MetaPost. A project that named its own script there would have it run by its compile. The
/// scratch folder's rule (a home the project supplied is refused) does not reach this file: it lies
/// in the project, not in the home.
/// </para>
/// <para>
/// So before every compile the file is rewritten in place, keeping only the commands of
/// <see cref="Allowed"/> — taken from Therion's own reader of the file (<c>thinit.cxx</c>, 6.3.4 and
/// the 6.4 series alike), each of which changes how text, fonts, units or languages are handled and
/// names no program, no search path and no program's options. Every other command is dropped and
/// counted. Dropped, by name, and why:
/// </para>
/// <list type="bullet">
/// <item><c>mpost-path</c>, <c>pdftex-path</c>, <c>cavern-path</c>, <c>convert-path</c>,
/// <c>identify-path</c>: a program to run. <c>tmp-remove</c>: a command line to run.
/// <c>mpost-options</c>: options handed to a program.</item>
/// <item><c>source-path</c>, <c>tmp-path</c>: a search path and a working path of the compile's, outside
/// the project when the file says so.</item>
/// <item><c>tex-env</c>: whether TeX takes its settings from the environment rather than from Therion.</item>
/// <item><c>loop-closure</c>: which program closes the survey's loops.</item>
/// <item><c>cs-def</c>, <c>cs-trans</c>, <c>proj-missing-grid</c>: coordinate systems and transformations,
/// whose definitions can name grid files and whose missing-grid setting can fetch them from the network.</item>
/// <item><c>tex-refs-registers</c>: how TeX's registers are allocated — not text, fonts or units.</item>
/// <item><c>encoding-sql</c>: listed in the reader's table and refused by its argument check in 6.3.4.</item>
/// <item><c>pdf-fonts</c> naming any font file by a name that is not plain (see below).</item>
/// <item>Anything Therion does not know, and any line whose command is not written plainly (quoted,
/// bracketed, holding a NUL), since such a line would fail the compile or mean something this filter
/// did not read.</item>
/// </list>
/// <para>
/// Kept: <c>encoding-default</c>, <c>language</c>, <c>units</c>, <c>text</c>, <c>tex-fonts</c>,
/// <c>tex-fonts-optional</c>, <c>otf2pfb</c>, and <c>pdf-fonts</c> when every font it names is plain.
/// <c>tex-fonts</c> and <c>tex-fonts-optional</c> name an encoding from Therion's fixed list and TeX
/// font names, which Therion writes into the TeX and MetaPost it generates and starts no program for —
/// text a project's own configuration can already hand those programs in its layouts. <c>otf2pfb</c>
/// switches an option of the conversion <c>pdf-fonts</c> starts.
/// </para>
/// <para>
/// <c>pdf-fonts</c> names five font files, by any path, which Therion copies into its working folder
/// and converts by running its converter (<c>otftotfm</c>) through the system's shell once per font,
/// with the file's name on the command line unquoted — so a name holding a semicolon, a <c>$(…)</c>,
/// a backtick or a quote would be a command of the file's choosing, and one starting with a dash an
/// option of the converter's. The line is kept only when every word after the command is a plain
/// relative path: parts of ASCII letters, digits, <c>.</c>, <c>_</c> and <c>-</c>, separated by
/// <c>/</c>, none of them empty, <c>.</c> or <c>..</c>, and none starting with <c>-</c>. Such a name
/// holds nothing a shell reads specially, cannot be taken for an option, and stays below the folder
/// the file is in. Two ways of writing such a name are taken as the name itself: in double quotes
/// round the whole word, which Therion's reader takes off, and with one leading <c>./</c>, which names
/// the same file. Any other word drops the whole line, as for a command not on the list.
/// </para>
/// <para>
/// The file is read the way Therion reads it: lines end at a line feed; a line whose last character
/// that is not white space is a backslash goes on in the next; a logical line whose first character
/// that is not white space is <c>#</c> is a comment; the command is the first word. A dropped
/// command's lines are emptied rather than removed, so the line numbers Therion's messages give still
/// point at the same lines. Kept lines keep their bytes and their line endings. Only the name exactly
/// as Therion opens it is read by Therion on a system that tells case apart; every entry whose name is
/// <c>therion.ini</c> in any case is treated, since on one that does not, any of them is that file.
/// An entry at that name that is not an ordinary file — a link, a folder, a pipe — is removed and
/// counted as one dropped line: a link could reach outside the project, and a pipe would hold the
/// compile until its deadline.
/// </para>
/// </remarks>
public static class TherionIni
{
    // Therion's white space: every character below 33.
    private static readonly char[] Blank = [.. Enumerable.Range(0, 33).Select(c => (char)c)];

    /// <summary>The name Therion opens in the directory it runs in.</summary>
    public const string FileName = "therion.ini";

    /// <summary>The commands kept, exactly as Therion matches them (case and all).</summary>
    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        "encoding-default",
        "language",
        "units",
        "text",
        "tex-fonts",
        "tex-fonts-optional",
        "otf2pfb",
        PdfFonts,
    };

    /// <summary>The command kept only when every file it names is a plain relative path.</summary>
    public const string PdfFonts = "pdf-fonts";

    /// <summary>
    /// Rewrites every top-level <c>therion.ini</c> of <paramref name="projectDirectory"/> to the
    /// commands of <see cref="Allowed"/>, and answers how many lines were dropped: 0 when there is no
    /// such file or nothing in it had to go. A file whose every line is kept is not written.
    /// </summary>
    public static int Restrict(string projectDirectory)
    {
        var root = Path.GetFullPath(projectDirectory);
        var dropped = 0;
        foreach (var entry in Directory.EnumerateFileSystemEntries(root))
        {
            if (!string.Equals(Path.GetFileName(entry), FileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (UntrustedFiles.IsLink(entry) || Directory.Exists(entry))
            {
                UntrustedFiles.DeleteTree(entry);
                dropped++;
                continue;
            }

            byte[] bytes;
            using (var file = UntrustedFiles.OpenRegularFile(entry))
            {
                if (file is null)
                {
                    // A pipe, a socket or a device: never opened for reading, since that could wait forever.
                    File.Delete(entry);
                    dropped++;
                    continue;
                }

                using var copy = new MemoryStream();
                file.CopyTo(copy);
                bytes = copy.ToArray();
            }

            var (kept, count) = Filter(bytes);
            if (count > 0)
            {
                // Written as a new file in place of the old, never through it.
                File.Delete(entry);
                using var written = new FileStream(entry, FileMode.CreateNew, FileAccess.Write);
                written.Write(kept);
            }

            dropped += count;
        }

        return dropped;
    }

    /// <summary>The file's bytes with every command not in <see cref="Allowed"/> emptied, and how many were.</summary>
    public static (byte[] Kept, int Dropped) Filter(byte[] bytes)
    {
        // Latin-1 maps every byte to one character and back, so what is kept is kept byte for byte
        // whatever the file's encoding; the commands themselves are ASCII.
        var text = Encoding.Latin1.GetString(bytes);
        var output = new StringBuilder(text.Length);
        var logical = new List<(string Content, string Ending)>();
        var dropped = 0;
        var at = 0;
        while (at < text.Length)
        {
            var end = text.IndexOf('\n', at);
            var line = end < 0 ? text[at..] : text[at..end];
            var ending = end < 0 ? "" : "\n";
            at = end < 0 ? text.Length : end + 1;
            logical.Add((line, ending));

            // A backslash as the last character that is not white space joins the next line to
            // this one, in Therion's reading — except at the end of the file, where nothing follows.
            if (EndsWithContinuation(line) && at < text.Length)
            {
                continue;
            }

            dropped += Flush(logical, output);
        }

        dropped += Flush(logical, output);
        return (Encoding.Latin1.GetBytes(output.ToString()), dropped);
    }

    private static int Flush(List<(string Content, string Ending)> lines, StringBuilder output)
    {
        if (lines.Count == 0)
        {
            return 0;
        }

        // Joined as Therion joins them: each line's trailing white space dropped, and with it the
        // backslash of every line that goes on in the next.
        var joined = new StringBuilder();
        for (var i = 0; i < lines.Count; i++)
        {
            var content = lines[i].Content.TrimEnd(Blank);
            joined.Append(i < lines.Count - 1 && content.Length > 0 ? content[..^1] : content);
        }

        var keep = Keeps(joined.ToString());
        foreach (var (content, ending) in lines)
        {
            output.Append(keep ? content : "").Append(ending);
        }

        lines.Clear();
        return keep ? 0 : 1;
    }

    /// <summary>Whether a logical line is kept: blank, a comment, or a command of <see cref="Allowed"/> written plainly.</summary>
    private static bool Keeps(string line)
    {
        // Therion reads a line as a C string: a NUL ends it there. A line holding one means
        // something other than what it shows, and goes.
        if (line.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        var start = 0;
        while (start < line.Length && line[start] < 33)
        {
            start++;
        }

        if (start == line.Length || line[start] == '#')
        {
            return true;
        }

        var stop = start;
        while (stop < line.Length && line[stop] >= 33)
        {
            stop++;
        }

        // The command must be followed by white space or nothing: a word that runs into a quote or a
        // bracket is not one this filter reads the way Therion's argument splitter would.
        var command = line[start..stop];
        if (!Allowed.Contains(command))
        {
            return false;
        }

        // A font's name reaches a shell's command line; only names with nothing a shell or the
        // converter would read as more than a name are let through. A quote or a bracket is refused
        // here too, so Therion's splitter sees the same words this one does.
        return command != PdfFonts
            || line[stop..].Split(Blank, StringSplitOptions.RemoveEmptyEntries).All(IsPlainFontName);
    }

    /// <summary>
    /// Whether a word of a <c>pdf-fonts</c> line names a font plainly: <see cref="IsPlainRelativePath"/>
    /// once a pair of double quotes round the whole word, and then one leading <c>./</c>, are taken
    /// off. Neither changes the file named nor reaches the shell: Therion's reader takes the quotes off
    /// before the name is used, and only the name's last part is put on the converter's command line.
    /// A quote anywhere else, a second <c>./</c> or a <c>..</c> still drops the line.
    /// </summary>
    public static bool IsPlainFontName(string word)
    {
        var name = word.Length >= 2 && word[0] == '"' && word[^1] == '"' ? word[1..^1] : word;
        if (name.StartsWith("./", StringComparison.Ordinal))
        {
            name = name[2..];
        }

        return IsPlainRelativePath(name);
    }

    /// <summary>
    /// Whether <paramref name="value"/> is parts of <c>[A-Za-z0-9._-]</c> separated by <c>/</c>, none
    /// empty, <c>.</c> or <c>..</c>, and none starting with <c>-</c>.
    /// </summary>
    public static bool IsPlainRelativePath(string value)
    {
        foreach (var part in value.Split('/'))
        {
            if (part.Length == 0 || part == "." || part == ".." || part[0] == '-')
            {
                return false;
            }

            foreach (var c in part)
            {
                if (!(char.IsAsciiLetterOrDigit(c) || c == '.' || c == '_' || c == '-'))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool EndsWithContinuation(string line) => line.TrimEnd(Blank) is { Length: > 0 } trimmed && trimmed[^1] == '\\';
}
