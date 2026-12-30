// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines.Joins;
using Therion.Syntax;
using Therion.Workspace.Editing;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>How large a survey may be, and how much its files may bring each other in, before it is read for a join.</summary>
public sealed record JoinLimits
{
    public static JoinLimits Default { get; } = new();

    public int FileBytes { get; init; } = 4 * 1024 * 1024;

    public long SideBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>The longest line, a line continued over several counted as one.</summary>
    public int LineCharacters { get; init; } = 64 * 1024;

    /// <summary>
    /// The words of one file, every sign that stands alone and every line's end counted as one: what
    /// the readers hold of a file is many times its text, and goes by its words and lines.
    /// </summary>
    public int FileWords { get; init; } = 2_000_000;

    /// <summary>
    /// The words read in all, of the project and the survey together and a file read twice counted
    /// twice. This is what bounds the time of a reading. Three hundred thousand shots go into it,
    /// splays among them.
    /// </summary>
    public long ReadWords { get; init; } = 2_000_000;

    /// <summary>The memory one reading may take, in bytes, asked when it is about to begin.</summary>
    public Func<long> MemoryBytes { get; init; } = JoinWords.MemoryForAReading;

    /// <summary>The blocks open at once in one file.</summary>
    public int OpenBlocks { get; init; } = 64;

    /// <summary>The blocks and files open at once along one chain of files that read each other.</summary>
    public int OpenAlongFiles { get; init; } = 256;

    /// <summary>The files opened, a file read twice counted twice, and one a line names that is not there counted too.</summary>
    public long Reads { get; init; } = 20_000;

    /// <summary>The bytes read, a file read twice counted twice.</summary>
    public long ReadBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>The stations of one side.</summary>
    public int Stations { get; init; } = 50_000;

    /// <summary>The characters one file's parser may pass over looking for the ends of blocks.</summary>
    public long LookingCharacters { get; init; } = 512L * 1024 * 1024;
}

/// <summary>A reading stopped for a reason with a code (<see cref="JoinCodes.Failures"/>).</summary>
/// <param name="code">The code.</param>
/// <param name="file">The file it is about, relative to its side; null when about none.</param>
public sealed class JoinRefusal(string code, string? file = null) : Exception($"{code}: {file}")
{
    public string Code { get; } = code;

    public string? File { get; } = file;
}

/// <summary>One survey file as read: its text with how it was stored, and what the parser made of it.</summary>
/// <param name="Path">Its path in its side.</param>
/// <param name="FullPath">Its path under the side's made-up root, which the parser's marks are given in.</param>
/// <param name="Reads">The files its lines bring in, by their paths in the side, in order; those the side has.</param>
public sealed record JoinSource(string Path, string FullPath, SourceFile Text, ParseResult<TherionFile> Parse, IReadOnlyList<string> Reads)
{
    public TherionFile Ast => Parse.Value!;
}

/// <summary>
/// The survey files a project's first file reaches, each held to its limits before any parser that
/// has none of its own was given it.
/// </summary>
/// <remarks>
/// <para>
/// Both sides of a join are written by somebody else — whoever commits to the repository, whoever
/// sends an upload — and the parsers were written for a person's own files on their own machine: one
/// calls itself for every nested block, another reads a file again for every line that names it, so
/// that forty small files that each read the next one twice would be read a million million times.
/// Everything they would do is therefore counted first, in steps that each cost no more than the
/// text is long: a file's size and lines, then its words and blocks, and only then its parser; and
/// last, over the graph of who reads whom, how often each file would be read.
/// </para>
/// <para>
/// Which files a line brings in is asked of the parser itself, and what a name stands for of
/// <see cref="JoinReads"/>, as everyone who goes through the files does: a line this check read
/// otherwise than a reader would be a way around it. That none is, nobody relies on; what is opened
/// is counted again as it is opened (<see cref="JoinOpenings"/>).
/// </para>
/// <para>
/// Drawings are never parsed: a join copies them and names them, and what little is asked of them is
/// read line by line.
/// </para>
/// </remarks>
public sealed class JoinScan
{
    private readonly Dictionary<string, JoinSource> sources;

    private JoinScan(
        JoinTree tree, string root, string entry, Dictionary<string, JoinSource> sources, IReadOnlyList<string> drawings, IReadOnlyList<string> missing, long openings)
    {
        Tree = tree;
        Root = root;
        Entry = entry;
        this.sources = sources;
        Drawings = drawings;
        Missing = missing;
        Openings = openings;
    }

    public JoinTree Tree { get; }

    /// <summary>The folder the side's paths are written under for the parsers; nothing of the side is in it.</summary>
    public string Root { get; }

    /// <summary>The file the reading began at.</summary>
    public string Entry { get; }

    public IReadOnlyDictionary<string, JoinSource> Sources => sources;

