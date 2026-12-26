// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Scans;

/// <summary>
/// A worker for the runs of scans. It runs on every installation: one without a program to tile
/// clouds with still reads what an uploaded cloud holds, and that is this lane's work as well.
/// </summary>
/// <remarks>
/// <para>
/// On its own lane a scan waits behind other scans and behind nothing else. A run holds this worker
/// while a container outside the application tiles or registers, for minutes to hours; sharing a
/// lane with terrain builds made each wait for the other though neither uses what the other does.
/// </para>
/// <para>
/// There are always as many of these as scans may ever be processed at once, and the claim decides
/// how many of them have something to do: <see cref="ScanOptions.RunsAtOnce"/>, and besides that the
/// runs a restart cut short. When the setting is lowered from two to one, both runs that were under
/// way go on, because each has a step with a worker that the other may be waiting for.
/// </para>
/// </remarks>
public sealed class ScanJobWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    IOptions<ScanOptions> options,
    ILogger<ScanJobWorker> logger)
    : ProcessingJobWorkerBase(JobLane.Scans, scopeFactory, configuration, logger)
{
    /// <summary>
    /// A run that loses its application is taken up where it was, so losing it says nothing about
    /// the scan: over a run of a day the application may well be updated more often than the few
    /// times another job is allowed. A step that takes its worker down has a bound of its own.
    /// </summary>
    public const int LostRunnersAllowed = 10;

    protected override int MaxLostRunners => LostRunnersAllowed;

    /// <summary>
    /// Never less often than the default, however the queue is set. A run that lost its application is
    /// counted as under way until a sweep takes it back, and an application that is back before the
    /// run's lease is out finds nothing to take back at its start: swept only then, the run would stay
    /// lost and every other scan would wait for it.
    /// </summary>
    protected override TimeSpan? SweepInterval
    {
        get
        {
            var atLeast = TimeSpan.FromSeconds(JobQueueOptions.DefaultSweepSeconds);
            return base.SweepInterval is { } set && set < atLeast ? set : atLeast;
        }
    }

    protected override Task<long?> ClaimNextAsync(SilexGisDbContext db, TimeSpan lease, CancellationToken ct) =>
        ScanRunsSql.ClaimNextAsync(db, options.Value.RunsAtOnce, lease, ct);

    protected override async Task AfterSweepAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ScanStepRuns>().SweepAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // What is left over is looked for again on the next pass, and the scans that wait are
            // not kept waiting by it.
            logger.LogWarning(e, "What ended scan runs left behind could not be cleared up this time");
        }
    }
}
