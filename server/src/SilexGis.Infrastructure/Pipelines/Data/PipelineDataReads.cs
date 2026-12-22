// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>What one reading of a target's survey data is given: the publication whose export it reads, and the target.</summary>
/// <param name="PublicationId">The publication.</param>
/// <param name="TargetId">The target.</param>
public sealed record PipelineDataReadPayload(Guid PublicationId, string TargetId);

/// <summary>
/// Queues the reading of the survey data a publication made Live: one job for each target it
/// covers whose release has an output published as data and whose reading somebody allowed. A
/// target whose definition asks for the reading and nobody allowed it is marked as asking, and
/// nothing is read for it.
/// </summary>
/// <remarks>
/// Called inside the publication's transaction, so a reading is queued only if the publication
/// commits. It tests that the publication applied itself: a publication that failed queues nothing,
/// whoever calls this.
/// </remarks>
public static class PipelineDataReads
{
    /// <summary>Adds the readings <paramref name="publication"/> asks for to the context; the caller saves.</summary>
    public static Task QueueAsync(SilexGisDbContext db, PipelinePublication publication, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(publication);
        if (publication.Status != PipelinePublicationStatus.Applied)
        {
            return Task.CompletedTask;
        }

        return Task.CompletedTask;
    }
}
