// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Data;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Data;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// The entrance and lead stations of a linked repository's survey, and binding them: to an entrance
/// of the cave or a continuation point the caller may place, or to one made at the station.
/// </summary>
/// <remarks>
/// <para>
/// In order: the link's floor and See to read, Edit to act; then each act asks what the features'
/// own routes ask. No answer but one carries a coordinate — a station's place reaches a new entrance
/// or point only inside the database.
/// </para>
/// <para>
/// Binding moves nothing: a station bound to an entrance placed elsewhere leaves the entrance where
/// the register has it. Moving it there is an act of its own, whose preview is the one answer with
/// two positions, for somebody who may edit and exactly place that entrance.
/// </para>
/// </remarks>
internal static class PipelineDataStationEndpoints
{
    internal static RouteGroupBuilder MapPipelineDataStationEndpoints(this RouteGroupBuilder api)
    {
        var data = api.MapGroup("/pipeline-projects/{id:guid}/data")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        data.MapGet("/stations", StationsAsync)
            .WithName("listPipelineDataStations")
            .WithValidation<PipelineDataStationsQuery>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("A page of the survey's entrance or lead stations and of the leads drawn on its maps, with the nearest thing of the register the caller may place and the distances in whole metres — never a coordinate.");
        data.MapPut("/stations/{bindingId:guid}", StationActAsync)
            .WithName("actOnPipelineDataStation")
            .WithValidation<PipelineDataStationActRequest>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Binds a station to an entrance or a continuation point, makes one at the station first, ignores it, unbinds it or opens it again. Nothing is moved.");
        data.MapGet("/stations/{bindingId:guid}/move", MovePreviewAsync)
            .WithName("previewPipelineDataStationMove")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Where the entrance a station is bound to is and where the survey has it, for somebody who may edit and exactly place the entrance (and the cave, for its main one). Changes nothing.");
        data.MapPut("/stations/{bindingId:guid}/move", MoveAsync)
            .WithName("movePipelineDataStationEntrance")
            .WithValidation<PipelineDataStationMoveRequest>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Moves the entrance a station is bound to to the station's place, as an edit of the entrance by the caller. Refused when either place changed since the preview, and when they are far apart until that is confirmed.");
        data.MapPost("/stations/source", SourceAsync)
            .WithName("takePipelineDataStationsFrom")
            .WithValidation<PipelineDataStationSourceRequest>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Takes a target's station evidence from another of its published models; with preview, says how many bound stations that model does not have and changes nothing.");
        return api;
    }

    private static async Task<Results<Ok<PagedResult<StationEvidenceDto>>, UnauthorizedHttpResult, ProblemHttpResult>> StationsAsync(
        Guid id,
        [AsParameters] PipelineDataStationsQuery query,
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

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.See, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        if (KindOf(query.Kind) is not { } kind)
        {
            return ApiProblems.BadRequest(DataOutCodes.Data.KindRequired, "Say whether the entrances or the leads are listed.");
        }

        var project = found.Value!;
        var rows = db.PipelineStationBindings.AsNoTracking().Where(b => b.PipelineProjectId == project.Id && b.Kind == kind);
        if (query.Target is { } target)
        {
            rows = rows.Where(b => b.TargetId == target);
        }

        rows = query.State switch
        {
            "open" => rows.Where(b => b.State == PipelineEvidenceState.Open && b.Present),
            "bound" => rows.Where(b => b.State == PipelineEvidenceState.Bound),
            "ignored" => rows.Where(b => b.State == PipelineEvidenceState.Ignored),
            "gone" => rows.Where(b => !b.Present),
            _ => rows,
        };
        var (page, pageSize) = Paging.Normalize(query.Page, query.PageSize);
        var total = await rows.CountAsync(ct);
        var items = await rows
            .OrderBy(b => b.State).ThenBy(b => b.TargetId).ThenBy(b => b.StationName).ThenBy(b => b.Id)
            .Skip(Paging.Offset(page, pageSize)).Take(pageSize)
            .ToListAsync(ct);
        var answered = await ToDtosAsync(db, access, protection, ctx, project, items, ct);
        return TypedResults.Ok(new PagedResult<StationEvidenceDto>(answered, page, pageSize, total));
    }

