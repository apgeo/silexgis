// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Activity;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.ActivityLog;

/// <summary>Where an act came from, as far as the installation keeps it.</summary>
public sealed record ActivityContextDto(
    ActivityClient Client,
    string? Ip,
    string? Browser,
    string? BrowserVersion,
    string? Os,
    ActivityDeviceClass? DeviceClass,
    string? ClientVersion,
    string? Language);

/// <summary>One act in the activity log.</summary>
public sealed record ActivityEventDto(
    long Id,
    DateTimeOffset At,
    ActivityKind Kind,
    string Operation,
    string? TargetType,
    Guid? TargetId,
    string? TargetKey,
    int? Status,
    string? ProblemCode,
    int? DurationMs,
    /// <summary>The request's trace id, 32 hex digits; its first eight are the reference an error page shows.</summary>
    string? TraceId,
    /// <summary>The change set the act wrote, when it wrote one: the key to what it changed.</summary>
    Guid? ChangeSetId,
    long SessionId,
    short? Tab,
    Guid? UserId,
    string? UserName,
    /// <summary>A visitor's key, for an act of somebody not signed in.</summary>
    string? VisitorKey,
    Guid? SignInSession,
    ActivityContextDto Context,
    JsonElement? Data);

/// <summary>One group of acts: how many there were under one key, and the latest.</summary>
public sealed record ActivityGroupDto(string? Key, string? Label, int Count, DateTimeOffset LastAt);

/// <summary>What a summary groups acts by.</summary>
public enum ActivityGrouping
{
    User,
    Kind,
    Operation,
    Day,
    Target,
    Client,
}

/// <summary>How an act ended, as the viewer filters it.</summary>
public enum ActivityOutcome
{
    Succeeded,
    Refused,
    Failed,
}

/// <summary>
/// The activity log: acts listed with every filter the log can answer, and the same acts counted by
/// person, kind, operation, day, record type or client, for holders of the audit right. Nothing here
/// is filtered by visibility — it is the administrator's view of the whole installation. Every
/// account may also list its own acts, and nobody else's.
/// </summary>
public static class ActivityLogEndpoints
{
    private const int MaxGroups = 200;

