// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.Scans;

/// <summary>
/// The worker for the runs of scans. It runs on every installation: one without a program to tile
/// clouds with still reads what an uploaded cloud holds, and that is this lane's work as well.
/// </summary>
/// <remarks>
/// On its own lane a scan waits behind other scans and behind nothing else. A run holds this worker
/// while a container outside the application tiles or registers, for minutes to hours; sharing a
/// lane with terrain builds made each wait for the other though neither uses what the other does.
/// </remarks>
public sealed class ScanJobWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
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
