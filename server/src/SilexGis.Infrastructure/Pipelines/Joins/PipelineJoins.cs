// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>What a join's job is given.</summary>
/// <param name="JoinId">The join.</param>
/// <param name="Revision">The revision the work is for; a job of another revision does nothing.</param>
/// <param name="TargetId">The build target to read the project of; null for the one read before, or the first.</param>
public sealed record PipelineJoinJob(Guid JoinId, int Revision, string? TargetId = null);

/// <summary>What came of starting a join: the join, new or open already, or that too many are open.</summary>
public sealed record StartedJoin(PipelineJoin? Join, bool Existed = false, bool TooManyOfPerson = false, bool TooManyOfProject = false);

/// <summary>What came of a change to a join.</summary>
public enum JoinChange
{
    /// <summary>It was made, and the work it needs is queued.</summary>
    Made,

    /// <summary>The join is gone.</summary>
    Gone,

    /// <summary>It was made from another revision than the present one.</summary>
    OutOfDate,

    /// <summary>The join is not at a point where this can be asked.</summary>
    NotReady,

    /// <summary>The repository was read for this join less than a minute ago.</summary>
    TooSoon,
}

/// <summary>
/// The life of joins: starting one, changing what it asks for, reading its repository again, and
/// removing it with its files and its trial builds. Who may do any of it is asked before, of
/// <see cref="PipelineJoinRights"/>.
/// </summary>
public sealed class PipelineJoins(
    SilexGisDbContext db,
    PipelineJoinFolders folders,
    PipelineJoinRights rights,
    PipelineEngine engine,
    IOptions<PipelineJoinOptions> options,
    TimeProvider clock,
    ILogger<PipelineJoins> logger)
{
    /// <summary>How often one join may ask its repository for the newest commit.</summary>
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Starts a join of <paramref name="upload"/> to <paramref name="project"/>, or answers the one
    /// the same person already has open of the two.
    /// </summary>
    public async Task<StartedJoin> StartAsync(Guid userId, PipelineProject project, SurveyUpload upload, string? targetId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(upload);
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PipelineJoinSql.LockAsync(db, ct);
        var open = db.PipelineJoins.Where(j => j.ExpiresAt > now);
        if (await open.FirstOrDefaultAsync(
                j => j.RequestedBy == userId && j.PipelineProjectId == project.Id && j.SurveyUploadId == upload.Id, ct) is { } existing)
        {
            return new StartedJoin(existing, Existed: true);
        }

        var limits = options.Value;
        if (await open.CountAsync(j => j.RequestedBy == userId, ct) >= limits.EffectiveMaxOpenPerPerson)
        {
            return new StartedJoin(null, TooManyOfPerson: true);
        }

        if (await open.CountAsync(j => j.PipelineProjectId == project.Id, ct) >= limits.EffectiveMaxOpenPerProject)
        {
            return new StartedJoin(null, TooManyOfProject: true);
        }

        var join = new PipelineJoin
        {
            PipelineProjectId = project.Id,
            SurveyUploadId = upload.Id,
            RequestedBy = userId,
            BaseRef = GitRemote.RefOf(project.Branch),
            Revision = 1,
            PreparedAt = now,
            AskedAt = now,
            ExpiresAt = now + limits.Keep,
        };
        db.PipelineJoins.Add(join);
        Queue(ProcessingJobKinds.PipelineJoinPrepare, join, targetId);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new StartedJoin(join);
    }

    /// <summary>Puts <paramref name="request"/> in place of what the join asked for, made from <paramref name="revision"/>, and queues its check.</summary>
    public async Task<JoinChange> ChangeAsync(Guid joinId, int revision, JoinRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await LockedAsync(joinId, ct) is not { } join)
        {
            return JoinChange.Gone;
        }

        if (join.Revision != revision)
        {
            return JoinChange.OutOfDate;
        }

        if (!IsRead(join))
        {
            return JoinChange.NotReady;
        }

        var asked = request.ToJson();
        if (asked != JoinRequest.Parse(join.Request)?.ToJson())
        {
            // What ended the readings before may have been what was asked for: this one gets its own two tries.
            join.Interruptions = 0;
        }

        join.Request = asked;
        join.RequestVersion = request.Version;
        join.Revision++;
        join.State = PipelineJoinState.Checking;
        join.ErrorCode = null;
        join.ExpiresAt = clock.GetUtcNow() + options.Value.Keep;
        Queue(ProcessingJobKinds.PipelineJoinCheck, join);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return JoinChange.Made;
    }

    /// <summary>
    /// The join as it may be tried and handed over. Files made while the place of its cave was open to
    /// all may hold that place in a comment; when it was protected since, they are given up and the same
    /// request is checked again, which leaves the place out unless its maker asked for it to stay.
    /// </summary>
    public async Task<OwnJoin> CurrentAsync(OwnJoin own, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(own);
        if (!PipelineJoinBuilds.HasChanges(own.Join)
            || JoinSummary.Parse(own.Join.Summary).CheckedProtected
            || !await rights.IsProtectedAsync(own.Upload.CaveFeatureId, ct))
        {
            return own;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await LockedAsync(own.Join.Id, ct) is { } join && join.Revision == own.Join.Revision && PipelineJoinBuilds.HasChanges(join)
            && !JoinSummary.Parse(join.Summary).CheckedProtected)
        {
            join.State = PipelineJoinState.Checking;
            join.ChangeSetSha256 = null;
            join.ChangeSetRevision = null;
            Queue(ProcessingJobKinds.PipelineJoinCheck, join);
            await db.SaveChangesAsync(ct);
        }

        // Whatever somebody else made of it meanwhile, it is not to be used as it was read.
        await transaction.CommitAsync(ct);
        own.Join.State = PipelineJoinState.Checking;
        return own;
    }

    /// <summary>
    /// Reads the repository's newest commit again for the join, keeping what it asks for, and checks it
    /// when that is done. Until then, and when it fails, the join says of itself what is still true:
    /// which commit of which branch it holds, and since when.
    /// </summary>
    public async Task<JoinChange> RefreshAsync(Guid joinId, string? targetId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await LockedAsync(joinId, ct) is not { } join)
        {
            return JoinChange.Gone;
        }

        var now = clock.GetUtcNow();
        if (join.State == PipelineJoinState.Preparing)
        {
            return JoinChange.NotReady;
        }

        if (now < join.AskedAt + RefreshInterval)
        {
            return JoinChange.TooSoon;
        }

        join.Revision++;
        join.State = PipelineJoinState.Preparing;
        join.ErrorCode = null;
        join.AskedAt = now;
        join.ExpiresAt = now + options.Value.Keep;
        Queue(ProcessingJobKinds.PipelineJoinPrepare, join, targetId);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return JoinChange.Made;
    }

    /// <summary>
    /// Removes a join: asks its trial build to stop when one is under way, removes the ended ones,
    /// the row and its files. A trial still stopping is left without a join and removed by the next
    /// sweep once it has ended.
    /// </summary>
    public async Task RemoveAsync(Guid joinId, Guid? by, CancellationToken ct)
    {
        var active = await db.PipelineRuns.AsNoTracking()
            .Where(r => r.JoinId == joinId && r.JoinTrial && (r.Status == PipelineStatus.Queued || r.Status == PipelineStatus.Running))
            .Select(r => r.Id)
            .ToListAsync(ct);
        foreach (var run in active)
        {
            await engine.RequestCancelAsync(run, by, ct);
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await PipelineStoreSql.LockAsync(db, ct);
            await PipelineJoinSql.DeleteTrialsAsync(db, joinId, ct);
            await db.PipelineJoins.Where(j => j.Id == joinId).ExecuteDeleteAsync(ct);
            await transaction.CommitAsync(ct);
        }

        if (!folders.Remove(joinId))
        {
            logger.LogWarning("The files of join {JoinId} could not be removed whole; the next sweep tries again", joinId);
        }
    }

    /// <summary>
    /// Removes the joins whose time is over, the trial builds of joins that went some other way — with
    /// their survey, their project or their maker — and the folders no join names; answers how many
    /// joins went.
    /// </summary>
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var expired = await db.PipelineJoins.AsNoTracking().Where(j => j.ExpiresAt <= now).Select(j => j.Id).ToListAsync(ct);
        foreach (var id in expired)
        {
            ct.ThrowIfCancellationRequested();
            await RemoveAsync(id, by: null, ct);
        }

        var orphans = await db.PipelineRuns.AsNoTracking()
            .Where(r => r.JoinTrial && r.JoinId == null && (r.Status == PipelineStatus.Queued || r.Status == PipelineStatus.Running))
            .Select(r => r.Id)
            .ToListAsync(ct);
        foreach (var run in orphans)
        {
            await engine.RequestCancelAsync(run, by: null, ct);
        }

        if (await db.PipelineRuns.AnyAsync(r => r.JoinTrial && r.JoinId == null, ct))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await PipelineStoreSql.LockAsync(db, ct);
            await PipelineJoinSql.DeleteTrialsAsync(db, joinId: null, ct);
            await transaction.CommitAsync(ct);
        }

        // A folder is made only by a job of a join that has a row, so one without a row is of no join.
        var kept = folders.Kept();
        if (kept.Count > 0)
        {
            var live = await db.PipelineJoins.AsNoTracking().Where(j => kept.Contains(j.Id)).Select(j => j.Id).ToListAsync(ct);
            foreach (var id in kept.Except(live))
            {
                folders.Remove(id);
            }
        }

        return expired.Count;
    }

    /// <summary>Whether both sides of the join have been read, so that stations can be named.</summary>
    public static bool IsRead(PipelineJoin join)
    {
        ArgumentNullException.ThrowIfNull(join);
        return join.State != PipelineJoinState.Preparing && join.BaseSha is not null && JoinSummary.Parse(join.Summary).Reading is not null;
    }

    /// <summary>Queues a job for the join's present revision, for the caller to save.</summary>
    public static ProcessingJob JobOf(string kind, PipelineJoin join, string? targetId = null) =>
        new() { Kind = kind, Payload = JsonSerializer.Serialize(new PipelineJoinJob(join.Id, join.Revision, targetId), Json) };

    private void Queue(string kind, PipelineJoin join, string? targetId = null) => db.ProcessingJobs.Add(JobOf(kind, join, targetId));

    /// <summary>The join, read again behind its row's lock; null when it is gone.</summary>
    private async Task<PipelineJoin?> LockedAsync(Guid joinId, CancellationToken ct)
    {
        if (!await PipelineJoinSql.LockJoinAsync(db, joinId, ct)
            || await db.PipelineJoins.FirstOrDefaultAsync(j => j.Id == joinId, ct) is not { } join)
        {
            return null;
        }

        await db.Entry(join).ReloadAsync(ct);
        return join;
    }
}
