// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Karstnet;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Pipelines.Workers;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// The administrators' view of the queue and of repository builds: how the queue's lanes stand,
/// what the compiler can do, how much the build store holds; the builds across every cave; and a
/// clean-up of the builds started by hand.
/// </summary>
/// <remarks>
/// <para>
/// The queue's answer names no cave, project, repository or person — it is counts, kinds, ages and
/// the installation's own capabilities — so the right that reads any job is enough for it. It is
/// answered with builds switched off too, so the page can say they are off.
/// </para>
/// <para>
/// The builds' answer names caves and repositories across the installation, unfiltered, which only
/// a full administrator may read as such; a full administrator reads every cave anyway, so no
/// visibility filter would hide anything. It holds no coordinate.
/// </para>
/// </remarks>
public static class PipelineAdminEndpoints
{
    /// <summary>How many repositories the builds' answer lists by the space their builds take.</summary>
    public const int LargestCount = 20;

    /// <summary>
    /// The refusal of a clean-up asked for while an urgent one is queued or running, carrying that job's id as
    /// <c>jobId</c>: the same code every maintenance sweep of the jobs page is refused with.
    /// </summary>
    public const string SweepInProgressCode = "job.sweep_in_progress";

    public const string LaneGeneral = "general";
    public const string LaneHeavy = "heavy";
    public const string LaneScans = "scans";
    public const string LaneRenderNode = "render-node";
    public const string LanePipeline = "pipeline";
    public const string LanePublish = "publish";
    public const string LaneJoin = "join";
    public const string LaneGitServer = "git-server";
    public const string LaneKarstnet = "karstnet";

    public static RouteGroupBuilder MapPipelineAdminEndpoints(this RouteGroupBuilder api)
    {
        var admin = api.MapGroup("/admin/pipelines").WithTags("Admin");
        admin.MapGet("/queue", QueueAsync)
            .WithName("getPipelineQueue")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithSummary("How the queue's lanes, the build steps, the scans' steps, the compiler and the build store stand; requires Read on the Jobs domain. Names no cave, repository or person, and answers with builds switched off too.");
        admin.MapGet("/builds", BuildsAsync)
            .WithName("listPipelineBuildsAdmin")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .WithValidation<PipelineAdminBuildsQuery>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Repository builds across every cave: those not ended, the newest ended ones, and the repositories whose builds take the most space. Full administrators only.");
        admin.MapPut("/projects/{id:guid}/store-limit", StoreLimitAsync)
            .WithName("setPipelineProjectStoreLimit")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .WithValidation<PipelineProjectStoreLimitRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Gives one repository a space limit of its own for its builds, or the installation's again with null. Full administrators only. Takes effect at its next build and at the daily clean-up.");
        admin.MapPost("/retention", RetentionAsync)
            .WithName("runPipelineRetention")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .Produces<PipelineRetentionQueuedDto>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Queues an urgent clean-up of the builds now, or makes a waiting daily one urgent; requires Execute on the Jobs domain. Refused with job.sweep_in_progress (409, carrying jobId) while an urgent one is queued or running.");
        api.MapPipelineWebhookAdminEndpoints();
        api.MapPipelineChartEndpoints();
        return api;
    }

    private static async Task<Results<Ok<PipelineQueueDto>, UnauthorizedHttpResult, ProblemHttpResult>> QueueAsync(
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IOptions<PipelineOptions> pipelineOptions,
        IOptions<SurveyCompilerOptions> compilerOptions,
        ISurveyCompiler compiler,
        CompileTurns turns,
        IEnumerable<IStepRunner> runners,
        PipelineArtefactStore store,
        IAppSettingsService settings,
        IConfiguration configuration,
        WorkerRegistry registry,
        IOptions<PipelineWorkerOptions> workerOptions,
        TimeProvider clock,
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

        var now = clock.GetUtcNow();
        var options = pipelineOptions.Value;
        var limits = await settings.GetRepositoryBuildLimitsAsync(ct);
        var lastRetention = await db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == ProcessingJobKinds.PipelineRetention)
            .OrderByDescending(j => j.Id)
            .Select(j => new { j.Status, j.CompletedAt })
            .FirstOrDefaultAsync(ct);

