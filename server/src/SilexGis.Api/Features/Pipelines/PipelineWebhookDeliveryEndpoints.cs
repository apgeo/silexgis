// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Events;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// What was sent to an outside address, to read, and a check to send it. There is no route that sends
/// a delivery again: one given up stays so, its message cleared, and the pause, the ladder and the
/// check answer what an administrator needs to know.
/// </summary>
/// <remarks>
/// A delivery names its repository, and says why it was withheld, only to a caller who may see that
/// repository and place every cave it was judged by: a row withheld because a cave's location is
/// protected says that a protected cave's repository built — and, for a club's address, in which
/// club — so everybody else reads "not sent" and "a repository you cannot see".
/// </remarks>
public static class PipelineWebhookDeliveryEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static RouteGroupBuilder MapPipelineWebhookDeliveryEndpoints(this RouteGroupBuilder admin)
    {
        admin.MapGet("/{id:guid}/deliveries", DeliveriesAsync)
            .WithName("listPipelineWebhookDeliveries")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("A page of what was sent to an outside address, newest first, to read. Needs Read on the settings; a delivery's repository, and why it was withheld, only to a caller who may see that repository.");
        admin.MapPost("/{id:guid}/test", TestAsync)
            .WithName("testPipelineWebhookEndpoint")
            .Produces<WebhookTestDto>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithSummary("Sends a check to an outside address and answers its delivery's id. Needs Execute on the settings; refused for an address that is switched off, or while this server sends nothing; one check of an address every few seconds (429 pipeline_webhook.check_too_soon, with Retry-After).");
        return admin;
    }

    private static async Task<Results<Ok<PagedResult<WebhookDeliveryDto>>, UnauthorizedHttpResult, ProblemHttpResult>> DeliveriesAsync(
        Guid id,
        string? status,
        int? page,
        int? pageSize,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AccessEvaluator.Decide(ctx, AccessDomain.Settings, AccessAction.Read, null).Allowed)
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        if (!await db.PipelineWebhookEndpoints.AnyAsync(e => e.Id == id, ct))
        {
            return ApiProblems.NotFound(DataOutCodes.Webhook.NotFound);
        }

        var deliveries = db.PipelineWebhookDeliveries.AsNoTracking().Where(d => d.PipelineWebhookEndpointId == id);
        if (StatusOf(status) is { } wanted)
        {
            deliveries = deliveries.Where(d => d.Status == wanted);
        }

        var (p, size) = Paging.Normalize(page, pageSize);
        var total = await deliveries.CountAsync(ct);
        var rows = await (
                from d in deliveries
                join e in db.PipelineEvents.AsNoTracking() on d.PipelineEventId equals e.Id
                orderby d.CreatedAt descending, d.Id descending
                select new { Delivery = d, e.Type, e.PipelineProjectId, e.Facts })
            .Skip(Paging.Offset(p, size))
            .Take(size)
            .ToListAsync(ct);

        var projectIds = rows.Select(r => r.PipelineProjectId).OfType<Guid>().Distinct().ToList();
        var floors = new Dictionary<Guid, (PipelineProject Project, PipelineRowFloor Floor)?>();
        foreach (var projectId in projectIds)
        {
            var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, projectId, PipelineRight.See, ct);
            floors[projectId] = found.Problem is null
                ? (found.Value!, await PipelineRowFloor.OfAsync(db, access, protection, ctx, found.Value!, ct))
                : null;
        }

        var items = new List<WebhookDeliveryDto>();
        foreach (var row in rows)
        {
            var d = row.Delivery;
            PipelineProject? shown = null;
            if (row.PipelineProjectId is { } projectId && floors[projectId] is { } seen
                && await seen.Floor.OpensAsync(await CavesOfAsync(db, row.Type, row.Facts, ct), ct))
            {
                shown = seen.Project;
            }

            var named = row.PipelineProjectId is null || shown is not null;
            items.Add(new WebhookDeliveryDto(
                d.Id,
                row.Type,
                d.CreatedAt,
                StatusWord(d.Status),
                d.Attempts,
                d.Status == PipelineWebhookDeliveryStatus.Pending ? d.NotBefore : null,
                d.ResponseStatus,
                d.Status == PipelineWebhookDeliveryStatus.Withheld && !named ? null : d.ErrorCode,
                shown?.Id,
                shown?.Name));
        }

        return TypedResults.Ok(new PagedResult<WebhookDeliveryDto>(items, p, size, total));
    }

    private static async Task<Results<Accepted<WebhookTestDto>, UnauthorizedHttpResult, ProblemHttpResult>> TestAsync(
        Guid id,
        HttpContext http,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IOptions<PipelineOptions> options,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AccessEvaluator.Decide(ctx, AccessDomain.Settings, AccessAction.Execute, null).Allowed)
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var endpoint = await db.PipelineWebhookEndpoints.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (endpoint is null)
        {
            return ApiProblems.NotFound(DataOutCodes.Webhook.NotFound);
        }

        if (!endpoint.Active || !options.Value.WebhookDeliveryOn)
        {
            return ApiProblems.Conflict(
                DataOutCodes.Webhook.Inactive, "The address is switched off, or this server sends no messages.");
        }

        // One check of an address every few seconds, whoever asks: each is a signed request sent at once.
        var now = clock.GetUtcNow();
        var since = now - WebhookEndpointRules.CheckInterval;
        var last = await db.PipelineEvents.AsNoTracking()
            .Where(e => e.EndpointId == endpoint.Id && e.Type == PipelineEventTypes.Ping && e.CreatedAt > since)
            .MaxAsync(e => (DateTimeOffset?)e.CreatedAt, ct);
        if (last is { } previous)
        {
            var wait = Math.Max(1, (int)Math.Ceiling((previous + WebhookEndpointRules.CheckInterval - now).TotalSeconds));
            http.Response.Headers[HeaderNames.RetryAfter] = wait.ToString(CultureInfo.InvariantCulture);
            return TypedResults.Problem(
                statusCode: StatusCodes.Status429TooManyRequests,
                detail: "This address was checked a moment ago.",
                extensions: new Dictionary<string, object?> { ["code"] = DataOutCodes.Webhook.CheckTooSoon });
        }

        var deliveryId = PipelineEventWriter.Ping(db, endpoint, now);
        await db.SaveChangesAsync(ct);
        return TypedResults.Accepted((string?)null, new WebhookTestDto(deliveryId));
    }

    /// <summary>The caves on the event's own row — its build's or its publication's — that a reader must place as well.</summary>
    private static async Task<IReadOnlyCollection<Guid>?> CavesOfAsync(SilexGisDbContext db, string type, string facts, CancellationToken ct)
    {
        if (type == PipelineEventTypes.RunFinished && JsonSerializer.Deserialize<RunFinishedFacts>(facts, Json) is { } run)
        {
            return await db.PipelineRuns.AsNoTracking().Where(r => r.Id == run.RunId).Select(r => r.CoveredCaves).FirstOrDefaultAsync(ct);
        }

        if (type == PipelineEventTypes.ReleasePublished && JsonSerializer.Deserialize<ReleasePublishedFacts>(facts, Json) is { } publication)
        {
            return await db.PipelinePublications.AsNoTracking()
                .Where(x => x.Id == publication.PublicationId).Select(x => x.CoveredCaves).FirstOrDefaultAsync(ct);
        }

        return null;
    }

    private static PipelineWebhookDeliveryStatus? StatusOf(string? status) =>
        status switch
        {
            "pending" => PipelineWebhookDeliveryStatus.Pending,
            "delivered" => PipelineWebhookDeliveryStatus.Delivered,
            "dead" => PipelineWebhookDeliveryStatus.Dead,
            "withheld" => PipelineWebhookDeliveryStatus.Withheld,
            _ => null,
        };

    private static string StatusWord(PipelineWebhookDeliveryStatus status) =>
        status switch
        {
            PipelineWebhookDeliveryStatus.Pending => "pending",
            PipelineWebhookDeliveryStatus.Delivered => "delivered",
            PipelineWebhookDeliveryStatus.Dead => "dead",
            _ => "withheld",
        };
}
