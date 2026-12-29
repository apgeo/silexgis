// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Surveys;
using SilexGis.TherionService;

namespace SilexGis.Api.Tests;

/// <summary>
/// The survey compiler service's own surface, in this process on a test server: what it answers a
/// project with, and what it refuses before the compiler is started. The projects are invented.
/// </summary>
public sealed class TherionServiceTests
{
    private const string Config = "proba.thconfig";

    private static readonly (string, string)[] Project =
    [
        (Config, "source proba.th\nexport model -o \"out/proba.lox\"\nexport map -o proba-plan.pdf\n"),
        ("proba.th", "survey proba\nendsurvey\n"),
    ];

    [Fact]
    public async Task It_says_whether_it_can_compile_and_with_which_compiler()
    {
        await using (var service = await TherionServiceHarness.StartAsync(new FakeSurveyCompiler()))
        {
            var status = (await StatusAsync(service)).ShouldNotBeNull();
            status.VolumeId.ShouldNotBeNull().Length.ShouldBe(32);
            status.ShouldBe(new SurveyCompilerServiceStatus(
                true, FakeSurveyCompiler.FakeVersion, Launcher: false, Slots: 1, IsolatesCompiles: false, PathMode: false, VolumeId: status.VolumeId));
        }

        await using (var none = await TherionServiceHarness.StartAsync(new NoSurveyCompiler()))
        {
            var status = (await StatusAsync(none)).ShouldNotBeNull();
            status.ShouldBe(new SurveyCompilerServiceStatus(
                false, null, Launcher: false, Slots: 1, IsolatesCompiles: false, PathMode: false, VolumeId: status.VolumeId));

            using var refused = await PostAsync(none, TherionServiceHarness.Tar(Project));
            refused.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            (await CodeAsync(refused)).ShouldBe("therion_service.unavailable");
        }
    }

