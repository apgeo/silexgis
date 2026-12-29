// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;

namespace SilexGis.Api.Features.Caves;

/// <summary>A survey station as a scan's viewer draws it.</summary>
/// <param name="Name">The station's name, as the survey's rows hold it.</param>
/// <param name="X">Metres from the tiles' zero point along the tiles' +X.</param>
/// <param name="Y">The same, along +Y.</param>
/// <param name="Z">The same, along +Z (up).</param>
/// <param name="Entrance">Whether the survey calls it an entrance.</param>
public sealed record SurveyLineStationDto(string Name, double X, double Y, double Z, bool Entrance);

/// <summary>A survey leg, its two ends given by their places in the list of stations.</summary>
/// <param name="Surface">Measured above ground.</param>
/// <param name="Duplicate">Measures passage another leg measures as well.</param>
public sealed record SurveyLineLegDto(int From, int To, bool Surface, bool Duplicate);

/// <summary>A cave's survey in the frame one of its scans is drawn in.</summary>
/// <param name="ScanModelId">The scan.</param>
/// <param name="LineModelId">The line plot the stations and legs are of.</param>
/// <param name="LineName">What that line plot is called.</param>
/// <param name="FittedOnThisSurvey">Whether the scan was placed on stations of this very survey, which then lie near by construction.</param>
/// <param name="FittedPairs">How many stations it was placed on, when it was.</param>
/// <param name="Truncated">The survey holds more than one answer carries: what is here is not all of it.</param>
public sealed record SurveyModelSurveyLineDto(
    Guid ScanModelId,
    Guid LineModelId,
    string LineName,
    bool FittedOnThisSurvey,
    int? FittedPairs,
    IReadOnlyList<SurveyLineStationDto> Stations,
    IReadOnlyList<SurveyLineLegDto> Legs,
    bool Truncated);

/// <summary>
/// The survey drawn inside the scan: the stations and legs of one of the cave's line plots, carried
/// into the metres the scan's tiles are written in.
/// </summary>
/// <remarks>
/// The gate is the survey models' own — Read on the cave, with its exact location open — and the
/// scan and the line plot are of the same cave, so one question answers for both. A scan that is not
/// the caller's to see, a line plot that is another cave's and one that does not exist are the same
/// answer, or the difference would tell which caves have which surveys.
/// </remarks>
public static class SurveyModelSurveyLineEndpoints
{
    /// <summary>The most stations one answer carries.</summary>
    public const int MaxStations = 20_000;

    /// <summary>The most legs one answer carries.</summary>
    public const int MaxLegs = 40_000;

    public static RouteGroupBuilder MapSurveyModelSurveyLineEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/survey-models/{id:guid}/survey-line", SurveyLineAsync)
            .WithTags("SurveyModels")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("The stations and legs of one of the cave's line plots (the current one, or the one named by `line`) in the frame a point cloud's tiles are written in, for drawing the survey inside the scan. Withheld without the exact-location permission; refused while the scan is not tiled or not placed, while the cave has no line plot that has been read, and when the heights of the line plot, or of the one the scan was placed on, are only relative — unless the scan was placed on that very line plot as it is now.");
        return api;
    }

    private static async Task<Results<Ok<SurveyModelSurveyLineDto>, UnauthorizedHttpResult, ProblemHttpResult>> SurveyLineAsync(
        Guid id,
        Guid? line,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var scan = await db.SurveyModels.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct);
        var cave = scan is null ? null : await SurveyModelEndpoints.CaveFeatureAsync(db, scan.CaveFeatureId, ct);
        if (scan is null || cave is null
            || !await SurveyModelAccess.VisibleAsync(access, protection, ctx, cave, ct))
        {
            return ApiProblems.NotFound("survey_model.not_found");
        }

        var linePlot = await ScanSurveyLines.LinePlotAsync(db, scan.CaveFeatureId, line, ct);
        if (linePlot is null && line is not null)
        {
            return ApiProblems.NotFound("survey_model.not_found");
        }

        if (SurveyModelKinds.Of(scan.Format) != SurveyModelKind.PointCloud)
        {
            return ApiProblems.Conflict(
                "survey_model.not_tiled", "Only a point cloud has a frame of its own to draw a survey in.");
        }

        if (linePlot is null)
        {
            return ApiProblems.Conflict(
                "survey_model.no_line_plot", "The cave has no current line plot that has been read, so there is no survey to draw.");
        }

        var (frame, obstacle) = ScanSurveyLines.FrameOf(scan, linePlot, await ScanSurveyLines.FitOfAsync(db, scan, ct));
        if (frame is null)
        {
            return obstacle switch
            {
                ScanSurveyObstacle.NotTiled => ApiProblems.Conflict(
                    "survey_model.not_tiled", "The scan has not been tiled yet, so it has no frame to draw a survey in."),
                ScanSurveyObstacle.NotPlaced => ApiProblems.Conflict(
                    "survey_model.not_placed", "The scan has not been placed, so nothing says where the survey lies in it."),
                _ => ApiProblems.Conflict(
                    "survey_model.line_heights_relative",
                    "The heights of this line plot, or of the one the scan was placed on, count from a zero of their own, so nothing says how high it lies in the scan. Place the scan on this survey's stations, or give the surveys their heights and place the scan again."),
            };
        }

        var read = await ScanSurveyLines.ReadAsync(db, linePlot.Id, frame, MaxStations, MaxLegs, ct);
        return TypedResults.Ok(new SurveyModelSurveyLineDto(
            scan.Id,
            linePlot.Id,
            linePlot.Name,
            frame.Fitted.Count > 0,
            frame.Fitted.Count > 0 ? frame.Fitted.Count : null,
            [.. read.Stations.Select(s => new SurveyLineStationDto(
                s.Name, Math.Round(s.X, 3), Math.Round(s.Y, 3), Math.Round(s.Z, 3), s.Entrance))],
            [.. read.Legs.Select(l => new SurveyLineLegDto(l.From, l.To, l.Surface, l.Duplicate))],
            read.Truncated));
    }
}