    /// <summary>The drawings a line brings in, which the side has.</summary>
    public IReadOnlyList<string> Drawings { get; }

    /// <summary>What lines name and the side does not have.</summary>
    public IReadOnlyList<string> Missing { get; }

    /// <summary>How many files are opened when the side is gone through once: one read twice counted twice, one looked for and not there counted too.</summary>
    public long Openings { get; }

    /// <summary>
    /// Reads what <paramref name="entry"/> reaches in <paramref name="tree"/>.
    /// </summary>
    /// <param name="root">An existing, empty folder of the caller's own; see <see cref="Root"/>.</param>
    /// <exception cref="JoinRefusal">A limit is passed, or files read each other in a circle.</exception>
    public static JoinScan Read(JoinTree tree, string entry, string root, JoinLimits limits, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(limits);
        root = Path.GetFullPath(root);
        if (!tree.Has(entry))
        {
            throw new JoinRefusal(JoinCodes.EntryMissing, entry);
        }

        var sources = new Dictionary<string, JoinSource>(StringComparer.Ordinal);
        var weights = new Dictionary<string, Weight>(StringComparer.Ordinal);
        var drawings = new List<string>();
        var missing = new HashSet<string>(StringComparer.Ordinal);
        long bytes = 0;
        long allWords = 0;
        var waiting = new Queue<string>();
        waiting.Enqueue(entry);
        var seen = new HashSet<string>(StringComparer.Ordinal) { entry };
        while (waiting.TryDequeue(out var path))
        {
            ct.ThrowIfCancellationRequested();
            if (path.Length > JoinRequestRules.MaxPathLength)
            {
                throw new JoinRefusal(JoinCodes.NameTooLong, path);
            }

            var content = tree.Read(path)!;
            bytes += content.Length;
            if (bytes > limits.SideBytes || seen.Count > limits.Reads)
            {
                throw new JoinRefusal(JoinCodes.TooLarge, path);
            }

            if (IsDrawing(path))
            {
                CheckSize(content, path, limits);
                drawings.Add(path);
                weights[path] = new Weight(content.Length, 0, 0, 0);
                continue;
            }

            var full = FullOf(root, path);
            var text = ReadText(full, path, content, limits, out var words);
            allWords += words;
            if (allWords > limits.ReadWords)
            {
                throw new JoinRefusal(JoinCodes.TooLarge, path);
            }

            var depth = CheckBlocks(full, text.Text, path, limits);
            var parse = Parse(full, text.Text);
            if (parse.Value is not { } ast)
            {
                throw new JoinRefusal(JoinCodes.Unexpected, path);
            }

            // Survey lines written in the configuration itself are given to the survey parser as well,
            // each time in a copy of the whole file.
            var reads = new List<string>();
            var absent = 0;
            var bodies = InlineBodies(ast, text.Text).ToList();
            if ((long)bodies.Count * text.Text.Length > limits.LookingCharacters)
            {
                throw new JoinRefusal(JoinCodes.TooLarge, path);
            }

            foreach (var (offset, length) in bodies)
            {
                var body = text.Text.Substring(offset, length);
                depth = Math.Max(depth, CheckBlocks(full, body, path, limits));
                CollectReads(ParseSurvey(full, Blanked(text.Text, offset, body)));
            }

            CollectReads(parse);
            sources[path] = new JoinSource(path, full, text, parse, reads);
            weights[path] = new Weight(content.Length, words, depth, absent);

            void CollectReads(ParseResult<TherionFile> parsed)
            {
                foreach (var name in JoinReads.NamesIn(parsed.Value!, path))
                {
                    if (JoinReads.Resolve(name, full, tree, root) is not { } target)
                    {
                        continue;
                    }

                    if (RelativeOf(root, target) is not { } relative || !tree.Has(relative))
                    {
                        // Not a file of this side: it is neither looked for nor told apart from one that is not there.
                        absent++;
                        missing.Add(RelativeOf(root, target) ?? Path.GetFileName(target));
                        continue;
                    }

                    reads.Add(relative);
                    if (seen.Add(relative))
                    {
                        waiting.Enqueue(relative);
                    }
                }
            }
        }

        var openings = CheckReads(entry, sources, weights, limits);
        return new JoinScan(tree, root, entry, sources, drawings, [.. missing.Order(StringComparer.Ordinal)], openings);
    }

    /// <summary>
    /// A file as text, once its size, its lines and its words were found to be within the limits:
    /// before anything else is done with a file, by whoever does it.
    /// </summary>
    /// <exception cref="JoinRefusal">It is too large, has too long a line, or is in an encoding the compiler has not.</exception>
    public static SourceFile ReadText(string fullPath, string path, byte[] content, JoinLimits limits) =>
        ReadText(fullPath, path, content, limits, out _);

