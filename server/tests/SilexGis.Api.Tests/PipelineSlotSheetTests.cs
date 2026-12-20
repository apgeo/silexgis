// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;
using static SilexGis.Api.Tests.Support.GeoreferencedMapTestClient;

namespace SilexGis.Api.Tests;

/// <summary>
/// A repository's plan written into the cave's map sheet, through the sheet's writer called as a
/// publication calls it: the sheet made at the first publication — tied to the cave, the publisher's,
/// never shown to visitors — and drawn again in place at the next; the tie set again when somebody
/// cleared it; a file replaced by hand seen as a change and replaced again; a hand placement kept;
/// a sheet still being drawn withheld rather than failed; and a plan Therion wrote for a survey with a
/// coordinate system placed by its own georeferencing.
/// </summary>
[Collection(RasterScratchCollection.Name)]
public sealed class PipelineSlotSheetTests : IAsyncLifetime, IDisposable
{
    private const string Target = "main";
    private const string Output = "plan-sheet";

    // Made once, so that the hash a test compares with is the hash of the very bytes it published.
    private static readonly byte[] PlainPdfBytes = PdfSheetFixtures.PlainPdf();
    private static readonly byte[] WarningPdfBytes = PdfSheetFixtures.WarningPdf();
    private static readonly byte[] LayeredPdfBytes = PdfSheetFixtures.LayeredPdf();

    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;

    private HttpClient publisher = null!;
    private HttpClient reader = null!;
    private Guid publisherId;
    private Guid viewerId;
    private long caveTypeId;

