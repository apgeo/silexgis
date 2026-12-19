// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>The compiler service could not be reached, or said it cannot compile: a fact about the installation, not the survey.</summary>
public sealed class SurveyCompilerUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The words the application and the compiler service exchange.</summary>
public static class SurveyCompilerServiceProtocol
{
    /// <summary>Where a project is sent to be compiled; answers a tar of the log and the outputs.</summary>
    public const string CompilePath = "compile";

    /// <summary>Where the service says whether it can compile and with which Therion.</summary>
    public const string VersionPath = "version";

    /// <summary>
    /// The container's health check: the one route answered without the shared secret, and it
    /// answers an empty 200 — nothing about the compiler, its confinement or its runs.
    /// </summary>
    public const string HealthPath = "health";

    /// <summary>The header every request to the service carries the shared secret in (<see cref="SurveyCompilerOptions.ServiceSecret"/>).</summary>
    public const string SecretHeader = "X-SilexGIS-Service-Secret";

    /// <summary>The member of a timeout's refusal carrying what the launcher measured of the compile until it was stopped.</summary>
    public const string ResourcesMember = "resources";

    /// <summary>The refusal of a request without the shared secret, with a wrong one, or of a path-mode call to a service that has none.</summary>
    public const string UnauthorizedCode = "therion_service.unauthorized";

    /// <summary>
    /// Whether <paramref name="given"/> is <paramref name="secret"/>, compared in constant time: both
    /// are hashed first, so neither the comparison nor its length tells a caller how much of a guess
    /// was right. An empty secret matches nothing.
    /// </summary>
    public static bool SecretMatches(string? given, string secret)
    {
        if (string.IsNullOrEmpty(secret) || given is null)
        {
            return false;
        }

        var expected = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret));
        var offered = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(given));
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expected, offered);
    }

    /// <summary>The entry of the answer's tar that says how the compile ended; always the first.</summary>
    public const string ManifestName = "result.json";

    /// <summary>The query parameter naming the configuration file inside the project.</summary>
    public const string ConfigParameter = "config";

    /// <summary>The query parameter carrying the caller's time limit, in seconds.</summary>
    public const string TimeoutParameter = "timeoutSeconds";

    /// <summary>
    /// The query parameter carrying the time the compile's tools stamp their outputs with, in Unix
    /// seconds. Required: the service never puts a clock of its own in its place.
    /// </summary>
    public const string EpochParameter = "sourceDateEpoch";

    /// <summary>The code of the refusal of a compile whose time is missing or out of bounds: a defect of the caller, never of the survey.</summary>
    public const string EpochInvalidCode = "therion_service.epoch_invalid";

    /// <summary>Where a project the application made in the shared volume is compiled in place; no body.</summary>
    public const string CompilePathPath = "compile-path";

    /// <summary>Where the application asks that nothing of a path-mode run still runs and that its project is gone.</summary>
    public const string CompilePathEndPath = "compile-path/end";

    /// <summary>The query parameter naming a path-mode run: 32 lower-case hexadecimal digits.</summary>
    public const string RunParameter = "run";

    /// <summary>The folder of the work directory tar-mode runs are unpacked into, one directory each.</summary>
    public const string TarFolder = "tar";

    /// <summary>The folder of the work directory holding one directory per path-mode run.</summary>
    public const string PathFolder = "path";

    /// <summary>The folder of a path-mode run the application writes the project into, and the compile writes in.</summary>
    public const string ProjectFolder = "project";

    /// <summary>The folder of a path-mode run the service puts its answer into, once the compile is settled: out of any compile's reach.</summary>
    public const string AnswerFolder = "answer";

    /// <summary>The folder of the answer the outputs are moved into, at their names relative to the project.</summary>
    public const string AnswerFilesFolder = "files";

    /// <summary>The file at the top of the work directory holding the volume's id, written once.</summary>
    public const string VolumeIdFile = ".volume-id";

    /// <summary>The refusal of a path-mode compile by a service that does not offer path mode.</summary>
    public const string PathModeOffCode = "therion_service.path_mode_off";

    /// <summary>
    /// The refusal of a compile the service ran but could not confirm ended: something it started may
    /// still run in its run directory, which the service keeps as it is.
    /// </summary>
    public const string UnsettledCode = "therion_service.unsettled";

    /// <summary>The refusal of a path-mode request whose run is not 32 lower-case hexadecimal digits.</summary>
    public const string RunInvalidCode = "therion_service.run_invalid";

    /// <summary>The refusal of a path-mode compile for a run another request is already at work on.</summary>
    public const string RunBusyCode = "therion_service.run_busy";

    /// <summary>The refusal of a path-mode compile whose run directory or project is not there, is a link, or was already compiled.</summary>
    public const string RunMissingCode = "therion_service.run_missing";

    /// <summary>The refusal of a compile whose directory grew past what a run may hold while it ran.</summary>
    public const string RunTooLargeCode = "therion_service.run_too_large";

    /// <summary>Whether <paramref name="run"/> is a path-mode run's name: 32 lower-case hexadecimal digits, nothing else.</summary>
    public static bool IsRunName(string? run) =>
        run is { Length: 32 } && run.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
}

