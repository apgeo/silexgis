// SPDX-License-Identifier: AGPL-3.0-or-later
using Dapper;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// The survey statistics substrate, read from the legs of a parsed survey file (raw SQL lives
/// only in *Sql.cs files).
///
/// <para>
/// <b>Why the legs and not the stored line geometry.</b> A cave's stored survey geometry is
/// everything the file contained, wall shots included — measured on real exports at around 98%
/// of the line components and, on one 15.7 km cave, 244 km of line work for 15.7 km of passage.
/// An orientation statistic computed over that measures how the surveyor pointed the instrument
/// at walls, not where the passage goes. The legs carry the surveyor's own per-leg flags, so
/// wall shots and surface legs are excluded here because the file says what they are.
/// </para>
///
/// <para>
/// <b>Why the measuring happens in the database.</b> The legs are stored in longitude and
/// latitude. A bearing taken from raw coordinate differences is wrong by the cosine of the
/// latitude — around ten degrees at the latitudes this application is used at — and a length
/// taken the same way is in degrees. Asking the geography type gives a true bearing and a
/// distance in metres without any projected system having to be chosen, which also means the
/// answer does not change when an installation changes its working system.
/// </para>
///
/// <para>
/// In Infrastructure rather than beside the endpoint because several unrelated read surfaces —
/// orientation, hypsometry, topology, cross-section morphometry — all reduce to this same set
/// of rows, and each of them computing its own would be several definitions of one cave's length.
/// </para>
/// </summary>
public static class SurveySegmentSql
{
    /// <summary>
    /// Legs the file marked as something other than passage the survey walked. Wall shots
    /// radiate from a station in every direction and surface legs are not underground at all;
    /// neither belongs in a statistic about where the cave goes. Duplicated legs are <i>not</i>
    /// here — they are real passage and the rows are kept, they are only excluded from length
    /// sums.
    /// </summary>
    private const SurveyShotFlags NotPassage = SurveyShotFlags.Splay | SurveyShotFlags.Surface;

    /// <summary>
    /// The sub-select naming the one survey model that answers for a cave: the line plot marked
    /// as the cave's current one, failing that the model the cave's current shape was read out of,
    /// and failing that the most recently uploaded model whose reading finished. It selects a
    /// single column, <c>model_id</c>.
    /// </summary>
    /// <remarks>
    /// Exactly one model answers, and this is the only place that says which. Anything reading a
    /// figure derived from a survey — its legs, its wall distances, the shape of its network —
    /// resolves it through here rather than picking a model itself, because two figures about one
    /// cave describe the same passage only if they were measured over the same file. The mark
    /// comes first because it is the one answer somebody gave on purpose; a marked model whose
    /// reading has not finished, or failed, is passed over rather than answering with nothing, so
    /// a cave keeps its figures while a corrected upload is still being read.
    /// </remarks>
    /// <param name="caveParameter">The SQL parameter holding the cave feature's id, including its
    /// leading marker.</param>
    public static string ChosenModel(string caveParameter) => $"""
        SELECT COALESCE(
            (SELECT m.id
             FROM survey_models m
             WHERE m.cave_feature_id = {caveParameter}
               AND m.is_current
               AND m.status = {(short)SurveyModelStatus.Ready}
               AND m.format IN ({(short)SurveyModelFormat.Lox}, {(short)SurveyModelFormat.Survex3d})
             LIMIT 1),
            (SELECT c.survey_model_id
             FROM centerlines c
             WHERE c.cave_feature_id = {caveParameter}
               AND c.is_default
               AND c.survey_model_id IS NOT NULL
             LIMIT 1),
            (SELECT m.id
             FROM survey_models m
             WHERE m.cave_feature_id = {caveParameter}
               AND m.status = {(short)SurveyModelStatus.Ready}
               AND m.format IN ({(short)SurveyModelFormat.Lox}, {(short)SurveyModelFormat.Survex3d})
             ORDER BY m.created_at DESC, m.id DESC
             LIMIT 1)
        ) AS model_id
        """;

    /// <summary>
    /// Every measured leg of the one survey model that answers for a cave, or an empty list when
    /// the cave has no parsed survey the caller may see.
    ///
    /// <para>
    /// <b>One model, not all of them.</b> Nothing stops a cave holding several uploaded survey
    /// files, and in practice one does: uploads are immutable, so a corrected re-export is a new
    /// model beside the old one, and the same cave is routinely held in both of the two formats
    /// that are read. Each of those leaves a complete set of legs against the same cave. Summing
    /// them would report a six-hundred-metre cave as twelve hundred metres, halve every ratio
    /// built from a length against an extent, and raise a disagreement against a record that is
    /// exactly right — the one comparison these statistics exist to make. So exactly one model
    /// answers: the one the cave's current shape was read out of, and failing that the most
    /// recently uploaded model whose reading finished.
    /// </para>
    ///
    /// <para>
    /// The access walk is spliced in rather than assumed from a caller-side check, so this
    /// cannot become the query that answers past a refusal. Both arms apply by default: the caller
    /// must be able to read the cave <i>and</i> to place it exactly, because a survey leg is a cave
    /// coordinate as much as the cave's own point is. Only a route whose answer is whole-network
    /// figures drops the second arm, by asking for <see cref="LineWorkTerms.ShapeOnly"/>.
    /// </para>
    /// </summary>
    public static async Task<IReadOnlyList<SurveySegmentRow>> ForCaveAsync(
        SilexGisDbContext db, AccessContext ctx, Guid caveFeatureId, CancellationToken ct,
        LineWorkTerms terms = LineWorkTerms.ExactPlacement)
    {
        var (sql, parameters) = BuildForCave(ctx, caveFeatureId, terms);
        var connection = db.Database.GetDbConnection();
        var rows = await connection.QueryAsync<SurveySegmentRow>(
            new CommandDefinition(sql, parameters, cancellationToken: ct));
        return [.. rows];
    }

