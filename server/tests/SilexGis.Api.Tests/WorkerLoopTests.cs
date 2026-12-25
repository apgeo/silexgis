// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.TherionService.Worker;

namespace SilexGis.Api.Tests;

/// <summary>
/// The build worker's loop: against a server that replays the recorded conversations, and against
/// one that a case makes go wrong. Whatever can be is asked of both kinds of runner: one that hands
/// its result back as an object, as the survey compiler's does, and one that writes it to a file.
/// </summary>
public sealed class WorkerLoopTests
{
    public static TheoryData<bool> BothKinds() => [true, false];

    // ----- The recorded conversations -----

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task A_task_is_downloaded_run_uploaded_and_reported_as_recorded(bool asObject)
    {
        var server = new ReplayingWorkerServer(WorkerConversation.Read("complete"));
        WorkerStage? stage = null;
        var runner = new ScriptedWorkerRunner(asObject, async step =>
        {
            File.ReadAllText(Path.Combine(step.Invocation.Folders.Input, "source", "source.tar")).ShouldBe("An invented snapshot of an invented commit.\n");
            File.ReadAllText(Path.Combine(step.Invocation.Folders.Input, "inputs", "inputs.json")).ShouldBe("{\"invented\":\"what the build reads\"}\n");
            step.Invocation.Log.Write(StepLogStreams.Engine, "The repository was unpacked.\n");
            step.Invocation.Progress.Report(new StepProgress(step.Request.AttemptId, 0.4, "reading", DateTimeOffset.UtcNow, StepProgressCodes.CompileReading));
            await stage!.Beats.SendAsync(step.Cancelled);

            // What a runner writes as its step ends, with no timed sign of life left to carry it.
            var outputs = new[]
            {
                step.Write("config", "config/silexgis-build.thconfig", "encoding utf-8\nsource invented.th\nexport model -o invented.lox\n"),
                step.Write("outputs", "files/invented.lox", "An invented model.\n", "lox"),
                step.Write("log", "therion.log", "therion 6.3.4\ninvented log line\n"),
            };
            step.Write("outputs", "files/not-named.txt", "The result does not name this one.");
            step.Invocation.Log.Write(StepLogStreams.Tool, "invented log line\n");
            step.Invocation.Log.Write(StepLogStreams.Engine, "Therion wrote 1 of 1 outputs — done.\n");
            return step.Succeed(outputs);
        });
        using (stage = new WorkerStage(server, runner))
        {
            var ended = await stage.RunUntilAsync(server.AskedAgain);

            server.Problems.ShouldBeEmpty();
            server.NotPlayed.ShouldBeEmpty();
            ended.ShouldBe(WorkerExitCodes.Ok);
            stage.TaskFolders.ShouldBeEmpty();
            runner.Given!.Request.AttemptId.ShouldBe(Guid.Parse("0193f0a2-5c1e-7a10-9b3a-6d1f0c2e4a02"));
        }
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task A_stopped_build_stops_the_step_and_nothing_more_is_sent(bool asObject)
    {
        var server = new ReplayingWorkerServer(WorkerConversation.Read("cancelled"));
        WorkerStage? stage = null;
        var runner = new ScriptedWorkerRunner(asObject, async step =>
        {
            await SayRecordedProgressAsync(stage!, step, 0.5);
            return await step.UntilStoppedAsync();
        });
        using (stage = new WorkerStage(server, runner))
        {
            await stage.RunUntilAsync(server.AskedAgain);

            server.Problems.ShouldBeEmpty();
            server.NotPlayed.ShouldBeEmpty();
            runner.Cancels.ShouldBe(1);
            stage.TaskFolders.ShouldBeEmpty();
        }
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task A_lease_lost_while_nobody_answered_stops_the_step_and_nothing_more_is_sent(bool asObject)
    {
        var server = new ReplayingWorkerServer(WorkerConversation.Read("lease-lost"));
        WorkerStage? stage = null;
        var runner = new ScriptedWorkerRunner(asObject, async step =>
        {
            await SayRecordedProgressAsync(stage!, step, 0.5, 0.6);
            step.Invocation.Progress.Report(new StepProgress(step.Request.AttemptId, 0.7, "writing", DateTimeOffset.UtcNow, StepProgressCodes.CompileWriting));
            await stage!.Beats.SendAsync(step.Cancelled);
            return await step.UntilStoppedAsync();
        });
        using (stage = new WorkerStage(server, runner))
        {
            await stage.RunUntilAsync(server.AskedAgain);

            server.Problems.ShouldBeEmpty();
            server.NotPlayed.ShouldBeEmpty();
            runner.Cancels.ShouldBe(1);
            stage.TaskFolders.ShouldBeEmpty();
        }
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task A_right_withdrawn_before_the_download_ends_the_task_without_a_word(bool asObject)
    {
        var server = new ReplayingWorkerServer(WorkerConversation.Read("refused"));
        var runner = new ScriptedWorkerRunner(asObject, step => Task.FromResult(step.Succeed()));
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        server.Problems.ShouldBeEmpty();
        server.NotPlayed.ShouldBeEmpty();
        runner.Given.ShouldBeNull();
        stage.TaskFolders.ShouldBeEmpty();
    }

    /// <summary>The first sign of life of the two recordings that end early, and one for each further fraction.</summary>
    private static async Task SayRecordedProgressAsync(WorkerStage stage, ScriptedWorkerStep step, params double[] further)
    {
        step.Invocation.Log.Write(StepLogStreams.Engine, "The repository was unpacked.\n");
        step.Invocation.Progress.Report(new StepProgress(step.Request.AttemptId, 0.4, "reading", DateTimeOffset.UtcNow, StepProgressCodes.CompileReading));
        await stage.Beats.SendAsync(step.Cancelled);
        foreach (var fraction in further)
        {
            step.Invocation.Progress.Report(new StepProgress(step.Request.AttemptId, fraction, "calculating", DateTimeOffset.UtcNow, StepProgressCodes.CompileCalculating));
            await stage.Beats.SendAsync(step.Cancelled);
        }
    }

    // ----- What a task is run with -----

    [Theory]
    [InlineData(1080, 300, 300)]
    [InlineData(200, 1080, 200)]
    public async Task The_step_is_given_the_shorter_of_the_two_time_limits(int asked, int own, int given)
    {
        var server = new WorkerServerStandIn();
        server.Offer["request"]!["timeoutSeconds"] = asked;
        var runner = new ScriptedWorkerRunner(true, step => Task.FromResult(step.Succeed()));
        using var stage = new WorkerStage(server, runner, timeLimit: own);

        await stage.RunUntilAsync(server.AskedAgain);

        runner.Given!.Request.TimeoutSeconds.ShouldBe(given);
        // What was written for the step to read is the request as the server sent it.
        server.Problems.ShouldBeEmpty();
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task A_step_past_its_time_is_stopped_and_reported_as_out_of_time(bool asObject)
    {
        var server = new WorkerServerStandIn();
        server.Offer["request"]!["timeoutSeconds"] = 1;
        var runner = new ScriptedWorkerRunner(asObject, step => step.UntilStoppedAsync());
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        runner.Cancels.ShouldBe(1);
        var complete = server.Last("complete").ShouldNotBeNull().Json;
        complete.GetProperty("exitCode").GetInt32().ShouldBe(StepExitCodes.TimedOut);
        complete.GetProperty("timedOut").GetBoolean().ShouldBeTrue();
        stage.TaskFolders.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_steps_time_does_not_run_while_it_waits_for_its_turn()
    {
        var begun = new TaskCompletionSource();
        var server = new WorkerServerStandIn();
        server.Offer["request"]!["timeoutSeconds"] = 1;
        var runner = new ScriptedWorkerRunner(true, async step =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            return step.Succeed();
        }) { Begun = begun.Task };
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        runner.Cancels.ShouldBe(0);
        server.Last("complete").ShouldNotBeNull().Json.GetProperty("timedOut").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_task_of_a_type_it_did_not_announce_is_refused()
    {
        var server = new WorkerServerStandIn();
        server.Offer["stepType"] = "therion.compile@999";
        server.Offer["request"]!["type"] = "therion.compile@999";
        var runner = new ScriptedWorkerRunner(true, step => Task.FromResult(step.Succeed()));
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        server.Order.ShouldBe(["fail"]);
        Fail(server).ShouldBe((WorkerProtocol.FailRefused, PipelineFailureSentences.CapabilityMissing));
        runner.Given.ShouldBeNull();
    }

    // ----- Downloads -----

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task A_download_that_is_not_the_file_named_fails_the_task_before_the_step_starts(bool asObject)
    {
        var server = new WorkerServerStandIn
        {
            Instead = c => c.Route == "inputs" ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Another file of another length, or not.") } : null,
        };
        var runner = new ScriptedWorkerRunner(asObject, step => Task.FromResult(step.Succeed()));
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        server.Order.ShouldBe(["inputs", "fail"]);
        Fail(server).ShouldBe((WorkerProtocol.FailCrashed, PipelineFailureSentences.ArtefactMismatch));
        runner.Given.ShouldBeNull();
        stage.TaskFolders.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("in/../../outside.tar")]
    [InlineData("/etc/outside.tar")]
    [InlineData("out/result.json")]
    [InlineData("in/source/./source.tar")]
    public async Task An_input_that_would_leave_the_inputs_folder_is_not_downloaded(string path)
    {
        var server = new WorkerServerStandIn();
        server.Offer["inputs"]![0]!["path"] = path;
        // The schema of the answer already refuses some of these: then there is no task at all.
        var runner = new ScriptedWorkerRunner(true, step => Task.FromResult(step.Succeed()));
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(Task.WhenAny(server.AskedAgain, WorkerBeats.UntilAsync(() => server.Calls.Count(c => c.Route == "claim") > 1)));

        server.Order.ShouldNotContain("inputs");
        runner.Given.ShouldBeNull();
        Directory.GetFiles(stage.Work, "outside.tar", SearchOption.AllDirectories).ShouldBeEmpty();
    }

    [Fact]
    public async Task More_input_than_the_worker_takes_is_refused_before_a_byte_is_asked_for()
    {
        var server = new WorkerServerStandIn();
        var runner = new ScriptedWorkerRunner(true, step => Task.FromResult(step.Succeed()));
        using var stage = new WorkerStage(server, runner, change: s => s with { MaxInputBytes = 79 });

        await stage.RunUntilAsync(server.AskedAgain);

        server.Order.ShouldBe(["fail"]);
        Fail(server).ShouldBe((WorkerProtocol.FailRefused, PipelineFailureSentences.InputRefused));
    }

    [Fact]
    public async Task Signs_of_life_go_on_while_a_download_and_an_upload_take_their_time()
    {
        WorkerStage? stage = null;
        var server = new WorkerServerStandIn();
        server.Before = c => c.Route is "inputs" or "outputs" ? stage!.Beats.SendAsync(CancellationToken.None) : Task.CompletedTask;
        var runner = new ScriptedWorkerRunner(true, step => Task.FromResult(step.Succeed(step.Write("log", "therion.log", "log"))));
        using (stage = new WorkerStage(server, runner))
        {
            await stage.RunUntilAsync(server.AskedAgain);

            var said = server.Calls.Where(c => c.Route == "heartbeat").Select(c => c.Json).ToList();
            said.Count(m => m.GetProperty("phase").GetString() == "fetching"
                && m.GetProperty("progress").GetProperty("code").GetString() == StepProgressCodes.WorkerFetching).ShouldBe(2);
            // The one that ends the log says nothing of how far; the timed one does.
            said.Where(m => m.GetProperty("phase").GetString() == "uploading").Count(m => m.TryGetProperty("progress", out _)).ShouldBe(1);
            server.Problems.ShouldBeEmpty();
        }
    }

    // ----- The end of a step -----

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task What_the_runner_writes_last_reaches_the_log_before_the_end_is_told(bool asObject)
    {
        var server = new WorkerServerStandIn();
        var runner = new ScriptedWorkerRunner(asObject, step =>
        {
            step.Invocation.Log.Write(StepLogStreams.Tool, "printed\n");
            step.Invocation.Log.Write(StepLogStreams.Engine, "Why it was refused.\n");
            return Task.FromResult(step.End(StepExitCodes.RefusedInput, StepContract.StatusRefused, [], PipelineFailureSentences.InputRefused));
        });
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        var routes = server.Calls.Select(c => c.Route).ToList();
        var beat = server.Last("heartbeat").ShouldNotBeNull();
        routes.LastIndexOf("heartbeat").ShouldBeLessThan(routes.IndexOf("complete"));
        beat.Json.GetProperty("log").GetProperty("parts").EnumerateArray().Select(p => (p.GetProperty("stream").GetString(), p.GetProperty("text").GetString()))
            .ShouldBe([("tool", "printed\n"), ("engine", "Why it was refused.\n")]);
        var complete = server.Last("complete")!.Json;
        complete.GetProperty("exitCode").GetInt32().ShouldBe(StepExitCodes.RefusedInput);
        complete.GetProperty("result").GetProperty("status").GetString().ShouldBe(StepContract.StatusRefused);
        complete.GetProperty("result").GetProperty("errorCode").GetString().ShouldBe(PipelineFailureSentences.InputRefused);
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task A_long_log_is_sent_whole_in_as_many_pieces_as_it_takes(bool asObject)
    {
        // Every character of it is six in JSON: a piece held only to its own bytes would be too large a message.
        var text = string.Concat(Enumerable.Repeat("ăâîșț invented\n", 20_000));
        var server = new WorkerServerStandIn();
        var runner = new ScriptedWorkerRunner(asObject, step =>
        {
            step.Invocation.Log.Write(StepLogStreams.Tool, text);
            return Task.FromResult(step.Succeed());
        });
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        server.Problems.ShouldBeEmpty();
        long offset = 0;
        var arrived = "";
        foreach (var piece in server.Calls.Where(c => c.Route == "heartbeat").Select(c => WorkerProtocol.Parse<WorkerHeartbeat>(c.Text)!.Log).OfType<WorkerLogPiece>())
        {
            piece.Offset.ShouldBe(offset);
            offset += piece.ByteCount;
            arrived += string.Concat(piece.Parts.Select(p => p.Text));
        }

        arrived.ShouldBe(text);
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task Outputs_go_the_largest_last(bool asObject)
    {
        var server = new WorkerServerStandIn();
        var runner = new ScriptedWorkerRunner(asObject, step => Task.FromResult(step.Succeed(
            step.Write("outputs", "files/large.lox", new string('x', 5000)),
            step.Write("log", "therion.log", "small"),
            step.Write("outputs", "files/middle.pdf", new string('x', 500)))));
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        server.Calls.Select(c => c.OutputPath).OfType<string>().ShouldBe(["therion.log", "files/middle.pdf", "files/large.lox"]);
        server.Order.ShouldBe(["inputs", "inputs", "outputs", "outputs", "outputs", "complete"]);
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task What_is_not_the_steps_own_ordinary_file_is_never_sent(bool asObject)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("A link needs a right on Windows that a test does not have.");
            return;
        }

        var work = WorkerStage.NewWork();
        // As the token's file lies beside the work directory in the worker's container.
        const string secret = "sgw_what-a-link-would-lead-to";
        await File.WriteAllTextAsync(Path.Combine(work, "secret"), secret);
        Directory.CreateDirectory(Path.Combine(work, "folder"));
        await File.WriteAllTextAsync(Path.Combine(work, "folder", "secret"), secret);
        var server = new WorkerServerStandIn();
        var runner = new ScriptedWorkerRunner(asObject, step =>
        {
            Directory.CreateDirectory(step.Out("files"));
            File.CreateSymbolicLink(step.Out("files/link.lox"), Path.Combine(work, "secret"));
            Directory.CreateSymbolicLink(step.Out("files/linked"), Path.Combine(work, "folder"));
            step.Write("outputs", "progress.json", "{}");
            return Task.FromResult(step.Succeed(
                ScriptedWorkerStep.Named("outputs", "files/link.lox", secret),
                ScriptedWorkerStep.Named("outputs", "files/linked/secret", secret),
                ScriptedWorkerStep.Named("outputs", "../../../../secret", secret),
                ScriptedWorkerStep.Named("outputs", Path.Combine(work, "secret"), secret),
                ScriptedWorkerStep.Named("outputs", "files", ""),
                ScriptedWorkerStep.Named("outputs", "files/absent.lox", "absent"),
                ScriptedWorkerStep.Named("outputs", "progress.json", "{}"),
                step.Write("log", "therion.log", "log")));
        });
        using (var stage = new WorkerStage(server, runner, work))
        {
            await stage.RunUntilAsync(server.AskedAgain);

            // The file that is one arrives, and the step's end is told: the server then finds the others missing.
            server.Calls.Select(c => c.OutputPath).OfType<string>().ShouldBe(["therion.log"]);
            server.Calls.ShouldNotContain(c => c.Route != "complete" && c.Text.Contains(secret, StringComparison.Ordinal));
            server.Last("complete").ShouldNotBeNull();
            stage.TaskFolders.ShouldBeEmpty();
            (await File.ReadAllTextAsync(Path.Combine(work, "folder", "secret"))).ShouldBe(secret);
        }

        Directory.Delete(work, recursive: true);
    }

    [Fact]
    public async Task A_result_file_that_is_a_link_or_no_result_is_told_as_one_that_cannot_be_read()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("A link needs a right on Windows that a test does not have.");
            return;
        }

        var work = WorkerStage.NewWork();
        await File.WriteAllTextAsync(Path.Combine(work, "secret.json"), """{"secret":"of this machine"}""");
        foreach (var write in new Action<string>[]
        {
            path => File.CreateSymbolicLink(path, Path.Combine(work, "secret.json")),
            path => File.WriteAllText(path, "[1]"),
            path => File.WriteAllText(path, "no JSON"),
            path => File.WriteAllText(path, new string(' ', StepContract.MaxResultBytes + 1) + "{}"),
        })
        {
            var server = new WorkerServerStandIn();
            var runner = new ScriptedWorkerRunner(false, step =>
            {
                write(step.Out(StepContract.ResultFile));
                return Task.FromResult(new StepLaunchOutcome(0, false, null, "scripted", null, 1));
            });
            using var stage = new WorkerStage(server, runner, work);

            await stage.RunUntilAsync(server.AskedAgain);

            server.Last("complete").ShouldNotBeNull().Json.GetProperty("result").GetRawText().ShouldBe("{}");
        }

        Directory.Delete(work, recursive: true);
    }

    [Fact]
    public async Task A_step_that_left_no_result_is_reported_without_one()
    {
        var server = new WorkerServerStandIn();
        var runner = new ScriptedWorkerRunner(false, _ => Task.FromResult(new StepLaunchOutcome(3, false, null, "scripted", null, 1)));
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        var complete = server.Last("complete").ShouldNotBeNull().Json;
        complete.TryGetProperty("result", out _).ShouldBeFalse();
        complete.GetProperty("exitCode").GetInt32().ShouldBe(3);
    }

    /// <summary>A step can write what it likes of itself: what it says it used is passed on as the step's own word.</summary>
    [Fact]
    public async Task What_a_step_wrote_of_its_use_is_passed_on_as_its_own_word_when_its_runner_measured_nothing()
    {
        var server = new WorkerServerStandIn();
        var runner = new ScriptedWorkerRunner(false, step =>
        {
            var measured = step.Succeed();
            File.WriteAllText(step.Out(StepContract.ResourcesFile), StepContract.ToJson(measured.Resources!));
            return Task.FromResult(measured with { Resources = null });
        });
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        server.Problems.ShouldBeEmpty();
        var said = server.Last("complete").ShouldNotBeNull().Json.GetProperty("resources");
        said.GetProperty("wallMs").GetInt64().ShouldBe(41800);
        said.GetProperty("source").GetString().ShouldBe(StepResourceSummary.SourceStep);
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task An_output_the_server_refuses_ends_the_uploads_and_the_end_is_still_told(bool asObject)
    {
        var server = new WorkerServerStandIn
        {
            Instead = c => c.Route == "outputs" ? WorkerServerHandler.Refuses(413, WorkerProtocol.OutputTooLarge) : null,
        };
        var runner = new ScriptedWorkerRunner(asObject, step => Task.FromResult(step.Succeed(
            step.Write("outputs", "files/a.lox", "a"), step.Write("outputs", "files/b.lox", "bb"))));
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        server.Order.ShouldBe(["inputs", "inputs", "outputs", "complete"]);
        server.Last("heartbeat")!.Text.ShouldContain(WorkerProtocol.OutputTooLarge);
        stage.TaskFolders.ShouldBeEmpty();
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task A_step_that_may_not_have_ended_is_said_so_and_its_folder_stays(bool asObject)
    {
        var server = new WorkerServerStandIn();
        var runner = new ScriptedWorkerRunner(asObject, step =>
        {
            step.Invocation.Log.Write(StepLogStreams.Engine, "It could not be confirmed ended.\n");
            return Task.FromResult(step.End(
                1, StepContract.StatusFailed, [step.Write("log", "therion.log", "log")], PipelineFailureSentences.CompileUnsettled, unsettled: true));
        });
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        server.Order.ShouldBe(["inputs", "inputs", "fail"]);
        Fail(server).ShouldBe((WorkerProtocol.FailUnsettled, PipelineFailureSentences.CompileUnsettled));
        server.Last("heartbeat")!.Text.ShouldContain("It could not be confirmed ended.");
        // Kept as it is, through the sweep that follows every task, with a mark that says since when.
        var kept = stage.TaskFolders.ShouldHaveSingleItem();
        File.Exists(Path.Combine(kept, "out", "therion.log")).ShouldBeTrue();
        File.Exists(Path.Combine(kept, WorkerTaskFolder.UnsettledFile)).ShouldBeTrue();
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task A_stopped_step_that_never_ends_keeps_its_folder(bool asObject)
    {
        var never = new TaskCompletionSource<StepLaunchOutcome>();
        var server = new WorkerServerStandIn();
        WorkerStage? stage = null;
        server.Instead = c => c.Route == "heartbeat" ? WorkerServerHandler.Says(new WorkerHeartbeatAnswer(1, WorkerProtocol.ActionCancel, "cancelled")) : null;
        var runner = new ScriptedWorkerRunner(asObject, async step =>
        {
            await stage!.Beats.SendAsync(step.Cancelled);
            return await never.Task;
        });
        using (stage = new WorkerStage(server, runner, change: s => s with { StopGrace = TimeSpan.FromMilliseconds(50) }))
        {
            await stage.RunUntilAsync(server.AskedAgain);

            server.Order.ShouldBe(["inputs", "inputs"]);
            stage.TaskFolders.ShouldHaveSingleItem();
        }
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task A_runner_that_cannot_now_says_so_with_its_code(bool asObject)
    {
        var server = new WorkerServerStandIn();
        var runner = new ScriptedWorkerRunner(asObject, _ => throw new StepTransientException("pipeline.compiler_busy", "The compiler is busy."));
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        server.Order.ShouldBe(["inputs", "inputs", "fail"]);
        Fail(server).ShouldBe((WorkerProtocol.FailTransient, "pipeline.compiler_busy"));
        stage.TaskFolders.ShouldBeEmpty();
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task A_runner_that_goes_wrong_is_a_crash_and_its_words_stay_here(bool asObject)
    {
        var server = new WorkerServerStandIn();
        var runner = new ScriptedWorkerRunner(asObject, _ => throw new InvalidOperationException("/home/somebody/of-this-machine"));
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        Fail(server).ShouldBe((WorkerProtocol.FailCrashed, PipelineFailureSentences.Unexpected));
        server.Calls.ShouldNotContain(c => c.Text.Contains("somebody", StringComparison.Ordinal));
        stage.Log.Lines.ShouldContain(l => l.Contains("somebody", StringComparison.Ordinal));
        stage.TaskFolders.ShouldBeEmpty();
    }

    // ----- A task taken away -----

    [Theory]
    [InlineData(true, 404, WorkerProtocol.TaskNotFound)]
    [InlineData(false, 404, WorkerProtocol.TaskNotFound)]
    [InlineData(true, 409, WorkerProtocol.NotHeld)]
    [InlineData(true, 404, WorkerProtocol.Disabled)]
    public async Task A_task_the_server_does_not_know_as_this_workers_is_dropped(bool asObject, int status, string code)
    {
        WorkerStage? stage = null;
        var server = new WorkerServerStandIn { Instead = c => c.Route == "heartbeat" ? WorkerServerHandler.Refuses(status, code) : null };
        var runner = new ScriptedWorkerRunner(asObject, async step =>
        {
            await stage!.Beats.SendAsync(step.Cancelled);
            return await step.UntilStoppedAsync();
        });
        using (stage = new WorkerStage(server, runner))
        {
            await stage.RunUntilAsync(server.AskedAgain);

            runner.Cancels.ShouldBe(1);
            server.Order.ShouldBe(["inputs", "inputs"]);
            stage.TaskFolders.ShouldBeEmpty();
        }
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task A_lease_nobody_renewed_for_its_whole_length_is_given_up(bool asObject)
    {
        var server = new WorkerServerStandIn { Instead = c => c.Route == "heartbeat" ? throw new HttpRequestException("Nobody answers.") : null };
        server.Offer["leaseSeconds"] = 2;
        var runner = new ScriptedWorkerRunner(asObject, step => step.UntilStoppedAsync());
        using var stage = new WorkerStage(
            server, runner, change: s => s with { HeartbeatPause = Task.Delay, HeartbeatEvery = TimeSpan.FromMilliseconds(100) });

        await stage.RunUntilAsync(server.AskedAgain);

        runner.Cancels.ShouldBe(1);
        server.Order.ShouldBe(["inputs", "inputs"]);
        // Many signs of life went unanswered before that: one is not a lost lease.
        server.Calls.Count(c => c.Route == "heartbeat").ShouldBeGreaterThan(1);
        stage.TaskFolders.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("outputs")]
    [InlineData("complete")]
    public async Task A_task_taken_away_while_it_is_reported_ends_there(string route)
    {
        var server = new WorkerServerStandIn { Instead = c => c.Route == route ? WorkerServerHandler.Refuses(409, WorkerProtocol.NotHeld) : null };
        var runner = new ScriptedWorkerRunner(true, step => Task.FromResult(step.Succeed(step.Write("log", "therion.log", "log"))));
        using var stage = new WorkerStage(server, runner);

        await stage.RunUntilAsync(server.AskedAgain);

        server.Order[^1].ShouldBe(route);
        server.Order.Count(r => r == route).ShouldBe(1);
        stage.TaskFolders.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_withdrawn_token_met_by_a_sign_of_life_ends_the_program()
    {
        WorkerStage? stage = null;
        var server = new WorkerServerStandIn { Instead = c => c.Route == "heartbeat" ? WorkerServerHandler.Refuses(401, WorkerProtocol.Unauthorized) : null };
        var runner = new ScriptedWorkerRunner(true, async step =>
        {
            await stage!.Beats.SendAsync(step.Cancelled);
            return await step.UntilStoppedAsync();
        });
        using (stage = new WorkerStage(server, runner))
        {
            (await stage.RunUntilAsync(server.AskedAgain)).ShouldBe(WorkerExitCodes.Unauthorized);

            runner.Cancels.ShouldBe(1);
            stage.TaskFolders.ShouldBeEmpty();
        }
    }

    // ----- Being told to stop -----

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task Told_to_stop_it_gives_the_task_back_at_once(bool asObject)
    {
        var running = new TaskCompletionSource();
        var server = new WorkerServerStandIn();
        var givenBack = new TaskCompletionSource();
        server.Instead = c =>
        {
            if (c.Route == "fail")
            {
                givenBack.TrySetResult();
            }

            return null;
        };
        var runner = new ScriptedWorkerRunner(asObject, async step =>
        {
            step.Invocation.Log.Write(StepLogStreams.Tool, "half way\n");
            running.TrySetResult();
            var end = await step.UntilStoppedAsync();
            // The step takes its time to end; the server hears of it before that.
            await givenBack.Task.WaitAsync(TimeSpan.FromSeconds(30));
            return end;
        });
        using var stage = new WorkerStage(server, runner);

        (await stage.RunUntilAsync(running.Task)).ShouldBe(WorkerExitCodes.Ok);

        runner.Cancels.ShouldBe(1);
        server.Order.ShouldBe(["inputs", "inputs", "fail"]);
        Fail(server).ShouldBe((WorkerProtocol.FailTransient, PipelineFailureSentences.WorkerUnavailable));
        server.Last("heartbeat")!.Text.ShouldContain("half way");
        server.Calls.Count(c => c.Route == "claim").ShouldBe(1);
        stage.TaskFolders.ShouldBeEmpty();
    }

    // ----- Asking for work -----

    [Fact]
    public async Task Nothing_is_announced_or_claimed_while_the_compiler_does_not_answer()
    {
        var server = new WorkerServerStandIn();
        var runner = new ScriptedWorkerRunner(true, step => Task.FromResult(step.Succeed()));
        using var stage = new WorkerStage(server, runner);
        stage.Compiler.Answers = false;
        using var stop = new CancellationTokenSource();
        var running = Task.Run(() => stage.Loop.RunAsync(stop.Token), CancellationToken.None);

        await WorkerBeats.UntilAsync(() => stage.Compiler.Asked > 5);
        server.Calls.ShouldBeEmpty();

        stage.Compiler.Answers = true;
        await server.AskedAgain.WaitAsync(TimeSpan.FromSeconds(60));
        await stop.CancelAsync();
        await running;
        server.Last("complete").ShouldNotBeNull();
    }

    [Fact]
    public async Task The_compiler_is_asked_again_before_every_claim()
    {
        var server = new WorkerServerStandIn { EmptyClaims = -1 };
        using var stage = new WorkerStage(server, new ScriptedWorkerRunner(true, step => Task.FromResult(step.Succeed())));
        server.Instead = c =>
        {
            // It goes away while a claim is held.
            if (server.Calls.Count(k => k.Route == "claim") == 3)
            {
                stage.Compiler.Answers = false;
            }

            return null;
        };
        using var stop = new CancellationTokenSource();
        var running = Task.Run(() => stage.Loop.RunAsync(stop.Token), CancellationToken.None);

        await WorkerBeats.UntilAsync(() => stage.Compiler.Asked > 10);
        await stop.CancelAsync();
        await running;

        server.Calls.Count(c => c.Route == "claim").ShouldBe(3);
    }

    [Fact]
    public async Task A_server_that_is_away_or_takes_no_workers_is_asked_again()
    {
        var claims = 0;
        var server = new WorkerServerStandIn();
        server.Instead = c => c.Route != "claim" ? null : Interlocked.Increment(ref claims) switch
        {
            1 => throw new HttpRequestException("Nobody answers."),
            2 => WorkerServerHandler.Refuses(502),
            3 => WorkerServerHandler.Json(200, "<html>A proxy's own page</html>", "text/html"),
            _ => null,
        };
        var runner = new ScriptedWorkerRunner(true, step => Task.FromResult(step.Succeed()));
        using var stage = new WorkerStage(server, runner);

        (await stage.RunUntilAsync(server.AskedAgain)).ShouldBe(WorkerExitCodes.Ok);

        server.Last("complete").ShouldNotBeNull();
    }

    // ----- One task and leave -----

    [Fact]
    public async Task Asked_for_one_task_it_ends_with_what_became_of_it()
    {
        async Task<int> OnceAsync(WorkerServerStandIn server, Func<WorkerStage, ScriptedWorkerStep, Task<StepLaunchOutcome>> script, bool compiler = true)
        {
            WorkerStage? stage = null;
            using (stage = new WorkerStage(server, new ScriptedWorkerRunner(true, step => script(stage!, step))))
            {
                stage.Compiler.Answers = compiler;
                return await stage.Loop.RunOnceAsync(TimeSpan.FromSeconds(7), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));
            }
        }

        static Task<StepLaunchOutcome> Good(WorkerStage stage, ScriptedWorkerStep step) => Task.FromResult(step.Succeed());

        var server = new WorkerServerStandIn();
        (await OnceAsync(server, Good)).ShouldBe(WorkerExitCodes.Ok);
        server.Calls.Count(c => c.Route == "claim").ShouldBe(1);
        server.Last("claim")!.Json.GetProperty("waitSeconds").GetInt32().ShouldBe(7);
        server.Last("claim")!.Json.GetProperty("once").GetBoolean().ShouldBeTrue();
        server.Problems.ShouldBeEmpty();

        server = new WorkerServerStandIn { EmptyClaims = -1 };
        (await OnceAsync(server, Good)).ShouldBe(WorkerExitCodes.Ok);
        server.Calls.Count(c => c.Route == "claim").ShouldBe(1);

        (await OnceAsync(new WorkerServerStandIn(), (_, step) => Task.FromResult(step.End(1, StepContract.StatusFailed, []))))
            .ShouldBe(WorkerExitCodes.StepFailed);

        server = new WorkerServerStandIn { Instead = c => c.Route == "heartbeat" ? WorkerServerHandler.Refuses(409, WorkerProtocol.NotHeld) : null };
        (await OnceAsync(server, async (stage, step) =>
        {
            await stage.Beats.SendAsync(step.Cancelled);
            return await step.UntilStoppedAsync();
        })).ShouldBe(WorkerExitCodes.TaskTaken);

        server = new WorkerServerStandIn { Instead = _ => throw new HttpRequestException("Nobody answers.") };
        (await OnceAsync(server, Good)).ShouldBe(WorkerExitCodes.Unreachable);
        server.Calls.Count.ShouldBe(2);

        (await OnceAsync(new WorkerServerStandIn { Instead = _ => WorkerServerHandler.Refuses(404, WorkerProtocol.Disabled) }, Good))
            .ShouldBe(WorkerExitCodes.Unreachable);
        (await OnceAsync(new WorkerServerStandIn { Instead = _ => WorkerServerHandler.Refuses(401, WorkerProtocol.Unauthorized) }, Good))
            .ShouldBe(WorkerExitCodes.Unauthorized);
        (await OnceAsync(new WorkerServerStandIn { Instead = _ => WorkerServerHandler.Refuses(400, WorkerProtocol.ProtocolUnsupported, 2, 3) }, Good))
            .ShouldBe(WorkerExitCodes.Protocol);

        server = new WorkerServerStandIn();
        (await OnceAsync(server, Good, compiler: false)).ShouldBe(WorkerExitCodes.NotReady);
        server.Calls.ShouldBeEmpty();
    }

    // ----- What is left behind -----

    [Fact]
    public async Task What_a_process_that_died_left_is_cleared_at_the_next_start()
    {
        var work = WorkerStage.NewWork();
        var attempt = Guid.NewGuid();
        var died = Path.Combine(work, "p-" + Guid.NewGuid().ToString("N"));
        var task = Path.Combine(died, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(task, "ctl"));
        Directory.CreateDirectory(Path.Combine(task, "in", "source"));
        await File.WriteAllTextAsync(Path.Combine(died, WorkerTaskFolder.LockFile), "");
        await File.WriteAllTextAsync(Path.Combine(task, "in", "source", "source.tar"), "somebody's survey");
        var request = new WorkerServerStandIn().Offer["request"]!.DeepClone();
        request["attemptId"] = attempt.ToString();
        await File.WriteAllTextAsync(Path.Combine(task, "ctl", StepContract.RequestFile), request.ToJsonString());

        var server = new WorkerServerStandIn { EmptyClaims = -1 };
        using (var stage = new WorkerStage(server, new ScriptedWorkerRunner(true, step => Task.FromResult(step.Succeed())), work))
        {
            await stage.RunUntilAsync(WorkerBeats.UntilAsync(() => server.Calls.Any(c => c.Route == "claim")));

            Directory.Exists(died).ShouldBeFalse();
            // And its compile's place in the shared directory is asked back.
            stage.Compiler.Swept.First().ShouldBe([attempt]);
        }

        Directory.Delete(work, recursive: true);
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public async Task A_second_worker_on_one_work_directory_leaves_the_firsts_task_alone(bool asObject)
    {
        var work = WorkerStage.NewWork();
        var running = new TaskCompletionSource();
        var goOn = new TaskCompletionSource();
        var firstServer = new WorkerServerStandIn();
        var firstRunner = new ScriptedWorkerRunner(asObject, async step =>
        {
            running.TrySetResult();
            await goOn.Task;
            return step.Succeed(step.Write("log", "therion.log", File.ReadAllText(Path.Combine(step.Invocation.Folders.Input, "source", "source.tar"))));
        });
        using (var first = new WorkerStage(firstServer, firstRunner, work))
        {
            var firstRun = first.RunUntilAsync(firstServer.AskedAgain);
            await running.Task.WaitAsync(TimeSpan.FromSeconds(60));

            // The second starts, sweeps, runs a task of its own, sweeps again.
            var secondServer = new WorkerServerStandIn();
            using (var second = new WorkerStage(secondServer, new ScriptedWorkerRunner(asObject, step => Task.FromResult(step.Succeed())), work))
            {
                await second.RunUntilAsync(secondServer.AskedAgain);
                secondServer.Last("complete").ShouldNotBeNull();
                second.Compiler.Swept.SelectMany(s => s).ShouldBeEmpty();
            }

            first.TaskFolders.ShouldHaveSingleItem();
            goOn.SetResult();
            await firstRun;
            firstServer.Order.ShouldBe(["inputs", "inputs", "outputs", "complete"]);
            firstServer.Last("outputs")!.Text.ShouldBe("An invented snapshot of an invented commit.\n");
        }

        Directory.GetDirectories(work).ShouldBeEmpty();
        Directory.Delete(work, recursive: true);
    }

    // ----- The token -----

    [Fact]
    public async Task Neither_the_token_nor_the_lease_is_in_a_line_of_the_log()
    {
        var beats = 0;
        WorkerStage? stage = null;
        var server = new WorkerServerStandIn();
        server.Instead = c => c.Route switch
        {
            "heartbeat" when Interlocked.Increment(ref beats) == 1 => throw new HttpRequestException("Nobody answers."),
            "outputs" => WorkerServerHandler.Refuses(400, WorkerProtocol.OutputRefused),
            _ => null,
        };
        var runner = new ScriptedWorkerRunner(true, async step =>
        {
            await stage!.Beats.SendAsync(step.Cancelled);
            return step.Succeed(step.Write("log", "therion.log", "log"));
        });
        using (stage = new WorkerStage(server, runner))
        {
            await stage.RunUntilAsync(server.AskedAgain);

            stage.Log.Lines.Count.ShouldBeGreaterThan(3);
            stage.Log.Lines.ShouldNotContain(l => l.Contains("invented-token", StringComparison.Ordinal));
            stage.Log.Lines.ShouldNotContain(l => l.Contains("invented-lease", StringComparison.Ordinal));
        }
    }

    private static (string Reason, string? Code) Fail(WorkerServerStandIn server)
    {
        var fail = server.Last("fail").ShouldNotBeNull().Json;
        server.Problems.ShouldBeEmpty();
        return (fail.GetProperty("reason").GetString()!, fail.TryGetProperty("code", out var code) ? code.GetString() : null);
    }
}
