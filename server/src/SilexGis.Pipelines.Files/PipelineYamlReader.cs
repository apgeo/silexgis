// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers;
using System.Text;
using System.Text.Unicode;
using System.Text.Json.Nodes;
using SilexGis.Domain.Pipelines;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace SilexGis.Infrastructure.Pipelines.Planning;

/// <summary>A pipeline file read: its JSON, where each node was, and the source text of every plain scalar that did not become text.</summary>
/// <param name="Root">The file as JSON, members in the file's order; null when it was refused.</param>
/// <param name="Positions">Where each node starts, by JSON pointer.</param>
/// <param name="PlainScalars">The source text of every plain scalar that became null, a boolean or a number, by pointer.</param>
/// <param name="Problem">Why the file was refused; null when it was not.</param>
/// <param name="Events">How many parser events were read: a refused file stops the walk where the refusal was found.</param>
public sealed record PipelineYamlDocument(
    JsonObject? Root,
    FilePositions Positions,
    IReadOnlyDictionary<string, string> PlainScalars,
    PipelineProblem? Problem,
    int Events);

/// <summary>
/// Reads a repository's pipeline file into JSON, accepting only the small part of YAML a pipeline
/// file needs: one document, a mapping at its root, plain text keys, and no anchors, aliases, tags,
/// merge keys or directives.
/// </summary>
/// <remarks>
/// <para>
/// The file is somebody's repository, read inside the transaction that holds the run's lock, so
/// every limit is one on the reader's time as much as on the file. The caps on depth, nodes, a
/// list's items and a scalar's length are checked on each parser event before the next is pulled;
/// nothing is collected first. A walk that buffered events would let 130,000 opening brackets inside
/// the size limit cost a minute; this one stops at the seventeenth. The cap on a list's items is
/// for the validator after it: the schema's checks of a list grow with its length, and nothing in a
/// pipeline file has more than 32 items, so a list of thousands is refused here rather than
/// evaluated there.
/// </para>
/// <para>
/// Positions and the plain scalars' texts are kept by JSON pointer, so their memory is the number
/// of nodes times the length of a pointer: at most 5,000 nodes, sixteen levels deep, with keys of up
/// to a hundred characters — some tens of MiB in the worst file, freed when the run is planned.
/// </para>
/// <para>
/// Three things are refused on the text rather than from the parser's events, because the events do
/// not show them: a directive (an unknown <c>%FOO</c> yields no event at all, and a <c>%TAG</c>
/// restating the default handle cannot be told from none), and the characters the parser takes for
/// line breaks where a YAML 1.2 editor sees none (U+2028, U+2029, U+0085) — a key could otherwise
/// hide in what a diff shows as one line. A byte-order mark is stripped here, since the parser
/// would make it part of the first key.
/// </para>
/// <para>
/// The walker tracks for itself whether a scalar is a key — in a mapping, events alternate key and
/// value — because the parser's own flag is false for the key of a single-pair flow mapping and for
/// an empty key. A tag is any tag at all, the non-specific <c>!</c> included, whatever the
/// parser's implicit flags say. It stops at the first problem: once a construct is refused, what
/// follows cannot be read with certainty.
/// </para>
/// </remarks>
public static class PipelineYamlReader
{
    public const int MaxBytes = PipelineFile.MaxBytes;

    public const int MaxDepth = 16;

    public const int MaxNodes = 5_000;

    public const int MaxScalarBytes = 16_384;

    public const int MaxKeyLength = 100;

    /// <summary>The most items one list may have: twice anything the file's schema allows.</summary>
    public const int MaxItems = 64;

