// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Auth;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Infrastructure.Identity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// A sign-in that has been ended is refused on its next request, not when its token runs out.
/// </summary>
/// <remarks>
/// <para>
/// An access token is a signed document that lives a quarter of an hour. Checked by its signature
/// alone, it went on opening everything for the rest of that time after its sign-in was over — on
/// the phone somebody had just reported stolen, and for the account an administrator had just shut
/// out. Each test here holds an access token, shows that it is taken, ends the sign-in one way, and
/// presents the same token again.
/// </para>
/// <para>
/// The other half is what must not be ended with it: another sign-in of the same account when one
/// signs out, a sign-in renewed after a lock is lifted, the work of somebody whose password a
/// stranger is guessing at, and a personal access key a password change was not asked to withdraw.
/// </para>
/// </remarks>
public sealed class EndedSignInTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string NewPassword = "integration-test-pass-2";
    private const string DeviceRedirectUri = "http://127.0.0.1:54321/callback";

    private readonly CommandCounter commands = new();
    private readonly SilexGisApiFactory factory;
    private readonly string tag = Guid.NewGuid().ToString("N")[..8];

    private HttpClient admin = null!;

    public EndedSignInTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?> { ["Auth:RateLimitPerMinute"] = "200" },
            services => services.ConfigureDbContext<SilexGisDbContext>(o => o.AddInterceptors(commands)));

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, Email("adm"));
        admin = await AuthHelper.BearerClientAsync(factory, Email("adm"));
    }

    [Fact]
    public async Task Signing_out_ends_that_sign_in_at_once_and_no_other()
    {
        await AccountAsync("out");
        var phone = await SignInAsync("out");
        var otherPhone = await SignInAsync("out");
        await ShouldBeTakenAsync(phone.Access);

        using var anonymous = factory.CreateClient();
        (await anonymous.PostAsync("/connect/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["token"] = phone.Refresh,
            ["token_type_hint"] = "refresh_token",
            ["client_id"] = IdentitySeeder.SpeleoLocClientId,
        }))).StatusCode.ShouldBe(HttpStatusCode.OK);

        await ShouldBeRefusedAsync(phone.Access);
        await ShouldBeTakenAsync(otherPhone.Access);
    }

    [Fact]
    public async Task A_password_change_ends_every_sign_in_at_once_and_leaves_the_access_keys()
    {
        await AccountAsync("chg");
        var phone = await SignInAsync("chg");
        var web = await AuthHelper.BearerClientAsync(factory, Email("chg"));
        var key = await AuthHelper.CreateAccessKeyAsync(web);
        await ShouldBeTakenAsync(phone.Access);

        (await web.PutAsJsonAsync("/api/v1/me/password",
            new { currentPassword = AuthHelper.Password, newPassword = NewPassword })).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await ShouldBeRefusedAsync(phone.Access);
        (await web.GetAsync("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // The device's key is a credential of its own and was not asked about.
        using var device = AuthHelper.AccessKeyClient(factory, key);
        (await device.GetAsync("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Signing in with the new password works as ever.
        await ShouldBeTakenAsync((await SignInAsync("chg", NewPassword)).Access);
    }

    [Fact]
    public async Task A_password_reset_ends_every_sign_in_at_once()
    {
        await AccountAsync("rst");
        var phone = await SignInAsync("rst");
        await ShouldBeTakenAsync(phone.Access);

        using var anonymous = factory.CreateClient();
        (await anonymous.PostAsJsonAsync("/api/v1/auth/password/reset",
            new { email = Email("rst"), token = await ResetTokenAsync(Email("rst")), newPassword = NewPassword }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await ShouldBeRefusedAsync(phone.Access);
    }

    [Fact]
    public async Task An_administrators_lock_stops_the_account_at_once_and_lifting_it_lets_the_device_renew()
    {
        var id = await AccountAsync("lck");
        var phone = await SignInAsync("lck");
        await ShouldBeTakenAsync(phone.Access);

        (await admin.PutAsJsonAsync($"/api/v1/users/{id}", new { locked = true })).StatusCode.ShouldBe(HttpStatusCode.OK);

        await ShouldBeRefusedAsync(phone.Access);
        (await RefreshAsync(phone.Refresh)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Suspended, not ended: a device keeps its refresh token through a lock and needs no password
        // once it is lifted. The old access token stays stopped; the renewed one is taken.
        (await admin.PutAsJsonAsync($"/api/v1/users/{id}", new { locked = false })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await ShouldBeRefusedAsync(phone.Access);
        var renewed = await RefreshAsync(phone.Refresh);
        renewed.StatusCode.ShouldBe(HttpStatusCode.OK);
        await ShouldBeTakenAsync((await TokensOf(renewed)).Access);
    }

    [Fact]
    public async Task Guessing_at_an_accounts_password_does_not_interrupt_the_person_signed_in()
    {
        var id = await AccountAsync("gss");
        var phone = await SignInAsync("gss");

        using var stranger = factory.CreateClient();
        for (var i = 0; i < 6; i++)
        {
            await stranger.PostAsJsonAsync("/api/v1/auth/login", new { email = Email("gss"), password = "not-the-password" });
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<SilexGisUser>>();
            (await users.IsLockedOutAsync((await users.FindByIdAsync(id.ToString()))!)).ShouldBeTrue();
        }

        await ShouldBeTakenAsync(phone.Access);
    }

    [Fact]
    public async Task Deleting_an_account_ends_its_sign_ins_at_once()
    {
        var id = await AccountAsync("del");
        var phone = await SignInAsync("del");
        await ShouldBeTakenAsync(phone.Access);

        (await admin.DeleteAsync($"/api/v1/users/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await ShouldBeRefusedAsync(phone.Access);
        (await RefreshAsync(phone.Refresh)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_administrators_reset_of_the_second_factor_ends_every_sign_in_at_once()
    {
        var id = await AccountAsync("tfa");
        var phone = await SignInAsync("tfa");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(u => u.TwoFactorEmailEnabled, true).SetProperty(u => u.TwoFactorEnabled, true));
        }

        await ShouldBeTakenAsync(phone.Access);

        (await admin.PostAsync($"/api/v1/users/{id}/two-factor/reset", null)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await ShouldBeRefusedAsync(phone.Access);
    }

    [Fact]
    public async Task The_token_store_is_asked_once_per_signed_in_request_and_not_for_a_visitor()
    {
        await AccountAsync("cst");
        var phone = await SignInAsync("cst");

        // A route that reads nothing itself, so what a signed-in request adds to a visitor's is the
        // sign-in's own. The first requests warm what the application reads once.
        using var client = Bearer(phone.Access);
        (await client.GetAsync("/api/v1/about")).StatusCode.ShouldBe(HttpStatusCode.OK);
        using var visitor = factory.CreateClient();
        (await visitor.GetAsync("/api/v1/about")).StatusCode.ShouldBe(HttpStatusCode.OK);

        commands.Reset();
        (await visitor.GetAsync("/api/v1/about")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var asVisitor = commands.Count;
        commands.Reset();
        (await client.GetAsync("/api/v1/about")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (commands.Count - asVisitor).ShouldBe(1);
    }

    private string Email(string who) => $"ended-{who}-{tag}@test.local";

    private Task<Guid> AccountAsync(string who) => AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, Email(who));

    private HttpClient Bearer(string accessToken)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", accessToken);
        return client;
    }

    private async Task ShouldBeTakenAsync(string accessToken)
    {
        using var client = Bearer(accessToken);
        (await client.GetAsync("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private async Task ShouldBeRefusedAsync(string accessToken)
    {
        // Two routes: the account's own, which reads the account and could refuse on its own
        // grounds, and one that asks only whether the caller is signed in.
        using var client = Bearer(accessToken);
        (await client.GetAsync("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await client.GetAsync("/connect/userinfo")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    /// <summary>Signs in as the phone application does, and returns what it is handed.</summary>
    private async Task<(string Access, string Refresh)> SignInAsync(string who, string password = AuthHelper.Password)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { email = Email(who), password }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var authorize = await client.GetAsync(
            $"/connect/authorize?client_id={IdentitySeeder.SpeleoLocClientId}"
            + "&redirect_uri=" + Uri.EscapeDataString(DeviceRedirectUri)
            + "&response_type=code&scope=" + Uri.EscapeDataString("openid profile email roles offline_access")
            + $"&code_challenge={challenge}&code_challenge_method=S256&state=s");
        authorize.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        var token = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = QueryHelpers.ParseQuery(authorize.Headers.Location!.Query)["code"].ToString(),
            ["redirect_uri"] = DeviceRedirectUri,
            ["client_id"] = IdentitySeeder.SpeleoLocClientId,
            ["code_verifier"] = verifier,
        }));
        token.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await TokensOf(token);
    }

    private async Task<HttpResponseMessage> RefreshAsync(string refreshToken)
    {
        using var client = factory.CreateClient();
        return await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = IdentitySeeder.SpeleoLocClientId,
        }));
    }

    private static async Task<(string Access, string Refresh)> TokensOf(HttpResponseMessage response)
    {
        var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return (payload.GetProperty("access_token").GetString()!, payload.GetProperty("refresh_token").GetString()!);
    }

    private async Task<string> ResetTokenAsync(string email)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SilexGisUser>>();
        return await users.GeneratePasswordResetTokenAsync((await users.FindByEmailAsync(email))!);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        admin?.Dispose();
        factory.Dispose();
    }
}
