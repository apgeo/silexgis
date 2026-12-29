// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Pipelines.Steps;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Runners;
using SilexGis.Infrastructure.Pipelines.Store;
using Therion.Cave3D.Parsing;

namespace SilexGis.Infrastructure.Pipelines.Steps;

/// <summary>
/// <c>release.record@1</c>: what a build made, recorded as the next release of its link — the files
/// of every target's outputs by their hashes, what the definition asks of each, what was asked for
/// and not made, the compilers that made them and what each target's model measures. Nothing is
/// written to a cave and nobody is told: a release waits to be published.
/// </summary>
/// <remarks>
/// <para>
/// The release is made once per run, in one transaction under the run's lock and its number under
/// the link's, and the run names it in the same transaction: an attempt that starts again — after
/// a restart, or a failure in passing — ends with the release the run already names.
/// </para>
/// <para>
/// It reads the compiles' rows, never their files: its inputs are given by reference
/// (<see cref="IStepType.InputsByReference"/>), and only each target's log and one model are read
/// from the build store, for its figures. A release's files stay in the store under the compiles' rows; it holds
/// their hashes and nothing more.
/// </para>
/// </remarks>
public sealed class ReleaseRecordStep(
    SilexGisDbContext db,
    PipelineArtefactStore store,
    ILogger<ReleaseRecordStep> logger) : IApiStep
{
    /// <summary>The largest log read for its figures; a larger one leaves the target's figures out.</summary>
    public const long MaxLogBytes = 16 * 1024 * 1024;

    /// <summary>The largest model read for its figures; a larger one leaves the length and the depth out.</summary>
    public const long MaxModelBytes = 256L * 1024 * 1024;

    /// <summary>The prefix every output of a compile has: the folder a compile writes its outputs to.</summary>
    private const string FilesPrefix = TherionCompileStepRunner.FilesFolder + "/";

    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public string Type => PipelineSteps.ReleaseRecord;

    public async Task<StepResult> ExecuteAsync(ApiStepContext context, CancellationToken ct)
    {
        var request = context.Request;
        var parameters = ReleaseParameters.Read(request.Parameters)
            ?? throw new ApiStepRefusal(PipelineFailureSentences.StepRefusedInput, "The release's settings could not be read from its plan.");
        var run = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == request.RunId, ct);
        if (await StandingAsync(run.ReleaseId, ct) is { } standing)
        {
            return Done(request, standing.Id, standing.Number, parameters.Mode);
        }

        var plan = run.Plan is null ? null : RunPlan.Parse(run.Plan);
        var planStep = plan?.Steps.FirstOrDefault(s => s.Id == request.StepId)
            ?? throw new ApiStepRefusal(PipelineFailureSentences.StepRefusedInput, "The release's step is not in its build's plan.");
        var compiled = parameters.Mode == PipelinePlanner.CompiledMode
            ? await GatherAsync(run.Id, planStep, parameters, ct)
            : Gathered.Archive with
            {
                Checks = PipelineChecks.Judge(
                    parameters.Checks, [.. parameters.Targets.Select(t => t.Id)], (_, _) => CheckMeasure.Not(CheckMeasure.NotCompiled)),
            };

        var made = await RecordAsync(run, context.ProjectId, parameters, compiled, ct);
        logger.LogInformation("Build {RunId} recorded release {Number} of link {ProjectId}", run.Id, made.Number, context.ProjectId);
        return Done(request, made.Id, made.Number, parameters.Mode);
    }

    /// <summary>
    /// An earlier record stands in for this one while the release it made is still there and the
    /// link's newest: no release of the link has a higher number. A commit that goes back to earlier
    /// content would otherwise end the build pointing at an old release while a newer one stands.
    /// Nor does a release measured by an earlier rule stand in: its length and depth would be wrong
    /// for as long as the survey does not change.
    /// </summary>
    public async Task<bool> StillHoldsAsync(JsonElement resultData, CancellationToken ct)
    {
        if (resultData.ValueKind != JsonValueKind.Object
            || !resultData.TryGetProperty("releaseId", out var id) || id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var releaseId))
        {
            return false;
        }

        var made = await db.PipelineReleases.AsNoTracking()
            .Where(r => r.Id == releaseId)
            .Select(r => new { r.PipelineProjectId, r.Number, r.Figures })
            .FirstOrDefaultAsync(ct);
        return made is not null
            && MeasuredAsNow(made.Figures)
            && !await db.PipelineReleases.AsNoTracking().AnyAsync(r => r.PipelineProjectId == made.PipelineProjectId && r.Number > made.Number, ct);
    }

    /// <summary>Whether every target's figures were measured by the rule they are measured by now; an archive has none.</summary>
    private static bool MeasuredAsNow(string figures) =>
        JsonNode.Parse(figures) is JsonObject targets
        && targets.All(t => t.Value?[ReleaseFigures.MeasuredBy]?.GetValue<string>() == ReleaseFigures.Passages);

    /// <summary>The release a run already names, when it is still there.</summary>
    private async Task<(Guid Id, int Number)?> StandingAsync(Guid? releaseId, CancellationToken ct)
    {
        if (releaseId is not { } id)
        {
            return null;
        }

        var number = await db.PipelineReleases.AsNoTracking().Where(r => r.Id == id).Select(r => (int?)r.Number).FirstOrDefaultAsync(ct);
        return number is { } n ? (id, n) : null;
    }

    /// <summary>
    /// The rows of every compile the step takes from, checked, with each target's tools and figures.
    /// A compile of the plan with no row at all, or an output outside the compile's outputs folder,
    /// refuses the step: the build is not what its plan says.
    /// </summary>
    private async Task<Gathered> GatherAsync(Guid runId, RunPlanStep planStep, ReleaseParameters parameters, CancellationToken ct)
    {
        var producers = (planStep.Inputs ?? []).Select(i => i.Step).Distinct(StringComparer.Ordinal).ToList();
        var steps = await db.PipelineStepRuns.AsNoTracking()
            .Where(s => s.PipelineRunId == runId && producers.Contains(s.StepId))
            .Select(s => new { s.Id, s.StepId, s.TargetId, s.ToolVersion, s.ToolEnvironment })
            .ToListAsync(ct);
        var stepIds = steps.Select(s => s.Id).ToList();
        var rows = await db.PipelineArtefacts.AsNoTracking()
            .Where(a => stepIds.Contains(a.PipelineStepRunId))
            .OrderBy(a => a.Path)
            .ToListAsync(ct);

        var outputs = new List<PipelineArtefact>();
        var tools = new JsonObject();
        var figures = new JsonObject();
        foreach (var target in parameters.Targets)
        {
            var step = steps.FirstOrDefault(s => s.StepId == PipelinePlanner.CompileStepPrefix + target.Id)
                ?? throw new ApiStepRefusal(PipelineFailureSentences.StepRefusedInput, "A target of the release has no compile in its build.");
            var own = rows.Where(a => a.PipelineStepRunId == step.Id).ToList();
            if (own.Count == 0)
            {
                throw new ApiStepRefusal(PipelineFailureSentences.StepRefusedInput, "A compile of the build left nothing to record.");
            }

            foreach (var output in own.Where(a => a.Port == "outputs"))
            {
                if (!output.Path.StartsWith(FilesPrefix, StringComparison.Ordinal) || PipelineDefinition.RelativePath(output.Path) != output.Path)
                {
                    throw new ApiStepRefusal(PipelineFailureSentences.InputRefused, "An output of the compile is not where a compile writes its outputs.");
                }

                outputs.Add(output);
            }

            // The file of each step added to the target, which has the step's name for its output's.
            foreach (var added in target.Outputs.Where(o => o.Step is not null))
            {
                var maker = steps.FirstOrDefault(s => s.StepId == PipelinePlanner.ExtraStepPrefix + added.Step);
                outputs.Add(rows.FirstOrDefault(a => a.PipelineStepRunId == maker?.Id && a.Port == "file" && a.OutputId == added.Id && ExtraSteps.IsStepFile(a.Path))
                    ?? throw new ApiStepRefusal(PipelineFailureSentences.StepRefusedInput, "A step of the build left nothing to record."));
            }

            var tool = new JsonObject { ["toolVersion"] = step.ToolVersion };
            if (step.ToolEnvironment is { } environment)
            {
                tool["toolEnvironment"] = environment;
            }

            tools[target.Id] = tool;
            var measured = own.FirstOrDefault(a => a.Port == "log") is { } log ? await FiguresAsync(log, ct) : new JsonObject();
            measured[ReleaseFigures.MeasuredBy] = ReleaseFigures.Passages;
            if (await PassagesAsync(target, own, ct) is { } passages)
            {
                measured[ReleaseFigures.LengthM] = passages.LengthM;
                measured[ReleaseFigures.DepthM] = passages.DepthM;
            }

            measured["caveRecord"] = new JsonObject { ["length"] = target.CaveRecordLength, ["depth"] = target.CaveRecordDepth };
            figures[target.Id] = measured;
        }

        return new Gathered(outputs, tools, figures) { Checks = await ChecksAsync(planStep, steps.ToDictionary(s => s.StepId, s => s.Id), rows, ct) };
    }

    /// <summary>
    /// What the build's checks found, from the document their step wrote; none for a build without
    /// checks. A document that cannot be read refuses the step: a release that said nothing of its
    /// checks would be published as one that passed them.
    /// </summary>
    private async Task<IReadOnlyList<CheckResult>> ChecksAsync(
        RunPlanStep planStep, Dictionary<string, Guid> steps, IReadOnlyList<PipelineArtefact> rows, CancellationToken ct)
    {
        if ((planStep.Inputs ?? []).FirstOrDefault(i => i.Name == "checks") is not { } asked)
        {
            return [];
        }

        var row = steps.TryGetValue(asked.Step, out var step) ? rows.FirstOrDefault(a => a.PipelineStepRunId == step && a.Port == asked.Output) : null;
        if (row is not null && row.SizeBytes <= CheckReport.MaxBytes && PipelineArtefactStore.IsBlobName(row.Sha256))
        {
            try
            {
                await using var stream = store.OpenRead(row.Sha256);
                using var bytes = new MemoryStream((int)row.SizeBytes);
                await stream.CopyToAsync(bytes, ct);
                if (CheckReport.FromBytes(bytes.ToArray()) is { } results)
                {
                    return results;
                }
            }
            catch (IOException e)
            {
                logger.LogWarning("The results of a build's checks could not be read from the store: {ExceptionType}", e.GetType().Name);
            }
        }

        throw new ApiStepRefusal(PipelineFailureSentences.InputMissing, "What the build's checks found could not be read.");
    }

    /// <summary>
    /// The length and the depth of the passages of the target's model: of the one published into the
    /// cave, or else of any the compile made. Null when it made none that can be read.
    /// </summary>
    private async Task<(double LengthM, double DepthM)?> PassagesAsync(
        ReleaseTargetParameters target, IReadOnlyList<PipelineArtefact> own, CancellationToken ct)
    {
        var published = target.Outputs.Where(o => PublishingRoles.IsModel(o.Publish)).Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
        var models = own
            .Where(a => a.Port == "outputs" && PublishDefaults.Extension(a.Path) is ".lox" or ".3d")
            .OrderBy(a => a.OutputId is { } id && published.Contains(id) ? 0 : 1)
            .ThenBy(a => PublishDefaults.Extension(a.Path) == ".lox" ? 0 : 1);
        foreach (var file in models)
        {
            if (file.SizeBytes > MaxModelBytes || !PipelineArtefactStore.IsBlobName(file.Sha256))
            {
                continue;
            }

            try
            {
                await using var stream = store.OpenRead(file.Sha256);
                using var bytes = new MemoryStream((int)file.SizeBytes);
                await stream.CopyToAsync(bytes, ct);
                var model = CaveModelReader.Read(bytes.ToArray(), Path.GetFileName(file.Path));

                // An extended elevation is a drawing: its lengths and its heights are not the cave's.
                if (!model.IsExtendedElevation && ReleaseFigures.OfPassages(model) is { } passages)
                {
                    return passages;
                }
            }
            catch (Exception e) when (e is CaveFileFormatException or IOException)
            {
                // The compile's file, not a fault of the build: the release is made without the figures.
                logger.LogWarning(
                    "The model {Sha256} of a compile could not be read for its release's figures: {ExceptionType}", file.Sha256, e.GetType().Name);
            }
        }

        return null;
    }

    /// <summary>How a target's log says its survey is placed, or nothing when it cannot be read as Therion's.</summary>
    private async Task<JsonObject> FiguresAsync(PipelineArtefact log, CancellationToken ct)
    {
        if (log.SizeBytes > MaxLogBytes || !PipelineArtefactStore.IsBlobName(log.Sha256))
        {
            return [];
        }

        try
        {
            await using var stream = store.OpenRead(log.Sha256);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return ReleaseFigures.Of(await reader.ReadToEndAsync(ct));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // The log was taken from the store between the compile and now: the release is made
            // without its figures rather than not at all.
            logger.LogWarning("The log {Sha256} of a compile is not in the build store; its release has no figures", log.Sha256);
            return [];
        }
    }

    /// <summary>
    /// The release and its manifest, numbered under the link's lock, and the run naming it — in one
    /// transaction under the run's lock; or the release the run already names, when another attempt
    /// made it first.
    /// </summary>
    private async Task<(Guid Id, int Number)> RecordAsync(
        PipelineRun run, Guid projectId, ReleaseParameters parameters, Gathered compiled, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await PipelineRunsSql.LockAsync(db, run.Id, ct))
        {
            throw new InvalidOperationException($"The run {run.Id} is gone.");
        }

        var locked = await db.PipelineRuns.SingleAsync(r => r.Id == run.Id, ct);
        await db.Entry(locked).ReloadAsync(ct);
        if (await StandingAsync(locked.ReleaseId, ct) is { } standing)
        {
            await transaction.CommitAsync(ct);
            return standing;
        }

        await PipelineStoreSql.LockProjectAsync(db, projectId, ct);
        var number = (await db.PipelineReleases.Where(r => r.PipelineProjectId == projectId).MaxAsync(r => (int?)r.Number, ct) ?? 0) + 1;
        var plan = locked.Plan is null ? null : RunPlan.Parse(locked.Plan);
        var release = new PipelineRelease
        {
            PipelineProjectId = projectId,
            Number = number,
            RunId = locked.Id,
            CoveredCaves = locked.CoveredCaves ?? [await db.PipelineProjects.Where(p => p.Id == projectId).Select(p => p.CaveFeatureId).SingleAsync(ct)],
            SourceRef = locked.Ref,
            CommitSha = locked.CommitSha ?? throw new InvalidOperationException($"The run {run.Id} names no commit."),
            CommitTime = locked.CommitTime,
            DefinitionHash = locked.DefinitionHash ?? plan?.Run.DefinitionHash ?? throw new InvalidOperationException($"The run {run.Id} has no definition."),
            DefinitionSource = locked.DefinitionSource ?? PipelineDefinitionSource.Project,
            Template = plan?.Run.Template,
            Tools = compiled.Tools.ToJsonString(),
            Figures = compiled.Figures.ToJsonString(),
            Missing = JsonSerializer.Serialize(Missing(parameters, compiled), Json),
            Checks = CheckReport.Write(compiled.Checks),
            Stages = parameters.Stages,
            Origin = PipelineReleaseOrigin.Outside,
            ArchiveOnly = parameters.Mode == PipelinePlanner.ArchiveMode,
        };
        db.PipelineReleases.Add(release);
        foreach (var row in Manifest(release.Id, parameters, compiled))
        {
            db.PipelineReleaseOutputs.Add(row);
        }

        locked.ReleaseId = release.Id;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return (release.Id, number);
    }

    /// <summary>
    /// One row per file of each output the parameters name, with what the definition asks of it. An
    /// output of one file is part 0; the files of an output of several are parts 1… in path order.
    /// </summary>
    private static IEnumerable<PipelineReleaseOutput> Manifest(Guid releaseId, ReleaseParameters parameters, Gathered compiled)
    {
        foreach (var target in parameters.Targets)
        {
            foreach (var output in target.Outputs)
            {
                var files = compiled.Outputs.Where(a => a.TargetId == target.Id && a.OutputId == output.Id).OrderBy(a => a.Path, StringComparer.Ordinal).ToList();
                for (var i = 0; i < files.Count; i++)
                {
                    yield return new PipelineReleaseOutput
                    {
                        PipelineReleaseId = releaseId,
                        TargetId = target.Id,
                        OutputId = output.Id,
                        Export = output.Export,
                        Path = files[i].Path,
                        Sha256 = files[i].Sha256,
                        SizeBytes = files[i].SizeBytes,
                        Part = (short)(files.Count == 1 ? 0 : i + 1),
                        Publish = output.Publish,
                    };
                }
            }
        }
    }

    /// <summary>Every output the parameters name that the compile of its target did not make. None for an archive: it makes no output.</summary>
    private static List<Dictionary<string, string>> Missing(ReleaseParameters parameters, Gathered compiled) =>
        parameters.Mode == PipelinePlanner.ArchiveMode
            ? []
            : [.. parameters.Targets.SelectMany(t => t.Outputs
                .Where(o => !compiled.Outputs.Any(a => a.TargetId == t.Id && a.OutputId == o.Id))
                .Select(o => new Dictionary<string, string> { ["target"] = t.Id, ["output"] = o.Id }))];

    private static StepResult Done(StepRequest request, Guid releaseId, int number, string mode) =>
        new(
            StepContract.ResultSchema,
            request.AttemptId,
            StepContract.StatusOk,
            null,
            null,
            [],
            null,
            JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["releaseId"] = releaseId, ["releaseNumber"] = number, ["mode"] = mode }));

    /// <summary>The compiles' output rows, and per target the tools that made them and the figures their logs gave.</summary>
    private sealed record Gathered(IReadOnlyList<PipelineArtefact> Outputs, JsonObject Tools, JsonObject Figures)
    {
        public static Gathered Archive => new([], [], []);

        public IReadOnlyList<CheckResult> Checks { get; init; } = [];
    }
}

