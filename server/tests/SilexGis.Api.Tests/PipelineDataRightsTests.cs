// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Api.Tests;

/// <summary>
/// The rights of the data routes, in their order: a session; the floor on the link's cave before
/// everything, answered as a link that is not there; See to read; Edit to act.
/// </summary>
/// <remarks>Every account, cave, repository and name is invented.</remarks>
public sealed class PipelineDataRightsTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PublishingWorld world = null!;

    private DataOutTestData.Evidence evidence = null!;

    private Guid stationId;

    public async ValueTask InitializeAsync()
    {
        world = await PublishingWorld.CreateAsync(postgres.ConnectionString);
        await world.ReleaseAsync(new MadeUpOutput("main", "db", "data", InventedSqlExport.Of(), "main/out.sql"));
        await world.PublishAsync(1);
        var publication = await world.PublicationAsync(1);
        evidence = await world.World.DbAsync(db => DataOutTestData.EvidenceAsync(db, publication, "main", world.World["owner"].Id));
        stationId = await world.World.DbAsync(async db =>
        {
            var station = new PipelineStationBinding
            {
                PipelineProjectId = world.LinkId, TargetId = "main", Kind = PipelineStationKind.Entrance, StationName = "ent.1", Present = true,
            };
            db.PipelineStationBindings.Add(station);
            await db.SaveChangesAsync();
            return station.Id;
        });
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    private string Data => $"/api/v1/pipeline-projects/{world.LinkId}/data";

    private IEnumerable<string> Reads =>
    [
        Data,
        $"{Data}/people",
        $"{Data}/sessions",
        $"{Data}/stations?kind=entrance",
    ];

    [Fact]
    public async Task Without_a_session_every_route_is_unauthorized()
    {
        foreach (var path in Reads)
        {
            (await world.World.Anonymous.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized, path);
        }

        (await world.World.Anonymous.PutAsJsonAsync($"{Data}/people/{evidence.Person.Id}", new { action = "ignore" }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await world.World.Anonymous.PutAsJsonAsync($"{Data}/sessions/{evidence.Session.Id}", new { action = "ignore" }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await world.World.Anonymous.GetAsync($"{Data}/sessions/{evidence.Session.Id}/new-trip"))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await world.World.Anonymous.PutAsJsonAsync($"{Data}/stations/{stationId}", new { action = "ignore" }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await world.World.Anonymous.PostAsJsonAsync($"{Data}/stations/source", new { target = "main", output = "lox" }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await world.World.Anonymous.GetAsync($"{Data}/stations/{stationId}/move")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await world.World.Anonymous.PutAsJsonAsync($"{Data}/stations/{stationId}/move", new { seen = "x" }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task An_account_the_link_is_not_shared_with_finds_no_link()
    {
        // A signed-in account no rule of the link names, of a link whose audience is nobody: an Editor
        // reads every link by its role, so the stranger is a Viewer.
        var stranger = await world.World.AddAsync("data-stranger", GlobalRoles.Viewer);
        await world.UpdateLinkAsync(link => link.Visibility = Visibility.Private);

        foreach (var path in Reads)
        {
            var answer = await stranger.Client.GetAsync(path);
            answer.StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
            (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe("pipeline_project.not_found");
        }

        (await stranger.Client.PutAsJsonAsync($"{Data}/people/{evidence.Person.Id}", new { action = "ignore" }))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.Client.GetAsync($"{Data}/sessions/{evidence.Session.Id}/new-trip")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.Client.PutAsJsonAsync($"{Data}/stations/{stationId}", new { action = "ignore" }))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.Client.PostAsJsonAsync($"{Data}/stations/source", new { target = "main", output = "lox", preview = true }))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.Client.GetAsync($"{Data}/stations/{stationId}/move")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.Client.PutAsJsonAsync($"{Data}/stations/{stationId}/move", new { seen = "x" }))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await StillOpenAsync();
    }

    [Fact]
    public async Task The_floor_comes_before_the_links_own_right()
    {
        // The publisher may read the link, and loses it with the cave's exact place.
        var reader = world.Publisher;
        (await reader.GetAsync($"{Data}/people")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await world.World.DbAsync(db => db.Features.Where(f => f.Id == world.CaveId).ExecuteUpdateAsync(s => s
            .SetProperty(f => f.LocationProtected, true)
            .SetProperty(f => f.IsProtectedEffective, true)));

        foreach (var path in Reads)
        {
            (await reader.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }

        (await reader.GetAsync($"{Data}/sessions/{evidence.Session.Id}/new-trip")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync($"{Data}/stations/{stationId}/move")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task See_reads_and_only_Edit_acts()
    {
        var viewer = await world.World.AddAsync("data-reader", GlobalRoles.Viewer);
        await world.AllowOnLinkAsync(viewer.Id, AccessAction.Read);

        foreach (var path in Reads)
        {
            (await viewer.Client.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.OK, path);
        }

        (await viewer.Client.PutAsJsonAsync($"{Data}/people/{evidence.Person.Id}", new { action = "ignore" }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.Client.PutAsJsonAsync($"{Data}/sessions/{evidence.Session.Id}", new { action = "ignore" }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.Client.GetAsync($"{Data}/sessions/{evidence.Session.Id}/trips")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.Client.GetAsync($"{Data}/sessions/{evidence.Session.Id}/new-trip")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.Client.GetAsync($"{Data}/stations/{stationId}/move")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.Client.PutAsJsonAsync($"{Data}/stations/{stationId}", new { action = "ignore" }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.Client.PostAsJsonAsync($"{Data}/stations/source", new { target = "main", output = "lox", preview = true }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await StillOpenAsync();

        var owner = world.World["owner"].Client;
        (await owner.PutAsJsonAsync($"{Data}/people/{evidence.Person.Id}", new { action = "ignore" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.PutAsJsonAsync($"{Data}/sessions/{evidence.Session.Id}", new { action = "ignore" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.PutAsJsonAsync($"{Data}/stations/{stationId}", new { action = "ignore" })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_row_of_another_link_is_not_found_through_this_one()
    {
        var other = await world.World.CreateCaveAsync();
        var otherLink = (await world.World.LinkAsync(other, world.World.Repository().Url)).GetProperty("id").GetGuid();
        var owner = world.World["owner"].Client;

        var answer = await owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{otherLink}/data/people/{evidence.Person.Id}", new { action = "ignore" });

        answer.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe(DataOutCodes.Data.NotFound);
        var station = await owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{otherLink}/data/stations/{stationId}", new { action = "ignore" });
        station.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PipelineRightsWorld.CodeAsync(station)).ShouldBe(DataOutCodes.Data.NotFound);
        await StillOpenAsync();
    }

    private async Task StillOpenAsync()
    {
        (await world.World.DbAsync(db => db.PipelineSurveyPeople.SingleAsync(p => p.Id == evidence.Person.Id)))
            .State.ShouldBe(PipelineEvidenceState.Open);
        (await world.World.DbAsync(db => db.PipelineStationBindings.SingleAsync(b => b.Id == stationId)))
            .State.ShouldBe(PipelineEvidenceState.Open);
    }
}
