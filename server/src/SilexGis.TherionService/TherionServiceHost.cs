// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Surveys;
using SilexGis.TherionService.Worker;

namespace SilexGis.TherionService;

/// <summary>Limits of the compiler service itself, beside the compiler's own.</summary>
public sealed class TherionServiceOptions
{
    public const string SectionName = "TherionService";

    /// <summary>The most one project sent to be compiled may hold, in bytes (256 MB by default).</summary>
    public long MaxProjectBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>
    /// How many compiles run at once (one by default, eight at most); the rest wait their turn. More
    /// than one is honoured only where the compiler keeps compiles apart from each other
    /// (<see cref="ISurveyCompiler.IsolatesCompiles"/>: in this container, the compile launcher with a
    /// Landlock version that also fences signals); elsewhere the service runs one, and says so at
    /// start.
    /// </summary>
    public int MaxConcurrentCompiles { get; set; } = 1;

    /// <summary>
    /// Whether every other process this service can see is ended whenever no compile is running —
    /// after a compile whose end was not clean, before its directory is answered from and deleted
    /// (<see cref="CompileTurns.UncleanReason"/>): every compile without the launcher, and one whose
    /// launcher did not report that it left nothing running. Only for a service alone in a container
    /// of its own, where every other process is one a compile started; the image sets it. Off by
    /// default, because anywhere else it would end the processes of whoever runs the service.
    /// </summary>
    public bool EndLeftoverProcesses { get; set; }

    /// <summary>
    /// Whether the service offers to compile a project the application made in the volume both
    /// share, in place, rather than sent as a tar (off by default; the image sets it). A wish: it is
    /// offered only where the compile launcher confines compiles with Landlock at a version that also
    /// fences TCP — without it a compile could write the answers of other runs, or call this
    /// service's own routes — and only with <see cref="EndLeftoverProcesses"/>, because a compile
    /// that outlived its end could change its own run's folder while the answer is made from it. The
    /// service says at start when it was asked for and is not offered, and why.
    /// </summary>
    public bool PathMode { get; set; }

    /// <summary>The project limit, never below 1 MB.</summary>
    public long ProjectCap => Math.Max(1024L * 1024, MaxProjectBytes);
}

/// <summary>
/// The survey compiler service: takes a project as a tar, compiles it with Therion, and answers a
/// tar of how the compile ended, its log and its outputs.
/// </summary>
/// <remarks>
/// <para>
/// It runs in a container of its own beside the application and publishes no port: the application
/// is its only caller. It holds nothing worth taking — no database, no stored files, none of the
/// application's settings — so what a survey can make Therion do inside it reaches only the run in
/// hand. Each run is unpacked into a fresh directory under the work directory and deleted when it
/// ends, however it ends.
/// </para>
/// <para>
/// Inside the container each compile is confined with Landlock through <c>setpriv</c> when the
/// kernel offers it: it can write only its own run's directory and read only the system's programs
/// and settings, so a compile cannot read or change another run's files. It can still signal the
/// service and other compiles, so compiles run one at a time unless the compiler says it keeps
/// them apart (<see cref="CompileTurns"/>). What confines them is said on <c>/version</c>.
/// </para>
/// <para>
/// A survey can make what Therion starts outlive the compile — a process that detaches itself and
/// waits for the next project to arrive under the work directory. In the container the image
/// builds, whatever is left is ended as soon as no compile is running, before the run's directory is
/// read for the answer and deleted (<see cref="TherionServiceOptions.EndLeftoverProcesses"/>).
/// </para>
/// <para>
/// The paths Therion writes into its log are the run directory's, which mean nothing to the
/// application; they are made relative to the project before the log is sent back, so that the
/// outputs it names read the same on both sides. The log is written back as a new file, never
/// through whatever the compile left at its name.
/// </para>
/// </remarks>
public static partial class TherionServiceHost
{
    /// <summary>The most entries a project may hold: sources, drawings and the configuration around them.</summary>
    public const int MaxProjectEntries = 10_000;

    public static async Task<int> Main(string[] args)
    {
        if (OperatingSystem.IsLinux() && !KeepProcessFilesFromOthers())
        {
            await Console.Error.WriteLineAsync(
                "silexgis therion service: could not keep its process files from other programs of its account (errno "
                + Marshal.GetLastPInvokeError() + "); a compile no confinement holds can read the shared secret from its environment");
        }

        // The same program is a build worker when it is asked to be: it serves nothing then, and calls
        // an installation for steps to run.
        if (args is ["worker", .. var worker])
        {
            return await WorkerCommand.RunAsync(worker);
        }

        WebApplication app;
        try
        {
            app = Build(args);
        }
        catch (ServiceStartRefusedException e)
        {
            await Console.Error.WriteLineAsync("silexgis therion service: not started: " + e.Message);
            return 1;
        }

        await app.RunAsync();
        return 0;
    }