    private static async Task<Results<Ok<StationEvidenceDto>, UnauthorizedHttpResult, ProblemHttpResult>> StationActAsync(
        Guid id,
        Guid bindingId,
        PipelineDataStationActRequest request,
        SilexGisDbContext db,
        FeatureWriteService writer,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Edit, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var project = found.Value!;
        var act = PipelineDataBindingEndpoints.ActOf(request.Action);
        var mayCreateFeature = act == SurveyAct.Create && await MayCreateLeadAsync(db, ctx, project, bindingId, ct);
        var refused = await StationBindings.ActAsync(
            db, writer, access, protection, ctx, project, bindingId, act, request.FeatureId, request.Name,
            request.ConfirmFar ?? false, mayCreateFeature, clock.GetUtcNow(), ct);
        if (refused is not null)
        {
            return await PipelineDataBindingEndpoints.RefusalAsync(db, user, refused, ct);
        }

        var row = await db.PipelineStationBindings.AsNoTracking().SingleAsync(b => b.Id == bindingId, ct);
        return TypedResults.Ok((await ToDtosAsync(db, access, protection, ctx, project, [row], ct))[0]);
    }

    private static async Task<Results<Ok<EntranceMoveDto>, UnauthorizedHttpResult, ProblemHttpResult>> MovePreviewAsync(
        Guid id,
        Guid bindingId,
        SilexGisDbContext db,
        IAccessService access,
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

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Edit, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var (move, refused) = await EntranceMoves.PreviewAsync(db, access, protection, ctx, found.Value!, bindingId, ct);
        return move is null
            ? await PipelineDataBindingEndpoints.RefusalAsync(db, user, refused!, ct)
            : TypedResults.Ok(new EntranceMoveDto(
                new FeatureRefDto(move.EntranceId, move.EntranceName), move.IsMain, Place(move.From), Place(move.To),
                Math.Round(move.DistanceM, 1), move.Epsg, move.Far, move.Seen));

        static EntrancePlaceDto Place(EntrancePlace place) => new(place.Longitude, place.Latitude, place.AltitudeM);
    }

    private static async Task<Results<Ok<StationEvidenceDto>, UnauthorizedHttpResult, ProblemHttpResult>> MoveAsync(
        Guid id,
        Guid bindingId,
        PipelineDataStationMoveRequest request,
        SilexGisDbContext db,
        FeatureWriteService writer,
        IAccessService access,
        FeatureProtection protection,
        IChangeContext changes,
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

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Edit, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var project = found.Value!;
        var refused = await EntranceMoves.MoveAsync(
            db, writer, access, protection, changes, ctx, project, bindingId, request.Seen, request.ConfirmFar ?? false, ct);
        if (refused is not null)
        {
            return await PipelineDataBindingEndpoints.RefusalAsync(db, user, refused, ct);
        }

        var row = await db.PipelineStationBindings.AsNoTracking().SingleAsync(b => b.Id == bindingId, ct);
        return TypedResults.Ok((await ToDtosAsync(db, access, protection, ctx, project, [row], ct))[0]);
    }

