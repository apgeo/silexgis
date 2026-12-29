// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Me;

/// <summary>What sort of thing of the caller's is withheld from them.</summary>
public enum WithheldLayerKind
{
    /// <summary>A vector layer read from an uploaded file.</summary>
    VectorLayer = 0,

    /// <summary>A map or a map sheet.</summary>
    Map = 1,
}

/// <summary>
/// One layer or map of the caller's own that they are not shown, because it is tied to a cave they
/// may not see or place.
/// </summary>
/// <remarks>
/// Nothing here may tell which cave, and the row's own fields would: its title is usually the cave's
/// name, its extent is where the cave is, its size and its description say which one. So it carries
/// the kind and the day it was made, by which its owner knows what they uploaded, and nothing else.
/// </remarks>
/// <param name="Id">What to delete it by. It opens nothing: every other address answers it as absent.</param>
/// <param name="Kind">A vector layer or a map.</param>
/// <param name="UploadedOn">The day it was made (UTC).</param>
/// <param name="CanDelete">Whether the caller may delete it.</param>
public sealed record WithheldLayerDto(Guid Id, WithheldLayerKind Kind, DateOnly UploadedOn, bool CanDelete);

/// <summary>
/// The caller's own layers and maps that are tied to a cave closed to them. Such a row is answered
/// everywhere else as one that does not exist, its owner included; without this its owner could
/// neither find out that it is still there nor be rid of it. Untying it stays with whoever may see the
/// cave, and with an administrator.
/// </summary>
public static class MeWithheldLayerEndpoints
{
    /// <summary>No such row, or it is not the caller's, or it is not withheld from them: one answer.</summary>
    public const string NotFoundCode = "withheld_layer.not_found";

    public static RouteGroupBuilder MapMeWithheldLayerEndpoints(this RouteGroupBuilder api)
    {
        var layers = api.MapGroup("/me/withheld-layers").WithTags("Me");
        layers.MapGet("/", ListAsync)
            .WithSummary("The caller's own layers and maps tied to a cave they may not see: kind and day only.");
        layers.MapDelete("/{id:guid}", DeleteAsync)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Deletes one of them.");
        return api;
    }

    private static async Task<Results<Ok<List<WithheldLayerDto>>, UnauthorizedHttpResult>> ListAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var geofiles = await GeofileReads.WithheldFromOwnerAsync(db, protection, ctx, ct);
        var maps = await GeoreferencedMapReads.WithheldFromOwnerAsync(db, protection, ctx, ct);

        // A row a rule written on it keeps from its owner is theirs to be told of no more than any
        // other: the tie is what this answers for.
        async Task<List<WithheldLayerDto>> LinesAsync<T>(List<T> rows, WithheldLayerKind kind, AccessDomain domain)
            where T : IProtectedEntity, ITimestamped
        {
            var facts = await access.FactsOfManyAsync([.. rows.Cast<IProtectedEntity>()], ct);
            return
            [
                .. rows
                    .Where(r => AccessEvaluator.Decide(ctx, domain, AccessAction.Read, facts[r.Id]).Allowed)
                    .Select(r => new WithheldLayerDto(
                        r.Id,
                        kind,
                        DateOnly.FromDateTime(r.CreatedAt.UtcDateTime),
                        AccessEvaluator.Decide(ctx, domain, AccessAction.Delete, facts[r.Id]).Allowed)),
            ];
        }

        List<WithheldLayerDto> lines =
        [
            .. await LinesAsync(geofiles, WithheldLayerKind.VectorLayer, AccessDomain.Geofiles),
            .. await LinesAsync(maps, WithheldLayerKind.Map, AccessDomain.GeoreferencedMaps),
        ];
        return TypedResults.Ok(lines.OrderByDescending(l => l.UploadedOn).ThenBy(l => l.Id).ToList());
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DeleteAsync(
        Guid id,
        SilexGisDbContext db,
        FeatureProtection protection,
        DocumentWriteService documents,
        IFileStore fileStore,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var geofile = await GeofileReads.FindWithheldFromOwnerAsync(db, protection, ctx, id, ct);
        var map = geofile is null ? await GeoreferencedMapReads.FindWithheldFromOwnerAsync(db, protection, ctx, id, ct) : null;
        IProtectedEntity? row = geofile is not null ? geofile : map;
        if (row is null || !(await access.DecideAsync(ctx, AccessAction.Read, row, ct)).Allowed)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (!(await access.DecideAsync(ctx, AccessAction.Delete, row, ct)).Allowed)
        {
            return ApiProblems.Forbidden();
        }

        if (geofile is not null)
        {
            await LayerRemoval.RemoveGeofileAsync(db, documents, fileStore, geofile, ct);
        }
        else
        {
            await LayerRemoval.RemoveMapAsync(db, map!, ct);
        }

        return TypedResults.NoContent();
    }
}
