// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Store;

/// <summary>Whether a repository's builds fit their limits, and which limit a build is refused by.</summary>
public enum StoreRoom
{
    Enough,
    ProjectFull,
    StoreFull,
}

/// <summary>
/// Holds the builds of linked repositories within the space the installation gives them: one
/// repository's limit and the limit for all of them together. At a limit, older ended builds go
/// first; a build is refused only when that is not enough.
/// </summary>
/// <remarks>
/// <para>
/// Never dropped: a build that has not ended, the newest ended builds of each repository (the
/// administrators' "newest builds always kept"), a build somebody marked to be kept, and a build of a
/// held release (<see cref="Releases.PipelineReleasesSql.Held"/>). So a
/// repository whose newest and kept builds alone are over its limit stops building, and says why —
/// naming kept builds, because unkeeping one is what its own people can do about it.
/// </para>
/// <para>
/// One repository's limit is the one a full administrator set on its link, or else the
/// installation's limit for every repository.
/// </para>
/// <para>
/// Dropping a build loses its row, steps, logs and the right to reuse its results — not the survey
/// version it made, whose files the import copied into the file store and which is the cave's.
/// </para>
/// </remarks>
public sealed class PipelineStoreCaps(
    IAppSettingsService settings, IOptions<PipelineOptions> options, ILogger<PipelineStoreCaps> logger)
{
    /// <summary>How many builds one pass drops before it counts again.</summary>
    public const int DropBatch = 5;

    /// <summary>
    /// Drops the oldest ended builds until the project, then the installation, is within its limit;
    /// says whether it is. Counts and deletes under <see cref="PipelineStoreSql.LockAsync"/>, in the
    /// caller's transaction or, without one, in one of its own that it commits.
    /// </summary>
    public async Task<StoreRoom> MakeRoomAsync(SilexGisDbContext db, Guid projectId, CancellationToken ct)
    {
        var limits = await settings.GetRepositoryBuildLimitsAsync(ct);
        return await UnderLockAsync(db, () => MakeRoomUnlockedAsync(db, projectId, limits, ct), ct);
    }

    /// <summary>
    /// The same for every project, then the installation once: what the daily clean-up does so that a
    /// limit lowered on the settings page takes effect without a build. Answers how many builds went.
    /// </summary>
    public async Task<int> MakeRoomEverywhereAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var limits = await settings.GetRepositoryBuildLimitsAsync(ct);
        return await UnderLockAsync(
            db,
            async () =>
            {
                var dropped = 0;
                var projects = await db.PipelineProjects.AsNoTracking()
                    .Select(p => new { p.Id, p.StoreMaxBytes })
                    .ToListAsync(ct);
                foreach (var project in projects)
                {
                    if (ProjectCap(project.StoreMaxBytes, limits) is { } projectCap)
                    {
                        dropped += (await DropUntilAsync(db, project.Id, projectCap, limits, ct)).Dropped;
                    }
                }

                if (limits.EffectiveStoreMaxBytes is { } storeCap)
                {
                    dropped += (await DropUntilAsync(db, null, storeCap, limits, ct)).Dropped;
                }

                return dropped;
            },
            ct);
    }

    /// <summary>
    /// One repository's space limit: the one set on its link, else the installation's for every
    /// repository; null for none.
    /// </summary>
    public static long? ProjectCap(long? linkStoreMaxBytes, RepositoryBuildLimitSettings limits) =>
        linkStoreMaxBytes is > 0 ? linkStoreMaxBytes : limits.EffectiveProjectStoreMaxBytes;

    private async Task<StoreRoom> MakeRoomUnlockedAsync(
        SilexGisDbContext db, Guid projectId, RepositoryBuildLimitSettings limits, CancellationToken ct)
    {
        var linkCap = await db.PipelineProjects.AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => p.StoreMaxBytes)
            .FirstOrDefaultAsync(ct);
        if (ProjectCap(linkCap, limits) is { } projectCap
            && !(await DropUntilAsync(db, projectId, projectCap, limits, ct)).Within)
        {
            return StoreRoom.ProjectFull;
        }

        if (limits.EffectiveStoreMaxBytes is { } storeCap
            && !(await DropUntilAsync(db, null, storeCap, limits, ct)).Within)
        {
            return StoreRoom.StoreFull;
        }

        return StoreRoom.Enough;
    }

    /// <summary>
    /// Drops the oldest droppable builds of one project, or of all, a few at a time, while what their
    /// rows name is over <paramref name="cap"/>; says whether it ended within it.
    /// </summary>
    private async Task<(bool Within, int Dropped)> DropUntilAsync(
        SilexGisDbContext db, Guid? projectId, long cap, RepositoryBuildLimitSettings limits, CancellationToken ct)
    {
        var dropped = 0;
        var shareDays = options.Value.EffectivePublicSharingMaxLifetimeDays;
        HashSet<Guid>? refused = null;
        while (true)
        {
            var bytes = projectId is { } id
                ? await PipelineStoreSql.ProjectBytesAsync(db, id, ct)
                : await PipelineStoreSql.TotalBytesAsync(db, ct);
            if (bytes <= cap)
            {
                return (true, dropped);
            }

            var runs = await PipelineStoreSql.DroppableRunsAsync(db, projectId, limits.EffectiveKeepNewestRuns, DropBatch, ct, shareDays);
            if (runs.Count == 0)
            {
                logger.LogInformation(
                    "Repository builds of {Scope} take {Bytes} bytes, over their limit of {Cap}, and none of them may be dropped",
                    projectId?.ToString() ?? "all repositories", bytes, cap);
                return (false, dropped);
            }

            var deleted = await PipelineStoreSql.DeleteRunsAsync(db, runs, ct, shareDays);
            if (deleted == 0)
            {
                // Every run listed came back to life, or went another way, between the list and the
                // delete: the next list no longer names them. When it names the very same runs
                // again, the list and the delete disagree about them and asking once more would
                // loop for good: what is over the limit stays over it.
                if (refused is not null && refused.SetEquals(runs))
                {
                    logger.LogWarning(
                        "Repository builds of {Scope} are over their limit of {Cap} bytes, and the {Count} build(s) offered to drop are refused by the delete",
                        projectId?.ToString() ?? "all repositories", cap, runs.Count);
                    return (false, dropped);
                }

                refused = [.. runs];
                continue;
            }

            refused = null;
            dropped += deleted;
            logger.LogInformation(
                "Dropped {Count} ended build(s) of {Scope} to stay within its limit of {Cap} bytes",
                deleted, projectId?.ToString() ?? "all repositories", cap);
        }
    }

    private static async Task<T> UnderLockAsync<T>(SilexGisDbContext db, Func<Task<T>> work, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
        {
            await PipelineStoreSql.LockAsync(db, ct);
            return await work();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PipelineStoreSql.LockAsync(db, ct);
        var result = await work();
        await transaction.CommitAsync(ct);
        return result;
    }
}
