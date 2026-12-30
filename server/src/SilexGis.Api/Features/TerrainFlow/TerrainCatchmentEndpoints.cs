// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using NetTopologySuite.Geometries;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Potential;
using SilexGis.Domain.Terrain;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Terrain;

namespace SilexGis.Api.Features.TerrainFlow;

/// <summary>Which place's catchment is asked for: a position, or a feature recorded at one.</summary>
/// <param name="ResultId">
/// The water-flow run to walk; left out, the newest finished one the caller may read whose
/// computed ground holds the place.
/// </param>
/// <param name="FeatureId">
/// A recorded feature in place of a position. A point is used as it stands; an outline, such as a
/// mapped doline, by its cell the most ground drains through.
/// </param>
/// <param name="SnapMeters">
/// How far the place may be moved to the drainage line beside it. Left out, two cells; nought
/// takes the cell the place is in.
/// </param>
public sealed record TerrainCatchmentRequest(
    Guid? ResultId = null,
    double? Longitude = null,
    double? Latitude = null,
    Guid? FeatureId = null,
    double? SnapMeters = null);

public sealed class TerrainCatchmentRequestValidator : AbstractValidator<TerrainCatchmentRequest>
{
    public TerrainCatchmentRequestValidator()
    {
        RuleFor(x => x)
            .Must(x => x.FeatureId is null
                ? x.Longitude is not null && x.Latitude is not null
                : x.Longitude is null && x.Latitude is null)
            .WithName("position")
            .WithMessage("Give either a longitude and a latitude, or a feature.");
        RuleFor(x => x.Longitude).InclusiveBetween(-180d, 180d);
        RuleFor(x => x.Latitude).InclusiveBetween(-90d, 90d);
        RuleFor(x => x.SnapMeters)
            .Must(m => m is null || (double.IsFinite(m.Value) && m >= 0d && m <= TerrainFlowRules.MaxSnapMeters))
            .WithMessage(FormattableString.Invariant(
                $"The place may be moved between 0 and {TerrainFlowRules.MaxSnapMeters} metres."));
    }
}

/// <summary>The ground whose surface water runs to one place, by the shape of the terrain alone.</summary>
/// <param name="Outline">Its outline, following the cells of the run.</param>
/// <param name="ReachesEdge">
/// Whether it runs into the edge of the computed ground or a hole in the elevation: it is then the
/// least the catchment can be.
/// </param>
/// <param name="EndsHere">Whether water stops at the place: it lies in a closed hollow the run kept.</param>
/// <param name="StopsAtEdge">
/// Whether the place lies where the computed ground ends, with nothing lower that is known of:
/// where the water goes from there cannot be said, neither that it stops nor that it runs on.
/// </param>
/// <param name="Longitude">The centre of the cell the catchment was taken from.</param>
/// <param name="MovedMeters">How far that is from the place asked about; null for an outline.</param>
/// <param name="SourceIsProtected">
/// Whether the feature asked about has its location protected. The outline then leads to it, so
/// one that is saved should be protected as well.
/// </param>
public sealed record TerrainCatchmentDto(
    Guid ResultId,
    Guid? FeatureId,
    GeoJsonGeometry Outline,
    int Cells,
    double AreaM2,
    bool ReachesEdge,
    bool EndsHere,
    bool StopsAtEdge,
    double Longitude,
    double Latitude,
    double? MovedMeters,
    double CellMeters,
    TerrainFlowDepressions Depressions,
    double ShallowMeters,
    DateTimeOffset? ComputedAt,
    bool SourceIsProtected);

/// <summary>The catchment above a place, walked over the directions a water-flow run kept.</summary>
/// <remarks>
/// <para>
/// A reading: nothing is stored, and keeping an outline is an ordinary feature created through the
/// ordinary route, under the rights that takes.
/// </para>
/// <para>
/// <b>The outline points at the place.</b> Its lowest corner is the sink it was drawn for, so a
/// feature is only answered about for a caller who may place it exactly, and for anybody else the
/// answer is the one given for a feature that does not exist — decided before the runs are looked
/// at, so that not even "no run covers it" is said about it.
/// </para>
/// </remarks>
public static class TerrainCatchmentEndpoints
{
    public const string NotCoveredCode = "terrain_flow.not_covered";
    public const string NoPositionCode = "terrain_flow.no_position";
    public const string FilesMissingCode = "terrain_flow.files_missing";

