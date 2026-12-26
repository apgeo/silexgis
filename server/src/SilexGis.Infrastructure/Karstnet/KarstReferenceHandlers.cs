// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;
using Therion.CaveGeometry;

namespace SilexGis.Infrastructure.Karstnet;

/// <summary>
/// Has karstnet measure a survey this installation has just measured itself, and records whether the
/// two agree.
/// </summary>
/// <remarks>
/// The survey's reading never waits for this and never fails because of it: the check runs on a lane
/// of its own afterwards. A check that outlasts the reading it is about, because the survey was read
/// again meanwhile, is dropped: the newer reading queued one of its own.
/// </remarks>
public sealed class KarstReferenceReadingHandler(
    SilexGisDbContext db,
    IFileStore fileStore,
    KarstnetHandoff handoff,
    IOptions<KarstnetOptions> options,
    TimeProvider clock,
    ILogger<KarstReferenceReadingHandler> logger) : IProcessingJobHandler
{
    /// <summary>The worker's step that computes every figure this application computes.</summary>
    public const string Step = "reference-figures";

    public string Kind => ProcessingJobKinds.KarstReferenceReading;

    // Each run replaces the row the last one wrote.
    public bool RetriesPassingFailures => true;

    // A process that died under the job left the survey's positions in the shared directory.
    public Task AbandonedAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        return handoff.DiscardAsync(JobName(job));
    }

    private static string JobName(ProcessingJob job) => $"reference-{job.Id}";

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var payload = JsonSerializer.Deserialize<KarstReferencePayload>(job.Payload, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Empty karst-reference-reading payload.");
        if (!options.Value.Enabled)
        {
            return;
        }

        var ours = await db.SurveyTopologies.AsNoTracking().FirstOrDefaultAsync(t => t.SurveyModelId == payload.SurveyModelId, ct);
        if (ours is null)
        {
            // Deleted, or being read again: there are no figures to check.
            return;
        }

        var file = await SurveyFileReading.MeasuredFileAsync(db, ours, ct);
        if (file is null)
        {
            return;
        }

        var graph = CenterlineGraph.Build(SurveyWallShots.Flagged(await SurveyFileReading.ReadAsync(fileStore, file, ct)));
        var network = KarstNetwork.From(graph);
        if (network is null)
        {
            return;
        }

        SurveyTopologyReference checkedRow;
        try
        {
            var answer = await handoff.RunAsync(
                JobName(job), Step, network, new Dictionary<string, object?>(), progress: null, ct);
            var differences = KarstReferenceComparison.Differences(ours, ReadFigures(answer.Data), SurveyTopologyAnalyzer.HasDirectionOnBinEdge(graph));
            checkedRow = new SurveyTopologyReference
            {
                SurveyModelId = ours.SurveyModelId,
                Outcome = differences.Count == 0 ? KarstReferenceOutcome.Agrees : KarstReferenceOutcome.Differs,
                KarstnetVersion = answer.KarstnetVersion,
                Differences = JsonSerializer.Serialize(differences, JsonSerializerOptions.Web),
                CheckedAt = clock.GetUtcNow().UtcDateTime,
            };
            if (differences.Count > 0)
            {
                // Which figures, never the survey's values: a log is read by people its cave may be closed to.
                logger.LogWarning(
                    "Survey model {SurveyModelId}: {Count} network figures differ from karstnet {Version}: {Figures}",
                    ours.SurveyModelId, differences.Count, answer.KarstnetVersion, string.Join(", ", differences.Select(d => d.Figure)));
            }
        }
        catch (KarstnetException e)
        {
            // Recorded, so that an administrator sees which survey and why; the sweep asks again.
            logger.LogWarning(e, "Survey model {SurveyModelId} could not be checked by karstnet", ours.SurveyModelId);
            checkedRow = new SurveyTopologyReference
            {
                SurveyModelId = ours.SurveyModelId,
                Outcome = KarstReferenceOutcome.Failed,
                KarstnetVersion = handoff.ReadWorker()?.KarstnetVersion ?? "",
                FailureCode = e.Code,
                CheckedAt = clock.GetUtcNow().UtcDateTime,
            };
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Holds the measured row, unchanged, and only while it is still the one that was compared: a new
        // reading deletes it, and either waits here or has already won.
        var held = await db.SurveyTopologies
            .Where(t => t.SurveyModelId == ours.SurveyModelId && t.ComputedAt == ours.ComputedAt)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ComputedAt, t => t.ComputedAt), ct);
        if (held == 0)
        {
            return;
        }

        await db.SurveyTopologyReferences.Where(r => r.SurveyModelId == ours.SurveyModelId).ExecuteDeleteAsync(ct);
        db.SurveyTopologyReferences.Add(checkedRow);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>The worker's grouped figures as one flat list under the names the comparison uses.</summary>
    private static Dictionary<string, double?> ReadFigures(JsonElement data)
    {
        var found = new Dictionary<string, double?>(StringComparer.Ordinal);
        if (data.TryGetProperty("figures", out var figures) && figures.ValueKind == JsonValueKind.Object)
        {
            foreach (var group in figures.EnumerateObject().Where(g => g.Value.ValueKind == JsonValueKind.Object))
            {
                foreach (var figure in group.Value.EnumerateObject())
                {
                    if (figure.Value.ValueKind is JsonValueKind.Number or JsonValueKind.Null)
                    {
                        double? value = figure.Value.ValueKind == JsonValueKind.Null ? null : figure.Value.GetDouble();
                        if (value is { } number && !double.IsFinite(number))
                        {
                            // Read out of a literal too large for a double; it would compare equal to anything.
                            throw new KarstnetException(KarstnetException.Unreadable, "The karstnet worker's answer holds a figure that is no number.");
                        }

                        found[$"{group.Name}.{figure.Name}"] = value;
                    }
                }
            }
        }

        return KarstReferenceComparison.Figures.All(f => found.ContainsKey(f.Figure))
            ? found
            : throw new KarstnetException(KarstnetException.Unreadable, "The karstnet worker's answer lacks a figure.");
    }
}

