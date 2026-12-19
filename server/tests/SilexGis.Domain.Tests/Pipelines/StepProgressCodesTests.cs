// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.RegularExpressions;
using Shouldly;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// The stages a step reports: a closed list of codes, each with English words, and a progress
/// file that carries a code and never text of its own.
/// </summary>
public class StepProgressCodesTests
{
    [Fact]
    public void Every_code_has_words_and_the_form_the_schema_asks_for()
    {
        StepProgressCodes.All.ShouldNotBeEmpty();
        StepProgressCodes.All.ShouldBeUnique();

        var pattern = new Regex(SchemaCode().GetProperty("pattern").GetString()!, RegexOptions.CultureInvariant);
        foreach (var code in StepProgressCodes.All)
        {
            StepProgressCodes.Words(code).ShouldNotBeNullOrWhiteSpace(code);
            StepProgressCodes.Words(code)!.ShouldEndWith(".", Case.Sensitive, code);
            StepProgressCodes.IsKnown(code).ShouldBeTrue(code);
            StepProgressCodes.IsWellFormed(code).ShouldBeTrue(code);
            pattern.IsMatch(code).ShouldBeTrue(code);
            code.Length.ShouldBeLessThanOrEqualTo(SchemaCode().GetProperty("maxLength").GetInt32(), code);
        }
    }

    [Fact]
    public void The_schemas_pattern_and_length_are_the_codes_own()
    {
        SchemaCode().GetProperty("pattern").GetString().ShouldBe(StepProgressCodes.PatternText);
        SchemaCode().GetProperty("maxLength").GetInt32().ShouldBe(StepProgressCodes.MaxLength);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("compile")]
    [InlineData("Compile.waiting")]
    [InlineData("compile.waiting\n")]
    [InlineData("compile..waiting")]
    [InlineData("compile.waiting.")]
    public void A_code_of_another_form_is_not_well_formed(string? code) =>
        StepProgressCodes.IsWellFormed(code).ShouldBeFalse();

    [Fact]
    public void A_code_that_is_well_formed_but_not_listed_is_unknown_and_has_no_words()
    {
        StepProgressCodes.IsWellFormed("compile.something-new").ShouldBeTrue();
        StepProgressCodes.IsKnown("compile.something-new").ShouldBeFalse();
        StepProgressCodes.Words("compile.something-new").ShouldBeNull();
        StepProgressCodes.Words(null).ShouldBeNull();
    }

    [Fact]
    public void The_progress_file_has_no_member_for_text()
    {
        using var schema = JsonDocument.Parse(PipelineSchemas.StepProgressV1);

        schema.RootElement.GetProperty("additionalProperties").GetBoolean().ShouldBeFalse();
        schema.RootElement.GetProperty("properties").EnumerateObject().Select(p => p.Name)
            .ShouldBe(["schema", "attemptId", "fraction", "code", "at"], ignoreOrder: true);
        schema.RootElement.GetProperty("properties").GetProperty("schema").GetProperty("const").GetString()
            .ShouldBe(StepContract.ProgressSchema);
    }

    [Fact]
    public void A_progress_file_round_trips_through_the_contract_and_writes_only_the_schemas_members()
    {
        var file = new StepProgressFile(
            StepContract.ProgressSchema, Guid.NewGuid(), 0.25, StepProgressCodes.CompileReading,
            new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero));

        var json = StepContract.ToJson(file);

        StepContract.ParseProgress(json).ShouldBe(file);
        using var written = JsonDocument.Parse(json);
        using var schema = JsonDocument.Parse(PipelineSchemas.StepProgressV1);
        var allowed = schema.RootElement.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToHashSet();
        written.RootElement.EnumerateObject().Select(p => p.Name).ShouldAllBe(name => allowed.Contains(name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("""{"attemptId":"5e0e5c55-0d7c-4e0d-8a41-2f43e3a1f001"}""")]
    public void What_is_not_a_progress_file_reads_as_none(string json) =>
        StepContract.ParseProgress(json).ShouldBeNull();

    private static JsonElement SchemaCode()
    {
        using var schema = JsonDocument.Parse(PipelineSchemas.StepProgressV1);
        return schema.RootElement.GetProperty("properties").GetProperty("code").Clone();
    }
}
