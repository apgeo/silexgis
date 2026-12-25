// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;

namespace SilexGis.Domain.Pipelines.Data;

/// <summary>A survey of the export: its path, root first and joined by full stops as the model spells one, and its title.</summary>
public sealed record SqlSurvey(string Path, string? Title);

/// <summary>A name of the export's list of people, as it wrote it.</summary>
public sealed record SqlPerson(string? Given, string? Surname);

/// <summary>
/// A survey session: one centreline of a survey with its dates, lengths and team. The team names
/// people by their place in <see cref="SqlExport.People"/>, never by the export's own numbers.
/// </summary>
/// <param name="SurveyPath">
/// The survey's path; empty for a centreline outside every named survey, which is the whole project's.
/// </param>
public sealed record SqlSession(
    string SurveyPath,
    string? SurveyTitle,
    string? Title,
    DateOnly? TopoDate,
    DateOnly? ExploDate,
    decimal? LengthM,
    decimal? SurfaceLengthM,
    decimal? DuplicateLengthM,
    IReadOnlyList<int> Topo,
    IReadOnlyList<int> Explo);

/// <summary>What an export says about its people and sessions; the numbers it joined its rows by are gone.</summary>
public sealed record SqlExport(IReadOnlyList<SqlSurvey> Surveys, IReadOnlyList<SqlSession> Sessions, IReadOnlyList<SqlPerson> People);

/// <summary>An export read whole, or the code it was refused with; never both, never a part.</summary>
public sealed record SqlExportResult(SqlExport? Export, string? Code)
{
    public static SqlExportResult Refused(string code) => new(null, code);
}

/// <summary>
/// How much of an export is read before it is refused. Not options: what bounds the work on a file
/// a committer wrote, each in one place.
/// </summary>
/// <remarks>
/// The file's limit is high because the stations and shots — most of a large system's export, and
/// dropped cheaply — would otherwise refuse exactly the projects that most need the reading; the
/// row limits and the time budget are what bound the work.
/// </remarks>
public sealed record SqlExportLimits
{
    public static SqlExportLimits Default { get; } = new();

    /// <summary>The time a reading may take, parse and the evidence's replacement together.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    public long MaxBytes { get; init; } = 512L * 1024 * 1024;

    public int MaxSurveys { get; init; } = 20_000;

    public int MaxCentrelines { get; init; } = 50_000;

    public int MaxPeople { get; init; } = 10_000;

    /// <summary>Surveyor and explorer rows together.</summary>
    public int MaxTeamRows { get; init; } = 500_000;

    /// <summary>The longest value of a kept row as written, in characters: a longer one refuses the file rather than being cut.</summary>
    public int MaxValueLength { get; init; } = 1_000;

    /// <summary>The deepest a survey sits in its tree.</summary>
    public int MaxDepth { get; init; } = 64;

    /// <summary>The longest survey path kept; the evidence's column holds no more.</summary>
    public int MaxPathLength { get; init; } = 400;

    /// <summary>The longest title kept; the evidence's column holds no more.</summary>
    public int MaxTitleLength { get; init; } = 400;

    /// <summary>The longest whole name of a person — given name, a space and surname — the evidence keys a name by.</summary>
    public int MaxNameLength { get; init; } = 199;
}

