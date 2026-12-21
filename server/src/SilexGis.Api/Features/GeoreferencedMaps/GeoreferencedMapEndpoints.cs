// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Filters;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.GeoreferencedMaps;

public sealed record GeoreferencedMapDto(
    Guid Id,
    string Name,
    string? Description,
    MapKind MapKind,
    Guid FileId,
    RasterStatus Status,
    string? ProcessingError,
    GeoJsonGeometry? Bbox,
    int? MinZoom,
    int? MaxZoom,
    string? Attribution,
    decimal DefaultOpacity,
    /// <summary>Feature id of the linked cave, when this raster is one cave's map.</summary>
    Guid? CaveFeatureId,
    Guid OwnerUserId,
    Guid? CavingGroupId,
    Visibility Visibility,
    /// <summary>Signed COG URL once Ready — feed it to ol/source/GeoTIFF as-is.</summary>
    string? CogUrl,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    /// <summary>The uploaded portable document a map sheet is drawn from; null for a GeoTIFF upload.</summary>
    Guid? SourceFileId = null,
    /// <summary>The page of the document that is drawn, from 1.</summary>
    int? SourcePage = null,
    int? SourcePageCount = null,
    /// <summary>The page's optional-content layer names; empty when it has none, null before it is drawn.</summary>
    IReadOnlyList<string>? SourceLayers = null,
    /// <summary>The layers drawn; null for all of them.</summary>
    IReadOnlyList<string>? RenderLayers = null,
    decimal? RenderDpi = null,
    int? RenderWidth = null,
    int? RenderHeight = null,
    /// <summary>What the drawing library complained about while still drawing the page whole.</summary>
    string? RenderWarnings = null,
    /// <summary>Where the sheet is placed; null when it is not.</summary>
    MapPlacementDto? Placement = null,
    PlacementSource? PlacementSource = null,
    /// <summary>Whether the document carries a place of its own, which removing a hand placement returns to.</summary>
    bool HasEmbeddedPlacement = false,
    decimal? PlacementRmsMetres = null,
    /// <summary>A short-lived address of the drawn page's picture, for the placement editor.</summary>
    string? PreviewUrl = null);

/// <summary>A sheet's placement as the wire carries it; see the placement rules for what each part means.</summary>
public sealed record MapPlacementDto(
    int Version,
    string Transformation,
    string Crs,
    IReadOnlyList<MapControlPointDto> Gcps,
    IReadOnlyList<IReadOnlyList<double>>? Mask);

/// <summary>A point on the picture (fractions of its width and height) matched to a point on the ground.</summary>
public sealed record MapControlPointDto(double U, double V, double X, double Y, string? Label);

public sealed record GeoreferencedMapUpdateRequest(
    string Name,
    string? Description,
    MapKind MapKind,
    int? MinZoom,
    int? MaxZoom,
    string? Attribution,
    decimal DefaultOpacity,
    Guid? CaveFeatureId,
    Guid? CavingGroupId,
    Visibility Visibility);

public sealed class GeoreferencedMapUpdateRequestValidator : AbstractValidator<GeoreferencedMapUpdateRequest>
{
    public GeoreferencedMapUpdateRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(4000);
        RuleFor(x => x.Attribution).MaximumLength(300);
        RuleFor(x => x.DefaultOpacity).InclusiveBetween(0, 1);
        RuleFor(x => x.MinZoom).InclusiveBetween(0, 24).When(x => x.MinZoom is not null);
        RuleFor(x => x.MaxZoom).InclusiveBetween(0, 24).When(x => x.MaxZoom is not null);
        RuleFor(x => x.MaxZoom).GreaterThanOrEqualTo(x => x.MinZoom!.Value)
            .When(x => x.MinZoom is not null && x.MaxZoom is not null)
            .WithMessage("The largest zoom cannot be below the smallest.");
        RuleFor(x => x.MapKind).IsInEnum();
        RuleFor(x => x.Visibility).IsInEnum();

        // Club visibility says "the club this belongs to may read it", so it needs a club to
        // name; without one it would be a band that admits nobody, silently.
        RuleFor(x => x.CavingGroupId).NotNull()
            .When(x => x.Visibility == Visibility.CavingGroup)
            .WithMessage("Caving-group visibility needs a caving group.");
    }
}

public static class GeoreferencedMapEndpoints
{
    /// <summary>What the map row holds of its display name; the update rule allows the same.</summary>
    private const int MaxNameLength = 200;

    private static string Clipped(string value, int length) =>
        value.Length <= length ? value : value[..(char.IsHighSurrogate(value[length - 1]) ? length - 1 : length)];

