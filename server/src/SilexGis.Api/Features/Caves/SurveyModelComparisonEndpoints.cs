// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Features.Caves;

/// <summary>
/// How far apart a scan and a survey of the same cave are: asking for the comparison, and reading
/// what it found.
/// </summary>
/// <remarks>
/// <para>
/// The answer names stations and says how far each is from rock, which is the survey's shape, so it is
/// read exactly where the scan is: Read on the cave with its exact location open. Asking needs Write
/// as well, since the first time it starts the scan's processing. A scan that is not the caller's to
/// see, a line plot of another cave and a comparison of another scan are one answer, that of one that
/// does not exist.
/// </para>
/// <para>
/// Comparisons with what a build of a linked repository made are read with that build and are in no
/// answer here.
/// </para>
/// </remarks>
public static class SurveyModelComparisonEndpoints
{
    /// <summary>No comparison of this scan with this id.</summary>
    public const string NotFoundCode = "scan_comparison.not_found";

    public static RouteGroupBuilder MapSurveyModelComparisonEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/survey-models/{id:guid}/comparisons", AskAsync)
            .WithValidation<SurveyModelComparisonRequest>()
            .WithTags("SurveyModels")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Asks how far apart a placed point cloud and one of the cave's line plots (the current one by default) are; a comparison made before is made again (Write on the cave, with its exact location). The first time the scan is prepared by the worker, which can take minutes. Refused while the two have no frame in common, while the scan's processing is queued or running for something else, and while a step of it is being done on another computer. Asked for again while it is under way, it is the same comparison.");
        api.MapGet("/survey-models/{id:guid}/comparisons", ListAsync)
            .WithTags("SurveyModels")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The comparisons of a point cloud with the cave's line plots, the last asked for first, with their figures. Withheld without the exact-location permission.");
        api.MapGet("/survey-models/{id:guid}/comparisons/{comparisonId:guid}", OneAsync)
            .WithTags("SurveyModels")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("One comparison of a point cloud with a line plot, with how far each station is from scanned rock. Withheld without the exact-location permission.");
        return api;
    }

    private static async Task<Results<Accepted<SurveyModelComparisonDto>, UnauthorizedHttpResult, ProblemHttpResult>> AskAsync(
        Guid id,
        SurveyModelComparisonRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        ITypedPropertiesValidator schemas,
        ScanWorkerHandoff worker,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (await VisibleScanAsync(db, access, protection, ctx, id, ct) is not var (scan, cave))
        {
            return ApiProblems.NotFound("survey_model.not_found");
        }

        if (!await SurveyModelAccess.WritableAsync(access, ctx, cave, ct))
        {
            return ApiProblems.Forbidden();
        }

        var line = await ScanSurveyLines.LinePlotAsync(db, scan.CaveFeatureId, request.LineModelId, ct);
        if (line is null)
        {
            return request.LineModelId is not null
                ? ApiProblems.NotFound("survey_model.not_found")
                : ApiProblems.Conflict(
                    ScanComparisonRefusals.NoSurvey, "The cave has no current line plot that has been read, so there is no survey to compare the scan with.");
        }

        var (frame, obstacle) = ScanSurveyLines.FrameOf(scan, line, await ScanSurveyLines.FitOfAsync(db, scan, ct));
        if (frame is null)
        {
            return ApiProblems.Conflict(ScanComparisonHandler.RefusalOf(obstacle), obstacle switch
            {
                ScanSurveyObstacle.NotPlaced => "The scan has not been placed, so nothing says where the survey lies in it.",
                ScanSurveyObstacle.HeightsRelative =>
                    "The heights of the line plot, or of the one the scan was placed on, count from a zero of their own, so nothing says how high it lies in the scan. Place the scan on this survey's stations, or give the surveys their heights and place the scan again.",
                _ => "The scan has not been tiled yet, so it has no frame to compare a survey in.",
            });
        }

        var asked = await ScanComparisonRequests.AskAsync(
            db,
            scan,
            c => c.LineModelId == line.Id,
            row => row.LineModelId = line.Id,
            outline => ScanComparisons.InputsHash(frame, line, outline),
            ctx.UserId,
            schemas,
            worker,
            clock,
            ct);
        if (asked.Problem is { } problem)
        {
            return problem;
        }

        // Nothing was written: the scan or the line plot has just been deleted.
        return asked.Row is { } made
            ? TypedResults.Accepted(
                $"/api/v1/survey-models/{scan.Id}/comparisons/{made.Id}", ToDto(made, line, frame, asked.OutlineId))
            : ApiProblems.NotFound("survey_model.not_found");
    }

    private static async Task<Results<Ok<IReadOnlyList<SurveyModelComparisonDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        Guid id,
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

        if (await VisibleScanAsync(db, access, protection, ctx, id, ct) is not var (scan, _))
        {
            return ApiProblems.NotFound("survey_model.not_found");
        }

        var rows = await RowsOf(db, scan).AsNoTracking().OrderByDescending(c => c.CreatedAt).Select(WithoutStations).ToListAsync(ct);
        var ids = rows.Select(r => r.LineModelId!.Value).ToList();
        var lines = await db.SurveyModels.AsNoTracking().Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);
        var outline = rows.Count == 0 ? null : (await ScanComparisons.OutlineAsync(db, scan, ct))?.Id;
        var fit = rows.Count == 0 ? null : await ScanSurveyLines.FitOfAsync(db, scan, ct);
        return TypedResults.Ok<IReadOnlyList<SurveyModelComparisonDto>>(
        [
            .. rows
                .Where(r => lines.ContainsKey(r.LineModelId!.Value))
                .Select(r => ToDto(r, lines[r.LineModelId!.Value], ScanSurveyLines.FrameOf(scan, lines[r.LineModelId!.Value], fit).Frame, outline)),
        ]);
    }

    private static async Task<Results<Ok<SurveyModelComparisonDetailDto>, UnauthorizedHttpResult, ProblemHttpResult>> OneAsync(
        Guid id,
        Guid comparisonId,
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

        if (await VisibleScanAsync(db, access, protection, ctx, id, ct) is not var (scan, _))
        {
            return ApiProblems.NotFound("survey_model.not_found");
        }

        var row = await RowsOf(db, scan).AsNoTracking().FirstOrDefaultAsync(c => c.Id == comparisonId, ct);
        var line = row is null ? null : await db.SurveyModels.AsNoTracking().FirstOrDefaultAsync(m => m.Id == row.LineModelId, ct);
        if (row is null || line is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        var outline = (await ScanComparisons.OutlineAsync(db, scan, ct))?.Id;
        var stations = row.Stations is null
            ? []
            : JsonSerializer.Deserialize<List<ScanComparisonDistance>>(row.Stations, JsonSerializerOptions.Web) ?? [];
        return TypedResults.Ok(new SurveyModelComparisonDetailDto(
            ToDto(row, line, ScanSurveyLines.FrameOf(scan, line, await ScanSurveyLines.FitOfAsync(db, scan, ct)).Frame, outline),
            [.. stations.Select(s => new SurveyModelComparisonStationDto(s.Name, s.DistanceM))]));
    }

    /// <summary>The scan's comparisons with line plots of its cave.</summary>
    private static IQueryable<ScanComparisonRow> RowsOf(SilexGisDbContext db, SurveyModel scan) =>
        db.ScanComparisons.Where(c => c.ScanModelId == scan.Id
            && db.SurveyModels.Any(m => m.Id == c.LineModelId && m.CaveFeatureId == scan.CaveFeatureId));

    /// <summary>A row without its stations, which can be a megabyte and are in no list.</summary>
    private static readonly Expression<Func<ScanComparisonRow, ScanComparisonRow>> WithoutStations = c => new ScanComparisonRow
    {
        Id = c.Id,
        CaveFeatureId = c.CaveFeatureId,
        ScanModelId = c.ScanModelId,
        LineModelId = c.LineModelId,
        OutlineArtifactId = c.OutlineArtifactId,
        PlacementHash = c.PlacementHash,
        LineHash = c.LineHash,
        Status = c.Status,
        ErrorCode = c.ErrorCode,
        Figures = c.Figures,
        CreatedAt = c.CreatedAt,
        FinishedAt = c.FinishedAt,
    };

    /// <summary>The scan and its cave, or null when there is no such scan for this caller.</summary>
    private static async Task<(SurveyModel Scan, Feature Cave)?> VisibleScanAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid id, CancellationToken ct)
    {
        var scan = await db.SurveyModels.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct);
        var cave = scan is null ? null : await SurveyModelEndpoints.CaveFeatureAsync(db, scan.CaveFeatureId, ct);
        return scan is not null && cave is not null
            && await SurveyModelAccess.VisibleAsync(access, protection, ctx, cave, ct)
                ? (scan, cave)
                : null;
    }

    private static SurveyModelComparisonDto ToDto(ScanComparisonRow row, SurveyModel line, ScanSurveyFrame? frame, Guid? outline)
    {
        var figures = row.Figures is null
            ? null
            : JsonSerializer.Deserialize<ScanComparisonFigures>(row.Figures, JsonSerializerOptions.Web);
        var age = figures is null ? SurveyModelComparisonAge.Current
            : row.OutlineArtifactId != outline ? SurveyModelComparisonAge.ScanReplaced
            : row.LineHash != ScanComparisons.LineHash(line) ? SurveyModelComparisonAge.LineChanged
            // Taken off its place counts as moved.
            : frame is null || row.PlacementHash != ScanComparisons.PlacementHash(frame) ? SurveyModelComparisonAge.ScanMoved
            : SurveyModelComparisonAge.Current;
        return new SurveyModelComparisonDto(
            row.Id,
            row.ScanModelId,
            line.Id,
            line.Name,
            row.Status,
            row.ErrorCode,
            figures is null ? null : SurveyModelComparisonFiguresDto.Of(figures),
            age,
            row.CreatedAt,
            row.FinishedAt);
    }
}
