// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers;
using System.Text;

namespace SilexGis.Domain.Pipelines;

/// <summary>What reading one file of a tree for the walk gave.</summary>
public enum MentionFileKind
{
    /// <summary>A text file, read whole: <see cref="MentionFile.Bytes"/> holds it.</summary>
    Text,

    /// <summary>Not text: a leaf of the walk, never read for words.</summary>
    Binary,

    /// <summary>Text larger than <see cref="MentionReader.MaxTextFileBytes"/>, so not read.</summary>
    TooLarge,

    /// <summary>Not an ordinary file, or it could not be opened.</summary>
    Unreadable,
}

/// <summary>One file of the tree as the walk is handed it.</summary>
public sealed record MentionFile(MentionFileKind Kind, byte[]? Bytes = null);

/// <summary>How much a walk may read before it gives up and ends incomplete.</summary>
/// <param name="TextBytes">Text read in all.</param>
/// <param name="Words">Words tried in all.</param>
/// <param name="Files">Files listed in all: no more than the list's schema allows.</param>
public sealed record MentionBudget(long TextBytes, long Words, int Files)
{
    public static MentionBudget Default { get; } = new(64L * 1024 * 1024, 5_000_000, TherionInputs.MaxFiles);
}

/// <summary>What a walk found, and what it cost.</summary>
/// <param name="Complete">Whether every file the build reads is in <paramref name="Files"/>; false when the walk could not tell.</param>
/// <param name="Reason">Why it is not complete (<see cref="TherionInputs"/>'s reasons); null when it is.</param>
/// <param name="Files">Every file of the walk, as the tree names it, sorted ordinally; empty when it is not complete.</param>
/// <param name="TextBytes">Bytes of text read.</param>
/// <param name="TextFilesRead">Text files read for words.</param>
/// <param name="WordsTried">Distinct words resolved, counted per file, and once more for each sourcing directory a word was tried from.</param>
/// <param name="Outside">Words that climb out of the repository.</param>
/// <param name="Absolute">Words that are absolute paths.</param>
public sealed record MentionReading(
    bool Complete, string? Reason, IReadOnlyList<string> Files, long TextBytes, int TextFilesRead, long WordsTried, int Outside, int Absolute);

/// <summary>Where a word led: the files it is an edge to, and whether it left the repository.</summary>
public sealed record MentionResolution(IReadOnlyCollection<string> Files, bool Outside, bool Absolute);

/// <summary>
/// The files of a tree, as they can be looked up by a word: by path, by directory and by file
/// name, each ignoring case.
/// </summary>
public sealed class MentionIndex
{
    private readonly Dictionary<string, List<string>> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> underDirectory = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> directoriesByName = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="paths">Every file of the tree, relative to its root, with forward slashes.</param>
    public MentionIndex(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var directories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            Add(files, path, path);
            Add(byName, LastSegment(path), path);
            HasNonAscii |= path.Any(c => c > 0x7f);
            for (var slash = path.IndexOf('/'); slash > 0; slash = path.IndexOf('/', slash + 1))
            {
                var directory = path[..slash];
                Add(underDirectory, directory, path);
                if (directories.Add(directory))
                {
                    Add(directoriesByName, LastSegment(directory), directory);
                }
            }
        }
    }

    /// <summary>Whether any path of the tree holds a character outside ASCII.</summary>
    public bool HasNonAscii { get; }

    /// <summary>The files whose path is <paramref name="path"/>, ignoring case.</summary>
    public IReadOnlyList<string> FilesAt(string path) => files.GetValueOrDefault(path) ?? [];

    /// <summary>The files under the directory <paramref name="path"/> at any depth, ignoring case.</summary>
    public IReadOnlyList<string> FilesUnder(string path) => underDirectory.GetValueOrDefault(path) ?? [];

    /// <summary>The files anywhere whose file name is <paramref name="name"/>, ignoring case.</summary>
    public IReadOnlyList<string> FilesNamed(string name) => byName.GetValueOrDefault(name) ?? [];

    /// <summary>The directories anywhere whose own name is <paramref name="name"/>, ignoring case.</summary>
    public IReadOnlyList<string> DirectoriesNamed(string name) => directoriesByName.GetValueOrDefault(name) ?? [];

    /// <summary>
    /// Whether a word, as a path in normal form, may name anything of the tree from some directory:
    /// whatever directory it is read from, what it names ends in the word's last segment, so a last
    /// segment that is no file's or directory's name (with or without one of
    /// <see cref="MentionReader.Extensions"/>) names nothing anywhere. A last segment of <c>.</c> or
    /// <c>..</c> names a directory whose name the word does not hold, so such a word may.
    /// </summary>
    public bool MayName(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var trimmed = path.TrimEnd('/');
        var name = trimmed[(trimmed.LastIndexOf('/') + 1)..];
        if (name.Length == 0 || name is "." or "..")
        {
            return name.Length > 0;
        }

        return IsName(name) || MentionReader.Extensions.Any(e => IsName(name + e));
    }

    private bool IsName(string name) => byName.ContainsKey(name) || directoriesByName.ContainsKey(name);

    private static string LastSegment(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static void Add(Dictionary<string, List<string>> map, string key, string value)
    {
        if (!map.TryGetValue(key, out var list))
        {
            map[key] = list = [];
        }

        list.Add(value);
    }
}

