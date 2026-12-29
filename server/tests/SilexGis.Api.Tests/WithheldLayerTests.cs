// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;

namespace SilexGis.Api.Tests;

/// <summary>
/// A layer or a map tied to a cave that is closed to its owner: everywhere else it is answered as one
/// that does not exist, and here its owner alone is told that it is there — by its kind and its day,
/// with nothing that says which cave — and may delete it.
/// </summary>
public sealed class WithheldLayerTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Route = "/api/v1/me/withheld-layers";

    private CaveDenyWorld world = null!;
    private Guid layer;
    private Guid layerDocument;
    private Guid map;

    public async ValueTask InitializeAsync()
    {
        world = await CaveDenyWorld.CreateAsync(postgres.ConnectionString);
        (layer, var source) = await world.LayerOfTheCaveAsync();
        layerDocument = source.DocumentId;
        map = await world.DbAsync(async db =>
        {
            var row = new GeoreferencedMap
            {
                Name = $"Invented sheet {world.Marker}",
                FileId = source.FileId,
                OwnerUserId = world.OwnerId,
                Visibility = Visibility.Authenticated,
                CaveFeatureId = world.Cave,
            };
            db.GeoreferencedMaps.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        });
    }

    [Fact]
    public async Task The_owner_shut_out_of_the_cave_is_told_of_the_rows_and_of_nothing_that_says_which_cave()
    {
        // While they may see the cave there is nothing to say.
        (await LinesAsync(world.Owner)).ShouldBeEmpty();

        await world.DenyAsync(world.OwnerId, world.Cave);
        var lines = await LinesAsync(world.Owner);
        lines.Select(l => (l.GetProperty("id").GetGuid(), l.GetProperty("kind").GetString()))
            .ShouldBe([(layer, "vectorLayer"), (map, "map")], ignoreOrder: true);
        foreach (var line in lines)
        {
            // Every member there is, so that one added later is looked at here.
            line.EnumerateObject().Select(p => p.Name).ShouldBe(["id", "kind", "uploadedOn", "canDelete"], ignoreOrder: true);
            line.GetProperty("uploadedOn").GetString().ShouldBe(DateTime.UtcNow.ToString("yyyy-MM-dd"));
            line.GetProperty("canDelete").GetBoolean().ShouldBeTrue();
        }

        // Every other address goes on answering that there is no such thing.
        (await world.Owner.GetAsync($"/api/v1/geofiles/{layer}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await world.Owner.DeleteAsync($"/api/v1/geofiles/{layer}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await world.Owner.GetAsync($"/api/v1/georeferenced-maps/{map}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await world.Owner.DeleteAsync($"/api/v1/georeferenced-maps/{map}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Nobody_but_the_owner_sees_the_lines_or_deletes_by_them()
    {
        await world.DenyAsync(world.OwnerId, world.Cave);
        var (_, administrator) = await world.UserAsync(GlobalRoles.Admin, "adm");

        // Shut out as well, but not the owner; let in, but not the owner; and above every rule.
        foreach (var client in new[] { world.DeniedEditor, world.DeniedViewer, world.Bystander, administrator })
        {
            (await LinesAsync(client)).ShouldBeEmpty();
            var refused = await client.DeleteAsync($"{Route}/{layer}");
            refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await CaveDenyWorld.CodeAsync(refused)).ShouldBe("withheld_layer.not_found");
        }

        using var anonymous = world.Factory.CreateClient();
        (await anonymous.GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.DeleteAsync($"{Route}/{layer}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await world.DbAsync(db => db.Geofiles.AnyAsync(g => g.Id == layer))).ShouldBeTrue();
    }

    [Fact]
    public async Task The_owner_deletes_the_row_with_its_upload_and_a_row_they_are_shown_is_not_deleted_here()
    {
        // Shown to them, it has an address of its own to be deleted at.
        (await world.Owner.DeleteAsync($"{Route}/{layer}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await world.DenyAsync(world.OwnerId, world.Cave);
        (await world.Owner.DeleteAsync($"{Route}/{map}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await LinesAsync(world.Owner)).Single().GetProperty("id").GetGuid().ShouldBe(layer);
        (await world.Owner.DeleteAsync($"{Route}/{layer}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await LinesAsync(world.Owner)).ShouldBeEmpty();

        await world.DbAsync(async db =>
        {
            (await db.Geofiles.AnyAsync(g => g.Id == layer)).ShouldBeFalse();
            (await db.GeofileFeatures.AnyAsync(f => f.GeofileId == layer)).ShouldBeFalse();
            (await db.GeoreferencedMaps.AnyAsync(m => m.Id == map)).ShouldBeFalse();
            (await db.Documents.AnyAsync(d => d.Id == layerDocument)).ShouldBeFalse();
        });
    }

    [Fact]
    public async Task A_protected_cave_the_owner_may_read_and_not_place_withholds_its_layer_the_same_way()
    {
        var (viewerId, viewer) = await world.UserAsync(GlobalRoles.Viewer, "own");
        await world.DbAsync(async db =>
        {
            await db.Features.Where(f => f.Id == world.Cave).ExecuteUpdateAsync(s => s
                .SetProperty(f => f.LocationProtected, true).SetProperty(f => f.IsProtectedEffective, true));
            await db.Geofiles.Where(g => g.Id == layer).ExecuteUpdateAsync(s => s.SetProperty(g => g.OwnerUserId, viewerId));
        });

        (await viewer.GetAsync($"/api/v1/caves/{world.Cave}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await LinesAsync(viewer)).Single().GetProperty("id").GetGuid().ShouldBe(layer);
    }

    [Fact]
    public async Task A_rule_on_the_layer_itself_still_decides_what_its_owner_may_do()
    {
        await world.DenyAsync(world.OwnerId, world.Cave);
        await world.EntryAsync(world.OwnerId, AccessEffect.Deny, AccessDomain.Geofiles, AccessAction.Delete, layer);
        await world.EntryAsync(world.OwnerId, AccessEffect.Deny, AccessDomain.GeoreferencedMaps, AccessAction.Read, map);

        var line = (await LinesAsync(world.Owner)).Single();
        line.GetProperty("id").GetGuid().ShouldBe(layer);
        line.GetProperty("canDelete").GetBoolean().ShouldBeFalse();
        (await world.Owner.DeleteAsync($"{Route}/{layer}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await world.Owner.DeleteAsync($"{Route}/{map}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private static async Task<List<JsonElement>> LinesAsync(HttpClient client) =>
        [.. (await CaveDenyWorld.ReadJsonAsync(await client.GetAsync(Route))).EnumerateArray()];

    public ValueTask DisposeAsync()
    {
        world?.Dispose();
        return ValueTask.CompletedTask;
    }
}
