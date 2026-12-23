// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Events;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// A linked repository's outside addresses: which admit it, what its newest definition names and
/// what becomes of each, and the allowing of a key its repository's file asks for.
/// </summary>
/// <remarks>
/// Everything here asks Edit on the link. An address that does not admit the link — of another
/// club, or none of that key — is the same answer as one that does not exist: to the link it is not
/// there, and its name is not learnt through it.
/// </remarks>
public static class PipelineLinkWebhookEndpoints
{
    public const string StateOk = "ok";
    public const string StateAsked = "asked";
    public const string StatePaused = "paused";
    public const string StateProtectedCave = "protectedCave";
    public const string StateUnavailable = "unavailable";

    public const string KindBuild = "build";
    public const string KindPublish = "publish";

    public static RouteGroupBuilder MapPipelineLinkWebhookEndpoints(this RouteGroupBuilder api)
    {
        var projects = api.MapGroup("/pipeline-projects").WithTags("Pipelines");
        projects.MapGet("/{id:guid}/webhooks", ListAsync)
            .WithName("getPipelineProjectWebhooks")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The outside addresses that admit this repository, and each key its newest definition names with what becomes of its events. Needs Edit on the link.");
        projects.MapPost("/{id:guid}/webhooks/{key}/allow", AllowAsync)
            .WithName("allowPipelineProjectWebhook")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Allows this repository to tell an outside address of one kind of event — `event` is build or publish — the step that lets a key its repository's file names be heard. An allowing covers that event only. Needs Edit; audited. An address that does not admit the link is not found.");
        projects.MapDelete("/{id:guid}/webhooks/{key}/allow", DisallowAsync)
            .WithName("disallowPipelineProjectWebhook")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Takes back this repository's allowing to tell an outside address of one kind of event (`event`: build or publish). Needs Edit; audited.");
        return api;
    }

