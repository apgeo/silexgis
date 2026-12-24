// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;

namespace SilexGis.Api.Tests;

/// <summary>
/// A person whom a cave is denied to does nothing else with it either. The deny names Read, as the
/// sharing dialog writes it, while the editor's role gives writing and sharing over everything: so
/// each act here is one the role would allow on a thing the person may not see. A deny answers for
/// every action on what it hides, and nobody hands on by a link what is kept from them — neither
/// the thing itself, nor through something above it or around it.
/// </summary>
public sealed class CaveDenyActionTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private CaveDenyWorld world = null!;

    public async ValueTask InitializeAsync() => world = await CaveDenyWorld.CreateAsync(postgres.ConnectionString);

    public ValueTask DisposeAsync()
    {
        world.Dispose();
        return ValueTask.CompletedTask;
    }

    // ---- writing ----------------------------------------------------------------------------------

    [Fact]
    public async Task A_document_of_the_cave_is_not_changed_removed_or_handed_back_by_a_write()
    {
        var secret = $"invented secret {Guid.NewGuid():N}";
        var ofCave = await world.AttachedDocumentAsync("notes.txt", world.Cave, secret);
        var attachment = await world.DbAsync(db => db.Attachments.Where(a => a.FileId == ofCave.FileId).Select(a => a.Id).SingleAsync());

        // The answer of a write carries the file's own address, so a write that is let through
        // hands over the bytes a read refuses.
        var changed = await world.DeniedEditor.PutAsJsonAsync($"/api/v1/files/{ofCave.FileId}", new { documentDate = (string?)null });
        changed.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await changed.Content.ReadAsStringAsync()).ShouldNotContain("contentUrl");

        (await world.DeniedEditor.DeleteAsync($"/api/v1/documents/{ofCave.DocumentId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await world.DeniedEditor.DeleteAsync($"/api/v1/files/{ofCave.FileId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Nor is the one thing that says it is the cave's taken off it.
        (await world.DeniedEditor.DeleteAsync($"/api/v1/attachments/{attachment}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await world.DeniedEditor.GetAsync($"/api/v1/documents/{ofCave.DocumentId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Their own file is not hung on the cave: they are told there is no such thing.
        var own = await CaveDenyWorld.UploadAsync(world.DeniedEditor, "own.txt", Encoding.UTF8.GetBytes($"own {Guid.NewGuid()}"), "text/plain");
        var hung = await world.DeniedEditor.PostAsJsonAsync("/api/v1/attachments/", new
        {
            fileId = own, entityType = "feature", entityId = world.Cave, role = "document", sortOrder = 0,
        });
        hung.IsSuccessStatusCode.ShouldBeFalse();

        // An editor nobody denied still does all of it.
        (await world.Bystander.PutAsJsonAsync($"/api/v1/files/{ofCave.FileId}", new { documentDate = (string?)null }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.Bystander.DeleteAsync($"/api/v1/attachments/{attachment}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    private Task<(Guid Link, Guid Member)> LinkNamingAsync(Guid trip, Guid cave) => world.DbAsync(async db =>
    {
        var named = await db.ResLinkMembers
            .Where(m => m.FeatureId == cave && db.ResLinkMembers.Any(t => t.ResLinkId == m.ResLinkId && t.EntityId == trip))
            .Select(m => new { m.ResLinkId, m.Id })
            .SingleAsync();
        return (named.ResLinkId, named.Id);
    });

    /// <summary>What a person takes away in a file is what they are shown on the page: the cave is in neither.</summary>
    [Fact]
    public async Task No_export_carries_the_cave_or_its_entrance_away()
    {
        string[] exports =
        [
            $"/api/v1/export/caves?format=geojson&search={world.Marker}",
            $"/api/v1/export/features?format=geojson&search={world.Marker}",
        ];
        var foundByOwner = false;
        foreach (var export in exports)
        {
            var denied = await world.DeniedEditor.GetAsync(export);
            denied.StatusCode.ShouldBe(HttpStatusCode.OK, export);
            var taken = await denied.Content.ReadAsStringAsync();
            taken.ShouldNotContain(world.Cave.ToString());
            taken.ShouldNotContain($"Invented cave {world.Marker}");
            taken.ShouldNotContain($"Invented entrance {world.Marker}");
            foundByOwner |= (await world.Owner.GetStringAsync(export)).Contains($"Invented cave {world.Marker}", StringComparison.Ordinal);
        }

        foundByOwner.ShouldBeTrue("the exports did not hold the cave for its owner either");
        (await world.DeniedEditor.GetAsync($"/api/v1/stats/caves/{world.Cave}/export")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---- links that need no account -----------------------------------------------------------------

    [Fact]
    public async Task No_link_is_made_to_the_cave_or_its_entrance_by_somebody_it_is_denied_to()
    {
        foreach (var feature in new[] { world.Cave, world.Entrance })
        {
            foreach (var mode in new[] { "public", "requiresLogin" })
            {
                (await world.DeniedEditor.PostAsJsonAsync($"/api/v1/features/{feature}/shares", new { mode, includeSubtree = true }))
                    .StatusCode.ShouldBe(HttpStatusCode.NotFound, mode);
                (await world.Bystander.PostAsJsonAsync($"/api/v1/features/{feature}/shares", new { mode, includeSubtree = true }))
                    .StatusCode.ShouldBe(HttpStatusCode.Created, mode);
            }
        }
    }

    [Fact]
    public async Task The_codes_printed_in_the_cave_are_not_opened_by_somebody_it_is_denied_to()
    {
        var route = $"/api/v1/caves/{world.Cave}/qr-publication";
        (await world.DeniedEditor.PostAsync(route, null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await world.DeniedEditor.GetAsync(route)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await world.Bystander.PostAsync(route, null)).IsSuccessStatusCode.ShouldBeTrue();
        (await world.DeniedEditor.DeleteAsync(route)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var open = await CaveDenyWorld.ReadJsonAsync(await world.Bystander.GetAsync(route));
        open.ToString().ShouldNotBeEmpty();
    }

    /// <summary>
    /// A link to something above the cave gives what its maker may read: made by the denied editor
    /// it leaves the cave out, made by somebody else it holds it — and once the cave is denied to
    /// that person too, their old link stops giving it.
    /// </summary>
    [Fact]
    public async Task A_link_to_an_area_above_the_cave_gives_only_what_its_maker_may_read_now()
    {
        var area = await AreaAboveTheCaveAsync();
        var (makerId, maker) = await world.UserAsync(GlobalRoles.Editor, "mkr");
        var ofDenied = await PublicLinkAsync(world.DeniedEditor, area);
        var ofMaker = await PublicLinkAsync(maker, area);

        (await NamedByAsync(ofDenied)).ShouldBe([]);
        (await NamedByAsync(ofMaker)).ShouldBe([world.Cave, world.Entrance], ignoreOrder: true);

        await world.DenyAsync(makerId, world.Cave);
        (await NamedByAsync(ofMaker)).ShouldBe([]);

        // An allow on the part still outranks the cave's deny, but what hangs below something the
        // maker may not read hangs on nothing in the answer.
        await world.EntryAsync(makerId, AccessEffect.Allow, AccessDomain.Features, AccessAction.Read, world.Entrance);
        (await NamedByAsync(ofMaker)).ShouldNotContain(world.Cave);

        // The link to the cave itself, made while its maker could read it, stops when it is denied
        // to them, and one made by somebody else goes on.
        var (secondId, second) = await world.UserAsync(GlobalRoles.Editor, "mk2");
        var ownLink = await PublicLinkAsync(second, world.Cave);
        var otherLink = await PublicLinkAsync(world.Bystander, world.Cave);
        using var visitor = world.Factory.CreateClient();
        (await visitor.GetAsync($"/api/v1/shared/features/{ownLink}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await world.DenyAsync(secondId, world.Cave);
        (await visitor.GetAsync($"/api/v1/shared/features/{ownLink}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await visitor.GetAsync($"/api/v1/shared/features/{otherLink}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_album_holding_a_picture_kept_from_somebody_is_not_shared_by_them()
    {
        var ofCave = await world.AttachedPhotoAsync(world.Cave);
        var album = await CaveDenyWorld.CreatedIdAsync(await world.Owner.PostAsJsonAsync("/api/v1/albums", new
        {
            title = $"Invented album {world.Marker}", visibility = "authenticated",
        }));
        (await world.Owner.PostAsJsonAsync($"/api/v1/albums/{album}/items", new[] { ofCave.DocumentId })).IsSuccessStatusCode.ShouldBeTrue();

        // They read the album, which leaves the picture out; the link would not have.
        (await world.DeniedEditor.GetAsync($"/api/v1/albums/{album}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var refused = await world.DeniedEditor.PostAsync($"/api/v1/albums/{album}/share", null);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await CaveDenyWorld.CodeAsync(refused)).ShouldBe("album.share_withheld_items");

        var minted = await world.Bystander.PostAsync($"/api/v1/albums/{album}/share", null);
        minted.IsSuccessStatusCode.ShouldBeTrue(await minted.Content.ReadAsStringAsync());

        // Without the picture, the album is theirs to share as before.
        (await world.Owner.DeleteAsync($"/api/v1/albums/{album}/items/{ofCave.DocumentId}")).IsSuccessStatusCode.ShouldBeTrue();
        (await world.DeniedEditor.PostAsync($"/api/v1/albums/{album}/share", null)).IsSuccessStatusCode.ShouldBeTrue();
    }

    // ---- helpers ----------------------------------------------------------------------------------

    private static Guid? IdOrNull(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetGuid();

    private async Task<Guid> AreaAboveTheCaveAsync()
    {
        var typeId = await world.DbAsync(db => db.FeatureTypes.Where(t => t.Code == "surface_area").Select(t => t.Id).SingleAsync());
        var area = await CaveDenyWorld.CreatedIdAsync(await world.Owner.PostAsJsonAsync("/api/v1/features", new
        {
            kind = "generic",
            name = $"Invented area {world.Marker}",
            featureTypeId = typeId,
            visibility = "authenticated",
            locationProtected = false,
            parents = Array.Empty<object>(),
        }));
        var moved = await world.Owner.PutAsJsonAsync(
            $"/api/v1/features/{world.Cave}/parents", new { parents = new[] { new { parentId = area, isPrimary = true } } });
        moved.IsSuccessStatusCode.ShouldBeTrue(await moved.Content.ReadAsStringAsync());
        return area;
    }

    private static async Task<string> PublicLinkAsync(HttpClient client, Guid feature)
    {
        var minted = await client.PostAsJsonAsync($"/api/v1/features/{feature}/shares", new { mode = "public", includeSubtree = true });
        return (await CaveDenyWorld.ReadJsonAsync(minted)).GetProperty("token").GetString()!;
    }

    /// <summary>The features a public link's answer lists below the shared one.</summary>
    private async Task<List<Guid>> NamedByAsync(string token)
    {
        using var visitor = world.Factory.CreateClient();
        var shared = await CaveDenyWorld.ReadJsonAsync(await visitor.GetAsync($"/api/v1/shared/features/{token}"));
        return [.. shared.GetProperty("children").EnumerateArray().Select(c => c.GetProperty("id").GetGuid())];
    }
}
