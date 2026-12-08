// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using SilexGis.Domain.TestData;

namespace SilexGis.Infrastructure.TestData;

/// <summary>
/// The property schemas of the vocabulary rows a run adds, worded in the run's language, and the
/// allowed values read back from whichever schema the installation already holds.
/// </summary>
/// <remarks>
/// An added kind is found by its code, so a run in one language can meet the kind an earlier run
/// in the other language created. Its schema then lists that language's values, and a value in
/// this run's language would be refused by the validation every write goes through. So the values
/// written are always read from the stored schema; the run's own wording is only used to create
/// the kind when it is missing.
/// </remarks>
internal static class TestDataSchemas
{
    public static string TripFieldData(TestDataPhrases phrases) =>
        new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["length_m"] = new JsonObject { ["type"] = "number", ["title"] = phrases.FieldSurveyedLength, ["minimum"] = 0 },
                ["stations"] = new JsonObject { ["type"] = "integer", ["title"] = phrases.FieldStations, ["minimum"] = 0 },
                ["method"] = new JsonObject { ["type"] = "string", ["title"] = phrases.FieldMethod, ["enum"] = Array(phrases.SurveyMethods) },
            },
        }.ToJsonString(Readable);

    public static string CapturedSpring(TestDataPhrases phrases) =>
        new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["debit_ls"] = new JsonObject { ["type"] = "number", ["title"] = phrases.FieldDischarge, ["minimum"] = 0 },
                ["captat_in"] = new JsonObject { ["type"] = "integer", ["title"] = phrases.FieldCapturedIn, ["minimum"] = 1900 },
                ["folosinta"] = new JsonObject { ["type"] = "string", ["title"] = phrases.FieldUse, ["enum"] = Array(phrases.SpringUses) },
            },
        }.ToJsonString(Readable);

    public static string SurveyNotes(TestDataPhrases phrases) =>
        new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["cave_name"] = new JsonObject { ["type"] = "string", ["title"] = phrases.FieldCave },
                ["surveyed_length_m"] = new JsonObject { ["type"] = "number", ["title"] = phrases.FieldSurveyedLength, ["minimum"] = 0 },
                ["grade"] = new JsonObject { ["type"] = "string", ["title"] = phrases.FieldSurveyGrade, ["enum"] = Array(["2", "3", "4", "5", "6", "X"]) },
            },
        }.ToJsonString(Readable);

    /// <summary>
    /// The values a stored schema allows for <paramref name="property"/>, in its own order; the
    /// fallback when the schema is missing, unreadable or names none.
    /// </summary>
    public static IReadOnlyList<string> AllowedValues(string? schema, string property, IReadOnlyList<string> fallback)
    {
        if (string.IsNullOrWhiteSpace(schema))
        {
            return fallback;
        }

        try
        {
            var values = JsonNode.Parse(schema)?["properties"]?[property]?["enum"]?.AsArray()
                .Select(v => v?.GetValue<string>())
                .OfType<string>()
                .ToList();
            return values is { Count: > 0 } ? values : fallback;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return fallback;
        }
    }

    /// <summary>Letters with diacritics written as themselves, so a stored schema reads as it was worded.</summary>
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonArray Array(IReadOnlyList<string> values) => [.. values.Select(v => (JsonNode)JsonValue.Create(v))];
}
