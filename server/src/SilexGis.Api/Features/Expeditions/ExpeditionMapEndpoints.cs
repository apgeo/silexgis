// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Trips;

namespace SilexGis.Api.Features.Expeditions;

/// <summary>
/// What one camp draws, as a GeoJSON collection with one word beside it: whether the camp names
/// more cave entrances than one answer carries. A yes or no and never a count, because how many
/// were left off would say how many caves the camp reached, which for a protected cave is exactly
/// what this map withholds.
/// </summary>
public sealed record ExpeditionMapDto(string Type, IReadOnlyList<GeoFeature> Features, bool Truncated);

/// <summary>
/// Everything one camp draws on a map, decided here rather than assembled by whoever is drawing it.
///
/// Three things go on the same canvas and they are governed differently, which is the whole reason
/// this is one endpoint instead of three requests a page stitches together:
///
/// <list type="bullet">
/// <item>the camp's working area — the shape somebody drew on the plan. It is the camp's own
/// property, governed by the camp's own visibility, and it is no more a position than a permit
/// boundary is. Where it is a single point it is a position after all, and it is drawn on the
/// protection grid for a reader who may not be told where the places its trips name are;</item>
/// <item>the member trips' sketches, out of the trips <em>this caller</em> may read, so two people
/// looking at the same camp see different sketches and both are right. A line and an area are served
/// exactly wherever their trip is readable; a point follows the rule a cave's own point follows, as
/// it does on the trip's page;</item>
/// <item>the entrances of the caves those trips name.</item>
/// </list>
///
/// An entrance whose exact position the caller may not see is left off entirely rather than drawn
/// snapped to the protection grid. Snapping is what a map does when the snapped point stands alone;
/// here it would be drawn beside the exact sketch of the very trip that went there, and a coarse
/// point next to an exact outline of the same visit is not coarse at all. It is the same decision,
/// for the same reason, that takes a protected cave out of a trip's own list of the caves it names.
/// </summary>
public static class ExpeditionMapEndpoints
{
    public static RouteGroupBuilder MapExpeditionMapEndpoints(this RouteGroupBuilder api)
    {
        api.MapGroup("/expeditions").WithTags("Expeditions")
            .MapGet("/{id:guid}/map", GetAsync)
            .WithSummary(
                "What one camp draws on a map, as GeoJSON: its working area, the sketches of the "
                + "member trips this caller may read, and the entrances of the caves those trips "
                + "name whose exact position this caller may see.");

        return api;
    }

    private static async Task<Results<Ok<ExpeditionMapDto>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        FeatureProtection protection,
        DrawnPointDisclosure points,
        IOptions<ExpeditionMapOptions> options,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var camp = await db.Expeditions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (camp is null || !(await access.DecideAsync(ctx, AccessAction.Read, camp, ct)).Allowed)
        {
            // The same words every other door into a camp uses: an address that answered
            // differently for a camp that is not there and one that is not yours is an address
            // anybody can probe for the existence of a camp they are not admitted to.
            return ApiProblems.NotFound(ExpeditionEndpoints.NotFoundCode);
        }

        var features = new List<GeoFeature>();
        var campPoints = await points.ForCampsAsync(ctx, [DrawnRecord.Of(camp)], ct);
        AddDrawn(features, campPoints.Shown(camp.Id, camp.Geom), "area", camp.Id, camp.Name);

