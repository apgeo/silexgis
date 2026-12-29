// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Json;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Pipelines;

/// <summary>What the installation's compiler can do, as the planner is told it.</summary>
/// <param name="Available">Whether there is a compiler at all.</param>
/// <param name="Confined">Whether a compile can reach nothing but the project it is given.</param>
/// <param name="TimeoutSeconds">How long one compile may take, as the compiler is configured.</param>
/// <param name="UnavailableWarning">
/// With nothing available: the warning the plan carries in place of
/// <see cref="PipelinePlanner.CompilerUnavailableWarning"/>, which is
/// <see cref="PipelinePlanner.WorkersMayNotReceiveWarning"/>; null for the usual one.
/// </param>
public sealed record CompilerState(bool Available, bool Confined, int TimeoutSeconds, string? UnavailableWarning = null);

/// <summary>One target of a resolved definition: one Therion configuration built with its outputs.</summary>
/// <param name="Id">The target's id.</param>
/// <param name="Thconfig">The Therion configuration, relative to the repository's root.</param>
/// <param name="Scale">The drawings' scale as 1 to this; null for the installation's default.</param>
/// <param name="Outputs">Catalogue names of the outputs it takes; null or empty for the installation's defaults.</param>
/// <param name="OutputIds">The id each output is known by, by catalogue name; an output not named here is known by its catalogue name.</param>
/// <param name="EveryCommit">Whether the definition asks for every commit to be compiled, even one that changes nothing the build reads.</param>
public sealed record PlannerTarget(
    string Id, string Thconfig, int? Scale, IReadOnlyList<string>? Outputs, IReadOnlyDictionary<string, string>? OutputIds,
    bool EveryCommit = false)
{
    /// <summary>Whether the configuration's own <c>export</c> commands are kept.</summary>
    public bool OwnExports { get; init; }

    /// <summary>
    /// The files of the configuration's own exports taken as outputs, each under its id. A target
    /// whose definition names only taken files gets none of the installation's default outputs: it
    /// said what it wants.
    /// </summary>
    public IReadOnlyList<PlannerTake> Take { get; init; } = [];

    /// <summary>What publishing each output the definition names does, resolved, by the output's id; null when it names none.</summary>
    public IReadOnlyDictionary<string, Publishing.OutputPublish>? Publish { get; init; }

    /// <summary>Whether publishing writes the survey's figures into the cave's record; null keeps both.</summary>
    public PipelineCaveRecord? CaveRecord { get; init; }
}

/// <summary>A file of the configuration's own exports taken as an output.</summary>
/// <param name="Id">The output's id.</param>
/// <param name="Path">The file, relative to the repository's root, in normal form.</param>
public sealed record PlannerTake(string Id, string Path);

/// <summary>Everything a plan is made from.</summary>
/// <param name="RunId">The run planned.</param>
/// <param name="ProjectId">Its pipeline project.</param>
/// <param name="Ref">The ref built.</param>
/// <param name="Commit">The commit the fetch read.</param>
/// <param name="CommitTime">The commit's time, when the snapshot told it.</param>
/// <param name="FetchParameters">The parameters the fetch step was started with.</param>
/// <param name="Targets">The resolved definition's targets, in the file's order: one to sixteen.</param>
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
/// <param name="TrialScale">
/// For a trial build, the scale it draws at in place of the definition's, as 1 to this; null for
/// an ordinary build. A trial compiles and records nothing.
/// </param>
/// <param name="JoinId">
/// For the trial build of a join, the join whose changed files are put into the commit before it is
/// read and compiled; null for any other build. It records nothing either.
/// </param>
/// <param name="JoinChangeSet">With <paramref name="JoinId"/>, the hash of the set of changed files.</param>
public sealed record PlannerInput(
    Guid RunId,
    Guid ProjectId,
    string Ref,
    string Commit,
    DateTimeOffset? CommitTime,
    JsonElement FetchParameters,
    IReadOnlyList<PlannerTarget> Targets,
    string DefinitionHash,
    PipelineDefinitionSource Source,
    string? Template,
    int DefaultScale,
    IReadOnlyList<string> DefaultOutputs,
    IReadOnlyList<string> AlwaysOutputs,
    CompilerState Compiler,
    Guid? RetryOf,
    string? RetryFrom,
    bool EveryCommit = false,
    int? TrialScale = null,
    Guid? JoinId = null,
    string? JoinChangeSet = null)
{
    /// <summary>What the definition has each build checked for; null for nothing.</summary>
    public IReadOnlyList<Checks.PipelineCheck>? Checks { get; init; }

    /// <summary>The steps the definition adds after its compiles, in an order they can run in; null for none.</summary>
    public IReadOnlyList<Steps.PipelineExtraStep>? Steps { get; init; }

    /// <summary>The stages the definition describes, which the release keeps; null for none.</summary>
    public IReadOnlyList<Stages.PipelineStageRule>? Stages { get; init; }
}

