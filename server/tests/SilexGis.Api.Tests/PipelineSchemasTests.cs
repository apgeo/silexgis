// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Pipelines.Engine;
using Therion.Workspace.Import;

namespace SilexGis.Api.Tests;

/// <summary>
/// The pipeline's JSON Schemas are themselves valid, the documents the engine writes match them, and
/// the plans the conformance suite runs are plans the engine would accept.
/// </summary>
public sealed class PipelineSchemasTests
{
    public static TheoryData<string> SchemaNames() => [.. PipelineSchemas.All.Keys];

    public static TheoryData<string> LiveStepTypes() =>
        [.. PipelineSteps.All.Where(t => !t.Retired).Select(StepTypeName.Of)];

    [Theory]
    [MemberData(nameof(SchemaNames))]
    public void Each_document_schema_is_a_valid_draft_2020_12_schema(string name) =>
        MetaProblems(PipelineSchemas.All[name]).ShouldBeEmpty();

    [Theory]
    [MemberData(nameof(LiveStepTypes))]
    public void Each_live_step_types_parameter_schema_is_a_valid_draft_2020_12_schema(string type) =>
        MetaProblems(PipelineSteps.Find(type)!.ParameterSchemaJson).ShouldBeEmpty();

    [Fact]
    public void The_meta_schema_check_can_fail() =>
        MetaProblems("""{"type": 5, "required": "id"}""").ShouldNotBeEmpty();

    [Fact]
    public void A_result_the_contract_writes_matches_its_schema_and_a_non_uuid_attempt_does_not()
    {
        var result = new StepResult(
            StepContract.ResultSchema, Guid.NewGuid(), StepContract.StatusOk, null, null,
            [new StepResultOutput("out", "a/b.txt", new string('a', 64), 3, "x")], new StepTool("therion", "6.3.4"), null);
        using var written = JsonDocument.Parse(StepContract.ToJson(result));
        PipelineSchemaValidation.IsValidResult(written.RootElement).ShouldBeTrue();

        var text = StepContract.ToJson(result).Replace(result.AttemptId.ToString(), "not-a-uuid", StringComparison.Ordinal);
        using var wrong = JsonDocument.Parse(text);
        PipelineSchemaValidation.IsValidResult(wrong.RootElement).ShouldBeFalse();
    }

    [Fact]
    public void A_request_the_contract_writes_matches_its_schema()
    {
        var request = new StepRequest(
            StepContract.RequestSchema, Guid.NewGuid(), Guid.NewGuid(), "compile", "therion.compile@2", 1,
            JsonDocument.Parse("""{"exports":["map"]}""").RootElement,
            [new StepRequestInput("source", ArtefactKinds.GitSnapshot, "snapshot.tar", new string('b', 64), 10)],
            [new StepOutputSpec("out", ArtefactKinds.TherionOutput, Many: true)],
            600, null, new StepLimits(100, 10, StepContract.MaxOutputFiles), 978_307_200);
        using var written = JsonDocument.Parse(StepContract.ToJson(request));

        PipelineSchemaValidation.Validate(PipelineSchemas.StepRequestV1, written.RootElement).ShouldBeEmpty();
    }

    [Fact]
    public void The_conformance_plans_are_plans_the_engine_accepts()
    {
        var run = new PipelineRun { PipelineProjectId = Guid.NewGuid(), Ref = "main", CommitSha = new string('c', 40) };

        PipelineSchemaValidation.PlanProblems(ConformancePlans.Diamond(run), ConformanceSteps.Catalogue).ShouldBeEmpty();
        PipelineSchemaValidation.PlanProblems(ConformancePlans.DiamondWithPerJobStep(run), ConformanceSteps.Catalogue).ShouldBeEmpty();
    }

    [Fact]
    public void A_plan_whose_fetch_parameters_its_type_refuses_is_a_problem()
    {
        var run = new PipelineRun { PipelineProjectId = Guid.NewGuid(), Ref = "main", CommitSha = new string('c', 40) };
        var plan = ConformancePlans.Diamond(run);
        var fetch = plan.Steps[0] with { Parameters = JsonDocument.Parse("""{"commit":"main"}""").RootElement };
        var broken = plan with { Steps = [fetch, .. plan.Steps.Skip(1)] };

        PipelineSchemaValidation.ParameterProblems(broken, ConformanceSteps.Catalogue)
            .ShouldContain(p => p.Contains("'fetch'", StringComparison.Ordinal));
    }

