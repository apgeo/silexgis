// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Statistics;

namespace SilexGis.Api.Features.Statistics;

/// <param name="AreaId">Answer for one karst area, by the declared containment chain.</param>
/// <param name="CaveId">Answer for one cave.</param>
/// <param name="CavingGroupId">Answer for one caving group: the caves filed under it and the trips
/// it organised.</param>
public sealed record RegistryTimelineRequest(
    [property: FromQuery(Name = "areaId")] Guid? AreaId,
    [property: FromQuery(Name = "caveId")] Guid? CaveId,
    [property: FromQuery(Name = "cavingGroupId")] Guid? CavingGroupId);

public sealed class RegistryTimelineRequestValidator : AbstractValidator<RegistryTimelineRequest>
{
    public RegistryTimelineRequestValidator() =>
        RuleFor(x => x)
            .Must(x => new[] { x.AreaId, x.CaveId, x.CavingGroupId }.Count(id => id is not null) <= 1)
            .WithMessage("Name at most one of areaId, caveId and cavingGroupId.");
}

/// <summary>
/// Exploration over time, over the caves, trips and surveys the caller may read.
/// </summary>
/// <remarks>
/// No right of its own, like the other registry statistics: what can be refused is the scope, and
/// each kind is refused the way the figures already published for it are. An area that may not be
/// read or placed is one that does not exist; so is a cave that may not be read; a cave that may be
/// read and not placed answers empty, as the list of its trips does; a group follows the right to
/// read groups.
/// </remarks>
public static class RegistryTimelineEndpoints
{
    public static RouteGroupBuilder MapRegistryTimelineEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/stats/registry/timeline", TimelineAsync)
            .WithTags("Statistics")
            .WithValidation<RegistryTimelineRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary(
                "Caves by year of discovery and of registration, trips and depth reached per year, and "
                + "passage by survey date, over what the caller may read.");
        return api;
    }

    private static async Task<Results<Ok<RegistryTimeline>, UnauthorizedHttpResult, ProblemHttpResult>> TimelineAsync(
        [AsParameters] RegistryTimelineRequest request,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        FeatureProtection protection,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var trips = db.TripLogs.AsNoTracking().VisibleTo(ctx, AccessDomain.TripLogs);

        if (request.AreaId is { } areaId)
        {
            if (await StudyAreaGate.RefusalAsync(protection, ctx, areaId, ct) is { } refusal)
            {
                return refusal;
            }

            // The trip list's own answer to "trips in this area": the ones naming it or something
            // inside it that the caller may place.
            var within = await TripAreaReach.WithinAsync(db, ctx, [areaId], ct) ?? [];
            var naming = TripRoleLinks.TripIdsNamingAny(db, within);
            trips = trips.Where(t => naming.Contains(t.Id));
        }

        if (request.CaveId is { } caveId)
        {
            var readable = await db.Features.AsNoTracking()
                .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
                .AnyAsync(f => f.Id == caveId && f.Kind == FeatureKind.Cave, ct);
            if (!readable)
            {
                return ApiProblems.NotFound("feature.not_found");
            }

            // Trips carry positions of their own, so counting them beside a name places the cave.
            if (await protection.ShouldRedactLinkAsync(ctx, caveId, ct))
            {
                trips = trips.Where(_ => false);
            }
            else
            {
                var naming = TripRoleLinks.TripIdsNaming(db, caveId);
                trips = trips.Where(t => naming.Contains(t.Id));
            }
        }

        if (request.CavingGroupId is { } groupId)
        {
            var mayRead = AccessEvaluator.Decide(
                ctx, AccessDomain.CavingGroups, AccessAction.Read, new AccessTargetFacts { ObjectId = groupId }).Allowed;
            if (!mayRead)
            {
                return ApiProblems.Forbidden("access.forbidden");
            }

            if (!await db.CavingGroups.AsNoTracking().AnyAsync(g => g.Id == groupId, ct))
            {
                return ApiProblems.NotFound("caving_group.not_found");
            }

            // The group that ran the trip and not the one it is shared with, as in that group's own
            // totals.
            trips = trips.Where(t => t.OrganizingCavingGroupId == groupId);
        }

        return TypedResults.Ok(await RegistryTimelineQuery.ComputeAsync(
            db,
            ctx,
            new RegistryTimelineScope(request.AreaId, request.CaveId, request.CavingGroupId),
            trips,
            DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime),
            ct));
    }
}
