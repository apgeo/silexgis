// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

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

/// <summary>
/// Who may do what with a cave's linked repositories, their builds and their logs: the one place
/// the slice decides it.
/// </summary>
/// <remarks>
/// <para>
/// A project carries no rights of its own; its cave decides, as for the cave's survey models.
/// Seeing a project, its builds and why they failed needs what placing the cave exactly needs,
/// because a build's settings and steps describe a Therion project, which holds fixed points. A
/// caller who sees the cave only with its location hidden is told there is no such project, run
/// or cave, exactly as if it did not exist.
/// </para>
/// <para>
/// Changing a project — linking, editing, unlinking, building, stopping or running a build again —
/// and reading a step's log need Write on the cave as well. A step's log holds the tool's own
/// output, which can name stations, fixed points and the repository's file names, so it is kept
/// to those who may change the cave; one who sees the cave and may not change it is forbidden.
/// </para>
/// </remarks>
internal static class PipelineAccess
{
    public const string ProjectNotFoundCode = "pipeline_project.not_found";
    public const string RunNotFoundCode = "pipeline_run.not_found";
    public const string CaveNotFoundCode = "cave.not_found";

    /// <summary>The cave when the caller may place it exactly; else not found.</summary>
    public static async Task<Found<Feature>> SeeCaveAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid caveId, CancellationToken ct)
    {
        var cave = await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, caveId, ct);
        return cave is null ? Found<Feature>.Answer(ApiProblems.NotFound(CaveNotFoundCode)) : new Found<Feature>(cave, cave, null);
    }

    /// <summary>The cave when the caller may also change it; else not found, or forbidden.</summary>
    public static async Task<Found<Feature>> ChangeCaveAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid caveId, CancellationToken ct)
    {
        var found = await SeeCaveAsync(db, access, protection, ctx, caveId, ct);
        return found.Problem is null && !await MayChangeAsync(access, ctx, found.Cave!, ct)
            ? Found<Feature>.Answer(ApiProblems.Forbidden())
            : found;
    }

    /// <summary>The project, untracked, when the caller may see it; else not found.</summary>
    public static Task<Found<PipelineProject>> SeeProjectAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid projectId, CancellationToken ct) =>
        ProjectAsync(db, access, protection, ctx, projectId, change: false, ct);

    /// <summary>The project, tracked, when the caller may change it; else not found, or forbidden.</summary>
    public static Task<Found<PipelineProject>> ChangeProjectAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid projectId, CancellationToken ct) =>
        ProjectAsync(db, access, protection, ctx, projectId, change: true, ct);

    /// <summary>The run, untracked, when the caller may see its project; else not found.</summary>
    public static Task<Found<PipelineRun>> SeeRunAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid runId, CancellationToken ct) =>
        RunAsync(db, access, protection, ctx, runId, change: false, ct);

    /// <summary>
    /// The run, tracked, when the caller may change its project — stop it, run it again, read its
    /// logs; else not found, or forbidden.
    /// </summary>
    public static Task<Found<PipelineRun>> ChangeRunAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid runId, CancellationToken ct) =>
        RunAsync(db, access, protection, ctx, runId, change: true, ct);

    /// <summary>
    /// The cave of a run the caller may change, read without the run itself; else not found, or
    /// forbidden. For a route asked every few seconds that needs only the right, not the run: a
    /// step's log is polled while the step runs, and loading and tracking the whole run with its
    /// plan on every look is a cost the answer never uses.
    /// </summary>
    public static async Task<Found<Feature>> ChangeRunCaveAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid runId, CancellationToken ct)
    {
        var caveId = await db.PipelineRuns.AsNoTracking()
            .Where(r => r.Id == runId)
            .Join(db.PipelineProjects, r => r.PipelineProjectId, p => p.Id, (_, p) => (Guid?)p.CaveFeatureId)
            .FirstOrDefaultAsync(ct);
        var cave = caveId is { } id ? await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, id, ct) : null;
        if (cave is null)
        {
            return Found<Feature>.Answer(ApiProblems.NotFound(RunNotFoundCode));
        }

        return !await MayChangeAsync(access, ctx, cave, ct)
            ? Found<Feature>.Answer(ApiProblems.Forbidden())
            : new Found<Feature>(cave, cave, null);
    }

    /// <summary>Whether the caller, who already sees <paramref name="cave"/>, may also change its repositories.</summary>
    public static Task<bool> MayChangeAsync(IAccessService access, AccessContext ctx, Feature cave, CancellationToken ct) =>
        SurveyModelAccess.WritableAsync(access, ctx, cave, ct);

    private static async Task<Found<PipelineProject>> ProjectAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid projectId, bool change, CancellationToken ct)
    {
        var projects = change ? db.PipelineProjects : db.PipelineProjects.AsNoTracking();
        var project = await projects.FirstOrDefaultAsync(p => p.Id == projectId, ct);
        var cave = project is null ? null : await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, project.CaveFeatureId, ct);
        if (project is null || cave is null)
        {
            return Found<PipelineProject>.Answer(ApiProblems.NotFound(ProjectNotFoundCode));
        }

        return change && !await MayChangeAsync(access, ctx, cave, ct)
            ? Found<PipelineProject>.Answer(ApiProblems.Forbidden())
            : new Found<PipelineProject>(project, cave, null);
    }

    private static async Task<Found<PipelineRun>> RunAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid runId, bool change, CancellationToken ct)
    {
        var runs = change ? db.PipelineRuns : db.PipelineRuns.AsNoTracking();
        var run = await runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        var caveId = run is null
            ? (Guid?)null
            : await db.PipelineProjects.AsNoTracking().Where(p => p.Id == run.PipelineProjectId).Select(p => (Guid?)p.CaveFeatureId).FirstOrDefaultAsync(ct);
        var cave = caveId is { } id ? await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, id, ct) : null;
        if (run is null || cave is null)
        {
            return Found<PipelineRun>.Answer(ApiProblems.NotFound(RunNotFoundCode));
        }

        return change && !await MayChangeAsync(access, ctx, cave, ct)
            ? Found<PipelineRun>.Answer(ApiProblems.Forbidden())
            : new Found<PipelineRun>(run, cave, null);
    }
}
