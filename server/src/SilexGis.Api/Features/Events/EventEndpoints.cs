// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Events;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Events;

/// <summary>
/// The dated things a club runs that are not trips and not camps — meetings, training, working
/// days, deadlines.
/// </summary>
public static class EventEndpoints
{
    // Visible to the event's other route files rather than private, so every door into an event
    // refuses one nobody may reach in the same words. A second spelling of it is a second answer
    // waiting to drift from this one.
    internal const string NotFoundCode = "event.not_found";

    // A lifecycle state the list was asked to narrow by that this application does not have.
    private const string StateInvalidCode = "event.state_invalid";

    // A kind the list was asked to narrow by that is not one of the six.
    private const string KindInvalidCode = "event.kind_invalid";

    // An edit that would move an event to a kind nobody is asked to while answers about it are
    // already on file. Refused rather than allowed, because nothing is destroyed and that is
    // precisely the danger: every route in the responses group refuses a kind that takes no
    // answers, and the surface stops drawing the tab, so the answers would survive with no door
    // onto them and no count of them anywhere — invisible rather than gone, which nobody notices.
    internal const string KindHasResponsesCode = "event.kind_has_responses";

    // A repetition sent to the route that edits one event. Refused rather than ignored: a request
    // that quietly does nothing with half of what it carries is how somebody comes to believe
    // they have extended a series that never grew.
    internal const string RecurrenceCreateOnlyCode = "event.recurrence_create_only";

    // A new repetition sent to the route that edits one event. One occurrence has no spacing to
    // change; the rest of the run does, and the edit that reaches it is the one that takes this.
    internal const string SeriesFrequencySeriesOnlyCode = "event.series_frequency_series_only";

    public static RouteGroupBuilder MapEventEndpoints(this RouteGroupBuilder api)
    {
        var events = api.MapGroup("/events").WithTags("Events");

        events.MapGet("/", ListAsync)
            .WithSummary(
                "Paged events: the coming ones first, soonest first, then the ones that are over, "
                + "most recent first; visibility-filtered. An event still running is a coming one, "
                + "and 'today' may say which day it is where the caller is. Narrowed by a date "
                + "window the event overlaps, by a word in its title, by kind, by lifecycle "
                + "state and by the series an occurrence belongs to.");
        events.MapGet("/defaults", DefaultsAsync)
            .WithSummary(
                "The audience an event would get if its author named none, so a form can show "
                + "the answer the write would apply rather than guessing at it.");
        events.MapGet("/{id:guid}", GetAsync)
            .WithSummary("A single event. Emits the version token its state route requires back.");
        events.MapPost("/", CreateAsync).WithValidation<EventWriteRequest>()
            .WithSummary(
                "Creates an event (Create permission); the caller becomes owner. A request that "
                + "names a repetition writes the whole series as ordinary events in one act, "
                + "within a bounded number of occurrences and a bounded horizon, and answers "
                + "with the first of them.");
        events.MapPut("/{id:guid}", UpdateAsync).WithValidation<EventWriteRequest>()
            .WithSummary("Full update (Write permission). The lifecycle state is not part of it.");
        events.MapDelete("/{id:guid}", DeleteAsync)
            .WithSummary("Deletes an event and the rules anchored on it.");
        events.MapPost("/{id:guid}/state", TransitionAsync)
            .WithValidation<EventTransitionRequest>()
            .WithSummary(
                "Moves an event to another lifecycle state (Write permission). One endpoint "
                + "rather than a verb per state: an event has eight states and the moves between "
                + "them are a table, not a handful of named acts.");

        return api;
    }

    private static async Task<Results<Ok<PagedResult<EventDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        int? page,
        int? pageSize,
        DateOnly? from,
        DateOnly? to,
        string? search,
        string? kind,
        string? state,
        Guid? seriesId,
        DateOnly? today,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (DateWindows.Refusal(from, to) is { } inverted)
        {
            return inverted;
        }

