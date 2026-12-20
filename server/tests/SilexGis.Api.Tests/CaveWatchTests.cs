// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// Watching a cave: a person's own wish to be told when the cave's map is updated. The routes
/// answer only the caller's own watch, ask nothing but that the caller reads the cave, and refuse a
/// cave the caller cannot read exactly as they refuse one that does not exist — so a watch can
/// never be used to learn that a hidden cave is there. The rows go with the account and with the
/// cave, and they are in the account's data export.
/// </summary>
public sealed class CaveWatchTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];

    private HttpClient owner = null!;
    private HttpClient viewer = null!;
    private Guid ownerId;
    private Guid viewerId;
    private long caveTypeId;

    public CaveWatchTests(PostgresFixture postgres)
    {
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-watch-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Files:Root"] = filesRoot,
                ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            },
            // The export job is run by hand here; a polling worker would be a second runner of it.
            JobWorkers.RemoveFrom);
    }

    public async ValueTask InitializeAsync()
    {
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, OwnerEmail);
        viewerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, ViewerEmail);
        owner = await AuthHelper.BearerClientAsync(factory, OwnerEmail);
        viewer = await AuthHelper.BearerClientAsync(factory, ViewerEmail);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
    }

    private string OwnerEmail => $"watch-own-{suffix}@t.local";

    private string ViewerEmail => $"watch-read-{suffix}@t.local";

    [Fact]
    public async Task A_reader_watches_a_cave_and_stops_and_each_route_can_be_repeated()
    {
        var cave = await CreateCaveAsync();

        (await WatchingAsync(viewer, cave)).ShouldBeFalse();

        (await viewer.PutAsync(WatchUrl(cave), null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await WatchingAsync(viewer, cave)).ShouldBeTrue();

        // Asking twice is asking once: still one row, still watching.
        (await viewer.PutAsync(WatchUrl(cave), null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await RowsAsync(viewerId, cave)).ShouldBe(1);

        (await viewer.DeleteAsync(WatchUrl(cave))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await WatchingAsync(viewer, cave)).ShouldBeFalse();
        (await RowsAsync(viewerId, cave)).ShouldBe(0);

        // Stopping a watch that is not there is the same answer, not an error.
        (await viewer.DeleteAsync(WatchUrl(cave))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Nobody_signed_in_is_refused_every_route()
    {
        var cave = await CreateCaveAsync();
        var anonymous = factory.CreateClient();

        (await anonymous.GetAsync(WatchUrl(cave))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PutAsync(WatchUrl(cave), null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.DeleteAsync(WatchUrl(cave))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await CountAllAsync(cave)).ShouldBe(0);
    }

    [Fact]
    public async Task A_device_key_is_refused_every_route()
    {
        // A key opens only the few routes a field device needs; a watch is not one of them, and
        // the refusal is the key's: the same account signed in on the web is answered.
        var cave = await CreateCaveAsync();
        var key = await AuthHelper.CreateAccessKeyAsync(viewer, "Field phone");
        var device = AuthHelper.AccessKeyClient(factory, key);

        (await WatchingAsync(viewer, cave)).ShouldBeFalse();
        foreach (var answer in new[]
                 {
                     await device.GetAsync(WatchUrl(cave)),
                     await device.PutAsync(WatchUrl(cave), null),
                     await device.DeleteAsync(WatchUrl(cave)),
                 })
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await CodeAsync(answer)).ShouldBe("auth.access_key_not_accepted");
        }

        (await RowsAsync(viewerId, cave)).ShouldBe(0);
    }

    [Fact]
    public async Task A_cave_the_caller_cannot_read_answers_every_route_as_a_cave_that_does_not_exist()
    {
        var hidden = await CreateCaveAsync(visibility: "private");

        // The positive half: its owner reads it and may watch it.
        (await owner.PutAsync(WatchUrl(hidden), null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await WatchingAsync(owner, hidden)).ShouldBeTrue();

        (await viewer.GetAsync($"/api/v1/caves/{hidden}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        foreach (var cave in new[] { hidden, Guid.NewGuid() })
        {
            foreach (var answer in new[]
                     {
                         await viewer.GetAsync(WatchUrl(cave)),
                         await viewer.PutAsync(WatchUrl(cave), null),
                         await viewer.DeleteAsync(WatchUrl(cave)),
                     })
            {
                answer.StatusCode.ShouldBe(HttpStatusCode.NotFound);
                (await CodeAsync(answer)).ShouldBe("cave.not_found");
            }
        }

        (await RowsAsync(viewerId, hidden)).ShouldBe(0);

        // The refused delete took nothing of anybody else's.
        (await WatchingAsync(owner, hidden)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_cave_in_the_bin_is_not_there_to_watch()
    {
        var cave = await CreateCaveAsync();
        (await owner.DeleteAsync($"/api/v1/caves/{cave}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var answer = await owner.PutAsync(WatchUrl(cave), null);
        answer.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(answer)).ShouldBe("cave.not_found");
    }

    [Fact]
    public async Task A_cave_read_without_its_position_may_be_watched_and_the_answer_says_nothing_more()
    {
        // A watch asks only that the cave is read: whether its surveys are shown is decided again
        // when a notice is sent. The answer carries the caller's own wish and nothing of the cave.
        var cave = await CreateCaveAsync(locationProtected: true);

        (await viewer.GetAsync($"/api/v1/caves/{cave}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await viewer.PutAsync(WatchUrl(cave), null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var answer = await viewer.GetFromJsonAsync<JsonElement>(WatchUrl(cave));
        answer.EnumerateObject().Select(p => p.Name).ShouldBe(["watching"]);
        answer.GetProperty("watching").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task No_route_answers_another_persons_watch_or_counts_the_watchers()
    {
        var cave = await CreateCaveAsync();
        (await owner.PutAsync(WatchUrl(cave), null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Each person is answered for themselves only.
        (await WatchingAsync(viewer, cave)).ShouldBeFalse();

        // Stopping is stopping one's own: the other person's watch stays.
        (await viewer.DeleteAsync(WatchUrl(cave))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await WatchingAsync(owner, cave)).ShouldBeTrue();
        (await RowsAsync(ownerId, cave)).ShouldBe(1);

        // And there is no other route to a watch: the three, on the caller's own address, are all.
        var routes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.Contains("watch", StringComparison.OrdinalIgnoreCase) == true
                && e.RoutePattern.RawText.Contains("cave", StringComparison.OrdinalIgnoreCase))
            .SelectMany(
                e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["*"],
                (e, method) => $"{method} {e.RoutePattern.RawText}")
            .Order(StringComparer.Ordinal)
            .ToList();
        routes.ShouldBe(
        [
            "DELETE /api/v1/caves/{caveId:guid}/watch",
            "GET /api/v1/caves/{caveId:guid}/watch",
            "PUT /api/v1/caves/{caveId:guid}/watch",
        ]);
    }

    [Fact]
    public async Task A_watch_goes_with_the_account()
    {
        var cave = await CreateCaveAsync();
        var goneEmail = $"watch-gone-{suffix}@t.local";
        var goneId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, goneEmail);
        var gone = await AuthHelper.BearerClientAsync(factory, goneEmail);
        (await gone.PutAsync(WatchUrl(cave), null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await RowsAsync(goneId, cave)).ShouldBe(1);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.Users.Where(u => u.Id == goneId).ExecuteDeleteAsync()).ShouldBe(1);
        }

        (await RowsAsync(goneId, cave)).ShouldBe(0);
    }

    [Fact]
    public async Task A_watch_goes_with_the_cave_when_it_is_purged_and_stays_while_it_is_in_the_bin()
    {
        var cave = await CreateCaveAsync();
        (await viewer.PutAsync(WatchUrl(cave), null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await owner.DeleteAsync($"/api/v1/caves/{cave}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await RowsAsync(viewerId, cave)).ShouldBe(1, "a cave in the bin may come back, and its watchers with it");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var writer = scope.ServiceProvider.GetRequiredService<FeatureWriteService>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await writer.PurgeAsync(cave);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        (await CountAllAsync(cave)).ShouldBe(0);
    }

    [Fact]
    public async Task The_accounts_data_export_lists_its_watches_and_nobody_elses()
    {
        var watched = await CreateCaveAsync();
        var theirs = await CreateCaveAsync();
        (await viewer.PutAsync(WatchUrl(watched), null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await owner.PutAsync(WatchUrl(theirs), null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var requested = await viewer.PostAsync("/api/v1/me/data-export/", null);
        requested.StatusCode.ShouldBe(HttpStatusCode.Accepted, await requested.Content.ReadAsStringAsync());
        var exportId = JsonDocument.Parse(await requested.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        long jobId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            jobId = await db.ProcessingJobs
                .Where(j => j.Kind == ProcessingJobKinds.AccountDataExport && j.RequestedBy == viewerId)
                .OrderByDescending(j => j.Id)
                .Select(j => j.Id)
                .FirstAsync();
        }

        await QueuedJob.RunAsync(factory.Services, jobId);

        var download = await viewer.GetAsync($"/api/v1/me/data-export/{exportId}/download");
        download.StatusCode.ShouldBe(HttpStatusCode.OK, await download.Content.ReadAsStringAsync());
        using var archive = new System.IO.Compression.ZipArchive(await download.Content.ReadAsStreamAsync());
        using var reader = new StreamReader(archive.GetEntry("preferences.json")!.Open());
        var preferences = JsonDocument.Parse(await reader.ReadToEndAsync()).RootElement;

        var watches = preferences.GetProperty("caveWatches").EnumerateArray().ToList();
        watches.Select(w => w.GetProperty("caveId").GetGuid()).ShouldBe([watched]);
        watches[0].TryGetProperty("watchingSince", out _).ShouldBeTrue();
    }

    private static string WatchUrl(Guid cave) => $"/api/v1/caves/{cave}/watch";

    private static async Task<bool> WatchingAsync(HttpClient client, Guid cave)
    {
        var response = await client.GetAsync(WatchUrl(cave));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("watching").GetBoolean();
    }

    private async Task<int> RowsAsync(Guid user, Guid cave)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.CaveWatches.CountAsync(w => w.UserId == user && w.CaveFeatureId == cave);
    }

    private async Task<int> CountAllAsync(Guid cave)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.CaveWatches.CountAsync(w => w.CaveFeatureId == cave);
    }

    private async Task<Guid> CreateCaveAsync(bool locationProtected = false, string visibility = "authenticated")
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Watch Cave {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility,
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        if (Directory.Exists(filesRoot))
        {
            Directory.Delete(filesRoot, recursive: true);
        }
    }
}
