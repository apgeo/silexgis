// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Filters;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Import;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Trips;

namespace SilexGis.Api.Features.Map;

/// <summary>
/// A GeoJSON FeatureCollection plus the three things the centerline overlay needs to explain
/// itself: how many centerlines the request's limits kept back, whether what it did return is
/// full detail or the splay-free skeleton, and — for a caller that asked for altitudes — how
/// many of the served centerlines could not carry any. All are GeoJSON foreign members, so a
/// plain GeoJSON reader still parses the collection.
/// </summary>
public sealed record CenterlineFeatureCollection(
    string Type,
    IReadOnlyList<GeoFeature> Features,
    int WithheldCount,
    bool Detail,
    int FlatCount);

/// <summary>
/// A GeoJSON FeatureCollection of trip geometries, plus the two things a reader cannot work out
/// from the features alone: whether the request stopped at its cap, and how many trips in the
/// date window have no position at all. Both are GeoJSON foreign members, so a plain GeoJSON
/// reader still parses the collection.
/// </summary>
/// <param name="Truncated">
/// The request reached the per-request row cap and there are trips it did not answer with.
/// Counted in <em>trips</em> and never in features, because one trip states up to two shapes of
/// its own: a client comparing a feature count against the published cap would call a complete
/// answer truncated as soon as a single trip stated both of them.
/// </param>
/// <param name="UnlocatedCount">
/// Trips in the window that state no position of their own and name no cave this caller may both
/// read and place — so they are on no map at any viewport. Reported rather than dropped: a map
/// that silently omits them tells a reader the window holds fewer trips than it does, and the
/// honest answer to "where was this one" is that nobody recorded it. A window figure and not a
/// viewport one, because a trip with no position is in no viewport by definition.
/// </param>
public sealed record TripLogFeatureCollection(
    string Type,
    IReadOnlyList<GeoFeature> Features,
    bool Truncated,
    int UnlocatedCount);

/// <summary>
/// A GeoJSON FeatureCollection of geotagged photos, plus whether the answer was cut short before
/// the window had been read through — a GeoJSON foreign member, so a plain reader still parses it.
/// </summary>
/// <param name="CutShort">
/// Reading stopped at its ceiling (<see cref="MapEndpoints.MaxPhotoBatches"/> batches of the cap)
/// with photos in the window still unread, so the answer may hold fewer than the window does and
/// fewer than the cap. Zooming in is the remedy.
/// </param>
public sealed record PhotoFeatureCollection(string Type, IReadOnlyList<GeoFeature> Features, bool CutShort);

/// <summary>
/// The elevation model the 3D scene should draw its ground from, when this installation has one.
/// Absent — not an empty object — when it does not, which is the shipped state.
/// </summary>
/// <param name="Url">Where the tile pyramid is served from; <c>layer.json</c> sits directly under it.</param>
/// <param name="Attribution">Credit line the elevation data's licence requires, if any.</param>
/// <param name="SurveyHeightOffsetM">
/// Metres to add to a surveyed altitude before drawing it against this source's ground. Resolved
/// from the source's declared vertical datum on the server, so the client is handed an answer
/// rather than a datum it could apply backwards, and so swapping the source cannot leave a stale
/// correction behind. Zero for a source whose heights are already the kind a survey carries.
/// </param>
/// <param name="Origin">
/// Where this answer came from: a pyramid named in the installation's configuration, or a build
/// made inside the application. Published because the two are chosen between by a fixed
/// precedence that nothing on screen otherwise reveals — an administrator who chooses a build
/// while a configured address exists sees the scene draw the configured ground and has no way to
/// tell why.
/// </param>
/// <param name="BuildId">The build this source is, when <paramref name="Origin"/> says it is one.</param>
public sealed record TerrainSourceDto(
    string Url,
    string? Attribution,
    double SurveyHeightOffsetM,
    TerrainSourceOrigin Origin,
    Guid? BuildId);

/// <summary>Which of the two places an installation can name an elevation model a source came from.</summary>
public enum TerrainSourceOrigin
{
    /// <summary>A pyramid named in this installation's configuration.</summary>
    Configured = 0,

    /// <summary>A build made inside the application and checked whole.</summary>
    Build = 1,
}

/// <summary>
/// One elevation build the 3D scene may draw instead of the one it starts with. Everything a
/// viewer needs in order to choose it and to draw it: where it is, how fine it is, and the three
/// things that have to travel together when the ground changes under the caves.
/// </summary>
/// <remarks>
/// Published to anyone who may see the scene, not only to the terrain right's holders, on the
/// owner's ruling that a build's extent is a rectangle somebody drew on a world map and discloses
/// nothing about any cave — the drawn build's tiles are already served to every viewer. This is
/// the list behind a switch in the scene; the one build that is drawn without asking stays
/// <see cref="MapConfigDto.Terrain"/>.
/// </remarks>
/// <param name="Extent">The ground the build covers, as drawn (WGS84).</param>
/// <param name="RequestedMaxDepth">
/// The tile depth it was built to, which is the only honest proxy for "finer" the record has: two
/// builds of the same depth over the same ground are the same resolution whatever their size.
/// </param>
/// <param name="IsDrawn">Whether this is the build the scene draws when nobody chooses.</param>
public sealed record TerrainBuildChoiceDto(
    Guid Id,
    GeoJsonGeometry Extent,
    int RequestedMaxDepth,
    string Url,
    string? Attribution,
    double SurveyHeightOffsetM,
    bool IsDrawn,
    DateTimeOffset? FinishedAt);

/// <summary>Map rendering limits published to the client.</summary>
/// <param name="MaxPoints">
/// The most features any one map layer request answers with. Published rather than kept to the
/// server because a layer that stopped at a limit and a layer that ended looks identical on
/// screen, and the client is the only place that can say which happened.
/// </param>
/// <param name="TerrainFallback">
/// The elevation model to try when <paramref name="Terrain"/> cannot be drawn, or nothing when
/// there is no second one. Only ever set when the first came from configuration and a checked
/// build exists at a different address; see the resolver for why a second answer is needed at all.
/// </param>
/// <param name="TerrainBuilds">
/// Every build whose tiles were checked whole and can be drawn, newest first, for a viewer to
/// switch the scene's ground to. Empty when the installation has made none. The drawn one is in
/// the list too, marked, so a switch can be switched back.
/// </param>
/// <param name="MeshesInViewMinZoom">
/// The zoom from which a scene may ask for the wall meshes of every cave in its view.
/// </param>
/// <param name="MeshesInViewMaxCaves">
/// The most caves one such request answers with when it names no count of its own.
/// </param>
/// <param name="MeshesInViewMaxBytes">
/// How many bytes of wall mesh a scene may hold at once for the caves in its view. Published with
/// the other two because the scene is what spends it — only it knows what it already holds — and
/// a limit compiled into a client is a limit one installation cannot change.
/// </param>
/// <param name="MeshesInViewMaxCavesLimit">
/// The most caves a person may raise their own count to. Published so that a settings page can
/// refuse a larger number where it is typed, rather than accept it and have the server quietly
/// answer with fewer.
/// </param>
/// <param name="MeshesInViewMaxBytesLimit">
/// The most bytes a person may raise their own budget to. The scene spends the budget, so the
/// server cannot hold a request to this ceiling the way it holds one to the cave ceiling; a
/// client that honours the published default honours this beside it.
/// </param>
/// <param name="MeshAskAboveBytes">
/// The size above which the scene asks before downloading the walls of a selected cave; 0 asks
/// before every one. A default: a person may set their own for their browser.
/// </param>
/// <param name="ScansInViewMinZoom">
/// The zoom from which a scene may ask for the placed point clouds of every cave in its view.
/// </param>
/// <param name="ScansInViewMaxCaves">
/// The most caves one such request answers with when it names no count of its own.
/// </param>
/// <param name="ScansInViewMaxBytes">
/// How many bytes of point-cloud tiles a scene may hold at once for the caves in its view,
/// counted in the archive sizes the listing states. Spent by the scene, like the meshes' budget.
/// </param>
/// <param name="ScansInViewMaxCavesLimit">The most caves a person may raise their own scan count to.</param>
/// <param name="ScansInViewMaxBytesLimit">The most bytes a person may raise their own tile budget to.</param>
/// <param name="DensityFixedBands">
/// The upper bounds, in caves per square kilometre and ascending, of the fixed bands the
/// cave-density layer colours by when a reader chooses fixed rather than relative bands; the band
/// above the last bound is open-ended.
/// </param>
/// <param name="EntranceSymbol">
/// The marker an entrance is drawn with at its surveyed position: a bundled symbol file or a drawn
/// shape, as an administrator chose it (see the administration settings' map symbols).
/// </param>
/// <param name="ApproximateEntranceSymbol">The marker of an entrance shown only approximately.</param>
public sealed record MapConfigDto(
    int CenterlineDetailZoom,
    int CenterlineMaxPaths,
    int CenterlineMaxPathsLimit,
    int CenterlineGateZoom,
    int ClusterMaxZoom,
    int MaxPoints,
    TerrainSourceDto? Terrain,
    TerrainSourceDto? TerrainFallback,
    IReadOnlyList<TerrainBuildChoiceDto> TerrainBuilds,
    int MeshesInViewMinZoom,
    int MeshesInViewMaxCaves,
    long MeshesInViewMaxBytes,
    int MeshesInViewMaxCavesLimit,
    long MeshesInViewMaxBytesLimit,
    long MeshAskAboveBytes,
    int ScansInViewMinZoom,
    int ScansInViewMaxCaves,
    long ScansInViewMaxBytes,
    int ScansInViewMaxCavesLimit,
    long ScansInViewMaxBytesLimit,
    int SelectionMax,
    IReadOnlyList<double> DensityFixedBands,
    string EntranceSymbol,
    string ApproximateEntranceSymbol);

