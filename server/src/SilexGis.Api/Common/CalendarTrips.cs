// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Calendar;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Common;

/// <summary>What a calendar was asked for, as far as it narrows the trips.</summary>
/// <param name="From">The first day, inclusive, already moved to today where the past is left out.</param>
/// <param name="To">The last day, inclusive.</param>
/// <param name="CavingGroupId">The group running the trip.</param>
/// <param name="OnlyThoseOf">The calling account, when it asked for the trips it is on.</param>
internal sealed record CalendarTripAsk(
    DateOnly From,
    DateOnly To,
    ActivityState? State,
    bool IncludeCancelled,
    Guid? CavingGroupId,
    Guid? OnlyThoseOf);

/// <summary>
/// The trips a calendar shows a reader, composed in one place for the calendar and for the map
/// drawn under it.
/// </summary>
/// <remarks>
/// The map groups positions it was once handed one by one, and a group cannot be matched against
/// the rows above it afterwards: it carries a count and nothing about whose trips it counted. So
/// the map has to count the calendar's own trips to begin with, and a second composition of these
/// rules would sooner or later count others.
/// </remarks>
internal static class CalendarTrips
{
    /// <summary>
    /// The lifecycle states that reach a calendar, taken whole from the rule that decides it.
    /// Materialised as an array because the narrowing runs in the database.
    /// </summary>
    private static readonly ActivityState[] ShownStates = [.. CalendarMembership.ShownStates];

    public static IQueryable<TripLog> Shown(SilexGisDbContext db, AccessContext ctx, CalendarTripAsk ask)
    {
        // The reader's own visibility, unconditionally and first. Everything below narrows
        // what is left of it and nothing below can widen it, which is what keeps a calendar
        // from becoming a second door onto rows their owner's page would not open.
        var trips = db.TripLogs.VisibleTo(ctx, AccessDomain.TripLogs);

        // The membership rule sits here, after that walk, and it is a display rule: it
        // decides what a calendar shows, never what anybody may read. A draft is kept off
        // the calendar and stays exactly as readable as it was — on its own page, on the
        // trip list, in search — because who may read a row is settled by its visibility and
        // its access entries alone, and a second rule answering that question is how the two
        // come to disagree.
        trips = trips.Where(x => ShownStates.Contains(x.State))
            .OverlappingDays(x => x.TripDate, x => x.TripDateEnd, ask.From, ask.To);

        if (ask.State is { } wanted)
        {
            trips = trips.Where(x => x.State == wanted);
        }

        if (!ask.IncludeCancelled)
        {
            trips = trips.Where(x => x.State != ActivityState.Cancelled);
        }

        // A group's calendar means the trips that group is running, which is what the
        // organising column records — not the audience the trip is bound to.
        if (ask.CavingGroupId is { } group)
        {
            trips = trips.Where(x => x.OrganizingCavingGroupId == group);
        }

        if (ask.OnlyThoseOf is { } account)
        {
            var onThese = TripAudience.TripIdsTheAccountIsOn(db, account);
            trips = trips.Where(x => onThese.Contains(x.Id));
        }

        return trips;
    }
}
