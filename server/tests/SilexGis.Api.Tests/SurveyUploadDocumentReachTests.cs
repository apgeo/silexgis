// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The drawings a survey upload hangs on its cave — the plan and the extended elevation the
/// compiler draws, and an export the device sent along — are the cave's passages over a grid. On a
/// cave whose exact position is protected they are read on the cave's survey terms: by whoever may
/// read the cave and see exactly where it is, by their uploader, and by nobody else, on every route
/// that reaches a document.
/// </summary>
/// <remarks>
/// <para>
/// Being hung on the cave is what reaches most documents: a reader of the cave reads what is
/// attached to it. For these documents that reach would hand a reader who is kept from the cave's
/// position the very drawing that shows it, so it counts only for a reader who may place the cave.
/// Each route is asked about both readers — the one who may place the cave, and the one who may
/// only read it — so a route that answered nobody could not pass for one that withholds.
/// </para>
/// <para>
/// Every survey here is invented: the TopoDroid fixture of an invented survey, a compiler that
/// writes invented drawings, a PDF of nothing.
/// </para>
/// </remarks>
public sealed class SurveyUploadDocumentReachTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];

    private HttpClient owner = null!;
    private HttpClient reader = null!;
    private HttpClient placer = null!;
    private Guid readerId;
    private Guid placerId;
    private long caveTypeId;

    public SurveyUploadDocumentReachTests(PostgresFixture postgres)
    {
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-sudocreach-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Files:Root"] = filesRoot,
                ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            },
            services =>
            {
                JobWorkers.RemoveFrom(services);
                services.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(new FakeSurveyCompiler()));
            });
    }

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"sdr-own-{suffix}@t.local");
        readerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"sdr-read-{suffix}@t.local");
        placerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"sdr-place-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"sdr-own-{suffix}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"sdr-read-{suffix}@t.local");
        placer = await AuthHelper.BearerClientAsync(factory, $"sdr-place-{suffix}@t.local");

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
    }

    public async ValueTask DisposeAsync()
    {
        // The installation's setting is a row; one left switched on would change what the next
        // test of this class is asking.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.AppSettings.Where(s => s.Key == AppSettingSections.Protection).ExecuteDeleteAsync();
        }

        Dispose();
    }

    public void Dispose()
    {
        owner?.Dispose();
        reader?.Dispose();
        placer?.Dispose();
        factory.Dispose();
        if (Directory.Exists(filesRoot))
        {
            Directory.Delete(filesRoot, recursive: true);
        }
    }

    [Fact]
    public async Task A_protected_caves_survey_drawings_reach_only_readers_who_may_place_the_cave()
    {
        var caveId = await CreateCaveAsync(locationProtected: true);
        await GrantAsync(caveId);
        var upload = await UploadAsync(caveId, documentsVisibility: null);
        upload.Documents.Count.ShouldBe(3);
        var word = await GiveTextAsync(upload);

        // The uploader made them, and keeps them.
        foreach (var drawing in upload.Documents)
        {
            (await owner.GetAsync($"/api/v1/documents/{drawing.DocumentId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Every route is asked of both readers before anything is asserted, so a failure names
        // every route that disagrees rather than the first one.
        var leaks = new List<string>();
        var misses = new List<string>();

        // One document at a time: the document, its file and the bytes its addresses deliver, its tags.
        foreach (var drawing in upload.Documents)
        {
            await ExpectAsync(drawing, $"/api/v1/documents/{drawing.DocumentId}", leaks, misses);
            await ExpectAsync(drawing, $"/api/v1/files/{drawing.FileId}", leaks, misses);
            await ExpectAsync(drawing, $"/api/v1/taggings/?entityType=storedFile&entityId={drawing.FileId}", leaks, misses);
            await ExpectBytesAsync(drawing, $"/api/v1/files/{drawing.FileId}", leaks, misses);
        }

        // Every listing that shows documents: the one who may place the cave sees all three, the
        // one who may not sees none.
        await ExpectListedAsync(upload, $"/api/v1/documents/unfiled?uploadBatchId={upload.BatchId}", leaks, misses);
        await ExpectListedAsync(upload, $"/api/v1/search?q={word}", leaks, misses);
        await ExpectListedAsync(upload, $"/api/v1/attachments/?entityType=feature&entityId={caveId}", leaks, misses);
        await ExpectListedAsync(upload, $"/api/v1/graph/neighbourhood?type=feature&id={caveId}", leaks, misses);
        await ExpectCountAsync(caveId, upload.Documents.Count, leaks, misses);

        misses.ShouldBeEmpty("the reader who may place the cave was refused: " + string.Join("; ", misses));
        leaks.ShouldBeEmpty("the reader who may not place the cave was handed: " + string.Join("; ", leaks));

        // The upload's own routes were already on these terms: the control that both readers are
        // asked the same way.
        (await reader.GetAsync($"/api/v1/survey-uploads/{upload.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await placer.GetAsync($"/api/v1/survey-uploads/{upload.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task With_protected_associations_revealed_the_cave_still_does_not_hand_its_drawings_over()
    {
        var caveId = await CreateCaveAsync(locationProtected: true);
        await GrantAsync(caveId);
        var upload = await UploadAsync(caveId, documentsVisibility: null);
        await SetRevealAsync(true);

        var leaks = new List<string>();
        var misses = new List<string>();
        var attachments = $"/api/v1/attachments/?entityType=feature&entityId={caveId}";
        await ExpectListedAsync(upload, attachments, leaks, misses);
        await ExpectListedAsync(upload, $"/api/v1/graph/neighbourhood?type=feature&id={caveId}", leaks, misses);
        await ExpectCountAsync(caveId, upload.Documents.Count, leaks, misses);

        // A row of the attachment list carries the addresses of its file's bytes.
        foreach (var row in (await reader.GetFromJsonAsync<JsonElement>(attachments)).EnumerateArray())
        {
            var fileId = row.GetProperty("fileId").GetGuid();
            if (upload.Documents.FirstOrDefault(d => d.FileId == fileId) is { } drawing
                && row.TryGetProperty("contentUrl", out var url) && url.ValueKind == JsonValueKind.String
                && (await reader.GetAsync(url.GetString())).StatusCode == HttpStatusCode.OK)
            {
                leaks.Add($"{attachments} -> contentUrl bytes ({drawing.Name})");
            }
        }

        misses.ShouldBeEmpty("the reader who may place the cave was refused: " + string.Join("; ", misses));
        leaks.ShouldBeEmpty("the reader who may not place the cave was handed: " + string.Join("; ", leaks));
    }

    [Fact]
    public async Task On_a_cave_protected_after_the_upload_the_drawings_follow_its_protection_both_ways()
    {
        // Private documents on an open cave: reached through the cave and nothing else, which is
        // the reach this rule is about.
        var caveId = await CreateCaveAsync(locationProtected: false);
        await GrantAsync(caveId);
        var upload = await UploadAsync(caveId, documentsVisibility: "private");
        foreach (var drawing in upload.Documents)
        {
            (await reader.GetAsync($"/api/v1/documents/{drawing.DocumentId}")).StatusCode
                .ShouldBe(HttpStatusCode.OK, $"an open cave's reader reads what hangs on it: {drawing.Name}");
        }

        await SetProtectedAsync(caveId, true);
        foreach (var drawing in upload.Documents)
        {
            (await reader.GetAsync($"/api/v1/documents/{drawing.DocumentId}")).StatusCode
                .ShouldBe(HttpStatusCode.NotFound, drawing.Name);
            (await placer.GetAsync($"/api/v1/documents/{drawing.DocumentId}")).StatusCode
                .ShouldBe(HttpStatusCode.OK, drawing.Name);
        }

        await SetProtectedAsync(caveId, false);
        foreach (var drawing in upload.Documents)
        {
            (await reader.GetAsync($"/api/v1/documents/{drawing.DocumentId}")).StatusCode
                .ShouldBe(HttpStatusCode.OK, drawing.Name);
        }
    }

    [Fact]
    public async Task A_document_hung_on_a_protected_cave_by_hand_is_still_read_through_it()
    {
        // The rule is about what a survey upload drew. Any other document hung on a protected
        // cave keeps the reach it always had: the pairing is withheld, the document is not.
        var caveId = await CreateCaveAsync(locationProtected: true);
        await GrantAsync(caveId);
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes($"A trip report {suffix}."));
        content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using var form = new MultipartFormDataContent { { content, "file", $"report-{suffix}.txt" } };
        var uploaded = await owner.PostAsync("/api/v1/files/?allowDuplicate=true", form);
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        var fileId = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await owner.PostAsJsonAsync("/api/v1/attachments/", new
        {
            fileId,
            entityType = "feature",
            entityId = caveId,
            role = "document",
            sortOrder = 0,
        })).StatusCode.ShouldBe(HttpStatusCode.Created);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var documentId = await (
            from file in db.StoredFiles.AsNoTracking()
            join version in db.DocumentVersions.AsNoTracking() on file.DocumentVersionId equals version.Id
            where file.Id == fileId
            select version.DocumentId).SingleAsync();
        (await db.Documents.AsNoTracking().SingleAsync(d => d.Id == documentId)).Visibility.ShouldBe(Visibility.Private);

        (await reader.GetAsync($"/api/v1/documents/{documentId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await reader.GetAsync($"/api/v1/files/{fileId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---- helpers ----

    private sealed record Drawing(string Name, Guid DocumentId, Guid FileId);

    private sealed record Upload(Guid Id, Guid BatchId, List<Drawing> Documents);

    /// <summary>
    /// A TopoDroid upload of the invented survey into the cave, with a PDF the device sent along,
    /// compiled into a plan and an extended elevation; the three documents it hung on the cave.
    /// </summary>
    private async Task<Upload> UploadAsync(Guid caveId, string? documentsVisibility)
    {
        var archive = Fixture("pestera_inventata.zip");
        var source = Fixture("pestera_inventata.th");
        var plan = Encoding.ASCII.GetBytes($"%PDF-1.4\n% invented plan of nothing {suffix}\n%%EOF\n");
        var exportName = $"plan-{Guid.NewGuid():N}"[..13] + ".pdf";
        (string Name, byte[] Bytes, string Role)[] files =
        [
            ("pestera_inventata.zip", archive, "archive"),
            ("pestera_inventata.th", source, "therionSource"),
            (exportName, plan, "other"),
        ];

        var opened = await owner.PostAsJsonAsync("/api/v1/survey-uploads", new
        {
            source = "topodroid",
            client = new { name = "TopoDroid", version = "6.5.34" },
            cave = new { id = caveId },
            surveyTitle = $"Reach {suffix}",
            surveyName = "pestera_inventata",
            files = files.Select(f => new { name = f.Name, size = f.Bytes.LongLength, role = f.Role }),
            documentsVisibility,
        });
        opened.StatusCode.ShouldBe(HttpStatusCode.Created, await opened.Content.ReadAsStringAsync());
        var id = (await opened.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        foreach (var (name, bytes, _) in files)
        {
            var body = new ByteArrayContent(bytes);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            var put = await owner.PutAsync($"/api/v1/survey-uploads/{id}/files/{Uri.EscapeDataString(name)}", body);
            put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        }

        var complete = await owner.PostAsync($"/api/v1/survey-uploads/{id}/complete", null);
        complete.StatusCode.ShouldBe(HttpStatusCode.Accepted, await complete.Content.ReadAsStringAsync());
        await RunPipelineAsync(id);
        var status = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        status.GetProperty("status").GetString().ShouldBe("succeeded", status.ToString());

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var batchId = await db.SurveyUploads.AsNoTracking().Where(u => u.Id == id).Select(u => u.UploadBatchId).SingleAsync();
        var documents = await (
            from row in db.SurveyUploadFiles.AsNoTracking()
            where row.SurveyUploadId == id && row.DocumentId != null && row.SurveySourceId == null && row.SurveyModelId == null
            join version in db.DocumentVersions.AsNoTracking() on row.DocumentId equals version.DocumentId
            where version.IsCurrent
            join file in db.StoredFiles.AsNoTracking() on version.Id equals file.DocumentVersionId
            where file.ConvertedFromFileId == null
            select new Drawing(row.Name, row.DocumentId!.Value, file.Id)).ToListAsync();

        // Every one of them hangs on the cave, which is the reach in question.
        foreach (var drawing in documents)
        {
            (await db.Attachments.AsNoTracking().AnyAsync(a => a.FileId == drawing.FileId && a.FeatureId == caveId))
                .ShouldBeTrue(drawing.Name);
        }

        return new Upload(id, batchId, documents);
    }

    /// <summary>
    /// The words of each drawing, as the text reader would have stored them; this class runs no
    /// background worker, and an invented drawing has no words of its own to read. Returns the word.
    /// </summary>
    private async Task<string> GiveTextAsync(Upload upload)
    {
        var word = $"reachword{Guid.NewGuid():N}"[..20];
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        foreach (var drawing in upload.Documents)
        {
            db.DocumentPages.Add(new DocumentPage { FileId = drawing.FileId, PageNumber = 1, Text = $"Grid {word}." });
        }

        await db.SaveChangesAsync();
        return word;
    }

    private static byte[] Fixture(string name) =>
        System.IO.File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "topodroid", name));

    private async Task RunPipelineAsync(Guid uploadId)
    {
        long jobId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var queued = await db.ProcessingJobs.AsNoTracking()
                .Where(j => j.Kind == ProcessingJobKinds.SurveyUploadPipeline && j.Status == ProcessingJobStatus.Queued)
                .ToListAsync();
            jobId = queued.Single(j =>
                JsonSerializer.Deserialize<SurveyUploadPipelinePayload>(j.Payload, JsonSerializerOptions.Web)!.SurveyUploadId == uploadId).Id;
        }

        await QueuedJob.RunAsync(factory.Services, jobId);
    }

    private async Task<Guid> CreateCaveAsync(bool locationProtected)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", CaveBody(locationProtected));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private string caveName = string.Empty;

    private object CaveBody(bool locationProtected)
    {
        if (caveName.Length == 0)
        {
            caveName = $"Reach Cave {Guid.NewGuid():N}"[..28];
        }

        return new
        {
            name = caveName,
            caveTypeId,
            visibility = "authenticated",
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        };
    }

    private async Task SetProtectedAsync(Guid caveId, bool locationProtected)
    {
        var response = await owner.PutWithIfMatchAsync($"/api/v1/caves/{caveId}", CaveBody(locationProtected));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The reader may read the cave; the placer may read it and see exactly where it is.</summary>
    private async Task GrantAsync(Guid caveId)
    {
        var grant = await owner.PutAsJsonAsync($"/api/v1/objects/feature/{caveId}/access", new
        {
            entries = new[]
            {
                new { subjectKind = "user", subjectId = readerId, effect = "allow", actions = "read", scopeKind = "object" },
                new { subjectKind = "user", subjectId = placerId, effect = "allow", actions = "read, viewExactLocation", scopeKind = "object" },
            },
        });
        grant.StatusCode.ShouldBe(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
    }

    private async Task SetRevealAsync(bool reveal)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IAppSettingsService>();
        await settings.SaveAsync(
            AppSettingSections.Protection, new ProtectionSettings { RevealProtectedAssociations = reveal });
    }

    /// <summary>A route about one document: the placer is answered, the reader is told it does not exist.</summary>
    private async Task ExpectAsync(Drawing drawing, string url, List<string> leaks, List<string> misses)
    {
        var placed = await placer.GetAsync(url);
        if (placed.StatusCode != HttpStatusCode.OK)
        {
            misses.Add($"{url} -> {(int)placed.StatusCode} ({drawing.Name})");
        }

        var read = await reader.GetAsync(url);
        if (read.StatusCode != HttpStatusCode.NotFound)
        {
            leaks.Add($"{url} -> {(int)read.StatusCode} ({drawing.Name})");
        }
    }

    /// <summary>
    /// The bytes behind a file answer: its content, its thumbnail and its first page's picture, at
    /// the addresses that answer gives whoever it answers.
    /// </summary>
    private async Task ExpectBytesAsync(Drawing drawing, string fileUrl, List<string> leaks, List<string> misses)
    {
        foreach (var (client, isPlacer) in new[] { (placer, true), (reader, false) })
        {
            var answer = await client.GetAsync(fileUrl);
            if (answer.StatusCode != HttpStatusCode.OK)
            {
                continue;
            }

            var file = await answer.Content.ReadFromJsonAsync<JsonElement>();
            foreach (var name in new[] { "contentUrl", "thumbnailUrl" })
            {
                if (!file.TryGetProperty(name, out var url) || url.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var bytes = await client.GetAsync(url.GetString());
                if (isPlacer && name == "contentUrl" && bytes.StatusCode != HttpStatusCode.OK)
                {
                    misses.Add($"{fileUrl} -> {name} {(int)bytes.StatusCode} ({drawing.Name})");
                }
                else if (!isPlacer && bytes.StatusCode == HttpStatusCode.OK)
                {
                    leaks.Add($"{fileUrl} -> {name} bytes ({drawing.Name})");
                }
            }
        }
    }

    /// <summary>A listing: the placer is shown every drawing, the reader none, by document or by file.</summary>
    private async Task ExpectListedAsync(Upload upload, string url, List<string> leaks, List<string> misses)
    {
        var shown = await BodyAsync(placer, url);
        var withheld = await BodyAsync(reader, url);
        foreach (var drawing in upload.Documents)
        {
            if (!shown.Contains(drawing.DocumentId.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                misses.Add($"{url} lacks {drawing.Name}");
            }

            if (withheld.Contains(drawing.DocumentId.ToString(), StringComparison.OrdinalIgnoreCase)
                || withheld.Contains(drawing.FileId.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                leaks.Add($"{url} lists {drawing.Name}");
            }
        }
    }

    /// <summary>The cave's own count of what hangs on it agrees with the list beside it.</summary>
    private async Task ExpectCountAsync(Guid caveId, int drawings, List<string> leaks, List<string> misses)
    {
        var url = $"/api/v1/caves/{caveId}/summary";
        var placed = await AttachmentCountAsync(placer, caveId);
        if (placed != drawings)
        {
            misses.Add($"{url} attachmentCount {placed}, not {drawings}");
        }

        var read = await AttachmentCountAsync(reader, caveId);
        if (read != 0)
        {
            leaks.Add($"{url} attachmentCount {read}, not 0");
        }
    }

    private static async Task<int> AttachmentCountAsync(HttpClient client, Guid caveId) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/summary"))
            .GetProperty("attachmentCount").GetInt32();

    private static async Task<string> BodyAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{url}: {body}");
        return body;
    }
}
