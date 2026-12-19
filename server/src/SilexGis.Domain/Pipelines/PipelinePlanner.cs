// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Json;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Pipelines;

/// <summary>What the installation's compiler can do, as the planner is told it.</summary>
/// <param name="Available">Whether there is a compiler at all.</param>
/// <param name="Confined">Whether a compile can reach nothing but the project it is given.</param>
/// <param name="TimeoutSeconds">How long one compile may take, as the compiler is configured.</param>
public sealed record CompilerState(bool Available, bool Confined, int TimeoutSeconds);

/// <summary>One target of a resolved definition: one Therion configuration built with its outputs.</summary>
/// <param name="Id">The target's id.</param>
/// <param name="Thconfig">The Therion configuration, relative to the repository's root.</param>
/// <param name="Scale">The drawings' scale as 1 to this; null for the installation's default.</param>
/// <param name="Outputs">Catalogue names of the outputs it takes; null or empty for the installation's defaults.</param>
/// <param name="OutputIds">The id each output is known by, by catalogue name; an output not named here is known by its catalogue name.</param>
/// <param name="EveryCommit">Whether the definition asks for every commit to be compiled, even one that changes nothing the build reads.</param>
public sealed record PlannerTarget(
    string Id, string Thconfig, int? Scale, IReadOnlyList<string>? Outputs, IReadOnlyDictionary<string, string>? OutputIds,
    bool EveryCommit = false);

/// <summary>Everything a plan is made from.</summary>
/// <param name="RunId">The run planned.</param>
/// <param name="ProjectId">Its pipeline project.</param>
/// <param name="Ref">The ref built.</param>
/// <param name="Commit">The commit the fetch read.</param>
/// <param name="CommitTime">The commit's time, when the snapshot told it.</param>
/// <param name="FetchParameters">The parameters the fetch step was started with.</param>
/// <param name="Target">The resolved definition's target.</param>
/// <param name="DefinitionHash">The hash of the resolved definition.</param>
/// <param name="Source">Whether the definition came from the project's settings or the commit's pipeline file.</param>
/// <param name="Template">The template the definition extends, when it extends one.</param>
/// <param name="DefaultScale">The installation's scale for a target that names none.</param>
/// <param name="DefaultOutputs">The installation's outputs for a target that names none.</param>
/// <param name="AlwaysOutputs">Outputs the installation takes from every build.</param>
/// <param name="Compiler">What the installation's compiler can do.</param>
/// <param name="RetryOf">The run this one runs again, for a retry.</param>
/// <param name="RetryFrom">The step a retry runs again from.</param>
/// <param name="EveryCommit">
/// Whether the installation compiles every commit, even one that changes nothing a survey reads;
/// a definition can ask for it too, never against it.
/// </param>
public sealed record PlannerInput(
    Guid RunId,
    Guid ProjectId,
    string Ref,
    string Commit,
    DateTimeOffset? CommitTime,
    JsonElement FetchParameters,
    PlannerTarget Target,
    string DefinitionHash,
    PipelineDefinitionSource Source,
    string? Template,
    int DefaultScale,
    IReadOnlyList<string> DefaultOutputs,
    IReadOnlyList<string> AlwaysOutputs,
    CompilerState Compiler,
    Guid? RetryOf,
    string? RetryFrom,
    bool EveryCommit = false);

/// <summary>
/// Makes a run's plan from a resolved definition: the fetch the run started with, the reading of
/// what the target's build reads, a compile of the target keyed on that reading, and the import of
/// what it made — or, where this installation cannot compile a repository, the fetch and an archive
/// of the commit, with a warning saying why.
/// </summary>
/// <remarks>
/// Pure: the same input gives the same plan, byte for byte. A plan it makes that does not check is
/// a defect of the planner, answered as a problem rather than handed to the engine.
/// </remarks>
public static class PipelinePlanner
{
    /// <summary>The kind of project every plan of this version builds.</summary>
    public const string ProjectKind = PipelineDefinition.TherionProjectKind;

    public const string FetchStepId = "fetch";

    public const string IngestStepId = "ingest";

    /// <summary>The step that reads what a target's build reads: this followed by the target's id.</summary>
    public const string InputsStepPrefix = "inputs.";

