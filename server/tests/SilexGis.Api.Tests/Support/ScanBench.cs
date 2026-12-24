// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// An application with a canned scan worker beside it, for tests about how a scan's run is carried
/// through: it sends invented clouds and recordings, runs the jobs they queue, and answers every
/// step the way the real workers do, with bytes that are the same every time.
/// </summary>
/// <remarks>
/// Every cloud is a header with zero points, the recording is an invented one of two chunks, and
/// every product is bytes written here. Nothing comes from a scanner.
/// </remarks>
internal sealed class ScanBench : IAsyncDisposable
{
    private readonly string filesRoot;
    private long caveTypeId;

    private ScanBench(string filesRoot, SilexGisApiFactory factory, HttpClient owner, CannedScanWorker worker)
    {
        this.filesRoot = filesRoot;
        Factory = factory;
        Owner = owner;
        Worker = worker;
    }

    public SilexGisApiFactory Factory { get; }

    /// <summary>An editor who may write every cave the bench makes.</summary>
    public HttpClient Owner { get; }

    public CannedScanWorker Worker { get; }

    public string HandoffRoot => Path.Combine(filesRoot, "handoff");

    /// <summary>The job directories there are now.</summary>
    public string[] JobDirectories => Directory.GetDirectories(Path.Combine(HandoffRoot, "jobs"));

