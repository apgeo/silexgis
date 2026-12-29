// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Import;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Data;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>What one reading of a target's export is to write.</summary>
/// <param name="Export">The export as the reader gave it.</param>
/// <param name="Bind">Which kinds are read; a kind that is off writes nothing of its own.</param>
/// <param name="Surveys">
/// The surveys of the target's model, by path; null when nothing filters the sessions, and then
/// every one is kept.
/// </param>
/// <param name="OnlyTarget">
/// The target is the link's only one, so every session of the export is its own. Without it, and
/// without <paramref name="Surveys"/>, nothing is taken as gone.
/// </param>
public sealed record SurveyEvidenceReading(SqlExport Export, PipelineDataBind Bind, IReadOnlySet<string>? Surveys, bool OnlyTarget);

/// <summary>What a reading wrote, as the target's state counts it.</summary>
/// <param name="Surveys">Surveys the kept sessions belong to.</param>
/// <param name="People">Names of the survey this target's sessions give.</param>
/// <param name="Sessions">Sessions of this target kept.</param>
/// <param name="LeftOut">Sessions of surveys that are not the target's model's.</param>
/// <param name="MayIncludeOtherSurveys">The link has other targets and no model's surveys filtered the sessions: some may be theirs.</param>
public sealed record SurveyEvidenceCounts(int Surveys, int People, int Sessions, int LeftOut, bool MayIncludeOtherSurveys);

