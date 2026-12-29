// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Features;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// Geophysical survey lines and the anomalies read off them, as features: accepted with what they
/// carry, refused when an anomaly's depths contradict each other, and held to the ordinary
/// protection rules — an anomaly under a protected cave is only approximate on the map, and a line
/// is not drawn at all, for a reader who may not place them exactly.
///
/// <para>
/// The fixtures sit in a box of their own (western Hokkaido) that no other class seeds, so a map
/// window drawn around them holds only what this class made.
/// </para>
/// </summary>
public sealed class GeophysicalSurveyTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const double BaseLon = 140.31;
    private const double BaseLat = 42.61;

    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private HttpClient viewer = null!;
    private HttpClient anonymous = null!;
    private long lineTypeId;
    private long anomalyTypeId;
    private long caveTypeId;

    public GeophysicalSurveyTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    public async ValueTask InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"geo-own-{suffix}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"geo-read-{suffix}@t.local");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            lineTypeId = await db.FeatureTypes
                .Where(t => t.Code == FeatureTypeSeeds.GeophysicalLine).Select(t => t.Id).SingleAsync();
            anomalyTypeId = await db.FeatureTypes
                .Where(t => t.Code == FeatureTypeSeeds.GeophysicalAnomaly).Select(t => t.Id).SingleAsync();
            caveTypeId = await db.CaveTypes.Where(t => t.Code == "cave").Select(t => t.Id).FirstAsync();
        }

        owner = await AuthHelper.BearerClientAsync(factory, $"geo-own-{suffix}@t.local");
        viewer = await AuthHelper.BearerClientAsync(factory, $"geo-read-{suffix}@t.local");
        anonymous = factory.CreateClient();
    }

    [Fact]
    public async Task A_line_and_its_anomalies_are_stored_with_what_they_carry()
    {
        var line = await CreatedAsync(
            lineTypeId,
            Line(BaseLon, BaseLat),
            new { method = "ert", surveyed_on = "2026-05-02", instrument = "Invented 48", operator_note = "dry soil" });
        var stored = await PropertiesAsync(line);
        stored.GetProperty("method").GetString().ShouldBe("ert");
        stored.GetProperty("surveyed_on").GetString().ShouldBe("2026-05-02");

        // As a mark, and as an outline.
        var mark = await CreatedAsync(
            anomalyTypeId,
            new { type = "Point", coordinates = new[] { BaseLon, BaseLat } },
            new { method = "ert", interpretation = "void", depth_top_m = 6.5, depth_bottom_m = 11, confidence = "possible" });
        (await PropertiesAsync(mark)).GetProperty("depth_top_m").GetDouble().ShouldBe(6.5);
        _ = await CreatedAsync(anomalyTypeId, Outline(BaseLon, BaseLat), new { interpretation = "fracture_zone" });
    }

    [Theory]
    [InlineData("""{"depth_top_m":12,"depth_bottom_m":5}""")]
    [InlineData("""{"depth_top_m":-1}""")]
    [InlineData("""{"interpretation":"cave"}""")]
    [InlineData("""{"method":"dowsing"}""")]
    public async Task An_anomaly_that_contradicts_itself_or_its_vocabulary_is_refused_on_create_and_on_update(string properties)
    {
        var bag = JsonDocument.Parse(properties).RootElement;
        var geometry = new { type = "Point", coordinates = new[] { BaseLon + 0.01, BaseLat } };

        await RefusedAsync(await owner.PostAsJsonAsync("/api/v1/features", Body(anomalyTypeId, geometry, bag)));

        var id = await CreatedAsync(anomalyTypeId, geometry, new { depth_top_m = 2, depth_bottom_m = 5 });
        await RefusedAsync(await owner.PutWithIfMatchAsync(
            $"/api/v1/features/{id}", Body(anomalyTypeId, geometry, bag)));
        (await PropertiesAsync(id)).GetProperty("depth_top_m").GetDouble().ShouldBe(2);
    }

    [Fact]
    public async Task A_line_is_not_an_anomaly_and_an_anomaly_is_not_a_line()
    {
        var point = await owner.PostAsJsonAsync("/api/v1/features", Body(
            lineTypeId, new { type = "Point", coordinates = new[] { BaseLon, BaseLat } }, new { }));
        point.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var line = await owner.PostAsJsonAsync("/api/v1/features", Body(anomalyTypeId, Line(BaseLon, BaseLat), new { }));
        line.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Under_a_protected_cave_an_anomaly_is_approximate_and_a_line_has_no_shape()
    {
        var lon = BaseLon + 0.3;
        var lat = BaseLat + 0.3;
        var cave = await CaveAsync();
        var anomaly = await CreatedAsync(
            anomalyTypeId,
            new { type = "Point", coordinates = new[] { lon + 0.003, lat + 0.002 } },
            new { interpretation = "void", depth_top_m = 4 },
            parentId: cave);
        var line = await CreatedAsync(lineTypeId, Line(lon, lat), new { method = "gpr" }, parentId: cave);

        var bbox = string.Create(CultureInfo.InvariantCulture, $"{lon - 0.1},{lat - 0.1},{lon + 0.1},{lat + 0.1}");

        var mine = await MapAsync(owner, bbox);
        IsAt(mine[anomaly], lon + 0.003, lat + 0.002).ShouldBeTrue();
        mine[line]["geometry"].ShouldNotBeNull();

        var theirs = await MapAsync(viewer, bbox);
        IsAt(theirs[anomaly], lon + 0.003, lat + 0.002).ShouldBeFalse();
        // Whether a row with a withheld shape is listed is the map's own rule; its shape is never sent.
        if (theirs.TryGetValue(line, out var withheld))
        {
            withheld["geometry"].ShouldBeNull();
        }

        (await anonymous.GetAsync($"/api/v1/features/{anomaly}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await viewer.PostAsJsonAsync("/api/v1/features", Body(lineTypeId, Line(lon, lat), new { })))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        owner?.Dispose();
        viewer?.Dispose();
        anonymous?.Dispose();
        factory.Dispose();
    }

    private static object Line(double lon, double lat) => new
    {
        type = "LineString",
        coordinates = new[] { new[] { lon, lat }, new[] { lon + 0.002, lat + 0.001 } },
    };

    private static object Outline(double lon, double lat) => new
    {
        type = "Polygon",
        coordinates = new[]
        {
            new[]
            {
                new[] { lon, lat }, new[] { lon + 0.001, lat }, new[] { lon + 0.001, lat + 0.001 }, new[] { lon, lat },
            },
        },
    };

    private static object Body(long typeId, object geometry, object properties, Guid? parentId = null) => new
    {
        kind = "generic",
        name = $"Geo {Guid.NewGuid():N}"[..20],
        featureTypeId = typeId,
        geometry,
        properties,
        parents = parentId is null ? null : new[] { new { parentId = parentId.Value, isPrimary = true } },
        locationProtected = false,
        visibility = "authenticated",
    };

    private async Task<Guid> CreatedAsync(long typeId, object geometry, object properties, Guid? parentId = null)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/features", Body(typeId, geometry, properties, parentId));
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    private static async Task RefusedAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
        JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().ShouldBe("feature.properties_invalid");
    }

    private async Task<JsonElement> PropertiesAsync(Guid id)
    {
        var response = await owner.GetAsync($"/api/v1/features/{id}");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("feature").GetProperty("properties").Clone();
    }

    private async Task<Guid> CaveAsync()
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Geo Cave {Guid.NewGuid():N}"[..24],
            caveTypeId,
            visibility = "authenticated",
            locationProtected = true,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>The window's features by id, each with its geometry (null when withheld).</summary>
    private static async Task<Dictionary<Guid, JsonNode>> MapAsync(HttpClient client, string bbox)
    {
        var response = await client.GetAsync($"/api/v1/map/features?bbox={bbox}");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        return JsonNode.Parse(body)!["features"]!.AsArray()
            .ToDictionary(f => f!["properties"]!["id"]!.GetValue<Guid>(), f => f!);
    }

    private static bool IsAt(JsonNode feature, double lon, double lat)
    {
        var at = feature["geometry"]!["coordinates"]!.AsArray();
        return Math.Abs(at[0]!.GetValue<double>() - lon) < 1e-6 && Math.Abs(at[1]!.GetValue<double>() - lat) < 1e-6;
    }
}
