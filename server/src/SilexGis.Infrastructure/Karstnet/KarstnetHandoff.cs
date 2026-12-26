// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Scans;

namespace SilexGis.Infrastructure.Karstnet;

/// <summary>What the worker said of itself when it started, and when it was last seen.</summary>
public sealed record KarstnetWorkerState(string Worker, string KarstnetVersion, IReadOnlyList<string> Steps, DateTimeOffset? SeenAt, bool Alive);

/// <summary>The worker's answer to a job it finished.</summary>
public sealed record KarstnetAnswer(string KarstnetVersion, double Seconds, JsonElement Data);

/// <summary>A job the worker did not finish, under a stable code.</summary>
public sealed class KarstnetException(string code, string message) : Exception(message)
{
    public const string Refused = "karstnet.refused";
    public const string Failed = "karstnet.failed";
    public const string TimeLimit = "karstnet.time_limit";
    public const string Unreadable = "karstnet.unreadable";
    public const string TooLarge = "karstnet.too_large";

    /// <summary>The network gives too few points for a line, so there is no figure to read off it.</summary>
    public const string TooFewPoints = "karstnet.too_few_points";

    /// <summary>A leg of no length has no conductance by length.</summary>
    public const string LegWithoutLength = "karstnet.leg_without_length";

    /// <summary>A chosen station is not on a surveyed passage.</summary>
    public const string StationNotInNetwork = "karstnet.station_not_in_network";

    /// <summary>The two chosen stations are in pieces of the survey that do not meet.</summary>
    public const string StationsNotConnected = "karstnet.stations_not_connected";

    /// <summary>The points a figure is read off run flat or the wrong way, so their line has no such figure.</summary>
    public const string NoTrend = "karstnet.no_trend";

    /// <summary>The two chosen stations stand at one point.</summary>
    public const string SamePlace = "karstnet.same_place";

    /// <summary>The network has no more stations than the parts it was to be divided into.</summary>
    public const string TooFewStations = "karstnet.too_few_stations";

    /// <summary>The network does not fall into parts that way.</summary>
    public const string NoSectors = "karstnet.no_sectors";

    /// <summary>The survey file holds no shots at the walls to read a passage's size off.</summary>
    public const string NoWallShots = "karstnet.no_wall_shots";

    /// <summary>There are wall shots, and at no station do they give both a width and a height.</summary>
    public const string NoMeasurableStation = "karstnet.no_measurable_station";

    /// <summary>Too few stations have a measured size to say how size changes along the passages.</summary>
    public const string TooFewSizes = "karstnet.too_few_sizes";

    /// <summary>Enough stations have a measured size, but too few of them lie near enough to each other.</summary>
    public const string SizesTooScattered = "karstnet.sizes_too_scattered";

    /// <summary>Every measured station is as wide, or as high, as every other.</summary>
    public const string SameSizeEverywhere = "karstnet.same_size_everywhere";

    /// <summary>No station without a size is connected to one that has one.</summary>
    public const string NothingToEstimate = "karstnet.nothing_to_estimate";

    public string Code { get; } = code;

    /// <summary>Whether the code says something of the network asked about, rather than of the run: asking again gives the same.</summary>
    public static bool IsAboutTheNetwork(string code) =>
        code is TooFewPoints or NoTrend or LegWithoutLength or StationNotInNetwork or StationsNotConnected or SamePlace
            or TooFewStations or NoSectors or NoWallShots or NoMeasurableStation
            or TooFewSizes or SizesTooScattered or SameSizeEverywhere or NothingToEstimate;
}

/// <summary>
/// The application's side of the directory it shares with the karstnet worker, and the only place it
/// writes or reads there. The worker has no network and no database; the two meet on files.
/// </summary>
/// <remarks>
/// <para>
/// One job is one directory under <c>jobs/</c>: the network and then the request, renamed into place
/// last, from this side; <c>started</c>, <c>progress.json</c> and last of all <c>result.json</c> from the
/// other. The directory is removed as soon as the answer is read or given up on, so that no copy of a
/// survey stays outside the database and its backups.
/// </para>
/// <para>
/// What the worker leaves is not trusted: it runs a dozen third-party packages, and a link it left at a
/// name read here would be followed with the application's rights. Every file goes through
/// <see cref="ScanHandoffFiles"/>, which refuses links and bounds what it reads.
/// </para>
/// </remarks>
public sealed class KarstnetHandoff(IOptions<KarstnetOptions> options, TimeProvider clock, ILogger<KarstnetHandoff> logger)
{
    private const string CapabilitiesFile = "capabilities.json";
    private const string AliveFile = "alive";
    private const string RequestFile = "request.json";
    private const string NetworkFile = "network.json";
    private const string StartedFile = "started";
    private const string ProgressFile = "progress.json";
    private const string CancelFile = "cancel";
    private const string ResultFile = "result.json";
    private const string PartialSuffix = ".part";
    private const int MaxSmallBytes = 64 * 1024;