/// <summary>One entrance the point branch of the entrance layer considers, before it is shaped.</summary>
public sealed record EntrancePointRow(
    Guid Id, string? Name, Geometry Geom, bool IsProtectedEffective, Guid CaveId, bool IsMain);

/// <summary>One row the cross-kind feature layer considers, before it is shaped.</summary>
public sealed record FeatureLayerRow(
    Guid Id, FeatureKind Kind, string? Name, Geometry? Geom, long? FeatureTypeId, bool IsProtectedEffective);

/// <summary>
/// GeoJSON layer endpoints for the map workspace. Always visibility-filtered; protected
/// feature locations obfuscated server-side (points snapped to the protection grid,
/// extended geometry withheld). Below the cluster zoom threshold the entrance layer
/// aggregates into cluster features.
/// </summary>
public static class MapEndpoints
{
    /// <summary>
    /// How many batches of the point cap the photo map reads at most before it answers with what it
    /// has, cut short.
    /// </summary>
    /// <remarks>
    /// The cap counts photos a caller is shown, never photos looked at, so a window crowded with
    /// photos the caller may not be told about is read past them — and without a ceiling, read to
    /// its end, a batch of queries at a time, for one request. The ceiling bounds that cost. It is
    /// said in the answer when it is reached, because an answer that stopped early and an answer
    /// that is the whole window look the same on a map; what is left out is the photos furthest
    /// along the reading order, which says nothing about any one withheld photo's position that
    /// the window's own crowding does not.
    /// </remarks>
    public const int MaxPhotoBatches = 10;

    // The safety cap for individual point features per request now lives in MapOptions, so that
    // an installation importing a survey of tens of thousands of waypoints can raise it without a
    // rebuild. Every query that applies it orders by id first: without an order the database is
    // free to return any rows it likes once the cap bites, and it need not pick the same ones
    // twice — so a dense viewport would show a different arbitrary subset on each pan back to it,
    // and features would appear to flicker in and out of a map that had not changed.

    public static RouteGroupBuilder MapMapDataEndpoints(this RouteGroupBuilder api)
    {
        // The two layers every map draws declare the refusals their handlers send: a window that
        // is malformed, the wrong way round or off the globe (and, for features, an unknown kind
        // or category), or a filter that cannot be read, is a 400; a saved filter the caller
        // cannot read is a 404. The 401 is declared for the whole API at once.
        api.MapGet("/map/cave-entrances", CaveEntrancesAsync)
            .WithTags("Map")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Cave entrances as GeoJSON for the given bbox; clustered at low zoom. A filter (`filter` token or `savedFilterId`) keeps the entrances it selects and the entrances of the caves it selects.");
        api.MapGet("/map/features", FeaturesAsync)
            .WithTags("Map")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Features as GeoJSON for the given bbox, filtered by kinds/type/category and a filter (`filter` token or `savedFilterId`); protected points snapped, other protected geometry omitted.");
        api.MapGet("/map/geofiles/{id:guid}/features", GeofileFeaturesAsync)
            .WithTags("Map")
            .WithSummary("Imported geofile rows as GeoJSON for the given bbox.");
        api.MapGet("/map/trip-logs", TripLogsAsync)
            .WithTags("Map")
            .WithSummary("Trip-log geometries as GeoJSON for the given bbox, date range and list filters; a trip with no shape of its own is placed at a cave it names when the caller may both read and place it, and counted as unlocated otherwise.");
        api.MapGet("/map/expeditions", ExpeditionsAsync)
            .WithTags("Map")
            .WithSummary("Camps' own working areas as GeoJSON for the given bbox and date range — the shape drawn on each camp's plan, and nothing a camp's trips or caves would add.");
        api.MapGet("/map/cave-centerlines", CaveCenterlinesAsync)
            .WithTags("Map")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Cave centerlines as GeoJSON for the given bbox and zoom; splay-free below the detail zoom, protected caves' lines omitted. z=true opts in to altitudes, which the flat display skeleton cannot carry. A filter (`filter` token or `savedFilterId`) keeps the centerlines of the caves it keeps on the entrance layer.");
        api.MapGet("/map/config", MapConfigAsync)
            .WithTags("Map")
            .WithSummary("Client-relevant map rendering limits for this installation.");
        api.MapGet("/map/photos", PhotosAsync)
            .WithTags("Map")
            .WithSummary("Geotagged photos as GeoJSON points for the given bbox; photos touching protected features withheld.");
        api.MapSharedViewDataEndpoints();
        return api;
    }

    /// <summary>
    /// The rendering limits the client needs in order to ask for the right thing: which zoom
    /// switches the centerline overlay to full detail, and how much it may request. Serving them
    /// rather than hard-coding them keeps a client build from disagreeing with its server.
    ///
    /// <para>
    /// The elevation model rides along here for the same reason and one more: the client is built
    /// once and deployed everywhere, so it cannot carry a terrain URL, and this is already the
    /// request the 3D view makes before it draws anything. Which model that is can change while
    /// people are looking at the scene — somebody chooses a different build — so it is resolved
    /// per request rather than settled once at startup.
    /// </para>
    /// </summary>
    private static async Task<Results<Ok<MapConfigDto>, UnauthorizedHttpResult>> MapConfigAsync(
        IUserContextAccessor userAccessor,
        IOptions<MapOptions> mapOptions,
        IOptions<TerrainOptions> terrainOptions,
        SilexGisDbContext db,
        IAppSettingsService settings,
        CancellationToken ct)
    {
        if (await userAccessor.GetAsync(ct) is null)
        {
            return TypedResults.Unauthorized();
        }

        var options = mapOptions.Value;
        var symbols = await settings.GetMapSymbolsAsync(ct);
        var sources = await TerrainSourceResolver.ResolveAsync(terrainOptions.Value, db, ct);
        return TypedResults.Ok(new MapConfigDto(
            options.CenterlineDetailZoom,
            options.CenterlineMaxPaths,
            options.CenterlineMaxPathsLimit,
            options.CenterlineGateZoom,
            options.ClusterMaxZoom,
            options.MaxPoints,
            sources.Primary,
            sources.Fallback,
            sources.Drawable,
            options.MeshesInViewMinZoom,
            // The two defaults as they are in force, which is each held to its ceiling: a client
            // told a default above the ceiling would show one number and be served another.
            options.MeshesInViewCaves(),
            options.MeshesInViewBytes(),
            options.MeshesInViewMaxCavesLimit,
            options.MeshesInViewMaxBytesLimit,
            Math.Max(0, options.MeshAskAboveBytes),
            options.ScansInViewMinZoom,
            options.ScansInViewCaves(),
            options.ScansInViewBytes(),
            options.ScansInViewMaxCavesLimit,
            options.ScansInViewMaxBytesLimit,
            options.SelectionMax,
            options.DensityFixedBandBounds(),
            symbols.EntranceSymbol,
            symbols.ApproximateEntranceSymbol));
    }

    /// <summary>
    /// Geotagged image files as points. Two separate conditions, and a photo needs both: it
    /// shows only where the caller can read at least one entity it is attached to, and only
    /// where the caller may place everything that photo hangs on. The second is the shared
    /// rule about a capture point rather than this endpoint's own — the same question decides
    /// whether the stored bytes, which carry that point too, may be handed over. The point
    /// itself is the location, so snapping it is not enough; it is shown or it is not.
    /// </summary>
    private static async Task<Results<Ok<PhotoFeatureCollection>, UnauthorizedHttpResult, ProblemHttpResult>> PhotosAsync(
        string bbox,
        SilexGisDbContext db,
        IFileAccessTokenService tokens,
        IAccessContextAccessor accessAccessor,
        PhotoPositionDisclosure photos,
        FeatureProtection protection,
        IOptions<MapOptions> mapOptions,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!Bbox.TryParse(bbox, out var box))
        {
            return ApiProblems.BadRequest("map.invalid_bbox", "bbox must be 'west,south,east,north'.");
        }

        var polygon = box.ToPolygon();

        // The document each photo belongs to comes along, because a rule written against a
        // document decides this surface too — it publishes an id, a rendering and a delivery
        // token, which is the whole of what such a rule is written to hold back.
        var inWindow = from file in db.StoredFiles.AsNoTracking()
                       join version in db.DocumentVersions.AsNoTracking()
                           on file.DocumentVersionId equals version.Id
                       join document in db.Documents.AsNoTracking()
                           on version.DocumentId equals document.Id
                       where file.Geom != null && file.Kind == FileKind.Image
                           && file.Geom!.Intersects(polygon)
                       orderby file.Id
                       select new PhotoCandidate(
                           file.Id,
                           file.Geom!,
                           file.OriginalName,
                           file.DirectionDegrees,
                           file.DirectionIsMagnetic,
                           file.PositionSource,
                           file.Kind,
                           file.MimeType,
                           document);

