// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>Whether an account may join a survey to a linked repository's project now, and if not, the first reason why not.</summary>
public enum PipelineJoinVerdict
{
    /// <summary>It may.</summary>
    Allowed,

    /// <summary>It is to be told there is no such repository: it does not see it, or does not place every cave it covers.</summary>
    ProjectHidden,

    /// <summary>It is to be told there is no such survey: it does not see the survey's cave exactly.</summary>
    UploadHidden,

    /// <summary>It sees both, and may not change the repository's settings or not build it.</summary>
    Forbidden,

    /// <summary>It may do both, and the survey's cave is not one the repository is linked to.</summary>
    CaveNotLinked,
}

/// <summary>A join with the repository's link and the upload it joins.</summary>
public sealed record OwnJoin(PipelineJoin Join, PipelineProject Project, SurveyUpload Upload);

/// <summary>
/// Who may join a survey to the project of a linked repository: the one definition, asked by every
/// request about a join, by the jobs that read and check for it, and before its trial is started.
/// </summary>
/// <remarks>
/// <para>
/// In order. The account places exactly every cave the link covers, and sees the link: else there is
/// no such repository. It sees the survey's cave and its exact place: else there is no such survey.
/// It may edit the link and build it — building carries the right to read what quotes the repository,
/// which the list of stations and the changed files do. Last, the survey's cave is one the link
/// covers; asked after the rest, that answer tells nothing of a cave the account cannot see.
/// </para>
/// <para>
/// The survey's cave has to be linked because the trial build is seen by whoever sees the
/// repository's builds. Those people place every cave the link covers and no others: without this
/// rule a join would carry a survey to people its cave does not admit.
/// </para>
/// </remarks>
public sealed class PipelineJoinRights(SilexGisDbContext db, IAccessService access, FeatureProtection protection, TimeProvider clock)
{
    /// <summary>What <paramref name="accountId"/> may do now, with no request behind the question; a closed account may nothing.</summary>
    public async Task<PipelineJoinVerdict> CheckAsync(Guid accountId, PipelineProject project, SurveyUpload upload, CancellationToken ct)
    {
        if (!await AccountStanding.IsOpenAsync(db, accountId, clock.GetUtcNow(), ct))
        {
            return PipelineJoinVerdict.ProjectHidden;
        }

        return await CheckAsync(await AccessContextResolver.ResolveAsync(db, accountId, ct), project, upload, ct);
    }

    /// <summary>What the account of <paramref name="ctx"/> may do with the repository alone: allowed, hidden or forbidden.</summary>
    public async Task<PipelineJoinVerdict> CheckAsync(AccessContext ctx, PipelineProject project, CancellationToken ct) =>
        (await CheckLinkAsync(ctx, project, ct)).Verdict;

    /// <summary>What the account of <paramref name="ctx"/> may do now.</summary>
    public async Task<PipelineJoinVerdict> CheckAsync(AccessContext ctx, PipelineProject project, SurveyUpload upload, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(upload);
        var (verdict, covered) = await CheckLinkAsync(ctx, project, ct);
        if (verdict == PipelineJoinVerdict.ProjectHidden)
        {
            return verdict;
        }

        // Every cave the link covers was just found to be placed; another one still has to be asked.
        var linked = covered.Contains(upload.CaveFeatureId);
        return !linked && !await PlacesAsync(ctx, upload.CaveFeatureId, ct) ? PipelineJoinVerdict.UploadHidden
            : verdict != PipelineJoinVerdict.Allowed || linked ? verdict
            : PipelineJoinVerdict.CaveNotLinked;
    }

    private async Task<(PipelineJoinVerdict Verdict, IReadOnlyList<Guid> Covered)> CheckLinkAsync(AccessContext ctx, PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(project);
        var covered = await PipelineCaves.CoveredAsync(db, project, ct);
        foreach (var caveId in covered)
        {
            if (!await PlacesAsync(ctx, caveId, ct))
            {
                return (PipelineJoinVerdict.ProjectHidden, covered);
            }
        }

        return !await HoldsAsync(ctx, project, PipelineRight.See, ct) ? (PipelineJoinVerdict.ProjectHidden, covered)
            : await HoldsAsync(ctx, project, PipelineRight.Edit, ct) && await HoldsAsync(ctx, project, PipelineRight.Build, ct)
                ? (PipelineJoinVerdict.Allowed, covered)
                : (PipelineJoinVerdict.Forbidden, covered);
    }

