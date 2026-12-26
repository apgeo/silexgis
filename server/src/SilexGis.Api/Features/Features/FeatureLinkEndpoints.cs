// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Features;

/// <summary>
/// Typed associations between features (not containment). A locating link on a record
/// with exact coordinates discloses a protected endpoint's position by proximity, so
/// such links are redacted — in both directions — for callers without exact view on
/// the protected endpoint. A protected centerline the caller may not place exactly is
/// unreadable to them, as at its own address, so a link of any kind that names one is
/// neither shown nor accepted.
/// </summary>
public static class FeatureLinkEndpoints
{
    public static RouteGroupBuilder MapFeatureLinkEndpoints(this RouteGroupBuilder api)
    {
        var features = api.MapGroup("/features").WithTags("Features");

        features.MapGet("/{id:guid}/links", GetLinksAsync)
            .WithSummary("The feature's links, both directions; protected endpoints redacted.");
        features.MapPut("/{id:guid}/links", SetLinksAsync).WithValidation<SetLinksRequest>()
            .WithSummary("Replaces the feature's outgoing links (Write permission).");

        return api;
    }

    private static async Task<Results<Ok<List<FeatureLinkDto>>, ProblemHttpResult>> GetLinksAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        FeatureProtection protection,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var feature = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct);
        if (feature is null
            || !(await access.DecideAsync(ctx, AccessAction.Read, feature, ct)).Allowed
            || await FeatureEndpoints.IsWithheldAsync(protection, ctx, feature, ct))
        {
            return ApiProblems.NotFound("feature.not_found");
        }

        return TypedResults.Ok(await LinksViewAsync(db, protection, ctx, id, ct));
    }

    private static async Task<Results<Ok<List<FeatureLinkDto>>, UnauthorizedHttpResult, ProblemHttpResult>> SetLinksAsync(
        Guid id,
        SetLinksRequest request,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        FeatureProtection protection,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var feature = await db.Features.FirstOrDefaultAsync(f => f.Id == id, ct);
        if (feature is null || await FeatureEndpoints.IsWithheldAsync(protection, ctx, feature, ct))
        {
            return ApiProblems.NotFound("feature.not_found");
        }

        if (ctx is null || !(await access.DecideAsync(ctx, AccessAction.Write, feature, ct)).Allowed)
        {
            return (await access.DecideAsync(ctx, AccessAction.Read, feature, ct)).Allowed
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("feature.not_found");
        }

        await using var hold = await Concurrency.HoldIfMatchAsync(http, db, VersionedTable.Features, feature.Id, ct);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        // The hold read the row again; who may change it is decided on what it holds now.
        if (!(await access.DecideAsync(ctx, AccessAction.Write, feature, ct)).Allowed)
        {
            return (await access.DecideAsync(ctx, AccessAction.Read, feature, ct)).Allowed
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("feature.not_found");
        }

        if (request.Links.Any(l => l.ToId == id))
        {
            return ApiProblems.BadRequest("feature.link_self", "A feature cannot link to itself.");
        }

        var codes = request.Links.Select(l => l.LinkKindCode).Distinct(StringComparer.Ordinal).ToArray();
        var kindsByCode = await db.LinkKinds.AsNoTracking()
            .Where(k => codes.Contains(k.Code))
            .ToDictionaryAsync(k => k.Code, StringComparer.Ordinal, ct);
        if (kindsByCode.Count != codes.Length)
        {
            return ApiProblems.BadRequest("feature.link_kind_unknown", "Unknown link kind.");
        }

        if (request.Links
            .GroupBy(l => (l.ToId, kindsByCode[l.LinkKindCode].Id))
            .Any(g => g.Count() > 1))
        {
            return ApiProblems.BadRequest("feature.link_duplicate", "Duplicate link to the same feature and kind.");
        }

        var targetIds = request.Links.Select(l => l.ToId).Distinct().ToArray();
        if (targetIds.Length > 0)
        {
            var visibleTargets = await ReadableEndpointsAsync(db, protection, ctx, targetIds, ct);
            if (visibleTargets.Count != targetIds.Length)
            {
                // A target the caller cannot read is reported exactly like a missing one.
                return ApiProblems.BadRequest("feature.link_target_not_found", "A linked feature does not exist.");
            }
        }

        var stored = await db.FeatureLinks.Where(l => l.FromId == id).ToListAsync(ct);
        var kindsById = await LinkKindsOfAsync(db, stored.Select(l => l.LinkKindId), ct);

        // The replace answers for the list the caller was shown, and nothing outside it. The
        // view leaves out every link whose other end they cannot read or that is deleted, and a
        // caller without exact view also misses the locating links to protected endpoints; a
        // full replace from that view must not silently sever any of them, and the caller could
        // not keep one by naming it either (an unreadable target is refused as missing). Such
        // stored rows are preserved verbatim and out of reach.
        var storedTargets = stored.Select(l => l.ToId).Distinct().ToList();
        var readableTargets = await ReadableEndpointsAsync(db, protection, ctx, storedTargets, ct);
        var endpointIds = storedTargets.Concat(targetIds).Append(id).Distinct().ToList();
        var redacted = await protection.RedactedLinkTargetIdsAsync(ctx, endpointIds, ct);
        bool HiddenFromCaller(FeatureLink link) =>
            !readableTargets.Contains(link.ToId)
            || (kindsById[link.LinkKindId].Locating
                && (redacted.Contains(link.ToId) || redacted.Contains(id)));
        var preservedKeys = stored.Where(HiddenFromCaller)
            .Select(l => (l.ToId, l.LinkKindId))
            .ToHashSet();

        var desired = request.Links
            .Select(l => (l.ToId, KindId: kindsByCode[l.LinkKindCode].Id, l.Note))
            .Where(l => !preservedKeys.Contains((l.ToId, l.KindId)))
            .ToDictionary(l => (l.ToId, l.KindId), l => l.Note);

        foreach (var link in stored.Where(l => !HiddenFromCaller(l)))
        {
            if (desired.Remove((link.ToId, link.LinkKindId), out var note))
            {
                link.Note = note;
            }
            else
            {
                db.FeatureLinks.Remove(link);
            }
        }

        foreach (var ((toId, kindId), note) in desired)
        {
            db.FeatureLinks.Add(new FeatureLink { FromId = id, ToId = toId, LinkKindId = kindId, Note = note });
        }

        await db.SaveChangesAsync(ct);
        // The version is the feature row's, which the feature's own read hands out; filed there, it is
        // the one the next write on the feature carries. Filed under this route's path instead, no
        // read would ever replace it, and the first change made anywhere else would leave every later
        // save here refused as stale.
        await hold.AnswerAsync(ct, $"/api/v1/features/{feature.Id}");
        return TypedResults.Ok(await LinksViewAsync(db, protection, ctx, id, ct));
    }

    /// <summary>
    /// The links of a feature, both directions, as the caller may see them: rows whose
    /// other endpoint is unreadable are omitted, and locating rows are omitted when the
    /// caller lacks exact view on either endpoint (the pairing itself places the
    /// protected one).
    /// </summary>
    internal static async Task<List<FeatureLinkDto>> LinksViewAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext? ctx, Guid id, CancellationToken ct)
    {
        var links = await db.FeatureLinks.AsNoTracking()
            .Where(l => l.FromId == id || l.ToId == id)
            .ToListAsync(ct);
        if (links.Count == 0)
        {
            return [];
        }

        var kindsById = await LinkKindsOfAsync(db, links.Select(l => l.LinkKindId), ct);
        var otherIds = links.Select(l => l.FromId == id ? l.ToId : l.FromId).Distinct().ToArray();
        var readableOthers = await ReadableEndpointsAsync(db, protection, ctx!, otherIds, ct);
        var redacted = await protection.RedactedLinkTargetIdsAsync(ctx, [.. otherIds, id], ct);

        return links
            .Where(l => readableOthers.Contains(l.FromId == id ? l.ToId : l.FromId))
            .Where(l => !kindsById[l.LinkKindId].Locating
                || (!redacted.Contains(l.FromId) && !redacted.Contains(l.ToId)))
            .OrderBy(l => l.FromId == id ? 0 : 1)
            .ThenBy(l => kindsById[l.LinkKindId].Code, StringComparer.Ordinal)
            .ThenBy(l => l.FromId == id ? l.ToId : l.FromId)
            .Select(l => new FeatureLinkDto(l.FromId, l.ToId, kindsById[l.LinkKindId].Code, l.Note))
            .ToList();
    }

    /// <summary>
    /// Of the given features, the ones a link may name to this caller: readable, and not a
    /// protected centerline they may not place exactly. What is shown, what may be written and
    /// what a replace must leave alone all ask this, so a caller cannot sever a link they were
    /// not shown nor learn of a centerline by naming it.
    /// </summary>
    private static async Task<HashSet<Guid>> ReadableEndpointsAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
        AccessContext ctx,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct)
    {
        var readable = (await db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers)
            .Where(f => ids.Contains(f.Id)).Select(f => f.Id).ToListAsync(ct)).ToHashSet();
        readable.ExceptWith(await protection.WithheldCenterlineIdsAsync(ctx, readable, ct));
        return readable;
    }

    private static async Task<Dictionary<long, LinkKind>> LinkKindsOfAsync(
        SilexGisDbContext db, IEnumerable<long> kindIds, CancellationToken ct)
    {
        var ids = kindIds.Distinct().ToArray();
        return ids.Length == 0
            ? []
            : await db.LinkKinds.AsNoTracking().Where(k => ids.Contains(k.Id)).ToDictionaryAsync(k => k.Id, ct);
    }
}
