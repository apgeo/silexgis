// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// What a new trip is filled in with from a survey session: its day, its cave, the people bound to its
/// names and the other open sessions of that day in that cave — and nothing made by asking. The trip
/// itself is saved through the trips' own route and each session then bound to it.
/// </summary>
/// <remarks>Every account, cave, trip, repository and name is invented.</remarks>
public sealed class PipelineSessionNewTripTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly DateOnly Day = new(2024, 8, 3);

    private PublishingWorld world = null!;

    private PipelinePublication publication = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PublishingWorld.CreateAsync(postgres.ConnectionString);
        await world.ReleaseAsync(new MadeUpOutput("main", "db", "data", InventedSqlExport.Of(), "main/out.sql"));
        await world.PublishAsync(1);
        publication = await world.PublicationAsync(1);
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    private HttpClient Owner => world.World["owner"].Client;

    private string Data => $"/api/v1/pipeline-projects/{world.LinkId}/data";

    [Fact]
    public async Task The_sessions_of_one_day_fill_in_one_trip_and_asking_makes_nothing()
    {
        var first = await EvidenceAsync("Ion", "invented.upper", Day);
        var second = await EvidenceAsync("Dan", "invented.lower", Day);
        await EvidenceAsync("Ana", "invented.other", Day.AddDays(1));
        var decided = await EvidenceAsync("Radu", "invented.decided", Day);
        await SetAsync(decided.Session.Id, s => s.State = PipelineEvidenceState.Ignored);
        var caver = await BindAsync(first.Person.Id);
        var trips = await world.World.DbAsync(db => db.TripLogs.CountAsync());

        var draft = await DraftAsync(first.Session.Id);

        draft.GetProperty("date").GetString().ShouldBe("2024-08-03");
        draft.GetProperty("cave").GetProperty("id").GetGuid().ShouldBe(world.CaveId);
        draft.GetProperty("titleMayNameCave").GetBoolean().ShouldBeTrue();
        draft.GetProperty("tripsThatDay").GetInt32().ShouldBe(0);
        var sessions = draft.GetProperty("sessions").EnumerateArray().ToList();
        sessions.Select(s => s.GetProperty("id").GetGuid()).ShouldBe([first.Session.Id, second.Session.Id]);

        // Somebody bound is filled in; a name nobody is bound to is told as the survey's text.
        sessions[0].GetProperty("people").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()).ShouldBe([caver]);
        sessions[0].GetProperty("notFilledIn").GetArrayLength().ShouldBe(0);
        sessions[1].GetProperty("people").GetArrayLength().ShouldBe(0);
        sessions[1].GetProperty("notFilledIn").EnumerateArray().Select(n => n.GetString()).ShouldBe(["Dan A."]);
        (await world.World.DbAsync(db => db.TripLogs.CountAsync())).ShouldBe(trips);
        (await StateAsync(first.Session.Id)).ShouldBe(PipelineEvidenceState.Open);
    }

    [Fact]
    public async Task A_trip_saved_from_the_form_takes_every_session_of_the_day_by_the_ordinary_binding()
    {
        var first = await EvidenceAsync("Ion", "invented.upper", Day);
        var second = await EvidenceAsync("Dan", "invented.lower", Day);
        var caver = await BindAsync(first.Person.Id);

        var saved = await Owner.PostAsJsonAsync("/api/v1/trip-logs", new
        {
            title = "Invented survey trip",
            tripDate = "2024-08-03",
            visibility = "private",
            caveIds = new[] { world.CaveId },
            participants = new[] { new { caverId = caver } },
            hadIncident = false,
        });
        saved.StatusCode.ShouldBe(HttpStatusCode.Created, await saved.Content.ReadAsStringAsync());
        var trip = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        foreach (var session in new[] { first.Session.Id, second.Session.Id })
        {
            var bound = await Owner.PutAsJsonAsync($"{Data}/sessions/{session}", new { action = "bind", tripLogId = trip });
            bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
        }

        var rows = await world.World.DbAsync(db => db.PipelineSurveySessions.AsNoTracking()
            .Where(s => s.PipelineProjectId == world.LinkId).Select(s => s.TripLogId).ToListAsync());
        rows.ShouldAllBe(t => t == trip);
        (await SurveyedAsync(trip)).ShouldBe(1);

        // A session with a trip is not offered another.
        var again = await Owner.GetAsync($"{Data}/sessions/{first.Session.Id}/new-trip");
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(again)).ShouldBe(DataOutCodes.Data.StateChanged);
    }

    [Fact]
    public async Task A_session_with_no_day_fills_in_no_day_and_stands_alone()
    {
        var first = await EvidenceAsync("Ion", "invented.upper", Day);
        var second = await EvidenceAsync("Dan", "invented.lower", Day);
        await SetAsync(first.Session.Id, s => s.TopoDate = null);
        await SetAsync(second.Session.Id, s => s.TopoDate = null);

        var draft = await DraftAsync(first.Session.Id);

        draft.GetProperty("date").ValueKind.ShouldBe(JsonValueKind.Null);
        draft.GetProperty("tripsThatDay").GetInt32().ShouldBe(0);
        draft.GetProperty("sessions").EnumerateArray().ShouldHaveSingleItem().GetProperty("id").GetGuid().ShouldBe(first.Session.Id);
    }

    [Fact]
    public async Task A_protected_caves_name_is_kept_out_of_the_title()
    {
        var evidence = await EvidenceAsync("Ion", "invented.upper", Day);
        await world.World.DbAsync(db => db.Features.Where(f => f.Id == world.CaveId).ExecuteUpdateAsync(s => s
            .SetProperty(f => f.LocationProtected, true)
            .SetProperty(f => f.IsProtectedEffective, true)));

        // The cave's owner still places it, so the link is there for them.
        (await DraftAsync(evidence.Session.Id)).GetProperty("titleMayNameCave").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Somebody_who_may_not_read_people_is_told_no_binding()
    {
        var evidence = await EvidenceAsync("Ion", "invented.upper", Day);
        await BindAsync(evidence.Person.Id);
        var editor = await world.World.AddAsync("data-no-roster", GlobalRoles.Editor);
        await world.AllowOnLinkAsync(editor.Id, AccessAction.Read | AccessAction.Write);
        await world.World.DbAsync(async db =>
        {
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = editor.Id,
                Effect = AccessEffect.Deny,
                Domain = AccessDomain.Cavers,
                Actions = AccessAction.Read,
                ScopeKind = AccessScopeKind.All,
            });
            await db.SaveChangesAsync();
        });

        var draft = await DraftAsync(evidence.Session.Id, editor.Client);

        var session = draft.GetProperty("sessions").EnumerateArray().ShouldHaveSingleItem();
        session.GetProperty("people").GetArrayLength().ShouldBe(0);
        session.GetProperty("notFilledIn").EnumerateArray().Select(n => n.GetString()).ShouldBe(["Ion A."]);
    }

    [Fact]
    public async Task A_session_that_is_not_there_is_not_found()
    {
        var answer = await Owner.GetAsync($"{Data}/sessions/{Guid.NewGuid()}/new-trip");

        answer.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe(DataOutCodes.Data.NotFound);
    }

    private async Task<JsonElement> DraftAsync(Guid sessionId, HttpClient? client = null)
    {
        var answer = await (client ?? Owner).GetAsync($"{Data}/sessions/{sessionId}/new-trip");
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());
        return await answer.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<DataOutTestData.Evidence> EvidenceAsync(string given, string survey, DateOnly day)
    {
        var evidence = await world.World.DbAsync(db => DataOutTestData.EvidenceAsync(db, publication, "main", world.World["owner"].Id, given, "A.", FreeDay()));
        await SetAsync(evidence.Session.Id, s =>
        {
            s.SessionKey = $"{survey}|{day:yyyy-MM-dd}";
            s.SurveyFullName = survey;
            s.TopoDate = day;
        });
        return evidence;
    }

    /// <summary>A day no other session of the test has, so its row is made before it is given its own survey and day.</summary>
    private static DateOnly FreeDay() => new DateOnly(1990, 1, 1).AddDays(Random.Shared.Next(10_000));

    private Task SetAsync(Guid sessionId, Action<PipelineSurveySession> change) => world.World.DbAsync(async db =>
    {
        change(await db.PipelineSurveySessions.SingleAsync(s => s.Id == sessionId));
        await db.SaveChangesAsync();
    });

    private Task<PipelineEvidenceState> StateAsync(Guid sessionId) => world.World.DbAsync(db =>
        db.PipelineSurveySessions.Where(s => s.Id == sessionId).Select(s => s.State).SingleAsync());

    /// <summary>A roster person, bound to a name of the survey.</summary>
    private Task<Guid> BindAsync(Guid personId) => world.World.DbAsync(async db =>
    {
        var caver = new Caver { FullName = $"Invented Caver {Guid.NewGuid():N}" };
        db.Cavers.Add(caver);
        var row = await db.PipelineSurveyPeople.SingleAsync(p => p.Id == personId);
        row.CaverId = caver.Id;
        row.State = PipelineEvidenceState.Bound;
        await db.SaveChangesAsync();
        return caver.Id;
    });

    private Task<int> SurveyedAsync(Guid tripId) => world.World.DbAsync(db =>
        db.ResLinks.AsNoTracking()
            .Where(l => db.ResLinkRelationTypes.Any(r => r.Id == l.RelationTypeId && r.Code == "trip-surveyed")
                && db.ResLinkMembers.Any(m => m.ResLinkId == l.Id && m.EntityType == AttachedEntityType.TripLog && m.EntityId == tripId)
                && db.ResLinkMembers.Any(m => m.ResLinkId == l.Id && m.FeatureId == world.CaveId))
            .CountAsync());
}
