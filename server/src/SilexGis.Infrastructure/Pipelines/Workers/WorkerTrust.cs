// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Workers;

/// <summary>A cave whose survey a build's files hold.</summary>
/// <param name="Protected">Whether it is under location protection, its own or an ancestor's; so is a cave that cannot be read any more.</param>
public sealed record WorkerCave(Guid Id, bool Protected);

/// <summary>What a build is to the question who may be sent it, read from the rows at the moment of asking.</summary>
/// <param name="Project">The repository's link.</param>
/// <param name="Placed">The caves a person must place to be given the build's files, the link's own first.</param>
/// <param name="Caves">Every cave its files can hold the survey of: those, and any a binding names from the bin.</param>
/// <param name="Commit">The commit it builds; null when no build was asked about.</param>
public sealed record WorkerBuild(PipelineProject Project, IReadOnlyList<Guid> Placed, IReadOnlyList<WorkerCave> Caves, string? Commit);

/// <summary>The account that answers for a worker, resolved as it stands: it may sign in, and holds these rights.</summary>
public sealed record WorkerOperator(Guid Id, AccessContext Rights);

/// <summary>Whether a worker may be sent a step, and what the answer was given on.</summary>
/// <param name="Refusal">Why not; <see cref="WorkerRefusal.None"/> when it may.</param>
/// <param name="Build">The build as it was read; null when the answer needed no look at it, or it is gone.</param>
public sealed record WorkerVerdict(WorkerRefusal Refusal, WorkerBuild? Build = null);

/// <summary>
/// Who may be sent a build. The one place that decides it, for a claim, for every download, and for
/// the choice whether a step is offered to workers at all.
/// </summary>
/// <remarks>
/// <para>
/// What a worker is sent is a commit of a repository, whose fixed points say where the caves are. So
/// it takes two keys. The worker's operator must be an account that could download the same files
/// itself: the answer given here for an account that is not signed in has to be the one the route of
/// a build's files gives that account, which a test compares cell by cell. And when any of the
/// caves is under location protection, the worker must have been let have protected caves as well.
/// </para>
/// <para>
/// <b>Everything is read when it is asked and nothing is remembered.</b> A target can be bound to
/// another cave, protection switched on and a right withdrawn between the offer and the claim, and
/// between the claim and a download; each is judged as things stand then. A caller that asks again
/// asks all of it again. The one thing it may keep, for as long as one call of a worker lasts, is
/// the operator it resolved at the call's start.
/// </para>
/// <para>
/// It fails closed: a cave that cannot be read counts as protected and is placed by nobody, and a
/// build that is gone may be sent to nobody.
/// </para>
/// </remarks>
public sealed class WorkerTrust
{
    private readonly SilexGisDbContext db;
    private readonly IAccessService access;
    private readonly TimeProvider clock;
    private readonly FeatureProtection protection;
    private readonly PipelineLinkRights rights;

    public WorkerTrust(SilexGisDbContext db, IAccessService access, TimeProvider clock)
    {
        this.db = db;
        this.access = access;
        this.clock = clock;

        // Its own, without the counter of exact reads: a worker asking for work is not its operator
        // looking at a protected cave, and what is served to it has a record of its own.
        protection = new FeatureProtection(db, access);
        rights = new PipelineLinkRights(db, access, protection);
    }

    /// <summary>
    /// Whether <paramref name="worker"/> may be sent <paramref name="task"/> now. For one question on
    /// its own; a call that asks about many tasks resolves the operator once and asks the overload.
    /// </summary>
    public async Task<WorkerVerdict> MayReceiveAsync(PipelineWorker worker, WorkerTaskFacts task, CancellationToken ct) =>
        await MayReceiveAsync(worker, await OperatorAsync(worker, ct), task, ct);

    /// <summary>
    /// Whether <paramref name="worker"/> may be sent <paramref name="task"/> now, its operator being
    /// <paramref name="operatorNow"/> (<see cref="OperatorAsync"/>). The first reason against, in the
    /// order of <see cref="WorkerRefusal"/>; that a worker holds as much as it may is the claim's to ask.
    /// </summary>
    public async Task<WorkerVerdict> MayReceiveAsync(
        PipelineWorker worker, WorkerOperator? operatorNow, WorkerTaskFacts task, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(task);
        return RefusalOfRecord(worker, operatorNow, task) is var refusal and not WorkerRefusal.None
            ? new WorkerVerdict(refusal)
            : await JudgeAsync(worker, operatorNow!, task, await BuildAsync(task.RunId, ct), ct);
    }

    /// <summary>
    /// The same question about a link's builds in general, before there is one: the caves are those
    /// the link covers now. <see cref="WorkerTaskFacts.RunId"/> is not read.
    /// </summary>
    public async Task<WorkerVerdict> MayReceiveAsync(
        PipelineWorker worker, WorkerOperator? operatorNow, WorkerTaskFacts task, PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(task);
        return RefusalOfRecord(worker, operatorNow, task) is var refusal and not WorkerRefusal.None
            ? new WorkerVerdict(refusal)
            : await JudgeAsync(worker, operatorNow!, task, await BuildAsync(project, held: null, commit: null, ct), ct);
    }

    /// <summary>
    /// The account that answers for the worker, with its rights as they are now; null when it has
    /// none, or the account is gone or locked.
    /// </summary>
    public async Task<WorkerOperator?> OperatorAsync(PipelineWorker worker, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(worker);
        return await HasOperatorAsync(worker, ct) && worker.OperatorUserId is { } id
            ? new WorkerOperator(id, await AccessContextResolver.ResolveAsync(db, id, ct))
            : null;
    }

