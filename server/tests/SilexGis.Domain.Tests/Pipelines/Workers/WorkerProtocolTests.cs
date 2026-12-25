// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;

namespace SilexGis.Domain.Tests.Pipelines.Workers;

/// <summary>
/// The build workers' messages: written and read back whole, open to a member a side does not know,
/// and described by schemas whose published copy is the code's. What the schemas refuse is tested
/// where the schema library is.
/// </summary>
public class WorkerProtocolTests
{
    private const string Sha = "4b1e0f7c9d3a2b5e8f6071829304a5b6c7d8e9f00112233445566778899aabbc";

    private static readonly WorkerRunnerReport Runner = new(
        true, false, true, true, true, false, true, RunnerCapabilities.CopyInputs, 268_435_456, 536_870_912);

    private static readonly WorkerStepSupport Step = new(PipelineSteps.TherionCompile, "6.3.4", "9f2c", 1080);

    public static TheoryData<string, object> Messages()
    {
        using var request = JsonDocument.Parse("""{"schema":"silexgis/step-request@1"}""");
        using var result = JsonDocument.Parse("""{"schema":"silexgis/step-result@1","outputs":[]}""");
        return new TheoryData<string, object>
        {
            { "hello", new WorkerAnnouncement(1, "silexgis-worker 0.1.0", ["therion"], [Step], Runner, 41_234_567_890, Once: true) },
            { "hello-answer", new WorkerHelloAnswer(1, 1, 1, "SilexGIS 0.1.0", new WorkerSelf("invented-box", ["therion"], 2, true), [new WorkerCapabilityOffer("therion", false, "sandbox_not_attested")], 60, 10, 20) },
            { "claim", new WorkerClaim(1, "silexgis-worker 0.1.0", ["therion"], [Step], Runner, 20) },
            { "claim-answer", new WorkerClaimAnswer(1, new WorkerTaskOffer(Guid.NewGuid(), new string('a', 43), 60, 10, "therion", PipelineSteps.TherionCompile, request.RootElement.Clone(), [new WorkerTaskInput("source", "in/source/source.tar", Sha, 1_843_200)])) },
            { "heartbeat", new WorkerHeartbeat(1, WorkerProtocol.PhaseRunning, new WorkerProgress(0.4, StepProgressCodes.CompileReading), new WorkerLogPiece(18_230, [new WorkerLogPart(WorkerProtocol.StreamTool, "a line\n")])) },
            { "heartbeat-answer", new WorkerHeartbeatAnswer(1, WorkerProtocol.ActionCancel, WorkerProtocol.ReasonCancelled) },
            { "output-answer", new WorkerOutputAnswer(1, "files/invented.lox", Sha, 19) },
            { "complete", new WorkerComplete(1, 0, false, 41.8, result.RootElement.Clone()) },
            { "fail", new WorkerFail(1, WorkerProtocol.FailTransient, PipelineFailureSentences.CompilerBusy, "busy") },
            { "acknowledgement", new WorkerAcknowledgement(1) },
            { "waiting-answer", new WorkerWaitingAnswer(1, [new WorkerWaiting("therion", 2)]) },
        };
    }

    [Theory]
    [MemberData(nameof(Messages), DisableDiscoveryEnumeration = true)]
    public void Every_message_is_read_back_as_it_was_written_and_says_its_protocol(string schema, object message)
    {
        var text = WorkerProtocol.ToJson(message);

        var read = Read(message.GetType(), text).ShouldNotBeNull();
        read.ShouldBeOfType(message.GetType());
        WorkerProtocol.ToJson(read).ShouldBe(text);
        using var document = JsonDocument.Parse(text);
        document.RootElement.GetProperty("protocol").GetInt32().ShouldBe(1);

        // Every member written is one its schema describes.
        using var described = JsonDocument.Parse(WorkerSchemas.All[schema]);
        var known = described.RootElement.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToHashSet();
        document.RootElement.EnumerateObject().Select(p => p.Name).ShouldAllBe(name => known.Contains(name));
    }

    [Fact]
    public void Every_schema_has_a_message_that_is_written_here() =>
        Messages().Select(row => (string)((ITheoryDataRow)row).GetData()[0]!).ShouldBe(WorkerSchemas.All.Keys, ignoreOrder: true);