/// <summary>
/// Finds every file a Therion build reads by what its texts mention: every word of every text the
/// build reads is tried as a file name, and every file it names is read in turn.
/// </summary>
/// <remarks>
/// <para>
/// Mention, not grammar: Therion's <c>source</c>, <c>input</c> and <c>import</c>, a scrap's sketch,
/// a layout's map image or colour profile, a surface's bitmap and a file TeX inputs from a
/// <c>code</c> block each name a file in a text, and the reader knows none of those commands. It
/// errs one way only — a word that happens to be a file name lists one file too many, which costs a
/// compile and never shows a stale drawing.
/// </para>
/// <para>
/// What it cannot see is a name put together while compiling, from pieces (a TeX macro that builds
/// a file name), and files outside the repository, which are the compiler's own.
/// </para>
/// </remarks>
public static class MentionReader
{
    /// <summary>The longest path any system this runs on opens; a longer word is no file name.</summary>
    public const int MaxWordLength = 32_767;

    /// <summary>How much of a file's start is looked at to tell text from anything else.</summary>
    public const int TextProbeBytes = 8 * 1024;

    /// <summary>The largest text file read; a larger one ends the walk incomplete.</summary>
    public const long MaxTextFileBytes = 16L * 1024 * 1024;

    /// <summary>The extensions Therion, TeX and MetaPost add to a name written without one.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".th", ".th2", ".thconfig", ".tex", ".mp", ".mf"];

    /// <summary>
    /// The settings file Therion reads from its working directory, the repository's root, though no
    /// text mentions it: listed whenever the root holds one.
    /// </summary>
    public const string TherionIni = "therion.ini";

    /// <summary>
    /// The word that makes a text's directory a place every name is looked for: Therion adds the
    /// directory of each configuration that sources a file to the search path its data files' names
    /// are tried along, after the naming file's own directory.
    /// </summary>
    public const string SourceWord = "source";

    /// <summary>The setting of <see cref="TherionIni"/> that replaces Therion's search path, which the reader does not follow.</summary>
    public const string SourcePathWord = "source-path";


    private static readonly SearchValues<char> Separators = SearchValues.Create("\"'(){}[]<>,;=");

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    /// <summary>Whether a file whose first bytes are <paramref name="head"/> is text: none of its first 8 KiB is a zero byte.</summary>
    public static bool IsText(ReadOnlySpan<byte> head) =>
        !head[..Math.Min(head.Length, TextProbeBytes)].Contains((byte)0);