/// <summary>
/// Queues the check of every measured survey that holds none by the karstnet release the worker runs
/// now: those read before the worker was switched on, every one of them after it was upgraded, and
/// those it could not measure, whose limit or worker an administrator may have changed since.
/// Running it twice queues nothing twice.
/// </summary>
public sealed class KarstReferenceBackfillHandler(
    SilexGisDbContext db, KarstnetHandoff handoff, IOptions<KarstnetOptions> options) : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.KarstReferenceBackfill;

    public bool RetriesPassingFailures => true;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            throw new InvalidOperationException("The karstnet worker is not switched on for this installation.");
        }

        var version = (handoff.ReadWorker() ?? throw new TimeoutException("No karstnet worker is running.")).KarstnetVersion;
        var waiting = (await db.ProcessingJobs.AsNoTracking()
                .Where(j => j.Kind == ProcessingJobKinds.KarstReferenceReading
                    && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))
                .Select(j => j.Payload)
                .ToListAsync(ct))
            .Select(p => JsonSerializer.Deserialize<KarstReferencePayload>(p, JsonSerializerOptions.Web)?.SurveyModelId)
            .ToHashSet();
        var due = await db.SurveyTopologies.AsNoTracking()
            .Where(t => !db.SurveyTopologyReferences.Any(r => r.SurveyModelId == t.SurveyModelId && r.KarstnetVersion == version && r.Outcome != KarstReferenceOutcome.Failed))
            .OrderBy(t => t.ComputedAt)
            .Select(t => t.SurveyModelId)
            .ToListAsync(ct);
        foreach (var id in due.Where(id => !waiting.Contains(id)))
        {
            KarstReferenceQueue.Add(db, id);
        }

        await db.SaveChangesAsync(ct);
    }
}
