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
using SilexGis.Domain.Activity;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Activity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// Signing in and out in the activity log: a sign-in is kept once, when its code becomes tokens,
/// under the sign-in it opens; renewing its tokens is not an act; signing out is kept under the
/// same sign-in; a refused password is a failed sign-in of the account it named, and an address
/// with no account is a visitor's failure that keeps nothing of the address.
/// </summary>
public sealed class ActivitySignInTests : IDisposable, IClassFixture<PostgresFixture>
{
    private const string SpaClient = "silexgis-spa";

    private readonly SilexGisApiFactory factory;

    public ActivitySignInTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString,
            new Dictionary<string, string?> { ["ActivityLog:Profile"] = "Basic" });

    [Fact]
    public async Task A_sign_in_is_kept_once_and_its_sign_out_under_the_same_sign_in()
    {
        var email = $"signin-{Guid.NewGuid():N}@t.local";
        var account = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, email);
        var (access, refresh) = await SignInAsync(email);
        var signIn = SignInOf(access);

        using (var renewed = await factory.CreateClient().PostAsync("/connect/token", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = SpaClient,
            })))
        {
            renewed.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using (var revoked = await factory.CreateClient().PostAsync("/connect/revoke", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["token"] = refresh, ["token_type_hint"] = "refresh_token", ["client_id"] = SpaClient,
            })))
        {
            revoked.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var acts = await ActsAsync(s => s.SignInSession == signIn);
        acts.Select(a => a.Event.Kind).ShouldBe([ActivityKind.SignedIn, ActivityKind.SignedOut], ignoreOrder: true);
        acts.ShouldAllBe(a => a.Session.UserId == account);
        acts.Single(a => a.Event.Kind == ActivityKind.SignedIn).Operation.ShouldBe("connectExchange");
        acts.Single(a => a.Event.Kind == ActivityKind.SignedOut).Operation.ShouldBe("connectRevoke");
    }

    [Fact]
    public async Task A_refused_password_is_a_failed_sign_in_of_its_account_and_an_unknown_address_a_visitors()
    {
        var email = $"signin-bad-{Guid.NewGuid():N}@t.local";
        var account = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, email);
        using var client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "not-the-password-1A!" }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var visitorKey = Guid.NewGuid().ToString("N");
        using var stranger = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email = $"nobody-{Guid.NewGuid():N}@t.local", password = "x" }),
        };
        stranger.Headers.Add("X-SilexGis-Visitor", visitorKey);
        (await client.SendAsync(stranger)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var mine = (await ActsAsync(s => s.UserId == account)).ShouldHaveSingleItem();
        mine.Event.Kind.ShouldBe(ActivityKind.SignInFailed);
        mine.Event.ProblemCode.ShouldBe("auth.invalid_credentials");
        mine.Operation.ShouldBe("authLogin");

        var theirs = (await ActsAsync(s => s.VisitorKey == visitorKey)).ShouldHaveSingleItem();
        theirs.Event.Kind.ShouldBe(ActivityKind.SignInFailed);
        theirs.Session.UserId.ShouldBeNull();
    }

    public void Dispose() => factory.Dispose();

    private async Task<(HttpClient Access, string Refresh)> SignInAsync(string email)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = AuthHelper.Password }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var authorize = await client.GetAsync(AuthHelper.AuthorizeUrl(challenge));
        var code = QueryHelpers.ParseQuery(authorize.Headers.Location!.Query)["code"].ToString();
        using var token = await client.PostAsync("/connect/token", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = "http://localhost/auth/callback",
                ["client_id"] = SpaClient,
                ["code_verifier"] = verifier,
            }));
        var payload = JsonDocument.Parse(await token.Content.ReadAsStringAsync()).RootElement;
        token.StatusCode.ShouldBe(HttpStatusCode.OK, payload.ToString());
        client.DefaultRequestHeaders.Authorization = new("Bearer", payload.GetProperty("access_token").GetString());
        return (client, payload.GetProperty("refresh_token").GetString()!);
    }

    private static Guid SignInOf(HttpClient client)
    {
        var payload = client.DefaultRequestHeaders.Authorization!.Parameter!.Split('.')[1];
        var json = JsonDocument.Parse(Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(payload))).RootElement;
        return Guid.Parse(json.GetProperty("oi_au_id").GetString()!);
    }

    private sealed record Act(ActivityEvent Event, string Operation, ActivitySession Session);

    private async Task<List<Act>> ActsAsync(System.Linq.Expressions.Expression<Func<ActivitySession, bool>> which)
    {
        await factory.Services.GetRequiredService<ActivityQueue>().FlushAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var sessions = await db.ActivitySessions.AsNoTracking().Where(which).ToListAsync();
        var ids = sessions.Select(s => s.Id).ToList();
        var events = await db.ActivityEvents.AsNoTracking().Where(e => ids.Contains(e.SessionId)).ToListAsync();
        var names = await db.ActivityOperations.AsNoTracking().ToDictionaryAsync(o => o.Id, o => o.Name);
        return events.Select(e => new Act(e, names[e.OperationId], sessions.Single(s => s.Id == e.SessionId))).ToList();
    }
}