/// <summary>
/// Reads the SQL export Therion writes of a project for what only it says: the surveys' names and
/// titles, their sessions — dates, lengths — and who surveyed and explored in each.
/// </summary>
/// <remarks>
/// <para>
/// The file comes from a linked repository, whose committers can make it anything. It is text to be
/// read, never statements to run. One scanner reads the whole file, and finds where a statement ends
/// by its tokens, never by its lines: a quoted title may hold a semicolon or a line break, and text
/// after it that looks like another statement is still inside the string. So the strings of every
/// statement are scanned, and the values of five tables only are kept — <c>SURVEY</c>,
/// <c>CENTRELINE</c>, <c>PERSON</c>, <c>TOPO</c> and <c>EXPLO</c>. The stations, shots, flags and map
/// tables, where the coordinates are, are scanned past and nothing of them is converted or kept.
/// </para>
/// <para>
/// What the compiler writes, as a compile of an invented project showed: each statement is
/// <c>insert into NAME values (…);</c> with the values in the order of the table's columns, strings
/// in single quotes with a quote doubled, <c>NULL</c> for nothing, dates as <c>'YYYY-MM-DD'</c>. The
/// survey tree has an unnamed root whose parent is 0, which holds the centrelines a project writes
/// outside every survey and is all the tree there is of a project that names none; each survey's own full name is written child
/// first, and is not trusted — a path is built by walking the parents. Every survey has a centreline
/// of its own with no length and nobody in it, which is no session.
/// </para>
/// <para>
/// A file that breaks any rule is refused whole with a code: what was partly read is never
/// answered. Every walk is bounded, so neither a cycle nor a deep tree runs long.
/// </para>
/// </remarks>
public static class TherionSqlExport
{
    // How many characters are scanned between two looks at the budget.
    private const int BudgetStride = 4096;

    private const decimal AbsurdLengthM = 1_000_000m;

    private static readonly string[] KeptTables = ["SURVEY", "CENTRELINE", "PERSON", "TOPO", "EXPLO"];

