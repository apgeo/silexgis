// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// Prepares a join: reads the newest commit of the repository and the upload's survey, and keeps the
/// commit, the names of both sides' stations, and the counts its page shows.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is kept, and nothing is told, but names and counts. The rights of the person the join is of
/// are asked again here, at the time of the reading; without them the join ends with a code of its own.
/// </para>
/// <para>
/// A job names the revision it is for. One found to be for another revision than the join's present one
/// was overtaken, and does nothing.
/// </para>
/// </remarks>
public sealed class PipelineJoinPrepareHandler(
    SilexGisDbContext db,
    PipelineJoinFiles files,
    PipelineJoinFolders folders,
    PipelineJoinRights rights,
    JoinWork reader,
    IOptions<PipelineJoinOptions> options,
    TimeProvider clock,
    ILogger<PipelineJoinPrepareHandler> logger) : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.PipelineJoinPrepare;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);

        // Before the link is looked at: what is changed on it from here on is newer than what is read.
        var began = clock.GetUtcNow();
        if (await PipelineJoinJobs.FindAsync(db, job, PipelineJoinState.Preparing, ct) is not { } own)
        {
            return;
        }

        try
        {
            await PrepareAsync(own, PipelineJoinJobs.PayloadOf(job)?.TargetId ?? own.Join.TargetId, began, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            await PipelineJoinJobs.FailAsync(db, own.Join, e, clock, logger, ct);
        }
    }

    public Task AbandonedAsync(ProcessingJob job, CancellationToken ct) => PipelineJoinJobs.AbandonAsync(db, job, PipelineJoinState.Preparing, ct);

    private async Task PrepareAsync(OwnJoin own, string? targetId, DateTimeOffset began, CancellationToken ct)
    {
        var (join, project, upload) = own;
        if (await rights.CheckAsync(join.RequestedBy, project, upload, ct) != PipelineJoinVerdict.Allowed)
        {
            throw new JoinRefusal(JoinCodes.NoLongerAllowed);
        }

        var work = folders.NewWork(join.Id);
        try
        {
            var limits = options.Value.Limits;
            var survey = await files.UploadAsync(upload.Id, limits, ct);
            var tar = Path.Combine(work, PipelineJoinFolders.BaseFile);
            var commit = await files.FetchAsync(project, work, tar, ct);
            var tree = await files.UnpackAsync(tar, Path.Combine(work, "tree"), ct);
            var targets = await files.TargetsAsync(project, tree, ct);
            var target = targets.FirstOrDefault(t => t.Id == targetId) ?? targets[0];

            var isProtected = await rights.IsProtectedAsync(upload.CaveFeatureId, ct);
            var empty = Directory.CreateDirectory(Path.Combine(work, "root")).FullName;
            var (reading, stations) = await PipelineJoinJobs.ReadAsync(
                db, join, reader, clock,
                stop => Read(join.Id, survey, tree, targets, target, empty, limits, isProtected, upload.Declination, stop),
                options.Value.PrepareTimeout,
                ct);
            await KeepAsync(join, GitRemote.RefOf(project.Branch), began, commit, target.Id, reading, stations, tar, ct);
        }
        finally
        {
            UntrustedFiles.DeleteTree(work);
        }
    }

    /// <summary>Reads both sides; on the reading's own thread, and without the database.</summary>
    private static (JoinReading Reading, List<PipelineJoinStation> Stations) Read(
        Guid joinId, JoinUploadFiles survey, JoinTree tree, IReadOnlyList<JoinBuildTarget> targets, JoinBuildTarget target, string root,
        JoinLimits limits, bool isProtected, double? declination, CancellationToken ct)
    {
        // Read as it would go into the project, its maps drawn from the drawings that came with it.
        try
        {
            survey = JoinCopy.Drawn(survey, root, limits);
        }
        catch (JoinStopped)
        {
            // Its encoding cannot be written; the check says so if the file has to be changed.
        }

        JoinWords.Check([(tree, target.Thconfig), (survey.Tree, survey.Entry)], root, limits, ct);
        var added = JoinSide.Read(survey.Tree, survey.Entry, root, limits, ct);
        if (JoinCopy.OutsideReference(added.Scan, added.Scan.Sources[survey.Entry].Text.Text, drawings: false, JoinCopy.MissingSketches(added.Scan))
            is { Code: JoinCodes.OutsideReference } outside)
        {
            // A picture's name is left to the check, whose findings say which it is.
            throw new JoinRefusal(outside.Code, outside.File);
        }

        if (added.Stations.Count == 0)
        {
            throw new JoinRefusal(JoinCodes.NoStations, survey.Entry);
        }

        ct.ThrowIfCancellationRequested();
        var project = JoinSide.Read(tree, target.Thconfig, root, limits, ct);
        if (project.Stations.Count == 0)
        {
            throw new JoinRefusal(JoinCodes.NoStations, target.Thconfig);
        }

        ct.ThrowIfCancellationRequested();
        var roots = project.Roots;
        var reading = new JoinReading(
            added.Stations.Count,
            project.Stations.Count,
            targets,
            target.Id,
            [.. roots.Take(20)],
            roots.Count,
            survey.Entry,
            added.Roots.Count == 1 ? added.Roots[0] : null,
            JoinReader.Maps(added),
            JoinReader.Maps(project),
            added.Snapshot.Fixes.Length,
            added.Systems,
            project.Systems,
            isProtected,
            declination,
            survey.Tree.Paths.Count(JoinScan.IsDrawing));
        return (reading, [.. added.Offered(joinId, PipelineJoinSide.New, project), .. project.Offered(joinId, PipelineJoinSide.Project, added)]);
    }

    /// <summary>Keeps what was read, unless the join was changed or removed meanwhile; a request made before is checked next.</summary>
    private async Task KeepAsync(
        PipelineJoin read, string branch, DateTimeOffset began, string commit, string target, JoinReading reading, List<PipelineJoinStation> stations, string tar, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await PipelineJoinJobs.LockedAsync(db, read, ct) is not { } join)
        {
            return;
        }

        await PipelineJoinSql.ReplaceStationsAsync(db, join.Id, stations, ct);
        join.BaseRef = branch;
        join.PreparedAt = began;
        join.BaseSha = commit;
        join.TargetId = target;
        join.Summary = new JoinSummary(reading).ToJson();
        join.ChangeSetSha256 = null;
        join.ChangeSetRevision = null;
        join.ErrorCode = null;
        join.State = join.Request is null ? PipelineJoinState.Ready : PipelineJoinState.Checking;
        if (join.State == PipelineJoinState.Checking)
        {
            db.ProcessingJobs.Add(PipelineJoins.JobOf(ProcessingJobKinds.PipelineJoinCheck, join));
        }

        await db.SaveChangesAsync(ct);
        File.Delete(folders.ChangePath(join.Id));
        File.Move(tar, folders.BasePath(join.Id), overwrite: true);
        await transaction.CommitAsync(ct);
    }
}
