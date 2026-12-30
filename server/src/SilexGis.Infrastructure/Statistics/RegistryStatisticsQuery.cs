// SPDX-License-Identifier: AGPL-3.0-or-later
using Dapper;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Statistics;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Statistics;

/// <summary>
/// The registry read as a dataset: what a measure looks like over the caves a caller may see, and
/// how two measures move together.
/// </summary>
/// <remarks>
/// <para>
/// It sits beside the statements that fill it rather than in the surface that returns it, because
/// more than one surface returns it — a screen and a saved file — and the answer has to be the same
/// object each time. A file assembled by its own path is how a saved copy comes to state what the
/// screen refused.
/// </para>
/// <para>
/// <b>The caller's visibility walk is composed into every statement, never applied to its results.</b>
/// The reasoning is written out where the statements are; the short version is that a quantile of a
/// filtered set is not a filter of the quantiles, so an aggregate computed first and cut afterwards
/// is not a smaller true answer — it is a different, wrong one that happens to have been computed
/// over rows the caller was not allowed to see.
/// </para>
/// <para>
/// <b>Every answer states the basis it was computed on.</b> Two people with different access get
/// different figures for the same registry and both are right; a figure with no basis beside it
/// invites the reader to take it for the whole truth and to treat somebody else's copy as a
/// contradiction.
/// </para>
/// </remarks>
public static class RegistryStatisticsQuery
{
    /// <summary>What the figures were computed over, when the answer is about measurements.</summary>
    public const string ReadableBasis =
        "Computed over the caves you may read. Somebody with different access sees different "
        + "figures for the same registry, and both are right.";

    /// <summary>
    /// What the figures were computed over, when the answer is broken down by place but is not
    /// itself narrowed to one: the total is every cave in scope the caller may read, and the rows
    /// beneath it only those they may also place.
    /// </summary>
    public const string PlaceableBasis =
        "Computed over the caves you may read and may place exactly. A cave whose position is "
        + "closed to you is counted in the registry's totals and appears under no place, because a "
        + "count under a place would say where it is.";

    /// <summary>
    /// What the figures were computed over when the question itself names a place. It is a
    /// different sentence from the one above and not a variation of it: narrowing to an area takes
    /// a cave the caller may not place out of the <b>total</b> as well, so a reader told only that
    /// such a cave "is counted in the totals" would add the rows up, find they reconcile, and
    /// conclude that nothing had been withheld.
    /// </summary>
    public const string AreaBasis =
        "Computed over the caves you may read and may place exactly, inside the area you named. A "
        + "cave whose position is closed to you is absent from these figures altogether, totals "
        + "included, because a count inside a named area would say it is there.";

    /// <summary>
    /// What the figures were computed over when one of the measures is summed from the survey's legs
    /// or wall distances, which a cave's own page shows only to a reader who may place the cave.
    /// </summary>
    public const string SurveyedBasis =
        "Computed over the caves you may read. This measurement is worked out from a cave's survey, "
        + "which is shown only to somebody who may see where the cave is, so a cave whose position "
        + "is closed to you is counted here as one without the measurement.";

    /// <summary>
    /// What the counts beside the scope controls were computed over when no area is named: those by
    /// type and by rock over every cave in scope the caller may read, those by region only over the
    /// ones they may also place.
    /// </summary>
    public const string FacetsBasis =
        "The counts by cave type and by rock are over the caves you may read. The counts by region are "
        + "only over those you may also place exactly, because a count under a place would say where a "
        + "cave is; so the two need not add up to the same number.";

    /// <summary>
    /// The basis sentence for an answer about measurements over the given scope: the readable
    /// caves, or the readable and placeable ones inside the area the scope names — and, for a
    /// measure only a reader who may place the cave sees, what becomes of the other caves.
    /// </summary>
    public static string MeasurementBasis(
        RegistryStatisticsScope scope, params IEnumerable<RegistryMeasure> measures) =>
        MeasurementBasisKind(scope, measures) switch
        {
            "area" => AreaBasis,
            "surveyed" => SurveyedBasis,
            _ => ReadableBasis,
        };

