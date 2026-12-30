// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Releases;

/// <summary>
/// The scans a linked repository's surveys are measured against: which are named, and which of the
/// names mean a scan here.
/// </summary>
/// <remarks>
/// Whoever may push to the repository writes names. A name counts only when it is a survey of a cave
/// the link covers now; for anything else — another cave's scan, a deleted one, an id nobody ever
/// had — the answer is that there is none, and nothing says which of those it was.
/// </remarks>
public static class ProjectScans
{
    /// <summary>The most scans one link names, its file's and its people's apart.</summary>
    public const int MaxLinked = PipelineScan.MaxScans;

    /// <summary>
    /// Writes the scans a definition names over those the last one named. What people named on the
    /// page is left alone. Runs in the caller's transaction, and the caller saves.
    /// </summary>
    /// <remarks>
    /// Under the link's lock, taken only when there is something to write: two builds of one link
    /// planned at once would otherwise both add the same name, and the second would fail for it.
    /// </remarks>
    public static async Task PlannedAsync(
        SilexGisDbContext db, PipelineProject project, IReadOnlyList<PipelineScan> scans, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(scans);
        if (scans.Count == 0 && !await db.PipelineProjectScans.AnyAsync(s => s.PipelineProjectId == project.Id && s.FromFile, ct))
        {
            return;
        }

        await PipelineStoreSql.LockProjectAsync(db, project.Id, ct);
        var standing = await db.PipelineProjectScans.Where(s => s.PipelineProjectId == project.Id && s.FromFile).ToListAsync(ct);
        foreach (var gone in standing.Where(s => scans.All(n => n.Id != s.Name)))
        {
            db.PipelineProjectScans.Remove(gone);
        }

        foreach (var scan in scans)
        {
            var row = standing.FirstOrDefault(s => s.Name == scan.Id);
            if (row is null)
            {
                db.PipelineProjectScans.Add(new PipelineProjectScan
                {
                    PipelineProjectId = project.Id,
                    Name = scan.Id,
                    CaveSurveyId = scan.Scan,
                    TargetId = scan.Target,
                    WarnOver = scan.WarnOver,
                    FromFile = true,
                });
                continue;
            }

            (row.CaveSurveyId, row.TargetId, row.WarnOver) = (scan.Scan, scan.Target, scan.WarnOver);
        }
    }

    /// <summary>
    /// The scans the link names, the definition's first and then those people added, each group by
    /// name. A scan a person named for a target the definition names it for too is left out: what the
    /// file says of it counts.
    /// </summary>
    public static async Task<IReadOnlyList<PipelineProjectScan>> NamedAsync(SilexGisDbContext db, Guid projectId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await db.PipelineProjectScans.AsNoTracking().Where(s => s.PipelineProjectId == projectId).ToListAsync(ct);
        var filed = rows.Where(s => s.FromFile).Select(s => (s.CaveSurveyId, s.TargetId)).ToHashSet();
        return
        [
            .. rows
                .Where(s => s.FromFile || !filed.Contains((s.CaveSurveyId, s.TargetId)))
                .OrderByDescending(s => s.FromFile)
                .ThenBy(s => s.Name, StringComparer.Ordinal)
                .ThenBy(s => s.Id),
        ];
    }

    /// <summary>
    /// Of <paramref name="surveyIds"/>, those that are scans of a cave in <paramref name="covered"/>,
    /// each with its newest version that has been tiled. An id left out is not a scan here.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, SurveyModel>> NewestAsync(
        SilexGisDbContext db, IReadOnlyCollection<Guid> covered, IReadOnlyCollection<Guid> surveyIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(covered);
        ArgumentNullException.ThrowIfNull(surveyIds);
        if (surveyIds.Count == 0)
        {
            return new Dictionary<Guid, SurveyModel>();
        }

        return await FinishedAsync(
            db.SurveyModels.AsNoTracking().Where(m => m.CaveSurveyId != null && surveyIds.Contains(m.CaveSurveyId.Value)), covered, ct);
    }

    /// <summary>Every scan of a cave in <paramref name="covered"/>, by its survey, with its newest version that has been tiled.</summary>
    public static Task<IReadOnlyDictionary<Guid, SurveyModel>> OfCavesAsync(
        SilexGisDbContext db, IReadOnlyCollection<Guid> covered, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(covered);
        return FinishedAsync(db.SurveyModels.AsNoTracking().Where(m => m.CaveSurveyId != null), covered, ct);
    }

    private static async Task<IReadOnlyDictionary<Guid, SurveyModel>> FinishedAsync(
        IQueryable<SurveyModel> models, IReadOnlyCollection<Guid> covered, CancellationToken ct)
    {
        var formats = SurveyModelKinds.FormatsOf(SurveyModelKind.PointCloud).ToList();
        var versions = await models
            .Where(m => covered.Contains(m.CaveFeatureId) && formats.Contains(m.Format) && m.Status == SurveyModelStatus.Ready)
            .OrderByDescending(m => m.CreatedAt)
            .ThenByDescending(m => m.Id)
            .ToListAsync(ct);
        return versions
            .Where(m => PointCloudFacts.FromJson(m.PointCloud) is { } facts && ScanPlacement.TilesZeroPoint(facts) is not null)
            .GroupBy(m => m.CaveSurveyId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
    }
}
