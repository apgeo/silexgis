// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Profiles;
using SilexGis.Domain.Trips;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Trips;

namespace SilexGis.Api.Features.Cavers;

/// <summary>One person in the roster, reduced to what the caller may see.</summary>
public sealed record CaverDto(
    Guid Id,
    string Name,
    Guid? UserId,
    string? Email,
    string? Phone,
    string? Notes,
    IReadOnlyList<CaverMembershipDto> CavingGroups,
    /// <summary>
    /// What this person's party calls them, where somebody has said. Shown wherever a name has
    /// little room — a marker over a survey, a line of a log — and never instead of
    /// <see cref="Name"/>, which is what identifies them.
    /// </summary>
    string? ShortName = null);

public sealed record CaverMembershipDto(Guid CavingGroupId, string Name, CavingGroupRole Role);

public sealed record CaverWriteRequest(
    string FullName, string? Email, string? Phone, string? Notes, string? ShortName = null);

public sealed record CaverAccountLinkRequest(Guid UserId);

/// <summary>The roster list's filters.</summary>
/// <param name="Search">Part of a person's name, matched without regard to case or accents.</param>
/// <param name="Unlinked">True for people with no account attached.</param>
public sealed record CaverListQuery(
    [property: FromQuery(Name = "search")] string? Search,
    [property: FromQuery(Name = "unlinked")] bool? Unlinked);

public sealed class CaverListQueryValidator : AbstractValidator<CaverListQuery>
{
    /// <summary>The longest name search the roster takes: longer than any name it holds.</summary>
    public const int MaxSearchLength = 200;

    public CaverListQueryValidator() => RuleFor(x => x.Search).MaximumLength(MaxSearchLength);
}

public sealed record CaverMergeRequest(Guid SourceCaverId);

/// <summary>
/// One trip that holds a person in place, as the refusal to delete them names it — and only ever
/// a trip the caller may read.
/// </summary>
/// <param name="OnRoster">The trip's roster names the person; taken off by editing the trip.</param>
/// <param name="Reports">
/// How many reports of the trip's tracking log are about the person, as far as this caller may be
/// told: those on the log, and — for somebody who may write that log, who is the only reader the
/// removed ones are ever listed for — those taken off it and kept.
/// </param>
/// <param name="ReportsRemovable">
/// The caller may remove those reports from here: they may write the trip, and its tracking log is
/// in a state that takes writes.
/// </param>
public sealed record CaverHeldByTripDto(
    Guid Id, string Title, DateOnly TripDate, bool OnRoster, int Reports, bool ReportsRemovable);

public sealed class CaverWriteRequestValidator : AbstractValidator<CaverWriteRequest>
{
    public CaverWriteRequestValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.ShortName).MaximumLength(80);
        // Length only, deliberately: the address on a roster entry is a contact note somebody
        // keeps about a person who may have no account here, and nothing is ever sent to it —
        // mail goes to the account's own address. A format check there only refuses the entry
        // the keeper actually wanted to write down, and refuses it from a form that offers no
        // way to see which field was the problem.
        RuleFor(x => x.Email).MaximumLength(320);
        RuleFor(x => x.Phone).MaximumLength(40);
        // Free text about a person, kept by the roster's keepers. A merge joins two entries' notes,
        // so a merged note can come out longer than this; its next edit is refused naming the
        // notes until they are shortened, which is the only place the excess can be seen anyway.
        RuleFor(x => x.Notes).MaximumLength(MaxNotesLength);
    }

    /// <summary>The longest note a roster entry takes.</summary>
    public const int MaxNotesLength = 10_000;
}

public sealed class CaverAccountLinkRequestValidator : AbstractValidator<CaverAccountLinkRequest>
{
    public CaverAccountLinkRequestValidator() => RuleFor(x => x.UserId).NotEmpty();
}

public sealed class CaverMergeRequestValidator : AbstractValidator<CaverMergeRequest>
{
    public CaverMergeRequestValidator() => RuleFor(x => x.SourceCaverId).NotEmpty();
}

/// <summary>
/// The roster of people. Names are readable by any signed-in caller, the way a club's member list
/// always has been; contact details follow the account holder's own settings where there is an
/// account, and are otherwise limited to whoever keeps the roster.
/// </summary>
/// <remarks>
/// Roster-keeping is Write over the caver domain, and the checks all run through one helper so
/// the disclosure rule and the edit rule can never drift apart.
/// </remarks>
public static class CaverEndpoints
{
    public static RouteGroupBuilder MapCaverEndpoints(this RouteGroupBuilder api)
    {
        var cavers = api.MapGroup("/cavers").WithTags("Cavers");

        cavers.MapGet("/", ListAsync).WithValidation<CaverListQuery>().WithSummary("The roster, filtered by an optional name search.");
        cavers.MapGet("/{id:guid}", GetAsync).WithSummary("One person, with their caving groups.");
        cavers.MapPost("/", CreateAsync).WithValidation<CaverWriteRequest>()
            .WithSummary("Adds a person to the roster.");
        cavers.MapPut("/{id:guid}", UpdateAsync).WithValidation<CaverWriteRequest>()
            .WithSummary("Edits a person's roster entry.");
        cavers.MapDelete("/{id:guid}", DeleteAsync)
            .WithSummary("Removes a person, refused while trips or a camp's roster still name them; the refusal over trips lists those the caller may read ('trips') and says whether anything else holds the person ('heldElsewhere').");
        cavers.MapPost("/{id:guid}/account-link", LinkAccountAsync).WithValidation<CaverAccountLinkRequest>()
            .WithSummary("Attaches a user account to this person.");
        cavers.MapDelete("/{id:guid}/account-link", UnlinkAccountAsync)
            .WithSummary("Detaches the user account, keeping the person.");
        cavers.MapPost("/{id:guid}/merge", MergeAsync).WithValidation<CaverMergeRequest>()
            .WithSummary("Folds another entry for the same person into this one.");

        return api;
    }

