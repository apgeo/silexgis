// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Domain.Geo;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Features;

/// <summary>One requested containment edge for a feature.</summary>
public readonly record struct ParentSpec(Guid ParentId, bool IsPrimary);

/// <summary>A rejected feature write, carrying user-presentable reasons.</summary>
public sealed class FeatureWriteException(string code, IReadOnlyList<string> errors)
    : InvalidOperationException($"{code}: {string.Join("; ", errors)}")
{
    public string Code { get; } = code;

    public IReadOnlyList<string> Errors { get; } = errors;
}

/// <summary>
/// The single mutator of the feature aggregate's derived state: containment edges, the
/// ancestor closure and per-row ancestor arrays, effective protection, subtree
/// soft-delete stamping, the cave mirror (entrance count + main-entrance point) and the
/// default-centerline flag. Endpoint code edits plain attribute columns on tracked
/// entities but MUST route every operation below through this service — the integrity
/// verifier re-checks everything it maintains, and an architecture test pins the
/// convention.
///
/// Hierarchy semantics live in <see cref="FeatureHierarchyRules"/> (pure, unit-tested);
/// this class loads state, delegates, and persists. Recomputation loads the full edge
/// set — a two-column scan that stays trivial at this installation scale and keeps
/// every read path free of recursion.
///
/// Every state read here merges the database with the change tracker: callers (seeders,
/// endpoints, imports) legitimately batch several operations into one SaveChanges, and
/// a cycle check or ancestor recompute that missed a pending edge would corrupt the
/// security-bearing derived state.
/// </summary>
public sealed class FeatureWriteService(
    SilexGisDbContext db, ITypedPropertiesValidator propertiesValidator, ICurrentUser currentUser)
{
    /// <summary>
    /// A generic row was handed a type bound to another kind — the cave type, today. Refused by
    /// name rather than left to the foreign key, which would answer the same request with a fault.
    /// </summary>
    public const string TypeBoundCode = "feature.type_bound";

    private long? caveTypeId;

    // ---------- creation ----------

    public async Task<Feature> CreateGenericAsync(
        Feature feature, IReadOnlyList<ParentSpec> parents, CancellationToken ct = default)
    {
        feature.Kind = FeatureKind.Generic;
        var featureType = await RequireFeatureTypeAsync(feature, ct);
        feature.Category = featureType.Category;
        ValidateGeometry(feature.Geom, featureType);
        if (featureType.RequiresParent && parents.Count == 0)
        {
            throw new FeatureWriteException("feature.parent_required",
                [$"kind '{featureType.Code}' only exists inside a containing feature"]);
        }

        await ValidatePropertiesAsync(feature, featureType, ct);
        db.Features.Add(feature);
        await SetParentsCoreAsync(feature.Id, parents, ct, featureIsNew: true);
        return feature;
    }

    /// <summary>
    /// Creates a generic feature inside a cave the way an entrance is made: the cave its one primary
    /// parent, owner and caving-group binding taken from the cave, and Private, so read-time
    /// inheritance over the ancestor chain is what shows it and the cave's protection covers its
    /// position from the moment it exists. For a place a person adds from what a survey of the cave
    /// marks, such as a lead, where the features' own defaults would leave it public and outside
    /// the cave.
    /// </summary>
    public async Task<Feature> CreateInCaveAsync(Feature feature, Guid caveFeatureId, CancellationToken ct = default)
    {
        await InheritCaveBindingAsync(feature, caveFeatureId, ct);
        return await CreateGenericAsync(feature, [new ParentSpec(caveFeatureId, IsPrimary: true)], ct);
    }

    /// <summary>
    /// Creates a cave. Every cave carries the shipped cave type and has its property document
    /// checked against that type's schema here, whichever door it came in by — the cave form, a
    /// catalogue import, a file import, a device upload, a photograph — so "type is cave" and a
    /// club's own cave fields hold for every cave, not only for the ones a form made.
    /// </summary>
    public async Task<Feature> CreateCaveAsync(
        Feature feature, Cave cave, IReadOnlyList<ParentSpec> parents, CancellationToken ct = default)
    {
        feature.Kind = FeatureKind.Cave;
        feature.Category = FeatureCategory.Underground;
        var caveType = await CaveTypeAsync(ct);
        feature.FeatureTypeId = caveType.Id;
        await ValidatePropertiesAsync(feature, caveType, ct);
        cave.Id = feature.Id;
        db.Features.Add(feature);
        db.Caves.Add(cave);
        db.Entry(cave).Property("Kind").CurrentValue = FeatureKind.Cave;
        await SetParentsCoreAsync(feature.Id, parents, ct, featureIsNew: true);
        return feature;
    }

    /// <summary>
    /// Creates an entrance under its cave. The structural cave FK and the primary
    /// containment edge are the same fact — this is the only place both are written.
    /// Owner and caving-group binding default from the cave (a creation-time default,
    /// editable afterwards — never re-synced); visibility starts Private because
    /// read-time inheritance over the ancestor chain is what shows the child.
    /// </summary>
    public async Task<Feature> CreateEntranceAsync(
        Feature feature, CaveEntrance entrance, CancellationToken ct = default)
    {
        feature.Kind = FeatureKind.CaveEntrance;
        feature.Category = FeatureCategory.Surface;
        if (feature.Geom is not Point)
        {
            throw new FeatureWriteException("feature.geometry_invalid", ["an entrance carries a point geometry"]);
        }

        entrance.Id = feature.Id;
        await InheritCaveBindingAsync(feature, entrance.CaveFeatureId, ct);
        db.Features.Add(feature);
        db.CaveEntrances.Add(entrance);
        db.Entry(entrance).Property("Kind").CurrentValue = FeatureKind.CaveEntrance;
        await SetParentsCoreAsync(
            feature.Id, [new ParentSpec(entrance.CaveFeatureId, IsPrimary: true)], ct, featureIsNew: true);
        await SyncCaveMirrorAsync(entrance.CaveFeatureId, ct);
        return feature;
    }

    /// <summary>
    /// Writes a centerline of a cave. The first centerline of a cave becomes its default — its
    /// shape, and with it the current mark of the model it was read out of — unless
    /// <paramref name="firstBecomesDefault"/> is false, for a centerline whose model must not take
    /// that mark by the route that wrote it.
    /// </summary>
    public async Task<Feature> CreateCenterlineAsync(
        Feature feature, Centerline centerline, bool firstBecomesDefault = true, CancellationToken ct = default)
    {
        feature.Kind = FeatureKind.Centerline;
        feature.Category = FeatureCategory.Underground;
        if (feature.Geom is not MultiLineString)
        {
            throw new FeatureWriteException("feature.geometry_invalid", ["a centerline carries a MultiLineString geometry"]);
        }

        centerline.Id = feature.Id;
        // The first centerline of a cave becomes the cave's shape.
        centerline.IsDefault = centerline.IsDefault
            || (firstBecomesDefault
                && !await db.Centerlines.AnyAsync(c => c.CaveFeatureId == centerline.CaveFeatureId, ct)
                && !db.Centerlines.Local.Any(c => c.CaveFeatureId == centerline.CaveFeatureId));
        if (centerline.IsDefault)
        {
            await ClearDefaultCenterlineAsync(centerline.CaveFeatureId, exceptId: feature.Id, ct);
            // The cave's shape and the survey its figures are measured over are one choice: a
            // centerline read out of a survey model that becomes the shape makes that model the
            // cave's current line plot.
            await SurveyModelCurrency.FollowDefaultCenterlineAsync(db, centerline, ct);
        }

        await InheritCaveBindingAsync(feature, centerline.CaveFeatureId, ct);
        db.Features.Add(feature);
        db.Centerlines.Add(centerline);
        db.Entry(centerline).Property("Kind").CurrentValue = FeatureKind.Centerline;
        await SetParentsCoreAsync(
            feature.Id, [new ParentSpec(centerline.CaveFeatureId, IsPrimary: true)], ct, featureIsNew: true);
        return feature;
    }

    // ---------- aggregate invariants ----------

    /// <summary>
    /// Replaces a feature's containment edges. DAG rules: no cycles, no self-edges, at
    /// most one primary edge (required when any edge exists), and no empty list for a kind
    /// that only exists inside a containing feature. Recomputes the closure for the
    /// feature's whole subtree.
    /// </summary>
    public async Task SetParentsAsync(Guid featureId, IReadOnlyList<ParentSpec> parents, CancellationToken ct = default)
    {
        // An entrance and a centreline stay under their own cave and nowhere else, because the
        // cave releases their position on its own exact-view decision (its point is the main
        // entrance's; its survey figures are the centreline's). See HasFixedParent.
        var kind = await db.Features.Where(f => f.Id == featureId).Select(f => (FeatureKind?)f.Kind).FirstOrDefaultAsync(ct);
        if (kind is { } fixedKind && FeatureHierarchyRules.HasFixedParent(fixedKind))
        {
            var caveId = fixedKind == FeatureKind.CaveEntrance
                ? await db.CaveEntrances.Where(e => e.Id == featureId).Select(e => e.CaveFeatureId).FirstOrDefaultAsync(ct)
                : await db.Centerlines.Where(c => c.Id == featureId).Select(c => c.CaveFeatureId).FirstOrDefaultAsync(ct);
            if (!FeatureHierarchyRules.IsFixedParentSet([.. parents.Select(p => (p.ParentId, p.IsPrimary))], caveId))
            {
                throw new FeatureWriteException("feature.parent_fixed",
                    ["an entrance or a centreline sits under its own cave, as its one primary parent, and nowhere else"]);
            }
        }

        // Replacing the edges with none is the third door to a shape that creation and update
        // already refuse: a kind meaningless outside a container, left with no container.
        //
        // It is not a cosmetic breach of the vocabulary. Protection is inherited along
        // containment and along nothing else, so a row with no ancestors inherits from nothing:
        // a place whose exact position was governed by the protected cave above it becomes
        // readable at full precision by every caller who can see the row at all. The account
        // able to do this is the row's own owner — which, for anything an app uploaded, is the
        // uploading account by construction — so it is a door the subject of the protection
        // does not hold the key to. Guarded here rather than in the one endpoint that calls
        // this today, so a later caller inherits the refusal instead of having to remember it.
        //
        // Read this for exactly what it is: it closes the empty list, and only that. Moving the
        // same row to a different container it is allowed to name has the same effect on what it
        // inherits, and is still permitted — the exact-view check the endpoint makes is
        // satisfied by ownership, so a row's owner can re-root it out from under somebody else's
        // protected cave. Closing that means deciding that owning a row is not enough to move it
        // out of a protection root one does not otherwise hold, which is a change to the
        // protection model and not to this guard. Anyone reading this line as coverage of it
        // would be reading it wrong.
        if (parents.Count == 0)
        {
            var featureTypeId = await db.Features
                .Where(f => f.Id == featureId)
                .Select(f => f.FeatureTypeId)
                .FirstOrDefaultAsync(ct);

            // Entrances and centrelines name no feature type, and a cave's type needs no parent,
            // so neither is refused here. That is no licence to re-root anything freely: an
            // entrance or a centreline never reaches this line — an empty list is not its one
            // edge to its own cave, and is refused above.
            if (featureTypeId is not null)
            {
                var requiredKind = await db.FeatureTypes
                    .Where(t => t.Id == featureTypeId.Value && t.RequiresParent)
                    .Select(t => t.Code)
                    .FirstOrDefaultAsync(ct);
                if (requiredKind is not null)
                {
                    throw new FeatureWriteException("feature.parent_required",
                        [$"kind '{requiredKind}' only exists inside a containing feature"]);
                }
            }
        }

        var old = await db.FeatureHierarchyEdges.Where(e => e.ChildId == featureId).ToListAsync(ct);
        db.FeatureHierarchyEdges.RemoveRange(old);
        await SetParentsCoreAsync(featureId, parents, ct);
    }

    /// <summary>Flips a protection root and restamps effective protection over its subtree.</summary>
    public async Task SetLocationProtectedAsync(Guid featureId, bool value, CancellationToken ct = default)
    {
        var feature = await FeatureByIdAsync(featureId, ct)
            ?? throw new FeatureWriteException("feature.not_found", [$"feature {featureId} does not exist"]);
        feature.LocationProtected = value;
        await RecomputeDerivedStateAsync([featureId], ct);
    }

    /// <summary>
    /// Marks a valid entrance as the cave's main one and refreshes the cave mirror
    /// (entrance count + the cave feature's representative point).
    /// </summary>
    public async Task SetMainEntranceAsync(Guid caveFeatureId, Guid entranceFeatureId, CancellationToken ct = default)
    {
        await HoldCaveAsync(caveFeatureId, ct);
        var entrances = await EntrancesOfCaveAsync(caveFeatureId, ct);
        if (entrances.All(e => e.Id != entranceFeatureId))
        {
            throw new FeatureWriteException("entrance.not_of_cave", ["the entrance does not belong to the cave"]);
        }

        foreach (var e in entrances)
        {
            e.IsMain = e.Id == entranceFeatureId;
        }

        await SyncCaveMirrorAsync(caveFeatureId, ct);
    }

    /// <summary>
    /// Deletes a feature by the rule of its kind — the one entry point every delete request
    /// goes through, whichever address it came in at. Does nothing when the id names no live
    /// feature. Audit rows ride the context: the caller saves.
    /// </summary>
    /// <remarks>
    /// A feature can be deleted at its kind's own address and at the uniform feature address,
    /// and a kind with side effects must not lose them at either door. A centerline hands the
    /// cave's shape on before it goes (<see cref="DeleteCenterlineAsync"/>); an entrance leaves
    /// the cave's entrance count and representative point to be recomputed without it. Every
    /// other kind, caves included, is one soft delete over its containment subtree: a cave's
    /// centerlines keep their flags because they go, and come back, with the cave.
    /// </remarks>
    public async Task DeleteFeatureAsync(Guid featureId, CancellationToken ct = default)
    {
        var target = await db.Features.AsNoTracking()
            .Where(f => f.Id == featureId)
            .Select(f => new { f.Kind, CaveId = f.Entrance != null ? f.Entrance.CaveFeatureId : (Guid?)null })
            .FirstOrDefaultAsync(ct);
        switch (target?.Kind)
        {
            case null:
                return;
            case FeatureKind.Centerline:
                await DeleteCenterlineAsync(featureId, ct);
                return;
            case FeatureKind.CaveEntrance:
                await SoftDeleteAsync(featureId, ct);
                if (target.CaveId is { } caveId)
                {
                    await SyncCaveMirrorAsync(caveId, ct);
                }

                return;
            default:
                await SoftDeleteAsync(featureId, ct);
                return;
        }
    }

    /// <summary>
    /// Retires a centerline: hands the cave's shape on to another one if this was it, then
    /// soft-deletes it. Does nothing when the id names no centerline that still exists.
    /// </summary>
    /// <remarks>
    /// One home for the rule, because a centerline is removed by two different requests — a person
    /// deleting the centerline, and a person deleting the survey model it was read out of — and the
    /// half that is easy to forget is the flag. Deletion is soft, and the one-default-per-cave
    /// uniqueness does not know about it: the flag has to come off the departing row, and be
    /// committed, before any other row can take it, or the next centerline of that cave collides
    /// with a row nobody can see. A cave whose last centerline goes simply has no shape until
    /// another arrives.
    /// </remarks>
    public async Task DeleteCenterlineAsync(Guid centerlineFeatureId, CancellationToken ct = default)
    {
        var centerline = await db.Centerlines.FirstOrDefaultAsync(c => c.Id == centerlineFeatureId, ct);
        if (centerline is null)
        {
            return;
        }

        if (centerline.IsDefault)
        {
            centerline.IsDefault = false;
            await db.SaveChangesAsync(ct);

            var successor = await db.Centerlines
                .Where(c => c.CaveFeatureId == centerline.CaveFeatureId && c.Id != centerlineFeatureId)
                .OrderBy(c => c.Feature.CreatedAt)
                .Select(c => c.Id)
                .FirstOrDefaultAsync(ct);
            if (successor != Guid.Empty)
            {
                await SetDefaultCenterlineAsync(successor, ct);
            }
        }

        await SoftDeleteAsync(centerlineFeatureId, ct);
    }

    /// <summary>Marks a centerline as the cave's current shape (exactly one per cave).</summary>
    public async Task SetDefaultCenterlineAsync(Guid centerlineFeatureId, CancellationToken ct = default)
    {
        var centerline = await db.Centerlines.FirstAsync(c => c.Id == centerlineFeatureId, ct);
        await ClearDefaultCenterlineAsync(centerline.CaveFeatureId, exceptId: centerlineFeatureId, ct);
        centerline.IsDefault = true;
        // And the survey it was read out of, when it was read out of one, becomes the one the
        // cave's figures are measured over — so the map and the numbers never describe two
        // different surveys of one cave.
        await SurveyModelCurrency.FollowDefaultCenterlineAsync(db, centerline, ct);
    }

    /// <summary>
    /// Makes a survey model the current one of its kind for its cave, and — for a line plot — the
    /// centerline read out of it the cave's default, whatever was the default before. The caller
    /// has checked that the model has finished; the caller saves, inside its own transaction.
    /// </summary>
    /// <remarks>
    /// One home for a choice made in two places: by somebody on the cave's page, and by the reading
    /// of a model its uploader asked to have chosen once read. The centerline is looked at even
    /// when the model already holds the mark, so that choosing the holder again repairs a shape that
    /// had drifted from it.
    /// </remarks>
    public async Task MakeSurveyModelCurrentAsync(SurveyModel model, CancellationToken ct = default)
    {
        if (!model.IsCurrent)
        {
            await SurveyModelCurrency.MakeCurrentAsync(db, model, ct);
        }

        var own = await db.Centerlines
            .Where(c => c.SurveyModelId == model.Id)
            .OrderBy(c => c.Source == CenterlineSource.Extracted ? 0 : 1).ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.IsDefault })
            .ToListAsync(ct);
        if (own.Count > 0 && !own.Any(c => c.IsDefault))
        {
            await SetDefaultCenterlineAsync(own[0].Id, ct);
        }
    }

    /// <summary>
    /// Refreshes the cave's derived mirror: entrance count and the representative point
    /// (main entrance's geometry, Z included). Call after any entrance change.
    /// </summary>
    public async Task SyncCaveMirrorAsync(Guid caveFeatureId, CancellationToken ct = default)
    {
        await HoldCaveAsync(caveFeatureId, ct);
        var caveFeature = await FeatureByIdAsync(caveFeatureId, ct)
            ?? throw new FeatureWriteException("cave.not_found", [$"cave feature {caveFeatureId} does not exist"]);
        var cave = db.Caves.Local.FirstOrDefault(c => c.Id == caveFeatureId)
            ?? await db.Caves.IgnoreQueryFilters().FirstAsync(c => c.Id == caveFeatureId, ct);

        var entrances = await EntrancesOfCaveAsync(caveFeatureId, ct);
        cave.EntranceCount = entrances.Count;

        // Two writers that each add a cave's first entrance both make theirs the main one, each
        // before it can see the other's. The second to arrive here, holding the cave, sees both and
        // leaves one: the entrance this write is adding keeps the role, because marking a new
        // entrance main is what its writer asked for — the same answer as a later move of the main
        // entrance, and callers read the flag back after this to finish the move. Between stored
        // rows the older keeps it, the rule that makes a cave's first entrance its main one.
        var mains = entrances.Where(e => e.IsMain).ToList();
        if (mains.Count > 1)
        {
            var ranked = new List<(CaveEntrance Entrance, bool Pending, DateTimeOffset CreatedAt)>();
            foreach (var candidate in mains)
            {
                var pending = db.Entry(candidate).State == EntityState.Added;
                var created = pending ? DateTimeOffset.MaxValue : (await FeatureByIdAsync(candidate.Id, ct))?.CreatedAt;
                ranked.Add((candidate, pending, created ?? DateTimeOffset.MaxValue));
            }

            var keeper = ranked.OrderByDescending(r => r.Pending).ThenBy(r => r.CreatedAt).ThenBy(r => r.Entrance.Id).First().Entrance;
            foreach (var other in mains.Where(e => e.Id != keeper.Id))
            {
                other.IsMain = false;
            }
        }

        // A cave that has entrances always has exactly one main: it is the cave's anchor
        // on the map and what the detail pages label. Deleting the main entrance, or
        // demoting it, would otherwise leave the cave with none — silently, because the
        // representative point below falls back to any entrance and the cave keeps
        // plotting. The oldest survivor takes over, the same rule that makes a cave's
        // first entrance its main one; ordering by creation keeps the choice stable.
        var main = entrances.FirstOrDefault(e => e.IsMain);
        if (main is null && entrances.Count > 0)
        {
            var dated = new List<(CaveEntrance Entrance, DateTimeOffset CreatedAt)>();
            foreach (var entrance in entrances)
            {
                var feature = await FeatureByIdAsync(entrance.Id, ct);
                dated.Add((entrance, feature?.CreatedAt ?? DateTimeOffset.MaxValue));
            }

            main = dated.OrderBy(d => d.CreatedAt).ThenBy(d => d.Entrance.Id).First().Entrance;
            main.IsMain = true;
        }

        caveFeature.Geom = main is null ? null : (await FeatureByIdAsync(main.Id, ct))?.Geom;
    }

    /// <summary>
    /// Holds the cave's row for the rest of the caller's transaction before its entrances are
    /// read, so that the mirror is worked out from what every earlier writer of the cave
    /// committed.
    /// </summary>
    /// <remarks>
    /// The mirror is a read of the cave's entrances followed by a write of the cave, and two
    /// writers adding or removing entrances of one cave at the same moment each read the other's
    /// change as not yet there: the second to save then wrote the count it had worked out without
    /// the first's entrance, and a cave of three entrances listed two. Holding the row makes the
    /// second wait for the first to commit and read again. It can only hold for as long as a
    /// transaction lasts, so outside one — where the read and the save are separate statements
    /// anyway — nothing is held. Tracked copies of the cave read before the hold are read again
    /// under it, so a column worked out to the value the stale copy had is still written.
    /// </remarks>
    private async Task HoldCaveAsync(Guid caveFeatureId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            return;
        }

        await CaveMirrorSql.LockCaveAsync(db, caveFeatureId, ct);
        foreach (var entry in db.ChangeTracker.Entries()
                     .Where(e => e.State == EntityState.Unchanged
                         && ((e.Entity is Feature f && f.Id == caveFeatureId)
                             || (e.Entity is Cave c && c.Id == caveFeatureId)))
                     .ToList())
        {
            await entry.ReloadAsync(ct);
        }
    }

    /// <summary>
    /// Validates properties against the feature's kind schema and stamps the schema
    /// version. Kinds without a schema accept any JSON object.
    /// </summary>
    public async Task ValidatePropertiesAsync(Feature feature, CancellationToken ct = default)
    {
        var featureType = feature.FeatureTypeId is null
            ? null
            : await db.FeatureTypes.FirstOrDefaultAsync(t => t.Id == feature.FeatureTypeId, ct);
        await ValidatePropertiesAsync(feature, featureType, ct);
    }

    // ---------- values put back from the history ----------

    /// <summary>
    /// The type of a column of the feature aggregate — the feature row or its cave or entrance row —
    /// by the name the history records it under, or null when neither row has one by that name.
    /// </summary>
    public Type? FieldType(Feature feature, string field) =>
        AggregateRowHolding(feature, field) is { } row ? db.Entry(row).Property(field).Metadata.ClrType : null;

    /// <summary>The current value of a column of the feature aggregate, by its recorded name; null when there is none.</summary>
    public object? FieldValue(Feature feature, string field) =>
        AggregateRowHolding(feature, field) is { } row ? db.Entry(row).Property(field).CurrentValue : null;

    /// <summary>Whether a column of the feature aggregate holds a JSON document (compared by content, not by text).</summary>
    public bool IsDocumentField(Feature feature, string field) =>
        AggregateRowHolding(feature, field) is { } row
        && string.Equals(db.Entry(row).Property(field).Metadata.GetColumnType(), "jsonb", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Writes values taken out of the history back onto a feature, as an ordinary edit would: the
    /// entrance point keeps its altitude as its Z, the cave's main entrance and its point follow,
    /// and a property document is validated against the kind's schema. The caller has decided
    /// which fields the person may have put back (permission, exact view, what their history
    /// shows); the caller saves.
    /// </summary>
    /// <param name="feature">The tracked feature, with its cave or entrance row loaded.</param>
    /// <param name="values">Decoded values by recorded field name; every one must name a column of the aggregate.</param>
    public async Task ApplyHistoricalValuesAsync(
        Feature feature, IReadOnlyDictionary<string, object?> values, CancellationToken ct = default)
    {
        foreach (var (field, value) in values)
        {
            if (field == nameof(CaveEntrance.IsMain))
            {
                continue; // promotion and demotion go through the main-entrance rule below
            }

            var row = AggregateRowHolding(feature, field)
                ?? throw new FeatureWriteException("history.field_unknown", [$"no column {field} on this feature"]);
            db.Entry(row).Property(field).CurrentValue = value;
        }

        if (feature.Entrance is { } entrance)
        {
            // The entrance point carries the altitude as its Z, exactly as the edit form stores it,
            // so the map and the attribute cannot disagree after one of them is put back alone.
            if ((values.ContainsKey(nameof(Feature.Geom)) || values.ContainsKey(nameof(CaveEntrance.Altitude)))
                && feature.Geom is Point point)
            {
                Coordinate coordinate = entrance.Altitude is { } altitude
                    ? new CoordinateZ(point.X, point.Y, (double)altitude)
                    : new Coordinate(point.X, point.Y);
                feature.Geom = new Point(coordinate) { SRID = 4326 };
            }

            if (values.TryGetValue(nameof(CaveEntrance.IsMain), out var main) && main is true && !entrance.IsMain)
            {
                await SetMainEntranceAsync(entrance.CaveFeatureId, entrance.Id, ct);
            }
            else
            {
                if (values.TryGetValue(nameof(CaveEntrance.IsMain), out var demoted) && demoted is false)
                {
                    entrance.IsMain = false;
                }

                await SyncCaveMirrorAsync(entrance.CaveFeatureId, ct);
            }
        }

        if (values.ContainsKey(nameof(Feature.Properties)))
        {
            await ValidatePropertiesAsync(feature, ct);
        }
    }

    // The row of the aggregate a recorded field lives on. Names cannot collide between the two:
    // one id has exactly one kind, and the history merges the two rows under that rule.
    private object? AggregateRowHolding(Feature feature, string field)
    {
        if (db.Entry(feature).Metadata.FindProperty(field) is { } own && !own.IsShadowProperty())
        {
            return feature;
        }

        object? subtype = (object?)feature.Cave ?? feature.Entrance;
        return subtype is not null && db.Entry(subtype).Metadata.FindProperty(field) is { } sub && !sub.IsShadowProperty()
            ? subtype
            : null;
    }

    // ---------- lifecycle ----------

    /// <summary>Soft-deletes a feature and its whole containment subtree (one shared stamp, so restore can undo exactly this deletion).</summary>
    public async Task<DateTimeOffset> SoftDeleteAsync(Guid featureId, CancellationToken ct = default)
    {
        var stamp = DateTimeOffset.UtcNow;
        var subtree = await SubtreeIdsAsync(featureId, ct);
        var stamped = await db.Features.IgnoreQueryFilters()
            .Where(f => subtree.Contains(f.Id) && f.DeletedAt == null)
            .Select(f => new { f.Id, f.Kind })
            .ToListAsync(ct);
        await db.Features.IgnoreQueryFilters()
            .Where(f => subtree.Contains(f.Id) && f.DeletedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.DeletedAt, stamp), ct);

        // ExecuteUpdate bypasses the audit interceptor; deletion events are forensics
        // the timeline must keep, so the rows are written here (caller's SaveChanges).
        db.Set<AuditEntry>().AddRange(stamped.Select(f => new AuditEntry
        {
            UserId = currentUser.UserId,
            Action = AuditActions.Deleted,
            EntityType = FeatureAudit.TypeName(f.Kind),
            EntityId = f.Id.ToString(),
        }));
        return stamp;
    }

    /// <summary>
    /// Restores the rows stamped by one soft deletion (children deleted earlier stay deleted),
    /// and answers how many rows came back. Does nothing to a feature that is not deleted, nor to
    /// one that is gone for good.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Refused while anything containing the feature is deleted.</b> Deleting stamps a whole
    /// subtree, so nothing live ever sits under something deleted, and reads lean on that: a row
    /// inherits its audience from the rows containing it, and the read filter leaves a deleted
    /// container out of that chain. A row put back beneath one would be reachable by its own
    /// address and inherit from nothing. Guarded here rather than in the route that calls this,
    /// so that a later caller inherits the refusal instead of having to remember it.
    /// </para>
    /// <para>
    /// The write lands at once and its audit rows ride the caller's save, as the delete's do. A
    /// caller that needs the two to stand or fall together — or that wants to look again, after
    /// the write, at whether a container was deleted in the same instant
    /// (<see cref="HasDeletedContainerAsync"/>) — opens a transaction around both.
    /// </para>
    /// <para>
    /// The rows that come back are marked as written now. A device that keeps a copy of the
    /// archive was sent their removal, and reads onwards from the moment of the last change it
    /// holds: left with the write time they had before the delete, the restored rows would sit
    /// behind that moment for ever and the device would never be handed them again.
    /// </para>
    /// </remarks>
    public async Task<int> RestoreAsync(Guid featureId, CancellationToken ct = default)
    {
        var target = await db.Features.IgnoreQueryFilters()
            .Where(f => f.Id == featureId)
            .Select(f => new { f.DeletedAt, f.Kind })
            .FirstOrDefaultAsync(ct);
        if (target?.DeletedAt is not { } stamp)
        {
            return 0;
        }

        if (await HasDeletedContainerAsync(featureId, ct))
        {
            throw new FeatureWriteException(FeatureDeletionRules.ContainerDeletedCode,
                ["something containing this feature is deleted, and has to be restored first"]);
        }

        var subtree = await SubtreeIdsAsync(featureId, ct);
        var restored = await db.Features.IgnoreQueryFilters()
            .Where(f => subtree.Contains(f.Id) && f.DeletedAt == stamp)
            .Select(f => new { f.Id, f.Kind })
            .ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        await db.Features.IgnoreQueryFilters()
            .Where(f => subtree.Contains(f.Id) && f.DeletedAt == stamp)
            .ExecuteUpdateAsync(
                s => s.SetProperty(f => f.DeletedAt, (DateTimeOffset?)null).SetProperty(f => f.UpdatedAt, now),
                ct);

        db.Set<AuditEntry>().AddRange(restored.Select(f => new AuditEntry
        {
            UserId = currentUser.UserId,
            Action = AuditActions.Updated,
            EntityType = FeatureAudit.TypeName(f.Kind),
            EntityId = f.Id.ToString(),
            Changes = /*lang=json,strict*/ """{"DeletedAt":{"old":"deleted","new":null}}""",
        }));

        if (target.Kind == FeatureKind.CaveEntrance)
        {
            await RejoinCaveAsync(featureId, ct);
        }

        return restored.Count;
    }

    /// <summary>
    /// Whether anything containing the feature — over every containment path — is deleted.
    /// </summary>
    public async Task<bool> HasDeletedContainerAsync(Guid featureId, CancellationToken ct = default)
    {
        var containers = await db.FeatureAncestors
            .Where(a => a.FeatureId == featureId && a.AncestorId != featureId)
            .Select(a => a.AncestorId)
            .ToListAsync(ct);
        return containers.Count > 0
            && await db.Features.IgnoreQueryFilters()
                .AnyAsync(f => containers.Contains(f.Id) && f.DeletedAt != null, ct);
    }

    /// <summary>
    /// Puts an entrance that was deleted on its own back among its cave's entrances.
    /// </summary>
    /// <remarks>
    /// Deleting a cave's main entrance hands the role to another one and leaves the flag on the
    /// row that went, where nothing could see it. Back among the others it would make two mains
    /// of one cave, and which of them anchored the cave on the map would be an accident of row
    /// order. The entrance that took over keeps the role: it is what the cave has been drawn at
    /// since, and somebody restoring an entrance is not thereby asking to move the cave. An
    /// entrance that comes back to a cave with no main one left keeps its flag, or is given the
    /// role by the mirror's own rule.
    /// </remarks>
    private async Task RejoinCaveAsync(Guid entranceFeatureId, CancellationToken ct)
    {
        var entrance = db.CaveEntrances.Local.FirstOrDefault(e => e.Id == entranceFeatureId)
            ?? await db.CaveEntrances.IgnoreQueryFilters().FirstAsync(e => e.Id == entranceFeatureId, ct);
        var entrances = await EntrancesOfCaveAsync(entrance.CaveFeatureId, ct);
        if (entrance.IsMain && entrances.Any(e => e.Id != entranceFeatureId && e.IsMain))
        {
            entrance.IsMain = false;
        }

        await SyncCaveMirrorAsync(entrance.CaveFeatureId, ct);
    }

    /// <summary>
    /// Removes one deletion for good if everything in it was deleted at or before the cut-off and
    /// nothing keeps it (<see cref="FeatureRetention.HeldAsync"/>), and answers whether it did.
    /// The caller holds the transaction, saves and commits it, and rolls it back on a false.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The hierarchy lock first, before any row, as everything takes it that moves a feature,
    /// protects one or restores one: from here to the end of the transaction nothing is put inside
    /// this deletion, and nothing in it becomes protected.
    /// </para>
    /// <para>
    /// Then the claim: a write that changes nothing, to every row the removal would take, under the
    /// condition that made it due. The removal itself takes the whole containment subtree whatever
    /// state it is in, so one row that is not claimed, standing or deleted since, keeps all of it.
    /// </para>
    /// </remarks>
    public async Task<bool> PurgeDeletionAsync(Guid featureId, DateTimeOffset cutoff, CancellationToken ct = default)
    {
        await HoldHierarchyAsync(ct);
        var subtree = await SubtreeIdsAsync(featureId, ct);
        var claimed = await db.Features.IgnoreQueryFilters()
            .Where(f => subtree.Contains(f.Id) && f.DeletedAt != null && f.DeletedAt <= cutoff)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.DeletedAt, f => f.DeletedAt), ct);
        if (claimed != subtree.Count || (await FeatureRetention.HeldAsync(db, subtree, ct)).Count > 0)
        {
            return false;
        }

        // Answers no stored files here: only what a repository wrote for a cave has any, and a cave a
        // repository still writes for is kept above.
        await PurgeAsync(featureId, ct);
        return true;
    }

    /// <summary>
    /// Hard-deletes a subtree. An explicit, audited operation (the admin purge job path)
    /// — never a side effect: FK cascades clean subtype rows, edges, closure, links,
    /// shares, feature attachments/taggings and cave satellites. Saves once, for the access
    /// rules, before the delete statement, so the caller holds the transaction.
    /// </summary>
    /// <returns>The stored files that went with it, whose bytes the caller drops once it has committed.</returns>
    public async Task<IReadOnlyList<StoredFile>> PurgeAsync(Guid featureId, CancellationToken ct = default)
    {
        var subtree = await SubtreeIdsAsync(featureId, ct);

        // The rules anchored on these features restrict their delete by foreign key, and the
        // statement below never passes through the change tracker, so the rule that takes them
        // with a row removed for good is asked here and saved first — through the audit trail.
        await AccessAnchorCleanup.RemoveRowsNamingAsync(db, typeof(Feature), subtree, ct);

        // A map sheet or a vector layer tied to a cave is that cave's drawing or outline, and the tie is
        // a plain column the purge leaves in place: what a repository wrote for these caves goes with
        // them, and anything else tied to them stays tied to a cave that no longer exists — shown to
        // full administrators alone — rather than untied and shown whole to its audience.
        var gone = await Geodata.CaveTies.RemoveWrittenForAsync(db, subtree, ct);

        // The survey models go by foreign key, and what names one by kind and id does not.
        var models = await db.SurveyModels.IgnoreQueryFilters()
            .Where(m => subtree.Contains(m.CaveFeatureId)).Select(m => m.Id).ToListAsync(ct);
        await PolymorphicRowCleanup.RemoveRowsPointingAtAsync(db, AttachedEntityType.SurveyModel, models, ct);
        var memberships = await db.ResLinkMembers.IgnoreQueryFilters()
            .Where(m => m.FeatureId != null && subtree.Contains(m.FeatureId.Value))
            .Select(m => new { m.ResLinkId, m.IsMain })
            .ToListAsync(ct);
        await db.SaveChangesAsync(ct);

        var purged = await db.Features.IgnoreQueryFilters()
            .Where(f => subtree.Contains(f.Id))
            .Select(f => new { f.Id, f.Kind, f.Name })
            .ToListAsync(ct);

        // What the cascades take with each of them, asked while it is still there.
        var featureType = db.Model.FindEntityType(typeof(Feature))!;
        await CascadeHistory.StageAsync(
            db,
            [.. purged.Select(f => new CascadeHistory.Root(featureType, f.Id, FeatureAudit.TypeName(f.Kind), f.Id.ToString()))],
            wait: true,
            ct);
        await db.Features.IgnoreQueryFilters()
            .Where(f => subtree.Contains(f.Id))
            .ExecuteDeleteAsync(ct);

        // The memberships went with the features. A relation left with one end is a thing no
        // surface offers, so it ends here as it does when any other record is removed.
        await PolymorphicRowCleanup.EndRelationsLeftBareAsync(
            db,
            [.. memberships.Select(m => m.ResLinkId).Distinct()],
            [.. memberships.Where(m => m.IsMain).Select(m => m.ResLinkId).Distinct()],
            ct);

        db.Set<AuditEntry>().AddRange(purged.Select(f => new AuditEntry
        {
            UserId = currentUser.UserId,
            Action = AuditActions.Deleted,
            EntityType = FeatureAudit.TypeName(f.Kind),
            EntityId = f.Id.ToString(),
            Changes = System.Text.Json.JsonSerializer.Serialize(
                new Dictionary<string, Dictionary<string, object?>>
                {
                    ["Name"] = new() { ["old"] = f.Name, ["new"] = null },
                    ["Purged"] = new() { ["old"] = null, ["new"] = true },
                }),
        }));
        return gone;
    }

    // ---------- derived-state recomputation (the verifier re-checks all of this) ----------

    /// <summary>
    /// Recomputes closure rows, ancestor arrays and effective protection for every
    /// feature whose ancestry can be affected by the touched features — i.e. their
    /// containment subtrees.
    /// </summary>
    /// <summary>
    /// Collects the ids a bulk creation touches instead of recomputing after each one, until
    /// <see cref="FlushDerivedStateAsync"/> runs the whole set in a single pass.
    /// </summary>
    /// <remarks>
    /// The recompute reads the entire edge table and walks every tracked feature, so doing it per
    /// row costs the square of the batch: a confirmed import of four thousand rows spent most of
    /// twenty-five minutes recomputing state that only its last pass could get right anyway.
    /// <para>
    /// Deferring is equivalent rather than approximate, and only because nothing between reads
    /// what it writes: <c>AncestorIds</c> and <c>IsProtectedEffective</c> are written here and
    /// read by no other method of this service. If that ever stops being true, this has to go —
    /// the failure would be a feature whose protection is briefly wrong, which is the one kind of
    /// wrong this application exists to prevent.
    /// </para>
    /// </remarks>
    private HashSet<Guid>? deferredDerivedState;

    public void BeginDeferredDerivedState() => deferredDerivedState ??= [];

    /// <summary>
    /// Takes, for the rest of the surrounding transaction, the lock every derivation of hierarchy
    /// state takes — for a transaction that may create a feature, move one or change a protection,
    /// at its start, before it locks any feature row.
    /// </summary>
    /// <remarks>
    /// The derivation takes the lock itself, but only when it runs, and by then the transaction
    /// usually holds its own row: an edit's version hold, an entrance's cave. A protection switched
    /// on above that row by a transaction that already holds the lock then waits for the row while
    /// the row's holder waits for the lock, and the database aborts one of them. Taken first, the
    /// lock is always waited for before any row, so the second of the two simply waits.
    /// </remarks>
    public Task HoldHierarchyAsync(CancellationToken ct = default) => HierarchyLockSql.TakeAsync(db, ct);

    /// <summary>
    /// Opens a transaction for a creation that would otherwise save on its own, unless one is
    /// already open, and takes the hierarchy lock at its start. The lock held only for the
    /// statement that takes it protects nothing: a protection switched on above the new row could
    /// read the containment edges before the new row's edge commits, and the new row would be
    /// stored unprotected under a protected area.
    /// </summary>
    public async Task<HierarchyWrite> BeginHierarchyWriteAsync(CancellationToken ct = default)
    {
        var owned = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            await HierarchyLockSql.TakeAsync(db, ct);
        }
        catch
        {
            if (owned is not null)
            {
                await owned.DisposeAsync();
            }

            throw;
        }

        return new HierarchyWrite(owned);
    }

    /// <summary>Runs the deferred recompute, once, for everything collected since it began.</summary>
    public async Task FlushDerivedStateAsync(CancellationToken ct = default)
    {
        var touched = deferredDerivedState;
        deferredDerivedState = null;
        if (touched is { Count: > 0 })
        {
            await RecomputeDerivedStateAsync(touched, ct);
        }
    }

    public async Task RecomputeDerivedStateAsync(IReadOnlyCollection<Guid> touched, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(touched);
        if (deferredDerivedState is not null)
        {
            deferredDerivedState.UnionWith(touched);
            return;
        }

        // Held before the edges and flags are read, so that a protection switched on, or a move
        // made, by a transaction committing beside this one is either seen here or sees what this
        // one stores — never neither, which is how rows came to be stored as unprotected under a
        // protected area.
        await HierarchyLockSql.TakeAsync(db, ct);
        var allEdges = await AllEdgesAsync(excludeChildId: null, ct);
        var parentsByChild = FeatureHierarchyRules.ParentsByChild(allEdges);
        var childrenByParent = FeatureHierarchyRules.ChildrenByParent(allEdges);

        var affected = new HashSet<Guid>();
        foreach (var id in touched)
        {
            affected.UnionWith(FeatureHierarchyRules.DescendantsOf(id, childrenByParent));
        }

        var ancestorSets = affected.ToDictionary(
            id => id,
            id => FeatureHierarchyRules.AncestorsOf(id, parentsByChild));

        // Protection flags of every id appearing in any ancestor set. Pending (tracked)
        // features override the database — an unsaved protection flip must count.
        var involved = ancestorSets.Values.SelectMany(s => s).ToHashSet();
        var protectedIds = (await db.Features.IgnoreQueryFilters()
                .Where(f => involved.Contains(f.Id) && f.LocationProtected)
                .Select(f => f.Id)
                .ToListAsync(ct))
            .ToHashSet();
        foreach (var local in db.Features.Local.Where(f => involved.Contains(f.Id)))
        {
            if (local.LocationProtected)
            {
                protectedIds.Add(local.Id);
            }
            else
            {
                protectedIds.Remove(local.Id);
            }
        }

        // Replace the affected features' closure rows — both the stored ones and any
        // pending rows an earlier recompute in this same unit of work queued.
        var oldClosure = await db.FeatureAncestors
            .Where(a => affected.Contains(a.FeatureId))
            .ToListAsync(ct);
        db.FeatureAncestors.RemoveRange(oldClosure);
        var pendingClosure = db.ChangeTracker.Entries<FeatureAncestor>()
            .Where(e => e.State == EntityState.Added && affected.Contains(e.Entity.FeatureId))
            .ToList();
        foreach (var pending in pendingClosure)
        {
            pending.State = EntityState.Detached;
        }

        db.FeatureAncestors.AddRange(ancestorSets.SelectMany(
            kv => kv.Value.Select(a => new FeatureAncestor { FeatureId = kv.Key, AncestorId = a })));

        // Stamp the affected features — database rows plus pending (unsaved) ones.
        var features = await db.Features.IgnoreQueryFilters()
            .Where(f => affected.Contains(f.Id))
            .ToListAsync(ct);
        var byId = features.ToDictionary(f => f.Id);
        foreach (var local in db.Features.Local.Where(f => affected.Contains(f.Id)))
        {
            byId[local.Id] = local;
        }

        var newlyProtected = new List<Guid>();
        foreach (var feature in byId.Values)
        {
            var ancestors = ancestorSets[feature.Id];
            var wasProtected = feature.IsProtectedEffective;
            feature.AncestorIds = [.. ancestors.OrderBy(a => a)];
            feature.IsProtectedEffective =
                FeatureHierarchyRules.IsProtectedEffective(ancestors, protectedIds.Contains);
            if (feature.IsProtectedEffective && !wasProtected && db.Entry(feature).State != EntityState.Added)
            {
                newlyProtected.Add(feature.Id);
            }
        }

        // A feature that has just become protected — by its own flag, by one set above it, or by
        // being moved under a protected area — takes the drawings a survey upload hung on it while
        // it was open down to their uploader, in this same unit of work. Only this direction:
        // lifting a protection widens nothing back.
        await SurveyUploadDocuments.NarrowOnProtectionAsync(db, newlyProtected, ct);

        // Nothing is done here about the write-ups already filed on the trips that were followed
        // in a cave this change has just protected. That is a known gap and it is open on
        // purpose: a write-up filed before the cave was protected can still name that cave's
        // stations to everybody who may read the trip, and protecting the cave does not take such
        // a copy back — the only way to remove it is to delete the filed copy. Withdrawing them
        // from here was built and then switched off as more machinery than it buys: the
        // protection can arrive by a cave's own flag or by one set anywhere above it, a filed
        // file records nothing about whether its layout ever printed a place, and the sweep had
        // to reach deleted trips and reports since taken off a log, so it withdrew files that
        // stated no place at all. The routine that does the withdrawing is kept where it was,
        // called by nothing, and the decision is to be looked at again. Live surfaces are
        // unaffected either way: each of them decides a place on every read, and a write-up filed
        // after this point reads the cave as it now stands.
    }

    // ---------- internals ----------

    /// <param name="featureIsNew">
    /// True when the row is being created rather than re-parented. It decides whether the cycle
    /// check needs the edge set at all: cycling means the proposed parent is, or descends from,
    /// this feature — and nothing descends from a feature that did not exist a moment ago. So for
    /// a creation the rule collapses to "a feature is not its own parent", which needs no data.
    /// The full check is kept, unchanged, for re-parenting, where it is not vacuous.
    /// </param>
    private async Task SetParentsCoreAsync(
        Guid featureId, IReadOnlyList<ParentSpec> parents, CancellationToken ct, bool featureIsNew = false)
    {
        if (parents.Count > 0 && parents.Count(p => p.IsPrimary) != 1)
        {
            throw new FeatureWriteException("feature.primary_parent", ["exactly one parent edge must be primary"]);
        }

        if (parents.Select(p => p.ParentId).Distinct().Count() != parents.Count)
        {
            throw new FeatureWriteException("feature.parent_duplicate", ["duplicate parent"]);
        }

        // Reading the whole edge table to check nothing is the single most expensive thing this
        // service did. It ran per created feature, and a confirmed import creates thousands in
        // one pass — so the cost grew with the square of the batch and a four-thousand-row file
        // took twenty-five minutes, nearly all of it here.
        if (parents.Count > 0)
        {
            if (featureIsNew)
            {
                foreach (var parent in parents.Where(parent => parent.ParentId == featureId))
                {
                    throw new FeatureWriteException("feature.hierarchy_cycle",
                        [$"parent {parent.ParentId} is (or descends from) the feature itself"]);
                }
            }
            else
            {
                // Cycle check against the edge set minus this child's edges (they are being replaced).
                // Held before the read: two moves that would each close the other's loop must not
                // both read the edges as they were before either committed.
                await HierarchyLockSql.TakeAsync(db, ct);
                var otherEdges = await AllEdgesAsync(excludeChildId: featureId, ct);
                var lookup = FeatureHierarchyRules.ParentsByChild(otherEdges);
                foreach (var parent in parents)
                {
                    if (FeatureHierarchyRules.WouldCreateCycle(parent.ParentId, featureId, lookup))
                    {
                        throw new FeatureWriteException("feature.hierarchy_cycle",
                            [$"parent {parent.ParentId} is (or descends from) the feature itself"]);
                    }
                }
            }
        }

        db.FeatureHierarchyEdges.AddRange(parents.Select(p => new FeatureHierarchyEdge
        {
            ParentId = p.ParentId,
            ChildId = featureId,
            IsPrimary = p.IsPrimary,
        }));

        await RecomputeDerivedStateAsync([featureId], ct);
    }

    private async Task ClearDefaultCenterlineAsync(Guid caveFeatureId, Guid exceptId, CancellationToken ct)
    {
        // One default per cave is a plain partial unique index, which PostgreSQL checks
        // per statement. Demoting and promoting as two tracked edits in the same flush
        // leaves the order to the change tracker — which sorts by primary key, not by
        // intent — so promoting a centerline whose id sorts below the current default
        // wrote the second flag while the first was still set and hit the index. Since
        // ids are time-ordered, that was exactly "go back to the earlier survey".
        // Clearing on its own statement means the flag is always free before it is taken.
        var demoted = await db.Centerlines
            .Where(c => c.CaveFeatureId == caveFeatureId && c.IsDefault && c.Id != exceptId)
            .Select(c => c.Id)
            .ToListAsync(ct);
        if (demoted.Count == 0)
        {
            return;
        }

        await db.Centerlines
            .Where(c => demoted.Contains(c.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDefault, false), ct);
        BulkWriteHistory.Updated(
            db,
            FeatureAudit.TypeName(FeatureKind.Centerline),
            demoted.Select(id => id.ToString()),
            new Dictionary<string, (object?, object?)> { [nameof(Centerline.IsDefault)] = (true, false) });
    }

    // A new entrance/centerline defaults its owner and caving-group binding from the
    // cave so nobody's reach shrinks (group-scoped rules match the binding, and the
    // cave's owner keeps the ownership arm on delegated children). This is a
    // creation-time default only — the columns are the child's own afterwards, and
    // visibility starts Private because the read-time cascade over the ancestor chain
    // is what makes a child visible exactly when its cave is.
    private async Task InheritCaveBindingAsync(Feature child, Guid caveFeatureId, CancellationToken ct)
    {
        var cave = await FeatureByIdAsync(caveFeatureId, ct)
            ?? throw new FeatureWriteException("cave.not_found", [$"cave feature {caveFeatureId} does not exist"]);
        child.OwnerUserId = cave.OwnerUserId;
        child.CavingGroupId = cave.CavingGroupId;
        child.Visibility = Visibility.Private;
    }

    private async Task<FeatureType> RequireFeatureTypeAsync(Feature feature, CancellationToken ct)
    {
        var featureType = feature.FeatureTypeId is null
            ? null
            : await db.FeatureTypes.FirstOrDefaultAsync(t => t.Id == feature.FeatureTypeId, ct);
        if (featureType is null)
        {
            throw new FeatureWriteException("feature.type_required", ["a generic feature names its kind"]);
        }

        if (featureType.BoundKind != FeatureKind.Generic)
        {
            throw new FeatureWriteException(TypeBoundCode,
                [$"kind '{featureType.Code}' is the type of every {featureType.BoundKind} and of nothing else"]);
        }

        return featureType;
    }

    /// <summary>
    /// The shipped type bound to the cave kind. Its absence is a broken installation rather than a
    /// refusable request — the migration that introduced caves' type inserted it, and the seeder
    /// restores it — so it fails loudly instead of letting a cave be created without one.
    /// </summary>
    private async Task<FeatureType> CaveTypeAsync(CancellationToken ct)
    {
        var type = caveTypeId is { } id
            ? await db.FeatureTypes.FirstOrDefaultAsync(t => t.Id == id, ct)
            : await db.FeatureTypes.FirstOrDefaultAsync(
                t => t.Code == FeatureTypeSeeds.Cave && t.BoundKind == FeatureKind.Cave, ct);
        if (type is null)
        {
            throw new InvalidOperationException(
                $"The feature type '{FeatureTypeSeeds.Cave}' bound to caves is missing; seeding has not run.");
        }

        caveTypeId = type.Id;
        return type;
    }

    private void ValidateGeometry(Geometry? geometry, FeatureType featureType)
    {
        if (geometry is null)
        {
            return; // grouping kinds may carry no geometry (yet)
        }

        var geometryClass = GeometryClasses.Of(geometry);
        if (geometryClass is null || !featureType.AcceptedGeometryClasses.Contains(geometryClass.Value))
        {
            throw new FeatureWriteException("feature.geometry_invalid",
                [$"kind '{featureType.Code}' does not accept {geometry.GeometryType}"]);
        }
    }

    private async Task ValidatePropertiesAsync(Feature feature, FeatureType? featureType, CancellationToken ct)
    {
        if (featureType?.PropertiesSchema is null)
        {
            feature.PropertiesSchemaVersion = null;
            return;
        }

        if (featureType.Code == FeatureTypeSeeds.StructuralMeasurement)
        {
            // A reading may arrive as a right-hand-rule strike from any door — the form, an import,
            // the API — and is stored as its dip direction, so the conversion happens here, once.
            var (normalized, problems) = StructuralMeasurement.NormalizeProperties(feature.Properties);
            if (problems.Count > 0)
            {
                throw new FeatureWriteException("feature.properties_invalid", problems);
            }

            feature.Properties = normalized!;
        }

        if (featureType.Code == FeatureTypeSeeds.GeophysicalAnomaly
            && GeophysicalSurvey.DepthProblem(feature.Properties) is { } depthProblem)
        {
            throw new FeatureWriteException("feature.properties_invalid", [depthProblem]);
        }

        var errors = propertiesValidator.Validate(featureType.PropertiesSchema, feature.Properties);
        if (errors.Count > 0)
        {
            throw new FeatureWriteException("feature.properties_invalid", errors);
        }

        feature.PropertiesSchemaVersion = featureType.PropertiesSchemaVersion;
        await Task.CompletedTask;
    }

    /// <summary>The stored containment subtree of a feature (closure-table read, root included).</summary>
    private async Task<HashSet<Guid>> SubtreeIdsAsync(Guid featureId, CancellationToken ct) =>
        (await db.FeatureAncestors
            .Where(a => a.AncestorId == featureId)
            .Select(a => a.FeatureId)
            .ToListAsync(ct))
        .Append(featureId)
        .ToHashSet();

    // ---------- tracker-aware state reads ----------

    /// <summary>A feature by id: pending (tracked) instance first, stored row second.</summary>
    private async Task<Feature?> FeatureByIdAsync(Guid id, CancellationToken ct) =>
        db.Features.Local.FirstOrDefault(f => f.Id == id)
        ?? await db.Features.IgnoreQueryFilters().FirstOrDefaultAsync(f => f.Id == id, ct);

    /// <summary>All containment edges — stored plus pending, minus pending deletions.</summary>
    private async Task<List<FeatureHierarchyRules.Edge>> AllEdgesAsync(Guid? excludeChildId, CancellationToken ct)
    {
        var stored = await db.FeatureHierarchyEdges
            .Select(e => new FeatureHierarchyRules.Edge(e.ParentId, e.ChildId))
            .ToListAsync(ct);
        var pending = db.ChangeTracker.Entries<FeatureHierarchyEdge>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Unchanged)
            .Select(e => new FeatureHierarchyRules.Edge(e.Entity.ParentId, e.Entity.ChildId))
            .ToList();
        // A replacement removes a child's edges and adds the new ones in the same unit of work, so
        // an edge that is put back — the same parent named again — is both removed and pending.
        // It is in the result: counted as removed, it vanished from the ancestry worked out here,
        // and the child's stored ancestors and closure were written without the parent that the
        // saved edge still names.
        var readded = pending.ToHashSet();
        var removed = db.ChangeTracker.Entries<FeatureHierarchyEdge>()
            .Where(e => e.State == EntityState.Deleted)
            .Select(e => new FeatureHierarchyRules.Edge(e.Entity.ParentId, e.Entity.ChildId))
            .Where(e => !readded.Contains(e))
            .ToHashSet();

        return stored.Concat(pending)
            .Where(e => !removed.Contains(e))
            .Where(e => excludeChildId is null || e.ChildId != excludeChildId)
            .Distinct()
            .ToList();
    }

    /// <summary>A cave's entrance rows — stored plus pending, minus pending deletions.</summary>
    private async Task<List<CaveEntrance>> EntrancesOfCaveAsync(Guid caveFeatureId, CancellationToken ct)
    {
        var stored = await db.CaveEntrances.IgnoreQueryFilters()
            .Where(e => e.CaveFeatureId == caveFeatureId)
            .ToListAsync(ct);
        var byId = stored.ToDictionary(e => e.Id);
        foreach (var entry in db.ChangeTracker.Entries<CaveEntrance>()
                     .Where(e => e.Entity.CaveFeatureId == caveFeatureId))
        {
            if (entry.State == EntityState.Deleted)
            {
                byId.Remove(entry.Entity.Id);
            }
            else
            {
                byId[entry.Entity.Id] = entry.Entity;
            }
        }

        // Soft-deleted entrances are not part of the mirror.
        var deletedFeatureIds = new HashSet<Guid>();
        foreach (var id in byId.Keys)
        {
            var feature = await FeatureByIdAsync(id, ct);
            if (feature?.DeletedAt is not null)
            {
                deletedFeatureIds.Add(id);
            }
        }

        return byId.Values.Where(e => !deletedFeatureIds.Contains(e.Id)).ToList();
    }
}

