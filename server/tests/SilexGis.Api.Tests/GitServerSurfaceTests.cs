// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests;

/// <summary>
/// What the git server's code shows of itself around its calls: no address of a call written to the
/// log, since an address names people's git accounts and repositories; the sign-in rate limit spent
/// only by the routes that hand out or change a credential; and the one maker of a trusted source
/// out of reach of other assemblies.
/// </summary>
/// <remarks>Every name is invented; the git server is an address nothing answers.</remarks>
public sealed class GitServerSurfaceTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task A_call_to_the_git_server_writes_no_address_to_the_log()
    {
        var logs = new LogCapture();
        using var factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Pipeline:GitServer:Enabled"] = "true",
                ["Pipeline:GitServer:InternalUrl"] = "http://127.0.0.1:9",
                ["Pipeline:GitServer:PublicUrl"] = "https://git.club.invalid",
                ["Pipeline:GitServer:ServicePassword"] = "invented-service-password",
            },
            services =>
            {
                services.AddSingleton<ILogEventSink>(logs);
                JobWorkers.RemoveFrom(services);
                foreach (var hosted in services.Where(s => s.ImplementationType == typeof(GitServerScheduler)).ToList())
                {
                    services.Remove(hosted);
                }
            });
        var client = factory.Services.GetRequiredService<IHttpClientFactory>().CreateClient(ForgejoGitServer.HttpClientName);
        logs.Clear();

        await Should.ThrowAsync<HttpRequestException>(() => client.GetAsync("api/v1/users/invented-account-name/tokens"));

        logs.Lines.ShouldNotContain(l => l.Contains("invented-account-name", StringComparison.Ordinal));
    }

    [Fact]
    public void The_sign_in_rate_limit_is_spent_by_the_routes_that_change_a_credential_and_not_by_those_that_read()
    {
        using var factory = new SilexGisApiFactory(postgres.ConnectionString);
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } text && (text.Contains("/me/git-account", StringComparison.Ordinal) || text.Contains("/me/git-tokens", StringComparison.Ordinal)))
            .ToList();
        endpoints.Count.ShouldBeGreaterThanOrEqualTo(5, "the fixture: the person's git routes");

        foreach (var endpoint in endpoints)
        {
            var method = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single();
            var policy = endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
            policy.ShouldBe(method == HttpMethods.Get ? null : "auth", $"{method} {endpoint.RoutePattern.RawText}");
        }
    }

    [Fact]
    public async Task A_set_up_token_the_set_up_script_left_behind_is_deleted_when_the_service_token_is_made()
    {
        using var world = new GitAccessWorld(postgres.ConnectionString);
        var service = world.Server.ServiceUserId;
        await world.Server.CreateTokenAsync(service, "silexgis-set-up-20261223000000-42", Domain.GitAccess.GitTokenAccess.Write, CancellationToken.None);
        await world.Server.CreateTokenAsync(service, "kept-by-hand", Domain.GitAccess.GitTokenAccess.Read, CancellationToken.None);

        await world.SyncAsync();

        var names = (await world.Server.ListTokensAsync(service, CancellationToken.None)).Select(t => t.Name).ToList();
        names.ShouldNotContain(n => n.StartsWith(GitServerBootstrap.SetUpTokenPrefix, StringComparison.Ordinal));
        names.ShouldContain("kept-by-hand", "only the script's own leftovers go");
        names.ShouldContain(n => n.StartsWith(GitServerBootstrap.ServiceTokenPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public void The_maker_of_a_trusted_source_is_not_public()
    {
        typeof(HostedRepositories).GetMethod(nameof(HostedRepositories.SourceOf), BindingFlags.Public | BindingFlags.Static).ShouldBeNull();
    }
}