    public static PipelineYamlDocument Read(ReadOnlyMemory<byte> file)
    {
        var bytes = file.Span;
        if (bytes.Length > MaxBytes)
        {
            return Refused(PipelineFile.TooLarge, $"The pipeline file is larger than {MaxBytes / 1024} KiB.", null, 0);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])
            || bytes.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0xFE, 0xFF]))
        {
            return Refused(PipelineFile.Encoding, "The pipeline file is UTF-16 or UTF-32; it must be UTF-8.", (1, 1), 0);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            bytes = bytes[3..];
        }

        // Decoded strictly: an ill-formed sequence refuses the file, and what decoded before it
        // says where it is.
        var chars = new char[bytes.Length];
        var status = Utf8.ToUtf16(bytes, chars, out _, out var written, replaceInvalidSequences: false, isFinalBlock: true);
        if (status != OperationStatus.Done)
        {
            var good = new string(chars, 0, written);
            return Refused(PipelineFile.Encoding, "The pipeline file is not valid UTF-8.", Position(good, good.Length), 0);
        }

        var text = new string(chars, 0, written);
        if (RefusedCharacter(text) is { } refused)
        {
            return Refused(
                PipelineFile.Encoding,
                $"The pipeline file holds the character U+{(int)text[refused]:X4}, which is not accepted.",
                Position(text, refused),
                0);
        }

        if (DirectiveLine(text) is { } directive)
        {
            return Refused(PipelineFile.Directive, "The pipeline file has a YAML directive (a line that starts with '%').", (directive, 1), 0);
        }

        return new Walker(text).Walk();
    }

    /// <summary>
    /// The index of the first character the reader refuses: a control character other than tab, line
    /// feed and carriage return; C1 controls, U+0085 among them; U+2028 and U+2029; and a
    /// byte-order mark anywhere (the one at the start was stripped before decoding).
    /// </summary>
    private static int? RefusedCharacter(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is <= '\u0008' or '\u000B' or '\u000C' or (>= '\u000E' and <= '\u001F') or (>= '\u007F' and <= '\u009F')
                or '\u2028' or '\u2029' or '\uFEFF')
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>The first line, from 1, whose first character is '%'; null when there is none.</summary>
    private static int? DirectiveLine(string text)
    {
        var line = 1;
        var atStart = true;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (atStart && c == '%')
            {
                return line;
            }

            atStart = false;
            if (c == '\n' || (c == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
            {
                line++;
                atStart = true;
            }
        }

        return null;
    }

    /// <summary>The line and column, from 1, of the character at <paramref name="index"/>, counting line breaks as the parser does.</summary>
    private static (int Line, int Column) Position(string text, int index)
    {
        var line = 1;
        var column = 1;
        for (var i = 0; i < index && i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\n' || (c == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
            {
                line++;
                column = 1;
            }
            else if (c != '\r')
            {
                column++;
            }
        }

        return (line, column);
    }

    private static PipelineYamlDocument Refused(string code, string message, (int Line, int Column)? at, int events) =>
        new(null, new FilePositions(), new Dictionary<string, string>(), new PipelineProblem(code, message, at?.Line, at?.Column), events);

    private sealed class Frame(JsonNode container, string pointer)
    {
        public JsonNode Container { get; } = container;

        public string Pointer { get; } = pointer;

        /// <summary>For a mapping: the key read and waiting for its value; null when a key is due next.</summary>
        public string? PendingKey { get; set; }

        public Mark PendingKeyMark { get; set; } = Mark.Empty;

        public HashSet<string> Keys { get; } = new(StringComparer.Ordinal);

        public bool IsMapping => Container is JsonObject;
    }

    private sealed class Walker(string text)
    {
        private readonly Stack<Frame> stack = new();
        private readonly FilePositions positions = new();
        private readonly Dictionary<string, string> plain = new(StringComparer.Ordinal);
        private int events;
        private int nodes;
        private int documents;
        private JsonObject? root;
        private bool rootSeen;

        public PipelineYamlDocument Walk()
        {
            var parser = new Parser(new StringReader(text));
            try
            {
                while (parser.MoveNext())
                {
                    events++;
                    if (Take(parser.Current!) is { } problem)
                    {
                        return new PipelineYamlDocument(null, new FilePositions(), new Dictionary<string, string>(), problem, events);
                    }
                }
            }
            catch (YamlException e)
            {
                return new PipelineYamlDocument(
                    null,
                    new FilePositions(),
                    new Dictionary<string, string>(),
                    new PipelineProblem(PipelineFile.Syntax, "The pipeline file is not valid YAML here.", Line(e.Start), Column(e.Start)),
                    events);
            }

            if (root is null)
            {
                return new PipelineYamlDocument(
                    null, new FilePositions(), new Dictionary<string, string>(),
                    new PipelineProblem(PipelineFile.NotAMapping, "The pipeline file is empty; it must be a mapping of keys to values.", 1, 1),
                    events);
            }

            return new PipelineYamlDocument(root, positions, plain, null, events);
        }

        private PipelineProblem? Take(ParsingEvent current)
        {
            switch (current)
            {
                case StreamStart or StreamEnd or DocumentEnd:
                    return null;
                case DocumentStart start:
                    if (++documents > 1)
                    {
                        return At(PipelineFile.MultipleDocuments, "The pipeline file holds a second YAML document.", start.Start);
                    }

                    // A directive cannot reach this far: every line that starts with '%' was refused
                    // on the text before the parser saw it.
                    return null;
                case MappingEnd or SequenceEnd:
                    stack.Pop();
                    return null;
                case AnchorAlias alias:
                    return At(PipelineFile.Alias, "The pipeline file uses a YAML alias ('*'), which is not accepted.", alias.Start);
                case NodeEvent node:
                    return Node(node);
                default:
                    return At(PipelineFile.Syntax, "The pipeline file holds something this reader does not take.", current.Start);
            }
        }

        private PipelineProblem? Node(NodeEvent node)
        {
            if (++nodes > MaxNodes)
            {
                return At(PipelineFile.TooLarge, $"The pipeline file has more than {MaxNodes} values.", node.Start);
            }

            if (!node.Anchor.IsEmpty)
            {
                return At(PipelineFile.Anchor, "The pipeline file uses a YAML anchor ('&'), which is not accepted.", node.Start);
            }

            if (!node.Tag.IsEmpty)
            {
                return At(PipelineFile.Tag, "The pipeline file uses a YAML tag ('!'), which is not accepted.", node.Start);
            }

            if (node is Scalar scalar && Encoding.UTF8.GetByteCount(scalar.Value) > MaxScalarBytes)
            {
                return At(PipelineFile.ScalarTooLong, $"The pipeline file holds a value longer than {MaxScalarBytes / 1024} KiB.", node.Start);
            }

            if (!rootSeen)
            {
                rootSeen = true;
                if (node is not MappingStart)
                {
                    // A document with no content is an empty scalar, which the parser places past the
                    // end of the line after the marker, where the file has no character: it is the
                    // file's beginning that is not a mapping.
                    return node is Scalar { Value.Length: 0, Style: ScalarStyle.Plain }
                        ? new PipelineProblem(PipelineFile.NotAMapping, "The pipeline file must be a mapping of keys to values.", 1, 1)
                        : At(PipelineFile.NotAMapping, "The pipeline file must be a mapping of keys to values.", node.Start);
                }

                root = new JsonObject();
                positions.Set("", new FilePosition(Line(node.Start), Column(node.Start)));
                stack.Push(new Frame(root, ""));
                return null;
            }

            var parent = stack.Peek();
            if (parent.IsMapping && parent.PendingKey is null)
            {
                return Key(parent, node);
            }

            string pointer;
            FilePosition position;
            if (parent.IsMapping)
            {
                pointer = JsonPointers.Append(parent.Pointer, parent.PendingKey!);
                position = new FilePosition(Line(node.Start), Column(node.Start), Line(parent.PendingKeyMark), Column(parent.PendingKeyMark));
            }
            else
            {
                var count = ((JsonArray)parent.Container).Count;
                if (count >= MaxItems)
                {
                    return At(PipelineFile.TooLarge, $"The pipeline file has a list of more than {MaxItems} items.", node.Start);
                }

                pointer = JsonPointers.Append(parent.Pointer, count);
                position = new FilePosition(Line(node.Start), Column(node.Start));
            }

            JsonNode? value;
            switch (node)
            {
                case Scalar text:
                    if (!TryValue(text, pointer, out value))
                    {
                        return At(PipelineFile.NumberRange, "The pipeline file holds a number outside the range a pipeline file accepts.", node.Start);
                    }

                    break;
                case MappingStart or SequenceStart:
                    if (stack.Count >= MaxDepth)
                    {
                        return At(PipelineFile.TooDeep, $"The pipeline file nests more than {MaxDepth} levels deep.", node.Start);
                    }

                    value = node is MappingStart ? new JsonObject() : new JsonArray();
                    break;
                default:
                    return At(PipelineFile.Syntax, "The pipeline file holds something this reader does not take.", node.Start);
            }

            positions.Set(pointer, position);
            if (parent.Container is JsonObject members)
            {
                members.Add(parent.PendingKey!, value);
                parent.PendingKey = null;
            }
            else
            {
                ((JsonArray)parent.Container).Add(value);
            }

            if (value is JsonObject or JsonArray)
            {
                stack.Push(new Frame(value, pointer));
            }

            return null;
        }

        private PipelineProblem? Key(Frame mapping, NodeEvent node)
        {
            if (node is not Scalar key)
            {
                return At(PipelineFile.ComplexKey, "The pipeline file uses a mapping or a list as a key.", node.Start);
            }

            if (key.Value.Length > MaxKeyLength)
            {
                return At(PipelineFile.ComplexKey, $"The pipeline file has a key longer than {MaxKeyLength} characters.", node.Start);
            }

            if (key.Value == "<<")
            {
                return At(PipelineFile.MergeKey, "The pipeline file uses the merge key '<<', which is not accepted.", node.Start);
            }

            if (!mapping.Keys.Add(key.Value))
            {
                return At(PipelineFile.DuplicateKey, $"The key '{PipelineFile.Quote(key.Value)}' is given twice in one mapping.", node.Start);
            }

            mapping.PendingKey = key.Value;
            mapping.PendingKeyMark = node.Start;
            return null;
        }

        /// <summary>The scalar's JSON value; false when it is a number out of range. Only a plain scalar is resolved.</summary>
        private bool TryValue(Scalar scalar, string pointer, out JsonNode? value)
        {
            value = null;
            if (scalar.Style != ScalarStyle.Plain)
            {
                value = JsonValue.Create(scalar.Value);
                return true;
            }

            var resolved = YamlCoreSchema.Resolve(scalar.Value);
            switch (resolved.Kind)
            {
                case YamlScalarKind.Text:
                    value = JsonValue.Create(scalar.Value);
                    return true;
                case YamlScalarKind.OutOfRange:
                    return false;
                default:
                    plain[pointer] = scalar.Value;
                    value = resolved.Value;
                    return true;
            }
        }

        private static PipelineProblem At(string code, string message, Mark mark) => new(code, message, Line(mark), Column(mark));

        private static int Line(Mark mark) => (int)Math.Min(mark.Line, int.MaxValue);

        private static int Column(Mark mark) => (int)Math.Min(mark.Column, int.MaxValue);
    }
}
