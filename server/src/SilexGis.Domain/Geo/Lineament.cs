// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Geo;

/// <summary>
/// A lineament: a straight or gently curved trace read off a picture of the ground — a shaded
/// relief, a satellite or air photograph — or noticed in the field, that may be a fracture and has
/// not been shown to be one.
/// </summary>
/// <remarks>
/// <para>
/// Its own kind beside the mapped fracture rather than a mark on one, because the two are different
/// evidence: a fracture was mapped by somebody who stood at the rock, a lineament is a reading of a
/// picture. A comparison that mixed them without being asked to would lend the second the standing
/// of the first.
/// </para>
/// <para>
/// Its direction is not among its properties and must not become one. The line says which way it
/// runs; a typed direction beside it would be a second answer free to disagree with the first.
/// Nothing in the properties locates it either: they reach every reader who may see the row,
/// including one whose view of its position was withheld.
/// </para>
/// </remarks>
public static class Lineament
{
    public const string SeenOnKey = "seen_on";
    public const string ConfidenceKey = "confidence";
    public const string NoteKey = "note";

    /// <summary>
    /// What it was seen on. A code once shipped is never renamed: stored rows carry it.
    /// </summary>
    public static readonly IReadOnlyList<string> SeenOn = ["hillshade", "imagery", "field", "other"];

    /// <summary>
    /// The typed-properties schema the kind is seeded with. Nothing is required: lines are also
    /// brought in from files that say nothing about how they were read.
    /// </summary>
    public static string PropertiesSchemaJson() =>
        $$$"""
        {"type":"object","properties":{
          "{{{SeenOnKey}}}":{"type":"string","title":"Seen on","enum":[{{{SchemaText.Codes(SeenOn)}}}]},
          "{{{ConfidenceKey}}}":{"type":"string","title":"Confidence","enum":[{{{SchemaText.Codes(InterpretationConfidence.Codes)}}}]},
          "{{{NoteKey}}}":{"type":"string","title":"Note"}
        }}
        """;
}

/// <summary>How sure the person was who read a line or a body off indirect evidence.</summary>
public static class InterpretationConfidence
{
    /// <summary>Surest first. A code once shipped is never renamed: stored rows carry it.</summary>
    public static readonly IReadOnlyList<string> Codes = ["certain", "probable", "possible"];
}

/// <summary>The one piece of text the schemas built from a vocabulary have in common.</summary>
internal static class SchemaText
{
    /// <summary>The codes as the inside of a JSON array.</summary>
    public static string Codes(IEnumerable<string> codes) => string.Join(",", codes.Select(c => "\"" + c + "\""));
}
