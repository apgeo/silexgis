// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Removes what publications staged and no row took, working from the publications' rows alone —
/// never from what a process remembers, since the process that staged may be gone.
/// </summary>
/// <remarks>
/// The sweep runs at start and after every sweep of the publish lane. It fails a publication still
/// applying whose job has ended — so a row left by a dead process cannot keep its link from being
/// published — and deletes and clears the staged files of every publication that is not applying.
/// An applying publication whose job is still queued or running keeps its files: the next attempt
/// uses them.
/// </remarks>
public sealed class PublicationCleanup(
    SilexGisDbContext db, IFileStore fileStore, PublicationFollowUps followUps, TimeProvider clock, ILogger<PublicationCleanup> logger)
{
    /// <summary>Deletes the files <paramref name="files"/> lists from the file store; a file already gone is not an error.</summary>
    public async Task DeleteAsync(IEnumerable<StagedFile> files, CancellationToken ct)
    {
        foreach (var file in files)
        {
            try
            {
                await fileStore.DeleteAsync(file.Path, ct);
            }
            catch (IOException e)
            {
                logger.LogWarning(e, "A file staged for publishing could not be deleted; the next sweep tries again");
                throw;
            }
        }
    }

    /// <summary>
    /// Ends <paramref name="publication"/> as failed with <paramref name="code"/>, deletes what it
    /// staged and empties its list, and adds what follows a failed publication — the save is the
    /// caller's, so the publisher is told only if the failure is recorded.
    /// </summary>
    public async Task FailAsync(PipelinePublication publication, string code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(publication);
        await DeleteAsync(PublicationStaged.Read(publication), ct);
        publication.Status = PipelinePublicationStatus.Failed;
        publication.ErrorCode = code;
        publication.FinishedAt ??= clock.GetUtcNow();
        publication.Staged = "[]";
        await followUps.FailedAsync(publication, ct);
    }

    /// <summary>The sweep: one pass over every publication that is stale or still lists files.</summary>
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var ended = new[] { ProcessingJobStatus.Succeeded, ProcessingJobStatus.Failed };
        var stale = await db.PipelinePublications
            .Where(p => p.Status == PipelinePublicationStatus.Applying
                && (p.JobId == null
                    ? p.CreatedAt < clock.GetUtcNow().AddHours(-1)
                    : !db.ProcessingJobs.Any(j => j.Id == p.JobId && !ended.Contains(j.Status))))
            .ToListAsync(ct);
        var leftOver = await db.PipelinePublications
            .Where(p => p.Status != PipelinePublicationStatus.Applying && p.Staged != "[]")
            .ToListAsync(ct);

        var swept = 0;
        foreach (var publication in stale.Concat(leftOver))
        {
            try
            {
                if (publication.Status == PipelinePublicationStatus.Applying)
                {
                    await FailAsync(publication, PublishCodes.Abandoned, ct);
                }
                else
                {
                    await DeleteAsync(PublicationStaged.Read(publication), ct);
                    publication.Staged = "[]";
                }

                await db.SaveChangesAsync(ct);
                swept++;
            }
            catch (IOException)
            {
                // Logged by the delete; the row keeps its list for the next pass.
            }
        }

        return swept;
    }
}
