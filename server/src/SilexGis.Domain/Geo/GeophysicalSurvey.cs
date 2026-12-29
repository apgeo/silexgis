// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SilexGis.Domain.Geo;

/// <summary>
/// What a geophysical survey leaves on the map: the line it was measured along, and the anomalies
/// read off its result — a possible void, a fracture zone, water — each with the depth it was
/// estimated at.
/// </summary>
/// <remarks>
/// Where the line ran and what was made of it, and nothing in between. Processing and inversion
/// belong to the software made for each method; its sections, readings and reports are attached to
/// the line as documents. An anomaly is an interpretation, never a finding: it carries how sure the
/// interpreter was, and it is no cave until somebody opens one there.
/// </remarks>
public static class GeophysicalSurvey
{
    public const string MethodKey = "method";
    public const string SurveyedOnKey = "surveyed_on";
    public const string InstrumentKey = "instrument";
    public const string OperatorNoteKey = "operator_note";
    public const string InterpretationKey = "interpretation";
    public const string DepthTopKey = "depth_top_m";
    public const string DepthBottomKey = "depth_bottom_m";
    public const string ConfidenceKey = "confidence";
    public const string NoteKey = "note";

    /// <summary>
    /// The methods a line is measured by: electrical resistivity tomography, ground-penetrating
    /// radar, microgravity, seismic, magnetic, electromagnetic. A code once shipped is never
    /// renamed: stored rows carry it.
    /// </summary>
    public static readonly IReadOnlyList<string> Methods =
        ["ert", "gpr", "microgravity", "seismic", "magnetic", "electromagnetic", "other"];

    /// <summary>What an anomaly was read as. A code once shipped is never renamed.</summary>
    public static readonly IReadOnlyList<string> Interpretations =
        ["void", "filled_void", "fracture_zone", "water", "unclear"];

    /// <summary>
    /// The typed-properties schema of a survey line. Nothing is required, so that a file of lines
    /// that names no method can still be brought in and completed afterwards.
    /// </summary>
    public static string LinePropertiesSchemaJson() =>
        $$$"""
        {"type":"object","properties":{
          "{{{MethodKey}}}":{"type":"string","title":"Method","enum":[{{{SchemaText.Codes(Methods)}}}]},
          "{{{SurveyedOnKey}}}":{"type":"string","title":"Surveyed on","format":"date"},
          "{{{InstrumentKey}}}":{"type":"string","title":"Instrument"},
          "{{{OperatorNoteKey}}}":{"type":"string","title":"Operator's note"}
        }}
        """;

    /// <summary>The typed-properties schema of an anomaly. Depths are metres below the ground surface.</summary>
    public static string AnomalyPropertiesSchemaJson() =>
        $$$"""
        {"type":"object","properties":{
          "{{{MethodKey}}}":{"type":"string","title":"Method","enum":[{{{SchemaText.Codes(Methods)}}}]},
          "{{{InterpretationKey}}}":{"type":"string","title":"Interpretation","enum":[{{{SchemaText.Codes(Interpretations)}}}]},
          "{{{DepthTopKey}}}":{"type":"number","title":"Estimated depth to the top (m)","minimum":0},
          "{{{DepthBottomKey}}}":{"type":"number","title":"Estimated depth to the bottom (m)","minimum":0},
          "{{{ConfidenceKey}}}":{"type":"string","title":"Confidence","enum":[{{{SchemaText.Codes(InterpretationConfidence.Codes)}}}]},
          "{{{NoteKey}}}":{"type":"string","title":"Note"}
        }}
        """;

    /// <summary>
    /// Why an anomaly's two depths contradict each other, or null when they do not. The one rule the
    /// schema cannot state, because it relates two fields; anything else wrong with the document is
    /// left for the schema to refuse in its own words.
    /// </summary>
    public static string? DepthProblem(string propertiesJson)
    {
        try
        {
            if (JsonNode.Parse(propertiesJson) is not JsonObject bag
                || Depth(bag, DepthTopKey) is not { } top
                || Depth(bag, DepthBottomKey) is not { } bottom
                || top <= bottom)
            {
                return null;
            }

            return string.Create(
                CultureInfo.InvariantCulture,
                $"{DepthTopKey} ({top}) is deeper than {DepthBottomKey} ({bottom}): depths are measured down from the surface.");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static double? Depth(JsonObject bag, string key) =>
        bag.TryGetPropertyValue(key, out var node) && node is JsonValue value && value.TryGetValue(out double depth)
            ? depth
            : null;
}