/// <summary>How a compile in the service ended, as the manifest of its answer says.</summary>
/// <param name="Succeeded">Whether Therion exited saying the survey compiled.</param>
/// <param name="ExitCode">Therion's exit code, through the sandbox.</param>
/// <param name="OutputFiles">The outputs the log says were written in full, relative to the project.</param>
/// <param name="OutputTail">The end of what Therion printed.</param>
/// <param name="Version">The compiler and its version, such as <c>therion 6.3.4</c>.</param>
/// <param name="IniLinesDropped">The lines of the project's own <c>therion.ini</c> left out before the compile.</param>
/// <param name="Resources">What the service's runner knows of the compile: its time, the limits and what confined it.</param>
/// <param name="Dropped">
/// In path mode, how many outputs the log named that were not moved into the answer: a link, or
/// behind one, not an ordinary file, a name that is not a path inside the project, or too large.
/// </param>
public sealed record SurveyCompilerServiceResult(
    bool Succeeded, int ExitCode, IReadOnlyList<string> OutputFiles, string OutputTail, string? Version, int IniLinesDropped = 0,
    StepResourceSummary? Resources = null, int Dropped = 0);

/// <summary>What the service says about itself. A member an older service does not send reads as null.</summary>
/// <param name="Available">Whether it can compile.</param>
/// <param name="Version">The compiler and its version.</param>
/// <param name="Environment">The fingerprint of the programs its compiles run besides Therion, or null when it does not say.</param>
/// <param name="Confinement">What confines its compiles: <c>landlock</c>, <c>bwrap</c> or <c>none</c>.</param>
/// <param name="LandlockAbi">The Landlock version its compiles are confined at, where it is known.</param>
/// <param name="Scopes">What Landlock fences besides files for its compiles.</param>
/// <param name="Launcher">Whether its compiles are started by a launcher of its own, which measures them.</param>
/// <param name="Slots">How many compiles it honours at once, after holding the setting to what is safe.</param>
/// <param name="IsolatesCompiles">Whether one of its compiles cannot read, write or signal another running beside it.</param>
/// <param name="PathMode">
/// Whether it compiles a project the application made in the volume both share, in place: only when
/// it is configured to, its compiles are confined with Landlock, and what a compile leaves running
/// can be ended before the answer is put together.
/// </param>
/// <param name="VolumeId">The id written once into its work directory, by which the application tells that it sees the same volume.</param>
public sealed record SurveyCompilerServiceStatus(
    bool Available,
    string? Version,
    string? Environment = null,
    string? Confinement = null,
    int? LandlockAbi = null,
    IReadOnlyList<string>? Scopes = null,
    bool? Launcher = null,
    int? Slots = null,
    bool? IsolatesCompiles = null,
    bool? PathMode = null,
    string? VolumeId = null);

/// <summary>What the compiler service last answered when it was asked about itself.</summary>
public enum SurveyCompilerServiceState
{
    /// <summary>It has not been asked yet, or the first question is still under way.</summary>
    NotAsked,

    /// <summary>It answered, and said it can compile.</summary>
    Answered,

    /// <summary>It answered that it cannot compile now.</summary>
    CannotCompile,

    /// <summary>It could not be reached, or answered something that could not be read.</summary>
    Unreachable,

    /// <summary>It refused this application's shared secret.</summary>
    SecretRefused,
}

