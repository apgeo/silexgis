// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The application's side of path mode, against a compiler service made up here that writes its
/// answers into a shared directory the way the real one does: when projects are made in the shared
/// directory, that a compile of one goes to the path route, and that what comes back is read from
/// the answer folder alone — never from the project a compile could have left anything in. The
/// surveys and every file are invented.
/// </summary>
public sealed class ServiceSurveyCompilerPathModeTests : IDisposable
{
    private const string Config = "proba.thconfig";

    private const string VolumeId = "0123456789abcdef0123456789abcdef";

    private readonly string shared = Path.Combine(TestScratch.Root, $"silexgis-test-pathmode-shared-{Guid.NewGuid():N}");

    private readonly string outside = Path.Combine(TestScratch.Root, $"silexgis-test-pathmode-outside-{Guid.NewGuid():N}");

    public ServiceSurveyCompilerPathModeTests()
    {
        Directory.CreateDirectory(Path.Combine(shared, "path"));
        File.WriteAllText(Path.Combine(shared, ".volume-id"), VolumeId);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "invented secret outside the shared directory");
    }

    public void Dispose()
    {
        foreach (var directory in new[] { shared, outside })
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    [Theory]
    [InlineData("all", true)]
    [InlineData("no-shared-directory", false)]
    [InlineData("not-offered", false)]
    [InlineData("other-volume", false)]
    [InlineData("no-volume-file", false)]
    [InlineData("linked-volume-file", false)]
    public async Task Path_mode_is_in_use_only_with_a_shared_directory_an_offer_and_the_same_volume(string kind, bool inUse)
    {
        var volume = kind == "other-volume" ? "fedcba9876543210fedcba9876543210" : VolumeId;
        if (kind == "no-volume-file")
        {
            File.Delete(Path.Combine(shared, ".volume-id"));
        }
        else if (kind == "linked-volume-file")
        {
            var real = Path.Combine(outside, "volume");
            File.WriteAllText(real, VolumeId);
            File.Delete(Path.Combine(shared, ".volume-id"));
            File.CreateSymbolicLink(Path.Combine(shared, ".volume-id"), real);
        }

        var service = new MadeUpService(this) { Offers = kind != "not-offered", Volume = volume };
        var compiler = Compiler(service, sharedDirectory: kind != "no-shared-directory");

        await compiler.AskVersionAsync();

        compiler.PathModeInUse.ShouldBe(inUse);
        var attempt = Guid.NewGuid();
        compiler.ProjectPlaceFor(attempt).ShouldBe(inUse ? Path.Combine(shared, "path", attempt.ToString("N"), "project") : null);
    }

    /// <summary>The secret the application is given in these tests; invented.</summary>
    private const string Secret = "invented-path-mode-secret-fedcba9876543210";

    [Fact]
    public async Task Every_request_to_the_service_carries_the_secret_once()
    {
        var service = new MadeUpService(this) { Answer = (_, _) => (HttpStatusCode.OK, Result([])) };
        var compiler = Compiler(service);
        await compiler.AskVersionAsync();
        var attempt = Guid.NewGuid();
        var place = MakePlace(compiler, attempt);

        await compiler.CompileAsync(Request(place), new Progress<SurveyCompileProgress>(), CancellationToken.None);
        (await compiler.ReleaseProjectPlaceAsync(attempt, CancellationToken.None)).ShouldBeTrue();
        var elsewhere = Path.Combine(outside, "project");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, Config), "source proba.th\n");
        await Should.ThrowAsync<InvalidOperationException>(() => compiler.CompileAsync(Request(elsewhere), new Progress<SurveyCompileProgress>(), CancellationToken.None));

        service.Routes.Select(r => r.Split('?')[0]).Distinct().ShouldBe(["/version", "/compile-path", "/compile-path/end", "/compile"], ignoreOrder: true);
        service.Secrets.ShouldAllBe(s => s == Secret);
    }

    [Fact]
    public async Task A_shared_place_goes_to_the_path_route_and_any_other_directory_to_the_tar_route()
    {
        var service = new MadeUpService(this) { Answer = (_, _) => (HttpStatusCode.OK, Result([])) };
        var compiler = Compiler(service);
        await compiler.AskVersionAsync();

        var place = MakePlace(compiler, Guid.NewGuid());
        await compiler.CompileAsync(Request(place), new Progress<SurveyCompileProgress>(), CancellationToken.None);
        service.Routes.Last().ShouldStartWith("/compile-path?run=" + Path.GetFileName(Path.GetDirectoryName(place)));
        service.Routes.Last().ShouldContain("sourceDateEpoch=1700000000");

        // A directory beside the places, named like one but not under path/, is sent as a tar.
        var elsewhere = Path.Combine(shared, Guid.NewGuid().ToString("N"), "project");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, Config), "invented\n");
        await Should.ThrowAsync<InvalidOperationException>(() =>
            compiler.CompileAsync(Request(elsewhere), new Progress<SurveyCompileProgress>(), CancellationToken.None));
        service.Routes.Last().ShouldStartWith("/compile?");
    }

    [Fact]
    public async Task The_log_and_the_outputs_are_read_from_the_answer_and_nothing_under_the_project_is_opened()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Links and FIFOs are exercised on Linux.");
        }

        var service = new MadeUpService(this)
        {
            Answer = (run, directory) =>
            {
                // What a hostile compile could have left in its project: links at the log's and at
                // an output's name to a file outside, and a FIFO that would hang a reader.
                var project = Path.Combine(directory, "project");
                File.CreateSymbolicLink(Path.Combine(project, "therion.log"), Path.Combine(outside, "secret.txt"));
                Directory.CreateDirectory(Path.Combine(project, "out"));
                File.CreateSymbolicLink(Path.Combine(project, "out", "proba.lox"), Path.Combine(outside, "secret.txt"));
                MakeFifo(Path.Combine(project, "proba-plan.pdf"));

                // What the service moved out of the compile's reach.
                var files = Path.Combine(directory, "answer", "files");
                Directory.CreateDirectory(Path.Combine(files, "out"));
                File.WriteAllText(Path.Combine(directory, "answer", "therion.log"), "invented log from the answer\n");
                File.WriteAllText(Path.Combine(files, "out", "proba.lox"), "invented model");
                File.CreateSymbolicLink(Path.Combine(files, "proba-plan.pdf"), Path.Combine(outside, "secret.txt"));
                MakeFifo(Path.Combine(files, "pipe.pdf"));
                return (HttpStatusCode.OK, Result(["out/proba.lox", "proba-plan.pdf", "pipe.pdf", "absent.pdf", "../climb.pdf"]));
            },
        };
        var compiler = Compiler(service);
        await compiler.AskVersionAsync();
        var place = MakePlace(compiler, Guid.NewGuid());

        var result = await compiler.CompileAsync(Request(place), new Progress<SurveyCompileProgress>(), CancellationToken.None);

        result.LogText.ShouldBe("invented log from the answer\n");
        result.OutputFiles.ShouldBe(["out/proba.lox"]);
        result.OutputRoot.ShouldBe(Path.Combine(Path.GetDirectoryName(place)!, "answer", "files"));
        result.LogText.ShouldNotContain("secret");
    }

    [Fact]
    public async Task A_link_or_a_fifo_at_the_logs_name_in_the_answer_is_not_read()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Links and FIFOs are exercised on Linux.");
        }

        foreach (var kind in new[] { "link", "fifo" })
        {
            var service = new MadeUpService(this)
            {
                Answer = (_, directory) =>
                {
                    Directory.CreateDirectory(Path.Combine(directory, "answer", "files"));
                    var log = Path.Combine(directory, "answer", "therion.log");
                    if (kind == "link")
                    {
                        File.CreateSymbolicLink(log, Path.Combine(outside, "secret.txt"));
                    }
                    else
                    {
                        MakeFifo(log);
                    }

                    return (HttpStatusCode.OK, Result([]));
                },
            };
            var compiler = Compiler(service);
            await compiler.AskVersionAsync();

            var result = await compiler.CompileAsync(Request(MakePlace(compiler, Guid.NewGuid())), new Progress<SurveyCompileProgress>(), CancellationToken.None);

            result.LogText.ShouldBe("", kind);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, SurveyCompilerServiceProtocol.PathModeOffCode)]
    [InlineData(HttpStatusCode.Conflict, SurveyCompilerServiceProtocol.RunBusyCode)]
    [InlineData(HttpStatusCode.NotFound, SurveyCompilerServiceProtocol.RunMissingCode)]
    public async Task A_refused_path_compile_is_unavailable_and_puts_path_mode_off_until_asked_again(HttpStatusCode status, string code)
    {
        var service = new MadeUpService(this) { Answer = (_, _) => (status, Problem(code)) };
        var compiler = Compiler(service);
        await compiler.AskVersionAsync();

        await Should.ThrowAsync<SurveyCompilerUnavailableException>(() =>
            compiler.CompileAsync(Request(MakePlace(compiler, Guid.NewGuid())), new Progress<SurveyCompileProgress>(), CancellationToken.None));

        compiler.PathModeInUse.ShouldBeFalse();
        compiler.ProjectPlaceFor(Guid.NewGuid()).ShouldBeNull();
        await compiler.AskVersionAsync();
        compiler.PathModeInUse.ShouldBeTrue();
    }

    [Fact]
    public async Task A_refused_time_is_unavailable_a_run_too_large_is_its_own_failure_and_a_timeout_is_one()
    {
        var answers = new Queue<(HttpStatusCode, string)>(
        [
            (HttpStatusCode.BadRequest, Problem(SurveyCompilerServiceProtocol.EpochInvalidCode)),
            (HttpStatusCode.RequestEntityTooLarge, Problem(SurveyCompilerServiceProtocol.RunTooLargeCode)),
            (HttpStatusCode.GatewayTimeout, Problem("therion_service.timeout")),
        ]);
        var service = new MadeUpService(this) { Answer = (_, _) => answers.Dequeue() };
        var compiler = Compiler(service);
        await compiler.AskVersionAsync();

        await Should.ThrowAsync<SurveyCompilerUnavailableException>(() =>
            compiler.CompileAsync(Request(MakePlace(compiler, Guid.NewGuid())), new Progress<SurveyCompileProgress>(), CancellationToken.None));
        await Should.ThrowAsync<SurveyCompileRunTooLargeException>(() =>
            compiler.CompileAsync(Request(MakePlace(compiler, Guid.NewGuid())), new Progress<SurveyCompileProgress>(), CancellationToken.None));
        await Should.ThrowAsync<TimeoutException>(() =>
            compiler.CompileAsync(Request(MakePlace(compiler, Guid.NewGuid())), new Progress<SurveyCompileProgress>(), CancellationToken.None));
    }

    [Fact]
    public async Task The_services_progress_file_is_passed_on_with_its_stage()
    {
        var reported = new List<SurveyCompileProgress>();
        var service = new MadeUpService(this)
        {
            Answer = (run, directory) =>
            {
                var file = new StepProgressFile(StepContract.ProgressSchema, Guid.ParseExact(run, "N"), 0.4, StepProgressCodes.CompileCalculating, DateTimeOffset.UtcNow);
                File.WriteAllText(Path.Combine(directory, StepContract.ProgressFile), StepContract.ToJson(file));
                Thread.Sleep(TimeSpan.FromSeconds(3));
                Directory.CreateDirectory(Path.Combine(directory, "answer", "files"));
                return (HttpStatusCode.OK, Result([]));
            },
        };
        var compiler = Compiler(service);
        await compiler.AskVersionAsync();

        await compiler.CompileAsync(Request(MakePlace(compiler, Guid.NewGuid())), new Recording(reported), CancellationToken.None);

        reported.ShouldContain(p => p.Code == StepProgressCodes.CompileCalculating && p.Percent == 40);
    }

    [Fact]
    public async Task Releasing_a_place_is_true_only_when_the_service_confirms_it()
    {
        var attempt = Guid.NewGuid();
        var confirming = Compiler(new MadeUpService(this) { End = _ => HttpStatusCode.OK });
        await confirming.AskVersionAsync();
        (await confirming.ReleaseProjectPlaceAsync(attempt, CancellationToken.None)).ShouldBeTrue();

        var refusing = Compiler(new MadeUpService(this) { End = _ => HttpStatusCode.InternalServerError });
        await refusing.AskVersionAsync();
        (await refusing.ReleaseProjectPlaceAsync(attempt, CancellationToken.None)).ShouldBeFalse();

        var unreachable = new MadeUpService(this);
        var unreached = Compiler(unreachable);
        await unreached.AskVersionAsync();
        unreachable.End = _ => throw new HttpRequestException("invented: no route");
        (await unreached.ReleaseProjectPlaceAsync(attempt, CancellationToken.None)).ShouldBeFalse();

        var slow = new MadeUpService(this) { End = _ => { Thread.Sleep(TimeSpan.FromSeconds(3)); return HttpStatusCode.OK; } };
        var slowCompiler = Compiler(slow);
        await slowCompiler.AskVersionAsync();
        using (var soon = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
        {
            (await slowCompiler.ReleaseProjectPlaceAsync(attempt, soon.Token)).ShouldBeFalse();
        }

        var noSharedDirectory = new MadeUpService(this) { End = _ => HttpStatusCode.OK };
        var unshared = Compiler(noSharedDirectory, sharedDirectory: false);
        await unshared.AskVersionAsync();
        (await unshared.ReleaseProjectPlaceAsync(attempt, CancellationToken.None)).ShouldBeFalse();
        noSharedDirectory.Routes.ShouldNotContain(r => r.StartsWith("/compile-path/end", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_place_is_given_back_after_a_failed_call_put_path_mode_out_of_mind()
    {
        var attempt = Guid.NewGuid();
        var service = new MadeUpService(this) { Answer = (_, _) => (HttpStatusCode.Conflict, Problem(SurveyCompilerServiceProtocol.RunBusyCode)) };
        var compiler = Compiler(service);
        await compiler.AskVersionAsync();
        var place = MakePlace(compiler, attempt);

        await Should.ThrowAsync<SurveyCompilerUnavailableException>(
            () => compiler.CompileAsync(Request(place), new Progress<SurveyCompileProgress>(), CancellationToken.None));
        compiler.ProjectPlaceFor(Guid.NewGuid()).ShouldBeNull();

        (await compiler.ReleaseProjectPlaceAsync(attempt, CancellationToken.None)).ShouldBeTrue();
        service.Routes.ShouldContain($"/compile-path/end?run={attempt:N}");

        var notOffering = new MadeUpService(this) { Offers = false, End = _ => HttpStatusCode.NotFound };
        var never = Compiler(notOffering);
        await never.AskVersionAsync();
        (await never.ReleaseProjectPlaceAsync(attempt, CancellationToken.None)).ShouldBeFalse();
    }

    private static SurveyCompileRequest Request(string project) => new(project, Config, TimeSpan.FromSeconds(60), 1_700_000_000);

    private static string MakePlace(ServiceSurveyCompiler compiler, Guid attempt)
    {
        var place = compiler.ProjectPlaceFor(attempt).ShouldNotBeNull();
        Directory.CreateDirectory(place);
        File.WriteAllText(Path.Combine(place, Config), "source proba.th\n");
        return place;
    }

    private ServiceSurveyCompiler Compiler(MadeUpService service, bool sharedDirectory = true) =>
        new(
            service,
            Options.Create(new SurveyCompilerOptions
            {
                Mode = SurveyCompilerOptions.ModeService,
                Url = "http://therion:3100",
                ServiceSecret = Secret,
                SharedWorkDir = sharedDirectory ? shared : "",
            }),
            NullLogger<ServiceSurveyCompiler>.Instance);

    private static string Result(string[] outputs) =>
        JsonSerializer.Serialize(new SurveyCompilerServiceResult(true, 0, outputs, "invented tail", "invented 1.0"), JsonSerializerOptions.Web);

    private static string Problem(string code) => JsonSerializer.Serialize(new { code });

    private static void MakeFifo(string path)
    {
        using var mkfifo = Process.Start(new ProcessStartInfo("mkfifo", [path]) { UseShellExecute = false })
            ?? throw new InvalidOperationException("mkfifo did not start.");
        mkfifo.WaitForExit(10_000).ShouldBeTrue();
        mkfifo.ExitCode.ShouldBe(0);
    }

    private sealed class Recording(List<SurveyCompileProgress> reported) : IProgress<SurveyCompileProgress>
    {
        public void Report(SurveyCompileProgress value)
        {
            lock (reported)
            {
                reported.Add(value);
            }
        }
    }

    /// <summary>
    /// A compile service made up here: <c>/version</c> says path mode and the volume as told;
    /// <c>/compile-path</c> runs <see cref="Answer"/> with the run and its directory under the
    /// shared folder, as the real service fills it; <c>/compile-path/end</c> answers <see cref="End"/>.
    /// </summary>
    private sealed class MadeUpService(ServiceSurveyCompilerPathModeTests test) : HttpMessageHandler, IHttpClientFactory
    {
        public bool Offers { get; init; } = true;

        public string Volume { get; init; } = VolumeId;

        public Func<string, string, (HttpStatusCode, string)> Answer { get; init; } = (_, _) => (HttpStatusCode.OK, Result([]));

        public Func<string, HttpStatusCode> End { get; set; } = _ => HttpStatusCode.OK;

        public List<string> Routes { get; } = [];

        /// <summary>The secret each request carried, in the order of <see cref="Routes"/>; null for none.</summary>
        public List<string?> Secrets { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is { } content)
            {
                await content.CopyToAsync(Stream.Null, cancellationToken);
            }

            var path = request.RequestUri!.PathAndQuery;
            Routes.Add(path);
            Secrets.Add(request.Headers.TryGetValues(SurveyCompilerServiceProtocol.SecretHeader, out var said) ? string.Join(",", said) : null);
            var run = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["run"] ?? "";
            if (path.StartsWith("/version", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(
                    new SurveyCompilerServiceStatus(true, "invented 1.0", PathMode: Offers, VolumeId: Volume), JsonSerializerOptions.Web));
            }

            if (path.StartsWith("/compile-path/end", StringComparison.Ordinal))
            {
                var status = await Task.Run(() => End(run), cancellationToken).WaitAsync(cancellationToken);
                return Json(status, "{\"ended\":true}");
            }

            if (path.StartsWith("/compile-path", StringComparison.Ordinal))
            {
                var (status, body) = Answer(run, Path.Combine(test.shared, "path", run));
                return Json(status, body);
            }

            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
