// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// A repository's KML written into a vector layer of the cave, through the layer's writer called as a
/// publication calls it: the layer made at the first publication — tied to the cave, the publisher's,
/// never shown to visitors — and read again in place from the next file; the tie set again when it was
/// cleared; a file put there by hand seen as a change; a layer that may draw a cave whose location is
/// protected shown only to people who may place it; and no layer written of a survey with no coordinate
/// system, by a publisher who may not make one, or while the layer is still being read.
/// </summary>
public sealed class PipelineSlotLayerTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Target = "main";
    private const string Output = "outline";

    private static readonly byte[] FirstKml = Kml(("Invented entrance", 25.641, 45.818));
    private static readonly byte[] SecondKml = Kml(("Invented entrance", 25.641, 45.818), ("Invented shaft", 25.642, 45.819));
    private static readonly byte[] HandKml = Kml(("Drawn by hand", 25.643, 45.817));

    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;

    private HttpClient publisher = null!;
    private HttpClient reader = null!;
    private Guid publisherId;
    private Guid viewerId;
    private long caveTypeId;

    public PipelineSlotLayerTests(PostgresFixture postgres)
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
        publisherId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"slotlayer-pub-{suffix}@t.local");
        viewerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"slotlayer-read-{suffix}@t.local");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
        }

        publisher = await AuthHelper.BearerClientAsync(factory, $"slotlayer-pub-{suffix}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"slotlayer-read-{suffix}@t.local");
    }

    /// <summary>
    /// The model as KML from the export catalogue, or a <c>.kml</c> the project's own configuration
    /// exports and the file takes: the writer is handed a KML either way, and makes the same layer.
    /// </summary>
    [Theory]
    [InlineData("model.kml")]
    [InlineData("exports/outline.kml")]
    public async Task The_first_publication_makes_a_layer_tied_to_the_cave_owned_by_the_publisher_and_never_public(string path)
    {
        var (caveId, projectId) = await LinkAsync("public");

        var made = await PublishAsync(await ReleaseAsync(projectId, caveId, FirstKml, path), caveId, publisherId, slot: null, PublishActionKind.Create);
        made.Refused.ShouldBeNull();
        made.Notes!.TieRestored.ShouldBeFalse("a layer made tied to its cave needs no restoring");
        var id = made.Written!.EntityId;
        made.Slot!.GeofileId.ShouldBe(id);

        var layer = await LayerAsync(id);
        layer.CaveFeatureId.ShouldBe(caveId);
        layer.OwnerUserId.ShouldBe(publisherId);
        layer.Visibility.ShouldBe(Visibility.Authenticated, "a public cave's layer is for every signed-in account, never for visitors");
        layer.CavingGroupId.ShouldBeNull();
        layer.Format.ShouldBe(GeofileFormat.Kml);
        layer.Name.ShouldBe(Output);
        made.Written.StoredFileId.ShouldBe(layer.FileId);
        (await ShaOfAsync(layer.FileId)).ShouldBe(Sha(FirstKml));

        (await WaitAsync(id)).FeatureCount.ShouldBe(1);
    }

    /// <summary>
    /// A zipped shapefile is a layer of its own format, drawn where its coordinate system says, and the
    /// next one is read into the same layer: its style and its tie to the cave stay.
    /// </summary>
    [Fact]
    public async Task A_shapefile_makes_a_layer_and_the_next_one_replaces_its_file_in_place()
    {
        const string path = "files/outline/plan.shp.zip";
        var (caveId, projectId) = await LinkAsync("private");
        var made = await PublishAsync(
            await ReleaseAsync(projectId, caveId, MadeUpShapefile.Zip([("Invented hall", 400_000, 5_000_000)], epsg: 32635), path),
            caveId, publisherId, slot: null, PublishActionKind.Create);
        made.Refused.ShouldBeNull();
        var id = made.Written!.EntityId;
        var layer = await WaitAsync(id);
        layer.Format.ShouldBe(GeofileFormat.Shapefile);
        layer.CaveFeatureId.ShouldBe(caveId);
        layer.FeatureCount.ShouldBe(1);
        // Metres of the projection, read as such and not as degrees.
        layer.Bbox.ShouldNotBeNull().Centroid.Y.ShouldBe(45.146, 0.01);
        await DbAsync(db => db.Geofiles.Where(g => g.Id == id).ExecuteUpdateAsync(s => s.SetProperty(g => g.Style, "{\"color\":\"#123456\"}")));

        var replaced = await PublishAsync(
            await ReleaseAsync(projectId, caveId, MadeUpShapefile.Zip([("Invented hall", 400_000, 5_000_000), ("Invented shaft", 400_010, 5_000_010)], epsg: 32635), path),
            caveId, publisherId, made.Slot, PublishActionKind.Update);
        replaced.Refused.ShouldBeNull();
        replaced.Written!.EntityId.ShouldBe(id);
        var after = await WaitAsync(id);
        after.FeatureCount.ShouldBe(2);
        after.CaveFeatureId.ShouldBe(caveId);
        after.Style.ShouldNotBeNull().ShouldContain("#123456");
    }

    [Theory]
    [InlineData(".prj", PublishCodes.ShapefileNoCoordinateSystem)]
    [InlineData(".dbf", PublishCodes.ShapefileIncomplete)]
    public async Task No_layer_is_made_or_replaced_from_a_shapefile_with_a_part_missing(string part, string code)
    {
        const string path = "files/outline/plan.shp.zip";
        (string, double, double)[] points = [("Invented hall", 400_000, 5_000_000)];
        var (caveId, projectId) = await LinkAsync("private");
        var broken = MadeUpShapefile.Zip(points, epsg: 32635, leaveOut: [part]);

        var refused = await PublishAsync(await ReleaseAsync(projectId, caveId, broken, path), caveId, publisherId, slot: null, PublishActionKind.Create);
        refused.Refused.ShouldBe(code);
        (await CountAsync<Geofile>(g => g.CaveFeatureId == caveId)).ShouldBe(0);

        var made = await PublishAsync(
            await ReleaseAsync(projectId, caveId, MadeUpShapefile.Zip(points, epsg: 32635), path), caveId, publisherId, slot: null, PublishActionKind.Create);
        var before = await WaitAsync(made.Written!.EntityId);
        var kept = await PublishAsync(await ReleaseAsync(projectId, caveId, broken, path), caveId, publisherId, made.Slot, PublishActionKind.Update);
        kept.Refused.ShouldBe(code);
        (await LayerAsync(before.Id)).FileId.ShouldBe(before.FileId);
    }

    [Fact]
    public async Task A_shapefile_layer_of_a_cave_whose_location_is_protected_is_shown_only_to_who_may_place_it()
    {
        var (caveId, projectId) = await LinkAsync("authenticated", locationProtected: true);
        var archive = MadeUpShapefile.Zip([("Invented hall", 400_000, 5_000_000)], epsg: 32635);

        var made = await PublishAsync(
            await ReleaseAsync(projectId, caveId, archive, "files/outline/plan.shp.zip"), caveId, publisherId, slot: null, PublishActionKind.Create);

        made.Refused.ShouldBeNull();
        var layer = await WaitAsync(made.Written!.EntityId);
        layer.CaveFeatureId.ShouldBe(caveId);
        layer.Visibility.ShouldBe(Visibility.Authenticated);
        await ShownToPlacersOnlyAsync(layer.Id);
    }

    [Fact]
    public async Task The_next_publication_reads_the_same_layer_from_the_new_file()
    {
        var (caveId, projectId) = await LinkAsync("private");
        var made = await PublishAsync(await ReleaseAsync(projectId, caveId, FirstKml), caveId, publisherId, slot: null, PublishActionKind.Create);
        var id = made.Written!.EntityId;
        await WaitAsync(id);

        var replaced = await PublishAsync(await ReleaseAsync(projectId, caveId, SecondKml), caveId, publisherId, made.Slot, PublishActionKind.Update);
        replaced.Refused.ShouldBeNull();
        replaced.Before!.CurrentSha256.ShouldBe(Sha(FirstKml));
        replaced.Before.Busy.ShouldBeFalse();
        replaced.Written!.EntityId.ShouldBe(id, "the layer is read again in place");

        var layer = await WaitAsync(id);
        (await ShaOfAsync(layer.FileId)).ShouldBe(Sha(SecondKml));
        layer.FeatureCount.ShouldBe(2);
        layer.Visibility.ShouldBe(Visibility.Private);
        (await CountAsync<Geofile>(g => g.CaveFeatureId == caveId)).ShouldBe(1);
    }

    /// <summary>
    /// The tie is cleared behind the writer's back; the next publication ties the layer again and says
    /// so. Without that, a layer of a cave protected later would reach everyone its audience admits.
    /// </summary>
    [Fact]
    public async Task A_tie_cleared_is_set_again_and_the_result_says_so()
    {
        var (caveId, projectId) = await LinkAsync("authenticated");
        var made = await PublishAsync(await ReleaseAsync(projectId, caveId, FirstKml), caveId, publisherId, slot: null, PublishActionKind.Create);
        var id = made.Written!.EntityId;
        await WaitAsync(id);
        await DbAsync(db => db.Geofiles.Where(g => g.Id == id).ExecuteUpdateAsync(s => s.SetProperty(g => g.CaveFeatureId, (Guid?)null)));

        var tended = await PublishAsync(await ReleaseAsync(projectId, caveId, SecondKml), caveId, publisherId, made.Slot, PublishActionKind.Update);
        tended.Notes!.TieRestored.ShouldBeTrue();
        (await LayerAsync(id)).CaveFeatureId.ShouldBe(caveId);
        await WaitAsync(id);
    }

    /// <summary>
    /// A file put into the layer by hand is what the layer holds now: its facts report that file, not
    /// the one the pipeline last wrote, so the next publication sees a change and replaces it — even
    /// with the release it published before.
    /// </summary>
    [Fact]
    public async Task A_file_put_there_by_hand_is_seen_as_a_change_and_replaced_again()
    {
        var (caveId, projectId) = await LinkAsync("private");
        var release = await ReleaseAsync(projectId, caveId, FirstKml);
        var made = await PublishAsync(release, caveId, publisherId, slot: null, PublishActionKind.Create);
        var id = made.Written!.EntityId;
        await WaitAsync(id);
        made.Slot!.LastSha256.ShouldBe(Sha(FirstKml));

        await ReplaceByHandAsync(id, HandKml);
        await WaitAsync(id);

        var again = await PublishAsync(release, caveId, publisherId, made.Slot, PublishActionKind.Update);
        again.Before!.CurrentSha256.ShouldBe(Sha(HandKml), "the layer holds the file put there by hand");
        again.Before.CurrentSha256.ShouldNotBe(again.Before.LastSha256);
        again.Refused.ShouldBeNull();
        (await ShaOfAsync((await WaitAsync(id)).FileId)).ShouldBe(Sha(FirstKml));
    }

    /// <summary>
    /// A file the import cannot read costs the readers nothing: the layer is still offered to the map and
    /// drawn from the file before it, and the next publication does not take that for a change by hand.
    /// </summary>
    [Fact]
    public async Task A_published_file_that_cannot_be_read_leaves_the_layer_on_the_map_as_it_was()
    {
        var (caveId, projectId) = await LinkAsync("authenticated");
        var made = await PublishAsync(await ReleaseAsync(projectId, caveId, FirstKml), caveId, publisherId, slot: null, PublishActionKind.Create);
        var id = made.Written!.EntityId;
        var before = await WaitAsync(id);

        var unreadable = Kml();
        var sent = await PublishAsync(await ReleaseAsync(projectId, caveId, unreadable), caveId, publisherId, made.Slot, PublishActionKind.Update);
        sent.Refused.ShouldBeNull();
        await ReadyAsReadBeforeAsync();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while ((await LayerAsync(id)).ReplacementPending)
        {
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the file was neither taken nor refused");
            await Task.Delay(100);
        }

        (await LayerAsync(id)).ReplacementError.ShouldNotBeNullOrEmpty();
        await ReadyAsReadBeforeAsync();

        var next = await PublishAsync(await ReleaseAsync(projectId, caveId, SecondKml), caveId, publisherId, sent.Slot, PublishActionKind.Update);
        next.Before!.CurrentSha256.ShouldBe(Sha(FirstKml));
        next.Before.LastSha256.ShouldBe(Sha(FirstKml), "the layer holds what the pipeline left there, not a change by hand");
        (await WaitAsync(id)).FeatureCount.ShouldBe(2);

        async Task ReadyAsReadBeforeAsync()
        {
            var page = await reader.GetFromJsonAsync<JsonElement>("/api/v1/geofiles?ready=true&pageSize=100");
            var layer = page.GetProperty("items").EnumerateArray().Single(g => g.GetProperty("id").GetGuid() == id);
            layer.GetProperty("fileId").GetGuid().ShouldBe(before.FileId);
            layer.GetProperty("featureCount").GetInt32().ShouldBe(1);
            var drawn = await reader.GetFromJsonAsync<JsonElement>($"/api/v1/map/geofiles/{id}/features?bbox=-180,-90,180,90");
            drawn.GetProperty("features").GetArrayLength().ShouldBe(1);
        }
    }

    /// <summary>
    /// The repository's file was refused, and so was the one somebody then tried by hand: the layer still
    /// holds what the pipeline left there. A file put there by hand that is taken is a change, as ever.
    /// </summary>
    [Fact]
    public async Task A_file_refused_from_a_hand_after_the_published_one_is_no_change_by_hand()
    {
        var (caveId, projectId) = await LinkAsync("private");
        var made = await PublishAsync(await ReleaseAsync(projectId, caveId, FirstKml), caveId, publisherId, slot: null, PublishActionKind.Create);
        var id = made.Written!.EntityId;
        await WaitAsync(id);

        var sent = await PublishAsync(await ReleaseAsync(projectId, caveId, Kml()), caveId, publisherId, made.Slot, PublishActionKind.Update);
        var first = await RefusedAsync();
        await ReplaceByHandAsync(id, [.. Kml(), (byte)'\n']);
        await RefusedAsync();
        await ReplaceByHandAsync(id, [.. Kml(), (byte)'\n', (byte)'\n']);
        var last = await RefusedAsync();
        last.ReplacementSha256.ShouldBe(first.ReplacementSha256);

        var again = await PublishAsync(await ReleaseAsync(projectId, caveId, SecondKml), caveId, publisherId, sent.Slot, PublishActionKind.Update);
        again.Before!.CurrentSha256.ShouldBe(Sha(FirstKml));
        again.Before.LastSha256.ShouldBe(Sha(FirstKml), "nothing put there by hand was taken");
        await WaitAsync(id);

        var refusedAgain = await PublishAsync(await ReleaseAsync(projectId, caveId, Kml()), caveId, publisherId, again.Slot, PublishActionKind.Update);
        await RefusedAsync();
        await ReplaceByHandAsync(id, HandKml);
        await WaitAsync(id);
        var next = await PublishAsync(await ReleaseAsync(projectId, caveId, FirstKml), caveId, publisherId, refusedAgain.Slot, PublishActionKind.Update);
        next.Before!.CurrentSha256.ShouldBe(Sha(HandKml));
        next.Before.LastSha256.ShouldNotBe(next.Before.CurrentSha256);
        await WaitAsync(id);

        async Task<Geofile> RefusedAsync()
        {
            var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while (true)
            {
                var layer = await LayerAsync(id);
                if (!layer.ReplacementPending)
                {
                    layer.ReplacementError.ShouldNotBeNullOrEmpty();
                    return layer;
                }

                DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the file was neither taken nor refused");
                await Task.Delay(100);
            }
        }
    }

    /// <summary>The position of a cave somebody removed for good is still its position, and nobody can say who may know it.</summary>
    [Fact]
    public async Task A_layer_of_a_repository_that_also_covers_a_cave_that_is_gone_is_shown_to_nobody_but_an_administrator()
    {
        var (caveId, projectId) = await LinkAsync("authenticated");
        var gone = Guid.NewGuid();

        var made = await PublishAsync(
            await ReleaseAsync(projectId, caveId, FirstKml, covered: [caveId, gone]), caveId, publisherId, slot: null, PublishActionKind.Create);

        made.Refused.ShouldBeNull();
        var layer = await WaitAsync(made.Written!.EntityId);
        layer.BuildCaves.ShouldNotBeNull().ShouldBe([caveId, gone], ignoreOrder: true);
        (await reader.GetAsync($"/api/v1/geofiles/{layer.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await publisher.GetAsync($"/api/v1/geofiles/{layer.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_layer_of_a_cave_whose_location_is_protected_is_tied_as_it_is_made_and_shown_only_to_who_may_place_it()
    {
        var (caveId, projectId) = await LinkAsync("authenticated", locationProtected: true);

        var made = await PublishAsync(await ReleaseAsync(projectId, caveId, FirstKml), caveId, publisherId, slot: null, PublishActionKind.Create);
        made.Refused.ShouldBeNull();
        made.Notes!.TieRestored.ShouldBeFalse("the layer is tied when it is made, not afterwards");
        var layer = await WaitAsync(made.Written!.EntityId);
        layer.CaveFeatureId.ShouldBe(caveId);
        layer.BuildCaves.ShouldBe([caveId]);
        await ShownToPlacersOnlyAsync(layer.Id);

        // Replaced by the next publication, it is still shown to them alone.
        var replaced = await PublishAsync(await ReleaseAsync(projectId, caveId, SecondKml), caveId, publisherId, made.Slot, PublishActionKind.Update);
        replaced.Refused.ShouldBeNull();
        await WaitAsync(layer.Id);
        await ShownToPlacersOnlyAsync(layer.Id);
    }

    /// <summary>
    /// A repository that covers a protected cave besides the target's own may draw that cave into the
    /// target's file — a configuration's own export of the whole system does — and nobody can tell from
    /// the file. So the layer is judged by every cave covered, whichever one the target is bound to; and
    /// it keeps them, since the earlier files of the layer draw what they drew.
    /// </summary>
    [Fact]
    public async Task A_layer_of_a_repository_that_also_covers_a_protected_cave_is_judged_by_that_cave_too()
    {
        var (caveId, projectId) = await LinkAsync("authenticated");
        var neighbour = await CaveAsync("authenticated", locationProtected: true);

        var made = await PublishAsync(
            await ReleaseAsync(projectId, caveId, FirstKml, covered: [caveId, neighbour]), caveId, publisherId, slot: null, PublishActionKind.Create);
        made.Refused.ShouldBeNull();
        var layer = await WaitAsync(made.Written!.EntityId);
        layer.CaveFeatureId.ShouldBe(caveId);
        layer.BuildCaves.ShouldNotBeNull().ShouldBe([caveId, neighbour], ignoreOrder: true);
        await ShownToPlacersOnlyAsync(layer.Id);

        // The next file covers the open cave alone; the layer still answers for both.
        var next = await PublishAsync(await ReleaseAsync(projectId, caveId, SecondKml), caveId, publisherId, made.Slot, PublishActionKind.Update);
        next.Refused.ShouldBeNull();
        (await WaitAsync(layer.Id)).BuildCaves.ShouldNotBeNull().ShouldContain(neighbour);
        await ShownToPlacersOnlyAsync(layer.Id);

        // The same repository without the protected cave makes a layer everybody it is open to is shown.
        var (openCave, openProject) = await LinkAsync("authenticated");
        var open = await PublishAsync(await ReleaseAsync(openProject, openCave, FirstKml), openCave, publisherId, slot: null, PublishActionKind.Create);
        open.Refused.ShouldBeNull();
        await WaitAsync(open.Written!.EntityId);
        (await reader.GetAsync($"/api/v1/geofiles/{open.Written.EntityId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// Whoever reads the layer is asked for the exact position by the derived column of its caves, so no
    /// layer is written while a cave is marked protected and that column has not caught up.
    /// </summary>
    [Fact]
    public async Task No_layer_is_made_of_a_protected_cave_whose_derived_flag_is_stale()
    {
        var (caveId, projectId) = await LinkAsync("authenticated");
        await DbAsync(db => db.Features.Where(f => f.Id == caveId)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, true).SetProperty(f => f.IsProtectedEffective, false)));

        var refused = await PublishAsync(await ReleaseAsync(projectId, caveId, FirstKml), caveId, publisherId, slot: null, PublishActionKind.Create);
        refused.Refused.ShouldBe(PublishCodes.ChangedMeanwhile);
        (await CountAsync<Geofile>(g => g.CaveFeatureId == caveId)).ShouldBe(0);
    }

    /// <summary>
    /// A layer made while the cave was open is withheld from the moment the cave is protected, is given
    /// new files as before, and is shown again once the protection is lifted; nothing on the layer changes.
    /// </summary>
    [Fact]
    public async Task A_layer_of_a_cave_protected_since_is_withheld_and_still_replaced_and_shown_again_when_the_protection_ends()
    {
        var (caveId, projectId) = await LinkAsync("authenticated");
        var made = await PublishAsync(await ReleaseAsync(projectId, caveId, FirstKml), caveId, publisherId, slot: null, PublishActionKind.Create);
        var id = made.Written!.EntityId;
        var before = await WaitAsync(id);
        (await reader.GetAsync($"/api/v1/geofiles/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await ProtectAsync(caveId, true);
        await ShownToPlacersOnlyAsync(id);

        var replaced = await PublishAsync(await ReleaseAsync(projectId, caveId, SecondKml), caveId, publisherId, made.Slot, PublishActionKind.Update);
        replaced.Refused.ShouldBeNull();
        var after = await WaitAsync(id);
        after.FileId.ShouldNotBe(before.FileId);
        after.CaveFeatureId.ShouldBe(caveId);
        after.Visibility.ShouldBe(before.Visibility);
        await ShownToPlacersOnlyAsync(id);

        await ProtectAsync(caveId, false);
        (await reader.GetAsync($"/api/v1/geofiles/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private Task ProtectAsync(Guid caveId, bool on) => DbAsync(db => db.Features.Where(f => f.Id == caveId)
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, on).SetProperty(f => f.IsProtectedEffective, on)));

    /// <summary>The publisher places every cave of these tests; the reader is one of the layer's audience and places no protected one.</summary>
    private async Task ShownToPlacersOnlyAsync(Guid layerId)
    {
        (await publisher.GetAsync($"/api/v1/geofiles/{layerId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await reader.GetAsync($"/api/v1/geofiles/{layerId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>Without a coordinate system Therion writes metres where a KML holds degrees: no layer is made of that.</summary>
    [Fact]
    public async Task No_layer_is_made_of_a_survey_without_a_coordinate_system()
    {
        var (caveId, projectId) = await LinkAsync("private");
        var release = await ReleaseAsync(projectId, caveId, FirstKml);
        var figures = JsonSerializer.Serialize(
            new Dictionary<string, object> { [Target] = new { lengthM = 12.5, depthM = 3.0, georeferenced = false } },
            JsonSerializerOptions.Web);
        await DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Release.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Figures, figures)));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            release = (await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineReleases.AsNoTracking()
                .SingleAsync(r => r.Id == release.Release.Id), release.Output);
        }

        var refused = await PublishAsync(release, caveId, publisherId, slot: null, PublishActionKind.Create);
        refused.Refused.ShouldBe(PublishCodes.NotGeoreferenced);
        (await CountAsync<Geofile>(g => g.CaveFeatureId == caveId)).ShouldBe(0);
    }

    [Fact]
    public async Task A_publisher_who_may_not_make_layers_is_withheld_the_create()
    {
        var (caveId, projectId) = await LinkAsync("private");
        var refused = await PublishAsync(await ReleaseAsync(projectId, caveId, FirstKml), caveId, viewerId, slot: null, PublishActionKind.Create);
        refused.Refused.ShouldBe(PublishCodes.CreateForbidden);
        refused.Slot.ShouldBeNull();
        (await CountAsync<Geofile>(g => g.CaveFeatureId == caveId)).ShouldBe(0);
    }

    /// <summary>A layer with an import still to come is withheld — the publication goes on — and left as it was.</summary>
    [Fact]
    public async Task A_layer_being_read_is_withheld_not_failed()
    {
        var (caveId, projectId) = await LinkAsync("private");
        var made = await PublishAsync(await ReleaseAsync(projectId, caveId, FirstKml), caveId, publisherId, slot: null, PublishActionKind.Create);
        var id = made.Written!.EntityId;
        var before = await WaitAsync(id);

        long pending = 0;
        await DbAsync(async db =>
        {
            var job = new ProcessingJob
            {
                Kind = ProcessingJobKinds.GeofileImport,
                Payload = JsonSerializer.Serialize(new GeofileImportPayload(id), JsonSerializerOptions.Web),
                RequestedBy = publisherId,
                NotBefore = DateTimeOffset.UtcNow.AddHours(1),
            };
            db.ProcessingJobs.Add(job);
            await db.SaveChangesAsync();
            pending = job.Id;
            return 1;
        });

        try
        {
            var busy = await PublishAsync(await ReleaseAsync(projectId, caveId, SecondKml), caveId, publisherId, made.Slot, PublishActionKind.Update);
            busy.Before!.Busy.ShouldBeTrue();
            busy.Refused.ShouldBe(PublishCodes.EntityBusy);
            busy.Written.ShouldBeNull();
            (await LayerAsync(id)).FileId.ShouldBe(before.FileId);
        }
        finally
        {
            await DbAsync(db => db.ProcessingJobs.Where(j => j.Id == pending).ExecuteDeleteAsync());
        }
    }

    // ---- set-up -----------------------------------------------------------------------------------

    /// <summary>An invented KML of named points.</summary>
    private static byte[] Kml(params (string Name, double Lon, double Lat)[] points)
    {
        var placemarks = string.Concat(points.Select(p =>
            $"<Placemark><name>{p.Name}</name><Point><coordinates>{p.Lon.ToString(System.Globalization.CultureInfo.InvariantCulture)},{p.Lat.ToString(System.Globalization.CultureInfo.InvariantCulture)},0</coordinates></Point></Placemark>"));
        return Encoding.UTF8.GetBytes(
            $"""<?xml version="1.0" encoding="UTF-8"?><kml xmlns="http://www.opengis.net/kml/2.2"><Document>{placemarks}</Document></kml>""");
    }

    /// <summary>A cave made by the publisher through the route, and a link of it.</summary>
    private async Task<(Guid CaveId, Guid ProjectId)> LinkAsync(string visibility, bool locationProtected = false)
    {
        var caveId = await CaveAsync(visibility, locationProtected);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var project = new PipelineProject
        {
            CaveFeatureId = caveId,
            Name = $"invented-layers-{tag}",
            RepositoryUrl = $"https://git.invalid/layers-{tag}.git",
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

    /// <summary>A cave made by the publisher through the route.</summary>
    private async Task<Guid> CaveAsync(string visibility, bool locationProtected)
    {
        var response = await publisher.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Invented layer cave {Guid.NewGuid():N}"[..36],
            caveTypeId,
            visibility,
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<(PipelineRelease Release, PipelineReleaseOutput Output)> ReleaseAsync(
        Guid projectId, Guid caveId, byte[] kml, string path = "outline.kml", Guid[]? covered = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var release = await PublishingTestData.ReleaseAsync(
            db,
            scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(),
            projectId,
            [new MadeUpOutput(Target, Output, "vector-layer", kml, path)],
            coveredCaves: covered ?? [caveId]);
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

    /// <summary>Another file put into the layer through the layer's own service, as a person's replace would.</summary>
    private async Task ReplaceByHandAsync(Guid id, byte[] kml)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        StoredContent content;
        await using (var stream = new MemoryStream(kml))
        {
            content = await provider.GetRequiredService<ContentIntake>().FromStreamAsync(stream, "by-hand.kml", null, CancellationToken.None);
        }

        var layer = await provider.GetRequiredService<SilexGisDbContext>().Geofiles.SingleAsync(g => g.Id == id);
        await provider.GetRequiredService<GeofileSources>().ReplaceAsync(layer, content with { Kind = FileKind.Vector }, publisherId, CancellationToken.None);
    }

    /// <summary>The layer once its import has settled, which it must do as imported.</summary>
    private async Task<Geofile> WaitAsync(Guid id)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            var layer = await LayerAsync(id);
            layer.ImportStatus.ShouldNotBe(GeofileImportStatus.Failed, layer.ImportError);
            layer.ReplacementError.ShouldBeNull();
            if (layer.ImportStatus == GeofileImportStatus.Imported && !layer.ReplacementPending)
            {
                return layer;
            }

            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the import did not settle");
            await Task.Delay(150);
        }
    }

    private async Task<Geofile> LayerAsync(Guid id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Geofiles.AsNoTracking().SingleAsync(g => g.Id == id);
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

    private async Task DbAsync(Func<SilexGisDbContext, Task<int>> act)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await act(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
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