        return TypedResults.Ok(new PipelineQueueDto(
            options.Enabled,
            await LanesAsync(db, configuration, now, ct),
            options.EffectiveStepWorkers,
            workerOptions.Value.Enabled ? PipelineStepWorker.ElsewhereOf(options) : null,
            await RunningStepsAsync(db, ct),
            await RunningScanStepsAsync(db, ct),
            Compiler(compilerOptions.Value, compiler, turns, now),
            [.. runners.Select(r => new PipelineRunnerDto(
                r.Name,
                r.Capabilities.Confined,
                r.Capabilities.PerJobIsolation,
                r.Capabilities.ResourceLimits,
                r.Capabilities.ResourceMetrics,
                r.Capabilities.NetworkIsolation,
                r.Capabilities.InputProtection,
                r.Capabilities.ToolVersion))],
            new PipelineStoreDto(
                await PipelineStoreSql.TotalBytesAsync(db, ct),
                FreeBytes(store),
                options.StoreMinFreeBytes,
                limits.StoreMaxBytes,
                limits.ProjectStoreMaxBytes,
                lastRetention?.CompletedAt,
                lastRetention is null ? null : JsonNamingPolicy.CamelCase.ConvertName(lastRetention.Status.ToString())),
            await WorkersAsync(registry, workerOptions.Value, ct)));
    }

    /// <summary>The build machines, when steps may go to any; nothing is read otherwise.</summary>
    private static async Task<IReadOnlyList<PipelineQueueWorkerDto>> WorkersAsync(
        WorkerRegistry registry, PipelineWorkerOptions options, CancellationToken ct)
    {
        if (!options.Enabled)
        {
            return [];
        }

        var online = await registry.OnlineAsync(TimeSpan.FromSeconds(options.OnlineSeconds), ct);
        var holding = await registry.HoldingAsync(ct);
        return
        [
            .. (await registry.ListAsync(ct)).Where(w => w.RevokedAt is null).Select(w => new PipelineQueueWorkerDto(
                w.Name, online.Contains(w.Id), w.OnDemand, holding.GetValueOrDefault(w.Id), w.MaxConcurrent)),
        ];
    }

    /// <summary>
    /// The queue's lanes, counted with one grouped question by kind and state and put into lanes by
    /// the same lists the workers claim by, so a kind is counted in the lane that runs it.
    /// </summary>
    private static async Task<IReadOnlyList<PipelineLaneDto>> LanesAsync(
        SilexGisDbContext db, IConfiguration configuration, DateTimeOffset now, CancellationToken ct)
    {
        var since = now.AddDays(-1);
        var counts = await db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running
                || (j.Status == ProcessingJobStatus.Failed && j.CompletedAt >= since))
            .GroupBy(j => new { j.Kind, j.Status })
            .Select(g => new { g.Key.Kind, g.Key.Status, Count = g.Count(), Oldest = g.Min(j => j.CreatedAt) })
            .ToListAsync(ct);

        (string Name, JobLane Lane)[] lanes =
        [
            (LaneGeneral, JobLane.GeneralFor(configuration)),
            (LaneHeavy, JobLane.TerrainFor(configuration)),
            (LaneScans, JobLane.Scans),
            (LaneRenderNode, JobLane.RenderNode),
            (LanePipeline, JobLane.Pipeline),
            (LanePublish, JobLane.Publish),
            (LaneJoin, JobLane.Join),
        ];

        // The git server's lane is shown only on an installation that has one.
        if (configuration.GetSection(GitServerOptions.SectionName).GetValue<bool>(nameof(GitServerOptions.Enabled)))
        {
            lanes = [.. lanes, (LaneGitServer, JobLane.GitServer)];
        }

        // So is the karstnet worker's.
        if (configuration.GetSection(KarstnetOptions.SectionName).GetValue<bool>(nameof(KarstnetOptions.Enabled)))
        {
            lanes = [.. lanes, (LaneKarstnet, JobLane.Karstnet)];
        }

        return [.. lanes.Select(l =>
        {
            var mine = counts.Where(c => l.Lane.Kinds.Contains(c.Kind) != l.Lane.Excluded).ToList();
            var queued = mine.Where(c => c.Status == ProcessingJobStatus.Queued).ToList();
            DateTimeOffset? oldest = queued.Count == 0 ? null : queued.Min(c => c.Oldest);
            return new PipelineLaneDto(
                l.Name,
                queued.Sum(c => c.Count),
                mine.Where(c => c.Status == ProcessingJobStatus.Running).Sum(c => c.Count),
                oldest is { } at ? (int)Math.Clamp((now - at).TotalSeconds, 0, int.MaxValue) : null,
                mine.Where(c => c.Status == ProcessingJobStatus.Failed).Sum(c => c.Count));
        })];
    }

    /// <summary>The build steps whose jobs are running, with the stage their step says it is at.</summary>
    private static async Task<IReadOnlyList<PipelineRunningStepDto>> RunningStepsAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var jobs = await db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == ProcessingJobKinds.PipelineStep && j.Status == ProcessingJobStatus.Running)
            .OrderBy(j => j.Id)
            .Select(j => new { j.Id, j.Payload, j.StartedAt, j.CreatedAt })
            .ToListAsync(ct);
        var byStep = jobs
            .Select(j => (Job: j, StepRunId: StepRunIdOf(j.Payload)))
            .Where(j => j.StepRunId is not null)
            .ToList();
        var ids = byStep.Select(j => j.StepRunId!.Value).ToList();
        var steps = await db.PipelineStepRuns.AsNoTracking()
            .Where(s => ids.Contains(s.Id))
            .Select(s => new { s.Id, s.Attempt, s.StepType, s.ProgressCode, s.ProgressFraction })
            .ToDictionaryAsync(s => s.Id, ct);
        return [.. byStep
            .Where(j => steps.ContainsKey(j.StepRunId!.Value))
            .Select(j =>
            {
                var step = steps[j.StepRunId!.Value];
                return new PipelineRunningStepDto(
                    j.Job.Id,
                    step.Attempt,
                    step.StepType,
                    j.Job.StartedAt ?? j.Job.CreatedAt,
                    step.ProgressCode is { } code && StepProgressCodes.IsKnown(code) ? code : null,
                    step.ProgressFraction);
            })];
    }

    /// <summary>The step each scan being processed is in, oldest first.</summary>
    private static async Task<IReadOnlyList<PipelineRunningScanStepDto>> RunningScanStepsAsync(SilexGisDbContext db, CancellationToken ct) =>
        await db.ScanStepRuns.AsNoTracking()
            .Where(r => r.Status == ScanStepRunStatus.Running)
            .OrderBy(r => r.IssuedAt).ThenBy(r => r.Id)
            .Select(r => new PipelineRunningScanStepDto(r.JobId, r.StepId, r.Attempt, r.IssuedAt))
            .ToListAsync(ct);

    /// <summary>
    /// The compiler as this application knows it, from what the compiler says of itself: what
    /// confines its compiles (a compile service as its <c>/version</c> last said), whether the
    /// launcher starts them, whether projects are handed over in place, and how many it honours at
    /// once. A compiler that cannot compile, or says nothing of its confinement, is answered as
    /// confined by nothing. Asking may try the local confinement once. A compile service is available
    /// only while its last answer said it can compile: down, refusing the secret or not yet heard
    /// from, it is shown as not available, with what it last answered.
    /// </summary>
    private static PipelineCompilerDto Compiler(SurveyCompilerOptions options, ISurveyCompiler compiler, CompileTurns turns, DateTimeOffset now)
    {
        var service = compiler as ServiceSurveyCompiler;
        var serviceState = service?.State;
        var available = compiler.IsAvailable && serviceState is null or SurveyCompilerServiceState.Answered;
        var facts = available ? compiler.Confinement : null;
        return new PipelineCompilerDto(
            options.Mode,
            available,
            available ? compiler.Version : null,
            available ? compiler.Environment : null,
            facts is { Mechanism: var mechanism } && StepConfinement.Mechanisms.Contains(mechanism) ? mechanism : StepConfinement.None,
            facts?.LandlockAbi,
            [.. (facts?.Scopes ?? []).Where(StepConfinement.ScopeNames.Contains)],
            available && compiler.MeasuresResources,
            available && compiler.PathModeInUse,
            available && compiler.IsolatesCompiles,
            available ? Math.Max(compiler.Slots, 1) : 0,
            turns.Capacity,
            turns.InUse,
            turns.Waiting,
            serviceState is { } said ? ServiceStateName(said) : null,
            service?.StateAt is { } at ? (int)Math.Clamp((now - at).TotalSeconds, 0, int.MaxValue) : null);
    }

    private static string ServiceStateName(SurveyCompilerServiceState state) => state switch
    {
        SurveyCompilerServiceState.Answered => "answered",
        SurveyCompilerServiceState.CannotCompile => "cannot_compile",
        SurveyCompilerServiceState.Unreachable => "unreachable",
        SurveyCompilerServiceState.SecretRefused => "secret_refused",
        _ => "not_asked",
    };

    /// <summary>Free space on the store's disk; 0 when it cannot be read, which the page shows as nothing free.</summary>
    private static long FreeBytes(PipelineArtefactStore store)
    {
        try
        {
            return store.FreeBytes();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    private static Guid? StepRunIdOf(string payload)
    {
        try
        {
            return JsonSerializer.Deserialize<PipelineStepPayload>(payload, JsonSerializerOptions.Web) is { StepRunId: var id } && id != Guid.Empty
                ? id
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<Results<Ok<PipelineAdminBuildsDto>, UnauthorizedHttpResult, ProblemHttpResult>> BuildsAsync(
        [AsParameters] PipelineAdminBuildsQuery query,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IAppSettingsService settings,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!ctx.IsFullAdmin)
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        // A deleted cave's repositories keep their builds until the cave is restored or removed for
        // good, so they are listed here too — named as the deleted cave's — rather than left to take
        // space nobody can see.
        var limit = query.Limit ?? PipelineAdminBuildsQuery.DefaultLimit;
        var caves = db.Features.IgnoreQueryFilters();
        var named = db.PipelineRuns.AsNoTracking()
            .Join(db.PipelineProjects, r => r.PipelineProjectId, p => p.Id, (r, p) => new { Run = r, Project = p })
            .Join(caves, x => x.Project.CaveFeatureId, f => f.Id, (x, f) => new { x.Run, x.Project, CaveName = f.Name, CaveDeleted = f.DeletedAt != null });
        var active = await named
            .Where(x => x.Run.Status == PipelineStatus.Queued || x.Run.Status == PipelineStatus.Running)
            .OrderBy(x => x.Run.CreatedAt)
            .Take(limit)
            .ToListAsync(ct);
        var recent = await named
            .Where(x => x.Run.Status != PipelineStatus.Queued && x.Run.Status != PipelineStatus.Running)
            .OrderByDescending(x => x.Run.FinishedAt ?? x.Run.CreatedAt)
            .Take(limit)
            .ToListAsync(ct);

        // The step each active build is at: the running one, else the first still waiting.
        var activeIds = active.Select(x => x.Run.Id).ToList();
        var current = (await db.PipelineStepRuns.AsNoTracking()
                .Where(s => activeIds.Contains(s.PipelineRunId) && (s.Status == PipelineStatus.Running || s.Status == PipelineStatus.Queued))
                .Select(s => new { s.PipelineRunId, s.Status, s.Position, s.StepType })
                .ToListAsync(ct))
            .GroupBy(s => s.PipelineRunId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(s => s.Status == PipelineStatus.Running ? 0 : 1).ThenBy(s => s.Position).First().StepType);

        var largest = await PipelineStoreSql.LargestAsync(db, LargestCount, ct);
        var largestIds = largest.Select(l => l.ProjectId).ToList();
        var projects = await db.PipelineProjects.AsNoTracking()
            .Where(p => largestIds.Contains(p.Id))
            .Join(caves, p => p.CaveFeatureId, f => f.Id, (p, f) => new { p.Id, p.Name, p.CaveFeatureId, p.StoreMaxBytes, CaveName = f.Name, CaveDeleted = f.DeletedAt != null })
            .ToDictionaryAsync(p => p.Id, ct);
        var kept = await db.PipelineRuns.AsNoTracking()
            .Where(r => largestIds.Contains(r.PipelineProjectId) && r.KeptAt != null)
            .GroupBy(r => r.PipelineProjectId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var limits = await settings.GetRepositoryBuildLimitsAsync(ct);

        return TypedResults.Ok(new PipelineAdminBuildsDto(
            [.. active.Select(x => Build(x.Run, x.Project, x.CaveName, x.CaveDeleted, current.GetValueOrDefault(x.Run.Id)))],
            [.. recent.Select(x => Build(x.Run, x.Project, x.CaveName, x.CaveDeleted, null))],
            [.. largest
                .Where(l => projects.ContainsKey(l.ProjectId))
                .Select(l =>
                {
                    var p = projects[l.ProjectId];
                    return new PipelineAdminProjectDto(
                        p.Id, p.Name, p.CaveFeatureId, p.CaveName, l.Bytes, l.Runs, kept.GetValueOrDefault(p.Id),
                        p.StoreMaxBytes, PipelineStoreCaps.ProjectCap(p.StoreMaxBytes, limits), p.CaveDeleted);
                })]));
    }

    /// <summary>
    /// Sets one repository's own space limit, or takes it away. Only a full administrator, who may
    /// raise the space every repository together may take, may give one repository more of it; one
    /// who may change the cave may not, or a repository's people could lift their own limit.
    /// </summary>
    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> StoreLimitAsync(
        Guid id,
        PipelineProjectStoreLimitRequest request,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!ctx.IsFullAdmin)
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var moved = await db.PipelineProjects.Where(p => p.Id == id)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.StoreMaxBytes, request.StoreMaxBytes), ct);
        return moved == 0 ? ApiProblems.NotFound(PipelineAccess.ProjectNotFoundCode) : TypedResults.NoContent();
    }

    private static PipelineAdminBuildDto Build(
        PipelineRun run, PipelineProject project, string? caveName, bool caveDeleted, string? currentStepType) => new(
        run.Id,
        project.Id,
        project.Name,
        project.CaveFeatureId,
        caveName,
        run.Status,
        run.Trigger,
        currentStepType,
        run.CreatedAt,
        run.StartedAt,
        run.FinishedAt,
        run.ErrorCode,
        caveDeleted,
        PipelineTelemetry.TraceIdOf(run.TraceParent));

    /// <summary>
    /// Queues the urgent clean-up a step short of free space queues: builds beyond the count kept and
    /// beyond the space limits, then the stored files no kept build names, after the short grace. One
    /// at a time: while an urgent one is queued or running, another is refused with the id of the one
    /// under way.
    /// </summary>
    /// <remarks>
    /// "Under way" means what it means to every caller that queues an urgent clean-up: an urgent one
    /// waiting or running. A daily one that is waiting is made urgent and answered as the one queued;
    /// a daily one that is running is not enough — it keeps unnamed files for a day — so an urgent one
    /// is queued behind it. Whether one is under way is asked first without the store's lock, so a
    /// request made while an urgent pass holds that lock is refused at once instead of waiting the
    /// pass out; when none is, it is decided again under the lock, where two requests at the same
    /// moment queue one between them.
    /// </remarks>
    private static async Task<Results<Accepted<PipelineRetentionQueuedDto>, UnauthorizedHttpResult, ProblemHttpResult>> RetentionAsync(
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

        if (await PipelineRetentionHandler.UrgentUnderWayAsync(db, ct) is { } underWay)
        {
            return InProgress(underWay);
        }

        var urgent = await PipelineRetentionHandler.QueueUrgentAsync(db, ct, ctx.UserId);
        return urgent.Queued
            ? TypedResults.Accepted($"/api/v1/jobs/{urgent.JobId}", new PipelineRetentionQueuedDto(urgent.JobId))
            : InProgress(urgent.JobId);
    }

    private static ProblemHttpResult InProgress(long jobId) =>
        ApiProblems.Conflict(
            SweepInProgressCode,
            "An urgent clean-up of the builds is already queued or running; follow that one.",
            "jobId",
            jobId);
}
