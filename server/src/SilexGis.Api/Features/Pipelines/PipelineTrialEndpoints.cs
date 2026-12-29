// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Planning;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Steps;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// A build whose map was too large for a page at its scale, tried again at a smaller scale; and a
/// trial that drew every map, its scale taken for good.
/// </summary>
/// <remarks>
/// <para>
/// A trial is a build of the commit the build built, with one parameter given in place of the
/// settings': the scale. It is listed with the other builds and marked as a trial with its scale,
/// keeps its files as they do, and makes no version of the survey: nothing about the survey, the
/// repository or the link's settings changes, so no version ever differs silently from what the
/// repository's own settings build. Starting one needs what building needs — the right to build the link.
/// </para>
/// <para>
/// Taking its scale for good is a change of the link's settings, asked of the right to edit them;
/// the next ordinary build then reads the same files with the same settings as the trial did, and
/// reuses its compile. When the repository's own files give the scale — its pipeline file, which
/// decides the build whole, or its Therion configuration's layout — SilexGIS does not write to the
/// repository: it says which file and line to change.
/// </para>
/// </remarks>
public static class PipelineTrialEndpoints
{
    public const string NotTooLargeCode = "pipeline_run.map_not_too_large";
    public const string NoScaleFitsCode = "pipeline_run.no_scale_fits";
    public const string TrialUnavailableCode = "pipeline_run.trial_unavailable";
    public const string ScaleNotSmallerCode = "pipeline_run.trial_scale_not_smaller";
    public const string NotATrialCode = "pipeline_run.not_a_trial";
    public const string TrialNotDrawnCode = "pipeline_run.trial_not_drawn";
    public const string ScaleInRepositoryCode = "pipeline_run.scale_in_repository";
    public const string ScaleNotInSettingsCode = "pipeline_run.scale_not_in_settings";

    /// <summary>What <see cref="PipelineScaleChangeDto.Where"/> says when the link's settings give the scale.</summary>
    public const string InSettings = "settings";

    /// <summary>What <see cref="PipelineScaleChangeDto.Where"/> says when the repository's pipeline file decides the build.</summary>
    public const string InPipelineFile = "pipeline-file";

    /// <summary>What <see cref="PipelineScaleChangeDto.Where"/> says when the Therion configuration's layout gives the scale.</summary>
    public const string InLayout = "layout";

    internal static RouteGroupBuilder MapPipelineTrialEndpoints(this RouteGroupBuilder api)
    {
        var runs = api.MapGroup("/pipeline-runs/{runId:guid}")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        runs.MapPost("/trial", TryAsync)
            .WithName("tryPipelineRunScale")
            .WithValidation<TryPipelineScaleRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Tries an ended build whose map was too large for its page again at a smaller scale: a trial build of the same commit, marked as one, that makes no version of the survey and changes nothing.");
        runs.MapGet("/scale-change", ScaleChangeAsync)
            .WithName("getPipelineRunScaleChange")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("What taking a trial build's scale for good changes: the link's settings, or the line of the repository's file that gives the scale.");
        runs.MapPost("/scale-change", UseScaleAsync)
            .WithName("usePipelineRunScale")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Takes a trial build's scale into the link's settings, for every build from now on; refused when the repository's own files give the scale.");
        return api;
    }

