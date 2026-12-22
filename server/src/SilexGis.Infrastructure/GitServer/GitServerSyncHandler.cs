// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// The reconciliation of the git server with what SilexGIS says: its inventory, its accounts, its
/// repositories and who may reach them. Nothing queues it yet, and a job of its kind ends having
/// done nothing.
/// </summary>
public sealed class GitServerSyncHandler : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.GitServerSync;

    public Task ExecuteAsync(ProcessingJob job, CancellationToken ct) => Task.CompletedTask;
}