    /// <summary>
    /// Reads <paramref name="utf8"/> once, forwards only, as strict UTF-8. Stops at the first
    /// refusal; answers either the whole export or a code.
    /// </summary>
    /// <param name="utf8">The file.</param>
    /// <param name="limits">How much is read before the file is refused.</param>
    /// <param name="budget">Cancelled when the reading has taken too long: the file is then refused as too slow.</param>
    public static SqlExportResult Parse(Stream utf8, SqlExportLimits limits, CancellationToken budget)
    {
        ArgumentNullException.ThrowIfNull(utf8);
        ArgumentNullException.ThrowIfNull(limits);
        var counted = new CountingStream(utf8, limits.MaxBytes);
        using var reader = new StreamReader(
            counted, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: false, bufferSize: 65_536, leaveOpen: true);
        var rows = new Rows(limits);
        try
        {
            var scanner = new Scanner(reader, limits.MaxValueLength + 1, budget);
            var code = ReadStatements(scanner, rows, limits);
            return code is not null ? SqlExportResult.Refused(code) : rows.Build();
        }
        catch (DecoderFallbackException)
        {
            return SqlExportResult.Refused(DataOutCodes.Data.ExportUnreadable);
        }
        catch (TooLargeException)
        {
            return SqlExportResult.Refused(DataOutCodes.Data.ExportTooLarge);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        {
            return SqlExportResult.Refused(DataOutCodes.Data.ExportTooSlow);
        }
    }

    /// <summary>Every statement of the file, its rows kept for the five tables; a code when the file is refused.</summary>
    private static string? ReadStatements(Scanner scanner, Rows rows, SqlExportLimits limits)
    {
        while (true)
        {
            var first = scanner.Next();
            if (first.Kind == TokenKind.End)
            {
                return rows.Any ? null : DataOutCodes.Data.ExportEmpty;
            }

            if (first.Kind == TokenKind.Refused)
            {
                return DataOutCodes.Data.ExportUnreadable;
            }

            if (first.Kind == TokenKind.Semicolon)
            {
                continue;
            }

            // insert into NAME values ( … ) ; — any token read past the statement's own end is a
            // refusal or the end of the statement, and is answered as such.
            string? table = null;
            var last = first;
            if (first.IsWord("insert"))
            {
                last = scanner.Next();
                if (last.IsWord("into"))
                {
                    last = scanner.Next();
                    if (last.Kind == TokenKind.Word)
                    {
                        table = KeptTables.FirstOrDefault(t => string.Equals(t, last.Text, StringComparison.OrdinalIgnoreCase));
                    }
                }
            }

            if (last.Kind == TokenKind.Refused)
            {
                return DataOutCodes.Data.ExportUnreadable;
            }

            if (last.Kind is TokenKind.Semicolon or TokenKind.End)
            {
                continue;
            }

            if (table is null)
            {
                // Any other statement, of any table: scanned to its end, strings and all, and dropped.
                if (scanner.SkipStatement() is { } skipped)
                {
                    return skipped;
                }

                continue;
            }

            var values = ReadValues(scanner, limits);
            if (values is null)
            {
                return DataOutCodes.Data.ExportUnreadable;
            }

            if (rows.Add(table, values) is { } refused)
            {
                return refused;
            }
        }
    }

    /// <summary>The values of one kept row: <c>values ( v, … ) ;</c>; null when the statement is not that.</summary>
    private static List<Value>? ReadValues(Scanner scanner, SqlExportLimits limits)
    {
        if (!scanner.Next().IsWord("values") || scanner.Next().Kind != TokenKind.Open)
        {
            return null;
        }

        var values = new List<Value>();
        while (true)
        {
            var token = scanner.Next();
            var negative = false;
            if (token.Kind == TokenKind.Minus)
            {
                negative = true;
                token = scanner.Next();
                if (token.Kind != TokenKind.Number)
                {
                    return null;
                }
            }

            switch (token.Kind)
            {
                case TokenKind.String or TokenKind.Number when token.Text.Length > limits.MaxValueLength:
                    return null;
                case TokenKind.String:
                    values.Add(Value.OfText(token.Text));
                    break;
                case TokenKind.Number:
                    values.Add(Value.OfNumber(negative ? "-" + token.Text : token.Text));
                    break;
                case TokenKind.Word when token.IsWord("NULL"):
                    values.Add(Value.Null);
                    break;
                default:
                    return null;
            }

            var after = scanner.Next();
            if (after.Kind == TokenKind.Comma)
            {
                continue;
            }

            if (after.Kind != TokenKind.Close)
            {
                return null;
            }

            var end = scanner.Next();
            return end.Kind is TokenKind.Semicolon or TokenKind.End ? values : null;
        }
    }

    private enum TokenKind
    {
        End,
        Refused,
        Word,
        Number,
        String,
        Open,
        Close,
        Comma,
        Semicolon,
        Minus,
        Other,
    }

    private readonly record struct Token(TokenKind Kind, string Text)
    {
        public bool IsWord(string word) => Kind == TokenKind.Word && string.Equals(Text, word, StringComparison.OrdinalIgnoreCase);
    }

    private readonly record struct Value(bool IsNull, bool IsText, string Text)
    {
        public static Value Null => new(true, false, "");

        public static Value OfText(string text) => new(false, true, text);

        public static Value OfNumber(string text) => new(false, false, text);
    }

    /// <summary>The one tokenizer of the file: words, numbers, quoted strings and punctuation, over a reader that goes forwards only.</summary>
    /// <remarks>
    /// A token's text is held only up to <paramref name="longest"/> characters: the rest is read
    /// through and dropped, so a value too long to keep is answered at that length — longer than the
    /// limit, and refused as such — rather than built whole first. A file may hold one string of
    /// hundreds of megabytes; it costs the reading its time, never its size in memory.
    /// </remarks>
    private sealed class Scanner(TextReader reader, int longest, CancellationToken budget)
    {
        private readonly StringBuilder text = new();
        private int sinceLook;

        // While a statement that is dropped is scanned, its strings and words are read and none is held.
        private bool holding = true;

        /// <summary>The next token; a refusal for U+0000 or a string not closed.</summary>
        public Token Next()
        {
            int c;
            do
            {
                c = Read();
                if (c == 0)
                {
                    return new Token(TokenKind.Refused, "");
                }
            }
            while (c >= 0 && (char.IsWhiteSpace((char)c) || c == '﻿'));

            if (c < 0)
            {
                return new Token(TokenKind.End, "");
            }

            var ch = (char)c;
            switch (ch)
            {
                case '\'':
                    return ReadString();
                case '(':
                    return new Token(TokenKind.Open, "(");
                case ')':
                    return new Token(TokenKind.Close, ")");
                case ',':
                    return new Token(TokenKind.Comma, ",");
                case ';':
                    return new Token(TokenKind.Semicolon, ";");
                case '-':
                    return new Token(TokenKind.Minus, "-");
            }

            if (char.IsAsciiLetter(ch) || ch == '_')
            {
                return ReadWhile(ch, TokenKind.Word, x => char.IsAsciiLetterOrDigit(x) || x == '_');
            }

            if (char.IsAsciiDigit(ch) || ch == '.')
            {
                return ReadWhile(ch, TokenKind.Number, x => char.IsAsciiDigit(x) || x is '.' or 'e' or 'E' or '+');
            }

            return new Token(TokenKind.Other, ch.ToString());
        }

        /// <summary>Scans past the rest of a statement, strings and all; a code when the file is refused there.</summary>
        public string? SkipStatement()
        {
            holding = false;
            try
            {
                while (true)
                {
                    var token = Next();
                    switch (token.Kind)
                    {
                        case TokenKind.Semicolon or TokenKind.End:
                            return null;
                        case TokenKind.Refused:
                            return DataOutCodes.Data.ExportUnreadable;
                    }
                }
            }
            finally
            {
                holding = true;
            }
        }

        private Token ReadString()
        {
            text.Clear();
            while (true)
            {
                var c = Read();
                if (c <= 0)
                {
                    // The end of the file inside a string, or U+0000 in one.
                    return new Token(TokenKind.Refused, "");
                }

                if (c == '\'')
                {
                    if (reader.Peek() == '\'')
                    {
                        Read();
                        Hold('\'');
                        continue;
                    }

                    return new Token(TokenKind.String, text.ToString());
                }

                Hold((char)c);
            }
        }

        private Token ReadWhile(char first, TokenKind kind, Func<char, bool> takes)
        {
            text.Clear();
            Hold(first);
            while (reader.Peek() is var next and >= 0 && takes((char)next))
            {
                Hold((char)Read());
            }

            return new Token(kind, text.ToString());
        }

        /// <summary>Adds a character to the token's text while the token is held and not past the longest.</summary>
        private void Hold(char c)
        {
            if (holding && text.Length < longest)
            {
                text.Append(c);
            }
        }

        private int Read()
        {
            if (++sinceLook >= BudgetStride)
            {
                sinceLook = 0;
                budget.ThrowIfCancellationRequested();
            }

            return reader.Read();
        }
    }

    /// <summary>The kept rows, indexed by the export's own numbers until the result is built and the numbers are dropped.</summary>
    private sealed class Rows(SqlExportLimits limits)
    {
        private readonly Dictionary<long, (long Parent, string Name, string? Title)> surveys = [];
        private readonly Dictionary<long, (long Survey, string? Title, DateOnly? Topo, DateOnly? Explo, decimal? Length, decimal? Surface, decimal? Duplicate)> centrelines = [];
        private readonly Dictionary<long, SqlPerson> people = [];
        private readonly Dictionary<long, int> depths = [];
        private readonly HashSet<(long Person, long Centreline)> topo = [];
        private readonly HashSet<(long Person, long Centreline)> explo = [];
        private int teamRows;

        public bool Any => surveys.Count + centrelines.Count + people.Count + topo.Count + explo.Count > 0;

        /// <summary>Adds a row of <paramref name="table"/>; a code when the row or its count refuses the file.</summary>
        public string? Add(string table, List<Value> values)
        {
            switch (table)
            {
                case "SURVEY":
                    if (values.Count != 5 || Whole(values[0]) is not { } id || Whole(values[1]) is not { } parent
                        || Text(values[2]) is not { } name || !TextOrNull(values[3], out _) || !TextOrNull(values[4], out var title))
                    {
                        return DataOutCodes.Data.ExportUnreadable;
                    }

                    if (surveys.Count >= limits.MaxSurveys)
                    {
                        return DataOutCodes.Data.ExportTooLarge;
                    }

                    var keptTitle = Kept(title);
                    if (keptTitle?.Length > limits.MaxTitleLength || !surveys.TryAdd(id, (parent, Kept(name) ?? "", keptTitle)))
                    {
                        return DataOutCodes.Data.ExportUnreadable;
                    }

                    return null;
                case "CENTRELINE":
                    if (values.Count != 8 || Whole(values[0]) is not { } centreline || Whole(values[1]) is not { } survey
                        || !TextOrNull(values[2], out var centrelineTitle) || !TextOrNull(values[3], out var topoDate)
                        || !TextOrNull(values[4], out var exploDate)
                        || !NumberOrNull(values[5], out var length) || !NumberOrNull(values[6], out var surface)
                        || !NumberOrNull(values[7], out var duplicate))
                    {
                        return DataOutCodes.Data.ExportUnreadable;
                    }

                    if (centrelines.Count >= limits.MaxCentrelines)
                    {
                        return DataOutCodes.Data.ExportTooLarge;
                    }

                    var keptCentrelineTitle = Kept(centrelineTitle);
                    if (keptCentrelineTitle?.Length > limits.MaxTitleLength
                        || !centrelines.TryAdd(centreline, (survey, keptCentrelineTitle, Date(topoDate), Date(exploDate), length, surface, duplicate)))
                    {
                        return DataOutCodes.Data.ExportUnreadable;
                    }

                    return null;
                case "PERSON":
                    if (values.Count != 3 || Whole(values[0]) is not { } person
                        || !TextOrNull(values[1], out var given) || !TextOrNull(values[2], out var surname))
                    {
                        return DataOutCodes.Data.ExportUnreadable;
                    }

                    if (people.Count >= limits.MaxPeople)
                    {
                        return DataOutCodes.Data.ExportTooLarge;
                    }

                    var keptGiven = Kept(given);
                    var keptSurname = Kept(surname);
                    if ((keptGiven?.Length ?? 0) + 1 + (keptSurname?.Length ?? 0) > limits.MaxNameLength
                        || !people.TryAdd(person, new SqlPerson(keptGiven, keptSurname)))
                    {
                        return DataOutCodes.Data.ExportUnreadable;
                    }

                    return null;
                default:
                    if (values.Count != 2 || Whole(values[0]) is not { } member || Whole(values[1]) is not { } of)
                    {
                        return DataOutCodes.Data.ExportUnreadable;
                    }

                    if (++teamRows > limits.MaxTeamRows)
                    {
                        return DataOutCodes.Data.ExportTooLarge;
                    }

                    (table == "TOPO" ? topo : explo).Add((member, of));
                    return null;
            }
        }

        /// <summary>The export with its numbers joined and dropped; refused when they do not join.</summary>
        public SqlExportResult Build()
        {
            var paths = new Dictionary<long, string>(surveys.Count);
            foreach (var id in surveys.Keys)
            {
                if (PathOf(id, paths) is null)
                {
                    return SqlExportResult.Refused(DataOutCodes.Data.ExportUnreadable);
                }
            }

            // People by the export's numbers, in the order of those numbers, each given its place.
            var personIds = people.Keys.Order().ToList();
            var place = personIds.Select((id, i) => (id, i)).ToDictionary(p => p.id, p => p.i);
            if (topo.Concat(explo).Any(t => !place.ContainsKey(t.Person) || !centrelines.ContainsKey(t.Centreline)))
            {
                return SqlExportResult.Refused(DataOutCodes.Data.ExportUnreadable);
            }

            var topoOf = topo.ToLookup(t => t.Centreline, t => place[t.Person]);
            var exploOf = explo.ToLookup(t => t.Centreline, t => place[t.Person]);
            var sessions = new List<SqlSession>();
            foreach (var (id, row) in centrelines.OrderBy(c => c.Key))
            {
                if (!surveys.TryGetValue(row.Survey, out var survey))
                {
                    return SqlExportResult.Refused(DataOutCodes.Data.ExportUnreadable);
                }

                var team = topoOf[id].Distinct().Order().ToList();
                var explorers = exploOf[id].Distinct().Order().ToList();

                // Every survey has a centreline of its own that nothing was surveyed in.
                if (team.Count == 0 && explorers.Count == 0 && (row.Length ?? 0) == 0)
                {
                    continue;
                }

                sessions.Add(new SqlSession(
                    paths[row.Survey], survey.Title, row.Title, row.Topo, row.Explo, row.Length, row.Surface, row.Duplicate, team, explorers));
            }

            var kept = surveys
                .Where(s => paths[s.Key].Length > 0)
                .Select(s => new SqlSurvey(paths[s.Key], s.Value.Title))
                .DistinctBy(s => s.Path, StringComparer.Ordinal)
                .OrderBy(s => s.Path, StringComparer.Ordinal)
                .ToList();
            return new SqlExportResult(new SqlExport(kept, sessions, [.. personIds.Select(id => people[id])]), null);
        }

        /// <summary>
        /// The survey's path, root first: walked up its parents at most as deep as the tree may be,
        /// with the surveys walked kept, so a cycle or a chain that leaves the table is a refusal
        /// and not a loop. Null when it is refused.
        /// </summary>
        private string? PathOf(long id, Dictionary<long, string> paths)
        {
            var chain = new List<long>();
            var walked = new HashSet<long>();
            var at = id;
            string prefix;
            var above = 0;
            while (true)
            {
                if (paths.TryGetValue(at, out var known))
                {
                    prefix = known;
                    above = depths[at];
                    break;
                }

                if (!surveys.TryGetValue(at, out var survey) || !walked.Add(at) || chain.Count >= limits.MaxDepth)
                {
                    return null;
                }

                chain.Add(at);

                // The root: the compiler writes its parent as 0; a tree whose root is its own parent is read the same.
                if (survey.Parent == 0 || survey.Parent == at)
                {
                    prefix = "";
                    break;
                }

                at = survey.Parent;
            }

            // A walk stops at a survey already placed, so the depth is counted from that survey's own.
            if (above + chain.Count > limits.MaxDepth)
            {
                return null;
            }

            for (var i = chain.Count - 1; i >= 0; i--)
            {
                depths[chain[i]] = above + chain.Count - i;
                var name = surveys[chain[i]].Name;
                prefix = name.Length == 0 ? prefix : prefix.Length == 0 ? name : prefix + "." + name;
                if (prefix.Length > limits.MaxPathLength)
                {
                    return null;
                }

                paths[chain[i]] = prefix;
            }

            return paths[id];
        }

        private static long? Whole(Value value) =>
            !value.IsNull && !value.IsText && long.TryParse(value.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole)
                ? whole
                : null;

        private static string? Text(Value value) => value.IsText ? value.Text : null;

        private static bool TextOrNull(Value value, out string? text)
        {
            text = value.IsText ? value.Text : null;
            return value.IsNull || value.IsText;
        }

        private static bool NumberOrNull(Value value, out decimal? number)
        {
            number = null;
            if (value.IsNull)
            {
                return true;
            }

            if (value.IsText)
            {
                return false;
            }

            // A number the file wrote that is not plausible as a length is kept as no length.
            if (decimal.TryParse(value.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                && parsed >= 0 && parsed < AbsurdLengthM)
            {
                number = Math.Round(parsed, 2, MidpointRounding.AwayFromZero);
            }

            return true;
        }

        private static DateOnly? Date(string? text) =>
            text is not null && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date
                : null;

        /// <summary>A name or title as it is kept: controls and format characters — bidirectional overrides among them — taken out, trimmed; null when nothing is left.</summary>
        private static string? Kept(string? text)
        {
            if (text is null)
            {
                return null;
            }

            var builder = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                if (char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format
                    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate))
                {
                    builder.Append(c);
                }
            }

            var kept = builder.ToString().Trim();
            return kept.Length == 0 ? null : kept;
        }
    }

    private sealed class TooLargeException : Exception
    {
    }

    /// <summary>A stream read forwards only that refuses to give more than its limit.</summary>
    private sealed class CountingStream(Stream inner, long limit) : Stream
    {
        private long read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => read;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            read += n;
            if (read > limit)
            {
                throw new TooLargeException();
            }

            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
