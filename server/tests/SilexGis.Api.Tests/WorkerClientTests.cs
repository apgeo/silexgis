// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.TherionService.Worker;

namespace SilexGis.Api.Tests;

/// <summary>
/// The build worker's HTTP client: which failures are tried again and how patiently, which end the
/// task and which the program, and that its token goes to no address but the one it was given.
/// </summary>
public sealed class WorkerClientTests : IDisposable
{
    private readonly WorkerLog log = new();
    private readonly List<TimeSpan> pauses = [];
    private readonly string scratch = WorkerStage.NewWork();

    public void Dispose() => Directory.Delete(scratch, recursive: true);

    [Fact]
    public async Task Nobody_answering_is_tried_again_with_growing_pauses()
    {
        var calls = 0;
        var server = new WorkerServerStandIn { Instead = _ => ++calls <= 8 ? throw new HttpRequestException("Nobody answers.") : null };
        using var client = Client(server);

        (await client.HelloAsync(Announcement(), CancellationToken.None)).Worker.Name.ShouldBe("invented-box");

        // From one second to thirty, doubling, each moved by a fifth at most.
        pauses.Count.ShouldBe(8);
        double[] expected = [1, 2, 4, 8, 16, 30, 30, 30];
        foreach (var (pause, seconds) in pauses.Zip(expected))
        {
            pause.TotalSeconds.ShouldBeInRange(seconds * 0.8, Math.Min(30, seconds * 1.2));
        }
    }

