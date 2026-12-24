// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// The names and sessions of a link's survey as a caller is shown them: the survey's text to
/// whoever passes the link's floor, the roster's side only to whoever may read people, a trip only to
/// whoever may read it.
/// </summary>
internal static class PipelineDataBindingMapping
{
    /// <summary>A page of the link's names, filtered by state.</summary>
    public static async Task<PagedResult<SurveyPersonDto>> PeopleAsync(
        SilexGisDbContext db, UserContext user, Guid projectId, string? state, int page, int pageSize, bool mayReadPeople, CancellationToken ct)
    {
        var rows = Filtered(db.PipelineSurveyPeople.AsNoTracking().Where(p => p.PipelineProjectId == projectId), state);
        var total = await rows.CountAsync(ct);
        var items = await rows
            .OrderBy(p => p.State).ThenBy(p => p.Surname).ThenBy(p => p.Given).ThenBy(p => p.Id)
            .Skip(Paging.Offset(page, pageSize)).Take(pageSize)
            .ToListAsync(ct);
        return new PagedResult<SurveyPersonDto>(await ToDtosAsync(db, user, items, mayReadPeople, ct), page, pageSize, total);
    }

    /// <summary>One name of the link's survey, as the list answers it.</summary>
    public static async Task<SurveyPersonDto> PersonAsync(
        SilexGisDbContext db, UserContext user, Guid projectId, Guid personId, bool mayReadPeople, CancellationToken ct)
    {
        var row = await db.PipelineSurveyPeople.AsNoTracking().SingleAsync(p => p.Id == personId && p.PipelineProjectId == projectId, ct);
        return (await ToDtosAsync(db, user, [row], mayReadPeople, ct))[0];
    }

