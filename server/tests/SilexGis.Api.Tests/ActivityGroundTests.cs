// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;

namespace SilexGis.Api.Tests;

/// <summary>
/// The two facts the activity log stands on, pinned before anything is built on them: every
/// request carries a W3C trace id whether or not telemetry is exported, and the error answer gives
/// it back; and an access token names the sign-in it belongs to, the same across renewals and
/// different for the next sign-in.
/// </summary>
public sealed class ActivityGroundTests : IDisposable, IClassFixture<PostgresFixture>
{
    private const string SpaClient = "silexgis-spa";
    private const string SpaRedirect = "http://localhost/auth/callback";

    private readonly SilexGisApiFactory factory;

    public ActivityGroundTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    [Fact]
    public async Task An_error_answer_carries_the_trace_id_the_request_came_with_while_nothing_is_exported()
    {
        var email = $"ground-trace-{Guid.NewGuid():N}@t.local";
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, email);
        using var client = await AuthHelper.BearerClientAsync(factory, email);
        var traceId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/caves/{Guid.NewGuid()}");
        request.Headers.Add("traceparent", $"00-{traceId}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))}-01");
        using var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("traceId").GetString().ShouldNotBeNull().ShouldContain(traceId);
    }

    [Fact]
    public async Task An_access_token_names_its_sign_in_the_same_after_renewal_and_differently_for_the_next()
    {
        var email = $"ground-signin-{Guid.NewGuid():N}@t.local";
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, email);

        var (firstAccess, firstRefresh) = await SignInAsync(email);
        var (secondAccess, _) = await SignInAsync(email);

        using var renewed = await factory.CreateClient().PostAsync("/connect/token", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = firstRefresh,
                ["client_id"] = SpaClient,
            }));
        renewed.StatusCode.ShouldBe(HttpStatusCode.OK, await renewed.Content.ReadAsStringAsync());
        var renewedAccess = (await renewed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access_token").GetString()!;

        var first = Claims(firstAccess);
        var signIn = first.GetProperty("oi_au_id").GetString();
        signIn.ShouldNotBeNullOrEmpty();
        Claims(renewedAccess).GetProperty("oi_au_id").GetString().ShouldBe(signIn);
        Claims(secondAccess).GetProperty("oi_au_id").GetString().ShouldNotBe(signIn);

        // The client the token was issued to, which is how a phone app is told from the web page.
        var clientId = first.TryGetProperty("client_id", out var c) ? c.GetString()
            : first.TryGetProperty("oi_prst", out var p) ? p.GetString() : null;
        clientId.ShouldBe(SpaClient);
    }

    public void Dispose() => factory.Dispose();

    private static JsonElement Claims(string accessToken)
    {
        var parts = accessToken.Split('.');
        parts.Length.ShouldBe(3, "the access token is expected to be a signed, unencrypted token");
        return JsonSerializer.Deserialize<JsonElement>(WebEncoders.Base64UrlDecode(parts[1]));
    }

    private async Task<(string Access, string Refresh)> SignInAsync(string email)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = AuthHelper.Password }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var authorize = await client.GetAsync(AuthHelper.AuthorizeUrl(challenge));
        authorize.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var code = QueryHelpers.ParseQuery(authorize.Headers.Location!.Query)["code"].ToString();

        using var token = await client.PostAsync("/connect/token", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = SpaRedirect,
                ["client_id"] = SpaClient,
                ["code_verifier"] = verifier,
            }));
        var payload = await token.Content.ReadFromJsonAsync<JsonElement>();
        token.StatusCode.ShouldBe(HttpStatusCode.OK, payload.ToString());
        return (payload.GetProperty("access_token").GetString()!, payload.GetProperty("refresh_token").GetString()!);
    }
}
