// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;

namespace SilexGis.Domain.Json;

/// <summary>
/// The one canonical form of a JSON value that a hash is taken over, so that two places that
/// compare parameters by hash — a scan recipe's step and a pipeline step — can never disagree on
/// what "the same parameters" means.
/// </summary>
public static class CanonicalJson
{
    /// <summary>
    /// SHA-256, lower-case hex, of the canonical text of <paramref name="value"/>: the same values
    /// written in another key order, with other whitespace, or with a number spelt another way
    /// (<c>1</c> and <c>1.0</c>) hash the same.
    /// </summary>
    /// <remarks>
    /// Canonical text is JSON with object keys sorted by ordinal comparison at every depth, no
    /// whitespace, strings escaped by one writer, and numbers written as an integer when they are
    /// one and as a shortest round-trip double otherwise. Arrays keep their order: a list of
    /// values is a different request when reordered, where a set of named settings is not.
    /// </remarks>
    public static string Hash(JsonElement value) => Convert.ToHexStringLower(SHA256.HashData(Bytes(value)));

    /// <summary>The hash of a value given as JSON text; a convenience over <see cref="Hash(JsonElement)"/>.</summary>
    public static string Hash(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Hash(document.RootElement);
    }

    /// <summary>The canonical text of <paramref name="value"/>, as UTF-8.</summary>
    public static byte[] Bytes(JsonElement value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false, SkipValidation = false }))
        {
            WriteCanonical(writer, value);
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.Value);
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonical(writer, item);
                }

                writer.WriteEndArray();
                break;

            case JsonValueKind.Number:
                if (element.TryGetInt64(out var integer))
                {
                    writer.WriteNumberValue(integer);
                }
                else
                {
                    // "1.0" does not parse as an integer; it is the same value as 1, and is written as 1.
                    var value = element.GetDouble();
                    if (double.IsInteger(value) && Math.Abs(value) < 9_007_199_254_740_992d)
                    {
                        writer.WriteNumberValue((long)value);
                    }
                    else
                    {
                        writer.WriteNumberValue(value);
                    }
                }

                break;

            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString());
                break;

            case JsonValueKind.True:
            case JsonValueKind.False:
                writer.WriteBooleanValue(element.GetBoolean());
                break;

            default:
                writer.WriteNullValue();
                break;
        }
    }
}