    public static RouteGroupBuilder MapTerrainCatchmentEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/terrain/flow/catchment", CatchmentAsync).WithValidation<TerrainCatchmentRequest>()
            .WithTags("TerrainFlow")
            .WithSummary("The ground whose surface water runs to a position or a recorded feature, "
                + "from a water-flow run. Stores nothing.");
        return api;
    }

    private static async Task<Results<Ok<TerrainCatchmentDto>, UnauthorizedHttpResult, ProblemHttpResult>> CatchmentAsync(
        TerrainCatchmentRequest request,
        FeatureProtection protection,
        TerrainFlowResultAccess resultAccess,
        TerrainWorkspace workspace,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!TerrainFlowResultAccess.MayReadAny(ctx))
        {
            return ApiProblems.Forbidden(TerrainFlowEndpoints.ForbiddenCode);
        }

        Geometry? shape = null;
        var isProtected = false;
        if (request.FeatureId is { } featureId)
        {
            var scoped = await protection.ScopeFeatureAsync(ctx, featureId, ct);
            if (scoped is null)
            {
                return ApiProblems.NotFound(StudyArea.NotFoundCode);
            }

            if (scoped.Geometry is not (Point or Polygon or MultiPolygon) || scoped.Geometry.IsEmpty)
            {
                return ApiProblems.BadRequest(
                    NoPositionCode, "A catchment is drawn above a point or an outline; that feature is neither.");
            }

            shape = scoped.Geometry;
            isProtected = !(await protection.UnprotectedByAncestryIdsAsync([featureId], ct)).Contains(featureId);
        }

        var place = shape switch
        {
            null => new Coordinate(request.Longitude!.Value, request.Latitude!.Value),
            Point point => point.Coordinate,
            _ => shape.InteriorPoint.Coordinate,
        };

        TerrainFlowResult? row;
        if (request.ResultId is { } resultId)
        {
            row = await resultAccess.ReadAsync(ctx, resultId, ct);
            if (row is null)
            {
                return ApiProblems.NotFound(TerrainFlowEndpoints.NotFoundCode);
            }
        }
        else
        {
            row = await resultAccess.NewestCoveringAsync(ctx, place.X, place.Y, ct);
        }

        if (row is not { Status: TerrainFlowResultStatus.Ready, West: { } west, North: { } north, East: { } east, South: { } south, Columns: { } columns, Rows: { } rows })
        {
            return NotCovered();
        }

        var grid = new EvidenceGrid(west, north, (east - west) / columns, (north - south) / rows, columns, rows, row.CellMeters);
        var cells = await TerrainFlowStore.ReadAsync(
            Path.Combine(workspace.FlowResultFor(row.Id), TerrainFlowStore.FileName), grid.CellCount, ct);
        if (cells is null)
        {
            return ApiProblems.Conflict(
                FilesMissingCode, "What that run computed is no longer on the server; delete it and run it again.");
        }

        var directions = new TerrainFlowDirections(grid, cells.Directions);
        int? cell;
        double? moved = null;
        if (shape is null or Point)
        {
            var snapped = directions.Snap(
                cells.Upslope, place.X, place.Y, request.SnapMeters ?? (TerrainFlowRules.DefaultSnapCells * row.CellMeters));
            (cell, moved) = (snapped?.Cell, snapped?.MovedMeters);
        }
        else
        {
            // An outline smaller than a cell can hold no cell's centre; its own place stands in.
            cell = directions.Lowest(cells.Upslope, EvidenceSurfaces.Inside(grid, shape))
                ?? directions.Snap(cells.Upslope, place.X, place.Y, 0d)?.Cell;
        }

        if (cell is not { } from)
        {
            return NotCovered();
        }

        var catchment = directions.CatchmentOf(from);
        var centre = directions.CentreOf(from);
        return TypedResults.Ok(new TerrainCatchmentDto(
            row.Id,
            request.FeatureId,
            GeoJsonGeometry.From(CellOutline.Of(grid, catchment.Cells)!),
            catchment.Count,
            catchment.AreaM2,
            catchment.ReachesEdge,
            directions.IsSink(from),
            directions.LeavesSight(from),
            centre.X,
            centre.Y,
            moved,
            row.CellMeters,
            row.Depressions,
            row.ShallowMeters,
            row.ComputedAt,
            isProtected));
    }

    private static ProblemHttpResult NotCovered() => ApiProblems.Conflict(
        NotCoveredCode,
        "No water-flow run you may read covers that place with elevation. Ask for one over an area that holds it.");
}