    [Fact]
    public void The_pipeline_files_short_output_names_are_the_catalogue()
    {
        var names = System.Text.Json.Nodes.JsonNode.Parse(PipelineSchemas.TherionProjectV1)!["$defs"]!["output"]!["oneOf"]![0]!["enum"]!.AsArray();

        names.Select(n => n!.GetValue<string>()).ShouldBe(SurveyOutputs.Catalogue);
    }

    [Fact]
    public void Every_preset_the_compiler_knows_is_the_export_the_pipeline_files_table_names_for_its_kind_format_and_projection()
    {
        ScaffoldExportPresets.Names.ShouldBe(SurveyOutputs.Catalogue);
        foreach (var name in ScaffoldExportPresets.Names)
        {
            var item = ScaffoldExportPresets.Catalogue[name].ShouldHaveSingleItem();
            var type = item.Kind switch
            {
                ExportKind.Model => "model",
                ExportKind.Map => "map",
                ExportKind.Database => "database",
                ExportKind.SurveyList => "survey-list",
                ExportKind.ContinuationList => "continuation-list",
                _ => item.Kind.ToString(),
            };

            PipelineFile.ExportName(type, item.Fmt, item.Kind == ExportKind.Map ? item.Projection : null).ShouldBe(name);
        }
    }

    [Fact]
    public void The_pipeline_file_schema_has_its_own_id_and_is_published_under_its_name()
    {
        var schema = System.Text.Json.Nodes.JsonNode.Parse(PipelineSchemas.All["therion-1.json"])!;

        schema["$id"]!.GetValue<string>().ShouldBe("urn:silexgis:pipeline:therion-project:1");
        schema["additionalProperties"]!.GetValue<bool>().ShouldBeFalse();
    }

    /// <summary>Every schema the pipeline evaluates: its documents', its live step types' parameters', its templates' inputs.</summary>
    public static TheoryData<string, string> EverySchema()
    {
        var data = new TheoryData<string, string>();
        foreach (var (name, text) in PipelineSchemas.All)
        {
            data.Add(name, text);
        }

        foreach (var type in PipelineSteps.All.Where(t => !t.Retired))
        {
            data.Add(StepTypeName.Of(type), type.ParameterSchemaJson);
        }

        foreach (var template in PipelineTemplates.BuiltIn)
        {
            data.Add(template.Reference, template.InputsSchemaJson);
        }

        return data;
    }

    // In .NET, which evaluates these, a pattern's '$' also matches before a final line feed; in
    // ECMA-262, which every other reader of a published schema uses, it does not.
    [Theory]
    [MemberData(nameof(EverySchema))]
    public void Every_pattern_ends_at_the_true_end_of_the_text_and_none_uses_a_dollar(string name, string schemaJson)
    {
        var patterns = Patterns(JsonNode.Parse(schemaJson)!).ToList();

        foreach (var pattern in patterns)
        {
            pattern.ShouldNotContain("$", Case.Sensitive, $"{name}: {pattern}");
            pattern.ShouldEndWith(PipelineNames.EndOfText, Case.Sensitive, $"{name}: {pattern}");
        }
    }

