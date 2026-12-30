// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The heights of a shape come back out as they went in: written to a file and read again, stored
/// and shown, and edited when nothing but a height changed. A line, a fault or an entrance that
/// lost them on the way would still look right on the map, so nobody would notice.
/// </summary>
public sealed class StoredHeightsTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string root = Path.Combine(TestScratch.Root, "silexgis-heights-" + Guid.NewGuid().ToString("N"));
    private string tag = null!;
    private HttpClient owner = null!;
    private HttpClient reader = null!;
    private long lineTypeId;
    private long pointTypeId;

    public StoredHeightsTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString, configureServices: JobWorkers.RemoveFrom);

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(root);
        tag = Guid.NewGuid().ToString("N")[..8];
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"sh-own-{tag}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"sh-read-{tag}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"sh-own-{tag}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"sh-read-{tag}@t.local");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        lineTypeId = await db.FeatureTypes.Where(t => t.Code == "fracture_line").Select(t => t.Id).SingleAsync();
        pointTypeId = await db.FeatureTypes.Where(t => t.Code == "water_flow").Select(t => t.Id).SingleAsync();
    }

    // ---------- files ----------

    [Theory]
    [InlineData(ExportFormat.GeoJson, GeofileFormat.GeoJson, "geojson")]
    [InlineData(ExportFormat.Kml, GeofileFormat.Kml, "kml")]
    [InlineData(ExportFormat.Gpx, GeofileFormat.Gpx, "gpx")]
    [InlineData(ExportFormat.Csv, GeofileFormat.Csv, "csv")]
    public void A_file_written_and_read_again_holds_the_heights(ExportFormat target, GeofileFormat format, string extension)
    {
        var path = Path.Combine(root, $"shapes.{extension}");
        File.WriteAllBytes(path, new GdalVectorIO().Write(target, "shapes",
        [
            Named("spring", "POINT Z (25.1 45.1 912.5)"),
            Named("fault", "LINESTRING Z (25 45 900, 25.1 45.1 -12.25)"),
            Named("flat", "POINT (25.2 45.2)"),
        ]));

        var read = new GdalVectorIO().Read(path, format).Features;

        Heights(read, "spring").ShouldBe([912.5]);
        Heights(read, "fault").ShouldBe([900, -12.25]);
        // A shape nobody gave a height gains none.
        Heights(read, "flat").ShouldAllBe(z => double.IsNaN(z));
    }

    /// <summary>
    /// A shapefile gives every shape in it a height or none, so it carries them when all have one
    /// and is flat otherwise, rather than inventing a zero for the shape that has none.
    /// </summary>
    [Fact]
    public void A_shapefile_carries_heights_only_when_every_shape_in_it_has_them()
    {
        double[] PointsOf(params VectorFeature[] features)
        {
            var path = Path.Combine(root, $"{Guid.NewGuid():N}.zip");
            File.WriteAllBytes(path, new GdalVectorIO().Write(ExportFormat.ShapefileZip, "shapes", features));
            return [.. new GdalVectorIO().Read(path, GeofileFormat.Shapefile).Features.SelectMany(f => f.Geom.Coordinates).Select(c => c.Z)];
        }

        var high = Named("spring", "POINT Z (25.1 45.1 912.5)");
        PointsOf(high).ShouldBe([912.5]);
        PointsOf(high, Named("flat", "POINT (25.2 45.2)")).ShouldAllBe(z => double.IsNaN(z));
    }

    // ---------- records ----------

    [Fact]
    public async Task An_edit_of_heights_alone_is_stored_and_shown_to_somebody_else()
    {
        var id = await CreateAsync("Fault", lineTypeId, "LineString", new[] { new[] { 25.0, 45, 900 }, [25.1, 45.1, 880] });
        (await HeightsAsync(owner, id)).ShouldBe([900, 880]);

        var saved = await owner.PutWithIfMatchAsync(
            $"/api/v1/features/{id}",
            Body("Fault", lineTypeId, "LineString", new[] { new[] { 25.0, 45, 900 }, [25.1, 45.1, 640] }));
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

        (await HeightsAsync(owner, id)).ShouldBe([900, 640]);
        (await HeightsAsync(reader, id)).ShouldBe([900, 640]);
    }

    [Fact]
    public async Task An_entrance_whose_altitude_alone_is_corrected_moves_its_point_and_its_caves()
    {
        long caveTypeId;
        long entranceTypeId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
            entranceTypeId = await db.EntranceTypes.Select(t => t.Id).FirstAsync();
        }

        var cave = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Heights {tag}", caveTypeId, visibility = "authenticated", locationProtected = false,
            explorationStatus = "Unknown", isShowCave = false,
        });
        cave.StatusCode.ShouldBe(HttpStatusCode.Created, await cave.Content.ReadAsStringAsync());
        var caveId = (await cave.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();

        object Entrance(decimal altitude) => new
        {
            entranceTypeId, isMain = true, altitude, positionQuality = "Gps",
            geom = new { type = "Point", coordinates = new[] { 25.3, 45.3 } },
        };
        var created = await owner.PostAsJsonAsync($"/api/v1/caves/{caveId}/entrances", Entrance(700));
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var entranceId = (await created.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();

        var corrected = await owner.PutWithIfMatchAsync($"/api/v1/cave-entrances/{entranceId}", Entrance(1200));
        corrected.IsSuccessStatusCode.ShouldBeTrue(await corrected.Content.ReadAsStringAsync());

        (await StoredAsync(entranceId)).Coordinate.Z.ShouldBe(1200);
        (await StoredAsync(caveId)).Coordinate.Z.ShouldBe(1200);
    }

    [Fact]
    public async Task An_export_gives_heights_to_a_reader_who_may_place_the_feature_and_no_height_to_one_who_may_not()
    {
        await CreateAsync("Open", pointTypeId, "Point", new[] { 25.41, 45.41, 811.5 });
        await CreateAsync("Guarded", pointTypeId, "Point", new[] { 25.42, 45.42, 922.5 }, locationProtected: true);

        async Task<Dictionary<string, int>> OrdinatesAsync(HttpClient client)
        {
            var file = await client.GetAsync($"/api/v1/export/features?format=geojson&search={tag}");
            file.StatusCode.ShouldBe(HttpStatusCode.OK, await file.Content.ReadAsStringAsync());
            var text = await file.Content.ReadAsStringAsync();
            return JsonDocument.Parse(text).RootElement.GetProperty("features").EnumerateArray().ToDictionary(
                f => f.GetProperty("properties").GetProperty("name").GetString()!,
                f => f.GetProperty("geometry").GetProperty("coordinates").GetArrayLength());
        }

        (await OrdinatesAsync(owner)).ShouldBe(
            new Dictionary<string, int> { [$"Open {tag}"] = 3, [$"Guarded {tag}"] = 3 }, ignoreOrder: true);
        (await OrdinatesAsync(reader)).ShouldBe(
            new Dictionary<string, int> { [$"Open {tag}"] = 3, [$"Guarded {tag}"] = 2 }, ignoreOrder: true);
    }

    [Fact]
    public void Every_stored_shape_is_compared_with_its_heights()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var shapes = db.Model.GetEntityTypes().SelectMany(e => e.GetProperties())
            .Where(p => p.ClrType.IsAssignableTo(typeof(Geometry))).ToList();
        shapes.ShouldNotBeEmpty();

        var low = (MultiLineString)new WKTReader().Read("MULTILINESTRING Z ((1 1 10, 2 2 10))");
        var high = (MultiLineString)new WKTReader().Read("MULTILINESTRING Z ((1 1 10, 2 2 11))");
        foreach (var shape in shapes)
        {
            Geometry a = low;
            Geometry b = high;
            if (shape.ClrType == typeof(Point))
            {
                (a, b) = (new Point(low.Coordinates[1]), new Point(high.Coordinates[1]));
            }
            else if (shape.ClrType == typeof(LineString))
            {
                (a, b) = (low.GetGeometryN(0), high.GetGeometryN(0));
            }
            else if (shape.ClrType == typeof(Polygon))
            {
                a = new WKTReader().Read("POLYGON Z ((0 0 1, 1 0 1, 1 1 1, 0 0 1))");
                b = new WKTReader().Read("POLYGON Z ((0 0 1, 1 0 2, 1 1 1, 0 0 1))");
            }

            var comparer = shape.GetValueComparer();
            comparer.Equals(a, b).ShouldBeFalse($"{shape.DeclaringType.DisplayName()}.{shape.Name}");
            comparer.Equals(a, a.Copy()).ShouldBeTrue($"{shape.DeclaringType.DisplayName()}.{shape.Name}");
        }
    }

    // ---------- helpers ----------

    private static VectorFeature Named(string name, string wkt) =>
        new(new WKTReader().Read(wkt), new Dictionary<string, object?> { ["name"] = name });

    private static double[] Heights(IEnumerable<VectorFeature> features, string name) =>
        [.. features.Single(f => Equals(f.Properties.FirstOrDefault(p => p.Key.Equals("name", StringComparison.OrdinalIgnoreCase)).Value, name))
            .Geom.Coordinates.Select(c => c.Z)];

    private object Body(string name, long featureTypeId, string type, object coordinates, bool locationProtected = false) => new
    {
        kind = "generic",
        name = $"{name} {tag}",
        featureTypeId,
        geometry = new { type, coordinates },
        visibility = "authenticated",
        locationProtected,
    };

    private async Task<Guid> CreateAsync(
        string name, long featureTypeId, string type, object coordinates, bool locationProtected = false)
    {
        var response = await owner.PostAsJsonAsync(
            "/api/v1/features", Body(name, featureTypeId, type, coordinates, locationProtected));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<Guid>();
    }

    private static async Task<double[]> HeightsAsync(HttpClient client, Guid id)
    {
        var shown = (await client.GetFromJsonAsync<JsonObject>($"/api/v1/features/{id}"))!;
        return [.. shown["feature"]!["geometry"]!["coordinates"]!.AsArray().Select(p => p![2]!.GetValue<double>())];
    }

    private async Task<Geometry> StoredAsync(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return (await db.Features.AsNoTracking().Where(f => f.Id == id).Select(f => f.Geom).SingleAsync())!;
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        owner?.Dispose();
        reader?.Dispose();
        factory.Dispose();
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // A temporary directory that outlives the run is not worth failing a test over.
        }
    }
}
