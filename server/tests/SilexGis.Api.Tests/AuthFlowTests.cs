// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// Exercises the real OIDC surface end-to-end: cookie login → authorize (code + PKCE) →
/// token exchange → bearer-protected API → refresh grant.
/// </summary>
public sealed class AuthFlowTests : IDisposable, IClassFixture<PostgresFixture>
{
    private const string AdminEmail = "admin@test.local";
    private const string AdminPassword = "bootstrap-admin-pass-1";

    private readonly SilexGisApiFactory factory;
    private readonly string connectionString;

    public AuthFlowTests(PostgresFixture postgres)
    {
        connectionString = postgres.ConnectionString;
        factory = new SilexGisApiFactory(
            connectionString,
            new Dictionary<string, string?>
            {
                ["PublicUrl"] = "http://localhost",
                ["Auth:OpenRegistration"] = "true",
                ["Admin:Email"] = AdminEmail,
                ["Admin:Password"] = AdminPassword,
            });
    }

    private HttpClient CreateClient() => factory.CreateClient(
        new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Fact]
    public async Task Api_requires_authentication_by_default()
    {
        var response = await CreateClient().GetAsync("/api/v1/me");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Login_with_wrong_password_fails()
    {
        var response = await CreateClient().PostAsJsonAsync(
            "/api/v1/auth/login", new { email = AdminEmail, password = "wrong-password" });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Authorize_without_session_redirects_to_spa_login()
    {
        var response = await CreateClient().GetAsync(BuildAuthorizeUrl(CreatePkce().Challenge));

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location!.OriginalString.ShouldStartWith("/login?returnUrl=");
    }

    [Fact]
    public async Task Full_code_pkce_flow_yields_tokens_that_work_and_refresh()
    {
        var client = CreateClient();

        // 1. Cookie session (bootstrap admin seeded at startup).
        var login = await client.PostAsJsonAsync(
            "/api/v1/auth/login", new { email = AdminEmail, password = AdminPassword });
        login.StatusCode.ShouldBe(HttpStatusCode.OK);

        // 2. Authorize → redirect back to the SPA callback with a code.
        var pkce = CreatePkce();
        var authorize = await client.GetAsync(BuildAuthorizeUrl(pkce.Challenge));
        authorize.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = authorize.Headers.Location!;
        location.GetLeftPart(UriPartial.Path).ShouldBe("http://localhost/auth/callback");
        var code = QueryHelpers.ParseQuery(location.Query)["code"].ToString();
        code.ShouldNotBeNullOrWhiteSpace();

        // 3. Token exchange with the PKCE verifier.
        var tokens = await ExchangeAsync(client, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = "http://localhost/auth/callback",
            ["client_id"] = "silexgis-spa",
            ["code_verifier"] = pkce.Verifier,
        });

        // 4. Bearer token works against the protected API, and the bootstrap account's
        // full administration shows through the capabilities route (/me itself carries
        // identity only — what the caller may do lives in the access model).
        var me = await GetMeAsync(client, tokens.AccessToken);
        me.GetProperty("email").GetString().ShouldBe(AdminEmail);
        var capabilities = await GetJsonAsync(client, tokens.AccessToken, "/api/v1/me/capabilities");
        capabilities.GetProperty("domains").GetProperty("permissionGroups").GetString()!
            .ShouldContain("managePermissions");
        // The installation-wide role, stated on its own rather than implied by the domains above:
        // a few decisions turn on it directly and nothing else answers them.
        capabilities.GetProperty("isFullAdmin").GetBoolean().ShouldBeTrue();

        // 5. Refresh grant rotates the pair and the new access token works.
        var refreshed = await ExchangeAsync(client, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = tokens.RefreshToken,
            ["client_id"] = "silexgis-spa",
        });
        refreshed.AccessToken.ShouldNotBe(tokens.AccessToken);
        refreshed.RefreshToken.ShouldNotBe(tokens.RefreshToken);
        (await GetMeAsync(client, refreshed.AccessToken))
            .GetProperty("email").GetString().ShouldBe(AdminEmail);
    }

