// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Surveys;
using SilexGis.TherionService;
using SilexGis.TherionService.Worker;

namespace SilexGis.Api.Tests;

/// <summary>
/// The build worker's command line: what it refuses to start with, what it ends with, what its
/// commands say — and that its token is in none of it.
/// </summary>
public sealed class WorkerCommandTests : IDisposable
{
    private const string Token = WorkerServerHandler.Token;

    private readonly string scratch = WorkerStage.NewWork();
    private readonly WorkerLog log = new();
    private readonly StringWriter output = new();
    private readonly StringWriter error = new();
    private readonly WorkerServerStandIn server = new() { EmptyClaims = -1 };
    private ISurveyCompiler compiler = new FakeSurveyCompiler();

    public void Dispose()
    {
        // Whatever a case did, nothing the program said holds the token.
        (output.ToString() + error + string.Join('\n', log.Lines)).ShouldNotContain(Token);
        Directory.Delete(scratch, recursive: true);
    }

    // ----- What it does not start with -----

    [Theory]
    [InlineData("--token", "sgw_x")]
    [InlineData("--once", "--wait")]
    [InlineData("--once", "--wait", "61")]
    [InlineData("--once", "--wait", "-1")]
    [InlineData("--once", "--wait", "soon")]
    [InlineData("--wait", "5")]
    [InlineData("run", "--once")]
    [InlineData("check", "waiting")]
    public async Task Arguments_it_does_not_know_are_refused(params string[] args)
    {
        (await RunAsync(args)).ShouldBe(WorkerExitCodes.Usage);

        error.ToString().ShouldContain("silexgis-worker --once [--wait SECONDS]");
        error.ToString().ShouldNotContain("sgw_x");
        server.Calls.ShouldBeEmpty();
    }