/// <summary>
/// Makes a run's plan from a resolved definition: the fetch the run started with, then for each
/// target, in the definition's order, the reading of what its build reads and a compile keyed on
/// that reading; then one step that records the build's release from every compile — or, where this
/// installation cannot compile a repository, the fetch and a release of the commit's archive, with a
/// warning saying why.
/// </summary>
/// <remarks>
/// <para>
/// Each target is read and compiled on its own, so a commit that changes the files of one target
/// compiles that one again and reuses the others. Nothing a plan holds writes to a cave: a build
/// ends with its release, and only a publication of that release changes what a cave shows.
/// </para>
/// <para>
/// A trial build (<see cref="PlannerInput.TrialScale"/>) is the same plan with the scale it was
/// asked for given to every reading and compile as the build's own, and without the step at the
/// end: it makes the commit's files at that scale and records nothing. Its readings and compiles
/// are keyed as an ordinary build's with that scale would be, so an ordinary build at that scale
/// later reuses them.
/// </para>
/// <para>
/// The trial build of a join (<see cref="PlannerInput.JoinId"/>) is the commit's own plan with one step
/// after the fetch, which puts the join's changed files into the commit's; every reading and compile
/// is given that step's files in place of the fetch's. It has no step at the end either.
/// </para>
/// </remarks>
/// <remarks>
/// Pure: the same input gives the same plan, byte for byte. A plan it makes that does not check is
/// a defect of the planner, answered as a problem rather than handed to the engine.
/// </remarks>
public static class PipelinePlanner
{
    /// <summary>The kind of project every plan of this version builds.</summary>
    public const string ProjectKind = PipelineDefinition.TherionProjectKind;

    public const string FetchStepId = "fetch";

    /// <summary>The step that puts a join's changed files into the commit, in the trial build of a join.</summary>
    public const string JoinStepId = "join";

    /// <summary>The step that records a build's release, after every target's compile.</summary>
    public const string ReleaseStepId = "release";

    /// <summary>The step that judges a build by the definition's checks, before its release is recorded.</summary>
    public const string ChecksStepId = "checks";

    /// <summary>A step the definition adds: this followed by its id.</summary>
    public const string ExtraStepPrefix = "step.";

    /// <summary>The step that reads what a target's build reads: this followed by the target's id.</summary>
    public const string InputsStepPrefix = "inputs.";

    /// <summary>The compile step's id is this followed by the target's id.</summary>
    public const string CompileStepPrefix = "compile.";

    public const string CompilerUnavailableWarning = "pipeline.compiler_unavailable";

    public const string CompilerUnconfinedWarning = "pipeline.compiler_unconfined";

    /// <summary>
    /// There are build workers and this repository may be sent to none of them, and this server has
    /// no compiler of its own: the commit is archived, as it was before there were workers.
    /// </summary>
    public const string WorkersMayNotReceiveWarning = "pipeline.workers_may_not_receive";

    public const string RetryStepGoneWarning = "pipeline.retry_step_gone";