    /// <summary>Whether an account that may sign in answers for the worker, without asking what it may see.</summary>
    public async Task<bool> HasOperatorAsync(PipelineWorker worker, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(worker);
        return worker.OperatorUserId is { } id && await AccountStanding.IsOpenAsync(db, id, clock.GetUtcNow(), ct);
    }

    /// <summary>A build as its rows say now, with every cave it is held to; null when there is no such build.</summary>
    public async Task<WorkerBuild?> BuildAsync(Guid runId, CancellationToken ct)
    {
        var found = await db.PipelineRuns.AsNoTracking()
            .Where(r => r.Id == runId)
            .Join(db.PipelineProjects.AsNoTracking(), r => r.PipelineProjectId, p => p.Id,
                (r, p) => new { Project = p, r.CoveredCaves, r.CommitSha })
            .FirstOrDefaultAsync(ct);
        return found is null ? null : await BuildAsync(found.Project, found.CoveredCaves, found.CommitSha, ct);
    }

    /// <summary>
    /// Whether the account could download the build's snapshot itself: it may sign in, places every
    /// cave the build is held to, sees the link, and may read its logs, as a snapshot asks.
    /// </summary>
    /// <remarks>
    /// The rule of the route that serves a build's files, asked for an account that is not signed in.
    /// The two are held together by a test and by nothing else: whoever changes one changes the other.
    /// </remarks>
    public async Task<bool> OperatorMayHoldAsync(Guid accountId, Guid runId, CancellationToken ct) =>
        await AccountStanding.IsOpenAsync(db, accountId, clock.GetUtcNow(), ct)
        && await BuildAsync(runId, ct) is { } build
        && await MayHoldAsync(await AccessContextResolver.ResolveAsync(db, accountId, ct), build, ct);

    /// <summary>What a worker's record and its last announcement say against a task, with no look at the build.</summary>
    private static WorkerRefusal RefusalOfRecord(PipelineWorker worker, WorkerOperator? operatorNow, WorkerTaskFacts task)
    {
        ArgumentNullException.ThrowIfNull(worker);
        return WorkerOffer.Refusal(FactsOf(worker, operatorNow is not null), AnnouncementOf(worker), task);
    }

    /// <summary>What a worker's row says that decides what it may be offered.</summary>
    /// <param name="hasOperator">Whether an account that may sign in answers for it.</param>
    public static WorkerFacts FactsOf(PipelineWorker worker, bool hasOperator)
    {
        ArgumentNullException.ThrowIfNull(worker);
        return new WorkerFacts(worker is { Enabled: true, RevokedAt: null }, worker.Capabilities, worker.SandboxAttested, hasOperator);
    }

    /// <summary>What a worker last announced; null when it never checked in, or what is kept of it cannot be used.</summary>
    public static WorkerAnnouncement? AnnouncementOf(PipelineWorker worker)
    {
        ArgumentNullException.ThrowIfNull(worker);
        return WorkerProtocol.ParseKeptAnnouncement(worker.Announcement);
    }

    private async Task<WorkerVerdict> JudgeAsync(
        PipelineWorker worker, WorkerOperator operatorNow, WorkerTaskFacts task, WorkerBuild? build, CancellationToken ct)
    {
        if (build is null || !await MayHoldAsync(operatorNow.Rights, build, ct))
        {
            return new WorkerVerdict(WorkerRefusal.OperatorMayNotHold, build);
        }

        return new WorkerVerdict(
            task.DisclosesLocation && !worker.ExactLocations && build.Caves.Any(c => c.Protected)
                ? WorkerRefusal.ExactLocationsOff
                : WorkerRefusal.None,
            build);
    }

    private async Task<WorkerBuild> BuildAsync(
        PipelineProject project, IReadOnlyCollection<Guid>? held, string? commit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var placed = await PipelineCaves.CoveredAsync(db, project, held, ct);

        // A cave in the bin is left out of what a person must place, so that deleting one cave does
        // not close a link to its members; its survey is in the commit all the same.
        IReadOnlyList<Guid> all = [.. placed.Concat(await PipelineCaves.UnfilteredAsync(db, project, ct)).Distinct()];
        var open = await protection.UnprotectedByAncestryIdsAsync(all, ct);
        return new WorkerBuild(project, placed, [.. all.Select(id => new WorkerCave(id, !open.Contains(id)))], commit);
    }

    private async Task<bool> MayHoldAsync(AccessContext ctx, WorkerBuild build, CancellationToken ct)
    {
        for (var i = 0; i < build.Placed.Count; i++)
        {
            var caveId = build.Placed[i];

            // Read through the ordinary filters: a cave in the bin is placed by nobody.
            var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == caveId && f.Kind == FeatureKind.Cave, ct);
            var places = cave is not null
                ? await SurveyModelVisibility.VisibleAsync(access, protection, ctx, cave, ct)
                // One purged for good is still somewhere: a full administrator alone places it, and
                // never as the link's own cave.
                : i > 0 && ctx.IsFullAdmin && (await PipelineCaves.GoneAsync(db, [caveId], ct)).Count == 1;
            if (!places)
            {
                return false;
            }
        }

        var standing = await rights.OfAsync(ctx, build.Project, ct);
        return build.Placed.Count > 0 && standing is { See: true, Logs: true };
    }
}