    public static RouteGroupBuilder MapActivityLogEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/admin/activity").WithTags("Admin");
        group.MapGet("", ListAsync)
            .WithValidation<ActivityFilter>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("The activity log, newest first unless asked otherwise; for holders of the audit right.");
        group.MapGet("/summary", SummaryAsync)
            .WithValidation<ActivityFilter>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("The activity log counted by one property, under the same filters as the list; for holders of the audit right.");
        api.MapGet("/me/activity", MineAsync)
            .WithTags("Me")
            .WithSummary("The caller's own acts in the activity log, newest first.");
        return api;
    }

    /// <summary>
    /// Other people's acts are read under the audit right, the same right that opens the change
    /// history: both span every record whatever the reader may otherwise see.
    /// </summary>
    private static bool MayReadEveryone(AccessContext ctx) =>
        AccessEvaluator.Decide(ctx, AccessDomain.Audit, AccessAction.Read, null).Allowed;

    /// <summary>The filters the list and the summary share.</summary>
    public sealed record ActivityFilter(
        DateTimeOffset? From,
        DateTimeOffset? To,
        Guid? User,
        bool? Visitors,
        string? Kind,
        string? Operation,
        string? Target,
        Guid? TargetId,
        string? Outcome,
        string? Reference,
        long? Session,
        string? Client,
        Guid? ChangeSet);

    private static async Task<Results<Ok<PagedResult<ActivityEventDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        SilexGisDbContext db,
        IUserContextAccessor userAccessor,
        IAccessContextAccessor accessAccessor,
        [AsParameters] ActivityFilter filter,
        string? sort,
        int? page,
        int? pageSize,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        var ctx = await accessAccessor.GetAsync(ct);
        if (user is null || ctx is null) return TypedResults.Unauthorized();
        if (!MayReadEveryone(ctx)) return ApiProblems.Forbidden("access.forbidden");
        if (Filtered(db, filter) is not { } query) return ApiProblems.BadRequest("activity.filter_invalid");

        query = sort switch
        {
            "oldest" => query.OrderBy(r => r.Event.At).ThenBy(r => r.Event.Id),
            "slowest" => query.OrderByDescending(r => r.Event.DurationMs ?? 0).ThenByDescending(r => r.Event.Id),
            _ => query.OrderByDescending(r => r.Event.At).ThenByDescending(r => r.Event.Id),
        };

        var (p, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);
        var rows = await query.Skip(Paging.Offset(p, size)).Take(size).ToListAsync(ct);
        var labels = await ProfileDirectory.ResolveLabelsAsync(
            db, user, rows.Where(r => r.Session.UserId is not null).Select(r => r.Session.UserId!.Value), ct);

        var items = rows.Select(r => ToDto(r, r.Session.UserId is { } id ? labels.GetValueOrDefault(id) : null)).ToList();
        return TypedResults.Ok(new PagedResult<ActivityEventDto>(items, p, size, total));
    }

    private static async Task<Results<Ok<IReadOnlyList<ActivityGroupDto>>, UnauthorizedHttpResult, ProblemHttpResult>> SummaryAsync(
        SilexGisDbContext db,
        IUserContextAccessor userAccessor,
        IAccessContextAccessor accessAccessor,
        [AsParameters] ActivityFilter filter,
        string? by,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        var ctx = await accessAccessor.GetAsync(ct);
        if (user is null || ctx is null) return TypedResults.Unauthorized();
        if (!MayReadEveryone(ctx)) return ApiProblems.Forbidden("access.forbidden");
        if (!RouteEnums.TryParse<ActivityGrouping>(by, out var grouping))
        {
            return ApiProblems.InvalidEnum("by", RouteEnums.WireNames<ActivityGrouping>());
        }

        if (Filtered(db, filter) is not { } query) return ApiProblems.BadRequest("activity.filter_invalid");

        IReadOnlyList<ActivityGroupDto> groups;
        switch (grouping)
        {
            case ActivityGrouping.User:
                var users = await query.GroupBy(r => r.Session.UserId)
                    .Select(g => new { g.Key, Count = g.Count(), LastAt = g.Max(r => r.Event.At) })
                    .OrderByDescending(g => g.Count).Take(MaxGroups).ToListAsync(ct);
                var labels = await ProfileDirectory.ResolveLabelsAsync(
                    db, user, users.Where(g => g.Key is not null).Select(g => g.Key!.Value), ct);
                groups = [.. users.Select(g => new ActivityGroupDto(
                    g.Key?.ToString(), g.Key is { } id ? labels.GetValueOrDefault(id) : null, g.Count, g.LastAt))];
                break;
            case ActivityGrouping.Kind:
                groups = [.. (await query.GroupBy(r => r.Event.Kind)
                    .Select(g => new { g.Key, Count = g.Count(), LastAt = g.Max(r => r.Event.At) })
                    .OrderByDescending(g => g.Count).Take(MaxGroups).ToListAsync(ct))
                    .Select(g => new ActivityGroupDto(JsonNamingPolicy.CamelCase.ConvertName(g.Key.ToString()), null, g.Count, g.LastAt))];
                break;
            case ActivityGrouping.Operation:
                groups = [.. (await query.GroupBy(r => r.Operation)
                    .Select(g => new { g.Key, Count = g.Count(), LastAt = g.Max(r => r.Event.At) })
                    .OrderByDescending(g => g.Count).Take(MaxGroups).ToListAsync(ct))
                    .Select(g => new ActivityGroupDto(g.Key, null, g.Count, g.LastAt))];
                break;
            case ActivityGrouping.Day:
                groups = [.. (await query.GroupBy(r => DateOnly.FromDateTime(r.Event.At.UtcDateTime))
                    .Select(g => new { g.Key, Count = g.Count(), LastAt = g.Max(r => r.Event.At) })
                    .OrderByDescending(g => g.Key).Take(MaxGroups).ToListAsync(ct))
                    .Select(g => new ActivityGroupDto(
                        g.Key.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), null, g.Count, g.LastAt))];
                break;
            case ActivityGrouping.Target:
                groups = [.. (await query.GroupBy(r => r.Event.TargetType)
                    .Select(g => new { g.Key, Count = g.Count(), LastAt = g.Max(r => r.Event.At) })
                    .OrderByDescending(g => g.Count).Take(MaxGroups).ToListAsync(ct))
                    .Select(g => new ActivityGroupDto(g.Key, null, g.Count, g.LastAt))];
                break;
            default:
                groups = [.. (await query.GroupBy(r => r.Context.Client)
                    .Select(g => new { g.Key, Count = g.Count(), LastAt = g.Max(r => r.Event.At) })
                    .OrderByDescending(g => g.Count).Take(MaxGroups).ToListAsync(ct))
                    .Select(g => new ActivityGroupDto(JsonNamingPolicy.CamelCase.ConvertName(g.Key.ToString()), null, g.Count, g.LastAt))];
                break;
        }

        return TypedResults.Ok(groups);
    }

    private static async Task<Results<Ok<PagedResult<ActivityEventDto>>, UnauthorizedHttpResult, ProblemHttpResult>> MineAsync(
        SilexGisDbContext db,
        IUserContextAccessor userAccessor,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? kind,
        int? page,
        int? pageSize,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        if (user is null) return TypedResults.Unauthorized();

        // The same filters as the administrators' list, with the account fixed to the caller's own.
        var filter = new ActivityFilter(from, to, user.UserId, null, kind, null, null, null, null, null, null, null, null);
        if (Filtered(db, filter) is not { } query) return ApiProblems.BadRequest("activity.filter_invalid");

        var (p, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(r => r.Event.At).ThenByDescending(r => r.Event.Id)
            .Skip(Paging.Offset(p, size)).Take(size).ToListAsync(ct);
        // The caller's own name is not looked up: the page already knows whose list it shows.
        var items = rows.Select(r => ToDto(r, null)).ToList();
        return TypedResults.Ok(new PagedResult<ActivityEventDto>(items, p, size, total));
    }

    private static ActivityEventDto ToDto(Row r, string? userName) => new(
        r.Event.Id,
        r.Event.At,
        r.Event.Kind,
        r.Operation,
        r.Event.TargetType,
        r.Event.TargetId,
        r.Event.TargetKey,
        r.Event.Status,
        r.Event.ProblemCode,
        r.Event.DurationMs,
        r.Event.TraceId?.ToString("N"),
        r.Event.ChangeSetId,
        r.Event.SessionId,
        r.Event.Tab,
        r.Session.UserId,
        userName,
        r.Session.VisitorKey,
        r.Session.SignInSession,
        new ActivityContextDto(
            r.Context.Client, r.Context.Ip?.ToString(), r.Context.Browser, r.Context.BrowserVersion, r.Context.Os,
            r.Context.DeviceClass, r.Context.ClientVersion, r.Context.Language),
        r.Event.Data is null ? null : JsonSerializer.Deserialize<JsonElement>(r.Event.Data));

    private sealed class Row
    {
        public required SilexGis.Domain.Entities.ActivityEvent Event { get; init; }

        public required SilexGis.Domain.Entities.ActivitySession Session { get; init; }

        public required SilexGis.Domain.Entities.ActivityContext Context { get; init; }

        public required string Operation { get; init; }
    }

    /// <summary>The acts the filter names, or null when a filter cannot be read.</summary>
    private static IQueryable<Row>? Filtered(SilexGisDbContext db, ActivityFilter filter)
    {
        var query =
            from e in db.ActivityEvents.AsNoTracking()
            join s in db.ActivitySessions.AsNoTracking() on e.SessionId equals s.Id
            join c in db.ActivityContexts.AsNoTracking() on s.ContextId equals c.Id
            join o in db.ActivityOperations.AsNoTracking() on e.OperationId equals o.Id
            select new Row { Event = e, Session = s, Context = c, Operation = o.Name };

        if (filter.From is { } from) query = query.Where(r => r.Event.At >= from);
        if (filter.To is { } to) query = query.Where(r => r.Event.At < to);
        if (filter.User is { } user) query = query.Where(r => r.Session.UserId == user);
        if (filter.Visitors is true) query = query.Where(r => r.Session.UserId == null);
        if (filter.Session is { } session) query = query.Where(r => r.Event.SessionId == session);
        if (!string.IsNullOrWhiteSpace(filter.Client))
        {
            if (!RouteEnums.TryParse<ActivityClient>(filter.Client, out var client)) return null;
            query = query.Where(r => r.Context.Client == client);
        }

        if (filter.ChangeSet is { } changeSet) query = query.Where(r => r.Event.ChangeSetId == changeSet);
        if (filter.TargetId is { } targetId) query = query.Where(r => r.Event.TargetId == targetId);
        if (!string.IsNullOrWhiteSpace(filter.Target)) query = query.Where(r => r.Event.TargetType == filter.Target);
        if (!string.IsNullOrWhiteSpace(filter.Operation))
        {
            var pattern = $"%{filter.Operation.Trim().Replace("%", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal)}%";
            query = query.Where(r => EF.Functions.ILike(r.Operation, pattern));
        }

        if (!string.IsNullOrWhiteSpace(filter.Kind))
        {
            var kinds = new List<ActivityKind>();
            foreach (var word in filter.Kind.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!RouteEnums.TryParse<ActivityKind>(word, out var kind)) return null;
                kinds.Add(kind);
            }

            query = query.Where(r => kinds.Contains(r.Event.Kind));
        }

        ActivityOutcome? outcome = null;
        if (!string.IsNullOrWhiteSpace(filter.Outcome))
        {
            if (!RouteEnums.TryParse<ActivityOutcome>(filter.Outcome, out var parsed)) return null;
            outcome = parsed;
        }

        query = outcome switch
        {
            ActivityOutcome.Succeeded => query.Where(r => r.Event.Status == null || r.Event.Status < 400),
            ActivityOutcome.Refused => query.Where(r => r.Event.Kind == ActivityKind.Refused || r.Event.Kind == ActivityKind.SignInFailed),
            ActivityOutcome.Failed => query.Where(r => r.Event.Kind == ActivityKind.Failed || r.Event.Kind == ActivityKind.BrowserError
                || (r.Event.Kind == ActivityKind.Job && r.Event.Status >= 500)),
            _ => query,
        };

        if (!string.IsNullOrWhiteSpace(filter.Reference))
        {
            // The reference an error page shows is the trace id's first eight hex digits; a whole
            // trace id is matched exactly. Anything else is not a reference.
            var reference = filter.Reference.Trim().Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
            if (reference.Length is < 8 or > 32 || !reference.All(char.IsAsciiHexDigit)) return null;
            if (reference.Length == 32)
            {
                var trace = Guid.ParseExact(reference, "N");
                query = query.Where(r => r.Event.TraceId == trace);
            }
            else
            {
                var prefix = reference.Length <= 8 ? reference : $"{reference[..8]}-{reference[8..]}";
                query = query.Where(r => r.Event.TraceId != null && r.Event.TraceId.Value.ToString().StartsWith(prefix));
            }
        }

        return query;
    }
}

/// <summary>
/// Bounds on the activity filters' words: each is matched against the whole log, so a bound keeps
/// one query string from being the most expensive thing the page is asked. What the words mean is
/// read by the list itself, which refuses a kind, client or reference it cannot read.
/// </summary>
public sealed class ActivityFilterValidator : AbstractValidator<ActivityLogEndpoints.ActivityFilter>
{
    public ActivityFilterValidator()
    {
        RuleFor(f => f.Kind).MaximumLength(400);
        RuleFor(f => f.Operation).MaximumLength(100);
        RuleFor(f => f.Target).MaximumLength(100);
        RuleFor(f => f.Outcome).MaximumLength(20);
        RuleFor(f => f.Reference).MaximumLength(40);
        RuleFor(f => f.Client).MaximumLength(20);
        RuleFor(f => f.Session).GreaterThan(0).When(f => f.Session is not null);
        RuleFor(f => f.To).GreaterThan(f => f.From!.Value).When(f => f.From is not null && f.To is not null);
    }
}
