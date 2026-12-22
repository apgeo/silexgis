// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Api.Tests;

/// <summary>
/// A fetch from the installation's own git server refused because the one account SilexGIS reads it
/// with may not sign in is a refused credential, <c>pipeline.git_auth</c> — not a missing repository
/// and not "unreachable". The server answers such a fetch with a page that is no repository, which
/// git reads as one whose hash algorithm it cannot tell; from an address somebody typed, the same
/// words mean nothing in particular.
/// </summary>
public sealed class HostedFetchClassificationTests : IDisposable
{
    private const string Said = "fatal: repository 'http://git:3000/silexgis/x.git/': could not determine hash algorithm; is this a git repository?";

    private readonly string workRoot = Path.Combine(TestScratch.Root, $"silexgis-test-gitclass-{Guid.NewGuid():N}");

    public HostedFetchClassificationTests() => Directory.CreateDirectory(workRoot);

    public void Dispose()
    {
        if (Directory.Exists(workRoot))
        {
            Directory.Delete(workRoot, recursive: true);
        }
    }

    [Fact]
    public async Task A_fetch_from_the_git_server_that_answers_with_a_page_that_is_no_repository_is_a_refused_credential()
    {
        using var server = new PageServer();
        var source = HostedRepositories.SourceOf(
            new GitServerOptions { Enabled = true, InternalUrl = $"http://127.0.0.1:{server.Port}" }, "invented-survey", "main", "invented-token");
        var remote = new GitRemote(Options.Create(new PipelineOptions { GitTimeout = TimeSpan.FromSeconds(20) }), NullLogger<GitRemote>.Instance);

        using var archive = new MemoryStream();
        var fetched = await Should.ThrowAsync<PipelineGitException>(() => remote.ArchiveAsync(source, workRoot, archive, CancellationToken.None));
        var looked = await Should.ThrowAsync<PipelineGitException>(() => remote.HeadAsync(source, workRoot, CancellationToken.None));

        fetched.Code.ShouldBe(GitRemote.AuthCode, "a build's fetch");
        looked.Code.ShouldBe(GitRemote.AuthCode, "a poll's look");
        server.Requests.ShouldBeGreaterThan(0, "the fixture: git asked the stand-in");
    }

    [Fact]
    public void The_same_words_from_an_address_somebody_typed_are_not_a_refused_credential()
    {
        var typed = new GitSource("https://git.example.invalid/x.git", "main", null, null);
        var hosted = HostedRepositories.SourceOf(new GitServerOptions { Enabled = true }, "x", "main", "invented-token");

        GitRemote.Classify(Said, typed).Code.ShouldNotBe(GitRemote.AuthCode);
        GitRemote.Classify(Said, hosted).Code.ShouldBe(GitRemote.AuthCode);
        GitRemote.Classify("fatal: could not read Username for 'https://git.example.invalid': terminal prompts disabled", typed)
            .Code.ShouldBe(GitRemote.AuthCode, "the fixture: a refused token from anywhere is still one");
    }

    /// <summary>A port on this machine that answers every request with a sign-in page, as the git server does an account it forbids.</summary>
    private sealed class PageServer : IDisposable
    {
        // Indented as the server's pages are: a line with a tab is what git, reading the page as a
        // list of refs, tries to take a hash from.
        private const string Page = "<!DOCTYPE html>\n<html>\n\t<body>\n\t\tThis account is prohibited from signing in.\n\t</body>\n</html>\n";
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private int requests;

        public PageServer()
        {
            listener.Start();
            _ = ServeAsync();
        }

        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public int Requests => Volatile.Read(ref requests);

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
            stop.Dispose();
        }

        private async Task ServeAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(stop.Token);
                    var stream = client.GetStream();
                    var buffer = new byte[8192];
                    _ = await stream.ReadAsync(buffer, stop.Token);
                    Interlocked.Increment(ref requests);
                    var body = Encoding.UTF8.GetBytes(Page);
                    var head = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(head, stop.Token);
                    await stream.WriteAsync(body, stop.Token);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException or IOException)
            {
                // Stopped.
            }
        }
    }
}
