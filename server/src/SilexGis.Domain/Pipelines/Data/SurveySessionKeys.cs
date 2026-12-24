// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using SilexGis.Domain.Import;

namespace SilexGis.Domain.Pipelines.Data;

/// <summary>
/// The key a survey session keeps from one export to the next. A session has no name in Therion,
/// and the export's own numbers change at every build; so a session is known by its survey's path,
/// its date, and its place among the sessions of that survey on that day.
/// </summary>
/// <remarks>
/// <para>
/// The place is decided by what the sessions hold — their length, then the centreline's title,
/// then the team, folded — and never by the order the file wrote them in, which an export does not
/// keep. Two sessions equal in all of those are one session: nothing a key could hold tells them
/// apart.
/// </para>
/// <para>
/// What the key cannot survive: a survey renamed or moved in its tree, a date corrected, and, for
/// two sessions of one survey on one day, a length or a team corrected. The session then reads as
/// a new one and the old one as gone from the survey.
/// </para>
/// </remarks>
public static class SurveySessionKeys
{
    /// <summary>The date part of a session with no date.</summary>
    public const string Undated = "undated";

    /// <summary>The key of the session at <paramref name="ordinal"/> (from 1) among those of <paramref name="surveyPath"/> on <paramref name="topoDate"/>.</summary>
    public static string Of(string surveyPath, DateOnly? topoDate, int ordinal)
    {
        ArgumentNullException.ThrowIfNull(surveyPath);
        var date = topoDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? Undated;
        return string.Create(CultureInfo.InvariantCulture, $"{surveyPath}|{date}|{ordinal}");
    }

    /// <summary>The key of each session of <paramref name="export"/>, in the export's order; sessions equal in all that orders them share one.</summary>
    public static IReadOnlyList<string> For(SqlExport export)
    {
        ArgumentNullException.ThrowIfNull(export);
        var keys = new string[export.Sessions.Count];
        var groups = export.Sessions
            .Select((session, index) => (Session: session, Index: index, Team: Team(session, export.People)))
            .GroupBy(s => (s.Session.SurveyPath, s.Session.TopoDate));
        foreach (var group in groups)
        {
            var ordered = group
                .OrderBy(s => s.Session.LengthM ?? -1m)
                .ThenBy(s => s.Session.Title ?? "", StringComparer.Ordinal)
                .ThenBy(s => s.Team, StringComparer.Ordinal)
                .ToList();
            var ordinal = 0;
            (decimal?, string?, string)? previous = null;
            foreach (var item in ordered)
            {
                var content = (item.Session.LengthM, item.Session.Title, item.Team);
                if (previous != content)
                {
                    ordinal++;
                    previous = content;
                }

                keys[item.Index] = Of(group.Key.SurveyPath, group.Key.TopoDate, ordinal);
            }
        }

        return keys;
    }

    /// <summary>A session's team as one folded text: its surveyors, then its explorers, each sorted.</summary>
    private static string Team(SqlSession session, IReadOnlyList<SqlPerson> people)
    {
        static string Name(SqlPerson person) => TripImportNames.Key(((person.Given ?? "") + " " + (person.Surname ?? "")).Trim());
        var topo = session.Topo.Select(i => Name(people[i])).Order(StringComparer.Ordinal);
        var explo = session.Explo.Select(i => Name(people[i])).Order(StringComparer.Ordinal);
        return string.Join(",", topo) + "|" + string.Join(",", explo);
    }
}
