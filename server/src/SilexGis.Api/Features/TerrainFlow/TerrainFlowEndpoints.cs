// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Terrain;
using SilexGis.Infrastructure.Analysis;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Terrain;

namespace SilexGis.Api.Features.TerrainFlow;

/// <summary>Whether a water-flow run can be asked for here, and what one may be asked for.</summary>
/// <param name="AnalysisAvailable">Whether the analysis program answers.</param>
/// <param name="UnavailableReason">Why it does not, as a stable code; null when it does.</param>
/// <param name="HasElevation">Whether the installation has elevation built.</param>
/// <param name="MaxCells">The most cells one run may cover, its margin included.</param>
public sealed record TerrainFlowAvailabilityDto(
    bool AnalysisAvailable,
    string? UnavailableReason,
    bool HasElevation,
    long MaxCells,
    double MinCellMeters,
    double MaxCellMeters,
    double DefaultMarginMeters,
    double MaxMarginMeters,
    double MaxShallowMeters);

/// <summary>One picture of a finished run.</summary>
/// <param name="Cells">How many cells of the area it has a value for.</param>
/// <param name="Low">The value its first colour stands for; anything below takes that colour too.</param>
/// <param name="High">The value its last colour stands for.</param>
/// <param name="Url">
/// Where the picture is read from, for a few minutes: a cloud-optimised raster with
/// <see cref="TerrainFlowResultDto.NoData"/> where there is no answer. Null when its file is gone.
/// </param>
public sealed record TerrainFlowPictureDto(
    TerrainFlowProduct Product, int Cells, double? Minimum, double? Maximum, double Low, double High, string? Url);

/// <summary>One water-flow run, as one reader sees it.</summary>
/// <param name="ShallowMeters">When hollows are kept, how deep one may be and still have been filled as a flaw.</param>
/// <param name="TerrainBuildActive">
/// Whether the elevation it was made from is still the one in use; null until the run is computed.
/// </param>
/// <param name="West">The box of the computed ground, its margin included; null until computed.</param>
/// <param name="AreaCells">How many cells lie inside the area.</param>
/// <param name="EdgeFedCells">
/// How many of them take in water from beyond the computed ground: what is shown for them is the
/// least it can be.
/// </param>
/// <param name="Sinks">How many places in the area water runs into and does not leave.</param>
/// <param name="SourceMeters">The cell size of the finest elevation read, in metres.</param>
/// <param name="FilesMissing">
/// Whether the run is finished but what it wrote is no longer on the disk, as after a restore from
/// a backup. It can only be deleted and asked for again.
/// </param>
/// <param name="AreaDeleted">
/// Whether the area it was run over has been deleted. Shown to whoever asked for the run and to full
/// administrators only, without the area's name, its box or a picture: all that is left is to delete it.
/// </param>
/// <param name="Mine">Whether the reader asked for this run.</param>
/// <param name="MayDelete">Whether the server would accept this reader's deleting it.</param>
public sealed record TerrainFlowResultDto(
    Guid Id,
    Guid AreaFeatureId,
    string? AreaName,
    double CellMeters,
    double MarginMeters,
    TerrainFlowDepressions Depressions,
    double ShallowMeters,
    Guid? TerrainBuildId,
    bool? TerrainBuildActive,
    TerrainFlowResultStatus Status,
    string? ErrorCode,
    string? Message,
    double? West,
    double? South,
    double? East,
    double? North,
    int? Columns,
    int? Rows,
    int? AreaCells,
    int? EdgeFedCells,
    int? Sinks,
    double? SourceMeters,
    string? ToolVersion,
    IReadOnlyList<TerrainFlowPictureDto> Pictures,
    bool FilesMissing,
    long SizeBytes,
    double NoData,
    bool AreaDeleted,
    bool Mine,
    string? RequestedByName,
    bool MayDelete,
    DateTimeOffset? ComputedAt,
    DateTimeOffset CreatedAt);

