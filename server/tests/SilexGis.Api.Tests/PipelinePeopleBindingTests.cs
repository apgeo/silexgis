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
using SilexGis.Infrastructure.Pipelines.Data;

namespace SilexGis.Api.Tests;

/// <summary>
/// A name of a repository's survey bound to a roster person: by whoever may change the link, to a
/// person they may read; added to the roster only under the roster's own right and never onto
/// somebody who already has the name; and the roster's side of the row shown only to who may read
/// people.
/// </summary>
/// <remarks>Every account, cave, repository and name is invented.</remarks>
public sealed class PipelinePeopleBindingTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PublishingWorld world = null!;

    private PipelinePublication publication = null!;

    private string suffix = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PublishingWorld.CreateAsync(postgres.ConnectionString);
        await world.ReleaseAsync(new MadeUpOutput("main", "db", "data", InventedSqlExport.Of(), "main/out.sql"));
        await world.PublishAsync(1);
        publication = await world.PublicationAsync(1);
        suffix = Guid.NewGuid().ToString("N")[..8];
        // The link's owner keeps the roster too, as a club's keeper of names would.
        await RosterAsync(world.World["owner"].Id, AccessEffect.Allow, AccessAction.Write);
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    private HttpClient Owner => world.World["owner"].Client;

    private string Data => $"/api/v1/pipeline-projects/{world.LinkId}/data";

    [Fact]
    public async Task A_name_is_bound_to_a_roster_person_and_two_names_may_name_one_person()
    {
        var caver = await CaverAsync($"Ionel Invented{suffix}");
        var full = await EvidenceAsync("Ionel", $"Invented{suffix}");
        var shortened = await EvidenceAsync("I.", $"Invented{suffix}", new DateOnly(2024, 8, 4));

        var bound = await ActAsync(full.Person.Id, new { action = "bind", caverId = caver });
        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
        var row = await bound.Content.ReadFromJsonAsync<JsonElement>();
        row.GetProperty("state").GetString().ShouldBe("bound");
        row.GetProperty("bound").GetProperty("id").GetGuid().ShouldBe(caver);
        (await ActAsync(shortened.Person.Id, new { action = "bind", caverId = caver })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var people = await world.World.DbAsync(db => db.PipelineSurveyPeople
            .Where(p => p.PipelineProjectId == world.LinkId).Select(p => p.CaverId).ToListAsync());
        people.ShouldAllBe(c => c == caver);

        // Nothing was written to the person.
        (await world.World.DbAsync(db => db.Cavers.SingleAsync(c => c.Id == caver))).FullName.ShouldBe($"Ionel Invented{suffix}");
        (await ActAsync(full.Person.Id, new { action = "bind", caverId = caver })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ActAsync(full.Person.Id, new { action = "bind", caverId = Guid.NewGuid() })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Create_adds_the_person_to_the_roster_and_binds_the_name_to_them()
    {
        var evidence = await EvidenceAsync("Vasile", $"Invented{suffix}");

        var made = await ActAsync(evidence.Person.Id, new { action = "create", fullName = $"Vasile Invented{suffix}" });

        made.StatusCode.ShouldBe(HttpStatusCode.OK, await made.Content.ReadAsStringAsync());
        var caver = await world.World.DbAsync(db => db.Cavers.SingleAsync(c => c.FullName == $"Vasile Invented{suffix}"));
        (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bound").GetProperty("id").GetGuid().ShouldBe(caver.Id);
    }

    [Fact]
    public async Task Create_with_a_name_somebody_has_is_refused_naming_them_only_to_who_may_read_people_and_binds_nobody()
    {
        var holder = await CaverAsync($"Maria Invented{suffix}");
        var evidence = await EvidenceAsync("Maria", $"Invented{suffix}");

        var refused = await ActAsync(evidence.Person.Id, new { action = "create", fullName = $"Maria Invented{suffix}" });

        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe(DataOutCodes.Data.PersonExists);
        problem.GetProperty("person").GetProperty("id").GetGuid().ShouldBe(holder);
        (await world.World.DbAsync(db => db.Cavers.CountAsync(c => c.FullName == $"Maria Invented{suffix}"))).ShouldBe(1);
        var row = await world.World.DbAsync(db => db.PipelineSurveyPeople.SingleAsync(p => p.Id == evidence.Person.Id));
        row.State.ShouldBe(PipelineEvidenceState.Open);
        row.CaverId.ShouldBeNull();

        // A keeper of the roster who may not read people is answered the same whether or not the
        // name is in the roster — otherwise the answer would say that somebody has it — and nobody
        // is made: making a person from the survey asks both of the roster's rules.
        var keeper = await world.World.AddAsync("roster-keeper", GlobalRoles.Editor);
        await world.AllowOnLinkAsync(keeper.Id, AccessAction.Read | AccessAction.Write);
        await RosterAsync(keeper.Id, AccessEffect.Allow, AccessAction.Write);
        await DenyAsync(keeper.Id, AccessAction.Read);
        var other = await EvidenceAsync("Ilie", $"Invented{suffix}", new DateOnly(2026, 3, 4));
        var taken = await keeper.Client.PutAsJsonAsync($"{Data}/people/{evidence.Person.Id}", new { action = "create", fullName = $"Maria Invented{suffix}" });
        var free = await keeper.Client.PutAsJsonAsync($"{Data}/people/{other.Person.Id}", new { action = "create", fullName = $"Ilie Invented{suffix}" });
        foreach (var answer in new[] { taken, free })
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await answer.Content.ReadAsStringAsync());
            var body = await answer.Content.ReadFromJsonAsync<JsonElement>();
            body.GetProperty("code").GetString().ShouldBe(DataOutCodes.Data.RightRequired);
            body.GetProperty("needs").GetString().ShouldBe("roster");
            body.TryGetProperty("person", out _).ShouldBeFalse();
        }

        (await world.World.DbAsync(db => db.Cavers.CountAsync(c => c.FullName == $"Ilie Invented{suffix}"))).ShouldBe(0);
    }

    [Fact]
    public async Task Create_needs_the_rosters_right_and_a_name_a_person_may_be_made_from()
    {
        var evidence = await EvidenceAsync("Petre", $"Invented{suffix}");
        var editor = await world.World.AddAsync("no-roster", GlobalRoles.Editor);
        await world.AllowOnLinkAsync(editor.Id, AccessAction.Read | AccessAction.Write);
        await DenyAsync(editor.Id, AccessAction.Write);

        var refused = await editor.Client.PutAsJsonAsync($"{Data}/people/{evidence.Person.Id}", new { action = "create", fullName = $"Petre Invented{suffix}" });

        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await refused.Content.ReadAsStringAsync());
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe(DataOutCodes.Data.RightRequired);
        problem.GetProperty("needs").GetString().ShouldBe("roster");
        (await world.World.DbAsync(db => db.Cavers.CountAsync(c => c.FullName == $"Petre Invented{suffix}"))).ShouldBe(0);

        var shortName = await ActAsync(evidence.Person.Id, new { action = "create", fullName = "P." });
        shortName.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await PipelineRightsWorld.CodeAsync(shortName)).ShouldBe(DataOutCodes.Data.NameNotAPerson);
    }

    [Fact]
    public async Task A_caller_who_may_not_read_people_is_shown_the_surveys_text_and_no_match_proposal_or_person()
    {
        var caver = await CaverAsync($"Elena Invented{suffix}");
        var evidence = await EvidenceAsync("Elena", $"Invented{suffix}");
        await world.World.DbAsync(async db =>
        {
            var row = await db.PipelineSurveyPeople.SingleAsync(p => p.Id == evidence.Person.Id);
            row.Match = PipelineSurveyMatch.Matched;
            row.MatchRung = PipelineSurveyMatchRung.FullName;
            row.ProposedCaverId = caver;
            await db.SaveChangesAsync();
        });
        var reader = await world.World.AddAsync("no-people", GlobalRoles.Editor);
        await world.AllowOnLinkAsync(reader.Id, AccessAction.Read | AccessAction.Write);
        await DenyAsync(reader.Id, AccessAction.Read);

        var hidden = (await reader.Client.GetFromJsonAsync<JsonElement>($"{Data}/people")).GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        var shown = (await Owner.GetFromJsonAsync<JsonElement>($"{Data}/people")).GetProperty("items").EnumerateArray().ShouldHaveSingleItem();

        hidden.GetProperty("surname").GetString().ShouldBe($"Invented{suffix}");
        hidden.GetProperty("match").ValueKind.ShouldBe(JsonValueKind.Null);
        hidden.GetProperty("matchRung").ValueKind.ShouldBe(JsonValueKind.Null);
        hidden.GetProperty("proposed").ValueKind.ShouldBe(JsonValueKind.Null);
        shown.GetProperty("match").GetString().ShouldBe("matched");
        shown.GetProperty("matchRung").GetString().ShouldBe("fullName");
        shown.GetProperty("proposed").GetProperty("id").GetGuid().ShouldBe(caver);
        shown.GetProperty("sessions").GetInt32().ShouldBe(1);
        shown.GetProperty("firstYear").GetInt32().ShouldBe(2024);

        // Nor may they bind a name to somebody.
        var refused = await reader.Client.PutAsJsonAsync($"{Data}/people/{evidence.Person.Id}", new { action = "bind", caverId = caver });
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("needs").GetString().ShouldBe("roster");
    }

    [Fact]
    public async Task A_reading_proposes_by_the_ladder_and_bind_as_proposed_takes_whole_name_matches_only()
    {
        var caver = await CaverAsync($"Sorin Invented{suffix}");
        var export = InventedSqlExport.Of(
            new InventedSqlExport.Session("upper", "2024-08-03", 15.5m, $"Sorin Invented{suffix}"),
            new InventedSqlExport.Session("upper", "2024-08-04", 4m, $"Sorin I."));
        await world.World.DbAsync(async db =>
        {
            var state = await PipelineDataReads.StateAsync(db, world.LinkId, "main", CancellationToken.None);
            state.AllowedAt = DateTimeOffset.UtcNow;
            state.AllowedBy = world.World["owner"].Id;
            await db.SaveChangesAsync();
        });
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "db", "data", export, "main/out.sql"));
        await world.PublishAsync(release.Number);
        var publications = await world.World.DbAsync(db => db.PipelinePublications.AsNoTracking()
            .Where(p => p.PipelineProjectId == world.LinkId).Select(p => p.Id).ToListAsync());
        var readings = (await QueuedJob.OfKindAsync(world.Services, ProcessingJobKinds.PipelineDataRead))
            .Where(j => j.Status == ProcessingJobStatus.Queued && publications.Contains(PipelineDataReads.Payload(j)!.PublicationId))
            .ToList();
        readings.ShouldNotBeEmpty();
        foreach (var job in readings)
        {
            (await QueuedJob.RunAsync(world.Services, job.Id)).Status.ShouldBe(ProcessingJobStatus.Succeeded);
        }

        var people = (await Owner.GetFromJsonAsync<JsonElement>($"{Data}/people")).GetProperty("items").EnumerateArray().ToList();
        var whole = people.Single(p => p.GetProperty("given").GetString() == "Sorin" && p.GetProperty("surname").GetString() == $"Invented{suffix}");
        var weak = people.Single(p => p.GetProperty("surname").GetString() == "I.");
        whole.GetProperty("proposed").GetProperty("id").GetGuid().ShouldBe(caver);
        whole.GetProperty("matchRung").GetString().ShouldBe("fullName");
        weak.GetProperty("proposed").GetProperty("id").GetGuid().ShouldBe(caver);
        weak.GetProperty("matchRung").GetString().ShouldBe("givenAndInitial");
    }

    [Fact]
    public async Task Ignore_and_reopen_and_a_deleted_person_shows_as_bound_to_somebody_removed()
    {
        var caver = await CaverAsync($"Radu Invented{suffix}");
        var evidence = await EvidenceAsync("Radu", $"Invented{suffix}");

        (await ActAsync(evidence.Person.Id, new { action = "ignore" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ActAsync(evidence.Person.Id, new { action = "ignore" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ActAsync(evidence.Person.Id, new { action = "reopen" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ActAsync(evidence.Person.Id, new { action = "bind", caverId = caver })).StatusCode.ShouldBe(HttpStatusCode.OK);

        await world.World.DbAsync(db => db.Cavers.Where(c => c.Id == caver).ExecuteDeleteAsync());

        var row = (await Owner.GetFromJsonAsync<JsonElement>($"{Data}/people?state=bound")).GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        row.GetProperty("boundGone").GetBoolean().ShouldBeTrue();
        row.GetProperty("bound").ValueKind.ShouldBe(JsonValueKind.Null);
        (await ActAsync(evidence.Person.Id, new { action = "reopen" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ActAsync(Guid.NewGuid(), new { action = "ignore" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ActAsync(evidence.Person.Id, new { action = "bind" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_merge_of_two_roster_persons_moves_the_binding_to_the_one_kept()
    {
        var kept = await CaverAsync($"Mihai Invented{suffix}");
        var merged = await CaverAsync($"Mihai I. Invented{suffix}");
        var evidence = await EvidenceAsync("Mihai", $"Invented{suffix}");
        (await ActAsync(evidence.Person.Id, new { action = "bind", caverId = merged })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var merge = await world.World["admin"].Client.PostAsJsonAsync($"/api/v1/cavers/{kept}/merge", new { sourceCaverId = merged });

        merge.StatusCode.ShouldBe(HttpStatusCode.OK, await merge.Content.ReadAsStringAsync());
        (await world.World.DbAsync(db => db.PipelineSurveyPeople.SingleAsync(p => p.Id == evidence.Person.Id))).CaverId.ShouldBe(kept);
    }

    private Task<DataOutTestData.Evidence> EvidenceAsync(string given, string surname, DateOnly? day = null) =>
        world.World.DbAsync(db => DataOutTestData.EvidenceAsync(db, publication, "main", world.World["owner"].Id, given, surname, day));

    private Task<HttpResponseMessage> ActAsync(Guid personId, object body) => Owner.PutAsJsonAsync($"{Data}/people/{personId}", body);

    private Task<Guid> CaverAsync(string name) => world.World.DbAsync(async db =>
    {
        var caver = new Caver { FullName = name };
        db.Cavers.Add(caver);
        await db.SaveChangesAsync();
        return caver.Id;
    });

    /// <summary>Takes from the account an action over people that ordinary accounts are seeded with.</summary>
    private Task DenyAsync(Guid userId, AccessAction actions) => RosterAsync(userId, AccessEffect.Deny, actions);

    /// <summary>A rule over the whole roster for one account.</summary>
    private Task RosterAsync(Guid userId, AccessEffect effect, AccessAction actions) => world.World.DbAsync(async db =>
    {
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = userId,
            Effect = effect,
            Domain = AccessDomain.Cavers,
            Actions = actions,
            ScopeKind = AccessScopeKind.All,
        });
        await db.SaveChangesAsync();
    });
}
