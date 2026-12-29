// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GroundSearch;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Potential;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Import;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Terrain;
using SilexGis.Infrastructure.TerrainSearches;

namespace SilexGis.Api.Features.TerrainSearches;

/// <summary>
/// Searches of the elevation for sinkholes and possible cave entrances: asking for one, reading its
/// candidates, and deciding them.
/// </summary>
/// <remarks>
/// <para>
/// <b>Signed-in and internal.</b> Nothing here is exported, shared by link or shown without an
/// account.
/// </para>
/// <para>
/// <b>Who may do what.</b> Asking needs the right to read the terrain and an area the caller may
/// place. A search is read by whoever asked for it and by full administrators, for as long as that
/// still holds, and is answered to anybody else exactly as one that does not exist. Only whoever
/// asked decides its candidates. Accepting makes features under the ordinary rules for creating
/// them.
/// </para>
/// <para>
/// <b>Recorded features.</b> A candidate is marked as already recorded only from features the
/// reader may place exactly. Nothing says when one was left out, and accepting over one says
/// nothing either.
/// </para>
/// </remarks>
public static class TerrainSearchEndpoints
{
    public const string NotFoundCode = "terrain_search.not_found";
    public const string ForbiddenCode = "access.forbidden";
    public const string NotReadyCode = "terrain_search.not_ready";
    public const string RoutePrefix = "terrain_search";
    public const string CellTooCoarseCode = "terrain_search.cell_too_coarse";

    private const string NoElevation = "no_elevation";
    private const string TooCoarse = "too_coarse";
    private const string ResolutionUnknown = "resolution_unknown";
    private const string AreaTooLarge = "area_too_large";

    public static RouteGroupBuilder MapTerrainSearchEndpoints(this RouteGroupBuilder api)
    {
        var searches = api.MapGroup("/terrain-searches").WithTags("TerrainSearches");

        searches.MapGet("/options", OptionsAsync)
            .WithSummary("What elevation there is to search over an area, and the settings to start from.");
        searches.MapGet("/", ListAsync)
            .WithSummary("The searches the caller asked for, newest first; every one for a full administrator.");
        searches.MapGet("/{id:guid}", GetAsync)
            .WithSummary("One search with how many of its candidates stand where.");
        searches.MapPost("/", RunAsync).WithValidation<TerrainSearchRequest>()
            .WithSummary("Queues a search of an area's elevation for closed depressions or possible entrances.");
        searches.MapDelete("/{id:guid}", DeleteAsync)
            .WithSummary("Deletes a search and its undecided candidates; features made from it stay.");
        searches.MapGet("/{id:guid}/candidates", CandidatesAsync)
            .WithSummary("The candidates of a search, each with what the caller may see is recorded there already.");
        searches.MapPost("/{id:guid}/review", ReviewAsync).WithValidation<TerrainReviewRequest>()
            .WithSummary("Marks candidates rejected, unsure or new again.");
        searches.MapPost("/{id:guid}/accept", AcceptAsync).WithValidation<TerrainAcceptRequest>()
            .WithSummary("Makes a sinkhole of each depression, or an exploration point of each possible entrance.");
        searches.MapPost("/{id:guid}/undo", UndoAsync).WithValidation<TerrainUndoRequest>()
            .WithSummary("Takes back features made from candidates, and returns those to the list.");

        return api;
    }

    private static async Task<Results<Ok<TerrainSearchOptionsDto>, UnauthorizedHttpResult, ProblemHttpResult>> OptionsAsync(
        Guid areaFeatureId,
        SilexGisDbContext db,
        FeatureProtection protection,
        TerrainRasterIndex rasters,
        GroundFilling filling,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!TerrainSearchAccess.MayAsk(ctx))
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        var (outline, refusal) = await OutlineAsync(protection, ctx, areaFeatureId, ct);
        if (refusal is not null)
        {
            return refusal;
        }

