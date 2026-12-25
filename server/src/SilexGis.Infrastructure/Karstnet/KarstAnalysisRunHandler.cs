// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;
using Therion.Cave3D;
using Therion.CaveGeometry;

namespace SilexGis.Infrastructure.Karstnet;

/// <summary>Payload contract of <see cref="ProcessingJobKinds.KarstAnalysisRun"/> jobs.</summary>
public sealed record KarstAnalysisPayload(Guid KarstAnalysisId);

/// <summary>Runs one analysis somebody asked for, and writes what came of it on its row.</summary>
/// <remarks>
/// A row that goes away while its run is on, because it was deleted or because the survey was read
/// again, stops the run: the row is looked at every couple of seconds, and the worker is told to stop
/// by the removal of its job.
/// </remarks>
public sealed class KarstAnalysisRunHandler(
    SilexGisDbContext db,
    IFileStore fileStore,
    KarstnetHandoff handoff,
    IServiceScopeFactory scopes,
    IOptions<KarstnetOptions> options,
    TimeProvider clock,
    ILogger<KarstAnalysisRunHandler> logger) : IProcessingJobHandler
{
    /// <summary>The run was given up by the queue, or ended in a way nothing here has a name for.</summary>
    public const string FailedCode = "karstnet.failed";

    /// <summary>No worker was there to take it, however often the queue tried.</summary>
    public const string NoWorkerCode = "karstnet.no_worker";

    private static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(2);

    public string Kind => ProcessingJobKinds.KarstAnalysisRun;

    // A second attempt starts over and writes the same row.
    public bool RetriesPassingFailures => true;

    private static string JobName(ProcessingJob job) => $"analysis-{job.Id}";

    public async Task AbandonedAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        await handoff.DiscardAsync(JobName(job));
        if (AbandonedJob.PayloadOf<KarstAnalysisPayload>(job) is { } payload)
        {
            await FailAsync(payload.KarstAnalysisId, FailedCode, ct);
        }
    }

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var payload = JsonSerializer.Deserialize<KarstAnalysisPayload>(job.Payload, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Empty karst-analysis-run payload.");
        var row = await db.KarstAnalyses.AsNoTracking().FirstOrDefaultAsync(a => a.Id == payload.KarstAnalysisId, ct);
        if (row is not { Status: KarstAnalysisStatus.Queued or KarstAnalysisStatus.Running })
        {
            // Called off before it ran, or ended without this delivery of the job: whoever asked has
            // nothing new to be told.
            job.RequestedBy = null;
            return;
        }

        await db.KarstAnalyses.Where(a => a.Id == row.Id).ExecuteUpdateAsync(
            s => s.SetProperty(a => a.Status, KarstAnalysisStatus.Running).SetProperty(a => a.ProcessingJobId, job.Id), ct);

        using var gone = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watch = WatchAsync(row.Id, gone);
        try
        {
            var (answer, numbers) = await RunAsync(job, row, gone.Token);
            var result = ReadResult(answer.Data);
            var elements = KarstAnalysisKinds.HasElements(row.Kind) ? KarstElementsReading.Read(row.Kind, answer.Data, numbers) : null;
            await db.KarstAnalyses.Where(a => a.Id == row.Id).ExecuteUpdateAsync(
                s => s.SetProperty(a => a.Status, KarstAnalysisStatus.Ready)
                    .SetProperty(a => a.Result, result)
                    .SetProperty(a => a.Elements, elements)
                    .SetProperty(a => a.FailureCode, (string?)null)
                    .SetProperty(a => a.KarstnetVersion, answer.KarstnetVersion)
                    .SetProperty(a => a.ComputedAt, clock.GetUtcNow().UtcDateTime),
                ct);
        }
        catch (OperationCanceledException) when (gone.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // Nothing came of it, so there is no result to announce.
            job.RequestedBy = null;
            logger.LogInformation("Karst analysis {KarstAnalysisId} was called off", row.Id);
        }
        catch (KarstnetException e) when (KarstnetException.IsAboutTheNetwork(e.Code))
        {
            // The run did what it should; this network has no such figure. The page says why, where the
            // notice of a finished job would promise a result.
            job.RequestedBy = null;
            await FailAsync(row.Id, e.Code, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            if (JobRetry.WillBeRetried(job, e, ct))
            {
                await db.KarstAnalyses.Where(a => a.Id == row.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, KarstAnalysisStatus.Queued), ct);
            }
            else
            {
                await FailAsync(row.Id, e is KarstnetException known ? known.Code : e is TimeoutException ? NoWorkerCode : FailedCode, ct);
            }

            throw;
        }
        finally
        {
            await gone.CancelAsync();
            await watch;
        }
    }

    /// <summary>The worker's answer, and for each station handed over the number the survey file gives it.</summary>
    private async Task<(KarstnetAnswer Answer, IReadOnlyList<long> Numbers)> RunAsync(ProcessingJob job, KarstAnalysis row, CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            throw new KarstnetException(KarstnetException.Refused, "The karstnet worker is not switched on for this installation.");
        }

        var parameters = KarstAnalysisParameters.Deserialize(row.Parameters);
        var measured = await db.SurveyTopologies.AsNoTracking().FirstOrDefaultAsync(t => t.SurveyModelId == row.SurveyModelId, ct)
            ?? throw new InvalidOperationException("The survey this analysis is about has no measured network.");
        var file = await SurveyFileReading.MeasuredFileAsync(db, measured, ct)
            ?? throw new InvalidOperationException("The survey this analysis is about has no file.");
        var model = SurveyWallShots.Flagged(await SurveyFileReading.ReadAsync(fileStore, file, ct));
        var graph = CenterlineGraph.Build(model);
        var network = KarstNetwork.From(graph)
            ?? throw new KarstnetException(KarstnetException.TooFewPoints, "The survey has no passage network.");

        var sent = new Dictionary<string, object?>();
        void Send(string name, object? value)
        {
            if (value is not null)
            {
                sent[name] = value;
            }
        }

        Send("seed", parameters.Seed);
        Send("maxRadius", parameters.MaxRadius);
        Send("walks", parameters.Walks);
        Send("pairs", parameters.Pairs);
        Send("conductance", parameters.Conductance);
        Send("sectors", parameters.Sectors);
        Send("joinWithinM", parameters.JoinWithinM);
        if (row.Kind == KarstAnalysisKinds.RandomWalkDimension)
        {
            Send("maxSteps", KarstAnalysisRules.MaxWalkSteps);
        }

        if (KarstAnalysisKinds.NeedsWallShots(row.Kind))
        {
            Send("wallShots", network.WallShots(model));
        }

        if (parameters is { FromStation: { } from, ToStation: { } to })
        {
            var start = await StationAsync(row.SurveyModelId, from, model, network, ct);
            var end = await StationAsync(row.SurveyModelId, to, model, network, ct);
            if (start == end)
            {
                throw new KarstnetException(KarstnetException.SamePlace, "The two chosen stations stand at one point.");
            }

            Send("from", start);
            Send("to", end);
        }

        return (
            await handoff.RunAsync(JobName(job), row.Kind, network, sent, progress: null, ct),
            StoredNumbers(model, network));
    }

    /// <summary>
    /// The number each station of the network is stored under. An unnamed point can stand exactly where a
    /// station does and come before it in the file: the network then keeps the point, and only the station
    /// is stored.
    /// </summary>
    private static List<long> StoredNumbers(CaveModel model, KarstNetwork network)
    {
        var unnamed = SurveyWallShots.AnonymousPointIds(model);
        var named = new Dictionary<CaveVector3, long>(model.Stations.Count);
        foreach (var station in model.Stations.Where(s => !unnamed.Contains(s.Id)))
        {
            named.TryAdd(station.Position, station.Id);
        }

        return [.. network.SourceStations.Select(s => model.Stations[s]).Select(s => named.GetValueOrDefault(s.Position, s.Id))];
    }

    /// <summary>
    /// Where a station, by its stored name, is in the network handed over. Through the number the file
    /// wrote it at and then its position, and not by name: the file names stations within their own
    /// survey, and where several stand at one point the network keeps one of them.
    /// </summary>
    private async Task<int> StationAsync(Guid surveyModelId, string name, CaveModel model, KarstNetwork network, CancellationToken ct)
    {
        var fileId = await db.SurveyStations.AsNoTracking()
            .Where(s => s.SurveyModelId == surveyModelId && s.Name == name)
            .Select(s => (long?)s.FileStationId)
            .FirstOrDefaultAsync(ct);
        if (fileId is not null && model.Stations.FirstOrDefault(s => s.Id == fileId) is { } station)
        {
            for (var i = 0; i < network.SourceStations.Count; i++)
            {
                if (model.Stations[network.SourceStations[i]].Position == station.Position)
                {
                    return i;
                }
            }
        }

        throw new KarstnetException(KarstnetException.StationNotInNetwork, "A chosen station is not on a surveyed passage.");
    }

    /// <summary>The overall figures, as they are stored.</summary>
    private static string ReadResult(JsonElement data)
    {
        try
        {
            if (data.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Number
                && data.Deserialize<KarstAnalysisResult>(JsonSerializerOptions.Web) is { } result)
            {
                return JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
            }
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            // Said below, as for an answer without a figure. The second is a number without bound, which cannot be written down.
        }

        throw new KarstnetException(KarstnetException.Unreadable, "The karstnet worker's answer is not an analysis.");
    }

    private Task FailAsync(Guid id, string code, CancellationToken ct) =>
        db.KarstAnalyses
            .Where(a => a.Id == id && a.Status != KarstAnalysisStatus.Ready)
            .ExecuteUpdateAsync(
                s => s.SetProperty(a => a.Status, KarstAnalysisStatus.Failed)
                    .SetProperty(a => a.FailureCode, code)
                    .SetProperty(a => a.ComputedAt, clock.GetUtcNow().UtcDateTime),
                ct);

    /// <summary>Cancels <paramref name="gone"/> once the row is no longer there. On a context of its own, beside the run's.</summary>
    private async Task WatchAsync(Guid id, CancellationTokenSource gone)
    {
        var token = gone.Token;
        try
        {
            while (true)
            {
                await Task.Delay(WatchInterval, clock, token);
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var own = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
                    if (!await own.KarstAnalyses.AnyAsync(a => a.Id == id, token))
                    {
                        await gone.CancelAsync();
                        return;
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // A look that failed says nothing about the row; the next one asks again.
                    logger.LogDebug(e, "Could not look whether karst analysis {KarstAnalysisId} is still wanted", id);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The run ended first.
        }
    }
}
