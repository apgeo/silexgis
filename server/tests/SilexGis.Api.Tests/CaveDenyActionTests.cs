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

    /// <summary>
    /// A report naming the denied cave hangs on a trip the person may write. Writing the trip does
    /// not let them take the report off it, choose it, or change what role it fills: they are not
    /// shown it, and off the trip it would no longer be known to name the cave.
    /// </summary>
    [Fact]
    public async Task A_report_kept_from_somebody_who_may_write_its_trip_is_not_theirs_to_detach()
    {
        var trip = await world.TripAsync("Invented trip", world.Cave, world.OtherCave);
        var file = await CaveDenyWorld.UploadAsync(world.Owner, "club.txt", Encoding.UTF8.GetBytes($"club {Guid.NewGuid()}"), "text/plain");
        var attachment = await world.AttachAsync(file, "tripLog", trip, "report");
        var report = await world.OpenToEveryAccountAsync(file);
        await world.EntryAsync(world.DeniedEditorId, AccessEffect.Allow, AccessDomain.TripLogs, AccessAction.Read | AccessAction.Write, trip);

        HttpResponseMessage[] answers =
        [
            await world.DeniedEditor.PutAsJsonAsync($"/api/v1/attachments/{attachment}", new { role = "document", caption = (string?)null, sortOrder = 0 }),
            await world.DeniedEditor.PutAsync($"/api/v1/attachments/{attachment}/primary", null),
            await world.DeniedEditor.PutAsync($"/api/v1/attachments/{attachment}/device-default-set", null),
            await world.DeniedEditor.DeleteAsync($"/api/v1/attachments/{attachment}"),
        ];
        foreach (var answer in answers)
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.NotFound, answer.RequestMessage?.RequestUri?.ToString());
        }

        (await world.DeniedEditor.GetAsync($"/api/v1/documents/{report.DocumentId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await world.Owner.DeleteAsync($"/api/v1/attachments/{attachment}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    /// <summary>
    /// The trip shows the denied person the caves they may read, and a form sends back what it was
    /// shown. Saving it so keeps the link they were not shown, and with it the report's reason to
    /// be kept from them.
    /// </summary>
    [Fact]
    public async Task Saving_a_trip_without_the_cave_it_did_not_show_keeps_the_cave_on_it()
    {
        var trip = await world.TripAsync("Invented trip", world.Cave, world.OtherCave);
        var report = await world.FiledReportAsync($"/api/v1/trip-logs/{trip}/report");
        await world.EntryAsync(world.DeniedEditorId, AccessEffect.Allow, AccessDomain.TripLogs, AccessAction.Read | AccessAction.Write, trip);

        foreach (var caves in new Guid[][] { [world.OtherCave], [] })
        {
            await world.DeniedEditor.PutAsJsonAsync($"/api/v1/trip-logs/{trip}", world.TripBody("Invented trip", caves));
            var named = await CaveDenyWorld.ReadJsonAsync(await world.Owner.GetAsync($"/api/v1/trip-logs/{trip}"));
            named.GetProperty("caveIds").EnumerateArray().Select(c => c.GetGuid()).ShouldContain(world.Cave);
            (await world.DeniedEditor.GetAsync($"/api/v1/documents/{report.DocumentId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
    }

    /// <summary>
    /// What a trip names is a link like any other, and whoever may write the trip may change it —
    /// but not one that names the cave kept from them, which would take the cave off the trip and
    /// hand them its report. A link of the same trip naming nothing kept from them stays theirs.
    /// </summary>
    [Fact]
    public async Task The_link_that_names_the_cave_on_a_trip_is_not_theirs_to_change_or_remove()
    {
        var trip = await world.TripAsync("Invented trip", world.Cave);
        var other = await world.TripAsync("Invented second trip", world.OtherCave);
        var report = await world.FiledReportAsync($"/api/v1/trip-logs/{trip}/report");
        foreach (var written in new[] { trip, other })
        {
            await world.EntryAsync(world.DeniedEditorId, AccessEffect.Allow, AccessDomain.TripLogs, AccessAction.Read | AccessAction.Write, written);
        }

        var (link, member) = await LinkNamingAsync(trip, world.Cave);
        var (otherLink, _) = await LinkNamingAsync(other, world.OtherCave);
        HttpResponseMessage[] answers =
        [
            await world.DeniedEditor.DeleteAsync($"/api/v1/reslinks/{link}/members/{member}"),
            await world.DeniedEditor.PatchAsJsonAsync($"/api/v1/reslinks/{link}", new { description = "x", relationTypeId = (long?)null, mainMemberId = (Guid?)null }),
            await world.DeniedEditor.DeleteAsync($"/api/v1/reslinks/{link}"),
        ];
        foreach (var answer in answers)
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Forbidden, answer.RequestMessage?.RequestUri?.ToString());
        }

        (await world.DeniedEditor.GetAsync($"/api/v1/documents/{report.DocumentId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await world.DeniedEditor.DeleteAsync($"/api/v1/reslinks/{otherLink}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await world.Owner.DeleteAsync($"/api/v1/reslinks/{link}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    private Task<(Guid Link, Guid Member)> LinkNamingAsync(Guid trip, Guid cave) => world.DbAsync(async db =>
    {
        var named = await db.ResLinkMembers
            .Where(m => m.FeatureId == cave && db.ResLinkMembers.Any(t => t.ResLinkId == m.ResLinkId && t.EntityId == trip))
            .Select(m => new { m.ResLinkId, m.Id })
            .SingleAsync();
        return (named.ResLinkId, named.Id);
    });

    /// <summary>
    /// A file is also a thing with tags and a history of its own. Its uploader, denied the cave it
    /// was hung on, no longer reaches it by its address, and not by those two either.
    /// </summary>
    [Fact]
    public async Task The_tags_and_the_history_of_a_withheld_file_are_not_answered_to_its_uploader()
    {
        var file = await CaveDenyWorld.UploadAsync(world.DeniedEditor, "mine.txt", Encoding.UTF8.GetBytes($"mine {Guid.NewGuid()}"), "text/plain");
        await world.DbAsync(async db =>
        {
            db.Attachments.Add(new Attachment { FileId = file, FeatureId = world.Cave, Role = AttachmentRole.Document });
            await db.SaveChangesAsync();
        });
        await world.OpenToEveryAccountAsync(file);
        (await world.DeniedEditor.GetAsync($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.NotFound, "the fixture");

        string[] pages = [$"/api/v1/taggings?entityType=storedFile&entityId={file}", $"/api/v1/history?entityType=storedFile&entityId={file}"];
        foreach (var page in pages)
        {
            (await world.DeniedEditor.GetAsync(page)).StatusCode.ShouldBe(HttpStatusCode.NotFound, page);
            (await world.Owner.GetAsync(page)).StatusCode.ShouldBe(HttpStatusCode.OK, page);
        }
    }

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

    // ---- a part readable by a rule of its own ---------------------------------------------------------

    /// <summary>An allow on the entrance answers for the entrance alone: nothing on it names the cave.</summary>
    [Fact]
    public async Task An_entrance_allowed_under_a_denied_cave_does_not_name_the_cave()
    {
        await world.EntryAsync(world.DeniedViewerId, AccessEffect.Allow, AccessDomain.Features, AccessAction.Read, world.Entrance);

        foreach (var (client, cave) in new[] { (world.DeniedViewer, (Guid?)null), (world.Bystander, world.Cave) })
        {
            var envelope = await CaveDenyWorld.ReadJsonAsync(await client.GetAsync($"/api/v1/features/{world.Entrance}"));
            IdOrNull(envelope.GetProperty("entrance").GetProperty("caveFeatureId")).ShouldBe(cave);

            var drawn = await CaveDenyWorld.ReadJsonAsync(await client.GetAsync("/api/v1/map/cave-entrances?bbox=25.5,45.5,25.7,45.7&zoom=14"));
            var point = drawn.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("properties"))
                .Single(p => p.GetProperty("id").GetGuid() == world.Entrance);
            IdOrNull(point.GetProperty("caveId")).ShouldBe(cave);
        }
    }

    /// <summary>The same for a survey line, on the map as in its own answer.</summary>
    [Fact]
    public async Task A_survey_line_allowed_under_a_denied_cave_does_not_name_the_cave()
    {
        var line = await world.SurveyLineOfTheCaveAsync();
        await world.EntryAsync(world.DeniedViewerId, AccessEffect.Allow, AccessDomain.Features, AccessAction.Read, line);

        foreach (var (client, cave) in new[] { (world.DeniedViewer, (Guid?)null), (world.Bystander, world.Cave) })
        {
            var envelope = await CaveDenyWorld.ReadJsonAsync(await client.GetAsync($"/api/v1/features/{line}"));
            IdOrNull(envelope.GetProperty("centerline").GetProperty("caveFeatureId")).ShouldBe(cave);

            var drawn = await CaveDenyWorld.ReadJsonAsync(await client.GetAsync("/api/v1/map/cave-centerlines?bbox=25.5,45.5,25.7,45.7&zoom=14"));
            var served = drawn.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("properties"))
                .Single(p => p.GetProperty("id").GetGuid() == line);
            IdOrNull(served.GetProperty("caveId")).ShouldBe(cave);
        }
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