    /// <summary>
    /// The basis sentence for an answer broken down by place over the given scope. Narrowing to an
    /// area takes an unplaceable cave out of the total as well as out of the rows, so the area
    /// sentence replaces the one that says such a cave is counted in the totals.
    /// </summary>
    public static string PlacementBasis(RegistryStatisticsScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.IsSpatiallyScoped ? AreaBasis : PlaceableBasis;
    }

    /// <summary>
    /// The language-neutral name of the sentence <see cref="MeasurementBasis"/> returns, so a client
    /// can show that sentence in the reader's own language instead of the English text: "readable",
    /// "area" or "surveyed". Inside an area every cave counted is one the caller may place, so there
    /// the area's sentence covers the survey's measures too.
    /// </summary>
    public static string MeasurementBasisKind(
        RegistryStatisticsScope scope, params IEnumerable<RegistryMeasure> measures)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.IsSpatiallyScoped ? "area"
            : measures.Any(m => m.NeedsPlacement()) ? "surveyed"
            : "readable";
    }

    /// <summary>
    /// The language-neutral name of the sentence <see cref="PlacementBasis"/> returns: "placeable"
    /// or "area".
    /// </summary>
    public static string PlacementBasisKind(RegistryStatisticsScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.IsSpatiallyScoped ? "area" : "placeable";
    }

    /// <summary>The basis sentence for the counts beside the scope controls.</summary>
    public static string ControlCountsBasis(RegistryStatisticsScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.IsSpatiallyScoped ? AreaBasis : FacetsBasis;
    }

    /// <summary>
    /// The language-neutral name of the sentence <see cref="ControlCountsBasis"/> returns: "facets"
    /// or "area".
    /// </summary>
    public static string ControlCountsBasisKind(RegistryStatisticsScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.IsSpatiallyScoped ? "area" : "facets";
    }

    /// <summary>
    /// A measure summarised over a scope: its extent, its histogram, its quantiles and the two
    /// distribution fits, in one pass.
    /// </summary>
    /// <param name="binCount">Sectors the histogram is asked for, before the publication rule joins
    /// any that hold too few caves. Bounded by the request's own validation.</param>
    /// <param name="minimumBinCaveCount">The floor a published sector must clear.</param>
    /// <param name="fitSampleLimit">Most values the two fits are taken over; the rest of the answer
    /// is always over every cave.</param>
    public static async Task<RegistryDistribution> DistributionAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        RegistryStatisticsScope scope,
        RegistryMeasure measure,
        int binCount,
        int minimumBinCaveCount,
        IReadOnlyList<double> fractions,
        CancellationToken ct,
        int fitSampleLimit = RegistryStatisticsLimits.MaximumFitSampleCount)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(scope);

        var basis = MeasurementBasis(scope, measure);

        // The extent, the histogram, the quantiles and the sample are four statements, and a cave
        // written between two of them would make the sectors add up to a different count from the
        // one reported beside them. One repeatable-read snapshot holds them to the same caves.
        // Nothing is written, so the transaction is never committed; disposing it ends it.
        await using var snapshot = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct)
            : null;
        var connection = db.Database.GetDbConnection();
        if (snapshot is not null && measure.NeedsPlacement())
        {
            await db.Database.ExecuteSqlRawAsync(PlannerSql.WithoutJit, ct);
        }

        var (boundsSql, boundsParameters) = RegistryStatisticsSql.BuildBounds(ctx, scope, measure);
        var bounds = await connection.QuerySingleAsync<RegistryMeasureBoundsRow>(
            new CommandDefinition(boundsSql, boundsParameters, cancellationToken: ct));

        // Nothing recorded, or every cave recording the same value: there is no range to divide, and
        // a histogram over a range of zero width is an arithmetic accident rather than an answer.
        if (bounds.MeasuredCount == 0
            || bounds.Minimum is not { } minimum
            || bounds.Maximum is not { } maximum
            || minimum >= maximum)
        {
            return new RegistryDistribution(
                measure,
                bounds.CaveCount,
                bounds.MeasuredCount,
                bounds.Minimum,
                bounds.Maximum,
                [],
                [],
                null,
                null,
                0,
                false,
                basis,
                MeasurementBasisKind(scope, measure));
        }

        var bins = await HistogramAsync(
            connection, ctx, scope, measure, minimum, maximum, binCount, minimumBinCaveCount, ct);

        var (percentileSql, percentileParameters) =
            RegistryStatisticsSql.BuildPercentiles(ctx, scope, measure, fractions);
        var quantiles = await connection.QuerySingleOrDefaultAsync<double[]>(
            new CommandDefinition(percentileSql, percentileParameters, cancellationToken: ct));

        var percentiles = new List<RegistryPercentileRow>(fractions.Count);
        for (var i = 0; i < fractions.Count; i++)
        {
            percentiles.Add(new RegistryPercentileRow(
                fractions[i], quantiles is not null && i < quantiles.Length ? quantiles[i] : null));
        }

        var (sampleSql, sampleParameters) =
            RegistryStatisticsSql.BuildSample(ctx, scope, measure, fitSampleLimit);
        var sample = (await connection.QueryAsync<double>(
            new CommandDefinition(sampleSql, sampleParameters, cancellationToken: ct))).ToList();

        return new RegistryDistribution(
            measure,
            bounds.CaveCount,
            bounds.MeasuredCount,
            minimum,
            maximum,
            bins,
            percentiles,
            DistributionFits.FitLognormal(sample),
            DistributionFits.FitParetoTail(sample),
            sample.Count,
            sample.Count < bounds.MeasuredCount,
            basis,
            MeasurementBasisKind(scope, measure));
    }

    /// <summary>
    /// How two measures move together over the caves in scope that record both.
    /// </summary>
    public static async Task<RegistryCorrelationRow> CorrelationAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        RegistryStatisticsScope scope,
        RegistryMeasure x,
        RegistryMeasure y,
        bool logarithmic,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        await using var settled = await WithoutJitAsync(db, ct, x, y);
        var (sql, parameters) = RegistryStatisticsSql.BuildCorrelation(ctx, scope, x, y, logarithmic);

        // Which axes were asked for is the caller's own choice, not something the database knows,
        // so it is put on the answer here rather than echoed back through the statement.
        var fit = await db.Database.GetDbConnection().QuerySingleAsync<CorrelationFitRow>(
            new CommandDefinition(sql, parameters, cancellationToken: ct));
        return new RegistryCorrelationRow(
            fit.Count, fit.Slope, fit.Intercept, fit.RSquared, fit.Correlation, logarithmic);
    }

    /// <summary>
    /// The caves a relationship was fitted through, with their two readings — at most
    /// <paramref name="limit"/> of them, the total and the horizontal range counted over all.
    /// </summary>
    public static async Task<RegistryCorrelationPairs> CorrelationPairsAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        RegistryStatisticsScope scope,
        RegistryMeasure x,
        RegistryMeasure y,
        bool logarithmic,
        CancellationToken ct,
        int limit = RegistryStatisticsLimits.MaximumPairCount)
    {
        ArgumentNullException.ThrowIfNull(db);

        await using var settled = await WithoutJitAsync(db, ct, x, y);
        var (sql, parameters) =
            RegistryStatisticsSql.BuildCorrelationPairs(ctx, scope, x, y, logarithmic, limit);
        var rows = (await db.Database.GetDbConnection().QueryAsync<CorrelationPairRow>(
            new CommandDefinition(sql, parameters, cancellationToken: ct))).ToList();

        // Every row carries the totals; no row means there is nothing to total.
        var first = rows.Count > 0 ? rows[0] : null;
        return new RegistryCorrelationPairs(
            x,
            y,
            logarithmic,
            first?.Total ?? 0,
            first?.XMinimum,
            first?.XMaximum,
            first is not null && first.Total > rows.Count,
            [.. rows.Select(r => new RegistryCavePair(r.CaveId, r.Name, r.X, r.Y))],
            MeasurementBasis(scope, x, y),
            MeasurementBasisKind(scope, x, y));
    }

    /// <summary>
    /// Leaves the JIT compiler out of a statement that measures caves from their surveys. The planner
    /// prices the legs of every cave it might visit and compiles for that; for twelve caves the
    /// compiling took over two seconds and the statement a few hundredths of one.
    /// </summary>
    private static async Task<IAsyncDisposable?> WithoutJitAsync(
        SilexGisDbContext db, CancellationToken ct, params RegistryMeasure[] measures) =>
        measures.Any(m => m.NeedsPlacement()) ? await PlannerSql.WithoutJitAsync(db.Database, ct) : null;

    private sealed record CorrelationPairRow(
        Guid CaveId, string? Name, double X, double Y, int Total, double? XMinimum, double? XMaximum);

    /// <summary>
    /// How many caves each choice of the scope controls would leave, with the other narrowings as
    /// they stand.
    /// </summary>
    public static async Task<RegistryFacets> FacetsAsync(
        SilexGisDbContext db, AccessContext ctx, RegistryStatisticsScope scope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var connection = db.Database.GetDbConnection();

        async Task<IReadOnlyList<RegistryFacetCount>> Of(RegistryCategory category)
        {
            var (sql, parameters) = RegistryStatisticsSql.BuildCategoryFacet(ctx, scope, category);
            return [.. await connection.QueryAsync<RegistryFacetCount>(
                new CommandDefinition(sql, parameters, cancellationToken: ct))];
        }

        var caveTypes = await Of(RegistryCategory.CaveType);
        var rockTypes = await Of(RegistryCategory.RockType);
        var (regionSql, regionParameters) = RegistryStatisticsSql.BuildRegionFacet(ctx, scope);
        var regions = await connection.QueryAsync<RegistryRegionFacet>(
            new CommandDefinition(regionSql, regionParameters, cancellationToken: ct));

        return new RegistryFacets(
            caveTypes, rockTypes, [.. regions], ControlCountsBasis(scope), ControlCountsBasisKind(scope));
    }

    /// <summary>
    /// How many caves are in scope at all — the total a breakdown by place is read against.
    /// </summary>
    public static async Task<int> CaveCountAsync(
        SilexGisDbContext db, AccessContext ctx, RegistryStatisticsScope scope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        var (sql, parameters) = RegistryStatisticsSql.BuildCaveCount(ctx, scope);

        return await db.Database.GetDbConnection().ExecuteScalarAsync<int>(
            new CommandDefinition(sql, parameters, cancellationToken: ct));
    }

    /// <summary>
    /// A measure compared across the groups of one category, each group's five numbers published
    /// only where it holds at least <see cref="RegistryStatisticsLimits.MinimumBoxCaveCount"/>
    /// measured caves and its counts always.
    /// </summary>
    public static async Task<RegistryCategoryComparison> CategoryGroupsAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        RegistryStatisticsScope scope,
        RegistryMeasure measure,
        RegistryCategory category,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(scope);

        await using var settled = await WithoutJitAsync(db, ct, measure);
        var (sql, parameters) = RegistryStatisticsSql.BuildCategoryGroups(ctx, scope, measure, category);
        var rows = await db.Database.GetDbConnection().QueryAsync<RegistryCategoryGroupRow>(
            new CommandDefinition(sql, parameters, cancellationToken: ct));

        var floor = RegistryStatisticsLimits.MinimumBoxCaveCount;
        var groups = rows
            .Select(r => r.MeasuredCount >= floor
                ? new RegistryCategoryGroup(
                    r.CategoryId, r.CaveCount, r.MeasuredCount,
                    r.LowerDecile, r.LowerQuartile, r.Median, r.UpperQuartile, r.UpperDecile)
                : new RegistryCategoryGroup(
                    r.CategoryId, r.CaveCount, r.MeasuredCount, null, null, null, null, null))
            .ToList();

        return new RegistryCategoryComparison(
            measure, category, floor, groups,
            MeasurementBasis(scope, measure), MeasurementBasisKind(scope, measure));
    }

    /// <summary>One group as the statement returns it, before the floor is applied.</summary>
    private sealed record CorrelationFitRow(
        int Count, double? Slope, double? Intercept, double? RSquared, double? Correlation);

    private sealed record RegistryCategoryGroupRow(
        long? CategoryId,
        int CaveCount,
        int MeasuredCount,
        double? LowerDecile,
        double? LowerQuartile,
        double? Median,
        double? UpperQuartile,
        double? UpperDecile);

    /// <summary>
    /// How many caves stand under each region in scope, over the caves the caller may place exactly.
    /// </summary>
    public static async Task<IReadOnlyList<RegistryRegionRow>> RegionsAsync(
        SilexGisDbContext db, AccessContext ctx, RegistryStatisticsScope scope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);

        var (sql, parameters) = RegistryStatisticsSql.BuildRegionBreakdown(ctx, scope);
        var rows = await db.Database.GetDbConnection().QueryAsync<RegistryRegionRow>(
            new CommandDefinition(sql, parameters, cancellationToken: ct));

        return [.. rows];
    }

    /// <summary>
    /// The histogram, with the sectors the database had nothing to put in filled back in as zeroes
    /// and the publication rule applied to the result.
    /// </summary>
    /// <remarks>
    /// The zero-filling comes first and the joining second, deliberately. A sector the database
    /// omitted is empty, and an empty sector stands — it describes nothing and identifies nobody.
    /// Joining before filling would have made the empty stretches vanish into their neighbours and
    /// lost the shape the histogram was drawn for.
    /// </remarks>
    private static async Task<IReadOnlyList<DistributionBin>> HistogramAsync(
        System.Data.Common.DbConnection connection,
        AccessContext ctx,
        RegistryStatisticsScope scope,
        RegistryMeasure measure,
        double minimum,
        double maximum,
        int binCount,
        int minimumBinCaveCount,
        CancellationToken ct)
    {
        var (sql, parameters) = RegistryStatisticsSql.BuildHistogram(
            ctx, scope, measure, minimum, maximum, binCount);
        var counted = await connection.QueryAsync<RegistryBinRow>(
            new CommandDefinition(sql, parameters, cancellationToken: ct));

        var byBucket = counted.ToDictionary(row => row.Bucket, row => row.Count);
        var width = (maximum - minimum) / binCount;
        var raw = new List<DistributionBin>(binCount);
        for (var bucket = 1; bucket <= binCount; bucket++)
        {
            raw.Add(new DistributionBin(
                minimum + ((bucket - 1) * width),
                bucket == binCount ? maximum : minimum + (bucket * width),
                byBucket.TryGetValue(bucket, out var count) ? count : 0,
                false));
        }

        return DistributionBins.Merge(raw, minimumBinCaveCount);
    }

    /// <summary>
    /// Which caves in scope resemble each other, over the measures the caller named.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Every cave in scope is offered to the grouping, including the ones that record nothing.</b>
    /// The grouping cannot place a cave that is missing a selected measure and does not try — a gap
    /// filled with a mean would put a cave in the middle of a population it was never measured
    /// against — but the caves it could not place are counted, and counted per measure, so the
    /// answer can say which measure cost the population what. Handing it only the complete rows
    /// would produce the same groups with no way left to state that they describe the
    /// best-surveyed part of a registry rather than the registry.
    /// </para>
    /// <para>
    /// The statement is the non-spatial one: a cave the caller may read and may not place exactly
    /// is grouped like any other, because nothing in the answer says where a cave is. Naming an
    /// area still makes the question spatial and still takes such a cave out, which is the same
    /// rule every other statistic here carries.
    /// </para>
    /// </remarks>
    /// <exception cref="RegistryScopeTooLargeException">
    /// The scope holds more caves than one grouping is answered over.
    /// </exception>
    public static async Task<RegistryClustering> ClusteringAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        RegistryStatisticsScope scope,
        IReadOnlyList<RegistryMeasure> measures,
        int clusterCount,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(measures);

        var basis = MeasurementBasis(scope, measures);
        var connection = db.Database.GetDbConnection();

        // One more than the cap, so a scope that is merely at the cap is answered and one past it
        // is refused — asking for exactly the cap could not tell the two apart.
        var limit = RegistryStatisticsLimits.MaximumClusteredCaveCount + 1;
        await using var settled = await WithoutJitAsync(db, ct, [.. measures]);
        var (sql, parameters) = RegistryStatisticsSql.BuildMetricVectors(ctx, scope, measures, limit);

        // Read through the reader rather than by mapping onto a row type, because the readings come
        // back as an array that may hold nulls and the element type has to be asked for by name:
        // a gap is what a cave that does not record a measure has, so an array read as
        // non-nullable would fail on precisely the registry this surface exists to describe.
        var rows = new List<RegistryMetricVectorRow>();
        await using (var reader = await connection.ExecuteReaderAsync(
            new CommandDefinition(sql, parameters, cancellationToken: ct)))
        {
            while (await reader.ReadAsync(ct))
            {
                rows.Add(new RegistryMetricVectorRow(
                    reader.GetFieldValue<Guid>(0), reader.GetFieldValue<double?[]>(1)));
            }
        }

        if (rows.Count >= limit)
        {
            throw new RegistryScopeTooLargeException(
                RegistryStatisticsLimits.MaximumClusteredCaveCount);
        }

        // The grouping labels its columns with whatever strings it is handed; the declared names
        // are used because they are what the API already spells its measures with, so the model's
        // own labels and the measures published beside them cannot come to disagree.
        var names = measures.Select(m => m.ToString()).ToArray();
        var subjects = rows
            .Select(row => new MetricVector(row.Id, row.Values))
            .ToArray();

        return new RegistryClustering(
            measures, MetricClustering.Compute(names, subjects, clusterCount), basis,
            MeasurementBasisKind(scope, measures));
    }

    /// <summary>
    /// The named caves with their readings of every measure asked for, in the order the caves were
    /// named. One the caller may not read is absent, exactly like one that does not exist.
    /// </summary>
    public static async Task<IReadOnlyList<RegistryComparedCaveRow>> ComparedCavesAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        IReadOnlyList<Guid> caveIds,
        IReadOnlyList<RegistryMeasure> measures,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(caveIds);

        await using var settled = await WithoutJitAsync(db, ct, [.. measures]);
        var (sql, parameters) = RegistryStatisticsSql.BuildComparedCaves(ctx, caveIds, measures);
        var byId = new Dictionary<Guid, RegistryComparedCaveRow>();
        await using var reader = await db.Database.GetDbConnection().ExecuteReaderAsync(
            new CommandDefinition(sql, parameters, cancellationToken: ct));
        while (await reader.ReadAsync(ct))
        {
            var id = reader.GetFieldValue<Guid>(0);
            byId[id] = new RegistryComparedCaveRow(
                id,
                await reader.IsDBNullAsync(1, ct) ? null : reader.GetString(1),
                reader.GetFieldValue<double?[]>(2));
        }

        return [.. caveIds.Where(byId.ContainsKey).Select(id => byId[id])];
    }
}