    public static TheoryData<string, string, string> Refused() => new()
    {
        { "Server", "", "SILEXGIS__Worker__Server" },
        { "Server", "caves.example.org", "SILEXGIS__Worker__Server" },
        { "Server", "ftp://caves.example.org", "SILEXGIS__Worker__Server" },
        { "Server", "https://somebody:a-password@caves.example.org", "SILEXGIS__Worker__Server" },
        // The token and every survey would go in clear.
        { "Server", "http://caves.example.org", "SILEXGIS__Worker__AllowInsecureServer" },
        { "Server", "http://192.0.2.7:8080", "SILEXGIS__Worker__AllowInsecureServer" },
        { "Token", "", "SILEXGIS__Worker__TokenFile" },
        { "Token", "sgn_a-render-nodes-token-0123456789-0123456789-012345", "does not hold a worker's token" },
        { "Token", "sgw_two tokens\nsgw_in one", "does not hold a worker's token" },
        { "Capabilities", " , ", "SILEXGIS__Worker__Capabilities" },
        { "Capabilities", "Therion!", "SILEXGIS__Worker__Capabilities" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Settings_it_cannot_work_with_are_refused_in_a_line_that_names_them(string setting, string value, string named)
    {
        (await RunAsync([], (setting, value))).ShouldBe(WorkerExitCodes.Usage);
        (await RunAsync(["--once"], (setting, value))).ShouldBe(WorkerExitCodes.Usage);
        (await RunAsync(["waiting"], (setting, value))).ShouldBe(WorkerExitCodes.Usage);

        error.ToString().ShouldContain(named);
        error.ToString().ShouldNotContain("a-password");
        error.ToString().ShouldNotContain("a-render-nodes-token");
        error.ToString().Trim().Split('\n').Length.ShouldBe(3);
        server.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_work_directory_it_cannot_write_is_refused()
    {
        // A file where the directory should be: refused whoever runs the test.
        var file = Path.Combine(scratch, "a-file");
        await File.WriteAllTextAsync(file, "");

        (await RunAsync(["--once"], ("WorkDir", Path.Combine(file, "tasks")))).ShouldBe(WorkerExitCodes.Usage);

        error.ToString().ShouldContain("SILEXGIS__Worker__WorkDir");
    }

    [Theory]
    [InlineData("http://127.0.0.1:5000")]
    [InlineData("http://localhost:5000")]
    [InlineData("http://[::1]:5000")]
    public async Task Plain_http_to_this_machine_is_accepted(string address) =>
        (await RunAsync(["--once"], ("Server", address))).ShouldBe(WorkerExitCodes.Ok);

    [Fact]
    public async Task Plain_http_to_another_machine_is_accepted_when_it_was_allowed() =>
        (await RunAsync(["--once"], ("Server", "http://web:8080"), ("AllowInsecureServer", "true"))).ShouldBe(WorkerExitCodes.Ok);

    // ----- The token -----

    [Fact]
    public async Task The_tokens_file_wins_over_the_variable()
    {
        var file = Path.Combine(scratch, "token");
        await File.WriteAllTextAsync(file, "  " + Token + "\r\n");

        (await RunAsync(["--once"], ("TokenFile", file), ("Token", "sgw_another-token-0123456789-0123456789-0123456789"))).ShouldBe(WorkerExitCodes.Ok);

        // The stand-in checks whose token each request carried.
        server.Problems.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_tokens_file_that_holds_none_is_refused_and_not_quoted()
    {
        var file = Path.Combine(scratch, "token");
        await File.WriteAllTextAsync(file, "not what belongs here");

        (await RunAsync(["--once"], ("TokenFile", file))).ShouldBe(WorkerExitCodes.Usage);

        error.ToString().ShouldContain(file);
        error.ToString().ShouldNotContain("belongs here");
    }

    // ----- What it ends with -----

    [Fact]
    public async Task One_task_is_asked_for_with_the_wait_it_was_given()
    {
        (await RunAsync(["--once"])).ShouldBe(WorkerExitCodes.Ok);
        server.Last("claim")!.Json.GetProperty("waitSeconds").GetInt32().ShouldBe(20);

        (await RunAsync(["--once", "--wait", "0"])).ShouldBe(WorkerExitCodes.Ok);
        server.Last("claim")!.Json.GetProperty("waitSeconds").GetInt32().ShouldBe(0);
    }

    [Theory]
    [InlineData(401, WorkerProtocol.Unauthorized, WorkerExitCodes.Unauthorized)]
    [InlineData(400, WorkerProtocol.ProtocolUnsupported, WorkerExitCodes.Protocol)]
    [InlineData(404, WorkerProtocol.Disabled, WorkerExitCodes.Unreachable)]
    [InlineData(502, null, WorkerExitCodes.Unreachable)]
    public async Task A_server_that_will_not_have_it_is_told_by_the_exit_code(int status, string? code, int exit)
    {
        server.Instead = _ => WorkerServerHandler.Refuses(status, code);

        (await RunAsync(["--once"])).ShouldBe(exit);
        (await RunAsync(["waiting"])).ShouldBe(exit);
        (await RunAsync(["check"])).ShouldBe(exit);
    }

    [Fact]
    public async Task Told_to_stop_it_ends_with_nothing_wrong()
    {
        using var stop = new CancellationTokenSource();
        server.Before = c =>
        {
            if (c.Route == "claim")
            {
                stop.Cancel();
            }

            return Task.CompletedTask;
        };

        (await RunAsync([], stop.Token).WaitAsync(TimeSpan.FromSeconds(60))).ShouldBe(WorkerExitCodes.Ok);

        // Its own directory goes with it.
        Directory.GetDirectories(Path.Combine(scratch, "tasks")).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_health_checks_file_is_touched_when_the_server_answers_and_only_then()
    {
        var alive = Path.Combine(scratch, "run", "alive");
        server.Instead = _ => throw new HttpRequestException("Nobody answers.");
        await RunAsync(["--once"], ("AliveFile", alive));
        File.Exists(alive).ShouldBeFalse();

        server.Instead = null;
        await RunAsync(["--once"], ("AliveFile", alive));
        File.Exists(alive).ShouldBeTrue();

        // One that cannot be written costs no work.
        (await RunAsync(["--once"], ("AliveFile", Path.Combine(alive, "below-a-file")))).ShouldBe(WorkerExitCodes.Ok);
    }

    // ----- waiting -----

    [Fact]
    public async Task Waiting_checks_in_first_and_answers_by_its_exit_code()
    {
        (await RunAsync(["waiting"])).ShouldBe(WorkerExitCodes.NothingWaits);
        server.Calls.Select(c => c.Route).ShouldBe(["hello", "waiting"]);
        server.Calls[0].Json.GetProperty("steps").GetArrayLength().ShouldBe(1);

        server.Instead = c => c.Route == "waiting" ? WorkerServerHandler.Says(new WorkerWaitingAnswer(1, [new WorkerWaiting("therion", 2)])) : null;
        (await RunAsync(["waiting"])).ShouldBe(WorkerExitCodes.Ok);
        output.ToString().Trim().Split('\n')[^1].Trim().ShouldBe("therion 2");
    }

    [Fact]
    public async Task Waiting_on_a_machine_without_a_compiler_does_not_announce_that_the_worker_has_none()
    {
        compiler = new NoSurveyCompiler();

        (await RunAsync(["waiting"])).ShouldBe(WorkerExitCodes.NothingWaits);

        server.Calls.Select(c => c.Route).ShouldBe(["waiting"]);
    }

    // ----- check -----

    [Fact]
    public async Task Check_needs_neither_a_server_nor_a_token()
    {
        (await RunAsync(["check"], ("Server", ""), ("Token", ""))).ShouldBe(WorkerExitCodes.Ok);

        var said = output.ToString();
        said.ShouldContain(PipelineSteps.TherionCompile);
        said.ShouldContain("up to 1080 s");
        said.ShouldContain("600 s");
        said.ShouldContain("would be offered");
        server.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Check_says_what_the_server_says_and_ends_accordingly()
    {
        (await RunAsync(["check"])).ShouldBe(WorkerExitCodes.Ok);
        output.ToString().ShouldContain("invented-box");

        server.Instead = _ => WorkerServerHandler.Says(WorkerServerStandIn.Hello(new WorkerCapabilityOffer("therion", false, "sandbox_not_attested")));
        (await RunAsync(["check"])).ShouldBe(WorkerExitCodes.NotReady);
        output.ToString().ShouldContain("no administrator has said that this machine runs the shipped set-up");
    }

    [Fact]
    public async Task Check_says_no_for_a_machine_that_does_not_confine_its_compiles_and_why()
    {
        compiler = new FakeSurveyCompiler { Confined = false };

        (await RunAsync(["check"], ("Server", ""), ("Token", ""))).ShouldBe(WorkerExitCodes.NotReady);

        output.ToString().ShouldContain("it does not confine its compiles");
    }

    [Fact]
    public async Task Check_says_no_when_the_compiler_does_not_answer_whatever_the_server_says()
    {
        compiler = new NoSurveyCompiler();
        (await RunAsync(["check"])).ShouldBe(WorkerExitCodes.NotReady);
        output.ToString().ShouldContain("does not answer");

        // A compile service that is not there: what it would do is assumed until it says, and it is not ready.
        (await RunAsync(["check"], realCompiler: true, ("SurveyCompiler:Mode", "service"), ("SurveyCompiler:Url", "http://127.0.0.1:1"),
            ("SurveyCompiler:ServiceSecret", "an-invented-shared-secret"))).ShouldBe(WorkerExitCodes.NotReady);
        (output.ToString() + error + string.Join('\n', log.Lines)).ShouldNotContain("an-invented-shared-secret");
    }

    [Fact]
    public async Task Check_refuses_settings_that_are_wrong_as_a_start_does()
    {
        (await RunAsync(["check"], ("Server", "http://caves.example.org"))).ShouldBe(WorkerExitCodes.Usage);
        (await RunAsync(["check"], ("Token", "not-one"))).ShouldBe(WorkerExitCodes.Usage);
    }

    // ----- The program itself -----

    [Fact]
    public async Task The_programs_first_word_makes_it_a_worker_and_nothing_listens()
    {
        var (exit, said, wrong) = await ProgramAsync(["worker", "check"], []);

        exit.ShouldBe(WorkerExitCodes.NotReady, wrong);
        said.ShouldContain("silexgis-worker");
        said.ShouldContain("Compiler:");
        (said + wrong).ShouldNotContain("Now listening");
    }

    [Fact]
    public async Task No_program_the_worker_starts_is_given_its_token()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The stand-in for the compiler is a shell script.");
            return;
        }

        // A compiler that writes down what it can see of the worker: its own environment and command
        // line, and those of the program that started it.
        var seen = Path.Combine(scratch, "seen");
        var therion = Path.Combine(scratch, "therion");
        await File.WriteAllTextAsync(therion, $"""
            #!/bin/sh
            {"{"} env; tr '\0' '\n' < /proc/$PPID/cmdline; tr '\0' '\n' < /proc/$PPID/environ; echo asked; {"}"} >> '{seen}' 2>&1
            echo 'therion 6.3.4 (2025-04-08)'
            """);
        File.SetUnixFileMode(therion, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var (_, said, wrong) = await ProgramAsync(["worker", "check"], new()
        {
            ["SILEXGIS__Worker__Token"] = Token,
            ["SILEXGIS__SurveyCompiler__Mode"] = "local",
            ["SILEXGIS__SurveyCompiler__TherionPath"] = therion,
            ["SILEXGIS__SurveyCompiler__AllowUnsandboxed"] = "true",
        });

        var written = await File.ReadAllTextAsync(seen);
        written.ShouldContain("asked", customMessage: said + wrong);
        written.ShouldNotContain(Token);
        (said + wrong).ShouldNotContain(Token);
        said.ShouldContain("in SILEXGIS__Worker__Token");
    }

    private static async Task<(int Exit, string Output, string Error)> ProgramAsync(string[] args, Dictionary<string, string> environment)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(typeof(TherionServiceHost).Assembly.Location);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("SILEXGIS__", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }

        start.Environment["SILEXGIS__Worker__WorkDir"] = Path.Combine(TestScratch.Root, "worker-check");
        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
        }

        using var program = Process.Start(start)!;
        var said = program.StandardOutput.ReadToEndAsync();
        var wrong = program.StandardError.ReadToEndAsync();
        try
        {
            await program.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(2));
        }
        catch (TimeoutException)
        {
            program.Kill(entireProcessTree: true);
            throw;
        }

        return (program.ExitCode, await said, await wrong);
    }

    private Task<int> RunAsync(string[] args, params (string Name, string Value)[] settings) =>
        RunAsync(args, realCompiler: false, CancellationToken.None, settings);

    private Task<int> RunAsync(string[] args, CancellationToken stopping) => RunAsync(args, realCompiler: false, stopping, []);

    private Task<int> RunAsync(string[] args, bool realCompiler, params (string Name, string Value)[] settings) =>
        RunAsync(args, realCompiler, CancellationToken.None, settings);

    private async Task<int> RunAsync(string[] args, bool realCompiler, CancellationToken stopping, (string Name, string Value)[] settings)
    {
        var values = new Dictionary<string, string?>
        {
            ["Worker:Server"] = "https://caves.example.org",
            ["Worker:Token"] = Token,
            ["Worker:TokenFile"] = Path.Combine(scratch, "no-such-file"),
            ["Worker:WorkDir"] = Path.Combine(scratch, "tasks"),
            ["Worker:AliveFile"] = "",
        };
        foreach (var (name, value) in settings)
        {
            values[name.Contains(':', StringComparison.Ordinal) ? name : "Worker:" + name] = value;
        }

        // On a thread of its own and told to stop after a while: a program that should have refused and
        // did not would otherwise work for ever, on a server that answers without ever waiting.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        stop.CancelAfter(TimeSpan.FromSeconds(30));
        return await Task.Run(() => WorkerCommand.RunAsync(
            args,
            new WorkerCommandContext(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), output, error)
            {
                Handler = server,
                Client = WorkerStage.QuickClient,
                Loop = new WorkerLoopSettings
                {
                    CompilerPause = TimeSpan.FromMilliseconds(5),
                    CompilerWait = TimeSpan.FromMilliseconds(50),
                    IdlePause = TimeSpan.FromMilliseconds(1),
                    OneShotTries = 2,
                },
                Logging = logging => logging.ClearProviders().AddProvider(log),
                Services = services =>
                {
                    if (!realCompiler)
                    {
                        services.RemoveAll<ISurveyCompiler>();
                        services.AddSingleton(compiler);
                    }
                },
            },
            stop.Token), CancellationToken.None);
    }
}