    private static async Task<Results<Ok<LinkWebhooksDto>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        Guid id,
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

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Edit, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        return TypedResults.Ok(await StatesAsync(db, protection, found.Value!, ct));
    }

    private static Task<Results<Ok<LinkWebhooksDto>, UnauthorizedHttpResult, ProblemHttpResult>> AllowAsync(
        Guid id, string key, [FromQuery(Name = "event")] string? kind, SilexGisDbContext db, IAccessService access, FeatureProtection protection,
        IAccessContextAccessor accessAccessor, CancellationToken ct) =>
        ChangeAsync(id, key, kind, allow: true, db, access, protection, accessAccessor, ct);

    private static Task<Results<Ok<LinkWebhooksDto>, UnauthorizedHttpResult, ProblemHttpResult>> DisallowAsync(
        Guid id, string key, [FromQuery(Name = "event")] string? kind, SilexGisDbContext db, IAccessService access, FeatureProtection protection,
        IAccessContextAccessor accessAccessor, CancellationToken ct) =>
        ChangeAsync(id, key, kind, allow: false, db, access, protection, accessAccessor, ct);

    private static async Task<Results<Ok<LinkWebhooksDto>, UnauthorizedHttpResult, ProblemHttpResult>> ChangeAsync(
        Guid id, string key, string? kind, bool allow, SilexGisDbContext db, IAccessService access, FeatureProtection protection,
        IAccessContextAccessor accessAccessor, CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Edit, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var eventType = kind switch
        {
            KindBuild => PipelineEventTypes.RunFinished,
            KindPublish => PipelineEventTypes.ReleasePublished,
            _ => null,
        };
        if (eventType is null)
        {
            return ApiProblems.InvalidEnum("event", [KindBuild, KindPublish]);
        }

        var project = found.Value!;
        var endpoint = PipelineNames.IsName(key)
            ? await db.PipelineWebhookEndpoints.AsNoTracking().FirstOrDefaultAsync(e => e.Key == key, ct)
            : null;
        if (endpoint is null || !WebhookEndpointRules.ScopeAdmits(endpoint, project))
        {
            return ApiProblems.NotFound(DataOutCodes.Webhook.NotFound);
        }

        // The wiring is a document on the link's row that planning writes as well; read it again
        // under the row's lock, so an allowing and a build planned meanwhile do not undo each other.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PipelineStoreSql.LockProjectAsync(db, id, ct);
        await db.Entry(project).ReloadAsync(ct);
        var changed = allow
            ? LinkWiring.Allow(db, project, key, eventType, ctx.UserId)
            : LinkWiring.Disallow(db, project, key, eventType, ctx.UserId);
        if (changed)
        {
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return TypedResults.Ok(await StatesAsync(db, protection, project, ct));
    }

    /// <summary>The addresses that admit <paramref name="project"/>, and each key its definition names with its state.</summary>
    internal static async Task<LinkWebhooksDto> StatesAsync(
        SilexGisDbContext db, FeatureProtection protection, PipelineProject project, CancellationToken ct)
    {
        var wiring = LinkEventWiring.Read(project.EventEndpoints);
        var named = wiring.AllNamed();
        var endpoints = await db.PipelineWebhookEndpoints.AsNoTracking()
            .Where(e => e.Active || named.Contains(e.Key))
            .OrderBy(e => e.Key)
            .ToListAsync(ct);
        var admitting = endpoints.Where(e => WebhookEndpointRules.ScopeAdmits(e, project)).ToDictionary(e => e.Key, StringComparer.Ordinal);
        var available = admitting.Values
            .Where(e => e.Active)
            .Select(e => new AvailableEndpointDto(e.Key, e.Name, [.. e.Events.Where(t => PipelineEventTypes.Subscribable.Contains(t, StringComparer.Ordinal))]))
            .ToList();

        // Whether a cave is protected is asked once, and only when something is named that could be
        // heard otherwise: the answer is the same for every key.
        bool? protectedCave = null;
        var answer = new List<NamedEndpointDto>();
        foreach (var (kind, type, keys) in new[]
        {
            (KindBuild, PipelineEventTypes.RunFinished, wiring.Build),
            (KindPublish, PipelineEventTypes.ReleasePublished, wiring.Publish),
        })
        {
            foreach (var key in keys)
            {
                admitting.TryGetValue(key, out var endpoint);
                string state;
                if (!WebhookEndpointRules.Exists(endpoint, project, type))
                {
                    state = StateUnavailable;
                }
                else if (!wiring.IsAllowed(key, type))
                {
                    state = StateAsked;
                }
                else if (!WebhookEndpointRules.ProtectionAdmits(
                    endpoint!, protectedCave ??= await PipelineEventCaves.CoversProtectedAsync(db, protection, project, null, ct)))
                {
                    state = StateProtectedCave;
                }
                else
                {
                    state = endpoint!.PausedCode is null ? StateOk : StatePaused;
                }

                answer.Add(new NamedEndpointDto(kind, key, state));
            }
        }

        return new LinkWebhooksDto(available, answer, await LinkWiring.FromRepositoryAsync(db, project, ct));
    }

    /// <summary>
    /// The link's keys counted, for the card's badge: for a caller who may change the link only, and
    /// only when it names something.
    /// </summary>
    internal static async Task<PipelineWebhookCountsDto?> CountsAsync(
        SilexGisDbContext db, FeatureProtection protection, PipelineProject project, bool mayEdit, CancellationToken ct)
    {
        if (!mayEdit || LinkEventWiring.Read(project.EventEndpoints).AllNamed().Count == 0)
        {
            return null;
        }

        var states = await StatesAsync(db, protection, project, ct);
        var byKey = states.Named.GroupBy(n => n.Key, StringComparer.Ordinal).ToList();
        return new PipelineWebhookCountsDto(
            byKey.Count,
            byKey.Count(g => g.Any(n => n.State == StateAsked)),
            byKey.Count(g => g.All(n => n.State == StateUnavailable)));
    }
}
