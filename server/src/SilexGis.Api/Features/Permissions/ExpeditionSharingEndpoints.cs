// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Permissions;

/// <summary>One rule a camp's sharing holds, and how much of the camp currently carries it.</summary>
/// <param name="Trips">
/// Member trips carrying this rule right now. Fewer than the camp has means trips the sharing
/// has not reached: ones that joined after it was last applied, and ones that refused it
/// because whoever applied it could not administer them. Applying again covers the first kind,
/// and the second once their owners have delegated.
/// </param>
public sealed record ExpeditionSharedRuleDto(
    AccessSubjectKind SubjectKind,
    Guid SubjectId,
    string? SubjectName,
    AccessEffect Effect,
    AccessAction Actions,
    int Trips);

/// <summary>A member trip that does not carry all of the camp's sharing, which this caller may read.</summary>
/// <param name="Reason">
/// What would keep it out if this caller applied the sharing again now; null when nothing would,
/// so that applying again covers it.
/// </param>
public sealed record ExpeditionUncoveredTripDto(Guid Id, string Title, CascadeSkipReason? Reason);

/// <summary>What a camp's sharing comes to: its rules, and how many trips it has to reach.</summary>
/// <param name="UncoveredTrips">
/// The trips it does not reach as things stand that this caller may read, in the order the camp
/// lists its trips. Empty while the camp shares nothing.
/// </param>
/// <param name="UncoveredTripsNotNamed">
/// How many further trips it does not reach: ones this caller may not read, so a number and
/// nothing else.
/// </param>
public sealed record ExpeditionSharingDto(
    int MemberTrips,
    IReadOnlyList<ExpeditionSharedRuleDto> Rules,
    IReadOnlyList<ExpeditionUncoveredTripDto> UncoveredTrips,
    int UncoveredTripsNotNamed);

/// <summary>A member trip the sharing did not reach, named because this caller may read it.</summary>
/// <param name="Reason">
/// What stands in the way, which is a fact about the caller's own rights on a trip they can
/// already open: they may not administer its rules, or they asked to pass on more than they
/// hold on it.
/// </param>
public sealed record ExpeditionSkippedTripDto(Guid Id, string Title, CascadeSkipReason Reason);

/// <summary>
/// What applying a camp's sharing did: the sharing as it now stands, how many of the camp's
/// trips took it, and the ones that did not.
/// </summary>
/// <param name="Sharing">The camp's sharing after the act, exactly as the read answers it.</param>
/// <param name="SharedTrips">Member trips that carry the applied rules after this act.</param>
/// <param name="SkippedTrips">
/// The trips that refused it and that this caller may read, in the order the camp lists its
/// trips. Empty when every trip took it.
/// </param>
/// <param name="SkippedTripsNotNamed">
/// How many further trips refused it. They are trips this caller may not read, so they are a
/// number here and nothing else — a camp may gather a trip its organiser cannot open, and
/// naming it in the answer to an unrelated act would be how they learned it exists.
/// </param>
public sealed record ExpeditionSharingOutcomeDto(
    ExpeditionSharingDto Sharing,
    int SharedTrips,
    IReadOnlyList<ExpeditionSkippedTripDto> SkippedTrips,
    int SkippedTripsNotNamed);

/// <summary>
/// Sharing a camp, which reaches the trips the camp gathered: one rule written onto each of
/// them, marked with the camp that wrote it.
/// </summary>
/// <remarks>
/// <para>
/// Three deliberate acts rather than one settled state, because that is what an account of who
/// may reach what needs to be able to show. Applying adds and restates; re-applying carries the
/// same rules onto trips that joined since, which nothing does by itself; withdrawing removes
/// exactly the rows this camp wrote and touches nothing else. Each writes a row of its own on
/// the camp's trail, so the act is legible even when the rules it wrote are not new.
/// </para>
/// <para>
/// Every one of them takes the right to administer the camp's rules — the same right the camp's
/// own permissions tab takes — and each rule is then bounded again at the trip it lands on. The
/// camp is where a person asks; each trip is what answers, and answers for itself: a trip that
/// refuses is skipped and said to have been, and the rest are shared.
/// </para>
/// </remarks>
public static class ExpeditionSharingEndpoints
{
    private const string NotFoundCode = "expedition.not_found";

    /// <summary>A camp asked to re-apply sharing it does not have.</summary>
    private const string NothingSharedCode = "expedition_sharing.nothing_shared";