    /// <summary>The compile step's id is this followed by the target's id.</summary>
    public const string CompileStepPrefix = "compile.";

    public const string CompilerUnavailableWarning = "pipeline.compiler_unavailable";

    public const string CompilerUnconfinedWarning = "pipeline.compiler_unconfined";

    public const string RetryStepGoneWarning = "pipeline.retry_step_gone";

    /// <summary>
    /// A build's warning that is not the plan's but a step's: the compiler stopped with an error
    /// after writing the survey's model, so the build imported the model and what else was written,
    /// and the outputs it did not write are recorded as missing.
    /// </summary>
    public const string OutputsMissingWarning = "pipeline.outputs_missing";

    /// <summary>
    /// A build's warning that is not the plan's but the compile's: lines of the repository's own
    /// <c>therion.ini</c> that could have named the programs a compile runs were left out of it.
    /// </summary>
    public const string TherionIniLinesDroppedWarning = "pipeline.therion_ini_lines_dropped";

    public const string CompiledMode = "compiled";

    public const string ArchiveMode = "archive";

    /// <summary>
    /// What the compile step's timeout adds to the compiler's own: room to unpack the snapshot and
    /// write the configuration, and enough beyond the compiler client's own deadline — the
    /// compiler's timeout plus two minutes of waiting for the compile service's one slot — that
    /// the engine never pre-empts the client's telling a Therion timeout from a wait.
    /// </summary>
    public static readonly TimeSpan CompileAllowance = TimeSpan.FromSeconds(480);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static PlannerResult Plan(PlannerInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var target = input.Target;
        var thconfig = PipelineDefinition.RelativePath(target.Thconfig);
        if (thconfig is null)
        {
            return Refused(PipelineDefinition.InvalidCode, "The Therion configuration is not a path inside the repository.");
        }

        var scale = target.Scale ?? input.DefaultScale;
        var exports = SurveyOutputs.Effective(target.Outputs is { Count: > 0 } named ? [.. named] : null, input.DefaultOutputs, [], input.AlwaysOutputs);
        var outputIds = exports.ToDictionary(
            name => name,
            name => target.OutputIds is not null && target.OutputIds.TryGetValue(name, out var id) ? id : name,
            StringComparer.Ordinal);

        var fetchType = Type(PipelineSteps.GitFetch);
        var inputsType = Type(PipelineSteps.TherionInputs);
        var ingestType = Type(PipelineSteps.IngestUpload);
        var archiveType = Type(PipelineSteps.IngestArchive);
        var compileType = Type(PipelineSteps.TherionCompile);
        var warnings = new List<PlanWarning>();
        var steps = new List<RunPlanStep>
        {
            Step(FetchStepId, fetchType, [], input.FetchParameters, [], (int)fetchType.DefaultTimeout.TotalSeconds, target: null),
        };

        var usable = input.Compiler is { Available: true, Confined: true };
        if (usable)
        {
            var inputsId = InputsStepPrefix + target.Id;
            var compileId = CompileStepPrefix + target.Id;

            // What shapes the two configurations a build writes is given to the reader as well, so
            // that what it lists holds them: two builds that differ only there never share a key.
            steps.Add(Step(
                inputsId,
                inputsType,
                [FetchStepId],
                Element(new Dictionary<string, object>
                {
                    ["thconfig"] = thconfig,
                    ["scale"] = scale,
                    ["scaleGiven"] = target.Scale is not null,
                    ["exports"] = exports,
                    ["everyCommit"] = input.EveryCommit || target.EveryCommit,
                }),
                [new StepInputRef("source", FetchStepId, "source")],
                (int)inputsType.DefaultTimeout.TotalSeconds,
                target.Id));
            var parameters = Element(new Dictionary<string, object>
            {
                ["target"] = target.Id,
                ["thconfig"] = thconfig,
                ["scale"] = scale,
                // Without a scale of its own, the compile draws at the project's own layout's
                // scale when its configuration has one, and at this one otherwise.
                ["scaleGiven"] = target.Scale is not null,
                ["exports"] = exports,
                ["outputIds"] = outputIds,
            });
            steps.Add(Step(
                compileId,
                compileType,
                [FetchStepId, inputsId],
                parameters,
                [new StepInputRef("source", FetchStepId, "source"), new StepInputRef("inputs", inputsId, "inputs")],
                checked(input.Compiler.TimeoutSeconds + (int)CompileAllowance.TotalSeconds),
                target.Id));
            // The import records the build's settings on the version it makes, so they are its own
            // parameters too: an import is reused only by one that would have recorded the same. The
            // compile's outputs alone do not say them — two sets of output ids give the same files.
            steps.Add(Step(
                IngestStepId,
                ingestType,
                [FetchStepId, inputsId, compileId],
                Element(new Dictionary<string, object?>
                {
                    ["into"] = "survey-upload",
                    ["mode"] = CompiledMode,
                    ["target"] = target.Id,
                    ["thconfig"] = thconfig,
                    ["scale"] = scale,
                    ["exports"] = exports,
                    ["outputIds"] = outputIds,
                }),
                [
                    new StepInputRef("source", FetchStepId, "source"),
                    new StepInputRef("inputs", inputsId, "inputs"),
                    new StepInputRef("config", compileId, "config"),
                    new StepInputRef("outputs", compileId, "outputs"),
                    new StepInputRef("log", compileId, "log"),
                ],
                (int)ingestType.DefaultTimeout.TotalSeconds,
                target.Id));
        }
        else
        {
            warnings.Add(input.Compiler.Available
                ? new PlanWarning(CompilerUnconfinedWarning, "This server's compiler does not run in a sandbox, so the commit is archived and not compiled.")
                : new PlanWarning(CompilerUnavailableWarning, "This server has no survey compiler, so the commit is archived and not compiled."));
            steps.Add(Step(
                IngestStepId,
                archiveType,
                [FetchStepId],
                Element(new Dictionary<string, object?>
                {
                    ["into"] = "survey-upload",
                    ["mode"] = ArchiveMode,
                    ["target"] = target.Id,
                    ["thconfig"] = thconfig,
                    ["scale"] = scale,
                }),
                [new StepInputRef("source", FetchStepId, "source")],
                (int)archiveType.DefaultTimeout.TotalSeconds,
                target.Id));
        }

        if (input.RetryFrom is { } retryFrom && steps.All(s => s.Id != retryFrom))
        {
            warnings.Add(new PlanWarning(
                RetryStepGoneWarning, "The step the build is run again from is not in the build any more, so nothing earlier is reused."));
        }

        var plan = new RunPlan(
            RunPlan.CurrentSchema,
            new RunPlanIdentity(
                input.ProjectId,
                input.Ref,
                input.Commit,
                input.DefinitionHash,
                input.RunId,
                ProjectKind,
                input.CommitTime,
                input.Source == PipelineDefinitionSource.Repository ? "repository" : "project",
                input.Template,
                input.RetryOf,
                input.RetryFrom),
            steps,
            warnings.Count > 0 ? warnings : null);

        return RunPlan.Problems(plan, PipelineSteps.Find).Count > 0
            ? Refused(PipelineFailureSentences.PlanInvalid, PipelineFailureSentences.For(PipelineFailureSentences.PlanInvalid))
            : new PlannerResult(plan, []);
    }

    private static RunPlanStep Step(
        string id, IStepType type, IReadOnlyList<string> dependsOn, JsonElement parameters, IReadOnlyList<StepInputRef> inputs,
        int timeoutSeconds, string? target) =>
        new(
            id,
            StepTypeName.Of(type),
            dependsOn,
            type.Placement,
            parameters,
            type.Sandbox,
            CanonicalJson.Hash(parameters),
            type.Placement == StepPlacements.Api
                ? new StepRunnerSpec(StepRunnerSpec.InProcess)
                : new StepRunnerSpec(StepRunnerSpec.Service, StepPlacements.CapabilityOf(type.Placement)),
            inputs,
            [.. type.Outputs.Select(p => new StepOutputSpec(p.Name, p.Kind, p.Many))],
            new StepResources(type.ResourceClass, timeoutSeconds),
            type.Cancellable,
            target);

    private static IStepType Type(string name) =>
        PipelineSteps.Find(name) ?? throw new InvalidOperationException($"The step type {name} is not in the catalogue.");

    private static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value, Json);

    private static PlannerResult Refused(string code, string message) => new(null, [new PipelineProblem(code, message)]);
}