    /// <summary>
    /// Makes this process one whose files under <c>/proc</c> — its environment, its memory, its open
    /// files — no other program can read without the right to trace it, which nothing in the
    /// container holds. Answers whether that was done.
    /// </summary>
    /// <remarks>
    /// The shared secret reaches the service in its environment, and every compile runs as the
    /// service's own account. Where Landlock fences a compile's files, <c>/proc</c> is outside what it
    /// may read; where the kernel has no Landlock and nothing else confines it, any program a survey
    /// makes Therion start could read the secret from <c>/proc/&lt;service&gt;/environ</c>, and with it
    /// end another project's run in the shared directory. Taking away the process's dumpable flag
    /// makes those files the system's own: the programs the service starts get the flag back when
    /// they start, so a compile can still be measured and ended as before. The same flag also stops
    /// a core file of the service being written, which would hold the secret just the same.
    /// </remarks>
    public static bool KeepProcessFilesFromOthers() => SetProcessOption(PrSetDumpable, 0, 0, 0, 0) == 0;

    private const int PrSetDumpable = 4;

    // A classic platform call, as the service's other calls into the C library are: it takes and
    // gives plain integers, which need no marshalling. prctl takes its further arguments as unsigned
    // longs; they are passed in full so nothing is read from a register left unset.
    [DllImport("libc", EntryPoint = "prctl", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int SetProcessOption(int option, nuint arg2, nuint arg3, nuint arg4, nuint arg5);

    /// <summary>The service, configured from the arguments and the environment; <paramref name="configure"/> runs last.</summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Configuration.AddEnvironmentVariables("SILEXGIS__");

        builder.Services.Configure<SurveyCompilerOptions>(builder.Configuration.GetSection(SurveyCompilerOptions.SectionName));
        builder.Services.Configure<TherionServiceOptions>(builder.Configuration.GetSection(TherionServiceOptions.SectionName));
        builder.Services.AddSingleton<ISurveyCompiler, LocalSurveyCompiler>();
        builder.Services.AddSingleton<CompileTurns>();
        // The compiler waits for this once each compile has ended, before it reads the compile's
        // log: resolved when first called, since the turns are made with the compiler.
        builder.Services.AddSingleton<CompileSettling>(services =>
            (run, ct) => services.GetRequiredService<CompileTurns>().SettleAsync(run, ct));
        builder.Services.AddSingleton<PathRuns>();
        builder.Services.AddSingleton(services => ServiceWorkDirectory.Prepare(
            services.GetRequiredService<IOptions<SurveyCompilerOptions>>().Value.WorkDir,
            services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ServiceWorkDirectory))));
        builder.Services.AddProblemDetails();
        // A line per request says nothing an operator needs; what a compile did is in its answer.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

        configure?.Invoke(builder);

        var app = builder.Build();