    [Fact]
    public void The_words_of_the_protocol_are_those_its_schemas_list()
    {
        Words("heartbeat", "phase").ShouldBe([WorkerProtocol.PhaseFetching, WorkerProtocol.PhaseRunning, WorkerProtocol.PhaseUploading], ignoreOrder: true);
        Words("heartbeat-answer", "action").ShouldBe([WorkerProtocol.ActionContinue, WorkerProtocol.ActionCancel], ignoreOrder: true);
        Words("fail", "reason").ShouldBe(
            [WorkerProtocol.FailTransient, WorkerProtocol.FailRefused, WorkerProtocol.FailUnsettled, WorkerProtocol.FailCrashed], ignoreOrder: true);

        // Free text in its schema, so that an older worker takes a reason it has not heard of; the
        // one there is, is the word both sides use.
        WorkerProtocol.ReasonCancelled.ShouldBe("cancelled");

        static IEnumerable<string> Words(string schema, string member)
        {
            using var document = JsonDocument.Parse(WorkerSchemas.All[schema]);
            return [.. document.RootElement.GetProperty("properties").GetProperty(member).GetProperty("enum").EnumerateArray().Select(w => w.GetString()!)];
        }
    }

    [Fact]
    public void A_member_a_side_does_not_know_is_ignored()
    {
        var read = WorkerProtocol.Parse<WorkerFail>("""{"protocol":1,"reason":"crashed","something":{"new":true}}""");

        read.ShouldBe(new WorkerFail(1, WorkerProtocol.FailCrashed));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("""{"protocol":"1","reason":"crashed"}""")]
    [InlineData("""{"protocol":1,"reason":"crashed","reason":"refused"}""")]
    [InlineData("""{"protocol":1,"reason":"crashed","\u0072eason":"refused"}""")]
    public void What_is_not_a_message_reads_as_none(string json) =>
        WorkerProtocol.Parse<WorkerFail>(json).ShouldBeNull();

    [Fact]
    public void A_name_in_another_case_is_another_name()
    {
        // The schema asks about "reason" alone, so nothing else may be read as it.
        WorkerProtocol.Parse<WorkerFail>("""{"protocol":1,"reason":"crashed","REASON":"refused"}""")
            .ShouldBe(new WorkerFail(1, WorkerProtocol.FailCrashed));
        WorkerProtocol.Parse<WorkerFail>("""{"protocol":1,"REASON":"refused"}""")?.Reason.ShouldBeNull();
    }

    [Theory]
    [InlineData("runner", "null")]
    [InlineData("runner", "[]")]
    [InlineData("runner", "{}")]
    [InlineData("steps", "null")]
    [InlineData("steps", "[null]")]
    [InlineData("steps", """[{"toolVersion":"6.3.4","timeoutSeconds":60}]""")]
    [InlineData("capabilities", "null")]
    [InlineData("capabilities", "[null]")]
    [InlineData("software", "null")]
    public void A_kept_announcement_with_a_part_missing_counts_as_none(string member, string value)
    {
        var kept = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(
            WorkerProtocol.ToJson(new WorkerAnnouncement(1, "silexgis-worker 0.1.0", ["therion"], [Step], Runner)))!;
        WorkerProtocol.ParseKeptAnnouncement(kept.ToJsonString()).ShouldNotBeNull().Runner.ShouldBe(Runner);
        kept[member] = System.Text.Json.Nodes.JsonNode.Parse(value);
        WorkerProtocol.ParseKeptAnnouncement(kept.ToJsonString()).ShouldBeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("nonsense")]
    public void What_is_no_announcement_at_all_counts_as_none(string? kept) =>
        WorkerProtocol.ParseKeptAnnouncement(kept).ShouldBeNull();

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void Only_the_protocols_in_the_servers_range_are_spoken(int protocol, bool spoken) =>
        WorkerProtocol.Speaks(protocol).ShouldBe(spoken);

    [Fact]
    public void A_claim_holds_the_announcement_it_was_made_with()
    {
        var claim = new WorkerClaim(1, "silexgis-worker 0.1.0", ["therion"], [Step], Runner, 20, 5, Once: true);

        var announcement = claim.Announcement();

        announcement.ShouldBeOfType<WorkerAnnouncement>();
        WorkerProtocol.ToJson(announcement).ShouldNotContain("waitSeconds");
        announcement.ShouldBe(new WorkerAnnouncement(1, claim.Software, claim.Capabilities, claim.Steps, Runner, 5, true));
    }

    [Fact]
    public void A_runners_capabilities_come_back_from_the_report_without_their_tool()
    {
        var runner = new RunnerCapabilities(true, false, true, false, true, false, true, RunnerCapabilities.BindInputs, 7, 9, "6.3.4", "9f2c");

        WorkerRunnerReport.Of(runner).ToCapabilities().ShouldBe(runner with { ToolVersion = null, ToolEnvironment = null });
        Step.ToolEntry.ShouldBe(StepReuse.ToolEntry("6.3.4", "9f2c"));
    }