    /// <summary>
    /// The join <paramref name="joinId"/> when it is the account's own, its time is not over, and the
    /// account may still join the two; null otherwise. A right taken away since closes it, with the
    /// answer an id that never existed gets.
    /// </summary>
    public async Task<OwnJoin?> OwnAsync(AccessContext ctx, Guid joinId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var now = clock.GetUtcNow();
        var found = await (
            from j in db.PipelineJoins.AsNoTracking()
            join p in db.PipelineProjects.AsNoTracking() on j.PipelineProjectId equals p.Id
            join u in db.SurveyUploads.AsNoTracking() on j.SurveyUploadId equals u.Id
            where j.Id == joinId && j.RequestedBy == ctx.UserId && j.ExpiresAt > now
            select new { Join = j, Project = p, Upload = u }).FirstOrDefaultAsync(ct);
        return found is not null && await CheckAsync(ctx, found.Project, found.Upload, ct) == PipelineJoinVerdict.Allowed
            ? new OwnJoin(found.Join, found.Project, found.Upload)
            : null;
    }

    /// <summary>Whether the join is there and whoever asked for it may still make it, with no request behind the question.</summary>
    public async Task<bool> StillAllowedAsync(Guid joinId, CancellationToken ct)
    {
        var found = await (
            from j in db.PipelineJoins.AsNoTracking()
            join p in db.PipelineProjects.AsNoTracking() on j.PipelineProjectId equals p.Id
            join u in db.SurveyUploads.AsNoTracking() on j.SurveyUploadId equals u.Id
            where j.Id == joinId
            select new { j.RequestedBy, Project = p, Upload = u }).FirstOrDefaultAsync(ct);
        return found is not null
            && await CheckAsync(found.RequestedBy, found.Project, found.Upload, ct) == PipelineJoinVerdict.Allowed;
    }

    /// <summary>The linked repositories that cover the cave, as far as their links and bindings say; each still has to be asked of.</summary>
    public Task<List<PipelineProject>> CoveringAsync(Guid caveId, CancellationToken ct) =>
        db.PipelineProjects.AsNoTracking()
            .Where(p => p.CaveFeatureId == caveId
                || db.PipelineProjectTargets.Any(t => t.PipelineProjectId == p.Id && t.CaveFeatureId == caveId)
                || (p.HostedRepository != null
                    && db.GitHostedRepositoryCaves.Any(c => c.RepositoryName == p.HostedRepository && c.CaveFeatureId == caveId)))
            .OrderBy(p => p.Name)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

    /// <summary>
    /// The uploads whose survey a join can start from: those that hold a Therion survey, kept whole.
    /// </summary>
    public static IQueryable<SurveyUpload> WithTherionSource(SilexGisDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.SurveyUploads.Where(u => db.SurveyUploadFiles.Any(
            f => f.SurveyUploadId == u.Id && f.Role == SurveyUploadFileRole.TherionSource && f.Status == SurveyUploadFileStatus.Stored));
    }

    /// <summary>Whether the exact place of the cave is protected now, by itself or by something it lies in.</summary>
    public async Task<bool> IsProtectedAsync(Guid caveId, CancellationToken ct) =>
        !(await protection.UnprotectedByAncestryIdsAsync([caveId], ct)).Contains(caveId);

    /// <summary>
    /// Whether the account sees the surveys of the cave: read on it, and its exact place. A cave in
    /// the bin is placed by nobody.
    /// </summary>
    public async Task<bool> PlacesAsync(AccessContext ctx, Guid caveId, CancellationToken ct)
    {
        var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == caveId && f.Kind == FeatureKind.Cave, ct);
        return cave is not null && await SurveyModelVisibility.VisibleAsync(access, protection, ctx, cave, ct);
    }

    /// <summary>
    /// Whether the account may open the upload's page: it sees the cave's surveys, or it sent this one
    /// and may still read the cave. The second opens no join; it only makes the upload one that is there.
    /// </summary>
    public async Task<bool> OpensAsync(AccessContext ctx, SurveyUpload upload, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(upload);
        var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == upload.CaveFeatureId && f.Kind == FeatureKind.Cave, ct);
        return cave is not null
            && (await SurveyModelVisibility.VisibleAsync(access, protection, ctx, cave, ct)
                || await SurveyModelVisibility.SentAsync(access, ctx, upload, cave, ct));
    }

    private async Task<bool> HoldsAsync(AccessContext ctx, PipelineProject project, PipelineRight right, CancellationToken ct) =>
        (await access.DecideAsync(ctx, PipelineProjectRules.ActionFor(right), project, ct)).Allowed;
}
