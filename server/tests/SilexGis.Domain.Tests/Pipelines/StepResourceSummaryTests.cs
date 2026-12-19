// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// A step's resource summary: the record and its schema describe the same document, and the
/// contract writes and reads it back unchanged. That the schema refuses what it should is proven
/// where the schema library is, beside the other schemas' tests.
/// </summary>
public class StepResourceSummaryTests
{
    /// <summary>An invented summary, as a launcher writes it and the engine completes it.</summary>
    public static StepResourceSummary Example() => new(
        StepContract.ResourcesSchema, StepResourceSummary.SourceWait4,
        WallMs: 41230, UserMs: 38110, SysMs: 1902, MaxRssKiB: 412300,
        MinorFaults: 220114, MajorFaults: 0, BlockInKiB: 0, BlockOutKiB: 18240,
        ExitCode: 0, Signal: null, KilledBy: null,
        Limits: new StepResourceLimits(4294967296, 630, 1073741824, 600),
        Confinement: new StepConfinement(StepConfinement.Landlock, 8, StepConfinement.ScopeNames),
        OutputBytes: 9133205, LeftoverProcesses: 0, LeftoversRemaining: 0,
        Container: new StepContainerFigures(0), Started: true);

    [Fact]
    public void A_summary_round_trips_through_the_contract()
    {
        var example = Example();

        var read = StepContract.ParseResources(StepContract.ToJson(example));

        read.ShouldNotBeNull();
        read.ShouldBe(example with { Confinement = read.Confinement, Limits = read.Limits, Container = read.Container });
        read.Confinement!.Mechanism.ShouldBe(StepConfinement.Landlock);
        read.Confinement.Abi.ShouldBe(8);
        read.Confinement.Scopes.ShouldBe(StepConfinement.ScopeNames);
        read.Limits.ShouldBe(example.Limits);
        read.Container.ShouldBe(example.Container);
    }

    [Fact]
    public void Every_member_the_contract_writes_is_a_property_of_the_schema_and_every_property_is_written()
    {
        // Every member set, so that none is left out for being null.
        var full = Example() with { Signal = 9, KilledBy = StepResourceSummary.KilledByTimeout };
        using var written = JsonDocument.Parse(StepContract.ToJson(full));
        using var schema = JsonDocument.Parse(PipelineSchemas.StepResourcesV1);

        Names(written.RootElement).ShouldBe(Names(schema.RootElement.GetProperty("properties")), ignoreOrder: true);

        foreach (var nested in new[] { "limits", "confinement", "container" })
        {
            Names(written.RootElement.GetProperty(nested))
                .ShouldBe(Names(schema.RootElement.GetProperty("properties").GetProperty(nested).GetProperty("properties")), ignoreOrder: true, nested);
        }
    }

    [Fact]
    public void A_figure_nobody_measured_is_left_out_rather_than_written_as_zero()
    {
        using var written = JsonDocument.Parse(StepContract.ToJson(StepResourceSummary.Empty(StepResourceSummary.SourceRunner)));

        Names(written.RootElement).ShouldBe(["schema", "source"], ignoreOrder: true);
    }

    [Fact]
    public void The_schemas_closed_lists_are_the_records_lists()
    {
        using var schema = JsonDocument.Parse(PipelineSchemas.StepResourcesV1);
        var properties = schema.RootElement.GetProperty("properties");

        Texts(properties.GetProperty("source").GetProperty("enum")).ShouldBe(StepResourceSummary.Sources);
        Strings(properties.GetProperty("killedBy").GetProperty("enum")).ShouldBe([.. StepResourceSummary.KilledByReasons, null]);
        var confinement = properties.GetProperty("confinement").GetProperty("properties");
        Texts(confinement.GetProperty("mechanism").GetProperty("enum")).ShouldBe(StepConfinement.Mechanisms);
        Texts(confinement.GetProperty("scopes").GetProperty("items").GetProperty("enum")).ShouldBe(StepConfinement.ScopeNames);
        schema.RootElement.GetProperty("properties").GetProperty("schema").GetProperty("const").GetString().ShouldBe(StepContract.ResourcesSchema);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"source":"wait4"}""")]
    [InlineData("""{"schema":"silexgis/step-resources@1"}""")]
    [InlineData("""{"schema":"silexgis/step-resources@1","source":"wait4","wallMs":"long"}""")]
    public void What_is_not_a_summary_reads_as_none(string json) =>
        StepContract.ParseResources(json).ShouldBeNull();

    private static List<string> Names(JsonElement element) => [.. element.EnumerateObject().Select(p => p.Name)];

    private static List<string> Texts(JsonElement array) => [.. array.EnumerateArray().Select(e => e.GetString()!)];

    private static List<string?> Strings(JsonElement array) => [.. array.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Null ? null : e.GetString())];
}