    public static RouteGroupBuilder MapExpeditionSharingEndpoints(this RouteGroupBuilder api)
    {
        var sharing = api.MapGroup("/expeditions/{id:guid}/sharing").WithTags("Permissions");

        sharing.MapGet("/", ReadAsync)
            .WithSummary("What this camp's sharing grants, how many of its trips carry it, and which do not: by name "
                + "where the caller may read the trip, and as a count otherwise.");
        sharing.MapPost("/", ApplyAsync).WithValidation<ExpeditionShareRequest>()
            .WithSummary(
                "Shares this camp: one rule onto every trip it gathers that the caller may "
                + "administer, bounded at each trip by what the caller holds there, and says "
                + "which trips it skipped. Adds and restates; never removes.");
        sharing.MapPost("/re-apply", ReapplyAsync)
            .WithSummary(
                "Carries this camp's sharing onto the trips it does not reach yet — ones that "
                + "joined since it was applied, and ones skipped then that the caller may now "
                + "administer. A trip joining is not covered by itself: this is the act that covers it.");
        sharing.MapDelete("/", WithdrawAsync)
            .WithSummary(
                "Withdraws every rule this camp's sharing wrote, and only those: a rule of the "
                + "same shape authored on a trip's own tab stays.");

        return api;
    }

    private static async Task<Results<Ok<ExpeditionSharingDto>, UnauthorizedHttpResult, ProblemHttpResult>> ReadAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessService access,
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

        var (expedition, problem) = await ResolveAsync(db, access, ctx, id, ct);
        if (problem is not null)
        {
            return problem;
        }

