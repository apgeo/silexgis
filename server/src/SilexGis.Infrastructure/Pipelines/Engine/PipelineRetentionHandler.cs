// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>
/// Keeps each linked repository's newest ended builds and deletes the rest — their steps, attempts,
/// logs and artefact rows go with them — then deletes the stored files no row names any more.
/// </summary>
/// <remarks>
/// The survey versions a build made are the cave's and are not touched. A stored file is deleted
/// only once it has been unnamed for a day: a step putting the same content again, or a reuse
/// copying rows that name it, makes it young first (see <see cref="PipelineArtefactStore.CollectAsync"/>).
/// </remarks>
public sealed class PipelineRetentionHandler(
    SilexGisDbContext db,
    PipelineArtefactStore store,
    IOptions<PipelineOptions> options,
    ILogger<PipelineRetentionHandler> logger) : IProcessingJobHandler
{
    /// <summary>How long a stored file no row names is kept before it is deleted.</summary>
    public static readonly TimeSpan StoreGrace = TimeSpan.FromHours(24);

    public string Kind => ProcessingJobKinds.PipelineRetention;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        var runs = await PipelineRunsSql.DeleteRunsBeyondAsync(db, options.Value.KeepRuns, ct);
        var blobs = await store.CollectAsync(StoreGrace, NamedAsync, ct);
        if (runs > 0 || blobs > 0)
        {
            logger.LogInformation("Pipeline retention deleted {Runs} ended build(s) and {Blobs} stored file(s)", runs, blobs);
        }
    }

    private async Task<IReadOnlySet<string>> NamedAsync(IReadOnlyCollection<string> hashes, CancellationToken ct)
    {
        var named = await db.PipelineArtefacts.AsNoTracking()
            .Where(a => hashes.Contains(a.Sha256))
            .Select(a => a.Sha256)
            .Distinct()
            .ToListAsync(ct);
        return named.ToHashSet(StringComparer.Ordinal);
    }
}
