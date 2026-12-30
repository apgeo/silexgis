// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Api.Features.SurveyUploads;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A survey upload's processing run through its stages — the archive check, the reading of the
/// survey archive, the Therion project, the compile, storing what it produced and queueing the
/// model's reading — as a device sees it on the status route; and the sweep that closes uploads
/// whose device stopped sending and prunes older versions' outputs.
/// </summary>
/// <remarks>
/// The survey archive is genuine TopoDroid output of an invented survey; the broken one is built
/// by the test. Nothing here is a real cave.
/// </remarks>
public sealed class SurveyUploadPipelineTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly PostgresFixture postgres;
    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];

    private HttpClient owner = null!;

    public SurveyUploadPipelineTests(PostgresFixture postgres)
    {
        this.postgres = postgres;
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-supipe-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(postgres.ConnectionString, Settings(filesRoot), JobWorkers.RemoveFrom);
    }

    private static Dictionary<string, string?> Settings(string root) => new()
    {
        ["Files:Root"] = root,
        ["Keys:Path"] = Path.Combine(root, "keys"),
    };

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"supipe-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"supipe-{suffix}@t.local");
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        if (Directory.Exists(filesRoot))
        {
            Directory.Delete(filesRoot, recursive: true);
        }
    }

    private static byte[] Fixture(string name) =>
        System.IO.File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "topodroid", name));

    /// <summary>A second host over the same database and file store, with this compiler.</summary>
    private SilexGisApiFactory WithCompiler(ISurveyCompiler compiler) => new(
        postgres.ConnectionString,
        Settings(filesRoot),
        services =>
        {
            JobWorkers.RemoveFrom(services);
            services.Replace(ServiceDescriptor.Singleton(compiler));
        });

    private static byte[] InventedArchive() =>
        System.IO.File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "topodroid", "pestera_inventata.zip"));

    [Fact]
    public async Task A_completed_upload_is_checked_and_read_and_succeeds_saying_it_was_not_compiled()
    {
        var archive = InventedArchive();
        var id = await SendAsync(owner, $"Pestera Inventata {suffix}", "pestera_inventata", ("pestera_inventata.zip", archive));

        await RunPipelineAsync(factory, id);

        var status = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        status.GetProperty("status").GetString().ShouldBe("succeeded");
        status.GetProperty("stage").GetString().ShouldBe("unpack");
        status.GetProperty("progress").GetInt32().ShouldBe(100);
        status.GetProperty("message").GetString().ShouldBe(SurveyPipelineNotes.NoCompiler);
        status.GetProperty("error").ValueKind.ShouldBe(JsonValueKind.Null);
        status.GetProperty("startedAt").ValueKind.ShouldBe(JsonValueKind.String);
        status.GetProperty("finishedAt").ValueKind.ShouldBe(JsonValueKind.String);

        // What the archive says about the survey, read onto the row.
        var survey = status.GetProperty("survey");
        survey.GetProperty("date").GetString().ShouldBe("2026-10-25");
        survey.GetProperty("team").GetString().ShouldBe("Test A.; Test B.");
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await db.SurveyUploads.AsNoTracking().SingleAsync(u => u.Id == id)).Declination.ShouldBe(0.0);

        // The archived file was read, never changed.
        status.GetProperty("files").EnumerateArray().ShouldHaveSingleItem()
            .GetProperty("sha256").GetString().ShouldBe(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(archive)));
        status.GetProperty("artefacts").GetArrayLength().ShouldBe(0);

        // The upload made the cave, so the cave is placed at the survey's fixed station (invented
        // coordinates), as its main entrance, uncompiled as the survey is.
        var caveId = status.GetProperty("cave").GetProperty("id").GetGuid();
        status.GetProperty("caveCreated").GetBoolean().ShouldBeTrue();
        var entrance = await db.CaveEntrances.AsNoTracking().Include(e => e.Feature)
            .Where(e => e.CaveFeatureId == caveId).ToListAsync();
        entrance.ShouldHaveSingleItem().IsMain.ShouldBeTrue();
        var point = (NetTopologySuite.Geometries.Point)entrance[0].Feature.Geom!;
        point.X.ShouldBe(24.0, 1e-6);
        point.Y.ShouldBe(46.0, 1e-6);
        // Not asked to protect the cave, so neither it nor its entrance is.
        entrance[0].Feature.IsProtectedEffective.ShouldBeFalse();

        // A rerun starts over from the top and lands the same way, keeping the first start time.
        var started = status.GetProperty("startedAt").GetDateTimeOffset();
        (await owner.PostAsJsonAsync($"/api/v1/survey-uploads/{id}/rerun", new { pipeline = new { compile = false } }))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await RunPipelineAsync(factory, id);
        var again = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        again.GetProperty("status").GetString().ShouldBe("succeeded");
        again.GetProperty("message").GetString().ShouldBe(SurveyPipelineNotes.NotAsked);
        again.GetProperty("startedAt").GetDateTimeOffset().ShouldBe(started);

        // The entrance the first run wrote stands; a second is never added beside it.
        (await db.CaveEntrances.AsNoTracking().CountAsync(e => e.CaveFeatureId == caveId)).ShouldBe(1);
    }

    [Fact]
    public async Task A_cave_the_phone_asked_to_protect_is_protected_before_its_entrance_is_placed()
    {
        var archive = InventedArchive();
        var id = await OpenAsync(
            owner, $"Pestera Ocrotita {suffix}", "pestera_inventata", null, [("pestera_inventata.zip", archive)],
            newCave: new { locationProtected = true });
        (await PutAsync(owner, id, "pestera_inventata.zip", archive)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.PostAsync($"/api/v1/survey-uploads/{id}/complete", null)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await RunPipelineAsync(factory, id);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var upload = await db.SurveyUploads.AsNoTracking().SingleAsync(u => u.Id == id);
        upload.Status.ShouldBe(SurveyUploadStatus.Succeeded);
        upload.CreatedCave.ShouldBeTrue();
        var cave = await db.Features.AsNoTracking().SingleAsync(f => f.Id == upload.CaveFeatureId);
        cave.LocationProtected.ShouldBeTrue();
        cave.IsProtectedEffective.ShouldBeTrue();

        // The entrance the survey's fixed station placed carries the cave's protection.
        var entrance = await db.CaveEntrances.AsNoTracking().Include(e => e.Feature)
            .SingleAsync(e => e.CaveFeatureId == cave.Id);
        entrance.IsMain.ShouldBeTrue();
        entrance.Feature.IsProtectedEffective.ShouldBeTrue();
    }

    [Fact]
    public async Task A_broken_archive_fails_the_run_with_a_code_and_stays_archived()
    {
        // A ZIP, so the route archives it; but not a survey archive — no manifest.
        var broken = TopoDroidArchiveReaderTests.Zip(("survey.sql", "INSERT into surveys values( 1, \"x\" );\n"));
        var id = await SendAsync(owner, $"Broken {suffix}", "broken", ("broken.zip", broken));

        await Should.ThrowAsync<InvalidOperationException>(RunPipelineAsync(factory, id));

        var status = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        status.GetProperty("status").GetString().ShouldBe("failed");
        status.GetProperty("stage").GetString().ShouldBe("unpack");
        var error = status.GetProperty("error");
        error.GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.ArchiveInvalid);
        error.GetProperty("message").GetString()!.ShouldContain("no manifest");
        status.GetProperty("finishedAt").ValueKind.ShouldBe(JsonValueKind.String);
        status.GetProperty("files").EnumerateArray().ShouldHaveSingleItem()
            .GetProperty("status").GetString().ShouldBe("stored");

        // And it can be run again once something has changed; the same archive fails the same way.
        (await owner.PostAsync($"/api/v1/survey-uploads/{id}/rerun", null)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await Should.ThrowAsync<InvalidOperationException>(RunPipelineAsync(factory, id));
        (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}"))
            .GetProperty("error").GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.ArchiveInvalid);
    }

    [Fact]
    public async Task An_archived_file_gone_from_the_store_fails_the_archive_stage()
    {
        var id = await SendAsync(owner, $"Vanished {suffix}", "vanished", ("vanished.zip", InventedArchive()));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
            var documentId = (await db.SurveyUploadFiles.AsNoTracking().SingleAsync(f => f.SurveyUploadId == id)).DocumentId;
            var path = await (
                from version in db.DocumentVersions
                join blob in db.StoredFiles on version.Id equals blob.DocumentVersionId
                where version.DocumentId == documentId
                select blob.StoragePath).SingleAsync();
            await store.DeleteAsync(path);
        }

        await Should.ThrowAsync<InvalidOperationException>(RunPipelineAsync(factory, id));

        var status = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        status.GetProperty("status").GetString().ShouldBe("failed");
        status.GetProperty("stage").GetString().ShouldBe("archive");
        status.GetProperty("error").GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.FilesMissing);
    }

    [Fact]
    public async Task With_a_compiler_the_survey_is_built_into_a_project_compiled_and_judged_by_its_log()
    {
        var compiler = new FakeSurveyCompiler();
        using var host = WithCompiler(compiler);
        await AuthHelper.CreateUserAsync(host, GlobalRoles.Editor, $"supipe-c-{suffix}@t.local");
        using var client = await AuthHelper.BearerClientAsync(host, $"supipe-c-{suffix}@t.local");

        var capabilities = await client.GetFromJsonAsync<JsonElement>("/api/v1/survey-uploads/capabilities");
        var advertised = capabilities.GetProperty("compiler");
        advertised.GetProperty("available").GetBoolean().ShouldBeTrue();
        advertised.GetProperty("version").GetString().ShouldBe(FakeSurveyCompiler.FakeVersion);
        advertised.GetProperty("outputs").EnumerateArray().Select(o => o.GetString()).ShouldBe(SurveyOutputs.Catalogue);

        var survey = Fixture("pestera_inventata.th");
        var id = await SendAsync(
            client, $"Compiled {suffix}", "pestera_inventata",
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", survey),
            ("pestera_inventata-1p.th2", Fixture("pestera_inventata-1p.th2")), ("pestera_inventata-1s.th2", Fixture("pestera_inventata-1s.th2")));
        await RunPipelineAsync(host, id);

        var status = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        status.GetProperty("status").GetString().ShouldBe("succeeded", status.ToString());
        status.GetProperty("stage").GetString().ShouldBe("read");
        status.GetProperty("message").GetString().ShouldBe(SurveyPipelineNotes.Compiled(4, 4, sketchesDrawn: true));
        status.GetProperty("compiler").GetProperty("version").GetString().ShouldBe(FakeSurveyCompiler.FakeVersion);
        status.GetProperty("logTail").GetString().ShouldBe("invented tail");
        compiler.Calls.ShouldBe(1);

        // The compiler was handed the survey with TopoDroid's commented sketches and fix made
        // live, the sketches beside it, and a configuration naming the four default outputs.
        var project = compiler.LastProject;
        var compiled = project["th/pestera_inventata.th"].Split('\n').Select(l => l.Trim()).ToList();
        compiled.ShouldContain("input \"pestera_inventata-1p.th2\"");
        compiled.ShouldContain("map m1s -projection extended");
        compiled.ShouldContain(l => l.StartsWith("fix 0 ", StringComparison.Ordinal));
        project.ShouldContainKey("th/pestera_inventata-1p.th2");
        project.ShouldContainKey("th/pestera_inventata-1s.th2");
        project.ShouldContainKey("upload.th");
        var config = project["thconfig.thc"];
        config.ShouldContain("-fmt loch");
        config.ShouldContain("-fmt survex");
        config.ShouldContain("-projection plan -fmt pdf");
        config.ShouldContain("-projection extended -fmt pdf");

        // What was archived is what the device sent, byte for byte.
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var archived = await db.SurveyUploadFiles.AsNoTracking().SingleAsync(f => f.SurveyUploadId == id && f.Name == "pestera_inventata.th");
        archived.Sha256.ShouldBe(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(survey)), StringCompareShould.IgnoreCase);

        // The run's own directory is gone once the run ends.
        Directory.EnumerateDirectories(Path.Combine(filesRoot, "survey-work")).ShouldBeEmpty();

        await ShouldHaveStoredEveryOutputAsync(db, client, id, status);
    }

    /// <summary>
    /// Everything a compile of the invented survey produced, stored where it belongs and named for
    /// the upload's version: the two models, the two drawings, the log with its compilation
    /// record, and the configuration that was compiled.
    /// </summary>
    private static async Task ShouldHaveStoredEveryOutputAsync(SilexGisDbContext db, HttpClient client, Guid id, JsonElement status)
    {
        var upload = await db.SurveyUploads.AsNoTracking().SingleAsync(u => u.Id == id);
        var stamp = SurveyVersionStamp.Of(upload.VersionAt);

        var artefacts = status.GetProperty("artefacts").EnumerateArray().ToList();
        artefacts.Select(a => (a.GetProperty("kind").GetString(), a.GetProperty("name").GetString())).ShouldBe(
            [
                ("3d", $"pestera_inventata-{stamp}.3d"),
                ("lox", $"pestera_inventata-{stamp}.lox"),
                ("plan-pdf", $"pestera_inventata-{stamp}.plan.pdf"),
                ("extended-pdf", $"pestera_inventata-{stamp}.extended.pdf"),
                ("log", $"pestera_inventata-{stamp}.log"),
            ],
            ignoreOrder: true);
        foreach (var artefact in artefacts)
        {
            // Every artefact can be fetched by the address it is listed with.
            var bytes = await client.GetByteArrayAsync(artefact.GetProperty("contentUrl").GetString());
            bytes.LongLength.ShouldBe(artefact.GetProperty("sizeBytes").GetInt64());
        }

        // The inputs list keeps to what the device sent and what the run was compiled from.
        status.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("name").GetString()).ShouldBe(
            [
                "pestera_inventata.zip", "pestera_inventata.th", "pestera_inventata-1p.th2", "pestera_inventata-1s.th2",
                $"pestera_inventata-{stamp}.thconfig", $"pestera_inventata-{stamp}.wrapper.th",
            ],
            ignoreOrder: true);

        // The Therion model: the survey's and the upload's, and — the upload having made the cave,
        // which has no other model — the cave's current one, placed in the coordinate system the
        // compiler wrote it in, and queued to be read.
        var models = await db.SurveyModels.AsNoTracking().Where(m => m.SurveyUploadId == id).ToListAsync();
        var lox = models.Where(m => m.Format == SurveyModelFormat.Lox).ShouldHaveSingleItem();
        lox.IsCurrent.ShouldBe(upload.CreatedCave);
        upload.CreatedCave.ShouldBeTrue();
        lox.Status.ShouldBe(SurveyModelStatus.Pending);
        lox.SourceEpsg.ShouldBe(32635);
        lox.CaveSurveyId.ShouldBe(upload.CaveSurveyId);
        lox.CaveFeatureId.ShouldBe(upload.CaveFeatureId);
        lox.SurveyedAt.ShouldBe(upload.SurveyDate);
        artefacts.Single(a => a.GetProperty("kind").GetString() == "lox").GetProperty("modelStatus").GetString().ShouldBe("pending");

        // The Survex model is kept for download and the viewer, and not read; the line plot of
        // record is the Therion one, so the mark is not its.
        var survex = models.Where(m => m.Format == SurveyModelFormat.Survex3d).ShouldHaveSingleItem();
        survex.IsCurrent.ShouldBeFalse();
        survex.Status.ShouldBe(SurveyModelStatus.Ready);

        var readings = (await db.ProcessingJobs.AsNoTracking().Where(j => j.Kind == ProcessingJobKinds.SurveyGraph).ToListAsync())
            .Select(j => JsonSerializer.Deserialize<SurveyGraphPayload>(j.Payload, JsonSerializerOptions.Web)!.SurveyModelId)
            .ToList();
        readings.ShouldContain(lox.Id);
        readings.ShouldNotContain(survex.Id);

        // The log is an archived source with its compilation record, linked to the model the same
        // run produced, and the record's reading is queued.
        var sources = await db.SurveySources.AsNoTracking().Where(s => s.SurveyUploadId == id).ToListAsync();
        var log = sources.Where(s => s.Kind == SurveySourceKind.TherionLog).ShouldHaveSingleItem();
        var compilation = await db.SurveyCompilations.AsNoTracking().SingleAsync(c => c.SurveySourceId == log.Id);
        compilation.SurveyModelId.ShouldBe(lox.Id);
        (await db.ProcessingJobs.AsNoTracking().Where(j => j.Kind == ProcessingJobKinds.SurveyCompilation).ToListAsync())
            .ShouldContain(j => JsonSerializer.Deserialize<SurveyCompilationPayload>(j.Payload, JsonSerializerOptions.Web)!.SurveyCompilationId == compilation.Id);
        sources.ShouldContain(s => s.Kind == SurveySourceKind.TherionConfig && s.Name == $"pestera_inventata-{stamp}.thconfig");

        // The drawings are documents attached to the cave, tagged as survey outputs, in the
        // upload's batch, titled with the version's date.
        var drawings = artefacts.Where(a => a.GetProperty("kind").GetString()!.EndsWith("-pdf", StringComparison.Ordinal))
            .Select(a => a.GetProperty("documentId").GetGuid()).ToList();
        drawings.Count.ShouldBe(2);
        var tag = await db.Tags.AsNoTracking().SingleAsync(t => t.Slug == SurveyUploadArtefactStore.OutputTagName);
        foreach (var documentId in drawings)
        {
            var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == documentId);
            document.UploadBatchId.ShouldBe(upload.UploadBatchId);
            document.Title.ShouldContain(SurveyVersionStamp.DocumentTitle("", upload.VersionAt).Trim());
            var fileId = await (
                from version in db.DocumentVersions
                join blob in db.StoredFiles on version.Id equals blob.DocumentVersionId
                where version.DocumentId == documentId && version.IsCurrent
                select blob.Id).SingleAsync();
            (await db.Attachments.AsNoTracking().AnyAsync(a => a.FileId == fileId && a.FeatureId == upload.CaveFeatureId)).ShouldBeTrue();
            (await db.Taggings.AsNoTracking().AnyAsync(t => t.TagId == tag.Id && t.EntityType == AttachedEntityType.StoredFile && t.EntityId == fileId))
                .ShouldBeTrue();
        }

        // Every document the run stored is in the upload's batch, so undoing the upload reaches it.
        var stored = await db.SurveyUploadFiles.AsNoTracking().Where(f => f.SurveyUploadId == id && f.DocumentId != null)
            .Select(f => f.DocumentId!.Value).ToListAsync();
        (await db.Documents.AsNoTracking().CountAsync(d => stored.Contains(d.Id) && d.UploadBatchId == upload.UploadBatchId))
            .ShouldBe(stored.Count);
    }

    [Fact]
    public async Task A_rerun_does_not_put_back_an_entrance_somebody_deleted()
    {
        var id = await SendAsync(owner, $"Deleted Entrance {suffix}", "pestera_inventata", ("pestera_inventata.zip", InventedArchive()));
        await RunPipelineAsync(factory, id);
        var caveId = (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}"))
            .GetProperty("cave").GetProperty("id").GetGuid();

        // Somebody removes the entrance on the web, because the position must not be recorded —
        // through the same writes the entrance route makes.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var writes = scope.ServiceProvider.GetRequiredService<SilexGis.Infrastructure.Features.FeatureWriteService>();
            var entranceId = await db.CaveEntrances.AsNoTracking().Where(e => e.CaveFeatureId == caveId).Select(e => e.Id).SingleAsync();
            await writes.SoftDeleteAsync(entranceId);
            await writes.SyncCaveMirrorAsync(caveId);
            await db.SaveChangesAsync();
        }

        (await owner.PostAsJsonAsync($"/api/v1/survey-uploads/{id}/rerun", new { pipeline = new { compile = false } }))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await RunPipelineAsync(factory, id);

        (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}")).GetProperty("status").GetString().ShouldBe("succeeded");
        await using var check = factory.Services.CreateAsyncScope();
        var read = check.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await read.CaveEntrances.AsNoTracking().CountAsync(e => e.CaveFeatureId == caveId)).ShouldBe(0);
        (await read.CaveEntrances.AsNoTracking().IgnoreQueryFilters().CountAsync(e => e.CaveFeatureId == caveId)).ShouldBe(1);
    }

    [Fact]
    public async Task Two_completions_of_one_upload_at_once_queue_one_run_and_both_are_answered_with_it()
    {
        (string, byte[])[] files = [("pestera_inventata.zip", InventedArchive())];
        var id = await OpenAsync(owner, $"Twice {suffix}", "pestera_inventata", files);
        (await PutAsync(owner, id, "pestera_inventata.zip", files[0].Item2)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // A device that timed out on its first completion and sent it again while the first was
        // still being saved: both read the upload as still receiving.
        HttpResponseMessage[] answers;
        await using (var stall = await RowStall.HoldAsync(factory, "survey_uploads", id))
        {
            var first = owner.PostAsync($"/api/v1/survey-uploads/{id}/complete", null);
            var second = owner.PostAsync($"/api/v1/survey-uploads/{id}/complete", null);
            var both = Task.WhenAll(first, second);
            await stall.WaitForWaitersAsync(2, both);
            await stall.ReleaseAsync();
            answers = await both;
        }

        foreach (var answer in answers)
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Accepted, await answer.Content.ReadAsStringAsync());
            (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString().ShouldBe("queued");
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await db.ProcessingJobs.AsNoTracking().Where(j => j.Kind == ProcessingJobKinds.SurveyUploadPipeline).ToListAsync())
            .Count(j => JsonSerializer.Deserialize<SurveyUploadPipelinePayload>(j.Payload, JsonSerializerOptions.Web)!.SurveyUploadId == id)
            .ShouldBe(1);
        // The installation and the account both leave result links on, so the completion mints
        // one: exactly one, however many completions arrived together.
        (await db.SurveyUploads.AsNoTracking().SingleAsync(u => u.Id == id)).PublicLinkRefusal.ShouldBeNull();
        (await db.SurveyUploadPublicLinks.AsNoTracking().CountAsync(l => l.SurveyUploadId == id && l.RevokedAt == null))
            .ShouldBe(1);
    }

    [Fact]
    public async Task An_abandon_that_arrives_while_a_completion_is_saving_leaves_the_upload_queued()
    {
        (string, byte[])[] files = [("pestera_inventata.zip", InventedArchive())];
        var id = await OpenAsync(owner, $"Abandon race {suffix}", "pestera_inventata", files);
        (await PutAsync(owner, id, "pestera_inventata.zip", files[0].Item2)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The completion holds the row first; the abandon read the upload as receiving too, and
        // reaches the row while the completion is still inside its transaction.
        HttpResponseMessage completed;
        HttpResponseMessage abandoned;
        await using (var stall = await RowStall.HoldAsync(factory, "survey_uploads", id))
        {
            var completing = owner.PostAsync($"/api/v1/survey-uploads/{id}/complete", null);
            await stall.WaitForWaitersAsync(1, completing);
            var abandoning = owner.DeleteAsync($"/api/v1/survey-uploads/{id}");
            var both = Task.WhenAll(completing, abandoning);
            await stall.WaitForWaitersAsync(2, both);
            await stall.ReleaseAsync();
            (completed, abandoned) = (await completing, await abandoning);
        }

        completed.StatusCode.ShouldBe(HttpStatusCode.Accepted, await completed.Content.ReadAsStringAsync());
        abandoned.StatusCode.ShouldBe(HttpStatusCode.Conflict, await abandoned.Content.ReadAsStringAsync());
        (await abandoned.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()
            .ShouldBe(SurveyUploadEndpoints.NotReceivingCode);
        await ShouldBeQueuedOnceAsync(id);
    }

    /// <remarks>
    /// The completion decides "expired" on the application's clock and the sweep on the system
    /// clock, so the host here runs on a clock that stands still: the session ends a millisecond
    /// after that clock's moment, which the completion never reaches and the sweep has already
    /// passed. No wall-clock wait, so a slow machine cannot turn the completion itself into an
    /// expired one.
    /// </remarks>
    [Fact]
    public async Task The_expiry_sweep_leaves_alone_an_upload_a_completion_queued_while_it_ran()
    {
        var clock = new TestTimeProvider(DateTimeOffset.UtcNow);
        using var host = new SilexGisApiFactory(
            postgres.ConnectionString,
            Settings(filesRoot),
            services =>
            {
                JobWorkers.RemoveFrom(services);
                services.AddSingleton<TimeProvider>(clock);
            });
        await AuthHelper.CreateUserAsync(host, GlobalRoles.Editor, $"supipe-expiry-{suffix}@t.local");
        using var client = await AuthHelper.BearerClientAsync(host, $"supipe-expiry-{suffix}@t.local");

        (string, byte[])[] files = [("pestera_inventata.zip", InventedArchive())];
        var id = await OpenAsync(client, $"Expiry race {suffix}", "pestera_inventata", files);
        (await PutAsync(client, id, "pestera_inventata.zip", files[0].Item2)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var expiresAt = clock.GetUtcNow().AddMilliseconds(1);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.SurveyUploads.Where(u => u.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.ExpiresAt, expiresAt))).ShouldBe(1);
        }

        DateTimeOffset.UtcNow.ShouldBeGreaterThan(expiresAt, "the sweep must read the session as run out");

        // The device completes just before the session runs out; the sweep that passes just after
        // it ran out still reads the upload as receiving.
        HttpResponseMessage completed;
        await using (var stall = await RowStall.HoldAsync(host, "survey_uploads", id))
        {
            var completing = client.PostAsync($"/api/v1/survey-uploads/{id}/complete", null);
            await stall.WaitForWaitersAsync(1, completing);
            var sweeping = SweepAsync(host);
            var both = Task.WhenAll(completing, sweeping);
            await stall.WaitForWaitersAsync(2, both);
            await stall.ReleaseAsync();
            await both;
            completed = await completing;
        }

        completed.StatusCode.ShouldBe(HttpStatusCode.Accepted, await completed.Content.ReadAsStringAsync());
        (await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}"))
            .GetProperty("status").GetString().ShouldBe("queued");
        await using var check = host.Services.CreateAsyncScope();
        var read = check.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await read.ProcessingJobs.AsNoTracking().Where(j => j.Kind == ProcessingJobKinds.SurveyUploadPipeline).ToListAsync())
            .Count(j => JsonSerializer.Deserialize<SurveyUploadPipelinePayload>(j.Payload, JsonSerializerOptions.Web)!.SurveyUploadId == id)
            .ShouldBe(1);
    }

    /// <summary>The upload is queued, as the completion left it, with the one run it queued.</summary>
    private async Task ShouldBeQueuedOnceAsync(Guid id)
    {
        (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}"))
            .GetProperty("status").GetString().ShouldBe("queued");
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await db.ProcessingJobs.AsNoTracking().Where(j => j.Kind == ProcessingJobKinds.SurveyUploadPipeline).ToListAsync())
            .Count(j => JsonSerializer.Deserialize<SurveyUploadPipelinePayload>(j.Payload, JsonSerializerOptions.Web)!.SurveyUploadId == id)
            .ShouldBe(1);
    }

    [Fact]
    public async Task An_output_whose_rows_cannot_be_saved_leaves_no_file_behind_in_the_store()
    {
        var refusing = new RefuseSavingAPdf();
        using var host = new SilexGisApiFactory(
            postgres.ConnectionString,
            Settings(filesRoot),
            services =>
            {
                JobWorkers.RemoveFrom(services);
                services.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(new FakeSurveyCompiler()));
                services.ConfigureDbContext<SilexGisDbContext>(options => options.AddInterceptors(refusing));
            });
        await AuthHelper.CreateUserAsync(host, GlobalRoles.Editor, $"supipe-orphan-{suffix}@t.local");
        using var client = await AuthHelper.BearerClientAsync(host, $"supipe-orphan-{suffix}@t.local");

        var id = await SendAsync(client, $"Orphan {suffix}", "pestera_inventata",
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", Fixture("pestera_inventata.th")),
            ("pestera_inventata-1p.th2", Fixture("pestera_inventata-1p.th2")));
        await RunPipelineAsync(host, id);

        // The run carries on past the one output it could not record, as it is meant to; the bytes
        // that output had already put into the store go with its rows.
        var status = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        status.GetProperty("status").GetString().ShouldBe("succeeded", status.ToString());
        refusing.Refused.ShouldNotBeEmpty();
        foreach (var path in refusing.Refused)
        {
            System.IO.File.Exists(Path.Combine(filesRoot, path)).ShouldBeFalse(path);
        }

        // The outputs that were recorded keep their bytes.
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var kept = await (
            from f in db.SurveyUploadFiles.AsNoTracking()
            join v in db.DocumentVersions.AsNoTracking() on f.DocumentId equals v.DocumentId
            join stored in db.StoredFiles.AsNoTracking() on v.Id equals stored.DocumentVersionId
            where f.SurveyUploadId == id && f.Role == SurveyUploadFileRole.Output
            select stored.StoragePath).ToListAsync();
        kept.ShouldNotBeEmpty();
        kept.ShouldAllBe(p => System.IO.File.Exists(Path.Combine(filesRoot, p)));
    }

    [Fact]
    public async Task A_compile_whose_progress_cannot_be_written_is_stopped_and_has_ended_before_its_turn_is_given_back()
    {
        var compiler = new CompilerThatRunsUntilStopped();
        var refusing = new RefuseCompileProgress();
        using var host = new SilexGisApiFactory(
            postgres.ConnectionString,
            Settings(filesRoot),
            services =>
            {
                JobWorkers.RemoveFrom(services);
                services.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(compiler));
                services.ConfigureDbContext<SilexGisDbContext>(options => options.AddInterceptors(refusing));
            });
        try
        {
            await AuthHelper.CreateUserAsync(host, GlobalRoles.Editor, $"supipe-turn-{suffix}@t.local");
            using var client = await AuthHelper.BearerClientAsync(host, $"supipe-turn-{suffix}@t.local");
            var id = await SendAsync(client, $"Turn {suffix}", "pestera_inventata",
                ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", Fixture("pestera_inventata.th")),
                ("pestera_inventata-1p.th2", Fixture("pestera_inventata-1p.th2")));

            await Should.ThrowAsync<InvalidOperationException>(() => RunPipelineAsync(host, id));

            // The write of the compile's progress failed while the compile ran. The compile was told
            // to stop and had ended by the time the run gave its turn back: a compile still running
            // with its turn returned would be a second compile beside the next one at one turn.
            refusing.Refused.ShouldBeTrue();
            compiler.Stopped.ShouldBeTrue("the compile was never told to stop");
            compiler.Running.ShouldBe(0, "the compile was still running after its run had ended");
            host.Services.GetRequiredService<CompileTurns>().InUse.ShouldBe(0);
            (await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}")).GetProperty("status").GetString().ShouldBe("failed");
        }
        finally
        {
            compiler.Release();
        }
    }

    /// <summary>
    /// A compiler that reports how far it got, then runs until it is told to stop or the test lets it
    /// go; it counts the compiles still running and remembers whether one was stopped.
    /// </summary>
    private sealed class CompilerThatRunsUntilStopped : ISurveyCompiler
    {
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int running;
        private int stopped;

        public bool IsAvailable => true;

        public string? Version => FakeSurveyCompiler.FakeVersion;

        public int Running => Volatile.Read(ref running);

        public bool Stopped => Volatile.Read(ref stopped) == 1;

        public void Release() => released.TrySetResult();

        public async Task<SurveyCompileResult> CompileAsync(
            SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            Interlocked.Increment(ref running);
            try
            {
                progress.Report(new SurveyCompileProgress("reading the survey", 10));
                await released.Task.WaitAsync(ct);
                throw new InvalidOperationException("Let go by the test without having compiled.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Volatile.Write(ref stopped, 1);
                throw;
            }
            finally
            {
                Interlocked.Decrement(ref running);
            }
        }
    }

    /// <summary>Fails the write of a compile's progress as it runs, as a database that went away would.</summary>
    private sealed class RefuseCompileProgress : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        private int refused;

        public bool Refused => Volatile.Read(ref refused) == 1;

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.Parameters.Cast<System.Data.Common.DbParameter>().Any(p => p.Value is string s && s.StartsWith("Compiling with Therion: ", StringComparison.Ordinal)))
            {
                Volatile.Write(ref refused, 1);
                throw new InvalidOperationException("Refused by the test, as a database that went away would.");
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    /// <summary>Fails every save that would record a stored PDF, and remembers where its bytes were put.</summary>
    private sealed class RefuseSavingAPdf : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public List<string> Refused { get; } = [];

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var pdf = eventData.Context?.ChangeTracker.Entries<StoredFile>()
                .FirstOrDefault(e => e.State == EntityState.Added && e.Entity.OriginalName.EndsWith(".pdf", StringComparison.Ordinal));
            if (pdf is not null)
            {
                lock (Refused)
                {
                    Refused.Add(pdf.Entity.StoragePath);
                }

                throw new DbUpdateException("Refused by the test, as a failing constraint would.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task A_rerun_revises_its_own_outputs_and_a_second_version_is_kept_beside_the_first_until_the_sweep_is_told_to_prune()
    {
        using var host = WithCompiler(new FakeSurveyCompiler());
        await AuthHelper.CreateUserAsync(host, GlobalRoles.Editor, $"supipe-v-{suffix}@t.local");
        using var client = await AuthHelper.BearerClientAsync(host, $"supipe-v-{suffix}@t.local");
        (string, byte[])[] files =
        [
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", Fixture("pestera_inventata.th")),
            ("pestera_inventata-1p.th2", Fixture("pestera_inventata-1p.th2")),
        ];

        var first = await SendAsync(client, $"Versions {suffix}", "pestera_inventata", files);
        await RunPipelineAsync(host, first);
        var firstStatus = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{first}");
        firstStatus.GetProperty("status").GetString().ShouldBe("succeeded", firstStatus.ToString());
        var surveyId = firstStatus.GetProperty("caveSurvey").GetProperty("id").GetGuid();
        var caveId = firstStatus.GetProperty("cave").GetProperty("id").GetGuid();
        var firstNames = Names(firstStatus);
        firstNames.Count.ShouldBe(5);

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var lox = await db.SurveyModels.AsNoTracking().SingleAsync(m => m.SurveyUploadId == first && m.Format == SurveyModelFormat.Lox);
        var rows = await db.SurveyUploadFiles.AsNoTracking().CountAsync(f => f.SurveyUploadId == first);

        // The model's first reading has finished: it holds stations, so it says it is ready. The
        // invented compiler's file is not a real line plot, so the reading is stood in for by its
        // outcome rather than run.
        var firstReading = (await db.ProcessingJobs.AsNoTracking().Where(j => j.Kind == ProcessingJobKinds.SurveyGraph).ToListAsync())
            .Single(j => JsonSerializer.Deserialize<SurveyGraphPayload>(j.Payload, JsonSerializerOptions.Web)!.SurveyModelId == lox.Id).Id;
        await db.ProcessingJobs.Where(j => j.Id == firstReading)
            .ExecuteUpdateAsync(u => u.SetProperty(j => j.Status, ProcessingJobStatus.Succeeded));
        await db.SurveyModels.Where(m => m.Id == lox.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.Status, SurveyModelStatus.Ready));

        // Run again with a compiler that writes something else: the same files under the same
        // names get a new revision each, and the model reads its new file — nothing is stored twice.
        using var corrected = WithCompiler(new FakeSurveyCompiler { Word = "corrected" });
        (await client.PostAsync($"/api/v1/survey-uploads/{first}/rerun", null)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await RunPipelineAsync(corrected, first);
        var rerun = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{first}");
        rerun.GetProperty("status").GetString().ShouldBe("succeeded", rerun.ToString());
        Names(rerun).ShouldBe(firstNames, ignoreOrder: true);
        (await db.SurveyUploadFiles.AsNoTracking().CountAsync(f => f.SurveyUploadId == first)).ShouldBe(rows);
        var revised = await db.SurveyModels.AsNoTracking().Where(m => m.SurveyUploadId == first).ToListAsync();
        revised.Count.ShouldBe(2);
        var revisedLox = revised.Single(m => m.Id == lox.Id);
        revisedLox.FileId.ShouldNotBe(lox.FileId);
        // A model that holds a reading keeps saying so while its new file is read: its rows stay
        // true until the next reading replaces them. The new reading is told by the job queued.
        revisedLox.Status.ShouldBe(SurveyModelStatus.Ready);
        (await SurveyModelReading.OutstandingAsync(db, CancellationToken.None)).ShouldContain(lox.Id);
        var plan = rerun.GetProperty("artefacts").EnumerateArray().Single(a => a.GetProperty("kind").GetString() == "plan-pdf");
        (await client.GetStringAsync(plan.GetProperty("contentUrl").GetString())).ShouldStartWith("corrected ");
        (await db.DocumentVersions.AsNoTracking().CountAsync(v => v.DocumentId == plan.GetProperty("documentId").GetGuid())).ShouldBe(2);
        (await db.SurveyCompilations.AsNoTracking().CountAsync(c => c.SurveyModelId == lox.Id)).ShouldBe(1);

        // A second version, sent to the survey by the id the server answered: same cave, same
        // survey, its own names, and the first version's outputs kept.
        var second = await SendToSurveyAsync(client, surveyId, files);
        await RunPipelineAsync(host, second);
        var secondStatus = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{second}");
        secondStatus.GetProperty("status").GetString().ShouldBe("succeeded", secondStatus.ToString());
        secondStatus.GetProperty("cave").GetProperty("id").GetGuid().ShouldBe(caveId);
        secondStatus.GetProperty("caveCreated").GetBoolean().ShouldBeFalse();
        var secondNames = Names(secondStatus);
        secondNames.Count.ShouldBe(5);
        secondNames.Intersect(firstNames).ShouldBeEmpty();

        // Both versions' status answers the same for what the older one holds: its five outputs,
        // under the size the installation warns at, every version kept.
        var held = rerun.GetProperty("artefacts").EnumerateArray().Sum(a => a.GetProperty("sizeBytes").GetInt64());
        foreach (var version in new[] { secondStatus, await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{first}") })
        {
            var older = version.GetProperty("olderVersions");
            older.GetProperty("count").GetInt32().ShouldBe(1);
            older.GetProperty("sizeBytes").GetInt64().ShouldBe(held);
            older.GetProperty("warn").GetBoolean().ShouldBeFalse();
            older.GetProperty("warnBytes").GetInt64().ShouldBe(500L * 1024 * 1024);
            older.GetProperty("keepVersions").GetInt32().ShouldBe(0);
        }

        // Past the warning size, it warns. The figure is the stored size of the current revision.
        var planFile = await (
            from f in db.SurveyUploadFiles.AsNoTracking()
            join v in db.DocumentVersions.AsNoTracking() on f.DocumentId equals v.DocumentId
            join stored in db.StoredFiles.AsNoTracking() on v.Id equals stored.DocumentVersionId
            where f.SurveyUploadId == first && f.Output == "plan-pdf" && v.IsCurrent && stored.ConvertedFromFileId == null
            select stored.Id).SingleAsync();
        var planSize = rerun.GetProperty("artefacts").EnumerateArray().Single(a => a.GetProperty("kind").GetString() == "plan-pdf").GetProperty("sizeBytes").GetInt64();
        await db.StoredFiles.Where(f => f.Id == planFile).ExecuteUpdateAsync(u => u.SetProperty(f => f.SizeBytes, 600L * 1024 * 1024));
        var warned = (await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{second}")).GetProperty("olderVersions");
        warned.GetProperty("warn").GetBoolean().ShouldBeTrue();
        warned.GetProperty("sizeBytes").GetInt64().ShouldBe(held - planSize + 600L * 1024 * 1024);
        await db.StoredFiles.Where(f => f.Id == planFile).ExecuteUpdateAsync(u => u.SetProperty(f => f.SizeBytes, planSize));

        var listed = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads?caveSurveyId={surveyId}");
        listed.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ShouldBe([second, first]);
        (await db.SurveyModels.AsNoTracking().CountAsync(m => m.CaveSurveyId == surveyId)).ShouldBe(4);
        // The first version's model is the shape of the cave that version made; a later version of
        // the same survey does not take the mark from it — that is somebody's choice on the web.
        (await db.SurveyModels.AsNoTracking().Where(m => m.CaveFeatureId == caveId && m.IsCurrent).Select(m => m.Id).ToListAsync())
            .ShouldBe([lox.Id]);
        (await db.CaveEntrances.AsNoTracking().CountAsync(e => e.CaveFeatureId == caveId)).ShouldBe(1);

        // The default keeps every version's outputs: a sweep prunes nothing.
        await SweepAsync(host);
        Names(await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{first}")).Count.ShouldBe(5);

        // An installation keeping the newest version's outputs only prunes the first version's,
        // and keeps what it was compiled from, so it can be compiled again — and the model that is
        // the cave's current one, which pruning never takes from a cave.
        using var keeping = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>(Settings(filesRoot)) { ["SurveyUploads:KeepArtefactVersions"] = "1" },
            JobWorkers.RemoveFrom);
        await SweepAsync(keeping);
        var pruned = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{first}");
        pruned.GetProperty("artefacts").EnumerateArray().Select(a => a.GetProperty("kind").GetString()).ShouldBe(["lox"]);
        var kept = pruned.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("name").GetString()!).ToList();
        kept.Count.ShouldBe(5);
        kept.ShouldContain("pestera_inventata.zip");
        kept.ShouldContain(n => n.EndsWith(".thconfig", StringComparison.Ordinal));
        (await db.SurveyModels.AsNoTracking().Where(m => m.SurveyUploadId == first).Select(m => m.Id).ToListAsync()).ShouldBe([lox.Id]);
        (await db.SurveySources.AsNoTracking().CountAsync(s => s.SurveyUploadId == first && s.Kind == SurveySourceKind.TherionLog)).ShouldBe(0);
        (await db.SurveySources.AsNoTracking().CountAsync(s => s.SurveyUploadId == first && s.Kind == SurveySourceKind.TherionConfig)).ShouldBe(1);
        Names(await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{second}")).ShouldBe(secondNames, ignoreOrder: true);
    }

    [Fact]
    public async Task A_newer_version_that_failed_to_compile_does_not_get_an_older_ones_outputs_pruned()
    {
        using var host = WithCompiler(new FakeSurveyCompiler());
        await AuthHelper.CreateUserAsync(host, GlobalRoles.Editor, $"supipe-kf-{suffix}@t.local");
        using var client = await AuthHelper.BearerClientAsync(host, $"supipe-kf-{suffix}@t.local");
        (string, byte[])[] files =
        [
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", Fixture("pestera_inventata.th")),
        ];

        var first = await SendAsync(client, $"Kept {suffix}", "pestera_inventata", files);
        await RunPipelineAsync(host, first);
        var firstStatus = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{first}");
        var stored = Names(firstStatus).Count;
        stored.ShouldBeGreaterThan(1);

        // The next version fails to compile: it keeps its log, and nothing it produced.
        using var failing = WithCompiler(new FakeSurveyCompiler(logSaysFailed: true));
        var second = await SendToSurveyAsync(client, firstStatus.GetProperty("caveSurvey").GetProperty("id").GetGuid(), files);
        await Should.ThrowAsync<InvalidOperationException>(RunPipelineAsync(failing, second));
        Names(await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{second}")).Count.ShouldBe(1);

        using var keeping = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>(Settings(filesRoot)) { ["SurveyUploads:KeepArtefactVersions"] = "1" },
            JobWorkers.RemoveFrom);
        await SweepAsync(keeping);
        Names(await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{first}")).Count.ShouldBe(stored);
    }

    [Fact]
    public async Task Every_output_of_the_catalogue_is_stored_as_what_it_is_under_its_versioned_name()
    {
        using var host = WithCompiler(new FakeSurveyCompiler());
        await AuthHelper.CreateUserAsync(host, GlobalRoles.Editor, $"supipe-all-{suffix}@t.local");
        using var client = await AuthHelper.BearerClientAsync(host, $"supipe-all-{suffix}@t.local");
        (string, byte[])[] files =
        [
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", Fixture("pestera_inventata.th")),
            ("pestera_inventata-1p.th2", Fixture("pestera_inventata-1p.th2")),
        ];

        var id = await OpenAsync(
            client, $"Toate {suffix}", "pestera_inventata", null, files, pipeline: new { outputs = SurveyOutputs.Catalogue });
        foreach (var (name, bytes) in files)
        {
            (await PutAsync(client, id, name, bytes)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await client.PostAsync($"/api/v1/survey-uploads/{id}/complete", null)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await RunPipelineAsync(host, id);

        var status = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        status.GetProperty("status").GetString().ShouldBe("succeeded", status.ToString());
        var version = status.GetProperty("version").GetDateTimeOffset();
        var artefacts = status.GetProperty("artefacts").EnumerateArray().ToList();
        artefacts.Select(a => a.GetProperty("kind").GetString()).ShouldBe(
            [.. SurveyOutputs.Catalogue, SurveyUploadArtefacts.LogKind], ignoreOrder: true);

        foreach (var artefact in artefacts)
        {
            var output = artefact.GetProperty("kind").GetString()!;
            var name = artefact.GetProperty("name").GetString()!;
            var (model, document, source) = (
                artefact.GetProperty("surveyModelId").ValueKind == JsonValueKind.String,
                artefact.GetProperty("documentId").ValueKind == JsonValueKind.String,
                artefact.GetProperty("sourceId").ValueKind == JsonValueKind.String);
            if (output == SurveyUploadArtefacts.LogKind)
            {
                name.ShouldBe(SurveyUploadArtefacts.LogFileName("pestera_inventata", version));
                (model, document, source).ShouldBe((false, false, true), output);
            }
            else
            {
                var kind = SurveyUploadArtefacts.KindOf(output).ShouldNotBeNull();
                name.ShouldBe(SurveyUploadArtefacts.FileName("pestera_inventata", version, kind));
                (model, document, source).ShouldBe(
                    kind.Storage == SurveyArtefactStorage.Document ? (false, true, false) : (true, false, false), output);
            }

            var bytes = await client.GetByteArrayAsync(artefact.GetProperty("contentUrl").GetString());
            bytes.LongLength.ShouldBe(artefact.GetProperty("sizeBytes").GetInt64(), output);
        }

        // Two models, eleven documents — every one attached to the cave and tagged — and the
        // Therion model the current one of the cave the upload made.
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await db.SurveyModels.AsNoTracking().Where(m => m.SurveyUploadId == id && m.IsCurrent).Select(m => m.Format).ToListAsync())
            .ShouldBe([SurveyModelFormat.Lox]);
        var tag = await db.Tags.AsNoTracking().SingleAsync(t => t.Slug == SurveyUploadArtefactStore.OutputTagName);
        var documentIds = artefacts.Where(a => a.GetProperty("documentId").ValueKind == JsonValueKind.String)
            .Select(a => a.GetProperty("documentId").GetGuid()).ToList();
        documentIds.Count.ShouldBe(SurveyOutputs.Catalogue.Count - 2);
        var fileIds = await (
            from v in db.DocumentVersions
            join blob in db.StoredFiles on v.Id equals blob.DocumentVersionId
            where documentIds.Contains(v.DocumentId) && v.IsCurrent
            select blob.Id).ToListAsync();
        (await db.Attachments.AsNoTracking().CountAsync(a => fileIds.Contains(a.FileId))).ShouldBe(documentIds.Count);
        (await db.Taggings.AsNoTracking().CountAsync(t => t.TagId == tag.Id && t.EntityId != null && fileIds.Contains(t.EntityId.Value)))
            .ShouldBe(documentIds.Count);
    }

    private static List<string> Names(JsonElement status) =>
        [.. status.GetProperty("artefacts").EnumerateArray().Select(a => a.GetProperty("name").GetString()!)];

    [Fact]
    public async Task A_run_the_queue_gives_up_on_fails_the_upload_where_it_had_got_to_and_tells_the_uploader()
    {
        var id = await SendAsync(owner, $"Lost run {suffix}", "pestera_inventata", ("pestera_inventata.zip", InventedArchive()));
        var jobId = await PipelineJobOfAsync(factory, id);

        // The run got as far as reading the archive, and the process running it died there, on the
        // last attempt the queue allows.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await SurveyUploadWrites.StartAsync(db, id, CancellationToken.None)).ShouldBeTrue();
            await SurveyUploadWrites.ProgressAsync(db, id, SurveyUploadStage.Unpack, 7, "Reading the survey archive.", CancellationToken.None);
        }

        await StaleJobSweep.LoseOnLastAttemptAsync(factory.Services, jobId);
        await StaleJobSweep.SweepAsync(factory.Services, ProcessingJobKinds.SurveyUploadPipeline);

        var status = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        status.GetProperty("status").GetString().ShouldBe("failed");
        status.GetProperty("stage").GetString().ShouldBe("unpack");
        status.GetProperty("progress").GetInt32().ShouldBe(7);
        status.GetProperty("message").ValueKind.ShouldBe(JsonValueKind.Null);
        status.GetProperty("error").GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.Unexpected);
        status.GetProperty("error").GetProperty("message").GetString().ShouldBe(SurveyUploadPipelineHandler.GivenUpMessage);
        status.GetProperty("finishedAt").ValueKind.ShouldBe(JsonValueKind.String);
        (await FailureNoticesOfAsync(factory, id)).ShouldBe(1);

        // Closed, so it can be run again.
        (await owner.PostAsJsonAsync($"/api/v1/survey-uploads/{id}/rerun", new { pipeline = new { compile = false } }))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task A_given_up_run_writes_nothing_over_an_upload_that_has_already_finished()
    {
        var id = await SendAsync(owner, $"Finished run {suffix}", "pestera_inventata", ("pestera_inventata.zip", InventedArchive()));
        var jobId = await PipelineJobOfAsync(factory, id);
        await RunPipelineAsync(factory, id);
        var before = await FailureNoticesOfAsync(factory, id);

        // The job row is taken back after the run had already written its verdict on the upload.
        await StaleJobSweep.LoseOnLastAttemptAsync(factory.Services, jobId);
        await StaleJobSweep.SweepAsync(factory.Services, ProcessingJobKinds.SurveyUploadPipeline);

        var status = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        status.GetProperty("status").GetString().ShouldBe("succeeded");
        status.GetProperty("error").ValueKind.ShouldBe(JsonValueKind.Null);
        (await FailureNoticesOfAsync(factory, id)).ShouldBe(before);
    }

    [Fact]
    public async Task A_given_up_run_leaves_alone_the_run_asked_for_after_it()
    {
        var id = await SendAsync(owner, $"Rerun after loss {suffix}", "pestera_inventata", ("pestera_inventata.zip", InventedArchive()));
        var lost = await PipelineJobOfAsync(factory, id);
        await RunPipelineAsync(factory, id);

        // The run wrote its verdict and its process died before the job row was closed; the
        // uploader, seeing a finished upload, asked for it to be run again.
        await StaleJobSweep.LoseOnLastAttemptAsync(factory.Services, lost);
        (await owner.PostAsJsonAsync($"/api/v1/survey-uploads/{id}/rerun", new { pipeline = new { compile = false } }))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var before = await FailureNoticesOfAsync(factory, id);

        await StaleJobSweep.SweepAsync(factory.Services, ProcessingJobKinds.SurveyUploadPipeline);

        // The upload is still waiting for the run that was asked for, nobody is told it failed,
        // and that run then runs.
        var waiting = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        waiting.GetProperty("status").GetString().ShouldBe("queued", waiting.ToString());
        waiting.GetProperty("error").ValueKind.ShouldBe(JsonValueKind.Null);
        (await FailureNoticesOfAsync(factory, id)).ShouldBe(before);

        await RunPipelineAsync(factory, id);
        (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}"))
            .GetProperty("status").GetString().ShouldBe("succeeded");
    }

    /// <summary>The one pipeline job the upload's completion queued, whatever state it is in now.</summary>
    private static async Task<long> PipelineJobOfAsync(SilexGisApiFactory host, Guid uploadId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var jobs = await db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == ProcessingJobKinds.SurveyUploadPipeline)
            .ToListAsync();
        return jobs.Single(j =>
            JsonSerializer.Deserialize<SurveyUploadPipelinePayload>(j.Payload, JsonSerializerOptions.Web)!.SurveyUploadId == uploadId).Id;
    }

    /// <summary>How many "your survey upload failed" notices name this upload's status page.</summary>
    private static async Task<int> FailureNoticesOfAsync(SilexGisApiFactory host, Guid uploadId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var failed = await db.Notifications.AsNoTracking()
            .Where(n => n.TemplateKey == SilexGis.Domain.Messaging.MessageTemplateCatalog.NotifySurveyUploadFailed)
            .Select(n => n.Placeholders)
            .ToListAsync();
        return failed.Count(p => p.Contains(uploadId.ToString(), StringComparison.Ordinal));
    }

    private static async Task SweepAsync(SilexGisApiFactory host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var sweep = scope.ServiceProvider.GetServices<IProcessingJobHandler>()
            .Single(h => h.Kind == ProcessingJobKinds.SurveyUploadSweep);
        await sweep.ExecuteAsync(new ProcessingJob { Kind = ProcessingJobKinds.SurveyUploadSweep }, CancellationToken.None);
    }

    [Fact]
    public async Task An_output_the_compiler_did_not_write_is_counted_missing_and_none_written_fails_the_run()
    {
        using var partial = WithCompiler(new FakeSurveyCompiler(false, "rez/upload.3d"));
        await AuthHelper.CreateUserAsync(partial, GlobalRoles.Editor, $"supipe-p-{suffix}@t.local");
        using var client = await AuthHelper.BearerClientAsync(partial, $"supipe-p-{suffix}@t.local");

        var id = await SendAsync(client, $"Partial {suffix}", "pestera_inventata",
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", Fixture("pestera_inventata.th")));
        await RunPipelineAsync(partial, id);
        var status = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        status.GetProperty("status").GetString().ShouldBe("succeeded", status.ToString());
        status.GetProperty("message").GetString().ShouldBe(SurveyPipelineNotes.Compiled(3, 4, sketchesDrawn: false));

        // The output it did not write is on the artefact list by itself, with its code and no file.
        var gap = status.GetProperty("artefacts").EnumerateArray().Single(a => a.GetProperty("kind").GetString() == "3d");
        gap.GetProperty("error").GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.OutputMissing);
        gap.GetProperty("contentUrl").ValueKind.ShouldBe(JsonValueKind.Null);
        gap.GetProperty("sizeBytes").ValueKind.ShouldBe(JsonValueKind.Null);
        gap.GetProperty("surveyModelId").ValueKind.ShouldBe(JsonValueKind.Null);
        status.GetProperty("artefacts").EnumerateArray()
            .Where(a => a.GetProperty("kind").GetString() != "3d")
            .ShouldAllBe(a => a.GetProperty("error").ValueKind == JsonValueKind.Null);

        // Run again with a compiler that writes it: the gap becomes the stored model.
        using var whole = WithCompiler(new FakeSurveyCompiler());
        (await client.PostAsync($"/api/v1/survey-uploads/{id}/rerun", null)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await RunPipelineAsync(whole, id);
        var filled = (await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}"))
            .GetProperty("artefacts").EnumerateArray().Single(a => a.GetProperty("kind").GetString() == "3d");
        filled.GetProperty("error").ValueKind.ShouldBe(JsonValueKind.Null);
        filled.GetProperty("surveyModelId").ValueKind.ShouldBe(JsonValueKind.String);

        using var nothing = WithCompiler(new FakeSurveyCompiler(
            false, "rez/upload.lox", "rez/upload.3d", "rez/upload-plan.pdf", "rez/upload-extended.pdf"));
        var none = await SendAsync(client, $"Nothing {suffix}", "pestera_inventata",
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", Fixture("pestera_inventata.th")));
        await Should.ThrowAsync<InvalidOperationException>(RunPipelineAsync(nothing, none));
        var failed = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{none}");
        failed.GetProperty("status").GetString().ShouldBe("failed");
        failed.GetProperty("stage").GetString().ShouldBe("compile");
        failed.GetProperty("error").GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.OutputMissing);
    }

    [Fact]
    public async Task A_run_whose_only_line_plot_is_the_Survex_model_reads_it_rather_than_calling_it_ready()
    {
        using var host = WithCompiler(new FakeSurveyCompiler(false, "rez/upload.lox"));
        await AuthHelper.CreateUserAsync(host, GlobalRoles.Editor, $"supipe-3d-{suffix}@t.local");
        using var client = await AuthHelper.BearerClientAsync(host, $"supipe-3d-{suffix}@t.local");

        var id = await SendAsync(client, $"Survex only {suffix}", "pestera_inventata",
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", Fixture("pestera_inventata.th")));
        await RunPipelineAsync(host, id);
        var status = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        status.GetProperty("status").GetString().ShouldBe("succeeded", status.ToString());

        // The cave the upload made has no Therion model, so the Survex one is its current model,
        // and a current model has to hold a reading: it waits for one, queued, placed in the
        // coordinate system the compiler wrote it in.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var survex = (await db.SurveyModels.AsNoTracking().Where(m => m.SurveyUploadId == id).ToListAsync())
                .ShouldHaveSingleItem();
            survex.Format.ShouldBe(SurveyModelFormat.Survex3d);
            survex.IsCurrent.ShouldBeTrue();
            survex.Status.ShouldBe(SurveyModelStatus.Pending);
            survex.SourceEpsg.ShouldBe(32635);
            (await ReadingsOfAsync(db, survex.Id)).ShouldBe(1);
        }

        // Run again: the reading already waiting reads the file as it now is, and none is added.
        (await client.PostAsync($"/api/v1/survey-uploads/{id}/rerun", null)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await RunPipelineAsync(host, id);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var survex = await db.SurveyModels.AsNoTracking().SingleAsync(m => m.SurveyUploadId == id);
            (await ReadingsOfAsync(db, survex.Id)).ShouldBe(1);
        }
    }

    /// <summary>How many line-plot readings of a model are queued, whatever their state.</summary>
    private static async Task<int> ReadingsOfAsync(SilexGisDbContext db, Guid modelId) =>
        (await db.ProcessingJobs.AsNoTracking().Where(j => j.Kind == ProcessingJobKinds.SurveyGraph).ToListAsync())
            .Count(j => JsonSerializer.Deserialize<SurveyGraphPayload>(j.Payload, JsonSerializerOptions.Web)!.SurveyModelId == modelId);

    [Fact]
    public async Task A_compile_the_log_says_failed_fails_the_run_without_quoting_the_compiler()
    {
        using var host = WithCompiler(new FakeSurveyCompiler(logSaysFailed: true));
        await AuthHelper.CreateUserAsync(host, GlobalRoles.Editor, $"supipe-f-{suffix}@t.local");
        using var client = await AuthHelper.BearerClientAsync(host, $"supipe-f-{suffix}@t.local");

        var id = await SendAsync(client, $"Broken {suffix}", "pestera_inventata",
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", Fixture("pestera_inventata.th")));
        await Should.ThrowAsync<InvalidOperationException>(RunPipelineAsync(host, id));

        var status = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        status.GetProperty("status").GetString().ShouldBe("failed");
        status.GetProperty("stage").GetString().ShouldBe("compile");
        var error = status.GetProperty("error");
        error.GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.CompileFailed);
        error.GetProperty("message").GetString()!.ShouldNotContain("invented reason");
        status.GetProperty("logTail").GetString().ShouldBe("invented tail");

        // A version that did not compile keeps what was compiled — the generated configuration
        // and wrapper, to carry on in Therion — and the whole log, with its compilation record.
        var generated = status.GetProperty("files").EnumerateArray()
            .Where(f => f.GetProperty("role").GetString() == "generatedConfig").Select(f => f.GetProperty("name").GetString()!).ToList();
        generated.Count.ShouldBe(2);
        generated.ShouldContain(n => n.EndsWith(".thconfig", StringComparison.Ordinal));
        var log = status.GetProperty("artefacts").EnumerateArray().ShouldHaveSingleItem();
        log.GetProperty("kind").GetString().ShouldBe(SurveyUploadArtefacts.LogKind);
        (await client.GetStringAsync(log.GetProperty("contentUrl").GetString())).ShouldContain("invented reason");
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await db.SurveySources.AsNoTracking().CountAsync(s => s.SurveyUploadId == id && s.Kind == SurveySourceKind.TherionConfig)).ShouldBe(1);
        var logSource = await db.SurveySources.AsNoTracking().SingleAsync(s => s.SurveyUploadId == id && s.Kind == SurveySourceKind.TherionLog);
        (await db.SurveyCompilations.AsNoTracking().CountAsync(c => c.SurveySourceId == logSource.Id)).ShouldBe(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_compile_out_of_time_keeps_the_log_it_had_written_but_never_one_its_name_links_elsewhere(bool linked)
    {
        var outside = Path.Combine(TestScratch.Root, $"silexgis-test-timeoutlog-{Guid.NewGuid():N}.txt");
        await System.IO.File.WriteAllTextAsync(outside, "invented text outside the project\n");
        try
        {
            using var host = WithCompiler(new OutOfTimeWritingLog(linked ? outside : null));
            var email = $"supipe-t{(linked ? 1 : 0)}-{suffix}@t.local";
            await AuthHelper.CreateUserAsync(host, GlobalRoles.Editor, email);
            using var client = await AuthHelper.BearerClientAsync(host, email);

            var id = await SendAsync(client, $"Slow {suffix}", "pestera_inventata",
                ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", Fixture("pestera_inventata.th")));
            await Should.ThrowAsync<InvalidOperationException>(RunPipelineAsync(host, id));

            var status = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
            status.GetProperty("error").GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.CompileTimeout);
            var logs = status.GetProperty("artefacts").EnumerateArray()
                .Where(a => a.GetProperty("kind").GetString() == SurveyUploadArtefacts.LogKind).ToList();
            if (linked)
            {
                logs.ShouldBeEmpty();
            }
            else
            {
                (await client.GetStringAsync(logs.ShouldHaveSingleItem().GetProperty("contentUrl").GetString()))
                    .ShouldContain(OutOfTimeWritingLog.Written);
            }
        }
        finally
        {
            System.IO.File.Delete(outside);
        }
    }

    /// <summary>
    /// A compiler that writes the start of a log and then runs out of time; given a file outside the
    /// project, its log is a link to that file instead.
    /// </summary>
    private sealed class OutOfTimeWritingLog(string? linkTo) : ISurveyCompiler
    {
        public const string Written = "invented: reading source files";

        public bool IsAvailable => true;

        public string? Version => FakeSurveyCompiler.FakeVersion;

        public async Task<SurveyCompileResult> CompileAsync(
            SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            var log = Path.Combine(request.ProjectDirectory, SandboxedTherionRunner.LogFileName);
            if (linkTo is null)
            {
                await System.IO.File.WriteAllTextAsync(log, Written + "\n", ct);
            }
            else
            {
                System.IO.File.CreateSymbolicLink(log, linkTo);
            }

            throw new TimeoutException("invented: out of time");
        }
    }

    [Fact]
    public async Task A_survey_fixed_in_a_coordinate_system_with_no_known_code_is_stored_unread_as_crs_unknown()
    {
        using var host = WithCompiler(new FakeSurveyCompiler { OutputCoordinateSystem = "iJTSK" });
        await AuthHelper.CreateUserAsync(host, GlobalRoles.Editor, $"supipe-crs-{suffix}@t.local");
        using var client = await AuthHelper.BearerClientAsync(host, $"supipe-crs-{suffix}@t.local");

        var id = await SendAsync(client, $"Krovak {suffix}", "pestera_inventata",
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", Fixture("pestera_inventata.th")));
        await RunPipelineAsync(host, id);

        var status = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        status.GetProperty("status").GetString().ShouldBe("succeeded", status.ToString());
        var message = status.GetProperty("message").GetString()!;
        message.ShouldEndWith(SurveyPipelineNotes.ModelCrsUnknown);
        message.ShouldNotContain(SurveyPipelineNotes.ModelUnplaced.Trim());
        var lox = status.GetProperty("artefacts").EnumerateArray().Single(a => a.GetProperty("kind").GetString() == "lox");
        lox.GetProperty("error").GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.CrsUnknown);
        lox.GetProperty("modelStatus").GetString().ShouldBe("failed");
        lox.GetProperty("contentUrl").ValueKind.ShouldBe(JsonValueKind.String);

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var model = await db.SurveyModels.AsNoTracking().SingleAsync(m => m.Id == lox.GetProperty("surveyModelId").GetGuid());
        model.SourceEpsg.ShouldBeNull();
        model.ProcessingError!.ShouldContain("coordinate system");
        (await db.ProcessingJobs.AsNoTracking().Where(j => j.Kind == ProcessingJobKinds.SurveyGraph).ToListAsync())
            .Count(j => JsonSerializer.Deserialize<SurveyGraphPayload>(j.Payload, JsonSerializerOptions.Web)!.SurveyModelId == model.Id)
            .ShouldBe(0);
    }

    [Fact]
    public async Task A_compile_asked_for_without_a_survey_file_or_reading_outside_the_upload_is_refused_before_compiling()
    {
        var compiler = new FakeSurveyCompiler();
        using var host = WithCompiler(compiler);
        await AuthHelper.CreateUserAsync(host, GlobalRoles.Editor, $"supipe-r-{suffix}@t.local");
        using var client = await AuthHelper.BearerClientAsync(host, $"supipe-r-{suffix}@t.local");

        var bare = await SendAsync(client, $"Bare {suffix}", "pestera_inventata", ("pestera_inventata.zip", InventedArchive()));
        await Should.ThrowAsync<InvalidOperationException>(RunPipelineAsync(host, bare));
        var missing = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{bare}");
        missing.GetProperty("status").GetString().ShouldBe("failed");
        missing.GetProperty("stage").GetString().ShouldBe("scaffold");
        missing.GetProperty("error").GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.SourceMissing);

        var escaping = System.Text.Encoding.UTF8.GetBytes(
            System.Text.Encoding.UTF8.GetString(Fixture("pestera_inventata.th"))
                .Replace("endsurvey", "  input \"/etc/hostname\"\nendsurvey", StringComparison.Ordinal));
        var crafted = await SendAsync(client, $"Crafted {suffix}", "pestera_inventata",
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", escaping));
        await Should.ThrowAsync<InvalidOperationException>(RunPipelineAsync(host, crafted));
        var refused = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{crafted}");
        refused.GetProperty("status").GetString().ShouldBe("failed");
        refused.GetProperty("stage").GetString().ShouldBe("scaffold");
        var error = refused.GetProperty("error");
        error.GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.SourceInvalid);
        error.GetProperty("message").GetString()!.ShouldStartWith("pestera_inventata.th, line ");
        error.GetProperty("message").GetString()!.ShouldNotContain("/etc/hostname");

        // Two files that are each harmless: the compiler reads on in the survey with the line the drawing breaks off in.
        var split = System.Text.Encoding.UTF8.GetBytes(
            System.Text.Encoding.UTF8.GetString(Fixture("pestera_inventata.th"))
                .Replace("endsurvey", "  input rupt.th2\n  ut /etc/hostname\nendsurvey", StringComparison.Ordinal));
        var broken = await SendAsync(client, $"Broken {suffix}", "pestera_inventata",
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", split), ("rupt.th2", "encoding utf-8\ninp\\"u8.ToArray()));
        await Should.ThrowAsync<InvalidOperationException>(RunPipelineAsync(host, broken));
        var unfinished = (await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{broken}")).GetProperty("error");
        unfinished.GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.SourceInvalid);
        unfinished.GetProperty("message").GetString()!.ShouldStartWith("rupt.th2, line 2: ");

        // A file may be sent under any name; to be drawn as a picture it needs a plain one, and the person is told which.
        const string named = "fundal $x.th2";
        var drawing = System.Text.Encoding.UTF8.GetBytes($"encoding utf-8\nscrap s1 -sketch \"{named}\" 0 0\nendscrap\n");
        var picture = await SendAsync(client, $"Picture {suffix}", "pestera_inventata",
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", Fixture("pestera_inventata.th")),
            ("schita.th2", drawing), (named, "encoding utf-8\n"u8.ToArray()));
        await Should.ThrowAsync<InvalidOperationException>(RunPipelineAsync(host, picture));
        var unnamed = (await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{picture}")).GetProperty("error");
        unnamed.GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.PictureName);
        unnamed.GetProperty("message").GetString()!.ShouldStartWith($"schita.th2, line 2: the picture '{named}' has a sign");

        compiler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task The_sweep_closes_uploads_that_stopped_receiving_and_keeps_what_arrived()
    {
        var expired = await OpenAsync(owner, $"Expired {suffix}", "expired", ("expired.zip", InventedArchive()), ("expired.th", "survey expired\nendsurvey\n"u8.ToArray()));
        (await PutAsync(owner, expired, "expired.zip", InventedArchive())).StatusCode.ShouldBe(HttpStatusCode.OK);
        var waiting = await OpenAsync(owner, $"Waiting {suffix}", "waiting", ("waiting.zip", InventedArchive()));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.SurveyUploads.Where(u => u.Id == expired)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));

        var sweep = scope.ServiceProvider.GetServices<IProcessingJobHandler>()
            .Single(h => h.Kind == ProcessingJobKinds.SurveyUploadSweep);
        await sweep.ExecuteAsync(new ProcessingJob { Kind = ProcessingJobKinds.SurveyUploadSweep }, CancellationToken.None);

        var closed = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{expired}");
        closed.GetProperty("status").GetString().ShouldBe("abandoned");
        closed.GetProperty("finishedAt").ValueKind.ShouldBe(JsonValueKind.String);
        closed.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("status").GetString())
            .ShouldBe(["stored", "declared"], ignoreOrder: true);
        var batchId = (await db.SurveyUploads.AsNoTracking().SingleAsync(u => u.Id == expired)).UploadBatchId;
        (await db.UploadBatches.AsNoTracking().SingleAsync(b => b.Id == batchId)).Status.ShouldBe(UploadBatchStatus.Completed);

        (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{waiting}"))
            .GetProperty("status").GetString().ShouldBe("receiving");

        // Running it again closes nothing twice.
        await sweep.ExecuteAsync(new ProcessingJob { Kind = ProcessingJobKinds.SurveyUploadSweep }, CancellationToken.None);
        (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{waiting}"))
            .GetProperty("status").GetString().ShouldBe("receiving");
    }

    [Fact]
    public async Task A_cave_an_upload_made_takes_its_first_model_only_while_the_administrator_leaves_that_on()
    {
        using var host = WithCompiler(new FakeSurveyCompiler());
        await AuthHelper.CreateUserAsync(host, GlobalRoles.Admin, $"supipe-adm-{suffix}@t.local");
        await AuthHelper.CreateUserAsync(host, GlobalRoles.Editor, $"supipe-fm-{suffix}@t.local");
        using var admin = await AuthHelper.BearerClientAsync(host, $"supipe-adm-{suffix}@t.local");
        using var client = await AuthHelper.BearerClientAsync(host, $"supipe-fm-{suffix}@t.local");
        (await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/settings"))
            .GetProperty("surveyUploads").GetProperty("firstModelOfCreatedCave").GetBoolean().ShouldBeTrue();

        // Only somebody who may change the installation's settings switches it.
        (await client.PutAsJsonAsync("/api/v1/admin/settings/survey-uploads", new { firstModelOfCreatedCave = false }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using (var anonymous = host.CreateClient())
        {
            (await anonymous.PutAsJsonAsync("/api/v1/admin/settings/survey-uploads", new { firstModelOfCreatedCave = false }))
                .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        var off = await admin.PutAsJsonAsync("/api/v1/admin/settings/survey-uploads", new { firstModelOfCreatedCave = false });
        off.StatusCode.ShouldBe(HttpStatusCode.OK, await off.Content.ReadAsStringAsync());
        (await off.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("surveyUploads").GetProperty("firstModelOfCreatedCave").GetBoolean().ShouldBeFalse();
        var unchosen = await SendCompiledAsync(host, client, $"Nealeasa {suffix}");

        (await admin.PutAsJsonAsync("/api/v1/admin/settings/survey-uploads", new { firstModelOfCreatedCave = true }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var chosen = await SendCompiledAsync(host, client, $"Aleasa {suffix}");

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        foreach (var (id, current) in new[] { (unchosen, Array.Empty<SurveyModelFormat>()), (chosen, [SurveyModelFormat.Lox]) })
        {
            var upload = await db.SurveyUploads.AsNoTracking().SingleAsync(u => u.Id == id);
            upload.CreatedCave.ShouldBeTrue();
            (await db.SurveyModels.AsNoTracking().CountAsync(m => m.SurveyUploadId == id)).ShouldBe(2);
            (await db.SurveyModels.AsNoTracking().Where(m => m.CaveFeatureId == upload.CaveFeatureId && m.IsCurrent).Select(m => m.Format).ToListAsync())
                .ShouldBe(current);
        }
    }

    /// <summary>Sends the invented survey to a cave the upload makes, with every default output, and runs it.</summary>
    private static async Task<Guid> SendCompiledAsync(SilexGisApiFactory host, HttpClient client, string title)
    {
        var id = await SendAsync(
            client, title, "pestera_inventata",
            ("pestera_inventata.zip", InventedArchive()), ("pestera_inventata.th", Fixture("pestera_inventata.th")),
            ("pestera_inventata-1p.th2", Fixture("pestera_inventata-1p.th2")), ("pestera_inventata-1s.th2", Fixture("pestera_inventata-1s.th2")));
        await RunPipelineAsync(host, id);
        (await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}")).GetProperty("status").GetString().ShouldBe("succeeded");
        return id;
    }

    // ---- helpers ----

    /// <summary>Opens an upload with these files, sends them all, and completes it.</summary>
    private static async Task<Guid> SendAsync(HttpClient client, string title, string surveyName, params (string Name, byte[] Bytes)[] files)
    {
        var id = await OpenAsync(client, title, surveyName, files);
        foreach (var (name, bytes) in files)
        {
            var put = await PutAsync(client, id, name, bytes);
            put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        }

        var complete = await client.PostAsync($"/api/v1/survey-uploads/{id}/complete", null);
        complete.StatusCode.ShouldBe(HttpStatusCode.Accepted, await complete.Content.ReadAsStringAsync());
        return id;
    }

    /// <summary>Opens a further version of a survey, by the id the server answered for it, sends the files and completes it.</summary>
    private static async Task<Guid> SendToSurveyAsync(HttpClient client, Guid caveSurveyId, params (string Name, byte[] Bytes)[] files)
    {
        var id = await OpenAsync(client, "Pestera Inventata, again", "pestera_inventata", caveSurveyId, files);
        foreach (var (name, bytes) in files)
        {
            (await PutAsync(client, id, name, bytes)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await client.PostAsync($"/api/v1/survey-uploads/{id}/complete", null)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        return id;
    }

    private static Task<Guid> OpenAsync(HttpClient client, string title, string surveyName, params (string Name, byte[] Bytes)[] files) =>
        OpenAsync(client, title, surveyName, null, files);

    private static async Task<Guid> OpenAsync(
        HttpClient client,
        string title,
        string surveyName,
        Guid? caveSurveyId,
        (string Name, byte[] Bytes)[] files,
        object? newCave = null,
        object? pipeline = null)
    {
        var response = await client.PostAsJsonAsync("/api/v1/survey-uploads", new
        {
            source = "topodroid",
            caveSurvey = caveSurveyId is { } survey ? new { id = survey } : null,
            newCave,
            pipeline,
            client = new { name = "TopoDroid", version = "6.5.34" },
            surveyTitle = title,
            surveyName,
            files = files.Select(f => new
            {
                name = f.Name,
                size = f.Bytes.LongLength,
                role = f.Name.EndsWith(".zip", StringComparison.Ordinal) ? "archive"
                    : f.Name.EndsWith(".th2", StringComparison.Ordinal) ? "therionSketch"
                    : "therionSource",
            }),
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid id, string name, byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return client.PutAsync($"/api/v1/survey-uploads/{id}/files/{Uri.EscapeDataString(name)}", content);
    }

    /// <summary>Runs the processing job the upload's completion or rerun queued, exactly once.</summary>
    private static async Task RunPipelineAsync(SilexGisApiFactory host, Guid uploadId)
    {
        long jobId;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var queued = await db.ProcessingJobs.AsNoTracking()
                .Where(j => j.Kind == ProcessingJobKinds.SurveyUploadPipeline && j.Status == ProcessingJobStatus.Queued)
                .ToListAsync();
            jobId = queued.Single(j =>
                JsonSerializer.Deserialize<SurveyUploadPipelinePayload>(j.Payload, JsonSerializerOptions.Web)!.SurveyUploadId == uploadId).Id;
        }

        await QueuedJob.RunAsync(host.Services, jobId);
    }
}
