// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Features.Filters;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Filters;
using SilexGis.Domain.Messaging;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Filters;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// A vector layer tied to a cave whose location is protected is withheld, on every path that reads a
/// layer, from whoever may not place the cave — and only from them: the cave's owner reads it whole,
/// and a layer tied to a cave that is not protected is read by everyone its audience admits.
/// </summary>
/// <remarks>
/// Every layer here is open to every signed-in account, so what keeps one from the reader is the tie
/// alone. Each test takes one path, and contrasts the tied layer with one that is not tied: a path
/// that read layers past the rule would show the reader both.
/// </remarks>
public sealed class GeofileCaveLinkTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string WorldBbox = "-180,-90,180,90";

    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;

    private HttpClient owner = null!;
    private HttpClient reader = null!;
    private Guid readerId;
    private string tag = null!;

    /// <summary>Tied to a cave whose location is protected, which the reader may not place.</summary>
    private Guid tied;

    /// <summary>Tied to nothing.</summary>
    private Guid untied;

    /// <summary>Tied to a cave whose location is not protected.</summary>
    private Guid openTied;

    private Guid protectedCave;

    /// <summary>The cave <see cref="openTied"/> is tied to; its location is not protected.</summary>
    private Guid openCave;

    public GeofileCaveLinkTests(PostgresFixture postgres)
    {
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-files-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(postgres.ConnectionString, new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
        });
    }

    public async ValueTask InitializeAsync()
    {
        tag = Guid.NewGuid().ToString("N")[..8];
        var ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"gcl-owner-{tag}@t.local");
        readerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"gcl-read-{tag}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"gcl-owner-{tag}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"gcl-read-{tag}@t.local");

        protectedCave = await CreateCaveAsync("authenticated", locationProtected: true);
        openCave = await CreateCaveAsync("authenticated", locationProtected: false);

        tied = await UploadAsync($"Tied {tag}");
        untied = await UploadAsync($"Untied {tag}");
        openTied = await UploadAsync($"Open {tag}");

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.Geofiles.Where(g => g.Id == tied || g.Id == untied || g.Id == openTied)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.Visibility, Visibility.Authenticated));
        await db.Geofiles.Where(g => g.Id == tied).ExecuteUpdateAsync(s => s.SetProperty(g => g.CaveFeatureId, protectedCave));
        await db.Geofiles.Where(g => g.Id == openTied).ExecuteUpdateAsync(s => s.SetProperty(g => g.CaveFeatureId, openCave));

        // The state under test, constructed rather than assumed: the owner may place the protected
        // cave, the reader may not, and both may place the open one.
        var protection = scope.ServiceProvider.GetRequiredService<FeatureProtection>();
        var ownerPlaces = await protection.ExactViewIdsAsync(await AccessContextResolver.ResolveAsync(db, ownerId), [protectedCave, openCave]);
        var readerPlaces = await protection.ExactViewIdsAsync(await AccessContextResolver.ResolveAsync(db, readerId), [protectedCave, openCave]);
        ownerPlaces.ShouldBe([protectedCave, openCave], ignoreOrder: true);
        readerPlaces.ShouldBe([openCave]);
    }

    [Fact]
    public async Task The_list_leaves_the_layer_out()
    {
        (await ListedAsync(reader)).ShouldBe([untied, openTied], ignoreOrder: true);
        (await ListedAsync(owner)).ShouldBe([tied, untied, openTied], ignoreOrder: true);
    }

    /// <summary>
    /// A deny written on the open cave for one reader keeps its layer from that reader, though the
    /// cave's position is not protected and the layer's own audience admits them: what is drawn of
    /// a cave goes with the cave. Everybody else still reads it.
    /// </summary>
    [Fact]
    public async Task A_layer_of_a_cave_the_reader_is_denied_is_not_there_for_them()
    {
        var deniedEmail = $"gcl-deny-{Guid.NewGuid():N}"[..20] + "@t.local";
        var deniedId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, deniedEmail);
        var denied = await AuthHelper.BearerClientAsync(factory, deniedEmail);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = deniedId,
                Effect = AccessEffect.Deny,
                Domain = AccessDomain.Features,
                Actions = AccessAction.Read,
                ScopeKind = AccessScopeKind.Object,
                ScopeFeatureId = openCave,
            });
            await db.SaveChangesAsync();
        }

        (await ListedAsync(denied)).ShouldBe([untied]);
        (await denied.GetAsync($"/api/v1/geofiles/{openTied}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await denied.GetAsync($"/api/v1/geofiles/{untied}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await ListedAsync(reader)).ShouldBe([untied, openTied], ignoreOrder: true);
        (await reader.GetAsync($"/api/v1/geofiles/{openTied}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_filter_world_leaves_the_layer_out()
    {
        (await FoundAsync(reader)).ShouldBe([untied, openTied], ignoreOrder: true);
        (await FoundAsync(owner)).ShouldBe([tied, untied, openTied], ignoreOrder: true);
    }

    [Fact]
    public async Task The_photo_import_tracks_leave_the_layer_out()
    {
        var theirs = await TracksAsync(reader);
        theirs.ShouldContain(untied);
        theirs.ShouldNotContain(tied);
        (await TracksAsync(owner)).ShouldContain(tied);
    }

    [Fact]
    public async Task The_layer_its_status_and_its_columns_are_not_found()
    {
        // A track has no columns to choose from, so its columns are refused as such (400) to whoever
        // reads it — which is still not "not found".
        foreach (var (path, readable) in new[] { ("", HttpStatusCode.OK), ("/status", HttpStatusCode.OK), ("/columns", HttpStatusCode.BadRequest) })
        {
            (await reader.GetAsync($"/api/v1/geofiles/{tied}{path}")).StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
            (await reader.GetAsync($"/api/v1/geofiles/{untied}{path}")).StatusCode.ShouldBe(readable, path);
            (await owner.GetAsync($"/api/v1/geofiles/{tied}{path}")).StatusCode.ShouldBe(readable, path);
        }
    }

    /// <summary>
    /// A reader without Write is refused a change to a layer they read (403) — and told nothing of a
    /// layer they may not read (404), which is what the tied layer is to them.
    /// </summary>
    [Fact]
    public async Task A_change_to_the_layer_is_answered_as_to_a_layer_that_is_not_there()
    {
        (await reader.PutAsJsonAsync($"/api/v1/geofiles/{tied}", Update("renamed"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.PutAsJsonAsync($"/api/v1/geofiles/{untied}", Update("renamed"))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await reader.PostAsJsonAsync($"/api/v1/geofiles/{tied}/reimport", new { sourceOptions = (object?)null }))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.PostAsJsonAsync($"/api/v1/geofiles/{untied}/reimport", new { sourceOptions = (object?)null }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await reader.DeleteAsync($"/api/v1/geofiles/{tied}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.DeleteAsync($"/api/v1/geofiles/{untied}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var renamed = await owner.PutAsJsonAsync($"/api/v1/geofiles/{tied}", Update($"Tied renamed {tag}"));
        renamed.StatusCode.ShouldBe(HttpStatusCode.OK, await renamed.Content.ReadAsStringAsync());
        (await owner.DeleteAsync($"/api/v1/geofiles/{tied}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task The_map_does_not_draw_the_layer()
    {
        (await reader.GetAsync($"/api/v1/map/geofiles/{tied}/features?bbox={WorldBbox}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await FeatureCountAsync(reader, untied)).ShouldBe(2);
        (await FeatureCountAsync(owner, tied)).ShouldBe(2);
    }

    [Fact]
    public async Task Neither_export_gives_the_layer()
    {
        (await reader.GetAsync($"/api/v1/geofiles/{tied}/export?format=geojson")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync($"/api/v1/geofiles/{untied}/export?format=geojson")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.GetAsync($"/api/v1/geofiles/{tied}/export?format=geojson")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await ExportedLayersAsync(reader)).ShouldBe([$"Open {tag}", $"Untied {tag}"], ignoreOrder: true);
        (await ExportedLayersAsync(owner)).ShouldBe([$"Open {tag}", $"Tied {tag}", $"Untied {tag}"], ignoreOrder: true);
    }

    [Fact]
    public async Task The_staged_import_of_the_layer_is_not_found()
    {
        (await reader.GetAsync($"/api/v1/geofiles/{tied}/import/session")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync($"/api/v1/geofiles/{untied}/import/session")).StatusCode.ShouldNotBe(HttpStatusCode.NotFound);
        (await owner.GetAsync($"/api/v1/geofiles/{tied}/import/session")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Nor can the reader preview or commit an import from it: the options are the review's own
        // defaults, so the requests are well formed and only the layer decides the answer.
        var session = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/geofiles/{untied}/import/session");
        var options = session.GetProperty("options");
        var preview = new { options, page = 1, pageSize = 10 };
        var commit = new { options, selection = new[] { 1L }, decisions = new Dictionary<string, object>(), withoutReview = false };
        (await reader.PostAsJsonAsync($"/api/v1/geofiles/{tied}/import/preview", preview)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.PostAsJsonAsync($"/api/v1/geofiles/{untied}/import/preview", preview)).StatusCode.ShouldNotBe(HttpStatusCode.NotFound);
        (await reader.PostAsJsonAsync($"/api/v1/geofiles/{tied}/import/commit", commit)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.PostAsJsonAsync($"/api/v1/geofiles/{untied}/import/commit", commit)).StatusCode.ShouldNotBe(HttpStatusCode.NotFound);
        (await owner.PostAsJsonAsync($"/api/v1/geofiles/{tied}/import/preview", preview)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// The tie is the pipeline's alone: the layer's own update takes no cave, so whatever a request
    /// says about one, the tie stays as it was — set where it was set, absent where it was not.
    /// </summary>
    [Fact]
    public async Task No_route_sets_or_clears_the_tie()
    {
        var clearing = await owner.PutAsJsonAsync($"/api/v1/geofiles/{tied}", new
        {
            name = $"Tied {tag}",
            description = (string?)null,
            style = (object?)null,
            cavingGroupId = (Guid?)null,
            visibility = "authenticated",
            caveFeatureId = (Guid?)null,
        });
        clearing.StatusCode.ShouldBe(HttpStatusCode.OK, await clearing.Content.ReadAsStringAsync());
        var setting = await owner.PutAsJsonAsync($"/api/v1/geofiles/{untied}", new
        {
            name = $"Untied {tag}",
            description = (string?)null,
            style = (object?)null,
            cavingGroupId = (Guid?)null,
            visibility = "authenticated",
            caveFeatureId = protectedCave,
        });
        setting.StatusCode.ShouldBe(HttpStatusCode.OK, await setting.Content.ReadAsStringAsync());

        await using var scope = factory.Services.CreateAsyncScope();
        var ties = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Geofiles.AsNoTracking()
            .Where(g => g.Id == tied || g.Id == untied)
            .ToDictionaryAsync(g => g.Id, g => g.CaveFeatureId);
        ties[tied].ShouldBe(protectedCave);
        ties[untied].ShouldBeNull();
        (await reader.GetAsync($"/api/v1/geofiles/{tied}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_rules_of_the_layer_are_not_found()
    {
        (await reader.GetAsync($"/api/v1/objects/geofile/{tied}/access")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync($"/api/v1/objects/geofile/{untied}/access")).StatusCode.ShouldNotBe(HttpStatusCode.NotFound);
        (await owner.GetAsync($"/api/v1/objects/geofile/{tied}/access")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_notice_about_the_layer_withholds_it()
    {
        var aboutTied = await NoticeAsync(tied);
        var aboutUntied = await NoticeAsync(untied);

        var shut = await reader.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/{aboutTied}");
        shut.GetProperty("targetWithheld").GetBoolean().ShouldBeTrue();
        shut.GetProperty("url").ValueKind.ShouldBe(JsonValueKind.Null);
        var open = await reader.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/{aboutUntied}");
        open.GetProperty("targetWithheld").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_link_naming_the_layer_shows_the_reader_nothing_of_it()
    {
        var created = await owner.PostAsJsonAsync("/api/v1/reslinks", new
        {
            relationTypeId = (long?)null,
            description = (string?)null,
            members = new[] { Member(untied, 0), Member(tied, 1) },
        });
        var payload = await created.Content.ReadAsStringAsync();
        created.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        var linkId = JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();

        var members = (await reader.GetFromJsonAsync<JsonElement>($"/api/v1/reslinks/{linkId}"))
            .GetProperty("members").EnumerateArray().ToList();
        members.Single(m => m.GetProperty("targetId").GetGuid() == tied).GetProperty("display").ValueKind.ShouldBe(JsonValueKind.Null);
        members.Single(m => m.GetProperty("targetId").GetGuid() == untied).GetProperty("display").ValueKind.ShouldBe(JsonValueKind.Object);

        var whole = (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/reslinks/{linkId}"))
            .GetProperty("members").EnumerateArray().ToList();
        whole.ShouldAllBe(m => m.GetProperty("display").ValueKind == JsonValueKind.Object);
    }

    /// <summary>A file attached to the layer and to nothing else reaches no one the layer is withheld from.</summary>
    [Fact]
    public async Task What_is_attached_to_the_layer_is_not_reached_through_it()
    {
        var onTied = await AttachedFileAsync(tied, "on-tied.png");
        var onUntied = await AttachedFileAsync(untied, "on-untied.png");

        (await reader.GetAsync($"/api/v1/attachments/?entityType=geofile&entityId={tied}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync($"/api/v1/attachments/?entityType=geofile&entityId={untied}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await reader.GetAsync($"/api/v1/files/{onTied}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync($"/api/v1/files/{onUntied}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.GetAsync($"/api/v1/attachments/?entityType=geofile&entityId={tied}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_dashboard_does_not_count_the_layer()
    {
        var before = await DashboardCountAsync(reader);
        var ownerBefore = await DashboardCountAsync(owner);

        // The tie cleared, the same layer is one more the reader is shown.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Geofiles
                .Where(g => g.Id == tied)
                .ExecuteUpdateAsync(s => s.SetProperty(g => g.CaveFeatureId, (Guid?)null));
        }

        (await DashboardCountAsync(reader)).ShouldBe(before + 1);
        (await DashboardCountAsync(owner)).ShouldBe(ownerBefore);
    }

    /// <summary>
    /// A cave purged for good does not untie its layers. A layer a repository wrote for the cave goes with
    /// it; any other stays tied to the cave that is gone — placed by nobody, so shown to full
    /// administrators alone, who may delete it — rather than shown whole to its audience.
    /// </summary>
    [Fact]
    public async Task A_cave_purged_for_good_takes_its_repository_layer_and_leaves_the_others_to_administrators()
    {
        var cave = await CreateCaveAsync("authenticated", locationProtected: false);
        var byHand = await UploadAsync($"By hand {tag}");
        var written = await UploadAsync($"Written {tag}");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"gcl-admin-{tag}@t.local");
        var admin = await AuthHelper.BearerClientAsync(factory, $"gcl-admin-{tag}@t.local");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.Geofiles.Where(g => g.Id == byHand || g.Id == written).ExecuteUpdateAsync(s => s
                .SetProperty(g => g.Visibility, Visibility.Authenticated)
                .SetProperty(g => g.CaveFeatureId, cave));
            var ownerId = await db.Geofiles.Where(g => g.Id == written).Select(g => g.OwnerUserId).SingleAsync();
            var project = new PipelineProject
            {
                CaveFeatureId = cave,
                Name = $"invented-layers-{tag}",
                RepositoryUrl = $"https://git.invalid/layers-{tag}.git",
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
                OutputId = "outline",
                Role = PipelineSlotRole.VectorLayer,
                CaveFeatureId = cave,
                GeofileId = written,
            });
            await db.SaveChangesAsync();
        }

        (await reader.GetAsync($"/api/v1/geofiles/{byHand}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await scope.ServiceProvider.GetRequiredService<FeatureWriteService>().PurgeAsync(cave);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.Geofiles.AnyAsync(g => g.Id == written)).ShouldBeFalse("a layer a repository wrote for the cave goes with it");
            (await db.Geofiles.AsNoTracking().SingleAsync(g => g.Id == byHand)).CaveFeatureId.ShouldBe(cave);
        }

        (await reader.GetAsync($"/api/v1/geofiles/{byHand}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await owner.GetAsync($"/api/v1/geofiles/{byHand}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ListedAsync(reader)).ShouldNotContain(byHand);
        (await admin.GetAsync($"/api/v1/geofiles/{byHand}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ListedAsync(admin)).ShouldContain(byHand);
    }

    // ---- set-up and reading -----------------------------------------------------------------------

    private async Task<Guid> CreateCaveAsync(string visibility, bool locationProtected)
    {
        long caveTypeId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
        }

        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Invented cave {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility,
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>An invented two-feature track, uploaded by the owner and imported.</summary>
    private async Task<Guid> UploadAsync(string name)
    {
        var gpx = """
            <?xml version="1.0" encoding="UTF-8"?>
            <gpx version="1.1" creator="test" xmlns="http://www.topografix.com/GPX/1/1">
              <wpt lat="45.61" lon="25.61"><name>Invented spring</name></wpt>
              <trk><name>Invented approach</name><trkseg>
                <trkpt lat="45.60" lon="25.60"/><trkpt lat="45.605" lon="25.605"/>
              </trkseg></trk>
            </gpx>
            """;
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(gpx));
        content.Headers.ContentType = new("application/octet-stream");
        using var form = new MultipartFormDataContent { { content, "file", $"{name}.gpx" } };
        var response = await owner.PostAsync("/api/v1/geofiles", form);
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        var id = JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();

        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            var status = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/geofiles/{id}/status");
            var value = status.GetProperty("importStatus").GetString();
            if (value == "imported")
            {
                return id;
            }

            value.ShouldNotBe("failed", status.ToString());
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the import did not settle");
            await Task.Delay(150);
        }
    }

    private async Task<List<Guid>> ListedAsync(HttpClient client)
    {
        var page = await client.GetFromJsonAsync<JsonElement>($"/api/v1/geofiles?search={tag}&pageSize=100");
        return [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];
    }

    private async Task<List<Guid>> FoundAsync(HttpClient client)
    {
        var where = new ConditionNode(CommonFilterFields.Name, FilterOp.Contains, [new TextValue(tag)]);
        var response = await client.PostAsJsonAsync(
            "/api/v1/filters/query",
            new FilterQueryRequest(new FilterDocument { Scope = [new WorldScope(GeofileFilterWorld.Key, where)] }, PageSize: 100));
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        var world = JsonDocument.Parse(payload).RootElement.GetProperty("worlds")[0];
        return [.. world.GetProperty("hits").EnumerateArray().Select(h => h.GetProperty("id").GetGuid())];
    }

    private static async Task<List<Guid>> TracksAsync(HttpClient client)
    {
        var tracks = await client.GetFromJsonAsync<JsonElement>("/api/v1/photo-import/tracks");
        return [.. tracks.EnumerateArray().Select(t => t.GetProperty("geofileId").GetGuid())];
    }

    private static async Task<int> FeatureCountAsync(HttpClient client, Guid id)
    {
        var response = await client.GetAsync($"/api/v1/map/geofiles/{id}/features?bbox={WorldBbox}");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("features").GetArrayLength();
    }

    /// <summary>The names of the layers the rows of a whole export came from.</summary>
    private async Task<List<string>> ExportedLayersAsync(HttpClient client)
    {
        var response = await client.GetAsync($"/api/v1/geofiles/export?format=geojson&search={tag}");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return [.. JsonDocument.Parse(payload).RootElement.GetProperty("features").EnumerateArray()
            .Select(f => f.GetProperty("properties").GetProperty("geofile").GetString()!)
            .Distinct()];
    }

    private async Task<long> NoticeAsync(Guid geofileId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        NotificationQueue.Enqueue(
            db,
            readerId,
            NotificationCategory.JobCompleted,
            MessageTemplateCatalog.NotifyJobCompleted,
            new Dictionary<string, string>(),
            NotificationTargetKind.Geofile,
            geofileId);
        await db.SaveChangesAsync();
        return await db.Notifications.Where(n => n.RecipientUserId == readerId && n.TargetId == geofileId)
            .OrderByDescending(n => n.Id).Select(n => n.Id).FirstAsync();
    }

    private static object Member(Guid geofileId, int sortOrder) => new
    {
        targetType = "geofile",
        targetId = geofileId,
        isMain = false,
        sortOrder,
        note = (string?)null,
        anchorKind = "whole",
        anchor = (object?)null,
        anchorFileId = (Guid?)null,
    };

    private async Task<Guid> AttachedFileAsync(Guid geofileId, string fileName)
    {
        var content = new ByteArrayContent(PdfSheetFixtures.Png());
        content.Headers.ContentType = new("image/png");
        using var form = new MultipartFormDataContent { { content, "file", fileName } };
        var uploaded = await owner.PostAsync("/api/v1/files/?allowDuplicate=true", form);
        var payload = await uploaded.Content.ReadAsStringAsync();
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        var fileId = JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();

        var attached = await owner.PostAsJsonAsync("/api/v1/attachments/", new
        {
            fileId,
            entityType = "geofile",
            entityId = geofileId,
            role = "document",
            caption = (string?)null,
            sortOrder = 0,
        });
        attached.StatusCode.ShouldBe(HttpStatusCode.Created, await attached.Content.ReadAsStringAsync());
        return fileId;
    }

    private static async Task<int> DashboardCountAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/dashboard/summary"))
            .GetProperty("counts").GetProperty("geofiles").GetInt32();

    private static object Update(string name) => new
    {
        name,
        description = (string?)null,
        style = (object?)null,
        cavingGroupId = (Guid?)null,
        visibility = "authenticated",
    };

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