        var box = outline!.EnvelopeInternal;
        var elevation = await SearchedElevation.ReadAsync(db, rasters, box.MinX, box.MinY, box.MaxX, box.MaxY, ct);
        return TypedResults.Ok(new TerrainSearchOptionsDto(
            filling.IsAvailable,
            filling.UnavailableReason,
            elevation?.ResolutionM,
            elevation?.Stated ?? false,
            elevation?.IsCoarse ?? false,
            elevation?.VerticalAccuracyM,
            TerrainSearchRules.MinCellMeters,
            TerrainSearchRules.MaxCellMeters,
            TerrainSearchRules.MaxCells,
            [Start(TerrainSearchKind.Depressions), Start(TerrainSearchKind.Entrances)]));

        TerrainSearchStartDto Start(TerrainSearchKind kind)
        {
            if (elevation is null)
            {
                return new TerrainSearchStartDto(kind, null, null, NoElevation);
            }

            if (kind == TerrainSearchKind.Entrances && !elevation.ShowsEntrances)
            {
                return new TerrainSearchStartDto(
                    kind, null, null, elevation.Stated ? TooCoarse : ResolutionUnknown);
            }

            var cell = TerrainSearchRules.SuggestedCell(
                box.MinX, box.MinY, box.MaxX, box.MaxY, elevation.ResolutionM);
            return cell is not { } size || CellTooCoarse(kind, size)
                ? new TerrainSearchStartDto(kind, null, null, AreaTooLarge)
                : new TerrainSearchStartDto(
                    kind, size, TerrainSearchRules.Defaults(kind, size, elevation.VerticalAccuracyM), null);
        }
    }

    private static async Task<Results<Ok<List<TerrainSearchDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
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

        if (!TerrainSearchAccess.MayAsk(ctx))
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        var rows = await db.TerrainSearches.AsNoTracking().ReadableBy(ctx)
            .OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id)
            .ToListAsync(ct);
        var places = new Dictionary<Guid, bool>();
        foreach (var areaId in rows.Select(r => r.AreaFeatureId).Distinct())
        {
            places[areaId] = await protection.MayScopeByAsync(ctx, areaId, ct);
        }

        // A search over an area that has been deleted is listed so that it can be deleted too; one
        // over an area that is only closed to the caller is not there.
        var deleted = await DeletedStudyAreas.AmongAsync(db, rows.Select(r => r.AreaFeatureId), ct);
        return TypedResults.Ok(await ToDtosAsync(
            [.. rows.Where(r => places[r.AreaFeatureId] || deleted.Contains(r.AreaFeatureId))], ctx, user, db, ct, deleted));
    }

    private static async Task<Results<Ok<TerrainSearchDto>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        Guid id,
        SilexGisDbContext db,
        FeatureProtection protection,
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

        var (search, refusal) = await FindAsync(id, db, protection, ctx, decide: false, ct);
        if (refusal is null)
        {
            return TypedResults.Ok((await ToDtosAsync([search!], ctx, user, db, ct))[0]);
        }

        var row = TerrainSearchAccess.MayAsk(ctx)
            ? await db.TerrainSearches.AsNoTracking().ReadableBy(ctx).FirstOrDefaultAsync(s => s.Id == id, ct)
            : null;
        var deleted = row is null ? [] : await DeletedStudyAreas.AmongAsync(db, [row.AreaFeatureId], ct);
        return deleted.Count == 0
            ? refusal
            : TypedResults.Ok((await ToDtosAsync([row!], ctx, user, db, ct, deleted))[0]);
    }

    private static async Task<Results<Accepted<TerrainSearchDto>, UnauthorizedHttpResult, ProblemHttpResult>> RunAsync(
        TerrainSearchRequest request,
        SilexGisDbContext db,
        FeatureProtection protection,
        TerrainRasterIndex rasters,
        GroundFilling filling,
        IOptions<SpatialOptions> spatial,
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

        if (!TerrainSearchAccess.MayAsk(ctx))
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        if (!filling.IsAvailable)
        {
            return ApiProblems.ServiceUnavailable(
                TerrainSearchFailures.AnalysisUnavailable,
                "The ground is searched with WhiteboxTools, which this installation does not run.");
        }

        var (outline, refusal) = await OutlineAsync(protection, ctx, request.AreaFeatureId, ct);
        if (refusal is not null)
        {
            return refusal;
        }

        var box = outline!.EnvelopeInternal;
        if (TerrainSearchRules.GridProblem(box.MinX, box.MinY, box.MaxX, box.MaxY, request.CellMeters) is { } problem)
        {
            return ApiProblems.BadRequest(
                $"{RoutePrefix}.{problem}",
                problem == EvidenceGridRules.TooManyCellsCode
                    ? FormattableString.Invariant(
                        $"That area at that cell size is more than {TerrainSearchRules.MaxCells} cells; choose a larger cell or a smaller area.")
                    : "That area cannot be covered by a grid at that cell size.");
        }

        if (CellTooCoarse(request.Kind, request.CellMeters))
        {
            return ApiProblems.BadRequest(
                CellTooCoarseCode,
                FormattableString.Invariant(
                    $"An entrance does not show in cells larger than {TerrainSearchRules.EntranceResolutionMeters} metres."));
        }

        var elevation = await SearchedElevation.ReadAsync(db, rasters, box.MinX, box.MinY, box.MaxX, box.MaxY, ct);
        if (elevation is null)
        {
            return ApiProblems.Conflict(TerrainSearchFailures.NoElevation, "There is no elevation over that area.");
        }

        if (request.Kind == TerrainSearchKind.Entrances && !elevation.ShowsEntrances)
        {
            return ApiProblems.Conflict(
                TerrainSearchFailures.TooCoarse,
                elevation.Stated
                    ? FormattableString.Invariant(
                        $"The elevation there was measured every {elevation.ResolutionM:0.#} metres; an entrance shows only at {TerrainSearchRules.EntranceResolutionMeters} metres or finer.")
                    : "The elevation in use does not say how finely it was measured. Write that on the terrain page first.");
        }

        // Counted and added in one turn, so that two requests at once cannot both find room for one.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await TerrainRunLimitSql.TakeTurnAsync(db, TerrainRunKind.GroundSearch, ctx.UserId, ct);
        var own = db.TerrainSearches.Where(s => s.RequestedByUserId == ctx.UserId);
        if (TerrainRunGate.Refusal(
            RoutePrefix,
            await own.CountAsync(
                s => s.Status == TerrainSearchStatus.Queued || s.Status == TerrainSearchStatus.Computing, ct),
            await own.CountAsync(ct)) is { } full)
        {
            return full;
        }

        var search = new TerrainSearch
        {
            Kind = request.Kind,
            AreaFeatureId = request.AreaFeatureId,
            CellMeters = request.CellMeters,
            Parameters = TerrainSearchParameters.Serialize(request.Parameters),
            RequestedByUserId = ctx.UserId,
            Status = TerrainSearchStatus.Queued,
        };
        db.TerrainSearches.Add(search);
        db.ProcessingJobs.Add(new ProcessingJob
        {
            Kind = ProcessingJobKinds.TerrainSearch,
            Payload = JsonSerializer.Serialize(
                new TerrainSearchPayload(search.Id, spatial.Value.WorkingSrid), JsonSerializerOptions.Web),
            RequestedBy = ctx.UserId,
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return TypedResults.Accepted(
            $"/api/v1/terrain-searches/{search.Id}", (await ToDtosAsync([search], ctx, user, db, ct))[0]);
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DeleteAsync(
        Guid id, SilexGisDbContext db, IAccessContextAccessor accessAccessor, CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        // Whoever asked may always take their own search away, even one over an area they can no
        // longer use: deleting it shows nobody anything.
        var search = await db.TerrainSearches.ReadableBy(ctx).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (search is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        db.TerrainSearches.Remove(search);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<TerrainCandidateListDto>, UnauthorizedHttpResult, ProblemHttpResult>> CandidatesAsync(
        Guid id,
        SilexGisDbContext db,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var (search, refusal) = await FindAsync(id, db, protection, ctx, decide: false, ct);
        if (refusal is not null)
        {
            return refusal;
        }

        var rows = await db.TerrainCandidates.AsNoTracking()
            .Where(c => c.TerrainSearchId == search!.Id)
            .OrderBy(c => c.Number)
            .ToListAsync(ct);
        var recorded = await RecordedNearby.FindAsync(db, ctx, rows, ct);
        var readable = await ReadableFeaturesAsync(db, ctx, rows, ct);
        return TypedResults.Ok(new TerrainCandidateListDto(
            [.. rows.Select(c => ToDto(c, readable, recorded?.GetValueOrDefault(c.Id)))],
            recorded is not null,
            RecordedNearby.WithinMeters));
    }

    private static async Task<Results<Ok<TerrainDecisionResultDto>, UnauthorizedHttpResult, ProblemHttpResult>> ReviewAsync(
        Guid id,
        TerrainReviewRequest request,
        SilexGisDbContext db,
        FeatureProtection protection,
        TerrainCandidateDecisions decisions,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        CancellationToken ct) =>
        await DecideAsync(
            id,
            request.CandidateIds,
            db,
            protection,
            accessAccessor,
            userAccessor,
            (search, ctx) => decisions.ReviewAsync(search, request.CandidateIds, request.State, ctx.UserId, ct),
            ct);

    private static async Task<Results<Ok<TerrainDecisionResultDto>, UnauthorizedHttpResult, ProblemHttpResult>> AcceptAsync(
        Guid id,
        TerrainAcceptRequest request,
        SilexGisDbContext db,
        FeatureProtection protection,
        TerrainCandidateDecisions decisions,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        CancellationToken ct) =>
        await DecideAsync(
            id,
            request.CandidateIds,
            db,
            protection,
            accessAccessor,
            userAccessor,
            (search, ctx) => decisions.AcceptAsync(
                search,
                request.CandidateIds,
                new TerrainAcceptOptions(request.Visibility, request.CavingGroupId, request.LocationProtected),
                ctx,
                ct),
            ct);

    private static async Task<Results<Ok<TerrainDecisionResultDto>, UnauthorizedHttpResult, ProblemHttpResult>> UndoAsync(
        Guid id,
        TerrainUndoRequest request,
        SilexGisDbContext db,
        FeatureProtection protection,
        TerrainCandidateDecisions decisions,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        CancellationToken ct) =>
        await DecideAsync(
            id,
            request.CandidateIds,
            db,
            protection,
            accessAccessor,
            userAccessor,
            (search, ctx) => decisions.UndoAsync(search, request.CandidateIds, ctx.UserId, ct),
            ct);

    /// <summary>What every decision shares: who may make it, how a refusal is answered, and what is read back.</summary>
    private static async Task<Results<Ok<TerrainDecisionResultDto>, UnauthorizedHttpResult, ProblemHttpResult>> DecideAsync(
        Guid id,
        IReadOnlyList<Guid>? candidateIds,
        SilexGisDbContext db,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        Func<TerrainSearch, AccessContext, Task<int>> decide,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        var (search, refusal) = await FindAsync(id, db, protection, ctx, decide: true, ct);
        if (refusal is not null)
        {
            return refusal;
        }

        int changed;
        try
        {
            changed = await decide(search!, ctx);
        }
        catch (TerrainDecisionException e)
        {
            return e.Forbidden ? ApiProblems.Forbidden(e.Code, e.Message) : ApiProblems.Conflict(e.Code, e.Message);
        }
        catch (FeatureWriteException e)
        {
            return ApiProblems.BadRequest(e.Code, string.Join(" ", e.Errors));
        }
        catch (ImportCommitException e) when (e.Code == ImportCommitService.AlreadyRevertedCode)
        {
            return ApiProblems.Conflict(TerrainCandidateDecisions.ChangedCode, e.Message);
        }

        var after = await db.TerrainSearches.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (after is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        var rows = await db.TerrainCandidates.AsNoTracking()
            .Where(c => c.TerrainSearchId == id && (candidateIds == null || candidateIds.Contains(c.Id)))
            .OrderBy(c => c.Number)
            .ToListAsync(ct);
        var readable = await ReadableFeaturesAsync(db, ctx, rows, ct);
        return TypedResults.Ok(new TerrainDecisionResultDto(
            changed,
            [.. rows.Select(c => new TerrainCandidateDecisionDto(c.Id, c.State, c.DecidedAt, Shown(c, readable)))],
            (await ToDtosAsync([after], ctx, user, db, ct))[0]));
    }

    /// <summary>The search, or the refusal to give: the same one for a search that is not there and for one the caller may not read.</summary>
    private static async Task<(TerrainSearch? Search, ProblemHttpResult? Refusal)> FindAsync(
        Guid id, SilexGisDbContext db, FeatureProtection protection, AccessContext ctx, bool decide, CancellationToken ct)
    {
        if (!TerrainSearchAccess.MayAsk(ctx))
        {
            return (null, ApiProblems.Forbidden(ForbiddenCode));
        }

        var search = await db.TerrainSearches.AsNoTracking().ReadableBy(ctx).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (search is null || !await protection.MayScopeByAsync(ctx, search.AreaFeatureId, ct))
        {
            return (null, ApiProblems.NotFound(NotFoundCode));
        }

        if (decide && search.RequestedByUserId != ctx.UserId)
        {
            return (null, ApiProblems.Forbidden(ForbiddenCode, "Only whoever asked for a search decides its candidates."));
        }

        return decide && search.Status != TerrainSearchStatus.Ready
            ? (null, ApiProblems.Conflict(NotReadyCode, "The search has not finished."))
            : (search, null);
    }

    private static Task<(Geometry? Outline, ProblemHttpResult? Refusal)> OutlineAsync(
        FeatureProtection protection, AccessContext ctx, Guid areaId, CancellationToken ct) =>
        StudyAreaGate.OutlineAsync(protection, ctx, areaId, RoutePrefix, "search", ct);

    private static bool CellTooCoarse(TerrainSearchKind kind, double cellMeters) =>
        kind == TerrainSearchKind.Entrances && cellMeters > TerrainSearchRules.EntranceResolutionMeters;

    /// <summary>Of the features made from these candidates, those that are still there and the reader may read.</summary>
    private static async Task<HashSet<Guid>> ReadableFeaturesAsync(
        SilexGisDbContext db, AccessContext ctx, IReadOnlyList<TerrainCandidate> rows, CancellationToken ct)
    {
        var ids = rows.Where(c => c.FeatureId is not null).Select(c => c.FeatureId!.Value).ToList();
        return ids.Count == 0
            ? []
            : await db.Features.AsNoTracking()
                .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
                .Where(f => ids.Contains(f.Id))
                .Select(f => f.Id)
                .ToHashSetAsync(ct);
    }

    private static Guid? Shown(TerrainCandidate candidate, HashSet<Guid> readable) =>
        candidate.FeatureId is { } id && readable.Contains(id) ? id : null;

    private static TerrainCandidateDto ToDto(
        TerrainCandidate c, HashSet<Guid> readable, IReadOnlyList<RecordedFeature>? recorded) => new(
        c.Id,
        c.Number,
        c.ParentId,
        c.Kind,
        GeoJsonGeometry.From(Rounded(c.Outline)),
        Degrees(c.LowestPoint.X),
        Degrees(c.LowestPoint.Y),
        c.DepthM,
        c.RimElevationM,
        c.FloorElevationM,
        c.AreaM2,
        c.PerimeterM,
        c.Roundness,
        c.LongAxisM,
        c.ShortAxisM,
        c.LongAxisAzimuthDegrees,
        c.VolumeM3,
        c.SteepnessDegrees,
        c.TouchesEdge,
        c.DrainedM2,
        c.DepthScore,
        c.SteepnessScore,
        c.DrainageScore,
        c.Score,
        c.State,
        c.DecidedAt,
        Shown(c, readable),
        [.. (recorded ?? []).Select(r => new TerrainRecordedDto(r.Id, r.Name, r.IsEntrance))]);

    // A centimetre on the ground. A list holds up to two thousand outlines, and the digits beyond
    // this one are half of what would be sent.
    private static double Degrees(double value) => Math.Round(value, 7);

    private static Polygon Rounded(Polygon outline) => outline.Factory.CreatePolygon(
        [.. outline.ExteriorRing.Coordinates.Select(c => new Coordinate(Degrees(c.X), Degrees(c.Y)))]);

    /// <summary>
    /// Each search as this reader sees it; only ever given ones the reader has been found able to
    /// read, or their own over an area in <paramref name="deletedAreas"/>.
    /// </summary>
    private static async Task<List<TerrainSearchDto>> ToDtosAsync(
        IReadOnlyList<TerrainSearch> rows,
        AccessContext ctx,
        UserContext user,
        SilexGisDbContext db,
        CancellationToken ct,
        HashSet<Guid>? deletedAreas = null)
    {
        var labels = await ProfileDirectory.ResolveLabelsAsync(db, user, rows.Select(r => r.RequestedByUserId), ct);
        var areaIds = rows.Select(r => r.AreaFeatureId).Distinct().ToList();
        var areaNames = await db.Features.AsNoTracking()
            .Where(f => areaIds.Contains(f.Id))
            .Select(f => new { f.Id, f.Name })
            .ToDictionaryAsync(f => f.Id, f => f.Name, ct);
        var ids = rows.Select(r => r.Id).ToList();
        var counts = (await db.TerrainCandidates.AsNoTracking()
                .Where(c => ids.Contains(c.TerrainSearchId))
                .GroupBy(c => new { c.TerrainSearchId, c.State })
                .Select(g => new { g.Key.TerrainSearchId, g.Key.State, Count = g.Count() })
                .ToListAsync(ct))
            .ToDictionary(g => (g.TerrainSearchId, g.State), g => g.Count);

        return
        [
            .. rows.Select(r => new TerrainSearchDto(
                r.Id,
                r.Kind,
                r.AreaFeatureId,
                areaNames.GetValueOrDefault(r.AreaFeatureId),
                r.CellMeters,
                TerrainSearchParameters.Deserialize(r.Parameters),
                r.Status,
                r.ErrorCode,
                r.Message,
                r.TerrainBuildId,
                r.ResolutionM,
                r.ResolutionStated,
                r.ResolutionM > TerrainSearchRules.CoarseAboveMeters,
                r.ToolVersion,
                r.FoundCount,
                new TerrainSearchCountsDto(
                    Count(r.Id, TerrainCandidateState.New),
                    Count(r.Id, TerrainCandidateState.Accepted),
                    Count(r.Id, TerrainCandidateState.Rejected),
                    Count(r.Id, TerrainCandidateState.Unsure)),
                r.ImportBatchId is not null,
                deletedAreas?.Contains(r.AreaFeatureId) ?? false,
                r.RequestedByUserId == ctx.UserId,
                labels.GetValueOrDefault(r.RequestedByUserId),
                r.ComputedAt,
                r.CreatedAt)),
        ];

        int Count(Guid id, TerrainCandidateState state) => counts.GetValueOrDefault((id, state));
    }
}
