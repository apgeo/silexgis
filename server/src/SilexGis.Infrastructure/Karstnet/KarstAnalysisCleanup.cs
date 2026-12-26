// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Karstnet;

/// <summary>Ends the analyses nothing will ever finish, which would otherwise be shown as waiting for good.</summary>
public static class KarstAnalysisCleanup
{
    /// <summary>With the worker switched off nothing runs what was asked for before; it can be asked for again.</summary>
    public static Task<int> CloseUnfinishedAsync(SilexGisDbContext db, DateTime now, CancellationToken ct) =>
        FailAsync(Unfinished(db), KarstAnalysisRunHandler.NoWorkerCode, now, ct);

    /// <summary>
    /// A run whose job has ended and could not write so on its analysis, the database having gone at that
    /// moment. The analysis is written before the job ends, so one that is still open then is stranded.
    /// </summary>
    public static Task<int> CloseStrandedAsync(SilexGisDbContext db, DateTime now, CancellationToken ct) =>
        FailAsync(
            Unfinished(db).Where(a => db.ProcessingJobs.Any(j => j.Id == a.ProcessingJobId
                && (j.Status == ProcessingJobStatus.Failed || j.Status == ProcessingJobStatus.Succeeded))),
            KarstAnalysisRunHandler.FailedCode, now, ct);

    private static IQueryable<KarstAnalysis> Unfinished(SilexGisDbContext db) =>
        db.KarstAnalyses.Where(a => a.Status == KarstAnalysisStatus.Queued || a.Status == KarstAnalysisStatus.Running);

    private static Task<int> FailAsync(IQueryable<KarstAnalysis> rows, string code, DateTime now, CancellationToken ct) =>
        rows.ExecuteUpdateAsync(
            s => s.SetProperty(a => a.Status, KarstAnalysisStatus.Failed)
                .SetProperty(a => a.FailureCode, code)
                .SetProperty(a => a.ComputedAt, now),
            ct);
}