/// <summary>A water-flow run asked for.</summary>
/// <param name="CellMeters">The size of a cell on the ground, in metres.</param>
/// <param name="MarginMeters">How far past the area to compute; left out, a kilometre.</param>
/// <param name="Depressions">What to do with closed hollows; left out, they are kept.</param>
/// <param name="ShallowMeters">
/// When hollows are kept, how deep one may be and still be filled as a flaw of the elevation.
/// Left out or nought, every hollow is kept.
/// </param>
public sealed record TerrainFlowRunRequest(
    Guid AreaFeatureId,
    double CellMeters,
    double? MarginMeters = null,
    TerrainFlowDepressions? Depressions = null,
    double? ShallowMeters = null);

public sealed class TerrainFlowRunRequestValidator : AbstractValidator<TerrainFlowRunRequest>
{
    public TerrainFlowRunRequestValidator()
    {
        RuleFor(x => x.AreaFeatureId).NotEmpty();
        RuleFor(x => x.CellMeters)
            .Must(m => double.IsFinite(m) && m >= TerrainFlowRules.MinCellMeters && m <= TerrainFlowRules.MaxCellMeters)
            .WithMessage(FormattableString.Invariant(
                $"A cell is between {TerrainFlowRules.MinCellMeters} and {TerrainFlowRules.MaxCellMeters} metres."));
        RuleFor(x => x.MarginMeters)
            .Must(m => m is null || (double.IsFinite(m.Value) && m >= 0d && m <= TerrainFlowRules.MaxMarginMeters))
            .WithMessage(FormattableString.Invariant(
                $"A margin is between 0 and {TerrainFlowRules.MaxMarginMeters} metres."));
        RuleFor(x => x.Depressions).IsInEnum();
        RuleFor(x => x.ShallowMeters)
            .Must(m => m is null || (double.IsFinite(m.Value) && m >= 0d && m <= TerrainFlowRules.MaxShallowMeters))
            .WithMessage(FormattableString.Invariant(
                $"The depth of a hollow to fill is between 0 and {TerrainFlowRules.MaxShallowMeters} metres."));
        RuleFor(x => x.ShallowMeters)
            .Must(m => m is null or 0d)
            .When(x => x.Depressions == TerrainFlowDepressions.Fill)
            .WithMessage("A depth is only given when hollows are kept; otherwise every one is filled.");
    }
}

/// <summary>
/// Water-flow runs: asking for one over an area, and reading and deleting what they produced.
/// </summary>
/// <remarks>
/// <para>
/// <b>Signed-in and internal.</b> Nothing here is exported, shared by link or shown to anybody
/// without an account. The one route that answers without a session is a picture's own bytes,
/// opened by a token that lasts minutes and is minted only for a reader who has just passed the
/// reading rule.
/// </para>
/// <para>
/// <b>Who may read a run</b> is decided in one place, <see cref="TerrainFlowResultAccess"/>: the
/// terrain right, and the area it was run over, which the reader must be able to place today. A
/// run the reader may not read is answered exactly as one that does not exist, by every route.
/// </para>
/// <para>
/// <b>When the area is deleted</b> nobody can read the run any more. Whoever asked for it and full
/// administrators are still told that it is there, so that it can be deleted with its pictures.
/// </para>
/// </remarks>
public static class TerrainFlowEndpoints
{
    public const string NotFoundCode = "terrain_flow.not_found";
    public const string ForbiddenCode = "access.forbidden";
    public const string NoTerrainCode = "terrain_flow.no_terrain";
    public const string AnalysisUnavailableCode = TerrainFlowFailures.AnalysisUnavailable;
    public const string RoutePrefix = "terrain_flow";

    public static RouteGroupBuilder MapTerrainFlowEndpoints(this RouteGroupBuilder api)
    {
        var flow = api.MapGroup("/terrain/flow").WithTags("TerrainFlow");

        flow.MapGet("/availability", AvailabilityAsync)
            .WithSummary("Whether a water-flow run can be asked for here, and within what limits.");
        flow.MapGet("/results", ListAsync)
            .WithSummary("The water-flow runs the caller may read, newest first, optionally those over one area.");
        flow.MapGet("/results/{id:guid}", GetAsync)
            .WithSummary("One water-flow run.");
        flow.MapPost("/results", RunAsync).WithValidation<TerrainFlowRunRequest>()
            .WithSummary("Queues a water-flow run over an area. Needs the right to read the terrain.");
        flow.MapDelete("/results/{id:guid}", DeleteAsync)
            .WithSummary("Deletes a run and its pictures (whoever asked for it, or a full administrator).");
        flow.MapGet("/results/{id:guid}/content/{product}", ContentAsync)
            .AllowAnonymous()
            .WithSummary("One picture of a run as a cloud-optimised raster. Token-validated; supports Range.");

        return api;
    }

