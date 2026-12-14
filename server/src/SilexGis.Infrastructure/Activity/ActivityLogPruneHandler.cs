// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Activity;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Activity;

/// <summary>
/// Deletes activity-log rows past the time each kind is kept, then what nothing names any more.
/// Idempotent by shape: a second pass over a swept log deletes nothing.
/// </summary>
/// <remarks>
/// The times are read whatever the profile: switching the log off stops it collecting, and what
/// it already holds still goes when its time is up — not at once, which would make "off" a way
/// to lose a year of history by one click on the wrong button.
/// </remarks>
public sealed partial class ActivityLogPruneHandler(
    SilexGisDbContext db,
    IAppSettingsService settings,
    TimeProvider time,
    ILogger<ActivityLogPruneHandler> logger) : IProcessingJobHandler
{
    private const int BatchSize = 5_000;

    public string Kind => ProcessingJobKinds.ActivityLogPrune;

    public bool RetriesPassingFailures => true;

    /// <summary>Which kinds of act each kept-for setting governs.</summary>
    public static IReadOnlyList<(ActivityKind[] Kinds, Func<ActivitySwitchSet, int> Days)> Groups { get; } =
    [
        ([ActivityKind.SignedIn, ActivityKind.SignInFailed, ActivityKind.SignedOut], s => s.KeepSignInsDays),
        ([ActivityKind.Action, ActivityKind.Failed, ActivityKind.Refused, ActivityKind.SensitiveRead, ActivityKind.Search],
            s => s.KeepActionsDays),
        ([ActivityKind.Export], s => s.KeepExportsDays),
        ([ActivityKind.Job], s => s.KeepJobsDays),
        ([ActivityKind.BrowserError], s => s.KeepErrorsDays),
        ([ActivityKind.PageOpened], s => s.KeepPagesDays),
        ([ActivityKind.Visit], s => s.KeepVisitsDays),
    ];

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        var kept = (await settings.GetActivityLogAsync(ct)).Resolved();
        var now = time.GetUtcNow();
        var deleted = 0;
        foreach (var (kinds, days) in Groups)
        {
            var cutoff = now.AddDays(-days(kept));
            var codes = kinds.Select(k => (short)k).ToArray();
            int batch;
            do
            {
                batch = await ActivityLogSql.DeleteActsAsync(db, codes, cutoff, BatchSize, ct);
                deleted += batch;
            }
            while (batch == BatchSize);
        }

        // A sitting is left alone for a day after its last act, well past the half hour in which
        // the writer may still add to it.
        var (sessions, contexts, errors) = await ActivityLogSql.DeleteOrphansAsync(db, now.AddDays(-1), ct);
        LogPruned(logger, deleted, sessions, contexts, errors);
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Activity log pruned: {Acts} acts, {Sessions} sittings, {Contexts} contexts, {Errors} errors")]
    private static partial void LogPruned(ILogger logger, int acts, int sessions, int contexts, int errors);
}
