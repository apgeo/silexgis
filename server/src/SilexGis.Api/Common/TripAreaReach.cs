// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Common;

/// <summary>
/// Which areas a set of trips reached, and which features an area filter reaches into.
/// </summary>
/// <remarks>
/// <para>
/// One home for a question three surfaces ask — the narrowing, the count beside an area option and
/// the slice an area grouping cuts. They must agree: an option saying twelve over a page of four
/// tells the reader they are being shown less than they may see, and for a caller who genuinely
/// may not see everything that is the one sentence this application must not say by accident.
/// Written out three times the walk drifted, and did: an area was counted over the trips naming it
/// directly while selecting it also matched every trip that named something inside it.
/// </para>
/// <para>
/// The walk is the containment hierarchy in both directions. A trip that named a sub-area reached
/// the massif above it, so the massif's count includes it and the massif's filter returns it;
/// a massif nobody ever named directly is still offered, because trips reached it.
/// </para>
/// <para>
/// Two gates sit on every feature a naming passes through, in the order the trip's cave list
/// applies them and for the same reasons. The first is readability: naming a feature is a read of
/// it, and a trip's audience is not the feature's. The second is placement: a trip carries its own
/// exact geometry, so "this trip reached that place" positions a guarded place by proximity even
/// when the place itself is perfectly readable. Both gates apply to the named feature and again to
/// every area it reaches, so a guarded massif is neither counted, named, nor usable as a
/// narrowing — and a cave inside an area cannot be asked about through the area door with the
/// position check missing.
/// </para>
/// <para>
/// Both gates are composed into the statement that walks the hierarchy rather than asked of rows
/// carried out of it, so the database reduces the walk to what is being asked for: a count per
/// area, a pair per trip and area, or the areas whose name matches.
/// </para>
/// </remarks>
internal sealed class TripAreaReach
{
    public static readonly TripAreaReach Empty = new(
        new Dictionary<Guid, string?>(), new Dictionary<Guid, IReadOnlyList<Guid>>());

    private TripAreaReach(
        IReadOnlyDictionary<Guid, string?> names,
        IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> areasOfTrip)
    {
        Names = names;
        AreasOfTrip = areasOfTrip;
    }

    /// <summary>Every area the trips reached that this caller may be told about, by its name.</summary>
    public IReadOnlyDictionary<Guid, string?> Names { get; }

    /// <summary>The areas each trip reached, deduplicated — a trip counts into each of them once.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> AreasOfTrip { get; }

