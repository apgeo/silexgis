// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Json.Schema;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>
/// The pipeline's documents checked against their JSON Schemas: a run plan, a step's parameters,
/// a step's result. The half of a plan's checks that needs the schema library; the other half is
/// <see cref="RunPlan.Problems"/>, and <see cref="PlanProblems"/> runs the two together.
/// </summary>
/// <remarks>
/// Formats are asserted, not only annotated: a result whose attempt id is not a uuid is refused,
/// not passed with a note. Each schema is built with a registry of its own — the library's shared
/// one is a plain dictionary that concurrent builds can corrupt, and none of these schemas refers
/// to anything outside itself.
/// </remarks>
public static class PipelineSchemaValidation
{
    private static readonly EvaluationOptions Options = new()
    {
        OutputFormat = OutputFormat.List,
        RequireFormatValidation = true,
    };

    /// <summary>What is wrong with <paramref name="instance"/> against <paramref name="schemaJson"/>, each as <c>pointer: message</c>; empty when it is valid.</summary>
    public static IReadOnlyList<string> Validate(string schemaJson, JsonElement instance)
    {
        var schema = JsonSchema.FromText(schemaJson, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
        var result = schema.Evaluate(instance, Options);
        if (result.IsValid)
        {
            return [];
        }

        var errors = (result.Details ?? [])
            .Where(d => d.Errors is { Count: > 0 })
            .SelectMany(d => d.Errors!.Select(e => $"{Location(d)}: {e.Value}"))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return errors.Count > 0 ? errors : ["/: does not match the schema"];
    }

    /// <summary>Whether a step's result is a valid <c>silexgis/step-result@1</c> document.</summary>
    public static bool IsValidResult(JsonElement result) => Validate(PipelineSchemas.StepResultV1, result).Count == 0;

    /// <summary>
    /// Everything wrong with a plan: <see cref="RunPlan.Problems"/>, the plan against
    /// <c>silexgis/run-plan@2</c>, and each step's parameters against its type's schema.
    /// </summary>
    public static IReadOnlyList<string> PlanProblems(RunPlan plan, IStepCatalogue catalogue)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(catalogue);
        var problems = new List<string>(RunPlan.Problems(plan, catalogue.Find));
        if (!plan.IsExecutable)
        {
            return problems;
        }

        using (var document = JsonDocument.Parse(plan.ToJson()))
        {
            problems.AddRange(Validate(PipelineSchemas.RunPlanV2, document.RootElement)
                .Select(e => $"The plan does not match its format at {e}."));
        }

        problems.AddRange(ParameterProblems(plan, catalogue));
        return problems;
    }

    /// <summary>Each step's parameters against its type's parameter schema; steps of a type the catalogue lacks are left to <see cref="RunPlan.Problems"/>.</summary>
    public static IReadOnlyList<string> ParameterProblems(RunPlan plan, IStepCatalogue catalogue)
    {
        var problems = new List<string>();
        foreach (var step in plan.Steps)
        {
            var type = catalogue.Find(step.Type);
            if (type is null || type.Retired || step.Parameters.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            problems.AddRange(Validate(type.ParameterSchemaJson, step.Parameters)
                .Select(e => $"The step '{step.Id}' has parameters its type does not accept, at {e}."));
        }

        return problems;
    }

    private static string Location(EvaluationResults detail)
    {
        var location = detail.InstanceLocation.ToString();
        return location.Length == 0 ? "/" : location;
    }
}
