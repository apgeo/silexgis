// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.Scans;

/// <summary>
/// What a run looks at, besides the worker's answer, to know whether to go on: whether its job is
/// still this process's. Asked before every step, and while a worker is waited for every couple of
/// seconds. It ends the run by throwing.
/// </summary>
/// <remarks>
/// A wait lasts hours, and the database may be restarted in the middle of one without the worker
/// noticing. While waiting, a question the database does not answer for the moment is therefore
/// asked again later and never ends the run.
/// </remarks>
public sealed class ScanRunWatch(ScanStepRuns steps, ScanRun run, TimeProvider clock, ILogger logger)
{
    /// <summary>How often the database is asked while a worker is waited for, whatever the wait's own rhythm.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    private DateTimeOffset next = DateTimeOffset.MinValue;

    /// <summary>Asked before a step: throws when the run is not to go on.</summary>
    public Task RequireGoingOnAsync(CancellationToken ct) => steps.RequireOursAsync(run, ct);

    /// <summary>Asked on every look of a wait; asks the database only when the interval has passed.</summary>
    public async Task WhileWaitingAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (now < next)
        {
            return;
        }

        next = now + Interval;
        await ToleratingAsync(RequireGoingOnAsync, ct);
    }

    /// <summary>Does something with the database that the wait does not depend on, letting a passing failure pass.</summary>
    public async Task ToleratingAsync(Func<CancellationToken, Task> work, CancellationToken ct)
    {
        try
        {
            await work(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && JobRetry.IsPassing(e))
        {
            logger.LogWarning(e, "Survey upload {UploadId}: the database did not answer while a scan worker was waited for; the wait goes on", run.UploadId);
        }
    }
}
