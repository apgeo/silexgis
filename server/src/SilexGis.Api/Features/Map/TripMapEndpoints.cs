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
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Trips;

namespace SilexGis.Api.Features.Map;

/// <summary>
/// A GeoJSON FeatureCollection of trip geometries, plus the two things a reader cannot work out
/// from the features alone: whether the request stopped at its cap, and how many trips in the
/// date window have no position at all. Both are GeoJSON foreign members, so a plain GeoJSON
/// reader still parses the collection.
/// </summary>
/// <param name="Truncated">
/// The request reached the per-request row cap and there are trips it did not answer with.
/// Counted in <em>trips</em> and never in features, because one trip states up to two shapes of
/// its own: a client comparing a feature count against the published cap would call a complete
/// answer truncated as soon as a single trip stated both of them.
/// </param>
/// <param name="UnlocatedCount">
/// Trips in the window that state no position of their own and name no cave this caller may both
/// read and place — so they are on no map at any viewport. Reported rather than dropped: a map
/// that silently omits them tells a reader the window holds fewer trips than it does, and the
/// honest answer to "where was this one" is that nobody recorded it. A window figure and not a
/// viewport one, because a trip with no position is in no viewport by definition.
/// </param>
public sealed record TripLogFeatureCollection(
    string Type,
    IReadOnlyList<GeoFeature> Features,
    bool Truncated,
    int UnlocatedCount);

/// <summary>Where the trips are: the map's trip layer, and the calendar's.</summary>
public static class TripMapEndpoints
{
    private const string WindowRequiredCode = "map.calendar_window_required";

