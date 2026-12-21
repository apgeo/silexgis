// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>What a lookup of the pipeline slice found: the row and its cave, or the problem to answer instead.</summary>
/// <param name="Value">The row; null when <paramref name="Problem"/> is set.</param>
/// <param name="Cave">The cave the row belongs to; null when <paramref name="Problem"/> is set.</param>
/// <param name="Problem">Not found, or forbidden.</param>
internal sealed record Found<T>(T? Value, Feature? Cave, ProblemHttpResult? Problem)
    where T : class
{
    public static Found<T> Answer(ProblemHttpResult problem) => new(null, null, problem);
}

/// <summary>What the caller may do with a linked repository they see, one flag per request a screen offers.</summary>
/// <param name="HandOver">May make somebody else the owner: <see cref="Manage"/>, and holds everything an owner holds.</param>
/// <param name="Publish">Was given Publish on the link, and may change its own cave, which every target not bound elsewhere writes.</param>
/// <param name="SetAutoPublish">May switch automatic publishing on: was given Publish, and may change every cave the link covers.</param>
internal sealed record PipelineProjectRights(
    bool Edit, bool EditSource, bool Operate, bool Build, bool Logs, bool Manage, bool HandOver, bool Unlink,
    bool Publish, bool SetAutoPublish);

/// <summary>
/// Who may do what with a cave's linked repositories, their builds and their logs: the one place
/// the slice decides it.
/// </summary>
/// <remarks>
/// <para>
/// Every question is asked in the same order. First the floor: the caller places exactly every
/// cave the link covers (<see cref="PipelineCaves"/>) — and, for a build, every cave it was planned
/// for. A Therion project holds fixed points and a build's log can quote them, so a caller who sees
/// one of those caves only with its location hidden — or not at all — is told there is no such
/// link, build or cave, whatever they hold on the link itself: a right on a link never shows where
/// a cave is. Then the link's own right, from its owner, its club, its audience and the rules
/// written on it (<see cref="PipelineProjectRules.ActionFor"/>); a caller who may not see the link
/// is not told it exists, one who sees it and may not do what they ask is forbidden. Publishing is
/// asked of the rules alone (<see cref="MayPublishAsync"/>), refused with its own code. Last, for
/// changing where the link fetches from, Write on the cave as well, refused with its own code so a
/// screen can say what is missing; a build needs no Write on the cave, since it writes none.
/// </para>
/// <para>
/// No endpoint of the slice asks the access service itself; each asks here, naming the right.
/// </para>
/// </remarks>
internal static class PipelineAccess
{
    public const string ProjectNotFoundCode = "pipeline_project.not_found";
    public const string RunNotFoundCode = "pipeline_run.not_found";
    public const string CaveNotFoundCode = "cave.not_found";

    /// <summary>The request needs Write on the link's cave as well, and the caller does not hold it.</summary>
    public const string CaveWriteRequiredCode = PublishCodes.CaveWriteRequired;

