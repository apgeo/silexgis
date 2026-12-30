// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SilexGis.Domain.Pipelines;

/// <summary>
/// Writes a link's settings as the text of a pipeline file, for somebody to commit to their
/// repository by hand.
/// </summary>
/// <remarks>
/// <para>
/// Block YAML, written for the pipeline file's closed shape: mappings and lists in block style,
/// every text in double quotes with JSON's escapes — which are also YAML's — so no text can be read
/// back as a number, a boolean, a comment or the start of a list, whatever it holds. Keys are
/// written bare only when they are plain names; any other key is quoted the same way. The members
/// come in the order a person writes the file in, not the stored document's.
/// </para>
/// <para>
/// A file meant to be committed is often committed to a public repository, so its first line names
/// the schema's public address — the same on every installation, the schema being part of a
/// release — and never an installation's own, which answers only a signed-in session. While no
/// public copy is served, the line is left out.
/// </para>
/// </remarks>
public static class PipelineFileWriter
{
    /// <summary>
    /// The public address of the pipeline file's schema, the same on every installation; null while
    /// no public copy is served. Read-only rather than a constant: a null constant breaks the
    /// dependency scan the architecture tests run over this assembly's fields.
    /// </summary>
    public static readonly string? PublicSchemaAddress = null;

    // The order a person writes the file in; members not named here follow, by name.
    private static readonly string[] Order =
    [
        "version", "kind", "extends", "inputs", "targets", "id", "thconfig", "scale", "everyCommit", "ownExports", "caveRecord", "length", "depth",
        "outputs", "export", "from-thconfig", "type", "format", "projection", "publish", "to", "title", "current", "overlay", "kind", "placement",
        "steps", "checks", "stages", "after-build", "after-publish", "scans", "uses", "scan", "target", "warn-over", "who", "needs", "with", "endpoint", "fail-on",
        "warn-on",
        "bind", "persons", "sessions", "entrances", "leads",
    ];

    /// <summary>The settings as a pipeline file, with the schema's public address on top when there is one.</summary>
    public static string Write(JsonObject document) => Write(document, PublicSchemaAddress);

    /// <summary>The settings as a pipeline file, naming <paramref name="schemaAddress"/> on top when it is given.</summary>
    public static string Write(JsonObject document, string? schemaAddress)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = new StringBuilder();
        if (schemaAddress is not null)
        {
            text.Append("# yaml-language-server: $schema=").Append(schemaAddress).Append('\n');
        }

        WriteMembers(text, document, 0);
        return text.ToString();
    }

    private static void WriteMembers(StringBuilder text, JsonObject members, int indent)
    {
        foreach (var (key, value) in Ordered(members))
        {
            text.Append(' ', indent).Append(Key(key)).Append(':');
            WriteValue(text, value, indent);
        }
    }

    /// <summary>A value after its key or its dash: a scalar on the same line, a mapping or a list on the lines below.</summary>
    private static void WriteValue(StringBuilder text, JsonNode? value, int indent)
    {
        switch (value)
        {
            case JsonObject { Count: 0 }:
                text.Append(" {}\n");
                break;
            case JsonObject members:
                text.Append('\n');
                WriteMembers(text, members, indent + 2);
                break;
            case JsonArray { Count: 0 }:
                text.Append(" []\n");
                break;
            case JsonArray items:
                text.Append('\n');
                foreach (var item in items)
                {
                    WriteItem(text, item, indent + 2);
                }

                break;
            default:
                text.Append(' ').Append(Scalar(value)).Append('\n');
                break;
        }
    }

    private static void WriteItem(StringBuilder text, JsonNode? item, int indent)
    {
        text.Append(' ', indent).Append('-');
        if (item is JsonObject { Count: > 0 } members)
        {
            // The first member on the dash's line, the rest aligned under it.
            var first = true;
            foreach (var (key, value) in Ordered(members))
            {
                if (first)
                {
                    text.Append(' ');
                    first = false;
                }
                else
                {
                    text.Append(' ', indent + 2);
                }

                text.Append(Key(key)).Append(':');
                WriteValue(text, value, indent + 2);
            }

            return;
        }

        WriteValue(text, item, indent);
    }

    private static IEnumerable<KeyValuePair<string, JsonNode?>> Ordered(JsonObject members) =>
        members.OrderBy(m => Array.IndexOf(Order, m.Key) is var at and >= 0 ? at : Order.Length)
            .ThenBy(m => m.Key, StringComparer.Ordinal);

    private static string Scalar(JsonNode? value) =>
        value switch
        {
            null => "null",
            JsonValue v => v.GetValueKind() switch
            {
                JsonValueKind.String => Quoted(v.GetValue<string>()),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Number => v.ToJsonString(),
                _ => "null",
            },
            _ => "null",
        };

    private static string Key(string key) => IsPlainKey(key) ? key : Quoted(key);

    private static bool IsPlainKey(string key) =>
        key.Length > 0 && char.IsAsciiLetter(key[0]) && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        && key is not ("true" or "false" or "null" or "yes" or "no" or "on" or "off" or "y" or "n");

    /// <summary>
    /// A text in double quotes: the quote and the backslash escaped, and every character that is not
    /// printable — controls, format characters, line and paragraph separators, a lone surrogate — as
    /// a <c>\u</c> escape, so the file shows on one line exactly what is in it.
    /// </summary>
    private static string Quoted(string text)
    {
        var quoted = new StringBuilder(text.Length + 2).Append('"');
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"' || c == '\\')
            {
                quoted.Append('\\').Append(c);
            }
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                quoted.Append(c).Append(text[++i]);
            }
            else if (Printable(c))
            {
                quoted.Append(c);
            }
            else
            {
                quoted.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            }
        }

        return quoted.Append('"').ToString();
    }

    private static bool Printable(char c) =>
        c >= ' ' && c != '\u007f'
        && CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse
            or UnicodeCategory.OtherNotAssigned);
}
