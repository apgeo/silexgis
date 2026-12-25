// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Workers;

namespace SilexGis.Api.Features.PipelineWorkers;

/// <summary>
/// The administrators' list of build workers, and issuing, changing and withdrawing them.
/// </summary>
/// <remarks>
/// <para>
/// Reading asks Read on the settings and every act Write, as the render nodes' page does. On top of
/// that stands the rule of who may keep which worker (<see cref="WorkerKeeping"/>): a worker is sent
/// what its operator could download, and builds of protected caves when it is let have them, so an
/// administrator who is not a full administrator issues, changes and gives a new token only to a
/// worker that answers for themselves and may not have protected caves. Switching any worker off and
/// withdrawing it is always allowed: that only takes trust away.
/// </para>
/// <para>
/// The routes answer whether or not workers are switched on, so that one can be prepared first. A
/// token is in the answer to issuing a worker and to a new token, once each, and nowhere else. The
/// list names no cave and no repository.
/// </para>
/// </remarks>
public static class PipelineWorkerAdminEndpoints
{
    public static RouteGroupBuilder MapPipelineWorkerAdminEndpoints(this RouteGroupBuilder api)
    {
        var workers = api.MapGroup("/admin/pipeline-workers").WithTags("Admin");
        workers.MapGet("/", ListAsync)
            .WithName("listPipelineWorkers")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithSummary("The build workers, the withdrawn ones last: what each is let do, what it last said, and what it can be offered. Needs Read on the settings.");
        workers.MapPost("/", IssueAsync)
            .WithName("issuePipelineWorker")
            .WithValidation<PipelineWorkerIssueRequest>()
            .Produces<PipelineWorkerTokenDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Issues a build worker, and answers its token this once. Needs Write on the settings; a full administrator for an operator other than the caller, or to let it have protected caves.");
        workers.MapPatch("/{id:guid}", ChangeAsync)
            .WithName("changePipelineWorker")
            .WithValidation<PipelineWorkerChangeRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Changes a build worker. Needs Write on the settings for one the caller answers for that may not have protected caves, or to switch any worker off and nothing else; otherwise a full administrator.");
        workers.MapPost("/{id:guid}/token", NewTokenAsync)
            .WithName("renewPipelineWorkerToken")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Gives a build worker a new token, answered this once; the old one stops at once. Needs what changing the worker needs.");
        workers.MapDelete("/{id:guid}", WithdrawAsync)
            .WithName("withdrawPipelineWorker")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Withdraws a build worker for good and takes back what it holds; with ?stopReuse=true, what it built stands in for no later build. Needs Write on the settings.");
        return api;
    }

    private static async Task<Results<Ok<PipelineWorkersDto>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        IAccessContextAccessor accessAccessor, PipelineWorkerView view, IOptions<PipelineWorkerOptions> options, CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        return May(ctx, AccessAction.Read)
            ? TypedResults.Ok(new PipelineWorkersDto(
                options.Value.Enabled, options.Value.Prefer, WorkerOffer.KnownCapabilities, await view.AllAsync(ctx, ct)))
            : ApiProblems.Forbidden("access.forbidden");
    }

    private static async Task<Results<Created<PipelineWorkerTokenDto>, UnauthorizedHttpResult, ProblemHttpResult>> IssueAsync(
        PipelineWorkerIssueRequest request, IAccessContextAccessor accessAccessor, WorkerRegistry registry, PipelineWorkerView view, CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!May(ctx, AccessAction.Write))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var act = await registry.IssueAsync(KeeperOf(ctx), new WorkerIssue(
            request.Name, request.Capabilities, request.OperatorUserId, request.OnDemand, request.MaxConcurrent,
            request.SandboxAttested, request.SandboxNote, request.ExactLocations), ct);
        return act.Worker is { } worker
            ? TypedResults.Created(
                $"/api/v1/admin/pipeline-workers/{worker.Id}", new PipelineWorkerTokenDto(await view.OfAsync(ctx, worker, ct), act.Token!))
            : Refused(act);
    }

    private static async Task<Results<Ok<PipelineWorkerDto>, UnauthorizedHttpResult, ProblemHttpResult>> ChangeAsync(
        Guid id, PipelineWorkerChangeRequest request, IAccessContextAccessor accessAccessor, WorkerRegistry registry, PipelineWorkerView view, CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!May(ctx, AccessAction.Write))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var act = await registry.ChangeAsync(KeeperOf(ctx), id, new WorkerChange(
            request.Name, request.Capabilities, request.OperatorUserId, request.OnDemand, request.MaxConcurrent,
            request.Enabled, request.SandboxAttested, request.SandboxNote, request.ExactLocations), ct);
        return act.Worker is { } worker ? TypedResults.Ok(await view.OfAsync(ctx, worker, ct)) : Refused(act);
    }

    private static async Task<Results<Ok<PipelineWorkerTokenDto>, UnauthorizedHttpResult, ProblemHttpResult>> NewTokenAsync(
        Guid id, IAccessContextAccessor accessAccessor, WorkerRegistry registry, PipelineWorkerView view, CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!May(ctx, AccessAction.Write))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var act = await registry.NewTokenAsync(KeeperOf(ctx), id, ct);
        return act.Worker is { } worker
            ? TypedResults.Ok(new PipelineWorkerTokenDto(await view.OfAsync(ctx, worker, ct), act.Token!))
            : Refused(act);
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> WithdrawAsync(
        Guid id, IAccessContextAccessor accessAccessor, WorkerRegistry registry, CancellationToken ct, bool stopReuse = false)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!May(ctx, AccessAction.Write))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        return await registry.WithdrawAsync(id, stopReuse, ct)
            ? TypedResults.NoContent()
            : ApiProblems.NotFound(WorkerAdminCodes.NotFound);
    }

    private static bool May(AccessContext ctx, AccessAction action) =>
        AccessEvaluator.Decide(ctx, AccessDomain.Settings, action, null).Allowed;

    private static WorkerKeeper KeeperOf(AccessContext ctx) => new(ctx.UserId, ctx.IsFullAdmin);

    private static ProblemHttpResult Refused(WorkerAct act) => act.Refused switch
    {
        WorkerAdminCodes.NotFound => ApiProblems.NotFound(WorkerAdminCodes.NotFound),
        WorkerAdminCodes.NameTaken => ApiProblems.Conflict(
            WorkerAdminCodes.NameTaken, "A build worker of that name is already issued."),
        WorkerAdminCodes.CapabilityUnknown => ApiProblems.BadRequest(
            WorkerAdminCodes.CapabilityUnknown, "No step of any build asks for one of these capabilities."),
        WorkerAdminCodes.OperatorUnknown => ApiProblems.BadRequest(
            WorkerAdminCodes.OperatorUnknown, "The operator is not an account that may sign in."),
        WorkerAdminCodes.OperatorForbidden => ApiProblems.Forbidden(
            WorkerAdminCodes.OperatorForbidden, "Only a full administrator may do this to a worker somebody else answers for."),
        WorkerAdminCodes.ExactLocationsForbidden => ApiProblems.Forbidden(
            WorkerAdminCodes.ExactLocationsForbidden, "Only a full administrator may do this to a worker that may have protected caves."),
        _ => throw new InvalidOperationException($"No answer is written for {act.Refused}."),
    };
}