        if (CallerDay.Resolve(today, DateTimeOffset.UtcNow, out var callerDay) is { } notToday)
        {
            return notToday;
        }

        // Kinds and lifecycle states arrive as the camelCase words the rest of the contract
        // spells them with, parsed here rather than by route binding: binding a bad word would
        // answer with a bare 400 carrying no code, and a client cannot tell that apart from any
        // other refusal. The parse is deliberately not "unknown means no filter" — a caller who
        // asked for something this application does not have wants to be told, not handed the
        // whole list.
        EventKind? kindFilter = null;
        if (!string.IsNullOrWhiteSpace(kind))
        {
            if (!RouteEnums.TryParse<EventKind>(kind, out var kindValue))
            {
                return ApiProblems.BadRequest(KindInvalidCode, $"Unknown kind '{kind}'.");
            }

            kindFilter = kindValue;
        }

        ActivityState? stateFilter = null;
        if (!string.IsNullOrWhiteSpace(state))
        {
            // Two questions, and the second is the one the camp's list forgets to ask: a word
            // the vocabulary has but an event may never hold names no row, so it is refused
            // here rather than answered with an empty page that reads as "there are none".
            if (!RouteEnums.TryParse<ActivityState>(state, out var stateValue)
                || !ActivityStates.IsEventState(stateValue))
            {
                return ApiProblems.BadRequest(StateInvalidCode, $"Unknown state '{state}'.");
            }

            stateFilter = stateValue;
        }

        var query = db.Events.AsNoTracking().VisibleTo(ctx, AccessDomain.Events);
        query = query.OverlappingDays(x => x.StartDate, x => x.EndDate, from, to);

        if (kindFilter is { } wantedKind)
        {
            query = query.Where(x => x.Kind == wantedKind);
        }

        if (stateFilter is { } wantedState)
        {
            query = query.Where(x => x.State == wantedState);
        }

        // Narrowing to a series is narrowing to a set of ordinary rows, and it goes through the
        // same visibility walk as every other narrowing rather than beside it: an occurrence
        // somebody may not read is absent from its series' listing exactly as it is absent from
        // the calendar, and no reader learns how many occurrences there are by asking for them.
        if (seriesId is { } wantedSeries)
        {
            query = query.Where(x => x.SeriesId == wantedSeries);
        }

        // Accent-insensitive, over the title only — the same reach the trip and camp lists give
        // theirs. A description is a paragraph, and a word that matches one is as likely to be a
        // passing mention as the event somebody is looking for.
        if (!string.IsNullOrWhiteSpace(search))
        {
            // Read literally: a "%" or "_" somebody typed is part of the title they are after.
            var pattern = LikePatterns.Containing(search.Trim());
            query = query.Where(x => EF.Functions.ILike(
                EF.Functions.Unaccent(x.Title), EF.Functions.Unaccent(pattern), LikePatterns.Escape));
        }

        var (p, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);

        // What is coming, soonest first, and then what is over, most recent first: the page is
        // read to find out what is next, and one order by date puts next week's evening behind
        // everything planned for the rest of the year or behind everything that ever happened.
        // An event is over once its last day is, so a weekend under way leads the list. Each half
        // has an order of its own, and the keys of one are null throughout the other, where they
        // then decide nothing.
        //
        // The tie-break is the primary key, and it has to be: two events on the same evening are
        // ordinary, and an order that does not distinguish them lets a row appear on two pages or
        // on none as the database chooses. The identifiers are time-ordered, and each half breaks
        // its ties in its own direction, so the list reads one way within it.
        var rows = await query
            .Select(x => new { Event = x, Coming = (x.EndDate ?? x.StartDate) >= callerDay })
            .OrderByDescending(x => x.Coming)
            .ThenBy(x => x.Coming ? x.Event.StartDate : (DateOnly?)null)
            .ThenBy(x => x.Coming ? x.Event.Id : (Guid?)null)
            .ThenByDescending(x => x.Event.StartDate)
            .ThenByDescending(x => x.Event.Id)
            .Select(x => x.Event)
            .Skip(Paging.Offset(p, size)).Take(size).ToListAsync(ct);