        // The member trips out of the trips this caller may read. The camp's readability has
        // already been decided above, so this narrowing discloses nothing about the camp — it is
        // the same per-caller filtering the camp's trip listing applies, and it has to be, or the
        // map would show trips the list does not.
        var memberTripIds = db.ExpeditionTrips.AsNoTracking()
            .Where(m => m.ExpeditionId == id)
            .Select(m => m.TripLogId);
        var trips = await db.TripLogs.AsNoTracking()
            .VisibleTo(ctx, AccessDomain.TripLogs)
            .Where(x => memberTripIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Title, x.OwnerUserId, x.Geom })
            .OrderBy(x => x.Id)
            .ToListAsync(ct);

        // The sketches only. A trip also states where its party gathered, and that is left off
        // this map deliberately rather than by omission: this map answers where the camp's work
        // happened, and a car park at the foot of the hill is not where the work happened. It
        // would also crowd the one thing the map is for. A reader who wants it reads the trip.
        var tripPoints = await points.ForTripsAsync(
            ctx,
            [.. trips.Select(x => new DrawnRecord(x.Id, x.OwnerUserId, DrawnPointProtection.HoldsPoint(x.Geom)))],
            ct);
        foreach (var trip in trips)
        {
            AddDrawn(features, tripPoints.Shown(trip.Id, trip.Geom), "trip", trip.Id, trip.Title);
        }

        var (entrances, truncated) = await EntrancePointsAsync(
            db, access, protection, ctx, [.. trips.Select(x => x.Id)], options.Value.MaxPoints, ct);
        features.AddRange(entrances);
        return TypedResults.Ok(new ExpeditionMapDto("FeatureCollection", features, truncated));
    }

    /// <summary>
    /// One shape somebody drew, as this caller is shown it: marked where its point stands on the
    /// protection grid instead of where it was drawn, and nothing where there is no shape.
    /// </summary>
    private static void AddDrawn(
        List<GeoFeature> features, (Geometry? Shape, bool Approximate) drawn, string kind, Guid id, string? name)
    {
        if (drawn.Shape is null)
        {
            return;
        }

        var properties = new Dictionary<string, object?> { ["kind"] = kind, ["id"] = id, ["name"] = name };
        if (drawn.Approximate)
        {
            properties["approximate"] = true;
        }

        features.Add(GeoFeature.Of(drawn.Shape, properties));
    }

    /// <summary>
    /// The entrances of the caves the given trips name, out of the ones this caller may both read
    /// and place exactly. Role-agnostic over the trip roles: the question is which caves the camp
    /// went to, not what was done in them.
    /// </summary>
    private static async Task<(List<GeoFeature> Features, bool Truncated)> EntrancePointsAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        AccessContext ctx,
        IReadOnlyCollection<Guid> tripIds,
        int maxPoints,
        CancellationToken ct)
    {
        if (tripIds.Count == 0)
        {
            return ([], false);
        }

        var namedIds = await TripRoleLinks
            .FeatureIdsNamedIn(db, db.TripLogs.AsNoTracking().Where(t => tripIds.Contains(t.Id)).Select(t => t.Id))
            .Distinct()
            .ToListAsync(ct);
        if (namedIds.Count == 0)
        {
            return ([], false);
        }

        // A cave's own row carries no position; its entrances do. The cave goes through the
        // visibility walk, and its entrances then follow from it, less those a rule of their own
        // refuses: grants are keyed to the row they were made on, so a caller who reads a private
        // cave through a grant on that cave holds none on its entrances.
        // Re-filtering the entrance rows here would drop them and show a reader less of the camp
        // than the cave's own page shows them. Nothing is disclosed by it: the exact-view gate
        // below decides every coordinate, and an entrance the caller may not place exactly is
        // left out entirely rather than blurred.
        var caves = await db.Features.AsNoTracking()
            .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
            .Where(f => namedIds.Contains(f.Id) && f.Kind == FeatureKind.Cave)
            .Select(f => new { f.Id, f.Name })
            .ToDictionaryAsync(f => f.Id, f => f.Name, ct);
        if (caves.Count == 0)
        {
            return ([], false);
        }

        var caveIds = caves.Keys.ToList();
        var rows = await db.Features.AsNoTracking()
            .Where(f => f.Kind == FeatureKind.CaveEntrance
                && f.Geom != null
                && caveIds.Contains(f.Entrance!.CaveFeatureId))
            .Select(f => new
            {
                f.Id,
                f.Name,
                f.Geom,
                CaveId = f.Entrance!.CaveFeatureId,
                f.Entrance!.IsMain,
            })
            .OrderBy(f => f.Id)
            .Take(maxPoints + 1)
            .ToListAsync(ct);

        // Whether the camp names more entrances than one answer carries, before the exact-view
        // gate below decides which of them this caller may see: a yes or no about the size of
        // the answer, never a count, because how many were left off would say how many caves the
        // camp reached, which for a protected cave is exactly what the gate withholds.
        var truncated = rows.Count > maxPoints;
        if (truncated)
        {
            rows = [.. rows.Take(maxPoints)];
        }

        if (rows.Count == 0)
        {
            return ([], false);
        }

        var exactViewIds = await protection.ExactViewIdsAsync(ctx, [.. rows.Select(r => r.Id)], ct);
        var refused = await EntranceRights.RefusedIdsAsync(db, access, ctx, exactViewIds, ct);

        var points = rows
            .Where(row => exactViewIds.Contains(row.Id) && !refused.Contains(row.Id) && row.Geom is Point)
            .Select(row => GeoFeature.Of(row.Geom!, new Dictionary<string, object?>
            {
                ["kind"] = "entrance",
                ["id"] = row.Id,
                ["caveId"] = row.CaveId,
                ["name"] = row.Name ?? caves.GetValueOrDefault(row.CaveId),
                ["caveName"] = caves.GetValueOrDefault(row.CaveId),
                ["isMain"] = row.IsMain,
            }))
            .ToList();
        return (points, truncated);
    }
}