    /// <summary>How many of the trips reached each area, longest first.</summary>
    public IReadOnlyList<(Guid AreaId, int Count)> Counts() =>
        [.. AreasOfTrip
            .SelectMany(entry => entry.Value)
            .GroupBy(areaId => areaId)
            .Select(group => (AreaId: group.Key, Count: group.Count()))
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.AreaId)];

    /// <summary>
    /// The areas a set of trips reached. The trips arrive as a query rather than as a list of ids
    /// so the caller's audience walk and every narrowing already in it stay inside the statement.
    /// </summary>
    public static async Task<TripAreaReach> BuildAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
        AccessContext ctx,
        IQueryable<Guid> tripIds,
        CancellationToken ct)
    {
        var pairs = await Reached(db, ctx, tripIds).ToListAsync(ct);
        if (pairs.Count == 0)
        {
            return Empty;
        }

        var names = await NamesAsync(db, protection, ctx, [.. pairs.Select(pair => pair.AreaId).Distinct()], ct);
        var areasOfTrip = pairs
            // An area guarded between the two statements has no name to be shown by, and is not
            // shown without one.
            .Where(pair => names.ContainsKey(pair.AreaId))
            .GroupBy(pair => pair.TripId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<Guid>)[.. group.Select(pair => pair.AreaId)]);

        return new TripAreaReach(names, areasOfTrip);
    }

    /// <summary>
    /// How many of the trips reached each area, longest first — the same numbers
    /// <see cref="Counts"/> reads off the pairs, reduced by the database for a caller that wants
    /// nothing else. Narrowed, where a pattern is given, to the areas whose name matches it.
    /// </summary>
    public static async Task<IReadOnlyList<(Guid AreaId, int Count)>> CountsAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        IQueryable<Guid> tripIds,
        string? namePattern,
        CancellationToken ct)
    {
        var counts = await Reached(db, ctx, tripIds, namePattern)
            .GroupBy(pair => pair.AreaId)
            .Select(group => new { AreaId = group.Key, Count = group.Count() })
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.AreaId)
            .ToListAsync(ct);
        return [.. counts.Select(x => (x.AreaId, x.Count))];
    }

    /// <summary>Of the given candidates, the areas this caller may be told about, by name.</summary>
    public static async Task<IReadOnlyDictionary<Guid, string?>> NamesAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
        AccessContext ctx,
        IReadOnlyCollection<Guid> candidateIds,
        CancellationToken ct)
    {
        if (candidateIds.Count == 0)
        {
            return new Dictionary<Guid, string?>();
        }

        var rows = await Areas(db, ctx)
            .Where(f => candidateIds.Contains(f.Id))
            .Select(f => new { f.Id, f.Name, f.IsProtectedEffective })
            .ToListAsync(ct);
        protection.ShownExactly(rows.Count(f => f.IsProtectedEffective));
        return rows.ToDictionary(f => f.Id, f => f.Name);
    }

    /// <summary>
    /// The features a narrowing by the chosen areas matches on: each area and everything inside
    /// any of them that this caller may be told a trip reached. Null when one of the areas is not
    /// one the caller may be told about, which the listing answers as an empty page rather than as
    /// a refusal.
    /// </summary>
    public static async Task<IReadOnlyCollection<Guid>?> WithinAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        IReadOnlyCollection<Guid> areaIds,
        CancellationToken ct)
    {
        // The kind is part of the gate rather than a hint: a cave asked about here would be the
        // cave question with the position check missing.
        if (await Areas(db, ctx).CountAsync(f => areaIds.Contains(f.Id), ct) != areaIds.Count)
        {
            return null;
        }

        // Narrowed to what something is linked to at all, so a massif holding thousands of caves
        // is not walked in full to answer a question only its named members can affect. Wider than
        // the trip roles on purpose — the role check is applied by the caller that uses this set,
        // and a narrower pre-cut here would be a second place for the two to disagree.
        //
        // Read out once rather than composed on, because the listing answers one filter with
        // several statements — a page, a total, a count per facet — and each of them would
        // otherwise repeat the whole walk.
        var linked = db.ResLinkMembers.AsNoTracking()
            .Where(m => m.FeatureId != null)
            .Select(m => m.FeatureId!.Value);
        var inside = await PlaceableFeaturesSql.For(db, ctx, "inside").AsNoTracking()
            .Where(f => f.AncestorIds.Any(id => areaIds.Contains(id)) && linked.Contains(f.Id))
            .Select(f => f.Id)
            .ToListAsync(ct);

        // The areas themselves belong to the set whether or not anything is linked to them, so a
        // trip naming the massif directly is matched by a filter on the massif.
        return [.. inside.Union(areaIds)];
    }

    /// <summary>
    /// Each trip with each area it reached, once. A role names a feature once per link and per
    /// role, and two features inside one massif reach it twice, so the pairs are reduced here: a
    /// trip that went to one place under two roles is one trip that went there.
    /// </summary>
    /// <remarks>
    /// The closure of the hierarchy holds each feature under itself, so an area named directly
    /// reaches itself.
    /// </remarks>
    private static IQueryable<TripArea> Reached(
        SilexGisDbContext db, AccessContext ctx, IQueryable<Guid> tripIds, string? namePattern = null)
    {
        var areas = Areas(db, ctx);
        if (namePattern is not null)
        {
            areas = areas.Where(f => f.Name != null && EF.Functions.ILike(
                EF.Functions.Unaccent(f.Name), EF.Functions.Unaccent(namePattern), LikePatterns.Escape));
        }

        var named = PlaceableFeaturesSql.For(db, ctx, "named");
        return (from naming in TripRoleLinks.NamingsIn(db, tripIds)
                join feature in named on naming.FeatureId equals feature.Id
                join above in db.FeatureAncestors on feature.Id equals above.FeatureId
                join area in areas on above.AncestorId equals area.Id
                select new TripArea { TripId = naming.TripId, AreaId = area.Id }).Distinct();
    }

    /// <summary>The areas this caller may be told a trip reached.</summary>
    private static IQueryable<Feature> Areas(SilexGisDbContext db, AccessContext ctx) =>
        PlaceableFeaturesSql.For(db, ctx, "area")
            .Where(f => f.Kind == FeatureKind.Generic && f.DeletedAt == null);

    private sealed class TripArea
    {
        public Guid TripId { get; init; }

        public Guid AreaId { get; init; }
    }
}