/// <summary>
/// Writes a reading of a target's export into the link's evidence: the people and the sessions of
/// its survey, and who took part in each. What a person decided is never undone by a reading.
/// </summary>
/// <remarks>
/// <para>
/// People are the link's, shared by its targets, by the name folded as names are folded for
/// matching; sessions are the target's, by the key that stays the same across exports. A row nobody
/// decided about that the survey no longer gives is deleted; a row somebody bound or ignored is
/// kept, marked as no longer present.
/// </para>
/// <para>
/// When the sessions of one of several targets could not be filtered by its model — its reading had
/// not ended — nothing is taken as gone: the reading cannot tell a session that left the survey from one it
/// would have left out, and the model's reading reads the export again when it ends.
/// </para>
/// </remarks>
public static class SurveyEvidence
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    /// <summary>Adds the reading to the context; the caller saves, in one transaction with the state.</summary>
    public static async Task<SurveyEvidenceCounts> ReplaceAsync(
        SilexGisDbContext db, PipelineDataState state, SurveyEvidenceReading reading, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(reading);
        var projectId = state.PipelineProjectId;
        var targetId = state.TargetId;
        var export = reading.Export;
        var settled = reading.OnlyTarget || reading.Surveys is not null;
        var keys = SurveySessionKeys.For(export);

        // The sessions this reading keeps, one per key: two sessions equal in survey, day, length,
        // title and team are one.
        var kept = new Dictionary<string, SqlSession>(StringComparer.Ordinal);
        var leftOut = 0;
        if (reading.Bind.Sessions == PipelineDataBind.Review)
        {
            for (var i = 0; i < export.Sessions.Count; i++)
            {
                var session = export.Sessions[i];
                if (reading.Surveys is { } surveys && !surveys.Contains(session.SurveyPath))
                {
                    leftOut++;
                    continue;
                }

                kept.TryAdd(keys[i], session);
            }
        }

        // The names those sessions give, by their key; a person with no name to fold is no key.
        var readPeople = reading.Bind.Persons == PipelineDataBind.Review;
        var personKeys = export.People.Select(p => TripImportNames.Key($"{p.Given} {p.Surname}")).ToList();
        var named = new Dictionary<string, SqlPerson>(StringComparer.Ordinal);
        if (readPeople)
        {
            foreach (var session in kept.Values)
            {
                foreach (var index in session.Topo.Concat(session.Explo))
                {
                    if (personKeys[index].Length > 0)
                    {
                        named.TryAdd(personKeys[index], export.People[index]);
                    }
                }
            }
        }

        // Sessions: upsert the kept, and settle the target's others.
        var sessions = await db.PipelineSurveySessions
            .Where(s => s.PipelineProjectId == projectId && s.TargetId == targetId)
            .ToListAsync(ct);
        var byKey = sessions.ToDictionary(s => s.SessionKey, StringComparer.Ordinal);
        foreach (var (key, session) in kept)
        {
            if (!byKey.TryGetValue(key, out var row))
            {
                row = new PipelineSurveySession
                {
                    PipelineProjectId = projectId,
                    TargetId = targetId,
                    SessionKey = key,
                    SurveyFullName = session.SurveyPath,
                };
                db.PipelineSurveySessions.Add(row);
                byKey[key] = row;
            }

            row.SurveyFullName = session.SurveyPath;
            row.SurveyTitle = session.SurveyTitle;
            row.Title = session.Title;
            row.TopoDate = session.TopoDate;
            row.ExploDate = session.ExploDate;
            row.LengthM = session.LengthM;
            row.SurfaceLengthM = session.SurfaceLengthM;
            row.DuplicateLengthM = session.DuplicateLengthM;
            row.Present = true;
        }

        foreach (var row in sessions.Where(s => !kept.ContainsKey(s.SessionKey)))
        {
            if (!settled)
            {
                continue;
            }

            if (row.State == PipelineEvidenceState.Open)
            {
                db.PipelineSurveySessions.Remove(row);
            }
            else
            {
                row.Present = false;
            }
        }

        // People: upsert the named, by the link's key.
        var people = await db.PipelineSurveyPeople.Where(p => p.PipelineProjectId == projectId).ToListAsync(ct);
        var personByKey = people.ToDictionary(p => p.NameKey, StringComparer.Ordinal);
        foreach (var (key, person) in named)
        {
            if (!personByKey.TryGetValue(key, out var row))
            {
                row = new PipelineSurveyPerson { PipelineProjectId = projectId, NameKey = key };
                db.PipelineSurveyPeople.Add(row);
                personByKey[key] = row;
            }

            row.Given = person.Given;
            row.Surname = person.Surname;
            row.Present = true;
        }

        // What the roster says of each name nobody has decided about yet: a proposal, never a binding.
        if (named.Count > 0)
        {
            var roster = await RosterAsync(db, ct);
            foreach (var key in named.Keys)
            {
                var row = personByKey[key];
                if (row.State != PipelineEvidenceState.Open)
                {
                    continue;
                }

                var match = SurveyPeopleMatch.Match(row.Given, row.Surname, roster);
                row.Match = match.Match;
                row.MatchRung = match.Rung;
                row.ProposedCaverId = match.Person;
            }
        }

        // Who took part: replaced for this target's sessions.
        var sessionIds = sessions.Select(s => s.Id).ToList();
        await db.PipelineSurveySessionPeople
            .Where(sp => sessionIds.Contains(sp.PipelineSurveySessionId))
            .ExecuteDeleteAsync(ct);
        foreach (var (key, session) in kept)
        {
            if (!readPeople)
            {
                break;
            }

            var sessionId = byKey[key].Id;
            var roles = session.Topo.Select(i => (Index: i, Role: PipelineSessionRole.Topo))
                .Concat(session.Explo.Select(i => (Index: i, Role: PipelineSessionRole.Explo)));
            var added = new HashSet<(Guid, PipelineSessionRole)>();
            foreach (var (index, role) in roles)
            {
                if (personKeys[index].Length == 0)
                {
                    continue;
                }

                var personId = personByKey[personKeys[index]].Id;
                if (added.Add((personId, role)))
                {
                    db.PipelineSurveySessionPeople.Add(new PipelineSurveySessionPerson
                    {
                        PipelineSurveySessionId = sessionId,
                        PipelineSurveyPersonId = personId,
                        Role = role,
                    });
                }
            }
        }

        // A name no session of any target gives any more: an open one goes, a decided one stays, not present.
        if (settled)
        {
            var namedElsewhere = await (
                    from sp in db.PipelineSurveySessionPeople
                    join s in db.PipelineSurveySessions on sp.PipelineSurveySessionId equals s.Id
                    where s.PipelineProjectId == projectId && s.TargetId != targetId && s.Present
                    select sp.PipelineSurveyPersonId)
                .Distinct()
                .ToListAsync(ct);
            var elsewhere = namedElsewhere.ToHashSet();
            foreach (var row in people.Where(p => !named.ContainsKey(p.NameKey) && !elsewhere.Contains(p.Id)))
            {
                if (row.State == PipelineEvidenceState.Open)
                {
                    db.PipelineSurveyPeople.Remove(row);
                }
                else
                {
                    row.Present = false;
                }
            }
        }

        return new SurveyEvidenceCounts(kept.Values.Select(s => s.SurveyPath).Distinct(StringComparer.Ordinal).Count(), named.Count, kept.Count, leftOut, !settled);
    }

    /// <summary>
    /// Everybody on the roster under each name they go by — the entry's full name and the short name
    /// their party calls them — as the tracking import feeds the ladder. An account's label is not
    /// among them: it is the label one reader is shown, and a reading has no reader.
    /// </summary>
    private static async Task<IReadOnlyList<(Guid Key, string? Name)>> RosterAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var cavers = await db.Cavers.AsNoTracking()
            .Select(c => new { c.Id, c.FullName, c.ShortName })
            .ToListAsync(ct);
        List<(Guid Key, string? Name)> names = [];
        foreach (var caver in cavers)
        {
            names.Add((caver.Id, caver.FullName));
            if (!string.IsNullOrWhiteSpace(caver.ShortName) && !string.Equals(caver.ShortName, caver.FullName, StringComparison.Ordinal))
            {
                names.Add((caver.Id, caver.ShortName));
            }
        }

        return names;
    }

    /// <summary>The counts as the state stores them, with how many lines of the list of continuations could not be read.</summary>
    public static string CountsJson(SurveyEvidenceCounts counts, int drawnUnreadable = 0)
    {
        ArgumentNullException.ThrowIfNull(counts);
        return JsonSerializer.Serialize(
            new { surveys = counts.Surveys, people = counts.People, sessions = counts.Sessions, leftOut = counts.LeftOut, mayIncludeOtherSurveys = counts.MayIncludeOtherSurveys, drawnUnreadable },
            Json);
    }
}