        // The cap counts photos this caller is shown, never photos looked at. Cut before the
        // rules below, a window holding more than the cap let a photo the caller may not be told
        // about take a slot, and the photo it pushed out came back the moment an edge moved past
        // the hidden one's capture point — which located it. So the candidates are read in id
        // order a cap's worth at a time, each batch is decided in full, and reading stops once
        // the cap is filled by shown photos: the answer is the first photos in id order this
        // caller may see, whatever else the window holds — up to the batch ceiling, past which
        // the answer says it was cut short.
        var cap = mapOptions.Value.MaxPoints;
        var features = new List<GeoFeature>();
        var cutShort = false;
        for (var batch = 0; ; batch++)
        {
            if (batch == MaxPhotoBatches)
            {
                cutShort = await inWindow.Skip(batch * cap).AnyAsync(ct);
                break;
            }

            var candidates = await inWindow.Skip(batch * cap).Take(cap).ToListAsync(ct);
            features.AddRange(await ShownPhotosAsync(db, tokens, ctx, photos, protection, candidates, ct));
            if (features.Count >= cap || candidates.Count < cap)
            {
                break;
            }
        }

        if (features.Count > cap)
        {
            features.RemoveRange(cap, features.Count - cap);
        }

        return TypedResults.Ok(new PhotoFeatureCollection("FeatureCollection", features, cutShort));
    }

    /// <summary>One geotagged image in a photo window, with the document it belongs to.</summary>
    private sealed record PhotoCandidate(
        Guid Id,
        Geometry Geom,
        string OriginalName,
        double? DirectionDegrees,
        bool DirectionIsMagnetic,
        PhotoPositionSource PositionSource,
        FileKind Kind,
        string MimeType,
        Document Document);

    /// <summary>
    /// Of a batch of photo candidates, in their order, the ones this caller is shown, shaped as
    /// map points. Two separate conditions, and a photo needs both: it hangs on something the
    /// caller can read, and everything it hangs on is something the caller may place.
    /// </summary>
    private static async Task<List<GeoFeature>> ShownPhotosAsync(
        SilexGisDbContext db,
        IFileAccessTokenService tokens,
        AccessContext ctx,
        PhotoPositionDisclosure photos,
        FeatureProtection protection,
        List<PhotoCandidate> candidates,
        CancellationToken ct)
    {
        var features = new List<GeoFeature>();
        if (candidates.Count == 0)
        {
            return features;
        }

        var fileIds = candidates.Select(c => c.Id).ToList();
        var links = await db.Attachments.AsNoTracking()
            .Where(a => fileIds.Contains(a.FileId))
            .Select(a => new { a.FileId, a.FeatureId, a.EntityType, a.EntityId })
            .ToListAsync(ct);

        var attachedFeatureIds = links.Where(l => l.FeatureId != null)
            .Select(l => l.FeatureId!.Value).Distinct().ToList();
        var tripIds = links.Where(l => l.EntityType == AttachedEntityType.TripLog)
            .Select(l => l.EntityId!.Value).Distinct().ToList();
        var geofileIds = links.Where(l => l.EntityType == AttachedEntityType.Geofile)
            .Select(l => l.EntityId!.Value).Distinct().ToList();

        // Whether a photo's point may be shown at all is not this endpoint's rule to keep —
        // the same question is asked wherever the bytes that carry that point could be
        // handed over, and one of those two places working it out for itself is how they
        // would come to disagree about a photo.
        var reach = await photos.ReachAsync(ctx, fileIds, ct);
        var disclosable = fileIds.Where(reach.PositionDisclosable).ToHashSet();

        // Readability is separate and stays here: it is about the objects a photo hangs on
        // being readable at all, not about placing them. One pass per target world.
        var readableFeatureIds = await ReadableIdsAsync(
            db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers).Select(f => f.Id),
            attachedFeatureIds, ct);
        var readableTripIds = await ReadableIdsAsync(
            db.TripLogs.AsNoTracking().VisibleTo(ctx, AccessDomain.TripLogs).Select(t => t.Id),
            tripIds, ct);
        // A layer tied to a cave the caller may not place is no context a photo can hang on for them.
        var readableGeofileIds = await GeofileReads.ShownIdsAsync(db, protection, ctx, geofileIds, ct);

        var linksByFile = links.GroupBy(l => l.FileId).ToDictionary(g => g.Key, g => g.ToList());
        var cabinetReach = await DocumentAccessRules.CabinetReachAsync(
            db, ctx, AccessAction.Read, [.. candidates.Select(c => c.Document.Id)], ct);
        foreach (var candidate in candidates)
        {
            if (!linksByFile.TryGetValue(candidate.Id, out var fileLinks))
            {
                continue; // no attachment → no context and no visibility path
            }

            if (!disclosable.Contains(candidate.Id))
            {
                continue; // something it hangs on is guarded, and the point itself is the secret
            }

            var visible = fileLinks.Any(l => l.FeatureId is { } fid
                ? readableFeatureIds.Contains(fid)
                : l.EntityType switch
                {
                    AttachedEntityType.TripLog => readableTripIds.Contains(l.EntityId!.Value),
                    AttachedEntityType.Geofile => readableGeofileIds.Contains(l.EntityId!.Value),
                    AttachedEntityType.CavingGroup => FileAccessRules.CanReadCavingGroupTarget(ctx, l.EntityId!.Value),
                    _ => false,
                });
            if (!visible)
            {
                continue;
            }

            // Reach through a readable attachment is established by the line above, and it is
            // the weakest of the reasons a document can be reached: a rule written against the
            // document itself decides first and a deny among them is final. Asked here so this
            // map cannot publish what the cave's own document list has already withheld — the
            // fact resolved a moment ago is the only thing the rule could not fetch, so the
            // walk costs no query.
            if (!DocumentAccessRules.AllowedByOwnRulesOrAttachment(
                    ctx, candidate.Document, AccessAction.Read, cabinetReach))
            {
                continue;
            }

            // Reaching this line means every feature the photo inherits protection from is
            // one the caller may already place exactly — the point is being handed over in
            // the response body — so the bytes that carry the same point are no further
            // disclosure. Whether they carry it at all is still the installation's switch,
            // answered by the same rule as every other delivery of the same file.
            var token = tokens.CreateToken(candidate.Id, FileDeliveries.Of(reach.OriginalOf(
                recordsPosition: true, candidate.Kind, candidate.MimeType, positionDisclosable: true)));
            features.Add(GeoFeature.Of(candidate.Geom, new Dictionary<string, object?>
            {
                ["id"] = candidate.Id,
                ["name"] = candidate.OriginalName,
                ["thumbnailUrl"] = $"/api/v1/files/{candidate.Id}/thumbnail?size=160&token={Uri.EscapeDataString(token)}",
                ["contentUrl"] = $"/api/v1/files/{candidate.Id}/content?token={Uri.EscapeDataString(token)}",
                // Which way the camera looked, so the layer can draw it. Carried on the same
                // terms as the point itself and for the same reason: a bearing without a
                // position says nothing, and this response only exists for a caller who may
                // already have the position.
                ["directionDegrees"] = candidate.DirectionDegrees,
                ["directionIsMagnetic"] = candidate.DirectionIsMagnetic,
                ["positionSource"] = candidate.PositionSource.ToString(),
            }));
        }

        return features;
    }

    /// <summary>Intersects a set of candidate ids with a visibility-filtered id query (empty → empty, no round trip).</summary>
    private static async Task<HashSet<Guid>> ReadableIdsAsync(
        IQueryable<Guid> visibleIds, IReadOnlyList<Guid> candidates, CancellationToken ct) =>
        candidates.Count == 0
            ? []
            : [.. await visibleIds.Where(id => candidates.Contains(id)).ToListAsync(ct)];

    /// <summary>
    /// Centerlines for the viewport. Which representation a cave gets depends on the zoom: the
    /// stored display skeleton at overview zooms, bbox-clipped full detail once the viewport is
    /// small enough for it to be affordable and small enough for the splays to be worth seeing.
    /// A per-request path budget and a low-zoom size gate cap the cost; whatever they exclude is
    /// reported as a count so the client can offer to zoom in.
    /// <para>
    /// Centerlines carry their cave's visibility. Rows whose ancestry the caller may not view
    /// exactly are omitted entirely and never counted — a centerline IS the cave's exact
    /// location.
    /// </para>
    /// <para>
    /// <c>z=true</c> opts in to altitudes. It is off by default because a flat map does not use
    /// the third ordinate and paying for it would make every pan heavier for no visible gain.
    /// Altitudes are not always available: the stored display skeleton is flat by construction,
    /// so an overview row — including a detail request that fell back to the skeleton on the path
    /// budget — comes back without them. Those rows are still served rather than dropped, each
    /// one carrying <c>hasZ: false</c>, and <c>flatCount</c> totals them for a caller that would
    /// rather zoom in than draw a cave at sea level. A row that does carry altitudes also reports
    /// <c>topAltitudeM</c>, the highest altitude of the whole centerline: the served geometry is
    /// cut to the viewport, so the payload alone cannot say where the cave meets the ground, and a
    /// figure read off it would change every time the viewer panned.
    /// </para>
    /// </summary>
    private static async Task<Results<Ok<CenterlineFeatureCollection>, UnauthorizedHttpResult, ProblemHttpResult>> CaveCenterlinesAsync(
        string bbox,
        int? zoom,
        int? detailZoom,
        int? maxPaths,
        bool? z,
        string? filter,
        Guid? savedFilterId,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        FeatureProtection protection,
        SurfaceFilters surfaceFilters,
        IOptions<MapOptions> mapOptions,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!Bbox.TryParse(bbox, out var box))
        {
            return ApiProblems.BadRequest("map.invalid_bbox", "bbox must be 'west,south,east,north'.");
        }

        var narrowing = await surfaceFilters.ForAsync<Feature>(
            ctx, FeatureFilterWorld.Key, filter, savedFilterId, ct);
        if (narrowing.Refusal is { } refusal)
        {
            return refusal.ToProblem();
        }

        var options = mapOptions.Value;
        var effectiveZoom = Math.Clamp(zoom ?? options.CenterlineDetailZoom, 0, MapOptions.HighestZoom);
        // Per-user overrides: a caver on a fast machine can pull detail in earlier and raise the
        // budget, someone on a phone can push both the other way. Bounded so no request can ask
        // for more work than the installation allows.
        var effectiveDetailZoom = Math.Clamp(detailZoom ?? options.CenterlineDetailZoom, 0, MapOptions.HighestZoom);
        var effectiveMaxPaths = Math.Clamp(
            maxPaths ?? options.CenterlineMaxPaths, 0, options.CenterlineMaxPathsLimit);

        // The protection rule is evaluated in Domain, over the centerline features whose
        // bounding box meets the viewport — an index-only lookup, so nothing large is read
        // to decide it. Only the rows that PASSED are eligible for the geometry query, so
        // nothing else has geometry produced for it: a row created or newly protected
        // between these statements is simply absent, rather than served unchecked.
        var idsInView = await CenterlineMapSql.CenterlineIdsInViewAsync(db, ctx, box, ct);
        var exactViewIds = await protection.ExactViewIdsAsync(ctx, idsInView, ct);
        var eligibleIds = idsInView.Where(exactViewIds.Contains).ToList();
        if (!narrowing.Narrowing!.NarrowsNothing && eligibleIds.Count > 0)
        {
            // Narrowed after the protection rule, so the filter only ever takes rows away from a
            // set that was already decided; nothing about a withheld centerline reaches it.
            var caveOf = await db.Centerlines.AsNoTracking()
                .Where(c => eligibleIds.Contains(c.Id))
                .Select(c => new { c.Id, c.CaveFeatureId })
                .ToListAsync(ct);
            var kept = await CavesTheFilterKeepsAsync(
                db, ctx, narrowing.Narrowing!, [.. caveOf.Select(c => c.CaveFeatureId).Distinct()], ct);
            eligibleIds = [.. caveOf.Where(c => kept.Contains(c.CaveFeatureId)).Select(c => c.Id)];
        }

        var withZ = z == true;
        var rows = await CenterlineMapSql.QueryAsync(
            db,
            ctx,
            box,
            detail: effectiveZoom >= effectiveDetailZoom,
            withZ: withZ,
            maxPaths: effectiveMaxPaths,
            gateActive: effectiveZoom < options.CenterlineGateZoom,
            gatePaths: options.CenterlineGatePaths,
            simplifyToleranceDegrees: options.SimplifyToleranceDegrees(effectiveZoom),
            exactViewCenterlineIds: eligibleIds,
            ct);

        // A survey readable by a rule of its own does not name a cave the caller may not read.
        var servedCaves = rows.Select(r => r.CaveId).Distinct().ToList();
        var readableCaves = servedCaves.Count == 0
            ? []
            : (await db.Features.AsNoTracking()
                .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
                .Where(f => servedCaves.Contains(f.Id))
                .Select(f => f.Id)
                .ToListAsync(ct)).ToHashSet();

        var features = new List<GeoFeature>();
        foreach (var row in rows)
        {
            if (!row.Included || row.GeoJson is null)
            {
                continue;
            }

            // PostGIS already produced the GeoJSON; only the coordinate array is lifted out of
            // it, so no coordinate is ever materialised as an object on this path.
            using var document = JsonDocument.Parse(row.GeoJson);
            var geometry = new GeoJsonGeometry(
                document.RootElement.GetProperty("type").GetString() ?? "MultiLineString",
                document.RootElement.GetProperty("coordinates").Clone());
            var properties = new Dictionary<string, object?>
            {
                ["id"] = row.Id,
                ["caveId"] = readableCaves.Contains(row.CaveId) ? row.CaveId : null,
                ["name"] = row.Name,
                ["lengthM"] = row.LengthM,
                ["paths"] = row.Paths,
                ["detail"] = row.Detail,
            };
            if (withZ)
            {
                // Only when altitudes were asked for. A request that did not ask gets exactly the
                // payload it got before, down to the property set.
                properties["hasZ"] = row.HasZ;
                if (row.HasZ && row.TopZ is { } topZ)
                {
                    // The top of the whole survey, which the served geometry cannot be asked for:
                    // at detail zoom it is cut to the viewport, so its own highest point moves as
                    // the viewer pans. A caller drawing the survey against a surface needs a
                    // figure that holds still, and this is the only place one can come from.
                    properties["topAltitudeM"] = topZ;
                }
            }

            features.Add(new GeoFeature("Feature", geometry, properties));
        }

        // What was actually served, not what was asked for: a cave whose full detail would not
        // fit the budget is sent as its skeleton instead, and saying "full detail" then would be
        // a lie the user can see through. The flat count works the same way, and is zero unless
        // altitudes were requested — without the request every row is flat by design, so counting
        // them would say nothing.
        return TypedResults.Ok(new CenterlineFeatureCollection(
            "FeatureCollection",
            features,
            rows.Count(r => r.Withheld),
            rows.Any(r => r.Included && r.Detail),
            withZ ? rows.Count(r => r.Included && !r.HasZ) : 0));
    }

    /// <summary>
    /// A trip's position is a chain of three, and a trip takes the first link it has: the shape
    /// it drew of itself, else where its party met, else the caves its roles name. The third link
    /// exists because a trip read out of a club's historical spreadsheet has no geometry at all —
    /// the sheet records which cave, not where — so without it the whole of an imported archive is
    /// a map with nothing on it.
    ///
    /// <para>
    /// The first two links are the trip's own statements and are served exactly to exactly the
    /// readers of the trip, which is a decision taken elsewhere and pinned by its own test. The
    /// third is not the trip's to give away: it is a cave's position, so it passes the two gates
    /// that govern a cave named on a trip, in that order — may this caller read the cave at all,
    /// and may this caller place it exactly — and then the same placement question is asked again
    /// of the entrance whose coordinate is actually being handed over. A cave that fails any of
    /// them contributes nothing: no snapped point, no blurred one, no dot at all. Blurring is
    /// wrong here in a way it is not for a feature layer, because the reader is not told the point
    /// is approximate and would read a grid-snapped cave as where the trip went.
    /// </para>
    ///
    /// <para>
    /// A cave the caller may not read is refused in silence — the response says nothing about the
    /// trip having named anything — because an answer that differed from the answer for a cave
    /// that does not exist is an answer somebody can go looking for.
    /// </para>
    ///
    /// <para>
    /// Only caves derive a position, never the areas a trip names. An area is a massif, and the
    /// point at the middle of a massif is not a place anybody went; a map drawing it would show an
    /// invented position that reads exactly like a recorded one. A trip whose only geographic
    /// statement is an area is therefore unlocated, and is counted as such rather than placed.
    /// </para>
    /// </summary>
    private static async Task<Results<Ok<TripLogFeatureCollection>, UnauthorizedHttpResult, ProblemHttpResult>> TripLogsAsync(
        string bbox,
        DateOnly? from,
        DateOnly? to,
        string? types,
        string? states,
        string? visibilities,
        bool? hadIncident,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        FeatureProtection protection,
        IOptions<MapOptions> mapOptions,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!Bbox.TryParse(bbox, out var box))
        {
            return ApiProblems.BadRequest("map.invalid_bbox", "bbox must be 'west,south,east,north'.");
        }

        if (!TryParseTripFilters(types, states, visibilities, out var typeIds, out var stateWords, out var visibilityWords, out var badFilter))
        {
            return badFilter!;
        }

        var polygon = box.ToPolygon();
        var cap = mapOptions.Value.MaxPoints;

        // Every narrowing is composed into the visibility-filtered query rather than applied to
        // its results, so the counts below are counts of what this caller may read.
        var window = db.TripLogs.AsNoTracking()
            .VisibleTo(ctx, AccessDomain.TripLogs)
            .OverlappingDays(x => x.TripDate, x => x.TripDateEnd, from, to);

        if (typeIds.Count > 0)
        {
            window = window.Where(x => x.TripTypeId != null && typeIds.Contains(x.TripTypeId.Value));
        }

        if (stateWords.Count > 0)
        {
            window = window.Where(x => stateWords.Contains(x.State));
        }

        if (visibilityWords.Count > 0)
        {
            window = window.Where(x => visibilityWords.Contains(x.Visibility));
        }

        if (hadIncident is { } incident)
        {
            window = window.Where(x => x.HadIncident == incident);
        }

        // Either position puts the trip in the window. A trip that states only where its party
        // meets is a trip somebody looking at a map wants to find — that is what the meeting
        // point is a column for — and a filter that asked about the sketch alone would leave
        // every such trip off the map with nothing to say it had been left off.
        var stated = await window
            .Where(x => (x.Geom != null && x.Geom.Intersects(polygon))
                || (x.MeetingGeom != null && x.MeetingGeom.Intersects(polygon)))
            .OrderBy(x => x.Id)
            .Take(cap)
            .ToListAsync(ct);

        // The trips with nothing of their own, over the whole window and deliberately not over
        // the viewport: a trip that turns out to have no position anywhere is in no viewport, so
        // a viewport-shaped question could never find the ones this response has to report.
        var shapeless = await window
            .Where(x => x.Geom == null && x.MeetingGeom == null)
            .OrderBy(x => x.Id)
            .Select(x => new ShapelessTrip(x.Id, x.Title, x.TripDate))
            .Take(cap)
            .ToListAsync(ct);

        // One feature per shape the trip states, each saying which it is, rather than one feature
        // carrying whichever happened to be there. The two mean different things — where the trip
        // went against where it starts — and a map that drew them as the same thing would put a
        // car park where the reader read a cave. Both are served exactly, to exactly the readers
        // of the trip, which the visibility filter above has already decided.
        //
        // Each shape is measured against the window in its own right, because the row was matched
        // if either shape fell inside it: a trip that meets at a car park in this window and works
        // a cave system a county away would otherwise answer a request for this window with that
        // distant cave system, which the caller would draw as though it were in view. A window
        // asks what is in it, and the answer holds nothing else.
        var features = new List<GeoFeature>(stated.Count);
        foreach (var x in stated)
        {
            if (x.Geom is not null && x.Geom.Intersects(polygon))
            {
                features.Add(GeoFeature.Of(x.Geom, Properties(x.Id, x.Title, x.TripDate, "sketch")));
            }

            if (x.MeetingGeom is not null && x.MeetingGeom.Intersects(polygon))
            {
                features.Add(GeoFeature.Of(x.MeetingGeom, Properties(x.Id, x.Title, x.TripDate, "meeting")));
            }
        }

        var derived = await DerivedTripPointsAsync(db, protection, ctx, [.. shapeless.Select(t => t.Id)], ct);
        var unlocated = 0;
        foreach (var trip in shapeless)
        {
            if (!derived.TryGetValue(trip.Id, out var point))
            {
                unlocated++;
                continue;
            }

            if (!point.Geom.Intersects(polygon))
            {
                continue; // located, just not here — the window's business, not this viewport's
            }

            var props = Properties(trip.Id, trip.Title, trip.TripDate, "cave");
            props["caveId"] = point.CaveId;
            props["caveName"] = point.CaveName;
            features.Add(GeoFeature.Of(point.Geom, props));
        }

        // Truncation is a count of trips and never of features: the cap is applied to rows, and
        // one row answers with up to two shapes of its own.
        var truncated = stated.Count >= cap || shapeless.Count >= cap;
        return TypedResults.Ok(new TripLogFeatureCollection("FeatureCollection", features, truncated, unlocated));

        static Dictionary<string, object?> Properties(Guid id, string title, DateOnly date, string kind) => new()
        {
            ["id"] = id,
            ["title"] = title,
            ["tripDate"] = date.ToString("O"),
            ["kind"] = kind,
        };
    }

    /// <summary>
    /// The working areas of the camps in a window that fall inside a rectangle, for a calendar
    /// that draws its days over a map.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A camp's own map draws three things under three rules; this read answers with the first
    /// alone. The working area is the shape somebody drew on the camp's plan — the camp's own
    /// property, governed by the camp's own visibility and by nothing else, and no more a
    /// position than a permit boundary is. The sketches of the camp's trips are the trips' own
    /// and are read through the trip-log map beside this one; the entrances of the caves those
    /// trips name are the only coordinates anybody is protected from, and they are left out here
    /// entirely rather than decided again on a second route. So a camp whose row says it has a
    /// position is drawn exactly where its own page would draw it, and nothing that its own page
    /// withholds can leave by this door, because nothing withheld is asked for.
    /// </para>
    /// <para>
    /// Read through the reader's own visibility first, as every map read is: a camp the caller
    /// may not open is not in the answer, and the answer says nothing about it.
    /// </para>
    /// </remarks>
    private static async Task<Results<Ok<FeatureCollection>, UnauthorizedHttpResult, ProblemHttpResult>> ExpeditionsAsync(
        string bbox,
        DateOnly? from,
        DateOnly? to,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        IOptions<MapOptions> mapOptions,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!Bbox.TryParse(bbox, out var box))
        {
            return ApiProblems.BadRequest("map.invalid_bbox", "bbox must be 'west,south,east,north'.");
        }

        var polygon = box.ToPolygon();
        var camps = await db.Expeditions.AsNoTracking()
            .VisibleTo(ctx, AccessDomain.Expeditions)
            .OverlappingDays(x => x.StartDate, x => x.EndDate, from, to)
            .Where(x => x.Geom != null && x.Geom.Intersects(polygon))
            .OrderBy(x => x.Id)
            .Take(mapOptions.Value.MaxPoints)
            .Select(x => new { x.Id, x.Name, x.StartDate, x.Geom })
            .ToListAsync(ct);

        var features = camps.Select(x => GeoFeature.Of(x.Geom!, new Dictionary<string, object?>
        {
            ["id"] = x.Id,
            ["name"] = x.Name,
            ["startDate"] = x.StartDate.ToString("O"),
            ["kind"] = "area",
        })).ToList();
        return TypedResults.Ok(FeatureCollection.Of(features));
    }

    /// <summary>A trip that states no position of its own, and the little a map feature needs of it.</summary>
    private sealed record ShapelessTrip(Guid Id, string Title, DateOnly TripDate);

    /// <summary>Where a trip with no shape of its own sits, and which cave put it there.</summary>
    private sealed record DerivedTripPoint(Geometry Geom, Guid CaveId, string? CaveName);

    /// <summary>
    /// The position each of the given trips inherits from the caves its roles name, for trips
    /// that state none of their own. A trip absent from the result has no position this caller
    /// may be shown — which covers a trip naming no cave, a trip naming one this caller may not
    /// read, a trip naming one this caller may read but not place, and a trip naming one nobody
    /// has ever surveyed an entrance for. Those four are deliberately one answer: telling them
    /// apart is telling a caller which caves a response has refused to name.
    /// </summary>
    private static async Task<Dictionary<Guid, DerivedTripPoint>> DerivedTripPointsAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
        AccessContext ctx,
        IReadOnlyList<Guid> tripIds,
        CancellationToken ct)
    {
        if (tripIds.Count == 0)
        {
            return [];
        }

        // Role-agnostic, as everywhere else a trip's caves are asked for: the question is which
        // caves the trip named, not what it did in them.
        var pairs = await TripRoleLinks.PairsForAsync(db, tripIds, FeatureKind.Cave, ct);
        if (pairs.Count == 0)
        {
            return [];
        }

        // The two gates, in order and in their one home: readability of the cave, then whether
        // this caller may place it exactly. Asked once for the whole page rather than per trip.
        var disclosable = await TripCaveDisclosure.DisclosableCaveIdsAsync(
            db, protection, ctx, [.. pairs.Select(p => p.FeatureId).Distinct()], ct);
        if (disclosable.Count == 0)
        {
            return [];
        }

        var caveIds = disclosable.ToList();
        var caveNames = await db.Features.AsNoTracking()
            .Where(f => caveIds.Contains(f.Id))
            .Select(f => new { f.Id, f.Name })
            .ToDictionaryAsync(f => f.Id, f => f.Name, ct);

        // A cave's own row carries no position; its entrances do. The entrance is where the
        // coordinate actually comes from, so the placement question is asked of it as well as of
        // the cave above — an entrance can carry protection of its own that its cave does not —
        // and one it refuses is left out entirely rather than blurred.
        var entrances = await db.Features.AsNoTracking()
            .Where(f => f.Kind == FeatureKind.CaveEntrance
                && f.Geom != null
                && caveIds.Contains(f.Entrance!.CaveFeatureId))
            .Select(f => new
            {
                f.Id,
                f.Geom,
                CaveId = f.Entrance!.CaveFeatureId,
                f.Entrance!.IsMain,
            })
            .OrderBy(f => f.Id)
            .ToListAsync(ct);
        if (entrances.Count == 0)
        {
            return [];
        }

        var exactView = await protection.ExactViewIdsAsync(ctx, [.. entrances.Select(e => e.Id)], ct);

        // One point per cave: the main entrance where one is marked, otherwise the lowest id, so
        // the same cave lands in the same place on every request rather than wandering between
        // its entrances as the database feels like ordering them.
        var caveGeom = new Dictionary<Guid, Geometry>();
        foreach (var entrance in entrances.OrderByDescending(e => e.IsMain).ThenBy(e => e.Id))
        {
            if (entrance.Geom is not Point || !exactView.Contains(entrance.Id))
            {
                continue;
            }

            caveGeom.TryAdd(entrance.CaveId, entrance.Geom);
        }

        // One dot per trip, not one per cave it named. A weekend that reached three caves is one
        // trip, and three dots would make a reader counting the map disagree with a reader
        // counting the list; the lowest cave id is picked so the choice is the same every time.
        var byTrip = new Dictionary<Guid, DerivedTripPoint>();
        foreach (var pair in pairs.OrderBy(p => p.FeatureId))
        {
            if (byTrip.ContainsKey(pair.TripId) || !caveGeom.TryGetValue(pair.FeatureId, out var geom))
            {
                continue;
            }

            byTrip[pair.TripId] = new DerivedTripPoint(geom, pair.FeatureId, caveNames.GetValueOrDefault(pair.FeatureId));
        }

        return byTrip;
    }

    /// <summary>
    /// The trip layer's narrowings, in the same comma-separated spelling the trip listing uses so
    /// a filter carried from the list to the map survives the journey unchanged. A word this
    /// application does not have is refused rather than dropped: a layer that quietly ignored half
    /// a filter would draw an answer to a question nobody asked.
    /// </summary>
    private static bool TryParseTripFilters(
        string? types,
        string? states,
        string? visibilities,
        out List<long> typeIds,
        out List<ActivityState> stateWords,
        out List<Visibility> visibilityWords,
        out ProblemHttpResult? problem)
    {
        typeIds = [];
        stateWords = [];
        visibilityWords = [];
        problem = null;

        foreach (var word in SplitFilter(types))
        {
            if (!long.TryParse(word, out var typeId))
            {
                problem = ApiProblems.BadRequest("map.invalid_trip_filter", $"Unknown trip type '{word}'.");
                return false;
            }

            typeIds.Add(typeId);
        }

        foreach (var word in SplitFilter(states))
        {
            if (!RouteEnums.TryParse<ActivityState>(word, out var state)
                || !ActivityStates.IsTripLogState(state))
            {
                problem = ApiProblems.BadRequest("map.invalid_trip_filter", $"Unknown state '{word}'.");
                return false;
            }

            stateWords.Add(state);
        }

        foreach (var word in SplitFilter(visibilities))
        {
            if (!RouteEnums.TryParse<Visibility>(word, out var visibility))
            {
                problem = ApiProblems.BadRequest("map.invalid_trip_filter", $"Unknown visibility '{word}'.");
                return false;
            }

            visibilityWords.Add(visibility);
        }

        typeIds = [.. typeIds.Distinct()];
        stateWords = [.. stateWords.Distinct()];
        visibilityWords = [.. visibilityWords.Distinct()];
        return true;
    }

    /// <summary>
    /// One facet's chosen words. Blank entries are dropped rather than refused, because a control
    /// that clears its last choice by leaving a trailing comma has not made a mistake.
    /// </summary>
    private static IEnumerable<string> SplitFilter(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static async Task<Results<Ok<FeatureCollection>, UnauthorizedHttpResult, ProblemHttpResult>> GeofileFeaturesAsync(
        Guid id,
        string bbox,
        SilexGisDbContext db,
        FeatureProtection protection,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        IOptions<MapOptions> mapOptions,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        // Rows inherit the geofile's access; an unreadable geofile, or one tied to a cave the
        // caller may not place, is not disclosed.
        var geofile = await GeofileReads.FindAsync(db, protection, ctx, id, tracked: false, ct);
        if (geofile is null || !(await access.DecideAsync(ctx, AccessAction.Read, geofile, ct)).Allowed)
        {
            return ApiProblems.NotFound("geofile.not_found");
        }

        if (!Bbox.TryParse(bbox, out var box))
        {
            return ApiProblems.BadRequest("map.invalid_bbox", "bbox must be 'west,south,east,north'.");
        }

        var polygon = box.ToPolygon();
        var rows = await GeofileReads.FeaturesOf(db, geofile)
            .AsNoTracking()
            .Where(f => f.Geom.Intersects(polygon))
            .OrderBy(f => f.Id)
            .Take(mapOptions.Value.MaxPoints)
            .ToListAsync(ct);

        var features = rows.Select(f =>
        {
            var properties = JsonSerializer.Deserialize<Dictionary<string, object?>>(f.Properties)
                ?? [];
            properties["id"] = f.Id;

            // What to call this row on screen, decided HERE rather than in the browser. The rule
            // for which of a source's columns is its name is a domain rule with one home — a GPX
            // writes `name`, a shapefile abbreviates to ten characters, a spreadsheet is whatever
            // somebody typed, and the folded-key search that copes with all three already exists.
            // A second copy of it in the client would drift, and the way it would show is one view
            // labelling a waypoint by its comment while another labels it by its name.
            var attributes = SourceAttributeReader.Read(AsText(properties), new ImportAttributeMapping());
            if (attributes.Name is { } label)
            {
                properties[GeofileLabelProperty] = label;
            }

            if (attributes.Description is { } description)
            {
                properties[GeofileDescriptionProperty] = description;
            }

            if (attributes.Elevation is { } elevation)
            {
                properties[GeofileElevationProperty] = elevation;
            }

            return GeoFeature.Of(f.Geom, properties);
        }).ToList();

        return TypedResults.Ok(FeatureCollection.Of(features));
    }

    /// <summary>
    /// Where the resolved name, description and altitude of an imported row are carried, alongside
    /// the row's own untouched columns.
    /// </summary>
    /// <remarks>
    /// Prefixed, because the row's own columns are spread into the same object and a source with a
    /// column called <c>label</c> is not hypothetical. A viewer looking at the popup sees the
    /// original columns exactly as the file had them; these three are what the map itself reads.
    /// </remarks>
    public const string GeofileLabelProperty = "silexgis:label";

    /// <inheritdoc cref="GeofileLabelProperty"/>
    public const string GeofileDescriptionProperty = "silexgis:description";

    /// <inheritdoc cref="GeofileLabelProperty"/>
    public const string GeofileElevationProperty = "silexgis:elevationM";

    /// <summary>
    /// A row's columns as text, which is the form the attribute reader answers about.
    /// </summary>
    /// <remarks>
    /// Numbers and booleans are stringified rather than dropped: an altitude column holding 812
    /// arrives as a JSON number, and a reader that only looked at strings would decide the row has
    /// no altitude at all.
    /// </remarks>
    private static Dictionary<string, string?> AsText(Dictionary<string, object?> properties)
    {
        var text = new Dictionary<string, string?>(properties.Count, StringComparer.Ordinal);
        foreach (var (key, value) in properties)
        {
            text[key] = value switch
            {
                null => null,
                string s => s,
                JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
                JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
                JsonElement element => element.ToString(),
                _ => value.ToString(),
            };
        }

        return text;
    }

    /// <summary>
    /// The cross-kind feature layer: one bbox query over the feature supertype, serving the
    /// data-driven kinds (and entrances too when <paramref name="kinds"/> asks) with
    /// data-level filters. Centerlines are never served here — their multi-megabyte
    /// geometry has its own budgeted overlay endpoint — and caves' representative points
    /// ride the dedicated entrance layer. Protected rows obfuscate by geometry class:
    /// points snap to the protection grid, anything else keeps its properties but loses
    /// its geometry (extended geometry cannot be safely snapped).
    /// </summary>
    private static async Task<Results<Ok<FeatureCollection>, UnauthorizedHttpResult, ProblemHttpResult>> FeaturesAsync(
        string bbox,
        string? kinds,
        long? featureTypeId,
        string? category,
        string? filter,
        Guid? savedFilterId,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        FeatureProtection protection,
        SurfaceFilters surfaceFilters,
        IOptions<AccessOptions> accessOptions,
        IOptions<MapOptions> mapOptions,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (WindowProblem(bbox, out var box) is { } windowProblem)
        {
            return windowProblem;
        }

        if (!TryParseKinds(kinds, out var kindFilter))
        {
            return ApiProblems.BadRequest(
                "map.invalid_kinds",
                "kinds accepts a comma-separated subset of 'generic' and 'caveEntrance'.");
        }

        FeatureCategory? categoryFilter = null;
        if (!string.IsNullOrWhiteSpace(category))
        {
            if (!RouteEnums.TryParse<FeatureCategory>(category, out var parsedCategory))
            {
                return ApiProblems.BadRequest("map.invalid_category", $"Unknown category '{category}'.");
            }

            categoryFilter = parsedCategory;
        }

        var narrowing = await surfaceFilters.ForAsync<Feature>(
            ctx, FeatureFilterWorld.Key, filter, savedFilterId, ct);
        if (narrowing.Refusal is { } refusal)
        {
            return refusal.ToProblem();
        }

        // Protected rows are in the window by the position this caller is shown — the snapped
        // point, or nowhere for a protected line or polygon whose geometry is withheld — so the
        // presence of a row never bisects a position the caller may not see. Decided before the
        // cap, so a hidden row cannot take a slot either.
        var protectedMembers = await WindowMembershipSql.ProtectedMembersAsync(
            db, ctx, box.West, box.South, box.East, box.North,
            accessOptions.Value.LocationGridMeters, kindFilter, ct);
        var rows = await FeatureLayerQuery(
                db,
                FilteredReadable(
                    db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers),
                    narrowing.Narrowing!),
                box,
                protectedMembers,
                kindFilter,
                featureTypeId,
                categoryFilter,
                tag: null,
                mapOptions.Value.MaxPoints)
            .ToListAsync(ct);
        if (rows.Count == 0)
        {
            return TypedResults.Ok(FeatureCollection.Of([]));
        }

        var typeIds = rows.Where(r => r.FeatureTypeId != null)
            .Select(r => r.FeatureTypeId!.Value).Distinct().ToList();
        var types = typeIds.Count == 0
            ? []
            : await db.FeatureTypes.AsNoTracking()
                .Where(t => typeIds.Contains(t.Id))
                .Select(t => new { t.Id, t.Code, t.SymbolFile })
                .ToListAsync(ct);
        var typesById = types.ToDictionary(t => t.Id);

        // Two kinds are drawn from what their typed properties say. A structural reading is drawn
        // as a strike-and-dip tick turned to its orientation, so its dip direction and dip ride
        // along; a geological unit is filled by its rock class, so its lithology code rides along.
        // Neither says where the row is — an orientation and a rock class locate nothing — so both
        // are sent whether or not the row's position is shown exactly. Read only for those rows:
        // the property bags of every other kind stay in the database.
        var typedIds = rows
            .Where(r => r.FeatureTypeId is { } t
                && typesById.GetValueOrDefault(t)?.Code is FeatureTypeSeeds.StructuralMeasurement or FeatureTypeSeeds.GeologicalUnit)
            .Select(r => r.Id)
            .ToList();
        var bags = typedIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Features.AsNoTracking()
                .Where(f => typedIds.Contains(f.Id))
                .Select(f => new { f.Id, f.Properties })
                .ToDictionaryAsync(f => f.Id, f => f.Properties, ct);

        // Only protected rows need the per-row exact-view evaluation; unprotected rows are
        // exact by definition (no protected root exists to veto). The shared rule keeps the
        // narrowing and the verdict apart.
        var placeableIds = await protection.PlaceableIdsAsync(
            ctx, [.. rows.Select(r => (r.Id, r.IsProtectedEffective))], ct);

        var gridMeters = accessOptions.Value.LocationGridMeters;
        var features = new List<GeoFeature>(rows.Count);
        foreach (var row in rows)
        {
            var type = row.FeatureTypeId is { } tid ? typesById.GetValueOrDefault(tid) : null;
            var exact = placeableIds.Contains(row.Id);
            var properties = new Dictionary<string, object?>
            {
                ["id"] = row.Id,
                ["name"] = row.Name,
                ["kind"] = KindName(row.Kind),
                ["typeCode"] = type?.Code,
                ["symbol"] = type?.SymbolFile,
                ["protected"] = row.IsProtectedEffective,
                ["approximate"] = !exact,
            };
            if (bags.TryGetValue(row.Id, out var bag))
            {
                if (type?.Code == FeatureTypeSeeds.StructuralMeasurement
                    && StructuralMeasurement.ReadOrientation(bag) is { } plane)
                {
                    properties["dipDirection"] = plane.DipDirectionDegrees;
                    properties["dip"] = plane.DipDegrees;
                }
                else if (type?.Code == FeatureTypeSeeds.GeologicalUnit)
                {
                    // Sent even when it is not a vocabulary code, so a unit somebody gave an
                    // unrecognised class is drawn as unrecognised rather than as unclassified.
                    // Whether the class is karstifiable is the vocabulary's to say, not the
                    // drawing's, so it is sent rather than repeated in the browser.
                    var lithology = Lithology.ReadStoredCode(bag);
                    properties["lithology"] = lithology;
                    properties["karstifiable"] = Lithology.Find(lithology)?.Karstifiable;
                }
            }

            if (exact)
            {
                features.Add(GeoFeature.Of(row.Geom!, properties));
            }
            else if (row.Geom is Point point)
            {
                features.Add(GeoFeature.Of(LocationProtection.Snap(point, gridMeters), properties));
            }
            else
            {
                // Lines, polygons and Multi* cannot be safely snapped — the row stays (it is
                // readable) but its geometry is withheld. RFC 7946 allows a null geometry.
                features.Add(new GeoFeature("Feature", null!, properties));
            }
        }

        return TypedResults.Ok(FeatureCollection.Of(features));
    }

    private static async Task<Results<Ok<FeatureCollection>, UnauthorizedHttpResult, ProblemHttpResult>> CaveEntrancesAsync(
        string bbox,
        int? zoom,
        string? filter,
        Guid? savedFilterId,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        FeatureProtection protection,
        SurfaceFilters surfaceFilters,
        IOptions<AccessOptions> accessOptions,
        IOptions<MapOptions> mapOptions,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (WindowProblem(bbox, out var box) is { } windowProblem)
        {
            return windowProblem;
        }

        var narrowing = await surfaceFilters.ForAsync<Feature>(
            ctx, FeatureFilterWorld.Key, filter, savedFilterId, ct);
        if (narrowing.Refusal is { } refusal)
        {
            return refusal.ToProblem();
        }

        var gridMeters = accessOptions.Value.LocationGridMeters;
        var readable = FilteredReadable(
            db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers),
            narrowing.Narrowing!);
        var effectiveZoom = Math.Clamp(zoom ?? 14, 0, MapOptions.HighestZoom);
        if (effectiveZoom >= mapOptions.Value.ClusterMaxZoom)
        {
            return TypedResults.Ok(await PointsAsync(
                db, protection, ctx, readable, box, gridMeters, mapOptions.Value.MaxPoints, ct));
        }

        var onlyIds = narrowing.Narrowing!.NarrowsNothing
            ? null
            : await FilteredEntranceIdsAsync(readable, box, gridMeters, ct);
        return TypedResults.Ok(await MapSql.ClustersAsync(db, ctx, box, effectiveZoom, gridMeters, tag: null, onlyIds, ct));
    }

    /// <summary>
    /// The rows of <paramref name="readable"/> a filter keeps: those its conditions match, and
    /// the entrances of the caves they match.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The second arm is what makes one filter mean one thing on every page. A filter saved from
    /// the cave registry says "caves" (and things only a cave has — a region, a surveyed length),
    /// and an entrance row is not a cave, so the conditions alone would match no entrance and the
    /// entrance layer would draw nothing for every filter a member had saved. A cave is drawn on
    /// the map by its entrances, so a cave the filter keeps keeps them.
    /// </para>
    /// <para>
    /// Both arms are taken over <paramref name="readable"/> — rows the caller may already see —
    /// so a cave the caller cannot read never lifts an entrance in, and the answer is always a
    /// subset of what the layer would show unfiltered. Membership of the window is decided
    /// afterwards, on the same rule as without a filter.
    /// </para>
    /// </remarks>
    public static IQueryable<Feature> FilteredReadable(IQueryable<Feature> readable, FilterNarrowing<Feature> narrowing)
    {
        if (narrowing.NarrowsNothing)
        {
            return readable;
        }

        var matching = narrowing.Apply(readable).Select(m => m.Id);
        return readable.Where(f => matching.Contains(f.Id)
            || (f.Entrance != null && matching.Contains(f.Entrance.CaveFeatureId)));
    }

    /// <summary>
    /// Which of <paramref name="caveIds"/> a filter keeps on the map: a cave its conditions match,
    /// and a cave one of whose entrances they match — the caves whose entrances the entrance layer
    /// draws under the same filter, so a cave's survey and walls appear exactly beside the dots.
    /// </summary>
    /// <remarks>
    /// Only ever a subset of the ids passed in, and taken over what the caller may read, so it
    /// cannot bring back a cave a caller's earlier checks left out. Callers pass ids that have
    /// already passed those checks.
    /// </remarks>
    public static async Task<HashSet<Guid>> CavesTheFilterKeepsAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        FilterNarrowing<Feature> narrowing,
        IReadOnlyCollection<Guid> caveIds,
        CancellationToken ct)
    {
        if (caveIds.Count == 0)
        {
            return [];
        }

        var ids = caveIds as Guid[] ?? [.. caveIds];
        var kept = FilteredReadable(
            db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers), narrowing);
        return [.. await kept
            .Select(f => f.Entrance != null ? f.Entrance.CaveFeatureId : f.Id)
            .Where(id => ids.Contains(id))
            .Distinct()
            .ToListAsync(ct)];
    }

    /// <summary>
    /// The ids of the filtered entrances the cluster statement may consider, for a statement that
    /// cannot take the filter's predicate itself.
    /// </summary>
    /// <remarks>
    /// Bounded by the cluster statement's own index prefilter (the window widened by one
    /// protection cell), so the set stays the size of the window rather than of the whole
    /// installation. The set is only ever intersected with that statement's candidates, which
    /// apply the same prefilter and then decide window membership on the shown point; nothing
    /// about the ids reaches the answer except through that decision.
    /// </remarks>
    private static async Task<Guid[]> FilteredEntranceIdsAsync(
        IQueryable<Feature> filteredReadable, Bbox box, double gridMeters, CancellationToken ct)
    {
        var cell = LocationProtection.CellDegrees(gridMeters);
        var prefilter = new GeometryFactory(new PrecisionModel(), 4326).ToGeometry(
            new Envelope(box.West - cell, box.East + cell, box.South - cell, box.North + cell));
        return await filteredReadable
            .Where(f => f.Kind == FeatureKind.CaveEntrance && f.Geom != null && f.Geom.Intersects(prefilter))
            .Select(f => f.Id)
            .ToArrayAsync(ct);
    }

    /// <summary>
    /// The entrance layer's point branch as a query: the rows of <paramref name="readable"/> in
    /// the window by the membership rule, in id order, cut at the cap.
    /// </summary>
    /// <remarks>
    /// Public so the plan pins can explain the statement this branch really sends rather than a
    /// copy of it. Unprotected rows are in by their stored point; protected ones only by
    /// <paramref name="protectedMembers"/>, which was decided on the position the reader is shown.
    /// </remarks>
    public static IQueryable<EntrancePointRow> EntrancePointsQuery(
        SilexGisDbContext db,
        IQueryable<Feature> readable,
        Bbox box,
        IReadOnlyCollection<Guid> protectedMembers,
        string? tag,
        int maxPoints)
    {
        var polygon = box.ToPolygon();
        var members = protectedMembers as Guid[] ?? [.. protectedMembers];
        var query = readable
            .Where(f => f.Kind == FeatureKind.CaveEntrance
                && ((!f.IsProtectedEffective && f.Geom!.Intersects(polygon))
                    || members.Contains(f.Id)));

        if (!string.IsNullOrWhiteSpace(tag))
        {
            query = query.Where(f => db.Taggings.Any(tg =>
                tg.FeatureId == f.Id && db.Tags.Any(t => t.Id == tg.TagId && t.Slug == tag)));
        }

        return query
            .OrderBy(f => f.Id)
            .Take(maxPoints)
            .Select(f => new EntrancePointRow(
                f.Id,
                f.Name,
                f.Geom!,
                f.IsProtectedEffective,
                f.Entrance!.CaveFeatureId,
                f.Entrance!.IsMain));
    }

    /// <summary>
    /// The cross-kind feature layer as a query: the rows of <paramref name="readable"/> of the
    /// given kinds in the window by the membership rule, narrowed by the optional filters, in id
    /// order, cut at the cap.
    /// </summary>
    /// <remarks>
    /// Public so the plan pins can explain the statement this route really sends rather than a
    /// copy of it. Unprotected rows are in by their stored geometry; protected ones only by
    /// <paramref name="protectedMembers"/>, which was decided on the position the reader is shown.
    /// </remarks>
    public static IQueryable<FeatureLayerRow> FeatureLayerQuery(
        SilexGisDbContext db,
        IQueryable<Feature> readable,
        Bbox box,
        IReadOnlyCollection<Guid> protectedMembers,
        IReadOnlyCollection<FeatureKind> kinds,
        long? featureTypeId,
        FeatureCategory? category,
        string? tag,
        int maxPoints)
    {
        var polygon = box.ToPolygon();
        var members = protectedMembers as Guid[] ?? [.. protectedMembers];
        var kindList = kinds as FeatureKind[] ?? [.. kinds];
        var query = readable
            .Where(f => kindList.Contains(f.Kind) && f.Geom != null
                && ((!f.IsProtectedEffective && f.Geom!.Intersects(polygon))
                    || members.Contains(f.Id)));

        if (featureTypeId is not null)
        {
            query = query.Where(f => f.FeatureTypeId == featureTypeId);
        }

        if (category is not null)
        {
            query = query.Where(f => f.Category == category);
        }

        if (!string.IsNullOrWhiteSpace(tag))
        {
            query = query.Where(f => db.Taggings.Any(tg =>
                tg.FeatureId == f.Id && db.Tags.Any(t => t.Id == tg.TagId && t.Slug == tag)));
        }

        return query
            .OrderBy(f => f.Id)
            .Take(maxPoints)
            .Select(f => new FeatureLayerRow(f.Id, f.Kind, f.Name, f.Geom, f.FeatureTypeId, f.IsProtectedEffective));
    }

    private static async Task<FeatureCollection> PointsAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
        AccessContext ctx,
        IQueryable<Feature> readable,
        Bbox box,
        double gridMeters,
        int maxPoints,
        CancellationToken ct)
    {
        // Protected entrances are in the window by the point this caller is shown, not by the
        // stored one — tested on the stored point, presence in the answer would bisect a hidden
        // position below the grid. Deciding it before the cap also keeps the cap from being a
        // probe of its own: a hidden row that could take a slot would push a visible one out.
        var protectedMembers = await WindowMembershipSql.ProtectedMembersAsync(
            db, ctx, box.West, box.South, box.East, box.North, gridMeters, [FeatureKind.CaveEntrance], ct);

        // The entrance's own row decides nothing alone anymore: visibility cascades at
        // read time over the ancestor chain, so a private entrance row under a readable
        // cave is served — the filter's inheritance arm does that work.
        var rows = await EntrancePointsQuery(db, readable, box, protectedMembers, tag: null, maxPoints)
            .ToListAsync(ct);
        if (rows.Count == 0)
        {
            return FeatureCollection.Of([]);
        }

        var placeableIds = await protection.PlaceableIdsAsync(
            ctx, [.. rows.Select(r => (r.Id, r.IsProtectedEffective))], ct);

        // Caves resolve through the visibility filter: an entrance readable through its own grant
        // must not disclose the name, or the id, of a cave the caller cannot read.
        var caveIds = rows.Select(r => r.CaveId).Distinct().ToList();
        var caveNames = await db.Features.AsNoTracking()
            .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
            .Where(f => caveIds.Contains(f.Id))
            .Select(f => new { f.Id, f.Name })
            .ToDictionaryAsync(f => f.Id, f => f.Name, ct);

        var features = rows.Select(row =>
        {
            var exact = placeableIds.Contains(row.Id);
            var point = (Point)row.Geom!;
            var geom = exact ? point : LocationProtection.Snap(point, gridMeters);
            var caveName = caveNames.GetValueOrDefault(row.CaveId);
            return GeoFeature.Of(geom, new Dictionary<string, object?>
            {
                ["id"] = row.Id,
                ["caveId"] = caveNames.ContainsKey(row.CaveId) ? row.CaveId : null,
                ["name"] = row.Name ?? caveName,
                ["caveName"] = caveName,
                ["isMain"] = row.IsMain,
                ["protected"] = row.IsProtectedEffective,
                ["approximate"] = !exact,
            });
        }).ToList();

        return FeatureCollection.Of(features);
    }

    /// <summary>
    /// The refusal for a window the two layers that decide membership per row cannot honour, or
    /// null with the parsed box.
    /// </summary>
    /// <remarks>
    /// A box the wrong way round, or off the globe, is refused rather than read. Read, it answered
    /// differently by branch: an envelope built the wrong way round still intersects stored
    /// geometry, while the shown-position test is a pair of ranges that nothing satisfies — so
    /// unprotected rows came back and protected ones did not, and the cluster branch answered
    /// nothing at all. One answer for every caller and both branches is a refusal.
    /// </remarks>
    internal static ProblemHttpResult? WindowProblem(string? bbox, out Bbox box) =>
        WindowProblems.Required(bbox, out box);

    /// <summary>
    /// Parses the cross-kind layer's kind filter. Absent means the data-driven kinds only.
    /// Centerlines are rejected (their geometry needs the budgeted overlay endpoint) and
    /// caves are rejected too (their representative point is the main entrance, which the
    /// entrance layer already serves — accepting them here would duplicate every cave).
    /// </summary>
    private static bool TryParseKinds(string? kinds, out FeatureKind[] parsed)
    {
        if (string.IsNullOrWhiteSpace(kinds))
        {
            parsed = [FeatureKind.Generic];
            return true;
        }

        var result = new List<FeatureKind>();
        foreach (var token in kinds.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!RouteEnums.TryParse<FeatureKind>(token, out var kind)
                || kind is not (FeatureKind.Generic or FeatureKind.CaveEntrance))
            {
                parsed = [];
                return false;
            }

            if (!result.Contains(kind))
            {
                result.Add(kind);
            }
        }

        parsed = [.. result];
        return parsed.Length > 0;
    }

    /// <summary>Stable camel-case kind names for map payload properties.</summary>
    private static string KindName(FeatureKind kind) => kind switch
    {
        FeatureKind.Generic => "generic",
        FeatureKind.Cave => "cave",
        FeatureKind.CaveEntrance => "caveEntrance",
        FeatureKind.Centerline => "centerline",
        _ => kind.ToString(),
    };
}