        // Made now rather than at the first compile, so what confines compiles and how many run at
        // once are found out — and said in the log — when the service starts.
        // The work directory is swept now too: no compile runs in a service that has just started.
        app.Services.GetRequiredService<CompileTurns>();
        var compiler = app.Services.GetRequiredService<ISurveyCompiler>();
        _ = compiler.Confinement;
        var work = app.Services.GetRequiredService<ServiceWorkDirectory>();
        var serviceOptions = app.Services.GetRequiredService<IOptions<TherionServiceOptions>>().Value;
        var startLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(TherionServiceHost));
        if (serviceOptions.PathMode && PathModeRefusals(compiler, serviceOptions, work) is { Count: > 0 } refusals)
        {
            startLogger.LogWarning(
                "Path mode was asked for and is not offered; repository builds are sent as a tar instead: {Reasons}",
                string.Join("; ", refusals));
        }

        var secret = SecretOf(app.Services.GetRequiredService<IOptions<SurveyCompilerOptions>>().Value);
        if (secret.Length == 0)
        {
            if (serviceOptions.PathMode)
            {
                throw new ServiceStartRefusedException(
                    "Path mode is asked for (TherionService:PathMode, which the image sets) and no shared secret is set: "
                    + "set SILEXGIS__SurveyCompiler__ServiceSecret to the same value for this service and the application. "
                    + "Without it any program that reaches this service's port — a compile among them, on a kernel whose Landlock "
                    + "does not fence TCP — could end another project's run in the shared volume.");
            }

            startLogger.LogWarning(
                "No shared secret is set (SILEXGIS__SurveyCompiler__ServiceSecret): this service compiles a project sent as a tar for "
                + "whoever reaches its port, and refuses every path-mode call. Set the same secret here and for the application");
        }

        if (serviceOptions.EndLeftoverProcesses && !LeftoverProcesses.CanEndHere())
        {
            startLogger.LogWarning(
                "Ending what compiles leave running was asked for, but this service is not the only program of a container "
                + "under an init (process 1 is neither it nor its parent): nothing will be ended, and a compile whose end "
                + "was not clean stops this service rather than be answered");
        }

        // Every route but the health check needs the shared secret; the route is known here,
        // after routing has chosen it, so a path spelled another way reaches the same decision.
        app.Use(async (http, next) =>
        {
            if (Admits(http.GetEndpoint(), http.Request.Headers[SurveyCompilerServiceProtocol.SecretHeader], secret) is { } refused)
            {
                await refused.ExecuteAsync(http);
                return;
            }

            await next(http);
        });

        // A caller whose own work is traced names its trace, and this service sends nothing to any
        // collector: a line with the trace's id and the time is what ties its log to the caller's trace.
        app.Use(async (http, next) =>
        {
            if (!HttpMethods.IsPost(http.Request.Method)
                || !ActivityContext.TryParse(http.Request.Headers.TraceParent, null, out var trace))
            {
                await next(http);
                return;
            }

            var began = Stopwatch.GetTimestamp();
            try
            {
                await next(http);
            }
            finally
            {
                startLogger.LogInformation(
                    "Trace {Trace}: answered {Status} after {Seconds:0.0} seconds",
                    trace.TraceId, http.Response.StatusCode, Stopwatch.GetElapsedTime(began).TotalSeconds);
            }
        });

        app.MapGet("/" + SurveyCompilerServiceProtocol.HealthPath, () => Results.Ok()).WithMetadata(OpenRoute.Instance);
        app.MapGet(
            "/" + SurveyCompilerServiceProtocol.VersionPath,
            (ISurveyCompiler compiler, CompileTurns turns, IOptions<TherionServiceOptions> options, ServiceWorkDirectory work) =>
                Results.Json(Status(compiler, turns, options.Value, work), JsonSerializerOptions.Web));
        app.MapPost("/" + SurveyCompilerServiceProtocol.CompilePath, CompileAsync);
        app.MapPost("/" + SurveyCompilerServiceProtocol.CompilePathPath, CompilePathAsync).WithMetadata(PathModeRoute.Instance);
        app.MapPost("/" + SurveyCompilerServiceProtocol.CompilePathEndPath, EndPathAsync).WithMetadata(PathModeRoute.Instance);
        return app;
    }

    /// <summary>The shared secret as configured, trimmed; empty when none is set.</summary>
    public static string SecretOf(SurveyCompilerOptions options) => options.ServiceSecret?.Trim() ?? "";

    /// <summary>
    /// Whether a request for <paramref name="endpoint"/> that carries <paramref name="given"/> in the
    /// secret's header is let through: null when it is, else the refusal. The health check is always
    /// let through. With a secret set, everything else needs it — a route that does not exist too,
    /// so that what this service answers says nothing to a caller without it. With none set, a
    /// path-mode route is refused, since it would let any caller end another project's run, and
    /// tar mode is let through as it was before the secret existed.
    /// </summary>
    public static IResult? Admits(Endpoint? endpoint, string? given, string secret)
    {
        if (endpoint?.Metadata.GetMetadata<OpenRoute>() is not null)
        {
            return null;
        }

        if (secret.Length == 0)
        {
            return endpoint?.Metadata.GetMetadata<PathModeRoute>() is null
                ? null
                : Refusal(StatusCodes.Status401Unauthorized, SurveyCompilerServiceProtocol.UnauthorizedCode,
                    "This service has no shared secret, and takes no path-mode call without one.");
        }

        return SurveyCompilerServiceProtocol.SecretMatches(given, secret)
            ? null
            : Refusal(StatusCodes.Status401Unauthorized, SurveyCompilerServiceProtocol.UnauthorizedCode,
                "Send the shared secret in the " + SurveyCompilerServiceProtocol.SecretHeader + " header.");
    }

    /// <summary>Marks the one route answered without the shared secret: the container's health check.</summary>
    public sealed class OpenRoute
    {
        public static readonly OpenRoute Instance = new();

        private OpenRoute()
        {
        }
    }

    /// <summary>Marks a path-mode route, refused outright by a service without a shared secret.</summary>
    public sealed class PathModeRoute
    {
        public static readonly PathModeRoute Instance = new();

        private PathModeRoute()
        {
        }
    }

    private static async Task<IResult> CompileAsync(
        HttpContext http,
        ISurveyCompiler compiler,
        IOptions<SurveyCompilerOptions> compilerOptions,
        IOptions<TherionServiceOptions> serviceOptions,
        CompileTurns turns,
        ServiceWorkDirectory workDirectory,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        var logger = loggers.CreateLogger(typeof(TherionServiceHost));
        if (!compiler.IsAvailable)
        {
            return Refusal(StatusCodes.Status503ServiceUnavailable, "therion_service.unavailable",
                "This service cannot compile: Therion, or the sandbox it is to run in, is missing.");
        }

        var config = http.Request.Query[SurveyCompilerServiceProtocol.ConfigParameter].ToString();
        if (!IsConfigName(config))
        {
            return Refusal(StatusCodes.Status400BadRequest, "therion_service.config_invalid",
                "Name the configuration file at the top of the project.");
        }

        // The time the outputs are stamped with is the caller's to decide, from what it compiles;
        // a request without a usable one is refused rather than given this service's clock.
        if (EpochOf(http.Request.Query[SurveyCompilerServiceProtocol.EpochParameter].ToString()) is not { } epoch)
        {
            return Refusal(StatusCodes.Status400BadRequest, SurveyCompilerServiceProtocol.EpochInvalidCode,
                $"Give the time the outputs are stamped with as {SurveyCompilerServiceProtocol.EpochParameter}: whole seconds from 1980 to 2099.");
        }

        if (!string.Equals(http.Request.ContentType, SurveyProjectTar.MediaType, StringComparison.OrdinalIgnoreCase))
        {
            return Refusal(StatusCodes.Status415UnsupportedMediaType, "therion_service.not_a_tar",
                $"Send the project as {SurveyProjectTar.MediaType}.");
        }

        var settings = compilerOptions.Value;
        var limits = serviceOptions.Value;
        var timeout = settings.Timeout;
        if (long.TryParse(http.Request.Query[SurveyCompilerServiceProtocol.TimeoutParameter], out var asked) && asked > 0)
        {
            timeout = TimeSpan.FromSeconds(Math.Min(timeout.TotalSeconds, Math.Max(10, asked)));
        }

        // The tar's own headers ride on top of the files' bytes, which are what the cap is about.
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit)
        {
            bodyLimit.MaxRequestBodySize = limits.ProjectCap + 16L * 1024 * 1024;
        }

        var work = workDirectory.TarRoot
            ?? throw new InvalidOperationException("The compiler service needs a work directory: set SILEXGIS__SurveyCompiler__WorkDir.");

        await turns.WaitAsync(ct);
        var run = Path.Combine(work, Guid.NewGuid().ToString("N"));
        var unsettled = false;
        try
        {
            try
            {
                await SurveyProjectTar.ExtractAsync(http.Request.Body, run, limits.ProjectCap, MaxProjectEntries, ct);
            }
            catch (SurveyProjectTarException e)
            {
                return e.TooLarge
                    ? Refusal(StatusCodes.Status413PayloadTooLarge, "therion_service.project_too_large", e.Message)
                    : Refusal(StatusCodes.Status400BadRequest, "therion_service.project_invalid", e.Message);
            }
            catch (Exception e) when (e is InvalidDataException or FormatException or EndOfStreamException)
            {
                return Refusal(StatusCodes.Status400BadRequest, "therion_service.project_invalid", "The project is not a readable tar.");
            }
            catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return Refusal(StatusCodes.Status413PayloadTooLarge, "therion_service.project_too_large", "The project is too large.");
            }

            if (!File.Exists(Path.Combine(run, config)))
            {
                return Refusal(StatusCodes.Status400BadRequest, "therion_service.config_missing",
                    "The project holds no file of the configuration's name.");
            }

            SurveyCompileResult result;
            try
            {
                result = await compiler.CompileAsync(
                    new SurveyCompileRequest(run, config, timeout, epoch, RunsAlone: turns.Capacity == 1),
                    new Progress<SurveyCompileProgress>(),
                    ct);
            }
            catch (TimeoutException e)
            {
                return TimeoutRefusal(timeout, e);
            }
            catch (SurveyCompileRunTooLargeException e)
            {
                return Refusal(StatusCodes.Status413PayloadTooLarge, SurveyCompilerServiceProtocol.RunTooLargeCode, e.Message);
            }
            catch (SurveyCompileUnsettledException e)
            {
                unsettled = true;
                logger.LogError("A compile's run was left unread and in place: {Reason}", e.Message);
                return Refusal(StatusCodes.Status500InternalServerError, UnsettledCode, e.Message);
            }

            // Nothing the compile started still runs here: the compiler settled it before it read the
            // log (CompileTurns.SettleAsync). Its directory and the ones above it are given their
            // owner's rights back first, which a compile may have taken away — Landlock does not
            // fence a change of mode.
            UntrustedFiles.RestoreOwnerRights(workDirectory.Root!, run);
            var logPath = Path.Combine(run, SandboxedTherionRunner.LogFileName);
            var answered = new List<string>();
            UntrustedFiles.DeleteTree(logPath);
            if (result.LogText.Length > 0)
            {
                await using (var written = new FileStream(logPath, FileMode.CreateNew, FileAccess.Write))
                await using (var writer = new StreamWriter(written))
                {
                    await writer.WriteAsync(RelativeToProject(result.LogText, run).AsMemory(), ct);
                }

                answered.Add(SandboxedTherionRunner.LogFileName);
            }

            answered.AddRange(result.OutputFiles.Where(o => o != SandboxedTherionRunner.LogFileName));
            var manifest = JsonSerializer.SerializeToUtf8Bytes(
                new SurveyCompilerServiceResult(
                    result.Succeeded, result.ExitCode, result.OutputFiles, result.OutputTail, compiler.Version, result.IniLinesDropped,
                    result.Resources),
                JsonSerializerOptions.Web);

            http.Response.StatusCode = StatusCodes.Status200OK;
            http.Response.ContentType = SurveyProjectTar.MediaType;
            await SurveyProjectTar.WriteAsync(
                http.Response.Body, run, answered, ct, SurveyCompilerServiceProtocol.ManifestName, manifest);
            return Results.Empty;
        }
        finally
        {
            try
            {
                if (!unsettled)
                {
                    UntrustedFiles.RestoreOwnerRights(workDirectory.Root!, run);
                    if (!UntrustedFiles.DeleteTree(run))
                    {
                        logger.LogWarning("A compile run's directory could not be removed whole: {Run}", run);
                    }
                }
            }
            finally
            {
                turns.Release();
            }
        }
    }

    /// <summary>The code of a compile answered without its run, because nothing could confirm that nothing of it still runs.</summary>
    public const string UnsettledCode = SurveyCompilerServiceProtocol.UnsettledCode;

    /// <summary>
    /// Whether <paramref name="config"/> names a file at the top of the project: a safe name without
    /// a folder, and not starting with a dash, which Therion would read as an option.
    /// </summary>
    public static bool IsConfigName(string config) =>
        SurveyProjectTar.SafeName(config) == config
        && !config.Contains('/', StringComparison.Ordinal)
        && !config.StartsWith('-');

    /// <summary>
    /// What the service says about itself. The confinement is said only by a service that can
    /// compile: the mechanism, the Landlock version and what it fences besides files as the compiler
    /// applies them, whether the compile launcher starts its compiles (and so measures them), and how
    /// many it honours at once after the clamp.
    /// </summary>
    public static SurveyCompilerServiceStatus Status(
        ISurveyCompiler compiler, CompileTurns turns, TherionServiceOptions options, ServiceWorkDirectory work)
    {
        if (!compiler.IsAvailable)
        {
            return new SurveyCompilerServiceStatus(
                false, null, Slots: turns.Capacity, Launcher: false, IsolatesCompiles: false, PathMode: false, VolumeId: work.VolumeId);
        }

        var confinement = compiler.Confinement;
        return new SurveyCompilerServiceStatus(
            true,
            compiler.Version,
            compiler.Environment,
            confinement?.Mechanism,
            confinement?.LandlockAbi,
            confinement?.Scopes,
            Launcher: compiler.MeasuresResources,
            Slots: turns.Capacity,
            IsolatesCompiles: compiler.IsolatesCompiles,
            PathMode: PathModeOffered(compiler, options, work),
            VolumeId: work.VolumeId);
    }

    /// <summary>
    /// Whether path mode is offered: the setting asks for it and nothing in
    /// <see cref="PathModeRefusals"/> stands in its way.
    /// </summary>
    public static bool PathModeOffered(ISurveyCompiler compiler, TherionServiceOptions options, ServiceWorkDirectory work) =>
        options.PathMode && PathModeRefusals(compiler, options, work).Count == 0;

    /// <summary>
    /// What keeps path mode from being offered, in words for the operator; empty when nothing does.
    /// It needs a work directory and a compiler that can compile; compiles confined with Landlock by
    /// the launcher — without it a compile could write the answer folder, the progress file, the
    /// volume's id and every other run's directory — at a version that also fences TCP (4 or later:
    /// below it a compile could call this service's own routes, and below 3 empty any file it can
    /// name); and the ending of every leftover process after an unclean end. That last is needed
    /// whatever the launcher can do: a compile that outlived its end could swap a folder for a link
    /// in its own project while the answer is moved out of it, so an end the launcher could not
    /// make clean has to be made so here, or the service stops rather than answer.
    /// </summary>
    public static IReadOnlyList<string> PathModeRefusals(ISurveyCompiler compiler, TherionServiceOptions options, ServiceWorkDirectory work)
    {
        var refusals = new List<string>();
        if (work.Root is null)
        {
            refusals.Add("no work directory is configured");
        }

        if (!compiler.IsAvailable)
        {
            refusals.Add("this service cannot compile");
        }
        else if (compiler.Confinement is not { Mechanism: ConfinementFacts.Landlock, LandlockAbi: >= LauncherProbe.TcpAbi })
        {
            refusals.Add(
                "compiles are not confined by the compile launcher with a Landlock that fences TCP (version 4, Linux 6.7, or later)");
        }

        if (!options.EndLeftoverProcesses)
        {
            refusals.Add("TherionService:EndLeftoverProcesses is off, so what a compile leaves running would not be ended before its answer is made");
        }

        return refusals;
    }

    /// <summary>The time a request asks its outputs stamped with: digits only, within <see cref="CompileEpoch"/>'s bounds; else null.</summary>
    public static long? EpochOf(string? text) =>
        !string.IsNullOrEmpty(text) && text.Length <= 12 && text.All(char.IsAsciiDigit)
            && long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            && CompileEpoch.IsWithinBounds(seconds)
            ? seconds
            : null;

    /// <summary>The log with the run directory's paths written relative to the project.</summary>
    public static string RelativeToProject(string log, string run) =>
        log.Replace(run + "/", "", StringComparison.Ordinal)
            .Replace(run + Path.DirectorySeparatorChar, "", StringComparison.Ordinal)
            .Replace(run, ".", StringComparison.Ordinal);

    private static IResult Refusal(int status, string code, string detail) =>
        Results.Problem(detail: detail, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });

    /// <summary>
    /// The answer to a compile stopped for its time: 504, with what the launcher measured of it until
    /// then — its processor time, peak memory and processes — when it measured it, so the caller's
    /// record of the compile keeps those figures.
    /// </summary>
    private static IResult TimeoutRefusal(TimeSpan timeout, TimeoutException stopped)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = "therion_service.timeout" };
        if ((stopped as SurveyCompileTimeoutException)?.Resources is { } resources)
        {
            extensions[SurveyCompilerServiceProtocol.ResourcesMember] = JsonSerializer.SerializeToElement(resources, JsonSerializerOptions.Web);
        }

        return Results.Problem(
            detail: $"Therion did not finish within {timeout.TotalSeconds:0} seconds and was stopped.",
            statusCode: StatusCodes.Status504GatewayTimeout,
            extensions: extensions);
    }

    /// <summary>
    /// The turns compiles take, so no more than the configured number run at once, and the settling
    /// of each compile once it has ended: the ending of what compiles left running, while none runs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The configured number is honoured only when the compiler keeps compiles apart from each
    /// other. Landlock through <c>setpriv</c> fences files but not signals: a compile could signal
    /// another, or stop it, and what one leaves running can be ended only when no other runs. The
    /// compile launcher on a kernel whose Landlock fences signals too keeps them apart, and ends
    /// what each compile left itself. Without that the service runs one compile at a time whatever
    /// the setting says, and says once, when it starts, why.
    /// </para>
    /// <para>
    /// Settling. A compile whose launcher confined it with such a Landlock, and reported that it
    /// started and that nothing it started was still alive when it was done, ended cleanly: nothing
    /// more is done. Every other end is unclean (<see cref="UncleanReason"/>) — no launcher, no
    /// report or an invalid one, a launcher ended from outside, processes still running, a Landlock
    /// under which a compile can signal its own launcher — and where the installation allows ending
    /// leftovers: no new compile is admitted, the settling waits until every other compile holding a
    /// turn has ended its own compile, ends every other process once, and only then lets compiles in
    /// again. With one compile at a time that is the ending of leftovers after each compile. A
    /// compile waiting to be settled keeps its request open; that is the price of not knowing what a
    /// compile left running, and an honest compile under the launcher never pays it.
    /// </para>
    /// </remarks>
    public sealed class CompileTurns : IDisposable
    {
        private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(50);

        private readonly IOptions<TherionServiceOptions> options;
        private readonly ISurveyCompiler compiler;
        private readonly ILogger<CompileTurns> logger;
        private readonly SemaphoreSlim turns;
        private readonly SemaphoreSlim admission = new(1, 1);
        private readonly Lock running = new();
        private int active;
        private int settling;

        public CompileTurns(IOptions<TherionServiceOptions> options, ISurveyCompiler compiler, ILogger<CompileTurns> logger)
        {
            this.options = options;
            this.compiler = compiler;
            this.logger = logger;
            var asked = Math.Clamp(options.Value.MaxConcurrentCompiles, 1, LocalSurveyCompiler.IsolatedSlots);
            Capacity = compiler.IsAvailable && compiler.IsolatesCompiles ? asked : 1;
            if (options.Value.MaxConcurrentCompiles > Capacity)
            {
                logger.LogWarning(
                    "{Asked} compiles at once were asked for, and {Capacity} is honoured: {Reason}",
                    options.Value.MaxConcurrentCompiles,
                    Capacity,
                    Capacity == 1
                        ? "compiles here are not kept apart from each other (one could signal another), so they run one at a time; "
                          + "more needs the compile launcher and a kernel whose Landlock fences signals (Linux 6.12 or later)"
                        : "no more than eight run at once");
            }

            turns = new SemaphoreSlim(Capacity);
        }

        /// <summary>How many compiles run at once: the setting, held to one unless compiles are kept apart, and to eight.</summary>
        public int Capacity { get; }

        /// <summary>What ends every other process; a test gives a stand-in, the service <see cref="LeftoverProcesses.EndAll"/>.</summary>
        public Func<LeftoverEnding> EndAll { get; init; } = LeftoverProcesses.EndAll;

        /// <summary>
        /// What is done when the ending of leftovers could not make sure nothing runs: the service
        /// ends itself at once (<see cref="LeftoverProcesses.FailClosed"/>), so the container's init
        /// ends and the container with it, and every process in it. A test gives a stand-in that
        /// returns, after which the settling throws.
        /// </summary>
        public Action<string> FailClosed { get; init; } = LeftoverProcesses.FailClosed;

        /// <summary>How many compiles hold a turn.</summary>
        public int Active
        {
            get
            {
                lock (running)
                {
                    return active;
                }
            }
        }

        /// <summary>Waits for a turn; a settling under way keeps the turn from being given until it is done.</summary>
        public async Task WaitAsync(CancellationToken ct)
        {
            await turns.WaitAsync(ct);
            try
            {
                await admission.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                turns.Release();
                throw;
            }

            lock (running)
            {
                active++;
            }

            admission.Release();
        }

        /// <summary>The reason the settling gives when nothing says how a compile ended.</summary>
        public const string NoLauncher = "the compile was not started through the launcher";

        /// <summary>
        /// Why a compile's end was not clean, or null when it was: the launcher started it confined
        /// with Landlock at a version that fences signals, and its report — read, valid, written by
        /// the launcher — says it started and that nothing of it was left alive, or that it did not
        /// start at all (nothing ran); and the runner, when it had to look itself, confirmed that
        /// nothing of it still runs. The confinement is the runner's own record of what it applied,
        /// never the report's word. The launcher's account of an unclean end is given first, being
        /// the more telling.
        /// </summary>
        public static string? UncleanReason(TherionRun? run) =>
            run is null ? "nothing is known of how the compile ended"
            : ReportedReason(run) ?? (run.Unsettled ? "the runner could not confirm that nothing the compile started still runs" : null);

        /// <summary>What in the way the run ended, as the launcher and the confinement tell it, leaves it unclean; null when nothing does.</summary>
        private static string? ReportedReason(TherionRun run)
        {
            if (!run.Launched)
            {
                return NoLauncher;
            }

            if (run.Confinement is not { Mechanism: ConfinementFacts.Landlock, LandlockAbi: >= LauncherProbe.ScopedAbi })
            {
                return "the compile was not confined by a Landlock that fences signals, so it could have stopped its launcher";
            }

            if (run.Resources is not { Source: StepResourceSummary.SourceWait4 } report)
            {
                return "the launcher left no valid report";
            }

            if (report.Started == false)
            {
                return run.ExitCode == LauncherFailed ? null : "the launcher says the compile never started, with another exit code";
            }

            if (report.Started != true)
            {
                return "the launcher's report does not say the compile started";
            }

            return report.LeftoversRemaining == 0
                ? null
                : $"{report.LeftoversRemaining?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "an unknown number of"} processes the compile started were still running when the launcher gave up";
        }

        /// <summary>The launcher's exit code for its own failure, a compile it could not start among them.</summary>
        public const int LauncherFailed = 125;

        /// <summary>
        /// Settles the compile of a caller that holds a turn, once that compile has ended: see the
        /// class remarks. Nothing is done after a clean end. Never returns after an unclean end it
        /// could not make clean: when ending every leftover still leaves something running, the
        /// service ends itself (<see cref="FailClosed"/>); where the installation does not allow
        /// ending leftovers, an unclean end beside another compile is refused
        /// (<see cref="SurveyCompileUnsettledException"/>), while with one compile at a time it is
        /// answered as the installation chose — what it left can reach no other run's folder.
        /// </summary>
        /// <exception cref="SurveyCompileUnsettledException">The end could not be made clean; nothing of the run may be read or deleted.</exception>
        public async Task SettleAsync(TherionRun? run, CancellationToken ct)
        {
            if (run?.Resources is { KilledBy: { } killedBy } stoppedReport && run.Launched)
            {
                logger.LogInformation(
                    "A compile was ended by {KilledBy}: exit {ExitCode}, {Ended} processes it left were ended, {Remaining} still running, report from {Source}",
                    killedBy,
                    run.ExitCode,
                    stoppedReport.LeftoverProcesses?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown",
                    stoppedReport.LeftoversRemaining?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown",
                    stoppedReport.Source);
            }

            var reason = UncleanReason(run);
            if (reason is null)
            {
                return;
            }

            if (!options.Value.EndLeftoverProcesses)
            {
                if (Capacity == 1)
                {
                    return;
                }

                logger.LogWarning(
                    "A compile did not end cleanly ({Reason}) and this service may not end what it left; its run is left unread", reason);
                throw new SurveyCompileUnsettledException(
                    $"The compile did not end cleanly ({reason}), and this service does not end what compiles leave running.");
            }

            // Without the launcher every end is unclean, which the service said once at start.
            if (reason != NoLauncher)
            {
                logger.LogWarning(
                    "A compile did not end cleanly ({Reason}); every process left in this container is ended once no compile runs", reason);
            }

            // Asked before anything is ended: the compiler's version and environment are found out by
            // starting programs, which the ending would otherwise take for leftovers.
            _ = compiler.Version;
            _ = compiler.Environment;
            lock (running)
            {
                settling++;
            }

            try
            {
                await admission.WaitAsync(ct);
                try
                {
                    while (true)
                    {
                        lock (running)
                        {
                            // Every turn holder is settling (its compile has ended) or is this one.
                            if (active - settling <= 0)
                            {
                                break;
                            }
                        }

                        await Task.Delay(Look, ct);
                    }

                    LeftoverEnding ending;
                    try
                    {
                        ending = EndAll();
                    }
                    catch (Exception e)
                    {
                        // An ending that could not be carried out is one that left an unknown number.
                        logger.LogError(e, "Ending what a compile left running failed");
                        ending = new LeftoverEnding(0, -1);
                    }

                    if (ending.Survivors != 0)
                    {
                        var why = ending.Survivors < 0
                            ? "this service could not end other processes here"
                            : $"{ending.Survivors.ToString(System.Globalization.CultureInfo.InvariantCulture)} processes were still running after every other process was killed";
                        var message = $"A compile did not end cleanly ({reason}) and what it left could not be ended ({why}); "
                            + "the service stops so that its container ends them, and reads nothing of the run";
                        logger.LogCritical("{Message}", message);
                        FailClosed(message);
                        throw new SurveyCompileUnsettledException(message);
                    }

                    if (ending.Signalled > 0)
                    {
                        logger.LogWarning("{Count} processes a compile left running were ended", ending.Signalled);
                    }
                }
                finally
                {
                    admission.Release();
                }
            }
            finally
            {
                lock (running)
                {
                    settling--;
                }
            }
        }

        public void Release()
        {
            lock (running)
            {
                active--;
            }

            turns.Release();
        }

        public void Dispose()
        {
            turns.Dispose();
            admission.Dispose();
        }
    }
}

