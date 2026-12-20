// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ImageMagick;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain;
using SilexGis.Domain.Filters;
using SilexGis.Domain.Notifications;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The account holder's own settings end to end: profile and per-field visibility, addresses
/// with an optional map point, the avatar, interface and notification preferences, the account
/// data export, and the credential changes.
/// </summary>
public sealed class AccountSettingsTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;
    private readonly string connectionString;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];

    private HttpClient me = null!;
    private HttpClient other = null!;
    private Guid myId;

    public AccountSettingsTests(PostgresFixture postgres)
    {
        connectionString = postgres.ConnectionString;
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-account-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(postgres.ConnectionString, new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
        });
    }

    public async ValueTask InitializeAsync()
    {
        myId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, MyEmail);
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, OtherEmail);

        me = await AuthHelper.BearerClientAsync(factory, MyEmail);
        other = await AuthHelper.BearerClientAsync(factory, OtherEmail);
    }

    private string MyEmail => $"acct-me-{suffix}@t.local";

    private string OtherEmail => $"acct-other-{suffix}@t.local";

    [Fact]
    public async Task Profile_requires_authentication()
    {
        using var anonymous = factory.CreateClient();

        (await anonymous.GetAsync("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync("/api/v1/members")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_fresh_account_keeps_every_field_private()
    {
        var profile = await GetMeAsync(me);

        var visibility = profile.GetProperty("visibility");
        foreach (var field in new[] { "realName", "bio", "email", "phone", "cavingClub", "address", "addressPoint" })
        {
            visibility.GetProperty(field).GetString().ShouldBe("private", $"{field} should start private");
        }

        profile.GetProperty("addresses").GetArrayLength().ShouldBe(0);
        profile.GetProperty("avatarUrl").ValueKind.ShouldBe(JsonValueKind.Null);
        profile.GetProperty("email").GetString().ShouldBe(MyEmail);
    }

    /// <summary>
    /// The account names its own roster entry, and nothing else of the roster. A surface that
    /// lets somebody act for themselves on a plan needs to know which caver they are, and the
    /// roster list cannot answer that reliably: it is searched by name and capped. Every account
    /// is given an entry when it is made, so the null case is an entry an administrator has since
    /// unlinked, not a fresh account.
    /// </summary>
    [Fact]
    public async Task Profile_names_the_callers_own_roster_entry_and_nothing_once_the_link_is_cut()
    {
        Guid linked;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            linked = await db.Cavers.Where(c => c.UserId == myId).Select(c => c.Id).SingleAsync();
        }

        (await GetMeAsync(me)).GetProperty("caverId").GetGuid().ShouldBe(linked);
        // The link is about this account alone: another account names its own entry, never mine.
        (await GetMeAsync(other)).GetProperty("caverId").GetGuid().ShouldNotBe(linked);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var caver = await db.Cavers.SingleAsync(c => c.Id == linked);
            caver.UserId = null;
            await db.SaveChangesAsync();
        }

        (await GetMeAsync(me)).GetProperty("caverId").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Profile_round_trips_every_field_and_visibility_choice()
    {
        var response = await me.PutAsJsonAsync("/api/v1/me", ProfileBody(
            firstName: "Ana", lastName: "Pop", displayName: "Ana P", bio: "Caver since 2010.",
            realName: "cavingGroup", email: "authenticated"));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var profile = await GetMeAsync(me);
        profile.GetProperty("firstName").GetString().ShouldBe("Ana");
        profile.GetProperty("lastName").GetString().ShouldBe("Pop");
        profile.GetProperty("displayName").GetString().ShouldBe("Ana P");

        profile.GetProperty("visibility").GetProperty("realName").GetString().ShouldBe("cavingGroup");
        profile.GetProperty("visibility").GetProperty("email").GetString().ShouldBe("authenticated");
    }

    [Fact]
    public async Task The_profile_save_cannot_move_the_language()
    {
        // The language is switched from the application shell, far from any open profile form,
        // and this save is a full-DTO replace. If it carried the language, a form opened before
        // the switch would put the old answer back — and with it, the language every message this
        // account is sent is written in.
        (await me.PutAsJsonAsync("/api/v1/me/locale", new { language = "ro", timeZone = (string?)null }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var response = await me.PutAsJsonAsync("/api/v1/me", ProfileBody(firstName: "Ana"));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        (await GetMeAsync(me)).GetProperty("locale").GetString().ShouldBe("ro");
    }

    [Fact]
    public async Task Profile_rejects_an_overlong_name()
    {
        var response = await me.PutAsJsonAsync("/api/v1/me", ProfileBody(
            firstName: new string('x', 300)));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        problem.GetProperty("code").GetString().ShouldBe("validation.failed");
        problem.GetProperty("errors").EnumerateObject().ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Profile_cannot_change_the_email_or_the_user_name()
    {
        // Both are credentials with their own endpoints; the save DTO simply has no field for them.
        await me.PutAsJsonAsync("/api/v1/me", ProfileBody(displayName: "Renamed"));

        var profile = await GetMeAsync(me);
        profile.GetProperty("email").GetString().ShouldBe(MyEmail);
        profile.GetProperty("userName").GetString().ShouldBe(MyEmail);
    }

    [Fact]
    public async Task The_language_choice_is_stored_on_its_own_without_the_profile_form()
    {
        // The application shell switches language far from any profile form, so the choice has a
        // route of its own rather than riding the full-DTO profile save, which would let a stale
        // form overwrite it.
        var saved = await me.PutAsJsonAsync(
            "/api/v1/me/locale", new { language = "ro", timeZone = "Europe/Bucharest" });

        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        JsonDocument.Parse(await saved.Content.ReadAsStringAsync()).RootElement
            .GetProperty("language").GetString().ShouldBe("ro");

        // Visible on both the resource of its own and the profile the rest of the app reads.
        var read = JsonDocument.Parse(await (await me.GetAsync("/api/v1/me/locale/")).Content.ReadAsStringAsync())
            .RootElement;
        read.GetProperty("language").GetString().ShouldBe("ro");
        (await GetMeAsync(me)).GetProperty("locale").GetString().ShouldBe("ro");

        // The zone is stored with it. This is the one moment the browser volunteers one, and
        // rules about a person's own day are wrong by an hour for half the year without it.
        read.GetProperty("timeZone").GetString().ShouldBe("Europe/Bucharest");
    }

    [Fact]
    public async Task A_language_change_that_names_no_zone_leaves_the_stored_one_alone()
    {
        (await me.PutAsJsonAsync(
            "/api/v1/me/locale", new { language = "ro", timeZone = "Europe/Bucharest" }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // A browser that will not name a zone is not somebody asking to forget theirs — and every
        // language change would otherwise empty the column for anyone whose browser goes quiet
        // about it once.
        var saved = await me.PutAsJsonAsync(
            "/api/v1/me/locale", new { language = "en", timeZone = (string?)null });

        saved.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonDocument.Parse(await saved.Content.ReadAsStringAsync()).RootElement
            .GetProperty("timeZone").GetString().ShouldBe("Europe/Bucharest");

        var read = JsonDocument.Parse(
            await (await me.GetAsync("/api/v1/me/locale/")).Content.ReadAsStringAsync()).RootElement;
        read.GetProperty("language").GetString().ShouldBe("en");
        read.GetProperty("timeZone").GetString().ShouldBe("Europe/Bucharest");
    }

    [Fact]
    public async Task The_language_route_refuses_a_language_that_is_not_a_tag_and_a_zone_that_is_not_a_zone()
    {
        foreach (var body in new object[]
        {
            new { language = "english", timeZone = (string?)null },
            new { language = "", timeZone = (string?)null },
            new { language = "ro", timeZone = "Not A Zone" },
        })
        {
            var response = await me.PutAsJsonAsync("/api/v1/me/locale", body);

            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body.ToString());
            JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement
                .GetProperty("code").GetString().ShouldBe("validation.failed");
        }

        // The positive half: a language with no zone at all is accepted, because a browser that
        // cannot name its zone must still be able to say what it reads.
        (await me.PutAsJsonAsync("/api/v1/me/locale", new { language = "en", timeZone = (string?)null }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_zone_name_of_one_word_is_a_zone()
    {
        // A browser on a machine set to UTC, and one hardened against fingerprinting, both report
        // exactly "UTC" — no region, no slash. Refusing it would fail the whole save, language
        // included, so every account in that entirely ordinary population would stay English.
        var saved = await me.PutAsJsonAsync("/api/v1/me/locale", new { language = "ro", timeZone = "UTC" });

        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

        var read = JsonDocument.Parse(
            await (await me.GetAsync("/api/v1/me/locale/")).Content.ReadAsStringAsync()).RootElement;
        read.GetProperty("language").GetString().ShouldBe("ro");
        read.GetProperty("timeZone").GetString().ShouldBe("UTC");
    }

    [Fact]
    public async Task The_language_route_requires_authentication()
    {
        using var anonymous = factory.CreateClient();

        (await anonymous.GetAsync("/api/v1/me/locale/")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PutAsJsonAsync("/api/v1/me/locale", new { language = "ro", timeZone = (string?)null }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Addresses_round_trip_including_the_optional_point()
    {
        var created = await me.PostAsJsonAsync("/api/v1/me/addresses/", new
        {
            label = "Home",
            country = "Romania",
            city = "Braşov",
            addressText = "Str. Lungă 1",
            geom = new { type = "Point", coordinates = new[] { 25.59122, 45.65412 } },
            sortOrder = 0,
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        created.Headers.Location.ShouldNotBeNull();
        var addressId = JsonDocument.Parse(await created.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        // Coordinates are compared numerically — a serialized GeoJSON string would be brittle.
        var stored = (await GetMeAsync(me)).GetProperty("addresses")[0];
        var coordinates = stored.GetProperty("geom").GetProperty("coordinates");
        coordinates[0].GetDouble().ShouldBe(25.59122, 1e-9);
        coordinates[1].GetDouble().ShouldBe(45.65412, 1e-9);

        var updated = await me.PutAsJsonAsync($"/api/v1/me/addresses/{addressId}", new
        {
            label = "Cabin",
            country = "Romania",
            city = "Zărneşti",
            addressText = (string?)null,
            geom = (object?)null,
            sortOrder = 1,
        });
        updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());

        var afterEdit = (await GetMeAsync(me)).GetProperty("addresses")[0];
        afterEdit.GetProperty("label").GetString().ShouldBe("Cabin");
        afterEdit.GetProperty("geom").ValueKind.ShouldBe(JsonValueKind.Null);

        (await me.DeleteAsync($"/api/v1/me/addresses/{addressId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await GetMeAsync(me)).GetProperty("addresses").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Another_users_address_is_not_found_rather_than_forbidden()
    {
        var created = await me.PostAsJsonAsync("/api/v1/me/addresses/", NewAddress("Home"));
        var addressId = JsonDocument.Parse(await created.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        // A distinguishable refusal would confirm the id exists.
        var read = await other.PutAsJsonAsync($"/api/v1/me/addresses/{addressId}", NewAddress("Stolen"));
        read.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ProblemCodeAsync(read)).ShouldBe("me.address_not_found");

        (await other.DeleteAsync($"/api/v1/me/addresses/{addressId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Addresses_are_capped()
    {
        for (var i = 0; i < 10; i++)
        {
            (await me.PostAsJsonAsync("/api/v1/me/addresses/", NewAddress($"Place {i}")))
                .StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        var eleventh = await me.PostAsJsonAsync("/api/v1/me/addresses/", NewAddress("One too many"));
        eleventh.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(eleventh)).ShouldBe("me.address_limit");
    }

    [Fact]
    public async Task Avatar_upload_replaces_a_preset_and_is_delivered_over_the_signed_url()
    {
        using var form = BuildForm("face.png", MakePng(64, 64), "image/png");
        var upload = await me.PostAsync("/api/v1/me/avatar", form);
        upload.StatusCode.ShouldBe(HttpStatusCode.OK, await upload.Content.ReadAsStringAsync());

        var url = JsonDocument.Parse(await upload.Content.ReadAsStringAsync())
            .RootElement.GetProperty("avatarUrl").GetString();
        url.ShouldNotBeNull();
        (await me.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var preset = await me.PutAsJsonAsync("/api/v1/me/avatar", new { preset = "bat" });
        preset.StatusCode.ShouldBe(HttpStatusCode.OK, await preset.Content.ReadAsStringAsync());
        var afterPreset = JsonDocument.Parse(await preset.Content.ReadAsStringAsync()).RootElement;
        afterPreset.GetProperty("avatarPreset").GetString().ShouldBe("bat");
        afterPreset.GetProperty("avatarUrl").ValueKind.ShouldBe(JsonValueKind.Null);

        (await me.DeleteAsync("/api/v1/me/avatar")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var cleared = await GetMeAsync(me);
        cleared.GetProperty("avatarPreset").ValueKind.ShouldBe(JsonValueKind.Null);
        cleared.GetProperty("avatarUrl").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Avatar_never_stores_the_photos_capture_point()
    {
        // For a selfie that point is the user's home, and stored photo points are published on
        // the map — so the avatar path must not run the geotag reader at all.
        using var form = BuildForm("selfie.jpg", MakeGeotaggedJpeg(45.8, 25.8), "image/jpeg");
        var upload = await me.PostAsync("/api/v1/me/avatar", form);
        upload.StatusCode.ShouldBe(HttpStatusCode.OK, await upload.Content.ReadAsStringAsync());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var avatarFileId = await db.Users.Where(u => u.Id == myId).Select(u => u.AvatarFileId).FirstAsync();
        avatarFileId.ShouldNotBeNull();
        var file = await db.StoredFiles.AsNoTracking().FirstAsync(f => f.Id == avatarFileId!.Value);
        file.Geom.ShouldBeNull();
    }

    [Fact]
    public async Task Avatar_rejects_a_non_image_and_an_unknown_preset()
    {
        using var form = BuildForm("notes.txt", "not an image"u8.ToArray(), "text/plain");
        var upload = await me.PostAsync("/api/v1/me/avatar", form);
        upload.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(upload)).ShouldBe("me.avatar_invalid");

        var unknown = await me.PutAsJsonAsync("/api/v1/me/avatar", new { preset = "dragon" });
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(unknown)).ShouldBe("validation.failed");
    }

    /// <summary>
    /// The avatar's type is what its bytes are, not what the upload calls itself: text and SVG
    /// under a PNG name are refused, and a real picture is stored as the format it really is.
    /// </summary>
    [Fact]
    public async Task Avatar_is_judged_by_its_bytes_rather_than_its_name_and_declared_type()
    {
        using (var text = BuildForm("face.png", "not an image at all"u8.ToArray(), "image/png"))
        {
            var refused = await me.PostAsync("/api/v1/me/avatar", text);
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await ProblemCodeAsync(refused)).ShouldBe("me.avatar_invalid");
        }

        var svg = """<svg xmlns="http://www.w3.org/2000/svg" width="8" height="8"><rect width="8" height="8"/></svg>"""u8;
        using (var drawing = BuildForm("face.png", svg.ToArray(), "image/png"))
        {
            var refused = await me.PostAsync("/api/v1/me/avatar", drawing);
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await ProblemCodeAsync(refused)).ShouldBe("me.avatar_invalid");
        }

        // Binary that matches no picture format and does not read as text either: the bytes name
        // no image, so the declared type is not allowed to stand in for them.
        var noFormat = new byte[64];
        for (var i = 0; i < noFormat.Length; i++)
        {
            noFormat[i] = (byte)(i % 2 == 0 ? 0x00 : 0xFF);
        }
        using (var binary = BuildForm("face.png", noFormat, "image/png"))
        {
            var refused = await me.PostAsync("/api/v1/me/avatar", binary);
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await ProblemCodeAsync(refused)).ShouldBe("me.avatar_invalid");
        }

        (await GetMeAsync(me)).GetProperty("avatarUrl").ValueKind.ShouldBe(JsonValueKind.Null);

        // A PNG that calls itself a JPEG is still a picture, and is filed as the PNG it is.
        using var misnamed = BuildForm("face.jpg", MakePng(32, 32), "image/jpeg");
        var accepted = await me.PostAsync("/api/v1/me/avatar", misnamed);
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var avatarFileId = await db.Users.Where(u => u.Id == myId).Select(u => u.AvatarFileId).FirstAsync();
        (await db.StoredFiles.AsNoTracking().Where(f => f.Id == avatarFileId!.Value).Select(f => f.MimeType).FirstAsync())
            .ShouldBe("image/png");
    }

    /// <summary>
    /// A club id that names no caving group is a coded refusal, not a database error, and the
    /// rest of the profile is left as it was; a real group is saved.
    /// </summary>
    [Fact]
    public async Task A_club_that_names_no_caving_group_is_refused_and_a_real_one_is_saved()
    {
        (await me.PutAsJsonAsync("/api/v1/me", ProfileBody(firstName: "Before")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var refused = await me.PutAsJsonAsync("/api/v1/me", ProfileBody(firstName: "After", cavingClubId: Guid.NewGuid()));
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await refused.Content.ReadAsStringAsync());
        (await ProblemCodeAsync(refused)).ShouldBe("me.caving_club_unknown");
        (await GetMeAsync(me)).GetProperty("firstName").GetString().ShouldBe("Before");

        var club = new CavingGroup { Name = $"Club {suffix}", Slug = $"me-club-{suffix}" };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.CavingGroups.Add(club);
            await db.SaveChangesAsync();
        }

        var saved = await me.PutAsJsonAsync("/api/v1/me", ProfileBody(firstName: "After", cavingClubId: club.Id));
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var profile = await GetMeAsync(me);
        profile.GetProperty("firstName").GetString().ShouldBe("After");
        profile.GetProperty("cavingClubId").GetGuid().ShouldBe(club.Id);
    }

    /// <summary>
    /// The client writes interface preferences on a timer. A preference write that lands between
    /// an own-account save's read of the account and its write must not fail that save.
    /// </summary>
    /// <remarks>
    /// The interleaving is forced rather than hoped for: an interceptor on a host of this test's
    /// own sends a real preference write from inside each save, after the account was read. Each
    /// such write used to move the account row's concurrency stamp, so the profile, language and
    /// avatar saves all answered 500 and lost the user's edit.
    /// </remarks>
    [Fact]
    public async Task Own_account_saves_survive_a_preference_write_landing_between_read_and_write()
    {
        var between = new WriteBetweenReadAndSave();
        using var host = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
        }, services =>
        {
            JobWorkers.RemoveFrom(services);
            services.ConfigureDbContext<SilexGisDbContext>(options => options.AddInterceptors(between));
        });
        using var mine = await AuthHelper.BearerClientAsync(host, MyEmail);
        using var timer = await AuthHelper.BearerClientAsync(host, MyEmail);

        var n = 0;
        async Task<HttpResponseMessage> WithPreferenceWriteAsync(Func<Task<HttpResponseMessage>> save)
        {
            var theme = $"t-{++n}";
            between.Arm(async () =>
                (await timer.PatchAsJsonAsync("/api/v1/me/preferences/", new { preferences = new { appearance = new { theme } } }))
                    .StatusCode.ShouldBe(HttpStatusCode.OK));
            var response = await save();
            between.Fired.ShouldBeTrue("the preference write never ran inside the save");
            return response;
        }

        var profile = await WithPreferenceWriteAsync(() => mine.PutAsJsonAsync("/api/v1/me", ProfileBody(firstName: "Raced")));
        profile.StatusCode.ShouldBe(HttpStatusCode.OK, await profile.Content.ReadAsStringAsync());

        var locale = await WithPreferenceWriteAsync(() => mine.PutAsJsonAsync("/api/v1/me/locale", new { language = "ro" }));
        locale.StatusCode.ShouldBe(HttpStatusCode.OK, await locale.Content.ReadAsStringAsync());

        var preset = await WithPreferenceWriteAsync(() => mine.PutAsJsonAsync("/api/v1/me/avatar", new { preset = "bat" }));
        preset.StatusCode.ShouldBe(HttpStatusCode.OK, await preset.Content.ReadAsStringAsync());

        // Both writers' work is kept: the saves and the last preference written.
        var after = await GetMeAsync(mine);
        after.GetProperty("firstName").GetString().ShouldBe("Raced");
        after.GetProperty("avatarPreset").GetString().ShouldBe("bat");
        var preferences = await (await mine.GetAsync("/api/v1/me/preferences/")).Content.ReadFromJsonAsync<JsonElement>();
        preferences.GetProperty("preferences").GetProperty("appearance").GetProperty("theme").GetString().ShouldBe($"t-{n}");
    }

    /// <summary>
    /// Saves made through the identity user manager write the whole account row back, with every
    /// column it loaded. A preference write that lands between that load and the save must still
    /// be stored afterwards, not replaced by the document the save had read.
    /// </summary>
    /// <remarks>
    /// The password change is the user-manager path with the widest window (two password hashes);
    /// the same full-row write is behind the enrolment and phone codes, email change and two-factor
    /// switches, so what this asserts holds for all of them.
    /// </remarks>
    [Fact]
    public async Task A_preference_written_during_a_user_manager_save_is_kept()
    {
        var between = new WriteBetweenReadAndSave();
        using var host = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
        }, services =>
        {
            JobWorkers.RemoveFrom(services);
            services.ConfigureDbContext<SilexGisDbContext>(options => options.AddInterceptors(between));
        });
        using var mine = await AuthHelper.BearerClientAsync(host, MyEmail);
        using var timer = await AuthHelper.BearerClientAsync(host, MyEmail);

        (await timer.PatchAsJsonAsync("/api/v1/me/preferences/", new { preferences = new { appearance = new { theme = "before" } } }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        between.Arm(async () =>
            (await timer.PatchAsJsonAsync("/api/v1/me/preferences/", new { preferences = new { appearance = new { theme = "during" } } }))
                .StatusCode.ShouldBe(HttpStatusCode.OK));
        var changed = await mine.PutAsJsonAsync("/api/v1/me/password", new
        {
            currentPassword = AuthHelper.Password,
            newPassword = "a-new-long-password-1",
        });
        between.Fired.ShouldBeTrue("the preference write never ran inside the save");
        changed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await changed.Content.ReadAsStringAsync());

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var stored = await db.Users.AsNoTracking().Where(u => u.Id == myId).Select(u => u.UiPreferences).FirstAsync();
        JsonDocument.Parse(stored).RootElement.GetProperty("appearance").GetProperty("theme").GetString().ShouldBe("during");
    }

    /// <summary>
    /// Runs one armed action inside the next save that writes an account row — after the row was
    /// read, before it is written. One-shot, so the action's own saves do not run it again.
    /// </summary>
    private sealed class WriteBetweenReadAndSave : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private Func<Task>? armed;

        public bool Fired { get; private set; }

        public void Arm(Func<Task> action)
        {
            Fired = false;
            armed = action;
        }

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var writesAccount = eventData.Context?.ChangeTracker.Entries<SilexGis.Infrastructure.Identity.SilexGisUser>()
                .Any(e => e.State == EntityState.Modified) ?? false;
            if (writesAccount && Interlocked.Exchange(ref armed, null) is { } action)
            {
                await action();
                Fired = true;
            }

            return result;
        }
    }

    [Fact]
    public async Task Avatar_presets_are_published_for_the_client()
    {
        var response = await me.GetAsync("/api/v1/avatar-presets");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var presets = JsonDocument.Parse(await response.Content.ReadAsStringAsync())
            .RootElement.GetProperty("presets");
        presets.GetArrayLength().ShouldBeGreaterThan(0);
        presets.EnumerateArray().Select(p => p.GetString()).ShouldContain("bat");
    }

    [Fact]
    public async Task Interface_preferences_round_trip_and_reject_anything_but_an_object()
    {
        var saved = await PatchPreferencesAsync(new { theme = "dark", density = "compact", reduceMotion = true });
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

        var read = await ReadPreferencesAsync();
        read.GetProperty("theme").GetString().ShouldBe("dark");
        read.GetProperty("reduceMotion").GetBoolean().ShouldBeTrue();

        var array = await PatchPreferencesAsync(new[] { 1, 2 });
        array.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var huge = await PatchPreferencesAsync(new { blob = new string('x', 9000) });
        huge.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Two_writers_of_the_interface_preferences_keep_each_others_settings()
    {
        // Each page writes only the members it owns. A whole-document write would let the
        // second of these erase the first.
        (await PatchPreferencesAsync(new { appearance = new { theme = "dark", density = "compact" } }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PatchPreferencesAsync(new { map = new { units = "metric" } }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var both = await ReadPreferencesAsync();
        both.GetProperty("appearance").GetProperty("theme").GetString().ShouldBe("dark");
        both.GetProperty("map").GetProperty("units").GetString().ShouldBe("metric");

        // An object member merges member by member, and a null removes a member.
        (await PatchPreferencesAsync(new { appearance = new { density = (string?)null, motion = "reduced" } }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var merged = await ReadPreferencesAsync();
        merged.GetProperty("appearance").GetProperty("theme").GetString().ShouldBe("dark");
        merged.GetProperty("appearance").GetProperty("motion").GetString().ShouldBe("reduced");
        merged.GetProperty("appearance").TryGetProperty("density", out _).ShouldBeFalse();
        merged.GetProperty("map").GetProperty("units").GetString().ShouldBe("metric");
    }

    [Fact]
    public async Task Merged_interface_preferences_may_not_outgrow_the_limit_a_single_write_has()
    {
        // Each write is under the limit on its own; together they are not. The merged document
        // is what is stored, so it is what the limit applies to.
        (await PatchPreferencesAsync(new { first = new string('x', 5000) })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var second = await PatchPreferencesAsync(new { second = new string('y', 5000) });

        second.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        JsonDocument.Parse(await second.Content.ReadAsStringAsync()).RootElement
            .GetProperty("code").GetString().ShouldBe("preferences.too_large");
        (await ReadPreferencesAsync()).TryGetProperty("second", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task The_limit_counts_letters_as_letters_however_the_sender_escaped_them()
    {
        // 3,000 Romanian letters: well under the limit as written, but over it six times if every
        // letter outside ASCII is counted as the six-character escape the default serializer
        // writes — which is also how this test's client sends them.
        var name = new string('ș', 3000);

        var write = await PatchPreferencesAsync(new { layouts = new { name } });

        write.StatusCode.ShouldBe(HttpStatusCode.OK, await write.Content.ReadAsStringAsync());
        (await ReadPreferencesAsync()).GetProperty("layouts").GetProperty("name").GetString().ShouldBe(name);

        // Sent the way a browser sends them, as the letters themselves: the request is small, and
        // the merged document must not be counted escaped either.
        using var asLetters = new StringContent(
            "{\"preferences\":{\"layouts\":{\"other\":\"" + name + "\"}}}",
            System.Text.Encoding.UTF8,
            "application/json");
        var second = await me.PatchAsync("/api/v1/me/preferences/", asLetters);
        second.StatusCode.ShouldBe(HttpStatusCode.OK, await second.Content.ReadAsStringAsync());
        (await ReadPreferencesAsync()).GetProperty("layouts").GetProperty("other").GetString().ShouldBe(name);

        // The positive twin: the limit itself still holds over the same letters.
        var tooMany = await PatchPreferencesAsync(new { more = new string('ă', 6000) });
        tooMany.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        JsonDocument.Parse(await tooMany.Content.ReadAsStringAsync()).RootElement
            .GetProperty("code").GetString().ShouldBe("preferences.too_large");
    }

    [Fact]
    public async Task A_member_named_twice_is_refused_rather_than_guessed_at()
    {
        using var body = new StringContent(
            """{"preferences":{"appearance":{"theme":"dark"},"appearance":{"theme":"light"}}}""",
            System.Text.Encoding.UTF8,
            "application/json");

        var response = await me.PatchAsync("/api/v1/me/preferences/", body);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        // The positive twin: the same member once is stored.
        (await PatchPreferencesAsync(new { appearance = new { theme = "light" } })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private Task<HttpResponseMessage> PatchPreferencesAsync(object preferences) =>
        me.PatchAsJsonAsync("/api/v1/me/preferences/", new { preferences });

    private async Task<JsonElement> ReadPreferencesAsync() =>
        JsonDocument.Parse(await (await me.GetAsync("/api/v1/me/preferences/")).Content.ReadAsStringAsync())
            .RootElement.GetProperty("preferences");

    [Fact]
    public async Task Notification_settings_are_a_matrix_of_every_category_against_every_channel()
    {
        // Nothing is delivered on an installation with no mail server, and the page must say so —
        // so this reads the settings with one channel reporting itself as absent and the paid one
        // absent too. Absent is not the same as switched off, and the read has to keep them apart.
        factory.Messages.MailConfigured = false;
        factory.Messages.SmsConfigured = false;
        var read = JsonDocument.Parse(
            await (await me.GetAsync("/api/v1/me/notifications/")).Content.ReadAsStringAsync()).RootElement;
        factory.Messages.MailConfigured = true;
        factory.Messages.SmsConfigured = true;

        var categories = read.GetProperty("categories").EnumerateArray().ToList();
        categories.Count.ShouldBe(NotificationCategories.All.Count);

        // Only the inbox is left, because it is the one channel with no transport to be missing.
        read.GetProperty("configuredChannels").EnumerateArray()
            .Select(c => c.GetString()).ShouldBe(["inApp"]);

        var alerts = categories.Single(c => c.GetProperty("category").GetString() == "securityAlerts");
        var alertMail = alerts.GetProperty("channels").EnumerateArray()
            .Single(c => c.GetProperty("channel").GetString() == "email");
        alertMail.GetProperty("locked").GetBoolean().ShouldBeTrue();
        alertMail.GetProperty("available").GetBoolean().ShouldBeFalse();

        // Both categories nobody may mute are locked, and a third is not — asserted together,
        // because a page that locked everything would pass a test that only looked at the locked
        // ones. Each is locked for its own reason rather than by family resemblance: a live
        // session must not be able to silence the warning that an account is being taken over,
        // and an overdue party is not news that can wait for the morning.
        bool MailLocked(string category) =>
            categories.Single(c => c.GetProperty("category").GetString() == category)
                .GetProperty("channels").EnumerateArray()
                .Single(c => c.GetProperty("channel").GetString() == "email")
                .GetProperty("locked").GetBoolean();

        MailLocked("securityAlerts").ShouldBeTrue();
        MailLocked("tripCallout").ShouldBeTrue();
        MailLocked("tripPlanning").ShouldBeFalse();

        // An account that has never opened this page reads back as the documented defaults, on
        // every channel of every category — not as silence, and not as everything off. Every cell
        // starts immediate but one: a watched cave's map updates by mail start in the daily
        // summary, because a build a club pushes every evening would otherwise mail each watcher
        // every evening. The inbox still shows each one as it happens.
        foreach (var category in categories)
        {
            var name = category.GetProperty("category").GetString();
            foreach (var channel in category.GetProperty("channels").EnumerateArray())
            {
                var expected = name == "mapUpdated" && channel.GetProperty("channel").GetString() == "email"
                    ? "daily"
                    : "immediate";
                channel.GetProperty("choice").GetString().ShouldBe(expected, $"{name} by {channel.GetProperty("channel").GetString()}");
            }

            category.GetProperty("reachesNobody").GetBoolean().ShouldBeFalse();
        }

        var saved = await me.PutAsJsonAsync("/api/v1/me/notifications/", new
        {
            categories = new[]
            {
                new
                {
                    category = "cavingGroupMembership",
                    channels = new[]
                    {
                        new { channel = "email", choice = "daily" },
                        new { channel = "inApp", choice = "off" },
                    },
                },
            },
        });
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

        var after = JsonDocument.Parse(await saved.Content.ReadAsStringAsync()).RootElement
            .GetProperty("categories").EnumerateArray()
            .Single(c => c.GetProperty("category").GetString() == "cavingGroupMembership");
        Cell(after, "email").GetProperty("choice").GetString().ShouldBe("daily");
        Cell(after, "inApp").GetProperty("choice").GetString().ShouldBe("off");

        // A summary is offerable on mail and nowhere else: the inbox cannot hold anything back.
        Cell(after, "email").GetProperty("canDefer").GetBoolean().ShouldBeTrue();
        Cell(after, "inApp").GetProperty("canDefer").GetBoolean().ShouldBeFalse();

        // One save writes the whole matrix, so there is no half-stored state to reason about
        // later: every category against every channel that category may actually use here. Not
        // every channel in its ceiling — a channel this installation will not pay for is masked
        // out of the write by the same rule that masks it out of the read, so no row is stored for
        // a cell nobody could set and nothing would resolve.
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var stored = await db.UserNotificationPreferences.CountAsync(p => p.UserId == myId);
        stored.ShouldBe(NotificationCategories.All.Sum(c => NotificationChannelKinds
            .Split(NotificationMatrix.Usable(c, NotificationChannelKinds.Everything))
            .Count()));

        static JsonElement Cell(JsonElement category, string channel) =>
            category.GetProperty("channels").EnumerateArray()
                .Single(c => c.GetProperty("channel").GetString() == channel);
    }

    [Fact]
    public async Task A_category_may_be_switched_off_everywhere_and_the_read_says_it_reaches_nobody()
    {
        var saved = await me.PutAsJsonAsync("/api/v1/me/notifications/", new
        {
            categories = new[]
            {
                new
                {
                    category = "jobCompleted",
                    channels = new[]
                    {
                        new { channel = "email", choice = "off" },
                        new { channel = "inApp", choice = "off" },
                    },
                },
            },
        });
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

        // A legitimate state, reached deliberately — and one the read has to name, so nobody can
        // arrive at it without being told that this category now reaches them nowhere.
        var categories = JsonDocument.Parse(await saved.Content.ReadAsStringAsync()).RootElement
            .GetProperty("categories").EnumerateArray().ToList();
        categories.Single(c => c.GetProperty("category").GetString() == "jobCompleted")
            .GetProperty("reachesNobody").GetBoolean().ShouldBeTrue();

        // The positive half, in the same test: nothing else moved.
        categories.Single(c => c.GetProperty("category").GetString() == "tripPlanning")
            .GetProperty("reachesNobody").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_category_nobody_may_switch_off_is_refused_rather_than_quietly_rewritten()
    {
        var response = await me.PutAsJsonAsync("/api/v1/me/notifications/", new
        {
            categories = new[]
            {
                new
                {
                    category = "securityAlerts",
                    channels = new[] { new { channel = "email", choice = "off" } },
                },
            },
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(response)).ShouldBe("me.notification_choice_refused");
    }

    [Fact]
    public async Task A_channel_a_category_may_never_use_is_refused()
    {
        // A category whose ceiling does not name a channel can never be set to use it, however the
        // write is phrased: trip planning is one of the many that a message charged for per
        // recipient would be wrong for, so asking for a text there is refused outright rather than
        // stored and silently dropped later. Which categories may name a paid channel at all is
        // settled once, in the ceiling's own tests; this is only the refusal at the write path.
        var response = await me.PutAsJsonAsync("/api/v1/me/notifications/", new
        {
            categories = new[]
            {
                new
                {
                    category = "tripPlanning",
                    channels = new[] { new { channel = "sms", choice = "immediate" } },
                },
            },
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(response)).ShouldBe("me.notification_choice_refused");
    }

    [Fact]
    public async Task A_channel_the_installation_pays_for_is_stored_as_the_member_left_it()
    {
        // The whole point of the switch: while the installation pays for nothing, a member cannot
        // choose the charging channel at all; once it does, the choice they make is the choice
        // that comes back. The failure this guards against is silent and one-sided — a write path
        // narrower than the page's own rule accepts the choice, resolves it back to "off" and
        // stores that, so the member reopens the page and finds it undone with no error anywhere.
        (await SetGroupAnnouncementSmsAsync("immediate")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        await SetPaidChannelsAsync(true);
        try
        {
            var saved = await SetGroupAnnouncementSmsAsync("immediate");
            saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

            // What the page reads back from the save itself...
            JsonDocument.Parse(await saved.Content.ReadAsStringAsync()).RootElement
                .GetProperty("categories").EnumerateArray()
                .Single(c => c.GetProperty("category").GetString() == "groupAnnouncement")
                .GetProperty("channels").EnumerateArray()
                .Single(c => c.GetProperty("channel").GetString() == "sms")
                .GetProperty("choice").GetString().ShouldBe("immediate");

            // ...and what was actually written down, which is the half a read-back sharing the
            // same rule could agree with while both were wrong.
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var row = await db.UserNotificationPreferences.AsNoTracking().SingleAsync(
                p => p.UserId == myId
                    && p.Category == NotificationCategory.GroupAnnouncement
                    && p.Channel == NotificationChannelKind.Sms);
            row.Choice.ShouldBe(NotificationChannelChoice.Immediate);
        }
        finally
        {
            await SetPaidChannelsAsync(false);
        }
    }

    private Task<HttpResponseMessage> SetGroupAnnouncementSmsAsync(string choice) =>
        me.PutAsJsonAsync("/api/v1/me/notifications/", new
        {
            categories = new[]
            {
                new
                {
                    category = "groupAnnouncement",
                    channels = new[] { new { channel = "sms", choice } },
                },
            },
        });

    /// <summary>Says whether this installation will pay for messages, as the administrator's form does.</summary>
    /// <remarks>
    /// Cleared again afterwards: the tests of this class share one database, and an
    /// installation-wide answer left switched on would follow the next test into its assertions.
    /// </remarks>
    private async Task SetPaidChannelsAsync(bool pay)
    {
        using var scope = factory.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<IAppSettingsService>();
        await settings.SaveAsync(
            AppSettingSections.Announcements, new AnnouncementSettings { PaidChannelsEnabled = pay });
    }

    [Fact]
    public async Task Data_export_queues_one_job_at_a_time_and_stays_private()
    {
        var requested = await me.PostAsync("/api/v1/me/data-export/", null);
        requested.StatusCode.ShouldBe(HttpStatusCode.Accepted, await requested.Content.ReadAsStringAsync());
        var exportId = JsonDocument.Parse(await requested.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var job = await db.ProcessingJobs.AsNoTracking()
                .Where(j => j.Kind == ProcessingJobKinds.AccountDataExport)
                .OrderByDescending(j => j.Id)
                .FirstAsync();
            // The job carries only the export row id — there is no user field in it to tamper with.
            job.Payload.ShouldContain(exportId.ToString());
            job.RequestedBy.ShouldBe(myId);
        }

        // The worker may already have picked the job up, so only a still-pending request conflicts.
        var second = await me.PostAsync("/api/v1/me/data-export/", null);
        second.StatusCode.ShouldBeOneOf(HttpStatusCode.Conflict, HttpStatusCode.Accepted);

        // Someone else's export is invisible, and their own history is empty.
        var theirs = await other.GetAsync("/api/v1/me/data-export/");
        theirs.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.GetAsync($"/api/v1/me/data-export/{exportId}/download"))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Data_export_builds_an_archive_of_personal_data_only()
    {
        await me.PutAsJsonAsync("/api/v1/me", ProfileBody(firstName: "Ana"));
        await me.PostAsJsonAsync("/api/v1/me/addresses/", NewAddress("Home"));

        // Membership hangs off the person, so the export must carry the roster entry and
        // the caving groups reached through it — creating one makes that observable.
        var clubName = $"Export Club {suffix}";
        (await me.PostAsJsonAsync("/api/v1/caving-groups/", new
        {
            name = clubName,
            type = "cavingClub",
            description = (string?)null,
            website = (string?)null,
        })).StatusCode.ShouldBe(HttpStatusCode.Created);

        // A saved filter is the person's own question, so the copy owes it to them whole.
        var filterName = $"Export filter {suffix}";
        var saved = await me.PostAsJsonAsync("/api/v1/saved-filters", new
        {
            name = filterName,
            description = "every cave in Bihor",
            document = new FilterDocument
            {
                Scope =
                [
                    new WorldScope("feature", new ConditionNode(
                        FeatureFilterFields.Region, FilterOp.Contains, [new TextValue($"Bihor {suffix}")])),
                ],
            },
            visibility = "private",
        }, FilterDocument.SerializerOptions);
        saved.StatusCode.ShouldBe(HttpStatusCode.Created, await saved.Content.ReadAsStringAsync());

        var requested = await me.PostAsync("/api/v1/me/data-export/", null);
        var exportId = JsonDocument.Parse(await requested.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetGuid();

        long exportJobId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            // Selected by requester rather than by payload contents: the payload is jsonb, which
            // has no text-pattern operator. Not filtered by status either — this host keeps a
            // polling worker, so the row may already have been claimed, and asking only for queued
            // rows would find nothing and assert against an export that was never built.
            exportJobId = await db.ProcessingJobs
                .Where(j => j.Kind == ProcessingJobKinds.AccountDataExport && j.RequestedBy == myId)
                .OrderByDescending(j => j.Id)
                .Select(j => j.Id)
                .FirstAsync();
        }

        // Carried through here rather than waited on, but claimed first: the worker is entitled to
        // the same row, and two runs of one export are two writers over one archive.
        await QueuedJob.RunAsync(factory.Services, exportJobId);

        var download = await me.GetAsync($"/api/v1/me/data-export/{exportId}/download");
        download.StatusCode.ShouldBe(HttpStatusCode.OK, await download.Content.ReadAsStringAsync());

        using var archive = new System.IO.Compression.ZipArchive(await download.Content.ReadAsStreamAsync());
        var names = archive.Entries.Select(e => e.FullName).ToList();
        names.ShouldContain("account.json");
        names.ShouldContain("addresses.json");
        names.ShouldContain("visibility.json");
        names.ShouldContain("caver.json");
        names.ShouldContain("caving-groups.json");

        var account = await ReadEntryAsync(archive, "account.json");
        account.ShouldContain("Ana");
        account.ShouldContain(MyEmail);

        // The person behind the account, and the memberships that flow through them.
        var caver = await ReadEntryAsync(archive, "caver.json");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var roster = await db.Cavers.AsNoTracking().SingleAsync(c => c.UserId == myId);
            caver.ShouldContain(roster.Id.ToString());
        }

        (await ReadEntryAsync(archive, "caving-groups.json")).ShouldContain(clubName);

        var content = JsonDocument.Parse(await ReadEntryAsync(archive, "content.json")).RootElement;
        var filter = content.GetProperty("savedFilters").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == filterName);
        filter.GetProperty("description").GetString().ShouldBe("every cave in Bihor");
        filter.GetProperty("document").GetRawText().ShouldContain($"Bihor {suffix}");
        filter.GetProperty("audience").GetProperty("visibility").GetString().ShouldBe("Private");
        filter.TryGetProperty("createdAt", out _).ShouldBeTrue();
        filter.TryGetProperty("updatedAt", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task Username_change_takes_effect_and_refuses_a_name_in_use()
    {
        var taken = await me.PutAsJsonAsync("/api/v1/me/username", new { username = OtherEmail });
        taken.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(taken)).ShouldBe("me.username_taken");

        var invalid = await me.PutAsJsonAsync("/api/v1/me/username", new { username = "bad name!" });
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(invalid)).ShouldBe("validation.failed");

        var chosen = $"ana-{suffix}";
        var changed = await me.PutAsJsonAsync("/api/v1/me/username", new { username = chosen });
        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        JsonDocument.Parse(await changed.Content.ReadAsStringAsync())
            .RootElement.GetProperty("userName").GetString().ShouldBe(chosen);

        // Signing in still resolves by address, so a chosen handle never breaks login.
        using var reauthenticated = await AuthHelper.BearerClientAsync(factory, MyEmail);
        (await reauthenticated.GetAsync("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // A new user name rotates the security stamp, and the browser's sign-in cookie (what the
    // authorization endpoint reads to issue every later token) carries the old one. The change
    // used to answer with only the cookie's deletion, so the member was signed out at their next
    // page load.
    [Fact]
    public async Task Changing_the_user_name_keeps_the_browser_signed_in()
    {
        var changed = await me.PutAsJsonAsync("/api/v1/me/username", new { username = $"kept-{suffix}" });
        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());

        var authorize = await me.GetAsync(AuthHelper.AuthorizeUrl());
        authorize.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        authorize.Headers.Location!.ToString().ShouldContain("code=");
    }

    [Fact]
    public async Task Changing_the_user_name_from_a_token_only_client_issues_no_cookie()
    {
        using var tokenOnly = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        tokenOnly.DefaultRequestHeaders.Authorization = me.DefaultRequestHeaders.Authorization;

        var changed = await tokenOnly.PutAsJsonAsync("/api/v1/me/username", new { username = $"token-{suffix}" });
        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        changed.Headers.TryGetValues("Set-Cookie", out var cookies);
        (cookies ?? []).ShouldNotContain(c => c.StartsWith("silexgis.session=", StringComparison.Ordinal)
            && !c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase));
    }

    // A preferences write used to move the account row's concurrency stamp (it no longer does).
    // Written while the password change was between loading the account and saving it (the window
    // is the time spent hashing, tens of milliseconds), that refused a valid change as
    // "me.password_invalid". The interleaving cannot be forced from outside, so a few writes, as
    // the client's debounce would make them, are spread across the change: before the retry this
    // failed on most runs.
    [Fact]
    public async Task Password_change_survives_preference_writes_landing_around_it()
    {
        var writer = Task.Run(async () =>
        {
            for (var n = 0; n < 5; n++)
            {
                _ = await PatchPreferencesAsync(new { appearance = new { theme = $"w-{n}" } });
                await Task.Delay(40);
            }
        });

        var changed = await me.PutAsJsonAsync("/api/v1/me/password", new
        {
            currentPassword = AuthHelper.Password,
            newPassword = "a-new-long-password-1",
        });
        await writer;

        changed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await changed.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Password_change_verifies_the_current_one_and_then_replaces_it()
    {
        var wrong = await me.PutAsJsonAsync("/api/v1/me/password", new
        {
            currentPassword = "not-the-password",
            newPassword = "a-new-long-password-1",
        });
        wrong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(wrong)).ShouldBe("me.password_incorrect");

        var tooShort = await me.PutAsJsonAsync("/api/v1/me/password", new
        {
            currentPassword = AuthHelper.Password,
            newPassword = "short",
        });
        tooShort.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var changed = await me.PutAsJsonAsync("/api/v1/me/password", new
        {
            currentPassword = AuthHelper.Password,
            newPassword = "a-new-long-password-1",
        });
        changed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await changed.Content.ReadAsStringAsync());

        // The old password stops working; asserted through a fresh login attempt.
        using var client = factory.CreateClient();
        var relogin = await client.PostAsJsonAsync(
            "/api/v1/auth/login", new { email = MyEmail, password = AuthHelper.Password });
        relogin.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static object ProfileBody(
        string? firstName = null,
        string? lastName = null,
        string? displayName = null,
        string? bio = null,
        Guid? cavingClubId = null,
        string realName = "private",
        string email = "private") => new
        {
            firstName,
            lastName,
            displayName,
            bio,
            cavingClubId,
            visibility = new
            {
                realName,
                bio = "private",
                email,
                phone = "private",
                cavingClub = "private",
                address = "private",
                addressPoint = "private",
            },
        };

    private static object NewAddress(string label) => new
    {
        label,
        country = "Romania",
        city = "Braşov",
        addressText = (string?)null,
        geom = (object?)null,
        sortOrder = 0,
    };

    private static async Task<JsonElement> GetMeAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/v1/me");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return JsonDocument.Parse(payload).RootElement;
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
    {
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static async Task<string> ReadEntryAsync(System.IO.Compression.ZipArchive archive, string name)
    {
        using var reader = new StreamReader(archive.GetEntry(name)!.Open());
        return await reader.ReadToEndAsync();
    }

    private static MultipartFormDataContent BuildForm(string fileName, byte[] bytes, string contentType)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new(contentType);
        return new MultipartFormDataContent { { content, "file", fileName } };
    }

    private static byte[] MakePng(uint width, uint height)
    {
        using var image = new MagickImage(MagickColors.DarkSlateBlue, width, height);
        return image.ToByteArray(MagickFormat.Png);
    }

    private static byte[] MakeGeotaggedJpeg(double lat, double lon)
    {
        using var image = new MagickImage(MagickColors.ForestGreen, 64, 64);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.GPSLatitudeRef, lat >= 0 ? "N" : "S");
        exif.SetValue(ExifTag.GPSLatitude, ToDms(Math.Abs(lat)));
        exif.SetValue(ExifTag.GPSLongitudeRef, lon >= 0 ? "E" : "W");
        exif.SetValue(ExifTag.GPSLongitude, ToDms(Math.Abs(lon)));
        image.SetProfile(exif);
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    private static Rational[] ToDms(double value)
    {
        var degrees = Math.Floor(value);
        var minutes = Math.Floor((value - degrees) * 60);
        var seconds = (value - degrees - (minutes / 60)) * 3600;
        return [new Rational(degrees), new Rational(minutes), new Rational(seconds)];
    }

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
