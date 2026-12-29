// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Import;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>What a person does with a row of a link's survey evidence.</summary>
public enum SurveyAct
{
    /// <summary>Binds the row to an existing thing.</summary>
    Bind,

    /// <summary>Makes the thing, then binds the row to it.</summary>
    Create,

    /// <summary>Says the row names nothing of this installation; it is proposed no more.</summary>
    Ignore,

    /// <summary>Opens a decided row again; what it was bound to stays.</summary>
    Reopen,

    /// <summary>Clears a binding; what it was bound to stays.</summary>
    Unbind,

    /// <summary>Moves the entrance a station is bound to to the station's place.</summary>
    Move,
}

/// <summary>Why an act was refused: the status, the stable code, and what the caller lacks or what stands in the way.</summary>
/// <param name="Status">The HTTP status the route answers.</param>
/// <param name="Code">The stable code.</param>
/// <param name="Needs">For a missing right: which — <c>roster</c>, <c>trip</c>, <c>cave</c>, <c>entrance</c> or <c>feature</c>.</param>
/// <param name="Existing">For a name somebody of the roster already has: that person, when the caller may read people.</param>
public sealed record SurveyActRefusal(int Status, string Code, string? Needs = null, Guid? Existing = null);

/// <summary>A survey session as a new trip would be filled in from it.</summary>
/// <param name="Session">The session.</param>
/// <param name="People">The roster people its team is bound to, each once; empty for a caller who may not read people.</param>
/// <param name="NotFilledIn">The survey's own text of the names that fill nothing in: nobody is bound to them, or the caller may not be told who is.</param>
public sealed record NewTripSession(PipelineSurveySession Session, IReadOnlyList<Guid> People, IReadOnlyList<string> NotFilledIn);

/// <summary>What the ordinary form for a new trip is filled in with from a survey session.</summary>
/// <param name="CaveId">The cave the session surveyed.</param>
/// <param name="CaveName">Its name.</param>
/// <param name="CaveProtected">
/// The cave's location is protected, so its name does not belong in a text more people read than may
/// see the cave — a trip's title is one.
/// </param>
/// <param name="TripsThatDay">Trips the caller may read that list the cave on that day already; none counted for a session with no day.</param>
/// <param name="Sessions">The session asked about first, then the other open sessions of that day in that cave.</param>
public sealed record NewTripDraft(Guid CaveId, string? CaveName, bool CaveProtected, int TripsThatDay, IReadOnlyList<NewTripSession> Sessions);

/// <summary>
/// The acts on a link's survey evidence — a name of the survey bound to a roster person, a session to
/// a trip. The link's floor and its Edit right are the caller's to have asked; each act then asks
/// what the bound thing's own route asks, and writes only what it says it writes.
/// </summary>
/// <remarks>
/// <para>
/// Every act takes its row <c>FOR UPDATE</c> and is refused unless the row is in the state the act
/// starts from, so a double click or two people at once decide a row once.
/// </para>
/// <para>
/// The roster's two rules — who may read people, who may keep the roster — are answered by the
/// caller and passed in: they have one definition, kept where this layer cannot reach it, and a
/// second copy here would drift from it.
/// </para>
/// </remarks>
public static class SurveyBindings
{
    /// <summary>The right a refused act lacks: the roster's.</summary>
    public const string NeedsRoster = "roster";

    /// <summary>The right a refused act lacks: changing the trip.</summary>
    public const string NeedsTrip = "trip";

    /// <summary>The role under which a bound session names its cave on the trip.</summary>
    public const string SurveyedRole = "trip-surveyed";

