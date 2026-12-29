// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Data;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// The names and sessions a linked repository's survey gives, and binding them: a name to a roster
/// person, a session to a trip that already lists the cave.
/// </summary>
/// <remarks>
/// <para>
/// In order: the link's floor and See to read, Edit to act; then each act asks what the bound thing's
/// own route asks. Whether a name is in the roster is a fact about the roster, so the match, the
/// proposal and the bound person are answered only to a caller who may read people.
/// </para>
/// <para>
/// A binding names; it writes nothing to the roster person, and of a trip only the cave it surveyed,
/// under the trips' own role, which unbinding leaves.
/// </para>
/// </remarks>
internal static class PipelineDataBindingEndpoints
{
    internal static RouteGroupBuilder MapPipelineDataBindingEndpoints(this RouteGroupBuilder api)
    {
        var data = api.MapGroup("/pipeline-projects/{id:guid}/data")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        data.MapGet("/people", PeopleAsync)
            .WithName("listPipelineDataPeople")
            .WithValidation<PipelineDataListQuery>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("A page of the names the repository's survey gives, with what was decided about each. The roster's match only for a caller who may read people.");
        data.MapPut("/people/{personId:guid}", PersonActAsync)
            .WithName("actOnPipelineDataPerson")
            .WithValidation<PipelineDataPersonActRequest>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Binds a name of the survey to a roster person, adds it to the roster first, ignores it, or opens it again.");
        data.MapGet("/sessions", SessionsAsync)
            .WithName("listPipelineDataSessions")
            .WithValidation<PipelineDataListQuery>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("A page of the survey's sessions: day, survey, lengths, team and the trip each is bound to.");
        data.MapGet("/sessions/{sessionId:guid}/trips", TripsAsync)
            .WithName("listPipelineDataSessionTrips")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The trips a session may be bound to — at most ten that already list the cave, on the session's day — by people in common.");
        data.MapGet("/sessions/{sessionId:guid}/new-trip", NewTripAsync)
            .WithName("getPipelineDataSessionNewTrip")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("What the form for a new trip is filled in with from an open session: its day, cave and people, and the other open sessions of that day. Makes nothing.");
        data.MapPut("/sessions/{sessionId:guid}", SessionActAsync)
            .WithName("actOnPipelineDataSession")
            .WithValidation<PipelineDataSessionActRequest>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Binds a session to a trip that lists the cave — naming the cave on the trip as surveyed — unbinds, ignores or opens it again.");
        return api;
    }

    private static async Task<Results<Ok<PagedResult<SurveyPersonDto>>, UnauthorizedHttpResult, ProblemHttpResult>> PeopleAsync(
        Guid id,
        [AsParameters] PipelineDataListQuery query,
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

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.See, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var (page, pageSize) = Paging.Normalize(query.Page, query.PageSize);
        return TypedResults.Ok(await PipelineDataBindingMapping.PeopleAsync(
            db, user, found.Value!.Id, query.State, page, pageSize, CaverDirectory.MayReadPeople(ctx), ct));
    }

    private static async Task<Results<Ok<SurveyPersonDto>, UnauthorizedHttpResult, ProblemHttpResult>> PersonActAsync(
        Guid id,
        Guid personId,
        PipelineDataPersonActRequest request,
        SilexGisDbContext db,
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

        var mayReadPeople = CaverDirectory.MayReadPeople(ctx);
        var refused = await SurveyBindings.PersonAsync(
            db, found.Value!, personId, ActOf(request.Action), request.CaverId, request.FullName,
            mayReadPeople, CaverDirectory.CanKeepRoster(ctx), ctx.UserId, clock.GetUtcNow(), ct);
        if (refused is not null)
        {
            return await RefusalAsync(db, user, refused, ct);
        }

        return TypedResults.Ok(await PipelineDataBindingMapping.PersonAsync(db, user, found.Value!.Id, personId, mayReadPeople, ct));
    }

    private static async Task<Results<Ok<PagedResult<SurveySessionDto>>, UnauthorizedHttpResult, ProblemHttpResult>> SessionsAsync(
        Guid id,
        [AsParameters] PipelineDataListQuery query,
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

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.See, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var (page, pageSize) = Paging.Normalize(query.Page, query.PageSize);
        return TypedResults.Ok(await PipelineDataBindingMapping.SessionsAsync(
            db, ctx, user, found.Value!.Id, query.Target, query.State, page, pageSize, CaverDirectory.MayReadPeople(ctx), null, ct));
    }

