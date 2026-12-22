// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Events;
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
/// a publication's lock. It reads nothing but what it is given and the releases those name, by their
/// keys, and nothing it does can fail a build's end or an apply but the insert of its own row.
/// </para>
/// <para>
/// A row is added only when the link's wiring names, for that kind of event, an address that has been
/// allowed for the link, and delivery is switched on: an installation that sends nothing records
/// nothing, so the outbox cannot grow where no worker prunes it.
/// </para>
/// <para>
/// The row keeps ids, numbers, statuses and codes. The link's name is read when a message is
/// rendered, and no cave and no person is kept at all.
/// </para>
/// </remarks>
public static class PipelineEventWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Adds a <c>run.finished</c> for a build of the link's own branch that ended — succeeded, failed
    /// or stopped, whatever started it. A trial build, or a build of another ref, adds nothing.
    /// </summary>
    /// <param name="db">The caller's context; its save writes the row.</param>
    /// <param name="project">The build's link, as the caller holds it.</param>
    /// <param name="run">The build, with its end written on it.</param>
    /// <param name="deliveryOn">Whether messages are sent on this installation at all.</param>
    /// <param name="ct">Cancels the read of the release the build named.</param>
    public static async Task RunFinishedAsync(
        SilexGisDbContext db, PipelineProject project, PipelineRun run, bool deliveryOn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(run);
        if (!deliveryOn
            || run.TrialScale is not null
            || !string.Equals(run.Ref, GitRemote.RefOf(project.Branch), StringComparison.Ordinal)
            || StatusWord(run.Status) is not { } status
            || !LinkEventWiring.Read(project.EventEndpoints).Tells(PipelineEventTypes.RunFinished))
        {
            return;
        }

        var release = run.ReleaseId is { } releaseId ? await db.PipelineReleases.FindAsync([releaseId], ct) : null;
        var finishedAt = run.FinishedAt ?? DateTimeOffset.UtcNow;
        var facts = new RunFinishedFacts(
            run.Id,
            status,
            TriggerWord(run.Trigger),
            run.Ref,
            run.CommitSha,
            run.StartedAt,
            finishedAt,
            run.ErrorCode,
            release?.Number,
            release is not null && release.RunId != run.Id);
        db.PipelineEvents.Add(new PipelineEvent
        {
            PipelineProjectId = project.Id,
            Type = PipelineEventTypes.RunFinished,
            Facts = JsonSerializer.Serialize(facts, Json),
            CreatedAt = finishedAt,
        });
    }

    /// <summary>
    /// Adds a <c>release.published</c> for a publication that ended applied, one that changed nothing
    /// too. It tests the publication's status itself: a publication that failed, or is still
    /// applying, adds nothing.
    /// </summary>
    /// <param name="db">The caller's context; its save writes the row.</param>
    /// <param name="project">The publication's link, as the caller holds it.</param>
    /// <param name="publication">The publication, with its end written on it.</param>
    /// <param name="deliveryOn">Whether messages are sent on this installation at all.</param>
    /// <param name="ct">Cancels the read of the releases the publication names.</param>
    public static async Task ReleasePublishedAsync(
        SilexGisDbContext db, PipelineProject project, PipelinePublication publication, bool deliveryOn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(publication);
        if (!deliveryOn
            || publication.Status != PipelinePublicationStatus.Applied
            || !LinkEventWiring.Read(project.EventEndpoints).Tells(PipelineEventTypes.ReleasePublished)
            || await db.PipelineReleases.FindAsync([publication.PipelineReleaseId], ct) is not { } release)
        {
            return;
        }

        var previous = publication.PreviousReleaseId is { } previousId ? await db.PipelineReleases.FindAsync([previousId], ct) : null;
        var publishedAt = publication.FinishedAt ?? DateTimeOffset.UtcNow;
        var facts = new ReleasePublishedFacts(
            publication.Id,
            publication.Number,
            publication.Kind == PipelinePublicationKind.Rollback ? "rollback" : "publish",
            publication.Mode == PipelinePublicationMode.Automatic ? "automatic" : "manual",
            release.Number,
            previous?.Number,
            release.SourceRef,
            release.CommitSha,
            [.. publication.Targets],
            publishedAt);
        db.PipelineEvents.Add(new PipelineEvent
        {
            PipelineProjectId = project.Id,
            Type = PipelineEventTypes.ReleasePublished,
            Facts = JsonSerializer.Serialize(facts, Json),
            CreatedAt = publishedAt,
        });
    }

    /// <summary>
    /// Adds a check for one outside address, routed at once: the event, which names the address and
    /// no link, and its one delivery, due now. Answers the delivery's id.
    /// </summary>
    /// <param name="db">The caller's context; its save writes both rows.</param>
    /// <param name="endpoint">The address to check.</param>
    /// <param name="now">The application's clock.</param>
    public static Guid Ping(SilexGisDbContext db, PipelineWebhookEndpoint endpoint, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(endpoint);
        var check = new PipelineEvent
        {
            Type = PipelineEventTypes.Ping,
            EndpointId = endpoint.Id,
            Facts = "{}",
            CreatedAt = now,
            RoutedAt = now,
        };
        var delivery = new PipelineWebhookDelivery
        {
            PipelineEventId = check.Id,
            PipelineWebhookEndpointId = endpoint.Id,
            NotBefore = now,
            CreatedAt = now,
        };
        db.PipelineEvents.Add(check);
        db.PipelineWebhookDeliveries.Add(delivery);
        return delivery.Id;
    }

    /// <summary>The word a message uses for how a build ended; null for a state that is not an end.</summary>
    private static string? StatusWord(PipelineStatus status) =>
        status switch
        {
            PipelineStatus.Succeeded => "succeeded",
            PipelineStatus.Failed => "failed",
            PipelineStatus.Cancelled => "cancelled",
            _ => null,
        };

    private static string TriggerWord(PipelineTrigger trigger) =>
        trigger switch
        {
            PipelineTrigger.Poll => "poll",
            PipelineTrigger.Retry => "retry",
            _ => "manual",
        };
}
