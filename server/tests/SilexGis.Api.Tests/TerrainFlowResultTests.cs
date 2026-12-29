// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Terrain;

namespace SilexGis.Api.Tests;

/// <summary>
/// Water-flow runs over one area: asked for, computed into pictures, read, and deleted; and who may
/// read one — an account that may read the terrain and may place the area it was run over.
/// </summary>
[Collection(RasterScratchCollection.Name)]
public sealed class TerrainFlowResultTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Url = FlowGround.Results;

    private FlowGround ground = null!;

    public async ValueTask InitializeAsync() => ground = await FlowGround.CreateAsync(postgres.ConnectionString);

    public ValueTask DisposeAsync()
    {
        ground.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task An_anonymous_caller_is_turned_away_and_an_account_without_the_terrain_right_is_refused()
    {
        using var anonymous = ground.Factory.CreateClient();
        var id = Guid.NewGuid();
        var run = new { areaFeatureId = id, cellMeters = 50 };

        foreach (var (client, expected) in new[]
        {
            (anonymous, HttpStatusCode.Unauthorized), (ground.WithoutTerrain, HttpStatusCode.Forbidden),
        })
        {
            (await client.GetAsync("/api/v1/terrain/flow/availability")).StatusCode.ShouldBe(expected);
            (await client.GetAsync(Url)).StatusCode.ShouldBe(expected);
            (await client.GetAsync($"{Url}/{id}")).StatusCode.ShouldBe(expected);
            (await client.PostAsJsonAsync(Url, run)).StatusCode.ShouldBe(expected);
        }

        (await anonymous.DeleteAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        // A picture's own bytes answer without a session, and only to a token.
        (await anonymous.GetAsync($"{Url}/{id}/content/wetness")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync($"{Url}/{id}/content/wetness?token=nonsense")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ground.Viewer.GetAsync(Url)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_run_writes_four_pictures_cut_to_the_area_that_anyone_with_the_terrain_right_may_read()
    {
        var area = await ground.AreaAsync();
        var id = await ground.AskAsync(ground.Owner, new { areaFeatureId = area, cellMeters = 50 });

        // Until it is computed it is its asker's business only.
        var waiting = await FlowGround.OkAsync(ground.Owner.GetAsync($"{Url}/{id}"));
        waiting.GetProperty("status").GetString().ShouldBe("queued");
        waiting.GetProperty("depressions").GetString().ShouldBe("keep");
        waiting.GetProperty("marginMeters").GetDouble().ShouldBe(1_000d);
        waiting.GetProperty("pictures").GetArrayLength().ShouldBe(0);
        waiting.GetProperty("filesMissing").GetBoolean().ShouldBeFalse();
        (await ground.Viewer.GetAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await ground.WorkAsync(id);

        var ready = await FlowGround.OkAsync(ground.Viewer.GetAsync($"{Url}/{id}"));
        ready.GetProperty("status").GetString().ShouldBe("ready", ready.GetRawText());
        ready.GetProperty("terrainBuildActive").GetBoolean().ShouldBeTrue();
        ready.GetProperty("sinks").GetInt32().ShouldBe(1);
        ready.GetProperty("mine").GetBoolean().ShouldBeFalse();
        ready.GetProperty("mayDelete").GetBoolean().ShouldBeFalse();
        ready.GetProperty("west").GetDouble().ShouldBeLessThan(FlowGround.Longitude - 0.02);
        var pictures = ready.GetProperty("pictures").EnumerateArray().ToList();
        pictures.Select(p => p.GetProperty("product").GetString())
            .ShouldBe(["accumulation", "wetness", "planCurvature", "profileCurvature"]);
        var areaCells = ready.GetProperty("areaCells").GetInt32();
        pictures[0].GetProperty("cells").GetInt32().ShouldBe(areaCells);
        areaCells.ShouldBeLessThan(ready.GetProperty("columns").GetInt32() * ready.GetProperty("rows").GetInt32() / 2);
        pictures[2].GetProperty("maximum").GetDouble().ShouldBe(StandInFlowTools.Plan, 1e-6);

        // The bytes need no session, answer in ranges, and only for the run the token names.
        using var anonymous = ground.Factory.CreateClient();
        var url = pictures[0].GetProperty("url").GetString()!;
        using var part = new HttpRequestMessage(HttpMethod.Get, url) { Headers = { Range = new RangeHeaderValue(0, 15) } };
        (await anonymous.SendAsync(part)).StatusCode.ShouldBe(HttpStatusCode.PartialContent);
        var token = url[url.IndexOf('?')..];
        (await anonymous.GetAsync($"{Url}/{Guid.NewGuid()}/content/accumulation{token}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync($"{Url}/{id}/content/flow.bin{token}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync($"{Url}/{id}/content/2{token}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Nothing it worked with is left beside what it made.
        Directory.EnumerateFileSystemEntries(Path.Combine(ground.BuildRoot, "terrain-flow", id.ToString("N")))
            .Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)
            .ShouldBe(["accumulation.tif", "flow.bin", "plan-curvature.tif", "profile-curvature.tif", "wetness.tif"]);

        (await FlowGround.OkAsync(ground.Viewer.GetAsync($"{Url}?areaFeatureId={area}"))).GetArrayLength().ShouldBe(1);
        (await FlowGround.OkAsync(ground.Viewer.GetAsync($"{Url}?areaFeatureId={Guid.NewGuid()}"))).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Filling_the_hollows_is_a_choice_the_run_records()
    {
        var area = await ground.AreaAsync();

        var filled = await ground.RunAsync(ground.Owner, area, depressions: "fill");

        var dto = await FlowGround.OkAsync(ground.Owner.GetAsync($"{Url}/{filled}"));
        dto.GetProperty("depressions").GetString().ShouldBe("fill");
        dto.GetProperty("sinks").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task A_run_over_an_area_the_reader_may_not_place_is_not_there_for_them()
    {
        var hidden = await ground.AreaAsync(locationProtected: true);
        var id = await ground.RunAsync(ground.Owner, hidden);
        await FlowGround.OkAsync(ground.Owner.GetAsync($"{Url}/{id}"));

        // Asked about, listed, asked for and deleted: each the same as for one that never was.
        (await FlowGround.ShapeAsync(await ground.Viewer.GetAsync($"{Url}/{id}")))
            .ShouldBe(await FlowGround.ShapeAsync(await ground.Viewer.GetAsync($"{Url}/{Guid.NewGuid()}")));
        (await FlowGround.OkAsync(ground.Viewer.GetAsync(Url))).EnumerateArray()
            .ShouldNotContain(r => r.GetProperty("id").GetGuid() == id);
        (await FlowGround.OkAsync(ground.Viewer.GetAsync($"{Url}?areaFeatureId={hidden}"))).GetArrayLength().ShouldBe(0);
        (await FlowGround.ShapeAsync(await ground.Viewer.PostAsJsonAsync(Url, new { areaFeatureId = hidden, cellMeters = 50 })))
            .ShouldBe(await FlowGround.ShapeAsync(
                await ground.Viewer.PostAsJsonAsync(Url, new { areaFeatureId = Guid.NewGuid(), cellMeters = 50 })));
        (await FlowGround.ShapeAsync(await ground.Viewer.DeleteAsync($"{Url}/{id}")))
            .ShouldBe(await FlowGround.ShapeAsync(await ground.Viewer.DeleteAsync($"{Url}/{Guid.NewGuid()}")));
    }

    [Fact]
    public async Task An_area_protected_after_the_run_takes_the_run_out_of_reach()
    {
        var area = await ground.AreaAsync();
        var id = await ground.RunAsync(ground.Owner, area);
        await FlowGround.OkAsync(ground.Viewer.GetAsync($"{Url}/{id}"));

        await ground.ProtectAsync(area);

        // The area itself may still be read, only not placed: that is what takes the run away.
        await FlowGround.OkAsync(ground.Viewer.GetAsync($"/api/v1/features/{area}"));
        (await FlowGround.ShapeAsync(await ground.Viewer.GetAsync($"{Url}/{id}")))
            .ShouldBe(await FlowGround.ShapeAsync(await ground.Viewer.GetAsync($"{Url}/{Guid.NewGuid()}")));
        (await FlowGround.OkAsync(ground.Viewer.GetAsync(Url))).EnumerateArray()
            .ShouldNotContain(r => r.GetProperty("id").GetGuid() == id);
        (await FlowGround.CodeAsync(await ground.Viewer.PostAsJsonAsync(
                FlowGround.Catchment, new { longitude = FlowGround.Longitude, latitude = FlowGround.Latitude })))
            .ShouldBe("terrain_flow.not_covered");
        await FlowGround.OkAsync(ground.Owner.GetAsync($"{Url}/{id}"));
    }

    [Fact]
    public async Task A_run_over_a_deleted_area_is_shown_to_its_asker_and_administrators_only_to_be_deleted()
    {
        var area = await ground.AreaAsync();
        var id = await ground.RunAsync(ground.Owner, area);
        var folder = Path.Combine(ground.BuildRoot, "terrain-flow", id.ToString("N"));
        var name = $"fl-adm-{Guid.NewGuid():N}@t.local";
        await AuthHelper.CreateUserAsync(ground.Factory, GlobalRoles.Admin, name);
        using var admin = await AuthHelper.BearerClientAsync(ground.Factory, name);

        (await ground.Owner.DeleteAsync($"/api/v1/features/{area}")).IsSuccessStatusCode.ShouldBeTrue();

        foreach (var client in new[] { ground.Owner, admin })
        {
            var listed = (await FlowGround.OkAsync(client.GetAsync(Url))).EnumerateArray()
                .Single(r => r.GetProperty("id").GetGuid() == id);
            foreach (var seen in new[] { listed, await FlowGround.OkAsync(client.GetAsync($"{Url}/{id}")) })
            {
                seen.GetProperty("areaDeleted").GetBoolean().ShouldBeTrue();
                seen.GetProperty("mayDelete").GetBoolean().ShouldBeTrue();
                seen.GetProperty("filesMissing").GetBoolean().ShouldBeFalse();
                seen.GetProperty("pictures").GetArrayLength().ShouldBe(0);
                foreach (var withheld in new[] { "areaName", "west", "south", "east", "north" })
                {
                    seen.GetProperty(withheld).ValueKind.ShouldBe(JsonValueKind.Null, withheld);
                }
            }

            // It answers no question about the ground any more.
            (await FlowGround.CodeAsync(await client.PostAsJsonAsync(
                    FlowGround.Catchment, new { longitude = FlowGround.Longitude, latitude = FlowGround.Latitude })))
                .ShouldBe("terrain_flow.not_covered");
        }

        (await FlowGround.OkAsync(ground.Viewer.GetAsync(Url))).EnumerateArray()
            .ShouldNotContain(r => r.GetProperty("id").GetGuid() == id);
        (await FlowGround.ShapeAsync(await ground.Viewer.GetAsync($"{Url}/{id}")))
            .ShouldBe(await FlowGround.ShapeAsync(await ground.Viewer.GetAsync($"{Url}/{Guid.NewGuid()}")));

        (await ground.Owner.DeleteAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        Directory.Exists(folder).ShouldBeFalse();
    }

    [Fact]
    public async Task An_area_closed_to_whoever_ran_over_it_does_not_look_deleted_to_them()
    {
        var area = await ground.AreaAsync();
        var id = await ground.RunAsync(ground.Viewer, area);
        await FlowGround.OkAsync(ground.Viewer.GetAsync($"{Url}/{id}"));

        // Closed two ways: still read but not placed, and not read at all.
        await ground.ProtectAsync(area);
        await AbsentAsync();
        await ground.ProtectAsync(area, locationProtected: false);
        await FlowGround.OkAsync(ground.Viewer.GetAsync($"{Url}/{id}"));
        await ground.InDatabaseAsync(db => db.Features.Where(f => f.Id == area)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Visibility, Visibility.Private)));
        await AbsentAsync();

        // Taking it away works all the same.
        (await ground.Viewer.DeleteAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        async Task AbsentAsync()
        {
            (await FlowGround.OkAsync(ground.Viewer.GetAsync(Url))).EnumerateArray()
                .ShouldNotContain(r => r.GetProperty("id").GetGuid() == id);
            (await FlowGround.ShapeAsync(await ground.Viewer.GetAsync($"{Url}/{id}")))
                .ShouldBe(await FlowGround.ShapeAsync(await ground.Viewer.GetAsync($"{Url}/{Guid.NewGuid()}")));
        }
    }

    [Fact]
    public async Task An_account_has_so_many_runs_waiting_and_kept_and_two_requests_at_once_count_each_other()
    {
        var run = new { areaFeatureId = await ground.AreaAsync(), cellMeters = 50 };
        await ground.AskAsync(ground.Owner, run);
        var second = await ground.AskAsync(ground.Owner, run);

        // Room for one more, asked for twice at the same moment.
        var both = await Task.WhenAll(ground.Owner.PostAsJsonAsync(Url, run), ground.Owner.PostAsJsonAsync(Url, run));
        both.Select(r => r.StatusCode).Order().ShouldBe([HttpStatusCode.Accepted, HttpStatusCode.Conflict]);
        (await FlowGround.CodeAsync(both.Single(r => r.StatusCode == HttpStatusCode.Conflict)))
            .ShouldBe("terrain_flow.too_many_waiting");

        // Somebody else has room of their own, and deleting one makes room.
        await ground.AskAsync(ground.Viewer, run);
        (await ground.Owner.DeleteAsync($"{Url}/{second}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ground.AskAsync(ground.Owner, run);

        await ground.InDatabaseAsync(async db =>
        {
            await db.TerrainFlowResults.Where(r => r.RequestedByUserId == ground.OwnerId).ExecuteDeleteAsync();
            db.TerrainFlowResults.AddRange(Enumerable.Range(0, TerrainRunLimits.MaxKept).Select(_ => new TerrainFlowResult
            {
                AreaFeatureId = run.areaFeatureId,
                CellMeters = 50,
                RequestedByUserId = ground.OwnerId,
                Status = TerrainFlowResultStatus.Failed,
            }));
            await db.SaveChangesAsync();
        });
        var full = await ground.Owner.PostAsJsonAsync(Url, run);
        full.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await FlowGround.CodeAsync(full)).ShouldBe("terrain_flow.too_many_kept");
        await ground.InDatabaseAsync(async db =>
            (await db.TerrainFlowResults.CountAsync(r => r.RequestedByUserId == ground.OwnerId)).ShouldBe(TerrainRunLimits.MaxKept));
    }

    [Theory]
    [InlineData("""{"cellMeters": 0.5}""")]
    [InlineData("""{"cellMeters": 5000}""")]
    [InlineData("""{"cellMeters": 50, "marginMeters": -1}""")]
    [InlineData("""{"cellMeters": 50, "shallowMeters": 51}""")]
    [InlineData("""{"cellMeters": 50, "depressions": "fill", "shallowMeters": 2}""")]
    [InlineData("""{"cellMeters": 50, "depressions": "drain"}""")]
    [InlineData("""{"cellMeters": 1, "marginMeters": 20000}""")]
    public async Task A_run_outside_the_limits_is_refused_and_queues_nothing(string settings)
    {
        var area = await ground.AreaAsync();
        var body = JsonSerializer.Deserialize<Dictionary<string, object>>(settings)!;
        body["areaFeatureId"] = area;

        (await ground.Owner.PostAsJsonAsync(Url, body)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        await ground.InDatabaseAsync(async db =>
            (await db.TerrainFlowResults.CountAsync(r => r.AreaFeatureId == area)).ShouldBe(0));
    }

    [Fact]
    public async Task A_point_is_no_area_and_a_missing_program_or_elevation_is_said_before_anything_is_queued()
    {
        var area = await ground.AreaAsync();
        var run = new { areaFeatureId = area, cellMeters = 50 };

        var point = await ground.Owner.PostAsJsonAsync(
            Url, new { areaFeatureId = await ground.SinkholeAsync(), cellMeters = 50 });
        point.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        ground.Tools.Available = false;
        (await FlowGround.OkAsync(ground.Owner.GetAsync("/api/v1/terrain/flow/availability")))
            .GetProperty("analysisAvailable").GetBoolean().ShouldBeFalse();
        var without = await ground.Owner.PostAsJsonAsync(Url, run);
        without.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await FlowGround.CodeAsync(without)).ShouldBe("terrain_flow.analysis_unavailable");
        ground.Tools.Available = true;

        await ground.InDatabaseAsync(db => db.TerrainBuilds.ExecuteUpdateAsync(s => s.SetProperty(b => b.IsActive, false)));
        var dry = await ground.Owner.PostAsJsonAsync(Url, run);
        dry.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await FlowGround.CodeAsync(dry)).ShouldBe("terrain_flow.no_terrain");
    }

    [Fact]
    public async Task A_run_that_cannot_be_finished_says_why_and_leaves_nothing_behind()
    {
        // Ground nobody has elevation for, a program that fails, and a right taken away meanwhile.
        var far = await ground.AreaAsync(longitude: FlowGround.Longitude + 2d);
        var nowhere = await ground.AskAsync(ground.Owner, new { areaFeatureId = far, cellMeters = 50 });
        await Should.ThrowAsync<Exception>(() => ground.WorkAsync(nowhere));
        await FailedAsync(nowhere, "terrain_flow.no_elevation");

        var area = await ground.AreaAsync();
        var broken = await ground.AskAsync(ground.Owner, new { areaFeatureId = area, cellMeters = 50 });
        ground.Tools.First.Enqueue(new Infrastructure.Analysis.WhiteboxRunResult(false, 2, [], "/srv/secret/path"));
        await Should.ThrowAsync<Exception>(() => ground.WorkAsync(broken));
        (await FailedAsync(broken, "terrain_flow.failed")).GetRawText().ShouldNotContain("secret");

        var lost = await ground.AskAsync(ground.Owner, new { areaFeatureId = area, cellMeters = 50 });
        await ground.InDatabaseAsync(db => db.AccessEntries.Where(e => e.SubjectId == ground.OwnerId).ExecuteDeleteAsync());
        await Should.ThrowAsync<Exception>(() => ground.WorkAsync(lost));
        await ground.InDatabaseAsync(async db =>
        {
            var row = await db.TerrainFlowResults.SingleAsync(r => r.Id == lost);
            row.Status.ShouldBe(TerrainFlowResultStatus.Failed);
            row.ErrorCode.ShouldBe("terrain_flow.access_changed");
        });

        async Task<JsonElement> FailedAsync(Guid id, string code)
        {
            var dto = await FlowGround.OkAsync(ground.Owner.GetAsync($"{Url}/{id}"));
            dto.GetProperty("status").GetString().ShouldBe("failed");
            dto.GetProperty("errorCode").GetString().ShouldBe(code);
            Directory.Exists(Path.Combine(ground.BuildRoot, "terrain-flow", id.ToString("N"))).ShouldBeFalse();
            return dto;
        }
    }

    [Fact]
    public async Task Whoever_asked_may_delete_a_run_and_a_reader_may_not()
    {
        var id = await ground.RunAsync(ground.Owner, await ground.AreaAsync());
        var folder = Path.Combine(ground.BuildRoot, "terrain-flow", id.ToString("N"));

        (await ground.Viewer.DeleteAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        Directory.Exists(folder).ShouldBeTrue();
        (await ground.Owner.DeleteAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        Directory.Exists(folder).ShouldBeFalse();
        (await ground.Owner.GetAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_run_whose_files_are_gone_says_so_and_offers_no_address()
    {
        var id = await ground.RunAsync(ground.Owner, await ground.AreaAsync());
        Directory.Delete(Path.Combine(ground.BuildRoot, "terrain-flow", id.ToString("N")), recursive: true);

        var dto = await FlowGround.OkAsync(ground.Owner.GetAsync($"{Url}/{id}"));

        dto.GetProperty("filesMissing").GetBoolean().ShouldBeTrue();
        dto.GetProperty("pictures").EnumerateArray().ShouldAllBe(p => p.GetProperty("url").ValueKind == JsonValueKind.Null);
    }
}
