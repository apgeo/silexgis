// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Terrain;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The grounds a phone is told it may copy: which are named and which are not, what is said of
/// each, and that the part is announced only while there is one.
/// </summary>
/// <remarks>
/// Two installations over one database, because whether a ground is the one drawn depends on what
/// the installation's configuration names: one names nothing, the other a pyramid of its own.
/// </remarks>
public sealed class SyncTerrainTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly string publishRoot = Path.Combine(
        TestScratch.Root, "silexgis-syncground-" + Guid.NewGuid().ToString("N")[..8]);

    private readonly SilexGisApiFactory factory;
    private readonly SilexGisApiFactory mounted;
    private HttpClient reader = null!;
    private HttpClient mountedReader = null!;

    public SyncTerrainTests(PostgresFixture postgres)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Terrain:PublishRoot"] = publishRoot,
            ["Terrain:BuildRoot"] = Path.Combine(publishRoot, "builds"),
        };
        factory = new SilexGisApiFactory(postgres.ConnectionString, settings, JobWorkers.RemoveFrom);
        mounted = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>(settings) { ["Terrain:Url"] = "/terrain/", ["Terrain:Attribution"] = "Mounted by hand" },
            JobWorkers.RemoveFrom);
    }

    public async ValueTask InitializeAsync()
    {
        // An account with nothing but the right to sign in: that is all these routes ask.
        var email = $"ground-{Guid.NewGuid().ToString("N")[..8]}@t.local";
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, email);
        reader = await AuthHelper.BearerClientAsync(factory, email);
        mountedReader = await AuthHelper.BearerClientAsync(mounted, email);

        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().TerrainBuilds.ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Each_ground_is_named_with_what_a_phone_needs_to_keep_it()
    {
        var region = await SeedAsync(new TerrainBuild
        {
            Extent = Box(22.0, 45.0, 23.0, 46.0),
            RequestedMaxDepth = 15,
            AchievedMaxDepth = 13,
            PyramidVersion = "1.1.0-aaaaaaaaaaaa",
            FinishedAt = DateTimeOffset.UtcNow.AddDays(-2),
        }, ("Invented region model", "Free for any use, with attribution."));
        var extended = await SeedAsync(new TerrainBuild
        {
            Extent = Box(22.9, 45.9, 23.2, 46.1),
            RequestedMaxDepth = 15,
            AchievedMaxDepth = 15,
            PyramidVersion = "1.1.0-bbbbbbbbbbbb",
            HeightDatum = TerrainHeightDatum.Ellipsoidal,
            GeoidHeightM = 41.5,
            BaseBuildId = region,
            IsActive = true,
            FinishedAt = DateTimeOffset.UtcNow.AddDays(-1),
        }, ("Invented region model", "Free for any use, with attribution."), ("Invented valley survey", "CC BY 4.0"));

        var answer = await new ContractFixture()
            .Name(region, "ground").Name(extended, "extended-ground")
            .Literal(region.ToString("N"), "ground-address").Literal(extended.ToString("N"), "extended-ground-address")
            .RecordGetAsync("33-terrain", reader, "/api/v1/sync/terrain");
        var grounds = answer.GetProperty("grounds").EnumerateArray().ToList();

        grounds.Select(g => g.GetProperty("id").GetGuid()).ShouldBe([extended, region]);
        grounds[0].GetProperty("url").GetString().ShouldBe($"/terrain/builds/{extended:N}/");
        grounds[0].GetProperty("version").GetString().ShouldBe("1.1.0-bbbbbbbbbbbb");

        // The extension's own rectangle is only what was added; its tiles are the region's too.
        Bounds(grounds[0]).ShouldBe([22.0, 45.0, 23.2, 46.1]);
        Bounds(grounds[1]).ShouldBe([22.0, 45.0, 23.0, 46.0]);

        // What the tiles reach, not what was asked for.
        grounds[1].GetProperty("maxLevel").GetInt32().ShouldBe(13);
        grounds[0].GetProperty("surveyHeightOffsetM").GetDouble().ShouldBe(41.5);
        grounds[0].GetProperty("licence").GetString().ShouldBe(
            "Invented region model: Free for any use, with attribution.; Invented valley survey: CC BY 4.0");
        grounds.Select(g => g.GetProperty("isDrawn").GetBoolean()).ShouldBe([true, false]);

        (await FeaturesAsync(reader)).ShouldContain("terrainGround");
    }

    [Fact]
    public async Task A_ground_nobody_checked_or_whose_files_are_gone_is_not_named_and_not_announced()
    {
        await SeedAsync(new TerrainBuild { Extent = Box(22, 45, 23, 46), RequestedMaxDepth = 13 });
        await SeedAsync(
            new TerrainBuild { Extent = Box(22, 45, 23, 46), RequestedMaxDepth = 13, PyramidVersion = "1.1.0-cccccccccccc" },
            published: false);

        (await GroundsAsync(reader)).ShouldBeEmpty();
        (await FeaturesAsync(reader)).ShouldNotContain("terrainGround");

        // The same installation with one that is there: the absence above is a decision, not a silence.
        var whole = await SeedAsync(new TerrainBuild { Extent = Box(22, 45, 23, 46), RequestedMaxDepth = 13, PyramidVersion = "1.1.0-dddddddddddd" });
        var named = (await GroundsAsync(reader)).ShouldHaveSingleItem();
        named.GetProperty("id").GetGuid().ShouldBe(whole);
        (await FeaturesAsync(reader)).ShouldContain("terrainGround");

        // What nobody recorded is left out rather than sent as null.
        foreach (var absent in new[] { "maxLevel", "attribution", "licence" })
        {
            named.TryGetProperty(absent, out _).ShouldBeFalse(absent);
        }
    }

    [Fact]
    public async Task A_chosen_ground_is_not_called_the_drawn_one_where_a_configured_pyramid_wins()
    {
        await SeedAsync(new TerrainBuild
        {
            Extent = Box(22, 45, 23, 46), RequestedMaxDepth = 13, PyramidVersion = "1.1.0-eeeeeeeeeeee", IsActive = true,
        });

        (await GroundsAsync(reader)).ShouldHaveSingleItem().GetProperty("isDrawn").GetBoolean().ShouldBeTrue();
        (await GroundsAsync(mountedReader)).ShouldHaveSingleItem().GetProperty("isDrawn").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task The_list_is_asked_of_an_account()
    {
        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync("/api/v1/sync/terrain")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    public ValueTask DisposeAsync()
    {
        reader.Dispose();
        mountedReader.Dispose();
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        mounted.Dispose();
        if (Directory.Exists(publishRoot))
        {
            Directory.Delete(publishRoot, recursive: true);
        }
    }

    private static async Task<List<JsonElement>> GroundsAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/v1/sync/terrain")).GetProperty("grounds").EnumerateArray()];

    private static async Task<List<string?>> FeaturesAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/v1/sync/capabilities"))
            .GetProperty("features").EnumerateArray().Select(f => f.GetString())];

    private static double[] Bounds(JsonElement ground) =>
        [.. ground.GetProperty("bounds").EnumerateArray().Select(e => e.GetDouble())];

    private static Polygon Box(double west, double south, double east, double north) =>
        (Polygon)NtsGeometryServices.Instance.CreateGeometryFactory(4326)
            .ToGeometry(new Envelope(west, east, south, north));

    private Task<Guid> SeedAsync(TerrainBuild build, params (string Credit, string Licence)[] sources) =>
        SeedAsync(build, published: true, sources);

    private async Task<Guid> SeedAsync(TerrainBuild build, bool published, params (string Credit, string Licence)[] sources)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.TerrainBuilds.Add(build);
        await db.SaveChangesAsync();
        foreach (var (credit, licence) in sources)
        {
            db.TerrainBuildSources.Add(new TerrainBuildSource
            {
                TerrainBuildId = build.Id,
                Kind = TerrainBuildSourceKind.Uploaded,
                Reference = "invented",
                Attribution = credit,
                Licence = licence,
            });
            await db.SaveChangesAsync();
        }

        if (published)
        {
            var directory = Path.Combine(publishRoot, TerrainPyramid.PublishedName(build.Id));
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, TerrainPyramid.ManifestFileName), "{}");
        }

        return build.Id;
    }
}
