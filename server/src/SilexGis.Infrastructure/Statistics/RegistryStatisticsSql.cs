// SPDX-License-Identifier: AGPL-3.0-or-later
using Dapper;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Statistics;

/// <summary>
/// The statements behind every registry-wide statistic: how many caves, how they are distributed,
/// where their quantiles fall, and how two of their measures move together.
/// </summary>
/// <remarks>
/// <para>
/// <b>The caller's access walk is composed into every statement, never applied to its results.</b>
/// This is the whole design and not a precaution. A histogram assembled from all caves and then
/// filtered would already have counted rows the caller may not read, and the shape of what remains
/// still carries them: a bin boundary moves, a total is one larger than the list beneath it, and a
/// caller who can ask the same question twice with different scopes reads a private cave out of the
/// difference. Worse, the two statistics that matter most here do not survive being filtered
/// afterwards at all — a quantile of a filtered set is not a filter of the quantiles, and a
/// regression over a filtered set is not the regression restricted. So the walk rides inside the
/// <c>WHERE</c> of the statement that does the arithmetic, and a row the caller may not read is
/// never summed, never bucketed and never ordered.
/// </para>
/// <para>
/// <b>Two access rules, and which statement gets which.</b> A cave the caller may read but may not
/// place exactly is a full member of the registry: it is counted in totals, it falls in a histogram
/// bin, and it contributes to a quantile and to a regression. Leaving it out would make every total
/// one smaller for each protected cave, and a caller comparing that total against the list of caves
/// they can see would learn exactly how many are hidden from them. But the moment a statement
/// groups by a place or is scoped to one, that same cave must not appear: a count under a named area
/// or a named region including it would say where it is, which is the one thing its protection
/// exists to withhold. So statements scoped to an area or grouped by region carry the exact-view
/// fragment as well as the visibility one, and every other statement carries only the visibility
/// fragment. Both halves of that rule are load-bearing — implementing one without the other is
/// either a disclosure or a wrong total.
/// </para>
/// <para>
/// <b>Nothing is ordered by a computed total.</b> The one breakdown here orders by its grouping key.
/// An ordering over quantities that were withheld or merged away publishes their relative sizes even
/// when the quantities themselves are not printed, which is the ordinary way an aggregate gives up
/// what it declined to state.
/// </para>
/// <para>
/// <b>Membership in an area is declared, never spatial</b> — the containment chain somebody entered.
/// Written as array containment with the column on the left, because the index over that column
/// serves the containment operators in that spelling and does not serve a scalar compared against
/// <c>ANY</c> of it; the two read alike and plan nothing alike.
/// </para>
/// </remarks>
public static class RegistryStatisticsSql
{
    /// <summary>
    /// The region a cave is counted under: null when the column holds nothing, an empty text or only
    /// spaces, and otherwise the text without the spaces around it. The column is free text that
    /// forms and imports have filled in all three ways, and read as it stands it makes several rows
    /// a reader cannot tell apart. The one spelling for grouping by region and for narrowing to one,
    /// so a row of the breakdown can always be asked about.
    /// </summary>
    private const string Region = @"NULLIF(BTRIM(c.region, E' \t\n\r'), '')";

