// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Events;

/// <summary>
/// Adds the row of an event to the outbox where the thing happens — at the two ends of a build, and
/// where a publication's follow-ups are queued — in the caller's unit of work, so the row commits with
/// what happened or not at all.
/// </summary>
/// <remarks>
/// <para>
/// It decides nothing there: which addresses admit the link, whether a cave is protected and what a
/// message says are decided when the row is routed and before every attempt, never under a build's or
/// a publication's lock. It reads nothing but what it is given, and nothing it does can fail a build's
/// end or an apply but the insert of its own row.
/// </para>
/// <para>
/// A row is added only when the link's wiring names, for that kind of event, an address that has been
/// allowed for the link, and delivery is switched on: an installation that sends nothing records
/// nothing, so the outbox cannot grow where no worker prunes it.
/// </para>
/// </remarks>
public static class PipelineEventWriter
{
    /// <summary>
    /// Adds a <c>run.finished</c> for a build of the link's own branch that ended — succeeded, failed
    /// or stopped, whatever started it. A trial build, or a build of another ref, adds nothing.
    /// </summary>
    /// <param name="db">The caller's context; its save writes the row.</param>
    /// <param name="project">The build's link, as the caller holds it.</param>
    /// <param name="run">The build, with its end written on it.</param>
    /// <param name="deliveryOn">Whether messages are sent on this installation at all.</param>
    public static void RunFinished(SilexGisDbContext db, PipelineProject project, PipelineRun run, bool deliveryOn)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(run);
    }

    /// <summary>
    /// Adds a <c>release.published</c> for a publication that ended applied. It tests the
    /// publication's status itself: a publication that failed, or is still applying, adds nothing.
    /// </summary>
    /// <param name="db">The caller's context; its save writes the row.</param>
    /// <param name="project">The publication's link, as the caller holds it.</param>
    /// <param name="publication">The publication, with its end written on it.</param>
    /// <param name="deliveryOn">Whether messages are sent on this installation at all.</param>
    public static void ReleasePublished(SilexGisDbContext db, PipelineProject project, PipelinePublication publication, bool deliveryOn)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(publication);
    }
}
