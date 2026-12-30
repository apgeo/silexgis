// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Statistics;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;

namespace SilexGis.Api.Tests;

/// <summary>
/// The figures a cave's survey gives, read for the whole registry at once.
///
/// <para>
/// The registry computes in one statement what a cave's own page computes cave by cave, so the two
/// could drift apart without either looking wrong. Every figure here is therefore compared with the
/// one the cave's page answers over the same uploaded survey, and not with a number worked out for
/// the test.
/// </para>
/// <para>
/// The other half is who sees them. The cave's page answers a reader who may not place the cave as
/// though it had no survey, for everything measured along the legs or between the walls, and shows
/// the same reader the figures of the network as a whole. Both have to come out the same here.
/// </para>
/// </summary>
public sealed class RegistrySurveyMeasureTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];

    private HttpClient owner = null!;
    private HttpClient viewer = null!;
    private long caveTypeId;

    public RegistrySurveyMeasureTests(PostgresFixture postgres)
    {
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-files-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Files:Root"] = filesRoot,
                ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            },
            // No drain in this host: these tests run the job they queued by hand.
            JobWorkers.RemoveFrom);
    }

    public async ValueTask InitializeAsync()
    {
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"rsm-own-{suffix}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"rsm-read-{suffix}@t.local");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
        }

        owner = await AuthHelper.BearerClientAsync(factory, $"rsm-own-{suffix}@t.local");
        viewer = await AuthHelper.BearerClientAsync(factory, $"rsm-read-{suffix}@t.local");
    }

    [Fact]
    public async Task The_registry_reads_the_figures_the_caves_own_page_shows()
    {
        var cave = await SurveyedCaveAsync("SM");
        var indices = (await OkAsync(viewer, $"/api/v1/caves/{cave}/statistics")).GetProperty("indices");
        var sizes = (await OkAsync(viewer, $"/api/v1/caves/{cave}/cross-section")).GetProperty("summary");
        var network = (await OkAsync(viewer, $"/api/v1/caves/{cave}/topology")).GetProperty("topology");
        double Median(string size) => sizes.GetProperty(size).GetProperty("median").GetDouble();

        var expected = new Dictionary<RegistryMeasure, double>
        {
            [RegistryMeasure.MeasuredLength] = indices.GetProperty("totalLengthM").GetDouble(),
            [RegistryMeasure.MeasuredVerticalExtent] = indices.GetProperty("verticalExtentM").GetDouble(),
            [RegistryMeasure.Verticality] = indices.GetProperty("verticality").GetDouble(),
            [RegistryMeasure.Horizontality] = indices.GetProperty("horizontality").GetDouble(),
            [RegistryMeasure.Linearity] = indices.GetProperty("linearity").GetDouble(),
            [RegistryMeasure.MedianPassageWidth] = Median("width"),
            [RegistryMeasure.MedianPassageHeight] = Median("height"),
            [RegistryMeasure.MedianPassageArea] = Median("area"),
            [RegistryMeasure.MedianWidthHeightRatio] = Median("widthHeightRatio"),
            [RegistryMeasure.IndependentLoops] = network.GetProperty("cyclomaticNumber").GetDouble(),
            [RegistryMeasure.PassageJunctions] = network.GetProperty("junctionCount").GetDouble(),
            [RegistryMeasure.DeadEnds] = network.GetProperty("extremityCount").GetDouble(),
            [RegistryMeasure.MeanBranchLength] = network.GetProperty("meanBranchLengthM").GetDouble(),
        };

        // The fixture is worth something only if it closes a loop and climbs.
        expected[RegistryMeasure.IndependentLoops].ShouldBe(1);
        expected[RegistryMeasure.MeasuredVerticalExtent].ShouldBeGreaterThan(50);

        var values = await ReadingsAsync(viewer, cave);
        foreach (var (measure, figure) in expected)
        {
            // The furthest two points are measured with two slightly different spheres, so the
            // comparison is relative; a thousandth is far under anything the page prints.
            values[measure].ShouldNotBeNull(measure.ToString())
                .ShouldBe(figure, Math.Max(1e-9, Math.Abs(figure) * 1e-3), measure.ToString());
        }
    }

    [Fact]
    public async Task A_reader_who_may_not_place_the_cave_sees_the_network_figures_and_no_measured_one()
    {
        var region = $"SP-{suffix}";
        var cave = await SurveyedCaveAsync("SP", locationProtected: true);

        // What the cave's page does with this reader, first: that is the rule being followed.
        (await viewer.GetAsync($"/api/v1/caves/{cave}/statistics")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await viewer.GetAsync($"/api/v1/caves/{cave}/cross-section")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await viewer.GetAsync($"/api/v1/caves/{cave}/topology")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var seenByOwner = await ReadingsAsync(owner, cave);
        var seenByViewer = await ReadingsAsync(viewer, cave);
        foreach (var measure in Enum.GetValues<RegistryMeasure>().Where(m => m.NeedsPlacement()))
        {
            seenByOwner[measure].ShouldNotBeNull(measure.ToString());
            seenByViewer[measure].ShouldBeNull(measure.ToString());
        }

        seenByViewer[RegistryMeasure.IndependentLoops].ShouldBe(1);

        // The rose is the most telling of them: which way a cave runs places it on a hillside.
        (await ComparedAsync(owner, cave)).GetProperty("rose").ValueKind.ShouldBe(JsonValueKind.Object);
        (await ComparedAsync(viewer, cave)).GetProperty("rose").ValueKind.ShouldBe(JsonValueKind.Null);

        // Over the registry the cave is counted and not measured, exactly like one with no survey.
        // It is not dropped: a total one smaller than the list of caves would say so.
        var measured = await OkAsync(
            viewer, $"/api/v1/stats/registry/distribution?measure=measuredLength&region={region}");
        measured.GetProperty("caveCount").GetInt32().ShouldBe(1);
        measured.GetProperty("measuredCount").GetInt32().ShouldBe(0);
        measured.GetProperty("maximum").ValueKind.ShouldBe(JsonValueKind.Null);
        measured.GetProperty("basisKind").GetString().ShouldBe("surveyed");

        // Nor does it stand behind a line that uses one of them, on either axis.
        foreach (var axes in new[] { "x=measuredLength&y=independentLoops", "x=surveyedLength&y=verticality" })
        {
            var route = $"/api/v1/stats/registry/correlation/pairs?{axes}&region={region}";
            (await OkAsync(viewer, route)).GetProperty("count").GetInt32().ShouldBe(0, axes);
            (await OkAsync(owner, route)).GetProperty("count").GetInt32().ShouldBe(1, axes);
        }

        (await OkAsync(
                viewer,
                $"/api/v1/stats/registry/correlation/pairs?x=surveyedLength&y=independentLoops&region={region}"))
            .GetProperty("count").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task A_compared_rose_is_the_one_on_the_caves_page()
    {
        var cave = await SurveyedCaveAsync("SR");
        var page = (await OkAsync(viewer, $"/api/v1/caves/{cave}/orientation")).GetProperty("bins");
        var rose = (await ComparedAsync(viewer, cave)).GetProperty("rose");

        rose.GetProperty("isApproximation").GetBoolean().ShouldBeFalse();
        rose.GetProperty("bins").GetRawText().ShouldBe(page.GetRawText());
    }

    private async Task<Dictionary<RegistryMeasure, double?>> ReadingsAsync(HttpClient client, Guid cave)
    {
        var body = await OkAsync(client, $"/api/v1/stats/registry/caves?caves={cave}");
        var values = body.GetProperty("caves")[0].GetProperty("values").EnumerateArray().ToList();
        return body.GetProperty("measures").EnumerateArray()
            .Select((measure, i) => (
                Measure: Enum.Parse<RegistryMeasure>(measure.GetString()!, ignoreCase: true),
                Value: values[i].ValueKind == JsonValueKind.Null ? (double?)null : values[i].GetDouble()))
            .ToDictionary(r => r.Measure, r => r.Value);
    }

    private static async Task<JsonElement> ComparedAsync(HttpClient client, Guid cave) =>
        (await OkAsync(client, $"/api/v1/stats/registry/caves?caves={cave}")).GetProperty("caves")[0];

    private static async Task<JsonElement> OkAsync(HttpClient client, string route)
    {
        var response = await client.GetAsync(route);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>A cave with the fixture survey uploaded, read and measured.</summary>
    private async Task<Guid> SurveyedCaveAsync(string prefix, bool locationProtected = false)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Measured {Guid.NewGuid():N}"[..30],
            caveTypeId,
            region = $"{prefix}-{suffix}",
            surveyedLength = 200m,
            visibility = "authenticated",
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var cave = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var content = new ByteArrayContent(LoopWithAClimb());
        content.Headers.ContentType = new("application/octet-stream");
        using var form = new MultipartFormDataContent { { content, "file", "Local.lox" } };
        form.Add(new StringContent(25.5.ToString(CultureInfo.InvariantCulture)), "originLongitude");
        form.Add(new StringContent(45.5.ToString(CultureInfo.InvariantCulture)), "originLatitude");
        form.Add(new StringContent("1000"), "originHeightM");
        var created = await owner.PostAsync($"/api/v1/caves/{cave}/survey-models", form);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var model = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // This model's job and no other: another class's files are not under this host's root.
        var mine = (await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.SurveyGraph))
            .Where(j => JsonSerializer.Deserialize<SurveyGraphPayload>(j.Payload, JsonSerializerOptions.Web)
                ?.SurveyModelId == model)
            .ToList();
        mine.ShouldHaveSingleItem();
        await QueuedJob.RunAsync(factory.Services, mine[0].Id);
        return cave;
    }

    /// <summary>
    /// A square of passage that closes on itself, a climb off one corner, one leg surveyed twice
    /// and one shot at a wall. The walls were measured at three stations, partly at a fourth and
    /// never at the top of the climb.
    /// </summary>
    /// <remarks>
    /// Each of those is something the registry's own statement could count and the cave's page does
    /// not: the second survey of a leg adds no length, the wall shot is no passage, and the partly
    /// measured station has a width and no height.
    /// </remarks>
    private static byte[] LoopWithAClimb()
    {
        const uint loxDuplicateBit = 2;
        const uint loxSplayBit = 16;
        const double notMeasured = -1d;
        var small = new CaveLrud(1, 1, 1, 1);
        var wide = new CaveLrud(3, 2, 1, 1);
        var tall = new CaveLrud(1, 2, 4, 2);
        var partly = new CaveLrud(2, 2, notMeasured, notMeasured);

        static CaveStation At(uint id, double x, double y, double z) =>
            new() { Id = id, Name = $"M{id}", Position = new CaveVector3(x, y, z) };

        return LoxWriter.Write(new CaveModel
        {
            SourceFormat = CaveSourceFormat.Lox,
            Stations =
            [
                At(1, 0, 0, 0), At(2, 60, 20, 5), At(3, 40, 80, 10), At(4, -20, 60, 5), At(5, 70, 110, 75),
                At(6, 3, -4, 0),
            ],
            Shots =
            [
                new CaveShot { FromStationId = 1, ToStationId = 2, FromLrud = small, ToLrud = wide },
                new CaveShot { FromStationId = 2, ToStationId = 3, FromLrud = wide, ToLrud = tall },
                new CaveShot { FromStationId = 3, ToStationId = 4, FromLrud = tall, ToLrud = partly },
                new CaveShot { FromStationId = 4, ToStationId = 1, FromLrud = partly, ToLrud = small },
                new CaveShot { FromStationId = 3, ToStationId = 5 },
                new CaveShot { FromStationId = 3, ToStationId = 5, RawFlags = loxDuplicateBit },
                new CaveShot { FromStationId = 1, ToStationId = 6, RawFlags = loxSplayBit },
            ],
        });
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        owner?.Dispose();
        viewer?.Dispose();
        factory.Dispose();
        if (Directory.Exists(filesRoot))
        {
            Directory.Delete(filesRoot, recursive: true);
        }
    }
}
