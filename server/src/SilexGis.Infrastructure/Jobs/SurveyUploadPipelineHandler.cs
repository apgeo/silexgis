// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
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
    IOptions<SurveyUploadOptions> options,
    IOptions<SurveyCompilerOptions> compilerOptions,
    IOptions<FilesOptions> filesOptions,
    SurveyUploadArtefactStore artefacts,
    FeatureWriteService features,
    PointCloudProcessing pointClouds,
    IOptions<PipelineOptions> pipelineOptions,
    TimeProvider clock,
    ILogger<SurveyUploadPipelineHandler> logger) : IProcessingJobHandler
{
    /// <summary>How often a running compile's progress is written to the status row.</summary>
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// What the uploader is told when the queue gave the run up: its runner was lost on every
    /// attempt it was allowed, so nothing about the survey was decided.
    /// </summary>
    public const string GivenUpMessage =
        "The run was interrupted on every attempt it was allowed, and was stopped. The files are archived; it can be run again.";

    /// <summary>
    /// The survey archive's kind here; a point cloud's run is queued under a kind of its own so
    /// that it waits on the long-work lane, and is handled by the same code through
    /// <see cref="PointCloudPipelineHandler"/>.
    /// </summary>
    public virtual string Kind => ProcessingJobKinds.SurveyUploadPipeline;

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

        // A run asked for again after this one wrote its verdict and then lost its runner — the
        // upload was finished, so a rerun was allowed — is queued beside it, and the upload's
        // queued state is that run's. Failing it here would drop the run somebody asked for and
        // show them a failure of the one before.
        var others = await db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == Kind && j.Id != job.Id
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))
            .ToListAsync(ct);
        if (others.Any(j => AbandonedJob.PayloadOf<SurveyUploadPipelinePayload>(j)?.SurveyUploadId == payload.SurveyUploadId))
        {
            return;
        }

        if (!await SurveyUploadWrites.GiveUpAsync(db, payload.SurveyUploadId, SurveyPipelineFailures.Unexpected, GivenUpMessage, ct))
        {
            return;
        }

        var upload = await db.SurveyUploads.AsNoTracking().FirstAsync(u => u.Id == payload.SurveyUploadId, ct);
        await QueueNoticeAsync(upload, succeeded: false, ct);
        if (upload.Source == SurveyOrigin.Therion)
        {
            await PipelineRunProgress.UploadEndedAsync(db, upload.Id, clock.GetUtcNow(), ct);
        }
    }

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<SurveyUploadPipelinePayload>(job.Payload, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("The survey upload job names no upload.");

        var upload = await db.SurveyUploads.AsNoTracking().FirstOrDefaultAsync(u => u.Id == payload.SurveyUploadId, ct);
        if (upload is null || !await SurveyUploadWrites.StartAsync(db, upload.Id, ct))
        {
            // Deleted, or no longer waiting for a run: a job left over from a state the upload has
            // since left has nothing to do.
            logger.LogInformation("Survey upload {UploadId} is not waiting for a run; nothing to do", payload.SurveyUploadId);
            return;
        }

        var stage = SurveyUploadStage.Archive;
        string? runDirectory = null;
        try
        {
            var archived = await ArchivedFilesAsync(upload.Id, ct);
            if (upload.Source == SurveyOrigin.Mandeye)
            {
                // A raw recording is every file of the folder, all of them its archive.
                await RunRecordingAsync(upload, archived, reached => stage = reached, ct);
                await NotifyAsync(upload, succeeded: true);
                return;
            }

            var archiveFile = archived.Single(f => f.Role == SurveyUploadFileRole.Archive);
            var archivePath = archiveFile.StoragePath;

            if (upload.Source == SurveyOrigin.Therion)
            {
                // A repository's build: the archive is the snapshot of one commit, compiled with
                // the repository's own configuration.
                await RunRepositoryAsync(upload, archiveFile, reached => stage = reached, made => runDirectory = made, ct);
                await NotifyAsync(upload, succeeded: true);
                return;
            }

            if (upload.Source == SurveyOrigin.PointCloud)
            {
                // The point-cloud run reports each stage it enters, so a failure is recorded at
                // the stage it happened in rather than at the one this method last set.
                await RunPointCloudAsync(upload, archiveFile, reached => stage = reached, ct);
                await NotifyAsync(upload, succeeded: true);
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
            var stored = await artefacts.StoreAsync(upload, cave, Compiled(project, scaffold, compiled, log, logText), ct);

            // The reading of the model was queued with it; the run does not wait for it, and the
            // model's own status says when it is done.
            stage = SurveyUploadStage.Read;
            await SurveyUploadWrites.SucceedAsync(
                db,
                upload.Id,
                stage,
                SurveyPipelineNotes.Compiled(stored.OutputsStored, scaffold.ExpectedOutputs.Count, scaffold.SketchesDrawn.Count > 0)
                    + (stored.LinePlotUnplaced ? SurveyPipelineNotes.ModelUnplaced : "")
                    + (stored.LinePlotCrsUnknown ? SurveyPipelineNotes.ModelCrsUnknown : ""),
                ct);
            await NotifyAsync(upload, succeeded: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The host is stopping, which is not this upload's verdict: the row stays running and
            // the job is handed back at the next start.
            throw;
        }
        catch (SurveyPipelineException e)
        {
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
            if (runDirectory is not null)
            {
                DeleteRunDirectory(runDirectory);
            }
        }
    }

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
            await QueueNoticeAsync(upload, succeeded, CancellationToken.None);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Could not queue the notice for survey upload {UploadId}", upload.Id);
        }

        if (upload.Source == SurveyOrigin.Therion)
        {
            // Saved on its own: a notice that could not be queued must not leave the build it
            // belongs to running for good, which would refuse every later build of the repository.
            try
            {
                db.ChangeTracker.Clear();
                await PipelineRunProgress.UploadEndedAsync(db, upload.Id, clock.GetUtcNow(), CancellationToken.None);
                await db.SaveChangesAsync(CancellationToken.None);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Could not record the end of the repository build of survey upload {UploadId}", upload.Id);
            }
        }
    }

    /// <summary>The uploader's notice, added to the context for the caller's save to write.</summary>
    private async Task QueueNoticeAsync(SurveyUpload upload, bool succeeded, CancellationToken ct)
    {
        var caveName = await db.Features.AsNoTracking()
            .Where(f => f.Id == upload.CaveFeatureId)
            .Select(f => f.Name)
            .FirstOrDefaultAsync(ct);
        var title = await db.CaveSurveys.AsNoTracking()
            .Where(s => s.Id == upload.CaveSurveyId)
            .Select(s => s.Title)
            .FirstOrDefaultAsync(ct) ?? upload.SurveyTitle;

        NotificationQueue.Enqueue(
            db,
            upload.RequestedBy,
            NotificationCategory.JobCompleted,
            succeeded ? MessageTemplateCatalog.NotifySurveyUploadSucceeded : MessageTemplateCatalog.NotifySurveyUploadFailed,
            new Dictionary<string, string>
            {
                ["surveyTitle"] = title,
                ["caveName"] = caveName ?? string.Empty,
                ["url"] = SurveyUploadLinks.StatusPage(upload.CaveFeatureId, upload.CaveSurveyId, upload.Id),
            },
            NotificationTargetKind.Feature,
            upload.CaveFeatureId);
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

    /// <summary>
    /// A repository's build: the commit's snapshot unpacked, the build's configuration written
    /// around the repository's own, compiled and stored as any upload's outputs are.
    /// </summary>
    private async Task RunRepositoryAsync(
        SurveyUpload upload, ArchivedFile snapshot, Action<SurveyUploadStage> reached, Action<string> madeDirectory, CancellationToken ct)
    {
        var build = RepositoryBuildOptions.Read(upload.Options)
            ?? throw new SurveyPipelineException(SurveyPipelineFailures.SourceInvalid, "The build's settings could not be read.");

        await PipelineRunProgress.UploadStartedAsync(db, upload.Id, clock.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);

        var stage = SurveyUploadStage.Unpack;
        reached(stage);
        await SurveyUploadWrites.ProgressAsync(
            db, upload.Id, stage, SurveyPipelineProgress.Band(stage).Start, "Unpacking the repository.", ct);
        var runDirectory = NewRunDirectory(upload.Id);
        madeDirectory(runDirectory);
        var project = Path.Combine(runDirectory, "project");

        RepositorySnapshotReading unpacked;
        await using (var stream = await OpenAsync(snapshot.StoragePath, ct))
        {
            unpacked = await RepositorySnapshot.ExtractAsync(
                stream, project, pipelineOptions.Value.MaxRepositoryBytes, pipelineOptions.Value.MaxRepositoryFiles, ct);
        }

        if (SurveyPipelineNotes.WithoutCompiling(build.Compile, compiler.IsAvailable) is { } note)
        {
            await SurveyUploadWrites.SucceedAsync(db, upload.Id, stage, note, ct);
            return;
        }

        // A repository's configuration is the project's own, layouts and inputs included: TeX in a
        // layout's code block reads files and an input's exports write them. Compiled only where
        // the compiler can reach nothing but the build's own directory.
        if (!compiler.Confined)
        {
            await SurveyUploadWrites.SucceedAsync(db, upload.Id, stage, SurveyPipelineNotes.CompilerUnconfined, ct);
            return;
        }

        stage = SurveyUploadStage.Scaffold;
        reached(stage);
        await SurveyUploadWrites.ProgressAsync(
            db, upload.Id, stage, SurveyPipelineProgress.Band(stage).Start, "Preparing the build.", ct);
        var outputs = build.Outputs.Count > 0 ? build.Outputs : options.Value.DefaultOutputList();
        var scaffold = RepositoryScaffold.Write(project, build.Thconfig, outputs, build.MapScale);

        var cave = await db.Features.AsNoTracking().FirstAsync(f => f.Id == upload.CaveFeatureId, ct);
        await artefacts.StoreInputsAsync(upload, cave, project, scaffold.ConfigFileName, null, ct);

        stage = SurveyUploadStage.Compile;
        reached(stage);
        var (compiled, log, logText) = await CompileAsync(upload, cave, project, scaffold, ct);

        stage = SurveyUploadStage.Store;
        reached(stage);
        await SurveyUploadWrites.ProgressAsync(
            db, upload.Id, stage, SurveyPipelineProgress.Band(stage).Start, "Storing what Therion produced.", ct);
        var stored = await artefacts.StoreAsync(upload, cave, Compiled(project, scaffold, compiled, log, logText), ct);

        stage = SurveyUploadStage.Read;
        reached(stage);
        await SurveyUploadWrites.SucceedAsync(
            db,
            upload.Id,
            stage,
            SurveyPipelineNotes.Compiled(stored.OutputsStored, scaffold.ExpectedOutputs.Count, sketchesDrawn: true)
                + (unpacked.LinksSkipped > 0 ? SurveyPipelineNotes.LinksSkipped(unpacked.LinksSkipped) : "")
                + (stored.LinePlotUnplaced ? SurveyPipelineNotes.ModelUnplaced : "")
                + (stored.LinePlotCrsUnknown ? SurveyPipelineNotes.ModelCrsUnknown : ""),
            ct);
    }

    /// <summary>The generated survey around the uploaded one, relative to the project; null when none was written.</summary>
    private static string? WrapperOf(SurveyScaffold scaffold) =>
        scaffold.GeneratedFiles.FirstOrDefault(f =>
            !string.Equals(f, scaffold.ConfigFileName, StringComparison.Ordinal)
            && f.EndsWith(".th", StringComparison.OrdinalIgnoreCase));

    /// <summary>What the compile left for the store stage, each output under its catalogue name.</summary>
    private static SurveyCompiledProject Compiled(
        string project, SurveyScaffold scaffold, OutputReconciliation compiled, TherionLogSummary? log, string logText)
    {
        var produced = compiled.Produced.ToHashSet(StringComparer.Ordinal);
        var epsg = TherionCoordinateSystems.EpsgOf(log?.OutputCoordinateSystem);
        return new SurveyCompiledProject(
            project,
            [.. scaffold.ExpectedOutputs.Where(e => produced.Contains(e.RelativePath)).Select(e => new SurveyProducedOutput(e.Name, e.RelativePath))],
            [.. scaffold.ExpectedOutputs.Where(e => !produced.Contains(e.RelativePath)).Select(e => new SurveyProducedOutput(e.Name, e.RelativePath))],
            string.IsNullOrEmpty(logText) ? null : logText,
            epsg,
            // A log that names an output coordinate system is a survey with a position; when no
            // EPSG code is known for it, that is a different fact from a survey fixed nowhere.
            CoordinateSystemUnknown: epsg is null && !string.IsNullOrWhiteSpace(log?.OutputCoordinateSystem));
    }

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
            var running = compiler.CompileAsync(new SurveyCompileRequest(project, scaffold.ConfigFileName, timeout), latest, ct);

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

            result = await running;
        }
        catch (TimeoutException)
        {
            // Whatever log Therion had written by then is the only account of how far it got.
            var partial = Path.Combine(project, SandboxedTherionRunner.LogFileName);
            if (File.Exists(partial))
            {
                await artefacts.StoreLogAsync(upload, cave, project, await File.ReadAllTextAsync(partial, ct), null, ct);
            }

            throw new SurveyPipelineException(
                SurveyPipelineFailures.CompileTimeout,
                $"Therion did not finish within {timeout.TotalMinutes:0.#} minutes and was stopped.");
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
        SurveyUpload upload, ArchivedFile archive, Action<SurveyUploadStage> entering, CancellationToken ct)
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
        // over it, so a rerun that reuses that processing can carry its facts across.
        var earlier = PointCloudFacts.FromJson(await db.SurveyModels.AsNoTracking()
            .Where(m => m.SurveyUploadId == upload.Id && m.PointCloud != null)
            .Select(m => m.PointCloud)
            .FirstOrDefaultAsync(ct));
        var model = await PointCloudUploadRun.RecordAsync(
            db, upload, new ArchivedPointCloud(archive.RowId, archive.Name, archive.FileId, archive.SizeBytes, archive.Sha256), facts, ct);

        if (!pointClouds.Enabled)
        {
            stage = SurveyUploadStage.Tile;
            entering(stage);
            await SurveyUploadWrites.ProgressAsync(
                db, upload.Id, stage, SurveyPipelineProgress.Band(stage).Start, "Tiling the point cloud.", ct);
            await SurveyUploadWrites.SucceedAsync(db, upload.Id, stage, SurveyPipelineNotes.NoTiler, ct);
            return;
        }

        var recipe = ScanRecipes.FromOptionsJson(upload.Options)
            ?? throw new SurveyPipelineException(SurveyPipelineFailures.Unexpected, "The upload carries no recipe to run.");
        if (recipe.RerunFrom is not null || recipe.Waiting is not null)
        {
            // A step asked to be done again is done again by this run and no other: the request
            // is taken off the stored recipe now, so a later plain rerun reuses as it always did.
            // A wait for a step done elsewhere is over once a run starts; it waits again, with
            // what it then waits for, if it reaches that step without its products.
            var once = ScanRecipes.ToOptionsJson(recipe with { RerunFrom = null, Waiting = null });
            await db.SurveyUploads.Where(u => u.Id == upload.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Options, once), ct);
            recipe = recipe with { Waiting = null };
        }

        var outcome = await pointClouds.RunAsync(upload, model, facts, earlier, recipe, entering, ct);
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
        SurveyUpload upload, IReadOnlyList<ArchivedFile> archived, Action<SurveyUploadStage> entering, CancellationToken ct)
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
            await SurveyUploadWrites.SucceedAsync(db, upload.Id, stage, SurveyPipelineNotes.NoOdometry, ct);
            return;
        }

        var recipe = ScanRecipes.FromOptionsJson(upload.Options)
            ?? throw new SurveyPipelineException(SurveyPipelineFailures.Unexpected, "The upload carries no recipe to run.");
        if (recipe.RerunFrom is not null || recipe.Waiting is not null)
        {
            // As for a point cloud: a step asked to be done again is done again by this run only,
            // and a wait for a step done elsewhere ends when a run starts.
            var once = ScanRecipes.ToOptionsJson(recipe with { RerunFrom = null, Waiting = null });
            await db.SurveyUploads.Where(u => u.Id == upload.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Options, once), ct);
            recipe = recipe with { Waiting = null };
        }

        var outcome = await pointClouds.RunAsync(upload, model, facts, earlier, recipe, entering, ct);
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
        private SurveyCompileProgress? value;

        public SurveyCompileProgress? Value => Volatile.Read(ref value);

        public void Report(SurveyCompileProgress progress) => Volatile.Write(ref value, progress);
    }
}
