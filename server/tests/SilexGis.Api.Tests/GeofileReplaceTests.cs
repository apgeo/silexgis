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

        var file = await ReplaceAsync(SecondGpx, "springs-again.gpx");
        await WaitAsync("imported");

        var after = await LayerAsync();
        after.FileId.ShouldBe(file.Id);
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
    /// The new file's rows are refused by the table one row from the end. The old rows and what was
    /// counted and bounded by them stay: the layer is the one its readers were looking at, marked failed.
    /// </summary>
    [Fact]
    public async Task A_file_that_fails_to_import_leaves_the_old_rows()
    {
        var before = await LayerAsync();
        var drawn = await DrawnNamesAsync();
        drawn.Count.ShouldBe(2);

        var reader = (RefusedRowVectorIO)factory.Services.GetRequiredService<IVectorIO>();
        reader.AppendRefusedRow = true;
        try
        {
            await ReplaceAsync(SecondGpx, "springs-again.gpx");
            await WaitAsync("failed");
        }
        finally
        {
            reader.AppendRefusedRow = false;
        }

        var after = await LayerAsync();
        after.ImportStatus.ShouldBe(GeofileImportStatus.Failed);
        after.FeatureCount.ShouldBe(before.FeatureCount);
        after.Bbox.ShouldNotBeNull();
        after.Bbox!.EqualsExact(before.Bbox!).ShouldBeTrue();
        (await DrawnNamesAsync()).ShouldBe(drawn, ignoreOrder: true);
    }

    // ---- helpers ----------------------------------------------------------------------------------

    private async Task<StoredFile> ReplaceAsync(string text, string fileName)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var db = provider.GetRequiredService<SilexGisDbContext>();
        StoredContent content;
        await using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(text)))
        {
            content = await provider.GetRequiredService<ContentIntake>().FromStreamAsync(stream, fileName, null, CancellationToken.None);
        }

        var layer = await db.Geofiles.SingleAsync(g => g.Id == layerId);
        return await provider.GetRequiredService<GeofileSources>()
            .ReplaceAsync(layer, content with { Kind = FileKind.Vector }, editorId, CancellationToken.None);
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
            .CountAsync(j => j.Kind == ProcessingJobKinds.GeofileImport && j.Payload == payload);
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
        public bool AppendRefusedRow { get; set; }

        public VectorDataset Read(string absolutePath, GeofileFormat format, GeofileSourceOptions? sourceOptions = null)
        {
            var dataset = inner.Read(absolutePath, format, sourceOptions);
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