    private static async Task<Results<Ok<PipelineDataStationSourceDto>, UnauthorizedHttpResult, ProblemHttpResult>> SourceAsync(
        Guid id,
        PipelineDataStationSourceRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Edit, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var project = found.Value!;
        var state = await db.PipelineDataStates.AsNoTracking()
            .FirstOrDefaultAsync(s => s.PipelineProjectId == project.Id && s.TargetId == request.Target, ct);
        if (state?.AllowedAt is null)
        {
            return ApiProblems.Conflict(DataOutCodes.Data.NotAllowed, "The reading of this target's survey data is not allowed.");
        }

        var preview = request.Preview ?? false;
        var missing = await StationBindings.TakeFromAsync(db, project.Id, request.Target, request.Output, preview, clock.GetUtcNow(), ct);
        if (missing is not { } count)
        {
            return ApiProblems.Conflict(DataOutCodes.Data.NoModel, "The target publishes no read model as that output.");
        }

        if (preview)
        {
            return TypedResults.Ok(new PipelineDataStationSourceDto(count, null));
        }

        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, project, ct);
        return TypedResults.Ok(new PipelineDataStationSourceDto(count, await PipelineDataMapping.ToDtoAsync(db, project, floor, ct)));
    }

    /// <summary>
    /// What the features' own create asks of a continuation made under the cave — the create rule
    /// for that type in that place — asked only for a lead station; an entrance asks nothing more
    /// than the cave's own rules, which the act asks itself.
    /// </summary>
    private static async Task<bool> MayCreateLeadAsync(SilexGisDbContext db, AccessContext ctx, PipelineProject project, Guid bindingId, CancellationToken ct)
    {
        var row = await db.PipelineStationBindings.AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == bindingId && b.PipelineProjectId == project.Id, ct);
        if (row is null || row.Kind != PipelineStationKind.Lead
            || await PipelineCaves.CaveOfTargetAsync(db, project, row.TargetId, ct) is not { } caveId)
        {
            return false;
        }

        var cave = await db.Features.AsNoTracking().Where(f => f.Id == caveId).Select(f => new { f.CavingGroupId }).FirstOrDefaultAsync(ct);
        var continuation = await db.FeatureTypes.AsNoTracking()
            .Where(t => t.Code == FeatureTypeSeeds.Continuation).Select(t => (long?)t.Id).FirstOrDefaultAsync(ct);
        var facts = await CreateContext.ParentCreateFactsAsync(db, ctx, caveId, cave?.CavingGroupId, FeatureKind.Generic, ct, continuation);
        return facts is not null && CreateRules.MayCreate(ctx, AccessDomain.Features, facts);
    }

    private static PipelineStationKind? KindOf(string? kind) => kind switch
    {
        "entrance" => PipelineStationKind.Entrance,
        "lead" => PipelineStationKind.Lead,
        _ => null,
    };

    private static string KindName(PipelineStationKind kind) => kind == PipelineStationKind.Entrance ? "entrance" : "lead";

    private static string StateName(PipelineEvidenceState state) => state switch
    {
        PipelineEvidenceState.Bound => "bound",
        PipelineEvidenceState.Ignored => "ignored",
        _ => "open",
    };

    /// <summary>The rows as the list answers them; a feature named only when the caller may read it.</summary>
    private static async Task<List<StationEvidenceDto>> ToDtosAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, PipelineProject project,
        IReadOnlyList<PipelineStationBinding> rows, CancellationToken ct)
    {
        var answered = await StationBindings.RowsAsync(db, access, protection, ctx, project, rows, ct);
        Guid[] named = [.. answered.SelectMany(r => new[] { r.NearestId, r.Binding.FeatureId }).OfType<Guid>().Distinct()];
        var names = named.Length == 0
            ? new Dictionary<Guid, string?>()
            : await db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers)
                .Where(f => named.Contains(f.Id))
                .Select(f => new { f.Id, f.Name })
                .ToDictionaryAsync(f => f.Id, f => f.Name, ct);
        return
        [
            .. answered.Select(r => new StationEvidenceDto(
                r.Binding.Id,
                r.Binding.TargetId,
                KindName(r.Binding.Kind),
                r.Binding.Source == PipelineStationSource.Drawing ? "drawing" : "station",
                r.Binding.StationName,
                r.Binding.LeadText,
                r.Binding.ExploredM,
                r.SurveyPath ?? r.Binding.SurveyLabel,
                r.Present,
                StateName(r.Binding.State),
                r.Verdict is { } verdict ? StationBindingRules.Name(verdict) : null,
                r.NearestId is { } nearest && r.Binding.State == PipelineEvidenceState.Open && names.TryGetValue(nearest, out var nearestName)
                    ? new FeatureRefDto(nearest, nearestName) : null,
                r.DistanceM,
                r.CaveDistanceM,
                r.Binding.FeatureId is { } bound && names.TryGetValue(bound, out var boundName) ? new FeatureRefDto(bound, boundName) : null,
                r.Binding.State == PipelineEvidenceState.Bound && r.Binding.FeatureId is null,
                r.Move switch
                {
                    EntranceMoveOffer.Available => "available",
                    EntranceMoveOffer.NotGeoreferenced => "not_georeferenced",
                    EntranceMoveOffer.StationGone => "station_gone",
                    EntranceMoveOffer.NoRight => "no_right",
                    _ => null,
                },
                r.Binding.UpdatedAt)),
        ];
    }
}
