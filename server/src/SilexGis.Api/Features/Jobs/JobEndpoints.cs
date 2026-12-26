// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Karstnet;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Features.Jobs;

/// <summary>
/// One job as the screen waiting on it sees it.
/// </summary>
/// <param name="Error">
/// Why it failed — or, on a job queued again after a passing failure, why the last attempt did not
/// finish, which a screen shows beside "trying again".
/// </param>
/// <param name="Attempts">How many times it has been taken, the one under way included.</param>
/// <param name="NotBefore">When a job put back after a passing failure will be taken again.</param>
/// <param name="ProgressDone">How many units of its work a running job has done, where its kind says.</param>
/// <param name="ProgressTotal">How many it has in all.</param>
public sealed record ProcessingJobDto(
    long Id,
    string Kind,
    ProcessingJobStatus Status,
    string? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    int Attempts,
    DateTimeOffset? NotBefore,
    int? ProgressDone,
    int? ProgressTotal)
{
    public static ProcessingJobDto From(ProcessingJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new(
            job.Id, job.Kind, job.Status, job.Error, job.CreatedAt, job.StartedAt, job.CompletedAt,
            job.Attempts, job.NotBefore, job.ProgressDone, job.ProgressTotal);
    }
}

/// <summary>
/// What the survey-dates sweep has to do: how many line-plot surveys an older version of the
/// reader read, against the version the reader has now.
/// </summary>
/// <param name="ReaderVersion">The version of the line-plot reader this installation runs.</param>
/// <param name="ReadByOlderReader">
/// Line-plot surveys whose stations and legs an older version produced — the models the sweep
/// would take, the ones whose reading is already on its way included. Zero once every survey the
/// installation has read was read by the present reader.
/// </param>
/// <param name="ReadingQueued">Of those, how many have another reading queued or running now.</param>
public sealed record SurveyReaderStatusDto(int ReaderVersion, int ReadByOlderReader, int ReadingQueued);

/// <summary>One maintenance sweep and the last time it was started.</summary>
/// <param name="Kind">The sweep's job kind, which is also the last segment of the route that starts it.</param>
/// <param name="Latest">
/// The most recent job of this kind — queued, running or ended — or null when it has never been
/// started.
/// </param>
public sealed record MaintenanceSweepDto(string Kind, ProcessingJobDto? Latest);

public static class JobEndpoints
{
    /// <summary>
    /// The refusal of a sweep started while one of its kind is still queued or running. It carries
    /// that job's id as <c>jobId</c>, so a screen can follow the run that is under way.
    /// </summary>
    public const string SweepInProgressCode = "job.sweep_in_progress";