    private static async Task<Results<Ok<List<TripSuggestionDto>>, UnauthorizedHttpResult, ProblemHttpResult>> TripsAsync(
        Guid id,
        Guid sessionId,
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

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Edit, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var trips = await SurveyBindings.SuggestionsAsync(db, ctx, found.Value!, sessionId, ct);
        if (trips is null)
        {
            return ApiProblems.NotFound(DataOutCodes.Data.NotFound);
        }

        return TypedResults.Ok(trips.Select(t => new TripSuggestionDto(t.Trip.Id, t.Trip.Title, t.Trip.TripDate, t.Trip.TripDateEnd, t.PeopleInCommon)).ToList());
    }

    private static async Task<Results<Ok<NewTripDraftDto>, UnauthorizedHttpResult, ProblemHttpResult>> NewTripAsync(
        Guid id,
        Guid sessionId,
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

        var (draft, refused) = await SurveyBindings.NewTripAsync(db, ctx, found.Value!, sessionId, CaverDirectory.MayReadPeople(ctx), ct);
        if (draft is null)
        {
            return await RefusalAsync(db, user, refused!, ct);
        }

        var labels = await CaverDirectory.ResolveLabelsAsync(db, user, draft.Sessions.SelectMany(s => s.People).Distinct(), ct);
        return TypedResults.Ok(new NewTripDraftDto(
            draft.Sessions[0].Session.TopoDate,
            new FeatureRefDto(draft.CaveId, draft.CaveName),
            !draft.CaveProtected,
            draft.TripsThatDay,
            [
                .. draft.Sessions.Select(s => new NewTripSessionDto(
                    s.Session.Id,
                    s.Session.SurveyFullName,
                    s.Session.SurveyTitle,
                    s.Session.Title,
                    s.Session.LengthM,
                    [.. s.People.Select(p => new CaverRefDto(p, labels.GetValueOrDefault(p) ?? string.Empty))],
                    s.NotFilledIn)),
            ]));
    }

    private static async Task<Results<Ok<SurveySessionDto>, UnauthorizedHttpResult, ProblemHttpResult>> SessionActAsync(
        Guid id,
        Guid sessionId,
        PipelineDataSessionActRequest request,
        SilexGisDbContext db,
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

        var refused = await SurveyBindings.SessionAsync(
            db, access, ctx, found.Value!, sessionId, ActOf(request.Action), request.TripLogId, clock.GetUtcNow(), ct);
        if (refused is not null)
        {
            return await RefusalAsync(db, user, refused, ct);
        }

        var page = await PipelineDataBindingMapping.SessionsAsync(
            db, ctx, user, found.Value!.Id, null, null, 1, 1, CaverDirectory.MayReadPeople(ctx), sessionId, ct);
        return TypedResults.Ok(page.Items.Single());
    }

    internal static SurveyAct ActOf(string action) => action switch
    {
        "bind" => SurveyAct.Bind,
        "create" => SurveyAct.Create,
        "ignore" => SurveyAct.Ignore,
        "unbind" => SurveyAct.Unbind,
        _ => SurveyAct.Reopen,
    };

    /// <summary>A refused act as its problem: the right it lacks, or the person of that name, named only to whom may read them.</summary>
    internal static async Task<ProblemHttpResult> RefusalAsync(SilexGisDbContext db, UserContext user, SurveyActRefusal refused, CancellationToken ct)
    {
        if (refused.Needs is { } needs)
        {
            return TypedResults.Problem(statusCode: refused.Status, extensions: new Dictionary<string, object?>
            {
                ["code"] = refused.Code,
                ["needs"] = needs,
            });
        }

        if (refused.Code == DataOutCodes.Data.PersonExists)
        {
            Dictionary<string, object?> extensions = new() { ["code"] = refused.Code };
            if (refused.Existing is { } existing)
            {
                var labels = await CaverDirectory.ResolveLabelsAsync(db, user, [existing], ct);
                extensions["person"] = new CaverRefDto(existing, labels.GetValueOrDefault(existing) ?? string.Empty);
            }

            return TypedResults.Problem(statusCode: refused.Status, detail: "Somebody of that name is already in the roster.", extensions: extensions);
        }

        return TypedResults.Problem(statusCode: refused.Status, extensions: new Dictionary<string, object?> { ["code"] = refused.Code });
    }
}