/// <summary>The service was configured in a way it refuses to start with; the message says what to set.</summary>
public sealed class ServiceStartRefusedException(string message) : Exception(message);

/// <summary>How an ending of every other process went: how many it signalled, and how many still ran afterwards (-1: none could be ended here).</summary>
public readonly record struct LeftoverEnding(int Signalled, int Survivors);

/// <summary>Ends what compiles left running in the service's container.</summary>
public static class LeftoverProcesses
{
    /// <summary>How long the ending keeps killing and looking before it says something survived.</summary>
    public static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    /// <summary>The exit code of a service that stopped itself because what a compile left could not be ended.</summary>
    public const int FailedClosedExitCode = 70;

    /// <summary>
    /// Whether every other process this one can see may be ended: on Linux, and only as the only
    /// program of a container — this process is process 1, or process 1 is its parent (the init the
    /// overlay gives it). Anywhere else, ending every other process would end whatever else this
    /// account runs.
    /// </summary>
    public static bool CanEndHere() =>
        OperatingSystem.IsLinux() && (Environment.ProcessId == 1 || ProcessSignals.ParentOf(Environment.ProcessId) == 1);

    /// <summary>
    /// Kills every process this one can see but itself and process 1, and keeps doing so until
    /// <c>/proc</c> shows none still running, or <see cref="Bound"/> has passed. In the service's
    /// container every such process is one a compile started (the service is its only program
    /// besides its init; the container's process namespace hides everything else, and its one
    /// account may signal only its own processes).
    /// </summary>
    /// <remarks>
    /// Taken as given: no compile is running. The kill is <c>kill(-1, SIGKILL)</c>, which the kernel
    /// carries out against every process at once while none can fork: a tree that forks as fast as
    /// it can is ended whole, which no listing followed by kills one by one can promise. What is
    /// counted afterwards is what still runs — a killed process stays listed as a zombie until the
    /// init reaps it, and runs nothing.
    /// </remarks>
    public static LeftoverEnding EndAll()
    {
        if (!CanEndHere())
        {
            return new LeftoverEnding(0, -1);
        }

        var signalled = new HashSet<int>();
        var deadline = DateTime.UtcNow + Bound;
        while (true)
        {
            var alive = ProcessSignals.OthersAlive();
            if (alive.Count == 0)
            {
                return new LeftoverEnding(signalled.Count, 0);
            }

            if (DateTime.UtcNow >= deadline)
            {
                return new LeftoverEnding(signalled.Count, alive.Count);
            }

            signalled.UnionWith(alive);
            ProcessSignals.KillEveryOther();
            Thread.Sleep(10);
        }
    }

    /// <summary>
    /// Ends this service at once, after saying why on its standard error: nothing more is read,
    /// moved or deleted, no other request is answered, and the container's init, whose one program
    /// this is, ends with it — taking every process of the container along. The overlay restarts it.
    /// </summary>
    public static void FailClosed(string message)
    {
        try
        {
            Console.Error.WriteLine("silexgis therion service: " + message);
            Console.Error.Flush();
        }
        finally
        {
            ProcessSignals.ExitNow(FailedClosedExitCode);
        }
    }
}