    public PipelineSlotSheetTests(PostgresFixture postgres)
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
        publisherId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"slotsheet-pub-{suffix}@t.local");
        viewerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"slotsheet-read-{suffix}@t.local");
        using (var scope = factory.Services.CreateScope())
        {
            caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
        }

        publisher = await AuthHelper.BearerClientAsync(factory, $"slotsheet-pub-{suffix}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"slotsheet-read-{suffix}@t.local");
    }

    [Fact]
    public async Task The_first_publication_makes_a_sheet_tied_to_the_cave_owned_by_the_publisher_and_never_public()
    {
        var (caveId, projectId) = await LinkAsync("public");
        var release = await ReleaseAsync(projectId, caveId, PlainPdfBytes);

        var made = await PublishAsync(release, caveId, publisherId, slot: null, PublishActionKind.Create);
        made.Refused.ShouldBeNull();
        made.Notes!.TieRestored.ShouldBeFalse("a sheet made tied to its cave needs no restoring");
        var id = made.Written!.EntityId;
        made.Slot!.GeoreferencedMapId.ShouldBe(id);

        var map = await MapAsync(id);
        map.CaveFeatureId.ShouldBe(caveId);
        map.OwnerUserId.ShouldBe(publisherId);
        map.Visibility.ShouldBe(Visibility.Authenticated, "a public cave's sheet is for every signed-in account, never for visitors");
        map.CavingGroupId.ShouldBeNull();
        map.MapKind.ShouldBe(MapKind.CaveMap);
        map.Name.ShouldBe(Output);
        (await ShaOfAsync(map.SourceFileId!.Value)).ShouldBe(Sha(PlainPdfBytes));
        made.Written.StoredFileId.ShouldBe(map.SourceFileId);

        // The plan carries no place of its own, so the sheet waits to be placed: placement manual.
        await WaitAsync(publisher, id, "unplaced");
    }

    [Fact]
    public async Task The_next_publication_draws_the_same_sheet_from_the_new_plan()
    {
        var (caveId, projectId) = await LinkAsync("private");
        var first = await ReleaseAsync(projectId, caveId, PlainPdfBytes);
        var made = await PublishAsync(first, caveId, publisherId, slot: null, PublishActionKind.Create);
        var id = made.Written!.EntityId;
        await WaitAsync(publisher, id, "unplaced");

        var second = await ReleaseAsync(projectId, caveId, WarningPdfBytes);
        var replaced = await PublishAsync(second, caveId, publisherId, made.Slot, PublishActionKind.Update);
        replaced.Refused.ShouldBeNull();
        replaced.Before!.CurrentSha256.ShouldBe(Sha(PlainPdfBytes));
        replaced.Written!.EntityId.ShouldBe(id, "the sheet is replaced in place");

        var map = await MapAsync(id);
        (await ShaOfAsync(map.SourceFileId!.Value)).ShouldBe(Sha(WarningPdfBytes));
        map.Status.ShouldBe(RasterStatus.Processing);
        await WaitAsync(publisher, id, "unplaced");
        (await CountAsync<GeoreferencedMap>(m => m.CaveFeatureId == caveId)).ShouldBe(1);
    }

    /// <summary>
    /// Somebody with Write on the sheet cleared its tie to the cave through the sheet's own route; the
    /// next publication ties it again and says so. Without that the next plan of a protected cave would
    /// be drawn into a sheet that the sheet's whole audience may read.
    /// </summary>
    [Fact]
    public async Task A_tie_cleared_by_hand_is_set_again_and_the_result_says_so()
    {
        var (caveId, projectId) = await LinkAsync("authenticated", locationProtected: true);
        var release = await ReleaseAsync(projectId, caveId, PlainPdfBytes);
        var made = await PublishAsync(release, caveId, publisherId, slot: null, PublishActionKind.Create);
        var id = made.Written!.EntityId;
        var sheet = await WaitAsync(publisher, id, "unplaced");

        // A reader who may not place the protected cave does not see its sheet.
        (await reader.GetAsync($"/api/v1/georeferenced-maps/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var untie = await publisher.PutAsJsonAsync($"/api/v1/georeferenced-maps/{id}", new
        {
            name = sheet.GetProperty("name").GetString(),
            description = (string?)null,
            mapKind = "caveMap",
            minZoom = (int?)null,
            maxZoom = (int?)null,
            attribution = (string?)null,
            defaultOpacity = 0.8,
            caveFeatureId = (Guid?)null,
            cavingGroupId = (Guid?)null,
            visibility = "authenticated",
        });
        untie.StatusCode.ShouldBe(HttpStatusCode.OK, await untie.Content.ReadAsStringAsync());
        (await MapAsync(id)).CaveFeatureId.ShouldBeNull();

        var next = await ReleaseAsync(projectId, caveId, WarningPdfBytes);
        var tended = await PublishAsync(next, caveId, publisherId, made.Slot, PublishActionKind.Update);
        tended.Notes!.TieRestored.ShouldBeTrue();
        (await MapAsync(id)).CaveFeatureId.ShouldBe(caveId);
        await WaitAsync(publisher, id, "unplaced");
        (await reader.GetAsync($"/api/v1/georeferenced-maps/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// A file replaced by hand through the sheet's own route is what the sheet holds now: its facts
    /// report that file, not the one the pipeline last wrote, so the next publication sees a change and
    /// replaces it — even with a release whose plan is the one published before.
    /// </summary>
    [Fact]
    public async Task A_file_replaced_by_hand_is_seen_as_a_change_and_replaced_again()
    {
        var (caveId, projectId) = await LinkAsync("private");
        var release = await ReleaseAsync(projectId, caveId, PlainPdfBytes);
        var made = await PublishAsync(release, caveId, publisherId, slot: null, PublishActionKind.Create);
        var id = made.Written!.EntityId;
        await WaitAsync(publisher, id, "unplaced");
        made.Slot!.LastSha256.ShouldBe(Sha(PlainPdfBytes));

        var byHand = await ReplaceAsync(publisher, id, "drawn-by-hand.pdf", LayeredPdfBytes);
        byHand.StatusCode.ShouldBe(HttpStatusCode.OK, await byHand.Content.ReadAsStringAsync());
        await WaitAsync(publisher, id, "unplaced");

        var again = await PublishAsync(release, caveId, publisherId, made.Slot, PublishActionKind.Update);
        again.Before!.CurrentSha256.ShouldBe(Sha(LayeredPdfBytes), "the sheet holds the file put there by hand");
        again.Before.CurrentSha256.ShouldNotBe(again.Before.LastSha256);
        again.Refused.ShouldBeNull();
        (await ShaOfAsync((await MapAsync(id)).SourceFileId!.Value)).ShouldBe(Sha(PlainPdfBytes));
        await WaitAsync(publisher, id, "unplaced");
    }

    /// <summary>
    /// <c>placement: manual</c>: the first publication leaves a plan with no place of its own waiting to be
    /// placed; somebody places it once; every later publication keeps that place.
    /// </summary>
    [Fact]
    public async Task A_sheet_placed_by_hand_once_keeps_its_place_at_every_later_publication()
    {
        var (caveId, projectId) = await LinkAsync("private");
        var made = await PublishAsync(
            await ReleaseAsync(projectId, caveId, PlainPdfBytes), caveId, publisherId, slot: null, PublishActionKind.Create);
        var id = made.Written!.EntityId;
        await WaitAsync(publisher, id, "unplaced");
        await PlaceAsync(publisher, id, 24.000, 45.502, 24.004, 45.500);
        await WaitAsync(publisher, id, "ready");

        await PublishAsync(
            await ReleaseAsync(projectId, caveId, WarningPdfBytes), caveId, publisherId, made.Slot, PublishActionKind.Update);
        var kept = await WaitAsync(publisher, id, "ready");
        kept.GetProperty("placementSource").GetString().ShouldBe("manual");
        var ring = kept.GetProperty("bbox").GetProperty("coordinates")[0];
        ring[0][0].GetDouble().ShouldBe(24.000, 0.0002);
        ring[2][0].GetDouble().ShouldBe(24.004, 0.0002);
    }

    /// <summary>A sheet still being drawn is withheld — the publication goes on — and is left as it was.</summary>
    [Fact]
    public async Task A_sheet_being_drawn_is_withheld_not_failed()
    {
        var (caveId, projectId) = await LinkAsync("private");
        var made = await PublishAsync(
            await ReleaseAsync(projectId, caveId, PlainPdfBytes), caveId, publisherId, slot: null, PublishActionKind.Create);
        var id = made.Written!.EntityId;
        await WaitAsync(publisher, id, "unplaced");
        var before = (await MapAsync(id)).SourceFileId;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().GeoreferencedMaps
                .Where(m => m.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, RasterStatus.Processing));
        }

        var busy = await PublishAsync(
            await ReleaseAsync(projectId, caveId, WarningPdfBytes), caveId, publisherId, made.Slot, PublishActionKind.Update);
        busy.Before!.Busy.ShouldBeTrue();
        busy.Refused.ShouldBe(PublishCodes.EntityBusy);
        busy.Written.ShouldBeNull();
        (await MapAsync(id)).SourceFileId.ShouldBe(before);
    }

    /// <summary>A publisher who may not create a map is refused the create; nothing is made.</summary>
    [Fact]
    public async Task A_publisher_who_may_not_make_maps_is_withheld_the_create()
    {
        var (caveId, projectId) = await LinkAsync("private");
        var refused = await PublishAsync(
            await ReleaseAsync(projectId, caveId, PlainPdfBytes), caveId, viewerId, slot: null, PublishActionKind.Create);
        refused.Refused.ShouldBe(PublishCodes.CreateForbidden);
        refused.Slot.ShouldBeNull();
        (await CountAsync<GeoreferencedMap>(m => m.CaveFeatureId == caveId)).ShouldBe(0);
    }

    /// <summary>
    /// What placing by the build's bounding box would have given, the plan gives by itself: Therion writes
    /// a plan of a survey with a coordinate system as a PDF that says where its stations lie, and the
    /// sheet is placed by it as soon as it is drawn.
    /// </summary>
    [Fact]
    public async Task A_plan_Therion_wrote_for_a_survey_with_a_coordinate_system_is_placed_by_its_own_georeferencing()
    {
        var plan = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "therion-plan", "invented-plan.pdf"));
        var (caveId, projectId) = await LinkAsync("private");
        var made = await PublishAsync(await ReleaseAsync(projectId, caveId, plan), caveId, publisherId, slot: null, PublishActionKind.Create);

        var ready = await WaitAsync(publisher, made.Written!.EntityId, "ready");
        ready.GetProperty("placementSource").GetString().ShouldBe("embedded");
        ready.GetProperty("placement").GetProperty("crs").GetString().ShouldBe("EPSG:3844");

        // The invented survey's four fixed stations lie between 25.64197 and 25.64327 east and 45.81792
        // and 45.81847 north; the page holds them with the drawing's margin around.
        var ring = ready.GetProperty("bbox").GetProperty("coordinates")[0];
        var lons = Enumerable.Range(0, 4).Select(i => ring[i][0].GetDouble()).ToList();
        var lats = Enumerable.Range(0, 4).Select(i => ring[i][1].GetDouble()).ToList();
        lons.Min().ShouldBeLessThan(25.64197);
        lons.Max().ShouldBeGreaterThan(25.64327);
        lats.Min().ShouldBeLessThan(45.81792);
        lats.Max().ShouldBeGreaterThan(45.81847);
        (lons.Max() - lons.Min()).ShouldBeLessThan(0.0025, "the page is the drawing and its margin, not more");
        (lats.Max() - lats.Min()).ShouldBeLessThan(0.0015);
    }

    // ---- set-up -----------------------------------------------------------------------------------

    /// <summary>A cave made by the publisher through the route, and a link of it.</summary>
    private async Task<(Guid CaveId, Guid ProjectId)> LinkAsync(string visibility, bool locationProtected = false)
    {
        var response = await publisher.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Invented sheet cave {Guid.NewGuid():N}"[..36],
            caveTypeId,
            visibility,
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var caveId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var project = new PipelineProject
        {
            CaveFeatureId = caveId,
            Name = $"invented-sheets-{tag}",
            RepositoryUrl = $"https://git.invalid/sheets-{tag}.git",
            Branch = "main",
            Watching = false,
            CreatedBy = publisherId,
            OwnerUserId = publisherId,
            Visibility = Visibility.Private,
        };
        db.PipelineProjects.Add(project);
        await db.SaveChangesAsync();
        return (caveId, project.Id);
    }

    private async Task<(PipelineRelease Release, PipelineReleaseOutput Output)> ReleaseAsync(Guid projectId, Guid caveId, byte[] plan)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var release = await PublishingTestData.ReleaseAsync(
            db,
            scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(),
            projectId,
            [new MadeUpOutput(Target, Output, "map-sheet", plan, "plan.pdf")],
            coveredCaves: [caveId]);
        var output = await db.PipelineReleaseOutputs.AsNoTracking().SingleAsync(o => o.PipelineReleaseId == release.Id);
        return (release, output);
    }

    private Task<SlotHarnessResult> PublishAsync(
        (PipelineRelease Release, PipelineReleaseOutput Output) release,
        Guid caveId,
        Guid by,
        PipelineSlot? slot,
        PublishActionKind kind) =>
        new SlotWriterHarness(factory.Services).RunAsync(release.Release, release.Output, caveId, by, slot, kind);

    private async Task<GeoreferencedMap> MapAsync(Guid id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().GeoreferencedMaps.AsNoTracking().SingleAsync(m => m.Id == id);
    }

    private async Task<string> ShaOfAsync(Guid fileId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().StoredFiles.AsNoTracking()
            .Where(f => f.Id == fileId).Select(f => f.Sha256).SingleAsync();
    }

    private async Task<int> CountAsync<T>(System.Linq.Expressions.Expression<Func<T, bool>> where)
        where T : class
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Set<T>().CountAsync(where);
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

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