    public static async Task<ScanBench> StartAsync(PostgresFixture postgres, string prefix, IReadOnlyDictionary<string, string?>? settings = null)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-{prefix}-{Guid.NewGuid():N}");
        var handoffRoot = Path.Combine(filesRoot, "handoff");
        var configuration = new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            ["Scans:ProcessingEnabled"] = "true",
            ["Scans:HandoffRoot"] = handoffRoot,
            ["Scans:PickupSeconds"] = "5",
            ["Scans:JobTimeoutSeconds"] = "60",
        };
        foreach (var (name, value) in settings ?? new Dictionary<string, string?>())
        {
            configuration[name] = value;
        }

        var factory = new SilexGisApiFactory(postgres.ConnectionString, configuration, JobWorkers.RemoveFrom);
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"{prefix}-own-{suffix}@t.local");
        var owner = await AuthHelper.BearerClientAsync(factory, $"{prefix}-own-{suffix}@t.local");

        var handoff = factory.Services.GetRequiredService<ScanWorkerHandoff>();
        handoff.PollInterval = TimeSpan.FromMilliseconds(50);
        handoff.WithdrawalWait = TimeSpan.FromSeconds(1);

        CannedScanWorker.Announce(
            handoffRoot,
            HdmappingOdometryStep.StepId, HdmappingExportStep.StepId, PointCloudCheckStep.StepId, PointCloudRasterStep.StepId,
            PointCloudEstimateStep.StepId, PointCloudDownsampleStep.StepId, Py3dtilesTileStep.StepId, MeshSurfaceStep.StepId);
        Directory.CreateDirectory(Path.Combine(handoffRoot, "defaults"));
        await File.WriteAllTextAsync(Path.Combine(handoffRoot, "defaults", "hdmapping.odometry.json"), JsonSerializer.Serialize(new
        {
            step = "hdmapping.odometry",
            values = new
            {
                version_info = new { software_version = "0.0.0-test" },
                lidar_odometry_control = new { decimation = 0.01, use_robust = true },
            },
        }));

        var bench = new ScanBench(filesRoot, factory, owner, new CannedScanWorker(handoffRoot) { Answer = Answer });
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        bench.caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
        return bench;
    }

    public async ValueTask DisposeAsync()
    {
        await Worker.DisposeAsync();
        Factory.Dispose();
        try
        {
            Directory.Delete(filesRoot, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    // ---- what is sent ----

    public async Task<Guid> CreateCaveAsync()
    {
        var response = await Owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Bench Cave {Guid.NewGuid():N}"[..28],
            caveTypeId,
            visibility = "authenticated",
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>Sends a cloud of three points to a new cave, and queues its run.</summary>
    public async Task<Guid> SendCloudAsync(object? display = null) =>
        await SendAsync("pointcloud", await CreateCaveAsync(), [("scan.laz", SyntheticLas.Las(points: 3, compressed: true))], display);

    /// <summary>Sends the invented recording to a new cave, and queues its run.</summary>
    public async Task<Guid> SendRecordingAsync() => await SendAsync("mandeye", await CreateCaveAsync(), Recording(), display: null);

    public async Task<Guid> SendAsync(string source, Guid caveId, IReadOnlyList<(string Name, byte[] Bytes)> files, object? display)
    {
        var response = await Owner.PostAsJsonAsync("/api/v1/survey-uploads", new
        {
            source,
            cave = new { id = caveId },
            client = new { name = "silexgis tests", version = "1" },
            surveyTitle = "Bench scan",
            files = files.Select(f => new { name = f.Name, size = f.Bytes.LongLength, role = "archive" }).ToArray(),
            display,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        foreach (var (name, bytes) in files)
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            var put = await Owner.PutAsync($"/api/v1/survey-uploads/{id}/files/{Uri.EscapeDataString(name)}", content);
            put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        }

        var complete = await Owner.PostAsync($"/api/v1/survey-uploads/{id}/complete", null);
        complete.StatusCode.ShouldBe(HttpStatusCode.Accepted, await complete.Content.ReadAsStringAsync());
        return id;
    }

    public async Task RerunAsync(Guid uploadId, object request)
    {
        var response = await Owner.PostAsJsonAsync($"/api/v1/survey-uploads/{uploadId}/rerun", request);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Sets the scan down on the earth and asks for a surface of it, which queues a run.</summary>
    public async Task AskForSurfaceAsync(Guid uploadId)
    {
        var scanId = await ReadAsync(db => db.SurveyModels.Where(m => m.SurveyUploadId == uploadId).Select(m => m.Id).SingleAsync());
        var placed = await Owner.PutAsJsonAsync(
            $"/api/v1/survey-models/{scanId}/scan-placement", new { longitude = 25.5, latitude = 45.25, heightM = 320.0, headingDeg = 0.0 });
        placed.StatusCode.ShouldBe(HttpStatusCode.OK, await placed.Content.ReadAsStringAsync());
        var asked = await Owner.PostAsJsonAsync($"/api/v1/survey-uploads/{uploadId}/surface", new { });
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
    }

    public Task<JsonElement> ShownAsync(Guid uploadId) => Owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{uploadId}");

    // ---- what is run ----

    /// <summary>The queued run of an upload.</summary>
    public async Task<long> QueuedJobAsync(Guid uploadId)
    {
        var queued = await ReadAsync(db => db.ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.PointCloudPipeline && j.Status == ProcessingJobStatus.Queued)
            .ToListAsync());
        return queued.Single(j =>
            JsonSerializer.Deserialize<SurveyUploadPipelinePayload>(j.Payload, JsonSerializerOptions.Web)!.SurveyUploadId == uploadId).Id;
    }

    /// <summary>Runs the job an upload's completion, rerun or surface queued, exactly once.</summary>
    public async Task RunAsync(Guid uploadId) => await QueuedJob.RunAsync(Factory.Services, await QueuedJobAsync(uploadId));

    public async Task<T> ReadAsync<T>(Func<SilexGisDbContext, Task<T>> read)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        return await read(db);
    }

    // ---- what is answered ----

    /// <summary>An archive of small members, the same bytes every time it is made.</summary>
    public static readonly byte[] Tiles = Zip("tileset.json", "r.pnts", "r0.pnts", "r1.pnts");

    private static readonly byte[] Session = Zip("session.mjs");

    /// <summary>One triangle, as a binary STL.</summary>
    private static readonly byte[] Surface = Triangle();

    private const int ExportPoints = 7;

    /// <summary>Every step of both workers, done.</summary>
    public static Task Answer(string directory, JsonElement request)
    {
        switch (request.GetProperty("step").GetString())
        {
            case HdmappingOdometryStep.StepId:
                CannedScanWorker.Finish(
                    directory, "ok", [CannedScanWorker.Output(directory, "hdmSession", "session.zip", Session)],
                    new { odometry = new { scans = 2 } }, tool: "hdmapping", toolVersion: "0.0.0-test@abc");
                break;
            case HdmappingExportStep.StepId:
                CannedScanWorker.Finish(
                    directory, "ok",
                    [
                        CannedScanWorker.Output(directory, "pointCloudLaz", "export.laz", SyntheticLas.Las(ExportPoints, compressed: true)),
                        CannedScanWorker.Output(
                            directory, "trajectory", "trajectory.csv", Encoding.ASCII.GetBytes("1 0 0 0 0 0 0 0 1\n2 0 1 0 0 0 0 0 1\n")),
                    ],
                    new { export = new { pointsWritten = ExportPoints } }, tool: "hdmapping");
                break;
            case PointCloudCheckStep.StepId:
                CannedScanWorker.Finish(
                    directory, "ok", [CannedScanWorker.Output(directory, "report", "check.json", "{}"u8.ToArray())],
                    new { pointCount = ExportPoints, problems = Array.Empty<string>() });
                break;
            case PointCloudRasterStep.StepId:
                CannedScanWorker.Pictures(directory, request);
                break;
            case PointCloudEstimateStep.StepId:
            {
                var data = new
                {
                    pointCount = 30,
                    hasRgb = false,
                    hasIntensity = true,
                    full = new { points = 30, estimatedTileBytes = 510, estimatedSeconds = 17 },
                    voxels = new[] { new { voxelCm = 5.0, points = 5, estimatedTileBytes = 85, estimatedSeconds = 17 } },
                };
                CannedScanWorker.Finish(
                    directory, "ok", [CannedScanWorker.Output(directory, "estimate", "estimate.json", JsonSerializer.SerializeToUtf8Bytes(data))], data);
                break;
            }

            case PointCloudDownsampleStep.StepId:
                CannedScanWorker.Finish(
                    directory, "ok",
                    [CannedScanWorker.Output(directory, "pointCloudLazDisplay", "display.laz", SyntheticLas.Las(points: 5, compressed: true))],
                    new { method = "voxel", voxelCm = 5.0, pointsIn = 30, pointsOut = 5 });
                break;
            case Py3dtilesTileStep.StepId:
                CannedScanWorker.Finish(
                    directory, "ok", [CannedScanWorker.Output(directory, "pointCloudTiles", "tiles.zip", Tiles)],
                    new { pointCount = 30, originShift = new[] { 0.5, 0.5, 0.5 }, tileCount = 4, archiveBytes = Tiles.LongLength, intensity = true },
                    tool: "py3dtiles");
                break;
            case MeshSurfaceStep.StepId:
                CannedScanWorker.Finish(
                    directory, "ok", [CannedScanWorker.Output(directory, "meshStl", "surface.stl", Surface)],
                    new { triangles = 1, vertices = 3 }, tool: "open3d", toolVersion: "0.19.0");
                break;
            default:
                CannedScanWorker.Finish(directory, "refused", [], reason: "not a step this worker runs");
                break;
        }

        return Task.CompletedTask;
    }

    /// <summary>The invented two-chunk recording: 2 and 3 points, and two short IMU logs.</summary>
    public static List<(string Name, byte[] Bytes)> Recording()
    {
        const string header = "timestamp gyroX gyroY gyroZ accX accY accZ imuId timestampUnix\n";
        return
        [
            ("lidar0000.laz", SyntheticLas.Las(2, compressed: true)),
            ("imu0000.csv", Encoding.ASCII.GetBytes(header + "1000000000 0.1 0.2 0.3 0 0 1 0 0\n1500000000 0.1 0.2 0.3 0 0 1 0 0\n")),
            ("lidar0000.sn", Encoding.ASCII.GetBytes("0 TESTSENSOR0001\n")),
            ("lidar0001.laz", SyntheticLas.Las(3, compressed: true)),
            ("imu0001.csv", Encoding.ASCII.GetBytes(header + "2000000000 0.1 0.2 0.3 0 0 1 0 0\n3500000000 0.1 0.2 0.3 0 0 1 0 0\n")),
            ("lidar0001.sn", Encoding.ASCII.GetBytes("0 TESTSENSOR0001\n")),
        ];
    }

    private static byte[] Zip(params string[] members)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in members)
            {
                var entry = zip.CreateEntry(name);
                entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var written = entry.Open();
                written.Write("{}"u8);
            }
        }

        return stream.ToArray();
    }

    private static byte[] Triangle()
    {
        var bytes = new byte[84 + 50];
        bytes[80] = 1;
        float[] values = [0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 2, 0];
        for (var i = 0; i < values.Length; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(84 + (i * 4)), values[i]);
        }

        return bytes;
    }
}
