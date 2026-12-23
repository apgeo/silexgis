// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Api.Tests;

/// <summary>
/// Which addresses a build's git reaches. An address somebody typed is held to https and to the
/// internet — checked on the address it resolves to, and git then made to connect to exactly that
/// address. The installation's own git server is reached over http on the server's own network, by
/// a source only the server makes, which no request or row can make.
/// </summary>
public sealed class GitRemoteTrustTests : IDisposable
{
    private readonly string workRoot = Path.Combine(TestScratch.Root, $"silexgis-test-gittrust-{Guid.NewGuid():N}");

    public GitRemoteTrustTests() => Directory.CreateDirectory(workRoot);

    public void Dispose()
    {
        if (Directory.Exists(workRoot))
        {
            Directory.Delete(workRoot, recursive: true);
        }
    }

    [Fact]
    public void A_request_or_a_row_cannot_make_a_source_trusted()
    {
        var trusted = typeof(GitSource).GetProperty(nameof(GitSource.Trusted))!;
        (trusted.SetMethod?.IsPublic ?? false).ShouldBeFalse("anything that builds a source could say it is trusted");
        typeof(GitSource).GetConstructors()
            .SelectMany(c => c.GetParameters())
            .ShouldNotContain(p => string.Equals(p.Name, "trusted", StringComparison.OrdinalIgnoreCase));

        var bound = JsonSerializer.Deserialize<GitSource>(
            """{ "url": "http://127.0.0.1/x.git", "branch": "main", "trusted": true }""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        bound.Trusted.ShouldBeFalse();
    }

    [Fact]
    public void A_trusted_source_is_trusted_only_for_the_address_it_was_made_for()
    {
        var source = HostedRepositories.SourceOf(GitServer("http://git:3000"), "invented-survey", "main", "invented-token");

        source.Trusted.ShouldBeTrue();
        source.Url.ShouldBe("http://git:3000/silexgis/invented-survey.git");
        (source with { Url = "http://10.0.0.5/other.git" }).Trusted.ShouldBeFalse();
        (source with { Branch = "work" }).Trusted.ShouldBeTrue();
    }

    [Theory]
    [InlineData("http://127.0.0.1:{0}/x.git")]
    [InlineData("https://127.0.0.1:{0}/x.git")]
    [InlineData("http://localhost:{0}/x.git")]
    public async Task An_http_or_private_address_is_never_reached_by_a_source_somebody_typed(string address)
    {
        using var listener = new Listener();
        var source = new GitSource(string.Format(System.Globalization.CultureInfo.InvariantCulture, address, listener.Port), "main", null, null);

        await Should.ThrowAsync<PipelineGitException>(() => Remote().HeadAsync(source, workRoot, CancellationToken.None));

        listener.Connections.ShouldBe(0);
    }

    [Fact]
    public async Task A_trusted_source_reaches_the_git_server_over_http_on_the_servers_own_network()
    {
        using var listener = new Listener();
        var source = HostedRepositories.SourceOf(GitServer($"http://127.0.0.1:{listener.Port}"), "invented-survey", "main", "invented-token");

        await Should.ThrowAsync<PipelineGitException>(() => Remote().HeadAsync(source, workRoot, CancellationToken.None));

        listener.Connections.ShouldBeGreaterThan(0, "git was let through to the http address of the installation's own git server");
    }

    [Fact]
    public async Task Git_connects_to_the_address_that_was_checked_and_not_to_what_the_name_resolves_to_again()
    {
        // The check is told the name is a public address; asked again, the system resolves it to this
        // machine. Git must go where the check looked.
        using var listener = new Listener();
        var remote = Remote(gitTimeout: TimeSpan.FromSeconds(4), resolve: (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.0.2.1") }));
        var source = new GitSource($"https://localhost:{listener.Port}/x.git", "main", null, null);

        await Should.ThrowAsync<PipelineGitException>(() => remote.HeadAsync(source, workRoot, CancellationToken.None));

        listener.Connections.ShouldBe(0, "git resolved the name a second time and reached an address the check never saw");
    }

    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("127.0.0.1")]
    [InlineData("100.64.0.1")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::ffff:192.168.1.1")]
    [InlineData("64:ff9b::a00:1")]
    [InlineData("2002:a00:1::1")]
    [InlineData("::10.0.0.1")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    [InlineData("8.8.8.8")]
    [InlineData("2606:4700::1111")]
    public void A_builds_rule_for_the_servers_own_networks_is_the_one_every_outgoing_call_is_held_to(string address)
    {
        var ip = IPAddress.Parse(address);

        GitRemote.Internal(ip).ShouldBe(MessagingEndpointRules.IsInternal(ip), address);
    }

    private static GitRemote Remote(TimeSpan? gitTimeout = null, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        var options = Options.Create(new PipelineOptions { GitTimeout = gitTimeout ?? TimeSpan.FromSeconds(20) });
        return resolve is null
            ? new GitRemote(options, NullLogger<GitRemote>.Instance)
            : new GitRemote(options, NullLogger<GitRemote>.Instance) { Resolve = resolve };
    }

    private static GitServerOptions GitServer(string internalUrl) => new() { Enabled = true, InternalUrl = internalUrl };

    /// <summary>A port on this machine that counts who connects to it and answers nothing.</summary>
    private sealed class Listener : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private int connections;

        public Listener()
        {
            listener.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public int Connections => Volatile.Read(ref connections);

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
            stop.Dispose();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(stop.Token);
                    Interlocked.Increment(ref connections);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // Stopped.
            }
        }
    }
}