    // Curves and one value per station of the largest network allowed fit well inside this.
    private const int MaxResultBytes = 64 * 1024 * 1024;

    // The worker touches its sign of life once a minute; three missed ones are a stopped worker.
    private static readonly TimeSpan SignOfLife = TimeSpan.FromMinutes(3);

    /// <summary>How often a job's directory is looked at. Short in tests, which set it.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>How long a called-off job is given to confirm that it stopped.</summary>
    public TimeSpan WithdrawalWait { get; set; } = TimeSpan.FromSeconds(10);

    private string Root { get; } = Path.GetFullPath(options.Value.HandoffRoot, AppContext.BaseDirectory);

    private string Jobs => Path.Combine(Root, "jobs");

    /// <summary>What the worker last announced, or null when none ever started here.</summary>
    public KarstnetWorkerState? ReadWorker()
    {
        if (ScanHandoffFiles.ReadBounded(Root, CapabilitiesFile, MaxSmallBytes) is not { } bytes)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                logger.LogWarning("The karstnet worker's announcement is not an object");
                return null;
            }

            var steps = new List<string>();
            var version = "";
            if (document.RootElement.TryGetProperty("steps", out var announced) && announced.ValueKind == JsonValueKind.Array)
            {
                foreach (var step in announced.EnumerateArray())
                {
                    if (Text(step, "id") is { } id)
                    {
                        steps.Add(id);
                        version = Text(step, "version") ?? version;
                    }
                }
            }

