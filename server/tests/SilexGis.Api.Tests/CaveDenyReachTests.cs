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
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// A deny of Read written on one cave for one person reaches everything the cave contains — its
/// entrance and a place filed inside it — on every path: the single reads (the evaluator), the
/// feature list (the EF filter), the map's entrance layer (the SQL fragment), search and the export.
/// Two denied people are asked, because they reach the parts by two different roads before the fix:
/// an editor through the domain-wide read their role holds, a viewer through the audience the parts
/// inherit from the cave. A person nobody denied still sees everything, and a full administrator is
/// above a deny written for them.
/// </summary>
/// <remarks>
/// The cave's position is not protected, so the location rule withholds nothing here: whatever
/// keeps the parts from the denied is the access rule alone.
/// </remarks>
public sealed class CaveDenyReachTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const double Lon = 25.6123;
    private const double Lat = 45.6123;
    private const string Bbox = "25.5,45.5,25.7,45.7";

    private readonly SilexGisApiFactory factory;
    private readonly string marker = Guid.NewGuid().ToString("N")[..8];

    private HttpClient owner = null!;
    private HttpClient deniedEditor = null!;
    private HttpClient deniedViewer = null!;
    private HttpClient bystander = null!;
    private HttpClient deniedAdministrator = null!;

    private Guid cave;
    private Guid entrance;
    private Guid place;

    public CaveDenyReachTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    public async ValueTask InitializeAsync()
    {
        owner = await ClientAsync(GlobalRoles.Editor, "own");
        var (editorId, editor) = await UserAsync(GlobalRoles.Editor, "ded");
        var (viewerId, viewer) = await UserAsync(GlobalRoles.Viewer, "dvw");
        var (administratorId, administrator) = await UserAsync(GlobalRoles.Admin, "dad");
        deniedEditor = editor;
        deniedViewer = viewer;
        deniedAdministrator = administrator;
        bystander = await ClientAsync(GlobalRoles.Viewer, "bys");

        long caveTypeId, entranceTypeId, placeTypeId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
            entranceTypeId = await db.EntranceTypes.Where(t => t.Code == "natural").Select(t => t.Id).SingleAsync();
            placeTypeId = await db.FeatureTypes.Where(t => t.Code == "cave_place").Select(t => t.Id).SingleAsync();
        }

        cave = await CreatedIdAsync(await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Invented cave {marker}",
            caveTypeId,
            visibility = "authenticated",
            locationProtected = false,
            explorationStatus = "unknown",
            isShowCave = false,
        }));
        entrance = await CreatedIdAsync(await owner.PostAsJsonAsync($"/api/v1/caves/{cave}/entrances", new
        {
            name = $"Invented entrance {marker}",
            entranceTypeId,
            isMain = true,
            geom = new { type = "Point", coordinates = new[] { Lon, Lat } },
            positionQuality = "gps",
        }));

        // Filed inside the cave and private, as a lead a survey binding makes is: readable by others
        // only through the audience it inherits from the cave.
        place = await CreatedIdAsync(await owner.PostAsJsonAsync("/api/v1/features", new
        {
            kind = "generic",
            name = $"Invented place {marker}",
            featureTypeId = placeTypeId,
            geometry = new { type = "Point", coordinates = new[] { Lon + 0.0001, Lat } },
            visibility = "private",
            parents = new[] { new { parentId = cave, isPrimary = true } },
        }));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            foreach (var subject in new[] { editorId, viewerId, administratorId })
            {
                db.AccessEntries.Add(new AccessEntry
                {
                    SubjectKind = AccessSubjectKind.User,
                    SubjectId = subject,
                    Effect = AccessEffect.Deny,
                    Domain = AccessDomain.Features,
                    Actions = AccessAction.Read,
                    ScopeKind = AccessScopeKind.Object,
                    ScopeFeatureId = cave,
                });
            }

            await db.SaveChangesAsync();
        }
    }

    private IEnumerable<(string Who, HttpClient Client)> Denied =>
        [("denied editor", deniedEditor), ("denied viewer", deniedViewer)];

    private IEnumerable<(string Who, HttpClient Client)> Shown =>
        [("owner", owner), ("bystander", bystander), ("full administrator", deniedAdministrator)];

    [Fact]
    public async Task The_cave_and_its_parts_are_not_found_by_their_own_addresses()
    {
        foreach (var path in Addresses)
        {
            foreach (var (who, client) in Denied)
            {
                (await client.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.NotFound, $"{who} {path}");
            }

            foreach (var (who, client) in Shown)
            {
                (await client.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.OK, $"{who} {path}");
            }
        }
    }

    [Fact]
    public async Task The_feature_list_leaves_them_out()
    {
        var asked = $"/api/v1/features?ids={cave}&ids={entrance}&ids={place}";
        foreach (var (who, client) in Denied)
        {
            var page = await client.GetFromJsonAsync<JsonElement>(asked);
            page.GetProperty("items").GetArrayLength().ShouldBe(0, who);
            page.GetProperty("totalItems").GetInt32().ShouldBe(0, who);
        }

        foreach (var (who, client) in Shown)
        {
            (await client.GetFromJsonAsync<JsonElement>(asked)).GetProperty("items").GetArrayLength().ShouldBe(3, who);
        }
    }

    [Fact]
    public async Task The_map_does_not_draw_the_entrance()
    {
        foreach (var (who, client) in Denied)
        {
            (await DrawnEntrancesAsync(client)).ShouldNotContain(entrance, who);
        }

        foreach (var (who, client) in Shown)
        {
            (await DrawnEntrancesAsync(client)).ShouldContain(entrance, who);
        }
    }

    [Fact]
    public async Task Search_and_the_export_leave_them_out()
    {
        foreach (var (who, client) in Denied)
        {
            (await SearchedAsync(client)).ShouldBeEmpty(who);
            (await ExportedAsync(client)).ShouldBeEmpty(who);
        }

        foreach (var (who, client) in Shown)
        {
            (await SearchedAsync(client)).ShouldContain(place, who);
            (await ExportedAsync(client)).ShouldContain(place, who);
        }
    }

    [Fact]
    public async Task A_rule_written_on_the_entrance_itself_still_decides_the_entrance()
    {
        var (allowedId, allowed) = await UserAsync(GlobalRoles.Viewer, "alw");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.AccessEntries.AddRange(
                Entry(allowedId, AccessEffect.Deny, cave),
                Entry(allowedId, AccessEffect.Allow, entrance));
            await db.SaveChangesAsync();
        }

        (await allowed.GetAsync($"/api/v1/features/{entrance}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await allowed.GetAsync($"/api/v1/features/{place}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await allowed.GetAsync($"/api/v1/features/{cave}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// A cave can also be denied without naming it: through a set it is in, or as one of all caves.
    /// The entrance and the place are private and were readable through the cave's audience alone,
    /// which such a cave does not lend to the person it is denied to.
    /// </summary>
    [Theory]
    [InlineData(AccessScopeKind.FeatureSet)]
    [InlineData(AccessScopeKind.All)]
    public async Task A_cave_denied_without_being_named_does_not_show_its_parts_either(AccessScopeKind scopeKind)
    {
        var (readerId, reader) = await UserAsync(GlobalRoles.Viewer, "nnm");
        (await reader.GetAsync($"/api/v1/features/{entrance}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var deny = Entry(readerId, AccessEffect.Deny, cave);
            deny.ScopeKind = scopeKind;
            deny.ScopeFeatureId = null;
            if (scopeKind == AccessScopeKind.FeatureSet)
            {
                var set = new FeatureSet { Name = $"Invented set {marker}", Slug = $"invented-{marker}" };
                db.FeatureSets.Add(set);
                db.FeatureSetMembers.Add(new FeatureSetMember { FeatureSetId = set.Id, FeatureId = cave });
                deny.ScopeId = set.Id;
            }
            else
            {
                deny.FeatureKind = FeatureKind.Cave;
            }

            db.AccessEntries.Add(deny);
            await db.SaveChangesAsync();
        }

        foreach (var path in Addresses)
        {
            (await reader.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }

        (await reader.GetFromJsonAsync<JsonElement>($"/api/v1/features?ids={cave}&ids={entrance}&ids={place}"))
            .GetProperty("totalItems").GetInt32().ShouldBe(0);
        (await DrawnEntrancesAsync(reader)).ShouldNotContain(entrance);
        (await SearchedAsync(reader)).ShouldBeEmpty();
        (await ExportedAsync(reader)).ShouldBeEmpty();
    }

    /// <summary>
    /// An entrance a person reads by a rule written on it, under a cave denied to them, is offered
    /// as a place near what they import — without the cave's name or id, which are the cave's.
    /// </summary>
    [Fact]
    public async Task An_entrance_read_by_its_own_rule_does_not_name_the_denied_cave_near_an_import()
    {
        var (allowedId, _) = await UserAsync(GlobalRoles.Viewer, "prx");
        var (bystanderId, _) = await UserAsync(GlobalRoles.Viewer, "prb");
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.AccessEntries.AddRange(
            Entry(allowedId, AccessEffect.Deny, cave),
            Entry(allowedId, AccessEffect.Allow, entrance));
        await db.SaveChangesAsync();

        var near = new NetTopologySuite.Geometries.GeometryFactory(new NetTopologySuite.Geometries.PrecisionModel(), 4326)
            .CreatePoint(new NetTopologySuite.Geometries.Coordinate(Lon, Lat));
        var search = new SilexGis.Infrastructure.Import.VisibleProximitySearch(db);

        var hit = (await search.NearAsync([near], 50, await RosterHelper.AccessContextOfAsync(db, allowedId)))
            .Single(h => h.FeatureId == entrance);
        hit.CaveFeatureId.ShouldBeNull();
        hit.CaveName.ShouldBeNull();

        var shown = (await search.NearAsync([near], 50, await RosterHelper.AccessContextOfAsync(db, bystanderId)))
            .Single(h => h.FeatureId == entrance);
        shown.CaveFeatureId.ShouldBe(cave);
        shown.CaveName.ShouldBe($"Invented cave {marker}");
    }

    private string[] Addresses =>
    [
        $"/api/v1/caves/{cave}",
        $"/api/v1/caves/{cave}/entrances",
        $"/api/v1/features/{cave}",
        $"/api/v1/features/{entrance}",
        $"/api/v1/features/{place}",
    ];

    private static AccessEntry Entry(Guid subject, AccessEffect effect, Guid featureId) => new()
    {
        SubjectKind = AccessSubjectKind.User,
        SubjectId = subject,
        Effect = effect,
        Domain = AccessDomain.Features,
        Actions = AccessAction.Read,
        ScopeKind = AccessScopeKind.Object,
        ScopeFeatureId = featureId,
    };

    private async Task<List<Guid>> DrawnEntrancesAsync(HttpClient client)
    {
        var response = await client.GetAsync($"/api/v1/map/cave-entrances?bbox={Bbox}&zoom=14");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return [.. JsonDocument.Parse(payload).RootElement.GetProperty("features").EnumerateArray()
            .Select(f => f.GetProperty("properties").GetProperty("id").GetGuid())];
    }

    private async Task<List<Guid>> SearchedAsync(HttpClient client)
    {
        var hits = await client.GetFromJsonAsync<JsonElement>($"/api/v1/search?q={marker}");
        return [.. hits.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("id").GetGuid())];
    }

    private async Task<List<Guid>> ExportedAsync(HttpClient client)
    {
        var response = await client.GetAsync($"/api/v1/export/features?format=geojson&search={marker}");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return [.. JsonDocument.Parse(payload).RootElement.GetProperty("features").EnumerateArray()
            .Select(f => Guid.Parse(f.GetProperty("properties").GetProperty("id").GetString()!))];
    }

    private async Task<HttpClient> ClientAsync(string role, string tag) => (await UserAsync(role, tag)).Client;

    private async Task<(Guid Id, HttpClient Client)> UserAsync(string role, string tag)
    {
        var email = $"cdr-{tag}-{Guid.NewGuid():N}"[..20] + "@t.local";
        var id = await AuthHelper.CreateUserAsync(factory, role, email);
        return (id, await AuthHelper.BearerClientAsync(factory, email));
    }

    private static async Task<Guid> CreatedIdAsync(HttpResponseMessage response)
    {
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose() => factory.Dispose();
}
