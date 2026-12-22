// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// The sweep of git tokens: per account, the tokens on the server against the rows. Nothing queues
/// it yet, and a job of its kind ends having done nothing.
/// </summary>
public sealed class GitTokenSweepHandler : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.GitTokenSweep;

    public Task ExecuteAsync(ProcessingJob job, CancellationToken ct) => Task.CompletedTask;
}
