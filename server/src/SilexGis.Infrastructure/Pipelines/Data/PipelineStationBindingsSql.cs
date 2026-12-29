// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>How far one flagged station is from the cave's own point, and the survey it belongs to.</summary>
/// <remarks>Mutable with a parameterless constructor because EF materialises it from raw SQL by its snake-case column names.</remarks>
public sealed class StationCaveDistance
{
    public Guid BindingId { get; set; }

    public string? SurveyName { get; set; }

    /// <summary>Metres on the ground; null when the station is not in the model or the cave has no point.</summary>
    public double? CaveDistance { get; set; }
}

/// <summary>A thing of the register near a flagged station: an entrance of the cave, or a continuation point.</summary>
/// <remarks>Mutable with a parameterless constructor because EF materialises it from raw SQL by its snake-case column names.</remarks>
public sealed class StationCandidate
{
    public Guid BindingId { get; set; }

    public Guid FeatureId { get; set; }

    /// <summary>Metres on the ground between the station and the thing's point.</summary>
    public double Distance { get; set; }

    /// <summary>The thing is an entrance of the cave; otherwise a continuation point.</summary>
    public bool IsEntrance { get; set; }
}

/// <summary>
/// The station evidence of a target's model, kept and compared inside the database: the flagged
/// stations taken by name, and their distances to what the register holds near them.
/// </summary>
/// <remarks>
/// <para>
/// <b>No position leaves the database here.</b> Every answer is a name, an id or a distance in
/// metres between a station of <c>survey_stations</c> and a point of <c>features</c>; nothing reads
/// either geometry out. A distance is answered only to a caller who passed the link's floor, which
/// is placing every cave the link covers, so it tells nothing they may not know.
/// </para>
/// <para>
/// Distances are on the ground — the two points cast to geography — so a station a few metres
/// from an entrance is a few metres away at any latitude. The altitude does not enter them.
/// </para>
/// </remarks>
public static class PipelineStationBindingsSql
{
    /// <summary>The flag an entrance station carries.</summary>
    private const int EntranceFlag = (int)SurveyStationFlags.Entrance;

    /// <summary>The flag a lead station carries.</summary>
    private const int ContinuationFlag = (int)SurveyStationFlags.Continuation;

    /// <summary>The flag of a station with no name of its own, which cannot be a key.</summary>
    private const int AnonymousFlag = (int)SurveyStationFlags.Anonymous;

    /// <summary>The longest station name a binding keeps: its column's width.</summary>
    private const int NameLength = 400;

    /// <summary>Takes one binding row for the rest of the transaction.</summary>
    public static Task LockAsync(SilexGisDbContext db, Guid bindingId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM pipeline_station_bindings WHERE id = {bindingId} FOR UPDATE", ct);
    }

    /// <summary>Takes a cave's or an entrance's row for the rest of the transaction, as an edit of it does.</summary>
    public static Task LockFeatureAsync(SilexGisDbContext db, Guid featureId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM features WHERE id = {featureId} FOR UPDATE", ct);
    }

    /// <summary>
    /// Takes a target's data state for the rest of the transaction, so two readings of one target
    /// write its drawn leads one after the other.
    /// </summary>
    public static Task LockStateAsync(SilexGisDbContext db, Guid projectId, string targetId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM pipeline_data_states WHERE pipeline_project_id = {projectId} AND target_id = {targetId} FOR UPDATE", ct);
    }