    /// <summary>A page of the link's sessions, or the one session <paramref name="only"/> names.</summary>
    public static async Task<PagedResult<SurveySessionDto>> SessionsAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        UserContext user,
        Guid projectId,
        string? target,
        string? state,
        int page,
        int pageSize,
        bool mayReadPeople,
        Guid? only,
        CancellationToken ct)
    {
        var query = db.PipelineSurveySessions.AsNoTracking().Where(s => s.PipelineProjectId == projectId);
        if (target is not null)
        {
            query = query.Where(s => s.TargetId == target);
        }

        if (only is { } sessionId)
        {
            query = query.Where(s => s.Id == sessionId);
        }

        query = state switch
        {
            "open" => query.Where(s => s.State == PipelineEvidenceState.Open && s.Present),
            "bound" => query.Where(s => s.State == PipelineEvidenceState.Bound),
            "ignored" => query.Where(s => s.State == PipelineEvidenceState.Ignored),
            "gone" => query.Where(s => !s.Present),
            _ => query,
        };
        var total = await query.CountAsync(ct);
        var sessions = await query
            .OrderByDescending(s => s.TopoDate).ThenBy(s => s.SurveyFullName).ThenBy(s => s.SessionKey)
            .Skip(Paging.Offset(page, pageSize)).Take(pageSize)
            .ToListAsync(ct);
        var ids = sessions.Select(s => s.Id).ToList();

        var team = await (
                from sp in db.PipelineSurveySessionPeople.AsNoTracking()
                join p in db.PipelineSurveyPeople.AsNoTracking() on sp.PipelineSurveyPersonId equals p.Id
                where ids.Contains(sp.PipelineSurveySessionId)
                select new { sp.PipelineSurveySessionId, sp.Role, p.Id, p.Given, p.Surname, p.CaverId })
            .ToListAsync(ct);
        var labels = mayReadPeople
            ? await CaverDirectory.ResolveLabelsAsync(db, user, team.Where(t => t.CaverId != null).Select(t => t.CaverId!.Value), ct)
            : [];

        var tripIds = sessions.Where(s => s.TripLogId != null).Select(s => s.TripLogId!.Value).Distinct().ToList();
        var trips = tripIds.Count == 0
            ? []
            : await db.TripLogs.AsNoTracking()
                .VisibleTo(ctx, AccessDomain.TripLogs)
                .Where(t => tripIds.Contains(t.Id))
                .Select(t => new { t.Id, t.Title, t.TripDate })
                .ToDictionaryAsync(t => t.Id, ct);

        var items = sessions.Select(s =>
        {
            var members = team.Where(t => t.PipelineSurveySessionId == s.Id)
                .OrderBy(t => t.Role).ThenBy(t => t.Surname).ThenBy(t => t.Given)
                .Select(t => new SessionPersonDto(
                    t.Id,
                    t.Role == PipelineSessionRole.Topo ? "topo" : "explo",
                    Text(t.Given, t.Surname),
                    mayReadPeople && t.CaverId is { } caver && labels.TryGetValue(caver, out var label) ? new CaverRefDto(caver, label) : null))
                .ToList();
            var trip = s.TripLogId is { } tripId && trips.TryGetValue(tripId, out var seen) ? new TripRefDto(seen.Id, seen.Title, seen.TripDate) : null;
            return new SurveySessionDto(
                s.Id, s.TargetId, s.SurveyFullName, s.SurveyTitle, s.Title, s.TopoDate, s.ExploDate,
                s.LengthM, s.SurfaceLengthM, s.DuplicateLengthM, members, StateName(s.State), s.Present,
                trip, s.TripLogId is not null && trip is null, s.UpdatedAt);
        }).ToList();
        return new PagedResult<SurveySessionDto>(items, page, pageSize, total);
    }

    private static IQueryable<PipelineSurveyPerson> Filtered(IQueryable<PipelineSurveyPerson> rows, string? state) => state switch
    {
        "open" => rows.Where(p => p.State == PipelineEvidenceState.Open && p.Present),
        "bound" => rows.Where(p => p.State == PipelineEvidenceState.Bound),
        "ignored" => rows.Where(p => p.State == PipelineEvidenceState.Ignored),
        "gone" => rows.Where(p => !p.Present),
        _ => rows,
    };

    private static async Task<IReadOnlyList<SurveyPersonDto>> ToDtosAsync(
        SilexGisDbContext db, UserContext user, IReadOnlyList<PipelineSurveyPerson> rows, bool mayReadPeople, CancellationToken ct)
    {
        var ids = rows.Select(p => p.Id).ToList();
        var named = await (
                from sp in db.PipelineSurveySessionPeople.AsNoTracking()
                join s in db.PipelineSurveySessions.AsNoTracking() on sp.PipelineSurveySessionId equals s.Id
                where ids.Contains(sp.PipelineSurveyPersonId)
                select new { sp.PipelineSurveyPersonId, s.Id, s.TopoDate })
            .Distinct()
            .ToListAsync(ct);
        var labels = mayReadPeople
            ? await CaverDirectory.ResolveLabelsAsync(
                db, user, rows.SelectMany(p => new[] { p.CaverId, p.ProposedCaverId }).Where(c => c != null).Select(c => c!.Value), ct)
            : [];

        CaverRefDto? Ref(Guid? id) =>
            mayReadPeople && id is { } caver && labels.TryGetValue(caver, out var label) ? new CaverRefDto(caver, label) : null;

        return
        [
            .. rows.Select(p =>
            {
                var sessions = named.Where(n => n.PipelineSurveyPersonId == p.Id).ToList();
                var years = sessions.Where(n => n.TopoDate != null).Select(n => n.TopoDate!.Value.Year).ToList();
                return new SurveyPersonDto(
                    p.Id,
                    p.Given,
                    p.Surname,
                    sessions.Select(n => n.Id).Distinct().Count(),
                    years.Count == 0 ? null : years.Min(),
                    years.Count == 0 ? null : years.Max(),
                    mayReadPeople ? MatchName(p.Match) : null,
                    mayReadPeople && p.MatchRung is { } rung ? RungName(rung) : null,
                    StateName(p.State),
                    p.Present,
                    Ref(p.ProposedCaverId),
                    Ref(p.CaverId),
                    p.State == PipelineEvidenceState.Bound && p.CaverId is null,
                    p.UpdatedAt);
            }),
        ];
    }

    private static string Text(string? given, string? surname) =>
        string.Join(' ', new[] { given, surname }.Where(part => !string.IsNullOrWhiteSpace(part)));

    internal static string StateName(PipelineEvidenceState state) => state switch
    {
        PipelineEvidenceState.Bound => "bound",
        PipelineEvidenceState.Ignored => "ignored",
        _ => "open",
    };

    private static string MatchName(PipelineSurveyMatch match) => match switch
    {
        PipelineSurveyMatch.Matched => "matched",
        PipelineSurveyMatch.Ambiguous => "ambiguous",
        _ => "unmatched",
    };

    private static string RungName(PipelineSurveyMatchRung rung) => rung switch
    {
        PipelineSurveyMatchRung.FullName => "fullName",
        PipelineSurveyMatchRung.FullNameAnyOrder => "fullNameAnyOrder",
        PipelineSurveyMatchRung.GivenAndInitial => "givenAndInitial",
        PipelineSurveyMatchRung.InitialAndSurname => "initialAndSurname",
        _ => "givenName",
    };
}
