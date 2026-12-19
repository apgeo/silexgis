// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The application's side of the compiler service: a project handed over and its outputs unpacked
/// back into it, against the service itself in this process — and, against answers made up here,
/// that a service which is down, slow or answering something hostile is never taken at its word.
/// The surveys are invented.
/// </summary>
public sealed class ServiceSurveyCompilerTests : IDisposable
{
    private const string Config = "proba.thconfig";

    /// <summary>An invented commit time, 2023-11-14.</summary>
    private const long Epoch = 1_700_000_000;

    private readonly string project = Path.Combine(TestScratch.Root, $"silexgis-test-servicecompiler-{Guid.NewGuid():N}", "project");

    public ServiceSurveyCompilerTests()
    {
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, Config), "source proba.th\nexport model -o \"out/proba.lox\"\nexport map -o proba-plan.pdf\n");
        File.WriteAllText(Path.Combine(project, "proba.th"), "survey proba\nendsurvey\n");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(project)!, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    [Fact]
    public async Task A_project_goes_to_the_service_and_its_log_and_outputs_come_back_into_it()
    {
        var fake = new FakeSurveyCompiler();
        await using var service = await TherionServiceHarness.StartAsync(fake);
        // The runner's scratch directory is the run's own and never travels.
        Directory.CreateDirectory(Path.Combine(project, SandboxedTherionRunner.ScratchDirectoryName));
        File.WriteAllText(Path.Combine(project, SandboxedTherionRunner.ScratchDirectoryName, "left.tmp"), "invented");
        var compiler = Compiler(service);

        var result = await compiler.CompileAsync(Request(), new Progress<SurveyCompileProgress>(), CancellationToken.None);

        result.Succeeded.ShouldBeTrue();
        result.ExitCode.ShouldBe(0);
        result.OutputFiles.ShouldBe(["out/proba.lox", "proba-plan.pdf"]);
        result.OutputTail.ShouldBe("invented tail");
        result.LogText.ShouldContain("writing out/proba.lox ... done");
        File.ReadAllText(Path.Combine(project, "out", "proba.lox")).ShouldBe("invented out/proba.lox");
        File.ReadAllText(Path.Combine(project, "therion.log")).ShouldBe(result.LogText);
        fake.LastProject.Keys.ShouldBe([Config, "proba.th"], ignoreOrder: true);
        compiler.Version.ShouldBe(FakeSurveyCompiler.FakeVersion);
        service.Leftovers().ShouldBeEmpty();
    }

    [Fact]
    public async Task The_compiles_time_and_the_lines_of_a_therion_ini_left_out_travel_both_ways_and_the_services_environment_is_remembered()
    {
        var fake = new FakeSurveyCompiler { Environment = "0123456789ab", IniLinesDropped = 2 };
        await using var service = await TherionServiceHarness.StartAsync(fake);
        var compiler = Compiler(service);

        var result = await compiler.CompileAsync(Request(), new Progress<SurveyCompileProgress>(), CancellationToken.None);

        fake.LastRequest.ShouldNotBeNull().SourceDateEpoch.ShouldBe(Epoch);
        result.IniLinesDropped.ShouldBe(2);
        (await compiler.AskVersionAsync()).ShouldNotBeNull().Environment.ShouldBe("0123456789ab");
        compiler.Environment.ShouldBe("0123456789ab");
    }

    [Fact]
    public async Task How_many_compiles_the_service_honours_and_what_confines_them_are_what_it_last_said()
    {
        var summary = StepResourceSummary.Empty(StepResourceSummary.SourceRunner) with { Confinement = ConfinementFacts.BySetpriv.ToSummary() };
        var fake = new FakeSurveyCompiler { Confinement = ConfinementFacts.BySetpriv, Resources = summary };
        await using (var service = await TherionServiceHarness.StartAsync(
            fake, new Dictionary<string, string?> { ["TherionService:MaxConcurrentCompiles"] = "4" }))
        {
            var compiler = Compiler(service);
            await compiler.AskVersionAsync();
            compiler.Slots.ShouldBe(1);
            compiler.IsolatesCompiles.ShouldBeFalse();
            var confinement = compiler.Confinement.ShouldNotBeNull();
            confinement.Mechanism.ShouldBe(ConfinementFacts.Landlock);
            confinement.LandlockAbi.ShouldBeNull();
            confinement.Scopes.ShouldBeEmpty();

            var result = await compiler.CompileAsync(Request(), new Progress<SurveyCompileProgress>(), CancellationToken.None);
            result.Resources.ShouldNotBeNull().Confinement.ShouldNotBeNull().Mechanism.ShouldBe(StepConfinement.Landlock);
        }

        await using (var service = await TherionServiceHarness.StartAsync(
            new FakeSurveyCompiler { IsolatesCompiles = true, Confinement = ConfinementFacts.ByBubblewrap },
            new Dictionary<string, string?> { ["TherionService:MaxConcurrentCompiles"] = "3" }))
        {
            var compiler = Compiler(service);
            await compiler.AskVersionAsync();
            compiler.Slots.ShouldBe(3);
            compiler.IsolatesCompiles.ShouldBeTrue();
        }

        // A service that says nothing about either — an older one, or one that cannot be reached — is held to one, not kept apart.
        var older = Compiler(new Answering(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"available\":true,\"version\":\"invented 1.0\",\"slots\":40}", System.Text.Encoding.UTF8, "application/json"),
        }));
        await older.AskVersionAsync();
        older.Slots.ShouldBe(LocalSurveyCompiler.IsolatedSlots);
        older.IsolatesCompiles.ShouldBeFalse();
        older.Confinement.ShouldBeNull();

        var silent = Compiler(new Answering(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"available\":true,\"version\":\"invented 1.0\"}", System.Text.Encoding.UTF8, "application/json"),
        }));
        await silent.AskVersionAsync();
        silent.Slots.ShouldBe(1);

        var down = Compiler(new Answering(_ => throw new HttpRequestException("invented: connection refused")));
        await down.AskVersionAsync();
        down.Slots.ShouldBe(1);
        down.IsolatesCompiles.ShouldBeFalse();
    }

    [Fact]
    public async Task A_compile_without_its_time_is_refused_by_the_service_and_is_the_installations_fault_not_the_surveys()
    {
        var fake = new FakeSurveyCompiler();
        await using var service = await TherionServiceHarness.StartAsync(fake);

        await Should.ThrowAsync<SurveyCompilerUnavailableException>(
            () => Compiler(service).CompileAsync(Request() with { SourceDateEpoch = null }, new Progress<SurveyCompileProgress>(), CancellationToken.None));

        fake.Calls.ShouldBe(0);
        service.Leftovers().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_service_that_refuses_the_applications_secret_is_a_fact_about_the_installation()
    {
        var fake = new FakeSurveyCompiler();
        await using var service = await TherionServiceHarness.StartAsync(
            fake, new Dictionary<string, string?> { ["SurveyCompiler:ServiceSecret"] = "invented-another-secret-0000000000" });
        var compiler = Compiler(service);

        (await compiler.AskVersionAsync()).ShouldBeNull();
        await Should.ThrowAsync<SurveyCompilerUnavailableException>(() => CompileAsync(compiler));
        fake.Calls.ShouldBe(0);

        var bare = new ServiceSurveyCompiler(
            service,
            Options.Create(new SurveyCompilerOptions { Mode = SurveyCompilerOptions.ModeService, Url = "http://therion:3100" }),
            NullLogger<ServiceSurveyCompiler>.Instance);
        await Should.ThrowAsync<SurveyCompilerUnavailableException>(() => CompileAsync(bare));
        fake.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task A_compile_the_service_stopped_for_its_time_comes_back_with_what_its_launcher_measured()
    {
        var measured = StepResourceSummary.Empty(StepResourceSummary.SourceWait4) with
        {
            WallMs = 30_200,
            UserMs = 29_000,
            SysMs = 400,
            MaxRssKiB = 640_000,
            KilledBy = StepResourceSummary.KilledByTimeout,
            LeftoversRemaining = 0,
        };
        await using var service = await TherionServiceHarness.StartAsync(new OutOfTimeCompiler(measured));

        var stopped = await Should.ThrowAsync<SurveyCompileTimeoutException>(() => CompileAsync(Compiler(service)));

        stopped.Resources.ShouldBe(measured);

        await using var unmeasured = await TherionServiceHarness.StartAsync(new OutOfTimeCompiler(null));
        (await Should.ThrowAsync<SurveyCompileTimeoutException>(() => CompileAsync(Compiler(unmeasured)))).Resources.ShouldBeNull();
    }

    /// <summary>A compiler whose every compile runs out of time, with what was measured of it, or nothing.</summary>
    private sealed class OutOfTimeCompiler(StepResourceSummary? measured) : ISurveyCompiler
    {
        public bool IsAvailable => true;

        public bool Confined => true;

        public string? Version => FakeSurveyCompiler.FakeVersion;

        public Task<SurveyCompileResult> CompileAsync(SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct) =>
            throw new SurveyCompileTimeoutException("invented: out of time", measured);
    }

    [Fact]
    public async Task A_service_that_cannot_be_reached_or_cannot_compile_is_a_fact_about_the_installation()
    {
        var down = Compiler(new Answering(_ => throw new HttpRequestException("invented: connection refused")));
        down.IsAvailable.ShouldBeTrue();
        await Should.ThrowAsync<SurveyCompilerUnavailableException>(() => CompileAsync(down));

        var refusing = Compiler(new Answering(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        await Should.ThrowAsync<SurveyCompilerUnavailableException>(() => CompileAsync(refusing));

        var slow = Compiler(new Answering(_ => new HttpResponseMessage(HttpStatusCode.GatewayTimeout)));
        await Should.ThrowAsync<TimeoutException>(() => CompileAsync(slow));

        var broken = Compiler(new Answering(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        await Should.ThrowAsync<InvalidOperationException>(() => CompileAsync(broken));
    }

    [Fact]
    public async Task A_compile_the_service_could_not_confirm_ended_comes_back_unsettled_not_as_a_crash()
    {
        var unsettled = Compiler(new Answering(request => request.RequestUri!.AbsolutePath.StartsWith("/version", StringComparison.Ordinal)
            ? Status("{\"available\":true,\"version\":\"invented 1.0\"}")
            : new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { code = SurveyCompilerServiceProtocol.UnsettledCode }), System.Text.Encoding.UTF8, "application/problem+json"),
            }));
        await Should.ThrowAsync<SurveyCompileUnsettledException>(() => CompileAsync(unsettled));

        await using var service = await TherionServiceHarness.StartAsync(new UnsettledCompiler());
        await Should.ThrowAsync<SurveyCompileUnsettledException>(() => CompileAsync(Compiler(service)));

        var broken = Compiler(new Answering(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        await Should.ThrowAsync<InvalidOperationException>(() => CompileAsync(broken));
    }

    /// <summary>A compiler whose every compile ends without its runner able to confirm that nothing of it still runs.</summary>
    private sealed class UnsettledCompiler : ISurveyCompiler
    {
        public bool IsAvailable => true;

        public bool Confined => true;

        public string? Version => FakeSurveyCompiler.FakeVersion;

        public Task<SurveyCompileResult> CompileAsync(SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct) =>
            throw new SurveyCompileUnsettledException("invented: a process of the compile could not be confirmed ended");
    }

    [Fact]
    public async Task What_the_service_last_answered_about_itself_is_kept_with_when_and_confinement_is_its_word()
    {
        var confined = Compiler(new Answering(_ => Status("{\"available\":true,\"version\":\"invented 1.0\",\"confinement\":\"landlock\"}")));
        confined.StateAt.ShouldBeNull();
        await confined.AskVersionAsync();
        confined.State.ShouldBe(SurveyCompilerServiceState.Answered);
        confined.StateAt.ShouldNotBeNull();
        confined.Confined.ShouldBeTrue();

        var bare = Compiler(new Answering(_ => Status("{\"available\":true,\"version\":\"invented 1.0\",\"confinement\":\"none\"}")));
        await bare.AskVersionAsync();
        bare.State.ShouldBe(SurveyCompilerServiceState.Answered);
        bare.Confined.ShouldBeFalse();

        var silent = Compiler(new Answering(_ => Status("{\"available\":true,\"version\":\"invented 1.0\"}")));
        await silent.AskVersionAsync();
        silent.Confined.ShouldBeFalse();

        var cannot = Compiler(new Answering(_ => Status("{\"available\":false}")));
        await cannot.AskVersionAsync();
        cannot.State.ShouldBe(SurveyCompilerServiceState.CannotCompile);

        var down = Compiler(new Answering(_ => throw new HttpRequestException("invented: connection refused")));
        await down.AskVersionAsync();
        down.State.ShouldBe(SurveyCompilerServiceState.Unreachable);

        var refusing = Compiler(new Answering(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        await refusing.AskVersionAsync();
        refusing.State.ShouldBe(SurveyCompilerServiceState.SecretRefused);
    }

    private static HttpResponseMessage Status(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    [Fact]
    public async Task A_compile_the_service_stopped_for_writing_too_much_is_said_to_be_too_large()
    {
        var stopped = Compiler(new Answering(_ => new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge)
        {
            Content = new StringContent(
                $"{{\"code\":\"{SurveyCompilerServiceProtocol.RunTooLargeCode}\"}}", System.Text.Encoding.UTF8, "application/problem+json"),
        }));
        await Should.ThrowAsync<SurveyCompileRunTooLargeException>(() => CompileAsync(stopped));

        // The project itself too large to be taken is not the compile's doing.
        var refused = Compiler(new Answering(_ => new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge)
        {
            Content = new StringContent("{\"code\":\"therion_service.project_too_large\"}", System.Text.Encoding.UTF8, "application/problem+json"),
        }));
        await Should.ThrowAsync<InvalidOperationException>(() => CompileAsync(refused));
    }

    [Theory]
    [InlineData("escape")]
    [InlineData("link")]
    [InlineData("overwrite")]
    [InlineData("no-manifest")]
    public async Task An_answer_that_is_not_ordinary_new_files_inside_the_project_is_refused(string kind)
    {
        var outside = $"silexgis-escaped-{Guid.NewGuid():N}.lox";
        var entries = new List<(string, string)> { (SurveyCompilerServiceProtocol.ManifestName, Manifest("proba.lox")) };
        entries.AddRange(kind switch
        {
            "escape" => [($"../{outside}", "invented")],
            "link" => [("proba.lox", "->/etc/passwd")],
            "overwrite" => [("proba.th", "survey replaced\nendsurvey\n")],
            _ => [],
        });
        if (kind == "no-manifest")
        {
            entries = [("proba.lox", "invented")];
        }

        var compiler = Compiler(new Answering(_ => Tar(TherionServiceHarness.Tar([.. entries]))));

        await Should.ThrowAsync<InvalidOperationException>(() => CompileAsync(compiler));

        File.Exists(Path.Combine(Path.GetDirectoryName(project)!, outside)).ShouldBeFalse();
        File.ReadAllText(Path.Combine(project, "proba.th")).ShouldBe("survey proba\nendsurvey\n");
    }

    [Fact]
    public async Task An_answer_larger_than_the_installation_allows_is_refused()
    {
        var big = new string('x', 2 * 1024 * 1024);
        var compiler = Compiler(
            new Answering(_ => Tar(TherionServiceHarness.Tar((SurveyCompilerServiceProtocol.ManifestName, Manifest("proba.lox")), ("proba.lox", big)))),
            maxOutputBytes: 1024 * 1024);

        var refused = await Should.ThrowAsync<InvalidOperationException>(() => CompileAsync(compiler));

        refused.InnerException.ShouldBeOfType<SurveyProjectTarException>().TooLarge.ShouldBeTrue();
    }

    [Fact]
    public async Task Only_outputs_that_arrived_are_reported()
    {
        // The manifest names two outputs; one of them never came.
        var compiler = Compiler(new Answering(_ => Tar(TherionServiceHarness.Tar(
            (SurveyCompilerServiceProtocol.ManifestName, Manifest("out/proba.lox", "proba-plan.pdf")),
            ("out/proba.lox", "invented")))));

        var result = await CompileAsync(compiler);

        result.OutputFiles.ShouldBe(["out/proba.lox"]);
        result.LogText.ShouldBeEmpty();
    }

    [TherionFact]
    public async Task The_real_compiler_in_the_service_compiles_an_invented_survey_to_a_model()
    {
        File.WriteAllText(Path.Combine(project, Config), "source proba.th\nexport model -fmt loch -o proba.lox\n");
        File.WriteAllText(
            Path.Combine(project, "proba.th"),
            """
            survey proba -title "Proba"
              centreline
                units length meters
                units compass clino degrees
                data normal from to length compass clino
                1 2 5.0 10 -5
                2 3 4.0 90 0
                3 4 6.0 180 10
              endcentreline
            endsurvey

            """);
        var local = new LocalSurveyCompiler(
            Options.Create(new SurveyCompilerOptions { Mode = SurveyCompilerOptions.ModeLocal, TimeoutSeconds = 120 }),
            NullLogger<LocalSurveyCompiler>.Instance);
        await using var service = await TherionServiceHarness.StartAsync(local);
        var compiler = Compiler(service);

        var result = await compiler.CompileAsync(Request(), new Progress<SurveyCompileProgress>(), CancellationToken.None);

        result.Succeeded.ShouldBeTrue(result.OutputTail);
        result.OutputFiles.ShouldBe(["proba.lox"]);
        new FileInfo(Path.Combine(project, "proba.lox")).Length.ShouldBeGreaterThan(0);
        // The service's run directory means nothing here and is not in the log it sent back.
        result.LogText.ShouldContain("proba.lox");
        result.LogText.ShouldNotContain(service.WorkDir);
        compiler.Version.ShouldStartWith("therion ");
        service.Leftovers().ShouldBeEmpty();
    }

    [Fact]
    public async Task The_projects_folders_reach_the_service_empty_ones_included()
    {
        // The upload's scaffold makes the folder its outputs go to before anything is written in it.
        Directory.CreateDirectory(Path.Combine(project, "rez"));
        Directory.CreateDirectory(Path.Combine(project, "th", "sketches"));
        Directory.CreateDirectory(Path.Combine(project, SandboxedTherionRunner.ScratchDirectoryName, "inner"));
        var seeing = new FolderSeeingCompiler();
        await using var service = await TherionServiceHarness.StartAsync(seeing);

        (await CompileAsync(Compiler(service))).Succeeded.ShouldBeTrue();

        seeing.Folders.ShouldBe(["rez", "th", "th/sketches"], ignoreOrder: true);
        service.Leftovers().ShouldBeEmpty();
    }

    [Fact]
    public async Task The_project_tar_carries_empty_folders_and_refuses_a_folder_outside_the_project_or_over_a_file()
    {
        Directory.CreateDirectory(Path.Combine(project, "rez", "deeper"));
        var directories = SurveyProjectTar.DirectoriesUnder(project);
        directories.ShouldBe(["rez", "rez/deeper"]);

        using var tar = new MemoryStream();
        await SurveyProjectTar.WriteAsync(tar, project, SurveyProjectTar.FilesUnder(project), CancellationToken.None, directories: directories);
        tar.Position = 0;
        var destination = Path.Combine(Path.GetDirectoryName(project)!, "unpacked");
        var reading = await SurveyProjectTar.ExtractAsync(tar, destination, 1024 * 1024, 100, CancellationToken.None);
        reading.Files.ShouldBe([Config, "proba.th"], ignoreOrder: true);
        Directory.Exists(Path.Combine(destination, "rez", "deeper")).ShouldBeTrue();

        foreach (var (name, over) in new[] { ("../outside-the-project/", false), ("/rooted/", false), ("proba.th/", true) })
        {
            using var hostile = new MemoryStream();
            await using (var writer = new System.Formats.Tar.TarWriter(hostile, System.Formats.Tar.TarEntryFormat.Pax, leaveOpen: true))
            {
                if (over)
                {
                    using var body = new MemoryStream("survey proba\nendsurvey\n"u8.ToArray());
                    await writer.WriteEntryAsync(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "proba.th") { DataStream = body });
                }

                await writer.WriteEntryAsync(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.Directory, name));
            }

            hostile.Position = 0;
            var target = Path.Combine(Path.GetDirectoryName(project)!, $"hostile-{Guid.NewGuid():N}");
            await Should.ThrowAsync<SurveyProjectTarException>(
                SurveyProjectTar.ExtractAsync(hostile, target, 1024 * 1024, 100, CancellationToken.None));
            Directory.Exists(Path.Combine(Path.GetDirectoryName(project)!, "outside-the-project")).ShouldBeFalse(name);
        }
    }

    [TherionFact]
    public async Task The_real_compiler_in_the_service_writes_a_model_into_an_empty_output_folder_the_project_was_built_with()
    {
        // The upload scaffold's shape: the model goes into rez/, which exists and is empty.
        File.WriteAllText(Path.Combine(project, Config), "source proba.th\nexport model -fmt loch -o rez/proba.lox\n");
        File.WriteAllText(
            Path.Combine(project, "proba.th"),
            """
            survey proba -title "Proba"
              centreline
                units length meters
                units compass clino degrees
                data normal from to length compass clino
                1 2 5.0 10 -5
                2 3 4.0 90 0
              endcentreline
            endsurvey

            """);
        Directory.CreateDirectory(Path.Combine(project, "rez"));
        var local = new LocalSurveyCompiler(
            Options.Create(new SurveyCompilerOptions { Mode = SurveyCompilerOptions.ModeLocal, TimeoutSeconds = 120 }),
            NullLogger<LocalSurveyCompiler>.Instance);
        await using var service = await TherionServiceHarness.StartAsync(local);

        var result = await Compiler(service).CompileAsync(Request(), new Progress<SurveyCompileProgress>(), CancellationToken.None);

        result.Succeeded.ShouldBeTrue(result.LogText + "\n" + result.OutputTail);
        result.LogText.ShouldNotContain("cannot copy");
        result.OutputFiles.ShouldBe(["rez/proba.lox"]);
        new FileInfo(Path.Combine(project, "rez", "proba.lox")).Length.ShouldBeGreaterThan(0);
        service.Leftovers().ShouldBeEmpty();
    }

    private SurveyCompileRequest Request() => new(project, Config, TimeSpan.FromSeconds(60), Epoch);

    private Task<SurveyCompileResult> CompileAsync(ServiceSurveyCompiler compiler) =>
        compiler.CompileAsync(Request(), new Progress<SurveyCompileProgress>(), CancellationToken.None);

    private static ServiceSurveyCompiler Compiler(IHttpClientFactory clients, long maxOutputBytes = 512L * 1024 * 1024) =>
        new(
            clients,
            Options.Create(new SurveyCompilerOptions
            {
                Mode = SurveyCompilerOptions.ModeService,
                Url = "http://therion:3100",
                ServiceSecret = TherionServiceHarness.Secret,
                MaxOutputBytes = maxOutputBytes,
            }),
            NullLogger<ServiceSurveyCompiler>.Instance);

    /// <summary>A compiler that writes nothing and notes which folders the project it was given holds.</summary>
    private sealed class FolderSeeingCompiler : ISurveyCompiler
    {
        public IReadOnlyList<string> Folders { get; private set; } = [];

        public bool IsAvailable => true;

        public string? Version => "invented 1.0";

        public Task<SurveyCompileResult> CompileAsync(
            SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            Folders = [.. Directory.EnumerateDirectories(request.ProjectDirectory, "*", SearchOption.AllDirectories)
                .Select(d => Path.GetRelativePath(request.ProjectDirectory, d).Replace('\\', '/'))];
            return Task.FromResult(new SurveyCompileResult(true, 0, "invented log\n", [], "invented tail"));
        }
    }

    private static string Manifest(params string[] outputs) =>
        JsonSerializer.Serialize(new SurveyCompilerServiceResult(true, 0, outputs, "invented tail", "invented 1.0"), JsonSerializerOptions.Web);

    private static HttpResponseMessage Tar(byte[] tar)
    {
        var content = new ByteArrayContent(tar);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(SurveyProjectTar.MediaType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    /// <summary>A service made up here: every request is answered by the function given.</summary>
    private sealed class Answering(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Read what was sent, as a service would, so the request's tar is written out in full.
            if (request.Content is { } content)
            {
                await content.CopyToAsync(Stream.Null, cancellationToken);
            }

            return answer(request);
        }
    }
}