    /// <summary>
    /// Who may edit the roster. The definition lives with the shared caver directory so every
    /// surface a caver appears on — this slice included — asks the same question; every other
    /// decision here, including how much of a person's contact details are disclosed, defers to it.
    /// </summary>
    private static bool CanKeepRoster(AccessContext ctx) => CaverDirectory.CanKeepRoster(ctx);

    /// <summary>
    /// The domain check for the roster. Rules on the roster are domain-wide: the roster is not a
    /// domain whose rules may name a single person (a rule scoped to one object is refused when it
    /// is written), so passing an id changes nothing today — no stored rule can match it at the
    /// object level. It is passed so that the check would weigh such a rule if the roster ever
    /// admitted one, not because any can exist now.
    /// </summary>
    private static bool Holds(AccessContext? ctx, AccessAction action, Guid? caverId = null) =>
        AccessEvaluator.Decide(
            ctx,
            AccessDomain.Cavers,
            action,
            caverId is { } id ? new AccessTargetFacts { ObjectId = id } : null).Allowed;

    private static async Task<Results<Ok<List<CaverDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        [AsParameters] CaverListQuery query,
        SilexGisDbContext db,
        IUserContextAccessor userAccessor,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        var ctx = await accessAccessor.GetAsync(ct);
        if (user is null || ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!Holds(ctx, AccessAction.Read))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var rows = db.Cavers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = LikePatterns.Containing(query.Search.Trim());
            rows = rows.Where(c =>
                EF.Functions.ILike(EF.Functions.Unaccent(c.FullName), EF.Functions.Unaccent(pattern), LikePatterns.Escape));
        }

        if (query.Unlinked == true)
        {
            rows = rows.Where(c => c.UserId == null);
        }

        var cavers = await rows.OrderBy(c => c.FullName).Take(200).ToListAsync(ct);
        return TypedResults.Ok(await ProjectAsync(db, user, ctx, cavers, ct));
    }

    private static async Task<Results<Ok<CaverDto>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        Guid id,
        SilexGisDbContext db,
        IUserContextAccessor userAccessor,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        var ctx = await accessAccessor.GetAsync(ct);
        if (user is null || ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!Holds(ctx, AccessAction.Read))
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var caver = await db.Cavers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (caver is null)
        {
            return ApiProblems.NotFound("caver.not_found");
        }

        var projected = await ProjectAsync(db, user, ctx, [caver], ct);
        return TypedResults.Ok(projected[0]);
    }

    private static async Task<Results<Created<CaverDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateAsync(
        CaverWriteRequest request,
        SilexGisDbContext db,
        IUserContextAccessor userAccessor,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        var ctx = await accessAccessor.GetAsync(ct);
        if (user is null || ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!CreateRules.MayCreate(ctx, AccessDomain.Cavers))
        {
            return ApiProblems.Forbidden(CreateRules.ForbiddenCode);
        }

        var caver = new Caver
        {
            FullName = request.FullName.Trim(),
            ShortName = Trimmed(request.ShortName),
            Email = Trimmed(request.Email),
            Phone = Trimmed(request.Phone),
            Notes = Trimmed(request.Notes),
        };
        db.Cavers.Add(caver);
        await db.SaveChangesAsync(ct);

        var projected = await ProjectAsync(db, user, ctx, [caver], ct);
        return TypedResults.Created($"/api/v1/cavers/{caver.Id}", projected[0]);
    }

    private static async Task<Results<Ok<CaverDto>, UnauthorizedHttpResult, ProblemHttpResult>> UpdateAsync(
        Guid id,
        CaverWriteRequest request,
        SilexGisDbContext db,
        IUserContextAccessor userAccessor,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        var ctx = await accessAccessor.GetAsync(ct);
        if (user is null || ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var caver = await db.Cavers.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (caver is null)
        {
            return ApiProblems.NotFound("caver.not_found");
        }

        // Editing your own entry is allowed: it is your name on trips. Everyone else's is
        // roster-keeping.
        var canKeepRoster = CanKeepRoster(ctx);
        if (!canKeepRoster && caver.UserId != ctx.UserId)
        {
            return ApiProblems.Forbidden("caver.requires_roster_keeper");
        }

        caver.FullName = request.FullName.Trim();
        caver.ShortName = Trimmed(request.ShortName);
        caver.Email = Trimmed(request.Email);
        caver.Phone = Trimmed(request.Phone);
        if (canKeepRoster)
        {
            // Remarks are written about a person, not by them, so the subject cannot rewrite them.
            caver.Notes = Trimmed(request.Notes);
        }

        await db.SaveChangesAsync(ct);

        var projected = await ProjectAsync(db, user, ctx, [caver], ct);
        return TypedResults.Ok(projected[0]);
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DeleteAsync(
        Guid id, SilexGisDbContext db, IAccessService access, IAccessContextAccessor accessAccessor,
        FullAdminGuard fullAdminGuard, CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!Holds(ctx, AccessAction.Delete, id))
        {
            return ApiProblems.Forbidden("caver.requires_roster_keeper");
        }

        // Locked before the checks below and held to the removal: somebody put on a trip or a
        // camp meanwhile either shows up in the checks, or waits and then fails on the removed
        // entry, instead of turning the removal into a constraint violation nobody explains.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CaverSql.LockAsync(db, [id], ct);

        var caver = await db.Cavers.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (caver is null)
        {
            return ApiProblems.NotFound("caver.not_found");
        }

        // Checked here rather than left to the foreign key, so the answer is a reason and a
        // remedy instead of a constraint violation: a duplicate entry is merged, not deleted.
        //
        // Deleted trips count, here and in the tracking check below. A deleted trip keeps its
        // roster so that putting it back is exact, and the foreign key that holds a person in
        // place does not know the trip is hidden: asked through the filter, this would answer
        // "named on nothing" and the delete would fail on the constraint this check exists to
        // speak for. In the tracking check the same filter also hides reports taken off a log,
        // and those count too, for the same reason.
        //
        // The refusal says which trips, because "merge the duplicate" is no remedy for somebody
        // who is not a duplicate and has asked to be removed: whoever answers that request needs
        // to know where the person still stands. What it may say is decided in one place below.
        var rosters = await db.TripLogParticipants.IgnoreQueryFilters()
            .Where(p => p.CaverId == id).Select(p => p.TripLogId).Distinct().ToListAsync(ct);
        if (rosters.Count > 0)
        {
            return await HeldByTripsAsync(
                db, access, ctx, rosters, await ReportsHoldingAsync(db, id, ct),
                "This person is named on trips. Take them off those trips, or merge their duplicate "
                + "entry instead of deleting it.",
                ct);
        }

        // A stay at a camp is the same kind of fact and gets the same refusal: it records where
        // somebody was for a fortnight, and tidying a duplicate entry away must not quietly take
        // that record with it. Kept as its own branch rather than folded into the one above so the
        // answer names what actually blocks the delete; like that one it counts nothing and names
        // nothing, so it cannot become a way to learn about camps the caller may not read.
        if (await db.ExpeditionRoster.AnyAsync(r => r.CaverId == id, ct))
        {
            return ApiProblems.BadRequest(
                "caver.referenced_by_expeditions",
                "This person is on a camp's roster. Merge their duplicate entry instead of deleting it.");
        }

        // Tracking history outlives the roster — a trip edit can drop somebody from the
        // participant list while their position reports stay — so it blocks the delete on
        // its own, not only through the roster check above. Asked past the filter so that it
        // sees what the foreign key sees: the reports of a deleted trip, and a report somebody
        // took off a log, which is kept so that it can be put back and still names this person.
        // A note about the cave names nobody, so it matches no one here and holds no one in place.
        var reports = await ReportsHoldingAsync(db, id, ct);
        if (reports.Count > 0)
        {
            return await HeldByTripsAsync(
                db, access, ctx, [], reports,
                "This person has trip tracking history. Remove their reports from those trips, or merge "
                + "their duplicate entry instead of deleting it.",
                ct);
        }

        // Deleting the person cascades their memberships. Where those reach Full
        // Administrators, the linked account loses full administration with them — the same
        // change the unlink and the member removal reserve to full administrators.
        if (await fullAdminGuard.ReservedToFullAdministratorsAsync(ctx, caver.UserId, [id], [], ct))
        {
            return ApiProblems.Forbidden(FullAdminGuard.RevokesFullAdminCode);
        }

        // Deleting the person cascades their memberships, which can sever an account's
        // only path into Full Administrators; checked inside the transaction opened above.
        // Resource-link members naming the person have no FK; they go with the entry.
        var removedMemberships = await db.ResLinkMembers
            .Where(m => m.EntityType == AttachedEntityType.Caver && m.EntityId == id)
            .ExecuteDeleteAsync(ct);
        BulkWriteHistory.ChildrenRemoved(
            db, nameof(Caver), id.ToString(), new Dictionary<string, int> { [nameof(ResLinkMember)] = removedMemberships });

        // The person's group memberships and invitation answers go by cascade. Loaded — a deleted
        // trip's answers too — so the cascade is the change tracker's and each one is recorded.
        await db.CavingGroupMemberships.IgnoreQueryFilters().Where(m => m.CaverId == id).LoadAsync(ct);
        await db.TripInvitations.IgnoreQueryFilters().Where(i => i.CaverId == id).LoadAsync(ct);
        db.Cavers.Remove(caver);
        await db.SaveChangesAsync(ct);
        if (!await fullAdminGuard.AnyLiveFullAdminAsync(ct))
        {
            await transaction.RollbackAsync(ct);
            return ApiProblems.Conflict(FullAdminGuard.LastFullAdminCode,
                "Deleting this person would leave no signed-in-capable Full Administrator.");
        }

        await transaction.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>How many trips the refusal to delete a person names at most.</summary>
    private const int HeldByTripsCap = 50;

    /// <summary>The reports of one trip that are about a person: on its log, and taken off it and kept.</summary>
    private sealed record ReportsHolding(Guid TripLogId, int OnLog, int Kept);

    /// <summary>
    /// Every report that holds a person in place, counted per trip — asked past the model's
    /// filter, so that it sees what the foreign key sees: a deleted trip's reports, and a report
    /// taken off a log, which is kept so that it can be put back and still names the person.
    /// </summary>
    private static Task<List<ReportsHolding>> ReportsHoldingAsync(
        SilexGisDbContext db, Guid caverId, CancellationToken ct) =>
        db.TripPositionEvents.IgnoreQueryFilters()
            .Where(e => e.CaverId == caverId)
            .GroupBy(e => e.TripLogId)
            .Select(g => new ReportsHolding(
                g.Key, g.Count(e => e.RemovedAt == null), g.Count(e => e.RemovedAt != null)))
            .ToListAsync(ct);

    /// <summary>
    /// The refusal to delete a person whom trips hold in place: which trips, and nothing the
    /// caller may not know.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What holds a person is decided past the model's filters, and what is said about it is
    /// decided inside them.</b> The two lists handed in were read as the foreign keys see them,
    /// which is what makes the refusal true. The trips named are read back through the ordinary
    /// set and the caller's own visibility, so a deleted trip and a trip the caller may not read
    /// are simply not there to name.
    /// </para>
    /// <para>
    /// Everything left over is one boolean: a trip the caller may not read, a deleted trip, more
    /// trips than the cap, reports taken off a log the caller may not write. It is a boolean and
    /// not a count on purpose. A count would tell somebody who keeps the roster how many trips
    /// they cannot see name this person; the boolean tells them only what the refusal already
    /// implies once everything named has been dealt with — that something else still holds the
    /// person, and that somebody who can see it has to be asked.
    /// </para>
    /// <para>
    /// A report taken off a log is listed, inside a trip, only for those who may write that log;
    /// its count follows the same rule here. For anybody else such reports are part of the
    /// boolean, and a trip that holds the person by nothing else is left out of the list.
    /// </para>
    /// </remarks>
    private static async Task<ProblemHttpResult> HeldByTripsAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx,
        IReadOnlyCollection<Guid> rosters, IReadOnlyCollection<ReportsHolding> reports, string detail,
        CancellationToken ct)
    {
        var reportsOf = reports.ToDictionary(r => r.TripLogId);
        var holding = rosters.Concat(reportsOf.Keys).Distinct().ToArray();

        // One more than the cap, so that "there are more" is known without counting them.
        var readable = await db.TripLogs.AsNoTracking()
            .VisibleTo(ctx, AccessDomain.TripLogs)
            .Where(t => holding.Contains(t.Id))
            .OrderByDescending(t => t.TripDate).ThenBy(t => t.Id)
            .Take(HeldByTripsCap + 1)
            .ToListAsync(ct);
        var heldElsewhere = readable.Count < holding.Length || readable.Count > HeldByTripsCap;

        var named = readable.Take(HeldByTripsCap).ToList();
        var namedIds = named.Select(t => t.Id).ToArray();
        var watches = await db.TripTrackings.AsNoTracking()
            .Where(t => namedIds.Contains(t.TripLogId))
            .ToDictionaryAsync(t => t.TripLogId, t => t.State, ct);

        var trips = new List<CaverHeldByTripDto>(named.Count);
        foreach (var trip in named)
        {
            var mayWrite = (await access.DecideAsync(ctx, AccessAction.Write, trip, ct)).Allowed;
            var held = reportsOf.GetValueOrDefault(trip.Id);
            var kept = held?.Kept ?? 0;
            var told = (held?.OnLog ?? 0) + (mayWrite ? kept : 0);
            heldElsewhere |= !mayWrite && kept > 0;

            var onRoster = rosters.Contains(trip.Id);
            if (!onRoster && told == 0)
            {
                continue;
            }

            trips.Add(new CaverHeldByTripDto(
                trip.Id, trip.Title, trip.TripDate, onRoster, told,
                ReportsRemovable: told > 0 && mayWrite
                    && watches.TryGetValue(trip.Id, out var state) && TripTrackingRules.MayWriteLog(state)));
        }

        return TypedResults.Problem(
            detail: detail,
            statusCode: StatusCodes.Status400BadRequest,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = "caver.referenced_by_trips",
                ["trips"] = trips,
                ["heldElsewhere"] = heldElsewhere,
            });
    }

    private static async Task<Results<Ok<CaverDto>, UnauthorizedHttpResult, ProblemHttpResult>> LinkAccountAsync(
        Guid id,
        CaverAccountLinkRequest request,
        SilexGisDbContext db,
        IUserContextAccessor userAccessor,
        IAccessContextAccessor accessAccessor,
        FullAdminGuard fullAdminGuard,
        ITrusteeRightsBound trusteeBound,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        var ctx = await accessAccessor.GetAsync(ct);
        if (user is null || ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!CanKeepRoster(ctx))
        {
            return ApiProblems.Forbidden("caver.requires_roster_keeper");
        }

        var caver = await db.Cavers.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (caver is null)
        {
            return ApiProblems.NotFound("caver.not_found");
        }

        var existing = await ProfileDirectory.ExistingIdsAsync(db, [request.UserId], ct);
        if (!existing.Contains(request.UserId))
        {
            return ApiProblems.BadRequest("caver.user_unknown", "The user does not exist.");
        }

        if (await db.Cavers.AnyAsync(c => c.UserId == request.UserId && c.Id != id, ct))
        {
            return ApiProblems.BadRequest(
                "caver.account_already_linked", "That account already belongs to someone in the roster.");
        }

        // Overwriting a live link would strip the current holder of everything this
        // person's memberships carry — a permission edit disguised as a correction.
        // Detaching first makes that its own explicit, audited, guarded act.
        if (caver.UserId is { } linked && linked != request.UserId)
        {
            return ApiProblems.Conflict(
                "caver.account_linked", "This person already has an account. Detach it first.");
        }

        // A membership is a grant path, so attaching an account to a person whose caving
        // groups reach Full Administrators hands over the escape hatch. Reserved to
        // people who already hold it — otherwise roster-keeping would be a route to it.
        if (await fullAdminGuard.ReservedToFullAdministratorsAsync(ctx, request.UserId, [id], [], ct))
        {
            return ApiProblems.Forbidden(FullAdminGuard.GrantsFullAdminCode);
        }

        // And every other ruleset this person's caving groups are trustees of comes with the
        // link: the keeper has to hold those rules to hand them on.
        if (await trusteeBound.ExceedsCallerAsync(ctx, request.UserId, [id], [], ct))
        {
            return ApiProblems.Forbidden(AccessEntryRules.ExceedsOwnRightsCode);
        }

        caver.UserId = request.UserId;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (UniqueViolations.IsOn(e, "ix_cavers_user_id"))
        {
            // Another request linked the same account to somebody else at the same moment; the
            // unique index refused the second, and it is the refusal the check above gives.
            return ApiProblems.BadRequest(
                "caver.account_already_linked", "That account already belongs to someone in the roster.");
        }

        var projected = await ProjectAsync(db, user, ctx, [caver], ct);
        return TypedResults.Ok(projected[0]);
    }

    private static async Task<Results<Ok<CaverDto>, UnauthorizedHttpResult, ProblemHttpResult>> UnlinkAccountAsync(
        Guid id,
        SilexGisDbContext db,
        IUserContextAccessor userAccessor,
        IAccessContextAccessor accessAccessor,
        FullAdminGuard fullAdminGuard,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        var ctx = await accessAccessor.GetAsync(ct);
        if (user is null || ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!CanKeepRoster(ctx))
        {
            return ApiProblems.Forbidden("caver.requires_roster_keeper");
        }

        var caver = await db.Cavers.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (caver is null)
        {
            return ApiProblems.NotFound("caver.not_found");
        }

        // Unlinking moves rights: the account loses everything that flowed through this
        // person's memberships — including, possibly, its Full Administrators reach. Taking the
        // escape hatch away from somebody is as much a change to who holds it as handing it
        // over, so that case is reserved the same way the link is.
        if (await fullAdminGuard.ReservedToFullAdministratorsAsync(ctx, caver.UserId, [id], [], ct))
        {
            return ApiProblems.Forbidden(FullAdminGuard.RevokesFullAdminCode);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        caver.UserId = null;
        await db.SaveChangesAsync(ct);
        if (!await fullAdminGuard.AnyLiveFullAdminAsync(ct))
        {
            await transaction.RollbackAsync(ct);
            return ApiProblems.Conflict(FullAdminGuard.LastFullAdminCode,
                "Unlinking this account would leave no signed-in-capable Full Administrator.");
        }

        await transaction.CommitAsync(ct);

        var projected = await ProjectAsync(db, user, ctx, [caver], ct);
        return TypedResults.Ok(projected[0]);
    }

    /// <summary>A merge found an answer or other row changed under it and wrote nothing.</summary>
    public const string MergeRacedCode = "caver.merge_raced";

    private static async Task<Results<Ok<CaverDto>, UnauthorizedHttpResult, ProblemHttpResult>> MergeAsync(
        Guid id,
        CaverMergeRequest request,
        SilexGisDbContext db,
        IUserContextAccessor userAccessor,
        IAccessContextAccessor accessAccessor,
        FullAdminGuard fullAdminGuard,
        ITrusteeRightsBound trusteeBound,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        var ctx = await accessAccessor.GetAsync(ct);
        if (user is null || ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!CanKeepRoster(ctx))
        {
            return ApiProblems.Forbidden("caver.requires_roster_keeper");
        }

        if (request.SourceCaverId == id)
        {
            return ApiProblems.BadRequest("caver.merge_self", "A person cannot be merged into themselves.");
        }

        // Both entries are locked before anything about them is read, and stay locked until the
        // fold commits: a row that comes to name either entry meanwhile either lands before the
        // reads below see it, or waits and then lands on what the merge left behind. Read after
        // the lock and left to the removal of the duplicate, such a row would be cascaded away or
        // emptied while the merge answered that everything moved.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CaverSql.LockAsync(db, [id, request.SourceCaverId], ct);

        var target = await db.Cavers.FirstOrDefaultAsync(c => c.Id == id, ct);
        var source = await db.Cavers.FirstOrDefaultAsync(c => c.Id == request.SourceCaverId, ct);
        if (target is null || source is null)
        {
            return ApiProblems.NotFound("caver.not_found");
        }

        // Two accounts mean two people, whatever the names say. Unlink one first if they really
        // are the same person, so the merge cannot silently discard an account link.
        if (source.UserId is not null && target.UserId is not null)
        {
            return ApiProblems.BadRequest(
                "caver.merge_two_accounts", "Both entries have an account. Detach one before merging.");
        }

        // The survivor ends up with both entries' memberships and with whichever account either
        // carried, so that account gains the other entry's grant paths: the target's when the
        // account comes from the duplicate, the duplicate's when it is already the target's.
        // Either way it is an account link to a person, and it is reserved the same way the link
        // is when those paths reach Full Administrators.
        var survivingAccount = target.UserId ?? source.UserId;
        var gainedFrom = target.UserId is not null ? source.Id : target.Id;
        if (await fullAdminGuard.ReservedToFullAdministratorsAsync(ctx, survivingAccount, [gainedFrom], [], ct))
        {
            return ApiProblems.Forbidden(FullAdminGuard.GrantsFullAdminCode);
        }

        if (await trusteeBound.ExceedsCallerAsync(ctx, survivingAccount, [gainedFrom], [], ct))
        {
            return ApiProblems.Forbidden(AccessEntryRules.ExceedsOwnRightsCode);
        }

        // Everything the duplicate holds on a trip moves with it, deleted trips included — here
        // and for the answers, the tracking reports and the captions below. A deleted trip keeps
        // its rows so that putting it back is exact, and a merge that could not see them would
        // leave them naming an entry this same request then removes: the roster and the reports
        // would refuse that removal, and the answers and captions would be taken by it without a
        // word, so the trip somebody later restored would have lost a person it never dropped.
        var sourceTrips = await db.TripLogParticipants.IgnoreQueryFilters()
            .Where(p => p.CaverId == source.Id).ToListAsync(ct);
        var targetSlots = await db.TripLogParticipants.IgnoreQueryFilters()
            .Where(p => p.CaverId == target.Id)
            .Select(p => new { p.TripLogId, p.RoleId })
            .ToListAsync(ct);

        foreach (var row in sourceTrips)
        {
            // The survivor may already be on that trip doing that job; the duplicate row goes
            // rather than colliding with the uniqueness of (trip, role, person). Matched on the
            // role and not just the trip, so somebody who surveyed under one entry and led under
            // the other keeps both jobs instead of losing one to the merge. Where two rows do
            // collide, the survivor's own times and note stand: the entry being merged away is
            // the duplicate, and preferring what it says would let a stray entry overwrite what
            // somebody deliberately recorded against the person who is being kept.
            if (targetSlots.Any(s => s.TripLogId == row.TripLogId && s.RoleId == row.RoleId))
            {
                db.TripLogParticipants.Remove(row);
            }
            else
            {
                row.CaverId = target.Id;
            }
        }

        // What each entry said about coming folds the way the trips above do and not the way the
        // camps below do, because a person holds one standing answer about one subject and two
        // rows saying different things is exactly what that uniqueness exists to prevent. Where
        // both entries answered the same thing the survivor's own answer stands: the entry being
        // merged away is the duplicate, and preferring what it says would let a stray
        // half-remembered "maybe" overwrite the yes somebody deliberately gave.
        //
        // The duplicate is decided on the whole subject and not on the trip alone. An answer is
        // held about a trip or about a club event, so a comparison that looked only at the trip
        // would read every one of the survivor's event answers as the same row as every one of
        // the other entry's, and delete answers nobody gave twice.
        var sourceAnswers = await db.TripInvitations.IgnoreQueryFilters()
            .Where(x => x.CaverId == source.Id).ToListAsync(ct);
        var targetAnswered = await db.TripInvitations.IgnoreQueryFilters()
            .Where(x => x.CaverId == target.Id)
            .ToListAsync(ct);

        foreach (var answer in sourceAnswers)
        {
            if (targetAnswered.Find(x => x.TripLogId == answer.TripLogId && x.EventId == answer.EventId) is { } standing)
            {
                // The survivor's row gives way in one case: it was withdrawn and the duplicate's was
                // not. The person is still asked under that entry, and folding the two must not take
                // them off a list they are on.
                if (standing.WithdrawnAt is not null && answer.WithdrawnAt is null)
                {
                    TripInvitationRules.TakeOver(standing, answer);
                }

                db.TripInvitations.Remove(answer);
            }
            else
            {
                answer.CaverId = target.Id;
            }
        }

        // A camp's roster follows the fold whole, and unlike the trips above nothing is dropped.
        // There is no uniqueness to collide with — a person may leave a camp and come back, so two
        // rows for one person in one role on one camp is an ordinary record of two stays — and
        // where the survivor already holds an overlapping stay on the same camp the answer is both
        // rows, overlapping, which is exactly what the table allows. Collapsing them would mean
        // deciding that two intervals recorded against two entries were one stay, and the merge
        // has no evidence of that: a duplicate entry exists precisely because somebody wrote the
        // same fortnight down twice, or wrote two different ones down. Whoever keeps the camp can
        // correct an interval afterwards; a row this path dropped is not recoverable.
        var sourceStays = await db.ExpeditionRoster.Where(r => r.CaverId == source.Id).ToListAsync(ct);
        foreach (var stay in sourceStays)
        {
            stay.CaverId = target.Id;
        }

        // Tracking history follows the fold whole, like the camp roster: every report is a
        // dated fact about where the person was, two entries' reports interleave into one
        // timeline, and there is no uniqueness to collide with. Dropping any of them would
        // erase the safety record the log exists to keep.
        //
        // Read past the model's filter, which hides two things at once and both have to be seen
        // here: the reports of a deleted trip, and the reports somebody took off a log. A removed
        // report still holds its person by the foreign key and is still theirs — put back
        // tomorrow, it has to come back about the entry that survived, and the duplicate could not
        // be removed at all while a row this read missed went on naming it.
        //
        // The notes about the cave on those same trips are about nobody: they are neither of the
        // two entries' reports, are matched by neither read below, and stay exactly as they are.
        var sourceReports = await db.TripPositionEvents.IgnoreQueryFilters()
            .Where(e => e.CaverId == source.Id).ToListAsync(ct);
        // The acts of reporting the survivor already holds a report of, trip by trip — removed
        // reports and deleted trips included, for the reason above and because the rule they are
        // read for is the table's, which knows nothing of either.
        var survivorActs = (await db.TripPositionEvents.IgnoreQueryFilters()
                .Where(e => e.CaverId == target.Id
                    && EF.Property<Guid?>(e, TripPositionEvent.ClientKeyProperty) != null)
                .Select(e => new { e.TripLogId, Act = EF.Property<Guid?>(e, TripPositionEvent.ClientKeyProperty) })
                .ToListAsync(ct))
            .Select(x => (x.TripLogId, x.Act))
            .ToHashSet();
        foreach (var report in sourceReports)
        {
            report.CaverId = target.Id;
            // One act of reporting writes a row per person and may not hold two about the same
            // one. Where both entries were named by the same act, moving the row as it is would
            // make exactly that pair, and the fold would fail on the constraint. Only there does
            // the row that moves stop claiming its act; the survivor's own row of that act still
            // does, so a late re-send is still recognised and still writes nothing. Everywhere
            // else the row keeps its key: it may be the only report of its act, and a re-send
            // that could not find it would be refused for naming an entry that no longer exists
            // although what it sent is on the log.
            var act = db.Entry(report).Property<Guid?>(TripPositionEvent.ClientKeyProperty);
            if (act.CurrentValue is not null && survivorActs.Contains((report.TripLogId, act.CurrentValue)))
            {
                act.CurrentValue = null;
            }
        }

        // What a published trip page called the duplicate follows them, unless the survivor is
        // already called something on that trip — then the survivor's own name stands, because
        // one person on one page has one caption and the surviving entry is the one being kept.
        // Moved rather than left to the foreign key: the row would otherwise go with the
        // duplicate, and silently un-naming somebody a page has been showing by name for two
        // days is a worse answer than either choice above.
        var sourceLabels = await db.TripTrackingParticipants.IgnoreQueryFilters()
            .Where(p => p.CaverId == source.Id).ToListAsync(ct);
        var targetLabelTrips = await db.TripTrackingParticipants.IgnoreQueryFilters()
            .Where(p => p.CaverId == target.Id)
            .Select(p => p.TripLogId)
            .ToListAsync(ct);

        foreach (var label in sourceLabels)
        {
            if (targetLabelTrips.Contains(label.TripLogId))
            {
                db.TripTrackingParticipants.Remove(label);
            }
            else
            {
                label.CaverId = target.Id;
            }
        }

        // The number each of them holds in a trip's party folds too, by the rule its one writer
        // owns: the survivor takes over a number only the duplicate held, and keeps the lower
        // where both held one. Read past the deleted-trip filter like the rows above, and for the
        // same reason — a trip put back afterwards must come back numbered as it was.
        var sourceNumbers = await db.TripPartyNumbers.IgnoreQueryFilters()
            .Where(n => n.CaverId == source.Id).ToListAsync(ct);
        var targetNumbers = await db.TripPartyNumbers.IgnoreQueryFilters()
            .Where(n => n.CaverId == target.Id).ToListAsync(ct);
        TripPartyNumbers.Fold(sourceNumbers, targetNumbers, target.Id);

        var sourceMemberships = await db.CavingGroupMemberships.Where(m => m.CaverId == source.Id).ToListAsync(ct);
        var targetGroups = await db.CavingGroupMemberships
            .Where(m => m.CaverId == target.Id)
            .Select(m => m.CavingGroupId)
            .ToListAsync(ct);

        foreach (var membership in sourceMemberships)
        {
            if (targetGroups.Contains(membership.CavingGroupId))
            {
                db.CavingGroupMemberships.Remove(membership);
            }
            else
            {
                membership.CaverId = target.Id;
            }
        }

        // Resource-link members follow the fold like trips and memberships do: what
        // named the duplicate now names the survivor, except where the survivor is
        // already a whole member of the same link — the duplicate row goes rather than
        // colliding with one-whole-member-per-target.
        var sourceLinkMembers = await db.ResLinkMembers
            .Where(m => m.EntityType == AttachedEntityType.Caver && m.EntityId == source.Id)
            .ToListAsync(ct);
        var targetLinkIds = await db.ResLinkMembers
            .Where(m => m.EntityType == AttachedEntityType.Caver && m.EntityId == target.Id)
            .Select(m => m.ResLinkId)
            .ToListAsync(ct);

        foreach (var linkMember in sourceLinkMembers)
        {
            if (targetLinkIds.Contains(linkMember.ResLinkId))
            {
                db.ResLinkMembers.Remove(linkMember);
            }
            else
            {
                linkMember.EntityId = target.Id;
            }
        }

        // Phone users who were the duplicate are the survivor now, under the same source: the
        // statement "this phone user is that person" was about the person, not about which of
        // two rows the roster kept for them. Left alone, removing the duplicate would unlink them.
        var phoneUsers = await db.DevicePersons.Where(p => p.CaverId == source.Id).ToListAsync(ct);
        foreach (var phoneUser in phoneUsers)
        {
            phoneUser.CaverId = target.Id;
        }

        // The photographs credited to the duplicate are the survivor's photographs. The credit's
        // foreign key empties itself when its person is removed — right for a person deleted from
        // the roster, whose credit has nobody left to name — so without this the removal below
        // would erase every credit the duplicate held, and nothing could put them back.
        var credited = await db.PhotoDetails.Where(p => p.PhotographerCaverId == source.Id).ToListAsync(ct);
        foreach (var photo in credited)
        {
            photo.PhotographerCaverId = target.Id;
        }

        // A name a linked repository's survey gives, bound to the duplicate, is bound to the
        // survivor: somebody decided that name is this person. The binding empties itself when its
        // person is removed, so left alone the removal below would reopen every name the duplicate
        // held, and the next reading would ask again what was already answered. What the last
        // reading proposed moves too, so the proposal still names an entry that exists.
        var surveyNames = await db.PipelineSurveyPeople
            .Where(p => p.CaverId == source.Id || p.ProposedCaverId == source.Id).ToListAsync(ct);
        foreach (var name in surveyNames)
        {
            if (name.CaverId == source.Id)
            {
                name.CaverId = target.Id;
            }

            if (name.ProposedCaverId == source.Id)
            {
                name.ProposedCaverId = target.Id;
            }
        }

        target.UserId ??= source.UserId;
        target.Email ??= source.Email;
        target.Phone ??= source.Phone;
        target.Notes = string.IsNullOrWhiteSpace(source.Notes)
            ? target.Notes
            : string.IsNullOrWhiteSpace(target.Notes) ? source.Notes : $"{target.Notes}\n{source.Notes}";

        // Merging repoints memberships and can move the account link — both carry
        // inherited rights, so the whole fold must not orphan Full Administrators; the
        // transaction opened with the locks above holds it.

        // Cleared first: the account link is unique, and both rows exist until the save.
        // The fold rewrites and removes answers about coming, which carry a last-change token: a
        // person answering while their entry is being merged away leaves the fold holding a row
        // that is no longer as it was read, and the merge is refused whole instead of overwriting
        // an answer it never saw.
        try
        {
            source.UserId = null;
            await db.SaveChangesAsync(ct);

            db.Cavers.Remove(source);
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(ct);
            return ApiProblems.Conflict(
                MergeRacedCode,
                "Something about one of these entries changed while they were being merged, so "
                + "nothing was merged. Open the entry again and repeat the merge.");
        }

        if (!await fullAdminGuard.AnyLiveFullAdminAsync(ct))
        {
            await transaction.RollbackAsync(ct);
            return ApiProblems.Conflict(FullAdminGuard.LastFullAdminCode,
                "This merge would leave no signed-in-capable Full Administrator.");
        }

        await transaction.CommitAsync(ct);

        var projected = await ProjectAsync(db, user, ctx, [target], ct);
        return TypedResults.Ok(projected[0]);
    }

    /// <summary>
    /// Applies the disclosure rule to a batch, resolving each linked account's own settings so
    /// the roster can never show more than that person's profile would.
    /// </summary>
    private static async Task<List<CaverDto>> ProjectAsync(
        SilexGisDbContext db,
        UserContext user,
        AccessContext ctx,
        IReadOnlyList<Caver> cavers,
        CancellationToken ct)
    {
        if (cavers.Count == 0)
        {
            return [];
        }

        var canKeepRoster = CanKeepRoster(ctx);
        var ids = cavers.Select(c => c.Id).ToList();

        var memberships = await (
            from membership in db.CavingGroupMemberships.AsNoTracking()
            join grp in db.CavingGroups.AsNoTracking() on membership.CavingGroupId equals grp.Id
            where ids.Contains(membership.CaverId)
            select new { membership.CaverId, membership.CavingGroupId, grp.Name, membership.Role })
            .ToListAsync(ct);

        var accountIds = cavers.Where(c => c.UserId is not null).Select(c => c.UserId!.Value).ToList();
        var profiles = await ProfileDirectory.ResolveAsync(db, user, accountIds, ct);
        var labels = await CaverDirectory.ResolveLabelsAsync(db, user, ids, ct);

        return [.. cavers.Select(caver =>
        {
            // For an account holder the profile projection has already applied their own
            // settings; the disclosure rule itself has one home in CaverProtection.
            var profile = caver.UserId is { } userId ? profiles.GetValueOrDefault(userId) : null;
            var projected = CaverProtection.Project(caver, canKeepRoster, profile);

            return new CaverDto(
                projected.Id,
                labels.GetValueOrDefault(caver.Id) ?? projected.FullName,
                projected.UserId,
                projected.Email,
                projected.Phone,
                projected.Notes,
                [.. memberships
                    .Where(m => m.CaverId == caver.Id)
                    .OrderBy(m => m.Name)
                    .Select(m => new CaverMembershipDto(m.CavingGroupId, m.Name, m.Role))],
                // Travels with the name it abbreviates: it says less than that name does, so a
                // caller shown one is told nothing more by being shown the other.
                caver.ShortName);
        })];
    }

    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
