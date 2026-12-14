// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Audit;

public sealed record AuditEntryDto(
    long Id,
    DateTimeOffset At,
    Guid? UserId,
    string? UserName,
    string Action,
    string? EntityType,
    string? EntityId,
    /// <summary>The entity whose trail this row also belongs to, when it belongs to one.</summary>
    string? RootEntityType,
    string? RootEntityId,
    /// <summary>Per-property diff: { "prop": { "old": …, "new": … } }.</summary>
    JsonElement? Changes,
    /// <summary>
    /// The record's name as this reader may be shown it: a feature's or camp's name, a trip's,
    /// event's or document's title. Null when the reader may not read the record, when it is gone,
    /// or for a kind of record that has no page to name.
    /// </summary>
    string? RecordName);

public static class AuditEndpoints
{
    private static readonly string FeatureKindPrefix = $"{FeatureAudit.RootName}:";

    public static RouteGroupBuilder MapAuditEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/audit", ListAsync)
            .WithTags("Audit")
            .WithSummary(
                "Audit trail, filterable by entity (\"Feature\" selects every feature kind) and "
                + "by the entity a row belongs to, or by the change set one act wrote; requires Read on the Audit domain.");
        return api;
    }

    private static async Task<Results<Ok<PagedResult<AuditEntryDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        SilexGisDbContext db,
        IUserContextAccessor userAccessor,
        IAccessContextAccessor accessAccessor,
        string? entityType,
        string? entityId,
        string? rootEntityType,
        string? rootEntityId,
        string? action,
        Guid? changeSetId,
        int? page,
        int? pageSize,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        var ctx = await accessAccessor.GetAsync(ct);
        if (user is null || ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        // The trail spans every entity including ones the caller couldn't read, so the right to
        // see it is held over the whole Audit domain rather than derived from any one row.
        if (!AccessEvaluator.Decide(ctx, AccessDomain.Audit, AccessAction.Read, null).Allowed)
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var query = db.AuditEntries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(entityType))
        {
            // Feature rows are typed by kind ("Feature:Cave", "Feature:Generic", …), so the bare
            // word selects the whole feature world and a qualified value one kind. The prefix
            // carries the separator: FeatureLink/FeatureShare/FeatureType are unrelated types
            // that would otherwise be swept in.
            query = entityType == FeatureAudit.RootName
                ? query.Where(x => x.EntityType != null && x.EntityType.StartsWith(FeatureKindPrefix))
                : query.Where(x => x.EntityType == entityType);
        }

        if (!string.IsNullOrWhiteSpace(entityId))
        {
            query = query.Where(x => x.EntityId == entityId);
        }

        // The other way in: rows an act wrote all at once. Sharing one camp writes a rule onto
        // every trip it gathered — forty rows nobody authored one at a time, which are an
        // account of one act only if they can be asked for together.
        if (!string.IsNullOrWhiteSpace(rootEntityType))
        {
            query = query.Where(x => x.RootEntityType == rootEntityType);
        }

        if (!string.IsNullOrWhiteSpace(rootEntityId))
        {
            query = query.Where(x => x.RootEntityId == rootEntityId);
        }

        if (!string.IsNullOrWhiteSpace(action))
        {
            query = query.Where(x => x.Action == action);
        }

        // Every row one act wrote: how the activity log's entry for an act shows what it changed.
        if (changeSetId is { } changeSet)
        {
            query = query.Where(x => x.ChangeSetId == changeSet);
        }

        var (p, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.Id)
            .Skip(Paging.Offset(p, size)).Take(size)
            .ToListAsync(ct);

        // Names are resolved after the page materialises rather than joined in: the label a user
        // may be shown under is a rule, not a column, and it lives in one place.
        var labels = await ProfileDirectory.ResolveLabelsAsync(
            db, user, rows.Where(r => r.UserId is not null).Select(r => r.UserId!.Value), ct);

        var names = await AuditRecordNames.ResolveAsync(db, ctx, rows, ct);

        var items = rows.Select(x => new AuditEntryDto(
            x.Id,
            x.At,
            x.UserId,
            x.UserId is { } actor ? labels.GetValueOrDefault(actor) : null,
            x.Action,
            x.EntityType,
            x.EntityId,
            x.RootEntityType,
            x.RootEntityId,
            x.Changes is null ? null : JsonSerializer.Deserialize<JsonElement>(x.Changes),
            AuditRecordNames.Of(names, x))).ToList();

        return TypedResults.Ok(new PagedResult<AuditEntryDto>(items, p, size, total));
    }
}
