// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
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
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Caves;

/// <summary>One entrance of a cave, its position as the caller may see it.</summary>
/// <remarks>
/// <c>Version</c> is filled on the rows of a cave's entrance listing: the entity tag of the
/// entrance's feature row, which is what an entrance edit or delete is checked against, so an
/// edit opened from a row sends it as <c>If-Match</c> without a read of its own. Answers about one
/// entrance leave it empty and carry the version in their <c>ETag</c> header.
/// <para>
/// <c>CanEdit</c> and <c>CanDelete</c> are filled on the same rows: what the caller may do with this
/// entrance, which is the cave's answer unless a rule was written on the entrance itself.
/// <c>CaveId</c> is empty only for somebody who holds the entrance and may not read its cave.
/// </para>
/// </remarks>
public sealed record EntranceDto(
    Guid Id,
    Guid? CaveId,
    string? Name,
    long EntranceTypeId,
    bool IsMain,
    GeoJsonPoint Geom,
    decimal? Altitude,
    string? Description,
    PositionQuality PositionQuality,
    DateOnly? SurveyedAt,
    bool ApproximateLocation,
    string? Version = null,
    bool? CanEdit = null,
    bool? CanDelete = null);

public sealed record EntranceWriteRequest(
    string? Name,
    long EntranceTypeId,
    bool IsMain,
    GeoJsonPoint Geom,
    decimal? Altitude,
    string? Description,
    PositionQuality PositionQuality,
    DateOnly? SurveyedAt);

public sealed class EntranceWriteRequestValidator : AbstractValidator<EntranceWriteRequest>
{
    public EntranceWriteRequestValidator()
    {
        RuleFor(x => x.Name).MaximumLength(100);
        RuleFor(x => x.Description).MaximumLength(2000);
        RuleFor(x => x.EntranceTypeId).GreaterThan(0);
        RuleFor(x => x.PositionQuality).IsInEnum();
        RuleFor(x => x.Altitude).InclusiveBetween(CaveMetricLimits.MinAltitude, CaveMetricLimits.MaxAltitude);
        RuleFor(x => x.Geom).NotNull();
        RuleFor(x => x.Geom.Type).Equal("Point").When(x => x.Geom is not null);
        RuleFor(x => x.Geom.Coordinates).Must(c => c is { Length: 2 or 3 })
            .WithMessage("Coordinates must be [longitude, latitude] or [longitude, latitude, altitude].")
            .When(x => x.Geom is not null);
        RuleFor(x => x.Geom.Coordinates[0]).InclusiveBetween(-180, 180)
            .When(x => x.Geom?.Coordinates is { Length: >= 2 });
        RuleFor(x => x.Geom.Coordinates[1]).InclusiveBetween(-90, 90)
            .When(x => x.Geom?.Coordinates is { Length: >= 2 });
    }
}

/// <summary>
/// Entrances are features: the feature row carries the name, the description and the
/// entrance point (a PointZ whose Z mirrors the altitude), the subtype row the
/// entrance-specific attributes. An entrance is a child of its cave: every operation here is
/// authorized against the cave, except that a rule written on the entrance itself decides who
/// may read, edit and delete that one (<see cref="EntranceRights"/>). Every change to the entrance
/// set goes through the feature write service, which owns the cave's derived mirror (entrance
/// count and representative point).
/// </summary>
public static class EntranceEndpoints
{
    public static RouteGroupBuilder MapEntranceEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/caves/{caveId:guid}/entrances", ListAsync)
            .WithTags("CaveEntrances")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Entrances of a cave; coordinates obfuscated without ViewExactLocation.");
        api.MapPost("/caves/{caveId:guid}/entrances", CreateAsync)
            .WithValidation<EntranceWriteRequest>()
            .WithTags("CaveEntrances")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Adds an entrance (Write on the cave).");
        api.MapPut("/cave-entrances/{id:guid}", UpdateAsync)
            .WithValidation<EntranceWriteRequest>()
            .WithTags("CaveEntrances")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .WithSummary("Updates an entrance (a rule on the entrance decides, else Write on the cave; the main one's place and role also need the cave).");
        api.MapDelete("/cave-entrances/{id:guid}", DeleteAsync)
            .WithTags("CaveEntrances")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .WithSummary("Deletes an entrance (a rule on the entrance decides, else Write on the cave; the main one also needs the cave).");

