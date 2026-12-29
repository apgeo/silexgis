// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Pipelines.Sharing;

namespace SilexGis.Infrastructure.Pipelines.Events;

/// <summary>
/// Whether anything an outside address could be told about a link touches a cave whose location
/// is protected.
/// </summary>
/// <remarks>
/// The caves judged are the link's own cave and every target's bound cave as they are now, taken
/// unfiltered, and for a repository this server hosts every cave another link holds it to — a commit
/// of that repository may be about any of them — together with the caves the caller names — those on the run's or the publication's
/// own row, so that a repository unbound from a protected cave after a build was planned still says
/// nothing about that build. The rule fails closed: a cave that is gone, binned or not a cave is not
/// publishable, so it counts as protected — "the cave is gone" is not "the cave may be named".
/// </remarks>
public static class PipelineEventCaves
{
    public static async Task<bool> CoversProtectedAsync(
        SilexGisDbContext db, FeatureProtection protection, PipelineProject project,
        IReadOnlyCollection<Guid>? extraCaves, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var judged = (await PipelineShareCaves.LinkedAsync(db, project, ct))
            .Concat(extraCaves ?? [])
            .Distinct()
            .ToList();
        var publishable = await FeaturePublication.PublishableCaveIdsAsync(db, protection, judged, ct);
        return judged.Any(c => !publishable.Contains(c));
    }
}