    /// <summary>
    /// The column each measure reads, with the alias <see cref="From"/> gives its table. Never a caller-supplied string: a column name cannot be
    /// a parameter, so the only safe way to interpolate one is for it never to have come from
    /// outside, and the enumeration is what guarantees that.
    /// </summary>
    public static string ColumnOf(RegistryMeasure measure) => measure switch
    {
        RegistryMeasure.SurveyedLength => "c.surveyed_length",
        RegistryMeasure.EstimatedLength => "c.estimated_length",
        RegistryMeasure.Depth => "c.depth",
        RegistryMeasure.PositiveDepth => "c.positive_depth",
        RegistryMeasure.NegativeDepth => "c.negative_depth",
        RegistryMeasure.RealExtension => "c.real_extension",
        RegistryMeasure.ProjectedExtension => "c.projected_extension",
        RegistryMeasure.Volume => "c.volume",
        RegistryMeasure.Area => "c.area",
        RegistryMeasure.RamificationIndex => "c.ramification_index",
        RegistryMeasure.OrientationEntropy3D => "net.orientation_entropy3d",
        RegistryMeasure.FractalDimension => "net.fractal_dimension",
        RegistryMeasure.ConductanceExponent => "net.conductance_exponent",
        RegistryMeasure.IndependentLoops => "net.cyclomatic_number",
        RegistryMeasure.PassageJunctions => "net.junction_count",
        RegistryMeasure.DeadEnds => "net.extremity_count",
        RegistryMeasure.Loopiness => "net.alpha",
        RegistryMeasure.Connectedness => "net.gamma",
        RegistryMeasure.MeanDegree => "net.mean_degree",
        RegistryMeasure.JunctionCorrelation => "net.correlation_of_vertex_degree",
        RegistryMeasure.MeanBranchLength => "net.mean_branch_length_m",
        RegistryMeasure.BranchLengthVariation => "net.branch_length_coefficient_of_variation",
        RegistryMeasure.LengthEntropy => "net.length_entropy",
        RegistryMeasure.OrientationEntropy => "net.orientation_entropy",
        RegistryMeasure.MeanTortuosity => "net.mean_tortuosity",
        RegistryMeasure.AverageShortestPath => "net.average_shortest_path_length",
        RegistryMeasure.CentralPointDominance => "net.central_point_dominance",
        RegistryMeasure.MeasuredLength => "legs.measured_length",
        RegistryMeasure.MeasuredVerticalExtent => "legs.vertical_extent",
        RegistryMeasure.Verticality => "legs.verticality",
        RegistryMeasure.Horizontality => "legs.horizontality",
        RegistryMeasure.Linearity => "legs.linearity",
        RegistryMeasure.MedianPassageWidth => "size.median_width",
        RegistryMeasure.MedianPassageHeight => "size.median_height",
        RegistryMeasure.MedianPassageArea => "size.median_area",
        RegistryMeasure.MedianWidthHeightRatio => "size.median_ratio",
        _ => throw new ArgumentOutOfRangeException(
            nameof(measure), measure, "no cave column is declared for this measure."),
    };

    /// <summary>
    /// The caves, and beside each of them what its survey gives where a measure is read from that:
    /// null for a cave without one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The survey is the one that answers for the cave everywhere else. A figure of the karstnet
    /// worker depends on what it was run with, so only results of the values every cave is first
    /// offered with are taken: a dimension read off other boxes is not comparable with it. The
    /// network figures are single figures about the whole network, which every reader of the cave
    /// may see, and say nothing of where it is.
    /// </para>
    /// <para>
    /// <b>What the legs and the wall distances add up to is joined on the exact-placement
    /// fragment.</b> The cave's own page withholds those figures from a reader who may not place the
    /// cave, and answers as though it had no survey; joined this way the cave is here on the same
    /// terms — counted, and not measured. The cave is not dropped, because a total one smaller than
    /// the list would say how many are being kept back.
    /// </para>
    /// <para>
    /// Only parsed surveys are measured. The cave's page falls back on the shape of a drawn
    /// centerline and says so beside the figure; here two kinds of measurement would share one axis
    /// with nothing to tell them apart.
    /// </para>
    /// </remarks>
    private static string From(string exactSql, params IEnumerable<RegistryMeasure> measures)
    {
        var from = "FROM features f\n            JOIN caves c ON c.id = f.id";
        var columns = measures.Select(ColumnOf).ToList();
        bool Reads(string alias) => columns.Any(c => c.StartsWith(alias, StringComparison.Ordinal));

        if (Reads("net."))
        {
            from += $"""

                LEFT JOIN LATERAL (
                    {NetworkFigures}
                ) net ON TRUE
                """;
        }

        if (Reads("legs."))
        {
            from += $"""

                LEFT JOIN LATERAL (
                    {LegFigures}
                ) legs ON {exactSql}
                """;
        }

        if (Reads("size."))
        {
            from += $"""

                LEFT JOIN LATERAL (
                    {SizeFigures}
                ) size ON {exactSql}
                """;
        }

        return from;
    }

    private static readonly string NetworkFigures = $"""
        WITH chosen AS (
            {SurveySegmentSql.ChosenModel("f.id")}
        )
        SELECT t.*,
               {Analysis(KarstAnalysisKinds.FractalDimension)} AS fractal_dimension,
               {Analysis(KarstAnalysisKinds.ConductanceExponent)} AS conductance_exponent
        FROM survey_topology t
        JOIN chosen ON chosen.model_id = t.survey_model_id
        """;

