// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Features;

namespace SilexGis.Api.Tests;

/// <summary>
/// The catchment above a place: a closed bowl of a known size, from a position, a recorded
/// sinkhole and an outline; and that a feature the caller may not place is answered about exactly
/// as one that does not exist.
/// </summary>
[Collection(RasterScratchCollection.Name)]
public sealed class TerrainCatchmentTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Url = FlowGround.Catchment;

    // To the rim, five hundred metres from the bottom.
    private const double BowlM2 = Math.PI * 500d * 500d;

    private FlowGround ground = null!;

    public async ValueTask InitializeAsync() => ground = await FlowGround.CreateAsync(postgres.ConnectionString);

    public ValueTask DisposeAsync()
    {
        ground.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task The_bottom_of_a_bowl_drains_the_bowl_from_a_position_or_a_sinkhole_alike()
    {
        var run = await ground.RunAsync(ground.Owner, await ground.AreaAsync(), cellMeters: 25);
        var sinkhole = await ground.SinkholeAsync();

        var byPosition = await AskAsync(ground.Viewer, new { longitude = FlowGround.Longitude, latitude = FlowGround.Latitude });
        var byFeature = await AskAsync(ground.Viewer, new { featureId = sinkhole });

        byPosition.GetProperty("resultId").GetGuid().ShouldBe(run);
        byPosition.GetProperty("areaM2").GetDouble().ShouldBe(BowlM2, BowlM2 * 0.1);
        byPosition.GetProperty("reachesEdge").GetBoolean().ShouldBeFalse();
        byPosition.GetProperty("endsHere").GetBoolean().ShouldBeTrue();
        byPosition.GetProperty("movedMeters").GetDouble().ShouldBeLessThanOrEqualTo(50d);
        byPosition.GetProperty("outline").GetProperty("type").GetString().ShouldBeOneOf("Polygon", "MultiPolygon");
        byFeature.GetProperty("areaM2").GetDouble().ShouldBe(byPosition.GetProperty("areaM2").GetDouble());
        byFeature.GetProperty("sourceIsProtected").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task An_outline_is_answered_from_its_cell_most_ground_drains_through()
    {
        await ground.RunAsync(ground.Owner, await ground.AreaAsync(), cellMeters: 25);
        const double Half = 0.002;
        var doline = await ground.FeatureAsync(
            FeatureTypeSeeds.KarstArea,
            new
            {
                type = "Polygon",
                coordinates = new[]
                {
                    new[]
                    {
                        new[] { FlowGround.Longitude - Half, FlowGround.Latitude - Half },
                        new[] { FlowGround.Longitude + Half, FlowGround.Latitude - Half },
                        new[] { FlowGround.Longitude + Half, FlowGround.Latitude + Half },
                        new[] { FlowGround.Longitude - Half, FlowGround.Latitude - Half },
                    },
                },
            },
            locationProtected: false);

        var answer = await AskAsync(ground.Owner, new { featureId = doline });

        answer.GetProperty("movedMeters").ValueKind.ShouldBe(JsonValueKind.Null);
        answer.GetProperty("areaM2").GetDouble().ShouldBe(BowlM2, BowlM2 * 0.1);
    }

    [Fact]
    public async Task With_the_hollows_filled_the_water_runs_on_and_the_named_run_is_the_one_walked()
    {
        var area = await ground.AreaAsync();
        var filled = await ground.RunAsync(ground.Owner, area, depressions: "fill");
        await ground.RunAsync(ground.Owner, area);

        var answer = await AskAsync(ground.Owner, new
        {
            resultId = filled, longitude = FlowGround.Longitude, latitude = FlowGround.Latitude, snapMeters = 0,
        });

        answer.GetProperty("resultId").GetGuid().ShouldBe(filled);
        answer.GetProperty("depressions").GetString().ShouldBe("fill");
        answer.GetProperty("endsHere").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_catchment_cut_off_by_the_edge_of_the_computed_ground_says_so()
    {
        // No margin, and an area that ends inside the bowl: its bottom drains ground beyond it.
        var id = await ground.AskAsync(
            ground.Owner, new { areaFeatureId = await ground.AreaAsync(half: 0.003), cellMeters = 25, marginMeters = 0 });
        await ground.WorkAsync(id);

        var answer = await AskAsync(ground.Owner, new { longitude = FlowGround.Longitude, latitude = FlowGround.Latitude });

        answer.GetProperty("reachesEdge").GetBoolean().ShouldBeTrue();
        answer.GetProperty("areaM2").GetDouble().ShouldBeLessThan(BowlM2 * 0.9);
    }

    [Fact]
    public async Task Where_the_computed_ground_ends_the_water_neither_stops_nor_is_said_to_run_on()
    {
        var run = await ground.RunAsync(ground.Owner, await ground.AreaAsync());
        var box = await FlowGround.OkAsync(ground.Owner.GetAsync($"{FlowGround.Results}/{run}"));

        // Beyond the rim the ground falls away on every side, so its corner is the lowest of it.
        var corner = await AskAsync(ground.Owner, new
        {
            resultId = run,
            longitude = box.GetProperty("west").GetDouble() + 1e-5,
            latitude = box.GetProperty("north").GetDouble() - 1e-5,
            snapMeters = 0,
        });
        corner.GetProperty("endsHere").GetBoolean().ShouldBeFalse();
        corner.GetProperty("stopsAtEdge").GetBoolean().ShouldBeTrue();

        var bottom = await AskAsync(ground.Owner, new { longitude = FlowGround.Longitude, latitude = FlowGround.Latitude });
        bottom.GetProperty("endsHere").GetBoolean().ShouldBeTrue();
        bottom.GetProperty("stopsAtEdge").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_feature_the_caller_may_not_place_is_answered_as_one_that_does_not_exist()
    {
        var hidden = await ground.SinkholeAsync(locationProtected: true);
        var missing = new { featureId = Guid.NewGuid() };
        var asked = new { featureId = hidden };

        // The same before any run covers it and after, so neither says whether one does.
        var before = await FlowGround.ShapeAsync(await ground.Viewer.PostAsJsonAsync(Url, asked));
        before.ShouldBe(await FlowGround.ShapeAsync(await ground.Viewer.PostAsJsonAsync(Url, missing)));
        var run = await ground.RunAsync(ground.Owner, await ground.AreaAsync());
        (await FlowGround.ShapeAsync(await ground.Viewer.PostAsJsonAsync(Url, asked))).ShouldBe(before);
        (await FlowGround.ShapeAsync(await ground.Viewer.PostAsJsonAsync(Url, new { featureId = hidden, resultId = run })))
            .ShouldBe(before);
        before.ShouldStartWith("404|");

        // Whoever may place it is answered, and told that the outline leads to a protected place.
        (await AskAsync(ground.Owner, asked)).GetProperty("sourceIsProtected").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task A_run_the_caller_may_not_read_is_neither_used_nor_admitted_to()
    {
        var hidden = await ground.RunAsync(ground.Owner, await ground.AreaAsync(locationProtected: true));
        var here = new { longitude = FlowGround.Longitude, latitude = FlowGround.Latitude };

        (await FlowGround.CodeAsync(await ground.Viewer.PostAsJsonAsync(Url, here))).ShouldBe("terrain_flow.not_covered");
        (await FlowGround.ShapeAsync(await ground.Viewer.PostAsJsonAsync(
                Url, new { resultId = hidden, here.longitude, here.latitude })))
            .ShouldBe(await FlowGround.ShapeAsync(await ground.Viewer.PostAsJsonAsync(
                Url, new { resultId = Guid.NewGuid(), here.longitude, here.latitude })));
        (await AskAsync(ground.Owner, here)).GetProperty("resultId").GetGuid().ShouldBe(hidden);

        // An open run beside it is the one that answers the viewer, although the hidden one is newer.
        var open = await ground.RunAsync(ground.Owner, await ground.AreaAsync());
        var newer = await ground.RunAsync(ground.Owner, await ground.AreaAsync(locationProtected: true));
        (await AskAsync(ground.Owner, here)).GetProperty("resultId").GetGuid().ShouldBe(newer);
        (await AskAsync(ground.Viewer, here)).GetProperty("resultId").GetGuid().ShouldBe(open);

        // Nor does a hidden run without its files say that it is there.
        (await ground.Owner.DeleteAsync($"{FlowGround.Results}/{open}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        foreach (var id in new[] { hidden, newer })
        {
            Directory.Delete(Path.Combine(ground.BuildRoot, "terrain-flow", id.ToString("N")), recursive: true);
        }

        (await FlowGround.CodeAsync(await ground.Owner.PostAsJsonAsync(Url, here))).ShouldBe("terrain_flow.files_missing");
        (await FlowGround.CodeAsync(await ground.Viewer.PostAsJsonAsync(Url, here))).ShouldBe("terrain_flow.not_covered");
    }

    [Fact]
    public async Task A_place_no_run_covers_a_line_and_a_run_without_its_files_are_each_said()
    {
        var run = await ground.RunAsync(ground.Owner, await ground.AreaAsync());
        var line = await ground.FeatureAsync(
            FeatureTypeSeeds.FractureLine,
            new { type = "LineString", coordinates = new[] { new[] { 83d, -48.9 }, new[] { 83.001, -48.9 } } },
            locationProtected: false);

        var away = await ground.Owner.PostAsJsonAsync(Url, new { longitude = 10, latitude = 10 });
        away.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await FlowGround.CodeAsync(away)).ShouldBe("terrain_flow.not_covered");
        var shapeless = await ground.Owner.PostAsJsonAsync(Url, new { featureId = line });
        shapeless.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FlowGround.CodeAsync(shapeless)).ShouldBe("terrain_flow.no_position");

        Directory.Delete(Path.Combine(ground.BuildRoot, "terrain-flow", run.ToString("N")), recursive: true);
        var gone = await ground.Owner.PostAsJsonAsync(
            Url, new { longitude = FlowGround.Longitude, latitude = FlowGround.Latitude });
        gone.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await FlowGround.CodeAsync(gone)).ShouldBe("terrain_flow.files_missing");
    }

    [Fact]
    public async Task An_anonymous_caller_an_account_without_the_terrain_right_and_a_muddled_question_are_refused()
    {
        using var anonymous = ground.Factory.CreateClient();
        var here = new { longitude = 83, latitude = -48.9 };

        (await anonymous.PostAsJsonAsync(Url, here)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ground.WithoutTerrain.PostAsJsonAsync(Url, here)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        foreach (var muddled in new object[]
        {
            new { },
            new { longitude = 83 },
            new { longitude = 183, latitude = 0 },
            new { featureId = Guid.NewGuid(), longitude = 83, latitude = 0 },
            new { longitude = 83, latitude = 0, snapMeters = 1_001 },
        })
        {
            (await ground.Owner.PostAsJsonAsync(Url, muddled)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
    }

    private static Task<JsonElement> AskAsync(HttpClient client, object request) =>
        FlowGround.OkAsync(client.PostAsJsonAsync(Url, request));
}
