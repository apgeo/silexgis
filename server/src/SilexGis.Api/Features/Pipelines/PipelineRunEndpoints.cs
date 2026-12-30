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
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// One build of a linked repository: its steps, a step's log, stopping it, running it again; and
/// the JSON Schema of the pipeline file a repository can describe its build with.
/// </summary>
/// <remarks>
/// A build is reached only through its project, and its project only through its cave
/// (<see cref="PipelineAccess"/>): there is no list of builds across caves. Seeing a build needs
/// what seeing its project needs. Stopping it needs the link's right to operate it; reading a
/// step's log, or a build's files other than its compiled outputs, needs the right to read its
/// logs — they hold the tool's own output and the repository's files; running it again, and
/// keeping it, need the right to build, and nothing of the cave: a build writes nothing to it. It
/// records a release of the link, and only publishing a release writes to a cave.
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
    public const string KeepLimitCode = "pipeline_run.keep_limit";

    /// <summary>The build tries a survey joined to the project: it goes with the join.</summary>
    public const string JoinTrialCode = "pipeline_run.join_trial";

    /// <summary>
    /// The most builds of one repository that may be kept at once. A kept build is never removed and
    /// still counts against the repository's space limit, so without a bound a repository could keep
    /// its way to a limit it can never build under again.
    /// </summary>
    public const int MaxKeptRuns = 10;

    /// <summary>The name the pipeline file's schema is served under.</summary>
    public const string FileSchemaName = "therion-1.json";

    public const string SchemaContentType = "application/schema+json";

    private const string SchemaCacheControl = "private, max-age=3600";

    /// <summary>What every file of a build is answered as, whatever it holds: bytes to be saved.</summary>
    public const string ArtefactContentType = "application/octet-stream";

    private const string ArtefactCacheControl = "private, no-store";

    /// <summary>Each published schema's tag, by its name: a hash of its text, so a release that changes one changes its tag.</summary>
    private static readonly Dictionary<string, EntityTagHeaderValue> SchemaTags = PipelineSchemas.Published.ToDictionary(
        s => s.Key,
        s => new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s.Value)))[..32]}\""),
        StringComparer.Ordinal);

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

        runs.MapPut("/kept", KeepAsync)
            .WithName("keepPipelineRun")
            .WithValidation<KeepPipelineRunRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Keeps an ended build: it is never removed by the count of builds kept, the space limits or the clean-up, and its files still count against them. At most ten builds of a repository are kept; a build already kept has its note replaced.");
        runs.MapDelete("/kept", UnkeepAsync)
            .WithName("unkeepPipelineRun")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Stops keeping a build: it is removed again like any other once it is old enough, or when the space it takes is needed.");

        runs.MapPipelineOutputDocuments();
        runs.MapGet("/artefacts", ArtefactsAsync)
            .WithName("listPipelineArtefacts")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The files a build's steps made, by step, port and name. A caller who may see the link but not read its logs is given the compiled outputs only.");
        runs.MapGet("/artefacts/{artefactId:guid}", DownloadAsync)
            .WithName("downloadPipelineArtefact")
            .Produces(StatusCodes.Status200OK, contentType: ArtefactContentType)
            .Produces(StatusCodes.Status206PartialContent, contentType: ArtefactContentType)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("One file of a build, always as an attachment of bytes, never to be shown in a page. Its snapshot, configuration, log and list of inputs need the right to read the link's logs.");

        api.MapGet("/pipelines/schema/{name}", SchemaAsync)
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .WithName("getPipelineSchema")
            .Produces(StatusCodes.Status200OK, contentType: SchemaContentType)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("A published JSON Schema: the pipeline file a repository can describe its build with (therion-1.json), or a template's document (pipeline-template-1.json).");
        return api.MapPipelineReleaseEndpoints();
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

        var found = await PipelineAccess.RunAsync(db, access, protection, ctx, runId, PipelineRight.See, ct);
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

        var found = await PipelineAccess.RunProjectAsync(db, access, protection, ctx, runId, PipelineRight.Logs, ct);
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

        var found = await PipelineAccess.RunAsync(db, access, protection, ctx, runId, PipelineRight.Operate, ct);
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

        var found = await PipelineAccess.RunAsync(db, access, protection, ctx, runId, PipelineRight.Build, ct);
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

        // A trial is tried again — a scale chosen again, a join checked again — through its own route.
        if (run.IsTrial)
        {
            return ApiProblems.Conflict(NotRetryableCode, "A trial build is not run again; try again instead.");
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

    /// <summary>
    /// Keeps an ended build, or replaces the note of one kept already. Who may build the repository
    /// may keep its builds.
    /// </summary>
    /// <remarks>
    /// Decided under the build store's lock, which every clean-up and every making of room holds while
    /// it chooses and deletes builds: a build is either kept before a pass lists what it may drop, or
    /// listed and dropped before it is kept and then answered as not found — never dropped after it
    /// was answered as kept. The lock also makes the count of kept builds and the keep one step, so
    /// two requests at once cannot keep an eleventh.
    /// </remarks>
    private static async Task<Results<Ok<PipelineRunDto>, UnauthorizedHttpResult, ProblemHttpResult>> KeepAsync(
        Guid runId,
        KeepPipelineRunRequest? request,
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

        // An ended build never moves again, so what is read here still holds under the lock.
        var run = found.Value!;
        if (!PipelineStates.IsTerminal(run.Status))
        {
            return ApiProblems.Conflict(NotFinishedCode, "Only a build that has ended can be kept.");
        }

        if (run.JoinTrial)
        {
            // It holds a copy of the survey joined, so it is never kept longer than the join.
            return ApiProblems.Conflict(JoinTrialCode, "The trial build of a join is removed with the join and cannot be kept.");
        }

        var note = string.IsNullOrWhiteSpace(request?.Note) ? null : request.Note.Trim();
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await PipelineStoreSql.LockAsync(db, ct);
            var kept = await db.PipelineRuns.AsNoTracking()
                .Where(r => r.PipelineProjectId == run.PipelineProjectId && r.KeptAt != null)
                .Select(r => r.Id)
                .ToListAsync(ct);
            int moved;
            if (kept.Contains(runId))
            {
                moved = await db.PipelineRuns.Where(r => r.Id == runId)
                    .ExecuteUpdateAsync(u => u.SetProperty(r => r.KeptNote, note), ct);
            }
            else
            {
                if (kept.Count >= MaxKeptRuns)
                {
                    return ApiProblems.Conflict(
                        KeepLimitCode,
                        $"{MaxKeptRuns} builds of this repository are kept already; stop keeping one first.",
                        "limit",
                        MaxKeptRuns);
                }

                var at = clock.GetUtcNow();
                moved = await db.PipelineRuns.Where(r => r.Id == runId)
                    .ExecuteUpdateAsync(
                        u => u.SetProperty(r => r.KeptAt, at).SetProperty(r => r.KeptBy, ctx.UserId).SetProperty(r => r.KeptNote, note),
                        ct);
            }

            if (moved == 0)
            {
                // Removed by a clean-up, or with its repository, after it was read above.
                return ApiProblems.NotFound(PipelineAccess.RunNotFoundCode);
            }

            await transaction.CommitAsync(ct);
        }

        return await AnswerFreshAsync(db, access, ctx, found, ct);
    }

    /// <summary>
    /// Stops keeping a build; a build that is not kept is answered as it is. The right that keeps one,
    /// so whoever may keep the repository's builds may also stop keeping one somebody else kept.
    /// </summary>
    private static async Task<Results<Ok<PipelineRunDto>, UnauthorizedHttpResult, ProblemHttpResult>> UnkeepAsync(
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

        var found = await PipelineAccess.RunAsync(db, access, protection, ctx, runId, PipelineRight.Build, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        await db.PipelineRuns.Where(r => r.Id == runId)
            .ExecuteUpdateAsync(
                u => u.SetProperty(r => r.KeptAt, (DateTimeOffset?)null).SetProperty(r => r.KeptBy, (Guid?)null).SetProperty(r => r.KeptNote, (string?)null),
                ct);
        return await AnswerFreshAsync(db, access, ctx, found, ct);
    }

    /// <summary>The build read again after a change made around the tracked row, or not found when it is gone meanwhile.</summary>
    private static async Task<Results<Ok<PipelineRunDto>, UnauthorizedHttpResult, ProblemHttpResult>> AnswerFreshAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, Found<PipelineRun> found, CancellationToken ct)
    {
        var run = await db.PipelineRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == found.Value!.Id, ct);
        return run is null
            ? ApiProblems.NotFound(PipelineAccess.RunNotFoundCode)
            : TypedResults.Ok(await AnswerAsync(db, access, ctx, found with { Value = run }, ct));
    }

    /// <summary>
    /// The files of a build the caller may see, ordered by the step's place in the build, then port
    /// and name. A caller who may not read the link's logs is given only the kinds it may download,
    /// so the list never offers a file whose download would be refused.
    /// </summary>
    private static async Task<Results<Ok<List<PipelineArtefactDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ArtefactsAsync(
        Guid runId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PipelineArtefactStore store,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.RunProjectAsync(db, access, protection, ctx, runId, PipelineRight.See, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var mayReadLogs = await PipelineAccess.HoldsAsync(access, ctx, found.Value!, PipelineRight.Logs, ct);
        var rows = await db.PipelineArtefacts.AsNoTracking()
            .Where(a => a.PipelineRunId == runId)
            .Join(db.PipelineStepRuns, a => a.PipelineStepRunId, s => s.Id, (a, s) => new { Artefact = a, s.StepId, s.Position })
            .ToListAsync(ct);
        var run = await db.PipelineRuns.AsNoTracking().FirstAsync(r => r.Id == runId, ct);
        var savable = await PipelineOutputDocumentEndpoints.SavableTargetsAsync(
            db, access, ctx, found.Value!, run, rows.Where(r => Savable(r.Artefact)).Select(r => r.Artefact.TargetId), ct);
        return TypedResults.Ok(rows
            .Where(r => mayReadLogs || PipelineArtefactAccess.ForReaders(r.Artefact.Kind))
            .OrderBy(r => r.Position)
            .ThenBy(r => r.Artefact.Port, StringComparer.Ordinal)
            .ThenBy(r => r.Artefact.Path, StringComparer.Ordinal)
            .Select(r => new PipelineArtefactDto(
                r.Artefact.Id,
                r.StepId,
                r.Artefact.Port,
                r.Artefact.Kind,
                r.Artefact.Path,
                FileNameOf(r.Artefact.Path),
                r.Artefact.SizeBytes,
                r.Artefact.Sha256,
                r.Artefact.OutputId,
                r.Artefact.TargetId,
                store.Holds(r.Artefact.Sha256, r.Artefact.SizeBytes),
                Savable(r.Artefact) && savable.Contains(r.Artefact.TargetId ?? string.Empty)))
            .ToList());

        static bool Savable(PipelineArtefact artefact) =>
            PipelineArtefactAccess.ForReaders(artefact.Kind) && artefact.OutputId is not null;
    }

    /// <summary>
    /// One file of a build, streamed from the store with ranges. Every kind is handed over as bytes
    /// to be saved and never as something a browser shows: an SVG a compile wrote can carry script,
    /// and shown under this site's address it would run as the site.
    /// </summary>
    /// <remarks>
    /// Asked for with the caller's own bearer token like every route of the API: there is no address
    /// that carries its own right, no public or shared link, and no access key, because what is handed
    /// over is the cave's survey at its exact position.
    /// </remarks>
    private static async Task<Results<FileStreamHttpResult, UnauthorizedHttpResult, ProblemHttpResult>> DownloadAsync(
        Guid runId,
        Guid artefactId,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PipelineArtefactStore store,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineArtefactAccess.SeeArtefactAsync(db, access, protection, ctx, runId, artefactId, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var artefact = found.Value!;
        if (OpenStored(store, artefact) is not { } content)
        {
            // A row names its file whole for as long as it lives, so only a damaged store gets here.
            loggers.CreateLogger(typeof(PipelineRunEndpoints)).LogWarning(
                "Pipeline artefact {ArtefactId} of build {RunId} names a stored file that is not there whole", artefact.Id, runId);
            return ApiProblems.NotFound(PipelineArtefactAccess.ArtefactNotFoundCode);
        }

        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.CacheControl = ArtefactCacheControl;
        return TypedResults.Stream(
            content,
            ArtefactContentType,
            fileDownloadName: FileNameOf(artefact.Path),
            entityTag: new EntityTagHeaderValue($"\"{artefact.Sha256}\""),
            enableRangeProcessing: true);
    }

    /// <summary>
    /// The stored file a row names, opened for reading, or null when it cannot be handed over as the
    /// row describes it: a name that is no blob's, a file that is not there, or one that holds another
    /// number of bytes than the row says. A short file is never served: under the row's tag a client
    /// would keep the part as the whole.
    /// </summary>
    private static Stream? OpenStored(PipelineArtefactStore store, PipelineArtefact artefact)
    {
        if (!PipelineArtefactStore.IsBlobName(artefact.Sha256))
        {
            return null;
        }

        Stream content;
        try
        {
            content = store.OpenRead(artefact.Sha256);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        if (content.Length != artefact.SizeBytes)
        {
            content.Dispose();
            return null;
        }

        return content;
    }

    /// <summary>
    /// The name a file is downloaded under: the last segment of its name among the step's outputs,
    /// cut at either slash, with every control character, quotation mark and character that turns
    /// the direction of text replaced by an underscore. The name is the build's own choice, read from
    /// a repository: a line break could split a header, a backslash could be read as a folder, and a
    /// direction mark could show <c>cave.exe</c> as something else in a browser's download list.
    /// </summary>
    public static string FileNameOf(string path)
    {
        var name = path[(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1)..];
        var safe = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            safe.Append(char.IsControl(c) || c == '"' || TurnsDirection(c) ? '_' : c);
        }

        return string.IsNullOrWhiteSpace(safe.ToString()) ? "file" : safe.ToString();
    }

    /// <summary>The characters that mark or override the direction of text, or isolate a run of it.</summary>
    private static bool TurnsDirection(char c) =>
        c is '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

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

        if (!PipelineSchemas.Published.TryGetValue(name, out var schema))
        {
            return ApiProblems.NotFound(SchemaNotFoundCode);
        }

        var tag = SchemaTags[name];
        http.Response.Headers.ETag = tag.ToString();
        http.Response.Headers.CacheControl = SchemaCacheControl;
        if (http.Request.GetTypedHeaders().IfNoneMatch is { Count: > 0 } held
            && held.Any(h => h.Equals(EntityTagHeaderValue.Any) || h.Compare(tag, useStrongComparison: true)))
        {
            return TypedResults.StatusCode(StatusCodes.Status304NotModified);
        }

        return TypedResults.Text(schema, SchemaContentType, Encoding.UTF8);
    }

    private static async Task<PipelineRunDto> AnswerAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, Found<PipelineRun> found, CancellationToken ct)
    {
        var run = found.Value!;
        var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == run.PipelineProjectId, ct);
        var rights = await PipelineAccess.RightsAsync(db, access, ctx, project, found.Cave!, ct);
        var actions = await PipelineRunMapping.MayActAsync(db, rights, run.PipelineProjectId, ct);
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