    public static RouteGroupBuilder MapGeoreferencedMapEndpoints(this RouteGroupBuilder api)
    {
        var maps = api.MapGroup("/georeferenced-maps").WithTags("GeoreferencedMaps");

        maps.MapPost("/", UploadAsync)
            .DisableAntiforgery()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(RasterUploadLimits.MaxRequestBytes))
            .WithSummary(
                "Uploads a georeferenced raster (GeoTIFF) and queues COG normalization, or a map sheet as a "
                + "portable document (.pdf) and queues drawing it: placed at once when the document carries its "
                + "own georeferencing, otherwise left `unplaced` for a placement.");
        maps.MapGet("/", ListAsync)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary(
                "Paged catalog; visibility-filtered; protected-cave-linked maps omitted and not counted. "
                + "`filter` (a filter document as a link token) or `savedFilterId` narrows it by the "
                + "georeferenced map world's conditions, applied after visibility and counted over the "
                + "narrowed set. `ready=true` keeps only the maps that are ready to draw, and counts only those.");
        maps.MapGet("/{id:guid}", GetAsync)
            .WithSummary("Single georeferenced map with a fresh COG delivery URL.");
        maps.MapPut("/{id:guid}", UpdateAsync).WithValidation<GeoreferencedMapUpdateRequest>()
            .WithSummary("Metadata update (Write permission).");
        maps.MapDelete("/{id:guid}", DeleteAsync)
            .WithSummary("Deletes the catalog entry (stored files are kept).");
        maps.MapGeoreferencedMapSheetEndpoints();