    /// <summary>
    /// Binds, creates, ignores or reopens one name of the link's survey. <paramref name="mayReadPeople"/>
    /// and <paramref name="mayKeepRoster"/> are the roster's rules, asked of the caller by the route.
    /// </summary>
    public static async Task<SurveyActRefusal?> PersonAsync(
        SilexGisDbContext db,
        PipelineProject project,
        Guid personId,
        SurveyAct act,
        Guid? caverId,
        string? fullName,
        bool mayReadPeople,
        bool mayKeepRoster,
        Guid binder,
        DateTimeOffset now,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(project);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PipelineEvidenceSql.LockPersonAsync(db, personId, ct);
        var row = await db.PipelineSurveyPeople.FirstOrDefaultAsync(p => p.Id == personId && p.PipelineProjectId == project.Id, ct);
        if (row is null)
        {
            return new SurveyActRefusal(404, DataOutCodes.Data.NotFound);
        }

        var from = act is SurveyAct.Reopen or SurveyAct.Unbind
            ? row.State != PipelineEvidenceState.Open
            : row.State == PipelineEvidenceState.Open;
        if (!from)
        {
            return new SurveyActRefusal(409, DataOutCodes.Data.StateChanged);
        }

        switch (act)
        {
            case SurveyAct.Bind:
                if (!mayReadPeople)
                {
                    return new SurveyActRefusal(403, DataOutCodes.Data.RightRequired, NeedsRoster);
                }

                if (caverId is not { } chosen || !await db.Cavers.AnyAsync(c => c.Id == chosen, ct))
                {
                    return new SurveyActRefusal(404, "caver.not_found");
                }

                Decide(row, PipelineEvidenceState.Bound, chosen, binder, now);
                break;

            case SurveyAct.Create:
                // Both of the roster's rules: a person is made only after looking whether the name
                // is somebody's already, and that look must answer nothing to a caller who may not
                // read people — the one answer for them is this refusal, whatever the roster holds.
                if (!mayKeepRoster || !mayReadPeople)
                {
                    return new SurveyActRefusal(403, DataOutCodes.Data.RightRequired, NeedsRoster);
                }

                var name = (fullName ?? string.Empty).Trim();
                if (!TripImportNames.MayCreatePerson(name, allowAbbreviated: false))
                {
                    return new SurveyActRefusal(422, DataOutCodes.Data.NameNotAPerson);
                }

                // Looked for first: the roster's writer takes an exact name for the oldest entry
                // that holds it, so "create" would otherwise bind a stranger and create nobody.
                var holder = await db.Cavers.AsNoTracking()
                    .Where(c => c.FullName == name)
                    .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
                    .Select(c => (Guid?)c.Id)
                    .FirstOrDefaultAsync(ct);
                if (holder is not null)
                {
                    return new SurveyActRefusal(409, DataOutCodes.Data.PersonExists, Existing: holder);
                }

                var made = await CaverNames.ResolveAsync(db, [name], ct);
                Decide(row, PipelineEvidenceState.Bound, made.IdOf(name), binder, now);
                break;

            case SurveyAct.Ignore:
                Decide(row, PipelineEvidenceState.Ignored, null, binder, now);
                break;

            default:
                Decide(row, PipelineEvidenceState.Open, null, binder, now);
                break;
        }

        Audit(db, project, binder, "person", row.Id, act);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return null;
    }

    /// <summary>
    /// Binds, unbinds, ignores or reopens one session of the link's survey. Binding names the
    /// target's cave on the trip under <see cref="SurveyedRole"/>, in the binder's name; unbinding
    /// leaves that naming, which is the trip's.
    /// </summary>
    public static async Task<SurveyActRefusal?> SessionAsync(
        SilexGisDbContext db,
        IAccessService access,
        AccessContext ctx,
        PipelineProject project,
        Guid sessionId,
        SurveyAct act,
        Guid? tripLogId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(project);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PipelineEvidenceSql.LockSessionAsync(db, sessionId, ct);
        var row = await db.PipelineSurveySessions.FirstOrDefaultAsync(s => s.Id == sessionId && s.PipelineProjectId == project.Id, ct);
        if (row is null)
        {
            return new SurveyActRefusal(404, DataOutCodes.Data.NotFound);
        }

        var from = act switch
        {
            SurveyAct.Unbind => row.State == PipelineEvidenceState.Bound,
            SurveyAct.Reopen => row.State != PipelineEvidenceState.Open,
            _ => row.State == PipelineEvidenceState.Open,
        };
        if (!from)
        {
            return new SurveyActRefusal(409, DataOutCodes.Data.StateChanged);
        }

        switch (act)
        {
            case SurveyAct.Bind:
                var trip = tripLogId is { } id ? await db.TripLogs.FirstOrDefaultAsync(t => t.Id == id, ct) : null;
                if (trip is null || !(await access.DecideAsync(ctx, AccessAction.Read, trip, ct)).Allowed)
                {
                    return new SurveyActRefusal(404, "trip_log.not_found");
                }

                // What the trip's own edit route asks: changing its list of caves is changing the trip.
                if (!(await access.DecideAsync(ctx, AccessAction.Write, trip, ct)).Allowed)
                {
                    return new SurveyActRefusal(403, DataOutCodes.Data.RightRequired, NeedsTrip);
                }

                var caveId = await PipelineCaves.CaveOfTargetAsync(db, project, row.TargetId, ct);
                if (caveId is not { } cave || !await TripRoleLinks.TripIdsNaming(db, cave).AnyAsync(t => t == trip.Id, ct))
                {
                    return new SurveyActRefusal(409, DataOutCodes.Data.TripNotOfCave);
                }

                await TripRoleLinks.NameFeatureAsync(db, trip.Id, cave, SurveyedRole, ctx.UserId, ct);
                row.TripLogId = trip.Id;
                Decide(row, PipelineEvidenceState.Bound, ctx.UserId, now);
                break;

            case SurveyAct.Ignore:
                Decide(row, PipelineEvidenceState.Ignored, ctx.UserId, now);
                break;

            default:
                // The cave stays named on the trip: it is a fact a person stated, removed on the trip.
                row.TripLogId = null;
                Decide(row, PipelineEvidenceState.Open, ctx.UserId, now);
                break;
        }

        Audit(db, project, ctx.UserId, "session", row.Id, act);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return null;
    }

