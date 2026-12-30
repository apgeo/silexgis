// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ImageMagick;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// A photograph of a trip stays with whoever may read the trip, and where it was taken is where
/// the trip's cave is: so the position goes with the cave, and somebody the cave is refused to
/// sees the picture without it — on the picture's page, in the gallery and on the map, as a file,
/// in a photograph review and through an object moved onto it.
/// </summary>
/// <remarks>
/// The cave is under no location protection, so the location rule keeps nothing here; and a
/// photograph of a trip into another cave keeps its position for everybody, so what is missing is
/// missing because of the one cave.
/// </remarks>
public sealed class PhotoPositionReadTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;
    private readonly string connectionString;
    private readonly string tag = Guid.NewGuid().ToString("N")[..8];

    // The tests of this class share a database, and each looks at a small box round its own
    // photographs and expects nobody else's there. So each gets a stretch of ground of its own: two
    // places drawn at random came close enough, once in a while, for one test to see another's.
    private static int places;
    private readonly double lon = 25 + (0.2 * Interlocked.Increment(ref places));
    private readonly double lat = 45 + Random.Shared.NextDouble();

    private HttpClient owner = null!;
    private HttpClient denied = null!;
    private HttpClient bystander = null!;
    private HttpClient administrator = null!;
    private Guid deniedId;
    private Guid ownerId;
    private Guid administratorId;
    private Guid cave;
    private Guid neighbour;
    private Guid trip;
    private Guid otherTrip;

    public PhotoPositionReadTests(PostgresFixture postgres)
    {
        connectionString = postgres.ConnectionString;
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-ppr-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(postgres.ConnectionString, new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
        });
    }

    public async ValueTask InitializeAsync()
    {
        (ownerId, owner) = await UserAsync(GlobalRoles.Editor, "own");
        (deniedId, denied) = await UserAsync(GlobalRoles.Editor, "den");
        (_, bystander) = await UserAsync(GlobalRoles.Editor, "bys");
        (administratorId, administrator) = await UserAsync(GlobalRoles.Admin, "adm");
        cave = await CaveAsync(owner, "Invented cave");
        neighbour = await CaveAsync(owner, "Invented neighbour");
        trip = await TripAsync("Invented trip", cave);
        otherTrip = await TripAsync("Invented other trip", neighbour);
    }

    [Fact]
    public async Task Whoever_the_cave_is_refused_to_sees_a_trip_s_photograph_without_where_it_was_taken()
    {
        var there = await PhotoAsync("there.jpg", trip);
        var elsewhere = await PhotoAsync("elsewhere.jpg", otherTrip);
        await ExpectPlacedAsync(denied, "nothing refused yet", there, elsewhere);

        await RefuseAsync(cave, deniedId, administratorId);

        foreach (var (who, client) in new[] { ("owner", owner), ("bystander", bystander), ("administrator", administrator) })
        {
            await ExpectPlacedAsync(client, who, there, elsewhere);
        }

        await ExpectPlacedAsync(denied, "of another cave", elsewhere);

        // The picture is still theirs; the place is not, wherever it could be read off.
        var page = await JsonAsync(await denied.GetAsync($"/api/v1/photos/{there.Document}"));
        page.GetProperty("position").ValueKind.ShouldBe(JsonValueKind.Null);
        var file = await JsonAsync(await denied.GetAsync($"/api/v1/files/{there.File}"));
        file.GetProperty("position").ValueKind.ShouldBe(JsonValueKind.Null);
        (await OnTheMapAsync(denied)).ShouldBe([elsewhere.File]);
        (await InTheExtentAsync(denied)).ShouldBe([elsewhere.Document]);
        (await JsonAsync(await denied.GetAsync("/api/v1/photos/?pageSize=100"))).GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("documentId").GetGuid() == there.Document)
            .GetProperty("position").ValueKind.ShouldBe(JsonValueKind.Null);
        var reviewed = (await ReviewAsync(denied, there.File)).GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        reviewed.GetProperty("geom").ValueKind.ShouldBe(JsonValueKind.Null);
        reviewed.GetProperty("nearby").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task An_object_of_one_s_own_cannot_be_moved_onto_a_position_kept_from_one()
    {
        var there = await PhotoAsync("moved-onto.jpg", trip);
        await RefuseAsync(cave, deniedId);
        foreach (var (client, allowed) in new[] { (denied, false), (bystander, true) })
        {
            var own = await CaveAsync(client, "Invented cave of one's own");
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
                var typeId = await db.EntranceTypes.Where(t => t.Code == "natural").Select(t => t.Id).SingleAsync();
                own = await CreatedAsync(await client.PostAsJsonAsync($"/api/v1/caves/{own}/entrances", new
                {
                    name = $"Invented entrance {tag}",
                    entranceTypeId = typeId,
                    isMain = true,
                    geom = new { type = "Point", coordinates = new[] { 24.5, 44.5 } },
                    positionQuality = "gps",
                }));
            }

            await CreatedAsync(await client.PostAsJsonAsync("/api/v1/attachments/", new
            {
                fileId = there.File, entityType = "feature", entityId = own, role = "photoEntrance", sortOrder = 0,
            }));
            var moved = await client.PostAsJsonAsync($"/api/v1/features/{own}/position-from-photo", new { fileId = there.File });
            var body = await moved.Content.ReadAsStringAsync();
            moved.StatusCode.ShouldBe(allowed ? HttpStatusCode.OK : HttpStatusCode.BadRequest, body);
            if (!allowed)
            {
                JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().ShouldBe("feature.photo_not_placed");
            }
        }
    }

    /// <summary>
    /// A visitor is shown renderings and never a position, by the public gallery and by a shared
    /// album alike, whatever is refused to whom.
    /// </summary>
    [Fact]
    public async Task A_visitor_is_never_told_where_a_published_photograph_was_taken()
    {
        var there = await PhotoAsync("published.jpg", trip);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var details = await db.PhotoDetails.SingleOrDefaultAsync(d => d.DocumentId == there.Document);
            if (details is null)
            {
                db.PhotoDetails.Add(details = new PhotoDetails { DocumentId = there.Document });
            }

            details.InPublicGallery = true;
            await db.SaveChangesAsync();
        }

        using var visitor = factory.CreateClient();
        var shown = (await JsonAsync(await visitor.GetAsync("/api/v1/public/photos"))).GetProperty("items").EnumerateArray()
            .Single(p => p.GetProperty("documentId").GetGuid() == there.Document);
        shown.EnumerateObject().Select(p => p.Name).ShouldNotContain("position");
        shown.GetRawText().ShouldNotContain(lat.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        (await visitor.GetAsync($"/api/v1/photos/{there.Document}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await visitor.GetAsync($"/api/v1/map/photos?bbox={Box}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    /// <summary>
    /// The rule costs a page of photographs the same number of statements however many there are,
    /// and a full administrator none more than the position rule alone.
    /// </summary>
    [Fact]
    public async Task Asking_about_many_photographs_costs_what_asking_about_one_does()
    {
        var many = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            many.Add((await PhotoAsync($"many-{i}.jpg", i % 2 == 0 ? trip : otherTrip)).File);
        }

        await RefuseAsync(cave, deniedId);
        var counter = new CommandCounter();
        using var counted = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
        }, services =>
        {
            JobWorkers.RemoveFrom(services);
            services.ConfigureDbContext<SilexGisDbContext>(options => options.AddInterceptors(counter));
        });

        async Task<(int Commands, int Placed)> AskAsync(Guid userId, params Guid[] files)
        {
            await using var scope = counted.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var disclosure = scope.ServiceProvider.GetRequiredService<PhotoPositionDisclosure>();
            var ctx = await AccessContextResolver.ResolveAsync(db, userId);
            counter.Reset();
            var placed = await disclosure.DisclosableIdsAsync(ctx, files);
            return (counter.Count, placed.Count);
        }

        var one = await AskAsync(deniedId, many[1]);
        var all = await AskAsync(deniedId, [.. many]);
        var ownerAll = await AskAsync(ownerId, [.. many]);
        var administratorAll = await AskAsync(administratorId, [.. many]);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"statements: one {one.Commands}, six {all.Commands}, owner {ownerAll.Commands}, administrator {administratorAll.Commands}");

        one.Placed.ShouldBe(1);
        all.Placed.ShouldBe(3);
        ownerAll.Placed.ShouldBe(6);
        administratorAll.Placed.ShouldBe(6);
        one.Commands.ShouldBeGreaterThan(0);
        all.Commands.ShouldBe(one.Commands);
        administratorAll.Commands.ShouldBe(all.Commands - 2, "the two reads that say what the caller may not read");
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        foreach (var client in new[] { owner, denied, bystander, administrator })
        {
            client?.Dispose();
        }

        factory.Dispose();
        try
        {
            Directory.Delete(filesRoot, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    // ---- helpers

    private sealed record Photo(Guid File, Guid Document);

    private string Box => string.Create(
        System.Globalization.CultureInfo.InvariantCulture, $"{lon - 0.05},{lat - 0.05},{lon + 0.05},{lat + 0.05}");

    /// <summary>Each photograph is where it was taken on every surface that says so.</summary>
    private async Task ExpectPlacedAsync(HttpClient client, string why, params Photo[] photos)
    {
        var onTheMap = await OnTheMapAsync(client);
        var inTheExtent = await InTheExtentAsync(client);
        foreach (var photo in photos)
        {
            var page = await JsonAsync(await client.GetAsync($"/api/v1/photos/{photo.Document}"));
            page.GetProperty("position").ValueKind.ShouldBe(JsonValueKind.Object, why);
            var file = await JsonAsync(await client.GetAsync($"/api/v1/files/{photo.File}"));
            file.GetProperty("position").ValueKind.ShouldBe(JsonValueKind.Object, why);
            onTheMap.ShouldContain(photo.File, why);
            inTheExtent.ShouldContain(photo.Document, why);
            (await ReviewAsync(client, photo.File)).GetProperty("items").EnumerateArray().ShouldHaveSingleItem(why)
                .GetProperty("geom").ValueKind.ShouldBe(JsonValueKind.Object, why);
        }
    }

    private async Task<Guid[]> OnTheMapAsync(HttpClient client) =>
        [.. (await JsonAsync(await client.GetAsync($"/api/v1/map/photos?bbox={Box}"))).GetProperty("features").EnumerateArray()
            .Select(f => f.GetProperty("properties").GetProperty("id").GetGuid())];

    private async Task<Guid[]> InTheExtentAsync(HttpClient client) =>
        [.. (await JsonAsync(await client.GetAsync($"/api/v1/photos/?bbox={Box}&pageSize=100"))).GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("documentId").GetGuid())];

    private static async Task<JsonElement> ReviewAsync(HttpClient client, Guid file) =>
        await JsonAsync(await client.PostAsJsonAsync("/api/v1/photo-import/preview", new
        {
            options = new
            {
                defaultKind = "caveEntrance",
                defaultCaveTypeCode = "cave",
                defaultEntranceTypeCode = "natural",
                clusterRadiusMeters = 25,
                proximityRadiusMeters = 80,
                visibility = "authenticated",
                elevation = "keep",
            },
            fileIds = new[] { file },
            pageSize = 100,
        }));

    private async Task<Photo> PhotoAsync(string name, Guid onTrip)
    {
        using var image = new MagickImage(MagickColors.SteelBlue, 48, 48);
        image.Comment = $"{name} {Guid.NewGuid()}";
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.GPSLatitudeRef, "N");
        exif.SetValue(ExifTag.GPSLatitude, Dms(lat));
        exif.SetValue(ExifTag.GPSLongitudeRef, "E");
        exif.SetValue(ExifTag.GPSLongitude, Dms(lon));
        image.SetProfile(exif);
        var bytes = new ByteArrayContent(image.ToByteArray(MagickFormat.Jpeg));
        bytes.Headers.ContentType = new("image/jpeg");
        using var form = new MultipartFormDataContent { { bytes, "file", name } };
        var file = await CreatedAsync(await owner.PostAsync("/api/v1/files/?allowDuplicate=true", form));
        await CreatedAsync(await owner.PostAsJsonAsync("/api/v1/attachments/", new
        {
            fileId = file, entityType = "tripLog", entityId = onTrip, role = "photoInterior", sortOrder = 0,
        }));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await db.StoredFiles.AsNoTracking().SingleAsync(f => f.Id == file)).Geom.ShouldNotBeNull();
        var document = await (from f in db.StoredFiles
                              join v in db.DocumentVersions on f.DocumentVersionId equals v.Id
                              where f.Id == file
                              select v.DocumentId).SingleAsync();
        return new Photo(file, document);
    }

    private static Rational[] Dms(double degrees)
    {
        var whole = Math.Floor(degrees);
        var minutes = Math.Floor((degrees - whole) * 60);
        var seconds = (degrees - whole - (minutes / 60)) * 3600;
        return [new Rational((uint)whole, 1), new Rational((uint)minutes, 1), new Rational((uint)Math.Round(seconds * 1000), 1000)];
    }

    private async Task RefuseAsync(Guid feature, params Guid[] users)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.AccessEntries.AddRange(users.Select(user => new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User, SubjectId = user, Effect = AccessEffect.Deny,
            Domain = AccessDomain.Features, Actions = AccessAction.Read,
            ScopeKind = AccessScopeKind.Object, ScopeFeatureId = feature,
        }));
        await db.SaveChangesAsync();
    }

    private async Task<(Guid Id, HttpClient Client)> UserAsync(string role, string who)
    {
        var email = $"ppr-{who}-{tag}@t.local";
        return (await AuthHelper.CreateUserAsync(factory, role, email), await AuthHelper.BearerClientAsync(factory, email));
    }

    private async Task<Guid> CaveAsync(HttpClient client, string name)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
        return await CreatedAsync(await client.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"{name} {tag}", caveTypeId, visibility = "authenticated", locationProtected = false,
            explorationStatus = "Unknown", isShowCave = false,
        }));
    }

    private async Task<Guid> TripAsync(string title, Guid into) =>
        await CreatedAsync(await owner.PostAsJsonAsync("/api/v1/trip-logs/", new
        {
            title = $"{title} {tag}",
            tripDate = "2026-07-02",
            caveIds = new[] { into },
            participants = new[] { new { newCaverName = $"Invented caver {tag}" } },
            visibility = "authenticated",
        }));

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement;
    }

    private static async Task<Guid> CreatedAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
    }
}