/// <summary>The record step's parameters as the planner wrote them.</summary>
internal sealed record ReleaseParameters(string Mode, IReadOnlyList<ReleaseTargetParameters> Targets)
{
    /// <summary>For a build that was not compiled: the checks it was to be held to.</summary>
    public IReadOnlyList<PipelineCheck> Checks { get; init; } = [];

    /// <summary>The stages of the definition, as the release keeps them (JSON); an empty list for none.</summary>
    public string Stages { get; init; } = "[]";

    /// <summary>The parameters, or null when they are not what the planner writes.</summary>
    public static ReleaseParameters? Read(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty("mode", out var mode) || mode.GetString() is not (PipelinePlanner.CompiledMode or PipelinePlanner.ArchiveMode)
            || !parameters.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var read = new List<ReleaseTargetParameters>();
        foreach (var target in targets.EnumerateArray())
        {
            if (target.ValueKind != JsonValueKind.Object
                || !target.TryGetProperty("id", out var id) || id.GetString() is not { } targetId
                || !target.TryGetProperty("outputs", out var outputs) || outputs.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var named = new List<ReleaseOutputParameters>();
            foreach (var output in outputs.EnumerateArray())
            {
                if (output.ValueKind != JsonValueKind.Object
                    || !output.TryGetProperty("id", out var outputId) || outputId.GetString() is not { } oid
                    || !output.TryGetProperty("publish", out var publish) || publish.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                named.Add(new ReleaseOutputParameters(
                    oid,
                    output.TryGetProperty("export", out var export) ? export.GetString() : null,
                    publish.GetRawText(),
                    output.TryGetProperty("step", out var step) ? step.GetString() : null));
            }

            var record = target.TryGetProperty("caveRecord", out var asked) && asked.ValueKind == JsonValueKind.Object ? asked : default;
            read.Add(new ReleaseTargetParameters(
                targetId,
                named,
                Member(record, "length") ?? PipelineCaveRecord.Keep,
                Member(record, "depth") ?? PipelineCaveRecord.Keep));
        }

        return read.Count == 0
            ? null
            : new ReleaseParameters(mode.GetString()!, read)
            {
                Checks = CheckParameters.ReadChecks(parameters) ?? [],
                Stages = parameters.TryGetProperty("stages", out var stages) ? stages.GetRawText() : "[]",
            };
    }

    private static string? Member(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>One target of the record step: its outputs, and what a publication may write into the cave's record.</summary>
internal sealed record ReleaseTargetParameters(string Id, IReadOnlyList<ReleaseOutputParameters> Outputs, string CaveRecordLength, string CaveRecordDepth);

/// <summary>
/// One output: its id, its catalogue name when it has one, what publishing it does, as the planner
/// resolved it (JSON), and the added step that made it, when no compile did.
/// </summary>
internal sealed record ReleaseOutputParameters(string Id, string? Export, string Publish, string? Step = null);