        return api;
    }

    private static async Task<Results<Ok<List<EntranceDto>>, ProblemHttpResult>> ListAsync(
        Guid caveId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IOptions<AccessOptions> accessOptions,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var cave = await db.Features.AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == caveId && f.Kind == FeatureKind.Cave, ct);
        if (cave is null || !(await access.DecideAsync(ctx, AccessAction.Read, cave, ct)).Allowed)
        {
            return ApiProblems.NotFound("cave.not_found");
        }

        // Readability is decided on the cave, less what an entrance's own rule refuses (see
        // CavePartReads). The rows and their
        // versions come from one snapshot: read apart, an edit landing between them would pair an
        // entrance's older values with its newer version, and an edit opened from that row would be
        // taken over the change it never saw.
        await using var snapshot = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead, ct);
        var rows = await CavePartReads.EntrancesAsync(db, access, ctx, caveId, ct);

        List<Guid> ids = [.. rows.Select(e => e.Id)];
        var versions = await ConcurrencySql.VersionsAsync(db, VersionedTable.Features, ids, ct);
        var exact = await protection.ExactViewIdsAsync(ctx, ids, ct);
        var rights = await EntranceRights.InCaveAsync(access, ctx, cave, rows, ct);
        await snapshot.CommitAsync(ct);
        return TypedResults.Ok(rows
            .Select(e => ToDto(e.Feature, e, exact.Contains(e.Id), accessOptions.Value.LocationGridMeters) with
            {
                Version = versions.TryGetValue(e.Id, out var version) ? Concurrency.ETagOf(version) : null,
                CanEdit = rights[e.Id].Edit,
                CanDelete = rights[e.Id].Delete,
            })
            .ToList());
    }

    private static async Task<Results<Created<EntranceDto>, ProblemHttpResult>> CreateAsync(
        Guid caveId,
        EntranceWriteRequest request,
        SilexGisDbContext db,
        FeatureWriteService writer,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IOptions<AccessOptions> accessOptions,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        // Read and Write on the cave, and the main entrance only for a caller shown where the cave
        // is: the one rule every path that adds an entrance asks.
        var decision = await EntranceCreateGate.DecideAsync(db, access, protection, ctx, caveId, request.IsMain, ct);
        switch (decision.Refusal)
        {
            case EntranceCreateRefusal.CaveNotFound:
                return ApiProblems.NotFound("cave.not_found");
            case EntranceCreateRefusal.CaveWriteRequired:
                return ApiProblems.Forbidden();
            case EntranceCreateRefusal.LocationForbidden:
                return ApiProblems.Forbidden(
                    "entrance.location_forbidden",
                    "You may not place the main entrance of a cave whose exact location is withheld from you.");
        }

        var altitude = AltitudeOf(request);
        var feature = new Feature
        {
            Name = request.Name,
            Description = request.Description,
            Geom = ToPoint(request.Geom, altitude),
        };
        var entrance = new CaveEntrance
        {
            CaveFeatureId = caveId,
            EntranceTypeId = request.EntranceTypeId,
            IsMain = decision.BecomesMain(request.IsMain),
            Altitude = altitude,
            PositionQuality = request.PositionQuality,
            SurveyedAt = request.SurveyedAt,
        };

        // In a transaction of its own that takes the hierarchy lock first: a protection switched on
        // above the new row waits for it to commit, or commits before it and is seen.
        await using var hierarchy = await writer.BeginHierarchyWriteAsync(ct);
        try
        {
            // Owner and caving-group binding default from the cave in the write service, and
            // read visibility cascades from it: an entrance is never more (or less) visible
            // than the cave it belongs to.
            await writer.CreateEntranceAsync(feature, entrance, ct);
            if (entrance.IsMain)
            {
                await writer.SetMainEntranceAsync(caveId, feature.Id, ct);
            }
        }
        catch (FeatureWriteException ex)
        {
            return ApiProblems.BadRequest(ex.Code, string.Join("; ", ex.Errors));
        }

        await db.SaveChangesAsync(ct);
        await hierarchy.CommitAsync(ct);

        // Adding a further entrance is unrestricted even for callers without exact-location
        // access: the coordinates are theirs, so echoing them back discloses nothing. The main
        // entrance is the exception, and it is refused above — that one is the cave's own point
        // rather than a row beside it.
        return TypedResults.Created(
            $"/api/v1/cave-entrances/{feature.Id}",
            ToDto(feature, entrance, exact: true, accessOptions.Value.LocationGridMeters));
    }

    private static async Task<Results<Ok<EntranceDto>, ProblemHttpResult>> UpdateAsync(
        Guid id,
        EntranceWriteRequest request,
        HttpContext http,
        SilexGisDbContext db,
        FeatureWriteService writer,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IOptions<AccessOptions> accessOptions,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var entrance = await db.CaveEntrances.Include(e => e.Feature).FirstOrDefaultAsync(e => e.Id == id, ct);
        var cave = entrance is null
            ? null
            : await db.Features.FirstOrDefaultAsync(f => f.Id == entrance.CaveFeatureId, ct);
        if (entrance is null || cave is null
            || !(await EntranceRights.DecideAsync(access, ctx, AccessAction.Read, entrance.Feature, cave, ct: ct)).Allowed)
        {
            return ApiProblems.NotFound("entrance.not_found");
        }

        var right = await EntranceRights.DecideAsync(access, ctx, AccessAction.Write, entrance.Feature, cave, ct: ct);
        if (!right.Allowed)
        {
            return ApiProblems.Forbidden();
        }

        // The feature row is the aggregate's version token — one ETag for name, geometry and
        // the entrance attributes alike. The cave is taken first: this write refreshes the cave's
        // point, and a write on the cave restamps its entrances, so both take the cave first.
        await using var hold = await Concurrency.HoldIfMatchAsync(
            http, db, VersionedTable.Features, entrance.Id, ct, containerId: cave.Id);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        var canViewExact = (await protection.ExactViewIdsAsync(ctx, [entrance.Id], ct)).Contains(entrance.Id);
        var feature = entrance.Feature;

        // Somebody given the entrance alone edits what is the entrance's own. Which entrance is the
        // main one, and where the main one stands, is where the cave is drawn.
        if (right.EntranceOnly
            && (request.IsMain != entrance.IsMain
                || (entrance.IsMain && canViewExact && MovesPoint(feature, entrance, request))))
        {
            return EntranceRefusals.CaveWriteRequired();
        }

        feature.Name = request.Name;
        feature.Description = request.Description;
        entrance.EntranceTypeId = request.EntranceTypeId;
        entrance.SurveyedAt = request.SurveyedAt;

        // Write-path protection guard: an editor without exact-location access is shown only
        // snapped coordinates, no altitude and an unknown position quality, so a normal save
        // must not write that obfuscated echo back over the precise stored values.
        if (canViewExact)
        {
            entrance.Altitude = AltitudeOf(request);
            entrance.PositionQuality = request.PositionQuality;
            feature.Geom = ToPoint(request.Geom, entrance.Altitude);
        }

        if (request.IsMain && !entrance.IsMain)
        {
            // Promoting an entrance moves the cave's own point onto it, so it is a write to the
            // cave's location and is refused for the same reason a create of the main one is.
            // Without this the two permitted halves compose into the thing neither is allowed to
            // be: add a further entrance at a position of your choosing — allowed, the coordinates
            // are yours — and then promote it, and a cave you may not be shown has been moved
            // wherever you like. The guard above this one does not catch it, because promotion
            // writes no coordinate itself; it only changes which existing row the cave points at.
            if (!canViewExact)
            {
                return ApiProblems.Forbidden(
                    "entrance.location_forbidden",
                    "You may not make this the main entrance of a cave whose exact location is withheld from you.");
            }

            // Promotion demotes the previous main entrance and refreshes the cave's mirror.
            await writer.SetMainEntranceAsync(cave.Id, entrance.Id, ct);
        }
        else
        {
            entrance.IsMain = request.IsMain;
            await writer.SyncCaveMirrorAsync(cave.Id, ct);
        }

        await db.SaveChangesAsync(ct);
        // The version is the feature row's, which the feature's own read hands out; filed there, it is
        // the one the next write on the feature carries. Filed under this route's path instead, no
        // read would ever replace it, and the first change made anywhere else would leave every later
        // save here refused as stale.
        await hold.AnswerAsync(ct, $"/api/v1/features/{entrance.Id}");

        // Mask the response to the caller's own view (mirrors the list rule): after the guard
        // restored the precise stored values, returning them exact would leak them.
        var caveReadable = (await access.DecideAsync(ctx, AccessAction.Read, cave, ct)).Allowed;
        return TypedResults.Ok(ToDto(
            feature, entrance, canViewExact, accessOptions.Value.LocationGridMeters, caveReadable));
    }

    /// <summary>Whether the save would put the entrance's point or its altitude anywhere but where they are.</summary>
    private static bool MovesPoint(Feature feature, CaveEntrance entrance, EntranceWriteRequest request) =>
        feature.Geom is not Point stored
        || stored.X != request.Geom.Coordinates[0]
        || stored.Y != request.Geom.Coordinates[1]
        || entrance.Altitude != AltitudeOf(request);

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id,
        HttpContext http,
        SilexGisDbContext db,
        FeatureWriteService writer,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);

        // Deliberately untracked: the soft delete stamps the rows in the database, and a
        // tracked copy still carrying the pre-delete state would make the cave mirror below
        // count this entrance as present.
        var entrance = await db.CaveEntrances.AsNoTracking().Include(e => e.Feature)
            .FirstOrDefaultAsync(e => e.Id == id, ct);
        var cave = entrance is null
            ? null
            : await db.Features.FirstOrDefaultAsync(f => f.Id == entrance.CaveFeatureId, ct);
        if (entrance is null || cave is null
            || !(await EntranceRights.DecideAsync(access, ctx, AccessAction.Read, entrance.Feature, cave, ct: ct)).Allowed)
        {
            return ApiProblems.NotFound("entrance.not_found");
        }

        var right = await EntranceRights.DecideAsync(access, ctx, AccessAction.Delete, entrance.Feature, cave, ct: ct);
        if (!right.Allowed)
        {
            return ApiProblems.Forbidden();
        }

        // Deleting the main entrance hands the role on and moves the cave.
        if (entrance.IsMain && right.EntranceOnly)
        {
            return EntranceRefusals.CaveWriteRequired();
        }

        await using var hold = await Concurrency.HoldIfMatchAsync(
            http, db, VersionedTable.Features, entrance.Id, ct, containerId: cave.Id);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        // The same rule as the uniform feature address: soft delete, then the cave's mirror.
        await writer.DeleteFeatureAsync(entrance.Id, ct);
        await db.SaveChangesAsync(ct);
        await hold.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>Altitude as given, or lifted from the body's third coordinate.</summary>
    private static decimal? AltitudeOf(EntranceWriteRequest request) =>
        request.Altitude
        ?? (request.Geom.Coordinates.Length == 3 ? (decimal)request.Geom.Coordinates[2] : null);

    /// <summary>
    /// The entrance point as stored on the feature row: Z mirrors the altitude whenever one
    /// is known, so the map payload and the attribute agree without a second lookup.
    /// </summary>
    private static Point ToPoint(GeoJsonPoint geom, decimal? altitude)
    {
        double x = geom.Coordinates[0];
        double y = geom.Coordinates[1];
        Coordinate coordinate = altitude is null ? new Coordinate(x, y) : new CoordinateZ(x, y, (double)altitude.Value);
        return new Point(coordinate) { SRID = 4326 };
    }

    // Entrance features always carry a point geometry (enforced by the write service and a
    // database check constraint), so the cast is total.
    internal static EntranceDto ToDto(
        Feature feature, CaveEntrance entrance, bool exact, double gridMeters, bool caveReadable = true)
    {
        var point = (Point)feature.Geom!;
        return new EntranceDto(
            feature.Id,
            caveReadable ? entrance.CaveFeatureId : null,
            feature.Name,
            entrance.EntranceTypeId,
            entrance.IsMain,
            GeoJsonPoint.From(exact ? point : LocationProtection.Snap(point, gridMeters)),
            exact ? entrance.Altitude : null,
            feature.Description,
            exact ? entrance.PositionQuality : PositionQuality.Unknown,
            entrance.SurveyedAt,
            ApproximateLocation: !exact);
    }
}