    public static RouteGroupBuilder MapJobEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/jobs/{id:long}", GetAsync)
            .WithTags("Jobs")
            .WithSummary("Processing job status (the requester, or Read on the Jobs domain).");
        api.MapPost("/jobs/photo-geo-backfill", EnqueuePhotoGeoBackfillAsync)
            .WithTags("Jobs")
            .WithSummary("Enqueues a one-off backfill of EXIF GPS points onto existing photos; requires Execute on the Jobs domain; refused with job.sweep_in_progress (409, carrying jobId) while one of its kind is queued or running.")
            .ProducesProblem(StatusCodes.Status409Conflict);
        api.MapPost("/jobs/text-extraction-backfill", EnqueueTextExtractionBackfillAsync)
            .WithTags("Jobs")
            .WithSummary("Enqueues a sweep that reads the text of stored files nothing has read, or that a newer reader should read again; requires Execute on the Jobs domain; refused with job.sweep_in_progress (409, carrying jobId) while one of its kind is queued or running.")
            .ProducesProblem(StatusCodes.Status409Conflict);
        api.MapPost("/jobs/document-conversion-backfill", EnqueueDocumentConversionBackfillAsync)
            .WithTags("Jobs")
            .WithSummary("Enqueues a sweep that makes a readable copy of every office document that has none yet; requires Execute on the Jobs domain; refused with job.sweep_in_progress (409, carrying jobId) while one of its kind is queued or running.")
            .ProducesProblem(StatusCodes.Status409Conflict);
        api.MapPost("/jobs/survey-reading-backfill", EnqueueSurveyReadingBackfillAsync)
            .WithTags("Jobs")
            .WithSummary("Enqueues a sweep that reads every line-plot survey again, so that surveys read by an earlier version get what the present reader produces; requires Execute on the Jobs domain; refused with job.sweep_in_progress (409, carrying jobId) while one of its kind is queued or running.")
            .ProducesProblem(StatusCodes.Status409Conflict);
        api.MapPost("/jobs/survey-leg-dates-backfill", EnqueueSurveyLegDatesBackfillAsync)
            .WithTags("Jobs")
            .WithSummary("Enqueues a sweep that reads again every line-plot survey an older version of the reader read, so that surveys read before the leg dates were kept gain them; requires Execute on the Jobs domain; refused with job.sweep_in_progress (409, carrying jobId) while one of its kind is queued or running.")
            .ProducesProblem(StatusCodes.Status409Conflict);
        api.MapPost("/jobs/karst-reference-backfill", EnqueueKarstReferenceBackfillAsync)
            .WithTags("Jobs")
            .WithSummary("Enqueues a sweep that has the karstnet worker check the network figures of every survey it has not checked yet; requires Execute on the Jobs domain; refused with karstnet.not_enabled (409) where the installation runs no such worker, and with job.sweep_in_progress (409, carrying jobId) while one of its kind is queued or running.")
            .ProducesProblem(StatusCodes.Status409Conflict);
        api.MapGet("/jobs/sweeps", SweepsAsync)
            .WithTags("Jobs")
            .WithSummary("The maintenance sweeps and the latest job of each; requires Read on the Jobs domain.");
        api.MapGet("/jobs/survey-leg-dates-backfill/due", SurveyReaderStatusAsync)
            .WithTags("Jobs")
            .WithSummary("How many line-plot surveys an older version of the reader read, which the survey-dates sweep would read again; requires Read on the Jobs domain.");
        return api;
    }

    private static Task<Results<Ok<ProcessingJobDto>, UnauthorizedHttpResult, ProblemHttpResult>> EnqueuePhotoGeoBackfillAsync(
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
        => EnqueueAsync(ProcessingJobKinds.PhotoGeoBackfill, db, accessAccessor, ct);

    private static Task<Results<Ok<ProcessingJobDto>, UnauthorizedHttpResult, ProblemHttpResult>> EnqueueTextExtractionBackfillAsync(
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
        => EnqueueAsync(ProcessingJobKinds.TextExtractionBackfill, db, accessAccessor, ct);

    private static Task<Results<Ok<ProcessingJobDto>, UnauthorizedHttpResult, ProblemHttpResult>> EnqueueDocumentConversionBackfillAsync(
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
        => EnqueueAsync(ProcessingJobKinds.DocumentConversionBackfill, db, accessAccessor, ct);

    private static Task<Results<Ok<ProcessingJobDto>, UnauthorizedHttpResult, ProblemHttpResult>> EnqueueSurveyReadingBackfillAsync(
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
        => EnqueueAsync(ProcessingJobKinds.SurveyReadingBackfill, db, accessAccessor, ct);

    private static Task<Results<Ok<ProcessingJobDto>, UnauthorizedHttpResult, ProblemHttpResult>> EnqueueSurveyLegDatesBackfillAsync(
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
        => EnqueueAsync(ProcessingJobKinds.SurveyLegDatesBackfill, db, accessAccessor, ct);

    private static async Task<Results<Ok<ProcessingJobDto>, UnauthorizedHttpResult, ProblemHttpResult>> EnqueueKarstReferenceBackfillAsync(
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IOptions<KarstnetOptions> karstnet,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is not null
            && AccessEvaluator.Decide(ctx, AccessDomain.Jobs, AccessAction.Execute, null).Allowed
            && !karstnet.Value.Enabled)
        {
            return ApiProblems.Conflict("karstnet.not_enabled", "This installation does not run the karstnet worker.");
        }

        return await EnqueueAsync(ProcessingJobKinds.KarstReferenceBackfill, db, accessAccessor, ct);
    }

    /// <summary>
    /// Queues a maintenance sweep. Each takes no input of its own — the work it does is a
    /// property of the installation's own rows — so the only thing that varies is which one.
    /// </summary>
    /// <remarks>
    /// One of a kind at a time: while a sweep is queued or running, starting another of its kind is
    /// refused with <see cref="SweepInProgressCode"/> and the id of the one under way. A second run
    /// would queue nothing the first has not (every sweep passes over the work already waiting), so
    /// the refusal costs nothing and tells the operator which run to watch.
    /// </remarks>
    private static async Task<Results<Ok<ProcessingJobDto>, UnauthorizedHttpResult, ProblemHttpResult>> EnqueueAsync(
        string kind,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AccessEvaluator.Decide(ctx, AccessDomain.Jobs, AccessAction.Execute, null).Allowed)
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await MaintenanceSweepSql.TakeStartLockAsync(db, kind, ct);
        var underWay = await db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == kind
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))
            .OrderBy(j => j.Id)
            .Select(j => (long?)j.Id)
            .FirstOrDefaultAsync(ct);
        if (underWay is { } runningId)
        {
            return ApiProblems.Conflict(
                SweepInProgressCode,
                "A sweep of this kind is already queued or running; follow that one.",
                "jobId",
                runningId);
        }

        var job = new ProcessingJob
        {
            Kind = kind,
            RequestedBy = ctx.UserId,
        };
        db.ProcessingJobs.Add(job);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return TypedResults.Ok(ProcessingJobDto.From(job));
    }

    /// <summary>
    /// Every maintenance sweep with the latest job of its kind, for the page an operator starts
    /// them from. A job says nothing about what it touched, so this answers to the same right that
    /// reads any job.
    /// </summary>
    private static async Task<Results<Ok<List<MaintenanceSweepDto>>, UnauthorizedHttpResult, ProblemHttpResult>> SweepsAsync(
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IOptions<KarstnetOptions> karstnet,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AccessEvaluator.Decide(ctx, AccessDomain.Jobs, AccessAction.Read, null).Allowed)
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        // The check by karstnet is a sweep only where there is a karstnet worker to do it.
        var kinds = ProcessingJobKinds.OperatorSweeps
            .Where(k => k != ProcessingJobKinds.KarstReferenceBackfill || karstnet.Value.Enabled)
            .ToList();
        var latestIds = await db.ProcessingJobs.AsNoTracking()
            .Where(j => kinds.Contains(j.Kind))
            .GroupBy(j => j.Kind)
            .Select(g => g.Max(j => j.Id))
            .ToListAsync(ct);
        var latest = await db.ProcessingJobs.AsNoTracking()
            .Where(j => latestIds.Contains(j.Id))
            .ToDictionaryAsync(j => j.Kind, ct);

        return TypedResults.Ok(kinds
            .Select(kind => new MaintenanceSweepDto(
                kind, latest.TryGetValue(kind, out var job) ? ProcessingJobDto.From(job) : null))
            .ToList());
    }

    /// <summary>
    /// Counts the surveys an older reader read. A count and nothing about any one survey: which
    /// caves they belong to is for the cave pages, where each such model says so on its row, to
    /// show to whoever may see the cave.
    /// </summary>
    private static async Task<Results<Ok<SurveyReaderStatusDto>, UnauthorizedHttpResult, ProblemHttpResult>> SurveyReaderStatusAsync(
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AccessEvaluator.Decide(ctx, AccessDomain.Jobs, AccessAction.Read, null).Allowed)
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var older = await SurveyModelReading.ReadByOlderReader(db.SurveyModels.AsNoTracking())
            .Select(m => m.Id)
            .ToListAsync(ct);
        var outstanding = await SurveyModelReading.OutstandingAsync(db, ct);

        return TypedResults.Ok(new SurveyReaderStatusDto(
            SurveyModelReading.ReaderVersion, older.Count, older.Count(outstanding.Contains)));
    }

    private static async Task<Results<Ok<ProcessingJobDto>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        long id,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var job = await db.ProcessingJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id, ct);
        // Jobs of other users are not disclosed: a caller without Read over the domain gets the
        // same answer for someone else's job as for one that never existed.
        if (job is null
            || (!AccessEvaluator.Decide(ctx, AccessDomain.Jobs, AccessAction.Read, null).Allowed
                && job.RequestedBy != ctx.UserId))
        {
            return ApiProblems.NotFound("job.not_found");
        }

        return TypedResults.Ok(ProcessingJobDto.From(job));
    }
}