    /// <summary>A trial build was asked of an installation that cannot compile a repository: there is nothing to try.</summary>
    public const string TrialNeedsCompilerCode = PipelineFailureSentences.TrialNeedsCompiler;

    /// <summary>
    /// A build's warning that is not the plan's but a step's: the compiler stopped with an error
    /// after writing the survey's model, so the build kept the model and what else was written,
    /// and the outputs it did not write are recorded as missing.
    /// </summary>
    public const string OutputsMissingWarning = "pipeline.outputs_missing";

    /// <summary>
    /// A build's warning that is not the plan's but a step's: the compiler finished without an
    /// error and yet did not write everything asked for — Therion passes over an export it has
    /// nothing to make of, a KML of a survey fixed to no position among them, with a line in its
    /// log — and the outputs it did not write are recorded as missing.
    /// </summary>
    public const string OutputsSkippedWarning = "pipeline.outputs_skipped";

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
        if (input.Targets is not { Count: > 0 and <= PipelineFileLimits.MostTargets } targets)
        {
            return Refused(PipelineDefinition.InvalidCode, "The definition names no target, or more than a build takes.");
        }

        var trial = input.TrialScale is not null || input.JoinId is not null;
        var planned = new List<PlannedTarget>();
        foreach (var target in targets)
        {
            var thconfig = PipelineDefinition.RelativePath(target.Thconfig);
            if (thconfig is null)
            {
                return Refused(PipelineDefinition.InvalidCode, "The Therion configuration is not a path inside the repository.");
            }

            var scale = input.TrialScale ?? target.Scale ?? input.DefaultScale;
            var scaleGiven = input.TrialScale is not null || target.Scale is not null;

            // A target that names only files of its own exports said what it wants: the
            // installation's default outputs are not added to it, the outputs it always takes are.
            IReadOnlyList<string> exports = target.Outputs is { Count: > 0 } named
                ? SurveyOutputs.Effective([.. named], input.DefaultOutputs, [], input.AlwaysOutputs)
                : target.Outputs is not null && target.Take.Count > 0
                    ? [.. SurveyOutputs.Catalogue.Where(input.AlwaysOutputs.Contains)]
                    : SurveyOutputs.Effective(null, input.DefaultOutputs, [], input.AlwaysOutputs);
            var outputIds = exports.ToDictionary(
                name => name,
                name => target.OutputIds is not null && target.OutputIds.TryGetValue(name, out var id) ? id : name,
                StringComparer.Ordinal);
            planned.Add(new PlannedTarget(target, thconfig, scale, scaleGiven, exports, outputIds));
        }

        var fetchType = Type(PipelineSteps.GitFetch);
        var inputsType = Type(PipelineSteps.TherionInputs);
        var compileType = Type(PipelineSteps.TherionCompile);
        var warnings = new List<PlanWarning>();
        var steps = new List<RunPlanStep>
        {
            Step(FetchStepId, fetchType, [], input.FetchParameters, [], (int)fetchType.DefaultTimeout.TotalSeconds, target: null),
        };

