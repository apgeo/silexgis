// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Infrastructure.Documents;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Auth;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Filters;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Filters;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Caves;

/// <summary>
/// Typed cave facade over the feature aggregate: a cave is a feature row (identity, name,
/// description, access control, protection, main-entrance point cache) plus the cave
/// subtype row (speleological attributes). Aggregate invariants — hierarchy edges,
/// derived protection, subtree soft delete — go through the feature write service.
/// </summary>
public static class CaveEndpoints
{
    public const string CaveTypeUnknownCode = "cave.type_unknown";
    public const string RockTypeUnknownCode = "cave.rock_type_unknown";

    public static RouteGroupBuilder MapCaveEndpoints(this RouteGroupBuilder api)
    {
        var caves = api.MapGroup("/caves").WithTags("Caves");

        // Each route declares the refusals its handler sends; the 401 every guarded route can
        // answer, and the 400 of a validated body, are declared for the whole API at once.
        caves.MapGet("/", ListAsync)
            .AcceptsAccessKey(AccessKeyPurpose.SurveyUpload)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary(
                "Paged cave list with filters, including `unplaced` for caves that have no position "
                + "at all; visibility-filtered, protected locations obfuscated. `filter` (a filter "
                + "document as a link token) or `savedFilterId` narrows it by the feature world's "
                + "conditions, applied after visibility and counted over the narrowed set. "
                + "`sort=proximity` ranks the caves the caller may place exactly nearest first from "
                + "the place the `filter` document names as its anchor, every other cave after them.");
        caves.MapGet("/distribution", DistributionAsync)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary(
                "How the caves a list request narrows to are distributed — counts by surveyed length "
                + "and by cave type over the whole narrowed set, not one page of it. Takes the list's "
                + "narrowing parameters and applies the same visibility filter; only counts leave.");
        caves.MapGet("/{id:guid}", GetAsync)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Single cave; protected location fields require ViewExactLocation.");
        caves.MapGet("/{id:guid}/summary", GetSummaryAsync)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Cave header data: related-record counts, main entrance, caller capabilities.");
        caves.MapPost("/", CreateAsync).WithValidation<CaveWriteRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithSummary("Creates a cave (Create permission in the target context); the caller becomes owner.");
        caves.MapPut("/{id:guid}", UpdateAsync).WithValidation<CaveWriteRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .WithSummary("Full update (Write permission); needs the If-Match the read handed out.");
        caves.MapDelete("/{id:guid}", DeleteAsync)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .WithSummary("Soft delete of the cave and its subtree (Delete permission).");

        return api;
    }

    private static async Task<Results<Ok<PagedResult<CaveListItemDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
        SurfaceFilters surfaceFilters,
        IAccessContextAccessor accessAccessor,
        IOptions<AccessOptions> accessOptions,
        ILoggerFactory loggers,
        string? filter,
        Guid? savedFilterId,
        int? page,
        int? pageSize,
        string? sort,
        long? caveTypeId,
        string? region,
        string? search,
        decimal? minLength,
        string? bbox,
        string? tag,
        bool? unplaced,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var (narrowed, problem) = await NarrowedCavesAsync(
            db, surfaceFilters, ctx, accessOptions.Value.LocationGridMeters,
            filter, savedFilterId, caveTypeId, region, search, minLength, bbox, tag, unplaced, ct);
        if (problem is not null)
        {
            return problem;
        }

        var (query, nearestFrom) = narrowed!.Value;

        // Taken before the ordering, because this is a set to report and not a page: sorting it
        // would put a sort on every listing the installation serves for a condition that is
        // almost always empty, and bounding it keeps a badly damaged archive from paying per
        // broken row on every request.
        var subtypelessQuery = query.Where(f => f.Cave == null)
            .Select(f => f.Id).Take(SubtypelessReportLimit);

        if (sort == ProximitySort)
        {
            // Ranked by the feature world itself, through the anchor gate the filter's own query
            // uses, so the registry and the selector cannot order the same caves differently.
            var (ranked, refused) = await surfaceFilters.NearestFirstAsync(
                ctx, FeatureFilterWorld.Key, query, nearestFrom, ct);
            if (refused is not null)
            {
                return refused.ToProblem();
            }

            query = ranked!;
        }
        else
        {
            query = ApplySort(query, sort);
        }

        var (p, size) = Paging.Normalize(page, pageSize);

