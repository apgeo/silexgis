// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;
using SilexGis.Infrastructure.Surveys;
using Therion.Build;

namespace SilexGis.Infrastructure.Jobs;

/// <summary>
/// Processes one survey upload from a field device, stage by stage, writing where it has got to on
/// the upload's own status row for the device and the web to watch.
/// </summary>
/// <remarks>
/// <para>
/// Every file was archived when it arrived, before this runs; the run only reads, and reads the
/// survey archive through a read-only stream of the store, so nothing it does — and nothing a
/// crafted archive makes it do — can change what was archived. The archive stage checks that every
/// file the upload archived is still in the store; the unpack stage reads the archive's manifest
/// and the survey row and fixed stations of its dump, and keeps the survey's date, party and
/// declination on the row. A cave the upload itself made is placed at the survey's fixed station,
/// as its main entrance, through the path every entrance is written by.
/// </para>
/// <para>
/// A run that is not compiled ends there, successfully, with a note saying why — compiling was not
/// asked for, or the installation has no compiler — because an archived and readable survey is a
/// survey kept, which is what an upload is for.
/// </para>
/// <para>
/// A compiled run goes on in a directory of its own under the compiler's work directory, deleted
/// when the run ends however it ends. The scaffold stage writes the compile copies of the uploaded
/// survey and sketches there (checked to read nothing but each other) with the configuration
/// around them, and keeps the generated configuration and wrapper with the version before anything
/// is compiled; the compile stage hands the project to the installation's compiler and judges what
/// came back by the compiler's log rather than by the files lying about — an output counts when
/// the log says it was written in full — and keeps the whole log when the compile fails. The store
/// stage keeps each output as what it is, named for
/// the upload's version (see <see cref="SurveyUploadArtefactStore"/>), and the read stage is the
/// model's reading, queued with it: the run says it succeeded without waiting for the reading,
/// whose progress the model's own status reports.
/// </para>
/// <para>
/// Every stage can be run again from the start: a host stopped mid-run leaves the row running and
/// the job is handed back after the restart, and a rerun of a finished upload starts it over. A
/// failure is written on the row — a stable code and a sentence for the caver — before the job
/// itself is recorded as failed. No requester is named on the job, so the queue's generic "your job
/// finished" notice is not sent; the uploader gets a notice of the upload's own instead, linking to
/// its status page, when the run succeeds or fails.
/// </para>
/// </remarks>
public class SurveyUploadPipelineHandler(
    SilexGisDbContext db,
    IFileStore fileStore,
    ISurveyCompiler compiler,
    CompileTurns turns,
    IOptions<SurveyUploadOptions> options,
    IOptions<SurveyCompilerOptions> compilerOptions,
    IOptions<Pipelines.PipelineOptions> pipelineOptions,
    IOptions<FilesOptions> filesOptions,
    SurveyUploadArtefactStore artefacts,
    FeatureWriteService features,
    PointCloudProcessing pointClouds,
    ILogger<SurveyUploadPipelineHandler> logger) : IProcessingJobHandler
{
    /// <summary>How often a running compile's progress is written to the status row.</summary>
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How often, and how long apart, a stopped scan's end is written when the database does not
    /// answer: about as long as a database takes to restart.
    /// </summary>
    private const int StopAttempts = 15;

    private static readonly TimeSpan StopRetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// What the uploader is told when the queue gave the run up: its runner was lost on every
    /// attempt it was allowed, so nothing about the survey was decided.
    /// </summary>
    public const string GivenUpMessage =
        "The run was interrupted on every attempt it was allowed, and was stopped. The files are archived; it can be run again.";

    /// <summary>
    /// The survey archive's kind here; a point cloud's run is queued under a kind of its own so
    /// that it waits on the scans' lane, and is handled by the same code through
    /// <see cref="PointCloudPipelineHandler"/>.
    /// </summary>
    public virtual string Kind => ProcessingJobKinds.SurveyUploadPipeline;

    /// <summary>A compile starts over from nothing, so a survey archive's run is not repeated by itself.</summary>
    public virtual bool RetriesPassingFailures => false;

    public virtual bool RunsAgainAfter(ProcessingJob job, Exception failure, CancellationToken ct) => false;

    /// <summary>
    /// A run given up by the queue fails its upload, where it had got to, and tells the uploader —
    /// the notice a failed run sends, because the job names no requester and the queue's own notice
    /// therefore reaches nobody.
    /// </summary>
    /// <remarks>
    /// Coded as a defect on the server rather than as anything about the survey: the runner died,
    /// and the sweep's log line is where the detail is. The notice is queued on the sweep's own
    /// context, without a save of its own, so it commits with the stop and the job — or, if this
    /// hook fails, goes with them. The lost run's working directory is not reachable from here; it
    /// was under the compiler's work directory of a process that is gone.
    /// </remarks>
    public async Task AbandonedAsync(ProcessingJob job, CancellationToken ct)
    {
        if (AbandonedJob.PayloadOf<SurveyUploadPipelinePayload>(job) is not { } payload)
        {
            return;
        }

        // The step this run left with a worker is nobody's now, whoever the upload belongs to next.
        await ScanStepRuns.LoseAsync(db, payload.SurveyUploadId, job.Id, DateTimeOffset.UtcNow, ct);

        // A run asked for again after this one wrote its verdict and then lost its runner — the
        // upload was finished, so a rerun was allowed — is queued beside it, and the upload's
        // queued state is that run's. Failing it here would drop the run somebody asked for and
        // show them a failure of the one before.
        if ((await OtherRunsAsync(job.Id, payload.SurveyUploadId, ct)).Count > 0)
        {
            return;
        }

        // What waited for this run to prepare the scan is told that nothing more comes.
        await ScanComparisons.QueueWaitingAsync(db, payload.SurveyUploadId, ct);

        // A run somebody had asked to stop, and whose runner was lost before it did, has stopped.
        var stopping = await db.SurveyUploads.AsNoTracking()
            .AnyAsync(u => u.Id == payload.SurveyUploadId && u.StopRequestedAt != null, ct);
        var (code, words) = stopping
            ? (SurveyPipelineFailures.Stopped, SurveyPipelineNotes.Stopped)
            : (SurveyPipelineFailures.Unexpected, GivenUpMessage);
        if (!await SurveyUploadWrites.GiveUpAsync(db, payload.SurveyUploadId, code, words, ct))
        {
            return;
        }

        var upload = await db.SurveyUploads.AsNoTracking().FirstAsync(u => u.Id == payload.SurveyUploadId, ct);
        if (!stopping || SurveyUploadNotices.TellsOfStop(upload, upload.StopRequestedBy))
        {
            await SurveyUploadNotices.QueueAsync(db, upload, succeeded: false, ct);
        }
    }

    /// <summary>The jobs of the same upload, besides one, that wait in the queue or are running.</summary>
    private async Task<List<ProcessingJob>> OtherRunsAsync(long jobId, Guid uploadId, CancellationToken ct)
    {
        var others = await db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == Kind && j.Id != jobId
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))
            .ToListAsync(ct);
        return others.FindAll(j => AbandonedJob.PayloadOf<SurveyUploadPipelinePayload>(j)?.SurveyUploadId == uploadId);
    }

    /// <summary>
    /// Whether the scan was asked to be processed again after this job was queued. A run is asked for
    /// only once the one before has ended, so this job is then left over from a run that is over, and
    /// everything about the new one, a step to be done again above all, is kept under the new job.
    /// </summary>
    private async Task<bool> LeftOverAsync(ScanRun scan, CancellationToken ct) =>
        (await OtherRunsAsync(scan.JobId, scan.UploadId, ct)).Exists(j => j.Id > scan.JobId);

    /// <summary>
    /// Marks the upload as picked up by this job, or answers false when it does not wait for it. For a
    /// scan whether a later job waits is looked at while the upload's row is held: a run is asked for by
    /// a write of that row, with its job, so one that is asked for at this moment is either seen here or
    /// finds the scan running and is refused.
    /// </summary>
    private async Task<bool> StartAsync(ScanRun? scan, Guid uploadId, CancellationToken ct)
    {
        if (scan is null)
        {
            return await SurveyUploadWrites.StartAsync(db, uploadId, ct);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await SurveyUploadWrites.StartAsync(db, uploadId, ct) || await LeftOverAsync(scan, ct))
        {
            return false;
        }

        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<SurveyUploadPipelinePayload>(job.Payload, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("The survey upload job names no upload.");

        var upload = await db.SurveyUploads.AsNoTracking().FirstOrDefaultAsync(u => u.Id == payload.SurveyUploadId, ct);
        var scan = upload is not null && ScanOrigins.IsScan(upload.Source) ? ScanRun.Of(upload.Id, job) : null;
        if (scan is not null && upload is { Status: SurveyUploadStatus.Running, StopRequestedAt: not null }
            && !await LeftOverAsync(scan, ct))
        {
            // Asked to stop, and the application restarted before it had: the run is ended where it
            // was, and not started over to find that out.
            await StopScanAsync(scan, upload, upload.Stage ?? SurveyUploadStage.Archive, ct);
            await ReleaseComparisonsAsync(upload.Id, ct);
            return;
        }

        if (upload is null || !await StartAsync(scan, upload.Id, ct))
        {
            // Deleted, or no longer waiting for this run: a job left over from a state the upload has
            // since left has nothing to do.
            logger.LogInformation("Survey upload {UploadId} is not waiting for this run; nothing to do", payload.SurveyUploadId);
            if (scan is not null)
            {
                // The application may have stopped between the end of the run and what follows it.
                await ReleaseComparisonsAsync(scan.UploadId, ct);
            }

            return;
        }

        var stage = SurveyUploadStage.Archive;
        string? runDirectory = null;
        var keepRunDirectory = false;
        try
        {
            if (scan is not null)
            {
                await pointClouds.BeginRunAsync(scan, ct);
            }

            var archived = await ArchivedFilesAsync(upload.Id, ct);
            if (upload.Source == SurveyOrigin.Mandeye)
            {
                // A raw recording is every file of the folder, all of them its archive.
                await RunRecordingAsync(scan!, upload, archived, reached => stage = reached, ct);
                await NotifyOfScanAsync(upload);
                return;
            }

            var archiveFile = archived.Single(f => f.Role == SurveyUploadFileRole.Archive);
            var archivePath = archiveFile.StoragePath;

            if (upload.Source == SurveyOrigin.Therion)
            {
                // A repository's build is imported by its build's own step, never by an upload's
                // run: a run of one queued before the builds moved there has nothing to carry on.
                await SurveyUploadWrites.FailAsync(
                    db, upload.Id, stage, PipelineFailureSentences.InterruptedByUpgrade,
                    PipelineFailureSentences.For(PipelineFailureSentences.InterruptedByUpgrade), CancellationToken.None);
                return;
            }

            if (upload.Source == SurveyOrigin.PointCloud)
            {
                // The point-cloud run reports each stage it enters, so a failure is recorded at
                // the stage it happened in rather than at the one this method last set.
                await RunPointCloudAsync(scan!, upload, archiveFile, reached => stage = reached, ct);
                await NotifyOfScanAsync(upload);
                return;
            }

            stage = SurveyUploadStage.Unpack;
            await SurveyUploadWrites.ProgressAsync(
                db, upload.Id, stage, SurveyPipelineProgress.Band(stage).Start, "Reading the survey archive.", ct);

            TopoDroidArchiveReading reading;
            await using (var archive = await OpenAsync(archivePath, ct))
            {
                reading = await TopoDroidArchiveReader.ReadAsync(archive, options.Value.UnpackedCap, ct);
            }

            await SurveyUploadWrites.RecordArchiveFactsAsync(db, upload.Id, reading.Survey, ct);

            // The later stages date what they write by the survey, so the copy they read says what
            // the row now says. It is not tracked: nothing here reaches the cave's timeline.
            upload.SurveyDate = reading.Survey.Date ?? upload.SurveyDate;

            // A cave this upload made is placed at the survey's fixed station whether or not the
            // survey is compiled: the position is the archive's, not the compiler's.
            await SurveyUploadEntrance.WriteFromFixAsync(db, features, upload, reading.Survey, ct);

            var asked = RunOptions(upload);
            if (SurveyPipelineNotes.WithoutCompiling(asked.Compile, compiler.IsAvailable) is { } note)
            {
                await SurveyUploadWrites.SucceedAsync(db, upload.Id, stage, note, ct);
                await NotifyAsync(upload, succeeded: true);
                return;
            }

            stage = SurveyUploadStage.Scaffold;
            await SurveyUploadWrites.ProgressAsync(
                db, upload.Id, stage, SurveyPipelineProgress.Band(stage).Start, "Building the Therion project.", ct);
            runDirectory = NewRunDirectory(upload.Id);
            var project = Path.Combine(runDirectory, "project");
            Directory.CreateDirectory(project);
            var scaffold = await ScaffoldAsync(upload, asked, archived, reading.Survey, project, ct);

            // What is compiled is kept before it is compiled, so a version whose compile fails can
            // still be downloaded and carried on with in Therion.
            var cave = await db.Features.AsNoTracking().FirstAsync(f => f.Id == upload.CaveFeatureId, ct);
            await artefacts.StoreInputsAsync(upload, cave, project, scaffold.ConfigFileName, WrapperOf(scaffold), ct);

            stage = SurveyUploadStage.Compile;
            var (compiled, log, logText) = await CompileAsync(upload, cave, project, scaffold, ct);

            stage = SurveyUploadStage.Store;
            await SurveyUploadWrites.ProgressAsync(
                db, upload.Id, stage, SurveyPipelineProgress.Band(stage).Start, "Storing what Therion produced.", ct);
            var compiledNote = await new SurveyUploadImport(artefacts).StoreAsync(
                upload,
                cave,
                SurveyUploadImport.Compiled(project, scaffold.ExpectedOutputs, compiled.Produced, log, logText, asked.MapScale),
                scaffold.ExpectedOutputs.Count,
                scaffold.SketchesDrawn.Count > 0,
                linksSkipped: 0,
                ct);

            // The reading of the model was queued with it; the run does not wait for it, and the
            // model's own status says when it is done.
            stage = SurveyUploadStage.Read;
            await SurveyUploadWrites.SucceedAsync(db, upload.Id, stage, compiledNote, ct);
            await NotifyAsync(upload, succeeded: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The host is stopping, which is not this upload's verdict: the row stays running and
            // the job is handed back at the next start. What a scan's run left with a worker stays
            // with the worker, to be taken up then.
            throw;
        }
        catch (ScanRunTakenOverException e)
        {
            LogTakenOver(e);
        }
        catch (ScanRunStoppedException)
        {
            // The job did what was asked of it, so it ends as done and not as failed.
            await StopScanAsync(scan!, upload, stage, ct);
        }
        catch (Exception e) when (RunsAgainAfter(job, e, ct))
        {
            // Nothing is written about it, neither on the step nor on the upload, which goes on being
            // processed: the queue puts the job back, and the run is taken up where it is now.
            logger.LogWarning(
                "Survey upload {UploadId} lost the database at {Stage}; its run is taken up again shortly", upload.Id, stage);
            throw;
        }
        catch (SurveyPipelineException e)
        {
            // Not given up because the host is stopping: a verdict that is lost is hours of work
            // done again to reach it a second time.
            if (!await EndScanAsync(scan, e.Code, CancellationToken.None))
            {
                return;
            }

            logger.LogInformation("Survey upload {UploadId} stopped at {Stage}: {Code}", upload.Id, stage, e.Code);
            await SurveyUploadWrites.FailAsync(db, upload.Id, stage, e.Code, e.Message, CancellationToken.None);
            await NotifyAsync(upload, succeeded: false);
            throw new InvalidOperationException($"Survey upload {upload.Id} stopped at {stage}: {e.Code}.");
        }
        catch (Exception e)
        {
            // A defect rather than something about the survey. The whole of it goes to the server's
            // log, which is the operator's; the row says only that it happened, because the inside
            // of the server is not the uploader's to read.
            logger.LogError(e, "Survey upload {UploadId} failed unexpectedly at {Stage}", upload.Id, stage);
            if (!await EndScanAsync(scan, SurveyPipelineFailures.Unexpected, ct))
            {
                return;
            }

            // A compile whose processes could not be confirmed ended: what is in its directory may
            // still be changing, so it is left as it is rather than walked and deleted.
            keepRunDirectory = e is SurveyCompileUnsettledException;
            await SurveyUploadWrites.FailAsync(
                db,
                upload.Id,
                stage,
                SurveyPipelineFailures.Unexpected,
                "Something went wrong that this run did not expect. The files are archived; the server's log has the rest.",
                CancellationToken.None);
            await NotifyAsync(upload, succeeded: false);
            throw new InvalidOperationException($"Survey upload {upload.Id} failed unexpectedly at {stage}.", e);
        }
        finally
        {
            if (scan is not null)
            {
                await ReleaseComparisonsAsync(upload.Id, ct);
            }

            if (runDirectory is not null && !keepRunDirectory)
            {
                DeleteRunDirectory(runDirectory);
            }
        }
    }

    /// <summary>
    /// Lets the comparisons with a survey go on that waited for this run to prepare the scan, however
    /// it ended: each finds what the run made, or says that it made nothing. While the scan is still
    /// being processed, by another process or by this one again, they go on waiting by themselves.
    /// Never turns a finished run into a failed one.
    /// </summary>
    private async Task ReleaseComparisonsAsync(Guid uploadId, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            // The host is stopping: the run is taken up again and ends then, or finds that it has ended.
            return;
        }

        try
        {
            // Whatever a failed stage left half-added must not ride along with this save.
            db.ChangeTracker.Clear();
            await ScanComparisons.QueueWaitingAsync(db, uploadId, ct);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "The comparisons waiting for survey upload {UploadId} could not be queued", uploadId);
        }
    }

    /// <summary>
    /// Ends the step a failed scan's run still has open, before the upload is said to have failed.
    /// Answers false when the run is no longer this process's: how it ends is then for whoever took
    /// it up to say, and nothing is written about it here.
    /// </summary>
    private async Task<bool> EndScanAsync(ScanRun? scan, string failure, CancellationToken ct)
    {
        if (scan is null)
        {
            return true;
        }

        try
        {
            await pointClouds.EndRunAsync(scan, failure, ct);
            return true;
        }
        catch (ScanRunTakenOverException e)
        {
            LogTakenOver(e);
            return false;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // The upload's own failure is what somebody is waiting to be told; a step left open is
            // closed by the next run of the scan.
            logger.LogWarning(e, "The step survey upload {UploadId} was in could not be closed", scan.UploadId);
            return true;
        }
    }

    /// <summary>
    /// Ends a scan's run that somebody asked to stop: the step it was in is called off, and the
    /// upload says that it was stopped, and where. What the finished steps made is not touched.
    /// </summary>
    /// <remarks>
    /// The upload is told last. Until then nobody can ask for another run, so none finds this one's
    /// step still open or its job still with the worker. A database that is out of reach for the
    /// moment is asked again for a while: the run is over, and an upload left saying that it runs is
    /// one nobody could ever start again. If the application is stopped in the middle of this, the
    /// request to stop still stands on the row, and the run taken up again comes straight here.
    /// </remarks>
    private async Task StopScanAsync(ScanRun scan, SurveyUpload upload, SurveyUploadStage stage, CancellationToken ct)
    {
        Guid? stoppedBy;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                stoppedBy = await db.SurveyUploads.AsNoTracking()
                    .Where(u => u.Id == upload.Id).Select(u => u.StopRequestedBy).FirstOrDefaultAsync(ct);
                await pointClouds.StopRunAsync(scan, ct);
                await pointClouds.HeldAsync(
                    scan,
                    token => SurveyUploadWrites.FailAsync(
                        db, upload.Id, stage, SurveyPipelineFailures.Stopped, SurveyPipelineNotes.Stopped, token),
                    ct);
                break;
            }
            catch (ScanRunTakenOverException e)
            {
                LogTakenOver(e);
                return;
            }
            catch (Exception e) when (!ct.IsCancellationRequested && attempt < StopAttempts && JobRetry.IsPassing(e))
            {
                logger.LogWarning(e, "The run of survey upload {UploadId} could not be ended as stopped yet", upload.Id);
                await Task.Delay(StopRetryDelay, ct);
            }
        }

        logger.LogInformation("Survey upload {UploadId} was stopped at {Stage}, as asked", upload.Id, stage);
        if (SurveyUploadNotices.TellsOfStop(upload, stoppedBy))
        {
            await NotifyAsync(upload, succeeded: false);
        }
    }

    private void LogTakenOver(ScanRunTakenOverException e) =>
        logger.LogWarning("A scan's run was given up without a verdict: {Reason}", e.Message);

    /// <summary>
    /// Tells the uploader that the scan has been processed, unless the run only prepared it for a
    /// comparison: that is as finished as it was before, and whoever compares sees the figures.
    /// </summary>
    private Task NotifyOfScanAsync(SurveyUpload upload) =>
        PointCloudRecipes.HasOutline(ScanRecipes.FromOptionsJson(upload.Options)) ? Task.CompletedTask : NotifyAsync(upload, succeeded: true);

    /// <summary>
    /// Tells the uploader the run ended, and how, with a link to the page it is watched on. The
    /// job names no requester, so this is the only notice an upload sends. Its words are the
    /// survey's title and the cave's name and nothing else; the run's own messages are left on the
    /// page, because the compiler's words over the caver's files can name stations and positions.
    /// Addressed to the cave, so whether the reader may still open it is decided when they read
    /// it. A notice that cannot be queued is logged and never turns a finished run into a failed
    /// one.
    /// </summary>
    private async Task NotifyAsync(SurveyUpload upload, bool succeeded)
    {
        try
        {
            // Whatever a failed stage left half-added must not ride along with the notice's save.
            db.ChangeTracker.Clear();
            await SurveyUploadNotices.QueueAsync(db, upload, succeeded, CancellationToken.None);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Could not queue the notice for survey upload {UploadId}", upload.Id);
        }
    }

    /// <summary>
    /// The scaffold stage: the uploaded survey and its sketches, as the compiler is to read them,
    /// with the configuration that names the outputs asked for.
    /// </summary>
    private async Task<SurveyScaffold> ScaffoldAsync(
        SurveyUpload upload,
        SurveyUploadRunOptions asked,
        IReadOnlyList<ArchivedFile> archived,
        TopoDroidSurveyFacts facts,
        string project,
        CancellationToken ct)
    {
        var surveys = archived.Where(f => f.Role == SurveyUploadFileRole.TherionSource).ToList();
        if (surveys.Count == 0)
        {
            throw new SurveyPipelineException(
                SurveyPipelineFailures.SourceMissing,
                "Compiling was asked for, but no Therion survey file (.th) came with the upload.");
        }

        if (surveys.Count > 1)
        {
            throw new SurveyPipelineException(
                SurveyPipelineFailures.SourceInvalid,
                "The upload holds more than one Therion survey file (.th); one survey is compiled at a time.");
        }

        var sketches = new List<UploadedTherionFile>();
        foreach (var sketch in archived.Where(f => f.Role == SurveyUploadFileRole.TherionSketch))
        {
            sketches.Add(new UploadedTherionFile(sketch.Name, await ReadTextAsync(sketch.StoragePath, ct)));
        }

        var input = new SurveyScaffoldInput(
            new UploadedTherionFile(surveys[0].Name, await ReadTextAsync(surveys[0].StoragePath, ct)),
            sketches,
            asked.Outputs.Count > 0 ? asked.Outputs : options.Value.DefaultOutputList(),
            asked.MapScale,
            upload.SurveyTitle,
            facts.FixedPoints.FirstOrDefault());

        return SurveyUploadScaffold.Write(project, input);
    }

    /// <summary>The generated survey around the uploaded one, relative to the project; null when none was written.</summary>
    private static string? WrapperOf(SurveyScaffold scaffold) =>
        scaffold.GeneratedFiles.FirstOrDefault(f =>
            !string.Equals(f, scaffold.ConfigFileName, StringComparison.Ordinal)
            && f.EndsWith(".th", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The compile stage: the project through the installation's compiler, judged by its log.
    /// Answers the outputs the log says were written in full, and what the log says.
    /// </summary>
    private async Task<(OutputReconciliation Reconciled, TherionLogSummary? Log, string LogText)> CompileAsync(
        SurveyUpload upload, Feature cave, string project, SurveyScaffold scaffold, CancellationToken ct)
    {
        var uploadId = upload.Id;
        await SurveyUploadWrites.ProgressAsync(
            db, uploadId, SurveyUploadStage.Compile, SurveyPipelineProgress.Band(SurveyUploadStage.Compile).Start,
            "Compiling with Therion.", ct);

        var timeout = compilerOptions.Value.Timeout;
        var latest = new LatestProgress();
        SurveyCompileResult result;
        try
        {
            // A turn at the compiler first, as a repository build takes one: the compile's own time
            // starts once it is held. Waiting too long is the compiler being unavailable for now.
            using var turn = turns.TryTake() ?? await WaitForTurnAsync(uploadId, ct);
            if (turn is null)
            {
                throw new SurveyCompilerUnavailableException("No turn at the compiler came in time.");
            }

            // The compile is tied to its turn: whatever ends the watch below early — a progress write
            // that fails, the host stopping — stops the compile and waits for it to end before the
            // turn is given back. A compile still running with its turn returned would run beside
            // the next one that turn lets in.
            using var compiling = CancellationTokenSource.CreateLinkedTokenSource(ct);

            // Stamped with the upload's own time, so the same upload compiled again gives the same bytes.
            var epoch = CompileEpoch.For(upload.CreatedAt, upload.CreatedAt);
            var running = MarkingUnsettledAsync(compiler.CompileAsync(
                new SurveyCompileRequest(project, scaffold.ConfigFileName, timeout, epoch, RunsAlone: turns.RunsAlone),
                latest,
                compiling.Token));
            try
            {
                // The compiler reports from the threads reading its output; the database is written
                // from here only, every few seconds, with the latest of what it said.
                SurveyCompileProgress? written = null;
                while (!running.IsCompleted)
                {
                    await Task.WhenAny(running, Task.Delay(ProgressInterval, ct));
                    if (latest.Value is { } now && now != written)
                    {
                        written = now;
                        await SurveyUploadWrites.ProgressAsync(
                            db, uploadId, SurveyUploadStage.Compile, SurveyPipelineProgress.Overall(SurveyUploadStage.Compile, now.Percent),
                            $"Compiling with Therion: {now.Stage}.", ct);
                    }
                }
            }
            catch
            {
                await compiling.CancelAsync();
                try
                {
                    await running;
                }
                catch (Exception e)
                {
                    // What the stopped compile says is not this failure's account; the failure that
                    // ended the watch is what goes on.
                    logger.LogDebug(e, "Survey upload {UploadId}: the compile stopped with the run ended", uploadId);
                }

                throw;
            }

            result = await running;
        }
        catch (TimeoutException)
        {
            // Whatever log Therion had written by then is the only account of how far it got. The
            // compile wrote it, so it is read as any file a compile wrote: never through a link,
            // never anything but an ordinary file, and no more of it than a log is allowed.
            var partial = Path.Combine(project, SandboxedTherionRunner.LogFileName);
            if (await UntrustedFiles.ReadHeadAsync(project, partial, LocalSurveyCompiler.MaxLogBytes, ct) is { } partialLog)
            {
                await artefacts.StoreLogAsync(upload, cave, project, partialLog, null, ct);
            }

            throw new SurveyPipelineException(
                SurveyPipelineFailures.CompileTimeout,
                $"Therion did not finish within {timeout.TotalMinutes:0.#} minutes and was stopped.");
        }
        catch (SurveyCompileRunTooLargeException)
        {
            // A compile that writes without end is stopped before it fills the disk other compiles
            // share; it is a compile that failed, said in the code's own sentence.
            throw new SurveyPipelineException(
                SurveyPipelineFailures.CompileFailed,
                "Therion wrote more than a compile may hold and was stopped.");
        }
        catch (SurveyCompilerUnavailableException e)
        {
            // The installation's compiler service is down or says it cannot compile: a fact about
            // the server, which the operator's log gets in full and the uploader as a sentence
            // saying a rerun will do once it is back.
            logger.LogWarning("Survey upload {UploadId} was not compiled: {Reason}", uploadId, e.Message);
            throw new SurveyPipelineException(
                SurveyPipelineFailures.CompilerUnavailable,
                "The survey compiler is not available at the moment; run the upload again later.");
        }

        await SurveyUploadWrites.RecordCompileAsync(db, uploadId, compiler.Version, result.OutputTail, ct);
        if (result.IniLinesDropped > 0)
        {
            // An upload's project is laid out by the server, which writes no therion.ini at its
            // top: lines dropped from one say something put a file there that should not be.
            logger.LogWarning(
                "Survey upload {UploadId}: {Count} lines of a therion.ini at the top of its project were left out of the compile",
                uploadId, result.IniLinesDropped);
        }

        var log = TherionLogParser.LooksLikeTherionLog(SandboxedTherionRunner.LogFileName, result.LogText)
            ? TherionLogParser.Parse(result.LogText)
            : null;
        var reconciled = OutputReconciler.Reconcile(
            scaffold.ExpectedOutputs.Select(o => o.RelativePath), log?.OutputFiles ?? [], project);

        var verdict = SurveyCompileOutcome.Judge(result.ExitCode, log is null || log.Outcome == TherionLogOutcome.Failed, reconciled.Produced.Count);
        if (verdict != SurveyCompileVerdict.Succeeded && !string.IsNullOrEmpty(result.LogText))
        {
            // The whole log of a failed compile is kept with the version — the tail on the status
            // row is the last few lines, and the error is usually further up.
            await artefacts.StoreLogAsync(upload, cave, project, result.LogText, null, ct);
        }

        switch (verdict)
        {
            case SurveyCompileVerdict.CompilerFailed:
                // Therion's own words stay in the log tail, which only those who may change the
                // cave read: an error line can quote the survey line it stopped at, fix and all.
                throw new SurveyPipelineException(
                    SurveyPipelineFailures.CompileFailed,
                    log is null
                        ? "Therion stopped without writing its log."
                        : $"Therion could not compile the survey ({log.Errors.Count()} errors). The log tail has what it said.");
            case SurveyCompileVerdict.NothingProduced:
                throw new SurveyPipelineException(
                    SurveyPipelineFailures.OutputMissing,
                    "Therion compiled the survey but wrote none of the outputs asked for.");
        }

        return (reconciled, log, result.LogText);
    }

    /// <summary>
    /// The compile, telling the turns when it ended unsettled — however its end is then taken, the
    /// failure that stopped the watch included — so the compiles after it are not said to run alone
    /// while what it left may still run.
    /// </summary>
    private async Task<SurveyCompileResult> MarkingUnsettledAsync(Task<SurveyCompileResult> compile)
    {
        try
        {
            return await compile;
        }
        catch (SurveyCompileUnsettledException)
        {
            turns.MarkUnsettled();
            throw;
        }
    }

    /// <summary>Says the upload waits for a free compiler, waits for a turn, and says it compiles once it has one; null when none came in time.</summary>
    private async Task<IDisposable?> WaitForTurnAsync(Guid uploadId, CancellationToken ct)
    {
        await SurveyUploadWrites.ProgressAsync(
            db, uploadId, SurveyUploadStage.Compile, SurveyPipelineProgress.Band(SurveyUploadStage.Compile).Start,
            StepProgressCodes.Words(StepProgressCodes.CompileWaiting)!, ct);
        var turn = await turns.WaitAsync(pipelineOptions.Value.EffectiveCompileQueueWait, ct);
        if (turn is null)
        {
            return null;
        }

        try
        {
            await SurveyUploadWrites.ProgressAsync(
                db, uploadId, SurveyUploadStage.Compile, SurveyPipelineProgress.Band(SurveyUploadStage.Compile).Start,
                "Compiling with Therion.", ct);
        }
        catch
        {
            turn.Dispose();
            throw;
        }

        return turn;
    }

    private string NewRunDirectory(Guid uploadId)
    {
        var configured = compilerOptions.Value.WorkDir;
        var root = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Path.GetFullPath(filesOptions.Value.Root, AppContext.BaseDirectory), "survey-work")
            : Path.GetFullPath(configured, AppContext.BaseDirectory);
        var run = Path.Combine(root, $"{uploadId:N}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(run);
        return run;
    }

    private void DeleteRunDirectory(string runDirectory)
    {
        try
        {
            Directory.Delete(runDirectory, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "A survey compile directory could not be deleted: {Directory}", runDirectory);
        }
    }

    private async Task<string> ReadTextAsync(string storagePath, CancellationToken ct)
    {
        await using var stream = await OpenAsync(storagePath, ct);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(ct);
    }

    /// <summary>An archived file of the upload and where its bytes are in the store.</summary>
    /// <summary>
    /// A point cloud's run: the header is read and recorded, and then the recipe's worker steps
    /// run — the thinning estimated, the cloud thinned when chosen, the result tiled — when this
    /// server has a worker to run them. Without one, the run ends at the tiling stage with the
    /// same kind of note a survey gets when there is no compiler: the file is archived and
    /// described, and a rerun once a worker is installed carries on from here. Says through
    /// <paramref name="entering"/> which stage it is in before any work of that stage, so that
    /// whoever catches a failure knows where it happened.
    /// </summary>
    private async Task RunPointCloudAsync(
        ScanRun run, SurveyUpload upload, ArchivedFile archive, Action<SurveyUploadStage> entering, CancellationToken ct)
    {
        var stage = SurveyUploadStage.Inspect;
        entering(stage);
        await SurveyUploadWrites.ProgressAsync(
            db, upload.Id, stage, SurveyPipelineProgress.Band(stage).Start, "Reading the point cloud's header.", ct);

        PointCloudFacts facts;
        await using (var cloud = await OpenAsync(archive.StoragePath, ct))
        {
            facts = PointCloudUploadRun.Inspect(cloud);
        }

        // What an earlier run's processing wrote is read before the header's facts are written
        // over it, and written again with them: a rerun that reuses that processing carries its
        // facts across, and a run stopped and taken up again while it waits for a worker — more than
        // once, over some hours — still finds what its finished steps said.
        var earlier = PointCloudFacts.FromJson(await db.SurveyModels.AsNoTracking()
            .Where(m => m.SurveyUploadId == upload.Id && m.PointCloud != null)
            .Select(m => m.PointCloud)
            .FirstOrDefaultAsync(ct));
        var model = await PointCloudUploadRun.RecordAsync(
            db, upload, new ArchivedPointCloud(archive.RowId, archive.Name, archive.FileId, archive.SizeBytes, archive.Sha256), facts.WithProcessingOf(earlier), ct);

        if (!pointClouds.Enabled)
        {
            stage = SurveyUploadStage.Tile;
            entering(stage);
            await SurveyUploadWrites.ProgressAsync(
                db, upload.Id, stage, SurveyPipelineProgress.Band(stage).Start, "Tiling the point cloud.", ct);
            await pointClouds.EndRunAsync(run, failure: null, ct);
            await SurveyUploadWrites.SucceedAsync(db, upload.Id, stage, SurveyPipelineNotes.NoTiler, ct);
            return;
        }

        var recipe = ScanRecipes.FromOptionsJson(upload.Options)
            ?? throw new SurveyPipelineException(SurveyPipelineFailures.Unexpected, "The upload carries no recipe to run.");
        if (recipe.Waiting is not null)
        {
            // A wait for a step done elsewhere is over once a run starts; it waits again, with
            // what it then waits for, if it reaches that step without its products. A step asked to
            // be done again stays asked for: this run may be stopped and taken up again, and has to
            // find what it was asked. Whoever queues the next run takes it off.
            recipe = recipe with { Waiting = null };
            var started = ScanRecipes.ToOptionsJson(recipe);
            await db.SurveyUploads.Where(u => u.Id == upload.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Options, started), ct);
        }

        var outcome = await pointClouds.RunAsync(run, upload, model, facts, earlier, recipe, entering, ct);
        if (outcome.AwaitingExternal is { } waitingFor)
        {
            await SurveyUploadWrites.AwaitExternalAsync(db, upload.Id, SurveyPipelineNotes.AwaitingExternal(waitingFor), ct);
            return;
        }

        if (outcome.ChoiceNeeded)
        {
            // Stopped after the estimate, at its own stage: the table and the advice are on the
            // scan, and the rerun that brings the choice picks up from here.
            await SurveyUploadWrites.SucceedAsync(
                db, upload.Id, SurveyUploadStage.Downsample, SurveyPipelineNotes.ChoiceNeeded(outcome.Facts.PointCount), ct);
            return;
        }

        stage = SurveyUploadStage.Store;
        entering(stage);
        var note = outcome.Tiled
            ? SurveyPipelineNotes.Tiled(
                outcome.Facts.DisplayPointCount ?? outcome.Facts.PointCount, outcome.Facts.PointCount, outcome.Facts.TileBytes ?? 0, outcome.TilesReused)
            : SurveyPipelineNotes.NoTiler;
        await SurveyUploadWrites.SucceedAsync(db, upload.Id, stage, note, ct);
    }

    /// <summary>
    /// A raw recording's run: the recording is inspected and its facts recorded on the scan's
    /// model, and then the recipe's worker steps run — odometry, export, the export's check, and
    /// from there a point cloud's steps. Without processing switched on the run ends at the
    /// odometry stage with a note saying so, the recording kept and described, and a rerun once a
    /// worker is installed carries on from here.
    /// </summary>
    private async Task RunRecordingAsync(
        ScanRun run, SurveyUpload upload, IReadOnlyList<ArchivedFile> archived, Action<SurveyUploadStage> entering, CancellationToken ct)
    {
        var stage = SurveyUploadStage.Inspect;
        entering(stage);
        await SurveyUploadWrites.ProgressAsync(
            db, upload.Id, stage, SurveyPipelineProgress.Band(stage, upload.Source).Start, "Inspecting the recording.", ct);

        var files = archived
            .Select(f => new ArchivedRecordingFile(f.Name, f.StoragePath, f.FileId, f.SizeBytes, f.Sha256))
            .ToList();

        // A refined session — the session archive alone, sent as the next version of a scan —
        // has no recording to inspect: the archive is checked to be a session the export can
        // read, and the scan it refines lends its facts until the export replaces them.
        var refined = MandeyeRecording.IsRefinedSession(files.Select(f => f.Name));
        PointCloudFacts facts;
        if (refined)
        {
            if (await PointCloudProcessing.ExternalOutputProblemAsync(
                    ScanArtifactKind.HdmSession, fileStore.GetAbsolutePath(files[0].StoragePath), ct) is { } problem)
            {
                throw new SurveyPipelineException(SurveyPipelineFailures.RecordingInvalid, "The refined session cannot be processed: " + problem);
            }

            facts = await MandeyeUploadRun.RefinedFactsAsync(db, upload, ct);
        }
        else
        {
            facts = await MandeyeUploadRun.InspectAsync(files, OpenAsync, ct);
        }

        // What an earlier run wrote — the export's header, the estimate, the tiling — is read
        // before the recording's facts are written over it, so a rerun that reuses that
        // processing carries it across.
        var earlier = PointCloudFacts.FromJson(await db.SurveyModels.AsNoTracking()
            .Where(m => m.SurveyUploadId == upload.Id && m.PointCloud != null)
            .Select(m => m.PointCloud)
            .FirstOrDefaultAsync(ct));
        var model = refined
            ? await MandeyeUploadRun.RecordSessionAsync(db, upload, files[0], facts, ct)
            : await MandeyeUploadRun.RecordAsync(db, upload, files, facts, ct);

        if (!pointClouds.Enabled)
        {
            stage = refined ? SurveyUploadStage.Export : SurveyUploadStage.Odometry;
            entering(stage);
            await pointClouds.EndRunAsync(run, failure: null, ct);
            await SurveyUploadWrites.SucceedAsync(db, upload.Id, stage, SurveyPipelineNotes.NoOdometry, ct);
            return;
        }

        var recipe = ScanRecipes.FromOptionsJson(upload.Options)
            ?? throw new SurveyPipelineException(SurveyPipelineFailures.Unexpected, "The upload carries no recipe to run.");
        if (recipe.Waiting is not null)
        {
            // As for a point cloud: a wait for a step done elsewhere ends when a run starts, and a
            // step asked to be done again stays asked for while this run may be taken up again.
            recipe = recipe with { Waiting = null };
            var started = ScanRecipes.ToOptionsJson(recipe);
            await db.SurveyUploads.Where(u => u.Id == upload.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Options, started), ct);
        }

        var outcome = await pointClouds.RunAsync(run, upload, model, facts, earlier, recipe, entering, ct);
        if (outcome.AwaitingExternal is { } waitingFor)
        {
            // Stopped before a step done on another computer: its inputs are offered for download,
            // and uploading its outputs queues the run again, which reuses them and carries on.
            await SurveyUploadWrites.AwaitExternalAsync(db, upload.Id, SurveyPipelineNotes.AwaitingExternal(waitingFor), ct);
            return;
        }

        if (outcome.ChoiceNeeded)
        {
            await SurveyUploadWrites.SucceedAsync(
                db, upload.Id, SurveyUploadStage.Downsample, SurveyPipelineNotes.ChoiceNeeded(outcome.Facts.PointCount), ct);
            return;
        }

        stage = SurveyUploadStage.Store;
        entering(stage);
        await SurveyUploadWrites.SucceedAsync(
            db,
            upload.Id,
            stage,
            SurveyPipelineNotes.Tiled(
                outcome.Facts.DisplayPointCount ?? outcome.Facts.PointCount, outcome.Facts.PointCount, outcome.Facts.TileBytes ?? 0, outcome.TilesReused),
            ct);
    }

    private sealed record ArchivedFile(
        Guid RowId, string Name, SurveyUploadFileRole Role, string StoragePath, Guid FileId, long SizeBytes, string Sha256);

    /// <summary>
    /// The archive stage: every declared file archived, its archived bytes still in the store.
    /// Answers each file with where its bytes are.
    /// </summary>
    private async Task<IReadOnlyList<ArchivedFile>> ArchivedFilesAsync(Guid uploadId, CancellationToken ct)
    {
        var files = await db.SurveyUploadFiles.AsNoTracking()
            .Where(f => f.SurveyUploadId == uploadId)
            .Where(f => f.Role == SurveyUploadFileRole.Archive || f.Role == SurveyUploadFileRole.TherionSource
                || f.Role == SurveyUploadFileRole.TherionSketch || f.Role == SurveyUploadFileRole.Other)
            .ToListAsync(ct);

        if (files.Any(f => f.Status != SurveyUploadFileStatus.Stored || f.DocumentId is null || f.Sha256 is null))
        {
            throw Missing();
        }

        var documentIds = files.Select(f => f.DocumentId!.Value).ToList();
        var stored = await (
            from version in db.DocumentVersions.AsNoTracking()
            join blob in db.StoredFiles.AsNoTracking() on version.Id equals blob.DocumentVersionId
            where documentIds.Contains(version.DocumentId) && blob.ConvertedFromFileId == null
            select new { version.DocumentId, blob.Sha256, blob.StoragePath, blob.Id, blob.SizeBytes })
            .ToListAsync(ct);

        var archived = new List<ArchivedFile>();
        foreach (var file in files)
        {
            // The bytes this upload received, by their digest, rather than whatever is the
            // document's current revision now: somebody may have added a revision on the web since.
            var blob = stored
                .FirstOrDefault(s => s.DocumentId == file.DocumentId && string.Equals(s.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase))
                ?? throw Missing();

            await using (await OpenAsync(blob.StoragePath, ct))
            {
            }

            archived.Add(new ArchivedFile(file.Id, file.Name, file.Role, blob.StoragePath, blob.Id, blob.SizeBytes, file.Sha256!));
        }

        return archived.Any(f => f.Role == SurveyUploadFileRole.Archive) ? archived : throw Missing();
    }

    private async Task<Stream> OpenAsync(string storagePath, CancellationToken ct)
    {
        try
        {
            return await fileStore.OpenReadAsync(storagePath, ct);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw Missing();
        }
    }

    private static SurveyPipelineException Missing() =>
        new(SurveyPipelineFailures.FilesMissing, "A file this upload archived can no longer be found on the server.");

    /// <summary>What the run was asked to do, as the upload recorded it; compiling is assumed asked when unreadable.</summary>
    private static SurveyUploadRunOptions RunOptions(SurveyUpload upload)
    {
        try
        {
            return JsonSerializer.Deserialize<SurveyUploadRunOptions>(upload.Options, JsonSerializerOptions.Web)
                ?? new SurveyUploadRunOptions(true, [], SurveyUploadRunOptions.DefaultMapScale);
        }
        catch (JsonException)
        {
            return new SurveyUploadRunOptions(true, [], SurveyUploadRunOptions.DefaultMapScale);
        }
    }

    /// <summary>The latest progress a compiler reported, read and written from different threads.</summary>
    private sealed class LatestProgress : IProgress<SurveyCompileProgress>
    {
        private readonly Lock gate = new();
        private SurveyCompileProgress? value;

        public SurveyCompileProgress? Value => Volatile.Read(ref value);

        /// <summary>Kept only when it is as far as the last or further, so the figure on the status row never falls.</summary>
        public void Report(SurveyCompileProgress progress)
        {
            lock (gate)
            {
                if (progress.Percent >= (value?.Percent ?? 0))
                {
                    Volatile.Write(ref value, progress);
                }
            }
        }
    }
}
