// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Events;

/// <summary>
/// One unit of the outbox's work at a time: routing the events written since the last pass to the
/// addresses allowed for them, sending the one delivery due next, and pruning what is finished.
/// </summary>
/// <remarks>
/// <para>
/// <b>Routing</b> makes a delivery for each address the link's wiring names for the event's kind,
/// as it is now and allowed, that exists to the link (there, active, taking the type, admitting the
/// link by scope). One that does not exist gets no row. A paused one gets a row withheld at once as
/// paused, so that after a resume an administrator can see what was not told; one that would be told
/// about a protected cave gets a row withheld as such.
/// </para>
/// <para>
/// <b>Delivering</b> judges the delivery again with the facts as they are then — a cave protected
/// since routing withholds it, its message cleared — counts the attempt before it is made, renders
/// the message once and sends that byte for byte at every attempt. A pause does not withhold a
/// delivery already waiting: it keeps its turn on the ladder.
/// </para>
/// <para>
/// <b>The caves judged</b> are the link's own and every target's bound cave as they are now, taken
/// unfiltered, with those on the build's or the publication's own row; an id that names no live cave,
/// or a row that is gone, counts as protected. Failing closed is the rule: "cannot tell" is not
/// "may be told".
/// </para>
/// </remarks>
public sealed class PipelineEventDeliveryService(
    SilexGisDbContext db,
    FeatureProtection protection,
    IWebhookSecretProtector secrets,
    WebhookSender sender,
    IOptions<PipelineOptions> options,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<PipelineEventDeliveryService> logger)
{
    /// <summary>Events routed in one claim.</summary>
    public const int RouteBatch = 50;

    /// <summary>Deliveries sent in one pass at most.</summary>
    public const int DeliveriesPerPass = 25;

    /// <summary>What a delivery's lease adds to the time-out, for the saving of its outcome.</summary>
    private static readonly TimeSpan LeaseMargin = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Routes one claim of events; answers how many were claimed.</summary>
    public async Task<int> RouteAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var ids = await PipelineEventSql.ClaimUnroutedAsync(db, now, RouteBatch, ct);
        foreach (var id in ids)
        {
            await RouteOneAsync(id, now, ct);
        }

        return ids.Count;
    }

    private async Task RouteOneAsync(Guid eventId, DateTimeOffset now, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var e = await db.PipelineEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == eventId, ct);
        if (e?.PipelineProjectId is not { } projectId
            || await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId, ct) is not { } link)
        {
            return;
        }

        var keys = LinkEventWiring.Read(link.EventEndpoints).AllowedFor(e.Type).ToList();
        if (keys.Count == 0)
        {
            return;
        }

        var endpoints = await db.PipelineWebhookEndpoints.AsNoTracking()
            .Where(x => keys.Contains(x.Key))
            .ToListAsync(ct);
        bool? covers = null;
        foreach (var endpoint in endpoints.Where(x => WebhookEndpointRules.Exists(x, link, e.Type)))
        {
            var delivery = new PipelineWebhookDelivery
            {
                PipelineEventId = e.Id,
                PipelineWebhookEndpointId = endpoint.Id,
                NotBefore = now,
                CreatedAt = now,
            };
            if (endpoint.PausedCode is not null)
            {
                End(delivery, PipelineWebhookDeliveryStatus.Withheld, DataOutCodes.Webhook.Paused, now);
            }
            else if (!WebhookEndpointRules.ProtectionAdmits(endpoint, covers ??= await CoversProtectedAsync(e, link, ct)))
            {
                End(delivery, PipelineWebhookDeliveryStatus.Withheld, DataOutCodes.Webhook.CaveProtected, now);
            }

            db.PipelineWebhookDeliveries.Add(delivery);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Claims, judges and sends the one delivery due next, and saves its outcome; answers false when
    /// none was due.
    /// </summary>
    public async Task<bool> DeliverOneAsync(CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var settings = options.Value;
        var timeout = TimeSpan.FromSeconds(settings.EffectiveWebhookTimeoutSeconds);
        var now = clock.GetUtcNow();
        if (await PipelineEventSql.ClaimDueAsync(db, now, timeout + LeaseMargin, ct) is not { } id)
        {
            return false;
        }

        var delivery = await db.PipelineWebhookDeliveries.FirstAsync(x => x.Id == id, ct);
        var e = await db.PipelineEvents.AsNoTracking().FirstAsync(x => x.Id == delivery.PipelineEventId, ct);
        var endpoint = await db.PipelineWebhookEndpoints.AsNoTracking().FirstAsync(x => x.Id == delivery.PipelineWebhookEndpointId, ct);
        var link = e.PipelineProjectId is { } projectId
            ? await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId, ct)
            : null;

        // Judged again, with the facts as they are now: what was allowed at routing may not be now.
        if (await WithheldNowAsync(e, endpoint, link, ct) is { } withheld)
        {
            End(delivery, PipelineWebhookDeliveryStatus.Withheld, withheld, now);
            await db.SaveChangesAsync(ct);
            Log(delivery, endpoint, withheld);
            return true;
        }

        delivery.Attempts++;
        delivery.Body ??= await RenderAsync(e, link, ct);
        await db.SaveChangesAsync(ct);

        if (WebhookAddress.Parse(endpoint.Url, settings.WebhookAllowInternalAddresses) is null)
        {
            await GiveUpAsync(delivery, endpoint, DataOutCodes.Webhook.AddressInvalid, null, ct);
            return true;
        }

        if (secrets.Unprotect(endpoint.ProtectedSecret) is not { } secret)
        {
            await GiveUpAsync(delivery, endpoint, DataOutCodes.Webhook.SecretUnreadable, DataOutCodes.Webhook.SecretUnreadable, ct);
            return true;
        }

        var sentAt = clock.GetUtcNow();
        var previous = WebhookSignature.PreviousStillSigns(endpoint.ProtectedPreviousSecret, endpoint.PreviousSecretUntil, sentAt)
            ? secrets.Unprotect(endpoint.ProtectedPreviousSecret!)
            : null;
        var signature = WebhookSignature.Value(delivery.Body, sentAt, secret, previous, endpoint.PreviousSecretUntil);
        var result = await sender.SendAsync(
            new WebhookRequest(endpoint.Url, delivery.Body, e.Type, e.Id, delivery.Id, signature), timeout, ct);
        var outcome = WebhookRetry.Judge(result.Status, result.Failure, delivery.Attempts);
        delivery.ResponseStatus = result.Status is { } status ? (short)status : null;
        var after = clock.GetUtcNow();
        switch (outcome.End)
        {
            case WebhookAttemptEnd.Delivered:
                End(delivery, PipelineWebhookDeliveryStatus.Delivered, null, after);
                await db.SaveChangesAsync(ct);
                await db.PipelineWebhookEndpoints.Where(x => x.Id == endpoint.Id).ExecuteUpdateAsync(
                    s => s.SetProperty(x => x.ConsecutiveFailures, 0).SetProperty(x => x.LastSuccessAt, after), ct);
                break;
            case WebhookAttemptEnd.Again:
                delivery.ErrorCode = outcome.ErrorCode;
                delivery.NotBefore = after + outcome.Delay!.Value;
                await db.SaveChangesAsync(ct);
                break;
            default:
                await GiveUpAsync(
                    delivery, endpoint, outcome.ErrorCode!, outcome.PausesEndpoint ? DataOutCodes.Webhook.Gone : null, ct);
                return true;
        }

        Log(delivery, endpoint, outcome.ErrorCode);
        return true;
    }

    /// <summary>
    /// Drops events older than the days kept none of whose deliveries is still waiting, their
    /// deliveries with them, and every previous secret whose time has passed.
    /// </summary>
    public async Task PruneAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await PipelineEventSql.PruneEventsAsync(db, now.AddDays(-options.Value.EffectiveWebhookKeepDays), ct);
        await PipelineEventSql.PrunePreviousSecretsAsync(db, now, ct);
    }

    /// <summary>Why a delivery may not go now, or null when it may.</summary>
    private async Task<string?> WithheldNowAsync(
        PipelineEvent e, PipelineWebhookEndpoint endpoint, PipelineProject? link, CancellationToken ct)
    {
        if (e.Type == PipelineEventTypes.Ping)
        {
            return endpoint.Active ? null : DataOutCodes.Webhook.Inactive;
        }

        if (link is null || !WebhookEndpointRules.Exists(endpoint, link, e.Type))
        {
            return DataOutCodes.Webhook.Inactive;
        }

        return WebhookEndpointRules.ProtectionAdmits(endpoint, await CoversProtectedAsync(e, link, ct))
            ? null
            : DataOutCodes.Webhook.CaveProtected;
    }

    /// <summary>Whether any cave the event is judged by is protected, the event's own row's caves included; a row that is gone counts as protected.</summary>
    private async Task<bool> CoversProtectedAsync(PipelineEvent e, PipelineProject link, CancellationToken ct)
    {
        IReadOnlyCollection<Guid>? own;
        if (e.Type == PipelineEventTypes.RunFinished)
        {
            var facts = JsonSerializer.Deserialize<RunFinishedFacts>(e.Facts, Json);
            var run = facts is null ? null : await db.PipelineRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == facts.RunId, ct);
            if (run is null)
            {
                return true;
            }

            own = run.CoveredCaves ?? [];
        }
        else if (e.Type == PipelineEventTypes.ReleasePublished)
        {
            var facts = JsonSerializer.Deserialize<ReleasePublishedFacts>(e.Facts, Json);
            var publication = facts is null
                ? null
                : await db.PipelinePublications.AsNoTracking().FirstOrDefaultAsync(p => p.Id == facts.PublicationId, ct);
            if (publication is null)
            {
                return true;
            }

            own = publication.CoveredCaves;
        }
        else
        {
            return true;
        }

        return await PipelineEventCaves.CoversProtectedAsync(db, protection, link, own, ct);
    }

    /// <summary>The message, rendered from the event's row and the link and files as they are now.</summary>
    private async Task<string> RenderAsync(PipelineEvent e, PipelineProject? link, CancellationToken ct)
    {
        var project = link is null ? null : new WebhookProject(link.Id, link.Name);
        RunFinishedFacts? run = null;
        ReleasePublishedFacts? publication = null;
        IReadOnlyList<WebhookOutput> outputs = [];
        if (e.Type == PipelineEventTypes.RunFinished)
        {
            run = JsonSerializer.Deserialize<RunFinishedFacts>(e.Facts, Json);
        }
        else if (e.Type == PipelineEventTypes.ReleasePublished)
        {
            publication = JsonSerializer.Deserialize<ReleasePublishedFacts>(e.Facts, Json);
            if (publication is not null && link is not null)
            {
                outputs = await OutputsAsync(link.Id, publication, ct);
            }
        }

        return WebhookMessages.Render(new WebhookMessageInput(
            e.Id, e.Type, e.CreatedAt, NotificationLinks.SiteUrl(configuration), project, run, publication, outputs));
    }

    /// <summary>
    /// A publication's files: its output rows that wrote, kept or handed out a file — never one it
    /// withheld, nor why — with each file's name and size from the release.
    /// </summary>
    private async Task<IReadOnlyList<WebhookOutput>> OutputsAsync(Guid projectId, ReleasePublishedFacts facts, CancellationToken ct)
    {
        var told = new[]
        {
            PipelinePublishOutcome.Created, PipelinePublishOutcome.Updated, PipelinePublishOutcome.Unchanged, PipelinePublishOutcome.Download,
        };
        var publication = await db.PipelinePublications.AsNoTracking().FirstOrDefaultAsync(p => p.Id == facts.PublicationId, ct);
        if (publication is null)
        {
            return [];
        }

        var rows = await db.PipelinePublicationOutputs.AsNoTracking()
            .Where(o => o.PipelinePublicationId == publication.Id && told.Contains(o.Outcome) && o.Sha256 != null)
            .OrderBy(o => o.TargetId).ThenBy(o => o.OutputId)
            .ToListAsync(ct);
        var files = (await db.PipelineReleaseOutputs.AsNoTracking()
                .Where(r => r.PipelineReleaseId == publication.PipelineReleaseId)
                .OrderBy(r => r.Part)
                .ToListAsync(ct))
            .GroupBy(r => (r.TargetId, r.OutputId))
            .ToDictionary(g => g.Key, g => g.First());

        var list = new List<WebhookOutput>();
        foreach (var row in rows)
        {
            if (!files.TryGetValue((row.TargetId, row.OutputId), out var file))
            {
                continue;
            }

            var changed = row.Outcome switch
            {
                PipelinePublishOutcome.Created or PipelinePublishOutcome.Updated => true,
                PipelinePublishOutcome.Download => await DownloadChangedAsync(projectId, publication.Number, row, ct),
                _ => false,
            };
            list.Add(new WebhookOutput(row.TargetId, row.OutputId, FileName(file.Path), file.SizeBytes, row.Sha256!, changed));
        }

        return list;
    }

    /// <summary>Whether a download differs from what the link's previous applied publication handed out for that target and output.</summary>
    private async Task<bool> DownloadChangedAsync(Guid projectId, int number, PipelinePublicationOutput row, CancellationToken ct)
    {
        var before = await (
                from o in db.PipelinePublicationOutputs.AsNoTracking()
                join p in db.PipelinePublications.AsNoTracking() on o.PipelinePublicationId equals p.Id
                where p.PipelineProjectId == projectId && p.Number < number && p.Status == PipelinePublicationStatus.Applied
                      && o.TargetId == row.TargetId && o.OutputId == row.OutputId && o.Sha256 != null
                orderby p.Number descending
                select o.Sha256)
            .FirstOrDefaultAsync(ct);
        return !string.Equals(before, row.Sha256, StringComparison.Ordinal);
    }

    private static string FileName(string path)
    {
        var slash = path.LastIndexOfAny(['/', '\\']);
        return slash < 0 ? path : path[(slash + 1)..];
    }

    /// <summary>
    /// Ends a delivery as given up and counts it against its address; pauses the address with
    /// <paramref name="pause"/>, or when this was the twentieth given up in a row, and tells the
    /// account that last changed it — once, by whichever pass paused it.
    /// </summary>
    private async Task GiveUpAsync(
        PipelineWebhookDelivery delivery, PipelineWebhookEndpoint endpoint, string code, string? pause, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        End(delivery, PipelineWebhookDeliveryStatus.Dead, code, now);
        await db.SaveChangesAsync(ct);
        await db.PipelineWebhookEndpoints.Where(x => x.Id == endpoint.Id).ExecuteUpdateAsync(
            s => s.SetProperty(x => x.ConsecutiveFailures, x => x.ConsecutiveFailures + 1).SetProperty(x => x.LastFailureAt, now), ct);
        var reason = pause ?? code;
        var paused = await db.PipelineWebhookEndpoints
            .Where(x => x.Id == endpoint.Id && x.PausedCode == null
                && (pause != null || x.ConsecutiveFailures >= WebhookRetry.PauseAfterFailures))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PausedCode, reason).SetProperty(x => x.PausedSince, now), ct);
        if (paused > 0)
        {
            // Paused by the server, not by a person: an audit row with no actor, as every pause has.
            db.AuditEntries.Add(new AuditEntry
            {
                Action = AuditActions.WebhookEndpointChanged,
                EntityType = nameof(PipelineWebhookEndpoint),
                EntityId = endpoint.Id.ToString(),
                Changes = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["act"] = "paused",
                    ["key"] = endpoint.Key,
                    ["changes"] = new Dictionary<string, object?>
                    {
                        ["pausedCode"] = new Dictionary<string, string?> { ["old"] = null, ["new"] = reason },
                    },
                }),
            });
            await db.SaveChangesAsync(ct);
        }

        if (paused > 0 && (endpoint.UpdatedBy ?? endpoint.CreatedBy) is { } recipient)
        {
            NotificationQueue.Enqueue(
                db,
                recipient,
                NotificationCategory.JobCompleted,
                MessageTemplateCatalog.NotifyPipelineWebhookPaused,
                new Dictionary<string, string>
                {
                    ["endpointName"] = endpoint.Name,
                    ["url"] = PipelineWebhookPages.Admin,
                });
            await db.SaveChangesAsync(ct);
        }

        Log(delivery, endpoint, code);
    }

    private static void End(PipelineWebhookDelivery delivery, PipelineWebhookDeliveryStatus status, string? code, DateTimeOffset at)
    {
        delivery.Status = status;
        delivery.ErrorCode = code;
        delivery.FinishedAt = at;
        delivery.Body = null;
    }

    /// <summary>The delivery's one log line: the address's key and host, never the address.</summary>
    private void Log(PipelineWebhookDelivery delivery, PipelineWebhookEndpoint endpoint, string? code) =>
        logger.LogInformation(
            "Webhook delivery {DeliveryId} to {EndpointKey} at {EndpointHost}: {Status} after {Attempts} attempt(s), {Code}",
            delivery.Id, endpoint.Key, WebhookAddress.Host(endpoint.Url), delivery.Status, delivery.Attempts, code ?? "none");
}

/// <summary>Where a notice about an outside address sends its reader.</summary>
public static class PipelineWebhookPages
{
    /// <summary>The administrators' page of outside addresses.</summary>
    public const string Admin = "/admin/pipelines?tab=webhooks";
}
