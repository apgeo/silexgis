// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Runners;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.TherionService.Worker;

/// <summary>What a run of the program is given from outside; a test puts its own here.</summary>
/// <param name="Configuration">The settings, as read from <c>SILEXGIS__*</c>.</param>
/// <param name="Output">What a command answers.</param>
/// <param name="Error">Why it did not.</param>
public sealed record WorkerCommandContext(IConfiguration Configuration, TextWriter Output, TextWriter Error)
{
    /// <summary>The way to the server; the network when not given.</summary>
    public HttpMessageHandler? Handler { get; init; }

    /// <summary>Called last on what the program is made of.</summary>
    public Action<IServiceCollection>? Services { get; init; }

    public Action<ILoggingBuilder>? Logging { get; init; }

    public WorkerClientSettings Client { get; init; } = new();

    public WorkerLoopSettings Loop { get; init; } = new();
}

/// <summary>
/// The build worker's command line: <c>silexgis-worker</c> in the image, the word <c>worker</c> to the
/// compile service's own program. It starts no web server: nothing listens.
/// </summary>
/// <remarks>
/// The token is read once, into the header of the client that sends it. It is written nowhere, given
/// to no program this one starts — a variable that holds it is taken out of the environment before
/// anything is started — and no command takes it as an argument, where every account of the machine
/// could read it.
/// </remarks>
public static class WorkerCommand
{
    private const int DefaultWaitSeconds = 20;

    private const string Usage = """
        silexgis-worker: runs build steps of a SilexGIS installation on this machine.

          silexgis-worker [run]                    takes work, one step at a time, until told to stop
          silexgis-worker --once [--wait SECONDS]  takes one step, runs it and leaves; waits up to SECONDS (0 to 60, 20) for it
          silexgis-worker check                    says what this worker can do and whether it would be offered work
          silexgis-worker waiting                  says how much work waits for it; ends with 0 when some does, 10 when none does

        It is set up with variables: SILEXGIS__Worker__Server, the installation's address, and the token it was
        issued, in the file SILEXGIS__Worker__TokenFile names. The installation guide lists the others.

        Ends with 0 done, 1 not ready, 2 wrong arguments or settings, 3 the token was refused, 4 the server speaks
        another protocol, 5 the server was not reached, 6 the task was taken away, 7 the step failed, 10 nothing waits.
        """;