            var alive = new FileInfo(Path.Combine(Root, AliveFile));
            DateTimeOffset? seen = alive.Exists ? new DateTimeOffset(alive.LastWriteTimeUtc, TimeSpan.Zero) : null;
            return new KarstnetWorkerState(
                Text(document.RootElement, "worker") ?? "", version, steps, seen,
                seen is { } at && clock.GetUtcNow() - at < SignOfLife);
        }
        catch (JsonException e)
        {
            logger.LogWarning(e, "The karstnet worker's announcement could not be read");
            return null;
        }
    }

    /// <summary>Whether a worker is there to take a job.</summary>
    public bool WorkerAlive => ReadWorker() is { Alive: true };

    /// <summary>Removes what an attempt nobody will finish left behind, stopping the worker if it is on it.</summary>
    public Task DiscardAsync(string jobName) => ClearAsync(Path.Combine(Jobs, jobName));

    /// <summary>
    /// Removes every job's directory. For an installation whose worker was switched off, where nothing
    /// will come back for them.
    /// </summary>
    public void DiscardAll()
    {
        try
        {
            var jobs = new DirectoryInfo(Jobs);
            if (jobs.Exists && jobs.LinkTarget is null)
            {
                foreach (var directory in jobs.GetDirectories())
                {
                    directory.Delete(recursive: directory.LinkTarget is null);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "What the karstnet worker's directory still held could not be removed");
        }
    }

    /// <summary>
    /// Hands one network to the worker, waits for its answer and removes every trace of the job.
    /// </summary>
    /// <param name="jobName">The directory's name; an earlier attempt's directory of the same name is cleared.</param>
    /// <param name="progress">Told how far the worker says it is, when that changes.</param>
    /// <exception cref="TimeoutException">
    /// No worker is running, or none took the job in time. A failure of the surroundings, which the queue tries again.
    /// </exception>
    /// <exception cref="KarstnetException">The worker refused the job, failed at it, ran out of time or answered nonsense.</exception>
    public async Task<KarstnetAnswer> RunAsync(
        string jobName,
        string step,
        KarstNetwork network,
        IReadOnlyDictionary<string, object?> parameters,
        Func<double, string?, CancellationToken, Task>? progress,
        CancellationToken ct)
    {
        if (network.Stations.Count > options.Value.MaxStations)
        {
            throw new KarstnetException(
                KarstnetException.TooLarge, $"The network has {network.Stations.Count} stations; this installation hands over at most {options.Value.MaxStations}.");
        }

        // Asked before the job is written: a worker known to be stopped is not given its pickup time by
        // every job of a long queue in turn.
        if (ReadWorker() is not { Alive: true } worker)
        {
            throw new TimeoutException("No karstnet worker is running.");
        }

        if (!worker.Steps.Contains(step))
        {
            throw new KarstnetException(KarstnetException.Refused, $"The karstnet worker does not run '{step}'; its image is older than this application.");
        }

        Directory.CreateDirectory(Jobs);
        var directory = Path.Combine(Jobs, jobName);
        await ClearAsync(directory);
        Directory.CreateDirectory(directory);
        try
        {
            await using (var file = ScanHandoffFiles.CreateNew(directory, NetworkFile))
            {
                await JsonSerializer.SerializeAsync(file, new { stations = network.Stations, legs = network.Legs }, JsonSerializerOptions.Web, ct);
            }

            await using (var file = ScanHandoffFiles.CreateNew(directory, RequestFile + PartialSuffix))
            {
                await JsonSerializer.SerializeAsync(
                    file,
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["step"] = step,
                        ["parameters"] = parameters,
                        ["timeoutSeconds"] = (int)options.Value.JobTimeout.TotalSeconds,
                    },
                    JsonSerializerOptions.Web,
                    ct);
            }

            File.Move(Path.Combine(directory, RequestFile + PartialSuffix), Path.Combine(directory, RequestFile), overwrite: true);
            return await WaitAsync(directory, progress, ct);
        }
        finally
        {
            // Not under the caller's token: on a stopping host or a cancelled run, this is what tells the
            // worker to stop too.
            await ClearAsync(directory);
        }
    }

    private async Task<KarstnetAnswer> WaitAsync(string directory, Func<double, string?, CancellationToken, Task>? progress, CancellationToken ct)
    {
        var pickupBy = clock.GetUtcNow() + options.Value.PickupWait;
        DateTimeOffset? limit = null;
        (double, string?) last = (-1, null);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(Path.Combine(directory, ResultFile)))
            {
                return ReadResult(directory);
            }

            var now = clock.GetUtcNow();
            if (limit is null && File.Exists(Path.Combine(directory, StartedFile)))
            {
                // The worker holds itself to the same limit; the minute on top lets its own answer win.
                limit = now + options.Value.JobTimeout + TimeSpan.FromMinutes(1);
            }

            if (limit is null && now >= pickupBy)
            {
                throw new TimeoutException("The karstnet worker did not take the job in time.");
            }

            // Killed under the job and not started again: nothing about this network.
            if (limit is not null && !WorkerAlive)
            {
                throw new TimeoutException("The karstnet worker stopped while it had this job.");
            }

            if (now >= limit)
            {
                throw new KarstnetException(KarstnetException.TimeLimit, "The karstnet worker ran past the time one job is allowed.");
            }

            if (progress is not null && ReadProgress(directory) is { } reported && reported != last)
            {
                last = reported;
                await progress(reported.Fraction, reported.Message, ct);
            }

            await Task.Delay(PollInterval, ct);
        }
    }

    private static (double Fraction, string? Message)? ReadProgress(string directory)
    {
        try
        {
            if (ScanHandoffFiles.ReadBounded(directory, ProgressFile, MaxSmallBytes) is not { } bytes)
            {
                return null;
            }

            using var document = JsonDocument.Parse(bytes);
            return document.RootElement.TryGetProperty("fraction", out var f) && f.ValueKind == JsonValueKind.Number
                ? (Math.Clamp(f.GetDouble(), 0, 1), Text(document.RootElement, "message"))
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static KarstnetAnswer ReadResult(string directory)
    {
        if (ScanHandoffFiles.ReadBounded(directory, ResultFile, MaxResultBytes) is not { } bytes)
        {
            throw new KarstnetException(KarstnetException.Unreadable, "The karstnet worker's answer is not a plain file of a sensible size.");
        }

        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            var reason = Text(root, "reason") ?? "";
            return Text(root, "status") switch
            {
                "ok" when root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object =>
                    new KarstnetAnswer(
                        Text(root, "toolVersion") ?? "",
                        root.TryGetProperty("seconds", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : 0,
                        data.Clone()),
                "impossible" when KarstnetException.IsAboutTheNetwork($"karstnet.{reason}") =>
                    throw new KarstnetException($"karstnet.{reason}", "This network cannot be analysed that way."),
                "refused" => throw new KarstnetException(KarstnetException.Refused, $"The karstnet worker refused the job: {reason}"),
                "failed" when reason.Contains("time limit", StringComparison.Ordinal) =>
                    throw new KarstnetException(KarstnetException.TimeLimit, "The karstnet worker ran past the time one job is allowed."),
                "failed" => throw new KarstnetException(KarstnetException.Failed, $"The karstnet worker could not finish: {reason}"),
                // Stopped or restarted under the job: nothing about this network, so the queue may try again.
                "interrupted" or "cancelled" => throw new TimeoutException("The karstnet worker stopped while it had this job."),
                _ => throw new KarstnetException(KarstnetException.Unreadable, "The karstnet worker's answer has no status this application knows."),
            };
        }
        catch (JsonException)
        {
            throw new KarstnetException(KarstnetException.Unreadable, "The karstnet worker's answer is not JSON.");
        }
    }

    /// <summary>Calls a job off where the worker may still be on it, and removes its directory.</summary>
    private async Task ClearAsync(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            if (new DirectoryInfo(directory).LinkTarget is null
                && File.Exists(Path.Combine(directory, StartedFile))
                && !File.Exists(Path.Combine(directory, ResultFile)))
            {
                if (!File.Exists(Path.Combine(directory, CancelFile)))
                {
                    await ScanHandoffFiles.CreateNew(directory, CancelFile).DisposeAsync();
                }

                var until = clock.GetUtcNow() + WithdrawalWait;
                while (clock.GetUtcNow() < until && !File.Exists(Path.Combine(directory, ResultFile)))
                {
                    await Task.Delay(PollInterval);
                }
            }

            Directory.Delete(directory, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "The karstnet job directory {Directory} could not be removed", directory);
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
