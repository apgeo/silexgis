// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Geo;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The typed properties of a lineament and the closed vocabularies they are seeded with.
/// </summary>
public class LineamentAndGeophysicsTests
{
    private static JsonElement Schema(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static IEnumerable<string?> Keys(JsonElement schema) =>
        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name);

    private static IEnumerable<string?> Codes(JsonElement schema, string key) =>
        schema.GetProperty("properties").GetProperty(key).GetProperty("enum").EnumerateArray().Select(e => e.GetString());

    [Fact]
    public void A_lineament_carries_how_it_was_seen_and_never_a_direction()
    {
        var schema = Schema(Lineament.PropertiesSchemaJson());

        // The closed set of keys is the assertion: a typed direction would be a second answer to
        // what the line itself says.
        Keys(schema).ShouldBe(["seen_on", "confidence", "note"]);
        Codes(schema, "seen_on").ShouldBe(["hillshade", "imagery", "field", "other"]);
        Codes(schema, "confidence").ShouldBe(["certain", "probable", "possible"]);
        schema.TryGetProperty("required", out _).ShouldBeFalse();
    }
}
