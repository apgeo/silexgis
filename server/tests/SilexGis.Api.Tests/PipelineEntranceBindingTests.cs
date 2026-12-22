// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Api.Tests;

/// <summary>
/// A survey's entrance station beside the register: read as the cave's entrance, as one placed
/// elsewhere, as a new one, or as a broken fix kilometres away; bound to an entrance that stays where
/// the register has it, or made a new entrance of the cave at the station's place — protected with
/// the cave, never the main one, once however often it is asked.
/// </summary>
/// <remarks>
/// Distances are made by moving the survey's stations off the cave's entrance: a thousandth of a
/// degree of latitude is about 111 metres. Every account, cave, repository and place is invented.
/// </remarks>
public sealed class PipelineEntranceBindingTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly (double Longitude, double Latitude) Cave = (25.4321, 45.4321);

    private readonly List<StationTestWorld> worlds = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var world in worlds)
        {
            await world.DisposeAsync();
        }
    }

    private async Task<StationTestWorld> WorldAsync(double northDegrees = 0, bool georeferenced = true)
    {
        var world = await StationTestWorld.CreateAsync(
            postgres.ConnectionString, caveAt: Cave, stationsAt: (Cave.Longitude, Cave.Latitude + northDegrees), georeferenced: georeferenced);
        worlds.Add(world);
        return world;
    }

    [Theory]
    [InlineData(0, "matches")]
    [InlineData(0.001, "near")]
    [InlineData(0.01, "new")]
    [InlineData(0.1, "far")]
    public async Task An_entrance_station_is_read_by_its_distance_from_the_caves_entrances(double north, string verdict)
    {
        var world = await WorldAsync(north);

        var row = await world.StationAsync("entrance", "ent.1");

        row.GetProperty("verdict").GetString().ShouldBe(verdict);
        row.GetProperty("state").GetString().ShouldBe("open");
        row.GetProperty("surveyPath").ValueKind.ShouldNotBe(JsonValueKind.Undefined);
        if (verdict is "matches" or "near")
        {
            row.GetProperty("nearest").GetProperty("id").GetGuid().ShouldBe(world.EntranceId);
        }

        var metres = north * 111_000;
        ((double)row.GetProperty("caveDistanceM").GetInt32()).ShouldBe(metres, Math.Max(2, metres * 0.01));
    }

    [Fact]
    public async Task Binding_to_the_caves_entrance_records_it_and_leaves_the_entrance_where_the_register_has_it()
    {
        var world = await WorldAsync(0.001);
        var before = await PositionAsync(world, world.EntranceId);

        var bound = await world.ActAsync("ent.1", new { action = "bind", featureId = world.EntranceId });

        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
        var row = await bound.Content.ReadFromJsonAsync<JsonElement>();
        row.GetProperty("state").GetString().ShouldBe("bound");
        row.GetProperty("bound").GetProperty("id").GetGuid().ShouldBe(world.EntranceId);
        ((double)row.GetProperty("distanceM").GetInt32()).ShouldBe(111, 3);
        (await PositionAsync(world, world.EntranceId)).ShouldBe(before);
        (await world.ActAsync("ent.1", new { action = "bind", featureId = world.EntranceId })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task An_entrance_of_another_cave_or_one_too_far_away_is_not_bound()
    {
        var world = await WorldAsync();
        var otherCave = await world.World.World.CreateCaveAsync();
        var elsewhere = await StationTestWorld.EntranceAsync(world.World, otherCave, (Cave.Longitude, Cave.Latitude + 0.0001), "Invented other entrance");
        var farOwn = await StationTestWorld.EntranceAsync(world.World, world.CaveId, (Cave.Longitude, Cave.Latitude + 0.01), "Invented far entrance");

        var other = await world.ActAsync("ent.1", new { action = "bind", featureId = elsewhere });
        other.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(other)).ShouldBe(DataOutCodes.Data.WrongCave);

        var far = await world.ActAsync("ent.1", new { action = "bind", featureId = farOwn });
        far.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(far)).ShouldBe(DataOutCodes.Data.WrongCave);

        var missing = await world.ActAsync("ent.1", new { action = "bind", featureId = Guid.NewGuid() });
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PipelineRightsWorld.CodeAsync(missing)).ShouldBe("feature.not_found");
        (await world.BindingAsync("ent.1")).State.ShouldBe(PipelineEvidenceState.Open);
    }

    [Fact]
    public async Task Create_makes_one_entrance_of_the_cave_at_the_stations_place_protected_with_it_and_not_the_main_one()
    {
        var world = await WorldAsync(0.01);
        var cave = await world.World.World.DbAsync(db => db.Features.AsNoTracking().SingleAsync(f => f.Id == world.CaveId));

        var made = await world.ActAsync("ent.1", new { action = "create", name = "Invented new entrance" });

        made.StatusCode.ShouldBe(HttpStatusCode.OK, await made.Content.ReadAsStringAsync());
        var row = await made.Content.ReadFromJsonAsync<JsonElement>();
        row.GetProperty("state").GetString().ShouldBe("bound");
        var id = row.GetProperty("bound").GetProperty("id").GetGuid();
        var feature = await world.World.World.DbAsync(db => db.Features.AsNoTracking().Include(f => f.Entrance).SingleAsync(f => f.Id == id));
        feature.Kind.ShouldBe(FeatureKind.CaveEntrance);
        feature.Name.ShouldBe("Invented new entrance");
        feature.Entrance!.CaveFeatureId.ShouldBe(world.CaveId);
        feature.Entrance.IsMain.ShouldBeFalse();
        feature.AncestorIds.ShouldContain(world.CaveId);
        feature.Visibility.ShouldBe(Visibility.Private);
        feature.OwnerUserId.ShouldBe(cave.OwnerUserId);
        feature.CavingGroupId.ShouldBe(cave.CavingGroupId);
        var point = (Point)feature.Geom!;
        point.X.ShouldBe(Cave.Longitude, 1e-9);
        point.Y.ShouldBe(Cave.Latitude + 0.01, 1e-9);
        feature.Entrance.Altitude.ShouldBe(1000m);
        feature.Entrance.PositionQuality.ShouldBe(PositionQuality.Unknown);

        // The main entrance and the cave's own point stay as they were.
        var main = await world.World.World.DbAsync(db => db.CaveEntrances.AsNoTracking().SingleAsync(e => e.Id == world.EntranceId));
        main.IsMain.ShouldBeTrue();
        (await PositionAsync(world, world.CaveId)).ShouldBe((Cave.Longitude, Cave.Latitude));

        // In the binder's name, in the cave's history.
        (await world.World.World.DbAsync(db => db.AuditEntries.AnyAsync(a => a.EntityId == id.ToString() && a.UserId == world.OwnerId)))
            .ShouldBeTrue();

        // Sent twice, it makes one.
        var again = await world.ActAsync("ent.1", new { action = "create", name = "Invented new entrance" });
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(again)).ShouldBe(DataOutCodes.Data.StateChanged);
        (await world.World.World.DbAsync(db => db.CaveEntrances.CountAsync(e => e.CaveFeatureId == world.CaveId))).ShouldBe(2);
    }

    [Fact]
    public async Task A_station_kilometres_from_the_cave_is_made_an_entrance_only_when_the_distance_is_confirmed()
    {
        var world = await WorldAsync(0.1);

        var refused = await world.ActAsync("ent.1", new { action = "create", name = "Invented far entrance" });

        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe(DataOutCodes.Data.PositionImplausible);
        (await world.World.World.DbAsync(db => db.CaveEntrances.CountAsync(e => e.CaveFeatureId == world.CaveId))).ShouldBe(1);

        var confirmed = await world.ActAsync("ent.1", new { action = "create", name = "Invented far entrance", confirmFar = true });
        confirmed.StatusCode.ShouldBe(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
        (await world.World.World.DbAsync(db => db.CaveEntrances.CountAsync(e => e.CaveFeatureId == world.CaveId))).ShouldBe(2);
    }

    [Fact]
    public async Task A_survey_with_no_coordinate_system_gives_no_verdict_makes_nothing_and_still_binds()
    {
        var world = await WorldAsync(0.1, georeferenced: false);

        var row = await world.StationAsync("entrance", "ent.1");
        row.GetProperty("verdict").ValueKind.ShouldBe(JsonValueKind.Null);
        row.GetProperty("caveDistanceM").ValueKind.ShouldBe(JsonValueKind.Null);

        var refused = await world.ActAsync("ent.1", new { action = "create", name = "Invented entrance", confirmFar = true });
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe(DataOutCodes.Data.NotGeoreferenced);

        (await world.ActAsync("ent.1", new { action = "bind", featureId = world.EntranceId })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Unbinding_ignoring_and_unlinking_leave_every_entrance_where_it_is()
    {
        var world = await WorldAsync(0.01);
        var made = await world.ActAsync("ent.1", new { action = "create", name = "Invented kept entrance" });
        made.StatusCode.ShouldBe(HttpStatusCode.OK);
        var id = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bound").GetProperty("id").GetGuid();

        var unbound = await world.ActAsync("ent.1", new { action = "unbind" });
        unbound.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await unbound.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString().ShouldBe("open");
        (await world.ActAsync("ent.1", new { action = "ignore" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.ActAsync("ent.1", new { action = "reopen" })).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await world.Owner.DeleteAsync($"/api/v1/pipeline-projects/{world.World.LinkId}")).IsSuccessStatusCode.ShouldBeTrue();

        (await world.World.World.DbAsync(db => db.PipelineStationBindings.CountAsync(b => b.PipelineProjectId == world.World.LinkId))).ShouldBe(0);
        (await world.World.World.DbAsync(db => db.Features.CountAsync(f => (f.Id == id || f.Id == world.EntranceId) && f.DeletedAt == null))).ShouldBe(2);
    }

    private static Task<(double, double)> PositionAsync(StationTestWorld world, Guid featureId) => world.World.World.DbAsync(async db =>
    {
        var point = (Point)(await db.Features.AsNoTracking().Where(f => f.Id == featureId).Select(f => f.Geom).SingleAsync())!;
        return (point.X, point.Y);
    });
}
