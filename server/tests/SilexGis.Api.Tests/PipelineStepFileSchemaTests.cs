// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Api.Tests;

/// <summary>
/// The two files a step running out of process may write beside its result — its resource summary
/// and its progress — are held to their schemas: what the contract writes is valid, and a member
/// the schema does not know, a value outside a closed list, a negative figure and a text of the
/// step's own are refused.
/// </summary>
public sealed class PipelineStepFileSchemaTests
{
    private static readonly Guid Attempt = Guid.Parse("5e0e5c55-0d7c-4e0d-8a41-2f43e3a1f001");

    private static IReadOnlyList<string> Problems(string schema, JsonNode document)
    {
        using var parsed = JsonDocument.Parse(document.ToJsonString());
        return PipelineSchemaValidation.Validate(schema, parsed.RootElement);
    }

    private static JsonNode Summary() => JsonNode.Parse(StepContract.ToJson(new StepResourceSummary(
        StepContract.ResourcesSchema, StepResourceSummary.SourceWait4,
        41230, 38110, 1902, 412300, 220114, 0, 0, 18240, 0, null, null,
        new StepResourceLimits(4294967296, 630, 1073741824, 600),
        new StepConfinement(StepConfinement.Landlock, 8, StepConfinement.ScopeNames),
        9133205, 0, 0, new StepContainerFigures(0), Started: true)))!;

    private static JsonNode Progress() => JsonNode.Parse(StepContract.ToJson(new StepProgressFile(
        StepContract.ProgressSchema, Attempt, 0.4, StepProgressCodes.CompileCalculating, DateTimeOffset.UnixEpoch.AddDays(20000))))!;

    [Fact]
    public void A_summary_the_contract_writes_is_valid_and_so_is_one_that_says_only_who_wrote_it()
    {
        Problems(PipelineSchemas.StepResourcesV1, Summary()).ShouldBeEmpty();
        Problems(PipelineSchemas.StepResourcesV1, JsonNode.Parse(StepContract.ToJson(StepResourceSummary.Empty(StepResourceSummary.SourceRunner)))!)
            .ShouldBeEmpty();
    }

    [Fact]
    public void A_summary_with_a_member_the_schema_does_not_know_is_refused_at_any_depth()
    {
        var top = Summary();
        top["memoryPeak"] = 1;
        Problems(PipelineSchemas.StepResourcesV1, top).ShouldNotBeEmpty();

        var nested = Summary();
        nested["limits"]!["processes"] = 256;
        Problems(PipelineSchemas.StepResourcesV1, nested).ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData("killedBy", "segfault")]
    [InlineData("source", "cgroup")]
    [InlineData("schema", "silexgis/step-resources@2")]
    public void A_summary_with_a_value_outside_its_closed_list_is_refused(string member, string value)
    {
        var summary = Summary();
        summary[member] = value;

        Problems(PipelineSchemas.StepResourcesV1, summary).ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData("wallMs")]
    [InlineData("maxRssKiB")]
    [InlineData("outputBytes")]
    [InlineData("leftoversRemaining")]
    public void A_summary_with_a_negative_figure_is_refused(string member)
    {
        var summary = Summary();
        summary[member] = -1;

        Problems(PipelineSchemas.StepResourcesV1, summary).ShouldNotBeEmpty();
    }

    [Fact]
    public void A_summary_with_a_scope_outside_the_list_or_a_signal_out_of_range_is_refused()
    {
        var scope = Summary();
        scope["confinement"]!["scopes"] = new JsonArray("signal", "ptrace");
        Problems(PipelineSchemas.StepResourcesV1, scope).ShouldNotBeEmpty();

        var signal = Summary();
        signal["signal"] = 0;
        Problems(PipelineSchemas.StepResourcesV1, signal).ShouldNotBeEmpty();
    }

    [Fact]
    public void A_progress_file_the_contract_writes_is_valid()
    {
        Problems(PipelineSchemas.StepProgressV1, Progress()).ShouldBeEmpty();

        var bare = Progress();
        bare.AsObject().Remove("fraction");
        bare["code"] = null;
        Problems(PipelineSchemas.StepProgressV1, bare).ShouldBeEmpty();
    }

    [Fact]
    public void A_progress_file_with_a_text_of_its_own_is_refused()
    {
        var file = Progress();
        file["message"] = "Compiling with Therion: calculating the survey.";

        Problems(PipelineSchemas.StepProgressV1, file).ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData("Compiling")]
    [InlineData("compile.waiting\n")]
    [InlineData("compile")]
    public void A_progress_file_with_a_code_of_another_form_is_refused(string code)
    {
        var file = Progress();
        file["code"] = code;

        Problems(PipelineSchemas.StepProgressV1, file).ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData("fraction", 1.5)]
    [InlineData("fraction", -0.1)]
    public void A_progress_file_with_a_fraction_outside_zero_to_one_is_refused(string member, double value)
    {
        var file = Progress();
        file[member] = value;

        Problems(PipelineSchemas.StepProgressV1, file).ShouldNotBeEmpty();
    }

    [Fact]
    public void A_progress_file_whose_attempt_is_not_a_uuid_is_refused()
    {
        var file = Progress();
        file["attemptId"] = "attempt-1";

        Problems(PipelineSchemas.StepProgressV1, file).ShouldNotBeEmpty();
    }

    [Fact]
    public void A_result_may_name_the_environment_its_tool_ran_among()
    {
        var result = new StepResult(
            StepContract.ResultSchema, Attempt, StepContract.StatusOk, null, null, [],
            new StepTool("therion", "6.3.4", "0123456789ab"), null);
        using var written = JsonDocument.Parse(StepContract.ToJson(result));

        PipelineSchemaValidation.IsValidResult(written.RootElement).ShouldBeTrue();
        written.RootElement.GetProperty("tool").GetProperty("environment").GetString().ShouldBe("0123456789ab");
    }
}