    /// <summary>The program: this process's environment, its output and its stop signals.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables("SILEXGIS__").Build();
        ForgetToken();
        using var stop = new CancellationTokenSource();
        void Stop(PosixSignalContext signal)
        {
            signal.Cancel = true;
            stop.Cancel();
        }

        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        return await RunAsync(args, new WorkerCommandContext(configuration, Console.Out, Console.Error), stop.Token);
    }

    /// <summary>One run of the program; answers what it ends with (<see cref="WorkerExitCodes"/>).</summary>
    public static async Task<int> RunAsync(string[] args, WorkerCommandContext context, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(context);
        if (args is ["help" or "--help" or "-h"])
        {
            await context.Output.WriteLineAsync(Usage);
            return WorkerExitCodes.Ok;
        }

        if (Parse(args) is not { } asked)
        {
            await context.Error.WriteLineAsync("silexgis-worker: these arguments are not understood.\n\n" + Usage);
            return WorkerExitCodes.Usage;
        }

        try
        {
            await using var services = Build(context);
            return asked.Command switch
            {
                Command.Check => await CheckAsync(services, context, stopping),
                Command.Waiting => await WaitingAsync(services, context, stopping),
                _ => await WorkAsync(services, context, asked, stopping),
            };
        }
        catch (SettingsRefusedException e)
        {
            await context.Error.WriteLineAsync("silexgis-worker: not started: " + e.Message);
            return WorkerExitCodes.Usage;
        }
        catch (WorkerEndException e)
        {
            await context.Error.WriteLineAsync("silexgis-worker: " + e.Message);
            return e.ExitCode;
        }
        catch (Exception e) when (e is WorkerUnreachableException or WorkerRefusedException)
        {
            await context.Error.WriteLineAsync("silexgis-worker: " + e.Message);
            return WorkerExitCodes.Unreachable;
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Asked a question and stopped before the answer: 0 would say yes.
            return WorkerExitCodes.NotReady;
        }
    }

    /// <summary>The program and its version, as it announces them.</summary>
    public static string Software
    {
        get
        {
            var version = typeof(WorkerCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var said = "silexgis-worker " + (version ?? "unknown");
            return said.Length <= 100 ? said : said[..100];
        }
    }

    private static async Task<int> WorkAsync(ServiceProvider services, WorkerCommandContext context, Asked asked, CancellationToken stopping)
    {
        var options = services.GetRequiredService<IOptions<WorkerOptions>>().Value;
        using var client = Client(services, context, options);
        var announcer = Announcer(services, options);
        var compilerOptions = services.GetRequiredService<IOptions<SurveyCompilerOptions>>().Value;
        var clock = services.GetRequiredService<TimeProvider>();
        WorkerTaskFolder folder;
        try
        {
            // The age the application's own sweep of its work directory uses, from this machine's limit.
            folder = WorkerTaskFolder.Open(
                options.WorkDir, StaleAfter(compilerOptions), clock, services.GetRequiredService<ILogger<WorkerTaskFolder>>());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new SettingsRefusedException($"The work directory {options.WorkDir} ({WorkerOptions.Variable(nameof(options.WorkDir))}) cannot be written.");
        }

        using (folder)
        {
            var settings = context.Loop with
            {
                // The files' bound is the repository's; their archive has headers beside them.
                MaxInputBytes = Math.Max(0, services.GetRequiredService<IOptions<PipelineOptions>>().Value.MaxRepositoryBytes)
                    + StepLimits.SnapshotHeadroomBytes,
                Alive = AliveFile(options.AliveFile, services.GetRequiredService<ILogger<WorkerLoop>>()),
            };
            var loop = new WorkerLoop(
                client, announcer, services.GetRequiredService<IWorkerCompiler>(), folder, settings,
                services.GetRequiredService<ILogger<WorkerLoop>>(), clock);
            return asked.Command == Command.Once
                ? await loop.RunOnceAsync(TimeSpan.FromSeconds(asked.WaitSeconds), stopping)
                : await loop.RunAsync(stopping);
        }
    }

    /// <summary>
    /// Says how much waits. Checks in first: a worker started only when there is work is judged by
    /// what it last announced, so without this one it would, after an update of the server, wait for
    /// ever to be asked for.
    /// </summary>
    private static async Task<int> WaitingAsync(ServiceProvider services, WorkerCommandContext context, CancellationToken stopping)
    {
        var options = services.GetRequiredService<IOptions<WorkerOptions>>().Value;
        using var client = Client(services, context, options);
        if (await WorthAnnouncingAsync(services, stopping))
        {
            await client.HelloAsync(Announcer(services, options).Announce(once: true), stopping, context.Loop.OneShotTries);
        }
        else
        {
            await context.Error.WriteLineAsync(
                "silexgis-worker: this machine has no compiler, so it does not check in; what waits is judged by what the worker last announced.");
        }

        var answer = await client.WaitingAsync(stopping, context.Loop.OneShotTries);
        foreach (var waiting in answer.Waiting)
        {
            await context.Output.WriteLineAsync($"{waiting.Capability} {waiting.Count.ToString(CultureInfo.InvariantCulture)}");
        }

        return answer.Waiting.Any(w => w.Count > 0) ? WorkerExitCodes.Ok : WorkerExitCodes.NothingWaits;
    }

    private static async Task<int> CheckAsync(ServiceProvider services, WorkerCommandContext context, CancellationToken stopping)
    {
        var options = services.GetRequiredService<IOptions<WorkerOptions>>().Value;
        var compilerOptions = services.GetRequiredService<IOptions<SurveyCompilerOptions>>().Value;
        var pipeline = services.GetRequiredService<IOptions<PipelineOptions>>().Value;
        var output = context.Output;
        async Task Say(string name, string value) => await output.WriteLineAsync($"{name + ":",-18}{value}");

        // Settings that are wrong are refused as they would be at a start; ones that are missing are not needed here.
        var announcer = Announcer(services, options);
        var (server, serverRefusal) = options.ServerAddress();
        if (serverRefusal is not null && !string.IsNullOrWhiteSpace(options.Server))
        {
            throw new SettingsRefusedException(serverRefusal);
        }

        var (token, tokenRefusal) = options.ReadToken();
        if (tokenRefusal is not null && options.HasToken)
        {
            throw new SettingsRefusedException(tokenRefusal);
        }

        await Say("Worker", Software);
        await Say("Server", server?.ToString() ?? "none set");
        await Say("Token", token is null ? "none" : options.TokenFromFile ? $"in {options.TokenFile}" : $"in {WorkerOptions.Variable(nameof(options.Token))}");
        await Say("Work directory", options.WorkDir + (CanWrite(options.WorkDir) ? "" : " — cannot be written"));
        await Say("Alive file", string.IsNullOrWhiteSpace(options.AliveFile) ? "none" : options.AliveFile);

        var compiler = services.GetRequiredService<ISurveyCompiler>();
        var answers = await services.GetRequiredService<IWorkerCompiler>().AnswersAsync(stopping);
        await Say("Compiler", (compilerOptions switch
        {
            { IsService: true } => $"the service at {Address(compilerOptions.Url)}",
            { IsLocal: true } => "on this machine",
            _ => $"none: set SILEXGIS__SurveyCompiler__Mode to {SurveyCompilerOptions.ModeService} or {SurveyCompilerOptions.ModeLocal}",
        }) + (answers ? $" — answers, {compiler.Version ?? "naming no version"}" : " — does not answer, or cannot compile"));
        await Say("Limits", string.Create(
            CultureInfo.InvariantCulture,
            $"a compile {compilerOptions.Timeout.TotalSeconds:0} s; a project {pipeline.MaxRepositoryBytes} bytes in {pipeline.MaxRepositoryFiles} files; "
            + $"what a compile writes {compilerOptions.MaxOutputBytes} bytes; a wait for the compiler {pipeline.CompileQueueWait.TotalSeconds:0} s"));

        var said = announcer.Announce(once: false);
        await Say("Announces", string.Join(", ", said.Capabilities));
        foreach (var step in said.Steps)
        {
            await Say("  step", $"{step.Type}, up to {step.TimeoutSeconds} s{(step.ToolVersion is null ? "" : $", with {step.ToolVersion}")}");
        }

        await Say("  compiles", $"{(said.Runner.Confined ? "confined" : "not confined")}, "
            + $"{(said.Runner.NetworkIsolation ? "without a network" : "with a network")}, "
            + $"{(said.Runner.PerJobIsolation ? "kept apart from each other" : "not kept apart from each other")}, "
            + $"{(said.Runner.ResourceLimits ? "within limits" : "without limits")}");

        var ready = answers;
        if (server is not null && token is not null && await WorthAnnouncingAsync(services, stopping, asked: true))
        {
            using var client = Client(services, context, options);
            var answer = await client.HelloAsync(said, stopping, context.Loop.OneShotTries);
            await Say("The server says", $"{answer.Server}; this worker is {answer.Worker.Name} and may hold {answer.Worker.MaxConcurrent} at once");
            await Say("  times", $"a lease of {answer.LeaseSeconds} s, a sign of life every {answer.HeartbeatSeconds} s, a claim held up to {answer.ClaimHoldSeconds} s");
            foreach (var capability in said.Capabilities)
            {
                var offer = answer.Offers.FirstOrDefault(o => o.Capability == capability);
                ready &= offer?.Offered == true;
                await Say("  " + capability, offer?.Offered == true ? "offered" : "not offered: " + WorkerWords.Of(offer?.Reason));
            }
        }
        else
        {
            await Say("The server", server is null || token is null
                ? "not asked, without an address and a token: judged as if an administrator had vouched for this machine"
                : "not asked: there is no compiler to announce");
            foreach (var capability in said.Capabilities)
            {
                var refusal = Judge(announcer, said, capability);
                ready &= refusal == WorkerRefusal.None;
                await Say("  " + capability, refusal == WorkerRefusal.None ? "would be offered" : "would not be offered: " + WorkerWords.Of(refusal));
            }
        }

        await Say("Ready", ready ? "yes" : "no");
        return ready ? WorkerExitCodes.Ok : WorkerExitCodes.NotReady;
    }

    /// <summary>What a server of this machine's own limits would say of a step of each type of the capability; the first refusal.</summary>
    private static WorkerRefusal Judge(WorkerAnnouncer announcer, WorkerAnnouncement said, string capability)
    {
        var vouched = new WorkerFacts(Enabled: true, said.Capabilities, SandboxAttested: true, HasOperator: true);
        var types = said.Steps.Select(s => announcer.TypeOf(capability, s.Type)).OfType<IStepType>().ToList();
        return types.Count == 0
            ? WorkerRefusal.StepTypeNotAnnounced
            : types
                .Select(t => WorkerOffer.Refusal(vouched, said, new WorkerTaskFacts(
                    Guid.Empty, capability, StepTypeName.Of(t), t.Sandbox, DisclosesLocation: false, announcer.TimeLimitOf(t), 0, 0)))
                .FirstOrDefault(r => r != WorkerRefusal.None);
    }

    /// <summary>
    /// Whether what this machine would announce now is worth keeping on the server. A compile service
    /// is asked first and announced either way, as nothing is claimed while it does not answer. A
    /// machine with no compiler at all — one that only looks whether to start another — would announce
    /// that the worker can do nothing, and nothing would ever wait for it again.
    /// </summary>
    private static async Task<bool> WorthAnnouncingAsync(ServiceProvider services, CancellationToken ct, bool asked = false)
    {
        if (!asked)
        {
            await services.GetRequiredService<IWorkerCompiler>().AnswersAsync(ct);
        }

        return services.GetRequiredService<ISurveyCompiler>().IsAvailable;
    }

    private static ServiceProvider Build(WorkerCommandContext context)
    {
        var configuration = context.Configuration;
        var services = new ServiceCollection();
        services.AddLogging(logging =>
        {
            logging.AddConfiguration(configuration.GetSection("Logging"));
            // What a command answers is read from its output, by a script among others: the log goes beside it.
            logging.AddSimpleConsole(o =>
            {
                o.SingleLine = true;
                o.UseUtcTimestamp = true;
                o.TimestampFormat = "yyyy-MM-ddTHH:mm:ssZ ";
            });
            logging.Services.Configure<ConsoleLoggerOptions>(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
            logging.AddFilter("System.Net.Http", LogLevel.Warning);
            context.Logging?.Invoke(logging);
        });
        services.AddOptions();
        services.Configure<WorkerOptions>(configuration.GetSection(WorkerOptions.SectionName));
        services.Configure<SurveyCompilerOptions>(configuration.GetSection(SurveyCompilerOptions.SectionName));
        services.Configure<PipelineOptions>(configuration.GetSection(PipelineOptions.SectionName));
        services.AddSingleton(TimeProvider.System);

        // The compiler is chosen as the application chooses its own, by the same settings.
        var choice = configuration.GetSection(SurveyCompilerOptions.SectionName).Get<SurveyCompilerOptions>();
        if (choice?.IsLocal == true)
        {
            services.AddSingleton<ISurveyCompiler, LocalSurveyCompiler>();
        }
        else if (choice?.IsService == true)
        {
            // The machine's proxy is for the way to the server. The compile service is beside the
            // worker, and what goes to it — a survey, the secret the two share — is no proxy's to see.
            services.AddHttpClient(ServiceSurveyCompiler.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { UseProxy = false, UseCookies = false });
            services.AddSingleton<ISurveyCompiler, ServiceSurveyCompiler>();
        }
        else
        {
            services.AddSingleton<ISurveyCompiler, NoSurveyCompiler>();
        }

        services.AddSingleton<CompileTurns>();
        services.AddSingleton<IStepRunner, TherionCompileStepRunner>();
        services.AddSingleton<IWorkerCompiler>(s => new WorkerCompiler(
            s.GetRequiredService<ISurveyCompiler>(), StaleAfter(s.GetRequiredService<IOptions<SurveyCompilerOptions>>().Value),
            s.GetRequiredService<TimeProvider>(), s.GetRequiredService<ILogger<WorkerCompiler>>()));
        context.Services?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static TimeSpan StaleAfter(SurveyCompilerOptions compiler) => PipelineWork.StaleAfter((int)compiler.Timeout.TotalSeconds);

    private static WorkerClient Client(ServiceProvider services, WorkerCommandContext context, WorkerOptions options)
    {
        var (server, serverRefusal) = options.ServerAddress();
        if (server is null)
        {
            throw new SettingsRefusedException(serverRefusal!);
        }

        var (token, tokenRefusal) = options.ReadToken();
        return token is null
            ? throw new SettingsRefusedException(tokenRefusal!)
            : new WorkerClient(
                server, token, context.Handler ?? WorkerClient.Handler(), context.Client, services.GetRequiredService<ILogger<WorkerClient>>());
    }

    private static WorkerAnnouncer Announcer(ServiceProvider services, WorkerOptions options)
    {
        var (names, refusal) = options.CapabilityNames();
        if (refusal is not null)
        {
            throw new SettingsRefusedException(refusal);
        }

        var compiler = services.GetRequiredService<IOptions<SurveyCompilerOptions>>().Value;
        return new WorkerAnnouncer(
            [.. services.GetServices<IStepRunner>()], names, Software,
            type => type.Placement == StepPlacements.TherionWorker
                ? WorkerAnnouncer.CompileTimeLimit(compiler)
                : (int)type.DefaultTimeout.TotalSeconds,
            freeDisk: () => FreeDisk(options.WorkDir));
    }

    private static long? FreeDisk(string workDir)
    {
        try
        {
            return new DriveInfo(Path.GetFullPath(workDir)).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static bool CanWrite(string workDir)
    {
        try
        {
            Directory.CreateDirectory(workDir);
            var probe = Path.Combine(workDir, ".check-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Touches the file a health check reads the age of; one that cannot be written is said once and costs no work.</summary>
    private static Action? AliveFile(string path, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var failed = false;
        return () =>
        {
            try
            {
                if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } directory)
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(path, "");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (!failed)
                {
                    failed = true;
                    logger.LogWarning(
                        "{Variable} cannot be written, and no health check can read it: {Reason}", WorkerOptions.Variable(nameof(WorkerOptions.AliveFile)), e.Message);
                }
            }
        };
    }

    // An address may be written with an account in it; only its machine is shown.
    private static string Address(string url) =>
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out var address) ? address.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) : "an address that cannot be read";

    /// <summary>Takes the token's variable out of the environment every program started from here on is given.</summary>
    private static void ForgetToken()
    {
        var variable = WorkerOptions.Variable(nameof(WorkerOptions.Token));
        foreach (var name in Environment.GetEnvironmentVariables().Keys.OfType<string>()
            .Where(n => string.Equals(n, variable, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    private static Asked? Parse(string[] args)
    {
        switch (args)
        {
            case [] or ["run"]:
                return new Asked(Command.Run, 0);
            case ["check"]:
                return new Asked(Command.Check, 0);
            case ["waiting"]:
                return new Asked(Command.Waiting, 0);
            case ["--once"]:
                return new Asked(Command.Once, DefaultWaitSeconds);
            case ["--once", "--wait", var seconds] when int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var wait)
                && wait <= WorkerProtocol.MaxWaitSeconds:
                return new Asked(Command.Once, wait);
            default:
                return null;
        }
    }

    private enum Command
    {
        Run,
        Once,
        Check,
        Waiting,
    }

    private sealed record Asked(Command Command, int WaitSeconds);

    /// <summary>The program cannot start with the settings it was given.</summary>
    private sealed class SettingsRefusedException(string message) : Exception(message);
}
