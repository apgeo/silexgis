// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Serilog.Core;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The survey a build made beside the scan its repository names, from the end of the release to the
/// figures: measured by itself against a prepared scan, never having one prepared, refused with its
/// reason, and out of date when the scan is another or elsewhere.
/// </summary>
/// <remarks>
/// The rock is an invented floor, sixty metres by ten, with a wall across it at thirty metres; the
/// survey is four invented stations over it, written as a build writes its model: in metres of a
/// projected grid. Nothing is a real cave.
/// </remarks>
public sealed class PipelineReleaseScanTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const int Utm35 = 32635;

    /// <summary>The worker's shift of the cloud onto its tiles, as the bench's tiling step says it.</summary>
    private const double Shift = 0.5;

    private static readonly ScanPlacement Truth = new(25.4472, 45.5312, 952, 40, ScanPlacementSource.Manual);

    /// <summary>On the floor, a metre over it, on it beyond the wall, and forty metres past the end of the scan.</summary>
    private static readonly (string Name, double X, double Y, double Z)[] Stations =
        [("quiet.1", 5, 5, 0), ("quiet.2", 20, 5, 1), ("quiet.3", 40, 5, 0), ("quiet.4", 100, 5, 0)];

    private static readonly byte[] Rock = ScanBench.Outline([.. Floor(), .. Wall()], 0.2);

    private readonly LogCapture log = new();
    private ScanBench bench = null!;

    public async ValueTask InitializeAsync()
    {
        bench = await ScanBench.StartAsync(
            postgres,
            "relscan",
            new Dictionary<string, string?>
            {
                ["Pipeline:Enabled"] = "true",
                ["Pipeline:AllowLocalRepositories"] = "true",
                ["Pipeline:StoreMinFreeBytes"] = "1048576",
            },
            services =>
            {
                foreach (var scheduler in services.Where(s => s.ImplementationType == typeof(PipelineScheduler)).ToList())
                {
                    services.Remove(scheduler);
                }

                services.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(new FakeSurveyCompiler()));
                services.AddSingleton<ILogEventSink>(log);
            });
        bench.Worker.Answer = (directory, request) =>
        {
            if (request.GetProperty("step").GetString() != PointCloudOutlineStep.StepId)
            {
                return ScanBench.Answer(directory, request);
            }

            ScanBench.AnswerOutline(directory, Rock);
            return Task.CompletedTask;
        };
    }

    public async ValueTask DisposeAsync() => await bench.DisposeAsync();

    [Fact]
    public async Task A_person_has_the_scan_prepared_once_and_the_next_release_is_measured_by_itself()
    {
        // Named as no other test names them: what is looked through at the end is the whole class's, and
        // the history of a scan somebody placed on stations rightly holds those stations' names.
        var word = $"quiet{Guid.NewGuid():N}"[..13];
        var stations = Stations.Select(s => s with { Name = s.Name.Replace("quiet", word, StringComparison.Ordinal) }).ToList();
        var worst = stations[1].Name;
        var (caveId, uploadId, scanId, linkId) = await ReadyAsync();
        var release = await ReleaseAsync(linkId, caveId, Model(stations));

        // By itself: the scan is not prepared, which is said, and the worker is not asked for anything.
        await FollowUpAsync(release);
        (await QueuedKindsAsync()).ShouldBe([ProcessingJobKinds.ReleaseScanComparison]);
        await RunComparisonsAsync();
        var line = await LineAsync(release);
        line.GetProperty("status").GetString().ShouldBe("refused");
        line.GetProperty("errorCode").GetString().ShouldBe("scan_comparison.outline_missing");
        line.GetProperty("mayCompare").GetBoolean().ShouldBeTrue();
        line.GetProperty("figures").ValueKind.ShouldBe(JsonValueKind.Null);
        (await bench.ShownAsync(uploadId)).GetProperty("status").GetString().ShouldBe("succeeded", "no run was queued");
        bench.Worker.Steps.ShouldNotContain(PointCloudOutlineStep.StepId);

        var asked = await AskAsync(release, scanId);
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString().ShouldBe("pending");
        await bench.RunAsync(uploadId);
        await RunComparisonsAsync();

        ShouldBeTheFigures(line = await LineAsync(release), worst);
        line.GetProperty("age").GetString().ShouldBe("current");
        line.GetProperty("warned").GetBoolean().ShouldBeFalse("three stations are too few for a share of them");
        line.GetProperty("scan").GetProperty("scanModelId").GetGuid().ShouldBe(scanId);

        // The next release needs nobody and no worker.
        var steps = bench.Worker.Steps.Count;
        var next = await ReleaseAsync(linkId, caveId, Model([.. stations.Select(s => s.Name == worst ? s with { Z = 0 } : s)]));
        await FollowUpAsync(next);
        await RunComparisonsAsync();
        (await LineAsync(next)).GetProperty("figures").GetProperty("worstM").GetDouble().ShouldBe(0, 0.15);
        bench.Worker.Steps.Count.ShouldBe(steps);
        ShouldBeTheFigures(await LineAsync(release), worst);

        // Followed up again, as after a build that found the same release: nothing is measured twice.
        await FollowUpAsync(next);
        (await QueuedComparisonsAsync()).ShouldBeEmpty();
        (await bench.ReadAsync(db => db.ScanComparisons.CountAsync(c => c.PipelineReleaseId == next.Id))).ShouldBe(1);

        // The scan's own page is of the cave's surveys, and this one nobody has published.
        (await bench.Owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-models/{scanId}/comparisons")).GetArrayLength().ShouldBe(0);

        // What was found is told on the page alone.
        log.Lines.ShouldContain(l => l.Contains("is measured against 1 scans", StringComparison.Ordinal));
        List<string> told =
        [
            .. log.Events.Select(e => $"log {e.Level}: {e.RenderMessage()} {e.Exception} {string.Join(' ', e.Properties.Values)}"),
            .. await bench.ReadAsync(db => db.Notifications.Select(n => $"notification {n.TemplateKey}: {n.Placeholders}").ToListAsync()),
            .. await bench.ReadAsync(db => db.PipelineEvents.Select(e => $"event {e.Type}: {e.Facts}").ToListAsync()),
            .. await bench.ReadAsync(db => db.AuditEntries.Select(a => $"history {a.EntityType} {a.Action}: {a.Changes}").ToListAsync()),
            .. await bench.ReadAsync(db => db.ProcessingJobs.Select(j => $"job {j.Kind}: {j.Payload}").ToListAsync()),
        ];
        told.Where(t => t.Contains(word, StringComparison.Ordinal)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_loch_model_is_measured_as_a_survex_one_is()
    {
        var (caveId, uploadId, scanId, linkId) = await ReadyAsync();
        var release = await ReleaseAsync(linkId, caveId, Model(Stations, loch: true), path: "cave.lox");
        (await AskAsync(release, scanId)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await bench.RunAsync(uploadId);
        await RunComparisonsAsync();
        ShouldBeTheFigures(await LineAsync(release));
    }

    [Fact]
    public async Task What_keeps_a_survey_from_being_measured_is_said_and_the_release_stands()
    {
        var (caveId, uploadId, scanId, linkId) = await ReadyAsync();

        // Of a scan nobody has prepared that is all there is to say, and the survey is not opened for it.
        var unread = await ReleaseAsync(linkId, caveId, Model([.. Stations.Select(s => s with { Y = s.Y + 2 })]));
        await LoseFilesAsync(unread);
        await FollowUpAsync(unread);
        await RunComparisonsAsync();
        var before = await LineAsync(unread);
        before.GetProperty("errorCode").GetString().ShouldBe("scan_comparison.outline_missing");
        before.GetProperty("age").GetString().ShouldBe("current");

        var good = await ReleaseAsync(linkId, caveId, Model(Stations));
        (await AskAsync(good, scanId)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await bench.RunAsync(uploadId);
        await RunComparisonsAsync();
        (await LineAsync(unread)).GetProperty("age").GetString().ShouldBe("scanReplaced", "the scan is prepared now");

        // Fixed to no known place, not a survey at all, a drawing, thrown away, and elsewhere.
        var nowhere = await ReleaseAsync(linkId, caveId, Model([.. Stations.Select(s => s with { Y = s.Y + 3 })]), epsg: null);
        var broken = await ReleaseAsync(linkId, caveId, "not a model"u8.ToArray());
        var none = await ReleaseAsync(linkId, caveId, "a drawing"u8.ToArray(), path: "plan.pdf");
        var gone = await ReleaseAsync(linkId, caveId, Model([.. Stations.Select(s => s with { Y = s.Y + 1 })]));
        await LoseFilesAsync(gone);
        var far = await ReleaseAsync(linkId, caveId, Model([.. Stations.Select(s => s with { X = s.X + 5000 })]));
        foreach (var (release, code) in new[]
        {
            (nowhere, "scan_comparison.survey_not_placed"),
            (broken, "scan_comparison.survey_unreadable"),
            (none, "scan_comparison.no_survey"),
            (gone, "scan_comparison.survey_gone"),
            (far, "scan_comparison.far_apart"),
        })
        {
            await FollowUpAsync(release);
            await RunComparisonsAsync();
            var line = await LineAsync(release);
            line.GetProperty("status").GetString().ShouldBe("refused");
            line.GetProperty("errorCode").GetString().ShouldBe(code);
            line.GetProperty("figures").ValueKind.ShouldBe(JsonValueKind.Null);
            line.GetProperty("warned").GetBoolean().ShouldBeFalse();
            line.GetProperty("age").GetString().ShouldBe("current");
        }

        // Of a scan placed elsewhere the last may no longer hold; what is wrong with a survey itself does.
        await bench.PlaceAsync(scanId, Truth with { HeadingDeg = 41 });
        (await LineAsync(far)).GetProperty("age").GetString().ShouldBe("scanMoved");
        (await LineAsync(nowhere)).GetProperty("age").GetString().ShouldBe("current");
    }

    /// <summary>
    /// Nobody waits for what a release is measured at by itself; whoever asks for it does, and a newer
    /// release takes the place of those that still wait.
    /// </summary>
    [Fact]
    public async Task What_waits_unasked_goes_forward_when_somebody_asks_and_goes_away_for_a_newer_release()
    {
        var (caveId, uploadId, scanId, linkId) = await ReadyAsync();
        var first = await ReleaseAsync(linkId, caveId, Model(Stations));
        (await AskAsync(first, scanId)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await bench.RunAsync(uploadId);
        await RunComparisonsAsync();

        var releases = new List<PipelineRelease>();
        for (var i = 1; i <= 2; i++)
        {
            releases.Add(await ReleaseAsync(linkId, caveId, Model([.. Stations.Select(s => s with { Y = s.Y + (i / 10.0) })])));
            await FollowUpAsync(releases[^1]);
            if (i == 1)
            {
                // Asked for while it waits: the one job there is, among everybody's now.
                (await QueuedKindsAsync()).ShouldBe([ProcessingJobKinds.ReleaseScanComparison]);
                (await AskAsync(releases[0], scanId)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
                (await QueuedKindsAsync()).ShouldBe([ProcessingJobKinds.ScanComparison]);
            }
        }

        // The first was asked for and stays; the second was not, and the third takes its place.
        (await QueuedKindsAsync()).ShouldBe([ProcessingJobKinds.ScanComparison, ProcessingJobKinds.ReleaseScanComparison]);
        var newest = await ReleaseAsync(linkId, caveId, Model([.. Stations.Select(s => s with { Y = s.Y + 0.3 })]));
        await FollowUpAsync(newest);
        (await QueuedKindsAsync()).ShouldBe([ProcessingJobKinds.ScanComparison, ProcessingJobKinds.ReleaseScanComparison]);
        await RunComparisonsAsync();
        (await LineAsync(releases[0])).GetProperty("status").GetString().ShouldBe("done");
        (await LineAsync(releases[1])).GetProperty("status").ValueKind.ShouldBe(JsonValueKind.Null, "never measured, and the page offers to");
        (await LineAsync(newest)).GetProperty("status").GetString().ShouldBe("done");
        (await LineAsync(first)).GetProperty("status").GetString().ShouldBe("done");
    }

    [Fact]
    public async Task A_scan_without_a_place_is_refused_when_asked_and_named_as_such_when_not()
    {
        var (caveId, uploadId, scanId, linkId) = await ReadyAsync(placed: false);
        var release = await ReleaseAsync(linkId, caveId, Model(Stations));
        var asked = await AskAsync(release, scanId);
        asked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(asked)).ShouldBe("scan_comparison.not_placed");
        (await bench.ShownAsync(uploadId)).GetProperty("status").GetString().ShouldBe("succeeded", "no run was queued");

        await FollowUpAsync(release);
        await RunComparisonsAsync();
        (await LineAsync(release)).GetProperty("errorCode").GetString().ShouldBe("scan_comparison.not_placed");
        (await LineAsync(release)).GetProperty("age").GetString().ShouldBe("current");
        await bench.PlaceAsync(scanId, Truth);
        (await LineAsync(release)).GetProperty("age").GetString().ShouldBe("scanMoved", "it has a place now");

        // Only what the release has, of what the repository names, and a target that is said.
        (await AskAsync(release, scanId, target: "second")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await AskAsync(release, scanId, target: "")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await AskAsync(release, Guid.CreateVersion7())).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Figures_of_a_scan_that_moved_or_was_made_anew_say_so()
    {
        var (caveId, uploadId, scanId, linkId) = await ReadyAsync();
        var release = await ReleaseAsync(linkId, caveId, Model(Stations));
        (await AskAsync(release, scanId)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await bench.RunAsync(uploadId);
        await RunComparisonsAsync();

        await bench.PlaceAsync(scanId, Truth with { HeadingDeg = 41 });
        (await LineAsync(release)).GetProperty("age").GetString().ShouldBe("scanMoved");
        await bench.PlaceAsync(scanId, Truth);
        (await LineAsync(release)).GetProperty("age").GetString().ShouldBe("current", "moved back, it is where it was");

        // A newer version of the scan: the figures there are stay, of the one before.
        var surveyId = await SurveyOfAsync(scanId);
        var newer = await bench.ReadAsync(async db =>
            await ScanRows.VersionAsync(db, await db.CaveSurveys.SingleAsync(s => s.Id == surveyId), await db.Users.Select(u => u.Id).FirstAsync()));
        var line = await LineAsync(release);
        line.GetProperty("age").GetString().ShouldBe("scanReplaced");
        line.GetProperty("scan").GetProperty("scanModelId").GetGuid().ShouldBe(newer);
        ShouldBeTheFigures(line);
        (await AskAsync(release, scanId)).StatusCode.ShouldBe(HttpStatusCode.NotFound, "it is no longer the scan's newest version");
    }

    /// <summary>They are near rock by construction, in a built survey as in the one the scan was placed on.</summary>
    [Fact]
    public async Task The_stations_the_scan_was_placed_on_are_set_apart_in_a_built_survey_too()
    {
        var (caveId, uploadId, scanId, linkId) = await ReadyAsync();
        await bench.LinePlotAsync(
            caveId, Truth, [.. Stations.Select(s => (s.Name, s.X, s.Y, s.Z, SurveyStationFlags.Underground))], [("quiet.1", "quiet.2", 0)]);
        var placed = await bench.Owner.PutAsJsonAsync($"/api/v1/survey-models/{scanId}/scan-placement/control-points", new
        {
            pairs = new[] { Stations[0], Stations[2], Stations[3] }
                .Select(p => new { scanX = p.X - Shift, scanY = p.Y - Shift, scanZ = p.Z - Shift, station = p.Name }),
        });
        placed.StatusCode.ShouldBe(HttpStatusCode.OK, await placed.Content.ReadAsStringAsync());

        var release = await ReleaseAsync(linkId, caveId, Model(Stations));
        (await AskAsync(release, scanId)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await bench.RunAsync(uploadId);
        await RunComparisonsAsync();
        var figures = (await LineAsync(release)).GetProperty("figures");
        figures.GetProperty("stations").GetInt32().ShouldBe(1);
        figures.GetProperty("fittedStations").GetInt32().ShouldBe(3);
        figures.GetProperty("placedOnStations").GetInt32().ShouldBe(3);
        figures.GetProperty("worstStation").GetString().ShouldBe("quiet.2");

        // One surveyed anew half a metre off is still the same station; one of an equal name five metres
        // off is not, and one under another name cannot be known.
        var next = await ReleaseAsync(linkId, caveId, Model(
            [Stations[0] with { X = 5.5 }, Stations[1], Stations[2] with { X = 45 }, Stations[3] with { Name = "quiet.four" }]));
        await FollowUpAsync(next);
        await RunComparisonsAsync();
        figures = (await LineAsync(next)).GetProperty("figures");
        figures.GetProperty("stations").GetInt32().ShouldBe(3);
        figures.GetProperty("fittedStations").GetInt32().ShouldBe(1);
        figures.GetProperty("placedOnStations").GetInt32().ShouldBe(3);
    }

    // ---- helpers ----

    private static IEnumerable<(double X, double Y, double Z)> Floor()
    {
        for (var x = 0.1; x < 60; x += 0.2)
        {
            for (var y = 0.1; y < 10; y += 0.2)
            {
                yield return (x, y, 0);
            }
        }
    }

    private static IEnumerable<(double X, double Y, double Z)> Wall()
    {
        for (var y = 0.1; y < 10; y += 0.2)
        {
            for (var z = 0.3; z < 4; z += 0.2)
            {
                yield return (30, y, z);
            }
        }
    }

    private static void ShouldBeTheFigures(JsonElement line, string worst = "quiet.2")
    {
        line.GetProperty("status").GetString().ShouldBe("done", line.ToString());
        var figures = line.GetProperty("figures");
        figures.GetProperty("stations").GetInt32().ShouldBe(4);
        figures.GetProperty("covered").GetInt32().ShouldBe(3);
        figures.GetProperty("nineOfTenM").ValueKind.ShouldBe(JsonValueKind.Null);
        figures.GetProperty("worstStation").GetString().ShouldBe(worst);
        figures.GetProperty("worstM").GetDouble().ShouldBe(1, 0.05);
        figures.GetProperty("legs").GetInt32().ShouldBe(3);
        figures.GetProperty("legsThrough").GetInt32().ShouldBe(1);
        figures.GetProperty("fittedStations").GetInt32().ShouldBe(0);
    }

    /// <summary>A cave with a scan, and a repository linked to it that names the scan for its one target.</summary>
    private async Task<(Guid CaveId, Guid UploadId, Guid ScanId, Guid LinkId)> ReadyAsync(bool placed = true)
    {
        var caveId = await bench.CreatePrivateCaveAsync(locationProtected: true);
        var (uploadId, scanId) = await bench.TiledScanAsync(caveId);
        if (placed)
        {
            await bench.PlaceAsync(scanId, Truth);
        }

        var repository = TestGitRepository.Create(Path.GetDirectoryName(bench.HandoffRoot)!);
        repository.Commit(("thconfig", PipelineRightsWorld.InventedConfig), ("cave.th", PipelineRightsWorld.InventedSurvey));
        var linked = await bench.Owner.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", PipelineRightsWorld.LinkBody(repository.Url));
        linked.StatusCode.ShouldBe(HttpStatusCode.Created, await linked.Content.ReadAsStringAsync());
        var linkId = (await linked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var surveyId = await SurveyOfAsync(scanId);
        await bench.ReadAsync(async db =>
        {
            db.PipelineProjectScans.Add(new PipelineProjectScan
            {
                PipelineProjectId = linkId, Name = "old", CaveSurveyId = surveyId, TargetId = "main", WarnOver = 0.5, FromFile = true,
            });
            return await db.SaveChangesAsync();
        });
        return (caveId, uploadId, scanId, linkId);
    }

    private Task<Guid> SurveyOfAsync(Guid scanId) =>
        bench.ReadAsync(db => db.SurveyModels.Where(m => m.Id == scanId).Select(m => m.CaveSurveyId!.Value).SingleAsync());

    /// <summary>A release of one file, as a build that made a model of target <c>main</c> records it.</summary>
    private Task<PipelineRelease> ReleaseAsync(Guid linkId, Guid caveId, byte[] content, string path = "cave.3d", int? epsg = Utm35) =>
        bench.ReadAsync(async db =>
        {
            var release = await PublishingTestData.ReleaseAsync(
                db, bench.Factory.Services.GetRequiredService<PipelineArtefactStore>(), linkId,
                [new MadeUpOutput("main", "model", "model", content, Path: path, Current: true)], [caveId]);
            var figures = JsonSerializer.Serialize(new { main = new { lengthM = 95.0, georeferenced = epsg is not null, epsg } }, JsonSerializerOptions.Web);
            await db.PipelineReleases.Where(r => r.Id == release.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Figures, figures));
            return release;
        });

    /// <summary>The survey as a build writes it: its stations in metres of a projected grid.</summary>
    private byte[] Model(IReadOnlyList<(string Name, double X, double Y, double Z)> stations, bool loch = false)
    {
        var at = stations.Select(s => OnGrid(Truth.PositionOf(s.X - Shift, s.Y - Shift, s.Z - Shift))).ToList();
        var points = stations.Select((s, i) => new InventedSurveyFile.Station(s.Name, at[i].X, at[i].Y, at[i].Z)).ToList();
        var legs = Enumerable.Range(1, at.Count - 1).Select(i => new InventedSurveyFile.Leg(at[i - 1], at[i])).ToList();
        return loch ? InventedSurveyFile.Lox(points, legs) : InventedSurveyFile.Survex3d(points, legs, []);
    }

    /// <summary>Where a place on the earth is on the grid: the projection the application has, turned round by drawing nearer.</summary>
    private (double X, double Y, double Z) OnGrid((double Longitude, double Latitude, double HeightM) place)
    {
        var projector = bench.Factory.Services.GetRequiredService<ICoordinateProjector>();
        var (east, north) = (500_000.0, place.Latitude * 111_132);
        for (var turn = 0; turn < 12; turn++)
        {
            var there = projector.ToWgs84(Utm35, east, north)!.Value;
            east += (place.Longitude - there.Longitude) * 111_320 * Math.Cos(place.Latitude * Math.PI / 180);
            north += (place.Latitude - there.Latitude) * 111_132;
        }

        return (east, north, place.HeightM);
    }

    private async Task<JsonElement> LineAsync(PipelineRelease release) =>
        (await bench.Owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{release.PipelineProjectId}/releases/{release.Number}/scans"))
        .EnumerateArray().ShouldHaveSingleItem();

    private Task<HttpResponseMessage> AskAsync(PipelineRelease release, Guid scanId, string target = "main") => bench.Owner.PostAsync(
        $"/api/v1/pipeline-projects/{release.PipelineProjectId}/releases/{release.Number}/scans/{scanId}/comparison?target={target}", null);

    /// <summary>What the end of the build that made the release queues, run as the queue runs it.</summary>
    private async Task FollowUpAsync(PipelineRelease release)
    {
        var jobId = await bench.ReadAsync(async db =>
        {
            var job = new ProcessingJob
            {
                Kind = ProcessingJobKinds.PipelineReleaseFollowUp,
                Payload = JsonSerializer.Serialize(new { releaseId = release.Id }, JsonSerializerOptions.Web),
            };
            db.ProcessingJobs.Add(job);
            await db.SaveChangesAsync();
            return job.Id;
        });
        await QueuedJob.RunAsync(bench.Factory.Services, jobId);
    }

    /// <summary>The files a release's row names are no longer in the store.</summary>
    private async Task LoseFilesAsync(PipelineRelease release)
    {
        var sha = await bench.ReadAsync(db => db.PipelineReleaseOutputs.Where(o => o.PipelineReleaseId == release.Id).Select(o => o.Sha256).SingleAsync());
        System.IO.File.Delete(bench.Factory.Services.GetRequiredService<PipelineArtefactStore>().BlobPath(sha));
    }

    private Task<List<ProcessingJob>> QueuedAsync() => bench.ReadAsync(db => db.ProcessingJobs.AsNoTracking()
        .Where(j => (j.Kind == ProcessingJobKinds.ScanComparison || j.Kind == ProcessingJobKinds.ReleaseScanComparison)
            && j.Status == ProcessingJobStatus.Queued)
        .OrderBy(j => j.Id).ToListAsync());

    private async Task<List<string>> QueuedKindsAsync() => [.. (await QueuedAsync()).Select(j => j.Kind)];

    private async Task<List<long>> QueuedComparisonsAsync() => [.. (await QueuedAsync()).Select(j => j.Id)];

    private async Task RunComparisonsAsync()
    {
        foreach (var id in await QueuedComparisonsAsync())
        {
            await QueuedJob.RunAsync(bench.Factory.Services, id);
        }
    }
}
