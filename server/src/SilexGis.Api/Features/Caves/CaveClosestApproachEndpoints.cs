// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data;
using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Infrastructure.Analysis;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Caves;

/// <summary>
/// How close two caves come to touching, and which pairs in a piece of country come closest.
///
/// <para>
/// <b>This is the strictest disclosure in the application and the gate is built for that.</b> A
/// distance and a bearing between two named caves places each of them from the other. Anyone
/// holding one position — an open cave, a cave they own, a cave somebody published — would have
/// the second to the metre. So both caves must be readable <i>and</i> placeable, and a caller who
/// may read a cave but may not place it is given no distance at all. Not a rounded one, not one
/// snapped to a grid: nothing. A snapped answer is still an answer, and the same pair asked from
/// two vantage points would triangulate away whatever the snapping was hiding.
/// </para>
/// <para>
/// The refusal is spelled "no such cave" and never "you may not", for the reason the rest of this
/// area already gives: a 403 would confirm both that a hidden cave exists and that it has been
/// surveyed. A cave nobody may place, a cave that was never created, and a cave outside the
/// caller's reading rights all answer identically.
/// </para>
/// <para>
/// <b>Every figure is metric and none of it is computed from stored degrees.</b> Distance in three
/// dimensions is cartesian — it adds the ordinates as they are given — so over stored longitude,
/// latitude and metres of altitude it returns a number that is mostly the height difference and is
/// not a distance at all. The measuring happens in the installation's working system.
/// </para>
/// </summary>
public static class CaveClosestApproachEndpoints
{
    /// <summary>
    /// The refusal for a measurement the database stopped because it ran past its budget: the
    /// question was allowed and the answer exists, but a smaller one has to be asked.
    /// </summary>
    public const string TooCostlyCode = "cave.closest_approach_too_costly";

    public static RouteGroupBuilder MapCaveClosestApproachEndpoints(this RouteGroupBuilder api)
    {
        var caves = api.MapGroup("/caves").WithTags("Caves");

        caves.MapGet("/{id:guid}/closest-approach/{other:guid}", PairAsync)
            .WithValidation<CaveClosestApproachRequest>()
            .WithSummary(
                "The shortest three-dimensional line between two caves' line work, with its "
                + "horizontal and vertical parts and its bearing. Withheld entirely unless the "
                + "caller may place both caves exactly.");

        caves.MapGet("/closest-approaches", TableAsync)
            .WithValidation<ClosestApproachTableRequest>()
            .WithSummary(
                "The closest pairs of caves in a bounding box, nearest first. Built only over "
                + "pairs both of whose caves the caller may place exactly.");

        return api;
    }