    /// <summary>
    /// Every word of a text, by five rules at once: (0) the pieces between runs of white space;
    /// (1) the pieces between white space and any of <c>" ' ( ) { } [ ] &lt; &gt; , ; =</c>; (2) on
    /// one line, the span between each <c>"</c> and the next; (3) on one line, a span between
    /// <c>{</c> and the next <c>}</c> with no <c>{</c> inside; (4) the arguments as Therion splits a
    /// line. Besides each word, the part of it before its first <c>%</c>, and the part before its
    /// first <c>\</c> past its start. Pieces that are empty or longer than
    /// <see cref="MaxWordLength"/> are left out. A word may come more than once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Rule (0) keeps a Therion name whole — Therion's own tokens end at white space alone, so
    /// <c>plan(old).th2</c> is one name. Rule (2) takes consecutive quotes as consecutive spans, each
    /// quote closing one and opening the next, so a line of quotes costs its length and not its square.
    /// </para>
    /// <para>
    /// Rule (4) is Therion's own: a line ending in <c>\</c> goes on on the next; an argument ends only
    /// at a character below U+0021, so a no-break or ideographic space is part of a name; <c>"…"</c>
    /// quotes a name, a doubled quote inside standing for one; <c>[…]</c> quotes one too and nests;
    /// and a quote or bracket left open runs to the end of the line. A <c>#</c> does not end the
    /// line here, since a name in a comment is taken anyway.
    /// </para>
    /// <para>
    /// The cuts are TeX's: <c>\input name%…</c> and <c>\input name\relax</c> read <c>name</c>.
    /// </para>
    /// </remarks>
    public static IEnumerable<string> Words(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var word in WordsOf(text).Concat(TherionArguments(text)))
        {
            if (!Usable(word))
            {
                continue;
            }

            yield return word;
            var percent = word.IndexOf('%');
            if (percent > 0)
            {
                yield return word[..percent];
            }

            var backslash = word.IndexOf('\\', 1);
            if (backslash > 0)
            {
                yield return word[..backslash];
            }
        }
    }

    private static IEnumerable<string> WordsOf(string text)
    {
        // (0) and (1) in one pass: a piece of (0) ends at white space; one of (1) also at a separator.
        var wholeStart = -1;
        var partStart = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : ' ';
            if (char.IsWhiteSpace(c))
            {
                if (wholeStart >= 0)
                {
                    yield return text[wholeStart..i];
                    wholeStart = -1;
                }

                if (partStart >= 0)
                {
                    yield return text[partStart..i];
                    partStart = -1;
                }

                continue;
            }

            if (wholeStart < 0)
            {
                wholeStart = i;
            }

            if (Separators.Contains(c))
            {
                if (partStart >= 0)
                {
                    yield return text[partStart..i];
                    partStart = -1;
                }
            }
            else if (partStart < 0)
            {
                partStart = i;
            }
        }

        // (2) and (3), line by line.
        var lineStart = 0;
        while (lineStart <= text.Length)
        {
            var end = text.IndexOf('\n', lineStart);
            if (end < 0)
            {
                end = text.Length;
            }

            var lastQuote = -1;
            var lastOpen = -1;
            for (var i = lineStart; i < end; i++)
            {
                switch (text[i])
                {
                    case '"':
                        if (lastQuote >= 0)
                        {
                            yield return text[(lastQuote + 1)..i];
                        }

                        lastQuote = i;
                        break;
                    case '{':
                        lastOpen = i;
                        break;
                    case '}' when lastOpen >= 0:
                        yield return text[(lastOpen + 1)..i];
                        lastOpen = -1;
                        break;
                }
            }

            lineStart = end + 1;
        }
    }

    /// <summary>Rule (4): each line as Therion reads it — lines ending in <c>\</c> joined — split into its arguments.</summary>
    private static IEnumerable<string> TherionArguments(string text)
    {
        // Continued lines are gathered in one buffer, so a long run of them costs its length and not its square.
        var joined = new StringBuilder();
        var lineStart = 0;
        while (lineStart <= text.Length)
        {
            var end = text.IndexOf('\n', lineStart);
            if (end < 0)
            {
                end = text.Length;
            }

            // Therion drops what ends a line below U+0021 (a carriage return among it) before it looks for a `\`.
            var last = end;
            while (last > lineStart && text[last - 1] < '!')
            {
                last--;
            }

            var continued = last > lineStart && text[last - 1] == '\\';
            joined.Append(text, lineStart, (continued ? last - 1 : last) - lineStart);
            lineStart = end + 1;
            if (continued)
            {
                continue;
            }

            foreach (var argument in TherionSplit(joined.ToString()))
            {
                yield return argument;
            }

            joined.Clear();
        }

        if (joined.Length > 0)
        {
            foreach (var argument in TherionSplit(joined.ToString()))
            {
                yield return argument;
            }
        }
    }

    /// <summary>One line split as Therion splits a command's arguments, without its comment rule.</summary>
    private static IEnumerable<string> TherionSplit(string line)
    {
        const int Between = 0, Bare = 1, Quoted = 2, Bracketed = 3;
        var state = Between;
        var start = 0;
        var depth = 0;
        var doubled = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            switch (state)
            {
                case Between when c > ' ':
                    start = i;
                    (state, depth, doubled) = c switch { '"' => (Quoted, 0, false), '[' => (Bracketed, 1, false), _ => (Bare, 0, false) };
                    break;
                case Bare when c <= ' ':
                    yield return line[start..i];
                    state = Between;
                    break;
                case Quoted when c == '"':
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        doubled = true;
                        i++;
                        break;
                    }

                    yield return Unquote(line[(start + 1)..i], doubled);
                    state = Between;
                    break;
                case Bracketed when c == '[':
                    depth++;
                    break;
                case Bracketed when c == ']':
                    if (--depth <= 0)
                    {
                        yield return line[(start + 1)..i];
                        state = Between;
                    }

                    break;
            }
        }

        switch (state)
        {
            case Bare:
                yield return line[start..];
                break;
            case Quoted:
                yield return Unquote(line[(start + 1)..], doubled);
                break;
            case Bracketed:
                yield return line[(start + 1)..];
                break;
        }
    }

    private static string Unquote(string quoted, bool doubled) => doubled ? quoted.Replace("\"\"", "\"", StringComparison.Ordinal) : quoted;

    private static bool Usable(string word) => word.Length is > 0 and <= MaxWordLength;

    /// <summary>
    /// A word as a path: <c>\</c> as <c>/</c>, without a leading <c>./</c>; null for a word made of
    /// nothing but dots and slashes, which names no file.
    /// </summary>
    public static string? Normalise(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        var path = word.Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }

        return path.All(c => c is '.' or '/') ? null : path;
    }

    /// <summary>Whether a normalised word is an absolute path: it starts with <c>/</c>, or with a letter and <c>:</c>.</summary>
    public static bool IsAbsolute(string path) =>
        path.StartsWith('/') || (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':');

    /// <summary>
    /// The files a word is an edge to, from a text in <paramref name="mentioningDirectory"/> of a build
    /// whose configuration is in <paramref name="configDirectory"/> (both relative to the root, empty
    /// for the root): <see cref="Resolve(string, IReadOnlyList{string}, MentionIndex)"/> from those
    /// two and the root.
    /// </summary>
    public static MentionResolution Resolve(string word, string mentioningDirectory, string configDirectory, MentionIndex index) =>
        Resolve(word, [mentioningDirectory, "", configDirectory], index);

    /// <summary>
    /// The files a word is an edge to when it is looked for from each of <paramref name="directories"/>
    /// (relative to the root, empty for the root).
    /// </summary>
    /// <remarks>
    /// <para>
    /// From each directory — not the first that answers — the word as written and then with each of
    /// <see cref="Extensions"/> added. Every file found is an edge, whichever directory found it:
    /// Therion tries a data file's name from the naming file's directory and then along its search
    /// path, the root first for a configuration's sources, and TeX from yet another; which of them
    /// read the word is not guessed. A directory found is an edge to every file under it, since a word
    /// naming one may be a search path.
    /// </para>
    /// <para>
    /// A word that is absolute, starts with <c>..</c>, or climbs out of the root from any of the
    /// directories may come back in: the compile's own directory has a name, and TeX and MetaPost run
    /// below it. Such a word is also an edge to every file of the tree named as its last segment (with
    /// each extension), and to every file under every directory of that name.
    /// </para>
    /// </remarks>
    public static MentionResolution Resolve(string word, IReadOnlyList<string> directories, MentionIndex index)
    {
        ArgumentNullException.ThrowIfNull(directories);
        ArgumentNullException.ThrowIfNull(index);
        var edges = new HashSet<string>(StringComparer.Ordinal);
        if (Normalise(word) is not { } path)
        {
            return new MentionResolution(edges, false, false);
        }

        var absolute = IsAbsolute(path);
        var leaves = absolute || path == ".." || path.StartsWith("../", StringComparison.Ordinal);
        if (!absolute)
        {
            foreach (var directory in directories.Distinct(StringComparer.Ordinal))
            {
                if (Combine(directory, path) is not { } resolved)
                {
                    leaves = true;
                    continue;
                }

                if (resolved.Length == 0)
                {
                    continue;
                }

                Match(index, resolved, edges);
                foreach (var extension in Extensions)
                {
                    Match(index, resolved + extension, edges);
                }
            }
        }

        if (leaves && LastSegment(path) is { } name)
        {
            foreach (var candidate in Extensions.Select(e => name + e).Prepend(name))
            {
                edges.UnionWith(index.FilesNamed(candidate));
            }

            foreach (var directory in index.DirectoriesNamed(name))
            {
                edges.UnionWith(index.FilesUnder(directory));
            }
        }

        return new MentionResolution(edges, leaves && !absolute, absolute);
    }

    /// <summary>
    /// Whether a file is one Therion, TeX or MetaPost reads as text whatever bytes it holds: the
    /// configuration, a <see cref="TherionIni"/>, or a name with one of <see cref="Extensions"/>.
    /// Therion cuts a line at a zero byte and reads on, and TeX ignores one, so such a file holding a
    /// zero byte is read all the same, and is no leaf.
    /// </summary>
    public static bool IsReadAsText(string path, string configuration)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (string.Equals(path, configuration, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var name = path[(path.LastIndexOf('/') + 1)..];
        return string.Equals(name, TherionIni, StringComparison.OrdinalIgnoreCase)
            || Extensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The walk: from the configuration at <paramref name="configuration"/> (and a top-level
    /// <see cref="TherionIni"/>, which Therion reads unasked), each file is listed, and each text
    /// file read and every word of it resolved; each file found not yet seen is walked in turn.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A word is looked for from the directory of the text that holds it, from the root, from the
    /// configuration's directory, and from the directory of every text the walk reaches that holds
    /// the word <see cref="SourceWord"/>: Therion tries a data file's name along a search path that
    /// each configuration with a <c>source</c> line adds its own directory to, and whatever text a
    /// configuration inputs may hold one. Those directories are found as the walk goes, so every word
    /// that may name something of the tree (<see cref="MentionIndex.MayName"/>) is kept, and tried
    /// from each such directory as it is found: every word of every text is tried from every one,
    /// whatever order they were met in, and no text is read twice.
    /// </para>
    /// <para>
    /// It ends incomplete rather than list less than the build reads: a text too large, a name that
    /// cannot be matched, more than the budget allows, a file it cannot read (a text Therion reads
    /// that holds a zero byte among them, and a configuration that is not in the tree), and a
    /// top-level <see cref="TherionIni"/> that sets <see cref="SourcePathWord"/>, a search path of
    /// its own.
    /// </para>
    /// </remarks>
    /// <param name="index">The tree's files.</param>
    /// <param name="configuration">The configuration's path, as the tree names it.</param>
    /// <param name="read">Reads one file of the tree; called once per file listed.</param>
    /// <param name="budget">How much it may read before it ends incomplete; a word tried from a sourcing directory counts once more for it.</param>
    /// <param name="ct">Looked at before each file.</param>
    public static MentionReading Walk(
        MentionIndex index, string configuration, Func<string, MentionFile> read, MentionBudget budget, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(budget);
        long textBytes = 0;
        long wordsTried = 0;
        var textFiles = 0;
        var outside = 0;
        var absolute = 0;
        var invalidText = false;
        MentionReading Incomplete(string reason) =>
            new(false, reason, [], textBytes, textFiles, wordsTried, outside, absolute);

        var configurations = index.FilesAt(configuration);
        if (configurations.Count == 0)
        {
            return Incomplete(TherionInputs.Unreadable);
        }

        var configDirectory = DirectoryOf(configuration);
        var ini = index.FilesAt(TherionIni).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var work = new Queue<string>();
        foreach (var start in configurations.Concat(ini))
        {
            if (seen.Add(start))
            {
                work.Enqueue(start);
            }
        }

        // The directories found by a source word, beyond the root and the configuration's, in the
        // order found; and each word that may name something, with how many of them it was tried from.
        var sourcing = new List<string>();
        var known = new HashSet<string>(StringComparer.Ordinal) { "", configDirectory };
        var kept = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool Enqueue(IReadOnlyCollection<string> edges)
        {
            foreach (var edge in edges)
            {
                if (seen.Add(edge))
                {
                    if (seen.Count > budget.Files)
                    {
                        return false;
                    }

                    work.Enqueue(edge);
                }
            }

            return true;
        }

        while (work.TryDequeue(out var path))
        {
            ct.ThrowIfCancellationRequested();
            var file = read(path);
            switch (file.Kind)
            {
                case MentionFileKind.Binary when IsReadAsText(path, configuration):
                    return Incomplete(TherionInputs.Unreadable);
                case MentionFileKind.Binary:
                    continue;
                case MentionFileKind.TooLarge:
                    return Incomplete(TherionInputs.TextTooLarge);
                case MentionFileKind.Unreadable:
                    return Incomplete(TherionInputs.Unreadable);
            }

            var bytes = file.Bytes ?? [];
            textBytes += bytes.Length;
            textFiles++;
            if (textBytes > budget.TextBytes)
            {
                return Incomplete(TherionInputs.Budget);
            }

            // A name written in another encoding than the file system's could not be matched: when
            // any text is not UTF-8 and any name is not ASCII, no list can be trusted.
            if (!System.Text.Unicode.Utf8.IsValid(bytes))
            {
                invalidText = true;
            }

            if (invalidText && index.HasNonAscii)
            {
                return Incomplete(TherionInputs.NamesNotComparable);
            }

            var words = new HashSet<string>(Words(Utf8.GetString(bytes)), StringComparer.OrdinalIgnoreCase);
            // The commit is read as written. Before a compile the application rewrites the
            // top-level file without its search path, so Therion itself never searches there; the
            // build is still read as incomplete, which costs a compile on every commit and can never
            // republish a stale survey, should a compile ever be given the file as written.
            if (ini.Contains(path) && words.Contains(SourcePathWord))
            {
                return Incomplete(TherionInputs.SearchPath);
            }

            var foundDirectory = words.Contains(SourceWord) && known.Add(DirectoryOf(path));
            if (foundDirectory)
            {
                sourcing.Add(DirectoryOf(path));
            }

            var directory = DirectoryOf(path);
            var fresh = new List<string>();
            foreach (var word in words)
            {
                if (++wordsTried > budget.Words)
                {
                    return Incomplete(TherionInputs.Budget);
                }

                var found = Resolve(word, directory, configDirectory, index);
                outside += found.Outside ? 1 : 0;
                absolute += found.Absolute ? 1 : 0;
                if (!Enqueue(found.Files))
                {
                    return Incomplete(TherionInputs.Budget);
                }

                if (Normalise(word) is { } named && index.MayName(named) && kept.TryAdd(word, 0))
                {
                    fresh.Add(word);
                }
            }

            // A directory found now is tried for every word kept so far; otherwise only this text's new ones need it.
            foreach (var word in foundDirectory ? kept.Keys.ToList() : fresh)
            {
                var from = kept[word];
                if (from == sourcing.Count)
                {
                    continue;
                }

                wordsTried += sourcing.Count - from;
                if (wordsTried > budget.Words)
                {
                    return Incomplete(TherionInputs.Budget);
                }

                if (!Enqueue(Resolve(word, sourcing.GetRange(from, sourcing.Count - from), index).Files))
                {
                    return Incomplete(TherionInputs.Budget);
                }

                kept[word] = sourcing.Count;
            }
        }

        return new MentionReading(
            true, null, [.. seen.Order(StringComparer.Ordinal)], textBytes, textFiles, wordsTried, outside, absolute);
    }

    /// <summary>The directory of a path relative to the root; empty for a file at the root.</summary>
    public static string DirectoryOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path[..slash];
    }

    /// <summary><paramref name="path"/> read from <paramref name="directory"/>, <c>..</c> followed; null when it climbs out of the root.</summary>
    private static string? Combine(string directory, string path)
    {
        var parts = new List<string>(directory.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (parts.Count == 0)
                {
                    return null;
                }

                parts.RemoveAt(parts.Count - 1);
            }
            else if (part != ".")
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts);
    }

    /// <summary>The last segment of a path, trailing slashes ignored; null when it is none or only dots.</summary>
    private static string? LastSegment(string path)
    {
        var trimmed = path.TrimEnd('/');
        var name = trimmed[(trimmed.LastIndexOf('/') + 1)..];
        return name.Length == 0 || name.All(c => c == '.') ? null : name;
    }

    private static void Match(MentionIndex index, string path, HashSet<string> edges)
    {
        edges.UnionWith(index.FilesAt(path));
        edges.UnionWith(index.FilesUnder(path));
    }
}
