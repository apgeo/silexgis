// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.Scans;

/// <summary>
/// What a run looks at, besides the worker's answer, to know whether to go on: whether its job is
/// still this process's, and whether somebody asked for it to stop. Asked before every step, and
/// every couple of seconds while a worker is waited for or a step's inputs are copied to it. It ends
/// the run by throwing: <see cref="ScanRunTakenOverException"/> or <see cref="ScanRunStoppedException"/>.
/// </summary>
/// <remarks>
/// <para>
/// A wait lasts hours, and the database may be restarted in the middle of one without the worker
/// noticing. While waiting, a question the database does not answer for the moment is therefore
/// asked again later and never ends the run.
/// </para>
/// <para>
/// A stop is not looked at once a worker has answered that its step is done: the step is stored and
/// closed first, and the run stops before the next one. Hours of work that are finished are kept.
/// </para>
/// </remarks>
public sealed class ScanRunWatch(ScanStepRuns steps, ScanRun run, TimeProvider clock, ILogger logger)
{
    /// <summary>How often the database is asked while a worker is waited for, whatever the wait's own rhythm.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    private DateTimeOffset next = DateTimeOffset.MinValue;

    /// <summary>Asked where a stop costs nothing that is finished, before a step above all: throws when the run is not to go on.</summary>
    public Task RequireGoingOnAsync(CancellationToken ct) => steps.RequireGoingOnAsync(run, ct);

    /// <summary>Asked where the work in hand is finished whether or not a stop was asked for: throws when the run is another's.</summary>
    public Task RequireOursAsync(CancellationToken ct) => steps.RequireOursAsync(run, ct);

    /// <summary>Asked on every look of a wait and between two files copied; asks the database only when the interval has passed.</summary>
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
