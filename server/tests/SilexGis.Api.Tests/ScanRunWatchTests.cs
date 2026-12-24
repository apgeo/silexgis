// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using SilexGis.Infrastructure.Scans;

namespace SilexGis.Api.Tests;

/// <summary>
/// What a wait for a scan worker makes of a database that does not answer: hours of a worker's time
/// are not given up because the database was restarted in the middle of them.
/// </summary>
public sealed class ScanRunWatchTests
{
    private static readonly ScanRun Run = new(Guid.CreateVersion7(), JobId: 1, Claim: 1);

    // The service is not reached: every case brings the question that is asked itself.
    private readonly ScanRunWatch watch = new(steps: null!, Run, TimeProvider.System, NullLogger.Instance);

    [Fact]
    public async Task A_database_out_of_reach_for_the_moment_does_not_end_the_wait() =>
        await Should.NotThrowAsync(watch.ToleratingAsync(_ => throw new TimeoutException(), CancellationToken.None));

    [Fact]
    public async Task A_job_that_is_anothers_ends_it() =>
        await Should.ThrowAsync<ScanRunTakenOverException>(
            watch.ToleratingAsync(_ => throw new ScanRunTakenOverException(Run), CancellationToken.None));

    [Fact]
    public async Task A_stop_somebody_asked_for_ends_it() =>
        await Should.ThrowAsync<ScanRunStoppedException>(
            watch.ToleratingAsync(_ => throw new ScanRunStoppedException(Run), CancellationToken.None));

    [Fact]
    public async Task A_defect_ends_it() =>
        await Should.ThrowAsync<InvalidOperationException>(
            watch.ToleratingAsync(_ => throw new InvalidOperationException("a defect"), CancellationToken.None));

    [Fact]
    public async Task The_application_stopping_ends_it()
    {
        using var stopping = new CancellationTokenSource();
        await Should.ThrowAsync<TimeoutException>(watch.ToleratingAsync(
            _ =>
            {
                stopping.Cancel();
                throw new TimeoutException();
            },
            stopping.Token));
    }
}
