// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.TestData;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Import;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.TestData;

namespace SilexGis.Api.Tests;

/// <summary>
/// The geodata and the devices' traces of a test-data run, read back by the application's own
/// readers: every map file imports, the geological map becomes a cloud-optimised raster in its
/// place, the point cloud's header is read into a model, the phone's archive lists its trip, an
/// account's export is written — and removal takes all of it, and what the jobs made of it, back.
/// </summary>
public sealed class TestDataGeodataTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Base = "/api/v1/admin/test-data";

    private readonly SilexGisApiFactory factory;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private HttpClient admin = null!;

    public TestDataGeodataTests(PostgresFixture postgres)
    {
        factory = new SilexGisApiFactory(postgres.ConnectionString, configureServices: JobWorkers.RemoveFrom);
    }

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"tdg-admin-{suffix}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"tdg-admin-{suffix}@t.local");
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task A_run_writes_map_files_maps_uploads_and_phone_traces_the_application_reads_and_removal_takes_them_back()
    {
        var profile = new
        {
            seed = 8181,
            regions = new[] { "padurea-craiului" },
            caves = new { count = 20 },
            people = new { clubs = 2, organisations = 1, cavers = 20, accounts = 10 },
            timeline = new { trips = 50, expeditionYears = 1 },
            documents = new { photosPerCaveMax = 1, documentsPerCaveMax = 0, tripReportPercent = 0, photoWidth = 240 },
            geodata = new { geofiles = 8, georeferencedMaps = 3, cavePlans = 2, stagedImports = 1, surveyUploads = 1, pointClouds = 1, recordings = 3, syncSets = 1 },
        };
        var start = await admin.PostAsJsonAsync($"{Base}/runs", new { profile, confirmAlongsideExistingData = true, accountPassword = "Generat-Parola-2026!" });
        start.StatusCode.ShouldBe(HttpStatusCode.Accepted, await start.Content.ReadAsStringAsync());
        var runId = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await RunAsync(ProcessingJobKinds.TestDataGenerate, runId);
        var run = await admin.GetFromJsonAsync<JsonElement>($"{Base}/runs/{runId}");
        run.GetProperty("status").GetString().ShouldBe("succeeded", run.ToString());
        run.GetProperty("notes").EnumerateArray().Select(n => n.GetString()).ShouldContain(TestDataNotes.NoTerrainBuild);

        List<TestDataRow> listed;
        List<string> paths;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            listed = await db.TestDataRows.Where(r => r.RunId == runId).ToListAsync();
            var files = Ids(listed, "files");
            paths = await db.StoredFiles.Where(f => files.Contains(f.Id)).Select(f => f.StoragePath).ToListAsync();

            // Map files of every format, each queued for reading, one of them held for a reviewer.
            var geofiles = await db.Geofiles.Where(g => Ids(listed, "geofiles").Contains(g.Id)).ToListAsync();
            geofiles.Count.ShouldBe(8);
            geofiles.Select(g => g.Format).Distinct().Count().ShouldBeGreaterThanOrEqualTo(6);
            var held = await db.ImportBatches.SingleAsync(b => Ids(listed, "import_batches").Contains(b.Id));
            held.ReviewState.ShouldBe(ImportReviewState.Pending);
            (await db.ImportBatchItems.CountAsync(i => i.ImportBatchId == held.Id && i.ReviewDecision == ImportReviewDecision.Pending)).ShouldBeGreaterThan(0);
            (await db.GeofileImportSessions.CountAsync(s => s.GeofileId == held.GeofileId)).ShouldBe(1);
            var heldMarker = held.Id.ToString();
            (await db.Notifications.Select(n => n.Placeholders).ToListAsync()).ShouldNotContain(p => p.Contains(heldMarker), "a held import of a run is announced to nobody");

            // Maps, plans, the saved imports and the phones' traces.
            (await db.GeoreferencedMaps.CountAsync(m => Ids(listed, "georeferenced_maps").Contains(m.Id))).ShouldBe(3);
            (await db.RasterMaps.CountAsync(m => Ids(listed, "raster_maps").Contains(m.Id))).ShouldBe(2);
            (await db.TripImportSessions.CountAsync(s => Ids(listed, "trip_import_sessions").Contains(s.Id))).ShouldBe(1);
            (await db.PhotoImportSessions.CountAsync(s => Ids(listed, "photo_import_sessions").Contains(s.Id))).ShouldBe(1);
            var archiveSession = await db.SpeleolocImportSessions.SingleAsync(s => Ids(listed, "speleoloc_import_sessions").Contains(s.Id));
            var archive = await db.StoredFiles.SingleAsync(f => f.Id == archiveSession.StoredFileId);
            (await scope.ServiceProvider.GetRequiredService<SpeleolocArchiveReader>().ListTripsAsync(archive)).Count.ShouldBe(1);
            var recordings = Ids(listed, "trip_recordings");
            recordings.Count.ShouldBe(3);
            (await db.TripRecordingPoints.CountAsync(p => recordings.Contains(p.RecordingId))).ShouldBeGreaterThanOrEqualTo(6);
            (await db.DevicePersons.Where(p => Ids(listed, "device_persons").Contains(p.DeviceUserId)).AllAsync(p => p.CaverId != null)).ShouldBeTrue();
            (await db.SyncSetMembers.CountAsync(m => Ids(listed, "sync_sets").Contains(m.SyncSetId))).ShouldBeGreaterThan(0);

            // Uploads, the survey with its link and the scan without one; the scan's uploader keeps a profile of their own and the choice of it.
            var uploads = await db.SurveyUploads.Where(u => Ids(listed, "survey_uploads").Contains(u.Id)).ToListAsync();
            uploads.Select(u => u.Source).Order().ShouldBe([SurveyOrigin.TopoDroid, SurveyOrigin.PointCloud], ignoreOrder: true);
            uploads.ShouldAllBe(u => u.Status == SurveyUploadStatus.Queued);
            (await db.SurveyUploadFiles.Where(f => uploads.Select(u => u.Id).Contains(f.SurveyUploadId)).AllAsync(f => f.Status == SurveyUploadFileStatus.Stored)).ShouldBeTrue();
            // The survey's archive is what TopoDroid writes: the application's own reader reads its survey and fixed point.
            var topo = uploads.Single(u => u.Source == SurveyOrigin.TopoDroid);
            var archiveFile = await db.SurveyUploadFiles.SingleAsync(f => f.SurveyUploadId == topo.Id && f.Role == SurveyUploadFileRole.Archive);
            var archivePath = await db.DocumentVersions.Where(v => v.DocumentId == archiveFile.DocumentId)
                .Join(db.StoredFiles, v => v.Id, f => f.DocumentVersionId, (_, f) => f.StoragePath).FirstAsync();
            await using (var archiveStream = await scope.ServiceProvider.GetRequiredService<IFileStore>().OpenReadAsync(archivePath, CancellationToken.None))
            {
                var reading = await SilexGis.Infrastructure.Surveys.TopoDroidArchiveReader.ReadAsync(archiveStream, 10 * 1024 * 1024, CancellationToken.None);
                reading.Survey.FixedRowCount.ShouldBe(1);
                reading.Manifest.DatabaseVersion.ShouldBe(TestDataTopoDroid.DatabaseVersion);
            }

            (await db.SurveyUploadPublicLinks.Where(l => uploads.Select(u => u.Id).Contains(l.SurveyUploadId)).Select(l => l.SurveyUploadId).ToListAsync()).ShouldBe([topo.Id]);
            (await db.ProcessingProfiles.CountAsync(p => Ids(listed, "processing_profiles").Contains(p.Id) && p.Scope == ProcessingProfileScope.Personal)).ShouldBe(1);
            (await db.ScanProfileChoices.CountAsync(c => Ids(listed, "processing_profiles").Contains(c.ProfileId))).ShouldBe(1);
            var layers = listed.Where(r => r.TableName == "map_layers").Select(r => long.Parse(r.RowId, System.Globalization.CultureInfo.InvariantCulture)).ToList();
            layers.Count.ShouldBe(1);
            (await db.MapLayers.Where(l => layers.Contains(l.Id)).AllAsync(l => !l.Enabled)).ShouldBeTrue();
        }

        // The register reads as one kept over years: a trip report entered within a week of its trip,
        // the history of each trip starting when the trip's row does, and the awkward rows among the tidy.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var trips = Ids(listed, "trip_logs");
            var past = await db.TripLogs.IgnoreQueryFilters().Where(t => trips.Contains(t.Id) && t.TripDate < DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-10)))
                .Select(t => new { t.Id, t.TripDate, t.CreatedAt }).ToListAsync();
            past.ShouldNotBeEmpty();
            past.ShouldAllBe(t => t.CreatedAt > new DateTimeOffset(t.TripDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
                && t.CreatedAt < new DateTimeOffset(t.TripDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(8));
            var first = past[0];
            var created = await db.AuditEntries.Where(a => a.EntityId == first.Id.ToString() && a.Action == AuditActions.Created).Select(a => a.At).ToListAsync();
            created.ShouldAllBe(at => at == first.CreatedAt);
            (await db.Features.IgnoreQueryFilters().CountAsync(f => Ids(listed, "features").Contains(f.Id) && f.CreatedAt > DateTimeOffset.UtcNow.AddDays(-1))).ShouldBe(0);
            (await db.Features.IgnoreQueryFilters().CountAsync(f => Ids(listed, "features").Contains(f.Id) && f.Name!.StartsWith("Peștera cu Numele Cel Mai Lung"))).ShouldBe(1);
            (await db.Cavers.CountAsync(c => Ids(listed, "cavers").Contains(c.Id) && c.FullName == TestDataEdgeCases.AwkwardCaverName)).ShouldBe(1);
            (await db.TripLogs.IgnoreQueryFilters().CountAsync(t => trips.Contains(t.Id) && t.Title == TestDataEdgeCases.EmojiTitle)).ShouldBe(1);
        }

        // The application reads what was written: every map file imports, the geology becomes a raster
        // in its place, the scan's header becomes a model, and the account's copy of its data is made.
        foreach (var job in await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.GeofileImport))
        {
            await QueuedJob.RunAsync(factory.Services, job.Id);
        }

        foreach (var job in await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.RasterCog))
        {
            await QueuedJob.RunAsync(factory.Services, job.Id);
        }

        foreach (var kind in new[] { ProcessingJobKinds.PointCloudPipeline, ProcessingJobKinds.AccountDataExport })
        {
            foreach (var job in await QueuedJob.OfKindAsync(factory.Services, kind))
            {
                await QueuedJob.RunAsync(factory.Services, job.Id);
            }
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var geofiles = await db.Geofiles.Where(g => Ids(listed, "geofiles").Contains(g.Id)).ToListAsync();
            geofiles.ShouldAllBe(g => g.ImportStatus == GeofileImportStatus.Imported && g.FeatureCount > 0, string.Join("; ", geofiles.Select(g => $"{g.Format}: {g.ImportError}")));
            var geology = await db.GeoreferencedMaps.Where(m => Ids(listed, "georeferenced_maps").Contains(m.Id) && m.MapKind == MapKind.Geological).ToListAsync();
            geology.ShouldNotBeEmpty();
            geology.ShouldAllBe(m => m.Status == RasterStatus.Ready && m.Bbox != null, string.Join("; ", geology.Select(m => m.ProcessingError)));
            var scan = await db.SurveyUploads.SingleAsync(u => Ids(listed, "survey_uploads").Contains(u.Id) && u.Source == SurveyOrigin.PointCloud);
            (await db.SurveyModels.AsNoTracking().SingleAsync(m => m.SurveyUploadId == scan.Id)).Status.ShouldBe(SurveyModelStatus.Ready);
            (await db.AccountDataExports.Where(e => Ids(listed, "account_data_exports").Contains(e.Id)).AllAsync(e => e.Status == AccountExportStatus.Ready)).ShouldBeTrue();
        }

        // A file waiting to be read in the place of one of the layers' is named by its job alone.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            using var bytes = new MemoryStream("Invented file that waits"u8.ToArray());
            var waiting = await scope.ServiceProvider.GetRequiredService<ContentIntake>().FromStreamAsync(bytes, "waiting.gpx", null, CancellationToken.None);
            db.ProcessingJobs.Add(new ProcessingJob
            {
                Kind = ProcessingJobKinds.GeofileImport,
                Payload = JsonSerializer.Serialize(new GeofileImportPayload(Ids(listed, "geofiles")[0], waiting), JsonSerializerOptions.Web),
            });
            await db.SaveChangesAsync();
            paths.Add(waiting.StoragePath);
        }

        // Removal takes the run's rows back, what the jobs made of them, and their stored bytes.
        (await admin.PostAsJsonAsync($"{Base}/runs/{runId}/remove", new { confirm = true })).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await RunAsync(ProcessingJobKinds.TestDataRemove, runId);
        (await admin.GetFromJsonAsync<JsonElement>($"{Base}/runs/{runId}")).GetProperty("status").GetString().ShouldBe("removed");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await TestDataCoverageSql.MeasureAsync(db, runId, CancellationToken.None)).Where(t => t.Rows > 0).Select(t => t.Table).ShouldBeEmpty();
            var users = Ids(listed, "users");
            (await db.Users.CountAsync(u => users.Contains(u.Id))).ShouldBe(0);
            (await db.SurveyModels.IgnoreQueryFilters().CountAsync(m => m.SurveyUploadId != null && Ids(listed, "survey_uploads").Contains(m.SurveyUploadId.Value))).ShouldBe(0);
            (await db.GeofileFeatures.CountAsync(f => Ids(listed, "geofiles").Contains(f.GeofileId))).ShouldBe(0);
            var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
            foreach (var path in paths)
            {
                await Should.ThrowAsync<FileNotFoundException>(() => store.OpenReadAsync(path, CancellationToken.None), path);
            }
        }
    }

    private static List<Guid> Ids(IEnumerable<TestDataRow> rows, string table) =>
        [.. rows.Where(r => r.TableName == table).Select(r => Guid.Parse(r.RowId))];

    private async Task RunAsync(string kind, Guid runId)
    {
        var job = (await QueuedJob.OfKindAsync(factory.Services, kind))
            .First(j => j.Payload.Contains(runId.ToString(), StringComparison.Ordinal));
        await QueuedJob.RunAsync(factory.Services, job.Id);
    }
}
