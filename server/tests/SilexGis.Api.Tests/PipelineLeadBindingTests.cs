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
using SilexGis.Domain.Features;

namespace SilexGis.Api.Tests;

/// <summary>
/// A survey's continuation station beside the register's continuation points: made a point under the
/// cave whose state starts open and is never written again by a reading, or bound to a point a few
/// metres away that is the cave's or no cave's — never another cave's, never one far off.
/// </summary>
/// <remarks>
/// The model's <c>lead.1</c> lies about twenty metres from <c>ent.1</c>, at the world's
/// <see cref="StationTestWorld.StationsAt"/> plus (0.0002, 0.0001) degrees. Each test's cave is put
/// somewhere of its own: a point of no cave an earlier test of the class left in the database would
/// otherwise be near this test's station too. Every account, cave, repository and place is invented.
/// </remarks>
public sealed class PipelineLeadBindingTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private StationTestWorld world = null!;

    private (double Longitude, double Latitude) Lead => (world.StationsAt.Longitude + 0.0002, world.StationsAt.Latitude + 0.0001);

    public async ValueTask InitializeAsync() =>
        world = await StationTestWorld.CreateAsync(postgres.ConnectionString, caveAt: (25 + Random.Shared.NextDouble(), 45 + Random.Shared.NextDouble()));

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_lead_is_listed_once_and_the_unnamed_ones_only_counted()
    {
        var items = (await world.StationsAsync("lead")).GetProperty("items").EnumerateArray().ToList();

        items.Select(i => i.GetProperty("stationName").GetString()).ShouldBe(["lead.1"]);
        items[0].GetProperty("verdict").GetString().ShouldBe("new");
        var data = await world.Owner.GetFromJsonAsync<JsonElement>(world.Data);
        data.GetProperty("targets")[0].GetProperty("unnamedStations").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Create_makes_an_open_continuation_point_under_the_cave_at_the_stations_place()
    {
        var made = await world.ActAsync("lead.1", new { action = "create", name = "Invented way on" });

        made.StatusCode.ShouldBe(HttpStatusCode.OK, await made.Content.ReadAsStringAsync());
        var id = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bound").GetProperty("id").GetGuid();
        var feature = await world.World.World.DbAsync(db => db.Features.AsNoTracking().SingleAsync(f => f.Id == id));
        var continuation = await ContinuationTypeAsync();
        feature.Kind.ShouldBe(FeatureKind.Generic);
        feature.FeatureTypeId.ShouldBe(continuation);
        feature.Name.ShouldBe("Invented way on");
        JsonDocument.Parse(feature.Properties).RootElement.GetProperty("state").GetString().ShouldBe("open");
        feature.AncestorIds.ShouldContain(world.CaveId);
        feature.Visibility.ShouldBe(Visibility.Private);
        var point = (Point)feature.Geom!;
        point.X.ShouldBe(Lead.Longitude, 1e-9);
        point.Y.ShouldBe(Lead.Latitude, 1e-9);
        (await world.World.World.DbAsync(db => db.FeatureHierarchyEdges.AnyAsync(p => p.ChildId == id && p.ParentId == world.CaveId && p.IsPrimary)))
            .ShouldBeTrue();
    }

    [Fact]
    public async Task A_reading_of_the_survey_never_writes_the_state_of_a_bound_lead()
    {
        var made = await world.ActAsync("lead.1", new { action = "create", name = "Invented checked lead" });
        made.StatusCode.ShouldBe(HttpStatusCode.OK, await made.Content.ReadAsStringAsync());
        var id = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bound").GetProperty("id").GetGuid();

        // A club checks the lead and writes so on the point itself.
        await world.World.World.DbAsync(db => db.Features.Where(f => f.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.Properties, """{"state":"checked","grade":"B"}""")));

        // The survey is read again, and the station is still flagged as a continuation.
        await world.ModelReadAsync(world.Model.Id);
        await world.ModelReadAsync(world.Model.Id, succeeded: false);

        var properties = await world.World.World.DbAsync(db => db.Features.AsNoTracking().Where(f => f.Id == id).Select(f => f.Properties).SingleAsync());
        JsonDocument.Parse(properties).RootElement.GetProperty("state").GetString().ShouldBe("checked");
        JsonDocument.Parse(properties).RootElement.GetProperty("grade").GetString().ShouldBe("B");
        (await world.BindingAsync("lead.1")).State.ShouldBe(PipelineEvidenceState.Bound);
    }

    [Fact]
    public async Task A_point_of_the_cave_or_of_no_cave_within_a_few_metres_is_proposed_and_bound()
    {
        var unplaced = await ContinuationAsync("Invented loose lead", Lead, parent: null);

        var row = await world.StationAsync("lead", "lead.1");
        row.GetProperty("verdict").GetString().ShouldBe("matches");
        row.GetProperty("nearest").GetProperty("id").GetGuid().ShouldBe(unplaced);

        var bound = await world.ActAsync("lead.1", new { action = "bind", featureId = unplaced });
        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
        (await world.BindingAsync("lead.1")).FeatureId.ShouldBe(unplaced);

        var underCave = await ContinuationAsync("Invented cave lead", (Lead.Longitude, Lead.Latitude + 0.00001), parent: world.CaveId);
        (await world.ActAsync("lead.1", new { action = "unbind" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.ActAsync("lead.1", new { action = "bind", featureId = underCave })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_point_of_another_cave_one_far_off_or_one_of_another_kind_is_not_bound()
    {
        var otherCave = await world.World.World.CreateCaveAsync();
        var elsewhere = await ContinuationAsync("Invented other lead", Lead, parent: otherCave);
        var far = await ContinuationAsync("Invented far lead", (Lead.Longitude, Lead.Latitude + 0.01), parent: world.CaveId);

        foreach (var featureId in new[] { elsewhere, far, world.EntranceId })
        {
            var refused = await world.ActAsync("lead.1", new { action = "bind", featureId });
            refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe(DataOutCodes.Data.WrongCave);
        }

        (await world.BindingAsync("lead.1")).State.ShouldBe(PipelineEvidenceState.Open);
    }

    private Task<long> ContinuationTypeAsync() => world.World.World.DbAsync(db =>
        db.FeatureTypes.Where(t => t.Code == FeatureTypeSeeds.Continuation).Select(t => t.Id).SingleAsync());

    private async Task<Guid> ContinuationAsync(string name, (double Longitude, double Latitude) at, Guid? parent)
    {
        var made = await world.Owner.PostAsJsonAsync("/api/v1/features", new
        {
            kind = "generic",
            name,
            featureTypeId = await ContinuationTypeAsync(),
            geometry = new { type = "Point", coordinates = new[] { at.Longitude, at.Latitude } },
            properties = new { state = "open" },
            parents = parent is { } p ? new[] { new { parentId = p, isPrimary = true } } : null,
            locationProtected = false,
            visibility = "authenticated",
        });
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        return (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
