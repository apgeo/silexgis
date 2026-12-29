// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Import;

namespace SilexGis.Api.Tests;

/// <summary>
/// A rule written on one entrance decides who may read, edit and delete that entrance, whatever the
/// cave's rules say; an entrance without one goes by its cave as it always did; and what would move
/// the cave — which entrance is the main one, where that one stands — stays with the cave. Asked of
/// every way an entrance is changed: its own address, the uniform feature address, the list of
/// deleted features, a phone's upload and the undo of one, a photograph, the undo of a file import.
/// </summary>
/// <remarks>Every refusal is paired with the same act on the entrance beside it, or by somebody else.</remarks>
public sealed class EntranceRightsTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string CaveWriteRequired = "entrance.cave_write_required";
    private const AccessAction Everything = AccessAction.Read | AccessAction.Write | AccessAction.Delete;

    private CaveDenyWorld world = null!;
    private Guid main;
    private Guid side;
    private Guid other;
    private HttpClient guest = null!;      // a viewer nobody gave anything
    private Guid guestId;
    private HttpClient clubmate = null!;   // a viewer in a club that rules may name
    private Guid clubId;
    private Guid bystanderId;
    private HttpClient bystander = null!;  // an editor: the role lets them edit every cave

    public async ValueTask InitializeAsync()
    {
        world = await CaveDenyWorld.CreateAsync(postgres.ConnectionString);
        main = world.Entrance;
        side = await EntranceAsync(25.62, "Side");
        other = await EntranceAsync(25.63, "Other");
        (guestId, guest) = await world.UserAsync(GlobalRoles.Viewer, "gst");
        (bystanderId, bystander) = await world.UserAsync(GlobalRoles.Editor, "byr");
        (var clubmateId, clubmate) = await world.UserAsync(GlobalRoles.Viewer, "clb");
        clubId = await world.DbAsync(async db =>
        {
            var club = new CavingGroup { Name = $"Invented club {world.Marker}", Slug = $"invented-club-{Guid.NewGuid():N}" };
            db.CavingGroups.Add(club);
            await db.SaveChangesAsync();
            var caver = await db.Cavers.FirstOrDefaultAsync(c => c.UserId == clubmateId);
            if (caver is null)
            {
                caver = new Caver { FullName = $"Invented member {world.Marker}", UserId = clubmateId };
                db.Cavers.Add(caver);
                await db.SaveChangesAsync();
            }

            db.CavingGroupMemberships.Add(new CavingGroupMembership
            {
                CavingGroupId = club.Id,
                CaverId = caver.Id,
                Role = CavingGroupRole.Member,
            });
            await db.SaveChangesAsync();
            return club.Id;
        });
    }

    // ---- the entrances' own address ---------------------------------------------------------------

    [Fact]
    public async Task An_allow_on_one_entrance_lets_somebody_edit_and_delete_that_one_and_no_other()
    {
        // The guest reads the cave; the denied viewer may not even do that. Neither may change it.
        foreach (var (client, subject) in new[] { (guest, guestId), (world.DeniedViewer, world.DeniedViewerId) })
        {
            var one = await EntranceAsync(25.64, "Given away");
            (await PutAsync(client, one, 25.64, "Before")).StatusCode
                .ShouldBe(client == guest ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound);

            await world.EntryAsync(subject, AccessEffect.Allow, AccessDomain.Features, Everything, one);
            var put = await PutAsync(client, one, 25.641, "After");
            var answer = await CaveDenyWorld.ReadJsonAsync(put);
            answer.GetProperty("name").GetString().ShouldBe("After");
            (await PointAsync(one)).X.ShouldBe(25.641, 1e-9);

            // The cave is named only to somebody who may read it.
            answer.GetProperty("caveId").ValueKind.ShouldBe(client == guest ? JsonValueKind.String : JsonValueKind.Null);

            (await PutAsync(client, side, 25.62, "Mine")).StatusCode
                .ShouldBe(client == guest ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound);
            (await client.DeleteAsync($"/api/v1/cave-entrances/{side}")).StatusCode
                .ShouldBe(client == guest ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound);
            (await client.DeleteAsync($"/api/v1/cave-entrances/{one}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using var anonymous = world.Factory.CreateClient();
        (await PutAsync(anonymous, side, 25.62, "Nobody")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_deny_on_one_entrance_keeps_a_member_the_owner_and_not_an_administrator_from_that_one()
    {
        var (administratorId, administrator) = await world.UserAsync(GlobalRoles.Admin, "adm");
        foreach (var subject in new[] { bystanderId, world.OwnerId, administratorId })
        {
            await world.DenyAsync(subject, side, AccessAction.Write);
            await world.DenyAsync(subject, other);
        }

        foreach (var client in new[] { bystander, world.Owner })
        {
            (await PutAsync(client, side, 25.62, "Kept")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

            // Nobody said a word about deleting, but whoever may not edit it may not remove it.
            (await client.DeleteAsync($"/api/v1/cave-entrances/{side}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

            // Reading refused refuses the rest with it, and answers as if there were none.
            (await PutAsync(client, other, 25.63, "Kept")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await client.DeleteAsync($"/api/v1/cave-entrances/{other}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            // The cave and its other entrances are theirs as before.
            (await PutAsync(client, main, 25.6123, "Renamed", isMain: true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await PutAsync(administrator, side, 25.62, "By the administrator")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await administrator.DeleteAsync($"/api/v1/cave-entrances/{other}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_rule_that_names_a_club_reaches_its_members_and_a_deny_beats_an_allow_on_the_same_entrance()
    {
        (await PutAsync(clubmate, side, 25.62, "Club")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await ClubEntryAsync(AccessEffect.Allow, Everything, side);
        (await PutAsync(clubmate, side, 25.62, "Club")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PutAsync(guest, side, 25.62, "Not of the club")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        await ClubEntryAsync(AccessEffect.Deny, AccessAction.Write, side);
        (await PutAsync(clubmate, side, 25.62, "Refused")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_allow_that_speaks_of_editing_alone_leaves_the_delete_to_the_cave()
    {
        await world.EntryAsync(guestId, AccessEffect.Allow, AccessDomain.Features, AccessAction.Read | AccessAction.Write, side);
        (await PutAsync(guest, side, 25.62, "Edited")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await guest.DeleteAsync($"/api/v1/cave-entrances/{side}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        await world.EntryAsync(guestId, AccessEffect.Allow, AccessDomain.Features, AccessAction.Write, world.Cave);
        (await guest.DeleteAsync($"/api/v1/cave-entrances/{side}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task The_main_entrance_s_place_and_role_stay_with_the_cave()
    {
        await world.EntryAsync(guestId, AccessEffect.Allow, AccessDomain.Features, Everything, main);
        await world.EntryAsync(guestId, AccessEffect.Allow, AccessDomain.Features, Everything, side);

        // Its name is the entrance's own.
        (await PutAsync(guest, main, 25.6123, "Renamed", isMain: true)).StatusCode.ShouldBe(HttpStatusCode.OK);

        foreach (var refused in new[]
                 {
                     await PutAsync(guest, main, 25.7, "Moved", isMain: true),
                     await PutAsync(guest, main, 25.6123, "Raised", isMain: true, altitude: 900),
                     await PutAsync(guest, main, 25.6123, "Demoted"),
                     await PutAsync(guest, side, 25.62, "Promoted", isMain: true),
                     await guest.DeleteAsync($"/api/v1/cave-entrances/{main}"),
                     await guest.DeleteAsync($"/api/v1/features/{main}"),
                 })
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await CaveDenyWorld.CodeAsync(refused)).ShouldBe(CaveWriteRequired);
        }

        (await MainRoleAsync()).ShouldBe((main, 25.6123));
        (await NameAsync(main)).ShouldBe("Renamed");

        // With the cave as well, all of it.
        await world.EntryAsync(guestId, AccessEffect.Allow, AccessDomain.Features, AccessAction.Read | AccessAction.Write, world.Cave);
        (await PutAsync(guest, side, 25.62, "Promoted", isMain: true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await MainRoleAsync()).ShouldBe((side, 25.62));
        (await guest.DeleteAsync($"/api/v1/cave-entrances/{side}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    // ---- lists ------------------------------------------------------------------------------------

    [Fact]
    public async Task The_cave_s_list_leaves_out_an_entrance_refused_to_the_reader_and_says_what_each_reader_may_do()
    {
        (await ListAsync(bystander)).ShouldBe([(main, true, true), (side, true, true), (other, true, true)]);
        (await ListAsync(guest)).ShouldBe([(main, false, false), (side, false, false), (other, false, false)]);

        await world.DenyAsync(bystanderId, main);
        await world.DenyAsync(bystanderId, side, AccessAction.Write);
        await world.EntryAsync(guestId, AccessEffect.Allow, AccessDomain.Features, Everything, main);
        await world.EntryAsync(guestId, AccessEffect.Allow, AccessDomain.Features, Everything, side);

        (await ListAsync(bystander)).ShouldBe([(side, false, false), (other, true, true)]);
        (await ListAsync(guest)).ShouldBe([(main, true, false), (side, true, true), (other, false, false)]);
        (await ListAsync(clubmate)).ShouldBe([(main, false, false), (side, false, false), (other, false, false)]);

        // The cave's page names its main entrance by the same rule, and the figures count by it.
        (await MainOnThePageAsync(bystander)).ShouldBeNull();
        (await MainOnThePageAsync(guest)).ShouldBe(main);
    }

    // ---- the uniform address and the list of deleted features ----------------------------------------

    [Fact]
    public async Task The_uniform_address_and_the_restore_of_a_deleted_entrance_ask_the_same_rule()
    {
        await world.EntryAsync(guestId, AccessEffect.Allow, AccessDomain.Features, Everything, side);
        await world.DenyAsync(world.OwnerId, side, AccessAction.Delete);
        await world.DenyAsync(bystanderId, side, AccessAction.Delete);

        (await world.Owner.DeleteAsync($"/api/v1/features/{side}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await guest.DeleteAsync($"/api/v1/features/{other}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await guest.DeleteAsync($"/api/v1/features/{side}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // The bystander edits the cave, which put any deleted entrance of it back before.
        (await bystander.PostAsync($"/api/v1/features/{side}/restore", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await DeletedIdsAsync(bystander)).ShouldNotContain(side);
        (await DeletedIdsAsync(guest)).ShouldContain(side);
        (await guest.PostAsync($"/api/v1/features/{side}/restore", null)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await world.Owner.DeleteAsync($"/api/v1/features/{other}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await bystander.PostAsync($"/api/v1/features/{other}/restore", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---- a phone ----------------------------------------------------------------------------------

    [Fact]
    public async Task A_phone_is_held_to_the_rule_on_the_entrance_and_to_the_cave_for_the_main_one()
    {
        await world.EntryAsync(guestId, AccessEffect.Allow, AccessDomain.Features, Everything, main);
        await world.EntryAsync(guestId, AccessEffect.Allow, AccessDomain.Features, Everything, side);
        await world.DenyAsync(bystanderId, side, AccessAction.Write);
        var guestSet = await SetAsync(guest);
        var editorSet = await SetAsync(bystander);

        // Refused on the one entrance, removing included; the one beside it is theirs as before.
        var answer = await UploadAsync(bystander, editorSet, await RowAsync(side, 25.62, "Phone"), await RowAsync(other, 25.631, "Phone"));
        Row(answer, side).ShouldBe(("rejected", "sync.row_forbidden"));
        Row(answer, other).ShouldBe(("updated", null));

        // Whoever may not edit an entrance does not remove it either, its owner included.
        var ownerSet = await SetAsync(world.Owner);
        await world.DenyAsync(world.OwnerId, side, AccessAction.Write);
        Row(await UploadAsync(world.Owner, ownerSet, await RemovalAsync(side)), side).ShouldBe(("rejected", "sync.row_delete_forbidden"));
        Row(await UploadAsync(world.Owner, ownerSet, await RemovalAsync(other)), other).ShouldBe(("deleted", null));

        // Holding the entrance alone: a whole row sent back with a new name is a rename, for the
        // main one too, and moving the main one or taking its role is the cave's.
        answer = await UploadAsync(guest, guestSet, await RowAsync(main, 25.6123, "Phone name"), await RowAsync(side, 25.625, "Moved side"));
        Row(answer, main).ShouldBe(("updated", null));
        Row(answer, side).ShouldBe(("updated", null));
        (await NameAsync(main)).ShouldBe("Phone name");
        (await PointAsync(side)).X.ShouldBe(25.625, 1e-9);

        answer = await UploadAsync(guest, guestSet, await RowAsync(main, 25.7, "Elsewhere"), await RowAsync(side, 25.625, "Main now", isMain: true));
        Row(answer, main).ShouldBe(("rejected", "sync.location_forbidden"));
        Row(answer, side).ShouldBe(("rejected", "sync.location_forbidden"));
        Row(await UploadAsync(guest, guestSet, await RemovalAsync(main)), main).ShouldBe(("rejected", "sync.row_delete_forbidden"));
        (await MainRoleAsync()).ShouldBe((main, 25.6123));

        // Without a rule nothing changed: the editor still moves the main entrance from a phone.
        Row(await UploadAsync(bystander, editorSet, await RowAsync(main, 25.66, "Moved")), main).ShouldBe(("updated", null));
        (await MainRoleAsync()).ShouldBe((main, 25.66));
    }

    [Fact]
    public async Task Undoing_a_phone_s_upload_leaves_an_entrance_whose_rule_keeps_the_undoer_off()
    {
        var set = await SetAsync(bystander);
        var made = Guid.CreateVersion7();
        var kept = Guid.CreateVersion7();
        var batch = await UploadAsync(
            bystander, set,
            await RowAsync(side, 25.62, "Phone side"),
            await RowAsync(other, 25.63, "Phone other"),
            NewRow(made, 25.71),
            NewRow(kept, 25.72));
        await world.DenyAsync(bystanderId, side, AccessAction.Write);
        await world.DenyAsync(bystanderId, kept, AccessAction.Delete);

        var undone = await CaveDenyWorld.ReadJsonAsync(await bystander.PostAsJsonAsync(
            $"/api/v1/import-batches/{batch.GetProperty("importBatchId").GetGuid()}/revert", new { }));
        var lines = undone.GetProperty("items").EnumerateArray().ToDictionary(
            l => l.GetProperty("featureId").GetGuid(),
            l => (l.GetProperty("outcome").GetString(), l.GetProperty("reason").GetString()));
        lines[side].ShouldBe(("not_undone", "forbidden"));
        lines[kept].ShouldBe(("not_undone", "forbidden"));
        lines[other].ShouldBe(("undone", null));
        lines[made].ShouldBe(("undone", null));
        (await NameAsync(side)).ShouldBe("Phone side");
        (await NameAsync(other)).ShouldBe("Other");
        (await LiveAsync(kept)).ShouldBeTrue();
        (await LiveAsync(made)).ShouldBeFalse();
    }

    [Fact]
    public async Task Undoing_with_the_entrance_alone_puts_its_name_back_and_not_where_the_cave_stands()
    {
        var set = await SetAsync(bystander);
        var batch = await UploadAsync(bystander, set, await RowAsync(main, 25.66, "Phone main"));

        // Since then the cave has been refused to them and the entrance left.
        await world.DenyAsync(bystanderId, world.Cave);
        await world.EntryAsync(bystanderId, AccessEffect.Allow, AccessDomain.Features, Everything, main);
        var undone = await CaveDenyWorld.ReadJsonAsync(await bystander.PostAsJsonAsync(
            $"/api/v1/import-batches/{batch.GetProperty("importBatchId").GetGuid()}/revert", new { }));
        var line = undone.GetProperty("items").EnumerateArray().Single();
        line.GetProperty("outcome").GetString().ShouldBe("partly");
        line.GetProperty("applied").EnumerateArray().Select(f => f.GetString()).ShouldContain("Name");
        line.GetProperty("skipped").EnumerateArray()
            .Select(s => (s.GetProperty("field").GetString(), s.GetProperty("reason").GetString()))
            .ShouldContain(("Geom", "forbidden"));
        (await MainRoleAsync()).ShouldBe((main, 25.66));
    }

    // ---- a photograph and a file import -------------------------------------------------------------

    [Fact]
    public async Task A_photograph_places_an_entrance_for_whoever_the_rule_on_it_allows()
    {
        var onSide = await PlacedPhotoAsync(side);
        var onMain = await PlacedPhotoAsync(main);
        Task<HttpResponseMessage> PlaceAsync(HttpClient client, Guid entrance, Guid file) =>
            client.PostAsJsonAsync($"/api/v1/features/{entrance}/position-from-photo", new { fileId = file });

        (await PlaceAsync(guest, side, onSide)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await world.EntryAsync(guestId, AccessEffect.Allow, AccessDomain.Features, Everything, side);
        await world.EntryAsync(guestId, AccessEffect.Allow, AccessDomain.Features, Everything, main);
        (await PlaceAsync(guest, side, onSide)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PointAsync(side)).X.ShouldBe(25.68, 1e-9);

        var refused = await PlaceAsync(guest, main, onMain);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await CaveDenyWorld.CodeAsync(refused)).ShouldBe(CaveWriteRequired);

        await world.DenyAsync(bystanderId, side, AccessAction.Write);
        (await PlaceAsync(bystander, side, onSide)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PlaceAsync(bystander, main, onMain)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_file_import_is_not_undone_over_an_entrance_the_undoer_may_not_delete()
    {
        var batch = await world.DbAsync(async db =>
        {
            var made = new ImportBatch { ConfirmedByUserId = bystanderId };
            db.ImportBatches.Add(made);
            db.ImportBatchItems.Add(new ImportBatchItem { ImportBatchId = made.Id, FeatureId = side, Action = ImportDecisionAction.Create });
            await db.SaveChangesAsync();
            return made.Id;
        });
        await world.DenyAsync(bystanderId, side, AccessAction.Delete);

        var refused = await bystander.PostAsync($"/api/v1/import-batches/{batch}/revert", null);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await CaveDenyWorld.CodeAsync(refused)).ShouldBe("import_batch.entrance_kept");
        (await LiveAsync(side)).ShouldBeTrue();

        await world.DbAsync(db => db.AccessEntries.Where(e => e.ScopeFeatureId == side).ExecuteDeleteAsync());
        (await bystander.PostAsync($"/api/v1/import-batches/{batch}/revert", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await LiveAsync(side)).ShouldBeFalse();
    }

    // ---- helpers ------------------------------------------------------------------------------------

    private object Body(double lon, string name, bool isMain, double? altitude) => new
    {
        name,
        entranceTypeId = world.EntranceTypeId,
        isMain,
        geom = new { type = "Point", coordinates = new[] { lon, 45.6123 } },
        altitude,
        positionQuality = "gps",
    };

    private async Task<Guid> EntranceAsync(double lon, string name) => await CaveDenyWorld.CreatedIdAsync(
        await world.Owner.PostAsJsonAsync($"/api/v1/caves/{world.Cave}/entrances", Body(lon, name, isMain: false, altitude: null)));

    private Task<HttpResponseMessage> PutAsync(
        HttpClient client, Guid entrance, double lon, string name, bool isMain = false, double? altitude = null) =>
        client.PutAsJsonAsync($"/api/v1/cave-entrances/{entrance}", Body(lon, name, isMain, altitude));

    private Task ClubEntryAsync(AccessEffect effect, AccessAction actions, Guid feature) => world.DbAsync(async db =>
    {
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.CavingGroup,
            SubjectId = clubId,
            Effect = effect,
            Domain = AccessDomain.Features,
            Actions = actions,
            ScopeKind = AccessScopeKind.Object,
            ScopeFeatureId = feature,
        });
        await db.SaveChangesAsync();
    });

    private async Task<List<(Guid Id, bool Edit, bool Delete)>> ListAsync(HttpClient client) =>
    [
        .. (await CaveDenyWorld.ReadJsonAsync(await client.GetAsync($"/api/v1/caves/{world.Cave}/entrances")))
            .EnumerateArray()
            .Select(e => (e.GetProperty("id").GetGuid(), e.GetProperty("canEdit").GetBoolean(), e.GetProperty("canDelete").GetBoolean())),
    ];

    private async Task<Guid?> MainOnThePageAsync(HttpClient client)
    {
        var page = await CaveDenyWorld.ReadJsonAsync(await client.GetAsync($"/api/v1/caves/{world.Cave}/summary"));
        var entrance = page.GetProperty("mainEntrance");
        return entrance.ValueKind == JsonValueKind.Null ? null : entrance.GetProperty("id").GetGuid();
    }

    private static async Task<List<Guid>> DeletedIdsAsync(HttpClient client) =>
    [
        .. (await CaveDenyWorld.ReadJsonAsync(await client.GetAsync("/api/v1/features/deleted?pageSize=100")))
            .GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()),
    ];

    private async Task<Guid> SetAsync(HttpClient client) => await CaveDenyWorld.CreatedIdAsync(
        await client.PostAsJsonAsync("/api/v1/sync/sets/", new
        {
            name = $"Phone {world.Marker}",
            uploadVisibility = "private",
            rootFeatureIds = new[] { world.Cave },
            settings = new { },
        }));

    private async Task<object> RowAsync(Guid entrance, double lon, string name, bool isMain = false) => new
    {
        id = entrance,
        kind = "caveEntrance",
        parentId = world.Cave,
        baseRevision = await RevisionAsync(entrance),
        deleted = false,
        name,
        entranceTypeCode = "natural",
        isMain,
        geometry = new { type = "Point", coordinates = new[] { lon, 45.6123 } },
        positionQuality = "Gps",
    };

    private object NewRow(Guid id, double lon) => new
    {
        id,
        kind = "caveEntrance",
        parentId = world.Cave,
        deleted = false,
        name = "From the phone",
        entranceTypeCode = "natural",
        isMain = false,
        geometry = new { type = "Point", coordinates = new[] { lon, 45.6123 } },
        positionQuality = "Gps",
    };

    private async Task<object> RemovalAsync(Guid entrance) => new
    {
        id = entrance,
        kind = "caveEntrance",
        baseRevision = await RevisionAsync(entrance),
        deleted = true,
        isMain = false,
    };

    private static async Task<JsonElement> UploadAsync(HttpClient client, Guid set, params object[] rows) =>
        await CaveDenyWorld.ReadJsonAsync(await client.PostAsJsonAsync($"/api/v1/sync/sets/{set}/upload", new
        {
            batchId = Guid.CreateVersion7(),
            contractVersion = 1,
            rows,
        }));

    private static (string? Status, string? Code) Row(JsonElement answer, Guid id)
    {
        var row = answer.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == id);
        return (row.GetProperty("status").GetString(), row.TryGetProperty("code", out var code) ? code.GetString() : null);
    }

    /// <summary>A picture hung on the entrance, with a fix of its own a little way off.</summary>
    private async Task<Guid> PlacedPhotoAsync(Guid entrance)
    {
        var photo = await world.AttachedPhotoAsync(entrance);
        await world.DbAsync(db => db.StoredFiles.Where(f => f.Id == photo.FileId).ExecuteUpdateAsync(s => s
            .SetProperty(f => f.Geom, new Point(25.68, 45.68) { SRID = 4326 })));
        return photo.FileId;
    }

    private Task<DateTimeOffset> RevisionAsync(Guid id) =>
        world.DbAsync(db => db.Features.AsNoTracking().Where(f => f.Id == id).Select(f => f.UpdatedAt).SingleAsync());

    private Task<string?> NameAsync(Guid id) =>
        world.DbAsync(db => db.Features.AsNoTracking().Where(f => f.Id == id).Select(f => f.Name).SingleAsync());

    private Task<bool> LiveAsync(Guid id) => world.DbAsync(db => db.Features.AnyAsync(f => f.Id == id));

    private async Task<Point> PointAsync(Guid id) =>
        (Point)(await world.DbAsync(db => db.Features.AsNoTracking().Where(f => f.Id == id).Select(f => f.Geom).SingleAsync()))!;

    /// <summary>The cave's main entrance and the longitude the cave itself is drawn at.</summary>
    private async Task<(Guid Main, double Lon)> MainRoleAsync()
    {
        var holder = await world.DbAsync(db => db.CaveEntrances.AsNoTracking()
            .Where(e => e.CaveFeatureId == world.Cave && e.IsMain && db.Features.Any(f => f.Id == e.Id))
            .Select(e => e.Id).SingleAsync());
        return (holder, Math.Round((await PointAsync(world.Cave)).X, 9));
    }

    public ValueTask DisposeAsync()
    {
        guest?.Dispose();
        clubmate?.Dispose();
        bystander?.Dispose();
        world?.Dispose();
        return ValueTask.CompletedTask;
    }
}
