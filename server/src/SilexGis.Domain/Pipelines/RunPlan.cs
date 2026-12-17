// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SilexGis.Domain.Pipelines;

/// <summary>Where a step runs: inside the application, or on a worker offering a capability.</summary>
public static class StepPlacements
{
    public const string Api = "api";

    public const string TherionWorker = "worker:therion";
}

/// <summary>What a step is allowed while it runs.</summary>
/// <param name="Network">Whether it may reach the network: <c>none</c> or <c>egress</c>.</param>
/// <param name="Inputs">How it sees its inputs: <c>read-only</c>.</param>
public sealed record StepSandbox(string Network, string Inputs);

/// <summary>One step of a plan.</summary>
/// <param name="Id">Its id within the plan.</param>
/// <param name="Type">The step type and its version, such as <c>therion.compile@1</c>.</param>
/// <param name="DependsOn">The ids of the steps it waits for.</param>
/// <param name="Placement">Where it runs (<see cref="StepPlacements"/>).</param>
/// <param name="Parameters">What it is run with, as a JSON object.</param>
/// <param name="Sandbox">What it is allowed, for a step that runs over the repository's content; null for one that does not.</param>
public sealed record RunPlanStep(
    string Id,
    string Type,
    IReadOnlyList<string> DependsOn,
    string Placement,
    JsonElement Parameters,
    StepSandbox? Sandbox);

/// <summary>Which build a plan is for.</summary>
/// <param name="Project">The pipeline project.</param>
/// <param name="Ref">The ref built.</param>
/// <param name="Commit">The commit built.</param>
/// <param name="DefinitionHash">The hash of the definition the plan was made from.</param>
public sealed record RunPlanIdentity(Guid Project, string Ref, string Commit, string DefinitionHash);

/// <summary>
/// What a run does, in a form that names no tool that carries it out: the steps, what each is
/// given, what each waits for and what it is allowed. Stored with the run, versioned by
/// <see cref="Schema"/>.
/// </summary>
/// <remarks>
/// The application runs a plan itself, step after step. The plan is kept in this form, rather than
/// as code, so that whatever orders steps later — a step walk that follows the dependencies, or a
/// workflow engine — is given the same thing the application is given now.
/// </remarks>
public sealed record RunPlan(string Schema, RunPlanIdentity Run, IReadOnlyList<RunPlanStep> Steps)
{
    public const string CurrentSchema = "silexgis/run-plan@1";

    public const string FetchStep = "fetch";

    public const string CompileStep = "compile";

    public const string IngestStep = "ingest";

    public const string FetchType = "git.fetch@1";

    public const string CompileType = "therion.compile@1";

    public const string IngestType = "ingest.upload@1";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static RunPlan? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<RunPlan>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The plan for building <paramref name="commit"/> of a project under the default template:
    /// fetch the commit, compile its configuration with the outputs an upload takes, import what
    /// was compiled as the next version of the project's survey.
    /// </summary>
    public static RunPlan ForDefaultTemplate(
        Guid project, string gitRef, string commit, PipelineDefinition definition, IReadOnlyList<string> outputs, int scale)
    {
        var none = new StepSandbox("none", "read-only");
        return new RunPlan(
            CurrentSchema,
            new RunPlanIdentity(project, gitRef, commit, definition.Hash()),
            [
                new RunPlanStep(FetchStep, FetchType, [], StepPlacements.Api, Element(new { gitRef, commit }), null),
                new RunPlanStep(
                    CompileStep,
                    CompileType,
                    [FetchStep],
                    StepPlacements.TherionWorker,
                    Element(new { thconfig = definition.Inputs.Thconfig, outputs, scale }),
                    none),
                new RunPlanStep(IngestStep, IngestType, [CompileStep], StepPlacements.Api, Element(new { into = "survey-upload" }), null),
            ]);
    }

    private static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value, Json);
}