/// <summary>Build workers' rows as the administrators' routes show them to one caller.</summary>
public sealed class PipelineWorkerView(
    SilexGisDbContext db,
    WorkerRegistry registry,
    WorkerTrust trust,
    IUserContextAccessor users,
    IOptions<PipelineWorkerOptions> options)
{
    public async Task<IReadOnlyList<PipelineWorkerDto>> AllAsync(AccessContext ctx, CancellationToken ct) =>
        await ShowAsync(ctx, await registry.ListAsync(ct), ct);

    public async Task<PipelineWorkerDto> OfAsync(AccessContext ctx, PipelineWorker worker, CancellationToken ct) =>
        (await ShowAsync(ctx, [worker], ct))[0];

    private async Task<IReadOnlyList<PipelineWorkerDto>> ShowAsync(
        AccessContext ctx, IReadOnlyList<PipelineWorker> workers, CancellationToken ct)
    {
        var people = workers
            .SelectMany(w => new[] { w.TokenSetBy, w.OperatorUserId, w.ExactLocationsSetBy, w.SandboxAttestedBy })
            .OfType<Guid>();
        var labels = await ProfileDirectory.ResolveLabelsAsync(db, await users.GetAsync(ct), people, ct);
        var online = await registry.OnlineAsync(TimeSpan.FromSeconds(options.Value.OnlineSeconds), ct);
        var holding = await registry.HoldingAsync(ct);
        var mayWrite = AccessEvaluator.Decide(ctx, AccessDomain.Settings, AccessAction.Write, null).Allowed;
        var shown = new List<PipelineWorkerDto>(workers.Count);
        foreach (var worker in workers)
        {
            var operatorActive = await trust.HasOperatorAsync(worker, ct);
            var announcement = WorkerTrust.AnnouncementOf(worker);
            shown.Add(new PipelineWorkerDto(
                worker.Id,
                worker.Name,
                worker.TokenPrefix,
                PersonOf(worker.TokenSetBy)!,
                worker.TokenSetAt,
                worker.Capabilities,
                PersonOf(worker.OperatorUserId),
                operatorActive,
                worker.ExactLocations,
                PersonOf(worker.ExactLocationsSetBy),
                worker.ExactLocationsSetAt,
                worker.SandboxAttested,
                PersonOf(worker.SandboxAttestedBy),
                worker.SandboxAttestedAt,
                worker.SandboxNote,
                worker.OnDemand,
                worker.MaxConcurrent,
                worker.Enabled,
                worker.CreatedAt,
                worker.RevokedAt,
                worker.ReuseStoppedAt,
                worker.LastSeenAt,
                online.Contains(worker.Id),
                worker.Software,
                worker.Protocol,
                announcement is null
                    ? null
                    : new PipelineWorkerReportedDto(announcement.Steps, announcement.Runner, announcement.FreeDiskBytes),
                WorkerOffer.Offers(WorkerTrust.FactsOf(worker, operatorActive), announcement),
                WorkerRegistry.NotOfferedOf(worker),
                holding.GetValueOrDefault(worker.Id),
                mayWrite && worker.RevokedAt is null
                    && WorkerKeeping.Refusal(ctx.IsFullAdmin, ctx.UserId, worker.OperatorUserId, worker.ExactLocations) is null));
        }

        return shown;

        PipelineWorkerPersonDto? PersonOf(Guid? id) =>
            id is { } known ? new PipelineWorkerPersonDto(known, labels.GetValueOrDefault(known)) : null;
    }
}