    /// <summary>The parser each kind of file is read with: by its name's ending, as every reader of the library chooses it.</summary>
    public static ParseResult<TherionFile> Parse(string fullPath, string text) =>
        Path.GetExtension(fullPath).Equals(".th", StringComparison.OrdinalIgnoreCase) ? ParseSurvey(fullPath, text) : new ThconfigParser().Parse(fullPath, text);

    public static bool IsDrawing(string path) => path.EndsWith(".th2", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a file is a Therion configuration rather than a survey, as its name's ending says.</summary>
    public static bool IsConfiguration(string path) => !path.EndsWith(".th", StringComparison.OrdinalIgnoreCase) && !IsDrawing(path);

    public static string FullOf(string root, string path) => Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>A full path under <paramref name="root"/> as a path of the side; null for one outside it.</summary>
    public static string? RelativeOf(string root, string fullPath)
    {
        var relative = Path.GetRelativePath(root, fullPath).Replace(Path.DirectorySeparatorChar, '/');
        return relative is "." or ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? null : relative;
    }

    /// <summary>As the other, with how many words the text has.</summary>
    /// <exception cref="JoinRefusal">As the other.</exception>
    public static SourceFile ReadText(string fullPath, string path, byte[] content, JoinLimits limits, out int words)
    {
        CheckSize(content, path, limits);
        var text = Decode(fullPath, path, content);
        words = CheckText(text.Text, path, limits);
        return text;
    }

    /// <summary>
    /// The code pages of the encodings Therion reads: ASCII, UTF-8, and the Windows and ISO ones for the
    /// west, the middle and the east of Europe and for Greek.
    /// </summary>
    private static readonly HashSet<int> CodePages = [20127, 65001, 1250, 1251, 1252, 1253, 28591, 28592, 28595, 28597];

    /// <summary>
    /// A file's bytes as text. The parser knows encodings Therion does not, two bytes for a letter among
    /// them, and in those a line can say one thing to the one and another to the other: what is checked
    /// here would not be what is built. In all of Therion's a letter of a command is the byte it always is.
    /// </summary>
    /// <exception cref="JoinRefusal">It is in an encoding Therion does not read.</exception>
    public static SourceFile Decode(string fullPath, string path, byte[] content)
    {
        var text = SourceFileIo.Read(fullPath, content);
        return CodePages.Contains(text.Encoding.CodePage) ? text : throw new JoinRefusal(JoinCodes.EncodingUnknown, path);
    }

    private static void CheckSize(byte[] content, string path, JoinLimits limits)
    {
        if (content.Length > limits.FileBytes)
        {
            throw new JoinRefusal(JoinCodes.TooLarge, path);
        }
    }

    private static ParseResult<TherionFile> ParseSurvey(string fullPath, string text) => new ThParser().Parse(fullPath, text);

    /// <summary>The length of the lines, the number of words, and what the tokenizer itself would look through; answers the words.</summary>
    private static int CheckText(string text, string path, JoinLimits limits)
    {
        var words = 0;
        var line = 0;
        var inWord = false;
        long looking = 0;
        var surfaces = new List<int>();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\r' or '\n')
            {
                if (!Continues(text, i))
                {
                    line = 0;
                }

                inWord = false;
                if (!(c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') && ++words > limits.FileWords)
                {
                    throw new JoinRefusal(JoinCodes.TooLarge, path);
                }

                continue;
            }

            if (++line > limits.LineCharacters)
            {
                throw new JoinRefusal(JoinCodes.LineTooLong, path);
            }

            var alone = c is '=' or ',' or '[' or ']' or '{' or '}' or '(' or ')' or ':' or ';' or '"' or '#' or '\\';
            if (c is ' ' or '\t')
            {
                inWord = false;
            }
            else if (alone || !inWord)
            {
                inWord = !alone;
                if (++words > limits.FileWords)
                {
                    throw new JoinRefusal(JoinCodes.TooLarge, path);
                }
            }

            // The tokenizer looks for the end of a surface from every line that begins with the word.
            if ((c is 's' or 'S' or 'e' or 'E') && FirstOfLine(text, i))
            {
                if (WordAt(text, i, "surface"))
                {
                    surfaces.Add(i);
                }
                else if (WordAt(text, i, "endsurface"))
                {
                    looking += surfaces.Sum(s => (long)(i - s));
                    surfaces.Clear();
                }
            }
        }

        looking += surfaces.Sum(s => (long)(text.Length - s));
        return looking > limits.LookingCharacters ? throw new JoinRefusal(JoinCodes.TooLarge, path) : words;
    }

    private static int CheckBlocks(string fullPath, string text, string path, JoinLimits limits)
    {
        var heads = JoinBlockDepth.Heads(new TherionTokenizer().Tokenize(fullPath, text));
        if (JoinBlockDepth.Looking(heads, text.Length) > limits.LookingCharacters)
        {
            throw new JoinRefusal(JoinCodes.TooLarge, path);
        }

        var depth = JoinBlockDepth.OfSurvey(heads);
        return depth > limits.OpenBlocks ? throw new JoinRefusal(JoinCodes.TooDeep, path) : depth;
    }

    /// <summary>
    /// How often every file would be read, by one sum per file: what a file costs is itself and what
    /// each of its lines brings in, so files that read each other twice over are counted without
    /// being read twice over. Answers how many files are opened in all.
    /// </summary>
    private static long CheckReads(string entry, Dictionary<string, JoinSource> sources, Dictionary<string, Weight> weights, JoinLimits limits)
    {
        var cost = new Dictionary<string, Cost>(StringComparer.Ordinal);
        var open = new HashSet<string>(StringComparer.Ordinal);
        var path = new Stack<(string File, int Next)>();
        path.Push((entry, 0));
        open.Add(entry);
        while (path.TryPop(out var at))
        {
            var reads = sources.TryGetValue(at.File, out var source) ? source.Reads : [];
            if (at.Next < reads.Count)
            {
                path.Push(at with { Next = at.Next + 1 });
                var target = reads[at.Next];
                if (open.Contains(target))
                {
                    throw new JoinRefusal(JoinCodes.Circle, target);
                }

                if (!cost.ContainsKey(target))
                {
                    open.Add(target);
                    path.Push((target, 0));
                }

                continue;
            }

            var own = weights[at.File];
            var sum = new Cost(1 + own.Absent, own.Bytes, own.Words, own.Depth);
            foreach (var target in reads)
            {
                var read = cost[target];
                sum = new Cost(sum.Reads + read.Reads, sum.Bytes + read.Bytes, sum.Words + read.Words, Math.Max(sum.Depth, own.Depth + 1 + read.Depth));
                if (sum.Reads > limits.Reads || sum.Bytes > limits.ReadBytes || sum.Words > limits.ReadWords)
                {
                    throw new JoinRefusal(JoinCodes.TooManyReads, at.File);
                }
            }

            if (sum.Reads > limits.Reads || sum.Words > limits.ReadWords)
            {
                throw new JoinRefusal(JoinCodes.TooManyReads, at.File);
            }

            if (sum.Depth > limits.OpenAlongFiles)
            {
                throw new JoinRefusal(JoinCodes.TooDeep, at.File);
            }

            cost[at.File] = sum;
            open.Remove(at.File);
        }

        return cost[entry].Reads;
    }

    /// <summary>The survey lines written between a bare <c>source</c> and <c>endsource</c> of a configuration, with where each begins.</summary>
    private static IEnumerable<(int Offset, int Length)> InlineBodies(TherionFile file, string text)
    {
        foreach (var command in file.Children.OfType<UnknownCommand>())
        {
            if (!command.Keyword.Equals("source", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrWhiteSpace(command.RawArguments)
                || command.Span.End.Line <= command.Span.Start.Line)
            {
                continue;
            }

            var start = Math.Clamp(command.Span.StartOffset, 0, text.Length);
            var end = Math.Clamp(start + command.Span.Length, start, text.Length);
            var from = text.IndexOf('\n', start, end - start);
            if (from >= 0)
            {
                yield return (from + 1, end - from - 1);
            }
        }
    }

    /// <summary>The body with the text before it blanked, so that what the parser marks in it lies where it lies in the file.</summary>
    private static string Blanked(string text, int offset, string body) =>
        string.Create(offset + body.Length, (text, offset, body), static (span, state) =>
        {
            for (var i = 0; i < state.offset; i++)
            {
                span[i] = state.text[i] is '\r' or '\n' ? state.text[i] : ' ';
            }

            state.body.CopyTo(span[state.offset..]);
        });

    /// <summary>Whether the line that ends at <paramref name="end"/> goes on in the next: a <c>\</c> with nothing but blanks after it.</summary>
    private static bool Continues(string text, int end)
    {
        var i = end - 1;
        if (i >= 0 && text[end] == '\n' && text[i] == '\r')
        {
            i--;
        }

        while (i >= 0 && text[i] is ' ' or '\t')
        {
            i--;
        }

        return i >= 0 && text[i] == '\\';
    }

    private static bool FirstOfLine(string text, int i)
    {
        i--;
        while (i >= 0 && text[i] is ' ' or '\t')
        {
            i--;
        }

        return i < 0 || text[i] is '\r' or '\n';
    }

    private static bool WordAt(string text, int i, string word) =>
        string.Compare(text, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0
        && (i + word.Length == text.Length || !(char.IsLetterOrDigit(text[i + word.Length]) || text[i + word.Length] is '-' or '_'));

    private readonly record struct Weight(long Bytes, long Words, int Depth, int Absent);

    private readonly record struct Cost(long Reads, long Bytes, long Words, int Depth);
}
