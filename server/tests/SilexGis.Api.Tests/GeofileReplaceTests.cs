// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Import;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// A layer read again, in place, from another file: the same layer — its id, its name, its style, its
/// tie to a cave — with the rows of the new file; refused for a file of another format and while an
/// import of the layer is still to come; and a file that fails half-way through leaves the rows the
/// layer had, rather than a layer emptied.
/// </summary>
public sealed class GeofileReplaceTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string WorldBbox = "-180,-90,180,90";

    private const string FirstGpx = """
        <?xml version="1.0" encoding="UTF-8"?>
        <gpx version="1.1" creator="test" xmlns="http://www.topografix.com/GPX/1/1">
          <wpt lat="45.71" lon="25.71"><name>Invented first spring</name></wpt>
          <wpt lat="45.72" lon="25.72"><name>Invented first sink</name></wpt>
        </gpx>
        """;

    private const string SecondGpx = """
        <?xml version="1.0" encoding="UTF-8"?>
        <gpx version="1.1" creator="test" xmlns="http://www.topografix.com/GPX/1/1">
          <wpt lat="45.81" lon="25.81"><name>Invented second spring</name></wpt>
          <wpt lat="45.82" lon="25.82"><name>Invented second sink</name></wpt>
          <wpt lat="45.83" lon="25.83"><name>Invented second shaft</name></wpt>
        </gpx>
        """;

    private const string Kml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <kml xmlns="http://www.opengis.net/kml/2.2"><Document>
          <Placemark><name>Invented placemark</name><Point><coordinates>25.81,45.81,700</coordinates></Point></Placemark>
        </Document></kml>
        """;

    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;

    private HttpClient editor = null!;
    private Guid editorId;
    private Guid caveId;
    private Guid layerId;
    private string tag = null!;

    public GeofileReplaceTests(PostgresFixture postgres)
    {
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-files-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?> { ["Files:Root"] = filesRoot },
            configureServices: services =>
            {
                services.RemoveAll<IVectorIO>();
                services.AddSingleton<IVectorIO>(provider => new RefusedRowVectorIO(new GdalVectorIO(
                    provider.GetService<IOptions<UploadedGeodataOptions>>(),
                    provider.GetService<IOptions<FilesOptions>>())));
            });
    }

    public async ValueTask InitializeAsync()
    {
        tag = Guid.NewGuid().ToString("N")[..8];
        editorId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"gfr-editor-{tag}@t.local");
        editor = await AuthHelper.BearerClientAsync(factory, $"gfr-editor-{tag}@t.local");

        long caveTypeId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
        }

        var cave = await editor.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Invented cave {tag}",
            caveTypeId,
            visibility = "authenticated",
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        cave.StatusCode.ShouldBe(HttpStatusCode.Created, await cave.Content.ReadAsStringAsync());
        caveId = (await cave.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(FirstGpx));
        content.Headers.ContentType = new("application/octet-stream");
        using var form = new MultipartFormDataContent { { content, "file", $"springs-{tag}.gpx" } };
        var uploaded = await editor.PostAsync("/api/v1/geofiles", form);
        var payload = await uploaded.Content.ReadAsStringAsync();
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        layerId = JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
        await WaitAsync("imported");

        var styled = await editor.PutAsJsonAsync($"/api/v1/geofiles/{layerId}", new
        {
            name = $"Springs {tag}",
            description = "Invented description",
            style = new { color = "#123456" },
            cavingGroupId = (Guid?)null,
            visibility = "private",
        });
        styled.StatusCode.ShouldBe(HttpStatusCode.OK, await styled.Content.ReadAsStringAsync());

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Geofiles
                .Where(g => g.Id == layerId)
                .ExecuteUpdateAsync(s => s.SetProperty(g => g.CaveFeatureId, caveId));
        }
    }

    [Fact]
    public async Task A_replaced_file_is_read_into_the_same_layer_which_keeps_its_name_style_and_tie()
    {
        var before = await LayerAsync();

        await ReplaceAsync(SecondGpx, "springs-again.gpx");
        (await SettledAsync()).ShouldBeNull();

        var after = await LayerAsync();
        after.FileId.ShouldNotBe(before.FileId);
        after.Name.ShouldBe($"Springs {tag}");
        after.Description.ShouldBe("Invented description");
        after.Style.ShouldBe(before.Style);
        after.CaveFeatureId.ShouldBe(caveId);
        after.Visibility.ShouldBe(Visibility.Private);
        after.FeatureCount.ShouldBe(3);

        var names = await DrawnNamesAsync();
        names.ShouldBe(["Invented second shaft", "Invented second sink", "Invented second spring"], ignoreOrder: true);

        // The new file is the current revision of the layer's document, the old one kept below it.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var versions = await (
                from f in db.StoredFiles.AsNoTracking()
                join v in db.DocumentVersions.AsNoTracking() on f.DocumentVersionId equals v.Id
                where f.Id == before.FileId || f.Id == after.FileId
                select new { f.Id, v.DocumentId, v.IsCurrent, v.VersionNumber })
            .ToListAsync();
        versions.Select(v => v.DocumentId).Distinct().Count().ShouldBe(1);
        versions.Single(v => v.Id == after.FileId).IsCurrent.ShouldBeTrue();
        versions.Single(v => v.Id == before.FileId).IsCurrent.ShouldBeFalse();
        versions.Single(v => v.Id == after.FileId).VersionNumber
            .ShouldBeGreaterThan(versions.Single(v => v.Id == before.FileId).VersionNumber);
    }

    [Fact]
    public async Task A_file_of_another_format_is_refused_and_nothing_changes()
    {
        var before = await LayerAsync();
        var jobs = await ImportJobCountAsync();

        var refused = await Should.ThrowAsync<GeofileSourceRefused>(() => ReplaceAsync(Kml, "springs.kml"));
        refused.Code.ShouldBe(GeofileSources.FormatChangedCode);

        var after = await LayerAsync();
        after.FileId.ShouldBe(before.FileId);
        after.ImportStatus.ShouldBe(GeofileImportStatus.Imported);
        (await ImportJobCountAsync()).ShouldBe(jobs);
    }

    [Fact]
    public async Task A_file_is_not_replaced_while_an_import_of_the_layer_is_still_to_come()
    {
        var before = await LayerAsync();
        long pending;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var job = new ProcessingJob
            {
                Kind = ProcessingJobKinds.GeofileImport,
                Payload = JsonSerializer.Serialize(new GeofileImportPayload(layerId), JsonSerializerOptions.Web),
                RequestedBy = editorId,
                NotBefore = DateTimeOffset.UtcNow.AddHours(1),
            };
            db.ProcessingJobs.Add(job);
            await db.SaveChangesAsync();
            pending = job.Id;
        }

        try
        {
            var refused = await Should.ThrowAsync<GeofileSourceRefused>(() => ReplaceAsync(SecondGpx, "springs-again.gpx"));
            refused.Code.ShouldBe(GeofileSources.ImportInProgressCode);
            (await LayerAsync()).FileId.ShouldBe(before.FileId);
        }
        finally
        {
            await using var scope = factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs
                .Where(j => j.Id == pending)
                .ExecuteDeleteAsync();
        }
    }

    /// <summary>
    /// The new file's rows are refused by the table one row from the end. The layer is the one its readers
    /// were looking at, in its file, its rows and its standing, and says beside it what became of the other.
    /// </summary>
    [Fact]
    public async Task A_file_that_fails_to_import_leaves_the_layer_as_it_was_and_goes()
    {
        var before = await LayerAsync();
        var drawn = await DrawnNamesAsync();
        drawn.Count.ShouldBe(2);
        var stored = StoredFileCount();

        Reader.AppendRefusedRow = true;
        try
        {
            await ReplaceAsync(SecondGpx, "springs-again.gpx");
            (await SettledAsync()).ShouldNotBeNull();
        }
        finally
        {
            Reader.AppendRefusedRow = false;
        }

        var after = await LayerAsync();
        after.FileId.ShouldBe(before.FileId);
        after.ImportStatus.ShouldBe(GeofileImportStatus.Imported);
        after.ImportError.ShouldBeNull();
        after.FeatureCount.ShouldBe(before.FeatureCount);
        after.Bbox.ShouldNotBeNull();
        after.Bbox!.EqualsExact(before.Bbox!).ShouldBeTrue();
        (await DrawnNamesAsync()).ShouldBe(drawn, ignoreOrder: true);
        (await ReadyAsync()).GetProperty("replacementError").GetString().ShouldNotBeNullOrEmpty();
        (await VersionCountAsync(before.FileId)).ShouldBe(1, "the file that was not taken is no revision of the layer's document");
        StoredFileCount().ShouldBe(stored, "and is not kept");

        // The next good file takes the place, and nothing is said of the bad one any more.
        await ReplaceAsync(SecondGpx, "springs-again.gpx");
        (await SettledAsync()).ShouldBeNull();
        (await LayerAsync()).FeatureCount.ShouldBe(3);
        (await ReadyAsync()).GetProperty("replacementError").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task While_a_new_file_waits_to_be_read_the_layer_is_drawn_from_the_old_one()
    {
        var before = await LayerAsync();
        using (Reader.Holding())
        {
            await ReplaceAsync(SecondGpx, "springs-again.gpx");

            var listed = await ReadyAsync();
            listed.GetProperty("replacementPending").GetBoolean().ShouldBeTrue();
            listed.GetProperty("importStatus").GetString().ShouldBe("imported");
            listed.GetProperty("fileId").GetGuid().ShouldBe(before.FileId);
            (await DrawnNamesAsync()).ShouldBe(["Invented first spring", "Invented first sink"], ignoreOrder: true);
        }

        (await SettledAsync()).ShouldBeNull();
        (await LayerAsync()).FileId.ShouldNotBe(before.FileId);
        (await DrawnNamesAsync()).Count.ShouldBe(3);
    }

    [Fact]
    public async Task A_layer_deleted_while_its_new_file_is_read_leaves_no_file_behind()
    {
        var stored = StoredFileCount();
        using (Reader.Holding())
        {
            await ReplaceAsync(SecondGpx, "springs-again.gpx");
            StoredFileCount().ShouldBe(stored + 1);
            (await editor.DeleteAsync($"/api/v1/geofiles/{layerId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (StoredFileCount() != stored - 1)
        {
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the file read for a layer that is gone is still stored");
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task A_reading_given_up_by_the_queue_says_so_beside_the_layer_and_removes_the_file()
    {
        var before = await LayerAsync();
        var stored = StoredFileCount();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var content = await StoredAsync(scope.ServiceProvider, SecondGpx, "springs-again.gpx");
            await SetAsync(s => s.SetProperty(g => g.ReplacementSha256, content.Sha256));
            var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.GeofileImport);
            await handler.AbandonedAsync(
                new ProcessingJob
                {
                    Kind = ProcessingJobKinds.GeofileImport,
                    Payload = JsonSerializer.Serialize(new GeofileImportPayload(layerId, content), JsonSerializerOptions.Web),
                },
                CancellationToken.None);
        }

        var after = await LayerAsync();
        (after.FileId, after.ImportStatus).ShouldBe((before.FileId, GeofileImportStatus.Imported));
        after.ReplacementError.ShouldNotBeNullOrEmpty();
        StoredFileCount().ShouldBe(stored);
    }

    /// <summary>
    /// The queue gives a reading up while its worker, slow rather than lost, has just read the file. What was
    /// said then holds: the file it goes on with is no longer stored, and nothing may name it.
    /// </summary>
    [Fact]
    public async Task A_reading_that_ends_after_it_was_given_up_changes_nothing()
    {
        var before = await LayerAsync();
        var stored = StoredFileCount();
        ProcessingJob job;
        using (Reader.Holding())
        {
            await ReplaceAsync(SecondGpx, "springs-again.gpx");
            job = await HeldJobAsync();
            await using var scope = factory.Services.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.GeofileImport);
            await handler.AbandonedAsync(job, CancellationToken.None);
            StoredFileCount().ShouldBe(stored);
        }

        await EndedAsync(job.Id);

        var after = await LayerAsync();
        (after.FileId, after.FeatureCount, after.ImportStatus).ShouldBe((before.FileId, before.FeatureCount, GeofileImportStatus.Imported));
        after.ReplacementError.ShouldNotBeNullOrEmpty();
        (await DrawnNamesAsync()).Count.ShouldBe(2);
        StoredFileCount().ShouldBe(stored);
    }

    /// <summary>The file asked for last is the one the layer gets, however late an earlier one's reading ends.</summary>
    [Fact]
    public async Task An_earlier_file_read_late_does_not_take_the_place_of_the_one_asked_for_since()
    {
        const string thirdGpx = """
            <?xml version="1.0" encoding="UTF-8"?>
            <gpx version="1.1" creator="test" xmlns="http://www.topografix.com/GPX/1/1">
              <wpt lat="45.91" lon="25.91"><name>Invented third spring</name></wpt>
            </gpx>
            """;
        var before = await LayerAsync();
        var stored = StoredFileCount();
        ProcessingJob newer;
        using (Reader.Holding())
        {
            await ReplaceAsync(SecondGpx, "springs-again.gpx");
            var earlier = await HeldJobAsync();

            // Given up without a word to the layer, as by a sweep that stopped there; the newer file waits.
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.ProcessingJobs.Where(j => j.Id == earlier.Id).ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ProcessingJobStatus.Failed));
            await using var transaction = await db.Database.BeginTransactionAsync();
            var content = await StoredAsync(scope.ServiceProvider, thirdGpx, "springs-third.gpx");
            await scope.ServiceProvider.GetRequiredService<GeofileSources>()
                .ReplaceAsync(await db.Geofiles.SingleAsync(g => g.Id == layerId), content, editorId, CancellationToken.None);
            newer = db.ProcessingJobs.Local.Single();
            newer.NotBefore = DateTimeOffset.UtcNow.AddHours(1);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            StoredFileCount().ShouldBe(stored + 2);
        }

        // The earlier reading ends by removing its own file, and leaves the newer one awaited.
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (StoredFileCount() != stored + 1)
        {
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the earlier file is still stored");
            await Task.Delay(100);
        }

        var between = await LayerAsync();
        (between.FileId, between.ReplacementPending).ShouldBe((before.FileId, true));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs.Where(j => j.Id == newer.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.NotBefore, (DateTimeOffset?)null));
        }

        (await SettledAsync()).ShouldBeNull();
        (await DrawnNamesAsync()).ShouldBe(["Invented third spring"]);
    }

    // ---- reading the layer's own file again ---------------------------------------------------------

    /// <summary>
    /// A shapefile taken before one had to name its coordinate system is not read any more. Asking for it to
    /// be read again must not cost its readers the layer they have.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_layer_whose_own_file_is_refused_on_a_second_reading_stays_on_the_map(bool givenUp)
    {
        (string, double, double)[] points = [("Invented shaft", 25.61, 45.71)];
        await UploadedAsync(MadeUpShapefile.Zip(points), $"shafts-{tag}.zip");
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var before = await LayerAsync();
        before.FeatureCount.ShouldBe(1);
        var path = await db.StoredFiles.Where(f => f.Id == before.FileId).Select(f => f.StoragePath).SingleAsync();
        await File.WriteAllBytesAsync(
            scope.ServiceProvider.GetRequiredService<IFileStore>().GetAbsolutePath(path), MadeUpShapefile.Zip(points, leaveOut: [".prj"]));

        if (givenUp)
        {
            await SetAsync(s => s.SetProperty(g => g.ImportStatus, GeofileImportStatus.Uploaded));
            var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.GeofileImport);
            await handler.AbandonedAsync(
                new ProcessingJob
                {
                    Kind = ProcessingJobKinds.GeofileImport,
                    Payload = JsonSerializer.Serialize(new GeofileImportPayload(layerId), JsonSerializerOptions.Web),
                },
                CancellationToken.None);
        }
        else
        {
            (await editor.PostAsJsonAsync($"/api/v1/geofiles/{layerId}/reimport", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
            await WaitAsync("imported");
        }

        var after = await LayerAsync();
        (after.ImportStatus, after.FileId, after.FeatureCount).ShouldBe((GeofileImportStatus.Imported, before.FileId, 1));
        after.ImportError.ShouldNotBeNullOrEmpty();
        (await ReadyAsync()).GetProperty("importError").GetString().ShouldBe(after.ImportError);
        (await DrawnNamesAsync()).ShouldBe(["Invented shaft"]);
    }

    /// <summary>Columns that could not be read leave the layer the ones its rows were read by, which its next file is held to.</summary>
    [Fact]
    public async Task Columns_a_second_reading_is_refused_for_do_not_stay_with_the_layer()
    {
        await UploadedAsync(Encoding.UTF8.GetBytes("lat,lon,name\n45.71,25.71,Invented spring\n"), $"table-{tag}.csv");
        await RefusedColumnsAsync();
        (await LayerAsync()).SourceOptions.ShouldBeNull();

        var chosen = await editor.PostAsJsonAsync(
            $"/api/v1/geofiles/{layerId}/reimport", new { sourceOptions = new { delimited = new { latitudeColumn = "lat", longitudeColumn = "lon" } } });
        chosen.StatusCode.ShouldBe(HttpStatusCode.OK, await chosen.Content.ReadAsStringAsync());
        await WaitAsync("imported");
        var before = await LayerAsync();
        before.ImportError.ShouldBeNull();
        before.SourceOptions.ShouldNotBeNull();

        await RefusedColumnsAsync();
        (await LayerAsync()).SourceOptions.ShouldBe(before.SourceOptions);
        (await DrawnNamesAsync()).ShouldBe(["Invented spring"]);

        async Task RefusedColumnsAsync()
        {
            var wrong = await editor.PostAsJsonAsync(
                $"/api/v1/geofiles/{layerId}/reimport", new { sourceOptions = new { delimited = new { latitudeColumn = "no such", longitudeColumn = "lon" } } });
            wrong.StatusCode.ShouldBe(HttpStatusCode.OK, await wrong.Content.ReadAsStringAsync());
            await WaitAsync("imported");
            (await LayerAsync()).ImportError.ShouldNotBeNullOrEmpty();
        }
    }

    // ---- the route ----------------------------------------------------------------------------------

    [Fact]
    public async Task Whoever_may_edit_the_layer_replaces_its_file_by_hand_and_the_layer_stays_itself()
    {
        var before = await LayerAsync();

        var response = await PostFileAsync(editor, Encoding.UTF8.GetBytes(SecondGpx), "springs-again.gpx");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid().ShouldBe(layerId);
        (await SettledAsync()).ShouldBeNull();

        var after = await LayerAsync();
        after.FileId.ShouldNotBe(before.FileId);
        after.Name.ShouldBe(before.Name);
        after.Style.ShouldBe(before.Style);
        after.CaveFeatureId.ShouldBe(caveId);
        after.Visibility.ShouldBe(before.Visibility);
        after.FeatureCount.ShouldBe(3);
    }

    [Fact]
    public async Task The_route_asks_for_an_account_that_sees_the_layer_and_may_write_it()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"gfr-viewer-{tag}@t.local");
        var viewer = await AuthHelper.BearerClientAsync(factory, $"gfr-viewer-{tag}@t.local");
        var file = Encoding.UTF8.GetBytes(SecondGpx);
        var before = await LayerAsync();

        (await PostFileAsync(factory.CreateClient(), file, "a.gpx")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        // A private layer of somebody else's is not there; one everybody reads is, and is not theirs to change.
        (await PostFileAsync(viewer, file, "a.gpx")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await SetAsync(s => s.SetProperty(g => g.Visibility, Visibility.Authenticated));
        (await viewer.GetAsync($"/api/v1/geofiles/{layerId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PostFileAsync(viewer, file, "a.gpx")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Tied to a cave whose place the viewer may not know, it is not there again.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Features.Where(f => f.Id == caveId)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, true).SetProperty(f => f.IsProtectedEffective, true));
        }

        (await PostFileAsync(viewer, file, "a.gpx")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await LayerAsync()).FileId.ShouldBe(before.FileId);
    }

    [Fact]
    public async Task A_file_the_layer_cannot_take_is_refused_in_words_of_its_own_and_leaves_nothing_behind()
    {
        var before = await LayerAsync();
        var stored = StoredFileCount();

        await RefusedAsync(PostFileAsync(editor, Encoding.UTF8.GetBytes(Kml), "springs.kml"), HttpStatusCode.BadRequest, GeofileSources.FormatChangedCode);
        await RefusedAsync(PostFileAsync(editor, [], "empty.gpx"), HttpStatusCode.BadRequest, "geofile.file_empty");
        await RefusedAsync(PostFileAsync(editor, [1, 2, 3], "tool.exe"), HttpStatusCode.BadRequest, "geofile.format_unsupported");

        (await LayerAsync()).FileId.ShouldBe(before.FileId);
        StoredFileCount().ShouldBe(stored);
    }

    [Fact]
    public async Task A_replace_made_from_a_version_that_moved_is_refused()
    {
        var read = await editor.GetAsync($"/api/v1/geofiles/{layerId}");
        var version = read.Headers.ETag!.ToString();
        await SetAsync(s => s.SetProperty(g => g.Description, "Changed meanwhile"));

        var stale = await PostFileAsync(editor, Encoding.UTF8.GetBytes(SecondGpx), "springs-again.gpx", version);
        stale.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await LayerAsync()).ImportStatus.ShouldBe(GeofileImportStatus.Imported);
    }

    /// <summary>
    /// An upload of a shapefile without a coordinate system takes its numbers for degrees when they
    /// could be. A layer people use already must not move for a file left out of an archive.
    /// </summary>
    [Fact]
    public async Task A_shapefile_that_lacks_a_part_or_a_coordinate_system_does_not_replace_one_that_has_them()
    {
        (string, double, double)[] points = [("Invented shaft", 25.61, 45.71)];
        var content = new ByteArrayContent(MadeUpShapefile.Zip(points));
        content.Headers.ContentType = new("application/zip");
        using var form = new MultipartFormDataContent { { content, "file", $"shafts-{tag}.zip" } };
        var uploaded = await editor.PostAsync("/api/v1/geofiles", form);
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        layerId = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await WaitAsync("imported");
        var before = await LayerAsync();
        before.Format.ShouldBe(GeofileFormat.Shapefile);

        await RefusedAsync(PostFileAsync(editor, MadeUpShapefile.Zip(points, leaveOut: [".prj"]), "a.zip"), HttpStatusCode.BadRequest, "geofile.shapefile_no_crs");
        await RefusedAsync(PostFileAsync(editor, MadeUpShapefile.Zip(points, leaveOut: [".dbf"]), "a.zip"), HttpStatusCode.BadRequest, "geofile.shapefile_incomplete");
        await RefusedAsync(
            PostFileAsync(editor, MadeUpShapefile.Archive([.. Enumerable.Range(0, 1001).Select(i => ($"{i}.shp", Array.Empty<byte>()))]), "a.zip"),
            HttpStatusCode.BadRequest,
            "geofile.shapefile_not_accepted");
        (await LayerAsync()).FileId.ShouldBe(before.FileId);

        (await PostFileAsync(editor, MadeUpShapefile.Zip([.. points, ("Invented sink", 25.62, 45.72)]), "a.zip")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SettledAsync()).ShouldBeNull();
        (await LayerAsync()).FeatureCount.ShouldBe(2);
    }

    /// <summary>The columns somebody chose stay with the layer, by name: a table without one is not read by whatever else looks like a position.</summary>
    [Fact]
    public async Task A_table_without_the_columns_the_layer_is_read_by_does_not_replace_one_that_has_them()
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes("Nord,Est,lat,lon\n45.71,25.71,1,2\n"));
        content.Headers.ContentType = new("text/csv");
        using var form = new MultipartFormDataContent { { content, "file", $"table-{tag}.csv" } };
        var uploaded = await editor.PostAsync("/api/v1/geofiles", form);
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        layerId = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await WaitAsync("imported");
        var chosen = await editor.PostAsJsonAsync(
            $"/api/v1/geofiles/{layerId}/reimport", new { sourceOptions = new { delimited = new { latitudeColumn = "Nord", longitudeColumn = "Est" } } });
        chosen.StatusCode.ShouldBe(HttpStatusCode.OK, await chosen.Content.ReadAsStringAsync());
        await WaitAsync("imported");
        var before = await LayerAsync();

        await RefusedAsync(
            PostFileAsync(editor, Encoding.UTF8.GetBytes("lat,lon\n45.8,25.8\n"), "a.csv"), HttpStatusCode.BadRequest, GeofileSources.ColumnsMissingCode);
        (await LayerAsync()).ReplacementSha256.ShouldBeNull();

        (await PostFileAsync(editor, Encoding.UTF8.GetBytes("est;nord\n25.8;45.8\n25.9;45.9\n"), "a.csv")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SettledAsync()).ShouldBeNull();
        var after = await LayerAsync();
        after.FeatureCount.ShouldBe(2);
        after.SourceOptions.ShouldBe(before.SourceOptions);
    }

    /// <summary>Whoever may change the layer is asked again once its row is held: the right can go while the request waits for it.</summary>
    [Fact]
    public async Task A_right_that_goes_while_the_request_waits_for_the_layer_is_gone()
    {
        var holderId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"gfr-holder-{tag}@t.local");
        var holder = await AuthHelper.BearerClientAsync(factory, $"gfr-holder-{tag}@t.local");
        await SetAsync(s => s.SetProperty(g => g.OwnerUserId, holderId).SetProperty(g => g.CaveFeatureId, (Guid?)null));
        var before = await LayerAsync();

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var held = await db.Database.BeginTransactionAsync();
        await db.Geofiles.Where(g => g.Id == layerId).ExecuteUpdateAsync(s => s.SetProperty(g => g.OwnerUserId, editorId));
        var asked = PostFileAsync(holder, Encoding.UTF8.GetBytes(SecondGpx), "springs-again.gpx");
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (!await db.Database.SqlQueryRaw<bool>(
            "SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock') AS \"Value\"").SingleAsync())
        {
            asked.IsCompleted.ShouldBeFalse("the request did not wait for the row");
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the request never came to wait for the row");
            await Task.Delay(50);
        }

        await held.CommitAsync();
        (await asked).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var after = await LayerAsync();
        (after.FileId, after.ReplacementSha256).ShouldBe((before.FileId, null));
    }

    // ---- helpers ----------------------------------------------------------------------------------

    /// <summary>Another layer of the editor's, imported, in the place of the one every test starts with.</summary>
    private async Task UploadedAsync(byte[] bytes, string fileName)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new("application/octet-stream");
        using var form = new MultipartFormDataContent { { content, "file", fileName } };
        var uploaded = await editor.PostAsync("/api/v1/geofiles", form);
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        layerId = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await WaitAsync("imported");
    }

    /// <summary>The import of the layer whose reading is being held, once the file has been read.</summary>
    private async Task<ProcessingJob> HeldJobAsync()
    {
        await Reader.HeldAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var running = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == ProcessingJobKinds.GeofileImport && j.Status == ProcessingJobStatus.Running)
            .ToListAsync();
        return running.Single(j => j.Payload.Contains(layerId.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    private async Task EndedAsync(long jobId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs.AsNoTracking()
                .AnyAsync(j => j.Id == jobId && (j.Status == ProcessingJobStatus.Succeeded || j.Status == ProcessingJobStatus.Failed)))
            {
                return;
            }

            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the import did not end");
            await Task.Delay(100);
        }
    }

    private async Task<HttpResponseMessage> PostFileAsync(HttpClient client, byte[] bytes, string fileName, string? ifMatch = null)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new("application/octet-stream");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/geofiles/{layerId}/file")
        {
            Content = new MultipartFormDataContent { { content, "file", fileName } },
        };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
    }

    private static async Task RefusedAsync(Task<HttpResponseMessage> asked, HttpStatusCode status, string code)
    {
        var response = await asked;
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, text);
        JsonDocument.Parse(text).RootElement.GetProperty("code").GetString().ShouldBe(code);
    }

    private int StoredFileCount() => Directory.EnumerateFiles(filesRoot, "*", SearchOption.AllDirectories).Count();

    private async Task SetAsync(Action<Microsoft.EntityFrameworkCore.Query.UpdateSettersBuilder<Geofile>> set)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Geofiles.Where(g => g.Id == layerId).ExecuteUpdateAsync(set);
    }

    private async Task ReplaceAsync(string text, string fileName)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var db = provider.GetRequiredService<SilexGisDbContext>();
        var content = await StoredAsync(provider, text, fileName);
        var layer = await db.Geofiles.SingleAsync(g => g.Id == layerId);
        await provider.GetRequiredService<GeofileSources>().ReplaceAsync(layer, content, editorId, CancellationToken.None);
    }

    private static async Task<StoredContent> StoredAsync(IServiceProvider provider, string text, string fileName)
    {
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        var content = await provider.GetRequiredService<ContentIntake>().FromStreamAsync(stream, fileName, null, CancellationToken.None);
        return content with { Kind = FileKind.Vector };
    }

    private RefusedRowVectorIO Reader => (RefusedRowVectorIO)factory.Services.GetRequiredService<IVectorIO>();

    /// <summary>The layer as the map's own list has it: the files it can draw, and no others.</summary>
    private async Task<JsonElement> ReadyAsync()
    {
        var page = await editor.GetFromJsonAsync<JsonElement>($"/api/v1/geofiles?ready=true&search={tag}");
        return page.GetProperty("items").EnumerateArray().Single(g => g.GetProperty("id").GetGuid() == layerId);
    }

    /// <summary>Waits until no new file is being read for the layer, and answers why the last one was not taken, or null.</summary>
    private async Task<string?> SettledAsync()
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            var status = await editor.GetFromJsonAsync<JsonElement>($"/api/v1/geofiles/{layerId}/status");
            status.GetProperty("importStatus").GetString().ShouldBe("imported", "the layer never stops being drawn");
            if (!status.GetProperty("replacementPending").GetBoolean())
            {
                return status.GetProperty("replacementError").GetString();
            }

            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the new file was neither taken nor refused");
            await Task.Delay(100);
        }
    }

    private async Task<int> VersionCountAsync(Guid fileId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await (
                from file in db.StoredFiles
                where file.Id == fileId
                join version in db.DocumentVersions on file.DocumentVersionId equals version.Id
                join other in db.DocumentVersions on version.DocumentId equals other.DocumentId
                select other.Id)
            .CountAsync();
    }

    private async Task<Geofile> LayerAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Geofiles.AsNoTracking().SingleAsync(g => g.Id == layerId);
    }

    private async Task<int> ImportJobCountAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var payload = JsonSerializer.Serialize(new GeofileImportPayload(layerId), JsonSerializerOptions.Web);
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs
            .CountAsync(j => j.Kind == ProcessingJobKinds.GeofileImport && EF.Functions.JsonContains(j.Payload, payload));
    }

    private async Task<List<string>> DrawnNamesAsync()
    {
        var collection = await editor.GetFromJsonAsync<JsonElement>($"/api/v1/map/geofiles/{layerId}/features?bbox={WorldBbox}");
        return [.. collection.GetProperty("features").EnumerateArray()
            .Select(f => f.GetProperty("properties").GetProperty("name").GetString()!)];
    }

    private async Task WaitAsync(string wanted)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            var status = await editor.GetFromJsonAsync<JsonElement>($"/api/v1/geofiles/{layerId}/status");
            var value = status.GetProperty("importStatus").GetString();
            if (value == wanted)
            {
                return;
            }

            if (value is "imported" or "failed")
            {
                value.ShouldBe(wanted, status.ToString());
            }

            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, $"the import did not settle at {wanted}");
            await Task.Delay(150);
        }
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
            // Temp files; best effort.
        }
    }

    /// <summary>
    /// The real reader, which — when asked — puts after a file's rows one more the table refuses: a
    /// point in another coordinate system than the table holds. The rows before it are written, then
    /// the write fails.
    /// </summary>
    private sealed class RefusedRowVectorIO(IVectorIO inner) : IVectorIO
    {
        private ManualResetEventSlim? gate;

        public bool AppendRefusedRow { get; set; }

        private TaskCompletionSource held = new();

        /// <summary>Completes once a reading has read its file and waits, since <see cref="Holding"/> was last asked for.</summary>
        public Task HeldAsync() => held.Task.WaitAsync(TimeSpan.FromSeconds(30));

        /// <summary>Keeps every reading waiting, its file read, until what this answers is disposed of.</summary>
        public IDisposable Holding()
        {
            held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gate = new ManualResetEventSlim();
            return new Release(this);
        }

        private sealed class Release(RefusedRowVectorIO reader) : IDisposable
        {
            public void Dispose() => reader.gate!.Set();
        }

        public VectorDataset Read(string absolutePath, GeofileFormat format, GeofileSourceOptions? sourceOptions = null)
        {
            var dataset = inner.Read(absolutePath, format, sourceOptions);
            if (gate is { IsSet: false } holding)
            {
                held.TrySetResult();
                holding.Wait(TimeSpan.FromSeconds(60));
            }

            if (!AppendRefusedRow)
            {
                return dataset;
            }

            var refused = new VectorFeature(
                new Point(2_860_000, 5_740_000) { SRID = 3857 },
                new Dictionary<string, object?> { ["name"] = "Invented refused row" });
            return dataset with { Features = [.. dataset.Features, refused] };
        }

        public IReadOnlyList<TrackFix> ReadTrackFixes(string absolutePath, GeofileFormat format) =>
            inner.ReadTrackFixes(absolutePath, format);

        public byte[] Write(ExportFormat format, string layerName, IReadOnlyList<VectorFeature> features) =>
            inner.Write(format, layerName, features);
    }
}