    [Fact]
    public void Every_name_in_every_schema_is_held_to_the_one_grammar()
    {
        var file = JsonNode.Parse(PipelineSchemas.TherionProjectV1)!;
        file["$defs"]!["id"]!["pattern"]!.GetValue<string>().ShouldBe(PipelineNames.Pattern);
        file["$defs"]!["id"]!["maxLength"]!.GetValue<int>().ShouldBe(PipelineNames.MaxLength);

        var plan = JsonNode.Parse(PipelineSchemas.RunPlanV2)!;
        plan["$defs"]!["step"]!["properties"]!["target"]!["pattern"]!.GetValue<string>().ShouldBe(PipelineNames.Pattern);
        plan["$defs"]!["step"]!["properties"]!["target"]!["maxLength"]!.GetValue<int>().ShouldBe(PipelineNames.MaxLength);

        var result = JsonNode.Parse(PipelineSchemas.StepResultV1)!;
        var outputId = result["properties"]!["outputs"]!["items"]!["properties"]!["outputId"]!["anyOf"]!.AsArray();
        outputId[1]!["pattern"]!.GetValue<string>().ShouldBe(PipelineNames.Pattern);
        outputId[2]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()).ShouldBe(SurveyOutputs.Catalogue);
    }

    public static TheoryData<string> NamesWithALineFeed() => ["main\n", new string('a', PipelineNames.MaxLength) + "\n", "main\r\n"];

    // Each place a name or an id is checked refuses one that ends in a line feed.
    [Theory]
    [MemberData(nameof(NamesWithALineFeed))]
    public void A_name_that_ends_in_a_line_feed_is_refused_by_every_schema_that_holds_one(string name)
    {
        var run = new PipelineRun { PipelineProjectId = Guid.NewGuid(), Ref = "main", CommitSha = new string('c', 40) };
        var plan = ConformancePlans.Diamond(run);
        using var good = JsonDocument.Parse(plan.ToJson());
        PipelineSchemaValidation.Validate(PipelineSchemas.RunPlanV2, good.RootElement).ShouldBeEmpty();

        var withTarget = JsonNode.Parse(plan.ToJson())!;
        withTarget["steps"]![1]!["target"] = name;
        Problems(PipelineSchemas.RunPlanV2, withTarget).ShouldNotBeEmpty("the plan's target");
        withTarget["steps"]![1]!["target"] = name.TrimEnd('\r', '\n');
        Problems(PipelineSchemas.RunPlanV2, withTarget).ShouldBeEmpty("the plan's target without its line feed");

        var withStepId = JsonNode.Parse(plan.ToJson())!;
        withStepId["steps"]![1]!["id"] = name;
        Problems(PipelineSchemas.RunPlanV2, withStepId).ShouldNotBeEmpty("the plan's step id");

        var compile = PipelineSteps.Find(PipelineSteps.TherionCompile)!.ParameterSchemaJson;
        var parameters = new JsonObject
        {
            ["target"] = "main", ["thconfig"] = "a", ["scale"] = 500, ["exports"] = new JsonArray("lox", "3d"),
            ["outputIds"] = new JsonObject { ["lox"] = "model", ["3d"] = "3d" }, ["ownExports"] = true,
            ["take"] = new JsonArray(new JsonObject { ["id"] = "outline", ["path"] = "cave/outline.kml" }),
        };
        Problems(compile, parameters).ShouldBeEmpty("the compile's parameters");
        Problems(compile, Changed(parameters, p => p["take"]![0]!["id"] = name)).ShouldNotBeEmpty("the id of a taken file");
        Problems(compile, Changed(parameters, p => p["target"] = name)).ShouldNotBeEmpty("the compile's target");
        Problems(compile, Changed(parameters, p => p["outputIds"]!["lox"] = name)).ShouldNotBeEmpty("the compile's output id");

        var release = PipelineSteps.Find(PipelineSteps.ReleaseRecord)!.ParameterSchemaJson;
        JsonObject ReleaseOf(string target) => new()
        {
            ["mode"] = "archive",
            ["targets"] = new JsonArray(new JsonObject
            {
                ["id"] = target, ["thconfig"] = "a", ["scale"] = 500, ["outputs"] = new JsonArray(),
                ["caveRecord"] = new JsonObject { ["length"] = "keep", ["depth"] = "keep" },
            }),
        };
        Problems(release, ReleaseOf("main")).ShouldBeEmpty("the release's parameters");
        Problems(release, ReleaseOf(name)).ShouldNotBeEmpty("the release's target");

        var output = new JsonObject { ["port"] = "outputs", ["path"] = "a.lox", ["sha256"] = new string('a', 64), ["sizeBytes"] = 1, ["outputId"] = "model" };
        var stepResult = new JsonObject
        {
            ["schema"] = StepContract.ResultSchema, ["attemptId"] = Guid.NewGuid().ToString(), ["status"] = "ok", ["outputs"] = new JsonArray(output),
        };
        Problems(PipelineSchemas.StepResultV1, stepResult).ShouldBeEmpty("a result's output id");
        output["outputId"] = "3d";
        Problems(PipelineSchemas.StepResultV1, stepResult).ShouldBeEmpty("a result's output id that is a catalogue name");
        output["outputId"] = name;
        Problems(PipelineSchemas.StepResultV1, stepResult).ShouldNotBeEmpty("a result's output id");

        RunPlan.IsStepId(name).ShouldBeFalse();
        RunPlan.IsStepId("compile." + name).ShouldBeFalse();
    }

    // A build of several targets that keeps its own exports, takes files and records a release plans
    // whole, each step's parameters against its type's schema, with a compiler and without one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_plan_of_several_targets_with_taken_files_and_a_release_checks_whole(bool compiler)
    {
        var read = Infrastructure.Pipelines.Planning.PipelineYamlReader.Read(System.Text.Encoding.UTF8.GetBytes("""
            version: 1
            kind: therion-project
            targets:
              - id: north
                thconfig: north/main.thconfig
                ownExports: true
                caveRecord: { length: update }
                outputs:
                  - lox
                  - id: plan
                    export: { type: map, format: pdf, projection: plan }
                    publish: { to: document, title: North plan, overlay: { kind: map-sheet } }
                  - id: outline
                    from-thconfig: north/outline.kml
                    publish: { to: vector-layer }
              - id: south
                thconfig: south/main.thconfig
            """));
        var result = Infrastructure.Pipelines.Planning.PipelineFileValidator.Validate(read.Root!, read.Positions, read.PlainScalars);
        var definition = result.Definition.ShouldNotBeNull(string.Join("; ", result.Problems.Select(p => p.Message)));

        var planned = PipelinePlanner.Plan(new PlannerInput(
            Guid.NewGuid(), Guid.NewGuid(), "refs/heads/main", new string('c', 40), null,
            JsonSerializer.SerializeToElement(new Dictionary<string, string?> { ["ref"] = "refs/heads/main", ["commit"] = null }),
            [.. definition.Targets.Select(t => t.ToPlannerTarget())], definition.Hash(), PipelineDefinitionSource.Repository, null, 500, ["lox"], [],
            new CompilerState(Available: compiler, Confined: compiler, TimeoutSeconds: 600), null, null));

        var plan = planned.Plan.ShouldNotBeNull(string.Join("; ", planned.Problems.Select(p => p.Message)));
        plan.Steps[^1].Type.ShouldBe(PipelineSteps.ReleaseRecord);
        PipelineSchemaValidation.PlanProblems(plan, new PipelineStepCatalogue()).ShouldBeEmpty();
    }

    // Whatever the plan would refuse the file refuses first: every id the file's grammar takes makes
    // a plan that checks whole, and every id it does not take is refused in the file.
    [Theory]
    [InlineData("main", true)]
    [InlineData("a", true)]
    [InlineData("survey-2024", true)]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefghijklmn", true)]
    [InlineData("1", false)]
    [InlineData("2024-main", false)]
    [InlineData("main-", false)]
    [InlineData("a--b", false)]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefghijklmno", false)]
    public void Every_id_the_file_takes_makes_a_plan_that_checks_and_every_other_is_refused_in_the_file(string id, bool taken)
    {
        var read = Infrastructure.Pipelines.Planning.PipelineYamlReader.Read(System.Text.Encoding.UTF8.GetBytes(
            $"version: 1\nkind: therion-project\ntargets:\n  - id: '{id}'\n    thconfig: a\n    outputs:\n      - 3d\n      - id: '{id}'\n        export: {{ type: model, format: loch }}\n"));
        var result = Infrastructure.Pipelines.Planning.PipelineFileValidator.Validate(read.Root!, read.Positions, read.PlainScalars);

        if (!taken)
        {
            result.Definition.ShouldBeNull();
            result.Problems.ShouldNotBeEmpty();
            result.Problems.ShouldAllBe(p => p.Code == PipelineFile.Schema && (p.Line == 4 || p.Line == 8));
            return;
        }

        var definition = result.Definition.ShouldNotBeNull(string.Join("; ", result.Problems.Select(p => p.Message)));
        var planned = PipelinePlanner.Plan(new PlannerInput(
            Guid.NewGuid(), Guid.NewGuid(), "refs/heads/main", new string('c', 40), null,
            JsonSerializer.SerializeToElement(new Dictionary<string, string?> { ["ref"] = "refs/heads/main", ["commit"] = null }),
            [definition.Targets[0].ToPlannerTarget()], definition.Hash(), PipelineDefinitionSource.Repository, null, 500, ["lox"], [],
            new CompilerState(Available: true, Confined: true, TimeoutSeconds: 600), null, null));

        var plan = planned.Plan.ShouldNotBeNull(string.Join("; ", planned.Problems.Select(p => p.Message)));
        PipelineSchemaValidation.PlanProblems(plan, new PipelineStepCatalogue()).ShouldBeEmpty();
    }

    // Every plan the planner makes passes the engine's own check, each step's parameters against its
    // type's schema: the four steps with a compiler, the fetch and the archive's release without one, and a
    // target that asks to compile every commit.
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void The_planners_plans_check_whole_with_a_compiler_and_without(bool compiler, bool everyCommit)
    {
        var read = Infrastructure.Pipelines.Planning.PipelineYamlReader.Read(System.Text.Encoding.UTF8.GetBytes(
            $"version: 1\nkind: therion-project\ntargets:\n  - id: main\n    thconfig: cave/thconfig\n    scale: 1000\n    everyCommit: {(everyCommit ? "true" : "false")}\n"));
        var result = Infrastructure.Pipelines.Planning.PipelineFileValidator.Validate(read.Root!, read.Positions, read.PlainScalars);
        var definition = result.Definition.ShouldNotBeNull(string.Join("; ", result.Problems.Select(p => p.Message)));
        definition.Targets[0].EveryCommit.ShouldBe(everyCommit);

        var planned = PipelinePlanner.Plan(new PlannerInput(
            Guid.NewGuid(), Guid.NewGuid(), "refs/heads/main", new string('c', 40), null,
            JsonSerializer.SerializeToElement(new Dictionary<string, string?> { ["ref"] = "refs/heads/main", ["commit"] = null }),
            [definition.Targets[0].ToPlannerTarget()], definition.Hash(), PipelineDefinitionSource.Repository, null, 500, ["lox", "plan-pdf"], [],
            new CompilerState(Available: compiler, Confined: compiler, TimeoutSeconds: 600), null, null));

        var plan = planned.Plan.ShouldNotBeNull(string.Join("; ", planned.Problems.Select(p => p.Message)));
        plan.Steps.Select(s => s.Type).ShouldBe(compiler
            ? [PipelineSteps.GitFetch, PipelineSteps.TherionInputs, PipelineSteps.TherionCompile, PipelineSteps.ReleaseRecord]
            : [PipelineSteps.GitFetch, PipelineSteps.ReleaseRecord]);
        PipelineSchemaValidation.PlanProblems(plan, new PipelineStepCatalogue()).ShouldBeEmpty();
        if (compiler)
        {
            plan.Steps.Single(s => s.Type == PipelineSteps.TherionInputs).Parameters.GetProperty("everyCommit").GetBoolean().ShouldBe(everyCommit);
        }
    }

    [Fact]
    public void A_target_whose_every_commit_is_not_true_or_false_is_refused()
    {
        var read = Infrastructure.Pipelines.Planning.PipelineYamlReader.Read(System.Text.Encoding.UTF8.GetBytes(
            "version: 1\nkind: therion-project\ntargets:\n  - id: main\n    thconfig: thconfig\n    everyCommit: often\n"));
        var result = Infrastructure.Pipelines.Planning.PipelineFileValidator.Validate(read.Root!, read.Positions, read.PlainScalars);

        result.Definition.ShouldBeNull();
        result.Problems.ShouldNotBeEmpty();
    }

    private static IReadOnlyList<string> Problems(string schemaJson, JsonNode instance)
    {
        using var document = JsonDocument.Parse(instance.ToJsonString());
        return PipelineSchemaValidation.Validate(schemaJson, document.RootElement);
    }

    private static JsonObject Changed(JsonObject original, Action<JsonObject> change)
    {
        var copy = original.DeepClone().AsObject();
        change(copy);
        return copy;
    }

    private static IEnumerable<string> Patterns(JsonNode node)
    {
        var pending = new Stack<JsonNode>();
        pending.Push(node);
        while (pending.Count > 0)
        {
            switch (pending.Pop())
            {
                case JsonObject members:
                    foreach (var (key, child) in members)
                    {
                        if (key == "pattern" && child is JsonValue value && value.TryGetValue<string>(out var pattern))
                        {
                            yield return pattern;
                        }
                        else if (child is not null)
                        {
                            pending.Push(child);
                        }
                    }

                    break;
                case JsonArray items:
                    foreach (var child in items.OfType<JsonNode>())
                    {
                        pending.Push(child);
                    }

                    break;
            }
        }
    }

    private static IReadOnlyList<string> MetaProblems(string schemaJson)
    {
        using var document = JsonDocument.Parse(schemaJson);
        var result = MetaSchemas.Draft202012.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        if (!result.IsValid)
        {
            return [.. (result.Details ?? []).Where(d => d.Errors is { Count: > 0 }).SelectMany(d => d.Errors!.Values)];
        }

        Should.NotThrow(() => JsonSchema.FromText(schemaJson, new BuildOptions { SchemaRegistry = new SchemaRegistry() }));
        return [];
    }
}
