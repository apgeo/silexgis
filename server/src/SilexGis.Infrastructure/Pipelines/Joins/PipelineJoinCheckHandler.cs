// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// Checks what a join asks for against the commit it was prepared from, and keeps the changed files
/// when nothing stands in the way.
/// </summary>
/// <remarks>
/// It works on the commit kept with the join, not on the branch: what is checked, tried and
/// downloaded is one and the same. A request that something stands in the way of leaves no changed
/// files behind, the ones of an earlier request included.
/// </remarks>
public sealed class PipelineJoinCheckHandler(
    SilexGisDbContext db,
    PipelineJoinFiles files,
    PipelineJoinFolders folders,
    PipelineJoinRights rights,
    JoinWork reader,
    FeatureProtection protection,
    IOptions<PipelineJoinOptions> options,
    TimeProvider clock,
    ILogger<PipelineJoinCheckHandler> logger) : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.PipelineJoinCheck;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (await PipelineJoinJobs.FindAsync(db, job, PipelineJoinState.Checking, ct) is not { } own)
        {
            return;
        }

        try
        {
            await CheckAsync(own, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            await PipelineJoinJobs.FailAsync(db, own.Join, e, clock, logger, ct);
        }
    }

    public Task AbandonedAsync(ProcessingJob job, CancellationToken ct) => PipelineJoinJobs.AbandonAsync(db, job, PipelineJoinState.Checking, ct);

    private async Task CheckAsync(OwnJoin own, CancellationToken ct)
    {
        var (join, project, upload) = own;
        if (await rights.CheckAsync(join.RequestedBy, project, upload, ct) != PipelineJoinVerdict.Allowed)
        {
            throw new JoinRefusal(JoinCodes.NoLongerAllowed);
        }

        var summary = JoinSummary.Parse(join.Summary);
        if (JoinRequest.Parse(join.Request) is not { } request || summary.Reading is not { } reading
            || reading.Targets.FirstOrDefault(t => t.Id == reading.Target) is not { } target || join.BaseSha is not { } commit)
        {
            throw new JoinRefusal(JoinCodes.Unexpected);
        }

        var work = folders.NewWork(join.Id);
        try
        {
            var limits = JoinLimits.Default;
            var survey = await files.UploadAsync(upload.Id, limits, ct);
            var tree = await files.UnpackAsync(folders.BasePath(join.Id), Path.Combine(work, "tree"), ct);
            var isProtected = !(await protection.UnprotectedByAncestryIdsAsync([upload.CaveFeatureId], ct)).Contains(upload.CaveFeatureId);
            var root = Directory.CreateDirectory(Path.Combine(work, "root")).FullName;
            var result = await PipelineJoinJobs.ReadAsync(
                db, join, reader, clock,
                stop => JoinChecker.Check(new JoinCheckInput(join.Revision, request, survey, tree, target.Thconfig, root, isProtected), limits, stop),
                options.Value.CheckTimeout,
                ct);

            string? set = null;
            if (result.Files.Count > 0)
            {
                var patch = Path.Combine(work, "join.patch");
                await JoinPatch.WriteAsync(result.Files, Directory.CreateDirectory(Path.Combine(work, "patch")).FullName, patch, ct);
                set = Path.Combine(work, PipelineJoinFolders.ChangeFile);
                await JoinChangeSet.WriteAsync(set, commit, result.Files, patch, ct);
            }

            await KeepAsync(join, summary with { Check = result.Check, Places = result.Places }, set, ct);
        }
        finally
        {
            UntrustedFiles.DeleteTree(work);
        }
    }

    private async Task KeepAsync(PipelineJoin read, JoinSummary summary, string? set, CancellationToken ct)
    {
        var hash = set is null ? null : await PipelineJoinFolders.HashAsync(set, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await PipelineJoinJobs.LockedAsync(db, read, ct) is not { } join)
        {
            return;
        }

        join.Summary = summary.ToJson();
        join.ChangeSetSha256 = hash;
        join.ChangeSetRevision = hash is null ? null : join.Revision;
        join.ErrorCode = null;
        join.State = PipelineJoinState.Checked;
        await db.SaveChangesAsync(ct);
        if (set is null)
        {
            File.Delete(folders.ChangePath(join.Id));
        }
        else
        {
            File.Move(set, folders.ChangePath(join.Id), overwrite: true);
        }

        await transaction.CommitAsync(ct);
    }
}