    private static string Analysis(string kind) => $"""
        (SELECT (a.result->>'value')::double precision
                 FROM karst_analyses a
                 WHERE a.survey_model_id = t.survey_model_id
                   AND a.kind = '{kind}'
                   AND a.status = {(short)KarstAnalysisStatus.Ready}
                   AND a.parameters = '{KarstAnalysisRules.Complete(kind, null).Serialize()}'::jsonb)
        """;

    /// <summary>
    /// What <c>CaveSurveyIndices</c> measures for one cave, over the same legs: a leg surveyed twice
    /// adds no length and still widens the extents, and every ratio is one of these lengths over
    /// another. The furthest two points are found among the corners of the outline around them all,
    /// which always holds that pair.
    /// </summary>
    private static readonly string LegFigures = $"""
        SELECT sums.measured_length,
               sums.vertical_extent,
               sums.vertical_extent / NULLIF(sums.measured_length, 0) AS verticality,
               sums.plan_length / NULLIF(sums.measured_length, 0) AS horizontality,
               (SELECT MAX(ST_DistanceSphere(a.geom, b.geom))
                FROM ST_DumpPoints(sums.outline) a, ST_DumpPoints(sums.outline) b)
                   / NULLIF(sums.measured_length, 0) AS linearity
        FROM (
            SELECT SUM(COALESCE(p."SlopeLengthM", p."PlanLengthM"))
                       FILTER (WHERE NOT p."IsDuplicate") AS measured_length,
                   SUM(p."PlanLengthM") FILTER (WHERE NOT p."IsDuplicate") AS plan_length,
                   MAX(p."MidZM" + abs(p."DeltaZM") / 2)
                       - MIN(p."MidZM" - abs(p."DeltaZM") / 2) AS vertical_extent,
                   ST_ConvexHull(ST_Collect(ST_MakeLine(
                       ST_Point(p."FromLongitude", p."FromLatitude", 4326),
                       ST_Point(p."ToLongitude", p."ToLatitude", 4326)))) AS outline
            FROM ({SurveySegmentSql.PassageOf("f.id")}) p
        ) sums
        """;

    /// <summary>What the cave's cross-section panel gives as the middle of each size.</summary>
    private static readonly string SizeFigures = $"""
        SELECT percentile_cont(0.5) WITHIN GROUP (ORDER BY s.width_m) AS median_width,
               percentile_cont(0.5) WITHIN GROUP (ORDER BY s.height_m) AS median_height,
               percentile_cont(0.5) WITHIN GROUP (ORDER BY pi() / 4 * s.width_m * s.height_m) AS median_area,
               percentile_cont(0.5) WITHIN GROUP (ORDER BY s.width_m / NULLIF(s.height_m, 0)) AS median_ratio
        FROM ({SurveyLrudSql.PassageSizesOf("f.id")}) s
        """;

    /// <summary>
    /// The scope as a <c>WHERE</c> body, with the caller's walk inside it, and the parameters it
    /// needs.
    /// </summary>
    /// <param name="spatial">
    /// Whether the statement being built says something about where caves are. When it does, the
    /// exact-view fragment joins the visibility one and a cave the caller may read but may not place
    /// leaves the answer entirely — because a count under a place, including it, would say it is
    /// there. When it does not, only visibility applies and that cave is counted like any other.
    /// </param>
    public static (string Where, DynamicParameters Parameters) BuildScope(
        AccessContext ctx, RegistryStatisticsScope scope, bool spatial)
    {
        var (_, where, parameters) = Over(ctx, scope, spatial);
        return (where, parameters);
    }

    /// <summary>
    /// The caves in scope: what to read them from, given the measures a statement takes, and which
    /// of them it may. Built together because both halves carry the caller's walk, and the walk is
    /// taken once so they share one set of parameters.
    /// </summary>
    private static (string From, string Where, DynamicParameters Parameters) Over(
        AccessContext ctx,
        RegistryStatisticsScope scope,
        bool spatial,
        params IEnumerable<RegistryMeasure> measures)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var (visibleSql, exactSql, parameters) = AccessSql.FeatureLayerFragments(ctx, "f");