    private static async Task<Results<Accepted<PipelineRunDto>, UnauthorizedHttpResult, ProblemHttpResult>> TryAsync(
        Guid runId,
        TryPipelineScaleRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.RunAsync(db, access, protection, ctx, runId, PipelineRight.Build, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        // An ended build never moves again, so what is read of it here still holds when the trial
        // is saved; another build starting meanwhile is settled by the one-active-build index.
        var run = found.Value!;
        if (!PipelineStates.IsTerminal(run.Status))
        {
            return ApiProblems.Conflict(PipelineRunEndpoints.NotFinishedCode, "This build has not ended yet.");
        }

        if (run.JoinTrial)
        {
            return ApiProblems.Conflict(PipelineRunEndpoints.JoinTrialCode, "This build tries a survey joined to the project; try the scale on a build of the repository.");
        }

        var steps = await db.PipelineStepRuns.AsNoTracking().Where(s => s.PipelineRunId == runId).ToListAsync(ct);
        if (PipelineRunMapping.MapTooLargeOf(steps) is not { } tooLarge)
        {
            return ApiProblems.Conflict(NotTooLargeCode, "Every map of this build was drawn; there is no smaller scale to try.");
        }

        if (tooLarge.NoScaleFits)
        {
            return ApiProblems.Conflict(NoScaleFitsCode, "By Therion's own limit this map fits a page at no scale a build draws at.");
        }

        var project = await db.PipelineProjects.SingleOrDefaultAsync(p => p.Id == run.PipelineProjectId, ct);
        if (project is null)
        {
            return ApiProblems.NotFound(PipelineAccess.RunNotFoundCode);
        }

        if (run.CommitSha is null || run.PlanSchema != RunPlan.CurrentSchema
            || !PipelineRunMapping.SameSource(run, GitRemote.RefOf(project.Branch), project.SourceChangedAt))
        {
            return ApiProblems.Conflict(
                TrialUnavailableCode, "This build was of another repository or branch than the link builds now; build the repository again instead.");
        }

        if (request.Scale <= tooLarge.DrawnAt)
        {
            return ApiProblems.UnprocessableContent(
                ScaleNotSmallerCode, $"The build drew at 1:{tooLarge.DrawnAt}; give a larger number to draw smaller.");
        }

        if (await PipelineBuilds.BusyAsync(db, project.Id, ct))
        {
            return ApiProblems.Conflict(PipelineEndpoints.BusyCode, "A build of this repository has not finished yet.");
        }

        var trial = PipelineBuilds.Queue(
            db, project, PipelineTrigger.Manual, commit: run.CommitSha, ctx.UserId, clock, trialScale: request.Scale);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (PipelineBuilds.IsAlreadyBuilding(e))
        {
            return ApiProblems.Conflict(PipelineEndpoints.BusyCode, "A build of this repository has not finished yet.");
        }
        catch (DbUpdateException e) when (PipelineBuilds.IsGoneMeanwhile(e))
        {
            return ApiProblems.NotFound(PipelineAccess.RunNotFoundCode);
        }

        return TypedResults.Accepted($"/api/v1/pipeline-runs/{trial.Id}", PipelineRunMapping.Queued(db, trial));
    }

    private static async Task<Results<Ok<PipelineScaleChangeDto>, UnauthorizedHttpResult, ProblemHttpResult>> ScaleChangeAsync(
        Guid runId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PipelineArtefactStore store,
        PipelineTemplateStore templates,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.RunAsync(db, access, protection, ctx, runId, PipelineRight.See, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var run = found.Value!;
        if (run.TrialScale is null)
        {
            return ApiProblems.Conflict(NotATrialCode, "This build is not a trial of another scale.");
        }

        var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == run.PipelineProjectId, ct);
        var rights = await PipelineAccess.RightsAsync(db, access, ctx, project, found.Cave!, ct);
        var change = await ChangeOfAsync(db, store, templates, project, run, ct);
        return change.Problem is { } refused ? refused : TypedResults.Ok(change.Value! with { CanEdit = rights.Edit });
    }

    private static async Task<Results<Ok<PipelineProjectDto>, UnauthorizedHttpResult, ProblemHttpResult>> UseScaleAsync(
        Guid runId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        PipelineArtefactStore store,
        PipelineTemplateStore templates,
        IAppSettingsService settings,
        PipelineAutoPublish autoPublish,
        Infrastructure.Pipelines.Sharing.PipelineShares shares,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        // The settings are the link's: changing them is asked of Edit, as every save of them is.
        var found = await PipelineAccess.RunAsync(db, access, protection, ctx, runId, PipelineRight.Edit, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var run = found.Value!;
        if (run.TrialScale is not { } scale)
        {
            return ApiProblems.Conflict(NotATrialCode, "This build is not a trial of another scale.");
        }

        var steps = await db.PipelineStepRuns.AsNoTracking().Where(s => s.PipelineRunId == runId).ToListAsync(ct);
        if (run.Status != PipelineStatus.Succeeded || PipelineRunMapping.MapTooLargeOf(steps) is not null)
        {
            return ApiProblems.Conflict(TrialNotDrawnCode, "This trial did not draw every map; try a smaller scale first.");
        }

        var project = await db.PipelineProjects.SingleOrDefaultAsync(p => p.Id == run.PipelineProjectId, ct);
        if (project is null)
        {
            return ApiProblems.NotFound(PipelineAccess.RunNotFoundCode);
        }

        var change = await ChangeOfAsync(db, store, templates, project, run, ct);
        if (change.Problem is { } refused)
        {
            return refused;
        }

        if (!change.Value!.InSettings)
        {
            return ApiProblems.Conflict(
                ScaleInRepositoryCode,
                "The repository's own files give the scale; change the line shown in the repository.",
                "line",
                change.Value.Line);
        }

        // The stored document with the scale set where the settings keep it: the one target's own
        // scale, or the template's input. Saved through the validation every save of the settings
        // passes, and kept only when the resolved build then draws at the trial's scale — a
        // template may fix the scale itself, and then the settings cannot change it.
        var document = JsonNode.Parse(project.Definition) as JsonObject ?? [];
        if (document["targets"] is JsonArray { Count: > 0 } targets && targets[0] is JsonObject target)
        {
            target["scale"] = scale;
        }
        else
        {
            if (document["inputs"] is not JsonObject inputs)
            {
                inputs = [];
                document["inputs"] = inputs;
            }

            inputs["scale"] = scale;
        }

        var catalogue = await templates.CatalogueForAsync(document, ct);
        var resolved = PipelineFileValidator.Validate(document, null, null, catalogue, templates.Limits);
        if (resolved.Definition is not { Targets.Count: > 0 } definition || definition.Targets[0].Scale != scale)
        {
            return ApiProblems.Conflict(
                ScaleNotInSettingsCode, "This link's template sets the scale itself; give the scale under all settings instead.");
        }

        using var element = JsonDocument.Parse(document.ToJsonString());
        var (settled, invalid) = await PipelineSettings.ReadAsync(
            new PipelineProjectRequest(project.Name, project.RepositoryUrl, project.Branch, project.Username, null, false, project.Watching, Definition: element.RootElement),
            project.Template,
            templates,
            ct);
        if (invalid is not null)
        {
            return invalid;
        }

        project.Definition = settled!.Document;
        project.Template = settled.Template;
        var published = await autoPublish.OnDefinitionChangeAsync(project, ctx.UserId, ct);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await PipelineEndpoints.AnswerAsync(
            db, access, protection, settings, ctx, await userAccessor.GetAsync(ct), project, found.Cave!, shares, ct, PipelineAutoPublish.Word(published)));
    }

    /// <summary>
    /// Where the scale the trial overrode comes from, and so what taking the trial's scale changes.
    /// The order a build takes it in: the definition — the commit's pipeline file when it has one,
    /// else the link's settings — then the Therion configuration's own layout, then the
    /// installation's default.
    /// </summary>
    private static async Task<(PipelineScaleChangeDto? Value, ProblemHttpResult? Problem)> ChangeOfAsync(
        SilexGisDbContext db, PipelineArtefactStore store, PipelineTemplateStore templates, PipelineProject project, PipelineRun run,
        CancellationToken ct)
    {
        var scale = run.TrialScale!.Value;
        var steps = await db.PipelineStepRuns.AsNoTracking()
            .Where(s => s.PipelineRunId == run.Id)
            .Select(s => new { s.Id, s.StepId, s.ResultData })
            .ToListAsync(ct);
        var layout = LayoutOf(steps.FirstOrDefault(s => s.StepId.StartsWith(PipelinePlanner.InputsStepPrefix, StringComparison.Ordinal))?.ResultData);
        var thconfig = ThconfigOf(run.Plan);
        PipelineScaleChangeDto Layout(bool inSettings) =>
            new(scale, InLayout, thconfig, layout?.Line, $"scale 1 {scale}", false, inSettings, false);

        if (run.DefinitionSource == PipelineDefinitionSource.Repository)
        {
            var fetch = steps.FirstOrDefault(s => s.StepId == PipelinePlanner.FetchStepId);
            var file = fetch is null
                ? null
                : await db.PipelineArtefacts.AsNoTracking()
                    .Where(a => a.PipelineStepRunId == fetch.Id && a.Port == PipelineDefinitionReader.DefinitionPort)
                    .Select(a => new { a.Sha256, a.SizeBytes })
                    .FirstOrDefaultAsync(ct);
            PipelineYamlDocument? read = null;
            if (file is not null)
            {
                try
                {
                    read = PipelineYamlReader.Read(await PipelineDefinitionReader.ReadStoredAsync(store, file.Sha256, file.SizeBytes, ct));
                }
                catch (PipelineStoreException)
                {
                    // The file is no longer stored: the line cannot be named, the file still can.
                }
            }

            if (read?.Root is not { } root)
            {
                return (new(scale, InPipelineFile, PipelineDefinition.FileName, null, $"scale: {scale}", false, false, false), null);
            }

            var resolved = PipelineFileValidator.Validate(
                root, read.Positions, read.PlainScalars, await templates.CatalogueForAsync(root, ct), templates.Limits);
            var given = resolved.Definition is { Targets.Count: > 0 } definition && definition.Targets[0].Scale is not null;
            var owner = root.ContainsKey("targets") ? "/targets/0" : "/inputs";
            if (read.Positions.Find(owner + "/scale") is { } at)
            {
                return (new(scale, InPipelineFile, PipelineDefinition.FileName, at.KeyLine ?? at.Line, $"scale: {scale}", false, false, false), null);
            }

            if (!given && layout is not null)
            {
                return (Layout(false), null);
            }

            // Nowhere a line says it: the file is where a scale is added, under its target or its inputs.
            var near = read.Positions.Find(owner) ?? read.Positions.Nearest(owner);
            return (new(scale, InPipelineFile, PipelineDefinition.FileName, near?.KeyLine ?? near?.Line, $"scale: {scale}", true, false, false), null);
        }

        var stored = JsonNode.Parse(project.Definition) as JsonObject ?? [];
        var settings = PipelineFileValidator.Validate(stored, null, null, await templates.CatalogueForAsync(stored, ct), templates.Limits);
        var settingsGive = settings.Definition is { Targets.Count: > 0 } own && own.Targets[0].Scale is not null;
        return (!settingsGive && layout is not null
            ? Layout(true)
            : new(scale, InSettings, null, null, null, false, true, false), null);
    }

    /// <summary>The scale the configuration's own layout sets and its line, as the reading of the build's files found them; null when none, or not recorded.</summary>
    private static TherionLayoutScale? LayoutOf(string? data)
    {
        if (data is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty(TherionInputsStep.LayoutScaleMember, out var scale) && scale.ValueKind == JsonValueKind.Number
                && scale.TryGetInt32(out var value)
                && root.TryGetProperty(TherionInputsStep.LayoutScaleLineMember, out var line) && line.ValueKind == JsonValueKind.Number
                && line.TryGetInt32(out var number) && number > 0
                    ? new TherionLayoutScale(value, number)
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The Therion configuration the build compiled, as its plan names it; null when it has no compile.</summary>
    private static string? ThconfigOf(string? plan)
    {
        var parsed = plan is null ? null : RunPlan.Parse(plan);
        var compile = parsed?.Steps.FirstOrDefault(s => s.Id.StartsWith(PipelinePlanner.CompileStepPrefix, StringComparison.Ordinal));
        return compile is { Parameters.ValueKind: JsonValueKind.Object } && compile.Parameters.TryGetProperty("thconfig", out var thconfig)
            && thconfig.ValueKind == JsonValueKind.String
                ? thconfig.GetString()
                : null;
    }
}
