// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Expeditions;
using SilexGis.Infrastructure.Identity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The roster of people over real HTTP: the two-tier contact disclosure rule (linked
/// cavers follow their account's own settings, account-less cavers are roster-keeper
/// business, remarks always are), merge as the remedy for duplicates that trip history
/// pins in place, and the invariant the people model exists to hold — an account-less
/// caver's presence changes no authorization decision anywhere.
/// </summary>
public sealed class CaverRosterTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private string suffix = null!;

    private HttpClient keeper = null!;   // Manager role → Caving Group Managers → roster keeper
    private HttpClient editor = null!;   // Editor role — content rights are NOT roster rights
    private HttpClient viewer = null!;   // regular account (All Users only)
    private HttpClient admin = null!;
    private Guid keeperId;
    private Guid editorId;
    private Guid viewerId;

    public CaverRosterTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    public async ValueTask InitializeAsync()
    {
        suffix = Guid.NewGuid().ToString("N")[..8];
        keeperId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Manager, $"ros-keep-{suffix}@t.local");
        editorId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"ros-edit-{suffix}@t.local");
        viewerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"ros-view-{suffix}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"ros-adm-{suffix}@t.local");

        keeper = await AuthHelper.BearerClientAsync(factory, $"ros-keep-{suffix}@t.local");
        editor = await AuthHelper.BearerClientAsync(factory, $"ros-edit-{suffix}@t.local");
        viewer = await AuthHelper.BearerClientAsync(factory, $"ros-view-{suffix}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"ros-adm-{suffix}@t.local");
    }

    /// <summary>
    /// The roster's name search reads what is typed literally: a "%" is a percent sign the name
    /// must hold, not a wildcard that finds every name around it.
    /// </summary>
    [Fact]
    public async Task A_percent_sign_in_the_roster_search_matches_only_a_name_that_has_one()
    {
        var withSign = await CreateCaverAsync($"Pct 50% {suffix}");
        await CreateCaverAsync($"Pct 500 {suffix}");

        var response = await keeper.GetAsync($"/api/v1/cavers/?search={Uri.EscapeDataString($"50% {suffix}")}");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        JsonDocument.Parse(payload).RootElement.EnumerateArray()
            .Select(c => c.GetProperty("id").GetGuid()).ShouldBe([withSign]);
    }

    // ---- the disclosure matrix ----

    [Fact]
    public async Task An_account_less_cavers_contact_is_roster_keeper_business_only()
    {
        var caverId = await CreateCaverAsync(
            $"Maria Beles {suffix}", email: "maria@village.example", phone: "+40 700 000 001",
            notes: "prefers morning trips");

        // The keeper reads everything they wrote.
        var mine = await GetCaverAsync(keeper, caverId);
        mine.GetProperty("email").GetString().ShouldBe("maria@village.example");
        mine.GetProperty("phone").GetString().ShouldBe("+40 700 000 001");
        mine.GetProperty("notes").GetString().ShouldBe("prefers morning trips");

        // Any signed-in caller reads the name — a club member list has always been
        // readable — but nobody consented to contact disclosure on this person's behalf,
        // so a regular account and even a content Editor get nulls.
        foreach (var client in new[] { viewer, editor })
        {
            var theirs = await GetCaverAsync(client, caverId);
            theirs.GetProperty("name").GetString().ShouldStartWith("Maria Beles");
            theirs.GetProperty("email").ValueKind.ShouldBe(JsonValueKind.Null);
            theirs.GetProperty("phone").ValueKind.ShouldBe(JsonValueKind.Null);
            theirs.GetProperty("notes").ValueKind.ShouldBe(JsonValueKind.Null);
        }

        // Never served anonymously — not the contact, not even the name.
        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync($"/api/v1/cavers/{caverId}"))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    /// <summary>
    /// The contact line on a roster entry is taken as written, whatever it looks like.
    /// </summary>
    /// <remarks>
    /// It is a note the keeper holds about somebody who may well have no account here, and nothing
    /// is ever sent to it — mail goes to an account's own address. So the only thing a format rule
    /// could do is refuse what the keeper meant to write down: an address with a comment beside it,
    /// two of them, a line saying where to ask instead. The empty field is asserted alongside
    /// because it is the one every form sends and the one a format check refuses most easily.
    /// </remarks>
    [Fact]
    public async Task A_roster_contact_is_written_down_as_given_and_not_checked_for_shape()
    {
        var caverId = await CreateCaverAsync($"Ilie Roman {suffix}", email: "ask Vasile at the hut");
        (await GetCaverAsync(keeper, caverId))
            .GetProperty("email").GetString().ShouldBe("ask Vasile at the hut");

        var blank = await keeper.PostAsJsonAsync(
            "/api/v1/cavers/", new { fullName = $"Ana Blank {suffix}", email = "", phone = "", notes = "" });
        blank.StatusCode.ShouldBe(HttpStatusCode.Created, await blank.Content.ReadAsStringAsync());

        // Length is still a cap, because a column has one.
        var overlong = await keeper.PostAsJsonAsync(
            "/api/v1/cavers/", new { fullName = $"Long Mail {suffix}", email = new string('x', 321) });
        overlong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_linked_cavers_contact_follows_the_account_holders_own_settings()
    {
        // The subject shares their phone with any signed-in user and keeps the email
        // private. The roster must serve exactly what the profile would.
        //
        // The number is a credential and the profile save has no field for it, so it arrives the
        // only way it can: already verified. What is under test is who may read it.
        var phoneNumber = await ConfirmViewerPhoneAsync();
        (await viewer.PutAsJsonAsync("/api/v1/me", new
        {
            firstName = (string?)null,
            lastName = (string?)null,
            displayName = $"Vio {suffix}",
            bio = (string?)null,
            cavingClub = (string?)null,
            locale = "en",
            visibility = new
            {
                realName = "private",
                bio = "private",
                email = "private",
                phone = "authenticated",
                cavingClub = "private",
                address = "private",
                addressPoint = "private",
            },
        })).StatusCode.ShouldBe(HttpStatusCode.OK);

        // A roster keeper once typed contact details onto the row; after linking, those
        // columns must never be served for a linked person — the roster is not a side
        // channel around the account's choices, not even for the keeper who wrote them.
        Guid caverId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var caver = await db.Cavers.SingleAsync(c => c.UserId == viewerId);
            caver.Email = "stale-roster@keeper.example";
            caver.Phone = "+40 799 999 999";
            await db.SaveChangesAsync();
            caverId = caver.Id;
        }

        foreach (var (client, who) in new[] { (keeper, "keeper"), (editor, "editor") })
        {
            var row = await GetCaverAsync(client, caverId);
            row.GetProperty("phone").GetString().ShouldBe(phoneNumber, who);
            row.GetProperty("email").ValueKind.ShouldBe(JsonValueKind.Null, who);
        }

        // The subject reads their own contact in full through the self relation.
        var self = await GetCaverAsync(viewer, caverId);
        self.GetProperty("email").GetString().ShouldBe($"ros-view-{suffix}@t.local");
        self.GetProperty("phone").GetString().ShouldBe(phoneNumber);
    }

    /// <summary>
    /// Gives the subject a confirmed sign-in number, which is the only kind there is. Unique per
    /// account because one number reaches exactly one account, and the tests of this class
    /// share one database.
    /// </summary>
    private async Task<string> ConfirmViewerPhoneAsync()
    {
        using var scope = factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<SilexGisUser>>();
        var user = await userManager.FindByIdAsync(viewerId.ToString());
        var number = "+4" + ((uint)viewerId.GetHashCode())
            .ToString("D10", System.Globalization.CultureInfo.InvariantCulture);
        user!.PhoneNumber = number;
        user.PhoneNumberConfirmed = true;
        (await userManager.UpdateAsync(user)).Succeeded.ShouldBeTrue();
        return number;
    }

    [Fact]
    public async Task Roster_writes_are_roster_keeper_business_and_self_edit_never_touches_notes()
    {
        var caverId = await CreateCaverAsync($"Edit Target {suffix}");

        // Content rights are not roster rights: a Viewer cannot create, and neither the
        // Viewer nor an Editor may edit somebody else's entry, link accounts or merge.
        (await viewer.PostAsJsonAsync("/api/v1/cavers/", new { fullName = "Nope" }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await editor.PutAsJsonAsync($"/api/v1/cavers/{caverId}", new { fullName = "Hijacked" }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.PostAsJsonAsync($"/api/v1/cavers/{caverId}/account-link", new { userId = viewerId }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.PostAsJsonAsync($"/api/v1/cavers/{caverId}/merge", new { sourceCaverId = Guid.NewGuid() }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Editing your own entry is allowed — it is your name on trips — but remarks are
        // written about a person, not by them, so a self-edit cannot rewrite the notes.
        Guid ownCaverId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var own = await db.Cavers.SingleAsync(c => c.UserId == editorId);
            own.Notes = "kept by the roster";
            await db.SaveChangesAsync();
            ownCaverId = own.Id;
        }

        (await editor.PutAsJsonAsync($"/api/v1/cavers/{ownCaverId}", new
        {
            fullName = $"Radu Editor {suffix}",
            notes = "self-praise",
        })).StatusCode.ShouldBe(HttpStatusCode.OK);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var own = await db.Cavers.AsNoTracking().SingleAsync(c => c.Id == ownCaverId);
            own.FullName.ShouldBe($"Radu Editor {suffix}");
            own.Notes.ShouldBe("kept by the roster");
        }
    }

    // ---- merge: the remedy the RESTRICT points at ----

    /// <summary>
    /// A phone user linked to the duplicate is linked to the survivor afterwards, under the same
    /// source, and deleting a person leaves their phone users unlinked rather than gone.
    /// </summary>
    [Fact]
    public async Task Merging_moves_phone_users_to_the_survivor_and_deleting_unlinks_them()
    {
        var survivorId = await CreateCaverAsync($"Phone Survivor {suffix}");
        var duplicateId = await CreateCaverAsync($"Phone Duplicate {suffix}");
        var leavingId = await CreateCaverAsync($"Phone Leaving {suffix}");
        var onDuplicate = Guid.CreateVersion7();
        var onLeaving = Guid.CreateVersion7();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.DevicePersons.AddRange(
                new DevicePerson { DeviceUserId = onDuplicate, Username = "dup", CaverId = duplicateId, LinkSource = DevicePersonLinkSource.Administrator },
                new DevicePerson { DeviceUserId = onLeaving, Username = "leaving", CaverId = leavingId, LinkSource = DevicePersonLinkSource.Device });
            await db.SaveChangesAsync();
        }

        var merged = await keeper.PostAsJsonAsync($"/api/v1/cavers/{survivorId}/merge", new { sourceCaverId = duplicateId });
        merged.StatusCode.ShouldBe(HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());
        (await admin.DeleteAsync($"/api/v1/cavers/{leavingId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var moved = await db.DevicePersons.AsNoTracking().SingleAsync(p => p.DeviceUserId == onDuplicate);
            moved.CaverId.ShouldBe(survivorId);
            moved.LinkSource.ShouldBe(DevicePersonLinkSource.Administrator);
            var unlinked = await db.DevicePersons.AsNoTracking().SingleAsync(p => p.DeviceUserId == onLeaving);
            unlinked.CaverId.ShouldBeNull();
        }
    }

    /// <summary>
    /// The refusal names the trips the caller may read and says of everything else only that
    /// there is something: a trip they may not read and a deleted trip are neither named nor
    /// counted. Somebody who reads every trip is named the hidden one — so its absence above is
    /// the rule and not an empty answer — and a person held by nothing out of sight gets a
    /// refusal that says so.
    /// </summary>
    [Fact]
    public async Task The_refusal_names_the_trips_the_caller_may_read_and_only_says_that_others_exist()
    {
        var open = await CreateTripWithGuestAsync(editor, $"Held Guest {suffix}", visibility: "authenticated");
        Guid guestId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            guestId = await db.Cavers.Where(c => c.FullName == $"Held Guest {suffix}").Select(c => c.Id).SingleAsync();
        }

        var hidden = await CreateTripNamingAsync(editor, guestId, null, "private");
        var deleted = await CreateTripNamingAsync(editor, guestId, null, "authenticated");
        (await editor.DeleteAsync($"/api/v1/trip-logs/{deleted}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        // A second person, named on the open trip and nowhere else.
        var plainId = await CreateCaverAsync($"Plainly Held {suffix}");
        var alsoOpen = await CreateTripNamingAsync(editor, plainId, null, "authenticated");

        // Somebody who may delete people and holds no rule over trips: an ordinary account with
        // one rule over the roster. They read a trip open to every signed-in account and do not
        // read a private one.
        var rulesId = await CreatePermissionGroupAsync($"Roster Only {suffix}");
        (await admin.PostAsJsonAsync($"/api/v1/permission-groups/{rulesId}/members", new
        {
            memberKind = "user",
            memberId = viewerId,
        })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await admin.PutAsJsonAsync($"/api/v1/permission-groups/{rulesId}/entries", new
        {
            entries = new[]
            {
                new { effect = "allow", domain = "cavers", actions = "read, delete", scopeKind = "all" },
            },
        })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await viewer.GetAsync($"/api/v1/trip-logs/{open}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await viewer.GetAsync($"/api/v1/trip-logs/{hidden}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var refused = await viewer.DeleteAsync($"/api/v1/cavers/{guestId}");
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await refused.Content.ReadAsStringAsync());
        var text = await refused.Content.ReadAsStringAsync();
        var problem = JsonDocument.Parse(text).RootElement;
        problem.GetProperty("code").GetString().ShouldBe("caver.referenced_by_trips");
        var named = problem.GetProperty("trips").EnumerateArray().ToList().ShouldHaveSingleItem();
        named.GetProperty("id").GetGuid().ShouldBe(open);
        named.GetProperty("title").GetString()!.ShouldStartWith("Roster Trip ");
        named.GetProperty("tripDate").GetString().ShouldBe("2026-05-01");
        named.GetProperty("onRoster").GetBoolean().ShouldBeTrue();
        named.GetProperty("reports").GetInt32().ShouldBe(0);
        named.GetProperty("reportsRemovable").GetBoolean().ShouldBeFalse();
        problem.GetProperty("heldElsewhere").GetBoolean().ShouldBeTrue();
        text.ShouldNotContain(hidden.ToString());
        text.ShouldNotContain(deleted.ToString());

        // The full administrator reads the private trip and is named it; a deleted trip is named
        // to nobody, and is what "something else" still means for them.
        var all = await admin.DeleteAsync($"/api/v1/cavers/{guestId}");
        all.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var everything = JsonDocument.Parse(await all.Content.ReadAsStringAsync()).RootElement;
        everything.GetProperty("trips").EnumerateArray().Select(t => t.GetProperty("id").GetGuid())
            .ShouldBe([open, hidden], ignoreOrder: true);
        everything.GetProperty("heldElsewhere").GetBoolean().ShouldBeTrue();

        // Nothing out of sight: the same caller is told so.
        var plain = await viewer.DeleteAsync($"/api/v1/cavers/{plainId}");
        plain.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var plainly = JsonDocument.Parse(await plain.Content.ReadAsStringAsync()).RootElement;
        plainly.GetProperty("trips").EnumerateArray().ToList().ShouldHaveSingleItem()
            .GetProperty("id").GetGuid().ShouldBe(alsoOpen);
        plainly.GetProperty("heldElsewhere").GetBoolean().ShouldBeFalse();
    }

    /// <summary>
    /// A stay at a camp is refused exactly as it was: its own code, and neither of the members
    /// the refusal over trips carries.
    /// </summary>
    [Fact]
    public async Task The_refusal_over_a_camp_names_and_counts_nothing()
    {
        var personId = await CreateCaverAsync($"Camp Only {suffix}");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var camp = NewCamp(db, $"Quiet Camp {suffix}");
            db.ExpeditionRoster.Add(new ExpeditionRosterEntry
            {
                ExpeditionId = camp.Id,
                CaverId = personId,
                RoleId = await RoleIdAsync(db, "cook"),
                FromDate = new DateOnly(2026, 7, 18),
                ToDate = new DateOnly(2026, 8, 1),
            });
            await db.SaveChangesAsync();
        }

        var refused = await admin.DeleteAsync($"/api/v1/cavers/{personId}");
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;
        problem.GetProperty("code").GetString().ShouldBe("caver.referenced_by_expeditions");
        problem.TryGetProperty("trips", out _).ShouldBeFalse();
        problem.TryGetProperty("heldElsewhere", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Trip_history_blocks_deletion_and_merge_is_the_remedy()
    {
        // A trip author names a guest — the guest becomes a roster row (no account).
        var tripId = await CreateTripWithGuestAsync(editor, $"Dup Guest {suffix}");
        Guid guestId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            guestId = await db.Cavers.Where(c => c.FullName == $"Dup Guest {suffix}")
                .Select(c => c.Id).SingleAsync();
        }

        // Somebody enters the same person a second time, with contact details and a club.
        var duplicateId = await CreateCaverAsync(
            $"Dup Guest {suffix} (2)", email: "dup@village.example");
        var groupId = await CreateCavingGroupAsync(keeper, $"Merge Club {suffix}");
        (await keeper.PostAsJsonAsync($"/api/v1/caving-groups/{groupId}/members", new
        {
            caverId = duplicateId,
            role = "member",
        })).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Deleting the person named on the trip is refused with the remedy in the answer —
        // even for a full administrator, because the refusal is about history, not rights.
        var refused = await admin.DeleteAsync($"/api/v1/cavers/{guestId}");
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).ShouldContain("caver.referenced_by_trips");

        // The merge folds the duplicate in: contact and membership move, the source dies.
        var merged = await keeper.PostAsJsonAsync($"/api/v1/cavers/{guestId}/merge", new
        {
            sourceCaverId = duplicateId,
        });
        merged.StatusCode.ShouldBe(HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());

        var survivor = await GetCaverAsync(keeper, guestId);
        survivor.GetProperty("email").GetString().ShouldBe("dup@village.example");
        survivor.GetProperty("cavingGroups").EnumerateArray()
            .Select(g => g.GetProperty("cavingGroupId").GetGuid()).ShouldContain(groupId);
        (await keeper.GetAsync($"/api/v1/cavers/{duplicateId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // The trip still names the survivor — history never lost the person.
        var trip = await editor.GetFromJsonAsync<JsonElement>($"/api/v1/trip-logs/{tripId}");
        trip.GetProperty("participants").EnumerateArray()
            .Select(p => p.GetProperty("caverId").GetGuid()).ShouldContain(guestId);
    }

    /// <summary>
    /// A merge folds one person's rows onto another's, and a trip's roster is unique on the trip,
    /// the role and the person together. So the fold has to be decided per role: the duplicate row
    /// for a job the survivor already did on that trip goes, because keeping it would collide, and
    /// the row for a job the survivor did not do is kept, because dropping it would quietly erase
    /// that somebody led the trip.
    /// </summary>
    [Fact]
    public async Task Merging_two_entries_for_one_person_keeps_every_job_and_collapses_only_the_repeats()
    {
        var tripId = await CreateTripWithGuestAsync(editor, $"Two Jobs {suffix}");
        var duplicateId = await CreateCaverAsync($"Two Jobs {suffix} (2)");

        Guid survivorId;
        long leaderRoleId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            survivorId = await db.Cavers.Where(c => c.FullName == $"Two Jobs {suffix}")
                .Select(c => c.Id).SingleAsync();
            var participantRoleId = await db.TripParticipantRoles
                .Where(r => r.Code == "participant").Select(r => r.Id).SingleAsync();
            leaderRoleId = await db.TripParticipantRoles
                .Where(r => r.Code == "leader").Select(r => r.Id).SingleAsync();

            // The duplicate entry is on the same trip twice: once for the job the survivor is
            // already recorded doing, once for a job nobody else on the trip holds.
            db.TripLogParticipants.Add(new TripLogParticipant
            {
                TripLogId = tripId,
                RoleId = participantRoleId,
                CaverId = duplicateId,
            });
            db.TripLogParticipants.Add(new TripLogParticipant
            {
                TripLogId = tripId,
                RoleId = leaderRoleId,
                CaverId = duplicateId,
            });
            await db.SaveChangesAsync();
        }

        var merged = await keeper.PostAsJsonAsync($"/api/v1/cavers/{survivorId}/merge", new
        {
            sourceCaverId = duplicateId,
        });
        merged.StatusCode.ShouldBe(HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var rows = await db.TripLogParticipants.AsNoTracking()
                .Where(p => p.TripLogId == tripId)
                .ToListAsync();

            rows.ShouldAllBe(p => p.CaverId == survivorId);
            // Two rows, not three and not one: the repeated attendance collapsed, the leading
            // survived, and one person doing two jobs on one trip is two rows by design.
            rows.Count.ShouldBe(2);
            rows.Count(p => p.RoleId == leaderRoleId).ShouldBe(1);
        }
    }

    /// <summary>
    /// Being asked about a trip is not being on one. Somebody who only ever said no left no
    /// history to protect, and a list that exists to be sent to half a club would otherwise make
    /// most of the directory permanent the first time anybody declined — so the delete guard is
    /// deliberately not extended to these rows and the answer goes with the person. Asserted
    /// beside the delete that is still refused, so a guard that stopped refusing anything at all
    /// would fail here rather than look more permissive.
    /// </summary>
    [Fact]
    public async Task Having_been_asked_about_a_trip_does_not_make_a_person_undeletable()
    {
        var tripId = await CreateTripWithGuestAsync(editor, $"Went {suffix}");
        var onlyAskedId = await CreateCaverAsync($"Only Asked {suffix}");

        Guid wentId;
        long answerId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            wentId = await db.Cavers.Where(c => c.FullName == $"Went {suffix}").Select(c => c.Id).SingleAsync();
            var answer = new TripInvitation
            {
                TripLogId = tripId,
                CaverId = onlyAskedId,
                Response = TripInvitationResponse.No,
                RespondedAt = DateTimeOffset.UtcNow,
            };
            db.TripInvitations.Add(answer);
            await db.SaveChangesAsync();
            answerId = answer.Id;
        }

        var refused = await admin.DeleteAsync($"/api/v1/cavers/{wentId}");
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).ShouldContain("caver.referenced_by_trips");

        (await admin.DeleteAsync($"/api/v1/cavers/{onlyAskedId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.TripInvitations.CountAsync(x => x.CaverId == onlyAskedId)).ShouldBe(0);

            // The answer went with the person, and the trip's history says so.
            (await db.AuditEntries.CountAsync(a => a.EntityType == nameof(TripInvitation)
                && a.EntityId == answerId.ToString()
                && a.Action == AuditActions.Deleted)).ShouldBe(1);
        }
    }

    /// <summary>
    /// A person holds one standing answer about one trip, so a merge cannot carry both entries'
    /// answers over the way it carries both entries' camp stays — two rows saying different things
    /// is exactly what that uniqueness exists to prevent. Where both answered the same trip the
    /// survivor's answer stands and the duplicate's goes; where only the duplicate answered, the
    /// answer follows the person rather than being dropped with the entry.
    /// </summary>
    [Fact]
    public async Task Merging_two_entries_leaves_one_answer_about_each_trip_and_it_is_the_survivor_s()
    {
        var bothId = await CreateTripWithGuestAsync(editor, $"Both Answered {suffix}");
        var onlyDuplicateId = await CreateTripWithGuestAsync(editor, $"Duplicate Answered {suffix}");
        var duplicateId = await CreateCaverAsync($"Both Answered {suffix} (2)");

        Guid survivorId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            survivorId = await db.Cavers.Where(c => c.FullName == $"Both Answered {suffix}")
                .Select(c => c.Id).SingleAsync();

            db.TripInvitations.Add(new TripInvitation
            {
                TripLogId = bothId,
                CaverId = survivorId,
                Response = TripInvitationResponse.Yes,
                Note = "deliberately recorded",
            });
            db.TripInvitations.Add(new TripInvitation
            {
                TripLogId = bothId,
                CaverId = duplicateId,
                Response = TripInvitationResponse.Maybe,
                Note = "half-remembered",
            });
            db.TripInvitations.Add(new TripInvitation
            {
                TripLogId = onlyDuplicateId,
                CaverId = duplicateId,
                Response = TripInvitationResponse.No,
            });
            await db.SaveChangesAsync();
        }

        var merged = await keeper.PostAsJsonAsync($"/api/v1/cavers/{survivorId}/merge", new
        {
            sourceCaverId = duplicateId,
        });
        merged.StatusCode.ShouldBe(HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var rows = await db.TripInvitations.AsNoTracking()
                .Where(x => x.TripLogId == bothId || x.TripLogId == onlyDuplicateId)
                .ToListAsync();

            rows.ShouldAllBe(x => x.CaverId == survivorId);
            rows.Count.ShouldBe(2);

            var contested = rows.Single(x => x.TripLogId == bothId);
            contested.Response.ShouldBe(TripInvitationResponse.Yes);
            contested.Note.ShouldBe("deliberately recorded");
            rows.Single(x => x.TripLogId == onlyDuplicateId).Response.ShouldBe(TripInvitationResponse.No);
        }
    }

    /// <summary>
    /// Being on a camp's roster blocks a delete for the same reason being on a trip does, and the
    /// refusal is asserted beside the delete it does not refuse: a guard that answered "no" to
    /// everything would pass a test that only checked the refusal.
    /// </summary>
    [Fact]
    public async Task A_stay_at_a_camp_blocks_deletion_the_way_a_trip_does()
    {
        var stayedId = await CreateCaverAsync($"Cooked All Fortnight {suffix}");
        var neverWentId = await CreateCaverAsync($"Never Went Anywhere {suffix}");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var camp = NewCamp(db, $"Delete Camp {suffix}");
            // Cooking is not a job underground, which is the whole reason the camp's roster is
            // its own table: this person is on no trip at all and must still block the delete.
            db.ExpeditionRoster.Add(new ExpeditionRosterEntry
            {
                ExpeditionId = camp.Id,
                CaverId = stayedId,
                RoleId = await RoleIdAsync(db, "cook"),
                FromDate = new DateOnly(2026, 7, 18),
                ToDate = new DateOnly(2026, 8, 1),
            });
            await db.SaveChangesAsync();
        }

        var refused = await admin.DeleteAsync($"/api/v1/cavers/{stayedId}");
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).ShouldContain("caver.referenced_by_expeditions");

        // The same request for somebody no record names goes through, so the refusal above is
        // about the stay and not about deleting people.
        (await admin.DeleteAsync($"/api/v1/cavers/{neverWentId}")).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);
    }

    /// <summary>
    /// A merge repoints every stay and drops none. The camp's roster has no uniqueness to collide
    /// with — overlapping stays are legal — so the survivor already having an overlapping stay on
    /// the same camp in the same role is not a collision to resolve but two rows to keep.
    /// </summary>
    [Fact]
    public async Task Merging_moves_every_stay_and_keeps_an_overlapping_one_beside_the_survivors()
    {
        var survivorId = await CreateCaverAsync($"Two Entries {suffix}");
        var duplicateId = await CreateCaverAsync($"Two Entries {suffix} (2)");

        Guid campId;
        long memberRoleId;
        long cookRoleId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var camp = NewCamp(db, $"Merge Camp {suffix}");
            campId = camp.Id;
            memberRoleId = await RoleIdAsync(db, ExpeditionRosterRoleSeeds.MemberCode);
            cookRoleId = await RoleIdAsync(db, "cook");

            // The survivor's own fortnight, and under the duplicate entry an overlapping stay in
            // the same role plus one in another role. Nothing here may be lost by the fold.
            db.ExpeditionRoster.AddRange(
                new ExpeditionRosterEntry
                {
                    ExpeditionId = campId,
                    CaverId = survivorId,
                    RoleId = memberRoleId,
                    FromDate = new DateOnly(2026, 7, 18),
                    ToDate = new DateOnly(2026, 8, 1),
                },
                new ExpeditionRosterEntry
                {
                    ExpeditionId = campId,
                    CaverId = duplicateId,
                    RoleId = memberRoleId,
                    FromDate = new DateOnly(2026, 7, 25),
                    ToDate = new DateOnly(2026, 7, 30),
                },
                new ExpeditionRosterEntry
                {
                    ExpeditionId = campId,
                    CaverId = duplicateId,
                    RoleId = cookRoleId,
                    FromDate = new DateOnly(2026, 7, 25),
                });
            await db.SaveChangesAsync();
        }

        var merged = await keeper.PostAsJsonAsync($"/api/v1/cavers/{survivorId}/merge", new
        {
            sourceCaverId = duplicateId,
        });
        merged.StatusCode.ShouldBe(HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var rows = await db.ExpeditionRoster.AsNoTracking()
                .Where(r => r.ExpeditionId == campId)
                .ToListAsync();

            rows.ShouldAllBe(r => r.CaverId == survivorId);
            // Three rows, not two: the overlapping stay in the same role survived the fold, because
            // two entries recording two fortnights is not evidence that they were one fortnight.
            rows.Count.ShouldBe(3);
            rows.Count(r => r.RoleId == memberRoleId).ShouldBe(2);
            rows.Count(r => r.RoleId == cookRoleId).ShouldBe(1);
            // And one person, however many rows and roles: a count of rows would report three.
            rows.Select(r => r.CaverId).Distinct().Count().ShouldBe(1);
        }
    }

    /// <summary>
    /// An answer written while its author's entry is being merged away makes the merge refuse as a
    /// named conflict and write nothing, instead of failing as an unhandled error.
    /// </summary>
    [Fact]
    public async Task A_merge_that_meets_a_changed_answer_is_refused_by_name_and_writes_nothing()
    {
        var survivorId = await CreateCaverAsync($"Race Survivor {suffix}");
        var duplicateId = await CreateCaverAsync($"Race Duplicate {suffix}");

        Guid tripId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var ownerUserId = await db.Users.Select(u => u.Id).FirstAsync();
            var trip = new TripLog
            {
                Title = $"Race trip {suffix}",
                TripDate = new DateOnly(2026, 6, 1),
                OwnerUserId = ownerUserId,
            };
            db.TripLogs.Add(trip);
            await db.SaveChangesAsync();
            tripId = trip.Id;
            db.TripInvitations.Add(new TripInvitation
            {
                TripLogId = tripId,
                CaverId = duplicateId,
                Response = TripInvitationResponse.Maybe,
            });
            await db.SaveChangesAsync();
        }

        var raced = await AnotherWriterFirst.SendAsync(
            factory,
            $"UPDATE trip_invitations SET response = 2, updated_at = updated_at + interval '1 second' "
            + $"WHERE trip_log_id = '{tripId}' AND caver_id = '{duplicateId}'",
            () => keeper.PostAsJsonAsync($"/api/v1/cavers/{survivorId}/merge", new
            {
                sourceCaverId = duplicateId,
            }));

        var payload = await raced.Content.ReadAsStringAsync();
        raced.StatusCode.ShouldBe(HttpStatusCode.Conflict, payload);
        payload.ShouldContain("caver.merge_raced");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.Cavers.AnyAsync(c => c.Id == duplicateId)).ShouldBeTrue();
            var answer = await db.TripInvitations.AsNoTracking().SingleAsync(x => x.TripLogId == tripId);
            answer.CaverId.ShouldBe(duplicateId);
        }

        // Repeated now that nothing is in flight, the merge goes through.
        (await keeper.PostAsJsonAsync($"/api/v1/cavers/{survivorId}/merge", new { sourceCaverId = duplicateId }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// A row that comes to name the duplicate while the merge is running is carried onto the person
    /// kept. Without a lock on both entries the merge reads the duplicate's rows before the other
    /// writer commits, and the removal of the duplicate then cascades the new row away while the
    /// merge still answers that it went through.
    /// </summary>
    [Fact]
    public async Task A_membership_added_to_the_duplicate_during_a_merge_lands_on_the_person_kept()
    {
        var survivorId = await CreateCaverAsync($"Lock Survivor {suffix}");
        var duplicateId = await CreateCaverAsync($"Lock Duplicate {suffix}");
        var groupId = await SeedCavingGroupAsync($"Merge race club {suffix}");

        var merged = await AnotherWriterFirst.SendAsync(
            factory,
            "INSERT INTO caving_group_memberships (caver_id, caving_group_id, role, created_at, updated_at) "
            + $"VALUES ('{duplicateId}', '{groupId}', 0, now(), now())",
            () => keeper.PostAsJsonAsync($"/api/v1/cavers/{survivorId}/merge", new { sourceCaverId = duplicateId }));

        merged.StatusCode.ShouldBe(HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await db.CavingGroupMemberships.AsNoTracking().Where(m => m.CavingGroupId == groupId)
            .Select(m => m.CaverId).ToListAsync()).ShouldBe([survivorId]);
    }

    [Fact]
    public async Task An_answer_given_by_the_duplicate_during_a_merge_lands_on_the_person_kept()
    {
        var survivorId = await CreateCaverAsync($"Answer Survivor {suffix}");
        var duplicateId = await CreateCaverAsync($"Answer Duplicate {suffix}");
        var tripId = await SeedTripAsync($"Answer race trip {suffix}");

        var merged = await AnotherWriterFirst.SendAsync(
            factory,
            "INSERT INTO trip_invitations (trip_log_id, caver_id, response, created_at, updated_at) "
            + $"VALUES ('{tripId}', '{duplicateId}', 1, now(), now())",
            () => keeper.PostAsJsonAsync($"/api/v1/cavers/{survivorId}/merge", new { sourceCaverId = duplicateId }));

        merged.StatusCode.ShouldBe(HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await db.TripInvitations.AsNoTracking().Where(x => x.TripLogId == tripId)
            .Select(x => x.CaverId).ToListAsync()).ShouldBe([survivorId]);
    }

    /// <summary>
    /// Folding two entries for one person keeps them on a list they are on: the kept entry's
    /// withdrawn invitation gives way to the duplicate's standing one, and to nothing less.
    /// </summary>
    [Fact]
    public async Task A_merge_keeps_a_standing_answer_over_a_withdrawn_one()
    {
        var survivorId = await CreateCaverAsync($"Withdrawn Survivor {suffix}");
        var duplicateId = await CreateCaverAsync($"Standing Duplicate {suffix}");
        var withdrawnTrip = await SeedTripAsync($"Withdrawn on one entry {suffix}");
        var bothTrip = await SeedTripAsync($"Withdrawn on both {suffix}");
        var when = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.TripInvitations.AddRange(
                new TripInvitation { TripLogId = withdrawnTrip, CaverId = survivorId, Response = TripInvitationResponse.No, WithdrawnAt = when },
                new TripInvitation { TripLogId = withdrawnTrip, CaverId = duplicateId, Response = TripInvitationResponse.Yes, RespondedAt = when, Note = "coming" },
                new TripInvitation { TripLogId = bothTrip, CaverId = survivorId, Response = TripInvitationResponse.No, WithdrawnAt = when },
                new TripInvitation { TripLogId = bothTrip, CaverId = duplicateId, Response = TripInvitationResponse.Yes, WithdrawnAt = when });
            await db.SaveChangesAsync();
        }

        var merged = await keeper.PostAsJsonAsync($"/api/v1/cavers/{survivorId}/merge", new { sourceCaverId = duplicateId });
        merged.StatusCode.ShouldBe(HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());

        using var after = factory.Services.CreateScope();
        var rows = await after.ServiceProvider.GetRequiredService<SilexGisDbContext>().TripInvitations.AsNoTracking()
            .Where(x => x.TripLogId == withdrawnTrip || x.TripLogId == bothTrip).ToListAsync();
        rows.ShouldAllBe(x => x.CaverId == survivorId);
        var standing = rows.Single(x => x.TripLogId == withdrawnTrip);
        standing.WithdrawnAt.ShouldBeNull();
        standing.Response.ShouldBe(TripInvitationResponse.Yes);
        standing.RespondedAt.ShouldBe(when);
        standing.Note.ShouldBe("coming");
        rows.Single(x => x.TripLogId == bothTrip).Response.ShouldBe(TripInvitationResponse.No);
    }

    /// <summary>
    /// A person put on a trip while their entry is being deleted is the reason the delete is
    /// refused, said as the refusal and not as a constraint violation.
    /// </summary>
    [Fact]
    public async Task A_delete_that_meets_a_roster_entry_added_meanwhile_is_refused_by_name()
    {
        var caverId = await CreateCaverAsync($"Delete Race {suffix}");
        var tripId = await SeedTripAsync($"Delete race trip {suffix}");

        var deleted = await AnotherWriterFirst.SendAsync(
            factory,
            "INSERT INTO trip_log_participants (trip_log_id, role_id, caver_id) "
            + $"VALUES ('{tripId}', (SELECT id FROM trip_participant_roles ORDER BY id LIMIT 1), '{caverId}')",
            () => admin.DeleteAsync($"/api/v1/cavers/{caverId}"));

        var payload = await deleted.Content.ReadAsStringAsync();
        deleted.StatusCode.ShouldBe(HttpStatusCode.BadRequest, payload);
        payload.ShouldContain("caver.referenced_by_trips");
    }

    private async Task<Guid> SeedCavingGroupAsync(string name)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var group = new CavingGroup { Name = name, Slug = Tag.Slugify(name) };
        db.CavingGroups.Add(group);
        await db.SaveChangesAsync();
        return group.Id;
    }

    private async Task<Guid> SeedTripAsync(string title)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var trip = new TripLog
        {
            Title = title,
            TripDate = new DateOnly(2026, 6, 1),
            OwnerUserId = await db.Users.Select(u => u.Id).FirstAsync(),
        };
        db.TripLogs.Add(trip);
        await db.SaveChangesAsync();
        return trip.Id;
    }

    [Fact]
    public async Task Two_accounts_are_two_people_and_refuse_to_merge()
    {
        Guid editorCaverId;
        Guid viewerCaverId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            editorCaverId = await db.Cavers.Where(c => c.UserId == editorId).Select(c => c.Id).SingleAsync();
            viewerCaverId = await db.Cavers.Where(c => c.UserId == viewerId).Select(c => c.Id).SingleAsync();
        }

        var response = await keeper.PostAsJsonAsync($"/api/v1/cavers/{editorCaverId}/merge", new
        {
            sourceCaverId = viewerCaverId,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain("caver.merge_two_accounts");
    }

    // ---- the X1 invariant ----

    [Fact]
    public async Task An_account_less_cavers_presence_changes_no_decision_anywhere()
    {
        // A club that is a trustee of a ruleset: members with accounts inherit through it.
        var groupId = await CreateCavingGroupAsync(keeper, $"X1 Club {suffix}");
        (await keeper.PostAsJsonAsync($"/api/v1/caving-groups/{groupId}/members", new
        {
            caverId = await RosterHelper.CaverIdForAsync(factory, editorId),
            role = "member",
        })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var rulesetId = await CreatePermissionGroupAsync($"X1 Rules {suffix}");
        (await admin.PostAsJsonAsync($"/api/v1/permission-groups/{rulesetId}/members", new
        {
            memberKind = "cavingGroup",
            memberId = groupId,
        })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await admin.PutAsJsonAsync($"/api/v1/permission-groups/{rulesetId}/entries", new
        {
            entries = new[]
            {
                new { effect = "allow", domain = "audit", actions = "read", scopeKind = "all" },
            },
        })).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();

        var before = await RosterHelper.AccessContextOfAsync(db, editorId);
        before.Entries.Select(e => e.EntryId).ShouldContain(
            await db.AccessEntries.Where(e => e.PermissionGroupId == rulesetId).Select(e => e.Id).SingleAsync());

        // Enroll a person who has never signed in — and never will.
        var accountlessId = await CreateCaverAsync($"X1 Ghost {suffix}");
        (await keeper.PostAsJsonAsync($"/api/v1/caving-groups/{groupId}/members", new
        {
            caverId = accountlessId,
            role = "member",
        })).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The linked member's context is bit-identical: same groups, same entries, same
        // full-admin answer. There is no path from a caver row to a decision.
        var after = await RosterHelper.AccessContextOfAsync(db, editorId);
        after.IsFullAdmin.ShouldBe(before.IsFullAdmin);
        after.CavingGroupIds.Order().ShouldBe(before.CavingGroupIds.Order());
        after.Entries.Select(e => e.EntryId).Order()
            .ShouldBe(before.Entries.Select(e => e.EntryId).Order());

        // And a grant to the club notifies exactly the members who exist as accounts —
        // the account-less member contributes no recipient, and no phantom row appears.
        var lastNotificationId = await db.Notifications.AsNoTracking()
            .MaxAsync(n => (long?)n.Id) ?? 0;
        var caveId = await CreateCaveAsync(editor, $"X1 Cave {suffix}");
        (await editor.PutAsJsonAsync($"/api/v1/objects/feature/{caveId}/access", new
        {
            entries = new[]
            {
                new
                {
                    subjectKind = "cavingGroup", subjectId = groupId, effect = "allow",
                    actions = "read", scopeKind = "object",
                },
            },
        })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var newRows = await db.Notifications.AsNoTracking()
            .Where(n => n.Id > lastNotificationId && n.Category == NotificationCategory.PermissionGranted)
            .ToListAsync();
        // The granter themselves is not notified; the keeper (creator-member) is the
        // only other linked member. One account-less member, zero extra messages.
        newRows.Select(n => n.RecipientUserId).ShouldBe([keeperId]);
    }

    // ---- the catalogue reads every account holds ----

    [Fact]
    public async Task A_regular_account_reads_the_catalogues_through_all_users()
    {
        // These reads used to be the absence of a rule; now they are the All Users seed.
        foreach (var url in new[]
        {
            "/api/v1/map-layers",
            "/api/v1/cave-types",
            "/api/v1/entrance-types",
            "/api/v1/feature-types",
            "/api/v1/tags",
            "/api/v1/caving-groups/",
            "/api/v1/cavers/",
        })
        {
            (await viewer.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.OK, url);
        }

        // And none of them is served anonymously — public read stays an endpoint-level
        // switch, and no such endpoint exists on these routes.
        using var anonymous = factory.CreateClient();
        foreach (var url in new[] { "/api/v1/map-layers", "/api/v1/tags", "/api/v1/cavers/" })
        {
            (await anonymous.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized, url);
        }
    }

    [Fact]
    public async Task A_merge_moves_the_duplicates_photograph_credits_to_the_person_kept()
    {
        var keptId = await CreateCaverAsync($"Credit kept {suffix}");
        var duplicateId = await CreateCaverAsync($"Credit duplicate {suffix}");
        Guid photoId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var photo = ConformanceSeeds.Photograph(db, $"Credited {suffix}", keeperId, Visibility.Public);
            db.PhotoDetails.Add(new PhotoDetails { DocumentId = photo.Id, PhotographerCaverId = duplicateId });
            await db.SaveChangesAsync();
            photoId = photo.Id;
        }

        var merged = await keeper.PostAsJsonAsync($"/api/v1/cavers/{keptId}/merge", new { sourceCaverId = duplicateId });
        merged.StatusCode.ShouldBe(HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.PhotoDetails.AsNoTracking().SingleAsync(p => p.DocumentId == photoId))
                .PhotographerCaverId.ShouldBe(keptId);
        }
    }

    // ---- helpers ----

    private async Task<Guid> CreateCaverAsync(
        string fullName, string? email = null, string? phone = null, string? notes = null)
    {
        var response = await keeper.PostAsJsonAsync("/api/v1/cavers/", new { fullName, email, phone, notes });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> GetCaverAsync(HttpClient client, Guid id)
    {
        var response = await client.GetAsync($"/api/v1/cavers/{id}");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return JsonDocument.Parse(payload).RootElement;
    }

    private static async Task<Guid> CreateCavingGroupAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/v1/caving-groups/", new
        {
            name,
            type = "cavingClub",
            description = (string?)null,
            website = (string?)null,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<Guid> CreatePermissionGroupAsync(string name)
    {
        var response = await admin.PostAsJsonAsync("/api/v1/permission-groups/", new
        {
            name,
            description = (string?)null,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<Guid> CreateTripWithGuestAsync(
        HttpClient author, string guestName, string visibility = "private") =>
        CreateTripNamingAsync(author, null, guestName, visibility);

    /// <summary>A trip whose roster names one person: one who exists, or a guest typed by name.</summary>
    private static async Task<Guid> CreateTripNamingAsync(
        HttpClient author, Guid? caverId, string? guestName, string visibility)
    {
        var response = await author.PostAsJsonAsync("/api/v1/trip-logs/", new
        {
            title = $"Roster Trip {Guid.NewGuid():N}"[..30],
            tripDate = "2026-05-01",
            caveIds = Array.Empty<Guid>(),
            participants = new[] { new { caverId, newCaverName = guestName } },
            visibility,
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    private Expedition NewCamp(SilexGisDbContext db, string name)
    {
        var camp = new Expedition
        {
            Name = name,
            StartDate = new DateOnly(2026, 7, 18),
            EndDate = new DateOnly(2026, 8, 1),
            OwnerUserId = keeperId,
        };
        db.Expeditions.Add(camp);
        return camp;
    }

    /// <summary>
    /// By code, the way every seeded vocabulary is reached here: the identity is an installation
    /// detail and the code is what ships.
    /// </summary>
    private static Task<long> RoleIdAsync(SilexGisDbContext db, string code) =>
        db.ExpeditionRosterRoles.Where(r => r.Code == code).Select(r => r.Id).SingleAsync();

    private async Task<Guid> CreateCaveAsync(HttpClient author, string name)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();

        var response = await author.PostAsJsonAsync("/api/v1/caves", new
        {
            name,
            caveTypeId,
            visibility = "private",
            explorationStatus = "Unknown",
            isShowCave = false,
        });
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
