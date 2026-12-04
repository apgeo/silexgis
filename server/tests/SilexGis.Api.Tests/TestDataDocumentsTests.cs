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
using SilexGis.Domain.Import;
using SilexGis.Domain.TestData;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.TestData;

namespace SilexGis.Api.Tests;

/// <summary>
/// The documents and media of a test-data run, as the application stores an upload: photographs
/// placed by the camera record they carry, written documents with comments, the clubs' cabinets,
/// camp albums, the run's own document type with checked metadata, an upload batch — and removal
/// taking every row and every stored file back.
/// </summary>
public sealed class TestDataDocumentsTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Base = "/api/v1/admin/test-data";

    private readonly SilexGisApiFactory factory;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private HttpClient admin = null!;

    public TestDataDocumentsTests(PostgresFixture postgres)
    {
        factory = new SilexGisApiFactory(postgres.ConnectionString, configureServices: JobWorkers.RemoveFrom);
    }

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"tdd-admin-{suffix}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"tdd-admin-{suffix}@t.local");
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task A_run_writes_photographs_documents_cabinets_and_albums_as_uploads_and_removal_takes_them_and_their_files_back()
    {
        var profile = new
        {
            seed = 7373,
            regions = new[] { "bihor-vladeasa" },
            caves = new { count = 15 },
            people = new { clubs = 2, organisations = 1, cavers = 20, accounts = 10 },
            timeline = new { trips = 60, expeditionYears = 2 },
            documents = new { photosPerCaveMax = 3, documentsPerCaveMax = 2, tripReportPercent = 20, photoWidth = 320 },
        };
        var plan = TestDataPlanner.Plan(TestDataProfile.FromJson(JsonSerializer.Serialize(profile, TestDataProfile.JsonOptions)));
        var start = await admin.PostAsJsonAsync($"{Base}/runs", new { profile, confirmAlongsideExistingData = true });
        start.StatusCode.ShouldBe(HttpStatusCode.Accepted, await start.Content.ReadAsStringAsync());
        var runId = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var job = (await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.TestDataGenerate))
            .First(j => j.Payload.Contains(runId.ToString(), StringComparison.Ordinal));
        await QueuedJob.RunAsync(factory.Services, job.Id);
        var run = await admin.GetFromJsonAsync<JsonElement>($"{Base}/runs/{runId}");
        run.GetProperty("status").GetString().ShouldBe("succeeded", run.ToString());

        List<Guid> documents;
        List<string> paths;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var listed = await db.TestDataRows.Where(r => r.RunId == runId).ToListAsync();
            documents = listed.Where(r => r.TableName == "documents").Select(r => Guid.Parse(r.RowId)).ToList();
            var files = listed.Where(r => r.TableName == "files").Select(r => Guid.Parse(r.RowId)).ToList();
            var stored = await db.StoredFiles.Where(f => files.Contains(f.Id)).ToListAsync();
            paths = stored.Select(f => f.StoragePath).ToList();

            // Photographs: read by the intake as a phone's are, the outside ones placed and dated by their own record.
            // The photographs of caves and trips; those of a prospecting day waiting in somebody's photo import are not filed yet.
            var sessions = listed.Where(r => r.TableName == "photo_import_sessions").Select(r => Guid.Parse(r.RowId)).ToList();
            var waiting = (await db.PhotoImportSessions.Where(p => sessions.Contains(p.Id))
                    .Select(p => p.FileIds).ToListAsync())
                .SelectMany(ids => JsonSerializer.Deserialize<List<Guid>>(ids)!).ToHashSet();
            var photos = stored.Where(f => f.MimeType == "image/jpeg" && !waiting.Contains(f.Id)).ToList();
            photos.ShouldNotBeEmpty();
            photos.ShouldContain(f => f.PositionSource == PhotoPositionSource.Exif && f.Geom != null && f.ContentCreatedAt != null);
            photos.Select(f => f.Sha256).Distinct().Count().ShouldBe(photos.Count, "two photographs are the same picture");
            var photoDocuments = await db.DocumentVersions.Where(v => photos.Select(p => p.DocumentVersionId).Contains(v.Id)).Select(v => v.DocumentId).ToListAsync();
            (await db.PhotoDetails.CountAsync(p => photoDocuments.Contains(p.DocumentId))).ShouldBe(photos.Count);
            (await db.Attachments.CountAsync(a => files.Contains(a.FileId) && a.FeatureId != null)).ShouldBeGreaterThanOrEqualTo(photos.Count);

            // Written documents of every format, a trip report on a trip, comments, the clubs' cabinets.
            stored.ShouldContain(f => f.MimeType == "application/pdf");
            stored.ShouldContain(f => f.OriginalName.EndsWith(".docx", StringComparison.Ordinal));
            stored.ShouldContain(f => f.OriginalName.EndsWith(".xlsx", StringComparison.Ordinal));
            (await db.Attachments.CountAsync(a => files.Contains(a.FileId) && a.EntityType == AttachedEntityType.TripLog && a.Role == AttachmentRole.Report)).ShouldBeGreaterThan(0);
            var cabinets = listed.Where(r => r.TableName == "cabinets").Select(r => Guid.Parse(r.RowId)).ToList();
            cabinets.Count.ShouldBe(plan.People.Clubs.Count * 2);
            (await db.CabinetDocuments.CountAsync(c => cabinets.Contains(c.CabinetId))).ShouldBeGreaterThanOrEqualTo(plan.People.Clubs.Count);

            // The survey notes carry the run's own type, their metadata checked by its schema.
            var type = await db.DocumentTypes.SingleAsync(t => t.Code == TestDataDocumentsWriter.DocumentTypeCode);
            var typed = await db.Documents.Where(d => documents.Contains(d.Id) && d.DocumentTypeId == type.Id).ToListAsync();
            typed.ShouldNotBeEmpty();
            typed.ShouldAllBe(d => d.Metadata.Contains("surveyed_length_m"));

            // A camp album holding photographs, and the upload batch the archive left.
            var albums = listed.Where(r => r.TableName == "albums").Select(r => Guid.Parse(r.RowId)).ToList();
            albums.ShouldNotBeEmpty();
            (await db.AlbumItems.CountAsync(i => albums.Contains(i.AlbumId))).ShouldBeGreaterThan(0);
            // The archive's batch; the survey uploads a run also makes each have a batch of their own.
            var batchIds = listed.Where(r => r.TableName == "upload_batches").Select(r => Guid.Parse(r.RowId)).ToList();
            var batch = await db.UploadBatches.SingleAsync(b => batchIds.Contains(b.Id) && b.Source != UploadSource.SurveyUpload);
            (await db.UploadBatchItems.CountAsync(i => i.UploadBatchId == batch.Id)).ShouldBeGreaterThan(0);
        }

        // The documents are documents like any other: the administrator opens one.
        (await admin.GetAsync($"/api/v1/documents/{documents[0]}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await admin.PostAsJsonAsync($"{Base}/runs/{runId}/remove", new { confirm = true })).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var removal = (await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.TestDataRemove))
            .First(j => j.Payload.Contains(runId.ToString(), StringComparison.Ordinal));
        await QueuedJob.RunAsync(factory.Services, removal.Id);
        (await admin.GetFromJsonAsync<JsonElement>($"{Base}/runs/{runId}")).GetProperty("status").GetString().ShouldBe("removed");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await TestDataCoverageSql.MeasureAsync(db, runId, CancellationToken.None)).ShouldAllBe(t => t.Rows == 0);
            (await db.Documents.IgnoreQueryFilters().CountAsync(d => documents.Contains(d.Id))).ShouldBe(0);
            (await db.DocumentTypes.CountAsync(t => t.Code == TestDataDocumentsWriter.DocumentTypeCode)).ShouldBe(0);
            var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
            foreach (var path in paths)
            {
                await Should.ThrowAsync<FileNotFoundException>(() => store.OpenReadAsync(path, CancellationToken.None), path);
            }
        }
    }
}
