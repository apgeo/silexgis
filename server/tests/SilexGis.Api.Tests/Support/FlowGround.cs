// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MaxRev.Gdal.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetTopologySuite.Geometries;
using OSGeo.GDAL;
using OSGeo.OSR;
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Terrain;
using SilexGis.Infrastructure.Analysis;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// An installation with one invented piece of ground to follow water over: in open ocean, a closed
/// bowl a kilometre across to its rim, falling away on every side beyond it. The analysis program
/// is stood in for, and the queue is worked by hand.
/// </summary>
internal sealed class FlowGround : IDisposable
{
    public const string Results = "/api/v1/terrain/flow/results";
    public const string Catchment = "/api/v1/terrain/flow/catchment";

    /// <summary>The bottom of the bowl.</summary>
    public const double Longitude = 83d;
    public const double Latitude = -48.9;

    private const double MetersPerDegree = 111_320d;
    private const double Pixel = 0.0005;
    private const int Side = 160;

    private FlowGround(string connectionString)
    {
        BuildRoot = Path.Combine(TestScratch.Root, $"silexgis-flow-{Guid.NewGuid():N}");
        Factory = new SilexGisApiFactory(
            connectionString,
            new Dictionary<string, string?> { ["Terrain:BuildRoot"] = BuildRoot },
            services =>
            {
                JobWorkers.RemoveFrom(services);
                services.Replace(ServiceDescriptor.Singleton<IWhiteboxTools>(Tools));
            });
    }

    public StandInFlowTools Tools { get; } = new();

    public SilexGisApiFactory Factory { get; }

    public string BuildRoot { get; }

    public Guid BuildId { get; private set; }

    /// <summary>An editor holding the right to read the terrain.</summary>
    public HttpClient Owner { get; private set; } = null!;

    public Guid OwnerId { get; private set; }

    /// <summary>A viewer holding it too, who may place no protected feature of somebody else's.</summary>
    public HttpClient Viewer { get; private set; } = null!;

    /// <summary>A viewer who does not hold it.</summary>
    public HttpClient WithoutTerrain { get; private set; } = null!;

    public static async Task<FlowGround> CreateAsync(string connectionString)
    {
        var ground = new FlowGround(connectionString);
        await ground.SeedAsync();
        return ground;
    }

    public void Dispose()
    {
        Owner?.Dispose();
        Viewer?.Dispose();
        WithoutTerrain?.Dispose();
        Factory.Dispose();
        if (Directory.Exists(BuildRoot))
        {
            Directory.Delete(BuildRoot, recursive: true);
        }
    }

