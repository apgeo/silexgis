// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;
using SilexGis.Infrastructure.Net;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Events;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// The outside addresses linked repositories may tell about their builds and publications, as
/// administrators of the settings define them.
/// </summary>
/// <remarks>
/// <para>
/// Reading them asks Read on the settings; the whole address is answered only to Write, because a
/// receiver often carries its secret in the path or the query. Defining, changing, a new secret,
/// resuming and removing ask Write. Nothing here asks a full administrator: no address can be told
/// about a repository of a protected cave, so there is no trusted address a settings administrator
/// could point elsewhere — and no route sets the column that would make one.
/// </para>
/// <para>
/// The signing secret is made here, answered once — to the create, to a new secret, and to a change
/// of host, which makes a new one — and kept protected. The rows are kept out of the change history
/// because they hold it; each act is an audit row written by hand with the host, the scope and the
/// events, never a secret, a path or a query.
/// </para>
/// </remarks>
public static class PipelineWebhookAdminEndpoints
{
    /// <summary>The entity type an endpoint's audit rows are filed under.</summary>
    public const string AuditEntityType = nameof(PipelineWebhookEndpoint);

    public static RouteGroupBuilder MapPipelineWebhookAdminEndpoints(this RouteGroupBuilder api)
    {
        var admin = api.MapGroup("/admin/pipelines/webhooks").WithTags("Admin");
        admin.MapGet("/", ListAsync)
            .WithName("listPipelineWebhookEndpoints")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithSummary("The outside addresses linked repositories may tell, with their health. Needs Read on the settings; the whole address is answered only to Write, the host to every reader.");
        admin.MapPost("/", CreateAsync)
            .WithName("createPipelineWebhookEndpoint")
            .WithValidation<WebhookEndpointRequest>()
            .Produces<WebhookEndpointCreatedDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Defines an outside address, and answers its signing secret this once. Needs Write on the settings. An address that is not https, carries a user name, or points inside this server's network is refused.");
        admin.MapPut("/{id:guid}", UpdateAsync)
            .WithName("updatePipelineWebhookEndpoint")
            .WithValidation<WebhookEndpointRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Changes an outside address. A change of its host makes a new secret at once, answered this once, and the old one signs nothing more. Needs Write on the settings.");
        admin.MapPost("/{id:guid}/secret", NewSecretAsync)
            .WithName("renewPipelineWebhookSecret")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Makes a new signing secret, answered this once. The old one signs as well for 24 hours, unless ?immediately=true. Needs Write on the settings.");
        admin.MapPost("/{id:guid}/resume", ResumeAsync)
            .WithName("resumePipelineWebhookEndpoint")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Clears an address's pause and its count of failures. Refused while its secret cannot be read: make a new one. Needs Write on the settings.");
        admin.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deletePipelineWebhookEndpoint")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Removes an outside address and its deliveries. Needs Write on the settings.");
        admin.MapPipelineWebhookDeliveryEndpoints();
        return api;
    }

    private static async Task<Results<Ok<IReadOnlyList<WebhookEndpointDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        SilexGisDbContext db, IAccessContextAccessor accessAccessor, TimeProvider clock, CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!May(ctx, AccessAction.Read))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var endpoints = await db.PipelineWebhookEndpoints.AsNoTracking().OrderBy(e => e.Key).ToListAsync(ct);
        var clubs = await ClubNamesAsync(db, endpoints, ct);
        var mayWrite = May(ctx, AccessAction.Write);
        return TypedResults.Ok<IReadOnlyList<WebhookEndpointDto>>([.. endpoints.Select(e => ToDto(e, clubs, mayWrite, clock.GetUtcNow()))]);
    }

    private static async Task<Results<Created<WebhookEndpointCreatedDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateAsync(
        WebhookEndpointRequest request,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IWebhookSecretProtector secrets,
        IOptions<PipelineOptions> options,
        IConfiguration configuration,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!May(ctx, AccessAction.Write))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        if (await CheckAsync(db, request, options.Value, configuration, ct) is { } refused)
        {
            return refused;
        }

        if (await db.PipelineWebhookEndpoints.AnyAsync(e => e.Key == request.Key, ct))
        {
            return KeyTaken();
        }

        var secret = WebhookSecrets.New();
        var endpoint = new PipelineWebhookEndpoint
        {
            Key = request.Key,
            Name = request.Name.Trim(),
            Url = request.Url.Trim(),
            ProtectedSecret = secrets.Protect(secret),
            Events = [.. request.Events.Distinct(StringComparer.Ordinal)],
            Scope = ScopeOf(request.Scope),
            CavingGroupId = request.CavingGroupId,
            Active = request.Active ?? true,
            CreatedBy = ctx.UserId,
            UpdatedBy = ctx.UserId,
        };
        db.PipelineWebhookEndpoints.Add(endpoint);
        Audit(db, ctx.UserId, endpoint, "created", new()
        {
            ["host"] = (null, WebhookAddress.Host(endpoint.Url)),
            ["scope"] = (null, ScopeWord(endpoint.Scope)),
            ["cavingGroupId"] = (null, endpoint.CavingGroupId?.ToString()),
            ["events"] = (null, string.Join(",", endpoint.Events)),
            ["active"] = (null, endpoint.Active ? "true" : "false"),
        });
        if (!await SavedAsync(db, ct))
        {
            return KeyTaken();
        }

        var clubs = await ClubNamesAsync(db, [endpoint], ct);
        return TypedResults.Created(
            $"/api/v1/admin/pipelines/webhooks/{endpoint.Id}",
            new WebhookEndpointCreatedDto(ToDto(endpoint, clubs, mayWrite: true, clock.GetUtcNow()), secret));
    }

    private static async Task<Results<Ok<WebhookEndpointChangedDto>, UnauthorizedHttpResult, ProblemHttpResult>> UpdateAsync(
        Guid id,
        WebhookEndpointRequest request,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IWebhookSecretProtector secrets,
        IOptions<PipelineOptions> options,
        IConfiguration configuration,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!May(ctx, AccessAction.Write))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var endpoint = await db.PipelineWebhookEndpoints.FirstOrDefaultAsync(e => e.Id == id, ct);
        if (endpoint is null)
        {
            return ApiProblems.NotFound(DataOutCodes.Webhook.NotFound);
        }

        if (await CheckAsync(db, request, options.Value, configuration, ct) is { } refused)
        {
            return refused;
        }

        if (request.Key != endpoint.Key && await db.PipelineWebhookEndpoints.AnyAsync(e => e.Key == request.Key, ct))
        {
            return KeyTaken();
        }

        var url = request.Url.Trim();
        var events = request.Events.Distinct(StringComparer.Ordinal).ToArray();
        var scope = ScopeOf(request.Scope);
        var active = request.Active ?? endpoint.Active;
        var changes = new Dictionary<string, (string? Old, string? New)>();
        Note(changes, "key", endpoint.Key, request.Key);
        Note(changes, "name", endpoint.Name, request.Name.Trim());
        Note(changes, "host", WebhookAddress.Host(endpoint.Url), WebhookAddress.Host(url));
        Note(changes, "scope", ScopeWord(endpoint.Scope), ScopeWord(scope));
        Note(changes, "cavingGroupId", endpoint.CavingGroupId?.ToString(), request.CavingGroupId?.ToString());
        Note(changes, "events", string.Join(",", endpoint.Events), string.Join(",", events));
        Note(changes, "active", endpoint.Active ? "true" : "false", active ? "true" : "false");

        // A secret agreed with one server is not carried to another: a new host, port or scheme is
        // a new secret, and the old one is cleared in the same act rather than left signing for a day.
        string? secret = null;
        if (WebhookAddress.ServerChanged(endpoint.Url, url))
        {
            secret = WebhookSecrets.New();
            endpoint.ProtectedSecret = secrets.Protect(secret);
            endpoint.ProtectedPreviousSecret = null;
            endpoint.PreviousSecretUntil = null;
            changes["secret"] = (null, "renewed");
        }

        // Only a change of the path or the query moves nothing the audit row shows; it is still
        // recorded as an act, so whoever reads the trail sees that the address was changed then.
        if (url != endpoint.Url && !changes.ContainsKey("host"))
        {
            changes["address"] = (null, "changed");
        }

        endpoint.Key = request.Key;
        endpoint.Name = request.Name.Trim();
        endpoint.Url = url;
        endpoint.Events = events;
        endpoint.Scope = scope;
        endpoint.CavingGroupId = request.CavingGroupId;
        endpoint.Active = active;
        endpoint.UpdatedBy = ctx.UserId;
        Audit(db, ctx.UserId, endpoint, "changed", changes);

        if (!await SavedAsync(db, ct))
        {
            return KeyTaken();
        }

        var clubs = await ClubNamesAsync(db, [endpoint], ct);
        return TypedResults.Ok(new WebhookEndpointChangedDto(ToDto(endpoint, clubs, mayWrite: true, clock.GetUtcNow()), secret));
    }

    private static async Task<Results<Ok<WebhookSecretDto>, UnauthorizedHttpResult, ProblemHttpResult>> NewSecretAsync(
        Guid id,
        bool? immediately,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IWebhookSecretProtector secrets,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!May(ctx, AccessAction.Write))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var endpoint = await db.PipelineWebhookEndpoints.FirstOrDefaultAsync(e => e.Id == id, ct);
        if (endpoint is null)
        {
            return ApiProblems.NotFound(DataOutCodes.Webhook.NotFound);
        }

        // The old secret keeps signing for a day so the other end can be changed without losing a
        // message — unless it leaked, which is when "at once" is asked for. One that can no longer
        // be read signs nothing, so it is not kept either way.
        var keepOld = immediately != true && secrets.Unprotect(endpoint.ProtectedSecret) is not null;
        var secret = WebhookSecrets.New();
        endpoint.ProtectedPreviousSecret = keepOld ? endpoint.ProtectedSecret : null;
        endpoint.PreviousSecretUntil = keepOld ? clock.GetUtcNow() + WebhookSecrets.PreviousSecretKept : null;
        endpoint.ProtectedSecret = secrets.Protect(secret);
        endpoint.UpdatedBy = ctx.UserId;
        Audit(db, ctx.UserId, endpoint, "secret", new()
        {
            ["secret"] = (null, immediately == true ? "renewed, old cleared" : "renewed"),
        });
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new WebhookSecretDto(secret));
    }

    private static async Task<Results<Ok<WebhookEndpointDto>, UnauthorizedHttpResult, ProblemHttpResult>> ResumeAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IWebhookSecretProtector secrets,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!May(ctx, AccessAction.Write))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var endpoint = await db.PipelineWebhookEndpoints.FirstOrDefaultAsync(e => e.Id == id, ct);
        if (endpoint is null)
        {
            return ApiProblems.NotFound(DataOutCodes.Webhook.NotFound);
        }

        if (secrets.Unprotect(endpoint.ProtectedSecret) is null)
        {
            return ApiProblems.Conflict(
                DataOutCodes.Webhook.SecretUnreadable, "The secret can no longer be read. Make a new one before resuming.");
        }

        var was = endpoint.PausedCode;
        endpoint.PausedCode = null;
        endpoint.PausedSince = null;
        endpoint.ConsecutiveFailures = 0;
        endpoint.UpdatedBy = ctx.UserId;
        Audit(db, ctx.UserId, endpoint, "resumed", new() { ["pausedCode"] = (was, null) });
        await db.SaveChangesAsync(ct);
        var clubs = await ClubNamesAsync(db, [endpoint], ct);
        return TypedResults.Ok(ToDto(endpoint, clubs, mayWrite: true, clock.GetUtcNow()));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DeleteAsync(
        Guid id, SilexGisDbContext db, IAccessContextAccessor accessAccessor, CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!May(ctx, AccessAction.Write))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var endpoint = await db.PipelineWebhookEndpoints.FirstOrDefaultAsync(e => e.Id == id, ct);
        if (endpoint is null)
        {
            return ApiProblems.NotFound(DataOutCodes.Webhook.NotFound);
        }

        Audit(db, ctx.UserId, endpoint, "deleted", new()
        {
            ["key"] = (endpoint.Key, null),
            ["host"] = (WebhookAddress.Host(endpoint.Url), null),
        });
        db.PipelineWebhookEndpoints.Remove(endpoint);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static bool May(AccessContext ctx, AccessAction action) =>
        AccessEvaluator.Decide(ctx, AccessDomain.Settings, action, null).Allowed;

    /// <summary>
    /// The checks a validator cannot make: the address's form, that it does not point inside, and
    /// the scope with its club. The check of the host is a courtesy that tells the administrator at
    /// once; the connection made at every send is the guard, since a name can resolve elsewhere later.
    /// </summary>
    private static async Task<ProblemHttpResult?> CheckAsync(
        SilexGisDbContext db, WebhookEndpointRequest request, PipelineOptions options, IConfiguration configuration, CancellationToken ct)
    {
        var allowInternal = options.WebhookAllowInternalAddresses;
        if (WebhookAddress.Parse(request.Url, allowHttp: allowInternal) is not { } address)
        {
            return ApiProblems.UnprocessableContent(DataOutCodes.Webhook.AddressInvalid, "Give an https address without a user name.");
        }

        if (!allowInternal && await PublicAddressConnector.PointsInsideAsync(address.DnsSafeHost, ct))
        {
            return ApiProblems.UnprocessableContent(
                DataOutCodes.Webhook.AddressInternal, "That address points inside this server's own network.");
        }

        if (!allowInternal && await PublicAddressConnector.PointsAtOwnAsync(
                address.DnsSafeHost, PublicAddressConnector.OwnHost(NotificationLinks.SiteUrl(configuration)), Dns.GetHostAddressesAsync, ct))
        {
            return ApiProblems.UnprocessableContent(
                DataOutCodes.Webhook.AddressInternal, "That address is this installation's own.");
        }

        var club = request.Scope == WebhookScopes.Club;
        if (club != request.CavingGroupId.HasValue
            || (request.CavingGroupId is { } group && !await db.CavingGroups.AnyAsync(g => g.Id == group, ct)))
        {
            return ApiProblems.UnprocessableContent(DataOutCodes.Webhook.ScopeInvalid, "Choose a club, or the whole installation.");
        }

        return null;
    }

    private static ProblemHttpResult KeyTaken() => ApiProblems.Conflict(DataOutCodes.Webhook.KeyTaken, "That id is taken.");

    /// <summary>Saves; false when another endpoint took the key meanwhile.</summary>
    private static async Task<bool> SavedAsync(SilexGisDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return false;
        }
    }

    private static PipelineWebhookScope ScopeOf(string scope) =>
        scope == WebhookScopes.Installation ? PipelineWebhookScope.Installation : PipelineWebhookScope.Club;

    private static string ScopeWord(PipelineWebhookScope scope) =>
        scope == PipelineWebhookScope.Installation ? WebhookScopes.Installation : WebhookScopes.Club;

    private static void Note(Dictionary<string, (string? Old, string? New)> changes, string member, string? before, string? after)
    {
        if (!string.Equals(before, after, StringComparison.Ordinal))
        {
            changes[member] = (before, after);
        }
    }

    private static void Audit(
        SilexGisDbContext db, Guid actorId, PipelineWebhookEndpoint endpoint, string act,
        Dictionary<string, (string? Old, string? New)> changes) =>
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = actorId,
            Action = AuditActions.WebhookEndpointChanged,
            EntityType = AuditEntityType,
            EntityId = endpoint.Id.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["act"] = act,
                ["key"] = endpoint.Key,
                ["changes"] = changes.ToDictionary(c => c.Key, c => new Dictionary<string, string?> { ["old"] = c.Value.Old, ["new"] = c.Value.New }),
            }),
        });

    private static async Task<IReadOnlyDictionary<Guid, string>> ClubNamesAsync(
        SilexGisDbContext db, IReadOnlyCollection<PipelineWebhookEndpoint> endpoints, CancellationToken ct)
    {
        var ids = endpoints.Where(e => e.CavingGroupId is not null).Select(e => e.CavingGroupId!.Value).Distinct().ToList();
        return ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.CavingGroups.AsNoTracking().Where(g => ids.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Name, ct);
    }

    private static WebhookEndpointDto ToDto(
        PipelineWebhookEndpoint e, IReadOnlyDictionary<Guid, string> clubs, bool mayWrite, DateTimeOffset now) =>
        new(
            e.Id,
            e.Key,
            e.Name,
            WebhookAddress.Host(e.Url),
            WebhookAddress.HasPath(e.Url),
            WebhookAddress.HasQuery(e.Url),
            mayWrite ? e.Url : null,
            e.Events,
            ScopeWord(e.Scope),
            e.CavingGroupId,
            e.CavingGroupId is { } club && clubs.TryGetValue(club, out var name) ? name : null,
            e.Active,
            e.PausedCode,
            e.PausedSince,
            e.ConsecutiveFailures,
            e.LastSuccessAt,
            e.LastFailureAt,
            e.ProtectedPreviousSecret is not null && e.PreviousSecretUntil is { } until && until > now,
            e.UpdatedAt);
}
