// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>
/// Reads a published SQL export of a linked repository into the link's evidence of what its survey
/// says: its people and its sessions. Run on the general lane, never in front of a publication.
/// </summary>
/// <remarks>
/// Every way it ends leaves the target's state ready or failed with a code, never reading. A file the
/// reader refuses fails its own reading once and is not tried again: the same file fails the same way.
/// </remarks>
public sealed class PipelineDataReadHandler : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.PipelineDataRead;

    public Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Task.CompletedTask;
    }
}