/// <summary>
/// Compiles uploaded surveys by handing each project to the compiler service, a container of its
/// own beside the application, and unpacking the log and the outputs it answers into the project.
/// </summary>
/// <remarks>
/// <para>
/// Available whenever the installation named a service: whether the service is up is asked when a
/// compile needs it, and a service that does not answer fails that run as "the compiler is not
/// available" — which a <i>Rerun</i> recovers from — rather than letting the run end as if the
/// installation had chosen not to compile. The version shown is the one the service last gave,
/// asked in the background so that showing it never waits on the network, and so is what the
/// service last answered (<see cref="State"/>): the administrators' page says the compiler cannot
/// compile now while the service is down or refuses the secret.
/// </para>
/// <para>
/// Whether its compiles are confined is the service's own word (<see cref="Confined"/>), never a
/// constant: a repository is compiled only by a service that says it confines its compiles, and
/// nothing is compiled by one that has not answered yet — the compile step asks it first.
/// </para>
/// <para>
/// What comes back is read as the work of a program that ran over somebody else's upload: only
/// ordinary files, inside the project, never over a file already there, within the installation's
/// output budget.
/// </para>
/// </remarks>
public sealed class ServiceSurveyCompiler : ISurveyCompiler
{
    /// <summary>Name of the client; registered in <c>DependencyInjection</c>.</summary>
    public const string HttpClientName = "survey-compiler";

    /// <summary>The most entries an answer may hold: a log, a handful of outputs and a shapefile's parts.</summary>
    private const int MaxAnswerEntries = 10_000;

    /// <summary>Time the service may spend past the compile's own limit: waiting its turn, and the transfers.</summary>
    private static readonly TimeSpan Allowance = TimeSpan.FromMinutes(2);

    /// <summary>How long a version answer, or the lack of one, is believed before it is asked again.</summary>
    private static readonly TimeSpan VersionLifetime = TimeSpan.FromMinutes(5);

    /// <summary>How long the service may take to confirm that a path-mode run has ended.</summary>
    private static readonly TimeSpan EndAllowance = TimeSpan.FromSeconds(90);

    /// <summary>How often a path-mode compile's progress file is looked at while its request is open.</summary>
    private static readonly TimeSpan ProgressEvery = TimeSpan.FromSeconds(2);

    private readonly IHttpClientFactory httpClientFactory;
    private readonly SurveyCompilerOptions options;
    private readonly ILogger<ServiceSurveyCompiler> logger;
    private readonly Uri baseAddress;
    private readonly string secret;
    private readonly Lock gate = new();
    private string? version;
    private string? environment;
    private SurveyCompilerServiceStatus? status;
    private SurveyCompilerServiceState state = SurveyCompilerServiceState.NotAsked;
    private DateTimeOffset? stateAt;
    private bool pathMode;
    private DateTimeOffset versionAskedAt = DateTimeOffset.MinValue;
    private Task? asking;

    public ServiceSurveyCompiler(
        IHttpClientFactory httpClientFactory, IOptions<SurveyCompilerOptions> options, ILogger<ServiceSurveyCompiler> logger)
    {
        this.httpClientFactory = httpClientFactory;
        this.options = options.Value;
        this.logger = logger;
        var url = this.options.Url.Trim();
        baseAddress = new Uri(url.EndsWith('/') ? url : url + "/");
        secret = this.options.ServiceSecret?.Trim() ?? "";
        SharedPathRoot = string.IsNullOrWhiteSpace(this.options.SharedWorkDir)
            ? null
            : Path.Combine(Path.GetFullPath(this.options.SharedWorkDir), SurveyCompilerServiceProtocol.PathFolder);
    }

    /// <summary><c>&lt;SharedWorkDir&gt;/path</c>, where path-mode runs lie; null when no directory is shared.</summary>
    public string? SharedPathRoot { get; }

    /// <summary>
    /// Whether projects are made in the shared directory and compiled there in place: a directory
    /// is shared, the service last said it offers path mode, and the volume id it gave is the one
    /// in the shared directory — the two sides see the same volume. Asked with the version.
    /// </summary>
    public bool PathModeInUse
    {
        get
        {
            _ = Version;
            lock (gate)
            {
                return pathMode;
            }
        }
    }

    public string? ProjectPlaceFor(Guid attemptId) =>
        SharedPathRoot is not null && PathModeInUse
            ? Path.Combine(SharedPathRoot, attemptId.ToString("N"), SurveyCompilerServiceProtocol.ProjectFolder)
            : null;

