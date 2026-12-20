// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Persistence;
using static SilexGis.Api.Tests.Support.GeoreferencedMapTestClient;

namespace SilexGis.Api.Tests;

/// <summary>
/// Where a map's file comes from: the upload made through the shared service, and a sheet's file
/// replaced in place — refused while it is busy, for a map that is not a sheet and for a file of the
/// other kind; keeping the sheet's id, name and hand placement on the same page, and falling back to
/// the first page and all layers when the new file lacks the old; a placement supplied by whatever
/// made the sheet, outranked by a hand one and kept by a redraw; and the route closed to whoever may
/// not place the sheet's cave.
/// </summary>
[Collection(RasterScratchCollection.Name)]
public sealed class GeoreferencedMapSourceTests : IAsyncLifetime, IDisposable
{
    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;

    private HttpClient owner = null!;
    private HttpClient outsider = null!;
    private Guid ownerId;
    private Guid outsiderId;
    private long caveTypeId;

    public GeoreferencedMapSourceTests(PostgresFixture postgres)
    {
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-files-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(postgres.ConnectionString, new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
        });
    }

    public async ValueTask InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"gmsrc-own-{suffix}@t.local");
        // A reader with no right of their own on maps: what they read, they read by a map's audience.
        outsiderId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"gmsrc-out-{suffix}@t.local");
        using (var scope = factory.Services.CreateScope())
        {
            caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
        }

        owner = await AuthHelper.BearerClientAsync(factory, $"gmsrc-own-{suffix}@t.local");
        outsider = await AuthHelper.BearerClientAsync(factory, $"gmsrc-out-{suffix}@t.local");
    }

    /// <summary>
    /// The upload answers as it always has, through the service: the row, its private document titled
    /// with the file's name and owned by the uploader, and the drawing queued.
    /// </summary>
    [Fact]
    public async Task An_upload_goes_through_the_service_unchanged()
    {
        var map = await UploadAsync(owner, "uploaded-sheet.pdf", PdfSheetFixtures.PlainPdf());
        map.GetProperty("name").GetString().ShouldBe("uploaded-sheet");
        map.GetProperty("mapKind").GetString().ShouldBe("caveMap");
        map.GetProperty("status").GetString().ShouldBe("uploaded");
        map.GetProperty("ownerUserId").GetGuid().ShouldBe(ownerId);
        map.GetProperty("sourceFileId").GetGuid().ShouldBe(map.GetProperty("fileId").GetGuid());
        map.GetProperty("sourcePage").GetInt32().ShouldBe(1);
        map.GetProperty("visibility").GetString().ShouldBe("private");

        var id = map.GetProperty("id").GetGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var sourceFileId = map.GetProperty("sourceFileId").GetGuid();
            var document = await (
                    from file in db.StoredFiles
                    join version in db.DocumentVersions on file.DocumentVersionId equals version.Id
                    join doc in db.Documents on version.DocumentId equals doc.Id
                    where file.Id == sourceFileId
                    select doc)
                .SingleAsync();
            document.Title.ShouldBe("uploaded-sheet");
            document.OwnerUserId.ShouldBe(ownerId);
            document.Visibility.ShouldBe(Visibility.Private);
        }

        await WaitAsync(owner, id, "unplaced");

        // A raster with its own place is still converted, not drawn.
        var raster = await UploadAsync(owner, "uploaded-raster.tif", GeoTiff());
        raster.GetProperty("sourceFileId").ValueKind.ShouldBe(JsonValueKind.Null);
        raster.GetProperty("mapKind").GetString().ShouldBe("other");
        await WaitAsync(owner, raster.GetProperty("id").GetGuid(), "ready");
    }

    /// <summary>
    /// A sheet's file is replaced in place: the same id and name, a second revision of its document,
    /// drawn again — and its hand placement kept, since the page is the same.
    /// </summary>
    [Fact]
    public async Task A_replaced_sheet_keeps_its_id_name_and_hand_placement_on_the_same_page()
    {
        var id = (await UploadAsync(owner, "kept-sheet.pdf", PdfSheetFixtures.PlainPdf())).GetProperty("id").GetGuid();
        await WaitAsync(owner, id, "unplaced");
        await PlaceAsync(owner, id, 24.000, 45.502, 24.004, 45.500);
        var placed = await WaitAsync(owner, id, "ready");
        var before = placed.GetProperty("sourceFileId").GetGuid();

        var replaced = await ReplaceAsync(owner, id, "a-newer-drawing.pdf", PdfSheetFixtures.WarningPdf());
        var payload = await replaced.Content.ReadAsStringAsync();
        replaced.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        var answer = JsonDocument.Parse(payload).RootElement;
        answer.GetProperty("id").GetGuid().ShouldBe(id);
        answer.GetProperty("status").GetString().ShouldBe("processing");
        answer.GetProperty("cogUrl").ValueKind.ShouldBe(JsonValueKind.Null);
        answer.GetProperty("sourceFileId").GetGuid().ShouldNotBe(before);

        var ready = await WaitAsync(owner, id, "ready");
        ready.GetProperty("name").GetString().ShouldBe("kept-sheet");
        ready.GetProperty("placementSource").GetString().ShouldBe("manual");
        ready.GetProperty("placement").GetProperty("gcps").ToString()
            .ShouldBe(placed.GetProperty("placement").GetProperty("gcps").ToString());
        var ring = ready.GetProperty("bbox").GetProperty("coordinates")[0];
        ring[0][0].GetDouble().ShouldBe(24.000, 0.0002);
        ring[2][0].GetDouble().ShouldBe(24.004, 0.0002);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var newSource = ready.GetProperty("sourceFileId").GetGuid();
        var revisions = await (
                from file in db.StoredFiles
                join version in db.DocumentVersions on file.DocumentVersionId equals version.Id
                where file.Id == before || file.Id == newSource
                select new { file.Id, version.DocumentId, version.VersionNumber, version.IsCurrent })
            .ToListAsync();
        revisions.Select(r => r.DocumentId).Distinct().ShouldHaveSingleItem("the new file is a revision of the sheet's own document");
        revisions.Single(r => r.Id == newSource).IsCurrent.ShouldBeTrue();
        revisions.Single(r => r.Id == before).IsCurrent.ShouldBeFalse();
    }

    /// <summary>
    /// A file without the page the sheet was drawn from: the first page is drawn and the hand placement
    /// made on the old page is dropped, so the sheet waits to be placed again; layers the new page lacks
    /// are given up for all of them.
    /// </summary>
    [Fact]
    public async Task A_file_without_the_drawn_page_or_layers_falls_back_to_the_first_page_and_all_layers()
    {
        var id = (await UploadAsync(owner, "two-pages.pdf", PdfSheetFixtures.TwoPagePdf())).GetProperty("id").GetGuid();
        await WaitAsync(owner, id, "unplaced");
        var redraw = await owner.PostAsJsonAsync($"/api/v1/georeferenced-maps/{id}/render", new { page = 2 });
        redraw.StatusCode.ShouldBe(HttpStatusCode.OK, await redraw.Content.ReadAsStringAsync());
        await WaitAsync(owner, id, "unplaced");
        await PlaceAsync(owner, id, 24.000, 45.502, 24.004, 45.500);
        (await WaitAsync(owner, id, "ready")).GetProperty("sourcePage").GetInt32().ShouldBe(2);

        (await ReplaceAsync(owner, id, "one-page.pdf", PdfSheetFixtures.PlainPdf())).StatusCode.ShouldBe(HttpStatusCode.OK);
        var unplaced = await WaitAsync(owner, id, "unplaced");
        unplaced.GetProperty("sourcePage").GetInt32().ShouldBe(1);
        unplaced.GetProperty("sourcePageCount").GetInt32().ShouldBe(1);
        unplaced.GetProperty("placement").ValueKind.ShouldBe(JsonValueKind.Null);
        unplaced.GetProperty("placementSource").ValueKind.ShouldBe(JsonValueKind.Null);

        var layered = (await UploadAsync(owner, "layered.pdf", PdfSheetFixtures.LayeredPdf())).GetProperty("id").GetGuid();
        await WaitAsync(owner, layered, "unplaced");
        var walls = await owner.PostAsJsonAsync($"/api/v1/georeferenced-maps/{layered}/render", new { layers = new[] { "Walls" } });
        walls.StatusCode.ShouldBe(HttpStatusCode.OK, await walls.Content.ReadAsStringAsync());
        (await WaitAsync(owner, layered, "unplaced")).GetProperty("renderLayers")[0].GetString().ShouldBe("Walls");

        (await ReplaceAsync(owner, layered, "no-layers.pdf", PdfSheetFixtures.PlainPdf())).StatusCode.ShouldBe(HttpStatusCode.OK);
        var redrawn = await WaitAsync(owner, layered, "unplaced");
        redrawn.GetProperty("renderLayers").ValueKind.ShouldBe(JsonValueKind.Null);
        redrawn.GetProperty("sourceLayers").GetArrayLength().ShouldBe(0);
    }

    /// <summary>
    /// The refusals, each with its code and each leaving the sheet as it was: a sheet still being
    /// drawn, a map that is no sheet, and a PDF replaced by a picture.
    /// </summary>
    [Fact]
    public async Task A_busy_sheet_a_map_that_is_no_sheet_and_a_file_of_the_other_kind_are_refused()
    {
        var id = (await UploadAsync(owner, "refusing.pdf", PdfSheetFixtures.PlainPdf())).GetProperty("id").GetGuid();
        var drawn = await WaitAsync(owner, id, "unplaced");

        var kind = await ReplaceAsync(owner, id, "a-scan.png", PdfSheetFixtures.Png());
        kind.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await kind.Content.ReadAsStringAsync()).ShouldContain(GeoreferencedMapSources.SourceKindChangedCode);

        await SetStatusAsync(id, RasterStatus.Processing);
        var busy = await ReplaceAsync(owner, id, "while-drawing.pdf", PdfSheetFixtures.WarningPdf());
        busy.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await busy.Content.ReadAsStringAsync()).ShouldContain(GeoreferencedMapSources.BusyCode);
        await SetStatusAsync(id, RasterStatus.Unplaced);

        (await GetAsync(owner, id)).GetProperty("sourceFileId").GetGuid()
            .ShouldBe(drawn.GetProperty("sourceFileId").GetGuid(), "a refused file changes nothing");

        var raster = (await UploadAsync(owner, "placed-raster.tif", GeoTiff())).GetProperty("id").GetGuid();
        await WaitAsync(owner, raster, "ready");
        var notASheet = await ReplaceAsync(owner, raster, "replacement.pdf", PdfSheetFixtures.PlainPdf());
        notASheet.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await notASheet.Content.ReadAsStringAsync()).ShouldContain(GeoreferencedMapSources.NotASheetCode);

        // The service refuses the same way, whoever calls it, and changes nothing.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var sources = scope.ServiceProvider.GetRequiredService<GeoreferencedMapSources>();
        var map = await db.GeoreferencedMaps.SingleAsync(m => m.Id == id);
        var picture = await StoreAsync(scope.ServiceProvider, PdfSheetFixtures.Png(), "scan.png");
        var refused = await Should.ThrowAsync<MapSourceRefused>(() => sources.ReplaceAsync(map, picture, ownerId, null, CancellationToken.None));
        refused.Code.ShouldBe(GeoreferencedMapSources.SourceKindChangedCode);
    }

    /// <summary>
    /// A placement supplied by whatever made the sheet outranks the document's own, is kept by a redraw,
    /// and is outranked by a hand placement — which a later supplied one does not replace.
    /// </summary>
    [Fact]
    public async Task A_supplied_placement_outranks_the_documents_own_is_kept_by_a_redraw_and_yields_to_a_hand_one()
    {
        var supplied = new MapPlacement(MapPlacement.CurrentVersion, "affine", "EPSG:4326",
        [
            new MapControlPoint(0, 0, 23.100, 45.302, "NW"),
            new MapControlPoint(1, 0, 23.104, 45.302, "NE"),
            new MapControlPoint(1, 1, 23.104, 45.300, "SE"),
            new MapControlPoint(0, 1, 23.100, 45.300, "SW"),
        ], null);

        Guid id;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var content = await StoreAsync(scope.ServiceProvider, PdfSheetFixtures.GeoPdf(3844, 500000, 500000, 0.5), "georeferenced.pdf");
            var map = await scope.ServiceProvider.GetRequiredService<GeoreferencedMapSources>().CreateAsync(
                new NewMapSource(content, "Supplied sheet", ownerId, MapKind.CaveMap, Supplied: supplied), CancellationToken.None);
            id = map.Id;
        }

        var ready = await WaitAsync(owner, id, "ready");
        ready.GetProperty("placementSource").GetString().ShouldBe("supplied");
        ready.GetProperty("hasEmbeddedPlacement").GetBoolean().ShouldBeTrue("the document's own place is kept beside it");
        ready.GetProperty("bbox").GetProperty("coordinates")[0][0][0].GetDouble().ShouldBe(23.100, 0.0002);

        var redraw = await owner.PostAsJsonAsync($"/api/v1/georeferenced-maps/{id}/render", new { dpi = 96 });
        redraw.StatusCode.ShouldBe(HttpStatusCode.OK, await redraw.Content.ReadAsStringAsync());
        (await WaitAsync(owner, id, "ready")).GetProperty("placementSource").GetString().ShouldBe("supplied");

        await PlaceAsync(owner, id, 24.000, 45.502, 24.004, 45.500);
        (await WaitAsync(owner, id, "ready")).GetProperty("placementSource").GetString().ShouldBe("manual");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var map = await db.GeoreferencedMaps.SingleAsync(m => m.Id == id);
            var content = await StoreAsync(scope.ServiceProvider, PdfSheetFixtures.PlainPdf(), "again.pdf");
            await scope.ServiceProvider.GetRequiredService<GeoreferencedMapSources>()
                .ReplaceAsync(map, content, ownerId, supplied, CancellationToken.None);
        }

        var kept = await WaitAsync(owner, id, "ready");
        kept.GetProperty("placementSource").GetString().ShouldBe("manual");
        kept.GetProperty("bbox").GetProperty("coordinates")[0][0][0].GetDouble().ShouldBe(24.000, 0.0002);
    }

    /// <summary>
    /// The route has the sheet routes' gate: a sheet of a protected cave does not exist for somebody
    /// who may not place the cave exactly, even where they may read the sheet otherwise; with the cave's
    /// exact position they are told they may not change it.
    /// </summary>
    [Fact]
    public async Task A_caller_who_may_not_place_the_sheets_cave_is_answered_not_found()
    {
        var id = (await UploadAsync(owner, "protected-plan.pdf", PdfSheetFixtures.PlainPdf())).GetProperty("id").GetGuid();
        await WaitAsync(owner, id, "unplaced");

        var caveResponse = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Sheet Protected Cave {Guid.NewGuid():N}"[..40],
            caveTypeId,
            visibility = "authenticated",
            locationProtected = true,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        caveResponse.StatusCode.ShouldBe(HttpStatusCode.Created, await caveResponse.Content.ReadAsStringAsync());
        var caveId = (await caveResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var update = await owner.PutAsJsonAsync($"/api/v1/georeferenced-maps/{id}", new
        {
            name = "Protected plan",
            description = (string?)null,
            mapKind = "caveMap",
            minZoom = (int?)null,
            maxZoom = (int?)null,
            attribution = (string?)null,
            defaultOpacity = 0.8,
            caveFeatureId = caveId,
            cavingGroupId = (Guid?)null,
            visibility = "authenticated",
        });
        update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());

        var hidden = await ReplaceAsync(outsider, id, "intruder.pdf", PdfSheetFixtures.WarningPdf());
        hidden.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await hidden.Content.ReadAsStringAsync()).ShouldContain("georeferenced_map.not_found");

        var grant = await owner.PutAsJsonAsync($"/api/v1/objects/feature/{caveId}/access", new
        {
            entries = new[]
            {
                new
                {
                    subjectKind = "user",
                    subjectId = outsiderId,
                    effect = "allow",
                    actions = (AccessAction.Read | AccessAction.ViewExactLocation).ToString().Replace(" ", string.Empty),
                    scopeKind = "object",
                },
            },
        });
        grant.StatusCode.ShouldBe(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync());
        (await ReplaceAsync(outsider, id, "intruder.pdf", PdfSheetFixtures.WarningPdf())).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await ReplaceAsync(owner, id, "owner.pdf", PdfSheetFixtures.WarningPdf())).StatusCode.ShouldBe(HttpStatusCode.OK);
        await WaitAsync(owner, id, "unplaced");
    }

    private async Task SetStatusAsync(Guid id, RasterStatus status)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().GeoreferencedMaps
            .Where(m => m.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, status));
    }

    /// <summary>A small GeoTIFF with a place of its own: a raster, never a sheet.</summary>
    private static byte[] GeoTiff()
    {
        MaxRev.Gdal.Core.GdalBase.ConfigureAll();
        var path = Path.Combine(TestScratch.Root, $"silexgis-fixture-{Guid.NewGuid():N}.tif");
        try
        {
            using (var dataset = OSGeo.GDAL.Gdal.GetDriverByName("GTiff").Create(path, 16, 16, 1, OSGeo.GDAL.DataType.GDT_Byte, null))
            {
                dataset.SetGeoTransform([24, 0.001, 0, 45.5, 0, -0.001]);
                dataset.SetProjection("GEOGCS[\"WGS 84\",DATUM[\"WGS_1984\",SPHEROID[\"WGS 84\",6378137,298.257223563]],PRIMEM[\"Greenwich\",0],UNIT[\"degree\",0.0174532925199433],AUTHORITY[\"EPSG\",\"4326\"]]");
            }

            return File.ReadAllBytes(path);
        }
        finally
        {
            File.Delete(path);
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
}