    [Fact]
    public async Task A_project_is_answered_with_how_it_ended_its_log_and_its_outputs_and_the_run_is_removed()
    {
        var compiler = new FakeSurveyCompiler();
        await using var service = await TherionServiceHarness.StartAsync(compiler);

        using var response = await PostAsync(service, TherionServiceHarness.Tar(Project));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe(SurveyProjectTar.MediaType);
        var answer = await TherionServiceHarness.ReadTarAsync(await response.Content.ReadAsStreamAsync());

        // The manifest first, then the log and the outputs, and nothing the caller sent.
        answer.Keys.First().ShouldBe(SurveyCompilerServiceProtocol.ManifestName);
        answer.Keys.ShouldBe(
            [SurveyCompilerServiceProtocol.ManifestName, "therion.log", "out/proba.lox", "proba-plan.pdf"], ignoreOrder: true);
        var manifest = JsonSerializer.Deserialize<SurveyCompilerServiceResult>(
            answer[SurveyCompilerServiceProtocol.ManifestName], JsonSerializerOptions.Web)!;
        manifest.Succeeded.ShouldBeTrue();
        manifest.ExitCode.ShouldBe(0);
        manifest.OutputFiles.ShouldBe(["out/proba.lox", "proba-plan.pdf"]);
        manifest.Version.ShouldBe(FakeSurveyCompiler.FakeVersion);
        answer["out/proba.lox"].ShouldBe("invented out/proba.lox");

        compiler.LastProject.Keys.ShouldBe([Config, "proba.th"], ignoreOrder: true);
        service.Leftovers().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("soon")]
    [InlineData("-1")]
    [InlineData("+1700000000")]
    [InlineData("1700000000.5")]
    [InlineData("315532799")]
    [InlineData("4102444800")]
    [InlineData("99999999999999999999")]
    public async Task A_compile_whose_time_is_missing_or_out_of_bounds_is_refused_before_anything_runs(string? epoch)
    {
        var compiler = new FakeSurveyCompiler();
        await using var service = await TherionServiceHarness.StartAsync(compiler);

        using var response = await PostAsync(service, TherionServiceHarness.Tar(Project), epoch: epoch);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await CodeAsync(response)).ShouldBe(SurveyCompilerServiceProtocol.EpochInvalidCode);
        compiler.Calls.ShouldBe(0);
        service.Leftovers().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("315532800")]
    [InlineData("1700000000")]
    [InlineData("4102444799")]
    public async Task The_compiles_time_reaches_the_compiler_as_the_caller_gave_it(string epoch)
    {
        var compiler = new FakeSurveyCompiler();
        await using var service = await TherionServiceHarness.StartAsync(compiler);

        using var response = await PostAsync(service, TherionServiceHarness.Tar(Project), epoch: epoch);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        compiler.LastRequest.ShouldNotBeNull().SourceDateEpoch.ShouldBe(long.Parse(epoch, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task A_caller_whose_work_is_traced_finds_its_trace_in_the_services_log_and_another_finds_no_line()
    {
        await using var service = await TherionServiceHarness.StartAsync(new FakeSurveyCompiler());
        using (await PostAsync(service, TherionServiceHarness.Tar(Project)))
        {
        }

        service.Told().Where(l => l.StartsWith("Trace ", StringComparison.Ordinal)).ShouldBeEmpty();

        const string Trace = "0af7651916cd43dd8448eb211c80319c";
        using var client = service.Client();
        client.DefaultRequestHeaders.TryAddWithoutValidation("traceparent", $"00-{Trace}-b7ad6b7169203331-01").ShouldBeTrue();
        using var response = await client.PostAsync(SurveyCompilerServiceProtocol.CompilePath, new ByteArrayContent([]));

        var line = service.Told().Where(l => l.StartsWith("Trace ", StringComparison.Ordinal)).ShouldHaveSingleItem();
        line.ShouldStartWith($"Trace {Trace}: answered {(int)response.StatusCode} after ");
    }

    [Fact]
    public async Task It_says_the_fingerprint_of_its_compilers_environment_and_how_many_lines_of_a_therion_ini_it_left_out()
    {
        var summary = StepResourceSummary.Empty(StepResourceSummary.SourceRunner) with
        {
            WallMs = 1200,
            ExitCode = 0,
            Confinement = ConfinementFacts.BySetpriv.ToSummary(),
        };
        var compiler = new FakeSurveyCompiler { Environment = "0123456789ab", IniLinesDropped = 3, Resources = summary };
        await using var service = await TherionServiceHarness.StartAsync(compiler);

        var said = (await StatusAsync(service)).ShouldNotBeNull();
        said.ShouldBe(new SurveyCompilerServiceStatus(
            true, FakeSurveyCompiler.FakeVersion, "0123456789ab", Launcher: false, Slots: 1, IsolatesCompiles: false, PathMode: false, VolumeId: said.VolumeId));
        using var response = await PostAsync(service, TherionServiceHarness.Tar(Project));
        var answer = await TherionServiceHarness.ReadTarAsync(await response.Content.ReadAsStreamAsync());
        var manifest = JsonSerializer.Deserialize<SurveyCompilerServiceResult>(answer[SurveyCompilerServiceProtocol.ManifestName], JsonSerializerOptions.Web)!;
        manifest.IniLinesDropped.ShouldBe(3);
        manifest.Resources.ShouldNotBeNull().Confinement.ShouldNotBeNull().Mechanism.ShouldBe(StepConfinement.Landlock);
        manifest.Resources.WallMs.ShouldBe(1200);
    }

    [Fact]
    public async Task It_says_what_confines_its_compiles_and_how_many_it_honours()
    {
        var compiler = new FakeSurveyCompiler { Confinement = ConfinementFacts.BySetpriv };
        await using var service = await TherionServiceHarness.StartAsync(compiler);

        var status = (await StatusAsync(service)).ShouldNotBeNull();
        status.Confinement.ShouldBe("landlock");
        status.LandlockAbi.ShouldBeNull();
        status.Scopes.ShouldBe([]);
        status.Launcher.ShouldBe(false);
        status.IsolatesCompiles.ShouldBe(false);
        status.Slots.ShouldBe(1);
    }

    [Fact]
    public async Task Asked_for_four_compiles_at_once_without_compiles_kept_apart_it_honours_one()
    {
        var compiler = new GatedCompiler();
        await using var service = await TherionServiceHarness.StartAsync(
            compiler, new Dictionary<string, string?> { ["TherionService:MaxConcurrentCompiles"] = "4" });
        (await StatusAsync(service)).ShouldNotBeNull().Slots.ShouldBe(1);

        var ct = TestContext.Current.CancellationToken;
        var first = PostAsync(service, TherionServiceHarness.Tar(Project));
        var second = PostAsync(service, TherionServiceHarness.Tar(Project));
        await compiler.Entered.WaitAsync(TimeSpan.FromSeconds(10), ct);

        // One is in; the other waits its turn outside the compiler however long the first takes.
        await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        compiler.Started.ShouldBe(1);
        compiler.Release.TrySetResult();

        using (var a = await first)
        using (var b = await second)
        {
            a.StatusCode.ShouldBe(HttpStatusCode.OK);
            b.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        compiler.Started.ShouldBe(2);
        compiler.MostAtOnce.ShouldBe(1);
    }

    [Fact]
    public async Task A_compiler_that_keeps_compiles_apart_has_the_setting_honoured_up_to_eight()
    {
        foreach (var (asked, honoured) in new[] { ("4", 4), ("20", 8), ("0", 1) })
        {
            await using var service = await TherionServiceHarness.StartAsync(
                new FakeSurveyCompiler { IsolatesCompiles = true, Confinement = ConfinementFacts.ByBubblewrap },
                new Dictionary<string, string?> { ["TherionService:MaxConcurrentCompiles"] = asked });
            var status = (await StatusAsync(service)).ShouldNotBeNull();
            status.Slots.ShouldBe(honoured, asked);
            status.IsolatesCompiles.ShouldBe(true);
            status.Confinement.ShouldBe("bwrap");
        }
    }

    [Fact]
    public void The_run_directory_is_taken_out_of_the_paths_the_log_names()
    {
        var run = Path.Combine(TestScratch.Root, "work", "3f2a");
        var log = $"writing {run}/out/proba.lox ... done\nworking in {run}\n";

        TherionServiceHost.RelativeToProject(log, run).ShouldBe("writing out/proba.lox ... done\nworking in .\n");
    }

    [Theory]
    [InlineData("escape")]
    [InlineData("rooted")]
    [InlineData("link")]
    public async Task A_project_with_an_entry_that_is_not_an_ordinary_file_inside_it_is_refused_before_anything_runs(string kind)
    {
        var compiler = new FakeSurveyCompiler();
        await using var service = await TherionServiceHarness.StartAsync(compiler);
        var outside = $"silexgis-escaped-{Guid.NewGuid():N}.th";
        (string, string) hostile = kind switch
        {
            "escape" => ($"../{outside}", "survey escaped\nendsurvey\n"),
            "rooted" => ($"/{outside}", "survey escaped\nendsurvey\n"),
            _ => ("secrets.th", "->/etc/passwd"),
        };

        using var response = await PostAsync(service, TherionServiceHarness.Tar([.. Project, hostile]));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await CodeAsync(response)).ShouldBe("therion_service.project_invalid");
        compiler.Calls.ShouldBe(0);

        // Where each hostile entry would have landed: a "../" entry beside the run's own
        // directory, in the service's work directory, and a rooted one at the root of the disk.
        File.Exists(Path.Combine(service.WorkDir, outside)).ShouldBeFalse();
        File.Exists(Path.Combine(Path.GetPathRoot(service.WorkDir)!, outside)).ShouldBeFalse();
        service.Leftovers().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_configuration_that_is_not_a_file_at_the_top_of_the_project_is_refused()
    {
        var compiler = new FakeSurveyCompiler();
        await using var service = await TherionServiceHarness.StartAsync(compiler);

        using (var nested = await PostAsync(service, TherionServiceHarness.Tar(Project), config: "out/proba.thconfig"))
        {
            nested.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await CodeAsync(nested)).ShouldBe("therion_service.config_invalid");
        }

        using (var missing = await PostAsync(service, TherionServiceHarness.Tar(Project), config: "other.thconfig"))
        {
            missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await CodeAsync(missing)).ShouldBe("therion_service.config_missing");
        }

        compiler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task A_project_that_is_not_a_tar_or_is_too_large_is_refused()
    {
        var compiler = new FakeSurveyCompiler();
        await using var service = await TherionServiceHarness.StartAsync(
            compiler, new Dictionary<string, string?> { ["TherionService:MaxProjectBytes"] = "1048576" });

        using (var octets = await PostAsync(service, TherionServiceHarness.Tar(Project), mediaType: "application/octet-stream"))
        {
            octets.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        }

        using (var large = await PostAsync(service, TherionServiceHarness.Tar([.. Project, ("big.th2", new string('x', 2 * 1024 * 1024))])))
        {
            large.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
            (await CodeAsync(large)).ShouldBe("therion_service.project_too_large");
        }

        compiler.Calls.ShouldBe(0);
        service.Leftovers().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_compile_that_runs_out_of_time_is_answered_as_such()
    {
        await using var service = await TherionServiceHarness.StartAsync(new SlowCompiler());

        using var response = await PostAsync(service, TherionServiceHarness.Tar(Project));

        response.StatusCode.ShouldBe(HttpStatusCode.GatewayTimeout);
        (await CodeAsync(response)).ShouldBe("therion_service.timeout");
        service.Leftovers().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_compile_stopped_for_writing_more_than_a_run_may_hold_is_answered_as_such_and_its_run_removed()
    {
        await using var service = await TherionServiceHarness.StartAsync(new TooLargeCompiler());

        using var response = await PostAsync(service, TherionServiceHarness.Tar(Project));

        response.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await CodeAsync(response)).ShouldBe(SurveyCompilerServiceProtocol.RunTooLargeCode);
        service.Leftovers().ShouldBeEmpty();
    }

    [Fact]
    public async Task The_log_is_written_back_as_a_new_file_never_through_what_the_compile_left_at_its_name()
    {
        var outside = Path.Combine(TestScratch.Root, $"silexgis-test-therionservice-outside-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(outside, "invented file outside the run", TestContext.Current.CancellationToken);
        try
        {
            var compiler = new LinkingCompiler(outside);
            await using var service = await TherionServiceHarness.StartAsync(compiler);

            using var response = await PostAsync(service, TherionServiceHarness.Tar(Project));

            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            var answer = await TherionServiceHarness.ReadTarAsync(await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
            answer[SandboxedTherionRunner.LogFileName].ShouldBe(LinkingCompiler.Log);
            (await File.ReadAllTextAsync(outside, TestContext.Current.CancellationToken)).ShouldBe("invented file outside the run");
            service.Leftovers().ShouldBeEmpty();
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public async Task A_settling_ends_what_compiles_left_running_only_while_no_other_compile_runs_and_only_when_allowed()
    {
        var ct = TestContext.Current.CancellationToken;
        var ended = 0;
        using var turns = new TherionServiceHost.CompileTurns(
            Options.Create(new TherionServiceOptions { MaxConcurrentCompiles = 3, EndLeftoverProcesses = true }),
            new FakeSurveyCompiler { IsolatesCompiles = true },
            NullLogger<TherionServiceHost.CompileTurns>.Instance)
        {
            EndAll = () => new LeftoverEnding(Interlocked.Increment(ref ended), 0),
            FailClosed = _ => throw new InvalidOperationException("nothing survives here"),
        };

        await turns.WaitAsync(ct);
        await turns.WaitAsync(ct);

        // The first compile has ended; the second still runs, so nothing is ended yet, and a third
        // compile is not admitted while the settling waits.
        var settling = turns.SettleAsync(null, ct);
        await Task.Delay(300, ct);
        settling.IsCompleted.ShouldBeFalse();
        ended.ShouldBe(0);
        var third = turns.WaitAsync(ct);
        await Task.Delay(200, ct);
        third.IsCompleted.ShouldBeFalse();
        turns.Active.ShouldBe(2);

        // The second ends and settles too: one ending, while neither runs.
        var second = turns.SettleAsync(null, ct);
        await settling.WaitAsync(TimeSpan.FromSeconds(10), ct);
        ended.ShouldBe(1);

        // The first gives its turn back; the third is admitted before or after the second's
        // settling, and that settling ends what is left only once no compile but its own holds a turn.
        turns.Release();
        await third.WaitAsync(TimeSpan.FromSeconds(10), ct);
        turns.Release();
        await second.WaitAsync(TimeSpan.FromSeconds(10), ct);
        ended.ShouldBe(2);
        turns.Release();
        turns.Active.ShouldBe(0);

        var never = 0;
        using var off = new TherionServiceHost.CompileTurns(
            Options.Create(new TherionServiceOptions()), new FakeSurveyCompiler(), NullLogger<TherionServiceHost.CompileTurns>.Instance)
        {
            EndAll = () => new LeftoverEnding(++never, 0),
            FailClosed = _ => throw new InvalidOperationException("nothing survives here"),
        };
        await off.WaitAsync(ct);
        await off.SettleAsync(null, ct);
        off.Release();
        never.ShouldBe(0);
        new TherionServiceOptions().EndLeftoverProcesses.ShouldBeFalse();
    }

    [Theory]
    [InlineData("clean", false)]
    [InlineData("never-started", false)]
    [InlineData("processes-remaining", true)]
    [InlineData("no-report", true)]
    [InlineData("landlock-5", true)]
    [InlineData("no-launcher", true)]
    [InlineData("nothing-known", true)]
    [InlineData("never-started-other-exit", true)]
    [InlineData("report-without-started", true)]
    [InlineData("clean-but-unsettled", true)]
    public async Task Only_a_clean_end_under_the_launcher_skips_the_ending_of_every_leftover(string end, bool endsAll)
    {
        var ct = TestContext.Current.CancellationToken;
        var ended = 0;
        using var turns = new TherionServiceHost.CompileTurns(
            Options.Create(new TherionServiceOptions { MaxConcurrentCompiles = 2, EndLeftoverProcesses = true }),
            new FakeSurveyCompiler { IsolatesCompiles = true },
            NullLogger<TherionServiceHost.CompileTurns>.Instance)
        {
            EndAll = () => new LeftoverEnding(Interlocked.Increment(ref ended), 0),
            FailClosed = _ => throw new InvalidOperationException("nothing survives here"),
        };

        var run = End(end);
        (TherionServiceHost.CompileTurns.UncleanReason(run) is not null).ShouldBe(endsAll);
        await turns.WaitAsync(ct);
        await turns.SettleAsync(run, ct).WaitAsync(TimeSpan.FromSeconds(10), ct);
        turns.Release();

        ended.ShouldBe(endsAll ? 1 : 0);
    }

    [Fact]
    public async Task An_unclean_end_beside_a_running_compile_waits_for_it_and_admits_no_other_meanwhile()
    {
        var ct = TestContext.Current.CancellationToken;
        var ended = 0;
        using var turns = new TherionServiceHost.CompileTurns(
            Options.Create(new TherionServiceOptions { MaxConcurrentCompiles = 3, EndLeftoverProcesses = true }),
            new FakeSurveyCompiler { IsolatesCompiles = true },
            NullLogger<TherionServiceHost.CompileTurns>.Instance)
        {
            EndAll = () => new LeftoverEnding(Interlocked.Increment(ref ended), 0),
            FailClosed = _ => throw new InvalidOperationException("nothing survives here"),
        };

        await turns.WaitAsync(ct);
        await turns.WaitAsync(ct);

        // A clean end beside the running compile settles at once and ends nothing.
        await turns.SettleAsync(End("clean"), ct).WaitAsync(TimeSpan.FromSeconds(10), ct);
        ended.ShouldBe(0);

        // An unclean one waits for the other compile, and no third is admitted meanwhile.
        var settling = turns.SettleAsync(End("processes-remaining"), ct);
        await Task.Delay(300, ct);
        settling.IsCompleted.ShouldBeFalse();
        var third = turns.WaitAsync(ct);
        await Task.Delay(200, ct);
        third.IsCompleted.ShouldBeFalse();
        ended.ShouldBe(0);

        turns.Release();
        await settling.WaitAsync(TimeSpan.FromSeconds(10), ct);
        ended.ShouldBe(1);
        await third.WaitAsync(TimeSpan.FromSeconds(10), ct);
        turns.Release();
        turns.Release();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public async Task A_settling_whose_ending_leaves_something_running_stops_the_service_and_never_returns_normally(int survivors)
    {
        // int.MinValue stands for an ending that throws rather than answer.
        var ct = TestContext.Current.CancellationToken;
        var failedClosed = new List<string>();
        using var turns = new TherionServiceHost.CompileTurns(
            Options.Create(new TherionServiceOptions { MaxConcurrentCompiles = 2, EndLeftoverProcesses = true }),
            new FakeSurveyCompiler { IsolatesCompiles = true },
            NullLogger<TherionServiceHost.CompileTurns>.Instance)
        {
            EndAll = () => survivors == int.MinValue ? throw new IOException("invented: /proc unreadable") : new LeftoverEnding(40, survivors),
            FailClosed = failedClosed.Add,
        };

        await turns.WaitAsync(ct);
        var settling = turns.SettleAsync(End("processes-remaining"), ct);

        await Should.ThrowAsync<SurveyCompileUnsettledException>(() => settling.WaitAsync(TimeSpan.FromSeconds(10), ct));
        failedClosed.ShouldHaveSingleItem().ShouldContain("could not be ended");

        // The admission is given back however the settling ended, so a stand-in that returned
        // leaves a usable gate behind.
        turns.Release();
        await turns.WaitAsync(ct).WaitAsync(TimeSpan.FromSeconds(10), ct);
        turns.Release();
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public async Task Without_the_ending_of_leftovers_an_unclean_end_beside_another_compile_is_refused_and_alone_answered(
        int slots, bool refused)
    {
        var ct = TestContext.Current.CancellationToken;
        var ended = 0;
        using var turns = new TherionServiceHost.CompileTurns(
            Options.Create(new TherionServiceOptions { MaxConcurrentCompiles = slots }),
            new FakeSurveyCompiler { IsolatesCompiles = true },
            NullLogger<TherionServiceHost.CompileTurns>.Instance)
        {
            EndAll = () => new LeftoverEnding(Interlocked.Increment(ref ended), 0),
            FailClosed = _ => throw new InvalidOperationException("never asked"),
        };

        await turns.WaitAsync(ct);
        var settling = turns.SettleAsync(End("processes-remaining"), ct);
        if (refused)
        {
            await Should.ThrowAsync<SurveyCompileUnsettledException>(() => settling);
        }
        else
        {
            await settling;
        }

        turns.Release();
        ended.ShouldBe(0);
        await turns.SettleAsync(End("clean"), ct);
    }

    [Fact]
    public async Task A_compile_left_unsettled_is_answered_500_and_its_run_is_neither_read_nor_removed()
    {
        string? running = null;
        var compiler = new FakeSurveyCompiler { WhileCompiling = r => running = r.ProjectDirectory, Resources = null };
        await using var service = await TherionServiceHarness.StartAsync(compiler, LeftoversEnded);
        service.Ending.Survivors = 3;

        using var response = await PostAsync(service, TherionServiceHarness.Tar(Project));

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain(TherionServiceHost.UnsettledCode);
        service.Ending.FailedClosed.ShouldBe(1);
        Directory.Exists(running).ShouldBeTrue();
        File.Exists(Path.Combine(running!, "therion.log")).ShouldBeTrue();
    }

    [Theory]
    [InlineData("-o.thconfig")]
    [InlineData("--help")]
    public async Task A_configuration_named_like_an_option_is_refused(string config)
    {
        var compiler = new FakeSurveyCompiler();
        await using var service = await TherionServiceHarness.StartAsync(compiler);

        using var client = service.Client();
        using var content = new ByteArrayContent(TherionServiceHarness.Tar((config, "source x.th\n")));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(SurveyProjectTar.MediaType);
        using var response = await client.PostAsync(
            $"/{SurveyCompilerServiceProtocol.CompilePath}?config={Uri.EscapeDataString(config)}&sourceDateEpoch=1700000000",
            content,
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        compiler.Calls.ShouldBe(0);
        TherionServiceHost.IsConfigName(config).ShouldBeFalse();
        TherionServiceHost.IsConfigName("proba.thconfig").ShouldBeTrue();
    }

    [Fact]
    public async Task A_compile_that_took_the_owners_rights_from_the_work_folders_is_still_answered_and_removed_and_a_start_repairs_them()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string? running = null;
        var compiler = new FakeSurveyCompiler { WhileCompiling = r => running = r.ProjectDirectory };
        await using var service = await TherionServiceHarness.StartAsync(compiler, LeftoversEnded);
        // What a compile can do, by the end of it, to the folders its account owns, which Landlock
        // does not fence: its project and the folder of every run left with no rights at all.
        var settle = service.Settle;
        compiler.Settle = async (run, ct) =>
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(running!, UnixFileMode.None);
                File.SetUnixFileMode(Path.GetDirectoryName(running!)!, UnixFileMode.None);
            }

            await settle(run, ct);
        };

        using var response = await PostAsync(service, TherionServiceHarness.Tar(Project));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Directory.Exists(running).ShouldBeFalse();
        service.Leftovers().ShouldBeEmpty();

        // The whole work folder made unreadable, as a compile could leave it: the next start
        // gives it back its rights rather than fail.
        File.SetUnixFileMode(service.TarDir, UnixFileMode.None);
        File.SetUnixFileMode(service.WorkDir, UnixFileMode.None);
        await service.StopAsync();
        await using var again = await TherionServiceHarness.StartAsync(new FakeSurveyCompiler(), LeftoversEnded, service.WorkDir);
        (await StatusAsync(again)).ShouldNotBeNull().VolumeId.ShouldNotBeNull();
        Directory.EnumerateFileSystemEntries(again.TarDir).ShouldBeEmpty();
    }

    /// <summary>A compile's end as the runner hands it to the settling, by kind; the reports are invented.</summary>
    private static TherionRun? End(string kind)
    {
        var landlock8 = ConfinementFacts.ByLauncher(new LauncherProbe(8));
        var report = StepResourceSummary.Empty(StepResourceSummary.SourceWait4) with { Started = true, LeftoverProcesses = 1, LeftoversRemaining = 0 };
        return kind switch
        {
            "clean" => new TherionRun(0, null, Resources: report, Confinement: landlock8, Launched: true),
            "never-started" => new TherionRun(125, null, Resources: report with { Started = false, LeftoversRemaining = null }, Confinement: landlock8, Launched: true),
            "never-started-other-exit" => new TherionRun(0, null, Resources: report with { Started = false }, Confinement: landlock8, Launched: true),
            "report-without-started" => new TherionRun(0, null, Resources: report with { Started = null }, Confinement: landlock8, Launched: true),
            "processes-remaining" => new TherionRun(0, null, Resources: report with { LeftoversRemaining = 1 }, Confinement: landlock8, Launched: true),
            "no-report" => new TherionRun(
                0, null, Resources: StepResourceSummary.Empty(StepResourceSummary.SourceRunner), Confinement: landlock8, Launched: true),
            "landlock-5" => new TherionRun(0, null, Resources: report, Confinement: ConfinementFacts.ByLauncher(new LauncherProbe(5)), Launched: true),
            "no-launcher" => new TherionRun(0, null, Resources: StepResourceSummary.Empty(StepResourceSummary.SourceRunner), Confinement: ConfinementFacts.BySetpriv),
            "clean-but-unsettled" => new TherionRun(0, null, Resources: report, Confinement: landlock8, Launched: true, Unsettled: true),
            _ => null,
        };
    }

    private static readonly IReadOnlyDictionary<string, string?> LeftoversEnded =
        new Dictionary<string, string?> { ["TherionService:EndLeftoverProcesses"] = "true" };

    [Fact]
    public async Task A_tar_compile_is_settled_before_its_log_is_read_and_its_run_lies_under_tar()
    {
        string? running = null;
        var compiler = new FakeSurveyCompiler { WhileCompiling = r => running = r.ProjectDirectory };
        await using var service = await TherionServiceHarness.StartAsync(compiler, LeftoversEnded);

        using var response = await PostAsync(service, TherionServiceHarness.Tar(Project));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Path.GetDirectoryName(running).ShouldBe(service.TarDir);
        service.Ending.Calls.ShouldBe(1);
        service.Leftovers().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    public async Task Path_mode_is_offered_only_when_asked_for_with_compiles_confined_by_landlock_and_leftovers_ended(
        bool asked, bool landlock, bool endLeftovers, bool offered)
    {
        var compiler = new FakeSurveyCompiler { Confinement = landlock ? ConfinementFacts.ByLauncher(new LauncherProbe(8)) : ConfinementFacts.BySetpriv };
        await using var service = await TherionServiceHarness.StartAsync(compiler, new Dictionary<string, string?>
        {
            ["TherionService:PathMode"] = asked ? "true" : "false",
            ["TherionService:EndLeftoverProcesses"] = endLeftovers ? "true" : "false",
        });

        (await StatusAsync(service)).ShouldNotBeNull().PathMode.ShouldBe(offered);
    }

    [Fact]
    public async Task At_start_the_tar_runs_and_every_path_runs_project_are_removed_and_the_volume_id_is_kept()
    {
        var ct = TestContext.Current.CancellationToken;
        var work = Path.Combine(TestScratch.Root, $"silexgis-test-therionservice-{Guid.NewGuid():N}");
        var outside = Path.Combine(TestScratch.Root, $"silexgis-test-therionservice-outside-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(outside, "kept.th"), "invented, outside the work directory", ct);
        try
        {
            // Stopped, not disposed: disposing a harness removes its work directory.
            var first = await TherionServiceHarness.StartAsync(new FakeSurveyCompiler(), workDir: work);
            var volumeId = (await StatusAsync(first)).ShouldNotBeNull().VolumeId.ShouldNotBeNull();
            (await File.ReadAllTextAsync(Path.Combine(work, SurveyCompilerServiceProtocol.VolumeIdFile), ct)).ShouldBe(volumeId);
            await first.StopAsync();

            // What a stopped service left: a tar run, two path runs (one with an answer the
            // application has not read yet), and a link at a run's name.
            Directory.CreateDirectory(Path.Combine(work, "tar", "0123", "out"));
            var withAnswer = Path.Combine(work, "path", new string('a', 32));
            Directory.CreateDirectory(Path.Combine(withAnswer, "project", "caves"));
            Directory.CreateDirectory(Path.Combine(withAnswer, "answer", "files"));
            await File.WriteAllTextAsync(Path.Combine(withAnswer, "answer", "therion.log"), "invented", ct);
            var waiting = Path.Combine(work, "path", new string('b', 32));
            Directory.CreateDirectory(Path.Combine(waiting, "project"));
            File.CreateSymbolicLink(Path.Combine(work, "path", new string('c', 32)), outside);

            await using var second = await TherionServiceHarness.StartAsync(new FakeSurveyCompiler(), workDir: work);

            Directory.EnumerateFileSystemEntries(Path.Combine(work, "tar")).ShouldBeEmpty();
            Directory.Exists(Path.Combine(withAnswer, "project")).ShouldBeFalse();
            File.Exists(Path.Combine(withAnswer, "answer", "therion.log")).ShouldBeTrue();
            Directory.Exists(waiting).ShouldBeTrue();
            Directory.Exists(Path.Combine(waiting, "project")).ShouldBeFalse();
            UntrustedFilesExist(Path.Combine(work, "path", new string('c', 32))).ShouldBeFalse();
            File.Exists(Path.Combine(outside, "kept.th")).ShouldBeTrue();
            (await StatusAsync(second)).ShouldNotBeNull().VolumeId.ShouldBe(volumeId);
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    private static bool UntrustedFilesExist(string path) => SilexGis.Infrastructure.Files.UntrustedFiles.EntryExists(path);

    private static async Task<SurveyCompilerServiceStatus?> StatusAsync(TherionServiceHarness service)
    {
        using var client = service.Client();
        var text = await client.GetStringAsync(SurveyCompilerServiceProtocol.VersionPath);
        return JsonSerializer.Deserialize<SurveyCompilerServiceStatus>(text, JsonSerializerOptions.Web);
    }

    private static async Task<HttpResponseMessage> PostAsync(
        TherionServiceHarness service, byte[] tar, string config = Config, string mediaType = SurveyProjectTar.MediaType, string? epoch = "1700000000")
    {
        using var client = service.Client();
        var content = new ByteArrayContent(tar);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return await client.PostAsync(
            $"{SurveyCompilerServiceProtocol.CompilePath}?{SurveyCompilerServiceProtocol.ConfigParameter}={Uri.EscapeDataString(config)}"
            + $"&{SurveyCompilerServiceProtocol.TimeoutParameter}=30"
            + (epoch is null ? "" : $"&{SurveyCompilerServiceProtocol.EpochParameter}={Uri.EscapeDataString(epoch)}"),
            content);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    /// <summary>A compiler whose compiles wait at a gate, counting how many are inside at once.</summary>
    private sealed class GatedCompiler : ISurveyCompiler
    {
        private readonly Lock counting = new();
        private int inside;

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource EnteredSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => EnteredSource.Task;

        public int Started;

        public int MostAtOnce;

        public bool IsAvailable => true;

        public string? Version => "gated 1.0";

        public async Task<SurveyCompileResult> CompileAsync(
            SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            Interlocked.Increment(ref Started);
            var now = Interlocked.Increment(ref inside);
            lock (counting)
            {
                MostAtOnce = Math.Max(MostAtOnce, now);
            }

            EnteredSource.TrySetResult();
            try
            {
                await Release.Task.WaitAsync(ct);
                return new SurveyCompileResult(true, 0, "", [], "");
            }
            finally
            {
                Interlocked.Decrement(ref inside);
            }
        }
    }

    /// <summary>A compiler whose every compile runs out of time.</summary>
    private sealed class SlowCompiler : ISurveyCompiler
    {
        public bool IsAvailable => true;

        public string? Version => "slow 1.0";

        public Task<SurveyCompileResult> CompileAsync(
            SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct) =>
            throw new TimeoutException("invented");
    }

    /// <summary>A compiler whose every compile is stopped for writing more than a run may hold.</summary>
    private sealed class TooLargeCompiler : ISurveyCompiler
    {
        public bool IsAvailable => true;

        public string? Version => "large 1.0";

        public Task<SurveyCompileResult> CompileAsync(
            SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct) =>
            throw new SurveyCompileRunTooLargeException("invented");
    }

    /// <summary>A compiler whose compile leaves a link to a file outside the run where the log goes, and answers a log of its own.</summary>
    private sealed class LinkingCompiler(string outside) : ISurveyCompiler
    {
        public const string Log = "therion 6.3.4 (2025-04-08)\nan invented log\n";

        public bool IsAvailable => true;

        public string? Version => "linking 1.0";

        public Task<SurveyCompileResult> CompileAsync(
            SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            File.CreateSymbolicLink(Path.Combine(request.ProjectDirectory, SandboxedTherionRunner.LogFileName), outside);
            return Task.FromResult(new SurveyCompileResult(true, 0, Log, [], "invented tail"));
        }
    }
}
