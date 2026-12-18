// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// One build of a linked repository: its steps, a step's log, stopping it, running it again; and
/// the JSON Schema of the pipeline file a repository can describe its build with.
/// </summary>
/// <remarks>
/// A build is reached only through its project, and its project only through its cave
/// (<see cref="PipelineAccess"/>): there is no list of builds across caves. Seeing a build needs
/// what seeing its project needs; stopping it, running it again and reading a step's log need the
/// right to change the cave, because a log holds the tool's own output.
/// </remarks>
public static class PipelineRunEndpoints
{
    public const string StepNotFoundCode = "pipeline_step.not_found";
    public const string NotActiveCode = "pipeline_run.not_active";
    public const string NotFinishedCode = "pipeline_run.not_finished";
    public const string NothingToRetryCode = "pipeline_run.nothing_to_retry";
    public const string StepUnknownCode = "pipeline_run.step_unknown";
    public const string NotRetryableCode = "pipeline_run.not_retryable";
    public const string SupersededCode = "pipeline_run.superseded";
    public const string SchemaNotFoundCode = "pipeline.schema_not_found";

    /// <summary>The name the pipeline file's schema is served under.</summary>
    public const string FileSchemaName = "therion-1.json";

    public const string SchemaContentType = "application/schema+json";

    private const string SchemaCacheControl = "private, max-age=3600";

    private static readonly string FileSchema = PipelineSchemas.All[FileSchemaName];

    private static readonly EntityTagHeaderValue FileSchemaTag =
        new($"\"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FileSchema)))[..32]}\"");

    internal static RouteGroupBuilder MapPipelineRunEndpoints(this RouteGroupBuilder api)
    {
        var runs = api.MapGroup("/pipeline-runs/{runId:guid}")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        runs.MapGet("/", RunAsync)
            .WithName("getPipelineRun")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("One build of a linked repository, with its steps and what the caller may do with it now.");
        runs.MapGet("/steps/{stepId}/log", LogAsync)
            .WithName("getPipelineStepLog")
            .WithValidation<PipelineStepLogQuery>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("A piece of a step's log, by byte offset: whole chunks from the one holding the offset, up to about the limit.");
        runs.MapPost("/cancel", CancelAsync)
            .WithName("cancelPipelineRun")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Asks a build that has not ended to stop: steps not started are cancelled at once, a running one when it can be.");
        runs.MapPost("/retry", RetryAsync)
            .WithName("retryPipelineRun")
            .WithValidation<RetryPipelineRunRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Runs an ended build again as a new build, from a step or from the step that failed; earlier steps' results are reused.");

        api.MapGet("/pipelines/schema/{name}", SchemaAsync)
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .WithName("getPipelineSchema")
            .Produces(StatusCodes.Status200OK, contentType: SchemaContentType)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The JSON Schema of the pipeline file a repository can describe its build with.");
        return api;
    }