    /// <summary>The trips a session may be bound to: readable by the caller, naming the target's cave already, on the session's day give or take one; at most ten.</summary>
    public static async Task<IReadOnlyList<(TripLog Trip, int PeopleInCommon)>?> SuggestionsAsync(
        SilexGisDbContext db, AccessContext ctx, PipelineProject project, Guid sessionId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(project);
        var session = await db.PipelineSurveySessions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.PipelineProjectId == project.Id, ct);
        if (session is null)
        {
            return null;
        }

        if (await PipelineCaves.CaveOfTargetAsync(db, project, session.TargetId, ct) is not { } cave)
        {
            return [];
        }

        var naming = TripRoleLinks.TripIdsNaming(db, cave);
        var trips = db.TripLogs.AsNoTracking()
            .VisibleTo(ctx, AccessDomain.TripLogs)
            .Where(t => naming.Contains(t.Id));
        if (session.TopoDate is { } day)
        {
            var before = day.AddDays(-1);
            var after = day.AddDays(1);
            trips = trips.Where(t => t.TripDate <= after && (t.TripDateEnd ?? t.TripDate) >= before);
        }

        var found = await trips.OrderByDescending(t => t.TripDate).Take(200).ToListAsync(ct);
        var team = await (
                from sp in db.PipelineSurveySessionPeople.AsNoTracking()
                join p in db.PipelineSurveyPeople.AsNoTracking() on sp.PipelineSurveyPersonId equals p.Id
                where sp.PipelineSurveySessionId == session.Id && p.CaverId != null
                select p.CaverId!.Value)
            .Distinct()
            .ToListAsync(ct);
        var ids = found.Select(t => t.Id).ToList();
        var participants = team.Count == 0
            ? []
            : await db.TripLogParticipants.AsNoTracking()
                .Where(p => ids.Contains(p.TripLogId) && team.Contains(p.CaverId))
                .Select(p => new { p.TripLogId, p.CaverId })
                .Distinct()
                .ToListAsync(ct);
        var common = participants.GroupBy(p => p.TripLogId).ToDictionary(g => g.Key, g => g.Count());
        return
        [
            .. found
                .Select(t => (Trip: t, PeopleInCommon: common.GetValueOrDefault(t.Id)))
                .OrderByDescending(t => t.PeopleInCommon)
                .ThenByDescending(t => t.Trip.TripDate)
                .Take(10),
        ];
    }

    /// <summary>
    /// What a new trip is filled in with from an open session: its cave, its people, and the other
    /// open sessions of the same day in the same cave, which one trip covers. Writes nothing: the
    /// trip is made by the trips' own route when a person saves the form, and each session is then
    /// bound by <see cref="SessionAsync"/>.
    /// </summary>
    /// <param name="mayReadPeople">
    /// The roster's rule, asked of the caller by the route. Without it nobody is filled in and every
    /// name is listed alike, so nothing says which of them somebody of the roster is bound to.
    /// </param>
    public static async Task<(NewTripDraft? Draft, SurveyActRefusal? Refusal)> NewTripAsync(
        SilexGisDbContext db, AccessContext ctx, PipelineProject project, Guid sessionId, bool mayReadPeople, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(project);
        var asked = await db.PipelineSurveySessions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.PipelineProjectId == project.Id, ct);
        if (asked is null || await PipelineCaves.CaveOfTargetAsync(db, project, asked.TargetId, ct) is not { } caveId)
        {
            return (null, new SurveyActRefusal(404, DataOutCodes.Data.NotFound));
        }

        if (asked.State != PipelineEvidenceState.Open)
        {
            return (null, new SurveyActRefusal(409, DataOutCodes.Data.StateChanged));
        }

        List<PipelineSurveySession> sessions = [asked];
        var trips = 0;
        if (asked.TopoDate is { } day)
        {
            var others = await db.PipelineSurveySessions.AsNoTracking()
                .Where(s => s.PipelineProjectId == project.Id && s.Id != asked.Id && s.TopoDate == day
                    && s.State == PipelineEvidenceState.Open && s.Present)
                .OrderBy(s => s.SurveyFullName).ThenBy(s => s.SessionKey)
                .ToListAsync(ct);
            foreach (var target in others.GroupBy(s => s.TargetId, StringComparer.Ordinal))
            {
                if (await PipelineCaves.CaveOfTargetAsync(db, project, target.Key, ct) == caveId)
                {
                    sessions.AddRange(target);
                }
            }

            trips = (await SuggestionsAsync(db, ctx, project, sessionId, ct))?.Count ?? 0;
        }

        var ids = sessions.Select(s => s.Id).ToList();
        var team = await (
                from sp in db.PipelineSurveySessionPeople.AsNoTracking()
                join p in db.PipelineSurveyPeople.AsNoTracking() on sp.PipelineSurveyPersonId equals p.Id
                where ids.Contains(sp.PipelineSurveySessionId)
                orderby sp.Role, p.Surname, p.Given
                select new { sp.PipelineSurveySessionId, p.Given, p.Surname, p.CaverId })
            .ToListAsync(ct);
        var cave = await db.Features.AsNoTracking().Where(f => f.Id == caveId)
            .Select(f => new { f.Name, f.IsProtectedEffective }).FirstAsync(ct);
        return (new NewTripDraft(
            caveId,
            cave.Name,
            cave.IsProtectedEffective,
            trips,
            [
                .. sessions.Select(s =>
                {
                    var members = team.Where(t => t.PipelineSurveySessionId == s.Id).ToList();
                    return new NewTripSession(
                        s,
                        mayReadPeople ? [.. members.Where(m => m.CaverId != null).Select(m => m.CaverId!.Value).Distinct()] : [],
                        [
                            .. members.Where(m => !mayReadPeople || m.CaverId is null)
                                .Select(m => string.Join(' ', new[] { m.Given, m.Surname }.Where(part => !string.IsNullOrWhiteSpace(part))))
                                .Where(name => name.Length > 0)
                                .Distinct(StringComparer.Ordinal),
                        ]);
                }),
            ]), null);
    }

    private static void Decide(PipelineSurveyPerson row, PipelineEvidenceState state, Guid? caverId, Guid binder, DateTimeOffset now)
    {
        row.State = state;
        row.CaverId = caverId;
        row.DecidedBy = binder;
        row.DecidedAt = now;
    }

    private static void Decide(PipelineSurveySession row, PipelineEvidenceState state, Guid binder, DateTimeOffset now)
    {
        row.State = state;
        row.DecidedBy = binder;
        row.DecidedAt = now;
    }

    /// <summary>One line of the link's history: which row, which act, by whom — no name and no text of the survey.</summary>
    internal static void Audit(SilexGisDbContext db, PipelineProject project, Guid binder, string kind, Guid rowId, SurveyAct act) =>
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = binder,
            Action = AuditActions.SurveyBindingChanged,
            EntityType = nameof(PipelineProject),
            EntityId = project.Id.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["kind"] = kind,
                ["row"] = rowId.ToString(),
                ["act"] = act.ToString().ToLowerInvariant(),
            }),
        });
}