        return api;
    }

    private static async Task<Results<Created<GeoreferencedMapDto>, UnauthorizedHttpResult, ProblemHttpResult>> UploadAsync(
        IFormFile file,
        GeoreferencedMapSources sources,
        IFileStore fileStore,
        IFileAccessTokenService tokens,
        IUserContextAccessor userAccessor,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        var ctx = await accessAccessor.GetAsync(ct);
        if (user is null || ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!CreateRules.MayCreate(ctx, AccessDomain.GeoreferencedMaps))
        {
            return ApiProblems.Forbidden(CreateRules.ForbiddenCode);
        }

        var (checkedFile, problem) = await GeoreferencedMapUploads.CheckAsync(file, ct);
        if (problem is not null)
        {
            return problem;
        }

        var content = await GeoreferencedMapUploads.StoreAsync(file, checkedFile!, fileStore, ct);

        // The display name is only a starting point the owner can edit, so a long one is cut to
        // what the column holds rather than refused. A sheet's document is a document like any
        // other — private to its uploader until they share it — and the map is how everybody else
        // sees it: as a picture placed on the map, published only to those the map is published to.
        var map = await sources.CreateAsync(
            new NewMapSource(
                content,
                Clipped(Path.GetFileNameWithoutExtension(file.FileName), MaxNameLength),
                user.UserId,
                checkedFile!.Extension == ".pdf" ? MapKind.CaveMap : MapKind.Other),
            ct);

        return TypedResults.Created($"/api/v1/georeferenced-maps/{map.Id}", map.ToDto(tokens));
    }

    private static async Task<Results<Ok<PagedResult<GeoreferencedMapDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        SilexGisDbContext db,
        IFileAccessTokenService tokens,
        FeatureProtection protection,
        SurfaceFilters surfaceFilters,
        IAccessContextAccessor accessAccessor,
        int? page,
        int? pageSize,
        Guid? caveFeatureId,
        CancellationToken ct,
        string? filter = null,
        Guid? savedFilterId = null,
        bool? ready = null)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var narrowing = await surfaceFilters.ForAsync<GeoreferencedMap>(
            ctx, GeoreferencedMapFilterWorld.Key, filter, savedFilterId, ct);
        if (narrowing.Refusal is { } refusal)
        {
            return refusal.ToProblem();
        }

        // A cave-linked raster IS the cave's location, so a map on a cave this caller may not place
        // exactly is left out before the count and the page — the total never announces how many
        // were withheld. The filter can only intersect what is left.
        var query = narrowing.Narrowing!.Apply(await GeoreferencedMapReads.ShownAsync(db, protection, ctx, ct));
        if (caveFeatureId is not null)
        {
            query = query.Where(m => m.CaveFeatureId == caveFeatureId);
        }

        // The map's layer list: only what can be drawn, narrowed inside the protected set and before
        // the count, so the map can walk the pages and get every ready map — a page filtered after it
        // was taken stopped at however many of the newest uploads fitted on it.
        if (ready == true)
        {
            query = query.Where(m => m.Status == RasterStatus.Ready);
        }

        var (p, size) = Paging.Normalize(page, pageSize);
        var result = await query.OrderByDescending(m => m.UpdatedAt).ThenByDescending(m => m.Id)
            .ToPagedAsync(p, size, m => m.ToDto(tokens), ct);
        return TypedResults.Ok(result);
    }

    private static async Task<Results<Ok<GeoreferencedMapDto>, ProblemHttpResult>> GetAsync(
        Guid id,
        HttpContext http,
        SilexGisDbContext db,
        IFileAccessTokenService tokens,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        // The raster's footprint is the linked cave's location, so there is nothing to
        // partially redact — without exact view on that cave the row does not exist.
        var ctx = await accessAccessor.GetAsync(ct);
        var map = await GeoreferencedMapReads.FindAsync(db, protection, ctx, id, tracked: false, ct);
        if (map is null || !(await access.DecideAsync(ctx, AccessAction.Read, map, ct)).Allowed)
        {
            return ApiProblems.NotFound(GeoreferencedMapReads.NotFoundCode);
        }

        // The update answers the version it produced; the read hands out the same one, so that a
        // client re-reading after somebody else's change holds the version its next write needs.
        await Concurrency.EmitETagAsync(http, db, VersionedTable.GeoreferencedMaps, map.Id, ct);
        return TypedResults.Ok(map.ToDto(tokens));
    }

    private static async Task<Results<Ok<GeoreferencedMapDto>, UnauthorizedHttpResult, ProblemHttpResult>> UpdateAsync(
        Guid id,
        GeoreferencedMapUpdateRequest request,
        HttpContext http,
        SilexGisDbContext db,
        IFileAccessTokenService tokens,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        // A map tied to a cave the caller may not place is not there for them, whatever they hold on
        // it: asked before any right, so a holder of Write is neither answered the map — its
        // footprint, its placement, a fresh address of its picture — nor allowed to clear the tie.
        var ctx = await accessAccessor.GetAsync(ct);
        var map = await GeoreferencedMapReads.FindAsync(db, protection, ctx, id, tracked: true, ct);
        if (map is null)
        {
            return ApiProblems.NotFound(GeoreferencedMapReads.NotFoundCode);
        }

        if (ctx is null || !(await access.DecideAsync(ctx, AccessAction.Write, map, ct)).Allowed)
        {
            return (await access.DecideAsync(ctx, AccessAction.Read, map, ct)).Allowed
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("georeferenced_map.not_found");
        }

        await using var hold = await Concurrency.HoldIfMatchAsync(http, db, VersionedTable.GeoreferencedMaps, map.Id, ct);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        // The hold read the row again; whether it is there for the caller, and who may change it,
        // is decided on what it holds now — a tie set meanwhile withholds it as it would have before.
        if (await GeoreferencedMapReads.WithheldAsync(protection, ctx, map, ct))
        {
            return ApiProblems.NotFound(GeoreferencedMapReads.NotFoundCode);
        }

        if (!(await access.DecideAsync(ctx, AccessAction.Write, map, ct)).Allowed)
        {
            return (await access.DecideAsync(ctx, AccessAction.Read, map, ct)).Allowed
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("georeferenced_map.not_found");
        }

        if (request.CavingGroupId is not null
            && !CavingGroupBindingRules.MayBind(ctx, AccessDomain.GeoreferencedMaps, request.CavingGroupId.Value))
        {
            return ApiProblems.Forbidden(CavingGroupBindingRules.ForbiddenCode);
        }

        // Only a *changed* link is re-validated: a full-replace PUT that leaves the stored
        // link alone must keep working even if the cave has since become unreadable to
        // this caller, otherwise the row would be permanently uneditable.
        if (request.CaveFeatureId is not null && request.CaveFeatureId != map.CaveFeatureId
            && !await CaveIsLinkableAsync(request.CaveFeatureId.Value, db, access, ctx, ct))
        {
            // A cave the caller cannot read is reported as missing: whether one exists
            // must not be disclosed through the link target.
            return ApiProblems.BadRequest("georeferenced_map.cave_not_found", "Linked cave does not exist.");
        }

        map.Name = request.Name;
        map.Description = request.Description;
        map.MapKind = request.MapKind;
        map.MinZoom = request.MinZoom;
        map.MaxZoom = request.MaxZoom;
        map.Attribution = request.Attribution;
        map.DefaultOpacity = request.DefaultOpacity;
        map.CaveFeatureId = request.CaveFeatureId;
        map.CavingGroupId = request.CavingGroupId;
        map.Visibility = request.Visibility;
        await db.SaveChangesAsync(ct);
        await hold.AnswerAsync(ct);
        return TypedResults.Ok(map.ToDto(tokens));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        // Withheld before any right is decided, as in the update.
        var ctx = await accessAccessor.GetAsync(ct);
        var map = await GeoreferencedMapReads.FindAsync(db, protection, ctx, id, tracked: true, ct);
        if (map is null)
        {
            return ApiProblems.NotFound(GeoreferencedMapReads.NotFoundCode);
        }

        if (ctx is null || !(await access.DecideAsync(ctx, AccessAction.Delete, map, ct)).Allowed)
        {
            return (await access.DecideAsync(ctx, AccessAction.Read, map, ct)).Allowed
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("georeferenced_map.not_found");
        }

        // Stored files (upload + COG) are immutable and stay; only the catalog entry goes, with
        // the rows that point at it by kind and id — files attached to it, tags on it, and its
        // place in a relation. Those have no foreign key, so nothing else removes them, and they
        // go in one transaction with the map so a failed save leaves the map whole.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PolymorphicRowCleanup.RemoveRowsPointingAtAsync(db, AttachedEntityType.GeoreferencedMap, [map.Id], ct);
        db.Remove(map);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// A raster may be tied to a cave feature the caller can actually read; unreadable and
    /// non-existent caves are indistinguishable to the caller by design.
    /// </summary>
    private static async Task<bool> CaveIsLinkableAsync(
        Guid caveFeatureId,
        SilexGisDbContext db,
        IAccessService access,
        AccessContext ctx,
        CancellationToken ct)
    {
        var cave = await db.Features.AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == caveFeatureId && f.Kind == FeatureKind.Cave, ct);
        return cave is not null && (await access.DecideAsync(ctx, AccessAction.Read, cave, ct)).Allowed;
    }

    internal static GeoreferencedMapDto ToDto(this GeoreferencedMap m, IFileAccessTokenService tokens) => new(
        m.Id,
        m.Name,
        m.Description,
        m.MapKind,
        m.FileId,
        m.Status,
        m.ProcessingError,
        m.Bbox is null ? null : GeoJsonGeometry.From(m.Bbox),
        m.MinZoom,
        m.MaxZoom,
        m.Attribution,
        m.DefaultOpacity,
        m.CaveFeatureId,
        m.OwnerUserId,
        m.CavingGroupId,
        m.Visibility,
        m.Status == RasterStatus.Ready
            // A tile reader fetches ranges of the raster itself, so nothing less than the
            // whole file serves this at all — and it keeps fetching them for as long as the map
            // is on screen, from the one address it was created with, so the address is minted
            // for a session rather than for a fetch.
            ? $"/api/v1/files/{m.FileId}/content?token={Uri.EscapeDataString(tokens.CreateToken(m.FileId, FileDelivery.Full, FileAccessLifetime.Session))}"
            : null,
        m.CreatedAt,
        m.UpdatedAt,
        m.SourceFileId,
        m.SourcePage,
        m.SourcePageCount,
        Names(m.SourceLayers),
        Names(m.RenderLayers),
        m.RenderDpi,
        m.RenderWidth,
        m.RenderHeight,
        m.RenderWarnings,
        MapPlacement.FromJson(m.Placement) is { } placement ? placement.ToDto() : null,
        m.PlacementSource,
        m.EmbeddedPlacement is not null,
        m.PlacementRmsMetres,
        m.PreviewFileId is { } preview
            // A picture this application drew of the page; the editor shows it once, soon after.
            ? $"/api/v1/files/{preview}/content?token={Uri.EscapeDataString(tokens.CreateToken(preview, FileDelivery.Full))}"
            : null);

    private static IReadOnlyList<string>? Names(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<string[]>(json);

    internal static MapPlacementDto ToDto(this MapPlacement p) => new(
        p.Version,
        p.Transformation,
        p.Crs,
        [.. p.Gcps.Select(g => new MapControlPointDto(g.U, g.V, g.X, g.Y, g.Label))],
        p.Mask);

    internal static MapPlacement ToDomain(this MapPlacementDto p) => new(
        p.Version,
        p.Transformation,
        p.Crs,
        [.. (p.Gcps ?? []).Select(g => new MapControlPoint(g.U, g.V, g.X, g.Y, g.Label))],
        p.Mask);
}