        // A cave that has lost the subtype row carrying everything cave-specific has nothing
        // left to list: every column past the name comes from the half that is missing. Such a
        // row is left out — and it is left out of the count and of the page window alike, both
        // measured over the same filtered set, because a total and a window that describe
        // different sets stop being a pagination at all. Counting only listable rows while
        // paging over a set that still held the broken ones was exactly that: a client walks
        // ceil(total / pageSize) pages and asks for no more, so every broken row sorting ahead
        // of the tail pushed one readable cave past the last page anyone would request. That
        // cave was in the archive, undamaged and readable one at a time, and reachable through
        // no page of this listing — the failure the broken row caused moved onto a row that was
        // perfectly fine, which is worse than the server error this all started from.
        //
        // Noticing the broken rows is then a separate, bounded query rather than a side effect
        // of the window, which also makes the report honest: it names every broken row the
        // caller could see, not only those that happened to fall on the page being fetched.
        var listableQuery = query.Where(f => f.Cave != null);
        var total = await listableQuery.CountAsync(ct);
        var rows = await listableQuery.Skip(Paging.Offset(p, size)).Take(size).ToListAsync(ct);

        ReportSubtypeless(loggers, await subtypelessQuery.ToListAsync(ct));

        // The filter above is what guarantees the subtype row is there; the pattern match is
        // how that guarantee is taken, rather than asserting it with a null-forgiving operator
        // whose cost when it is ever wrong is a server error for every reader of the archive.
        var listable = new List<(Feature Feature, Cave Cave)>(rows.Count);
        foreach (var row in rows)
        {
            if (row.Cave is { } cave)
            {
                listable.Add((row, cave));
            }
        }