        // The soft-delete guard is written out: the visibility fragment does not carry one, because
        // the query side of this codebase gets it from a filter the raw statements never see.
        var clauses = new List<string>
        {
            "f.deleted_at IS NULL",
            $"f.kind = {(short)FeatureKind.Cave}",
            visibleSql,
        };

        if (spatial)
        {
            clauses.Add(exactSql);
        }

        if (scope.AreaId is { } areaId)
        {
            parameters.Add("rs_area_id", areaId);

            // Declared containment, in the one spelling the ancestry index can serve — including
            // the self-exclusion, since the closure holds every feature as its own ancestor.
            clauses.Add(ContainmentSql.StrictlyUnder("rs_area_id"));
        }

        if (scope.CaveTypeId is { } caveTypeId)
        {
            parameters.Add("rs_cave_type_id", caveTypeId);
            clauses.Add("c.cave_type_id = @rs_cave_type_id");
        }

        if (scope.RockTypeId is { } rockTypeId)
        {
            parameters.Add("rs_rock_type_id", rockTypeId);
            clauses.Add("c.rock_type_id = @rs_rock_type_id");
        }

        if (scope.Region is { } region)
        {
            parameters.Add("rs_region", region);
            clauses.Add($"{Region} = @rs_region");
        }

        return (From(exactSql, measures), string.Join("\n  AND ", clauses), parameters);
    }

    /// <summary>
    /// How many caves are in scope, how many of them record the measure, and the range it covers.
    /// </summary>
    /// <remarks>
    /// The count of caves and the count that recorded something are both published, because the
    /// difference between them is the honest answer to "how much of this registry is measured" and
    /// a reader given only the second would take a total over forty caves for a total over four
    /// hundred.
    /// </remarks>
    public static (string Sql, DynamicParameters Parameters) BuildBounds(
        AccessContext ctx, RegistryStatisticsScope scope, RegistryMeasure measure)
    {
        var column = ColumnOf(measure);
        var (from, where, parameters) = Over(ctx, scope, scope.IsSpatiallyScoped, measure);

        var sql = $"""
            SELECT COUNT(*)::int AS "CaveCount",
                   COUNT({column})::int AS "MeasuredCount",
                   MIN({column})::double precision AS "Minimum",
                   MAX({column})::double precision AS "Maximum"
            {from}
            WHERE {where}
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// The histogram: how many caves fall in each of <paramref name="binCount"/> equal sectors
    /// between two bounds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The bucketing is done by the database rather than by reading every value back and counting
    /// them here, so the arithmetic happens where the access walk already is. An empty sector is
    /// absent from the result — the database has nothing to group — and the caller fills it back in
    /// as a zero, because a histogram with holes in its axis is not a histogram.
    /// </para>
    /// <para>
    /// The bucketing function puts anything above the upper bound in a sector of its own past the
    /// last, which would silently drop the largest cave when the bounds are the observed range. It
    /// is clamped into the topmost sector instead, closing that edge; the lower edge needs no such
    /// help because it is already closed.
    /// </para>
    /// </remarks>
    public static (string Sql, DynamicParameters Parameters) BuildHistogram(
        AccessContext ctx,
        RegistryStatisticsScope scope,
        RegistryMeasure measure,
        double lowerBound,
        double upperBound,
        int binCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(binCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(lowerBound, upperBound);

        var column = ColumnOf(measure);
        var (from, where, parameters) = Over(ctx, scope, scope.IsSpatiallyScoped, measure);
        parameters.Add("rs_lower", lowerBound);
        parameters.Add("rs_upper", upperBound);
        parameters.Add("rs_bins", binCount);

        var sql = $"""
            SELECT LEAST(
                       GREATEST(
                           width_bucket(
                               {column}::double precision, @rs_lower, @rs_upper, @rs_bins),
                           1),
                       @rs_bins) AS "Bucket",
                   COUNT(*)::int AS "Count"
            {from}
            WHERE {where}
              AND {column} IS NOT NULL
            GROUP BY 1
            ORDER BY 1
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// The measure's quantiles, interpolated between the two observations each fraction falls
    /// between rather than snapped to one of them.
    /// </summary>
    /// <remarks>
    /// Asked for as one array in one statement, so the whole set of quantiles is taken over one
    /// ordering of one access-filtered set. Asking for them one at a time would order the same rows
    /// once per fraction, and — worse — would leave open the possibility of two of them being taken
    /// over sets that had changed between statements, so a published median could sit outside its
    /// own published quartiles.
    /// </remarks>
    public static (string Sql, DynamicParameters Parameters) BuildPercentiles(
        AccessContext ctx,
        RegistryStatisticsScope scope,
        RegistryMeasure measure,
        IReadOnlyList<double> fractions)
    {
        ArgumentNullException.ThrowIfNull(fractions);
        if (fractions.Count == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(fractions), "a quantile statement with no fractions asks nothing.");
        }

        var column = ColumnOf(measure);
        var (from, where, parameters) = Over(ctx, scope, scope.IsSpatiallyScoped, measure);
        parameters.Add("rs_fractions", fractions.ToArray());

        var sql = $"""
            SELECT percentile_cont(@rs_fractions::double precision[])
                       WITHIN GROUP (ORDER BY {column}::double precision)
            {from}
            WHERE {where}
              AND {column} IS NOT NULL
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// How two measures move together, over the caves that record both.
    /// </summary>
    /// <param name="logarithmic">
    /// When true the fit is taken over the logarithms of both measures, which is the form the
    /// relationship between a cave's length and its depth actually takes: on linear axes it is a
    /// curve and a straight line through it means nothing, while on logarithmic ones it is a line
    /// whose slope is the figure worth comparing between regions. Only strictly positive values have
    /// a logarithm, so a cave recorded as zero on either axis contributes to nothing rather than
    /// being nudged to a small number, and the published pair count says how many were left.
    /// </param>
    public static (string Sql, DynamicParameters Parameters) BuildCorrelation(
        AccessContext ctx,
        RegistryStatisticsScope scope,
        RegistryMeasure x,
        RegistryMeasure y,
        bool logarithmic)
    {
        var xColumn = ColumnOf(x);
        var yColumn = ColumnOf(y);
        var (from, where, parameters) = Over(ctx, scope, scope.IsSpatiallyScoped, x, y);

        var xExpression = logarithmic
            ? $"ln({xColumn}::double precision)"
            : $"{xColumn}::double precision";
        var yExpression = logarithmic
            ? $"ln({yColumn}::double precision)"
            : $"{yColumn}::double precision";

        // The regression aggregates take the dependent value first, which is the opposite of how
        // the pair reads in the request, and getting it the wrong way round yields a slope that is
        // wrong by the ratio of the two variances rather than an error anybody would notice.
        var sql = $"""
            SELECT COUNT(*)::int AS "Count",
                   regr_slope({yExpression}, {xExpression}) AS "Slope",
                   regr_intercept({yExpression}, {xExpression}) AS "Intercept",
                   regr_r2({yExpression}, {xExpression}) AS "RSquared",
                   corr({yExpression}, {xExpression}) AS "Correlation"
            {from}
            WHERE {where}
              AND {RecordsBoth(xColumn, yColumn, logarithmic)}
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// Which caves a relationship is taken over. One predicate for the fit and for the list of the
    /// caves behind it, so the points drawn under a line are the ones the line was fitted through.
    /// </summary>
    private static string RecordsBoth(string xColumn, string yColumn, bool logarithmic) =>
        logarithmic
            ? $"{xColumn} > 0 AND {yColumn} > 0"
            : $"{xColumn} IS NOT NULL AND {yColumn} IS NOT NULL";

    /// <summary>
    /// The caves a relationship was fitted through, each with its two readings.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This one names caves, and may: it is the caller's own walk over the measures the fit used,
    /// so every row is a cave they may read beside two figures its own page shows them. It carries
    /// the scope's rules unchanged — a relationship narrowed to an area lists only caves the caller
    /// may place, because being listed inside an area says the cave is there.
    /// </para>
    /// <para>
    /// The total and the ends of the horizontal range are counted over all of them, before the
    /// limit cuts the list. Which caves a cut list keeps is decided by a digest of their identity:
    /// the same ones each time, and not the oldest, the largest or the first by name.
    /// </para>
    /// </remarks>
    public static (string Sql, DynamicParameters Parameters) BuildCorrelationPairs(
        AccessContext ctx,
        RegistryStatisticsScope scope,
        RegistryMeasure x,
        RegistryMeasure y,
        bool logarithmic,
        int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var xColumn = ColumnOf(x);
        var yColumn = ColumnOf(y);
        var (from, where, parameters) = Over(ctx, scope, scope.IsSpatiallyScoped, x, y);
        parameters.Add("rs_limit", limit);

        var sql = $"""
            SELECT f.id AS "CaveId",
                   f.name AS "Name",
                   {xColumn}::double precision AS "X",
                   {yColumn}::double precision AS "Y",
                   (COUNT(*) OVER ())::int AS "Total",
                   (MIN({xColumn}) OVER ())::double precision AS "XMinimum",
                   (MAX({xColumn}) OVER ())::double precision AS "XMaximum"
            {from}
            WHERE {where}
              AND {RecordsBoth(xColumn, yColumn, logarithmic)}
            ORDER BY {SampleOrder}
            LIMIT @rs_limit
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// The order an even sample is cut in: scattered over the caves, and the same on every request.
    /// The identity itself would not do, because it grows with the time a cave was entered.
    /// </summary>
    private const string SampleOrder = "md5(f.id::text), f.id";

    /// <summary>
    /// How many caves each entry of one vocabulary would leave, with the other narrowings as they
    /// stand.
    /// </summary>
    /// <remarks>
    /// The facet's own narrowing is taken out first: a control that already says "limestone" has to
    /// show what choosing another rock would give, not a list with one row in it. Counted over the
    /// caves the caller may read, as the comparison by category counts its groups, and ordered by
    /// the vocabulary. A cave that records none is in no row, because there is nothing to choose.
    /// </remarks>
    public static (string Sql, DynamicParameters Parameters) BuildCategoryFacet(
        AccessContext ctx, RegistryStatisticsScope scope, RegistryCategory category)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var (column, others) = category switch
        {
            RegistryCategory.CaveType => ("c.cave_type_id", scope with { CaveTypeId = null }),
            RegistryCategory.RockType => ("c.rock_type_id", scope with { RockTypeId = null }),
            _ => throw new ArgumentOutOfRangeException(nameof(category), category, "not a category"),
        };
        var (where, parameters) = BuildScope(ctx, others, scope.IsSpatiallyScoped);

        var sql = $"""
            SELECT {column} AS "Id",
                   COUNT(*)::int AS "CaveCount"
            FROM features f
            JOIN caves c ON c.id = f.id
            WHERE {where}
              AND {column} IS NOT NULL
            GROUP BY {column}
            ORDER BY {column}
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// How many caves each region would leave, with the other narrowings as they stand — over the
    /// caves the caller may place exactly, as the breakdown by region is and for its reason.
    /// </summary>
    /// <remarks>
    /// A blank region is in no row: it is not a name anybody can choose.
    /// </remarks>
    public static (string Sql, DynamicParameters Parameters) BuildRegionFacet(
        AccessContext ctx, RegistryStatisticsScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var (where, parameters) = BuildScope(ctx, scope with { Region = null }, spatial: true);

        var sql = $"""
            SELECT {Region} AS "Region",
                   COUNT(*)::int AS "CaveCount"
            FROM features f
            JOIN caves c ON c.id = f.id
            WHERE {where}
              AND {Region} IS NOT NULL
            GROUP BY {Region}
            ORDER BY {Region}
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// How many caves stand under each region in the scope.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A breakdown by place, so it is computed <b>only over caves the caller may place exactly</b>.
    /// A cave whose position is closed to them is counted in every total on this page and appears
    /// under no region, because a region is a place and a count under one is a statement about where
    /// the cave is.
    /// </para>
    /// <para>
    /// Ordered by the region, never by the count. An ordering by a computed total would rank the
    /// regions by quantities the merge rule may have joined away, so a reader could recover the
    /// relative sizes of things the answer declined to state.
    /// </para>
    /// <para>
    /// Caves with no region recorded make a row of their own rather than being dropped: how much of
    /// a registry has been placed at all is part of what a breakdown says. One row, whether the
    /// column holds nothing, an empty text or only spaces.
    /// </para>
    /// </remarks>
    public static (string Sql, DynamicParameters Parameters) BuildRegionBreakdown(
        AccessContext ctx, RegistryStatisticsScope scope)
    {
        var (where, parameters) = BuildScope(ctx, scope, spatial: true);

        var sql = $"""
            SELECT {Region} AS "Region",
                   COUNT(*)::int AS "CaveCount"
            FROM features f
            JOIN caves c ON c.id = f.id
            WHERE {where}
            GROUP BY {Region}
            ORDER BY {Region} NULLS LAST
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// How many caves are in scope, without reference to any measure.
    /// </summary>
    /// <remarks>
    /// Counted under readability alone whenever the scope names no place, so it is the total a
    /// breakdown by place is read against: the rows of that breakdown are taken over the caves the
    /// caller may place, and the difference between their sum and this figure is how many caves in
    /// scope stand under no place. Publishing both is deliberate — a breakdown whose rows quietly
    /// summed to less than the total would read as a counting error.
    /// </remarks>
    public static (string Sql, DynamicParameters Parameters) BuildCaveCount(
        AccessContext ctx, RegistryStatisticsScope scope)
    {
        var (where, parameters) = BuildScope(ctx, scope, scope.IsSpatiallyScoped);

        var sql = $"""
            SELECT COUNT(*)::int
            FROM features f
            JOIN caves c ON c.id = f.id
            WHERE {where}
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// A measure's five numbers per group of one category — the tenth, twenty-fifth, fiftieth,
    /// seventy-fifth and ninetieth percentiles — with each group's size, over the caves in scope
    /// the caller may read. Not the least and greatest: those two are the values that name one cave
    /// outright, which is why the registry publishes them only as the bounds of a whole scope.
    /// </summary>
    /// <remarks>
    /// The category is one of two fixed columns chosen by the enumeration, never text from the
    /// request. Caves recording no category form a group of their own (a null id), so the groups'
    /// counts add up to the caves in scope. Whether a group's numbers may be published is decided
    /// afterwards, off its measured count; this statement returns them all and nothing leaves it
    /// that names a cave.
    /// </remarks>
    public static (string Sql, DynamicParameters Parameters) BuildCategoryGroups(
        AccessContext ctx, RegistryStatisticsScope scope, RegistryMeasure measure, RegistryCategory category)
    {
        var column = ColumnOf(measure);
        var categoryColumn = category switch
        {
            RegistryCategory.CaveType => "cave_type_id",
            RegistryCategory.RockType => "rock_type_id",
            _ => throw new ArgumentOutOfRangeException(nameof(category), category, "not a category"),
        };
        var (from, where, parameters) = Over(ctx, scope, scope.IsSpatiallyScoped, measure);

        var sql = $"""
            SELECT c.{categoryColumn} AS "CategoryId",
                   COUNT(*)::int AS "CaveCount",
                   COUNT({column})::int AS "MeasuredCount",
                   percentile_cont(0.1) WITHIN GROUP (ORDER BY {column}::double precision) AS "LowerDecile",
                   percentile_cont(0.25) WITHIN GROUP (ORDER BY {column}::double precision) AS "LowerQuartile",
                   percentile_cont(0.5) WITHIN GROUP (ORDER BY {column}::double precision) AS "Median",
                   percentile_cont(0.75) WITHIN GROUP (ORDER BY {column}::double precision) AS "UpperQuartile",
                   percentile_cont(0.9) WITHIN GROUP (ORDER BY {column}::double precision) AS "UpperDecile"
            {from}
            WHERE {where}
            GROUP BY c.{categoryColumn}
            ORDER BY c.{categoryColumn} NULLS LAST
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// The recorded values themselves, at most <paramref name="limit"/> of them, in ascending order.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The only statement here that reads rows rather than a summary of them, and it is read for
    /// the two distribution fits, which are maximum-likelihood estimates no database offers as an
    /// aggregate. The lognormal could be assembled from sums of logarithms, but the power-law tail
    /// could not: choosing where the tail begins means scoring candidate lower bounds against the
    /// sample's own cumulative distribution, which is an ordering problem over the values and not a
    /// quantity that can be summed.
    /// </para>
    /// <para>
    /// It is affordable because it is one column of one type over the caves of one registry, and
    /// safe because it is the same statement as the others with the same walk inside it: what comes
    /// back is a bag of numbers with no identity attached, cut to what the caller may read before
    /// the database sent it. Nothing here associates a value with a cave, and nothing may — the
    /// fits need the multiset and an ordered list of lengths beside a list of names would be the
    /// registry itself.
    /// </para>
    /// <para>
    /// Which values a cut sample keeps is decided before they are put in order, by a digest of the
    /// cave's identity. A limit on the ordered list would keep the shortest caves and cut off the
    /// very tail one of the two fits is about.
    /// </para>
    /// </remarks>
    public static (string Sql, DynamicParameters Parameters) BuildSample(
        AccessContext ctx, RegistryStatisticsScope scope, RegistryMeasure measure, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var column = ColumnOf(measure);
        var (from, where, parameters) = Over(ctx, scope, scope.IsSpatiallyScoped, measure);
        parameters.Add("rs_limit", limit);

        var sql = $"""
            SELECT sample.value
            FROM (
                SELECT {column}::double precision AS value
                {from}
                WHERE {where}
                  AND {column} IS NOT NULL
                ORDER BY {SampleOrder}
                LIMIT @rs_limit
            ) sample
            ORDER BY sample.value
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// One row per cave in scope: its identity and its reading of every named measure, recorded or
    /// not.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Every cave in scope is returned, not only the fully-measured ones.</b> Filtering the
    /// unmeasured out here would be the failure this whole surface exists to prevent: the grouping
    /// would come back internally consistent, over the best-surveyed part of the registry, with
    /// nothing left in the answer able to say so. The eligibility test belongs where the account of
    /// it is produced, so the statement returns the gaps and the arithmetic upstairs counts them.
    /// </para>
    /// <para>
    /// The readings come back as one array per row rather than as a fixed set of columns, because
    /// the caller chooses how many measures to name; the array's element order is the order the
    /// measures were named in, which is what lets the grouping label its own columns. Each column
    /// name is taken from the closed enumeration and never from the request, since a column name
    /// cannot be a parameter.
    /// </para>
    /// <para>
    /// It carries a limit, and the limit is one more than the most this surface will answer over,
    /// so the caller can tell "the registry is larger than we will group in one answer" from "this
    /// is all of it". A grouping quietly taken over the first so many caves would be a statement
    /// about a subset wearing the whole registry's label.
    /// </para>
    /// <para>
    /// The ordering is by identity so a truncated read is at least a stable one — but nothing
    /// downstream depends on the order, because the grouping sorts by identity itself before it
    /// takes a single distance.
    /// </para>
    /// </remarks>
    public static (string Sql, DynamicParameters Parameters) BuildMetricVectors(
        AccessContext ctx,
        RegistryStatisticsScope scope,
        IReadOnlyList<RegistryMeasure> measures,
        int limit)
    {
        ArgumentNullException.ThrowIfNull(measures);
        ArgumentOutOfRangeException.ThrowIfLessThan(measures.Count, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var (from, where, parameters) = Over(ctx, scope, scope.IsSpatiallyScoped, measures);
        parameters.Add("rs_limit", limit);

        var sql = $"""
            SELECT f.id AS "Id",
                   {Readings(measures)} AS "Values"
            {from}
            WHERE {where}
            ORDER BY f.id
            LIMIT @rs_limit
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// The named caves with their readings, for setting them side by side. A cave the caller may
    /// not read is not among the rows, exactly like one that does not exist.
    /// </summary>
    public static (string Sql, DynamicParameters Parameters) BuildComparedCaves(
        AccessContext ctx, IReadOnlyList<Guid> caveIds, IReadOnlyList<RegistryMeasure> measures)
    {
        ArgumentNullException.ThrowIfNull(caveIds);
        ArgumentNullException.ThrowIfNull(measures);
        ArgumentOutOfRangeException.ThrowIfLessThan(measures.Count, 1);

        var (from, where, parameters) =
            Over(ctx, new RegistryStatisticsScope(), spatial: false, measures);
        parameters.Add("rs_cave_ids", caveIds.ToArray());

        var sql = $"""
            SELECT f.id AS "Id",
                   f.name AS "Name",
                   {Readings(measures)} AS "Values"
            {from}
            WHERE {where}
              AND f.id = ANY(@rs_cave_ids)
            """;

        return (sql, parameters);
    }

    /// <summary>One array per cave, in the order the measures were named.</summary>
    private static string Readings(IEnumerable<RegistryMeasure> measures) =>
        $"ARRAY[{string.Join(", ", measures.Select(m => $"{ColumnOf(m)}::double precision"))}]";
}