    private static async Task<Results<Ok<PipelineRunDto>, UnauthorizedHttpResult, ProblemHttpResult>> RunAsync(
        Guid runId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.SeeRunAsync(db, access, protection, ctx, runId, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        return TypedResults.Ok(await AnswerAsync(db, access, ctx, found, ct));
    }

    private static async Task<Results<Ok<PipelineStepLogDto>, UnauthorizedHttpResult, ProblemHttpResult>> LogAsync(
        Guid runId,
        string stepId,
        [AsParameters] PipelineStepLogQuery query,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ChangeRunCaveAsync(db, access, protection, ctx, runId, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        // The step's row is read before its chunks: a step read as ended has written its last
        // chunk already, so its log is whole, while one read running may have more by now.
        var step = await db.PipelineStepRuns.AsNoTracking()
            .Where(s => s.PipelineRunId == runId && s.StepId == stepId)
            .Select(s => new { s.Id, s.Status, s.LogBytes, s.LogTruncated })
            .FirstOrDefaultAsync(ct);
        if (step is null)
        {
            return ApiProblems.NotFound(StepNotFoundCode);
        }

        var offset = query.Offset ?? 0;
        var limit = query.Limit ?? PipelineStepLogQuery.DefaultLimit;
        var end = offset > long.MaxValue - limit ? long.MaxValue : offset + limit;

        // Every chunk that ends after the offset and starts before the limit: the one holding the
        // offset, then whole chunks — the last may reach past the limit, and at least one is answered.
        var chunks = await db.PipelineStepLogs.AsNoTracking()
            .Where(l => l.PipelineStepRunId == step.Id && l.ByteOffset + l.Length > offset && l.ByteOffset < end)
            .OrderBy(l => l.ByteOffset)
            .Select(l => new { l.ByteOffset, l.Length, l.Content })
            .ToListAsync(ct);

        var from = chunks.Count > 0 ? chunks[0].ByteOffset : offset;
        var next = chunks.Count > 0 ? chunks[^1].ByteOffset + chunks[^1].Length : offset;
        var complete = PipelineStates.IsTerminal(step.Status) && next >= step.LogBytes;
        return TypedResults.Ok(new PipelineStepLogDto(
            from, next, complete, step.LogTruncated, string.Concat(chunks.Select(c => c.Content))));
    }

    private static async Task<Results<Accepted<PipelineRunDto>, UnauthorizedHttpResult, ProblemHttpResult>> CancelAsync(
        Guid runId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PipelineEngine engine,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ChangeRunAsync(db, access, protection, ctx, runId, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        // The engine decides under the run's lock, from the run read again under it: a run that
        // ended between the read above and the lock is answered as ended, never moved.
        if (PipelineStates.IsTerminal(found.Value!.Status) || !await engine.RequestCancelAsync(runId, ctx.UserId, ct))
        {
            return ApiProblems.Conflict(NotActiveCode, "This build has ended already.");
        }

        // Retention may have pruned it since it ended, an instant after the cancel ended it.
        var run = await db.PipelineRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null)
        {
            return ApiProblems.NotFound(PipelineAccess.RunNotFoundCode);
        }

        var answer = await AnswerAsync(db, access, ctx, found with { Value = run }, ct);
        return TypedResults.Accepted($"/api/v1/pipeline-runs/{runId}", answer);
    }

    private static async Task<Results<Accepted<PipelineRunDto>, UnauthorizedHttpResult, ProblemHttpResult>> RetryAsync(
        Guid runId,
        RetryPipelineRunRequest? request,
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

        var found = await PipelineAccess.ChangeRunAsync(db, access, protection, ctx, runId, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        // An ended run never moves again, so what is read of it here still holds when the new run
        // is saved. What can change under this request is settled at the save: another build of the
        // project starting, by the database's one-active-build index; the run pruned by retention or
        // its project unlinked, by the keys the new run holds to both.
        var run = found.Value!;
        if (!PipelineStates.IsTerminal(run.Status))
        {
            return ApiProblems.Conflict(NotFinishedCode, "This build has not ended yet.");
        }

        // Only the latest build: an older one would build an older commit after a newer one, and
        // the version it made would become the survey's newest.
        if (await PipelineBuilds.LatestRunIdAsync(db, run.PipelineProjectId, ct) != run.Id)
        {
            return ApiProblems.Conflict(SupersededCode, "A later build of this repository has been made; only the latest build can be run again.");
        }

        var project = await db.PipelineProjects.SingleOrDefaultAsync(p => p.Id == run.PipelineProjectId, ct);
        if (project is null)
        {
            return ApiProblems.NotFound(PipelineAccess.RunNotFoundCode);
        }

        var steps = await db.PipelineStepRuns.AsNoTracking().Where(s => s.PipelineRunId == runId).ToListAsync(ct);
        if (!PipelineRunMapping.Retryable(run, steps, GitRemote.RefOf(project.Branch), project.SourceChangedAt))
        {
            return ApiProblems.Conflict(NotRetryableCode, "This build cannot be run again; build the repository again instead.");
        }

        string from;
        if (request?.FromStep is { } named)
        {
            if (!steps.Any(s => s.StepId == named))
            {
                return ApiProblems.UnprocessableContent(StepUnknownCode, "This build has no step of that id.");
            }

            from = named;
        }
        else if (steps.Where(s => s.Status is PipelineStatus.Failed or PipelineStatus.Cancelled).MinBy(s => s.Position) is { } stopped)
        {
            from = stopped.StepId;
        }
        else
        {
            return ApiProblems.Conflict(NothingToRetryCode, "No step of this build failed or was stopped; name the step to run again from.");
        }

        if (await PipelineBuilds.BusyAsync(db, project.Id, ct))
        {
            return ApiProblems.Conflict(PipelineEndpoints.BusyCode, "A build of this repository has not finished yet.");
        }

        // The same commit while its snapshot is in the store; otherwise the fetch builds the
        // branch's head, and the new run records the commit it built.
        var retry = PipelineBuilds.Queue(
            db, project, PipelineTrigger.Retry, commit: run.CommitSha, ctx.UserId, clock, retryOf: run.Id, retryFrom: from);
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
            // Retention pruned the build, or its repository was unlinked, after it was read above.
            return ApiProblems.NotFound(PipelineAccess.RunNotFoundCode);
        }

        return TypedResults.Accepted($"/api/v1/pipeline-runs/{retry.Id}", PipelineRunMapping.Queued(db, retry));
    }

    private static async Task<Results<ContentHttpResult, StatusCodeHttpResult, UnauthorizedHttpResult, ProblemHttpResult>> SchemaAsync(
        string name,
        HttpContext http,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!string.Equals(name, FileSchemaName, StringComparison.Ordinal))
        {
            return ApiProblems.NotFound(SchemaNotFoundCode);
        }

        http.Response.Headers.ETag = FileSchemaTag.ToString();
        http.Response.Headers.CacheControl = SchemaCacheControl;
        if (http.Request.GetTypedHeaders().IfNoneMatch is { Count: > 0 } held
            && held.Any(h => h.Equals(EntityTagHeaderValue.Any) || h.Compare(FileSchemaTag, useStrongComparison: true)))
        {
            return TypedResults.StatusCode(StatusCodes.Status304NotModified);
        }

        return TypedResults.Text(FileSchema, SchemaContentType, Encoding.UTF8);
    }

    private static async Task<PipelineRunDto> AnswerAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, Found<PipelineRun> found, CancellationToken ct)
    {
        var run = found.Value!;
        var actions = await PipelineRunMapping.MayActAsync(db, access, ctx, found.Cave!, run.PipelineProjectId, ct);
        return (await PipelineRunMapping.ToDtosAsync(db, [run], actions, ct))[0];
    }
}

/// <summary>Answers not-found for every route of a switched-off feature, as if it were not there.</summary>
internal sealed class PipelineEnabledFilter(IOptions<PipelineOptions> options) : IEndpointFilter
{
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        options.Value.Enabled
            ? next(context)
            : ValueTask.FromResult<object?>(ApiProblems.NotFound(PipelineEndpoints.DisabledCode));
}
