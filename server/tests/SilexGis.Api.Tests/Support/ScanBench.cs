// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Activity;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Infrastructure.Activity;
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

    private readonly RunStopper stopper;

    private ScanBench(string filesRoot, SilexGisApiFactory factory, HttpClient owner, CannedScanWorker worker, RunStopper stopper)
    {
        this.stopper = stopper;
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

    /// <summary>The files of one extension in the store, the hand-off directory left out.</summary>
    public string[] StoredFiles(string extension) =>
        [.. Directory.GetFiles(filesRoot, "*" + extension, SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(HandoffRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))];

    /// <summary>The job directories there are now.</summary>
    public string[] JobDirectories => Directory.GetDirectories(Path.Combine(HandoffRoot, "jobs"));

    /// <param name="postgres">The test class's database.</param>
    /// <param name="prefix">What its directories and accounts are named for.</param>
    /// <param name="settings">Settings besides the bench's own, or instead of them.</param>
    /// <param name="services">Services to put in the place of the application's.</param>
    public static async Task<ScanBench> StartAsync(
        PostgresFixture postgres, string prefix, IReadOnlyDictionary<string, string?>? settings = null, Action<IServiceCollection>? services = null)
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

        var stopper = new RunStopper();
        var factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            configuration,
            registered =>
            {
                JobWorkers.RemoveFrom(registered);
                registered.ConfigureDbContext<SilexGisDbContext>(options => options.AddInterceptors(stopper));
                services?.Invoke(registered);
            });
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"{prefix}-own-{suffix}@t.local");
        var owner = await AuthHelper.BearerClientAsync(factory, $"{prefix}-own-{suffix}@t.local");

        var handoff = factory.Services.GetRequiredService<ScanWorkerHandoff>();
        handoff.PollInterval = TimeSpan.FromMilliseconds(50);
        handoff.WithdrawalWait = TimeSpan.FromSeconds(1);

        CannedScanWorker.Announce(
            handoffRoot,
            HdmappingOdometryStep.StepId, HdmappingExportStep.StepId, PointCloudCheckStep.StepId, PointCloudRasterStep.StepId,
            PointCloudEstimateStep.StepId, PointCloudDownsampleStep.StepId, Py3dtilesTileStep.StepId, MeshSurfaceStep.StepId,
            PointCloudOutlineStep.StepId);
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

        var bench = new ScanBench(filesRoot, factory, owner, new CannedScanWorker(handoffRoot) { Answer = Answer }, stopper);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        bench.caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();

        // The database is the test class's and the directories are this bench's: a run a test before
        // this one left unfinished has nobody to come back for it, and a scan would wait for it. The same
        // for comparisons: a test counts those that wait, and the sweep takes up every forgotten one. The
        // tests of a class run in another order each time, so what is left here is different each time.
        await db.ScanStepRuns.Where(r => r.Status == ScanStepRunStatus.Running)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, ScanStepRunStatus.Lost));
        await db.ProcessingJobs
            .Where(j => (j.Kind == ProcessingJobKinds.PointCloudPipeline
                    || j.Kind == ProcessingJobKinds.ScanComparison
                    || j.Kind == ProcessingJobKinds.ReleaseScanComparison)
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))
            .ExecuteUpdateAsync(u => u.SetProperty(j => j.Status, ProcessingJobStatus.Failed));
        await db.ScanComparisons
            .Where(c => c.Status == ScanComparisonStatus.Pending || c.Status == ScanComparisonStatus.Running)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.Status, ScanComparisonStatus.Failed));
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

    /// <summary>Makes a cave only its owner sees until it is granted to somebody.</summary>
    public async Task<Guid> CreatePrivateCaveAsync(bool locationProtected = false)
    {
        var response = await Owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Bench Cave {Guid.NewGuid():N}"[..28],
            caveTypeId,
            visibility = "private",
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>Lets one account do these things with a feature, and nobody else anything; null takes everything back.</summary>
    public async Task GrantAsync(Guid featureId, Guid userId, string? actions)
    {
        var grant = await Owner.PutAsJsonAsync($"/api/v1/objects/feature/{featureId}/access", new
        {
            entries = actions is null
                ? Array.Empty<object>()
                : [new { subjectKind = "user", subjectId = userId, effect = "allow", actions, scopeKind = "object" }],
        });
        grant.StatusCode.ShouldBe(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
    }

    /// <summary>Sends a cloud to a cave and runs it: a scan with tiles, placed nowhere yet.</summary>
    /// <param name="caveId">The cave.</param>
    /// <param name="by">Who sends it; the owner when left out.</param>
    public async Task<(Guid UploadId, Guid ScanId)> TiledScanAsync(Guid caveId, HttpClient? by = null)
    {
        var uploadId = await SendAsync(by ?? Owner, "pointcloud", caveId, [("scan.laz", SyntheticLas.Las(points: 3, compressed: true))], display: null);
        await RunAsync(uploadId);
        return (uploadId, await ScanOfAsync(uploadId));
    }

    public Task<Guid> ScanOfAsync(Guid uploadId) =>
        ReadAsync(db => db.SurveyModels.Where(m => m.SurveyUploadId == uploadId).Select(m => m.Id).SingleAsync());

    /// <summary>Places a scan by hand. A tilt, which no hand gives one, is written on the row.</summary>
    public async Task PlaceAsync(Guid scanId, ScanPlacement at)
    {
        var placed = await Owner.PutAsJsonAsync($"/api/v1/survey-models/{scanId}/scan-placement", new
        {
            longitude = at.Longitude,
            latitude = at.Latitude,
            heightM = at.HeightM,
            headingDeg = at.HeadingDeg,
        });
        placed.StatusCode.ShouldBe(HttpStatusCode.OK, await placed.Content.ReadAsStringAsync());
        await ReadAsync(db => db.SurveyModels.Where(m => m.Id == scanId).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.PlacementPitchDeg, at.PitchDeg)
            .SetProperty(m => m.PlacementRollDeg, at.RollDeg)));
    }

    /// <summary>
    /// A line plot of a cave, written straight into the tables: stations standing where a scan placed
    /// like this has these points of its cloud, and legs between them.
    /// </summary>
    public Task<Guid> LinePlotAsync(
        Guid caveId,
        ScanPlacement placement,
        IReadOnlyList<(string Name, double X, double Y, double Z, SurveyStationFlags Flags)> stations,
        IReadOnlyList<(string From, string To, SurveyShotFlags Flags)> legs,
        string name = "the survey",
        bool current = true,
        bool relative = false,
        SurveyModelStatus status = SurveyModelStatus.Ready) => ReadAsync(async db =>
    {
        // The worker's shift of the cloud onto its tiles, as the tiling step above says it.
        const double shift = 0.5;
        var linePlot = new SurveyModel
        {
            CaveFeatureId = caveId,
            Name = name,
            // Any stored file will do: nothing here opens it.
            FileId = await db.StoredFiles.Select(f => f.Id).FirstAsync(),
            Format = SurveyModelFormat.Survex3d,
            Status = status,
            IsCurrent = current,
            AltitudesRelative = relative,
        };
        db.SurveyModels.Add(linePlot);
        await db.SaveChangesAsync();

        // One save each: the rows are answered in the order the file held them, which is their number.
        var at = new Dictionary<string, Coordinate>(StringComparer.Ordinal);
        foreach (var (station, x, y, z, flags) in stations)
        {
            var (longitude, latitude, height) = placement.PositionOf(x - shift, y - shift, z - shift);
            at[station] = new CoordinateZ(longitude, latitude, height);
            db.SurveyStations.Add(new SurveyStation
            {
                SurveyModelId = linePlot.Id,
                Name = station,
                Position = new Point(at[station]) { SRID = 4326 },
                Flags = flags,
            });
            await db.SaveChangesAsync();
        }

        foreach (var (from, to, flags) in legs)
        {
            db.SurveyShots.Add(new SurveyShot
            {
                SurveyModelId = linePlot.Id,
                FromStationName = from,
                ToStationName = to,
                Geom = new LineString([at[from], at[to]]) { SRID = 4326 },
                LengthM = 1,
                Flags = flags,
            });
            await db.SaveChangesAsync();
        }

        return linePlot.Id;
    });

    /// <summary>Puts another stored file, whichever, under a model's row.</summary>
    public Task<int> ReplaceFileAsync(Guid modelId) => ReadAsync(async db =>
    {
        var before = await db.SurveyModels.Where(m => m.Id == modelId).Select(m => m.FileId).SingleAsync();
        var other = await db.StoredFiles.Where(f => f.Id != before).Select(f => f.Id).FirstAsync();
        return await db.SurveyModels.Where(m => m.Id == modelId).ExecuteUpdateAsync(s => s.SetProperty(m => m.FileId, other));
    });

    /// <summary>Sends a cloud of three points to a new cave, and queues its run.</summary>
    public async Task<Guid> SendCloudAsync(object? display = null) =>
        await SendAsync("pointcloud", await CreateCaveAsync(), [("scan.laz", SyntheticLas.Las(points: 3, compressed: true))], display);

    /// <summary>Sends the invented recording to a new cave, and queues its run.</summary>
    /// <param name="elsewhere">The steps to be done on another computer.</param>
    public async Task<Guid> SendRecordingAsync(params string[] elsewhere) =>
        await SendAsync("mandeye", await CreateCaveAsync(), Recording(), display: null, elsewhere);

    public Task<Guid> SendAsync(
        string source, Guid caveId, IReadOnlyList<(string Name, byte[] Bytes)> files, object? display, params string[] elsewhere) =>
        SendAsync(Owner, source, caveId, files, display, elsewhere);

    private static async Task<Guid> SendAsync(
        HttpClient by, string source, Guid caveId, IReadOnlyList<(string Name, byte[] Bytes)> files, object? display, params string[] elsewhere)
    {
        var response = await by.PostAsJsonAsync("/api/v1/survey-uploads", new
        {
            source,
            cave = new { id = caveId },
            client = new { name = "silexgis tests", version = "1" },
            surveyTitle = "Bench scan",
            files = files.Select(f => new { name = f.Name, size = f.Bytes.LongLength, role = "archive" }).ToArray(),
            display,
            externalSteps = elsewhere.Length == 0 ? null : elsewhere,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        foreach (var (name, bytes) in files)
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            var put = await by.PutAsync($"/api/v1/survey-uploads/{id}/files/{Uri.EscapeDataString(name)}", content);
            put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        }

        var complete = await by.PostAsync($"/api/v1/survey-uploads/{id}/complete", null);
        complete.StatusCode.ShouldBe(HttpStatusCode.Accepted, await complete.Content.ReadAsStringAsync());
        return id;
    }

    public async Task RerunAsync(Guid uploadId, object request)
    {
        var response = await Owner.PostAsJsonAsync($"/api/v1/survey-uploads/{uploadId}/rerun", request);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Asks the upload's run to stop, as the bench's own account unless another is given, and answers the upload.</summary>
    public async Task<JsonElement> StopAsync(Guid uploadId, HttpClient? by = null)
    {
        var response = await (by ?? Owner).PostAsync($"/api/v1/survey-uploads/{uploadId}/stop", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Sends the session of an odometry done on another computer, which queues the run that waited for it.</summary>
    public async Task SendSessionAsync(Guid uploadId)
    {
        var content = new ByteArrayContent(Zip("session.mjs", "scan_lio_0.laz"));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var sent = await Owner.PutAsync($"/api/v1/survey-uploads/{uploadId}/external/session.zip", content);
        sent.StatusCode.ShouldBe(HttpStatusCode.Accepted, await sent.Content.ReadAsStringAsync());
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

    /// <summary>Starts the queued run of an upload and does not wait for it.</summary>
    public async Task<StartedRun> StartRunAsync(Guid uploadId)
    {
        var jobId = await QueuedJobAsync(uploadId);
        var stopping = new CancellationTokenSource();
        return new StartedRun(jobId, Task.Run(() => QueuedJob.RunAsync(Factory.Services, jobId, stopping.Token)), stopping);
    }

    /// <summary>
    /// Runs an upload's job and restarts the application at a statement of its own. Answers the
    /// statement it was stopped at, or null when the run ended without coming to one.
    /// </summary>
    /// <param name="uploadId">The scan.</param>
    /// <param name="at">Whether to stop at a statement, by its text and its number in the run, from 1.</param>
    public async Task<string?> RunUntilAsync(Guid uploadId, Func<string, int, bool> at)
    {
        var jobId = await QueuedJobAsync(uploadId);
        var watched = new RunStopper.Watched(new CancellationTokenSource(), at);
        var run = Task.Run(() =>
        {
            stopper.Watch(watched);
            return QueuedJob.RunAsync(Factory.Services, jobId, watched.Stopping.Token);
        });
        if (await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(60))) != run)
        {
            throw new TimeoutException("The run neither ended nor stopped.");
        }

        if (watched.StoppedAt is null)
        {
            await run;
            return null;
        }

        await RestartAsync(new StartedRun(jobId, run, watched.Stopping));
        return watched.StoppedAt;
    }

    /// <summary>
    /// Runs an upload's job to its end, telling of each statement of its own as it is about to be
    /// sent, so that something else can happen at that very moment.
    /// </summary>
    public async Task RunWatchedAsync(Guid uploadId, Action<string, int> before) =>
        (await RunUntilAsync(uploadId, (statement, number) =>
        {
            before(statement, number);
            return false;
        })).ShouldBeNull();

    /// <summary>
    /// The application restarts: the run is cut short the way a stopping host cuts it, and the queue
    /// has its job back, as after the lease ran out. The same job is run by the next call of
    /// <see cref="RunAsync"/>, in a scope that knows nothing of the one before.
    /// </summary>
    public async Task RestartAsync(StartedRun run)
    {
        await run.Stopping.CancelAsync();
        try
        {
            await run.Run.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (OperationCanceledException)
        {
        }

        await ReturnToQueueAsync(run.JobId);
    }

    /// <summary>What the queue's sweep does with a job whose lease ran out.</summary>
    public async Task ReturnToQueueAsync(long jobId) =>
        await ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == jobId).ExecuteUpdateAsync(s => s
            .SetProperty(j => j.Status, ProcessingJobStatus.Queued)
            .SetProperty(j => j.StartedAt, (DateTimeOffset?)null)
            .SetProperty(j => j.CompletedAt, (DateTimeOffset?)null)
            .SetProperty(j => j.LeaseExpiresAt, (DateTimeOffset?)null)));

    /// <summary>Starts a worker of the queue as the application starts it, until it is disposed.</summary>
    /// <param name="before">Told of each statement of the worker's own as it is about to be sent.</param>
    public async Task<IAsyncDisposable> StartWorkerAsync<T>(Action<string>? before = null)
        where T : BackgroundService
    {
        if (before is not null)
        {
            // Seen by what this method starts from here on, and by nothing its caller does.
            stopper.Watch(new RunStopper.Watched(new CancellationTokenSource(), (statement, _) =>
            {
                before(statement);
                return false;
            }));
        }

        var worker = ActivatorUtilities.CreateInstance<T>(Factory.Services);
        await worker.StartAsync(CancellationToken.None);
        return new RunningWorker(worker);
    }

    private sealed class RunningWorker(BackgroundService worker) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await worker.StopAsync(CancellationToken.None);
            worker.Dispose();
        }
    }

    /// <summary>Waits until something holds, and fails saying what did not.</summary>
    public static async Task UntilAsync(Func<Task<bool>> holds, string otherwise, TimeSpan? atMost = null)
    {
        for (var waited = System.Diagnostics.Stopwatch.StartNew(); !await holds();)
        {
            waited.Elapsed.ShouldBeLessThan(atMost ?? TimeSpan.FromSeconds(60), otherwise);
            await Task.Delay(100);
        }
    }

    /// <summary>A run under way in the background.</summary>
    public sealed record StartedRun(long JobId, Task Run, CancellationTokenSource Stopping);

    /// <summary>
    /// What the activity log holds about a job, for a bench that keeps background jobs in it. A job is
    /// logged just after its row says how it ended, so a test waits for the line it expects and asks
    /// for none only when the worker has gone on to something else.
    /// </summary>
    public async Task<List<ActivityEvent>> ActsOfAsync(long jobId)
    {
        await Factory.Services.GetRequiredService<ActivityQueue>().FlushAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        var key = jobId.ToString(CultureInfo.InvariantCulture);
        return await ReadAsync(db => db.ActivityEvents.AsNoTracking().Where(e => e.Kind == ActivityKind.Job && e.TargetKey == key).ToListAsync());
    }

    /// <summary>Waits for a job's line in the activity log, and answers the one there is.</summary>
    public async Task<ActivityEvent> ActOfAsync(long jobId)
    {
        await UntilAsync(async () => (await ActsOfAsync(jobId)).Count > 0, "the job is not in the activity log");
        return (await ActsOfAsync(jobId)).ShouldHaveSingleItem();
    }

    /// <summary>The steps' rows of an upload, in the order they were made.</summary>
    public Task<List<ScanStepRun>> StepRunsAsync(Guid uploadId) =>
        ReadAsync(db => db.ScanStepRuns.Where(r => r.SurveyUploadId == uploadId).OrderBy(r => r.IssuedAt).ThenBy(r => r.Id).ToListAsync());

    public Task<List<ScanArtifact>> ArtefactsAsync(Guid uploadId) =>
        ReadAsync(db => db.ScanArtifacts.Where(a => a.SurveyUploadId == uploadId).OrderBy(a => a.CreatedAt).ToListAsync());

    public async Task<PointCloudFacts> FactsAsync(Guid uploadId) =>
        PointCloudFacts.FromJson(await ReadAsync(db => db.SurveyModels
            .Where(m => m.SurveyUploadId == uploadId && m.PointCloud != null).Select(m => m.PointCloud).SingleAsync()))!;

    public async Task<ScanRecipe> RecipeAsync(Guid uploadId) =>
        ScanRecipes.FromOptionsJson(await ReadAsync(db => db.SurveyUploads.Where(u => u.Id == uploadId).Select(u => u.Options).SingleAsync()))!;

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
            case PointCloudOutlineStep.StepId:
                // One cell of rock, at the cloud's own zero.
                AnswerOutline(directory, Outline([(0, 0, 0)], 0.1));
                break;
            default:
                CannedScanWorker.Finish(directory, "refused", [], reason: "not a step this worker runs");
                break;
        }

        return Task.CompletedTask;
    }

    /// <summary>Has the worker answer the outline step with these bytes.</summary>
    public static void AnswerOutline(string directory, byte[] outline) =>
        CannedScanWorker.Finish(
            directory, "ok", [CannedScanWorker.Output(directory, "cloudOutline", "outline.sxo", outline)],
            new { pointsIn = 30, cells = (outline.Length - ScanOutline.HeaderBytes) / ScanOutline.CellBytes, cellCmAsked = 10.0, cellCm = 10.0 },
            tool: "numpy");

    /// <summary>An outline's file, as the outline step writes one, about the cloud's own zero.</summary>
    /// <param name="rock">The cells' points, in the cloud's own metres.</param>
    /// <param name="cellM">The size of a cell.</param>
    public static byte[] Outline(IReadOnlyList<(double X, double Y, double Z)> rock, double cellM)
    {
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        writer.Write("SXOUTL01"u8);
        writer.Write(0.0);
        writer.Write(0.0);
        writer.Write(0.0);
        writer.Write(cellM);
        writer.Write((uint)rock.Count);
        foreach (var (x, y, z) in rock)
        {
            writer.Write((int)Math.Round(x * 1000));
            writer.Write((int)Math.Round(y * 1000));
            writer.Write((int)Math.Round(z * 1000));
        }

        writer.Flush();
        return file.ToArray();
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