    private static async Task<Results<Ok<ClosestApproachDto>, UnauthorizedHttpResult, ProblemHttpResult>>
        PairAsync(
            [AsParameters] CaveClosestApproachRequest request,
            SilexGisDbContext db,
            IAccessContextAccessor accessAccessor,
            IAccessService access,
            FeatureProtection protection,
            IOptions<SpatialOptions> spatial,
            TimeProvider clock,
            ILoggerFactory loggers,
            CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        // Both caves are put through the whole gate before anything is measured, and either one
        // failing ends the request the same way. Measuring first and withholding afterwards would
        // put the answer in memory next to a decision not to give it, which is one refactoring
        // away from leaking it.
        var first = await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, request.Id, ct);
        var second = await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, request.Other, ct);
        if (first is null || second is null)
        {
            return ApiProblems.NotFound("cave.not_found");
        }

        // Lowest id first, however the route was asked, so the same pair is the same answer. In the
        // database's own order, which is that of the hexadecimal text: the kept figures say "from" and
        // "to" by it.
        var (a, b) = string.CompareOrdinal(first.Id.ToString("N"), second.Id.ToString("N")) < 0
            ? (first, second)
            : (second, first);

        // The kept answer is the same for every reader, so whether this one may have it is decided
        // here, by the two caves above and by the line work of both, before it is looked for.
        var srid = spatial.Value.WorkingSrid;
        var (inputsSql, inputsParameters) = ClosestApproachSql.BuildPairInputs(ctx, a.Id, b.Id);
        var inputs = (await db.Database.GetDbConnection().QueryAsync<ClosestApproachInputRow>(
            new CommandDefinition(inputsSql, inputsParameters, cancellationToken: ct))).ToList();
        if (inputs.Count < 2)
        {
            return TypedResults.Ok(WithoutLineWork(a, b));
        }

        var kept = await AnalysisResultSql.FindAsync<ClosestApproachMeasurement>(
            db, AnalysisResultKinds.ClosestApproach, a.Id, b.Id,
            ClosestApproachSql.Fingerprint(inputs, srid), ct);
        if (kept is not null)
        {
            return TypedResults.Ok(ToDto(a, b, kept, inputs));
        }

        // One state of the database for both statements, so that the inputs named are the ones that
        // were measured even if a survey is replaced meanwhile.
        var (sql, parameters) = ClosestApproachSql.BuildForPair(ctx, a.Id, b.Id, srid);
        var (tooCostly, measured) = await ClosestApproachSql.WithinBudgetAsync(
            db,
            ClosestApproachSql.StatementBudgetMs,
            async (connection, transaction) =>
            {
                var of = await connection.QueryAsync<ClosestApproachInputRow>(
                    new CommandDefinition(inputsSql, inputsParameters, transaction, cancellationToken: ct));
                var row = await connection.QuerySingleOrDefaultAsync<ClosestApproachRow>(
                    new CommandDefinition(sql, parameters, transaction, cancellationToken: ct));
                return (Row: row, Inputs: of.ToList());
            },
            ct,
            IsolationLevel.RepeatableRead);
        if (tooCostly)
        {
            return ApiProblems.UnprocessableContent(
                TooCostlyCode,
                "These two caves' surveys are too large to measure against each other in one request.");
        }

        if (measured.Row is null)
        {
            return TypedResults.Ok(WithoutLineWork(a, b));
        }

        // To the second, which is what is shown, and what the database gives back unchanged.
        var now = clock.GetUtcNow();
        var result = new KeptAnalysis<ClosestApproachMeasurement>(
            ClosestApproachMeasurement.Of(measured.Row), now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond)));
        try
        {
            await AnalysisResultSql.SaveAsync(
                db, AnalysisResultKinds.ClosestApproach, a.Id, b.Id,
                ClosestApproachSql.Fingerprint(measured.Inputs, srid), result, ct);
        }
        catch (DbException e) when (!ct.IsCancellationRequested)
        {
            // The answer is right whether or not it could be kept: a cave deleted meanwhile, say.
            loggers.CreateLogger(typeof(CaveClosestApproachEndpoints))
                .LogWarning(e, "A closest approach could not be kept and will be computed again.");
        }

        return TypedResults.Ok(ToDto(a, b, result, measured.Inputs));
    }

    private static async Task<Results<Ok<ClosestApproachTableDto>, UnauthorizedHttpResult, ProblemHttpResult>>
        TableAsync(
            [AsParameters] ClosestApproachTableRequest request,
            SilexGisDbContext db,
            IAccessContextAccessor accessAccessor,
            IOptions<SpatialOptions> spatial,
            CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var maxDistance = request.MaxDistanceM ?? ClosestApproachLimits.DefaultDistanceM;

        // No per-cave gate is run here and none is needed: the query itself admits only caves this
        // caller may read and place, on both the cave row and its line work, so a pair that would
        // be refused one at a time is never formed in the first place.
        var (sql, parameters) = ClosestApproachSql.BuildForArea(
            ctx,
            request.West,
            request.South,
            request.East,
            request.North,
            maxDistance,
            request.Limit ?? ClosestApproachLimits.DefaultRows,
            ClosestApproachLimits.MaxCavesPaired,
            spatial.Value.WorkingSrid);

        // Counted over the same gated pool the pairing drew on, one past the ceiling, so a box
        // holding more caves than one table pairs says so rather than quietly answering for part
        // of itself.
        var (coverageSql, coverageParameters) = ClosestApproachSql.BuildAreaCoverage(
            ctx,
            request.West,
            request.South,
            request.East,
            request.North,
            ClosestApproachLimits.MaxCavesPaired);

        var (tooCostly, answer) = await ClosestApproachSql.WithinBudgetAsync(
            db,
            ClosestApproachSql.StatementBudgetMs,
            async (connection, transaction) =>
            {
                var found = await connection.QueryAsync<ClosestApproachRow>(
                    new CommandDefinition(sql, parameters, transaction, cancellationToken: ct));
                var count = await connection.ExecuteScalarAsync<int>(
                    new CommandDefinition(coverageSql, coverageParameters, transaction, cancellationToken: ct));
                return (Rows: found.ToList(), Admitted: count);
            },
            ct);
        if (tooCostly)
        {
            return ApiProblems.UnprocessableContent(
                TooCostlyCode,
                "The caves in this box are too many or too large to pair in one request. Zoom in.");
        }

        var (rows, admitted) = answer;

        return TypedResults.Ok(new ClosestApproachTableDto(
            [.. rows.Select(ToDto)],
            maxDistance,
            Math.Min(admitted, ClosestApproachLimits.MaxCavesPaired),
            admitted > ClosestApproachLimits.MaxCavesPaired));
    }

    private static ClosestApproachDto WithoutLineWork(Feature a, Feature b) => new(
        a.Id, a.Name, b.Id, b.Name,
        ClosestApproachAbsence.NoLineWork,
        null, null, null, null, null, null);

    private static ClosestApproachDto ToDto(
        Feature a,
        Feature b,
        KeptAnalysis<ClosestApproachMeasurement> result,
        IReadOnlyList<ClosestApproachInputRow> inputs) =>
        ToDto(a.Id, a.Name, b.Id, b.Name, result.Value) with
        {
            ComputedAt = result.ComputedAt,
            Inputs = [.. inputs.Select(i => new ClosestApproachInputDto(i.CaveId, i.LineWorkName, i.FromSurvey))],
        };

    private static ClosestApproachDto ToDto(ClosestApproachRow row) =>
        ToDto(row.CaveAId, row.CaveAName, row.CaveBId, row.CaveBName, ClosestApproachMeasurement.Of(row));

    private static ClosestApproachDto ToDto(
        Guid caveAId, string? caveAName, Guid caveBId, string? caveBName, ClosestApproachMeasurement m) =>
        m.HasAltitudes && !m.AltitudesRelative
            ? new ClosestApproachDto(
                caveAId,
                caveAName,
                caveBId,
                caveBName,
                ClosestApproachAbsence.None,
                m.DistanceM,
                m.HorizontalDistanceM,
                m.VerticalDistanceM,
                m.BearingDegrees,
                Point(m.FromLongitude, m.FromLatitude, m.FromAltitude),
                Point(m.ToLongitude, m.ToLatitude, m.ToAltitude))
            : new ClosestApproachDto(
                caveAId,
                caveAName,
                caveBId,
                caveBName,
                // A drawing with no depth at all is the more basic gap, so it is the one named.
                m.HasAltitudes ? ClosestApproachAbsence.AltitudesRelative : ClosestApproachAbsence.NoAltitudes,
                null, null, null, null, null, null);

    private static ClosestApproachPointDto? Point(double? longitude, double? latitude, double? altitude) =>
        longitude is { } x && latitude is { } y && altitude is { } z
            ? new ClosestApproachPointDto(x, y, z)
            : null;
}