    private static async Task<Results<Ok<TerrainFlowAvailabilityDto>, UnauthorizedHttpResult, ProblemHttpResult>> AvailabilityAsync(
        SilexGisDbContext db, IWhiteboxTools tools, IAccessContextAccessor accessAccessor, CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!TerrainFlowResultAccess.MayReadAny(ctx))
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        return TypedResults.Ok(new TerrainFlowAvailabilityDto(
            tools.IsAvailable,
            tools.IsAvailable ? null : tools.UnavailableReason,
            await db.TerrainBuilds.AsNoTracking().AnyAsync(b => b.IsActive, ct),
            TerrainFlowRules.MaxCells,
            TerrainFlowRules.MinCellMeters,
            TerrainFlowRules.MaxCellMeters,
            TerrainFlowRules.DefaultMarginMeters,
            TerrainFlowRules.MaxMarginMeters,
            TerrainFlowRules.MaxShallowMeters));
    }

    private static async Task<Results<Ok<List<TerrainFlowResultDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        Guid? areaFeatureId,
        SilexGisDbContext db,
        TerrainFlowResultAccess resultAccess,
        TerrainWorkspace workspace,
        ITerrainFlowRasterTokenService tokens,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!TerrainFlowResultAccess.MayReadAny(ctx))
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        var rows = await db.TerrainFlowResults.AsNoTracking()
            .Where(r => areaFeatureId == null || r.AreaFeatureId == areaFeatureId)
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id)
            .ToListAsync(ct);
        var stranded = await resultAccess.StrandedAsync(ctx, rows, ct);
        var shown = (await resultAccess.ReadableAsync(ctx, rows, ct)).Select(r => r.Id).ToHashSet();
        shown.UnionWith(stranded);
        return TypedResults.Ok(await ToDtosAsync(
            [.. rows.Where(r => shown.Contains(r.Id))], stranded, ctx, user, db, workspace, tokens, ct));
    }

    private static async Task<Results<Ok<TerrainFlowResultDto>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        Guid id,
        SilexGisDbContext db,
        TerrainFlowResultAccess resultAccess,
        TerrainWorkspace workspace,
        ITerrainFlowRasterTokenService tokens,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!TerrainFlowResultAccess.MayReadAny(ctx))
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        var row = await db.TerrainFlowResults.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (row is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        var stranded = await resultAccess.StrandedAsync(ctx, [row], ct);
        return stranded.Count == 0 && (await resultAccess.ReadableAsync(ctx, [row], ct)).Count == 0
            ? ApiProblems.NotFound(NotFoundCode)
            : TypedResults.Ok((await ToDtosAsync([row], stranded, ctx, user, db, workspace, tokens, ct))[0]);
    }

    private static async Task<Results<Accepted<TerrainFlowResultDto>, UnauthorizedHttpResult, ProblemHttpResult>> RunAsync(
        TerrainFlowRunRequest request,
        SilexGisDbContext db,
        FeatureProtection protection,
        IWhiteboxTools tools,
        TerrainWorkspace workspace,
        ITerrainFlowRasterTokenService tokens,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!TerrainFlowResultAccess.MayReadAny(ctx))
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        var (outline, refusal) = await StudyAreaGate.OutlineAsync(
            protection, ctx, request.AreaFeatureId, RoutePrefix, "follow water over", ct);
        if (refusal is not null)
        {
            return refusal;
        }

        var margin = request.MarginMeters ?? TerrainFlowRules.DefaultMarginMeters;
        var box = outline!.EnvelopeInternal;
        var (grid, problem) = TerrainFlowRules.Grid(box.MinX, box.MinY, box.MaxX, box.MaxY, request.CellMeters, margin);
        if (grid is null)
        {
            return ApiProblems.BadRequest(
                $"{RoutePrefix}.{problem}",
                problem == TerrainFlowRules.TooManyCellsCode
                    ? FormattableString.Invariant(
                        $"That area with its margin is more than {TerrainFlowRules.MaxCells} cells at that size; choose a larger cell or a smaller margin.")
                    : FormattableString.Invariant(
                        $"That area with its margin cannot be covered by one grid; it may be at most {TerrainFlowRules.MaxLatitudeSpanDegrees} degree from south to north."));
        }

        // Both asked before anything is queued, so neither is learnt from a run that failed.
        if (!tools.IsAvailable)
        {
            return ApiProblems.Conflict(
                AnalysisUnavailableCode,
                "Water flow is worked out by the terrain-analysis program (WhiteboxTools), which this "
                + "installation does not run. An administrator can set it up; until then it cannot be asked for.",
                "reason",
                tools.UnavailableReason);
        }

        if (!await db.TerrainBuilds.AsNoTracking().AnyAsync(b => b.IsActive, ct))
        {
            return ApiProblems.Conflict(NoTerrainCode, "This installation has no elevation built.");
        }

        // Counted and added in one turn, so that two requests at once cannot both find room for one.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await TerrainRunLimitSql.TakeTurnAsync(db, TerrainRunKind.WaterFlow, ctx.UserId, ct);
        var own = db.TerrainFlowResults.Where(r => r.RequestedByUserId == ctx.UserId);
        if (TerrainRunGate.Refusal(
            RoutePrefix,
            await own.CountAsync(
                r => r.Status == TerrainFlowResultStatus.Queued || r.Status == TerrainFlowResultStatus.Computing, ct),
            await own.CountAsync(ct)) is { } full)
        {
            return full;
        }

        var row = new TerrainFlowResult
        {
            AreaFeatureId = request.AreaFeatureId,
            CellMeters = request.CellMeters,
            MarginMeters = margin,
            Depressions = request.Depressions ?? TerrainFlowDepressions.Keep,
            ShallowMeters = request.ShallowMeters ?? 0d,
            RequestedByUserId = ctx.UserId,
            Status = TerrainFlowResultStatus.Queued,
        };
        db.TerrainFlowResults.Add(row);
        db.ProcessingJobs.Add(new ProcessingJob
        {
            Kind = ProcessingJobKinds.TerrainFlowRun,
            Payload = JsonSerializer.Serialize(new TerrainFlowRunPayload(row.Id), JsonSerializerOptions.Web),
            RequestedBy = ctx.UserId,
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return TypedResults.Accepted(
            $"/api/v1/terrain/flow/results/{row.Id}",
            (await ToDtosAsync([row], [], ctx, user, db, workspace, tokens, ct))[0]);
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DeleteAsync(
        Guid id,
        SilexGisDbContext db,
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

        var row = await db.TerrainFlowResults.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (row is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (!MayDelete(ctx, row))
        {
            // Somebody who may read it is told they may not delete it; anybody else is told there
            // is nothing here, exactly as when there is not.
            return (await resultAccess.ReadableAsync(ctx, [row], ct)).Count > 0
                ? ApiProblems.Forbidden(ForbiddenCode)
                : ApiProblems.NotFound(NotFoundCode);
        }

        db.TerrainFlowResults.Remove(row);
        await db.SaveChangesAsync(ct);

        // After the commit: files removed for a row that then stayed would be a finished run with
        // nothing behind it.
        workspace.RemoveFlowResult(id);
        return TypedResults.NoContent();
    }

    private static async Task<Results<PhysicalFileHttpResult, ProblemHttpResult>> ContentAsync(
        Guid id,
        string product,
        string? token,
        SilexGisDbContext db,
        TerrainWorkspace workspace,
        ITerrainFlowRasterTokenService tokens,
        CancellationToken ct)
    {
        // One answer for a bad token, an unknown run, an unknown picture and one with no file:
        // nothing here says which ids exist.
        if (!tokens.Validate(token, id)
            || TerrainFlowProducts.Named(product) is not { } named
            || !await db.TerrainFlowResults.AsNoTracking()
                .AnyAsync(r => r.Id == id && r.Status == TerrainFlowResultStatus.Ready, ct))
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        var path = PicturePath(workspace, id, named);
        return File.Exists(path)
            ? TypedResults.PhysicalFile(path, "image/tiff", enableRangeProcessing: true)
            : ApiProblems.NotFound(NotFoundCode);
    }

    private static string PicturePath(TerrainWorkspace workspace, Guid id, TerrainFlowProduct product) =>
        Path.Combine(workspace.FlowResultFor(id), TerrainFlowRunHandler.PictureFileName(product));

    /// <summary>
    /// Whoever asked for a run, or a full administrator. Its author may always take their own run
    /// away, even one they can no longer read: removing it shows nobody anything.
    /// </summary>
    private static bool MayDelete(AccessContext ctx, TerrainFlowResult row) =>
        ctx.IsFullAdmin || row.RequestedByUserId == ctx.UserId;

    /// <summary>
    /// Each row as this reader sees it. Only ever given rows the reader has been found able to
    /// read, which is what makes naming the area and minting addresses safe here — or, named in
    /// <paramref name="stranded"/>, rows whose area is deleted, of which nothing of the ground is said.
    /// </summary>
    private static async Task<List<TerrainFlowResultDto>> ToDtosAsync(
        IReadOnlyList<TerrainFlowResult> rows,
        HashSet<Guid> stranded,
        AccessContext ctx,
        UserContext user,
        SilexGisDbContext db,
        TerrainWorkspace workspace,
        ITerrainFlowRasterTokenService tokens,
        CancellationToken ct)
    {
        var labels = await ProfileDirectory.ResolveLabelsAsync(db, user, rows.Select(r => r.RequestedByUserId), ct);
        var areaIds = rows.Select(r => r.AreaFeatureId).Distinct().ToList();
        var areaNames = await db.Features.AsNoTracking()
            .Where(f => areaIds.Contains(f.Id))
            .Select(f => new { f.Id, f.Name })
            .ToDictionaryAsync(f => f.Id, f => f.Name, ct);
        var activeBuildId = await db.TerrainBuilds.AsNoTracking()
            .Where(b => b.IsActive)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(ct);

        return [.. rows.Select(row =>
        {
            var areaDeleted = stranded.Contains(row.Id);
            var summary = row.Status == TerrainFlowResultStatus.Ready && !areaDeleted ? TerrainFlowSummary.Deserialize(row.Summary) : null;
            var token = summary is null ? null : Uri.EscapeDataString(tokens.CreateToken(row.Id));
            var pictures = (summary?.Products ?? [])
                .Select(p => new TerrainFlowPictureDto(
                    p.Product, p.Cells, p.Minimum, p.Maximum, p.Low, p.High,
                    File.Exists(PicturePath(workspace, row.Id, p.Product))
                        ? $"/api/v1/terrain/flow/results/{row.Id}/content/{TerrainFlowProducts.NameOf(p.Product)}?token={token}"
                        : null))
                .ToList();
            return new TerrainFlowResultDto(
                row.Id,
                row.AreaFeatureId,
                areaNames.GetValueOrDefault(row.AreaFeatureId),
                row.CellMeters,
                row.MarginMeters,
                row.Depressions,
                row.ShallowMeters,
                row.TerrainBuildId,
                row.TerrainBuildId is { } built ? built == activeBuildId : null,
                row.Status,
                row.ErrorCode,
                row.Message,
                areaDeleted ? null : row.West,
                areaDeleted ? null : row.South,
                areaDeleted ? null : row.East,
                areaDeleted ? null : row.North,
                row.Columns,
                row.Rows,
                summary?.AreaCells,
                summary?.EdgeFedCells,
                summary?.Sinks,
                summary?.SourceMeters,
                summary?.ToolVersion,
                pictures,
                row.Status == TerrainFlowResultStatus.Ready && !areaDeleted
                    && (pictures.Count == 0 || pictures.Any(p => p.Url is null)),
                row.SizeBytes,
                CavePotentialRasterWriter.NoData,
                areaDeleted,
                row.RequestedByUserId == ctx.UserId,
                labels.GetValueOrDefault(row.RequestedByUserId),
                MayDelete(ctx, row),
                row.ComputedAt,
                row.CreatedAt);
        })];
    }
}
