// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Geo;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The typed properties of a lineament, a geophysical survey line and a geophysical anomaly: the
/// closed vocabularies they are seeded with, and the one rule between an anomaly's two depths.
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

    [Fact]
    public void A_survey_line_and_an_anomaly_offer_the_same_methods()
    {
        var line = Schema(GeophysicalSurvey.LinePropertiesSchemaJson());
        var anomaly = Schema(GeophysicalSurvey.AnomalyPropertiesSchemaJson());

        Keys(line).ShouldBe(["method", "surveyed_on", "instrument", "operator_note"]);
        Keys(anomaly).ShouldBe(["method", "interpretation", "depth_top_m", "depth_bottom_m", "confidence", "note"]);
        string[] methods = ["ert", "gpr", "microgravity", "seismic", "magnetic", "electromagnetic", "other"];
        Codes(line, "method").ShouldBe(methods);
        Codes(anomaly, "method").ShouldBe(methods);
        Codes(anomaly, "interpretation").ShouldBe(["void", "filled_void", "fracture_zone", "water", "unclear"]);
    }

    [Theory]
    [InlineData("""{"depth_top_m":4,"depth_bottom_m":9}""")]
    [InlineData("""{"depth_top_m":4,"depth_bottom_m":4}""")]
    [InlineData("""{"depth_top_m":4}""")]
    [InlineData("""{"depth_bottom_m":4}""")]
    [InlineData("{}")]
    // Not this rule's to refuse: the schema says what is wrong with these.
    [InlineData("""{"depth_top_m":"deep","depth_bottom_m":4}""")]
    [InlineData("[]")]
    [InlineData("not json")]
    public void Depths_that_do_not_contradict_each_other_are_left_alone(string properties) =>
        GeophysicalSurvey.DepthProblem(properties).ShouldBeNull();

    [Fact]
    public void A_top_below_its_bottom_is_named_as_the_contradiction()
    {
        var problem = GeophysicalSurvey.DepthProblem("""{"depth_top_m":9.5,"depth_bottom_m":4}""");
        problem.ShouldNotBeNull();
        problem.ShouldContain("depth_top_m (9.5)");
        problem.ShouldContain("depth_bottom_m (4)");
    }
}