    public static RouteGroupBuilder MapTripMapEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/map/trip-logs", TripLogsAsync)
            .WithTags("Map")
            .WithSummary("Trip-log geometries as GeoJSON for the given bbox and the same narrowings the trip listing takes, answering for the same trips; a trip with no shape of its own is placed at a cave it names when the caller may both read and place it, and counted as unlocated otherwise.");
        api.MapGet("/map/calendar-trips", CalendarTripsAsync)
            .WithTags("Map")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Where the trips a calendar shows for a window of days are, as GeoJSON for the given bbox and zoom, under the calendar's own narrowings. Below the clustering zoom, trips that share a map cell come back as one point carrying their number; a trip alone in its cell is drawn as itself. A trip whose only position is a cave the caller may not place is in no group and no count.");
        return api;
    }

    /// <summary>
    /// A trip's position is a chain of three, and a trip takes the first link it has: the shape
    /// it drew of itself, else where its party met, else the caves its roles name. The third link
    /// exists because a trip read out of a club's historical spreadsheet has no geometry at all —
    /// the sheet records which cave, not where — so without it the whole of an imported archive is
    /// a map with nothing on it.
    ///
    /// <para>
    /// The first two links are the trip's own statements. A line and an area are served as drawn to
    /// every reader of the trip. A point follows the rule a cave's own point follows: a reader who
    /// may not be told where the places the trip names are is shown it on the protection grid,
    /// marked approximate, and the window is answered by where it is shown and never by where it
    /// is stored. The third is not the trip's to give away: it is a cave's position, so it passes the two gates
    /// that govern a cave named on a trip, in that order — may this caller read the cave at all,
    /// and may this caller place it exactly — and then the same placement question is asked again
    /// of the entrance whose coordinate is actually being handed over. A cave that fails any of
    /// them contributes nothing: no snapped point, no blurred one, no dot at all. Blurring is
    /// wrong here in a way it is not for a feature layer, because the reader is not told the point
    /// is approximate and would read a grid-snapped cave as where the trip went.
    /// </para>
    ///
    /// <para>
    /// A cave the caller may not read is refused in silence — the response says nothing about the
    /// trip having named anything — because an answer that differed from the answer for a cave
    /// that does not exist is an answer somebody can go looking for.
    /// </para>
    ///
    /// <para>
    /// Only caves derive a position, never the areas a trip names. An area is a massif, and the
    /// point at the middle of a massif is not a place anybody went; a map drawing it would show an
    /// invented position that reads exactly like a recorded one. A trip whose only geographic
    /// statement is an area is therefore unlocated, and is counted as such rather than placed.
    /// </para>
    /// </summary>
    private static async Task<Results<Ok<TripLogFeatureCollection>, UnauthorizedHttpResult, ProblemHttpResult>> TripLogsAsync(
        string bbox,
        DateOnly? from,
        DateOnly? to,
        Guid? caveId,
        Guid? expeditionId,
        string? areaIds,
        string? participantIds,
        string? types,
        string? states,
        string? visibilities,
        bool? hadIncident,
        string? search,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        FeatureProtection protection,
        DrawnPointDisclosure points,
        IOptions<MapOptions> mapOptions,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!Bbox.TryParse(bbox, out var box))
        {
            return ApiProblems.BadRequest("map.invalid_bbox", "bbox must be 'west,south,east,north'.");
        }

        // Read and composed by the listing's own code rather than by a copy of it here, so a filter
        // carried from the list to the map means the same trips in both places. That includes what
        // happens when it names a cave, a camp, an area or a person this caller may not read: the
        // list answers empty and so does the map, saying nothing about why.
        if (!TripListQuery.TryParse(
                from, to, caveId, expeditionId, participantIds, areaIds,
                types, states, visibilities, hadIncident, search, null,
                out var filter, out var badFilter))
        {
            return badFilter!;
        }

        var listing = await TripLogListing.ResolveAsync(db, protection, ctx, filter, ct);
        if (listing.Blocked)
        {
            return TypedResults.Ok(new TripLogFeatureCollection("FeatureCollection", [], false, 0));
        }

        var cap = mapOptions.Value.MaxPoints;

        // Every narrowing is composed into the visibility-filtered query rather than applied to
        // its results, so the counts below are counts of what this caller may read.
        var window = listing.Narrowed();

        var found = await InWindowAsync(db, protection, points, ctx, window, box, cap, ct);
        return TypedResults.Ok(new TripLogFeatureCollection(
            "FeatureCollection", [.. found.Trips.SelectMany(ShapesOf)], found.Truncated, found.Unlocated));
    }

    /// <summary>
    /// The trips a calendar shows, drawn as a map of a month: the same trips under the same
    /// narrowings, and grouped where a dot each would be a smear.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The zoom that groups and the cells it groups by are the cave entrances' own, so two layers
    /// of the application thin out at the same scale. A trip is counted once, at one position: what
    /// it drew of itself, else where its party met, else the cave it names. A trip alone in its
    /// cell keeps every shape it has.
    /// </para>
    /// <para>
    /// <b>A group is made of positions as this caller is shown them.</b> The grouping happens after
    /// the audience walk, after a drawn point has been put on the grid for a reader who is shown it
    /// there, and after both gates on a cave's position, over the very features the ungrouped answer
    /// would hold, so its number and its place say nothing that
    /// zooming in does not. A trip whose cave the caller may not place is in none of them: counted
    /// into a cell, it would place that cave to within one.
    /// </para>
    /// </remarks>
    private static async Task<Results<Ok<TripLogFeatureCollection>, UnauthorizedHttpResult, ProblemHttpResult>> CalendarTripsAsync(
        string bbox,
        DateOnly? from,
        DateOnly? to,
        int? zoom,
        Guid? cavingGroupId,
        bool? mine,
        bool? includePast,
        bool? includeCancelled,
        DateOnly? today,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        FeatureProtection protection,
        DrawnPointDisclosure points,
        IOptions<MapOptions> mapOptions,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!Bbox.TryParse(bbox, out var box))
        {
            return ApiProblems.BadRequest("map.invalid_bbox", "bbox must be 'west,south,east,north'.");
        }

        if (from is not { } windowStart || to is not { } windowEnd)
        {
            return ApiProblems.BadRequest(WindowRequiredCode, "Both 'from' and 'to' are required.");
        }

        if (DateWindows.Refusal(windowStart, windowEnd) is { } inverted)
        {
            return inverted;
        }

        if (CallerDay.Resolve(today, DateTimeOffset.UtcNow, out var callerDay) is { } notToday)
        {
            return notToday;
        }

        var trips = CalendarTrips.Shown(
                db,
                ctx,
                new CalendarTripAsk(
                    includePast == false && callerDay > windowStart ? callerDay : windowStart,
                    windowEnd,
                    null,
                    includeCancelled != false,
                    cavingGroupId,
                    mine == true ? user.UserId : null))
            .AsNoTracking();

        var found = await InWindowAsync(
            db, protection, points, ctx, trips, box, mapOptions.Value.MaxPoints, ct);
        var effectiveZoom = Math.Clamp(zoom ?? MapOptions.HighestZoom, 0, MapOptions.HighestZoom);
        var features = effectiveZoom < mapOptions.Value.ClusterMaxZoom
            ? Grouped(found.Trips, MapSql.ClusterCellDegrees(effectiveZoom))
            : [.. found.Trips.SelectMany(ShapesOf)];
        return TypedResults.Ok(new TripLogFeatureCollection(
            "FeatureCollection", features, found.Truncated, found.Unlocated));
    }

    /// <summary>
    /// The trips gathered by the cell each stands in. The lattice is the globe's and not the
    /// window's, so panning moves the view over the groups and never regroups them.
    /// </summary>
    private static List<GeoFeature> Grouped(IReadOnlyList<TripOnMap> trips, double cellDegrees)
    {
        var features = new List<GeoFeature>();
        var cells = trips
            .Select(trip => (Trip: trip, At: trip.Shapes[0].Geom.InteriorPoint.Coordinate))
            .GroupBy(x => (
                X: Math.Round(x.At.X / cellDegrees, MidpointRounding.AwayFromZero),
                Y: Math.Round(x.At.Y / cellDegrees, MidpointRounding.AwayFromZero)));
        foreach (var cell in cells)
        {
            var members = cell.ToList();
            if (members.Count == 1)
            {
                features.AddRange(ShapesOf(members[0].Trip));
                continue;
            }

            var centre = new Point(members.Average(x => x.At.X), members.Average(x => x.At.Y)) { SRID = 4326 };
            features.Add(GeoFeature.Of(centre, new Dictionary<string, object?>
            {
                ["cluster"] = true,
                ["count"] = members.Count,
                ["cell"] = new[]
                {
                    (cell.Key.X - 0.5) * cellDegrees,
                    (cell.Key.Y - 0.5) * cellDegrees,
                    (cell.Key.X + 0.5) * cellDegrees,
                    (cell.Key.Y + 0.5) * cellDegrees,
                },
            }));
        }

        return features;
    }

    /// <summary>
    /// One trip as a map draws it: the shapes it has inside the window, its own statements first,
    /// and the cave that placed it when it states none. Never without a shape.
    /// </summary>
    private sealed record TripOnMap(
        Guid Id,
        string Title,
        DateOnly TripDate,
        IReadOnlyList<(Geometry Geom, string Kind, bool Approximate)> Shapes,
        DerivedTripPoint? Cave);

    /// <summary>The trips of one window, and what the answer has to say about the rest.</summary>
    private sealed record TripsInWindow(IReadOnlyList<TripOnMap> Trips, bool Truncated, int Unlocated);

    private static IEnumerable<GeoFeature> ShapesOf(TripOnMap trip)
    {
        foreach (var (geom, kind, approximate) in trip.Shapes)
        {
            var props = new Dictionary<string, object?>
            {
                ["id"] = trip.Id,
                ["title"] = trip.Title,
                ["tripDate"] = trip.TripDate.ToString("O"),
                ["kind"] = kind,
            };
            if (trip.Cave is { } cave)
            {
                props["caveId"] = cave.CaveId;
                props["caveName"] = cave.CaveName;
            }

            // Said only where it is true, as the cave layer says it: a point on the grid looks
            // exactly like a point.
            if (approximate)
            {
                props["approximate"] = true;
            }

            yield return GeoFeature.Of(geom, props);
        }
    }

    /// <summary>
    /// Of the trips in <paramref name="window"/>, the ones this caller may be shown inside the
    /// rectangle, each with what it is drawn as.
    /// </summary>
    private static async Task<TripsInWindow> InWindowAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
        DrawnPointDisclosure points,
        AccessContext ctx,
        IQueryable<TripLog> window,
        Bbox box,
        int cap,
        CancellationToken ct)
    {
        var polygon = box.ToPolygon();
        var search = box.ToSearchPolygon(points.GridMeters);

        // Either position puts the trip in the window. A trip that states only where its party
        // meets is a trip somebody looking at a map wants to find — that is what the meeting
        // point is a column for — and a filter that asked about the sketch alone would leave
        // every such trip off the map with nothing to say it had been left off.
        //
        // The database is asked about the grid cells the window touches and not about the window:
        // it knows the stored position, and a reader shown a point on the grid must not learn from
        // which windows find it where in its cell it is.
        var stated = await window
            .Where(x => (x.Geom != null && x.Geom.Intersects(search))
                || (x.MeetingGeom != null && x.MeetingGeom.Intersects(search)))
            .OrderBy(x => x.Id)
            .Take(cap)
            .Select(x => new { x.Id, x.Title, x.TripDate, x.OwnerUserId, x.Geom, x.MeetingGeom })
            .ToListAsync(ct);
        var drawn = await points.ForTripsAsync(
            ctx,
            [
                .. stated.Select(x => new DrawnRecord(
                    x.Id,
                    x.OwnerUserId,
                    DrawnPointProtection.HoldsPoint(x.Geom) || DrawnPointProtection.HoldsPoint(x.MeetingGeom))),
            ],
            ct);

        // The trips with nothing of their own, over the whole window and deliberately not over
        // the viewport: a trip that turns out to have no position anywhere is in no viewport, so
        // a viewport-shaped question could never find the ones this response has to report.
        var shapeless = await window
            .Where(x => x.Geom == null && x.MeetingGeom == null)
            .OrderBy(x => x.Id)
            .Select(x => new ShapelessTrip(x.Id, x.Title, x.TripDate))
            .Take(cap)
            .ToListAsync(ct);

        // One feature per shape the trip states, each saying which it is, rather than one feature
        // carrying whichever happened to be there. The two mean different things — where the trip
        // went against where it starts — and a map that drew them as the same thing would put a
        // car park where the reader read a cave.
        //
        // Each shape is measured against the window in its own right, because the row was matched
        // if either shape fell inside it: a trip that meets at a car park in this window and works
        // a cave system a county away would otherwise answer a request for this window with that
        // distant cave system, which the caller would draw as though it were in view. A window
        // asks what is in it, and the answer holds nothing else.
        var trips = new List<TripOnMap>(stated.Count);
        foreach (var x in stated)
        {
            var shapes = new List<(Geometry Geom, string Kind, bool Approximate)>(2);
            foreach (var (stored, kind) in new[] { (x.Geom, "sketch"), (x.MeetingGeom, "meeting") })
            {
                var (shown, approximate) = drawn.Shown(x.Id, stored);
                if (shown is not null && shown.Intersects(polygon))
                {
                    shapes.Add((shown, kind, approximate));
                }
            }

            // The search looked wider than the window, so a trip it found may show nothing here.
            if (shapes.Count > 0)
            {
                trips.Add(new TripOnMap(x.Id, x.Title, x.TripDate, shapes, null));
            }
        }

        var derived = await DerivedTripPointsAsync(db, protection, ctx, [.. shapeless.Select(t => t.Id)], ct);
        var unlocated = 0;
        foreach (var trip in shapeless)
        {
            if (!derived.TryGetValue(trip.Id, out var point))
            {
                unlocated++;
                continue;
            }

            if (!point.Geom.Intersects(polygon))
            {
                continue; // located, just not here — the window's business, not this viewport's
            }

            trips.Add(new TripOnMap(trip.Id, trip.Title, trip.TripDate, [(point.Geom, "cave", false)], point));
        }

        // Truncation is a count of trips and never of features: the cap is applied to rows, and
        // one row answers with up to two shapes of its own.
        var truncated = stated.Count >= cap || shapeless.Count >= cap;
        return new TripsInWindow(trips, truncated, unlocated);
    }

    /// <summary>A trip that states no position of its own, and the little a map feature needs of it.</summary>
    private sealed record ShapelessTrip(Guid Id, string Title, DateOnly TripDate);

    /// <summary>Where a trip with no shape of its own sits, and which cave put it there.</summary>
    private sealed record DerivedTripPoint(Geometry Geom, Guid CaveId, string? CaveName);

    /// <summary>
    /// The position each of the given trips inherits from the caves its roles name, for trips
    /// that state none of their own. A trip absent from the result has no position this caller
    /// may be shown — which covers a trip naming no cave, a trip naming one this caller may not
    /// read, a trip naming one this caller may read but not place, and a trip naming one nobody
    /// has ever surveyed an entrance for. Those four are deliberately one answer: telling them
    /// apart is telling a caller which caves a response has refused to name.
    /// </summary>
    private static async Task<Dictionary<Guid, DerivedTripPoint>> DerivedTripPointsAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
        AccessContext ctx,
        IReadOnlyList<Guid> tripIds,
        CancellationToken ct)
    {
        if (tripIds.Count == 0)
        {
            return [];
        }

        // Role-agnostic, as everywhere else a trip's caves are asked for: the question is which
        // caves the trip named, not what it did in them.
        var pairs = await TripRoleLinks.PairsForAsync(db, tripIds, FeatureKind.Cave, ct);
        if (pairs.Count == 0)
        {
            return [];
        }

        // The two gates, in order and in their one home: readability of the cave, then whether
        // this caller may place it exactly. Asked once for the whole page rather than per trip.
        var disclosable = await TripCaveDisclosure.DisclosableCaveIdsAsync(
            db, protection, ctx, [.. pairs.Select(p => p.FeatureId).Distinct()], ct);
        if (disclosable.Count == 0)
        {
            return [];
        }

        var caveIds = disclosable.ToList();
        var caveNames = await db.Features.AsNoTracking()
            .Where(f => caveIds.Contains(f.Id))
            .Select(f => new { f.Id, f.Name })
            .ToDictionaryAsync(f => f.Id, f => f.Name, ct);

        // A cave's own row carries no position; its entrances do. The entrance is where the
        // coordinate actually comes from, so the placement question is asked of it as well as of
        // the cave above — an entrance can carry protection of its own that its cave does not —
        // and one it refuses is left out entirely rather than blurred.
        var entrances = await db.Features.AsNoTracking()
            .Where(f => f.Kind == FeatureKind.CaveEntrance
                && f.Geom != null
                && caveIds.Contains(f.Entrance!.CaveFeatureId))
            .Select(f => new
            {
                f.Id,
                f.Geom,
                CaveId = f.Entrance!.CaveFeatureId,
                f.Entrance!.IsMain,
            })
            .OrderBy(f => f.Id)
            .ToListAsync(ct);
        if (entrances.Count == 0)
        {
            return [];
        }

        var exactView = await protection.ExactViewIdsAsync(ctx, [.. entrances.Select(e => e.Id)], ct);

        // One point per cave: the main entrance where one is marked, otherwise the lowest id, so
        // the same cave lands in the same place on every request rather than wandering between
        // its entrances as the database feels like ordering them.
        var caveGeom = new Dictionary<Guid, Geometry>();
        foreach (var entrance in entrances.OrderByDescending(e => e.IsMain).ThenBy(e => e.Id))
        {
            if (entrance.Geom is not Point || !exactView.Contains(entrance.Id))
            {
                continue;
            }

            caveGeom.TryAdd(entrance.CaveId, entrance.Geom);
        }

        // One dot per trip, not one per cave it named. A weekend that reached three caves is one
        // trip, and three dots would make a reader counting the map disagree with a reader
        // counting the list; the lowest cave id is picked so the choice is the same every time.
        var byTrip = new Dictionary<Guid, DerivedTripPoint>();
        foreach (var pair in pairs.OrderBy(p => p.FeatureId))
        {
            if (byTrip.ContainsKey(pair.TripId) || !caveGeom.TryGetValue(pair.FeatureId, out var geom))
            {
                continue;
            }

            byTrip[pair.TripId] = new DerivedTripPoint(geom, pair.FeatureId, caveNames.GetValueOrDefault(pair.FeatureId));
        }

        return byTrip;
    }
}
