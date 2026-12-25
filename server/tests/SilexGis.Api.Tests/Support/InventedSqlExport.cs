// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// An SQL export of an invented survey, written in the form the compiler writes one: an unnamed root,
/// the cave <c>invented</c> under it, and a survey under the cave per session's survey — so a session
/// of <c>upper</c> is of the survey <c>invented.upper</c>, and one of no survey is of the root. Every name in it is invented.
/// </summary>
internal static class InventedSqlExport
{
    /// <summary>One centreline: its survey's name under the cave — empty for one outside every named survey — its date, its length and its surveyors, each "Given Surname".</summary>
    public sealed record Session(string Survey, string Date, decimal Length, params string[] Topo);

    public static byte[] Of(params Session[] sessions)
    {
        var text = new StringBuilder();
        text.Append("create table SURVEY (ID integer, PARENT_ID integer, NAME varchar(8), FULL_NAME varchar(14), TITLE varchar(29));\n");
        text.Append("insert into SURVEY values (1, 0, '', '', NULL);\n");
        text.Append(" insert into CENTRELINE values (2, 1, NULL, NULL, NULL, 0.00, 0.00, 0.00);\n");
        text.Append(" insert into SURVEY values (10, 1, 'invented', 'invented', 'Invented Cave');\n");
        var surveys = new Dictionary<string, int>(StringComparer.Ordinal) { [""] = 1 };
        var people = new Dictionary<string, int>(StringComparer.Ordinal);
        var id = 100;
        foreach (var session in sessions)
        {
            if (!surveys.TryGetValue(session.Survey, out var survey))
            {
                survey = id++;
                surveys[session.Survey] = survey;
                text.Append(CultureInfo.InvariantCulture, $" insert into SURVEY values ({survey}, 10, '{session.Survey}', '{session.Survey}.invented', 'Survey {session.Survey}');\n");
            }

            var centreline = id++;
            text.Append(CultureInfo.InvariantCulture, $" insert into CENTRELINE values ({centreline}, {survey}, NULL, '{session.Date}', NULL, {session.Length:0.00}, 0.00, 0.00);\n");
            foreach (var name in session.Topo)
            {
                if (!people.TryGetValue(name, out var person))
                {
                    person = id++;
                    people[name] = person;
                    var parts = name.Split(' ', 2);
                    text.Append(CultureInfo.InvariantCulture, $" insert into PERSON values ({person}, '{parts[0]}', '{(parts.Length > 1 ? parts[1] : string.Empty)}');\n");
                }

                text.Append(CultureInfo.InvariantCulture, $"insert into TOPO values ({person}, {centreline});\n");
            }
        }

        text.Append("insert into STATION values (1, '0', 10, 412345.67, 5012345.89, 1234.56);\n");
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    /// <summary>
    /// A survey model of the cave, held by a live model slot of the link's target, whose stations
    /// belong to <paramref name="surveys"/> (full paths; empty for no named survey). With <paramref name="read"/> its reading has
    /// ended; without, it is waiting for it.
    /// </summary>
    public static async Task<SurveyModel> ModelAsync(
        SilexGisDbContext db, Guid projectId, Guid caveId, Guid ownerId, string targetId, bool read, params string[] surveys)
    {
        var file = ConformanceSeeds.File(db, ownerId, FileKind.Survey, "lox");
        var model = new SurveyModel
        {
            CaveFeatureId = caveId,
            Name = "Invented model " + targetId,
            FileId = file.Id,
            Format = SurveyModelFormat.Lox,
            Status = read ? SurveyModelStatus.Ready : SurveyModelStatus.Pending,
            ReaderVersion = read ? 2 : null,
        };
        db.SurveyModels.Add(model);
        await db.SaveChangesAsync();
        await StationsAsync(db, model.Id, surveys);
        await PublishingTestData.SlotAsync(db, projectId, caveId, targetId, "lox", PipelineSlotRole.Model, model.Id);
        return model;
    }

    /// <summary>Gives the model one station in each survey named, and marks its reading ended, as a reading would.</summary>
    public static async Task ReadAsync(SilexGisDbContext db, Guid modelId, params string[] surveys)
    {
        await StationsAsync(db, modelId, surveys);
        var model = await db.SurveyModels.SingleAsync(m => m.Id == modelId);
        model.Status = SurveyModelStatus.Ready;
        model.ReaderVersion = 2;
        await db.SaveChangesAsync();
    }

    /// <summary>Gives the model one leg measured in each survey named (full paths; empty for no named survey).</summary>
    public static async Task LegsAsync(SilexGisDbContext db, Guid modelId, params string[] surveys)
    {
        foreach (var survey in surveys)
        {
            db.SurveyShots.Add(new SurveyShot
            {
                SurveyModelId = modelId,
                SurveyName = survey.Length == 0 ? null : survey,
                Geom = new LineString([new CoordinateZ(25.2, 45.5, 1200), new CoordinateZ(25.2, 45.5, 1190)]) { SRID = 4326 },
                LengthM = 10,
            });
        }

        await db.SaveChangesAsync();
    }

    private static async Task StationsAsync(SilexGisDbContext db, Guid modelId, string[] surveys)
    {
        var index = 0;
        foreach (var survey in surveys)
        {
            db.SurveyStations.Add(new SurveyStation
            {
                SurveyModelId = modelId,
                Name = survey.Length == 0 ? $"{index++}" : $"{survey}.{index++}",
                SurveyName = survey.Length == 0 ? null : survey,
                Position = new Point(new CoordinateZ(25.2 + (index * 0.0001), 45.5, 1200)) { SRID = 4326 },
                Flags = SurveyStationFlags.Underground,
            });
        }

        await db.SaveChangesAsync();
    }
}