    /// <summary>The cave when the caller may place it exactly; else not found.</summary>
    public static async Task<Found<Feature>> SeeCaveAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid caveId, CancellationToken ct)
    {
        var cave = await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, caveId, ct);
        return cave is null ? Found<Feature>.Answer(ApiProblems.NotFound(CaveNotFoundCode)) : new Found<Feature>(cave, cave, null);
    }

    /// <summary>
    /// The cave when the caller may link a repository to it: the floor, and Write on the cave —
    /// nothing else, because a link is a change of its cave. Else not found, or forbidden with
    /// <see cref="CaveWriteRequiredCode"/>.
    /// </summary>
    public static async Task<Found<Feature>> LinkCaveAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid caveId, CancellationToken ct)
    {
        var found = await SeeCaveAsync(db, access, protection, ctx, caveId, ct);
        return found.Problem is null && !await CaveWritableAsync(access, ctx, found.Cave!, ct)
            ? Found<Feature>.Answer(ApiProblems.Forbidden(CaveWriteRequiredCode))
            : found;
    }

    /// <summary>
    /// The link — tracked when <paramref name="right"/> changes something, untracked when it only
    /// sees — when the caller holds <paramref name="right"/> on it; else not found, or forbidden.
    /// </summary>
    public static async Task<Found<PipelineProject>> ProjectAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        Guid projectId, PipelineRight right, CancellationToken ct)
    {
        var projects = right == PipelineRight.See ? db.PipelineProjects.AsNoTracking() : db.PipelineProjects;
        var project = await projects.FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project is null)
        {
            return Found<PipelineProject>.Answer(ApiProblems.NotFound(ProjectNotFoundCode));
        }

        var (cave, problem) = await CheckLinkAsync(db, access, protection, ctx, project, right, ProjectNotFoundCode, ct);
        return problem is null ? new Found<PipelineProject>(project, cave, null) : Found<PipelineProject>.Answer(problem);
    }

    /// <summary>
    /// The run — tracked when <paramref name="right"/> changes something — when the caller holds
    /// <paramref name="right"/> on its link and places every cave the run was planned for; else not
    /// found, or forbidden.
    /// </summary>
    public static async Task<Found<PipelineRun>> RunAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        Guid runId, PipelineRight right, CancellationToken ct)
    {
        var runs = right == PipelineRight.See ? db.PipelineRuns.AsNoTracking() : db.PipelineRuns;
        var run = await runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        var project = run is null
            ? null
            : await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == run.PipelineProjectId, ct);
        if (run is null || project is null)
        {
            return Found<PipelineRun>.Answer(ApiProblems.NotFound(RunNotFoundCode));
        }

        var covered = await PipelineCaves.CoveredAsync(db, project, run, ct);
        var (cave, problem) = await CheckCoveredAsync(db, access, protection, ctx, project, covered, right, RunNotFoundCode, ct);
        return problem is null ? new Found<PipelineRun>(run, cave, null) : Found<PipelineRun>.Answer(problem);
    }

    /// <summary>
    /// A publication of the link, untracked, when the caller sees the link and places every cave
    /// the link covers and every cave the publication was made over; else not found.
    /// </summary>
    public static async Task<Found<PipelinePublication>> PublicationAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        Guid projectId, int number, CancellationToken ct)
    {
        var project = await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId, ct);
        var publication = project is null
            ? null
            : await db.PipelinePublications.AsNoTracking().FirstOrDefaultAsync(
                p => p.PipelineProjectId == projectId && p.Stage == PipelineStageNames.Live && p.Number == number, ct);
        if (project is null || publication is null)
        {
            return Found<PipelinePublication>.Answer(ApiProblems.NotFound(PublishCodes.PublicationNotFound));
        }

        var covered = await PipelineCaves.CoveredAsync(db, project, publication.CoveredCaves, ct);
        var (cave, problem) = await CheckCoveredAsync(
            db, access, protection, ctx, project, covered, PipelineRight.See, PublishCodes.PublicationNotFound, ct);
        return problem is null ? new Found<PipelinePublication>(publication, cave, null) : Found<PipelinePublication>.Answer(problem);
    }

    /// <summary>
    /// The link of a run, read without the run itself, when the caller holds
    /// <paramref name="right"/> on it; else not found, or forbidden. For a route asked every few
    /// seconds that needs only the right, not the run: a step's log is polled while the step runs,
    /// and loading and tracking the whole run with its plan on every look is a cost the answer
    /// never uses.
    /// </summary>
    public static async Task<Found<PipelineProject>> RunProjectAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        Guid runId, PipelineRight right, CancellationToken ct)
    {
        var found = await db.PipelineRuns.AsNoTracking()
            .Where(r => r.Id == runId)
            .Join(db.PipelineProjects.AsNoTracking(), r => r.PipelineProjectId, p => p.Id, (r, p) => new { Project = p, r.CoveredCaves })
            .FirstOrDefaultAsync(ct);
        if (found is null)
        {
            return Found<PipelineProject>.Answer(ApiProblems.NotFound(RunNotFoundCode));
        }

        var project = found.Project;
        var covered = await PipelineCaves.CoveredAsync(db, project, found.CoveredCaves, ct);
        var (cave, problem) = await CheckCoveredAsync(db, access, protection, ctx, project, covered, right, RunNotFoundCode, ct);
        return problem is null ? new Found<PipelineProject>(project, cave, null) : Found<PipelineProject>.Answer(problem);
    }

    /// <summary>
    /// Whether the caller places every cave <paramref name="project"/> covers — for a list read
    /// under the floor of one cave, <paramref name="placed"/>, whose links may cover others too.
    /// </summary>
    public static async Task<bool> PlacesCoveredAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        PipelineProject project, Guid placed, CancellationToken ct)
    {
        foreach (var caveId in await PipelineCaves.CoveredAsync(db, project, ct))
        {
            if (caveId != placed
                && await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, caveId, ct) is null)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether the caller, who already passed the floor of <paramref name="project"/>, also places
    /// every cave on a build's, a release's or a publication's own row that the link no longer
    /// covers — the row is held to the caves it was made over, for good. For one row; a list asks
    /// <see cref="PipelineRowFloor"/>, which computes the link's caves once.
    /// </summary>
    public static async Task<bool> PlacesHeldAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        PipelineProject project, IReadOnlyCollection<Guid>? held, CancellationToken ct) =>
        await (await PipelineRowFloor.OfAsync(db, access, protection, ctx, project, ct)).OpensAsync(held, ct);

    /// <summary>
    /// Whether the caller places the cave <paramref name="caveId"/> named on a row's own list: exactly,
    /// as the floor asks — or, for an id that names no cave any more, only as a full administrator.
    /// </summary>
    /// <remarks>
    /// A cave purged for good leaves its id on the builds, releases and publications made over it,
    /// and the real cave and its protected position are still where they were. Passing such an id
    /// over would open what was made over it to everybody who places the others, so it is placed by
    /// nobody but a full administrator, who places every cave and is the one left to delete what was
    /// made over it. A cave in the bin is placed by nobody: the thing stays closed until it is restored.
    /// </remarks>
    public static async Task<bool> PlacesAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid caveId, CancellationToken ct) =>
        await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, caveId, ct) is not null
        || (ctx.IsFullAdmin && (await PipelineCaves.GoneAsync(db, [caveId], ct)).Count == 1);

    /// <summary>
    /// What the caller, who already sees <paramref name="project"/> and places <paramref name="cave"/>
    /// and every other cave it covers, may do with it: the link's actions asked once, Publish by the
    /// rules once, the cave's Write once per covered cave. A few decisions per link — right for the
    /// handful of links a cave has, and not to be used for a list across caves.
    /// </summary>
    public static async Task<PipelineProjectRights> RightsAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, PipelineProject project, Feature cave, CancellationToken ct)
    {
        var held = await access.EffectiveAsync(ctx, project, ct);
        var caveWrite = await CaveWritableAsync(access, ctx, cave, ct);
        var mayPublish = await MayPublishAsync(access, ctx, project, ct);
        var writesEveryCave = caveWrite;
        foreach (var caveId in await PipelineCaves.CoveredAsync(db, project, ct))
        {
            if (!writesEveryCave)
            {
                break;
            }

            if (caveId != cave.Id)
            {
                var other = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == caveId, ct);
                writesEveryCave = other is not null && await CaveWritableAsync(access, ctx, other, ct);
            }
        }

        bool Holds(PipelineRight right) =>
            (held & PipelineProjectRules.ActionFor(right)) != 0
            && (caveWrite || !PipelineProjectRules.NeedsCaveWrite(right));
        return new PipelineProjectRights(
            Holds(PipelineRight.Edit),
            Holds(PipelineRight.EditSource),
            Holds(PipelineRight.Operate),
            Holds(PipelineRight.Build),
            Holds(PipelineRight.Logs),
            Holds(PipelineRight.Manage),
            Holds(PipelineRight.Manage) && MayGive(ctx, project, held),
            Holds(PipelineRight.Unlink),
            mayPublish && caveWrite,
            mayPublish && writesEveryCave);
    }

    /// <summary>
    /// Whether the caller, who holds <paramref name="held"/> on the link, may make somebody its
    /// owner. Ownership gives every action on the link, so handing it over is a grant of all of
    /// them, and nobody grants more than they hold: the caller is the owner, a full administrator,
    /// or holds every action an owner holds. Managing the link's rules alone is not enough — a
    /// manager hands out rules up to what they hold, and makes nobody, themselves included, the
    /// owner.
    /// </summary>
    public static bool MayGive(AccessContext ctx, PipelineProject project, AccessAction held) =>
        project.OwnerUserId == ctx.UserId
        || ctx.IsFullAdmin
        || (held & PipelineProjectRules.OwnerActions) == PipelineProjectRules.OwnerActions;

    /// <summary>
    /// <see cref="MayGive"/> for a caller whose actions on the link are not yet read: one
    /// decision more, asked here so that no route asks the access service of a link itself.
    /// </summary>
    public static async Task<bool> MayGiveAsync(
        IAccessService access, AccessContext ctx, PipelineProject project, CancellationToken ct) =>
        MayGive(ctx, project, await access.EffectiveAsync(ctx, project, ct));

    /// <summary>
    /// Whether the caller, who already passed <see cref="CheckLinkAsync"/> for some right on the
    /// link, also holds <paramref name="right"/> on it — for a route whose one request may need a
    /// second right by what it changes. The link's own action only: the cave's Write is asked
    /// apart, by <see cref="CaveWritableAsync"/>.
    /// </summary>
    public static async Task<bool> HoldsAsync(
        IAccessService access, AccessContext ctx, PipelineProject project, PipelineRight right, CancellationToken ct) =>
        (await access.DecideAsync(ctx, PipelineProjectRules.ActionFor(right), project, ct)).Allowed;

    /// <summary>
    /// Whether the caller holds Publish on the link: given by a rule that carries Share on it, never
    /// by owning it or administering the installation. The caves' Write is asked apart, with the
    /// targets being published.
    /// </summary>
    public static Task<bool> MayPublishAsync(
        IAccessService access, AccessContext ctx, PipelineProject project, CancellationToken ct) =>
        PublisherFitness.MayPublishAsync(access, ctx, project, ct);

    /// <summary>Whether the caller holds Write on the cave — asked only of one who places it.</summary>
    public static Task<bool> CaveWritableAsync(IAccessService access, AccessContext ctx, Feature cave, CancellationToken ct) =>
        SurveyModelAccess.WritableAsync(access, ctx, cave, ct);

    /// <summary>
    /// The floor, then the link's own right, then the cave's Write where the right needs it, for
    /// a link already read. Answers the link's cave when the caller may, or the problem to answer
    /// instead — not found with <paramref name="notFoundCode"/>, or forbidden.
    /// </summary>
    public static async Task<(Feature? Cave, ProblemHttpResult? Problem)> CheckLinkAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        PipelineProject project, PipelineRight right, string notFoundCode, CancellationToken ct) =>
        await CheckCoveredAsync(
            db, access, protection, ctx, project, await PipelineCaves.CoveredAsync(db, project, ct), right, notFoundCode, ct);

    /// <summary>
    /// <see cref="CheckLinkAsync"/> over a list of caves already gathered — the link's own first,
    /// then every other cave it or the thing asked about covers.
    /// </summary>
    private static async Task<(Feature? Cave, ProblemHttpResult? Problem)> CheckCoveredAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        PipelineProject project, IReadOnlyList<Guid> covered, PipelineRight right, string notFoundCode, CancellationToken ct)
    {
        // Every cave covered is asked before anything about the link: one not placed and the
        // caller is told there is nothing there.
        Feature? cave = null;
        foreach (var caveId in covered)
        {
            var placed = await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, caveId, ct);
            if (placed is null)
            {
                if (cave is not null && await PlacesAsync(db, access, protection, ctx, caveId, ct))
                {
                    continue;
                }

                return (null, ApiProblems.NotFound(notFoundCode));
            }

            cave ??= placed;
        }

        if (cave is null || !(await access.DecideAsync(ctx, AccessAction.Read, project, ct)).Allowed)
        {
            return (null, ApiProblems.NotFound(notFoundCode));
        }

        if (right == PipelineRight.Publish)
        {
            if (!await MayPublishAsync(access, ctx, project, ct))
            {
                return (null, ApiProblems.Forbidden(PublishCodes.PublishRightRequired));
            }
        }
        else if (right != PipelineRight.See
            && !(await access.DecideAsync(ctx, PipelineProjectRules.ActionFor(right), project, ct)).Allowed)
        {
            return (null, ApiProblems.Forbidden());
        }

        if (PipelineProjectRules.NeedsCaveWrite(right) && !await CaveWritableAsync(access, ctx, cave, ct))
        {
            return (null, ApiProblems.Forbidden(CaveWriteRequiredCode));
        }

        return (cave, null);
    }
}