    public async Task InDatabaseAsync(Func<SilexGisDbContext, Task> work)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await work(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    /// <summary>A square of about a kilometre and a half each way round the bowl.</summary>
    public Task<Guid> AreaAsync(bool locationProtected = false, double longitude = Longitude, double half = 0.01) =>
        FeatureAsync(
            FeatureTypeSeeds.KarstArea,
            new
            {
                type = "Polygon",
                coordinates = new[]
                {
                    new[]
                    {
                        new[] { longitude - half, Latitude - half }, new[] { longitude + half, Latitude - half },
                        new[] { longitude + half, Latitude + half }, new[] { longitude - half, Latitude + half },
                        new[] { longitude - half, Latitude - half },
                    },
                },
            },
            locationProtected);

    public Task<Guid> SinkholeAsync(bool locationProtected = false, double longitude = Longitude) =>
        FeatureAsync(
            FeatureTypeSeeds.Sinkhole, new { type = "Point", coordinates = new[] { longitude, Latitude } }, locationProtected);

    public async Task<Guid> FeatureAsync(string type, object geometry, bool locationProtected)
    {
        long typeId = 0;
        await InDatabaseAsync(async db =>
            typeId = await db.FeatureTypes.Where(t => t.Code == type).Select(t => t.Id).SingleAsync());
        var response = await Owner.PostAsJsonAsync("/api/v1/features", new
        {
            kind = "generic",
            name = $"Flow {Guid.NewGuid():N}"[..20],
            featureTypeId = typeId,
            geometry,
            locationProtected,
            visibility = "authenticated",
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Protects or releases a feature's position the way its own form does, so that everything derived from it follows.</summary>
    public async Task ProtectAsync(Guid featureId, bool locationProtected = true)
    {
        var envelope = await OkAsync(Owner.GetAsync($"/api/v1/features/{featureId}"));
        var feature = envelope.GetProperty("feature");
        var code = feature.GetProperty("featureTypeCode").GetString();
        long typeId = 0;
        await InDatabaseAsync(async db =>
            typeId = await db.FeatureTypes.Where(t => t.Code == code).Select(t => t.Id).SingleAsync());
        var saved = await Owner.PutWithIfMatchAsync($"/api/v1/features/{featureId}", new
        {
            name = feature.GetProperty("name").GetString(),
            featureTypeId = typeId,
            geometry = feature.GetProperty("geometry"),
            visibility = feature.GetProperty("visibility").GetString(),
            locationProtected,
        });
        saved.IsSuccessStatusCode.ShouldBeTrue(await saved.Content.ReadAsStringAsync());
    }

    public async Task<Guid> AskAsync(HttpClient client, object request)
    {
        var asked = await client.PostAsJsonAsync(Results, request);
        var payload = await asked.Content.ReadAsStringAsync();
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Carries a run's own queued job through, the way the terrain worker would.</summary>
    public async Task WorkAsync(Guid resultId)
    {
        var jobs = await QueuedJob.OfKindAsync(Factory.Services, ProcessingJobKinds.TerrainFlowRun);
        var job = jobs.Single(j =>
            JsonSerializer.Deserialize<TerrainFlowRunPayload>(j.Payload, JsonSerializerOptions.Web)!
                .TerrainFlowResultId == resultId);
        await QueuedJob.RunAsync(Factory.Services, job.Id);
    }

    public async Task<Guid> RunAsync(HttpClient client, Guid area, double cellMeters = 50, string? depressions = null)
    {
        var id = await AskAsync(client, new { areaFeatureId = area, cellMeters, depressions });
        await WorkAsync(id);
        return id;
    }

    public static async Task<JsonElement> OkAsync(Task<HttpResponseMessage> sent)
    {
        var response = await sent;
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return JsonDocument.Parse(payload).RootElement;
    }

    /// <summary>A refusal with what differs between any two requests taken out.</summary>
    public static async Task<string> ShapeAsync(HttpResponseMessage response)
    {
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return (int)response.StatusCode + "|" + string.Join(
            "|",
            root.EnumerateObject()
                .Where(p => p.Name is not ("traceId" or "instance"))
                .Select(p => $"{p.Name}={p.Value}"));
    }

    public static async Task<string> CodeAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString()!;

    private async Task SeedAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        OwnerId = await AuthHelper.CreateUserAsync(Factory, GlobalRoles.Editor, $"fl-own-{suffix}@t.local");
        var viewerId = await AuthHelper.CreateUserAsync(Factory, GlobalRoles.Viewer, $"fl-read-{suffix}@t.local");
        await AuthHelper.CreateUserAsync(Factory, GlobalRoles.Viewer, $"fl-dry-{suffix}@t.local");
        await InDatabaseAsync(async db =>
        {
            foreach (var id in new[] { OwnerId, viewerId })
            {
                db.AccessEntries.Add(new AccessEntry
                {
                    SubjectKind = AccessSubjectKind.User,
                    SubjectId = id,
                    Domain = AccessDomain.Terrain,
                    Actions = AccessAction.Read,
                    Effect = AccessEffect.Allow,
                    ScopeKind = AccessScopeKind.All,
                });
            }

            // The tests of a class share a database and the ground lies always at the same place: a
            // run an earlier test left would answer for it, from files that went with that test.
            await db.TerrainFlowResults.ExecuteDeleteAsync();
            await db.TerrainBuilds.Where(b => b.IsActive)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.IsActive, false));
            var build = new TerrainBuild
            {
                Extent = Box(),
                RequestedMaxDepth = 13,
                Status = TerrainBuildStatus.Succeeded,
                Phase = TerrainBuildPhase.Pending,
                HeightDatum = TerrainHeightDatum.Orthometric,
                GeoidHeightM = 0,
                IsActive = true,
            };
            db.TerrainBuilds.Add(build);
            await db.SaveChangesAsync();
            BuildId = build.Id;
        });

        var prepared = Path.Combine(BuildRoot, BuildId.ToString("N"), "prepared");
        Directory.CreateDirectory(prepared);
        WriteBowl(Path.Combine(prepared, "ground.tif"));

        Owner = await AuthHelper.BearerClientAsync(Factory, $"fl-own-{suffix}@t.local");
        Viewer = await AuthHelper.BearerClientAsync(Factory, $"fl-read-{suffix}@t.local");
        WithoutTerrain = await AuthHelper.BearerClientAsync(Factory, $"fl-dry-{suffix}@t.local");
    }

    private static Polygon Box()
    {
        var box = new Envelope(Longitude - 0.04, Longitude + 0.04, Latitude - 0.04, Latitude + 0.04);
        return (Polygon)new GeometryFactory(new PrecisionModel(), 4326).ToGeometry(box);
    }

    private static void WriteBowl(string path)
    {
        GdalBase.ConfigureAll();
        const double West = Longitude - (Side * Pixel / 2);
        const double North = Latitude + (Side * Pixel / 2);
        using var file = Gdal.GetDriverByName("GTiff").Create(path, Side, Side, 1, DataType.GDT_Float32, null);
        file.SetGeoTransform([West, Pixel, 0, North, 0, -Pixel]);
        using (var reference = new SpatialReference(""))
        {
            reference.ImportFromEPSG(4326);
            reference.ExportToWkt(out var wkt, null);
            file.SetProjection(wkt);
        }

        using var band = file.GetRasterBand(1);
        band.SetNoDataValue(-9999);
        var cells = new float[Side * Side];
        for (var i = 0; i < cells.Length; i++)
        {
            var east = ((i % Side) + 0.5 - (Side / 2)) * Pixel * MetersPerDegree * Math.Cos(Latitude * Math.PI / 180d);
            var south = ((i / Side) + 0.5 - (Side / 2)) * Pixel * MetersPerDegree;
            var r = Math.Sqrt((east * east) + (south * south));
            cells[i] = (float)(500d + (0.1 * (r <= 500d ? r : 1_000d - r)));
        }

        band.WriteRaster(0, 0, Side, Side, cells, Side, Side, 0, 0);
        file.FlushCache();
    }
}