    /// <summary>
    /// The statement <see cref="ForCaveAsync"/> runs and the parameters it runs it with, built
    /// without a database. Exposed so the access path this rides can be pinned by a test that
    /// asks the planner what it intends to do, rather than only by a test that checks the answer:
    /// the query splices the whole access walk over a hundred-thousand-row feature table, which is
    /// the shape that quietly becomes a sequential scan.
    /// </summary>
    public static (string Sql, DynamicParameters Parameters) BuildForCave(
        AccessContext ctx, Guid caveFeatureId, LineWorkTerms terms = LineWorkTerms.ExactPlacement)
    {
        var (visibleSql, exactSql, parameters) = AccessSql.FeatureLayerFragments(ctx, "f");
        parameters.Add("seg_cave_id", caveFeatureId);

        // The flag words are interpolated as the numbers they are so the planner sees constants;
        // they are compile-time enum values, never anything a caller supplies. The same goes for
        // the model status and the two line-plot formats below.
        var sql = $"""
            WITH chosen AS (
                {ChosenModel("@seg_cave_id")}
            ),
            leg AS (
                {LegColumns}
                FROM survey_shots s
                JOIN chosen ON chosen.model_id = s.survey_model_id
                JOIN survey_models m ON m.id = s.survey_model_id
                JOIN features f ON f.id = m.cave_feature_id
                WHERE m.cave_feature_id = @seg_cave_id
                  AND f.kind = {(short)FeatureKind.Cave}
                  AND f.deleted_at IS NULL
                  AND {visibleSql}
                  {(terms == LineWorkTerms.ExactPlacement ? $"AND {exactSql}" : string.Empty)}
                  AND (s.flags & {(int)NotPassage}) = 0
            ),
            {MeasuredLegs}
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// Every measured leg of one survey model, or an empty list when the model has none — it was
    /// never read, its reading has not finished, or it could not be placed and so wrote no legs.
    ///
    /// <para>
    /// <b>No access walk, on purpose, and so only for a caller that has already decided.</b> This
    /// answers for a survey upload's own page of results, which describes the survey its own files
    /// hold rather than whichever survey the cave is currently drawn from. The upload's routes open
    /// first — the upload's survey terms for a signed-in reader, the link's own decision for the
    /// holder of its public link, who has been handed the compiled model these legs were read out
    /// of — and the model is one of that upload's outputs, never one a request names.
    /// </para>
    /// </summary>
    public static async Task<IReadOnlyList<SurveySegmentRow>> ForModelAsync(
        SilexGisDbContext db, Guid surveyModelId, CancellationToken ct)
    {
        var parameters = new DynamicParameters();
        parameters.Add("seg_model_id", surveyModelId);
        var sql = $"""
            WITH leg AS (
                {LegColumns}
                FROM survey_shots s
                JOIN survey_models m ON m.id = s.survey_model_id
                WHERE s.survey_model_id = @seg_model_id
                  AND m.status = {(short)SurveyModelStatus.Ready}
                  AND (s.flags & {(int)NotPassage}) = 0
            ),
            {MeasuredLegs}
            """;

        var connection = db.Database.GetDbConnection();
        var rows = await connection.QueryAsync<SurveySegmentRow>(
            new CommandDefinition(sql, parameters, cancellationToken: ct));
        return [.. rows];
    }

    /// <summary>
    /// Whether the heights of the survey that answered for a cave are relative to its own zero
    /// point only. Asked of the model the legs came from when there is one; otherwise of the model
    /// the cave's default centerline was written from, because a reduction of that line carries
    /// the same heights. A drawn centerline belongs to no model and is answered as it always was.
    /// </summary>
    /// <remarks>
    /// Asked after the segments were read through the access walk, and only ever about the survey
    /// that walk already admitted, so it says nothing a caller could not already measure.
    /// </remarks>
    public static async Task<bool> AltitudesRelativeAsync(
        SilexGisDbContext db, Guid? caveFeatureId, Guid? surveyModelId, CancellationToken ct)
    {
        var parameters = new DynamicParameters();
        parameters.Add("rel_model_id", surveyModelId, System.Data.DbType.Guid);
        parameters.Add("rel_cave_id", caveFeatureId, System.Data.DbType.Guid);
        const string sql = """
            SELECT EXISTS (
                SELECT 1
                FROM survey_models m
                WHERE m.altitudes_relative
                  AND m.id = COALESCE(
                      @rel_model_id,
                      (SELECT c.survey_model_id
                       FROM centerlines c
                       WHERE c.cave_feature_id = @rel_cave_id
                         AND c.is_default
                       LIMIT 1)))
            """;

        var connection = db.Database.GetDbConnection();
        return await connection.ExecuteScalarAsync<bool>(
            new CommandDefinition(sql, parameters, cancellationToken: ct));
    }

    /// <summary>
    /// The measured legs of the one survey model that answers for a cave, as a statement to read
    /// from inside another one: the same columns <see cref="ForCaveAsync"/> maps, under the same
    /// names, with wall shots and surface legs left out.
    ///
    /// <para>
    /// <b>No access walk.</b> It is for a statement over many caves whose own <c>WHERE</c> already
    /// decided which of them the caller may read, and that statement has to join this on the
    /// exact-placement fragment unless what it takes from the legs is a figure about the network as
    /// a whole.
    /// </para>
    /// </summary>
    /// <param name="caveExpression">The cave's id in the statement around this one — a column of it
    /// or a parameter's name, never a value from outside.</param>
    public static string PassageOf(string caveExpression) => $"""
        WITH chosen AS (
            {ChosenModel(caveExpression)}
        ),
        leg AS (
            {LegColumns}
            FROM survey_shots s
            JOIN chosen ON chosen.model_id = s.survey_model_id
            WHERE (s.flags & {(int)NotPassage}) = 0
        ),
        {MeasuredLegs}
        """;

    /// <summary>What every read takes from a leg before it is measured.</summary>
    private static readonly string LegColumns = $"""
        SELECT s.id,
               s.survey_model_id,
               s.from_station_name,
               s.to_station_name,
               s.length_m,
               s.surveyed_on,
               (s.flags & {(int)SurveyShotFlags.Duplicate}) <> 0 AS is_duplicate,
               {SpatialSql.HasAltitudes("s.geom")} AS has_z,
               ST_StartPoint(s.geom) AS a,
               ST_EndPoint(s.geom) AS b
        """;

    /// <summary>
    /// The measuring every read shares, over a CTE named <c>leg</c>: the true plan distance, bearing
    /// and rise of each leg on the geography type, and the columns a <see cref="SurveySegmentRow"/>
    /// is read from. One copy, because two would be two definitions of a leg's length.
    ///
    /// <para>
    /// Whether there are altitudes is decided once for the whole model, not leg by leg. A leg
    /// whose two ends both sit at height 0 looks exactly like a leg of a plan drawing, and in a
    /// survey measured from its own zero point (no height declared for it) the first leg out of
    /// that point is often level. Judged alone, such a leg would lose its rise and its mid-height
    /// while its neighbours kept theirs — and a caller reading the first row would switch off every
    /// vertical figure for the whole cave.
    /// </para>
    /// </summary>
    private static readonly string MeasuredLegs = $"""
            measured AS (
                SELECT leg.*,
                       ST_Distance(leg.a::geography, leg.b::geography) AS plan_m,
                       ST_Azimuth(leg.a::geography, leg.b::geography) AS az_rad,
                       bool_or(leg.has_z) OVER (PARTITION BY leg.survey_model_id) AS model_has_z
                FROM leg
            ),
            vertical AS (
                SELECT measured.*,
                       CASE WHEN model_has_z THEN ST_Z(b) - ST_Z(a) END AS dz
                FROM measured
            )
            SELECT
                {(short)SurveySegmentBasis.SurveyFlags}::smallint AS "Basis",
                survey_model_id AS "SurveyModelId",
                id AS "ShotId",
                from_station_name AS "FromStationName",
                to_station_name AS "ToStationName",
                NULL::int AS "PathIndex",
                (row_number() OVER (ORDER BY id))::int - 1 AS "SegmentIndex",
                is_duplicate AS "IsDuplicate",
                model_has_z AS "HasZ",
                ST_X(a) AS "FromLongitude",
                ST_Y(a) AS "FromLatitude",
                ST_X(b) AS "ToLongitude",
                ST_Y(b) AS "ToLatitude",
                plan_m AS "PlanLengthM",
                length_m AS "FileLengthM",
                degrees(az_rad) AS "AzimuthDegrees",
                dz AS "DeltaZM",
                sqrt(plan_m * plan_m + dz * dz) AS "SlopeLengthM",
                CASE WHEN plan_m = 0 AND dz = 0 THEN NULL
                     ELSE degrees(atan2(dz, plan_m)) END AS "DipDegrees",
                CASE WHEN model_has_z THEN (ST_Z(a) + ST_Z(b)) / 2 END AS "MidZM",
                surveyed_on AS "SurveyedOn"
            FROM vertical
            ORDER BY id
        """;
}
