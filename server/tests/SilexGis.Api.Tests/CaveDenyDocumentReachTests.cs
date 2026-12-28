// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using ImageMagick;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// A deny of Read written on one cave for one person reaches the documents that belong to the cave
/// alone — a document attached to it or to its entrance, a photograph of it, a survey source
/// archived for it, a drawing a survey upload of it stored, the files of its 3D model and point
/// cloud, a map sheet's picture and a document a pipeline published into it — while a document
/// also tied to something the person may read stays theirs, with the cave's link left unnamed.
/// </summary>
/// <remarks>
/// <para>
/// Two denied people are asked, because they reach documents by two different roads before the
/// rule: an editor through the domain-wide read over documents their role holds, a viewer through
/// the document's own audience, which every fixture here is given — the audience a survey drawing
/// copies from an open cave. A viewer nobody denied, the uploader and a full administrator the
/// same deny was written for all still see everything, so every refusal is paired with an answer.
/// </para>
/// <para>
/// The cave's position is not protected, so the location rule withholds nothing here: whatever
/// keeps a document from the denied is the access rule alone.
/// </para>
/// </remarks>
public sealed class CaveDenyDocumentReachTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;
    private readonly string marker = Guid.NewGuid().ToString("N")[..8];
    private readonly string nonce = Nonce();

    private Guid ownerId;
    private Guid deniedViewerId;
    private HttpClient owner = null!;
    private HttpClient deniedEditor = null!;
    private HttpClient deniedViewer = null!;
    private HttpClient bystander = null!;
    private HttpClient deniedAdministrator = null!;
    private readonly List<(string Name, Guid Id)> users = [];

    private Guid cave;
    private Guid entrance;
    private Guid otherCave;

    public CaveDenyDocumentReachTests(PostgresFixture postgres)
    {
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-cdd-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(postgres.ConnectionString, new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            ["Pipeline:Enabled"] = "true",
        });
    }

    public async ValueTask InitializeAsync()
    {
        (ownerId, owner) = await UserAsync(GlobalRoles.Editor, "own");
        var (editorId, editor) = await UserAsync(GlobalRoles.Editor, "ded");
        var (viewerId, viewer) = await UserAsync(GlobalRoles.Viewer, "dvw");
        var (administratorId, administrator) = await UserAsync(GlobalRoles.Admin, "dad");
        var (bystanderId, onlooker) = await UserAsync(GlobalRoles.Viewer, "bys");
        deniedViewerId = viewerId;
        deniedEditor = editor;
        deniedViewer = viewer;
        deniedAdministrator = administrator;
        bystander = onlooker;
        users.AddRange([
            ("owner", ownerId), ("denied editor", editorId), ("denied viewer", viewerId),
            ("full administrator", administratorId), ("bystander", bystanderId),
        ]);

        long caveTypeId, entranceTypeId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
            entranceTypeId = await db.EntranceTypes.Where(t => t.Code == "natural").Select(t => t.Id).SingleAsync();
        }

        cave = await CaveAsync(caveTypeId, "Invented cave");
        otherCave = await CaveAsync(caveTypeId, "Invented neighbour");
        entrance = await CreatedIdAsync(await owner.PostAsJsonAsync($"/api/v1/caves/{cave}/entrances", new
        {
            name = $"Invented entrance {marker}",
            entranceTypeId,
            isMain = true,
            geom = new { type = "Point", coordinates = new[] { 25.6123, 45.6123 } },
            positionQuality = "gps",
        }));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            foreach (var subject in new[] { editorId, viewerId, administratorId })
            {
                db.AccessEntries.Add(new AccessEntry
                {
                    SubjectKind = AccessSubjectKind.User,
                    SubjectId = subject,
                    Effect = AccessEffect.Deny,
                    Domain = AccessDomain.Features,
                    Actions = AccessAction.Read,
                    ScopeKind = AccessScopeKind.Object,
                    ScopeFeatureId = cave,
                });
            }

            await db.SaveChangesAsync();
        }
    }

    private IEnumerable<(string Who, HttpClient Client)> Denied =>
        [("denied editor", deniedEditor), ("denied viewer", deniedViewer)];

    private IEnumerable<(string Who, HttpClient Client)> Shown =>
        [("owner", owner), ("bystander", bystander), ("full administrator", deniedAdministrator)];

    // ---- documents attached to the cave ------------------------------------------------------

    [Fact]
    public async Task A_document_attached_to_the_cave_or_its_entrance_is_not_found_and_not_listed()
    {
        var onCave = await AttachedDocumentAsync("on-cave.txt", cave);
        var onEntrance = await AttachedDocumentAsync("on-entrance.txt", entrance);

        await ExpectWithheldAsync(onCave, onEntrance);
    }

    [Fact]
    public async Task A_document_also_attached_elsewhere_stays_and_the_cave_link_is_not_named()
    {
        var onBoth = await AttachedDocumentAsync("on-both.txt", cave, otherCave);

        foreach (var (who, client) in Denied.Concat(Shown))
        {
            (await client.GetAsync($"/api/v1/documents/{onBoth.DocumentId}")).StatusCode
                .ShouldBe(HttpStatusCode.OK, who);
            (await UnfiledAsync(client)).ShouldContain(onBoth.DocumentId, who);
        }

        // Its link to the other cave is shown; its link to the denied one is the cave's and stays shut.
        foreach (var (who, client) in Denied)
        {
            (await AttachmentFilesAsync(client, otherCave)).ShouldContain(onBoth.FileId, who);
            (await client.GetAsync($"/api/v1/attachments?entityType=feature&entityId={cave}")).StatusCode
                .ShouldBe(HttpStatusCode.NotFound, who);
        }

        (await AttachmentFilesAsync(bystander, cave)).ShouldContain(onBoth.FileId);
    }

    /// <summary>
    /// An attachment written on an earlier version's file, which a new version moves away from and
    /// only somebody naming that file puts back, says what the document is of like any other: of
    /// the cave alone it withholds the document, and beside a tie elsewhere the document stays.
    /// </summary>
    [Fact]
    public async Task An_attachment_of_an_earlier_version_is_a_tie_like_any_other()
    {
        var trip = await TripAsync("Invented trip elsewhere", otherCave);
        var (ofTheCave, caveFile) = await SupersededAsync("old-cave.txt");
        var (ofBoth, bothFile) = await SupersededAsync("old-both.txt");
        var (elsewhere, elsewhereFile) = await SupersededAsync("old-elsewhere.txt");
        var (currentOfTheCave, tripFile) = await SupersededAsync("old-trip.txt");
        await HangAsync(caveFile, "feature", entrance);
        await HangAsync(bothFile, "feature", cave);
        await HangAsync(bothFile, "feature", otherCave);
        await HangAsync(elsewhereFile, "tripLog", trip);
        await HangAsync(tripFile, "tripLog", trip);
        await HangAsync(currentOfTheCave.FileId, "feature", cave);

        await ExpectWithheldAsync(ofTheCave);
        await ExpectShownAsync(ofBoth, elsewhere, currentOfTheCave);
    }

    /// <summary>
    /// A report of a trip filed on it by an earlier version's file is an account of the same trip,
    /// and is withheld by the cave the trip names as one filed by its current file is.
    /// </summary>
    [Fact]
    public async Task A_report_filed_by_an_earlier_version_is_withheld_by_the_cave_its_trip_names()
    {
        var (into, intoFile) = await SupersededAsync("old-report.txt");
        var (past, pastFile) = await SupersededAsync("old-other-report.txt");
        await HangAsync(intoFile, "tripLog", await TripAsync("Invented trip into it", cave), "report");
        await HangAsync(pastFile, "tripLog", await TripAsync("Invented trip past it", otherCave), "report");

        await ExpectWithheldAsync(into);
        await ExpectShownAsync(past);
    }

    /// <summary>
    /// No route attaches a document to a file. A row that did would name nothing the document is
    /// of, so it is no tie elsewhere that keeps the cave's document open.
    /// </summary>
    [Fact]
    public async Task An_attachment_on_a_file_is_no_tie_elsewhere()
    {
        var ofTheCave = await AttachedDocumentAsync("on-a-file.txt", cave);
        var untied = await StoredDocumentAsync("untied");
        var other = await StoredDocumentAsync("other");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.Attachments.AddRange(
                Hung(ofTheCave, AttachedEntityType.StoredFile, other.FileId),
                Hung(untied, AttachedEntityType.StoredFile, other.FileId));
            await db.SaveChangesAsync();
        }

        await ExpectWithheldAsync(ofTheCave);
        await ExpectShownAsync(untied, other);
    }

    /// <summary>A document with a second version, and the file of its first.</summary>
    private async Task<(Stored Document, Guid EarlierFile)> SupersededAsync(string fileName)
    {
        var first = await UploadAsync(fileName, Encoding.UTF8.GetBytes($"invented {fileName} {Guid.NewGuid():N}"), "text/plain");
        var bytes = new ByteArrayContent(Encoding.UTF8.GetBytes($"invented again {fileName} {Guid.NewGuid():N}"));
        bytes.Headers.ContentType = new("text/plain");
        using var form = new MultipartFormDataContent { { bytes, "file", fileName } };
        var again = await owner.PostAsync($"/api/v1/files/{first}/versions", form);
        again.IsSuccessStatusCode.ShouldBeTrue(await again.Content.ReadAsStringAsync());
        var stored = await OpenToEveryAccountAsync(first);
        var current = await CurrentFileAsync(stored.DocumentId);
        current.ShouldNotBe(first);
        return (stored with { FileId = current }, first);
    }

    private async Task HangAsync(Guid file, string entityType, Guid entityId, string role = "document") =>
        await CreatedIdAsync(await owner.PostAsJsonAsync("/api/v1/attachments/", new
        {
            fileId = file, entityType, entityId, role, sortOrder = 0,
        }));

    [Fact]
    public async Task A_rule_written_on_the_document_itself_still_decides_the_document()
    {
        var allowed = await AttachedDocumentAsync("allowed.txt", cave);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = deniedViewerId,
                Effect = AccessEffect.Allow,
                Domain = AccessDomain.Documents,
                Actions = AccessAction.Read,
                ScopeKind = AccessScopeKind.Object,
                ScopeId = allowed.DocumentId,
            });
            await db.SaveChangesAsync();
        }

        (await deniedViewer.GetAsync($"/api/v1/documents/{allowed.DocumentId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await UnfiledAsync(deniedViewer)).ShouldContain(allowed.DocumentId);
        (await deniedEditor.GetAsync($"/api/v1/documents/{allowed.DocumentId}")).StatusCode
            .ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Search_leaves_out_a_document_of_the_cave_and_counts_without_it()
    {
        var onCave = await AttachedDocumentAsync("raport.txt", cave, text: $"Galerie inventata {nonce}");
        var onBoth = await AttachedDocumentAsync("jurnal.txt", cave, otherCave, text: $"Alta galerie {nonce}");
        await WaitForExtractionAsync(onCave.FileId);
        await WaitForExtractionAsync(onBoth.FileId);

        foreach (var (who, client) in Denied)
        {
            var found = await SearchAsync(client);
            found.Ids.ShouldBe([onBoth.DocumentId], who);
            found.Total.ShouldBe(1, who);
        }

        foreach (var (who, client) in Shown)
        {
            (await SearchAsync(client)).Total.ShouldBe(2, who);
        }
    }

    // ---- photographs --------------------------------------------------------------------------

    [Fact]
    public async Task A_photograph_of_the_cave_is_not_found_and_not_in_the_gallery()
    {
        var ofCave = await AttachedPhotoAsync("of-cave.png", cave);
        var ofBoth = await AttachedPhotoAsync("of-both.png", cave, otherCave);

        foreach (var (who, client) in Denied)
        {
            (await client.GetAsync($"/api/v1/photos/{ofCave.DocumentId}")).StatusCode
                .ShouldBe(HttpStatusCode.NotFound, who);
            (await client.GetAsync($"/api/v1/photos/{ofBoth.DocumentId}")).StatusCode
                .ShouldBe(HttpStatusCode.OK, who);
            var gallery = await GalleryAsync(client);
            gallery.ShouldNotContain(ofCave.DocumentId, who);
            gallery.ShouldContain(ofBoth.DocumentId, who);

            // Which visible pictures hang on the denied cave is the cave's fact.
            (await GalleryAsync(client, $"featureId={cave}")).ShouldBeEmpty(who);
        }

        foreach (var (who, client) in Shown)
        {
            (await client.GetAsync($"/api/v1/photos/{ofCave.DocumentId}")).StatusCode.ShouldBe(HttpStatusCode.OK, who);
            (await GalleryAsync(client, $"featureId={cave}"))
                .Order().ToList().ShouldBe([.. new[] { ofCave.DocumentId, ofBoth.DocumentId }.Order()], who);
        }
    }

    [Fact]
    public async Task An_album_about_the_cave_stays_but_does_not_name_it()
    {
        var album = await CreatedIdAsync(await owner.PostAsJsonAsync("/api/v1/albums", new
        {
            title = $"Invented album {marker}",
            description = (string?)null,
            visibility = "authenticated",
            cavingGroupId = (Guid?)null,
            subjectEntityType = "feature",
            subjectEntityId = cave,
        }));

        foreach (var (who, client) in Denied)
        {
            var shown = await client.GetFromJsonAsync<JsonElement>($"/api/v1/albums/{album}");
            shown.GetProperty("subjectEntityId").ValueKind.ShouldBe(JsonValueKind.Null, who);
            shown.GetProperty("subjectEntityType").ValueKind.ShouldBe(JsonValueKind.Null, who);
            (await AlbumsAboutAsync(client, cave)).ShouldNotContain(album, who);
        }

        foreach (var (who, client) in Shown)
        {
            (await client.GetFromJsonAsync<JsonElement>($"/api/v1/albums/{album}"))
                .GetProperty("subjectEntityId").GetGuid().ShouldBe(cave, who);
            (await AlbumsAboutAsync(client, cave)).ShouldContain(album, who);
        }
    }

    // ---- documents a column ties to the cave ------------------------------------------------

    [Fact]
    public async Task A_survey_source_and_a_drawing_a_survey_upload_stored_are_not_found_and_not_listed()
    {
        var source = await StoredDocumentAsync("source");
        var drawing = await StoredDocumentAsync("drawing");
        var listed = await StoredDocumentAsync("listed");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.SurveySources.Add(new SurveySource
            {
                CaveFeatureId = cave,
                DocumentId = source.DocumentId,
                Name = "Invented source",
                OriginalFileName = "invented.th",
            });

            var upload = SurveyUploadOfTheCave(db);
            db.SurveyUploadFiles.Add(new SurveyUploadFile
            {
                SurveyUploadId = upload.Id,
                Name = "listed.th",
                DocumentId = listed.DocumentId,
            });
            await db.SaveChangesAsync();
            await db.Documents.Where(d => d.Id == drawing.DocumentId)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.UploadBatchId, upload.UploadBatchId));
        }

        await ExpectWithheldAsync(source, drawing, listed);
    }

    [Fact]
    public async Task The_files_of_the_caves_model_and_point_cloud_are_not_found_and_not_listed()
    {
        var model = await StoredDocumentAsync("model");
        var tiles = await StoredDocumentAsync("tiles");
        var artefact = await StoredDocumentAsync("artefact");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.SurveyModels.Add(new SurveyModel
            {
                CaveFeatureId = cave,
                Name = $"Invented model {marker}",
                FileId = model.FileId,
                ConvertedFileId = tiles.FileId,
                Format = SurveyModelFormat.Lox,
                Status = SurveyModelStatus.Ready,
            });
            db.ScanArtifacts.Add(new ScanArtifact
            {
                SurveyUploadId = SurveyUploadOfTheCave(db).Id,
                Format = "laz",
                FileId = artefact.FileId,
                Sha256 = new string('0', 64),
                StepId = "pointcloud.inspect",
                Tool = "invented",
                ParamsHash = new string('0', 64),
            });
            await db.SaveChangesAsync();
        }

        await ExpectWithheldAsync(model, tiles, artefact);
    }

    [Fact]
    public async Task A_document_a_pipeline_published_and_a_map_sheets_picture_are_not_found_and_not_listed()
    {
        var published = await StoredDocumentAsync("published");
        var picture = await StoredDocumentAsync("picture");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var project = new PipelineProject
            {
                CaveFeatureId = cave,
                Name = $"invented-{marker}",
                RepositoryUrl = $"https://git.invalid/invented-{marker}.git",
                Branch = "main",
                Watching = false,
                CreatedBy = ownerId,
                OwnerUserId = ownerId,
                Visibility = Visibility.Private,
            };
            db.PipelineProjects.Add(project);
            db.PipelineSlots.Add(new PipelineSlot
            {
                PipelineProjectId = project.Id,
                TargetId = "main",
                OutputId = "plan",
                Role = PipelineSlotRole.Document,
                CaveFeatureId = cave,
                DocumentId = published.DocumentId,
            });
            db.RasterMaps.Add(new RasterMap
            {
                Id = Guid.CreateVersion7(),
                CaveFeatureId = cave,
                Title = $"Invented sheet {marker}",
                DocumentId = picture.DocumentId,
                OwnerUserId = ownerId,
            });
            await db.SaveChangesAsync();
        }

        await ExpectWithheldAsync(published, picture);
    }

    /// <summary>
    /// The sources of the map: a layer and a georeferenced sheet tied to the cave are kept from the
    /// denied, and so are the files they were made from, each of a sheet's four and whatever hangs
    /// on either. The same files of a layer and a sheet of no cave stay everybody's.
    /// </summary>
    [Fact]
    public async Task The_files_behind_a_layer_and_a_map_of_the_cave_are_not_found_and_not_listed()
    {
        var layerSource = await StoredDocumentAsync("layer-source");
        var picture = await StoredDocumentAsync("map-picture");
        var page = await StoredDocumentAsync("map-page");
        var master = await StoredDocumentAsync("map-master");
        var preview = await StoredDocumentAsync("map-preview");
        var onLayer = await StoredDocumentAsync("on-layer");
        var onMap = await StoredDocumentAsync("on-map");
        var freeSource = await StoredDocumentAsync("free-source");
        var freePicture = await StoredDocumentAsync("free-picture");
        var onFreeLayer = await StoredDocumentAsync("on-free-layer");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var layer = new Geofile
            {
                Name = $"Invented layer {marker}", FileId = layerSource.FileId, OwnerUserId = ownerId, CaveFeatureId = cave,
            };
            var map = new GeoreferencedMap
            {
                Name = $"Invented map {marker}", FileId = picture.FileId, SourceFileId = page.FileId,
                MasterFileId = master.FileId, PreviewFileId = preview.FileId, OwnerUserId = ownerId, CaveFeatureId = cave,
            };
            var freeLayer = new Geofile
            {
                Name = $"Invented free layer {marker}", FileId = freeSource.FileId, OwnerUserId = ownerId,
            };
            db.Geofiles.AddRange(layer, freeLayer);
            db.GeoreferencedMaps.AddRange(map, new GeoreferencedMap
            {
                Name = $"Invented free map {marker}", FileId = freePicture.FileId, OwnerUserId = ownerId,
            });
            db.Attachments.AddRange(
                Hung(onLayer, AttachedEntityType.Geofile, layer.Id),
                Hung(onMap, AttachedEntityType.GeoreferencedMap, map.Id),
                Hung(onFreeLayer, AttachedEntityType.Geofile, freeLayer.Id));
            await db.SaveChangesAsync();
        }

        await ExpectWithheldAsync(layerSource, picture, page, master, preview, onLayer, onMap);
        await ExpectShownAsync(freeSource, freePicture, onFreeLayer);
    }

    /// <summary>
    /// What a phone recorded in the cave: a file on the recording is the recording's cave's; one on
    /// a scan is of the place that was scanned, which may be another cave's, or without a place of
    /// the recording's cave.
    /// </summary>
    [Fact]
    public async Task The_files_of_a_recording_in_the_cave_and_of_its_scans_are_not_found_and_not_listed()
    {
        var onRecording = await StoredDocumentAsync("on-recording");
        var onPlacedScan = await StoredDocumentAsync("on-placed-scan");
        var onLooseScan = await StoredDocumentAsync("on-loose-scan");
        var onScanElsewhere = await StoredDocumentAsync("on-scan-elsewhere");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            TripRecordingPoint Scan(Guid? place) => new()
            {
                Id = Guid.CreateVersion7(), PlaceFeatureId = place, ScannedAt = DateTimeOffset.UtcNow,
            };
            var placed = Scan(entrance);
            var loose = Scan(null);
            var elsewhere = Scan(otherCave);
            var recording = new TripRecording
            {
                Id = Guid.CreateVersion7(), CaveFeatureId = cave, Title = $"Invented recording {marker}",
                StartedAt = DateTimeOffset.UtcNow, OwnerUserId = ownerId, Points = [placed, loose, elsewhere],
            };
            db.TripRecordings.Add(recording);
            db.Attachments.AddRange(
                Hung(onRecording, AttachedEntityType.TripRecording, recording.Id),
                Hung(onPlacedScan, AttachedEntityType.TripRecordingPoint, placed.Id),
                Hung(onLooseScan, AttachedEntityType.TripRecordingPoint, loose.Id),
                Hung(onScanElsewhere, AttachedEntityType.TripRecordingPoint, elsewhere.Id));
            await db.SaveChangesAsync();
        }

        await ExpectWithheldAsync(onRecording, onPlacedScan, onLooseScan);
        await ExpectShownAsync(onScanElsewhere);
    }

    /// <summary>
    /// A linked repository's shares list the documents it published into the cave, and its data
    /// routes name the cave's stations and the features they are bound to; both are signed-in
    /// routes, so the person the cave is denied to is told there is no such repository.
    /// </summary>
    [Fact]
    public async Task The_signed_in_routes_of_a_repository_linked_to_the_cave_answer_not_found()
    {
        Guid projectId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var project = new PipelineProject
            {
                CaveFeatureId = cave,
                Name = $"invented-{marker}",
                RepositoryUrl = $"https://git.invalid/invented-{marker}.git",
                Branch = "main",
                Watching = false,
                CreatedBy = ownerId,
                OwnerUserId = ownerId,
                Visibility = Visibility.Authenticated,
            };
            db.PipelineProjects.Add(project);
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        string[] routes = [$"/api/v1/pipeline-projects/{projectId}/shares", $"/api/v1/pipeline-projects/{projectId}/data/stations?kind=entrance"];
        foreach (var route in routes)
        {
            foreach (var (who, client) in Denied)
            {
                (await client.GetAsync(route)).StatusCode.ShouldBe(HttpStatusCode.NotFound, $"{who} {route}");
            }

            var answered = await owner.GetAsync(route);
            answered.StatusCode.ShouldBe(HttpStatusCode.OK, $"{route} {await answered.Content.ReadAsStringAsync()}");
        }
    }

    // ---- reports filed on a trip or a camp ----------------------------------------------------

    /// <summary>
    /// A report filed on a trip or a camp hangs on the trip, which the denied person still reads,
    /// so its ties alone would keep it theirs; it is withheld because it names the denied cave —
    /// beside a cave they may read, which does not save it. The trip and the camp stay, with the
    /// cave's link redacted, and a report of a trip that names only the readable cave stays too.
    /// </summary>
    [Fact]
    public async Task A_report_filed_on_a_trip_or_a_camp_naming_the_cave_is_withheld_while_the_trip_stays()
    {
        var trip = await TripAsync("Invented trip", cave, otherCave);
        var elsewhere = await TripAsync("Invented trip elsewhere", otherCave);
        var camp = await CreatedIdAsync(await owner.PostAsJsonAsync("/api/v1/expeditions/", new
        {
            name = $"Invented camp {marker}",
            description = "An invented camp.",
            startDate = "2026-07-01",
            endDate = "2026-07-14",
            visibility = "authenticated",
        }));
        var joined = await owner.PostAsJsonAsync($"/api/v1/expeditions/{camp}/trips", new { tripLogId = trip });
        joined.StatusCode.ShouldBe(HttpStatusCode.OK, await joined.Content.ReadAsStringAsync());

        var tripReport = await FiledReportAsync($"/api/v1/trip-logs/{trip}/report");
        var campReport = await FiledReportAsync($"/api/v1/expeditions/{camp}/report");
        var keptReport = await FiledReportAsync($"/api/v1/trip-logs/{elsewhere}/report");

        // A club's own account, filed by hand in the same slot, names what the trip names too.
        var clubFile = await UploadAsync(
            "club-report.txt", Encoding.UTF8.GetBytes($"Galerie inventata {nonce}"), "text/plain");
        var attached = await owner.PostAsJsonAsync("/api/v1/attachments/", new
        {
            fileId = clubFile,
            entityType = "tripLog",
            entityId = trip,
            role = "report",
            sortOrder = 0,
        });
        attached.StatusCode.ShouldBe(HttpStatusCode.Created, await attached.Content.ReadAsStringAsync());
        var clubReport = await OpenToEveryAccountAsync(clubFile);
        await WaitForExtractionAsync(clubFile);

        foreach (var (who, client) in Denied)
        {
            foreach (var report in new[] { tripReport, campReport, clubReport })
            {
                (await client.GetAsync($"/api/v1/documents/{report.DocumentId}")).StatusCode
                    .ShouldBe(HttpStatusCode.NotFound, $"{who} document {report.DocumentId}");
                (await client.GetAsync($"/api/v1/files/{report.FileId}")).StatusCode
                    .ShouldBe(HttpStatusCode.NotFound, $"{who} file {report.FileId}");
            }

            var onTrip = await AttachmentFilesAsync(client, "tripLog", trip);
            onTrip.ShouldNotContain(tripReport.FileId, who);
            onTrip.ShouldNotContain(clubReport.FileId, who);
            (await AttachmentFilesAsync(client, "expedition", camp)).ShouldNotContain(campReport.FileId, who);
            (await SearchAsync(client)).Total.ShouldBe(0, who);

            // The trip itself stays theirs, naming the cave they may read and not the denied one.
            var shown = await ReadJsonAsync(await client.GetAsync($"/api/v1/trip-logs/{trip}"));
            var caves = shown.GetProperty("caveIds").EnumerateArray().Select(c => c.GetGuid()).ToList();
            caves.ShouldBe([otherCave], who);
            (await client.GetAsync($"/api/v1/expeditions/{camp}")).StatusCode.ShouldBe(HttpStatusCode.OK, who);

            // A report of a trip that names only the cave they may read is theirs.
            (await client.GetAsync($"/api/v1/documents/{keptReport.DocumentId}")).StatusCode
                .ShouldBe(HttpStatusCode.OK, who);
            (await AttachmentFilesAsync(client, "tripLog", elsewhere)).ShouldContain(keptReport.FileId, who);
        }

        foreach (var (who, client) in Shown)
        {
            foreach (var report in new[] { tripReport, campReport, clubReport })
            {
                (await client.GetAsync($"/api/v1/documents/{report.DocumentId}")).StatusCode
                    .ShouldBe(HttpStatusCode.OK, $"{who} document {report.DocumentId}");
                (await client.GetAsync($"/api/v1/files/{report.FileId}")).StatusCode
                    .ShouldBe(HttpStatusCode.OK, $"{who} file {report.FileId}");
            }

            var onTrip = await AttachmentFilesAsync(client, "tripLog", trip);
            onTrip.ShouldContain(tripReport.FileId, who);
            onTrip.ShouldContain(clubReport.FileId, who);
            (await AttachmentFilesAsync(client, "expedition", camp)).ShouldContain(campReport.FileId, who);
            (await SearchAsync(client)).Ids.ShouldContain(clubReport.DocumentId, who);
        }
    }

    /// <summary>
    /// Building a trip's or a camp's report again takes the earlier one off it and leaves it in the
    /// library, hanging on nothing: it still names the caves it named, and stays kept from whoever
    /// one of them is denied to. An earlier report about the readable cave alone stays theirs.
    /// </summary>
    [Fact]
    public async Task A_report_replaced_by_a_newer_one_is_still_withheld()
    {
        var trip = await TripAsync("Invented trip", cave, otherCave);
        var elsewhere = await TripAsync("Invented trip elsewhere", otherCave);
        var camp = await CreatedIdAsync(await owner.PostAsJsonAsync("/api/v1/expeditions/", new
        {
            name = $"Invented camp {marker}",
            startDate = "2026-07-01",
            endDate = "2026-07-14",
            visibility = "authenticated",
        }));
        var joined = await owner.PostAsJsonAsync($"/api/v1/expeditions/{camp}/trips", new { tripLogId = trip });
        joined.StatusCode.ShouldBe(HttpStatusCode.OK, await joined.Content.ReadAsStringAsync());

        List<Stored> earlier = [], kept = [];
        foreach (var route in new[] { $"/api/v1/trip-logs/{trip}/report", $"/api/v1/expeditions/{camp}/report" })
        {
            earlier.Add(await FiledReportAsync(route));
            earlier.Add(await FiledReportAsync(route));
            await FiledReportAsync(route);
        }

        kept.Add(await FiledReportAsync($"/api/v1/trip-logs/{elsewhere}/report"));
        await FiledReportAsync($"/api/v1/trip-logs/{elsewhere}/report");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var files = earlier.Concat(kept).Select(e => e.FileId).ToList();
            (await db.Attachments.CountAsync(a => files.Contains(a.FileId))).ShouldBe(0, "the fixture: they hang on nothing");
        }

        await ExpectWithheldAsync([.. earlier]);
        await ExpectShownAsync([.. kept]);
    }

    // ---- write-ups filed again ----------------------------------------------------------------

    /// <summary>
    /// Filing a trip's or a camp's write-up again makes a second version of the one document, and
    /// leaves nothing loose in the library. Who reads the trip reads the new version and not the
    /// earlier one; nor does somebody who may change the trip, who may change the document through
    /// it. A cave denied to somebody keeps both versions from them.
    /// </summary>
    [Fact]
    public async Task A_write_up_filed_again_is_a_new_version_whose_earlier_one_stays_with_the_document_s_own()
    {
        var (trip, camp) = await TripInCampAsync(cave, otherCave);
        var (editorId, editor) = await UserAsync(GlobalRoles.Viewer, "ted");
        await MayChangeAsync(editorId, trip, camp);

        foreach (var (route, record) in Reports(trip, camp))
        {
            var first = await FileAsync(owner, route);
            await WaitForExtractionAsync(first.FileId);
            var second = await FileAsync(owner, route);

            second.DocumentId.ShouldBe(first.DocumentId, route);
            second.FileId.ShouldNotBe(first.FileId, route);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
                (await db.Documents.CountAsync(d => d.WriteUpOfId == record)).ShouldBe(1, route);
                (await db.DocumentVersions.Where(v => v.DocumentId == first.DocumentId)
                    .OrderBy(v => v.VersionNumber).Select(v => v.IsCurrent).ToListAsync()).ShouldBe([false, true], route);
                (await db.Attachments.Where(a => a.EntityId == record).Select(a => a.FileId).ToListAsync())
                    .ShouldBe([second.FileId], route);
            }

            (await UnfiledAsync(owner)).Count(id => id == first.DocumentId).ShouldBe(1, route);
            (await StatusAsync(owner, first.FileId)).ShouldBe(HttpStatusCode.OK, route);
            var history = await ReadJsonAsync(await owner.GetAsync($"/api/v1/files/{second.FileId}/versions"));
            history.GetArrayLength().ShouldBe(2, route);

            foreach (var (who, client) in new[] { ("bystander", bystander), ("trip editor", editor) })
            {
                (await StatusAsync(client, second.FileId)).ShouldBe(HttpStatusCode.OK, $"{who} {route}");
                (await StatusAsync(client, first.FileId)).ShouldBe(HttpStatusCode.NotFound, $"{who} {route}");
                (await client.GetAsync($"/api/v1/files/{second.FileId}/versions")).StatusCode
                    .ShouldBe(HttpStatusCode.Forbidden, $"{who} {route}");
            }

            // Through the trip they may change the document, and still neither edit nor remove what
            // they may not open.
            var dated = new { documentDate = "2026-07-02" };
            (await editor.PutAsJsonAsync($"/api/v1/files/{second.FileId}", dated)).StatusCode
                .ShouldBe(HttpStatusCode.OK, route);
            (await editor.PutAsJsonAsync($"/api/v1/files/{first.FileId}", dated)).StatusCode
                .ShouldBe(HttpStatusCode.NotFound, route);
            (await editor.DeleteAsync($"/api/v1/files/{first.FileId}")).StatusCode
                .ShouldBe(HttpStatusCode.NotFound, route);
            (await StatusAsync(owner, first.FileId)).ShouldBe(HttpStatusCode.OK, route);

            foreach (var (who, client) in Denied)
            {
                (await StatusAsync(client, first.FileId)).ShouldBe(HttpStatusCode.NotFound, $"{who} {route}");
                (await StatusAsync(client, second.FileId)).ShouldBe(HttpStatusCode.NotFound, $"{who} {route}");
                (await client.GetAsync($"/api/v1/files/{second.FileId}/versions")).StatusCode
                    .ShouldBe(HttpStatusCode.NotFound, $"{who} {route}");
            }
        }
    }

    /// <summary>
    /// A cave taken off the trip is still named in the write-up made before. What withholds a
    /// write-up is read from what the trip names now, so the person the cave is denied to may open
    /// the new version — and, being able to change the trip, would be handed the earlier one with
    /// it, by its address and by a search of old versions, were it not kept to the document's own.
    /// </summary>
    [Fact]
    public async Task An_earlier_write_up_naming_a_cave_since_taken_off_the_trip_is_not_opened_through_the_trip()
    {
        var (trip, camp) = await TripInCampAsync(cave, otherCave);
        await MayChangeAsync(deniedViewerId, trip, camp);
        List<(string Route, Stored Earlier)> filed = [];
        foreach (var (route, _) in Reports(trip, camp))
        {
            var earlier = await FileAsync(owner, route);
            await WaitForExtractionAsync(earlier.FileId);
            filed.Add((route, earlier));
        }

        var edited = await owner.PutWithIfMatchAsync($"/api/v1/trip-logs/{trip}", TripBody("Invented quiet trip", otherCave));
        edited.StatusCode.ShouldBe(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync());

        foreach (var (route, earlier) in filed)
        {
            var now = await FileAsync(owner, route);
            now.DocumentId.ShouldBe(earlier.DocumentId, route);
            (await StatusAsync(deniedViewer, now.FileId)).ShouldBe(HttpStatusCode.OK, route);
            (await StatusAsync(deniedViewer, earlier.FileId)).ShouldBe(HttpStatusCode.NotFound, route);

            // The bytes, the small picture, a page's picture and a page's words each have an address
            // of their own. Whoever may open the file is handed a signed one; naming the file is not
            // enough, and no reading that would sign one is given to the person denied the cave.
            foreach (var part in new[] { "content", "thumbnail", "pages/1/render", "pages/1/text" })
            {
                (await deniedViewer.GetAsync($"/api/v1/files/{earlier.FileId}/{part}")).IsSuccessStatusCode
                    .ShouldBeFalse($"{part} {route}");
            }

            // Nor can they hang it on the trip they may change and read it there.
            var hung = await deniedViewer.PostAsJsonAsync(
                "/api/v1/attachments/",
                new { fileId = earlier.FileId, entityType = "tripLog", entityId = trip, role = "document", sortOrder = 0 });
            (await hung.Content.ReadAsStringAsync()).ShouldContain("attachment.file_not_found", Case.Sensitive, route);
            (await deniedViewer.GetAsync($"/api/v1/files/{now.FileId}/versions")).StatusCode
                .ShouldBe(HttpStatusCode.Forbidden, route);
        }

        // Only the earlier texts carry the word the trip's title had then.
        (await OldVersionsFoundAsync(owner)).ShouldBe(filed.Select(f => f.Earlier.DocumentId), ignoreOrder: true);
        (await OldVersionsFoundAsync(deniedViewer)).ShouldBeEmpty();
    }

    /// <summary>
    /// A write-up somebody has made something else of is not written over: a copy a person sent
    /// back under the same name, one opened to a wider audience or shared by a rule, one on a
    /// shelf, in an album or on something else, and one another person filed. The new one is a
    /// document of its own, and the earlier keeps the version it had.
    /// </summary>
    [Fact]
    public async Task A_write_up_somebody_took_hold_of_is_left_as_it_is_and_a_new_document_is_filed()
    {
        var (trip, camp) = await TripInCampAsync(otherCave);
        foreach (var (route, _) in Reports(trip, camp))
        {
            var filer = owner;
            foreach (var (what, take) in Holds())
            {
                var earlier = await FileAsync(owner, route);
                await take(earlier);
                filer = what == "filed by somebody else" ? deniedAdministrator : owner;
                var held = await CurrentFileAsync(earlier.DocumentId);

                var now = await FileAsync(filer, route);

                now.DocumentId.ShouldNotBe(earlier.DocumentId, $"{what} {route}");
                (await CurrentFileAsync(earlier.DocumentId)).ShouldBe(held, $"{what} {route}");
                (await CurrentFileAsync(now.DocumentId)).ShouldBe(now.FileId, $"{what} {route}");
                (await StatusAsync(owner, held)).ShouldBe(HttpStatusCode.OK, $"{what} {route}");
            }
        }
    }

    private IEnumerable<(string What, Func<Stored, Task> Take)> Holds() =>
    [
        ("a person's own version", async filed =>
        {
            string name;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                name = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().StoredFiles
                    .Where(f => f.Id == filed.FileId).Select(f => f.OriginalName).SingleAsync();
            }

            using var form = new MultipartFormDataContent
            {
                { new ByteArrayContent(Encoding.UTF8.GetBytes($"corrected by hand {Guid.NewGuid():N}")), "file", name },
            };
            var sent = await owner.PostAsync($"/api/v1/files/{filed.FileId}/versions", form);
            sent.StatusCode.ShouldBe(HttpStatusCode.Created, await sent.Content.ReadAsStringAsync());
        }),
        ("a wider audience", filed => OpenToEveryAccountAsync(filed.FileId)),
        ("a rule naming it", filed => AddAsync(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = deniedViewerId,
            Effect = AccessEffect.Allow,
            Domain = AccessDomain.Documents,
            Actions = AccessAction.Read,
            ScopeKind = AccessScopeKind.Object,
            ScopeId = filed.DocumentId,
        })),
        ("a shelf", async filed =>
        {
            var shelf = await CreatedIdAsync(await deniedAdministrator.PostAsJsonAsync(
                "/api/v1/cabinets/", new { name = $"Invented shelf {Guid.NewGuid():N}" }));
            (await deniedAdministrator.PutAsync($"/api/v1/cabinets/{shelf}/documents/{filed.DocumentId}", null))
                .IsSuccessStatusCode.ShouldBeTrue();
        }),
        ("an album", async filed =>
        {
            var album = new Album { Title = $"Invented album {Guid.NewGuid():N}", OwnerUserId = ownerId };
            await AddAsync(album);
            await AddAsync(new AlbumItem { AlbumId = album.Id, DocumentId = filed.DocumentId });
        }),
        ("attached elsewhere", filed => AddAsync(new Attachment
        {
            FileId = filed.FileId, FeatureId = otherCave, Role = AttachmentRole.Document,
        })),
        ("filed by somebody else", _ => Task.CompletedTask),
    ];

    private async Task AddAsync(object row)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.Add(row);
        await db.SaveChangesAsync();
    }

    private static (string Route, Guid Record)[] Reports(Guid trip, Guid camp) =>
        [($"/api/v1/trip-logs/{trip}/report", trip), ($"/api/v1/expeditions/{camp}/report", camp)];

    /// <summary>A trip about the given caves whose title carries the searched word, in a camp of its own.</summary>
    private async Task<(Guid Trip, Guid Camp)> TripInCampAsync(params Guid[] caveIds)
    {
        var trip = await CreatedIdAsync(await owner.PostAsJsonAsync("/api/v1/trip-logs/", TripBody($"Invented {nonce}", caveIds)));
        var camp = await CreatedIdAsync(await owner.PostAsJsonAsync("/api/v1/expeditions/", new
        {
            name = $"Invented camp {marker}",
            startDate = "2026-07-01",
            endDate = "2026-07-14",
            visibility = "authenticated",
        }));
        var joined = await owner.PostAsJsonAsync($"/api/v1/expeditions/{camp}/trips", new { tripLogId = trip });
        joined.StatusCode.ShouldBe(HttpStatusCode.OK, await joined.Content.ReadAsStringAsync());
        return (trip, camp);
    }

    private object TripBody(string title, params Guid[] caveIds) => new
    {
        title = $"{title} {marker}",
        tripDate = "2026-07-02",
        caveIds,
        participants = new[] { new { newCaverName = $"Invented caver {marker}" } },
        visibility = "authenticated",
    };

    /// <summary>Lets somebody change the trip and the camp, and gives them no right over documents.</summary>
    private async Task MayChangeAsync(Guid userId, Guid trip, Guid camp)
    {
        foreach (var (domain, record) in new[] { (AccessDomain.TripLogs, trip), (AccessDomain.Expeditions, camp) })
        {
            await AddAsync(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = userId,
                Effect = AccessEffect.Allow,
                Domain = domain,
                Actions = AccessAction.Read | AccessAction.Write,
                ScopeKind = AccessScopeKind.Object,
                ScopeId = record,
            });
        }
    }

    /// <summary>The write-up the route files, left with the audience it is given.</summary>
    private static async Task<Stored> FileAsync(HttpClient client, string route)
    {
        var kept = await client.PostAsync(route, null);
        var payload = await kept.Content.ReadAsStringAsync();
        kept.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        var report = JsonDocument.Parse(payload).RootElement;
        return new Stored(report.GetProperty("fileId").GetGuid(), report.GetProperty("documentId").GetGuid());
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, Guid fileId) =>
        (await client.GetAsync($"/api/v1/files/{fileId}")).StatusCode;

    private async Task<Guid> CurrentFileAsync(Guid documentId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await (from f in db.StoredFiles.AsNoTracking()
                      join v in db.DocumentVersions.AsNoTracking() on f.DocumentVersionId equals v.Id
                      where v.DocumentId == documentId && v.IsCurrent
                      orderby f.CreatedAt, f.Id
                      select f.Id).FirstAsync();
    }

    private async Task<List<Guid>> OldVersionsFoundAsync(HttpClient client)
    {
        var found = (await ReadJsonAsync(await client.GetAsync($"/api/v1/search?q={nonce}&includeSuperseded=true")))
            .GetProperty("documents").GetProperty("items");
        return [.. found.EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];
    }

    // ---- the three forms of the rule ----------------------------------------------------------

    /// <summary>
    /// The single read, the lists and the search answer from three forms of one rule; for every
    /// caller here they have to name the same documents, or one door shows what another hides.
    /// </summary>
    [Fact]
    public async Task The_evaluator_the_list_filter_and_the_search_fragment_agree()
    {
        var onCave = await AttachedDocumentAsync("parity-cave.txt", cave);
        var onBoth = await AttachedDocumentAsync("parity-both.txt", cave, otherCave);
        var onEntrance = await AttachedDocumentAsync("parity-entrance.txt", entrance);

        Guid[] candidates = [onCave.DocumentId, onBoth.DocumentId, onEntrance.DocumentId];
        using var reading = factory.Services.CreateScope();
        var readDb = reading.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var access = reading.ServiceProvider.GetRequiredService<IAccessService>();
        var connection = readDb.Database.GetDbConnection();
        var documents = await readDb.Documents.AsNoTracking().Where(d => candidates.Contains(d.Id)).ToListAsync();

        foreach (var (name, userId) in users)
        {
            var ctx = await AccessContextResolver.ResolveAsync(readDb, userId);
            var ef = await readDb.Documents.AsNoTracking()
                .VisibleTo(ctx, AccessDomain.Documents, null, (readDb.CabinetDocuments, readDb.Cabinets))
                .Where(d => candidates.Contains(d.Id))
                .Select(d => d.Id).OrderBy(id => id).ToListAsync();

            var (fragment, parameters) = AccessSql.VisibleToFragment(ctx, AccessDomain.Documents, "d");
            parameters.Add("candidate_ids", AccessSql.UuidArray(candidates));
            var sql = (await connection.QueryAsync<Guid>(
                    $"SELECT d.id FROM documents d WHERE d.id = ANY(@candidate_ids) AND {fragment}", parameters))
                .OrderBy(id => id).ToList();

            var evaluated = new List<Guid>();
            foreach (var document in documents)
            {
                if (AccessEvaluator.Decide(
                        ctx, AccessDomain.Documents, AccessAction.Read, await access.FactsOfAsync(document)).Allowed)
                {
                    evaluated.Add(document.Id);
                }
            }

            sql.ShouldBe(ef, name);
            evaluated.Order().ToList().ShouldBe(ef, name);
            if (name.StartsWith("denied", StringComparison.Ordinal))
            {
                ef.ShouldBe([onBoth.DocumentId], name);
            }
            else
            {
                ef.Count.ShouldBe(3, name);
            }
        }
    }

    // ---- helpers ------------------------------------------------------------------------------

    private sealed record Stored(Guid FileId, Guid DocumentId);

    /// <summary>
    /// Each document is refused by its own address, by its file's address and by the inbox of
    /// unfiled documents to both denied people, and answered to everyone else.
    /// </summary>
    private async Task ExpectWithheldAsync(params Stored[] documents)
    {
        foreach (var (who, client) in Denied)
        {
            var unfiled = await UnfiledAsync(client);
            foreach (var document in documents)
            {
                (await client.GetAsync($"/api/v1/documents/{document.DocumentId}")).StatusCode
                    .ShouldBe(HttpStatusCode.NotFound, $"{who} document {document.DocumentId}");
                (await client.GetAsync($"/api/v1/files/{document.FileId}")).StatusCode
                    .ShouldBe(HttpStatusCode.NotFound, $"{who} file {document.FileId}");
                unfiled.ShouldNotContain(document.DocumentId, who);
            }
        }

        foreach (var (who, client) in Shown)
        {
            var unfiled = await UnfiledAsync(client);
            foreach (var document in documents)
            {
                (await client.GetAsync($"/api/v1/documents/{document.DocumentId}")).StatusCode
                    .ShouldBe(HttpStatusCode.OK, $"{who} document {document.DocumentId}");
                (await client.GetAsync($"/api/v1/files/{document.FileId}")).StatusCode
                    .ShouldBe(HttpStatusCode.OK, $"{who} file {document.FileId}");
                unfiled.ShouldContain(document.DocumentId, who);
            }
        }
    }

    /// <summary>Each document is answered to the denied and to everyone else alike.</summary>
    private async Task ExpectShownAsync(params Stored[] documents)
    {
        foreach (var (who, client) in Denied.Concat(Shown))
        {
            foreach (var document in documents)
            {
                (await client.GetAsync($"/api/v1/documents/{document.DocumentId}")).StatusCode
                    .ShouldBe(HttpStatusCode.OK, $"{who} document {document.DocumentId}");
            }
        }
    }

    /// <summary>An attachment of the document on something that is not a feature, unsaved.</summary>
    private static Attachment Hung(Stored document, AttachedEntityType type, Guid entityId) => new()
    {
        FileId = document.FileId, EntityType = type, EntityId = entityId, Role = AttachmentRole.Document,
    };

    /// <summary>A survey upload of the cave, with the survey and the upload batch it needs, added unsaved.</summary>
    private SurveyUpload SurveyUploadOfTheCave(SilexGisDbContext db)
    {
        var survey = new CaveSurvey { CaveFeatureId = cave, Title = $"Invented survey {Guid.NewGuid():N}" };
        var batch = new UploadBatch { StartedByUserId = ownerId };
        var upload = new SurveyUpload
        {
            SurveyTitle = $"Invented upload {marker}",
            CaveFeatureId = cave,
            CaveSurveyId = survey.Id,
            UploadBatchId = batch.Id,
            RequestedBy = ownerId,
        };
        db.CaveSurveys.Add(survey);
        db.UploadBatches.Add(batch);
        db.SurveyUploads.Add(upload);
        return upload;
    }

    private async Task<Stored> AttachedDocumentAsync(string fileName, Guid first, Guid? second = null, string? text = null)
    {
        var file = await UploadAsync(fileName, Encoding.UTF8.GetBytes(text ?? $"invented {fileName} {Guid.NewGuid():N}"), "text/plain");
        return await AttachAsync(file, first, second);
    }

    private async Task<Stored> AttachedPhotoAsync(string fileName, Guid first, Guid? second = null)
    {
        using var image = new MagickImage(MagickColors.SlateGray, 32, 32);
        image.Comment = $"{fileName} {Guid.NewGuid()}";
        var file = await UploadAsync(fileName, image.ToByteArray(MagickFormat.Png), "image/png");
        return await AttachAsync(file, first, second, "photoInterior");
    }

    private async Task<Stored> AttachAsync(Guid file, Guid first, Guid? second, string role = "document")
    {
        foreach (var target in second is { } other ? new[] { first, other } : [first])
        {
            var response = await owner.PostAsJsonAsync("/api/v1/attachments/", new
            {
                fileId = file,
                entityType = "feature",
                entityId = target,
                role,
                sortOrder = 0,
            });
            response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        }

        return await OpenToEveryAccountAsync(file);
    }

    private async Task<Guid> UploadAsync(string fileName, byte[] bytes, string mediaType)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new(mediaType);
        using var form = new MultipartFormDataContent { { content, "file", fileName } };
        var response = await owner.PostAsync("/api/v1/files/?allowDuplicate=true", form);
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>A survey-shaped document stored the way the survey and pipeline writers store one.</summary>
    private async Task<Stored> StoredDocumentAsync(string name)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
        var bytes = Encoding.UTF8.GetBytes($"invented survey file {name} {Guid.NewGuid():N}");
        string path;
        await using (var content = new MemoryStream(bytes))
        {
            path = await store.SaveAsync(content, ".lox");
        }

        var created = scope.ServiceProvider.GetRequiredService<DocumentWriteService>().Create(
            new StoredContent(path, name + ".lox", "application/octet-stream", bytes.Length,
                Convert.ToHexStringLower(SHA256.HashData(bytes)), FileKind.Survey),
            $"{name} {marker}",
            ownerId,
            ownerId);
        await db.SaveChangesAsync();
        return await OpenToEveryAccountAsync(created.File.Id);
    }

    /// <summary>
    /// Gives the document the audience every signed-in account falls inside — the one a survey
    /// drawing copies from an open cave — so a viewer reaches it by its own audience.
    /// </summary>
    private async Task<Stored> OpenToEveryAccountAsync(Guid fileId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var documentId = await (from f in db.StoredFiles.AsNoTracking()
                                join v in db.DocumentVersions.AsNoTracking() on f.DocumentVersionId equals v.Id
                                where f.Id == fileId
                                select v.DocumentId).SingleAsync();
        await db.Documents.Where(d => d.Id == documentId)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Visibility, Visibility.Authenticated));
        return new Stored(fileId, documentId);
    }

    private static async Task<List<Guid>> UnfiledAsync(HttpClient client)
    {
        var page = await ReadJsonAsync(await client.GetAsync("/api/v1/documents/unfiled?pageSize=100"));
        return [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];
    }

    private static Task<List<Guid>> AttachmentFilesAsync(HttpClient client, Guid featureId) =>
        AttachmentFilesAsync(client, "feature", featureId);

    private static async Task<List<Guid>> AttachmentFilesAsync(HttpClient client, string entityType, Guid entityId)
    {
        var listed = await ReadJsonAsync(await client.GetAsync($"/api/v1/attachments?entityType={entityType}&entityId={entityId}"));
        var rows = listed.ValueKind == JsonValueKind.Array ? listed : listed.GetProperty("items");
        return [.. rows.EnumerateArray().Select(i => i.GetProperty("fileId").GetGuid())];
    }

    /// <summary>A trip every signed-in account may read, about the given caves.</summary>
    private async Task<Guid> TripAsync(string title, params Guid[] caveIds) =>
        await CreatedIdAsync(await owner.PostAsJsonAsync("/api/v1/trip-logs/", new
        {
            title = $"{title} {marker}",
            tripDate = "2026-07-02",
            caveIds,
            participants = new[] { new { newCaverName = $"Invented caver {marker}" } },
            visibility = "authenticated",
        }));

    /// <summary>The write-up the route builds, filed on its trip or camp and given every account's audience.</summary>
    private async Task<Stored> FiledReportAsync(string route)
    {
        var kept = await owner.PostAsync(route, null);
        var payload = await kept.Content.ReadAsStringAsync();
        kept.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        var report = JsonDocument.Parse(payload).RootElement;
        var stored = await OpenToEveryAccountAsync(report.GetProperty("fileId").GetGuid());
        stored.DocumentId.ShouldBe(report.GetProperty("documentId").GetGuid());
        return stored;
    }

    private static async Task<List<Guid>> GalleryAsync(HttpClient client, string? query = null)
    {
        var url = query is null ? "/api/v1/photos?pageSize=100" : $"/api/v1/photos?pageSize=100&{query}";
        var page = await ReadJsonAsync(await client.GetAsync(url));
        return [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("documentId").GetGuid())];
    }

    private static async Task<List<Guid>> AlbumsAboutAsync(HttpClient client, Guid subject)
    {
        var page = await ReadJsonAsync(await client.GetAsync($"/api/v1/albums?subjectEntityId={subject}"));
        return [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];
    }

    private sealed record Found(IReadOnlyList<Guid> Ids, int Total);

    private async Task<Found> SearchAsync(HttpClient client)
    {
        var documents = (await ReadJsonAsync(await client.GetAsync($"/api/v1/search?q={nonce}")))
            .GetProperty("documents");
        return new Found(
            [.. documents.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())],
            documents.GetProperty("totalItems").GetInt32());
    }

    private async Task WaitForExtractionAsync(Guid fileId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (true)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var file = await db.StoredFiles.AsNoTracking().SingleAsync(f => f.Id == fileId);
            if (file.TextExtraction is not TextExtractionState.Pending)
            {
                file.TextExtraction.ShouldBe(TextExtractionState.Extracted);
                return;
            }

            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the file's text was never read");
            await Task.Delay(200);
        }
    }

    private async Task<Guid> CaveAsync(long caveTypeId, string name) =>
        await CreatedIdAsync(await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"{name} {marker}",
            caveTypeId,
            visibility = "authenticated",
            locationProtected = false,
            explorationStatus = "unknown",
            isShowCave = false,
        }));

    private async Task<(Guid Id, HttpClient Client)> UserAsync(string role, string tag)
    {
        var email = $"cdd-{tag}-{Guid.NewGuid():N}"[..20] + "@t.local";
        var id = await AuthHelper.CreateUserAsync(factory, role, email);
        return (id, await AuthHelper.BearerClientAsync(factory, email));
    }

    private static async Task<Guid> CreatedIdAsync(HttpResponseMessage response)
    {
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return JsonDocument.Parse(payload).RootElement;
    }

    /// <summary>One term, all letters, unique to the run, so search totals count only these documents.</summary>
    private static string Nonce()
    {
        var bytes = Guid.NewGuid().ToByteArray();
        return "zq" + new string([.. bytes.Take(10).Select(b => (char)('a' + (b % 26)))]);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        try
        {
            if (Directory.Exists(filesRoot))
            {
                Directory.Delete(filesRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