        return TypedResults.Ok(await SharingAsync(db, access, ctx, user, expedition!.Id, ct));
    }

    private static async Task<Results<Ok<ExpeditionSharingOutcomeDto>, UnauthorizedHttpResult, ProblemHttpResult>> ApplyAsync(
        Guid id,
        ExpeditionShareRequest request,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        ICurrentUser currentUser,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        var (expedition, problem) = await ResolveAsync(db, access, ctx, id, ct);
        if (problem is not null)
        {
            return problem;
        }

        var outcome = await ExpeditionAccessCascade.StageAsync(db, access, ctx, id, request.Entries, ct);
        if (outcome.Problem is not null)
        {
            return outcome.Problem;
        }

        await SaveAsAppliedAsync(db, currentUser, expedition!.Id, "applied", outcome, request.Entries, ct);
        return TypedResults.Ok(Answer(outcome, await SharingAsync(db, access, ctx, user, expedition.Id, ct)));
    }

    /// <summary>
    /// The camp's sharing as it now stands, applied again over the membership as it now stands.
    /// </summary>
    /// <remarks>
    /// Coverage is a deliberate act somebody performs. A trip joining a camp does not inherit
    /// the camp's sharing on its own: a grant nobody performed is a grant nobody can be asked
    /// about, and the trip's owner would find their trip shared by a membership change. So the
    /// rules stay where they were written and somebody says, in as many words, "and the ones
    /// that joined since" — which is a line in the trail with a person's name on it. It is
    /// also how a trip skipped when the sharing was applied is picked up once its owner has
    /// let the organiser administer it: the same act, judged at each trip again as it now stands.
    /// </remarks>
    private static async Task<Results<Ok<ExpeditionSharingOutcomeDto>, UnauthorizedHttpResult, ProblemHttpResult>> ReapplyAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        ICurrentUser currentUser,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        var (expedition, problem) = await ResolveAsync(db, access, ctx, id, ct);
        if (problem is not null)
        {
            return problem;
        }

        var entries = await SharedRulesAsync(db, id, ct);
        if (entries.Count == 0)
        {
            return ApiProblems.Conflict(NothingSharedCode, "This camp shares nothing to re-apply.");
        }

        var outcome = await ExpeditionAccessCascade.StageAsync(db, access, ctx, id, entries, ct);
        if (outcome.Problem is not null)
        {
            return outcome.Problem;
        }

        await SaveAsAppliedAsync(db, currentUser, expedition!.Id, "re-applied", outcome, entries, ct);
        return TypedResults.Ok(Answer(outcome, await SharingAsync(db, access, ctx, user, expedition.Id, ct)));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> WithdrawAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        ICurrentUser currentUser,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var (expedition, problem) = await ResolveAsync(db, access, ctx, id, ct);
        if (problem is not null)
        {
            return problem;
        }

        // The marker, and nothing but the marker. Matching instead on subject, effect, actions
        // and reach would take with it a rule of the same shape somebody authored on a trip's
        // own tab, and they would never learn why the access they granted went away.
        //
        // A camp's sharing may carry denies, and withdrawing one lifts it on every trip it was
        // written to, so each is bounded at its own trip exactly as removing it there by hand
        // would be; the allows only ever take access away and pass. Loaded and removed rather
        // than deleted in one statement, so the trail carries the withdrawal.
        var written = await db.AccessEntries
            .Where(e => e.GrantedViaExpeditionId == expedition!.Id)
            .ToListAsync(ct);
        if (await AccessEntryMapping.RejectRemovalsAsync(db, ctx, written, ct) is { } refused)
        {
            return refused;
        }

        db.AccessEntries.RemoveRange(written);

        Record(db, currentUser, expedition!.Id, "withdrawn",
            new ExpeditionCascadeOutcome(null, 0, 0, 0, 0, 0, [], 0), withdrawn: written.Count);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// What the act did, as it is told to whoever performed it. The skipped trips arrive here
    /// already decided — the writer hands on only the ones this caller may read, and a count of
    /// the rest — so nothing in this mapping could name a trip the caller cannot open.
    /// </summary>
    private static ExpeditionSharingOutcomeDto Answer(
        ExpeditionCascadeOutcome outcome, ExpeditionSharingDto sharing) => new(
            sharing,
            outcome.Shared,
            [.. outcome.Skipped.Select(x => new ExpeditionSkippedTripDto(x.TripId, x.Title, x.Reason))],
            outcome.SkippedNotNamed);

    /// <summary>
    /// The camp, and the right to administer its rules. A camp the caller cannot read answers
    /// the same way as one that is not there, which is how every other refusal in this
    /// application declines to say whether a thing exists.
    /// </summary>
    private static async Task<(Expedition? Expedition, ProblemHttpResult? Problem)> ResolveAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, Guid id, CancellationToken ct)
    {
        var expedition = await db.Expeditions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (expedition is null)
        {
            return (null, ApiProblems.NotFound(NotFoundCode));
        }

        if ((await access.DecideAsync(ctx, AccessAction.ManagePermissions, expedition, ct)).Allowed)
        {
            return (expedition, null);
        }

        return (null, (await access.DecideAsync(ctx, AccessAction.Read, expedition, ct)).Allowed
            ? ApiProblems.Forbidden()
            : ApiProblems.NotFound(NotFoundCode));
    }

    /// <summary>
    /// The camp's sharing as it was applied last, read back from the rows it wrote.
    /// </summary>
    /// <remarks>
    /// One subject and effect can carry different actions on different trips: an apply leaves a
    /// trip it skipped exactly as an earlier apply wrote it. The camp's rule is then the one the
    /// latest apply asked for, which is the action set on the most recently stamped row of that
    /// rule — every apply stamps each row that carries what it asked (see
    /// <see cref="SaveAsAppliedAsync"/>). Neither the row id (a restated row keeps its id) nor an
    /// unstamped modification time (an apply that finds a trip already carrying the rule changes
    /// nothing there) answers it.
    /// <para>
    /// The answer rests on the latest apply's rows still being there, and they can go: a trip that
    /// leaves the camp takes its camp rows with it. When every trip the latest apply reached has
    /// left, while a trip it skipped is still in the camp, the newest surviving row is the skipped
    /// trip's older one, and a re-apply restates that older rule rather than the one applied last.
    /// Keeping the requested rule set on the camp itself, where no trip leaving can take it, is
    /// what would close that case.
    /// </para>
    /// </remarks>
    private static async Task<List<ExpeditionShareEntryWrite>> SharedRulesAsync(
        SilexGisDbContext db, Guid expeditionId, CancellationToken ct)
    {
        var rows = await db.AccessEntries.AsNoTracking()
            .Where(e => e.GrantedViaExpeditionId == expeditionId && e.SubjectKind != null)
            .OrderBy(e => e.UpdatedAt).ThenBy(e => e.Id)
            .ToListAsync(ct);

        return
        [
            .. rows
                .GroupBy(e => (e.SubjectKind!.Value, e.SubjectId!.Value, e.Effect))
                .Select(g => new ExpeditionShareEntryWrite(
                    g.Key.Item1, g.Key.Item2, g.Key.Item3, g.Last().Actions)),
        ];
    }

    private static async Task<ExpeditionSharingDto> SharingAsync(
        SilexGisDbContext db,
        IAccessService access,
        AccessContext ctx,
        UserContext user,
        Guid expeditionId,
        CancellationToken ct)
    {
        var rows = await db.AccessEntries.AsNoTracking()
            .Where(e => e.GrantedViaExpeditionId == expeditionId && e.SubjectKind != null)
            .ToListAsync(ct);
        var memberTrips = (await db.ExpeditionTrips.AsNoTracking()
            .Where(m => m.ExpeditionId == expeditionId)
            .Select(m => m.TripLogId)
            .ToListAsync(ct)).ToHashSet();

        var userIds = rows.Where(x => x.SubjectKind == AccessSubjectKind.User)
            .Select(x => x.SubjectId!.Value).Distinct().ToList();
        var cavingGroupIds = rows.Where(x => x.SubjectKind == AccessSubjectKind.CavingGroup)
            .Select(x => x.SubjectId!.Value).Distinct().ToList();
        // Resolved rather than projected: the label a subject may be shown under is a rule
        // with one home, and it is never their address.
        var userNames = await ProfileDirectory.ResolveLabelsAsync(db, user, userIds, ct);
        var cavingGroupNames = await db.CavingGroups.AsNoTracking()
            .Where(g => cavingGroupIds.Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, g => g.Name, ct);

        var rules = rows
            .GroupBy(e => (e.SubjectKind!.Value, e.SubjectId!.Value, e.Effect, e.Actions))
            .Select(g => new ExpeditionSharedRuleDto(
                g.Key.Item1,
                g.Key.Item2,
                g.Key.Item1 == AccessSubjectKind.User
                    ? userNames.GetValueOrDefault(g.Key.Item2)
                    : cavingGroupNames.GetValueOrDefault(g.Key.Item2),
                g.Key.Item3,
                g.Key.Item4,
                // Counted over the trips the camp has now. A deleted trip keeps the rules a
                // camp wrote onto it, so that putting it back is exact, but it is in no camp
                // while it is deleted — and counting its rows would let a rule read as covering
                // more trips than the camp holds.
                g.Select(e => e.ScopeId).Distinct().Count(id => id is { } tripId && memberTrips.Contains(tripId))))
            .OrderBy(r => r.SubjectKind).ThenBy(r => r.SubjectName ?? string.Empty, StringComparer.Ordinal)
            .ToList();

        var (uncovered, notNamed) = await ExpeditionAccessCascade.UncoveredAsync(
            db, access, ctx, expeditionId, await SharedRulesAsync(db, expeditionId, ct), ct);
        return new ExpeditionSharingDto(memberTrips.Count, rules, uncovered, notNamed);
    }

    /// <summary>
    /// Saves an apply or a re-apply: the rows it staged, its line on the camp's trail, and the
    /// stamp that makes it the camp's latest decision.
    /// </summary>
    /// <remarks>
    /// After the save, every row of this camp that carries exactly a rule the act asked for is
    /// stamped with one moment — the rows it wrote or restated, and the ones it found already
    /// right, which the save itself leaves alone. That is what lets a later re-apply tell the
    /// rule applied last from a row an earlier apply left on a trip this one skipped, without a
    /// copy of the rule set kept anywhere else. The stamp is written past the change tracker
    /// because it changes nothing a person decided: recording it as an edit of every covered
    /// row would put a line on each trip's history for every apply. One transaction, so an act
    /// either lands with its stamp or not at all.
    /// </remarks>
    private static async Task SaveAsAppliedAsync(
        SilexGisDbContext db,
        ICurrentUser currentUser,
        Guid expeditionId,
        string act,
        ExpeditionCascadeOutcome outcome,
        IReadOnlyList<ExpeditionShareEntryWrite> entries,
        CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        Record(db, currentUser, expeditionId, act, outcome);
        await db.SaveChangesAsync(ct);

        var appliedAt = DateTimeOffset.UtcNow;
        foreach (var entry in entries)
        {
            await db.AccessEntries
                .Where(e => e.GrantedViaExpeditionId == expeditionId
                    && e.SubjectKind == entry.SubjectKind
                    && e.SubjectId == entry.SubjectId
                    && e.Effect == entry.Effect
                    && e.Actions == entry.Actions)
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.UpdatedAt, appliedAt), ct);
        }

        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// The act itself, on the camp's trail. The rules the act wrote carry their own rows and
    /// point back here, but an act that restated what was already in place writes none of them
    /// — and "somebody re-applied this camp's sharing and it changed nothing" is exactly the
    /// line a person reconstructing who granted what needs to be able to read.
    /// </summary>
    private static void Record(
        SilexGisDbContext db,
        ICurrentUser currentUser,
        Guid expeditionId,
        string act,
        ExpeditionCascadeOutcome outcome,
        int withdrawn = 0)
    {
        db.Set<AuditEntry>().Add(new AuditEntry
        {
            UserId = currentUser.UserId,
            Action = AuditActions.PermissionChanged,
            EntityType = nameof(Expedition),
            EntityId = expeditionId.ToString(),
            Changes = JsonSerializer.Serialize(
                new Dictionary<string, Dictionary<string, object?>>
                {
                    ["Sharing"] = new() { ["old"] = null, ["new"] = act },
                    ["Trips"] = new() { ["old"] = null, ["new"] = outcome.Trips },
                    // How many, and never which: the camp's trail is read by everybody who may
                    // read the camp, which is a wider audience than any one of its trips has.
                    ["TripsSkipped"] = new() { ["old"] = null, ["new"] = outcome.SkippedTrips },
                    ["RulesWritten"] = new() { ["old"] = null, ["new"] = outcome.Written },
                    ["RulesRestated"] = new() { ["old"] = null, ["new"] = outcome.Updated },
                    ["RulesWithdrawn"] = new() { ["old"] = null, ["new"] = withdrawn },
                }),
        });
    }
}
