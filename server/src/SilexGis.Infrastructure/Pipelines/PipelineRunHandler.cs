// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Documents;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines;

public sealed record PipelineRunPayload(Guid PipelineRunId);

/// <summary>
/// Starts one build of a pipeline project: reads the branch's head when the run does not know
/// it yet, plans the run, fetches the commit, and hands the commit's files to a survey upload of
/// the project's survey, whose own run compiles and imports them.
/// </summary>
/// <remarks>
/// <para>
/// The run is carried out by the plan's steps in order, in the application: this handler is the
/// fetch step, and the upload's run is the compile and ingest steps, which report back through
/// <see cref="PipelineRunProgress"/>. Handing over to the upload is what gives a build everything
/// an upload has — the archived snapshot to download and compile again, the compile in the
/// installation's sandbox, location protection on everything stored, the upload's status page
/// and its notice when it ends.
/// </para>
/// <para>
/// The snapshot is archived as a survey source of the cave, so it is withheld exactly as the
/// cave's other survey sources are: a Therion project holds fixed points.
/// </para>
/// <para>
/// A run that is no longer queued has nothing to do, so a job handed back after a restart, or
/// queued twice, does no harm. A failure to read the repository fails the run with git's kind
/// of failure, and the job with it.
/// </para>
/// </remarks>
public sealed class PipelineRunHandler(
    SilexGisDbContext db,
    GitRemote git,
    IPipelineTokenProtector tokens,
    ContentIntake intake,
    DocumentWriteService documents,
    IOptions<PipelineOptions> options,
    IOptions<SurveyUploadOptions> uploadOptions,
    IOptions<FilesOptions> filesOptions,
    TimeProvider clock,
    ILogger<PipelineRunHandler> logger) : IProcessingJobHandler
{
    public const string TokenUnreadableCode = "pipeline.token_unreadable";
    public const string DefinitionInvalidCode = PipelineDefinition.InvalidCode;

    public string Kind => ProcessingJobKinds.PipelineRun;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<PipelineRunPayload>(job.Payload, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("The pipeline job names no run.");

        var run = await db.PipelineRuns.FirstOrDefaultAsync(r => r.Id == payload.PipelineRunId, ct);

        // A run left running with no upload yet is one whose fetch this job was in when the server
        // stopped; the queue hands the job back, and the fetch starts over. Once the upload exists,
        // the upload's own run carries the build on.
        var resumed = run is { Status: PipelineStatus.Running, SurveyUploadId: null };
        if (run is null || (run.Status != PipelineStatus.Queued && !resumed))
        {
            logger.LogInformation("Pipeline run {RunId} is not queued; nothing to do", payload.PipelineRunId);
            return;
        }

        if (resumed)
        {
            logger.LogInformation("Pipeline run {RunId} was interrupted during its fetch; starting it again", run.Id);
        }

        var project = await db.PipelineProjects.FirstAsync(p => p.Id == run.PipelineProjectId, ct);
        var now = clock.GetUtcNow();
        run.Status = PipelineStatus.Running;
        run.StartedAt ??= now;
        await db.SaveChangesAsync(ct);

        PipelineStepRun? fetch = null;
        try
        {
            var definition = PipelineDefinition.Parse(project.Definition)
                ?? throw new PipelineGitException(DefinitionInvalidCode, "The project's settings could not be read; save them again.");
            var source = Source(project);
            var work = WorkRoot();

            run.CommitSha ??= await git.HeadAsync(source, work, ct);
            var outputs = uploadOptions.Value.DefaultOutputList();
            var scale = definition.Inputs.Scale ?? options.Value.DefaultScale;
            fetch = await PlanAsync(run, project, definition, outputs, scale, ct);

            var snapshot = Path.Combine(work, $"{run.Id:N}.tar");
            string commit;
            try
            {
                await using (var file = new FileStream(snapshot, FileMode.Create, FileAccess.Write))
                {
                    commit = await git.ArchiveAsync(source, work, file, ct);
                }

                if (!string.Equals(commit, run.CommitSha, StringComparison.Ordinal))
                {
                    // The branch moved between the look and the fetch; the run builds what it
                    // fetched, and its plan says so.
                    run.CommitSha = commit;
                    fetch = await PlanAsync(run, project, definition, outputs, scale, ct);
                }

                await ImportAsync(run, project, definition, outputs, scale, snapshot, ct);
            }
            finally
            {
                File.Delete(snapshot);
            }

            project.LastSeenCommit = run.CommitSha;
            fetch.Status = PipelineStatus.Succeeded;
            fetch.FinishedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is PipelineGitException or SurveyPipelineException)
        {
            var (code, message) = e is PipelineGitException g ? (g.Code, g.Message) : (((SurveyPipelineException)e).Code, e.Message);
            logger.LogInformation("Pipeline run {RunId} stopped at fetch: {Code}", run.Id, code);
            await FailAsync(run.Id, code, message);
            throw new InvalidOperationException($"Pipeline run {run.Id} stopped at fetch: {code}.");
        }
        catch (Exception e)
        {
            logger.LogError(e, "Pipeline run {RunId} failed unexpectedly", run.Id);
            await FailAsync(run.Id, SurveyPipelineFailures.Unexpected,
                "Something went wrong that this run did not expect; the server's log has the rest.");
            throw new InvalidOperationException($"Pipeline run {run.Id} failed unexpectedly.", e);
        }
    }

    /// <summary>
    /// A run given up by the queue — its runner lost on every attempt — fails where it stands.
    /// </summary>
    public async Task AbandonedAsync(ProcessingJob job, CancellationToken ct)
    {
        if (AbandonedJob.PayloadOf<PipelineRunPayload>(job) is not { } payload)
        {
            return;
        }

        var run = await db.PipelineRuns.FirstOrDefaultAsync(r => r.Id == payload.PipelineRunId, ct);
        if (run is { Status: PipelineStatus.Queued or PipelineStatus.Running, SurveyUploadId: null })
        {
            Fail(run, await db.PipelineStepRuns.Where(s => s.PipelineRunId == run.Id).ToListAsync(ct),
                SurveyPipelineFailures.Unexpected, "The run was interrupted on every attempt it was allowed, and was stopped.");
        }
    }

    private GitSource Source(PipelineProject project)
    {
        string? token = null;
        if (project.ProtectedToken is { } stored)
        {
            token = tokens.Unprotect(stored)
                ?? throw new PipelineGitException(TokenUnreadableCode, "The project's token can no longer be read on this server; enter it again.");
        }

        return new GitSource(project.RepositoryUrl, project.Branch, project.Username, token);
    }

    private string WorkRoot() => PipelineWork.Prepare(filesOptions.Value.Root, options.Value.GitTimeout, clock.GetUtcNow());

    /// <summary>Writes the run's plan and one row per step, replacing any written before; answers the fetch step, running.</summary>
    private async Task<PipelineStepRun> PlanAsync(
        PipelineRun run, PipelineProject project, PipelineDefinition definition, IReadOnlyList<string> outputs, int scale, CancellationToken ct)
    {
        var plan = RunPlan.ForDefaultTemplate(project.Id, run.Ref, run.CommitSha!, definition, outputs, scale);
        run.Plan = plan.ToJson();
        run.PlanSchema = plan.Schema;

        var existing = await db.PipelineStepRuns.Where(s => s.PipelineRunId == run.Id).ToListAsync(ct);
        db.PipelineStepRuns.RemoveRange(existing);

        var now = clock.GetUtcNow();
        PipelineStepRun? fetch = null;
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];
            var row = new PipelineStepRun
            {
                PipelineRunId = run.Id,
                StepId = step.Id,
                StepType = step.Type,
                Position = i,
                DependsOn = [.. step.DependsOn],
                Worker = step.Placement,
            };
            if (step.Id == RunPlan.FetchStep)
            {
                row.Status = PipelineStatus.Running;
                row.Attempt = 1;
                row.StartedAt = now;
                fetch = row;
            }

            db.PipelineStepRuns.Add(row);
        }

        await db.SaveChangesAsync(ct);
        return fetch!;
    }

    /// <summary>
    /// Archives the snapshot as the next version of the project's survey and queues that
    /// version's run. Tracked, saved by the caller.
    /// </summary>
    private async Task ImportAsync(
        PipelineRun run, PipelineProject project, PipelineDefinition definition, IReadOnlyList<string> outputs, int scale,
        string snapshot, CancellationToken ct)
    {
        var owner = run.RequestedBy ?? project.CreatedBy;
        var survey = project.CaveSurveyId is { } surveyId
            ? await db.CaveSurveys.FirstOrDefaultAsync(s => s.Id == surveyId, ct)
            : null;
        if (survey is null)
        {
            survey = new CaveSurvey
            {
                CaveFeatureId = project.CaveFeatureId,
                Title = project.Name,
                Source = SurveyOrigin.Therion,
                ExternalKey = "repository-" + project.Id.ToString("N"),
            };
            db.CaveSurveys.Add(survey);
            project.CaveSurveyId = survey.Id;
        }

        var now = clock.GetUtcNow();
        var latest = await db.SurveyUploads.AsNoTracking()
            .Where(u => u.CaveSurveyId == survey.Id)
            .MaxAsync(u => (DateTimeOffset?)u.VersionAt, ct);
        var batch = new UploadBatch
        {
            Source = UploadSource.SurveyUpload,
            Status = UploadBatchStatus.Completed,
            StartedByUserId = owner,
            Label = project.Name.Length > 200 ? project.Name[..200] : project.Name,
            CompletedAt = now,
        };
        db.UploadBatches.Add(batch);

        var upload = new SurveyUpload
        {
            CaveFeatureId = project.CaveFeatureId,
            CaveSurveyId = survey.Id,
            UploadBatchId = batch.Id,
            Source = SurveyOrigin.Therion,
            ClientName = "git",
            ClientVersion = run.CommitSha![..12],
            SurveyTitle = project.Name,
            SurveyName = survey.ExternalKey,
            Description = $"{run.Ref} at {run.CommitSha}",
            VersionAt = SurveyVersionStamp.Next(now, latest),
            Options = new RepositoryBuildOptions(true, outputs, scale, run.Id, run.CommitSha, definition.Inputs.Thconfig).ToJson(),
            PublicLinkWanted = false,
            RequestedBy = owner,
            ExpiresAt = now.AddDays(1),
            Status = SurveyUploadStatus.Queued,
        };
        db.SurveyUploads.Add(upload);

        StoredContent content;
        await using (var stream = new FileStream(snapshot, FileMode.Open, FileAccess.Read))
        {
            content = await intake.FromStreamAsync(stream, SurveySourceFormats.RepositorySnapshotName, SurveySourceFormats.TarMediaType, ct);
        }

        var stored = documents.Create(
            content with { MimeType = SurveySourceFormats.TarMediaType, Kind = FileKind.Survey },
            $"{project.Name} {run.CommitSha[..12]}",
            owner,
            owner);
        var sourceRow = new SurveySource
        {
            CaveFeatureId = project.CaveFeatureId,
            DocumentId = stored.Version.DocumentId,
            Kind = SurveySourceKind.RepositorySnapshot,
            Name = SurveySourceFormats.RepositorySnapshotName,
            OriginalFileName = SurveySourceFormats.RepositorySnapshotName,
            CaveSurveyId = survey.Id,
            SurveyUploadId = upload.Id,
        };
        db.SurveySources.Add(sourceRow);
        db.Documents.Local.First(d => d.Id == stored.Version.DocumentId).UploadBatchId = batch.Id;
        db.SurveyUploadFiles.Add(new SurveyUploadFile
        {
            SurveyUploadId = upload.Id,
            Name = SurveySourceFormats.RepositorySnapshotName,
            Role = SurveyUploadFileRole.Archive,
            DeclaredSize = content.SizeBytes,
            ReceivedSize = content.SizeBytes,
            Sha256 = content.Sha256,
            Status = SurveyUploadFileStatus.Stored,
            DocumentId = stored.Version.DocumentId,
            SurveySourceId = sourceRow.Id,
        });

        db.ProcessingJobs.Add(new ProcessingJob
        {
            Kind = ProcessingJobKinds.SurveyUploadPipeline,
            Payload = JsonSerializer.Serialize(new SurveyUploadPipelinePayload(upload.Id), JsonSerializerOptions.Web),
        });

        run.SurveyUploadId = upload.Id;
    }

    private async Task FailAsync(Guid runId, string code, string message)
    {
        db.ChangeTracker.Clear();
        var run = await db.PipelineRuns.FirstAsync(r => r.Id == runId, CancellationToken.None);
        var steps = await db.PipelineStepRuns.Where(s => s.PipelineRunId == runId).ToListAsync(CancellationToken.None);
        Fail(run, steps, code, message);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private void Fail(PipelineRun run, IReadOnlyList<PipelineStepRun> steps, string code, string message)
    {
        var now = clock.GetUtcNow();
        run.Status = PipelineStatus.Failed;
        run.ErrorCode = code;
        run.ErrorMessage = message.Length > Persistence.Configurations.PipelineRunConfiguration.MessageLength
            ? message[..Persistence.Configurations.PipelineRunConfiguration.MessageLength]
            : message;
        run.FinishedAt = now;
        foreach (var step in steps)
        {
            if (step.StepId == RunPlan.FetchStep)
            {
                step.Status = PipelineStatus.Failed;
                step.ErrorCode = code;
                step.FinishedAt = now;
            }
            else if (step.Status is PipelineStatus.Queued or PipelineStatus.Running)
            {
                step.Status = PipelineStatus.Skipped;
            }
        }
    }
}