        return TypedResults.Ok(new PagedResult<EventDto>([.. rows.Select(Map)], p, size, total));
    }

    /// <summary>
    /// What audience a new event would get if its author named none. Answered from the same rule
    /// the write applies, so a form cannot show one answer and the create produce another.
    /// </summary>
    private static async Task<Results<Ok<EventDefaultsDto>, UnauthorizedHttpResult>> DefaultsAsync(
        IAccessContextAccessor accessAccessor, CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var (visibility, cavingGroupId) = EventAudienceRules.DefaultAudience(ctx.CavingGroupIds);
        return TypedResults.Ok(new EventDefaultsDto
        {
            Visibility = visibility,
            CavingGroupId = cavingGroupId,
        });
    }

    private static async Task<Results<Created<EventDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateAsync(
        EventWriteRequest request,
        SilexGisDbContext db,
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

        // Who may read the event is one answer in two values, so the default decides it only
        // when the request answers neither of them. A request that names either half has taken
        // the decision itself and both halves are read as it sent them — a stated audience with
        // no group binding is somebody saying "not the club", and quietly supplying one would
        // widen what they asked for.
        //
        // Settled before the create check and the binding check below, so a binding this rule
        // supplies is guarded exactly like one the caller typed rather than slipping in behind
        // them.
        var fallback = EventAudienceRules.DefaultAudience(ctx.CavingGroupIds);
        var (visibility, cavingGroupId) = request.Visibility is null && request.CavingGroupId is null
            ? fallback
            : (request.Visibility ?? fallback.Visibility, request.CavingGroupId);

        var settled = request with { Visibility = visibility, CavingGroupId = cavingGroupId };

        if (!CreateRules.MayCreate(ctx, AccessDomain.Events, settled.CavingGroupId))
        {
            return ApiProblems.Forbidden(CreateRules.ForbiddenCode);
        }

        if (ValidateReferences(ctx, settled) is { } problem)
        {
            return problem;
        }

        var row = new Event { Title = settled.Title, OwnerUserId = user.UserId };
        Apply(row, settled);
        db.Events.Add(row);

        if (settled.Recurrence is { } recurrence
            && MaterialiseSeries(db, row, settled, recurrence, user.UserId) is { } refusal)
        {
            return refusal;
        }

        // One save for the whole series, because it is one act to the person who asked for it: a
        // half-written run of evenings is the state that leaves a calendar looking arranged
        // without being.
        await db.SaveChangesAsync(ct);

        return TypedResults.Created($"/api/v1/events/{row.Id}", Map(row));
    }

    private static async Task<Results<Ok<EventDto>, ProblemHttpResult>> UpdateAsync(
        Guid id,
        EventWriteRequest request,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var row = await db.Events.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (await RefuseUnlessWritableAsync(access, ctx, row, ct) is { } refusal)
        {
            return refusal;
        }

        if (ValidateReferences(ctx!, request) is { } problem)
        {
            return problem;
        }

        // A repetition is how an event is written, never how one is changed. Editing this row
        // into a series would mean writing rows that are not this one, under a precondition that
        // is about this one — so it is refused here and a run of occurrences is asked for at
        // creation, where the whole of what is written is what the caller described.
        if (request.Recurrence is not null)
        {
            return ApiProblems.BadRequest(
                RecurrenceCreateOnlyCode,
                "A repetition is settled when an event is created. Changing one occurrence "
                + "changes that occurrence.");
        }

        if (request.SeriesFrequency is not null)
        {
            return ApiProblems.BadRequest(
                SeriesFrequencySeriesOnlyCode,
                "How often a run comes round is changed on the run — on this occurrence and every "
                + "later one — not on one occurrence of it.");
        }

        // Required, as it is on every other full update of a dated record: an edit written on
        // top of a version the author never saw silently discards whatever changed in between,
        // and two committee members correcting the same evening is the ordinary case rather than
        // the exotic one.
        await using var hold = await Concurrency.HoldIfMatchAsync(http, db, VersionedTable.Events, row.Id, ct, required: true);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        // Asked only when the edit actually crosses from a kind people answer to one they do not:
        // an edit that leaves the kind alone, or moves between two answerable kinds, costs no
        // query. The count is read rather than a bare existence check so the refusal can say how
        // many answers are in the way, which is the difference between a message somebody can act
        // on and one they have to go looking behind.
        if (EventKinds.AcceptsResponses(row.Kind) && !EventKinds.AcceptsResponses(request.Kind))
        {
            // The people taken off the list do not count: they are in nobody's way, and their rows
            // could not be cleared by taking them off again.
            var answers = await db.TripInvitations.CountAsync(
                x => x.EventId == row.Id && x.WithdrawnAt == null, ct);
            if (answers > 0)
            {
                return ApiProblems.Conflict(
                    KindHasResponsesCode,
                    $"{answers} answer(s) are on file about this event, and an event of that kind "
                    + "is not answered. Remove them first, or leave the kind as it is.");
            }
        }

        Apply(row, request);
        await db.SaveChangesAsync(ct);
        await hold.AnswerAsync(ct);
        return TypedResults.Ok(Map(row));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var row = await db.Events.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (ctx is null || !(await access.DecideAsync(ctx, AccessAction.Delete, row, ct)).Allowed)
        {
            return (await access.DecideAsync(ctx, AccessAction.Read, row, ct)).Allowed
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound(NotFoundCode);
        }

        // The precondition is offered but not required, the way it is on every delete here: a
        // list deletes a row it never loaded a version of, so demanding one would make the
        // ordinary delete impossible from the surface that does it most.
        await using var hold = await Concurrency.HoldIfMatchAsync(http, db, VersionedTable.Events, row.Id, ct);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        // The rules anchored on the event go in the same save as the row, by the persistence rule
        // that takes them with every row removed for good.
        //
        // The files attached to the event, the tags on it and its place in any relation have
        // no foreign key to follow, so nothing removes them unless this does — the same sweep a
        // camp's delete makes, under the same rule.
        await PolymorphicRowCleanup.RemoveRowsPointingAtAsync(db, AttachedEntityType.Event, [row.Id], ct);

        db.Events.Remove(row);
        await db.SaveChangesAsync(ct);
        await hold.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    internal static ProblemHttpResult? ValidateReferences(AccessContext ctx, EventWriteRequest request)
    {
        if (request.CavingGroupId is not null
            && !CavingGroupBindingRules.MayBind(ctx, AccessDomain.Events, request.CavingGroupId.Value))
        {
            return ApiProblems.Forbidden(CavingGroupBindingRules.ForbiddenCode);
        }

        return null;
    }

    /// <summary>
    /// Writes the rest of a series beside the occurrence already built, or refuses the request.
    /// Adds to the change tracker and saves nothing: the whole series is one save, made by the
    /// caller.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every occurrence is a whole, ordinary event — its own row, its own identifier, its own
    /// audience, its own lifecycle. Nothing about it is derived at read time and nothing anywhere
    /// has to ask which occurrence it is looking at, which is what makes the answers people give,
    /// the rules anchored on a date, the version token an edit carries and the order a page comes
    /// back in all go on working with no idea that a series exists.
    /// </para>
    /// <para>
    /// The length of the occurrence travels with it rather than its end date: a three-day course
    /// repeating monthly is three days every month, so each occurrence's end is its own start
    /// plus the same span. Copying the first occurrence's end date instead would put every later
    /// one in the past relative to its start, which the table itself refuses.
    /// </para>
    /// </remarks>
    private static ProblemHttpResult? MaterialiseSeries(
        SilexGisDbContext db,
        Event first,
        EventWriteRequest settled,
        EventRecurrenceRequest recurrence,
        Guid ownerUserId)
    {
        var span = first.EndDate is { } finish ? finish.DayNumber - first.StartDate.DayNumber : 0;

        // The frequency is present because the validator requires it and runs before this. The
        // span goes with it so that a plan whose occurrences would run into each other is refused
        // here, before a single row is written.
        var plan = EventRecurrence.Plan(
            first.StartDate, recurrence.Frequency!.Value, recurrence.Count, recurrence.Until, span);
        if (plan.Refused)
        {
            return ApiProblems.BadRequest(plan.RefusalCode!, plan.RefusalDetail);
        }

        var seriesId = Guid.CreateVersion7();

        first.SeriesId = seriesId;
        first.SeriesRule = recurrence.Rule;
        first.SeriesFrequency = recurrence.Frequency;

        // The first day of the plan is the event already built, so the rest are written from the
        // second onwards. Written as full rows rather than copied from the first, so that a
        // column added to an event tomorrow is either applied to every occurrence by the same
        // rule the first one went through, or applied to none of them — never to the first alone.
        foreach (var day in plan.Days.Skip(1))
        {
            var occurrence = new Event { Title = settled.Title, OwnerUserId = ownerUserId };
            Apply(occurrence, settled);
            occurrence.StartDate = day;
            occurrence.EndDate = DayRange.EndForStorage(day, day.AddDays(span));
            occurrence.SeriesId = seriesId;
            occurrence.SeriesRule = recurrence.Rule;
            occurrence.SeriesFrequency = recurrence.Frequency;
            db.Events.Add(occurrence);
        }

        return null;
    }

    internal static void Apply(Event row, EventWriteRequest request)
    {
        row.Title = request.Title;
        row.Description = request.Description;
        row.Kind = request.Kind;
        row.StartDate = request.StartDate;

        // An end equal to the start is stored as nothing, because a date-range control has no
        // way to say "one day" other than by picking the same day twice — and a stored end is
        // the "and it ran on to" fact, so keeping it would make every single-day event read as a
        // range of itself. The table's own constraint holds the same rule from below.
        row.EndDate = DayRange.EndForStorage(request.StartDate, request.EndDate);
        row.StartTime = request.StartTime;
        row.EndTime = request.EndTime;
        row.Place = request.Place;
        row.MaxParticipants = request.MaxParticipants;

        // An audience the request does not name is left exactly as it stands. The only place an
        // event's audience is decided for it is the moment it is created, and it is decided
        // there before this runs — so a null arriving here can only mean "not editing who may
        // read it", and a save from a surface that never drew the field cannot quietly narrow or
        // widen one.
        //
        // The group binding moves with the audience rather than on its own, because the two are
        // one answer: a group-visible event whose binding is cleared names no group and is
        // therefore readable by nobody but its owner. Writing the binding unconditionally would
        // do exactly that to every save from a surface that drew neither field — the case the
        // nullability above exists to protect — and it would do it silently, with the stored
        // audience still reading "the caving group".
        if (request.Visibility is { } visibility)
        {
            row.Visibility = visibility;
            row.CavingGroupId = request.CavingGroupId;
        }
    }

    private static async Task<Results<Ok<EventDto>, ProblemHttpResult>> GetAsync(
        Guid id,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var row = await db.Events.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null || !(await access.DecideAsync(ctx, AccessAction.Read, row, ct)).Allowed)
        {
            // An event somebody may not read is missing rather than forbidden, so that refusing
            // it tells them nothing about whether it exists.
            return ApiProblems.NotFound(NotFoundCode);
        }

        await Concurrency.EmitETagAsync(http, db, VersionedTable.Events, row.Id, ct);
        await EventSeriesEndpoints.EmitSeriesVersionAsync(http, db, access, ctx, row, ct);
        return TypedResults.Ok(Map(row));
    }

    /// <summary>
    /// Moves an event to another lifecycle state. Which moves exist is not decided here — the
    /// transition table is the one place that knows, so a state an event may not hold and a move
    /// it may not make are refused by the same rule and with the same code.
    /// </summary>
    /// <remarks>
    /// The precondition is required exactly as it is on a full update: the caller is acting on
    /// the state they were shown, and acting on one that changed underneath them is the lost
    /// update the header exists to prevent — two people announcing and un-announcing the same
    /// evening otherwise land whichever order the database happens to see.
    /// </remarks>
    private static async Task<Results<Ok<EventDto>, ProblemHttpResult>> TransitionAsync(
        Guid id,
        EventTransitionRequest request,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var row = await db.Events.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (await RefuseUnlessWritableAsync(access, ctx, row, ct) is { } refusal)
        {
            return refusal;
        }

        await using var hold = await Concurrency.HoldIfMatchAsync(
            http, db, VersionedTable.Events, row.Id, ct, required: true);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        // One question, not two: a target the vocabulary admits but an event may not hold appears
        // in no pair of the table, so asking the table refuses it for the same reason and under
        // the same code as an illegal move. Asking whether the state is an admitted one first
        // would be a second rule saying the same thing, free to drift from it.
        //
        // The state is present because the validator filter runs before this and requires it; a
        // body that names none is a 400 and never arrives here.
        var target = request.State!.Value;
        if (!ActivityStates.MayEventTransition(row.State, target))
        {
            return ApiProblems.Conflict(
                ActivityStates.EventTransitionInvalidCode,
                $"An event does not move from {row.State} to {target}.");
        }

        row.State = target;
        if (target == ActivityState.Published)
        {
            // Stamped the first time only: de-announcing and announcing again does not rewrite
            // the day the event was first made known.
            row.PublishedAt ??= DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        // Posted beside the event: the answer says whose version it carries, so it is filed where
        // the event's next write looks for it.
        await hold.AnswerAsync(ct, $"/api/v1/events/{row.Id}");
        return TypedResults.Ok(Map(row));
    }

    /// <summary>
    /// The event if this caller may read it, and null when they may not or it is not there. One
    /// question, asked the same way the event's own reading asks it: a sub-resource that decided
    /// for itself would become a way of learning that an event exists without being allowed to
    /// open it.
    /// </summary>
    internal static async Task<Event?> ReadableEventAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, Guid id, CancellationToken ct)
    {
        var row = await db.Events.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return row is not null && (await access.DecideAsync(ctx, AccessAction.Read, row, ct)).Allowed
            ? row
            : null;
    }

    internal static async Task<ProblemHttpResult?> RefuseUnlessWritableAsync(
        IAccessService access, AccessContext? ctx, Event row, CancellationToken ct)
    {
        if (ctx is not null && (await access.DecideAsync(ctx, AccessAction.Write, row, ct)).Allowed)
        {
            return null;
        }

        // Somebody who may read it but not change it is told so; somebody who may not read it at
        // all is told nothing beyond that there is nothing there.
        return (await access.DecideAsync(ctx, AccessAction.Read, row, ct)).Allowed
            ? ApiProblems.Forbidden()
            : ApiProblems.NotFound(NotFoundCode);
    }

    internal static EventDto Map(Event row) => new()
    {
        Id = row.Id,
        Title = row.Title,
        Description = row.Description,
        Kind = row.Kind,
        StartDate = row.StartDate,
        EndDate = row.EndDate,
        StartTime = row.StartTime,
        EndTime = row.EndTime,
        Place = row.Place,
        MaxParticipants = row.MaxParticipants,
        OwnerUserId = row.OwnerUserId,
        CavingGroupId = row.CavingGroupId,
        Visibility = row.Visibility,
        State = row.State,
        PublishedAt = row.PublishedAt,
        SeriesId = row.SeriesId,
        SeriesRule = row.SeriesRule,
        SeriesFrequency = row.SeriesFrequency,
        CreatedAt = row.CreatedAt,
        UpdatedAt = row.UpdatedAt,
    };
}
