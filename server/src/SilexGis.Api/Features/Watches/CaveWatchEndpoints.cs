// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Watches;

/// <summary>
/// Watching a cave: a person asks to be told when the cave's map is updated.
///
/// <para>
/// <b>A watch gives nothing by itself.</b> The only question asked is whether the caller reads the
/// cave; whether a notice is sent, and whether the reader is then shown anything, is decided again
/// at that moment by the sender and by the inbox. So a reader kept from a cave's position may watch
/// it — and learns nothing more by doing so than the cave's page already told them.
/// </para>
/// <para>
/// <b>A cave the caller cannot read is answered as a cave that does not exist</b>, on all three
/// routes, writing nothing: a watch must not become a way to learn that a hidden cave is there.
/// </para>
/// <para>
/// <b>A person's watches are their own.</b> Every route answers the caller's own row only; no route
/// lists who watches a cave or counts them. The rows go with the account and with the cave, and are
/// in the account's data export.
/// </para>
/// </summary>
public static class CaveWatchEndpoints
{
    public static RouteGroupBuilder MapCaveWatchEndpoints(this RouteGroupBuilder api)
    {
        const string Route = "/caves/{caveId:guid}/watch";

        api.MapGet(Route, GetAsync).WithTags("Caves")
            .WithSummary("Whether the caller watches the cave. A cave the caller cannot read answers as absent.");
        api.MapPut(Route, WatchAsync).WithTags("Caves")
            .WithSummary("Watch the cave: the caller is told when its map is updated. Repeating it changes nothing.");
        api.MapDelete(Route, StopAsync).WithTags("Caves")
            .WithSummary("Stop watching the cave. Stopping a watch that is not there answers the same.");

        return api;
    }

    private static async Task<Results<Ok<CaveWatchDto>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        Guid caveId,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!await ReadsCaveAsync(db, access, ctx, caveId, ct))
        {
            return ApiProblems.NotFound("cave.not_found");
        }

        var watching = await db.CaveWatches.AsNoTracking()
            .AnyAsync(w => w.UserId == ctx.UserId && w.CaveFeatureId == caveId, ct);
        return TypedResults.Ok(new CaveWatchDto(watching));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> WatchAsync(
        Guid caveId,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!await ReadsCaveAsync(db, access, ctx, caveId, ct))
        {
            return ApiProblems.NotFound("cave.not_found");
        }

        if (await db.CaveWatches.AnyAsync(w => w.UserId == ctx.UserId && w.CaveFeatureId == caveId, ct))
        {
            return TypedResults.NoContent();
        }

        db.CaveWatches.Add(new CaveWatch
        {
            UserId = ctx.UserId,
            CaveFeatureId = caveId,
            CreatedAt = clock.GetUtcNow(),
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A second click that arrived first: the row the caller asked for is there either way.
        }

        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> StopAsync(
        Guid caveId,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!await ReadsCaveAsync(db, access, ctx, caveId, ct))
        {
            return ApiProblems.NotFound("cave.not_found");
        }

        await db.CaveWatches
            .Where(w => w.UserId == ctx.UserId && w.CaveFeatureId == caveId)
            .ExecuteDeleteAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// The caves' ordinary read gate: a cave, not in the bin, that the caller may read. Nothing
    /// about its position is asked — a watch reveals nothing the cave's page does not.
    /// </summary>
    private static async Task<bool> ReadsCaveAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, Guid caveId, CancellationToken ct)
    {
        var feature = await db.Features.AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == caveId && f.Kind == FeatureKind.Cave, ct);
        return feature is not null && (await access.DecideAsync(ctx, AccessAction.Read, feature, ct)).Allowed;
    }
}
