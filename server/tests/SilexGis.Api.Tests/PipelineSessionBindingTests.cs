// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// A session of a repository's survey bound to a trip: only a trip that already lists the cave, and
/// the binding names the cave on that trip as surveyed — once, whatever number of its sessions are
/// bound — and nothing else of the trip. Unbinding leaves the naming, which is the trip's.
/// </summary>
/// <remarks>Every account, cave, trip, repository and name is invented.</remarks>
public sealed class PipelineSessionBindingTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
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
    public async Task A_bound_session_names_the_cave_as_surveyed_on_the_trip_once_and_the_trips_own_page_lists_it()
    {
        var first = await EvidenceAsync("Ion", Day);
        var second = await EvidenceAsync("Dan", Day.AddDays(1));
        var trip = await TripAsync("Invented trip", Day, Day.AddDays(1), namesCave: true);
        var before = await world.World.DbAsync(db => db.TripLogs.AsNoTracking().SingleAsync(t => t.Id == trip));
        (await SurveyedAsync(trip)).ShouldBe(0);

        var bound = await ActAsync(first.Session.Id, new { action = "bind", tripLogId = trip });
        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
        var row = await bound.Content.ReadFromJsonAsync<JsonElement>();
        row.GetProperty("state").GetString().ShouldBe("bound");
        row.GetProperty("trip").GetProperty("id").GetGuid().ShouldBe(trip);
        (await ActAsync(second.Session.Id, new { action = "bind", tripLogId = trip })).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The trip's own surfaces: the cave is on its list of caves, under the surveyed role, once.
        (await SurveyedAsync(trip)).ShouldBe(1);
        var page = await Owner.GetFromJsonAsync<JsonElement>($"/api/v1/trip-logs/{trip}");
        page.GetProperty("caveIds").EnumerateArray().Select(c => c.GetGuid()).ShouldContain(world.CaveId);

        // Nothing else of the trip changed.
        var after = await world.World.DbAsync(db => db.TripLogs.AsNoTracking().SingleAsync(t => t.Id == trip));
        after.Title.ShouldBe(before.Title);
        after.TripDate.ShouldBe(before.TripDate);
        after.TripDateEnd.ShouldBe(before.TripDateEnd);
        after.LengthSurveyedM.ShouldBe(before.LengthSurveyedM);
        (await world.World.DbAsync(db => db.TripLogParticipants.CountAsync(p => p.TripLogId == trip))).ShouldBe(0);
    }

    [Fact]
    public async Task Unbinding_reopens_the_session_and_leaves_the_naming_on_the_trip()
    {
        var evidence = await EvidenceAsync("Ion", Day);
        var trip = await TripAsync("Invented trip", Day, null, namesCave: true);
        (await ActAsync(evidence.Session.Id, new { action = "bind", tripLogId = trip })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var unbound = await ActAsync(evidence.Session.Id, new { action = "unbind" });

        unbound.StatusCode.ShouldBe(HttpStatusCode.OK, await unbound.Content.ReadAsStringAsync());
        var row = await unbound.Content.ReadFromJsonAsync<JsonElement>();
        row.GetProperty("state").GetString().ShouldBe("open");
        row.GetProperty("trip").ValueKind.ShouldBe(JsonValueKind.Null);
        (await SurveyedAsync(trip)).ShouldBe(1);
    }

    [Fact]
    public async Task A_trip_that_does_not_list_the_cave_is_refused_and_nothing_is_written()
    {
        var evidence = await EvidenceAsync("Ion", Day);
        var trip = await TripAsync("Invented trip elsewhere", Day, null, namesCave: false);

        var refused = await ActAsync(evidence.Session.Id, new { action = "bind", tripLogId = trip });

        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe(DataOutCodes.Data.TripNotOfCave);
        (await SurveyedAsync(trip)).ShouldBe(0);
        (await world.World.DbAsync(db => db.PipelineSurveySessions.SingleAsync(s => s.Id == evidence.Session.Id)))
            .State.ShouldBe(PipelineEvidenceState.Open);
    }

    [Fact]
    public async Task An_act_run_twice_is_refused_the_second_time()
    {
        var evidence = await EvidenceAsync("Ion", Day);
        var trip = await TripAsync("Invented trip", Day, null, namesCave: true);
        var other = await TripAsync("Invented other trip", Day, null, namesCave: true);

        (await ActAsync(evidence.Session.Id, new { action = "bind", tripLogId = trip })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var again = await ActAsync(evidence.Session.Id, new { action = "bind", tripLogId = other });

        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(again)).ShouldBe(DataOutCodes.Data.StateChanged);
        (await SurveyedAsync(other)).ShouldBe(0);
        (await ActAsync(evidence.Session.Id, new { action = "ignore" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Suggestions_are_the_trips_the_caller_reads_that_list_the_cave_on_the_day_by_people_in_common()
    {
        var evidence = await EvidenceAsync("Ion", Day);
        var caver = await world.World.DbAsync(async db =>
        {
            var person = new Caver { FullName = $"Invented Caver {Guid.NewGuid():N}" };
            db.Cavers.Add(person);
            var row = await db.PipelineSurveyPeople.SingleAsync(p => p.Id == evidence.Person.Id);
            row.CaverId = person.Id;
            row.State = PipelineEvidenceState.Bound;
            await db.SaveChangesAsync();
            return person.Id;
        });
        var plain = await TripAsync("Invented plain trip", Day, null, namesCave: true);
        var shared = await TripAsync("Invented shared trip", Day.AddDays(-1), Day, namesCave: true, participant: caver);
        await TripAsync("Invented trip a week later", Day.AddDays(7), null, namesCave: true);
        await TripAsync("Invented trip that lists no cave", Day, null, namesCave: false);
        await TripAsync("Invented trip of somebody else", Day, null, namesCave: true, owner: world.World["admin"].Id, deny: "read");

        var trips = await Owner.GetFromJsonAsync<JsonElement>($"{Data}/sessions/{evidence.Session.Id}/trips");

        trips.EnumerateArray().Select(t => (t.GetProperty("tripLogId").GetGuid(), t.GetProperty("peopleInCommon").GetInt32()))
            .ShouldBe([(shared, 1), (plain, 0)]);
        (await Owner.GetAsync($"{Data}/sessions/{Guid.NewGuid()}/trips")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_trip_the_caller_cannot_read_is_not_found_and_one_they_cannot_change_needs_the_trip()
    {
        var evidence = await EvidenceAsync("Ion", Day);
        var hidden = await TripAsync("Invented hidden trip", Day, null, namesCave: true, owner: world.World["admin"].Id, deny: "read");
        var readable = await TripAsync("Invented public trip", Day, null, namesCave: true, owner: world.World["admin"].Id, visibility: Visibility.Public, deny: "write");

        var notFound = await ActAsync(evidence.Session.Id, new { action = "bind", tripLogId = hidden });
        notFound.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PipelineRightsWorld.CodeAsync(notFound)).ShouldBe("trip_log.not_found");

        var forbidden = await ActAsync(evidence.Session.Id, new { action = "bind", tripLogId = readable });
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var problem = await forbidden.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe(DataOutCodes.Data.RightRequired);
        problem.GetProperty("needs").GetString().ShouldBe("trip");
        (await SurveyedAsync(readable)).ShouldBe(0);
    }

    [Fact]
    public async Task The_list_shows_the_session_its_team_and_a_trip_the_caller_cannot_read_as_hidden()
    {
        var evidence = await EvidenceAsync("Ion", Day);
        var hidden = await TripAsync("Invented hidden trip", Day, null, namesCave: true, owner: world.World["admin"].Id, deny: "read");
        await world.World.DbAsync(async db =>
        {
            var row = await db.PipelineSurveySessions.SingleAsync(s => s.Id == evidence.Session.Id);
            row.TripLogId = hidden;
            row.State = PipelineEvidenceState.Bound;
            await db.SaveChangesAsync();
        });

        var list = await Owner.GetFromJsonAsync<JsonElement>($"{Data}/sessions?target=main");

        var session = list.GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        session.GetProperty("surveyPath").GetString().ShouldBe("invented.survey");
        session.GetProperty("trip").ValueKind.ShouldBe(JsonValueKind.Null);
        session.GetProperty("tripHidden").GetBoolean().ShouldBeTrue();
        session.GetProperty("team").EnumerateArray().ShouldHaveSingleItem().GetProperty("text").GetString().ShouldBe("Ion A.");
        (await Owner.GetFromJsonAsync<JsonElement>($"{Data}/sessions?state=open")).GetProperty("totalItems").GetInt32().ShouldBe(0);
        (await Owner.GetAsync($"{Data}/sessions?state=decided")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private Task<DataOutTestData.Evidence> EvidenceAsync(string given, DateOnly day) =>
        world.World.DbAsync(db => DataOutTestData.EvidenceAsync(db, publication, "main", world.World["owner"].Id, given, "A.", day));

    private Task<HttpResponseMessage> ActAsync(Guid sessionId, object body) => Owner.PutAsJsonAsync($"{Data}/sessions/{sessionId}", body);

    /// <summary>
    /// A trip, the owner's unless another is named, that lists the link's cave under the visited role
    /// when asked; another account's trip is kept from the link's owner by a rule on the trip that
    /// denies <paramref name="deny"/> — <c>read</c> to hide it, <c>write</c> to leave it readable only.
    /// </summary>
    private async Task<Guid> TripAsync(
        string title, DateOnly day, DateOnly? end, bool namesCave, Guid? participant = null, Guid? owner = null,
        Visibility visibility = Visibility.Private, string? deny = null)
    {
        var id = await NewTripAsync(title, day, end, namesCave, participant, owner, visibility);
        if (deny is not null)
        {
            (await world.World.GrantAsync("admin", "tripLog", id, (world.World["owner"].Id, deny, "deny")))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        return id;
    }

    private Task<Guid> NewTripAsync(
        string title, DateOnly day, DateOnly? end, bool namesCave, Guid? participant, Guid? owner, Visibility visibility) =>
        world.World.DbAsync(async db =>
        {
            var trip = new TripLog
            {
                Title = title,
                TripDate = day,
                TripDateEnd = end,
                OwnerUserId = owner ?? world.World["owner"].Id,
                Visibility = visibility,
            };
            db.TripLogs.Add(trip);
            if (participant is { } caver)
            {
                var role = await db.TripParticipantRoles.Select(r => r.Id).FirstAsync();
                db.TripLogParticipants.Add(new TripLogParticipant { TripLogId = trip.Id, CaverId = caver, RoleId = role });
            }

            if (namesCave)
            {
                (await TripRoleLinks.NameFeatureAsync(db, trip.Id, world.CaveId, "trip-visited", trip.OwnerUserId, default)).ShouldBeTrue();
            }

            await db.SaveChangesAsync();
            return trip.Id;
        });

    /// <summary>How many links name the link's cave on the trip under the surveyed role.</summary>
    private Task<int> SurveyedAsync(Guid tripId) => world.World.DbAsync(db =>
        db.ResLinks.AsNoTracking()
            .Where(l => db.ResLinkRelationTypes.Any(r => r.Id == l.RelationTypeId && r.Code == "trip-surveyed")
                && db.ResLinkMembers.Any(m => m.ResLinkId == l.Id && m.EntityType == AttachedEntityType.TripLog && m.EntityId == tripId)
                && db.ResLinkMembers.Any(m => m.ResLinkId == l.Id && m.FeatureId == world.CaveId))
            .CountAsync());
}