    /// <summary>
    /// Takes the station evidence of a target from <paramref name="modelId"/>: a row per named station
    /// that carries the entrance flag (when <paramref name="entrances"/>) and one per named station
    /// that carries the continuation flag (when <paramref name="leads"/>), by the station's name. A
    /// row whose station lost its flag or is gone is marked not present, and an open one of those is
    /// removed; a decided one stays, with what it was bound to. The rows of drawn continuations are
    /// not touched: their own reading settles them. Answers how many flagged stations had no name of
    /// their own and were left out.
    /// </summary>
    public static async Task<int> RefreshAsync(
        SilexGisDbContext db,
        Guid projectId,
        string targetId,
        Guid modelId,
        bool entrances,
        bool leads,
        DateTimeOffset now,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var entranceKind = (short)PipelineStationKind.Entrance;
        var leadKind = (short)PipelineStationKind.Lead;
        var open = (short)PipelineEvidenceState.Open;

        // One statement: the upsert and the marking see the same snapshot, so a row the upsert
        // touched is never marked by the same statement.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            WITH flagged AS (
                SELECT DISTINCT k.kind, s.name
                FROM survey_stations s
                CROSS JOIN LATERAL (VALUES ({entranceKind}::smallint, {EntranceFlag}, {entrances}), ({leadKind}::smallint, {ContinuationFlag}, {leads})) AS k(kind, bit, asked)
                WHERE s.survey_model_id = {modelId}
                  AND k.asked
                  AND (s.flags & k.bit) <> 0
                  AND (s.flags & {AnonymousFlag}) = 0
                  AND char_length(s.name) <= {NameLength}
            ),
            kept AS (
                INSERT INTO pipeline_station_bindings
                    (id, pipeline_project_id, target_id, kind, station_name, state, present, created_at, updated_at)
                SELECT gen_random_uuid(), {projectId}, {targetId}, f.kind, f.name, {open}, TRUE, {now}, {now}
                FROM flagged f
                ON CONFLICT (pipeline_project_id, target_id, kind, station_name) WHERE source = 0 DO UPDATE
                    SET present = TRUE,
                        updated_at = CASE WHEN pipeline_station_bindings.present
                            THEN pipeline_station_bindings.updated_at ELSE EXCLUDED.updated_at END
                RETURNING id
            )
            UPDATE pipeline_station_bindings b
            SET present = FALSE, updated_at = {now}
            WHERE b.pipeline_project_id = {projectId} AND b.target_id = {targetId} AND b.source = 0 AND b.present
              AND b.id NOT IN (SELECT id FROM kept)
            """,
            ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            DELETE FROM pipeline_station_bindings
            WHERE pipeline_project_id = {projectId} AND target_id = {targetId} AND source = 0 AND state = {open} AND NOT present
            """,
            ct);
        return await UnnamedAsync(db, modelId, entrances, leads, ct);
    }

    /// <summary>How many stations of <paramref name="modelId"/> carry an asked flag and no name of their own.</summary>
    public static async Task<int> UnnamedAsync(SilexGisDbContext db, Guid modelId, bool entrances, bool leads, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var bits = (entrances ? EntranceFlag : 0) | (leads ? ContinuationFlag : 0);
        if (bits == 0)
        {
            return 0;
        }

        return await db.Database.SqlQuery<int>(
                $"""
                SELECT count(*)::int AS "Value" FROM survey_stations
                WHERE survey_model_id = {modelId} AND (flags & {bits}) <> 0 AND (flags & {AnonymousFlag}) <> 0
                """)
            .SingleAsync(ct);
    }

    /// <summary>
    /// How many of the target's bound stations of <paramref name="modelId"/>'s kinds the model does
    /// not carry under the same name and flag: what taking the evidence from it would show as gone.
    /// </summary>
    public static async Task<int> BoundMissingFromAsync(SilexGisDbContext db, Guid projectId, string targetId, Guid modelId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var bound = (short)PipelineEvidenceState.Bound;
        var entranceKind = (short)PipelineStationKind.Entrance;
        return await db.Database.SqlQuery<int>(
                $"""
                SELECT count(*)::int AS "Value" FROM pipeline_station_bindings b
                WHERE b.pipeline_project_id = {projectId} AND b.target_id = {targetId} AND b.source = 0 AND b.state = {bound}
                  AND NOT EXISTS (
                      SELECT 1 FROM survey_stations s
                      WHERE s.survey_model_id = {modelId} AND s.name = b.station_name
                        AND (s.flags & CASE WHEN b.kind = {entranceKind} THEN {EntranceFlag} ELSE {ContinuationFlag} END) <> 0)
                """)
            .SingleAsync(ct);
    }

    /// <summary>
    /// For each binding of <paramref name="bindingIds"/>: its station's survey and how far the station
    /// is from the cave's own point, in metres — null where the model no longer has the station.
    /// </summary>
    public static Task<List<StationCaveDistance>> CaveDistancesAsync(
        SilexGisDbContext db, Guid modelId, Guid caveId, Guid[] bindingIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Database.SqlQuery<StationCaveDistance>(
                $"""
                SELECT b.id AS binding_id, st.survey_name AS survey_name,
                       CASE WHEN st.position IS NULL OR cave.geom IS NULL THEN NULL
                            ELSE ST_Distance(st.position::geography, cave.geom::geography) END AS cave_distance
                FROM pipeline_station_bindings b
                LEFT JOIN survey_stations st ON st.survey_model_id = {modelId} AND st.name = b.station_name
                LEFT JOIN features cave ON cave.id = {caveId} AND cave.deleted_at IS NULL
                WHERE b.id = ANY({bindingIds})
                """)
            .ToListAsync(ct);
    }

    /// <summary>
    /// The register's things near each binding's station: every live entrance of the cave, at any
    /// distance; and, for a lead station, every live continuation point within
    /// <paramref name="leadReachMetres"/> that no other cave contains — under the cave, or under no
    /// cave at all. A feature's ancestors include the feature itself, so "no ancestors" is never
    /// the test. Whether the caller may place each is not decided here — the caller of this keeps
    /// only those.
    /// </summary>
    public static Task<List<StationCandidate>> CandidatesAsync(
        SilexGisDbContext db, Guid modelId, Guid caveId, long continuationTypeId, double leadReachMetres, Guid[] bindingIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var entrance = (short)FeatureKind.CaveEntrance;
        var generic = (short)FeatureKind.Generic;
        var cave = (short)FeatureKind.Cave;
        var lead = (short)PipelineStationKind.Lead;
        return db.Database.SqlQuery<StationCandidate>(
                $"""
                SELECT b.id AS binding_id, f.id AS feature_id,
                       ST_Distance(st.position::geography, f.geom::geography) AS distance,
                       (f.kind = {entrance}) AS is_entrance
                FROM pipeline_station_bindings b
                JOIN survey_stations st ON st.survey_model_id = {modelId} AND st.name = b.station_name
                JOIN features f ON f.deleted_at IS NULL AND f.geom IS NOT NULL
                WHERE b.id = ANY({bindingIds})
                  AND (
                      (f.kind = {entrance} AND EXISTS (
                          SELECT 1 FROM cave_entrances e WHERE e.id = f.id AND e.cave_feature_id = {caveId}))
                      OR (b.kind = {lead} AND f.kind = {generic} AND f.feature_type_id = {continuationTypeId}
                          AND NOT EXISTS (
                              SELECT 1 FROM features other
                              WHERE other.id = ANY(f.ancestor_ids) AND other.kind = {cave} AND other.id <> {caveId})
                          AND ST_DWithin(st.position::geography, f.geom::geography, {leadReachMetres})))
                """)
            .ToListAsync(ct);
    }

    /// <summary>How far a binding's station is from one feature's point, in metres; null when either has no place.</summary>
    public static async Task<double?> DistanceToAsync(SilexGisDbContext db, Guid modelId, Guid bindingId, Guid featureId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await db.Database.SqlQuery<double?>(
                $"""
                SELECT ST_Distance(st.position::geography, f.geom::geography) AS "Value"
                FROM pipeline_station_bindings b
                JOIN survey_stations st ON st.survey_model_id = {modelId} AND st.name = b.station_name
                JOIN features f ON f.id = {featureId} AND f.geom IS NOT NULL
                WHERE b.id = {bindingId}
                """)
            .FirstOrDefaultAsync(ct);
    }
}
