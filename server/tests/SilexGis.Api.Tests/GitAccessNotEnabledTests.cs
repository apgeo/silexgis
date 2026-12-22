// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;

namespace SilexGis.Api.Tests;

/// <summary>
/// An installation without a git server answers every route about one as before: the two that say
/// how it stands say there is none, every other one says so with its code, anybody signed out is
/// refused, and only full administrators reach the administration routes.
/// </summary>
public sealed class GitAccessNotEnabledTests(PostgresFixture postgres) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory = new(postgres.ConnectionString);

    private static readonly (string Method, string Path, object? Body)[] PersonRoutes =
    [
        ("POST", "/api/v1/me/git-account", new { username = "invented-caver" }),
        ("DELETE", "/api/v1/me/git-account", null),
        ("GET", "/api/v1/me/git-tokens", null),
        ("POST", "/api/v1/me/git-tokens", new { name = "laptop", access = "read" }),
        ("DELETE", $"/api/v1/me/git-tokens/{Guid.CreateVersion7()}", null),
    ];

    private static readonly (string Method, string Path, object? Body)[] AdministratorRoutes =
    [
        ("POST", "/api/v1/admin/git-server/sync", null),
        ("DELETE", "/api/v1/admin/git-server/repositories/invented-survey", new { confirm = "invented-survey" }),
        ("POST", $"/api/v1/admin/git-server/repositories/invented-survey/caves/{Guid.CreateVersion7()}/remove", new { confirm = "invented-survey" }),
        ("POST", $"/api/v1/admin/git-server/accounts/{Guid.CreateVersion7()}/revoke-tokens", null),
    ];

    [Fact]
    public async Task A_person_is_told_there_is_no_git_server_and_every_other_route_answers_not_enabled()
    {
        const string Email = "git-off-person@test.local";
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, Email);
        var client = await AuthHelper.BearerClientAsync(factory, Email);

        var access = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/git-account");
        access.GetProperty("enabled").GetBoolean().ShouldBeFalse();
        access.GetProperty("account").ValueKind.ShouldBe(JsonValueKind.Null);
        access.GetProperty("repositories").GetArrayLength().ShouldBe(0);

        foreach (var (method, path, body) in PersonRoutes)
        {
            var answer = await SendAsync(client, method, path, body);
            answer.StatusCode.ShouldBe(HttpStatusCode.Conflict, $"{method} {path}");
            (await CodeAsync(answer)).ShouldBe("git_server.not_enabled", $"{method} {path}");
        }

        foreach (var (method, path, body) in AdministratorRoutes.Append(("GET", "/api/v1/admin/git-server", null)))
        {
            (await SendAsync(client, method, path, body)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path}");
        }
    }

    [Fact]
    public async Task A_full_administrator_is_told_there_is_no_git_server_and_every_other_route_answers_not_enabled()
    {
        const string Email = "git-off-admin@test.local";
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, Email);
        var client = await AuthHelper.BearerClientAsync(factory, Email);

        var state = await client.GetFromJsonAsync<JsonElement>("/api/v1/admin/git-server");
        state.GetProperty("enabled").GetBoolean().ShouldBeFalse();
        state.GetProperty("repositories").GetArrayLength().ShouldBe(0);

        foreach (var (method, path, body) in AdministratorRoutes)
        {
            var answer = await SendAsync(client, method, path, body);
            answer.StatusCode.ShouldBe(HttpStatusCode.Conflict, $"{method} {path}");
            (await CodeAsync(answer)).ShouldBe("git_server.not_enabled", $"{method} {path}");
        }
    }

    [Fact]
    public async Task Nobody_signed_out_reaches_any_of_them()
    {
        using var anonymous = factory.CreateClient();
        foreach (var (method, path, body) in PersonRoutes.Concat(AdministratorRoutes)
            .Append(("GET", "/api/v1/me/git-account", null)).Append(("GET", "/api/v1/admin/git-server", null)))
        {
            (await SendAsync(anonymous, method, path, body)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{method} {path}");
        }
    }

    public void Dispose() => factory.Dispose();

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string path, object? body)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return client.SendAsync(request);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage answer) =>
        (await answer.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var code) ? code.GetString() : null;
}