        var usable = input.Compiler is { Available: true, Confined: true };
        if (usable)
        {
            // Whose files are read and compiled: the commit's, or the commit's with a join in them.
            var sourceId = FetchStepId;
            if (input.JoinId is { } join)
            {
                var joinType = Type(PipelineSteps.JoinApply);
                sourceId = JoinStepId;
                steps.Add(Step(
                    JoinStepId,
                    joinType,
                    [FetchStepId],
                    Element(new Dictionary<string, object?> { ["join"] = join, ["changeSet"] = input.JoinChangeSet }),
                    [new StepInputRef("source", FetchStepId, "source")],
                    (int)joinType.DefaultTimeout.TotalSeconds,
                    target: null));
            }

            foreach (var target in planned)
            {
                var inputsId = InputsStepPrefix + target.Target.Id;
                var compileId = CompileStepPrefix + target.Target.Id;

                // What shapes the two configurations a build writes is given to the reader as well, so
                // that what it lists holds them: two builds that differ only there never share a key.
                var reading = new Dictionary<string, object>
                {
                    ["thconfig"] = target.Thconfig,
                    ["scale"] = target.Scale,
                    ["scaleGiven"] = target.ScaleGiven,
                    ["exports"] = target.Exports,
                    ["everyCommit"] = input.EveryCommit || target.Target.EveryCommit,
                };
                if (target.Target.OwnExports)
                {
                    reading["ownExports"] = true;
                }

                steps.Add(Step(
                    inputsId,
                    inputsType,
                    [sourceId],
                    Element(reading),
                    [new StepInputRef("source", sourceId, "source")],
                    (int)inputsType.DefaultTimeout.TotalSeconds,
                    target.Target.Id));
                var parameters = Element(new Dictionary<string, object>
                {
                    ["target"] = target.Target.Id,
                    ["thconfig"] = target.Thconfig,
                    ["scale"] = target.Scale,
                    // Without a scale of its own, the compile draws at the project's own layout's
                    // scale when its configuration has one, and at this one otherwise.
                    ["scaleGiven"] = target.ScaleGiven,
                    ["exports"] = target.Exports,
                    ["outputIds"] = target.OutputIds,
                    ["ownExports"] = target.Target.OwnExports,
                    ["take"] = target.Target.Take.Select(t => new Dictionary<string, string> { ["id"] = t.Id, ["path"] = t.Path }).ToList(),
                });
                steps.Add(Step(
                    compileId,
                    compileType,
                    [sourceId, inputsId],
                    parameters,
                    [new StepInputRef("source", sourceId, "source"), new StepInputRef("inputs", inputsId, "inputs")],
                    checked(input.Compiler.TimeoutSeconds + (int)CompileAllowance.TotalSeconds),
                    target.Target.Id));
            }

            // A trial records nothing: it makes the commit's files at another scale, or with a join in
            // them, to be looked at, and what the repository itself builds is what a release holds.
            if (!trial)
            {
                if (input.Checks is { Count: > 0 } checks)
                {
                    steps.Add(ChecksStep(checks, planned));
                }

                foreach (var extra in input.Steps ?? [])
                {
                    steps.Add(ExtraStep(extra));
                }

                steps.Add(ReleaseStep(CompiledMode, planned, steps, input));
            }
        }
        else if (trial)
        {
            return Refused(TrialNeedsCompilerCode, PipelineFailureSentences.For(TrialNeedsCompilerCode));
        }
        else
        {
            warnings.Add(input.Compiler switch
            {
                { Available: true } =>
                    new PlanWarning(CompilerUnconfinedWarning, "This server's compiler does not run in a sandbox, so the commit is archived and not compiled."),
                { UnavailableWarning: WorkersMayNotReceiveWarning } =>
                    new PlanWarning(WorkersMayNotReceiveWarning, "No build machine of this installation may receive this repository, and this server has no survey compiler, so the commit is archived and not compiled."),
                _ =>
                    new PlanWarning(CompilerUnavailableWarning, "This server has no survey compiler, so the commit is archived and not compiled."),
            });
            steps.Add(ReleaseStep(ArchiveMode, planned, steps, input));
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
                input.RetryFrom,
                input.TrialScale,
                input.JoinId is null ? null : true),
            steps,
            warnings.Count > 0 ? warnings : null);

        return RunPlan.Problems(plan, PipelineSteps.Find).Count > 0
            ? Refused(PipelineFailureSentences.PlanInvalid, PipelineFailureSentences.For(PipelineFailureSentences.PlanInvalid))
            : new PlannerResult(plan, []);
    }

    /// <summary>
    /// The step that records the build's release: after every compile, given each one's outputs and
    /// log, with what the definition asks of each target and output; in archive mode, after the
    /// fetch alone, given the commit's snapshot, which is all an archive is keyed on.
    /// </summary>
    private static RunPlanStep ReleaseStep(
        string mode, IReadOnlyList<PlannedTarget> targets, IReadOnlyList<RunPlanStep> before, PlannerInput input)
    {
        var checks = input.Checks;
        var type = Type(PipelineSteps.ReleaseRecord);
        var compiled = mode == CompiledMode;
        var dependsOn = compiled ? before.Select(s => s.Id).ToList() : [FetchStepId];
        var inputs = compiled
            ? targets.SelectMany(t => new[]
            {
                new StepInputRef("outputs", CompileStepPrefix + t.Target.Id, "outputs"),
                new StepInputRef("log", CompileStepPrefix + t.Target.Id, "log"),
            }).ToList()
            : [new StepInputRef("snapshot", FetchStepId, "source")];
        var parameters = new Dictionary<string, object?>
        {
            ["mode"] = mode,
            ["targets"] = targets.Select(t => ReleaseTarget(t, compiled ? input.Steps ?? [] : [])).ToList(),
        };
        if (input.Stages is { Count: > 0 } stages)
        {
            parameters["stages"] = stages;
        }

        if (compiled)
        {
            inputs.AddRange((input.Steps ?? []).Select(s => new StepInputRef("files", ExtraStepPrefix + s.Id, "file")));
        }

        if (checks is { Count: > 0 })
        {
            // A commit that is only archived has nothing to check: its release says which checks it
            // was to be held to and that none was made.
            if (compiled)
            {
                inputs.Add(new StepInputRef("checks", ChecksStepId, "report"));
            }
            else
            {
                parameters["checks"] = checks.Select(CheckParameters).ToList();
            }
        }

        return Step(ReleaseStepId, type, dependsOn, Element(parameters), inputs, (int)type.DefaultTimeout.TotalSeconds, target: null);
    }

    /// <summary>
    /// One step the definition adds: after its target's compile and the steps it needs, given what
    /// its kind takes of them.
    /// </summary>
    private static RunPlanStep ExtraStep(Steps.PipelineExtraStep step)
    {
        var type = Type(step.Uses + "@1");
        var compile = CompileStepPrefix + step.Target;
        var parameters = new Dictionary<string, object?>
        {
            ["target"] = step.Target,
            ["file"] = Steps.ExtraSteps.PathOf(step.Id, step.Uses),
        };
        if (step.Uses != Steps.ExtraSteps.Loops && step.Outputs is not null)
        {
            parameters["outputs"] = step.Outputs;
        }

        if (step.Command is { } command)
        {
            parameters["image"] = command.Image;
            parameters["script"] = command.Script;
            if (command.Seconds is { } seconds)
            {
                parameters["seconds"] = seconds;
            }
        }

        List<StepInputRef> inputs = step.Uses == Steps.ExtraSteps.Loops
            ? [new StepInputRef("log", compile, "log")]
            : [new StepInputRef("outputs", compile, "outputs"), .. step.Steps.Select(s => new StepInputRef("files", ExtraStepPrefix + s, "file"))];
        return Step(
            ExtraStepPrefix + step.Id,
            type,
            [compile, .. step.Needs.Select(n => ExtraStepPrefix + n)],
            Element(parameters),
            inputs,
            (int)type.DefaultTimeout.TotalSeconds,
            step.Target);
    }

    /// <summary>The step that judges the build: after every compile, given each one's outputs and log.</summary>
    private static RunPlanStep ChecksStep(IReadOnlyList<Checks.PipelineCheck> checks, IReadOnlyList<PlannedTarget> targets)
    {
        var type = Type(PipelineSteps.QualityCheck);
        return Step(
            ChecksStepId,
            type,
            [.. targets.Select(t => CompileStepPrefix + t.Target.Id)],
            Element(new Dictionary<string, object?>
            {
                ["checks"] = checks.Select(CheckParameters).ToList(),
                ["targets"] = targets.Select(t => t.Target.Id).ToList(),
            }),
            [.. targets.SelectMany(t => new[]
            {
                new StepInputRef("outputs", CompileStepPrefix + t.Target.Id, "outputs"),
                new StepInputRef("log", CompileStepPrefix + t.Target.Id, "log"),
            })],
            (int)type.DefaultTimeout.TotalSeconds,
            target: null);
    }

    private static Dictionary<string, object> CheckParameters(Checks.PipelineCheck check)
    {
        var parameters = new Dictionary<string, object> { ["uses"] = check.Uses };
        if (check.Target is not null)
        {
            parameters["target"] = check.Target;
        }

        if (check.FailOn is not null)
        {
            parameters["failOn"] = check.FailOn;
        }

        if (check.WarnOn is not null)
        {
            parameters["warnOn"] = check.WarnOn;
        }

        return parameters;
    }

    /// <summary>One target as the record step takes it: what was built, and what publishing each output does.</summary>
    private static Dictionary<string, object?> ReleaseTarget(PlannedTarget target, IReadOnlyList<Steps.PipelineExtraStep> steps)
    {
        var outputs = new List<Dictionary<string, object?>>();
        foreach (var export in target.Exports)
        {
            var id = target.OutputIds[export];
            outputs.Add(ReleaseOutput(id, export, null, target.Target.Publish?.GetValueOrDefault(id) ?? PublishDefaults.For(new PipelineOutput(id, export))));
        }

        foreach (var take in target.Target.Take)
        {
            outputs.Add(ReleaseOutput(
                take.Id,
                null,
                take.Path,
                target.Target.Publish?.GetValueOrDefault(take.Id) ?? PublishDefaults.For(new PipelineOutput(take.Id, null) { FromThconfig = take.Path })));
        }

        // A step's file is a download and nothing more: publishing never writes it anywhere.
        foreach (var step in steps.Where(s => s.Target == target.Target.Id))
        {
            outputs.Add(new Dictionary<string, object?>
            {
                ["id"] = step.Id,
                ["step"] = step.Id,
                ["publish"] = new Dictionary<string, object?> { ["to"] = PublishDefaults.None, ["current"] = false },
            });
        }

        var record = target.Target.CaveRecord;
        return new Dictionary<string, object?>
        {
            ["id"] = target.Target.Id,
            ["thconfig"] = target.Thconfig,
            ["scale"] = target.Scale,
            ["outputs"] = outputs,
            ["caveRecord"] = new Dictionary<string, string>
            {
                ["length"] = record?.Length ?? PipelineCaveRecord.Keep,
                ["depth"] = record?.Depth ?? PipelineCaveRecord.Keep,
            },
        };
    }

    private static Dictionary<string, object?> ReleaseOutput(string id, string? export, string? fromThconfig, OutputPublish publish)
    {
        var resolved = new Dictionary<string, object?> { ["to"] = publish.To, ["current"] = publish.Current };
        if (publish.Title is not null)
        {
            resolved["title"] = publish.Title;
        }

        if (publish.Placement is not null)
        {
            resolved["placement"] = publish.Placement;
        }

        if (publish.Bind is { } bind)
        {
            resolved["bind"] = new Dictionary<string, string?>
            {
                ["persons"] = bind.Persons,
                ["sessions"] = bind.Sessions,
                ["entrances"] = bind.Entrances,
                ["leads"] = bind.Leads,
            };
        }

        var output = new Dictionary<string, object?> { ["id"] = id, ["publish"] = resolved };
        if (export is not null)
        {
            output["export"] = export;
        }
        else
        {
            output["fromThconfig"] = fromThconfig;
        }

        return output;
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

    /// <summary>A target with what the plan settled for it: its configuration in normal form, its scale, its catalogue exports and their ids.</summary>
    private sealed record PlannedTarget(
        PlannerTarget Target, string Thconfig, int Scale, bool ScaleGiven, IReadOnlyList<string> Exports, IReadOnlyDictionary<string, string> OutputIds);
}