    /// <summary>
    /// Asks the service to make sure nothing of the run still runs and that its project is gone.
    /// True only on its confirmation; a refusal, no answer in time, a service that cannot be
    /// reached or no shared directory at all are false, and the caller then deletes nothing.
    /// </summary>
    /// <remarks>
    /// Asked whenever a directory is shared, whether or not path mode is in use at this moment: the
    /// release needs only the shared directory and the service's route, and the service's answer is
    /// what decides. Path mode is forgotten on any failed call, and a run whose compile failed in
    /// transit is exactly the one whose place has to be given back.
    /// </remarks>
    public async Task<bool> ReleaseProjectPlaceAsync(Guid attemptId, CancellationToken ct)
    {
        if (SharedPathRoot is null)
        {
            return false;
        }

        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(EndAllowance);
            var client = Client();
            client.Timeout = Timeout.InfiniteTimeSpan;
            using var response = await client.PostAsync(
                new Uri(baseAddress, $"{SurveyCompilerServiceProtocol.CompilePathEndPath}?{SurveyCompilerServiceProtocol.RunParameter}={attemptId:N}"),
                null,
                deadline.Token);
            return response.StatusCode == HttpStatusCode.OK;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            logger.LogWarning("The survey compiler service did not confirm that a path-mode run ended: {Reason}", e.Message);
            return false;
        }
    }

    public bool IsAvailable => true;

    /// <summary>
    /// Whether the service's compiles are confined, as it last said: Landlock or bubblewrap around
    /// each compile. Before it has said anything it is taken as confined, and nothing is compiled on
    /// that word: the compile step asks the service first and goes no further until it has answered
    /// (<see cref="State"/>).
    /// </summary>
    public bool Confined => LastStatus is not { } said
        || said.Confinement is ConfinementFacts.Landlock or ConfinementFacts.Bubblewrap;

    /// <summary>What the service last answered when it was asked about itself; asking again in the background when that is old.</summary>
    public SurveyCompilerServiceState State
    {
        get
        {
            _ = Version;
            lock (gate)
            {
                return state;
            }
        }
    }

    /// <summary>When <see cref="State"/> was last answered; null before the first answer.</summary>
    public DateTimeOffset? StateAt
    {
        get
        {
            lock (gate)
            {
                return stateAt;
            }
        }
    }

    public string? Version
    {
        get
        {
            lock (gate)
            {
                if (asking is null && DateTimeOffset.UtcNow - versionAskedAt > VersionLifetime)
                {
                    versionAskedAt = DateTimeOffset.UtcNow;
                    asking = Task.Run(AskVersionAsync);
                }

                return version;
            }
        }
    }

    /// <summary>
    /// The fingerprint of the programs the service's compiles run, as it last said with its version;
    /// null when it said none.
    /// </summary>
    public string? Environment
    {
        get
        {
            _ = Version;
            lock (gate)
            {
                return environment;
            }
        }
    }

    /// <summary>
    /// How many compiles the service honours at once, as it last said: its own setting held to what
    /// it can keep apart. One when it said nothing, could not be reached, or said something out of
    /// bounds — more sent to it than it honours would wait inside it, inside their own deadlines.
    /// </summary>
    public int Slots => LastStatus is { Slots: { } slots } ? Math.Clamp(slots, 1, LocalSurveyCompiler.IsolatedSlots) : 1;

    /// <summary>Whether the service said its compiles cannot reach each other; false when it said nothing.</summary>
    public bool IsolatesCompiles => LastStatus is { IsolatesCompiles: true };

    /// <summary>Whether the service said its compiles go through the launcher, which measures them; false when it said nothing.</summary>
    public bool MeasuresResources => LastStatus is { Launcher: true };

    /// <summary>What confines the service's compiles, as it last said; null when it said nothing.</summary>
    public ConfinementFacts? Confinement => LastStatus is { Confinement: { } mechanism } said
        ? new ConfinementFacts(mechanism, said.LandlockAbi, said.Scopes ?? [])
        : null;

    private SurveyCompilerServiceStatus? LastStatus
    {
        get
        {
            _ = Version;
            lock (gate)
            {
                return status;
            }
        }
    }

    /// <summary>Asks the service which Therion it runs, and remembers the answer.</summary>
    public async Task<SurveyCompilerServiceStatus?> AskVersionAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var client = Client();
            var status = await client.GetFromJsonAsync<SurveyCompilerServiceStatus>(
                new Uri(baseAddress, SurveyCompilerServiceProtocol.VersionPath), JsonSerializerOptions.Web, timeout.Token);
            Remember(
                status is { Available: true } ? status : null,
                status is { Available: true } ? SurveyCompilerServiceState.Answered : SurveyCompilerServiceState.CannotCompile);
            return status;
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            _ = SecretRefused();
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            logger.LogWarning("The survey compiler service at {Url} did not say which Therion it runs: {Reason}", options.Url, e.Message);
            Remember(null, SurveyCompilerServiceState.Unreachable);
            return null;
        }
        finally
        {
            lock (gate)
            {
                asking = null;
            }
        }
    }

    public async Task<SurveyCompileResult> CompileAsync(
        SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
    {
        var project = Path.GetFullPath(request.ProjectDirectory);
        if (RunOfPlace(project) is { } run)
        {
            return await CompilePathAsync(request, run, progress, ct);
        }

        var query = string.Create(
            CultureInfo.InvariantCulture,
            $"{SurveyCompilerServiceProtocol.CompilePath}?{SurveyCompilerServiceProtocol.ConfigParameter}={Uri.EscapeDataString(request.ConfigFileName)}"
            + $"&{SurveyCompilerServiceProtocol.TimeoutParameter}={(long)Math.Ceiling(request.Timeout.TotalSeconds)}");
        if (request.SourceDateEpoch is { } epoch)
        {
            // Without it the service refuses the compile, which is how a caller that forgot it is found.
            query += $"&{SurveyCompilerServiceProtocol.EpochParameter}={epoch.ToString(CultureInfo.InvariantCulture)}";
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(request.Timeout + Allowance);

        // The folders go with the files, empty ones included: the outputs are written into folders
        // the project was built with, and Therion does not make them.
        var files = SurveyProjectTar.FilesUnder(project, SandboxedTherionRunner.ScratchDirectoryName);
        var directories = SurveyProjectTar.DirectoriesUnder(project, SandboxedTherionRunner.ScratchDirectoryName);
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(baseAddress, query))
        {
            Content = new ProjectContent(project, files, directories),
        };

        progress.Report(new SurveyCompileProgress("handed to the compiler service", 5));

        var client = Client();
        client.Timeout = Timeout.InfiniteTimeSpan;

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"The compiler service did not answer within {(request.Timeout + Allowance).TotalSeconds:0} seconds.");
        }
        catch (HttpRequestException e)
        {
            Remember(null, SurveyCompilerServiceState.Unreachable);
            throw new SurveyCompilerUnavailableException($"The survey compiler service at {options.Url} could not be reached.", e);
        }

        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    break;
                case HttpStatusCode.Unauthorized:
                    throw SecretRefused();
                case HttpStatusCode.GatewayTimeout:
                    throw new SurveyCompileTimeoutException(
                        $"Therion did not finish within {request.Timeout.TotalSeconds:0} seconds.", await ProblemResourcesAsync(response, deadline.Token));
                case HttpStatusCode.ServiceUnavailable:
                    Forget();
                    throw new SurveyCompilerUnavailableException($"The survey compiler service at {options.Url} says it cannot compile.");
                case HttpStatusCode.RequestEntityTooLarge when await ProblemCodeAsync(response, deadline.Token) == SurveyCompilerServiceProtocol.RunTooLargeCode:
                    throw new SurveyCompileRunTooLargeException("The compile wrote more than a run may hold and was stopped.");
                case HttpStatusCode.InternalServerError when await ProblemCodeAsync(response, deadline.Token) == SurveyCompilerServiceProtocol.UnsettledCode:
                    throw Unsettled();
                case HttpStatusCode.BadRequest when await ProblemCodeAsync(response, deadline.Token) == SurveyCompilerServiceProtocol.EpochInvalidCode:
                    // Only this application can have sent a request without a usable time: a
                    // defect, which the operator's log names; the step is tried again later.
                    logger.LogError(
                        "The survey compiler service refused a compile's time ({Epoch}); the request carried none it accepts",
                        request.SourceDateEpoch);
                    throw new SurveyCompilerUnavailableException("The survey compiler service refused the compile's time.");
                default:
                    throw new InvalidOperationException(
                        $"The survey compiler service answered {(int)response.StatusCode} to a compile.");
            }

            SurveyProjectTarReading reading;
            try
            {
                await using var body = await response.Content.ReadAsStreamAsync(deadline.Token);
                reading = await SurveyProjectTar.ExtractAsync(
                    body, project, options.OutputCap, MaxAnswerEntries, deadline.Token, SurveyCompilerServiceProtocol.ManifestName);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("The compiler service's answer did not arrive in time.");
            }
            catch (Exception e) when (e is SurveyProjectTarException or InvalidDataException or FormatException or EndOfStreamException)
            {
                throw new InvalidOperationException($"The survey compiler service's answer could not be read: {e.Message}", e);
            }

            var result = reading.Manifest is null
                ? null
                : JsonSerializer.Deserialize<SurveyCompilerServiceResult>(reading.Manifest, JsonSerializerOptions.Web);
            if (result is null)
            {
                throw new InvalidOperationException("The survey compiler service's answer said nothing about how the compile ended.");
            }

            if (result.Version is { } said)
            {
                lock (gate)
                {
                    version = said;
                }
            }

            var received = reading.Files.ToHashSet(StringComparer.Ordinal);
            var log = received.Contains(SandboxedTherionRunner.LogFileName)
                ? await UntrustedFiles.ReadHeadAsync(project, Path.Combine(project, SandboxedTherionRunner.LogFileName), LocalSurveyCompiler.MaxLogBytes, ct) ?? ""
                : "";

            // Only outputs that arrived: a file by its own name, a directory output (a shapefile
            // set) by any file under it.
            var outputs = result.OutputFiles
                .Select(SurveyProjectTar.SafeName)
                .OfType<string>()
                .Where(o => received.Contains(o) || received.Any(f => f.StartsWith(o + "/", StringComparison.Ordinal)))
                .ToList();

            progress.Report(new SurveyCompileProgress("answered by the compiler service", 100));
            return new SurveyCompileResult(
                result.Succeeded, result.ExitCode, log, outputs, result.OutputTail ?? "", result.IniLinesDropped, result.Resources);
        }
    }

    /// <summary>A client of the service that carries the shared secret on every request it sends, when one is set.</summary>
    private HttpClient Client()
    {
        var client = httpClientFactory.CreateClient(HttpClientName);
        client.DefaultRequestHeaders.Remove(SurveyCompilerServiceProtocol.SecretHeader);
        if (secret.Length > 0)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation(SurveyCompilerServiceProtocol.SecretHeader, secret);
        }

        return client;
    }

    /// <summary>
    /// What the service's word that it could not confirm a compile ended is here: the same end a
    /// compile on this machine has when its processes could not be confirmed ended, not a defect.
    /// The service keeps its own run directory; nothing of the compile is read.
    /// </summary>
    private static SurveyCompileUnsettledException Unsettled() =>
        new("The survey compiler service could not confirm that everything the compile started has ended; it keeps the compile's directory as it is.");

    /// <summary>
    /// What a refusal of the shared secret is: a fact about the installation — the two sides were
    /// given different secrets, or this one none — that the operator's log names, and that fails the
    /// run as "the compiler is not available" until it is set right.
    /// </summary>
    private SurveyCompilerUnavailableException SecretRefused()
    {
        Remember(null, SurveyCompilerServiceState.SecretRefused);
        logger.LogError(
            "The survey compiler service at {Url} refused this application's secret: set SILEXGIS__SurveyCompiler__ServiceSecret to the same value for the application and the compiler",
            options.Url);
        return new SurveyCompilerUnavailableException($"The survey compiler service at {options.Url} refused this application's secret.");
    }

    /// <summary>Keeps what a service that can compile said about itself, and how it answered; null forgets it all, the slots with it.</summary>
    private void Remember(SurveyCompilerServiceStatus? said, SurveyCompilerServiceState answered)
    {
        var inUse = SharedPathRoot is not null
            && said is { PathMode: true, VolumeId: { } volume }
            && string.Equals(SharedVolumeId(), volume, StringComparison.Ordinal);
        bool changed;
        lock (gate)
        {
            version = said?.Version;
            environment = said?.Environment;
            status = said;
            state = answered;
            stateAt = DateTimeOffset.UtcNow;
            versionAskedAt = DateTimeOffset.UtcNow;
            changed = inUse != pathMode;
            pathMode = inUse;
        }

        if (changed && SharedPathRoot is not null)
        {
            logger.LogInformation(
                inUse
                    ? "Repository builds now write their project into the directory shared with the survey compiler service, which compiles it in place"
                    : "Repository builds send their project to the survey compiler service as a tar: it does not offer path mode now, or does not see the shared directory's volume");
        }
    }

    /// <summary>Marks path mode off until the service is asked again.</summary>
    private void PathModeOff()
    {
        lock (gate)
        {
            pathMode = false;
        }
    }

    /// <summary>The volume id in the shared directory, read as an ordinary file through no link; null when there is none to read.</summary>
    private string? SharedVolumeId()
    {
        var file = Path.Combine(Path.GetDirectoryName(SharedPathRoot!)!, SurveyCompilerServiceProtocol.VolumeIdFile);
        try
        {
            if (UntrustedFiles.IsLink(file))
            {
                return null;
            }

            using var stream = UntrustedFiles.OpenRegularFile(file);
            if (stream is null || stream.Length > 64)
            {
                return null;
            }

            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd().Trim();
            return SurveyCompilerServiceProtocol.IsRunName(text) ? text : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The run whose place <paramref name="project"/> is: <c>&lt;SharedWorkDir&gt;/path/&lt;32 hex&gt;/project</c>;
    /// null for any other directory, which is sent as a tar.
    /// </summary>
    private string? RunOfPlace(string project)
    {
        if (SharedPathRoot is null || Path.GetFileName(project) != SurveyCompilerServiceProtocol.ProjectFolder)
        {
            return null;
        }

        var run = Path.GetDirectoryName(project);
        return run is not null
            && SurveyCompilerServiceProtocol.IsRunName(Path.GetFileName(run))
            && string.Equals(Path.GetDirectoryName(run), SharedPathRoot, StringComparison.Ordinal)
                ? Path.GetFileName(run)
                : null;
    }

    /// <summary>
    /// Path mode: asks the service to compile the run's project in place, and reads the answer
    /// only from the answer folder the service filled once the compile was settled. Nothing under
    /// the project is opened: a compile could have left anything there.
    /// </summary>
    private async Task<SurveyCompileResult> CompilePathAsync(
        SurveyCompileRequest request, string run, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
    {
        var query = string.Create(
            CultureInfo.InvariantCulture,
            $"{SurveyCompilerServiceProtocol.CompilePathPath}?{SurveyCompilerServiceProtocol.RunParameter}={run}"
            + $"&{SurveyCompilerServiceProtocol.ConfigParameter}={Uri.EscapeDataString(request.ConfigFileName)}"
            + $"&{SurveyCompilerServiceProtocol.TimeoutParameter}={(long)Math.Ceiling(request.Timeout.TotalSeconds)}");
        if (request.SourceDateEpoch is { } epoch)
        {
            query += $"&{SurveyCompilerServiceProtocol.EpochParameter}={epoch.ToString(CultureInfo.InvariantCulture)}";
        }

        var directory = Path.Combine(SharedPathRoot!, run);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(request.Timeout + Allowance);
        progress.Report(new SurveyCompileProgress("handed to the compiler service", 5, StepProgressCodes.CompileHandedOver));

        var client = Client();
        client.Timeout = Timeout.InfiniteTimeSpan;
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var watch = WatchProgressAsync(Path.Combine(directory, StepContract.ProgressFile), Guid.ParseExact(run, "N"), progress, watching.Token);
        HttpResponseMessage response;
        try
        {
            response = await client.PostAsync(new Uri(baseAddress, query), null, deadline.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"The compiler service did not answer within {(request.Timeout + Allowance).TotalSeconds:0} seconds.");
        }
        catch (HttpRequestException e)
        {
            Remember(null, SurveyCompilerServiceState.Unreachable);
            throw new SurveyCompilerUnavailableException($"The survey compiler service at {options.Url} could not be reached.", e);
        }
        finally
        {
            await watching.CancelAsync();
            await watch;
        }

        using (response)
        {
            var code = response.StatusCode == HttpStatusCode.OK ? null : await ProblemCodeAsync(response, deadline.Token);
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    break;
                case HttpStatusCode.Unauthorized:
                    throw SecretRefused();
                case HttpStatusCode.GatewayTimeout:
                    throw new SurveyCompileTimeoutException(
                        $"Therion did not finish within {request.Timeout.TotalSeconds:0} seconds.", await ProblemResourcesAsync(response, deadline.Token));
                case HttpStatusCode.ServiceUnavailable:
                    Forget();
                    throw new SurveyCompilerUnavailableException($"The survey compiler service at {options.Url} says it cannot compile.");
                case HttpStatusCode.RequestEntityTooLarge when code == SurveyCompilerServiceProtocol.RunTooLargeCode:
                    throw new SurveyCompileRunTooLargeException("The compile wrote more than a run may hold and was stopped.");
                case HttpStatusCode.InternalServerError when code == SurveyCompilerServiceProtocol.UnsettledCode:
                    throw Unsettled();
                case HttpStatusCode.BadRequest when code == SurveyCompilerServiceProtocol.EpochInvalidCode:
                    logger.LogError(
                        "The survey compiler service refused a compile's time ({Epoch}); the request carried none it accepts",
                        request.SourceDateEpoch);
                    throw new SurveyCompilerUnavailableException("The survey compiler service refused the compile's time.");
                case HttpStatusCode.Conflict or HttpStatusCode.NotFound
                    when code is SurveyCompilerServiceProtocol.PathModeOffCode or SurveyCompilerServiceProtocol.RunBusyCode
                        or SurveyCompilerServiceProtocol.RunMissingCode:
                    // The two sides disagree about path mode: it is off here until the service is
                    // asked again, and the step's next attempt sends its project as a tar.
                    logger.LogWarning("The survey compiler service refused a path-mode compile ({Code}); projects are sent as a tar for now", code);
                    PathModeOff();
                    throw new SurveyCompilerUnavailableException($"The survey compiler service refused a path-mode compile ({code}).");
                default:
                    throw new InvalidOperationException(
                        $"The survey compiler service answered {(int)response.StatusCode} to a compile.");
            }

            SurveyCompilerServiceResult? result;
            try
            {
                result = await response.Content.ReadFromJsonAsync<SurveyCompilerServiceResult>(JsonSerializerOptions.Web, deadline.Token);
            }
            catch (JsonException e)
            {
                throw new InvalidOperationException($"The survey compiler service's answer could not be read: {e.Message}", e);
            }

            if (result is null)
            {
                throw new InvalidOperationException("The survey compiler service's answer said nothing about how the compile ended.");
            }

            if (result.Version is { } said)
            {
                lock (gate)
                {
                    version = said;
                }
            }

            // Only what the service put into the answer folder, out of every compile's reach; read
            // as untrusted all the same, so a defect in the service never becomes a read through a link.
            var answer = Path.Combine(directory, SurveyCompilerServiceProtocol.AnswerFolder);
            var files = Path.Combine(answer, SurveyCompilerServiceProtocol.AnswerFilesFolder);
            var log = await UntrustedFiles.ReadHeadAsync(answer, Path.Combine(answer, SandboxedTherionRunner.LogFileName), LocalSurveyCompiler.MaxLogBytes, ct) ?? "";
            var outputs = result.OutputFiles
                .Select(SurveyProjectTar.SafeName)
                .OfType<string>()
                .Where(o => Answered(files, o))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            progress.Report(new SurveyCompileProgress("answered by the compiler service", 100));
            return new SurveyCompileResult(
                result.Succeeded, result.ExitCode, log, outputs, result.OutputTail ?? "", result.IniLinesDropped, result.Resources, files);
        }
    }

    /// <summary>Whether an output the answer names is under the answer's files as an ordinary file, or a folder, reached through no link.</summary>
    private static bool Answered(string files, string output)
    {
        var full = Path.Combine([files, .. output.Split('/')]);
        if (!UntrustedFiles.EntryExists(full) || UntrustedFiles.LinkOnTheWay(files, full))
        {
            return false;
        }

        if (Directory.Exists(full))
        {
            return true;
        }

        using var opened = UntrustedFiles.OpenRegularFile(full);
        return opened is not null;
    }

    /// <summary>Reports what the service's progress file says, every two seconds, until stopped.</summary>
    private static async Task WatchProgressAsync(string path, Guid run, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
    {
        StepProgress? last = null;
        try
        {
            while (true)
            {
                await Task.Delay(ProgressEvery, ct);
                if (StepFolders.ReadProgress(path, run) is { } now && now != last)
                {
                    last = now;
                    progress.Report(new SurveyCompileProgress(
                        now.Message ?? "compiling", (int)Math.Round(Math.Clamp(now.Fraction ?? 0, 0, 1) * 100), now.Code));
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Forgets what the service said, after it answered that it cannot compile now.</summary>
    private void Forget() => Remember(null, SurveyCompilerServiceState.CannotCompile);

    /// <summary>The <c>code</c> of a Problem Details answer, or null when it has none or is not one.</summary>
    /// <summary>
    /// What the service measured of a compile it stopped for its time, from its refusal; null when it
    /// sent nothing readable. Read as the figures of a compile's 200 answer are: the service's word.
    /// </summary>
    private static async Task<StepResourceSummary?> ProblemResourcesAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return problem.RootElement.ValueKind == JsonValueKind.Object
                && problem.RootElement.TryGetProperty(SurveyCompilerServiceProtocol.ResourcesMember, out var resources)
                && resources.ValueKind == JsonValueKind.Object
                ? resources.Deserialize<StepResourceSummary>(JsonSerializerOptions.Web)
                : null;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return problem.RootElement.ValueKind == JsonValueKind.Object
                && problem.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
                ? code.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A project's folders and files, written as a tar straight onto the request as it is sent.</summary>
    private sealed class ProjectContent : HttpContent
    {
        private readonly string root;
        private readonly IReadOnlyList<string> files;
        private readonly IReadOnlyList<string> directories;

        public ProjectContent(string root, IReadOnlyList<string> files, IReadOnlyList<string> directories)
        {
            this.root = root;
            this.files = files;
            this.directories = directories;
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(SurveyProjectTar.MediaType);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            SurveyProjectTar.WriteAsync(stream, root, files, cancellationToken, directories: directories);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