        // Exact view is decided per row against every protected root above it.
        var exactIds = await protection.ExactViewIdsAsync(
            ctx, [.. listable.Select(pair => pair.Feature.Id)], ct);
        var grid = accessOptions.Value.LocationGridMeters;
        var items = listable
            .Select(pair => pair.Feature.ToListItem(pair.Cave, exactIds.Contains(pair.Feature.Id), grid))
            .ToList();
        return TypedResults.Ok(new PagedResult<CaveListItemDto>(items, p, size, total));
    }

    /// <summary>
    /// Counts over every cave a list request narrows to — the whole result, not the page on
    /// screen. Lengths fall into intervals of the 1–3–10 series (1, 3, 10, 30, 100 m …), every
    /// interval from the shortest measured cave's to the longest's returned with its count, an
    /// empty one included: an empty interval is an observation, and leaving it out would draw
    /// the neighbours as adjacent. A cave without a surveyed length is in the total and in its
    /// type's count, and in no length interval.
    /// <para>
    /// Only counts leave, over a set the caller already pages through on the list, so nothing is
    /// said here that the list does not say: no position is read beyond what the window narrowing
    /// already decides for the list itself.
    /// </para>
    /// </summary>
    private static async Task<Results<Ok<CaveListDistributionDto>, UnauthorizedHttpResult, ProblemHttpResult>> DistributionAsync(
        SilexGisDbContext db,
        SurfaceFilters surfaceFilters,
        IAccessContextAccessor accessAccessor,
        IOptions<AccessOptions> accessOptions,
        string? filter,
        Guid? savedFilterId,
        long? caveTypeId,
        string? region,
        string? search,
        decimal? minLength,
        string? bbox,
        string? tag,
        bool? unplaced,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var (narrowed, problem) = await NarrowedCavesAsync(
            db, surfaceFilters, ctx, accessOptions.Value.LocationGridMeters,
            filter, savedFilterId, caveTypeId, region, search, minLength, bbox, tag, unplaced, ct);
        if (problem is not null)
        {
            return problem;
        }

        // Counted over the rows the list would page through: a cave that has lost its subtype row
        // is not listable, so it is not counted either.
        var listable = narrowed!.Value.Query.Where(f => f.Cave != null);
        var total = await listable.CountAsync(ct);

        var byType = (await listable
                .GroupBy(f => f.Cave!.CaveTypeId)
                .Select(g => new { CaveTypeId = g.Key, Count = g.Count() })
                .ToListAsync(ct))
            .OrderByDescending(g => g.Count)
            .ThenBy(g => g.CaveTypeId)
            .Select(g => new CaveTypeCountDto(g.CaveTypeId, g.Count))
            .ToList();

        // The interval index of the 1–3–10 series: two per decade, the lower half below three
        // times the decade's power of ten. Computed in the database so the lengths never travel.
        var counted = await listable
            .Where(f => f.Cave!.SurveyedLength > 0)
            .Select(f => (double)f.Cave!.SurveyedLength!.Value)
            .GroupBy(length => (2 * Math.Floor(Math.Log10(length)))
                + (length >= 3 * Math.Pow(10, Math.Floor(Math.Log10(length))) ? 1 : 0))
            .Select(g => new { Index = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var lengths = new List<CaveLengthIntervalDto>();
        if (counted.Count > 0)
        {
            var byIndex = counted.ToDictionary(c => (int)c.Index, c => c.Count);
            for (var index = byIndex.Keys.Min(); index <= byIndex.Keys.Max(); index++)
            {
                var (lower, upper) = LengthInterval(index);
                lengths.Add(new CaveLengthIntervalDto(lower, upper, byIndex.GetValueOrDefault(index)));
            }
        }

        return TypedResults.Ok(new CaveListDistributionDto(
            total, lengths.Sum(l => l.Count), lengths, byType));
    }

    /// <summary>The bounds of one interval of the 1–3–10 series, in metres.</summary>
    internal static (double Lower, double Upper) LengthInterval(int index)
    {
        // Rounded so a bound below a metre reads 0.3 rather than 0.30000000000000004.
        var decade = Math.Pow(10, Math.Floor(index / 2.0));
        var (lower, upper) = index % 2 == 0 ? (decade, 3 * decade) : (3 * decade, 10 * decade);
        return (Math.Round(lower, 6), Math.Round(upper, 6));
    }

    /// <summary>
    /// The caves a list request narrows to, before any ordering or paging: the caller's readable
    /// caves, cut by the filter document or saved filter and by each plain control. The list and
    /// its distribution both start here, so a count the distribution gives can never be taken over
    /// a different set than the one the list pages through.
    /// </summary>
    private static async Task<((IQueryable<Feature> Query, FilterAnchor? NearestFrom)? Narrowed, ProblemHttpResult? Problem)> NarrowedCavesAsync(
        SilexGisDbContext db,
        SurfaceFilters surfaceFilters,
        AccessContext ctx,
        double locationGridMeters,
        string? filter,
        Guid? savedFilterId,
        long? caveTypeId,
        string? region,
        string? search,
        decimal? minLength,
        string? bbox,
        string? tag,
        bool? unplaced,
        CancellationToken ct)
    {
        var narrowing = await surfaceFilters.ForAsync<Feature>(
            ctx, FeatureFilterWorld.Key, filter, savedFilterId, ct);
        if (narrowing.Refusal is { } refusal)
        {
            return (null, refusal.ToProblem());
        }

        // A window that is not a box is refused rather than read as no window: the list it was
        // meant to narrow would otherwise come back as every cave the reader may read, under a
        // page that says it shows only those in the map's view.
        // The same refusal, under the same code, as every other route that takes a map window.
        if (WindowProblems.Optional(bbox, out var window) is { } badWindow)
        {
            return (null, badWindow);
        }

        // The filter's conditions narrow the rows this caller may already see, and nothing else:
        // the count, the page window and the broken-row report below are all taken over the
        // composed set, so a filter changes which caves are listed and never what a total says
        // about caves that are not.
        var query = narrowing.Narrowing!.Apply(
            db.Features.AsNoTracking()
                .Include(f => f.Cave)
                .Where(f => f.Kind == FeatureKind.Cave)
                .VisibleTo(ctx, db.Features, db.FeatureSetMembers));

        if (!string.IsNullOrWhiteSpace(tag))
        {
            query = query.Where(f => db.Taggings.Any(tg =>
                tg.FeatureId == f.Id && db.Tags.Any(t => t.Id == tg.TagId && t.Slug == tag)));
        }

        if (caveTypeId is not null)
        {
            query = query.Where(f => f.Cave!.CaveTypeId == caveTypeId);
        }

        if (!string.IsNullOrWhiteSpace(region))
        {
            query = query.Where(CaveListText.RegionContains(region));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(CaveListText.NameOrToponymContains(search));
        }

        if (minLength is not null)
        {
            query = query.Where(f => f.Cave!.SurveyedLength >= minLength);
        }

        // Caves with no position at all, or only the ones that have one. A cave's point is the
        // cache of its main entrance, so a cave with neither is on no map and inside no bounding
        // box — findable here and nowhere else. That used to be a rare accident; a cave imported
        // from a register that publishes no coordinates arrives that way by nature, so there has
        // to be a way to list them and work through them.
        if (unplaced is { } wantUnplaced)
        {
            query = wantUnplaced ? query.Where(f => f.Geom == null) : query.Where(f => f.Geom != null);
        }

        // A cave is in the box when any point of it this caller is shown is — its own, or any of
        // its entrances they may read — each tested where it is shown, snapped when they may not
        // place it, never by its stored one: tested on the stored point, the listing and its total
        // would bisect a hidden position below the protection grid.
        if (window is { } box)
        {
            query = await CaveWindow.NarrowAsync(
                query, db, ctx, box, locationGridMeters, ct);
        }

        return ((query, narrowing.NearestFrom), null);
    }

    private static async Task<Results<Ok<CaveDto>, ProblemHttpResult>> GetAsync(
        Guid id,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IOptions<AccessOptions> accessOptions,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var feature = await CaveFeatureAsync(db.Features.AsNoTracking(), id, ct);
        if (feature is null || !(await access.DecideAsync(ctx, AccessAction.Read, feature, ct)).Allowed)
        {
            // Existence of a cave the caller cannot read is not disclosed.
            return ApiProblems.NotFound("cave.not_found");
        }

        if (feature.Cave is not { } cave)
        {
            // A feature of this kind with no subtype row is not a cave anybody can be shown, and
            // it is nothing the reader can act on either, so it is answered as absent and
            // reported to whoever runs the installation.
            ReportSubtypeless(loggers, [feature.Id]);
            return ApiProblems.NotFound("cave.not_found");
        }

        var exact = (await protection.ExactViewIdsAsync(ctx, [feature.Id], ct)).Contains(feature.Id);
        var parents = await ParentsAsync(db, ctx!, feature.Id, ct);
        await Concurrency.EmitETagAsync(http, db, VersionedTable.Features, feature.Id, ct);
        return TypedResults.Ok(feature.ToDto(cave, exact, accessOptions.Value.LocationGridMeters, parents));
    }

    private static async Task<Results<Ok<CaveSummaryDto>, ProblemHttpResult>> GetSummaryAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        AssociationDisclosure associations,
        IFileAccessTokenService tokens,
        IAccessContextAccessor accessAccessor,
        IOptions<AccessOptions> accessOptions,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var feature = await CaveFeatureAsync(db.Features.AsNoTracking(), id, ct);
        if (feature is null || !(await access.DecideAsync(ctx, AccessAction.Read, feature, ct)).Allowed)
        {
            return ApiProblems.NotFound("cave.not_found");
        }

        if (feature.Cave is not { } cave)
        {
            ReportSubtypeless(loggers, [feature.Id]);
            return ApiProblems.NotFound("cave.not_found");
        }

        var centerlineCount = await db.Centerlines.CountAsync(c => c.CaveFeatureId == id, ct);
        var surveyModelCount = await db.SurveyModels.CountAsync(s => s.CaveFeatureId == id, ct);

        // Counted the same way the list of them is filtered, through both of the rules that
        // filter it, and for the same reason: a number that disagreed with the list would say
        // exactly what the list declined to. That is two separate declinings — a rule written
        // against a document keeps it out for this caller, and a guarded position keeps the
        // pairing back — and a count honouring one of them would still be an announcement of
        // the other.
        var attachmentRows = await (from a in db.Attachments.AsNoTracking()
                                    where a.FeatureId == id
                                    join f in db.StoredFiles.AsNoTracking() on a.FileId equals f.Id
                                    join v in db.DocumentVersions.AsNoTracking() on f.DocumentVersionId equals v.Id
                                    join d in db.Documents.AsNoTracking() on v.DocumentId equals d.Id
                                    select new
                                    {
                                        a.Id,
                                        a.IsPrimary,
                                        a.Caption,
                                        FileId = f.Id,
                                        f.Kind,
                                        Document = d,
                                        HasOwnPosition = f.Geom != null,
                                    })
            .ToListAsync(ct);

        // Every row here names this cave, which the caller was authorised for a few lines
        // above — so reach through the attachment is established, except where the attachment
        // rule says this cave's attachment does not carry its file to this caller.
        var cabinetReach = await DocumentAccessRules.CabinetReachAsync(
            db, ctx!, AccessAction.Read, [.. attachmentRows.Select(r => r.Document.Id)], ct);
        var unreaching = await FileAccessRules.UnreachingFeatureLinksAsync(
            db, ctx!, [.. attachmentRows.Select(r => new FileAccessRules.FeatureLink(r.FileId, id)).Distinct()], ct);
        var readableRows = attachmentRows
            .Where(r => DocumentAccessRules.AllowedByOwnRulesOrAttachment(
                ctx!,
                r.Document,
                AccessAction.Read,
                cabinetReach,
                reachedByAttachment: !unreaching.Contains(new FileAccessRules.FeatureLink(r.FileId, id))))
            .ToList();
        var withheldAttachments = await associations.WithheldIdsAsync(
            ctx,
            [.. readableRows.Select(r => new AssociationCandidate(r.Id, new FeatureAssociation(id, r.HasOwnPosition)))],
            ct);
        var attachmentCount = readableRows.Count - withheldAttachments.Count;

        // Drawn from the rows that survived both filters rather than from the attachment table:
        // a headline picture is the most visible thing a cave has, so one that outlived the
        // caller's read rule would be the loudest possible way to leak it.
        var headlineRow = readableRows.FirstOrDefault(
            r => r.IsPrimary && r.Kind == FileKind.Image && !withheldAttachments.Contains(r.Id));
        var headline = headlineRow is null
            ? null
            : new CaveHeadlinePictureDto(
                headlineRow.Id,
                headlineRow.Document.Id,
                headlineRow.FileId,
                // A derivatives-only token by construction, not by decision: this URL is handed
                // to everybody who may see the cave, and the picture's own bytes are a separate
                // question answered on the file's own route.
                $"/api/v1/files/{headlineRow.FileId}/thumbnail?size=480&token="
                    + Uri.EscapeDataString(tokens.CreateToken(headlineRow.FileId, FileDelivery.DerivativesOnly)),
                headlineRow.Caption);

        // Counted the same way the list of them is filtered, through both of the rules that
        // filter it. A caller who may read this cave but not place it is answered with an empty
        // page when they ask for its trips, because the trips carry their own geometries and
        // listing them would place the cave; a count taken past that rule would tell the same
        // caller exactly how many trips there are above a list showing none of them.
        //
        // Every role counts and each trip counts once: two roles naming this cave on one trip
        // are two ways of saying the trip went there, not two trips.
        var tripLogCount = 0;
        if (!await protection.ShouldRedactLinkAsync(ctx, id, ct))
        {
            var namingTrips = TripRoleLinks.TripIdsNaming(db, id);
            tripLogCount = await db.TripLogs.AsNoTracking()
                .VisibleTo(ctx!, AccessDomain.TripLogs)
                .CountAsync(t => namingTrips.Contains(t.Id), ct);
        }

        var main = await db.CaveEntrances.AsNoTracking()
            .Include(e => e.Feature)
            .FirstOrDefaultAsync(e => e.CaveFeatureId == id && e.IsMain, ct);

        // Not named to somebody a rule on that entrance refuses it to, as the entrance list leaves it out.
        if (main is not null && (await EntranceRights.RefusedIdsAsync(db, access, ctx, [main.Id], ct)).Count > 0)
        {
            main = null;
        }

        var exactIds = await protection.ExactViewIdsAsync(ctx, main is null ? [id] : [id, main.Id], ct);
        var mainDto = main is null
            ? null
            : new CaveMainEntranceDto(
                main.Id,
                main.Feature.Name,
                CaveMapping.MapGeom(main.Feature.Geom, exactIds.Contains(main.Id), accessOptions.Value.LocationGridMeters),
                ApproximateLocation: !exactIds.Contains(main.Id));

        var effective = await access.EffectiveAsync(ctx, feature, ct);
        var caps = new CavePermissionsDto(
            CanWrite: effective.HasFlag(AccessAction.Write),
            CanDelete: effective.HasFlag(AccessAction.Delete),
            CanShare: effective.HasFlag(AccessAction.Share),
            CanManagePermissions: effective.HasFlag(AccessAction.ManagePermissions),
            // The real multi-root decision, not the row-local ACL flag: an ancestor's
            // protection vetoes exact view even when the row itself grants it.
            CanViewExactLocation: exactIds.Contains(id));

        return TypedResults.Ok(new CaveSummaryDto(
            feature.Id, feature.Name ?? string.Empty, cave.EntranceCount,
            centerlineCount, surveyModelCount, attachmentCount, tripLogCount, mainDto, caps,
            headline));
    }

    private static async Task<Results<Created<CaveDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateAsync(
        CaveWriteRequest request,
        SilexGisDbContext db,
        FeatureWriteService writer,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        IOptions<AccessOptions> accessOptions,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!await CavingGroupBindingAllowedAsync(db, ctx, request.CavingGroupId, ct))
        {
            return ApiProblems.Forbidden(CavingGroupBindingRules.ForbiddenCode);
        }

        if (await UnknownCatalogueIdAsync(db, request, ct) is { } unknown)
        {
            return unknown;
        }

        IReadOnlyList<ParentSpec> parents = [];
        var parentFacts = await CreateContext.ParentCreateFactsAsync(
            db, ctx, request.ParentId, request.CavingGroupId, FeatureKind.Cave, ct);
        if (request.ParentId is { } parentId)
        {
            // The parent must exist and be readable by the caller — a body reference must
            // never confirm the existence of rows the caller cannot see.
            if (parentFacts is null)
            {
                return ApiProblems.BadRequest("cave.parent_not_found");
            }

            parents = [new ParentSpec(parentId, IsPrimary: true)];
        }

        // Creation is decided by the walk against that target context, so a Create deny
        // bites and a subtree- or club-scoped Create reaches exactly where it should.
        if (!CreateRules.MayCreate(ctx, AccessDomain.Features, parentFacts
            ?? AccessTargetFacts.ForCreate(null, [], request.CavingGroupId, FeatureKind.Cave)))
        {
            return ApiProblems.Forbidden(CreateRules.ForbiddenCode);
        }

        var feature = new Feature
        {
            OwnerUserId = user.UserId,
            // Safe to set directly on create: the write service recomputes the subtree's
            // effective protection while establishing the hierarchy edges.
            LocationProtected = request.LocationProtected,
        };
        var cave = new Cave();
        feature.Cave = cave;
        request.Apply(feature, cave);

        // In a transaction of its own that takes the hierarchy lock first: a protection switched on
        // above the new row waits for it to commit, or commits before it and is seen.
        await using var hierarchy = await writer.BeginHierarchyWriteAsync(ct);
        try
        {
            // Stamps the cave type and checks the property document against its schema.
            await writer.CreateCaveAsync(feature, cave, parents, ct);
        }
        catch (FeatureWriteException ex)
        {
            return ApiProblems.BadRequest(ex.Code, string.Join("; ", ex.Errors));
        }

        await db.SaveChangesAsync(ct);
        await hierarchy.CommitAsync(ct);
        var parentDtos = await ParentsAsync(db, ctx, feature.Id, ct);
        // The creator owns the row, so the mapping is exact by construction.
        return TypedResults.Created(
            $"/api/v1/caves/{feature.Id}",
            feature.ToDto(cave, exact: true, accessOptions.Value.LocationGridMeters, parentDtos));
    }

    private static async Task<Results<Ok<CaveDto>, UnauthorizedHttpResult, ProblemHttpResult>> UpdateAsync(
        Guid id,
        CaveWriteRequest request,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        FeatureWriteService writer,
        IAccessContextAccessor accessAccessor,
        IOptions<AccessOptions> accessOptions,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var feature = await CaveFeatureAsync(db.Features, id, ct);
        if (feature is null)
        {
            return ApiProblems.NotFound("cave.not_found");
        }

        if (ctx is null || !(await access.DecideAsync(ctx, AccessAction.Write, feature, ct)).Allowed)
        {
            return (await access.DecideAsync(ctx, AccessAction.Read, feature, ct)).Allowed
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("cave.not_found");
        }

        await using var hold = await Concurrency.HoldIfMatchAsync(
            http, db, VersionedTable.Features, feature.Id, ct, required: true,
            hierarchy: request.LocationProtected != feature.LocationProtected);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        if (request.CavingGroupId != feature.CavingGroupId && !await CavingGroupBindingAllowedAsync(db, ctx, request.CavingGroupId, ct))
        {
            return ApiProblems.Forbidden(CavingGroupBindingRules.ForbiddenCode);
        }

        if (feature.Cave is not { } cave)
        {
            // The same answer the read paths give, for the same reason: there is no cave here to
            // change. A write cannot mend the row either — what is missing is a whole row this
            // endpoint has no fields for — so answering it as absent is the honest reply, and the
            // report is what gets it in front of somebody who can repair it.
            ReportSubtypeless(loggers, [feature.Id]);
            return ApiProblems.NotFound("cave.not_found");
        }

        // Write-path protection guard: a caller without exact view only ever saw
        // obfuscated values (null address/registry/notes/altitude), so ignore any change they
        // submit to those fields — a full-replace PUT would otherwise write the
        // obfuscated echo back over the real data.
        if (await UnknownCatalogueIdAsync(db, request, ct) is { } unknown)
        {
            return unknown;
        }

        var exact = (await protection.ExactViewIdsAsync(ctx, [feature.Id], ct)).Contains(feature.Id);
        var preserved = (cave.ClosestAddress, cave.LandRegistryNumber, cave.LocationNotes, cave.Altitude);
        var storedProperties = feature.Properties;

        request.Apply(feature, cave);

        // A request that carries no property document says nothing about it, so the stored one
        // stays. Emptying it instead would erase every club field on the first save from a
        // client that does not edit them, and leave a document the type's schema never saw.
        if (request.Properties is not { ValueKind: JsonValueKind.Object })
        {
            feature.Properties = storedProperties;
        }

        if (!exact)
        {
            (cave.ClosestAddress, cave.LandRegistryNumber, cave.LocationNotes, cave.Altitude) = preserved;
        }

        try
        {
            // The protection flag itself is preserved for non-exact callers: they must not
            // be able to clear the very protection that redacts what they see. Flips go
            // through the write service, which restamps the whole subtree.
            if (exact && request.LocationProtected != feature.LocationProtected)
            {
                await writer.SetLocationProtectedAsync(feature.Id, request.LocationProtected, ct);
            }

            // Every save checks the document it stores, kept or sent, as a create does: it is
            // what stamps the schema version the stored document is said to satisfy.
            await writer.ValidatePropertiesAsync(feature, ct);
        }
        catch (FeatureWriteException ex)
        {
            return ApiProblems.BadRequest(ex.Code, string.Join("; ", ex.Errors));
        }

        await db.SaveChangesAsync(ct);
        await hold.AnswerAsync(ct);
        var parents = await ParentsAsync(db, ctx, feature.Id, ct);
        return TypedResults.Ok(feature.ToDto(cave, exact, accessOptions.Value.LocationGridMeters, parents));
    }

    /// <summary>
    /// A cave type or rock type id that names no catalogue row, as a coded refusal. Both columns
    /// are restricting foreign keys, so without this a stale picker value reaches the database
    /// and comes back as a failed save rather than as something the form can say.
    /// </summary>
    private static async Task<ProblemHttpResult?> UnknownCatalogueIdAsync(
        SilexGisDbContext db, CaveWriteRequest request, CancellationToken ct)
    {
        if (!await db.CaveTypes.AnyAsync(t => t.Id == request.CaveTypeId, ct))
        {
            return ApiProblems.BadRequest(CaveTypeUnknownCode, "The cave type does not exist.");
        }

        if (request.RockTypeId is { } rockTypeId && !await db.RockTypes.AnyAsync(t => t.Id == rockTypeId, ct))
        {
            return ApiProblems.BadRequest(RockTypeUnknownCode, "The rock type does not exist.");
        }

        return null;
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        FeatureWriteService writer,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var feature = await db.Features.AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == id && f.Kind == FeatureKind.Cave, ct);
        if (feature is null)
        {
            return ApiProblems.NotFound("cave.not_found");
        }

        if (ctx is null || !(await access.DecideAsync(ctx, AccessAction.Delete, feature, ct)).Allowed)
        {
            return (await access.DecideAsync(ctx, AccessAction.Read, feature, ct)).Allowed
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("cave.not_found");
        }

        await using var hold = await Concurrency.HoldIfMatchAsync(http, db, VersionedTable.Features, feature.Id, ct);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        // One stamp over the cave and its containment subtree (entrances, centerlines),
        // so a later restore undoes exactly this deletion.
        await writer.SoftDeleteAsync(feature.Id, ct);
        await db.SaveChangesAsync(ct);
        await hold.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Loads the cave aggregate. The subtype row is included and may still come back null: the
    /// include is a left join, and only the other direction of the pair is guaranteed by the
    /// database. Every caller that needs the subtype row checks for it and answers a row without
    /// one as absent — update included, because the fields it takes cannot supply a missing row.
    /// Delete is the one path that still works on such a row, and works without asking: it stamps
    /// the feature, which is the half that is there.
    /// </summary>
    private static Task<Feature?> CaveFeatureAsync(IQueryable<Feature> features, Guid id, CancellationToken ct) =>
        features.Include(f => f.Cave).FirstOrDefaultAsync(f => f.Id == id && f.Kind == FeatureKind.Cave, ct);

    /// <summary>
    /// How many subtype-less rows one listing names before the report stops enumerating them.
    /// An installation that has damaged a great many rows needs to be told that and pointed at
    /// the verifier, not handed a log line proportional to the damage on every page it serves.
    /// </summary>
    private const int SubtypelessReportLimit = 50;

    /// <summary>
    /// Records cave features found without the subtype row that makes them caves. Such a row is
    /// left out of whatever was being answered, and this is what keeps that from being a silent
    /// omission — a listing that quietly hid a broken row would leave nobody with any way to
    /// learn it exists. Warned rather than refused because the reader cannot repair it and the
    /// rest of the archive is perfectly answerable; the integrity verifier reports the same rows
    /// under its own name so an installation can find them without reading logs.
    /// </summary>
    private static void ReportSubtypeless(ILoggerFactory loggers, IReadOnlyList<Guid> featureIds)
    {
        if (featureIds.Count == 0)
        {
            return;
        }

        loggers.CreateLogger(typeof(CaveEndpoints)).LogWarning(
            "Left {Count} feature(s) of kind Cave out of a cave read because the cave subtype row "
            + "is missing: {FeatureIds}. The integrity verifier reports these as subtype_row_missing.",
            featureIds.Count,
            string.Join(", ", featureIds));
    }

    /// <summary>Breadcrumb data: the containment parents the caller may see, primary edge first.</summary>
    private static async Task<IReadOnlyList<CaveParentDto>> ParentsAsync(
        SilexGisDbContext db, AccessContext ctx, Guid featureId, CancellationToken ct)
    {
        var rows = await db.FeatureHierarchyEdges.AsNoTracking()
            .Where(e => e.ChildId == featureId)
            .Join(
                db.Features.VisibleTo(ctx, db.Features, db.FeatureSetMembers),
                e => e.ParentId,
                f => f.Id,
                (e, f) => new { f.Id, f.Name, e.IsPrimary })
            .ToListAsync(ct);
        return [.. rows
            .OrderByDescending(x => x.IsPrimary)
            .ThenBy(x => x.Name, StringComparer.Ordinal)
            .Select(x => new CaveParentDto(x.Id, x.Name, x.IsPrimary))];
    }

    private static async Task<bool> CavingGroupBindingAllowedAsync(
        SilexGisDbContext db, AccessContext ctx, Guid? cavingGroupId, CancellationToken ct)
    {
        if (cavingGroupId is null || ctx.IsFullAdmin)
        {
            return cavingGroupId is null || await db.CavingGroups.AnyAsync(t => t.Id == cavingGroupId, ct);
        }

        return CavingGroupBindingRules.MayBind(ctx, AccessDomain.Features, cavingGroupId.Value);
    }

    private const string ProximitySort = "proximity";

    // Every arm carries a secondary key on the id. None of the sortable columns is unique, and
    // PostgreSQL is free to return tied rows in any order it likes between one query and the next,
    // so without a tiebreaker a paged caller sees some rows twice and never sees others. Region and
    // depth are the worst of them — there ties are the norm rather than the exception — and the
    // updatedAt fallback ties routinely after an import, which stamps many rows in one transaction.
    private static IQueryable<Feature> ApplySort(IQueryable<Feature> query, string? sort) =>
        sort switch
        {
            "name" => query.OrderBy(f => f.Name).ThenBy(f => f.Id),
            "-name" => query.OrderByDescending(f => f.Name).ThenByDescending(f => f.Id),
            "surveyedLength" => query.OrderBy(f => f.Cave!.SurveyedLength).ThenBy(f => f.Id),
            "-surveyedLength" => query.OrderByDescending(f => f.Cave!.SurveyedLength).ThenByDescending(f => f.Id),
            "depth" => query.OrderBy(f => f.Cave!.Depth).ThenBy(f => f.Id),
            "-depth" => query.OrderByDescending(f => f.Cave!.Depth).ThenByDescending(f => f.Id),
            // A blank region sorts with the caves that record none, so they stand together at one end.
            "region" => query.OrderBy(f => string.IsNullOrWhiteSpace(f.Cave!.Region) ? null : f.Cave.Region).ThenBy(f => f.Id),
            "-region" => query.OrderByDescending(f => string.IsNullOrWhiteSpace(f.Cave!.Region) ? null : f.Cave.Region).ThenByDescending(f => f.Id),
            "updatedAt" => query.OrderBy(f => f.UpdatedAt).ThenBy(f => f.Id),
            "-updatedAt" or null or "" => query.OrderByDescending(f => f.UpdatedAt).ThenByDescending(f => f.Id),
            _ => query.OrderByDescending(f => f.UpdatedAt).ThenByDescending(f => f.Id),
        };
}
