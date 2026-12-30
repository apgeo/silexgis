// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>What the two jobs of a join share: finding the join they are for, and ending it when they fail.</summary>
internal static class PipelineJoinJobs
{
    /// <summary>What the job was given; null when it does not read.</summary>
    public static PipelineJoinJob? PayloadOf(ProcessingJob job) => JsonSerializer.Deserialize<PipelineJoinJob>(job.Payload, JsonSerializerOptions.Web);

    /// <summary>The join a job is for with its two sides; null when it is gone, was changed since, or is not in the state the job works on.</summary>
    public static async Task<OwnJoin?> FindAsync(SilexGisDbContext db, ProcessingJob job, PipelineJoinState state, CancellationToken ct)
    {
        if (PayloadOf(job) is not { } named)
        {
            return null;
        }

        var found = await (
            from j in db.PipelineJoins.AsNoTracking()
            join p in db.PipelineProjects.AsNoTracking() on j.PipelineProjectId equals p.Id
            join u in db.SurveyUploads.AsNoTracking() on j.SurveyUploadId equals u.Id
            where j.Id == named.JoinId && j.Revision == named.Revision && j.State == state
            select new { Join = j, Project = p, Upload = u }).FirstOrDefaultAsync(ct);
        return found is null ? null : new OwnJoin(found.Join, found.Project, found.Upload);
    }

    /// <summary>How many readings of one join may end with the application, one after the other, before it is not read any more.</summary>
    private const int MaxInterruptions = 2;

    /// <summary>
    /// Runs a reading of the join's files with a mark on its row that one is under way, which is taken
    /// off whatever becomes of it — unless the process ends with it.
    /// </summary>
    /// <remarks>
    /// A job that finds the mark was given back by a process that ended during the reading. An update of
    /// the server does that, and so does a survey nobody foresaw, so the job is not carried on by itself:
    /// whoever made the join may ask again, once. When that reading ends the same way, no other follows
    /// until something else is asked of the join.
    /// </remarks>
    /// <exception cref="JoinRefusal">The join is not to be read now, or what the reading was refused with.</exception>
    public static async Task<T> ReadAsync<T>(
        SilexGisDbContext db, PipelineJoin join, JoinWork reader, TimeProvider clock, Func<CancellationToken, T> work, TimeSpan limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var row = db.PipelineJoins.Where(j => j.Id == join.Id);
        if (join.ReadingSince is not null)
        {
            var interruptions = join.Interruptions + 1;
            await row.ExecuteUpdateAsync(
                u => u.SetProperty(j => j.ReadingSince, (DateTimeOffset?)null).SetProperty(j => j.Interruptions, interruptions), ct);
            throw new JoinRefusal(interruptions >= MaxInterruptions ? JoinCodes.InterruptedTwice : JoinCodes.Interrupted);
        }

        if (join.Interruptions >= MaxInterruptions)
        {
            throw new JoinRefusal(JoinCodes.InterruptedTwice);
        }

        var ended = false;
        try
        {
            var read = await reader.RunAsync(
                work, () => row.ExecuteUpdateAsync(u => u.SetProperty(j => j.ReadingSince, clock.GetUtcNow()), ct), limit, ct);
            ended = true;
            return read;
        }
        catch (JoinRefusal refusal) when (refusal.Code is not (JoinCodes.TimedOut or JoinCodes.Busy))
        {
            ended = true;
            throw;
        }
        finally
        {
            // Also when the application is told to stop: that is an end the process itself saw. Only a
            // reading that came to its end says that the files can be read.
            await row.ExecuteUpdateAsync(
                u => u.SetProperty(j => j.ReadingSince, (DateTimeOffset?)null).SetProperty(j => j.Interruptions, j => ended ? 0 : j.Interruptions),
                CancellationToken.None);
        }
    }

    /// <summary>The join behind its row's lock, in the caller's transaction; null when it was removed or changed since it was read.</summary>
    public static async Task<PipelineJoin?> LockedAsync(SilexGisDbContext db, PipelineJoin read, CancellationToken ct) =>
        await PipelineJoinSql.LockJoinAsync(db, read.Id, ct)
            ? await db.PipelineJoins.FirstOrDefaultAsync(j => j.Id == read.Id && j.Revision == read.Revision && j.State == read.State, ct)
            : null;

    /// <summary>
    /// Ends the join with the failure's code. A failure without one is the application's own: the join
    /// says only that something went wrong, and the log says what kind of failure it was — never its
    /// message, which can name a file of the repository or of the survey.
    /// </summary>
    public static async Task FailAsync(
        SilexGisDbContext db, PipelineJoin join, Exception failure, TimeProvider clock, ILogger logger, CancellationToken ct)
    {
        var code = failure switch
        {
            JoinRefusal refusal => refusal.Code,
            PipelineGitException git => git.Code,
            PipelineStoreException store => store.Code,
            SurveyPipelineException pipeline => pipeline.Code,
            _ => JoinCodes.Unexpected,
        };
        if (code == JoinCodes.Unexpected)
        {
            logger.LogError(
                "Join {JoinId} failed: {Failure} at {Place}", join.Id, failure.GetType().Name, failure.StackTrace?.Split('\n').FirstOrDefault()?.Trim());
        }
        else
        {
            logger.LogInformation("Join {JoinId} ended with {Code}", join.Id, code);
        }

        // Around the tracked rows: this context may hold half-made ones of the work that failed.
        db.ChangeTracker.Clear();
        var now = clock.GetUtcNow();
        await db.PipelineJoins.Where(j => j.Id == join.Id && j.Revision == join.Revision && j.State == join.State)
            .ExecuteUpdateAsync(
                u => u.SetProperty(j => j.State, PipelineJoinState.Failed)
                    .SetProperty(j => j.ErrorCode, code)
                    .SetProperty(j => j.UpdatedAt, now),
                ct);
    }

    /// <summary>Ends a join whose job was lost for good, so that it does not say it is being worked on for ever.</summary>
    public static async Task AbandonAsync(SilexGisDbContext db, ProcessingJob job, PipelineJoinState state, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (PayloadOf(job) is not { } named)
        {
            return;
        }

        if (await db.PipelineJoins.FirstOrDefaultAsync(j => j.Id == named.JoinId && j.Revision == named.Revision && j.State == state, ct) is { } join)
        {
            join.State = PipelineJoinState.Failed;
            join.ErrorCode = JoinCodes.Unexpected;
        }
    }
}
