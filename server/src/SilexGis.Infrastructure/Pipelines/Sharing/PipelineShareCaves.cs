// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Releases;

namespace SilexGis.Infrastructure.Pipelines.Sharing;

/// <summary>
/// Which caves a public share answers for: the ones the repository is linked to now, and the ones the
/// files it gives out were made over — which may be a cave the repository was unbound from since.
/// </summary>
public static class PipelineShareCaves
{
    /// <summary>
    /// The caves the link is linked to now, as written, its own first: every bound cave, and for a
    /// repository this server hosts every cave another link holds that repository to. The files are
    /// made from the whole repository, so a cave that joined it through another link may be drawn in
    /// them as well as one bound here.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> LinkedAsync(SilexGisDbContext db, PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(project);
        var bound = await PipelineCaves.UnfilteredAsync(db, project, ct);
        return project.HostedRepository is { } name
            ? [.. bound.Union(await HostedRepositoryCaves.OfAsync(db, name, ct))]
            : bound;
    }

    /// <summary>
    /// The caves each publication's files were made over, by the publication's number: the ones on its
    /// own row and on its release's, written when each was made and never changed by an unbinding.
    /// </summary>
    public static async Task<IReadOnlyDictionary<int, IReadOnlyList<Guid>>> HeldAsync(
        SilexGisDbContext db, Guid projectId, IReadOnlyCollection<int> publications, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(publications);
        if (publications.Count == 0)
        {
            return new Dictionary<int, IReadOnlyList<Guid>>();
        }

        var rows = await (
                from p in db.PipelinePublications.AsNoTracking()
                join r in db.PipelineReleases.AsNoTracking() on p.PipelineReleaseId equals r.Id
                where p.PipelineProjectId == projectId && p.Stage == PipelineStageNames.Live && publications.Contains(p.Number)
                select new { p.Number, Published = p.CoveredCaves, Released = r.CoveredCaves })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Number, r => (IReadOnlyList<Guid>)[.. r.Published.Union(r.Released)]);
    }
}