    [Fact]
    public void An_input_is_placed_under_its_port_in_the_attempts_folder() =>
        WorkerTaskInput.For(new StepRequestInput("source", ArtefactKinds.GitSnapshot, "source.tar", Sha, 12))
            .ShouldBe(new WorkerTaskInput("source", "in/source/source.tar", Sha, 12));

    [Fact]
    public void A_piece_of_log_is_as_long_as_the_utf8_of_its_texts() =>
        new WorkerLogPiece(0, [new WorkerLogPart(WorkerProtocol.StreamTool, "peșteră"), new WorkerLogPart(WorkerProtocol.StreamEngine, "ab")])
            .ByteCount.ShouldBe(11);

    [Fact]
    public void The_schemas_file_is_the_codes()
    {
        // For the programs that speak the protocol and are not this one. When it differs it is
        // written again, so the change is there to be read and committed; this run still fails.
        var path = Path.Combine(Folder(), "worker-protocol-v1.schemas.json");
        var expected = WorkerSchemas.FileText();
        var actual = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : null;
        if (actual != expected)
        {
            File.WriteAllText(path, expected);
        }

        actual.ShouldBe(expected, "the schemas file was not the code's and has been written again: read the change and commit it");
    }

    [Fact]
    public void A_downloads_record_is_read_back_from_what_the_entry_keeps()
    {
        var record = new WorkerDownloadAudit(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new string('c', 40),
            Guid.NewGuid(), "invented-box", "sgw_abcdefgh", null, "source", Sha, 12, Protected: true, new List<Guid> { Guid.NewGuid(), Guid.Empty });

        WorkerDownloadAudit.Parse(record.ToChanges()).ShouldBeEquivalentTo(record);
        using var changes = JsonDocument.Parse(record.ToChanges());
        changes.RootElement.EnumerateObject().Select(p => p.Name).ShouldBe(
        [
            "projectId", "runId", "stepRunId", "attemptId", "taskId", "commit", "workerId", "workerName", "tokenPrefix",
            "operatorUserId", "port", "sha256", "size", "protected", "caves",
        ]);
        WorkerDownloadAudit.Parse(null).ShouldBeNull();
        WorkerDownloadAudit.Parse("{").ShouldBeNull();
        WorkerDownloadAudit.Parse("""{"format":"another entry's"}""").ShouldBeNull();
    }

    /// <summary>
    /// The recorded conversations state hashes and sizes both halves play with: each is true of the
    /// text beside it, and each step is of the type builds are planned with now.
    /// </summary>
    [Fact]
    public void The_recorded_conversations_are_true_of_themselves_and_of_the_step_built_today()
    {
        var files = Directory.GetFiles(Path.Combine(Folder(), "conversations"), "*.json");
        files.Select(Path.GetFileNameWithoutExtension).ShouldBe(["cancelled", "complete", "lease-lost", "refused"], ignoreOrder: true);
        foreach (var file in files)
        {
            using var conversation = JsonDocument.Parse(File.ReadAllText(file));
            conversation.RootElement.GetProperty("name").GetString().ShouldBe(Path.GetFileNameWithoutExtension(file));
            foreach (var exchange in conversation.RootElement.GetProperty("exchanges").EnumerateArray())
            {
                var request = exchange.GetProperty("request");
                var path = request.GetProperty("path").GetString()!;
                if (request.TryGetProperty("content", out var sent))
                {
                    request.GetProperty("contentSha256").GetString().ShouldBe(HashOf(sent.GetString()!));
                    var answered = exchange.GetProperty("answer").GetProperty("body");
                    answered.GetProperty("sha256").GetString().ShouldBe(HashOf(sent.GetString()!));
                    answered.GetProperty("bytes").GetInt32().ShouldBe(Encoding.UTF8.GetByteCount(sent.GetString()!));
                }

                var answer = exchange.GetProperty("answer");
                if (answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("content", out var got))
                {
                    path.ShouldEndWith("/inputs/" + HashOf(got.GetString()!));
                }

                if (answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("body", out var body)
                    && body.TryGetProperty("task", out var task))
                {
                    task.GetProperty("stepType").GetString().ShouldBe(PipelineSteps.TherionCompile);
                    task.GetProperty("request").GetProperty("type").GetString().ShouldBe(PipelineSteps.TherionCompile);
                }
            }
        }
    }

    private static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static object? Read(Type type, string json) =>
        typeof(WorkerProtocol).GetMethod(nameof(WorkerProtocol.Parse))!.MakeGenericMethod(type).Invoke(null, [json]);

    private static string Folder()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "server", "SilexGis.slnx")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory.ShouldNotBeNull("the working tree was not found above the test's output").FullName,
            "server", "tests", "SilexGis.Domain.Tests", "Pipelines", "Workers");
    }
}