    [Fact]
    public async Task Userinfo_never_names_an_account_by_its_email_address()
    {
        // Registration sets the user name to the address, so an account that chose no display
        // name has nothing but the address to be named by — and the name claims must still
        // refuse to be it. The address is not hidden from the caller: it travels in the email
        // claim, which the email scope gates and the SPA does request.
        var anonymousEmail = $"noname-{Guid.NewGuid():N}@test.local";
        (await CreateClient().PostAsJsonAsync(
            "/api/v1/auth/register", new { email = anonymousEmail, password = "a-long-password-1" }))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);

        var anonymous = await UserInfoAsync(anonymousEmail, "a-long-password-1");

        anonymous.GetProperty("name").GetString()!.ShouldNotContain("@");
        anonymous.GetProperty("preferred_username").GetString()!.ShouldNotContain("@");
        anonymous.GetProperty("name").GetString()!.ShouldStartWith("user-");
        anonymous.GetProperty("preferred_username").GetString()!.ShouldStartWith("user-");
        anonymous.GetProperty("email").GetString().ShouldBe(anonymousEmail);

        // The positive half, in the same test: an account that did choose a name is called by it.
        var namedEmail = $"named-{Guid.NewGuid():N}@test.local";
        (await CreateClient().PostAsJsonAsync(
            "/api/v1/auth/register",
            new { email = namedEmail, password = "a-long-password-1", displayName = "Ana Pop" }))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);

        var named = await UserInfoAsync(namedEmail, "a-long-password-1");

        named.GetProperty("name").GetString().ShouldBe("Ana Pop");
        named.GetProperty("preferred_username").GetString().ShouldBe("Ana Pop");
    }

    [Fact]
    public async Task Register_creates_account_that_can_sign_in_when_enabled()
    {
        var client = CreateClient();
        var email = $"user-{Guid.NewGuid():N}@test.local";

        var register = await client.PostAsJsonAsync(
            "/api/v1/auth/register", new { email, password = "a-long-password-1", displayName = "Test User" });
        register.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        var login = await client.PostAsJsonAsync(
            "/api/v1/auth/login", new { email, password = "a-long-password-1" });
        login.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Register_joins_the_configured_default_permission_groups()
    {
        using var configured = new SilexGisApiFactory(
            connectionString,
            new Dictionary<string, string?>
            {
                ["Auth:OpenRegistration"] = "true",
                // One real slug and one typo: a misconfigured name is warned about at
                // startup and skipped — it must never make registration itself fail.
                ["Auth:DefaultPermissionGroups"] = "editors, no-such-group",
            });

        var email = $"defgrp-{Guid.NewGuid():N}@test.local";
        var register = await configured.CreateClient().PostAsJsonAsync(
            "/api/v1/auth/register",
            new { email, password = "a-long-password-1", displayName = "Grouped User" });
        register.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        using var scope = configured.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var userId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();

        // The account came out of registration holding the Editors ruleset…
        var ctx = await RosterHelper.AccessContextOfAsync(db, userId);
        ctx.IsFullAdmin.ShouldBeFalse();
        ctx.Entries.ShouldContain(e =>
            e.Domain == AccessDomain.Features && (e.Actions & AccessAction.Create) != 0);

        // …and no Identity role: permission groups are the only capability carrier.
        (await db.UserRoles.AnyAsync(r => r.UserId == userId)).ShouldBeFalse();

        // The default default: a plain registration joins nothing beyond the implicit
        // All Users membership and the built-ins.
        var plainEmail = $"plain-{Guid.NewGuid():N}@test.local";
        (await CreateClient().PostAsJsonAsync(
            "/api/v1/auth/register",
            new { email = plainEmail, password = "a-long-password-1", displayName = "Plain User" }))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var plainId = await db.Users.Where(u => u.Email == plainEmail).Select(u => u.Id).SingleAsync();
        var plain = await RosterHelper.AccessContextOfAsync(db, plainId);
        plain.Entries.ShouldNotContain(e => e.Domain == AccessDomain.Features);
        plain.Entries.ShouldContain(e => e.Domain == AccessDomain.MapLayers);
    }

    [Fact]
    public async Task Register_is_forbidden_when_disabled()
    {
        using var closedFactory = new SilexGisApiFactory(
            connectionString,
            new Dictionary<string, string?> { ["Auth:OpenRegistration"] = "false" });

        var response = await closedFactory.CreateClient().PostAsJsonAsync(
            "/api/v1/auth/register",
            new { email = $"x-{Guid.NewGuid():N}@test.local", password = "a-long-password-1" });

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("code").GetString().ShouldBe("auth.registration_disabled");
    }

    [Fact]
    public async Task Password_forgot_always_accepts_and_reset_rejects_bad_tokens()
    {
        var client = CreateClient();

        var forgot = await client.PostAsJsonAsync(
            "/api/v1/auth/password/forgot", new { email = "nobody@test.local" });
        forgot.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        var reset = await client.PostAsJsonAsync(
            "/api/v1/auth/password/reset",
            new { email = AdminEmail, token = "bogus", newPassword = "another-long-pass-1" });
        reset.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task A_self_registered_account_lists_only_the_caves_open_to_every_signed_in_account()
    {
        // Invented caves, one per visibility, in a region of this test's own so the class's
        // shared database answers for these rows only. The owner is a full administrator, who
        // may bind a cave to any caving group.
        var tag = Guid.NewGuid().ToString("N")[..10];
        var region = $"SelfReg {tag}";
        var ownerEmail = $"selfreg-owner-{tag}@test.local";
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, ownerEmail);
        var owner = await AuthHelper.BearerClientAsync(factory, ownerEmail);

        long caveTypeId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caveTypeId = await db.CaveTypes.OrderBy(t => t.Id).Select(t => t.Id).FirstAsync();
        }

        var clubResponse = await owner.PostAsJsonAsync(
            "/api/v1/caving-groups", new { name = $"SelfReg club {tag}", description = (string?)null, website = (string?)null });
        var clubPayload = await clubResponse.Content.ReadAsStringAsync();
        clubResponse.StatusCode.ShouldBe(HttpStatusCode.Created, clubPayload);
        var clubId = JsonDocument.Parse(clubPayload).RootElement.GetProperty("id").GetGuid();

        async Task<Guid> CaveAsync(string visibility, Guid? cavingGroupId)
        {
            var response = await owner.PostAsJsonAsync("/api/v1/caves", new
            {
                name = $"SelfReg {visibility} {tag}",
                caveTypeId,
                region,
                visibility,
                cavingGroupId,
                locationProtected = false,
                explorationStatus = "Unknown",
                isShowCave = false,
            });
            var payload = await response.Content.ReadAsStringAsync();
            response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
            return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
        }

        var publicCave = await CaveAsync("public", null);
        var signedInCave = await CaveAsync("authenticated", null);
        var clubCave = await CaveAsync("cavingGroup", clubId);
        // Caving-group visibility with no group named and no parent. The seeded demonstration
        // cave of that visibility sits under a public karst area, which is a different case —
        // see the test after this one.
        var unboundClubCave = await CaveAsync("cavingGroup", null);
        var privateCave = await CaveAsync("private", null);

        // The self-service way, with this host's default settings: no default permission
        // groups and no caving group joined.
        var email = $"selfreg-{tag}@test.local";
        const string password = "a-long-password-1";
        (await CreateClient().PostAsJsonAsync(
            "/api/v1/auth/register", new { email, password, displayName = "Self Registered" }))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var registered = await AuthHelper.BearerClientAsync(factory, email, password);

        Guid userId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            userId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();

            // The unreadable state, stated rather than assumed: the account is in no caving group,
            // holds no administration and no grant over caves at all.
            var ctx = await RosterHelper.AccessContextOfAsync(db, userId);
            ctx.IsFullAdmin.ShouldBeFalse();
            ctx.CavingGroupIds.ShouldBeEmpty();
            ctx.Entries.ShouldNotContain(e => e.Domain == AccessDomain.Features);
        }

        async Task<List<Guid>> ListedAsync()
        {
            var listed = await registered.GetFromJsonAsync<JsonElement>(
                $"/api/v1/caves?region={Uri.EscapeDataString(region)}&pageSize=100");
            return listed.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        }

        // Public and signed-in caves only — never a caving group's cave, bound or unbound, and
        // never a private one.
        (await ListedAsync()).ShouldBe([publicCave, signedInCave], ignoreOrder: true);

        // The positive case in the same test: once the account is on the club's roster, the
        // club's cave is listed, and only that one is added.
        (await owner.PostAsJsonAsync($"/api/v1/caving-groups/{clubId}/members", new
        {
            caverId = await RosterHelper.CaverIdForAsync(factory, userId),
            role = "member",
        })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ListedAsync()).ShouldBe([publicCave, signedInCave, clubCave], ignoreOrder: true);
        (await ListedAsync()).ShouldNotContain(unboundClubCave);
        (await ListedAsync()).ShouldNotContain(privateCave);
    }

    [Fact]
    public async Task A_caving_group_cave_naming_no_group_is_read_only_by_its_editors_even_inside_a_public_area()
    {
        // The shape the demonstration data ships: a karst area anyone may read, and inside it a
        // cave whose visibility is "caving group" with no group named. That is an unfinished
        // record: until a group is named, only those who may edit the cave read it — not through
        // the public area around it, and not its entrance either, on any read path.
        var tag = Guid.NewGuid().ToString("N")[..10];
        var region = $"SelfRegNested {tag}";
        var ownerEmail = $"selfreg-nested-owner-{tag}@test.local";
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, ownerEmail);
        var owner = await AuthHelper.BearerClientAsync(factory, ownerEmail);

        var editorEmail = $"selfreg-nested-editor-{tag}@test.local";
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, editorEmail);
        var editor = await AuthHelper.BearerClientAsync(factory, editorEmail);

        long caveTypeId;
        long karstAreaTypeId;
        long entranceTypeId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caveTypeId = await db.CaveTypes.OrderBy(t => t.Id).Select(t => t.Id).FirstAsync();
            karstAreaTypeId = await db.FeatureTypes.Where(t => t.Code == "karst_area").Select(t => t.Id).SingleAsync();
            entranceTypeId = await db.EntranceTypes.Where(t => t.Code == "natural").Select(t => t.Id).SingleAsync();
        }

        var areaResponse = await owner.PostAsJsonAsync("/api/v1/features", new
        {
            kind = "generic",
            name = $"SelfRegNested area {tag}",
            featureTypeId = karstAreaTypeId,
            geometry = new
            {
                type = "Polygon",
                coordinates = new[]
                {
                    new[]
                    {
                        new[] { 25.42, 45.51 }, new[] { 25.46, 45.51 },
                        new[] { 25.46, 45.54 }, new[] { 25.42, 45.54 },
                        new[] { 25.42, 45.51 },
                    },
                },
            },
            visibility = "public",
        });
        var areaPayload = await areaResponse.Content.ReadAsStringAsync();
        areaResponse.StatusCode.ShouldBe(HttpStatusCode.Created, areaPayload);
        var areaId = JsonDocument.Parse(areaPayload).RootElement.GetProperty("id").GetGuid();

        async Task<Guid> CaveAsync(string visibility)
        {
            var response = await owner.PostAsJsonAsync("/api/v1/caves", new
            {
                name = $"SelfRegNested {visibility} {tag}",
                caveTypeId,
                region,
                visibility,
                cavingGroupId = (Guid?)null,
                parentId = areaId,
                locationProtected = false,
                explorationStatus = "Unknown",
                isShowCave = false,
            });
            var payload = await response.Content.ReadAsStringAsync();
            response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
            var caveId = JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();

            // An entrance inside the area, so the map has something to plot for the cave.
            var entrance = await owner.PostAsJsonAsync($"/api/v1/caves/{caveId}/entrances", new
            {
                name = (string?)null,
                entranceTypeId,
                isMain = true,
                geom = new { type = "Point", coordinates = new[] { visibility == "public" ? 25.43 : 25.44, 45.52 } },
                altitude = 500m,
                positionQuality = "Gps",
            });
            entrance.StatusCode.ShouldBe(HttpStatusCode.Created, await entrance.Content.ReadAsStringAsync());
            return caveId;
        }

        var publicChild = await CaveAsync("public");
        var clubChild = await CaveAsync("cavingGroup");

        var email = $"selfreg-nested-{tag}@test.local";
        const string password = "a-long-password-1";
        (await CreateClient().PostAsJsonAsync(
            "/api/v1/auth/register", new { email, password, displayName = "Self Registered" }))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var registered = await AuthHelper.BearerClientAsync(factory, email, password);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var userId = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
            var ctx = await RosterHelper.AccessContextOfAsync(db, userId);
            ctx.IsFullAdmin.ShouldBeFalse();
            ctx.CavingGroupIds.ShouldBeEmpty();
            ctx.Entries.ShouldNotContain(e => e.Domain == AccessDomain.Features);
        }

        async Task<List<Guid>> ListedAsync(HttpClient client) =>
            (await client.GetFromJsonAsync<JsonElement>(
                $"/api/v1/caves?region={Uri.EscapeDataString(region)}&pageSize=100"))
            .GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

        async Task<List<Guid>> FoundAsync(HttpClient client) =>
            (await client.GetFromJsonAsync<JsonElement>($"/api/v1/search?q={Uri.EscapeDataString(tag)}"))
            .GetProperty("features").EnumerateArray().Select(f => f.GetProperty("id").GetGuid()).ToList();

        async Task<List<Guid>> MappedCavesAsync(HttpClient client) =>
            (await client.GetFromJsonAsync<JsonElement>("/api/v1/map/cave-entrances?bbox=25.42,45.51,25.46,45.54&zoom=16"))
            .GetProperty("features").EnumerateArray()
            .Select(f => f.GetProperty("properties"))
            .Where(p => p.TryGetProperty("caveId", out var caveId) && caveId.ValueKind == JsonValueKind.String)
            .Select(p => p.GetProperty("caveId").GetGuid())
            .ToList();

        // The account that reads the area: the public cave under it on every path — the
        // positive case — and the unfinished one on none of them.
        (await ListedAsync(registered)).ShouldContain(publicChild);
        (await ListedAsync(registered)).ShouldNotContain(clubChild);
        (await registered.GetAsync($"/api/v1/caves/{publicChild}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await registered.GetAsync($"/api/v1/caves/{clubChild}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await FoundAsync(registered)).ShouldContain(publicChild);
        (await FoundAsync(registered)).ShouldNotContain(clubChild);
        (await MappedCavesAsync(registered)).ShouldContain(publicChild);
        (await MappedCavesAsync(registered)).ShouldNotContain(clubChild);

        // Those who may edit it still read it everywhere: an editor (through the editors' own
        // rule, not through the area) and the administrator who made it.
        foreach (var mayEdit in new[] { editor, owner })
        {
            (await ListedAsync(mayEdit)).ShouldContain(clubChild);
            (await mayEdit.GetAsync($"/api/v1/caves/{clubChild}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await FoundAsync(mayEdit)).ShouldContain(clubChild);
            (await MappedCavesAsync(mayEdit)).ShouldContain(clubChild);
        }
    }

    [Fact]
    public async Task A_public_cave_inside_an_area_naming_no_group_still_lends_its_entrance_its_audience()
    {
        // An area marked "caving group" with no group named stops the visibility cascade only for
        // what it admits: a cave inside it whose own visibility is public is read by its own right,
        // and its entrance — stored private, readable exactly when its cave is — has to follow it
        // on the entrance list and on the map, not vanish because the area above is unfinished.
        var tag = Guid.NewGuid().ToString("N")[..10];
        var ownerEmail = $"unnamed-area-owner-{tag}@test.local";
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, ownerEmail);
        var owner = await AuthHelper.BearerClientAsync(factory, ownerEmail);
        var readerEmail = $"unnamed-area-reader-{tag}@test.local";
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, readerEmail);
        var reader = await AuthHelper.BearerClientAsync(factory, readerEmail);

        long caveTypeId;
        long karstAreaTypeId;
        long entranceTypeId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caveTypeId = await db.CaveTypes.OrderBy(t => t.Id).Select(t => t.Id).FirstAsync();
            karstAreaTypeId = await db.FeatureTypes.Where(t => t.Code == "karst_area").Select(t => t.Id).SingleAsync();
            entranceTypeId = await db.EntranceTypes.Where(t => t.Code == "natural").Select(t => t.Id).SingleAsync();
        }

        var areaResponse = await owner.PostAsJsonAsync("/api/v1/features", new
        {
            kind = "generic",
            name = $"Unnamed area {tag}",
            featureTypeId = karstAreaTypeId,
            geometry = new
            {
                type = "Polygon",
                coordinates = new[]
                {
                    new[]
                    {
                        new[] { 25.62, 45.61 }, new[] { 25.66, 45.61 },
                        new[] { 25.66, 45.64 }, new[] { 25.62, 45.64 },
                        new[] { 25.62, 45.61 },
                    },
                },
            },
            visibility = "authenticated",
        });
        var areaPayload = await areaResponse.Content.ReadAsStringAsync();
        areaResponse.StatusCode.ShouldBe(HttpStatusCode.Created, areaPayload);
        var areaId = JsonDocument.Parse(areaPayload).RootElement.GetProperty("id").GetGuid();

        // The feature form refuses "caving group" with no group for an area, but imported and older
        // rows carry that shape, so it is set in storage.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.Features.Where(f => f.Id == areaId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(f => f.Visibility, Visibility.CavingGroup)
                    .SetProperty(f => f.CavingGroupId, (Guid?)null));
        }

        var caveResponse = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Public in unnamed {tag}",
            caveTypeId,
            visibility = "public",
            parentId = areaId,
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        var cavePayload = await caveResponse.Content.ReadAsStringAsync();
        caveResponse.StatusCode.ShouldBe(HttpStatusCode.Created, cavePayload);
        var caveId = JsonDocument.Parse(cavePayload).RootElement.GetProperty("id").GetGuid();

        var entranceResponse = await owner.PostAsJsonAsync($"/api/v1/caves/{caveId}/entrances", new
        {
            name = (string?)null,
            entranceTypeId,
            isMain = true,
            geom = new { type = "Point", coordinates = new[] { 25.64, 45.62 } },
            positionQuality = "Gps",
        });
        var entrancePayload = await entranceResponse.Content.ReadAsStringAsync();
        entranceResponse.StatusCode.ShouldBe(HttpStatusCode.Created, entrancePayload);
        var entranceId = JsonDocument.Parse(entrancePayload).RootElement.GetProperty("id").GetGuid();

        // The area itself is the unfinished record: the reader does not get it.
        (await reader.GetAsync($"/api/v1/features/{areaId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await reader.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var listed = await reader.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/entrances");
        listed.EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).ShouldContain(entranceId);

        var mapped = await reader.GetFromJsonAsync<JsonElement>(
            "/api/v1/map/cave-entrances?bbox=25.62,45.61,25.66,45.64&zoom=16");
        mapped.GetProperty("features").EnumerateArray()
            .Select(f => f.GetProperty("properties"))
            .Where(p => p.TryGetProperty("caveId", out var id) && id.ValueKind == JsonValueKind.String)
            .Select(p => p.GetProperty("caveId").GetGuid())
            .ShouldContain(caveId);
    }

    private static string BuildAuthorizeUrl(string challenge) =>
        "/connect/authorize" +
        "?client_id=silexgis-spa" +
        "&redirect_uri=" + Uri.EscapeDataString("http://localhost/auth/callback") +
        "&response_type=code" +
        "&scope=" + Uri.EscapeDataString("openid profile email roles offline_access") +
        "&code_challenge=" + challenge +
        "&code_challenge_method=S256" +
        "&state=teststate";

    private static (string Verifier, string Challenge) CreatePkce()
    {
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (verifier, challenge);
    }

    private static async Task<(string AccessToken, string RefreshToken)> ExchangeAsync(
        HttpClient client, Dictionary<string, string> form)
    {
        var response = await client.PostAsync("/connect/token", new FormUrlEncodedContent(form));
        var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload.ToString());
        return (payload.GetProperty("access_token").GetString()!,
                payload.GetProperty("refresh_token").GetString()!);
    }

    /// <summary>Signs in, walks the whole code+PKCE flow, and reads back the userinfo document.</summary>
    private async Task<JsonElement> UserInfoAsync(string email, string password)
    {
        var client = CreateClient();
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var pkce = CreatePkce();
        var authorize = await client.GetAsync(BuildAuthorizeUrl(pkce.Challenge));
        authorize.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var code = QueryHelpers.ParseQuery(authorize.Headers.Location!.Query)["code"].ToString();

        var tokens = await ExchangeAsync(client, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = "http://localhost/auth/callback",
            ["client_id"] = "silexgis-spa",
            ["code_verifier"] = pkce.Verifier,
        });

        return await GetJsonAsync(client, tokens.AccessToken, "/connect/userinfo");
    }

    private static Task<JsonElement> GetMeAsync(HttpClient client, string accessToken) =>
        GetJsonAsync(client, accessToken, "/api/v1/me");

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string accessToken, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new("Bearer", accessToken);
        var response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }
}