    [Theory]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(429)]
    public async Task A_server_that_is_not_itself_now_is_tried_again(int status)
    {
        var calls = 0;
        var server = new WorkerServerStandIn { Instead = _ => ++calls == 1 ? WorkerServerHandler.Refuses(status) : null };
        using var client = Client(server);

        await client.HelloAsync(Announcement(), CancellationToken.None);

        calls.ShouldBe(2);
    }

    [Theory]
    [InlineData(400, WorkerProtocol.InvalidMessage)]
    [InlineData(404, WorkerProtocol.Disabled)]
    [InlineData(403, null)]
    public async Task A_refusal_is_not_tried_again(int status, string? code)
    {
        var server = new WorkerServerStandIn { Instead = _ => WorkerServerHandler.Refuses(status, code) };
        using var client = Client(server);

        var refused = await Should.ThrowAsync<WorkerRefusedException>(() => client.HelloAsync(Announcement(), CancellationToken.None));

        (refused.Status, refused.Code).ShouldBe((status, code));
        server.Calls.Count.ShouldBe(1);
        pauses.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refused_token_and_another_protocol_end_the_program()
    {
        async Task<int> EndOfAsync(Func<HttpResponseMessage> answer)
        {
            var server = new WorkerServerStandIn { Instead = _ => answer() };
            using var client = Client(server);
            var end = await Should.ThrowAsync<WorkerEndException>(() => client.HelloAsync(Announcement(), CancellationToken.None));
            server.Calls.Count.ShouldBe(1);
            return end.ExitCode;
        }

        (await EndOfAsync(() => WorkerServerHandler.Refuses(401, WorkerProtocol.Unauthorized))).ShouldBe(3);
        (await EndOfAsync(() => WorkerServerHandler.Refuses(400, WorkerProtocol.ProtocolUnsupported, 2, 3))).ShouldBe(4);
        // A server that answers, and says that this worker's protocol is not among those it speaks.
        (await EndOfAsync(() => WorkerServerHandler.Says(WorkerServerStandIn.Hello() with { ProtocolMin = 2, ProtocolMax = 3 }))).ShouldBe(4);
    }

    [Fact]
    public async Task An_answer_that_is_not_the_protocols_is_nobodys()
    {
        foreach (var body in new[] { "<html>Sign in to the network</html>", "{}", "[]", """{"protocol":1,"worker":"someone"}""" })
        {
            var server = new WorkerServerStandIn { Instead = _ => WorkerServerHandler.Json(200, body) };
            using var client = Client(server);

            await Should.ThrowAsync<WorkerUnreachableException>(() => client.HelloAsync(Announcement(), CancellationToken.None, tries: 2));

            server.Calls.Count.ShouldBe(2);
        }
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task A_redirect_is_not_followed(int status)
    {
        // Over real sockets, with the program's own way to the network: only that would follow one.
        await using var elsewhere = await LocalWebhookReceiver.StartAsync();
        await using var server = await LocalWebhookReceiver.StartAsync();
        server.Answer = _ => new ReceiverAnswer(status, Location: elsewhere.BaseUrl + "/api/v1/pipeline-workers/hello");
        using var client = new WorkerClient(new Uri(server.BaseUrl), WorkerServerHandler.Token, WorkerClient.Handler(), Settings(), log.For<WorkerClient>());

        var refused = await Should.ThrowAsync<WorkerRefusedException>(() => client.HelloAsync(Announcement(), CancellationToken.None, tries: 1));

        refused.Status.ShouldBe(status);
        server.Received.ShouldHaveSingleItem().Headers["Authorization"].ShouldBe("Bearer " + WorkerServerHandler.Token);
        elsewhere.Received.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_server_below_a_path_is_called_there()
    {
        await using var server = await LocalWebhookReceiver.StartAsync();
        server.Answer = _ => new ReceiverAnswer(404);
        using var client = new WorkerClient(new Uri(server.BaseUrl + "/caves/"), WorkerServerHandler.Token, WorkerClient.Handler(), Settings(), log.For<WorkerClient>());

        await Should.ThrowAsync<WorkerRefusedException>(() => client.WaitingAsync(CancellationToken.None));

        server.Received.ShouldHaveSingleItem().PathAndQuery.ShouldBe("/caves/api/v1/pipeline-workers/waiting");
    }

    [Fact]
    public async Task A_message_nobody_answers_in_time_is_tried_again()
    {
        var calls = 0;
        var server = new WorkerServerStandIn { Before = _ => ++calls == 1 ? Task.Delay(Timeout.Infinite) : Task.CompletedTask };
        using var client = Client(server, s => s with { MessageTimeout = TimeSpan.FromMilliseconds(100) });

        await client.HelloAsync(Announcement(), CancellationToken.None);

        calls.ShouldBe(2);
    }

    [Fact]
    public async Task A_claim_is_waited_for_as_long_as_it_asked_to_be_held()
    {
        var server = new WorkerServerStandIn { Before = _ => Task.Delay(TimeSpan.FromMilliseconds(400)), EmptyClaims = -1 };
        using var client = Client(server, s => s with { MessageTimeout = TimeSpan.FromMilliseconds(100) });

        (await client.ClaimAsync(Claim(waitSeconds: 5), CancellationToken.None)).ShouldBeNull();
        await Should.ThrowAsync<WorkerUnreachableException>(() => client.ClaimAsync(Claim(waitSeconds: 0), CancellationToken.None));
    }

    [Theory]
    [InlineData("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01", true)]
    [InlineData("invented", false)]
    [InlineData(null, false)]
    public async Task The_trace_a_claim_was_answered_with_goes_back_with_every_call_about_the_task(string? said, bool sentBack)
    {
        using var server = new Traced(new WorkerServerStandIn(), said);
        using var client = Client(server);

        await client.HelloAsync(Announcement(), CancellationToken.None);
        var task = (await client.ClaimAsync(Claim(waitSeconds: 0), CancellationToken.None)).ShouldNotBeNull();
        await client.DownloadAsync(task, task.Inputs[0], Path.Combine(scratch, "input"), CancellationToken.None);

        task.TraceParent.ShouldBe(sentBack ? said : null, "what is no trace is as good as none");
        server.Sent.ShouldBe([null, null, sentBack ? said : null]);
    }

    /// <summary>The stand-in server, answering a claim with a trace and noting the one each request names.</summary>
    private sealed class Traced(HttpMessageHandler server, string? trace) : DelegatingHandler(server)
    {
        public List<string?> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent.Add(request.Headers.TryGetValues("traceparent", out var named) ? string.Join(",", named) : null);
            var response = await base.SendAsync(request, cancellationToken);
            if (trace is not null && request.RequestUri!.AbsolutePath.EndsWith("/claim", StringComparison.Ordinal))
            {
                response.Headers.TryAddWithoutValidation("traceresponse", trace);
            }

            return response;
        }
    }

    [Fact]
    public async Task A_download_that_breaks_off_is_asked_for_again_whole()
    {
        var content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("invented ", 40_000)));
        var calls = 0;
        var server = new WorkerServerStandIn
        {
            Instead = _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = ++calls switch
                {
                    1 => new StreamContent(new BreakingStream(content, 100_000, stall: false)),
                    2 => new StreamContent(new BreakingStream(content, 100_000, stall: true)),
                    _ => new ByteArrayContent(content),
                },
            },
        };
        using var client = Client(server, s => s with { StallTimeout = TimeSpan.FromMilliseconds(100) });
        var destination = Path.Combine(scratch, "in", "source", "source.tar");

        await client.DownloadAsync(Offer(), Input(content), destination, CancellationToken.None);

        calls.ShouldBe(3);
        (await File.ReadAllBytesAsync(destination)).ShouldBe(content);
        Directory.GetFiles(Path.GetDirectoryName(destination)!).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("shorter")]
    [InlineData("another file of the same length!")]
    [InlineData("a file that is longer than the one that the task names")]
    public async Task A_download_that_is_another_file_is_not_kept_and_not_asked_for_again(string sent)
    {
        var named = Encoding.UTF8.GetBytes("the file that the task names now");
        var server = new WorkerServerStandIn { Instead = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sent) } };
        using var client = Client(server);

        await Should.ThrowAsync<WorkerInputMismatchException>(
            () => client.DownloadAsync(Offer(), Input(named), Path.Combine(scratch, "source.tar"), CancellationToken.None));

        server.Calls.Count.ShouldBe(1);
        Directory.GetFiles(scratch).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_upload_says_its_length_and_its_hash_and_is_sent_again_whole()
    {
        var calls = 0;
        var server = new WorkerServerStandIn
        {
            Instead = _ => ++calls switch
            {
                1 => throw new HttpRequestException("The connection was closed."),
                2 => WorkerServerHandler.Refuses(409, WorkerProtocol.TooManyUploads),
                3 => WorkerServerHandler.Refuses(422, WorkerProtocol.ChecksumMismatch),
                _ => null,
            },
        };
        using var client = Client(server);
        var content = Encoding.UTF8.GetBytes("an invented model");
        using var file = new MemoryStream(content);
        var sha = Convert.ToHexStringLower(SHA256.HashData(content));

        await client.UploadAsync(Offer(), "files/a cave & more.lox", file, sha, CancellationToken.None);

        server.Calls.Count.ShouldBe(4);
        foreach (var call in server.Calls)
        {
            call.Path.ShouldEndWith("/outputs?path=files%2Fa%20cave%20%26%20more.lox");
            (call.Method, call.Length, call.ContentSha256, call.Text).ShouldBe(("PUT", content.Length, sha, "an invented model"));
        }

        server.Problems.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_upload_that_never_arrives_as_it_was_sent_is_given_up()
    {
        var server = new WorkerServerStandIn { Instead = _ => WorkerServerHandler.Refuses(422, WorkerProtocol.ChecksumMismatch) };
        using var client = Client(server);
        using var file = new MemoryStream([1, 2, 3]);

        await Should.ThrowAsync<WorkerRefusedException>(() => client.UploadAsync(Offer(), "a", file, new string('0', 64), CancellationToken.None));

        server.Calls.Count.ShouldBe(3);
    }

    [Theory]
    [InlineData(404, WorkerProtocol.TaskNotFound)]
    [InlineData(404, WorkerProtocol.Disabled)]
    [InlineData(409, WorkerProtocol.NotHeld)]
    [InlineData(409, null)]
    public async Task A_task_that_is_not_held_is_told_from_a_refusal(int status, string? code)
    {
        var server = new WorkerServerStandIn { Instead = _ => WorkerServerHandler.Refuses(status, code) };
        using var client = Client(server);

        await Should.ThrowAsync<WorkerTaskGoneException>(() => client.FailAsync(Offer(), new WorkerFail(1, WorkerProtocol.FailCrashed), CancellationToken.None));

        server.Calls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_report_is_tried_until_it_is_taken()
    {
        var calls = 0;
        var server = new WorkerServerStandIn { Instead = _ => ++calls < 5 ? throw new HttpRequestException("Nobody answers.") : null };
        using var client = Client(server);

        await client.CompleteAsync(Offer(), new WorkerComplete(1, 0, false, 1), CancellationToken.None);

        calls.ShouldBe(5);
        server.Calls.Select(c => c.Text).Distinct().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task What_goes_wrong_is_said_without_the_token()
    {
        // A server that sends back what it was sent, in every place an answer has.
        var said = $$"""{"code":"{{WorkerServerHandler.Token}}","title":"{{WorkerServerHandler.Token}}"}""";
        foreach (var status in new[] { 200, 302, 400, 401, 404, 500 })
        {
            var server = new WorkerServerStandIn { Instead = _ => WorkerServerHandler.Json(status, said) };
            using var client = Client(server);

            var e = await Should.ThrowAsync<Exception>(() => client.HelloAsync(Announcement(), CancellationToken.None, tries: 2));

            e.ToString().ShouldNotContain(WorkerServerHandler.Token);
        }

        log.Lines.ShouldNotBeEmpty();
        log.Lines.ShouldNotContain(l => l.Contains(WorkerServerHandler.Token, StringComparison.Ordinal));
    }

    private WorkerClientSettings Settings() => new()
    {
        Pause = (pause, _) =>
        {
            pauses.Add(pause);
            return Task.CompletedTask;
        },
    };

    private WorkerClient Client(HttpMessageHandler server, Func<WorkerClientSettings, WorkerClientSettings>? change = null) => new(
        new Uri("https://caves.example.org"), WorkerServerHandler.Token, server, change?.Invoke(Settings()) ?? Settings(), log.For<WorkerClient>());

    private static WorkerRunnerReport Report() => new(true, false, true, true, true, true, true, RunnerCapabilities.CopyInputs, 1, 1);

    private static WorkerAnnouncement Announcement() => new(1, "silexgis-worker 0.1.0", ["therion"], [], Report());

    private static WorkerClaim Claim(int waitSeconds) => new(1, "silexgis-worker 0.1.0", ["therion"], [], Report(), waitSeconds);

    private static WorkerTaskOffer Offer() => WorkerProtocol.Parse<WorkerTaskOffer>(new WorkerServerStandIn().Offer.ToJsonString())!;

    private static WorkerTaskInput Input(byte[] content) => new("source", "in/source/source.tar", Convert.ToHexStringLower(SHA256.HashData(content)), content.Length);

    /// <summary>A body that ends in the middle: broken off, or silent.</summary>
    private sealed class BreakingStream(byte[] content, int after, bool stall) : Stream
    {
        private int at;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => at; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (at >= after)
            {
                if (stall)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }

                throw new IOException("The connection was closed.");
            }

            var piece = Math.Min(buffer.Length, after - at);
            content.AsMemory(at, piece).CopyTo(buffer);
            at += piece;
            return piece;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
