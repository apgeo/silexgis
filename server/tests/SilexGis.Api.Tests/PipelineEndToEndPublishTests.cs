// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The whole way from a repository to a cave, with every real part in its place: a build of a
/// project records a release; the release's follow-up tells the people who may publish that it
/// waits; a publication of it writes the cave's model, its document, its map sheet and its layer,
/// as the repository's pipeline file asks, and the cave's record; Live moves; the cave's watchers
/// are told. Then the same release published again changes nothing, and a cave protected
/// afterwards keeps the published drawing from a reader who may not place the cave.
/// </summary>
/// <remarks>
/// Nothing here stands in for a writer of a publication: the model, document, sheet and layer
/// writers, the survey version and the cave record are the ones the application registers. Only
/// the compiler is a stand-in, writing an invented model, a PDF of nothing and an invented KML,
/// with a log shaped as Therion's; the project, the accounts and the cave are invented too.
/// </remarks>
public sealed class PipelineEndToEndPublishTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string InventedStatistics = """
        ##### cavern log file #####
          1> Survey contains 4 survey stations, joined by 3 shots.
          2> Total length of survey shots = 412.37m ( 412.30m adjusted)
          3> Vertical range = 91.10m (from hill@invented at 1286.96m to 1.4@invented at 1195.86m)
        ##### end of cavern log file #####
        """;

    /// <summary>A made-up model whose passages measure what the cave's record is to get, and a leg up the hillside.</summary>
    private static readonly byte[] InventedModel = InventedSurveyFile.Lox(
        [new("1.1", 0, 0, 1234.50, Entrance: true), new("1.2", 0, 0, 1195.86), new("1.4", 373.73, 0, 1195.86), new("hill", 0, 0, 1286.96)],
        [
            new((0, 0, 1234.50), (0, 0, 1195.86)),
            new((0, 0, 1195.86), (373.73, 0, 1195.86)),
            new((0, 0, 1234.50), (0, 0, 1286.96), Surface: true),
        ]);

    private const string InventedConfig =
        "encoding utf-8\n"
        + "source cave.th\n"
        + "export map -proj plan -fmt kml -o outline.kml\n";

    private static readonly byte[] PlanPdf = PdfSheetFixtures.PlainPdf();

    private static readonly byte[] OutlineKml = Encoding.UTF8.GetBytes(
        """<?xml version="1.0" encoding="UTF-8"?><kml xmlns="http://www.opengis.net/kml/2.2"><Document>"""
        + "<Placemark><name>Invented entrance</name><Point><coordinates>25.641,45.818,0</coordinates></Point></Placemark>"
        + "</Document></kml>");

    private PipelineRightsWorld world = null!;
    private readonly string caveName = $"End to end cave {Guid.NewGuid():N}"[..30];

    public async ValueTask InitializeAsync()
    {
        var inner = new FakeSurveyCompiler { StatisticsBlock = InventedStatistics, Model = InventedModel };
        world = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString,
            configure: services => services.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(new DrawingCompiler(inner))));
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_build_records_a_release_and_its_publication_writes_the_cave_moves_live_and_tells_who_follows()
    {
        var publisher = await world.AddAsync("publisher", GlobalRoles.Editor);
        var reader = await world.AddAsync("reader", GlobalRoles.Viewer);
        var placer = await world.AddAsync("placer", GlobalRoles.Viewer);
        var caveId = await CreateCaveAsync(locationProtected: false);
        await world.GrantOnCaveAsync(caveId, (reader.Id, "read", "allow"), (placer.Id, "read, viewExactLocation", "allow"));

        var repository = TestGitRepository.Create(world.FilesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", PipelineRightsWorld.InventedSurvey));
        var linkId = await LinkAsync(caveId, repository.Url);
        await world.GrantOnLinkAsync(linkId, (publisher.Id, "read, share"));
        (await placer.Client.PutAsync($"/api/v1/caves/{caveId}/watch", null)).IsSuccessStatusCode.ShouldBeTrue();

        // Every registered writer is the application's own, one per role.
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetServices<ISlotWriter>().Select(w => w.Role).Order()
                .ShouldBe([PipelineSlotRole.Model, PipelineSlotRole.Document, PipelineSlotRole.MapSheet, PipelineSlotRole.VectorLayer]);
            scope.ServiceProvider.GetRequiredService<IPublishedVersionWriter>().ShouldBeOfType<PublishedSurveyVersion>();
            scope.ServiceProvider.GetRequiredService<ICaveRecordWriter>().ShouldBeOfType<CaveRecordWriter>();
        }

        // The build records a release of what the file asks for, and nothing reaches the cave yet.
        var runId = await world.BuildAsync(linkId);
        var releaseId = (await world.RunBuildAsync(runId)).ShouldNotBeNull();
        var run = await world.DbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId));
        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        var manifest = await world.DbAsync(db => db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == releaseId).ToListAsync());
        manifest.Select(o => (o.TargetId, o.OutputId, JsonNode.Parse(o.Publish)!["to"]!.GetValue<string>())).Order()
            .ShouldBe([("main", "lox", "model"), ("main", "outline", "vector-layer"), ("main", "plan", "document")]);
        (await world.DbAsync(db => db.SurveyUploads.CountAsync(u => u.CaveFeatureId == caveId))).ShouldBe(0);
        (await world.DbAsync(db => db.PipelineSlots.CountAsync(s => s.PipelineProjectId == linkId))).ShouldBe(0);

        // Its follow-up, queued by the build's end, finds it waiting and tells the publisher.
        var followUp = await world.DbAsync(async db => (await db.ProcessingJobs.AsNoTracking()
                .Where(j => j.Kind == ProcessingJobKinds.PipelineReleaseFollowUp && j.Status == ProcessingJobStatus.Queued)
                .ToListAsync())
            .Single(j => JsonSerializer.Deserialize<ReleaseFollowUpPayload>(j.Payload, JsonSerializerOptions.Web)!.ReleaseId == releaseId));
        (await QueuedJob.RunAsync(world.Factory.Services, followUp.Id)).Status.ShouldBe(ProcessingJobStatus.Succeeded);
        (await NoticesAsync(MessageTemplateCatalog.NotifyPipelineReleaseWaiting, caveId)).ShouldContain(publisher.Id);

        // The publication, with the powers its preview asks for agreed to.
        var preview = await publisher.Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/releases/1/publish-preview");
        preview.GetProperty("refusal").ValueKind.ShouldBe(JsonValueKind.Null, preview.ToString());
        var powers = preview.GetProperty("powersAsked").EnumerateArray().Select(p => p.GetProperty("name").GetString()!).Distinct().ToArray();
        var number = await PublishAsync(publisher.Client, linkId, powers);

        var detail = await publisher.Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/publications/{number}");
        detail.GetProperty("status").GetString().ShouldBe("applied", detail.ToString());
        detail.GetProperty("actions").EnumerateArray()
            .Select(a => (a.GetProperty("outputId").GetString(), a.GetProperty("role").GetString(), a.GetProperty("outcome").GetString()))
            .Order()
            .ShouldBe([
                ("lox", "model", "create"),
                ("outline", "vector-layer", "create"),
                ("plan", "document", "create"),
                ("plan", "map-sheet", "create"),
            ]);

        // The cave holds each thing, written from the release's very file.
        var slots = await world.DbAsync(db => db.PipelineSlots.AsNoTracking()
            .Where(s => s.PipelineProjectId == linkId && s.RetiredAt == null).ToListAsync());
        slots.Count.ShouldBe(4);
        slots.ShouldAllBe(s => s.CaveFeatureId == caveId && s.LastReleaseId == releaseId);
        var shaOf = manifest.ToDictionary(o => o.OutputId, o => o.Sha256);
        var modelId = slots.Single(s => s.Role == PipelineSlotRole.Model).SurveyModelId.ShouldNotBeNull();
        var sheetId = slots.Single(s => s.Role == PipelineSlotRole.MapSheet).GeoreferencedMapId.ShouldNotBeNull();
        var layerId = slots.Single(s => s.Role == PipelineSlotRole.VectorLayer).GeofileId.ShouldNotBeNull();
        var model = await world.DbAsync(db => db.SurveyModels.AsNoTracking()
            .SingleAsync(m => m.Id == modelId));
        model.CaveFeatureId.ShouldBe(caveId);
        var documentId = slots.Single(s => s.Role == PipelineSlotRole.Document).DocumentId.ShouldNotBeNull();
        (await CurrentShaAsync(documentId)).ShouldBe(shaOf["plan"]);
        var sheet = await world.DbAsync(db => db.GeoreferencedMaps.AsNoTracking()
            .SingleAsync(m => m.Id == sheetId));
        sheet.CaveFeatureId.ShouldBe(caveId);
        (await FileShaAsync(sheet.FileId)).ShouldBe(shaOf["plan"]);
        var layer = await world.DbAsync(db => db.Geofiles.AsNoTracking()
            .SingleAsync(g => g.Id == layerId));
        layer.CaveFeatureId.ShouldBe(caveId);
        (await FileShaAsync(layer.FileId)).ShouldBe(shaOf["outline"]);

        // One survey version records the release, and the record's figures are the model's passages'.
        var versions = await world.DbAsync(db => db.SurveyUploads.AsNoTracking().Where(u => u.CaveFeatureId == caveId).ToListAsync());
        versions.ShouldHaveSingleItem();
        PublishedSurveyVersion.ReleaseOf(versions[0].Options).ShouldBe(releaseId);
        var record = await world.DbAsync(db => db.Caves.AsNoTracking().SingleAsync(c => c.Id == caveId));
        (record.SurveyedLength, record.Depth).ShouldBe((412.37m, 38.64m));

        // Live is the release, for the target and on the stage; the watcher who may see the cave's surveys is told.
        (await world.DbAsync(db => PipelinePublications.LiveAsync(db, linkId, CancellationToken.None)))["main"].ReleaseId.ShouldBe(releaseId);
        (await world.DbAsync(db => db.PipelineStages.AsNoTracking().SingleAsync(s => s.PipelineProjectId == linkId))).PipelineReleaseId
            .ShouldBe(releaseId);
        (await NoticesAsync(MessageTemplateCatalog.NotifyCaveMapUpdated, caveId)).ShouldBe([placer.Id]);

        // The sheet is drawn and the layer imported, as their own jobs do after a publication made them.
        await RunQueuedAsync(ProcessingJobKinds.MapSheetRender, ProcessingJobKinds.GeofileImport);
        (await world.DbAsync(db => db.GeofileFeatures.CountAsync(f => f.GeofileId == layerId))).ShouldBe(1);

        // The same release again: every output unchanged, no new survey version, nobody told again.
        var again = await PublishAsync(publisher.Client, linkId, powers);
        var second = await publisher.Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/publications/{again}");
        second.GetProperty("actions").EnumerateArray().ShouldAllBe(a => a.GetProperty("outcome").GetString() == "unchanged");
        (await world.DbAsync(db => db.SurveyUploads.CountAsync(u => u.CaveFeatureId == caveId))).ShouldBe(1);
        (await NoticesAsync(MessageTemplateCatalog.NotifyCaveMapUpdated, caveId)).ShouldBe([placer.Id]);

        // The published drawing is a survey upload's document, so once the cave is protected it reaches
        // only those who may place the cave, however it is hung on it.
        (await world.DbAsync(db => db.Documents.AsNoTracking().DrawingASurvey(db).AnyAsync(d => d.Id == documentId))).ShouldBeTrue();
        (await reader.Client.GetAsync($"/api/v1/documents/{documentId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var protect = await world["owner"].Client.PutWithIfMatchAsync($"/api/v1/caves/{caveId}", CaveBody(locationProtected: true));
        protect.StatusCode.ShouldBe(HttpStatusCode.OK, await protect.Content.ReadAsStringAsync());
        (await reader.Client.GetAsync($"/api/v1/documents/{documentId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Protecting the cave narrowed the drawing in the same save, before any publication tends it:
        // private, and not listed to the reader on the cave it still hangs on.
        (await world.DbAsync(db => db.Documents.AsNoTracking().Where(d => d.Id == documentId).Select(d => d.Visibility).SingleAsync()))
            .ShouldBe(Visibility.Private);
        var hung = await reader.Client.GetAsync($"/api/v1/attachments?entityType=feature&entityId={caveId}");
        hung.StatusCode.ShouldBe(HttpStatusCode.OK, await hung.Content.ReadAsStringAsync());
        var listed = await hung.Content.ReadAsStringAsync();
        var fileIds = await world.DbAsync(db => (
                from version in db.DocumentVersions.AsNoTracking()
                where version.DocumentId == documentId
                join file in db.StoredFiles.AsNoTracking() on version.Id equals file.DocumentVersionId
                select file.Id)
            .ToListAsync());
        fileIds.ShouldNotBeEmpty();
        fileIds.ShouldAllBe(id => !listed.Contains(id.ToString()));
        listed.ShouldNotContain(documentId.ToString());
        (await placer.Client.GetAsync($"/api/v1/documents/{documentId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        // Whoever published it does not keep it: others publish into the same document, and this one may
        // not place the cave.
        (await publisher.Client.GetAsync($"/api/v1/documents/{documentId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>Asks for a publication of release 1 and runs its job as the queue would; answers its number.</summary>
    private async Task<int> PublishAsync(HttpClient client, Guid linkId, string[] acknowledge)
    {
        var asked = await client.PostAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/publications", new { release = 1, acknowledge });
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        var number = (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("number").GetInt32();
        var jobId = await world.DbAsync(db => db.PipelinePublications.AsNoTracking()
            .Where(p => p.PipelineProjectId == linkId && p.Number == number).Select(p => p.JobId).SingleAsync());
        var (end, failure) = await PublishJob.RunAsync(world.Factory.Services, jobId!.Value);
        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
        return number;
    }

    /// <summary>Runs every queued job of these kinds, each as the queue would, expecting each to succeed.</summary>
    private async Task RunQueuedAsync(params string[] kinds)
    {
        var queued = await world.DbAsync(db => db.ProcessingJobs.AsNoTracking()
            .Where(j => kinds.Contains(j.Kind) && j.Status == ProcessingJobStatus.Queued)
            .OrderBy(j => j.Id).Select(j => j.Id).ToListAsync());
        queued.ShouldNotBeEmpty();
        foreach (var jobId in queued)
        {
            (await QueuedJob.RunAsync(world.Factory.Services, jobId)).Status.ShouldBe(ProcessingJobStatus.Succeeded);
        }
    }

    private async Task<Guid> CreateCaveAsync(bool locationProtected)
    {
        var response = await world["owner"].Client.PostAsJsonAsync("/api/v1/caves", CaveBody(locationProtected));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private object CaveBody(bool locationProtected) => new
    {
        name = caveName,
        caveTypeId = world.CaveTypeId,
        visibility = "authenticated",
        locationProtected,
        explorationStatus = "Unknown",
        isShowCave = false,
        cavingGroupId = world.ClubId,
    };

    /// <summary>
    /// A link whose file asks for the model, the plan as a document laid on the map as a sheet, and
    /// the outline the configuration's own export writes as a vector layer — with the cave's record
    /// written from the figures.
    /// </summary>
    private async Task<Guid> LinkAsync(Guid caveId, string url)
    {
        var definition = new JsonObject
        {
            ["version"] = PipelineDefinition.CurrentVersion,
            ["kind"] = PipelineDefinition.TherionProjectKind,
            ["targets"] = new JsonArray(new JsonObject
            {
                ["id"] = "main",
                ["thconfig"] = "thconfig",
                ["ownExports"] = true,
                ["caveRecord"] = new JsonObject { ["length"] = "update", ["depth"] = "update" },
                ["outputs"] = new JsonArray(
                    "lox",
                    new JsonObject
                    {
                        ["id"] = "plan",
                        ["export"] = new JsonObject { ["type"] = "map", ["format"] = "pdf", ["projection"] = "plan" },
                        ["publish"] = new JsonObject
                        {
                            ["to"] = "document",
                            ["overlay"] = new JsonObject { ["kind"] = "map-sheet", ["placement"] = "manual" },
                        },
                    },
                    new JsonObject
                    {
                        ["id"] = "outline",
                        ["from-thconfig"] = "outline.kml",
                        ["publish"] = new JsonObject { ["to"] = "vector-layer" },
                    }),
            }),
        };
        var response = await world["owner"].Client.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", new
        {
            name = "Invented repository",
            repositoryUrl = url,
            branch = "main",
            username = (string?)null,
            token = (string?)null,
            clearToken = false,
            definition,
            watching = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private Task<List<Guid>> NoticesAsync(string templateKey, Guid caveId) =>
        world.DbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.TemplateKey == templateKey && n.TargetId == caveId)
            .OrderBy(n => n.Id).Select(n => n.RecipientUserId).ToListAsync());

    private Task<string> FileShaAsync(Guid fileId) =>
        world.DbAsync(db => db.StoredFiles.AsNoTracking().Where(f => f.Id == fileId).Select(f => f.Sha256).SingleAsync());

    private Task<string> CurrentShaAsync(Guid documentId) =>
        world.DbAsync(db => (
                from version in db.DocumentVersions.AsNoTracking()
                where version.DocumentId == documentId && version.IsCurrent
                join file in db.StoredFiles.AsNoTracking() on version.Id equals file.DocumentVersionId
                select file.Sha256)
            .SingleAsync());

    /// <summary>
    /// The stand-in compiler, with the drawings a publication reads as what they claim to be: the plan
    /// a PDF of nothing a sheet can be made of, the outline a KML of one invented point.
    /// </summary>
    private sealed class DrawingCompiler(FakeSurveyCompiler inner) : ISurveyCompiler
    {
        public bool IsAvailable => inner.IsAvailable;

        public bool Confined => inner.Confined;

        public string? Version => inner.Version;

        public async Task<SurveyCompileResult> CompileAsync(
            SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            var result = await inner.CompileAsync(request, progress, ct);
            foreach (var relative in result.OutputFiles)
            {
                var path = Path.Combine([request.ProjectDirectory, .. relative.Split('/')]);
                var bytes = Path.GetExtension(relative).ToLower(CultureInfo.InvariantCulture) switch
                {
                    ".pdf" => PlanPdf,
                    ".kml" => OutlineKml,
                    _ => null,
                };
                if (bytes is not null)
                {
                    await File.WriteAllBytesAsync(path, bytes, ct);
                }
            }

            return result;
        }
    }
}
