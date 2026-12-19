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
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Runners;
using SilexGis.Infrastructure.Surveys;
using Therion.Build;

namespace SilexGis.Infrastructure.Pipelines.Steps;

/// <summary>
/// <c>ingest.upload@3</c>: a compiled build as the next version of the project's survey — the
/// commit's snapshot archived as the version's source and what Therion wrote stored as the
/// version's outputs, exactly as an upload's own run stores them. <c>ingest.archive@1</c>, a build
/// this installation cannot compile, runs the same code through <see cref="IngestArchiveStep"/>.
/// </summary>
/// <remarks>
/// <para>
/// The version is made once per run, in one transaction under the run's lock, and the run names it
/// at once; an attempt that starts again — after a restart, or a failure in passing — carries on
/// with that version rather than making a second. A version that has already ended is what the step
/// ends with: a failed import stays failed on the build that made it.
/// </para>
/// <para>
/// The snapshot is archived as a survey source of the cave, so it is withheld exactly as the cave's
/// other survey sources are: a Therion project holds fixed points. Whoever asked for the build is
/// told when the version is ready; a failure is told once, by the build.
/// </para>
/// </remarks>
public sealed class IngestUploadStep(
    SilexGisDbContext db,
    ContentIntake intake,
    DocumentWriteService documents,
    SurveyUploadArtefactStore artefacts,
    IOptions<PipelineOptions> options,
    TimeProvider clock,
    ILogger<IngestUploadStep> logger) : IApiStep
{
    public string Type => PipelineSteps.IngestUpload;

    public async Task<StepResult> ExecuteAsync(ApiStepContext context, CancellationToken ct)
    {
        var request = context.Request;
        var mode = Parameter(request.Parameters, "mode") ?? PipelinePlanner.CompiledMode;
        var target = Parameter(request.Parameters, "target");
        var run = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == request.RunId, ct);
        var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == context.ProjectId, ct);
        var plan = run.Plan is null ? null : RunPlan.Parse(run.Plan);
        var compile = plan?.Steps.FirstOrDefault(s => s.Type == PipelineSteps.TherionCompile && s.Target == target);
        var build = BuildOf(run, mode, target, request.Parameters);
        if (build is null || (mode == PipelinePlanner.CompiledMode && compile is null))
        {
            throw new ApiStepRefusal(PipelineFailureSentences.StepRefusedInput, "The build's settings could not be read from its plan.");
        }

        var sources = InputPath(context, "source").ToList();
        if (sources.Count != 1)
        {
            throw new ApiStepRefusal(PipelineFailureSentences.InputRefused, "The import was not given one snapshot.");
        }

        var snapshot = sources[0];

        var upload = await UploadOfAsync(run, project, build, snapshot.Full, context.RequestedBy, ct);
        switch (upload.Status)
        {
            case SurveyUploadStatus.Succeeded:
                return Done(request, upload.Id, mode);
            case SurveyUploadStatus.Failed:
                return Failed(request, upload.ErrorCode);
        }

        if (!await SurveyUploadWrites.StartAsync(db, upload.Id, ct))
        {
            return Failed(request, SurveyPipelineFailures.Unexpected);
        }

        var stage = SurveyUploadStage.Unpack;
        try
        {
            if (mode == PipelinePlanner.ArchiveMode)
            {
                await ArchiveAsync(context, upload, snapshot.Full, plan, ct);
            }
            else
            {
                stage = SurveyUploadStage.Store;
                await ImportAsync(context, run, upload, build, compile!, ct);
            }

            return Done(request, upload.Id, mode);
        }
        catch (SurveyPipelineException e)
        {
            logger.LogInformation("The import of run {RunId} stopped at {Stage}: {Code}", run.Id, stage, e.Code);
            await SurveyUploadWrites.FailAsync(db, upload.Id, stage, e.Code, e.Message, CancellationToken.None);
            context.Log.Write(StepLogStreams.Engine, e.Message + "\n");
            return Failed(request, e.Code);
        }
        catch (ApiStepRefusal e)
        {
            // The step is refused with this code; the version it started ends with the same one
            // rather than staying started for good.
            logger.LogInformation("The import of run {RunId} refused what it was given at {Stage}: {Code}", run.Id, stage, e.Code);
            await SurveyUploadWrites.FailAsync(db, upload.Id, stage, e.Code, e.Message, CancellationToken.None);
            throw;
        }
        catch (Exception e) when (e is not (OperationCanceledException or ApiStepRefusal) && !JobRetry.IsPassing(e))
        {
            logger.LogError(e, "The import of run {RunId} failed unexpectedly at {Stage}", run.Id, stage);
            await SurveyUploadWrites.FailAsync(
                db, upload.Id, stage, SurveyPipelineFailures.Unexpected,
                "Something went wrong that this run did not expect. The files are archived; the server's log has the rest.",
                CancellationToken.None);
            return Failed(request, SurveyPipelineFailures.Unexpected);
        }
    }

    /// <summary>
    /// An earlier import stands in for this one only while the version it made is still there,
    /// finished, and the survey's newest: no succeeded version of the same survey is later than it.
    /// </summary>
    /// <remarks>
    /// An import's key does not hold the commit, so a commit that goes back to earlier content has
    /// the key of the import that content once made. Reusing that import would end the build saying
    /// nothing changed and leave a later version — of the content the repository no longer has, or a
    /// device's upload — as the survey's newest. So the import runs again and makes a new version,
    /// from the reused compile's outputs when the compile was reused.
    /// </remarks>
    public async Task<bool> StillHoldsAsync(JsonElement resultData, CancellationToken ct)
    {
        if (resultData.ValueKind != JsonValueKind.Object
            || !resultData.TryGetProperty("surveyUploadId", out var id) || id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var uploadId))
        {
            return false;
        }

        var made = await db.SurveyUploads.AsNoTracking()
            .Where(u => u.Id == uploadId && u.Status == SurveyUploadStatus.Succeeded)
            .Select(u => new { u.CaveSurveyId, u.VersionAt })
            .FirstOrDefaultAsync(ct);
        return made is not null
            && !await db.SurveyUploads.AsNoTracking().AnyAsync(
                u => u.CaveSurveyId == made.CaveSurveyId && u.Id != uploadId && u.Status == SurveyUploadStatus.Succeeded && u.VersionAt > made.VersionAt,
                ct);
    }

    /// <summary>A build archived without compiling: the snapshot checked to unpack, the version ended with a note saying why.</summary>
    private async Task ArchiveAsync(ApiStepContext context, SurveyUpload upload, string snapshot, RunPlan? plan, CancellationToken ct)
    {
        await SurveyUploadWrites.ProgressAsync(
            db, upload.Id, SurveyUploadStage.Unpack, SurveyPipelineProgress.Band(SurveyUploadStage.Unpack).Start, "Unpacking the repository.", ct);
        var settings = options.Value;
        await using (var stream = System.IO.File.OpenRead(snapshot))
        {
            await RepositorySnapshot.ExtractAsync(stream, WorkFolder(context, "snapshot"), settings.MaxRepositoryBytes, settings.MaxRepositoryFiles, ct);
        }

        var note = plan?.Warnings?.Any(w => w.Code == PipelinePlanner.CompilerUnconfinedWarning) == true
            ? SurveyPipelineNotes.CompilerUnconfined
            : SurveyPipelineNotes.NoCompiler;
        await SucceedAsync(upload, SurveyUploadStage.Unpack, note, ct);
    }

    /// <summary>
    /// A compiled build: the compile's configuration and outputs laid out as Therion left them, and
    /// stored as any compiled version's are.
    /// </summary>
    private async Task ImportAsync(
        ApiStepContext context, PipelineRun run, SurveyUpload upload, RepositoryBuildOptions build, RunPlanStep compile, CancellationToken ct)
    {
        await SurveyUploadWrites.ProgressAsync(
            db, upload.Id, SurveyUploadStage.Store, SurveyPipelineProgress.Band(SurveyUploadStage.Store).Start, "Storing what Therion produced.", ct);
        var project = WorkFolder(context, "project");
        foreach (var config in InputPath(context, "config"))
        {
            System.IO.File.Copy(config.Full, Path.Combine(project, RepositoryScaffold.ConfigFileName), overwrite: true);
        }

        var outputsRoot = Path.Combine(project, RepositoryScaffold.OutputDirectory);
        var prefix = TherionCompileStepRunner.FilesFolder + "/";
        foreach (var output in InputPath(context, "outputs"))
        {
            if (!output.Path.StartsWith(prefix, StringComparison.Ordinal))
            {
                throw new ApiStepRefusal(PipelineFailureSentences.InputRefused, "An output of the compile is not where a compile writes its outputs.");
            }

            var destination = StepFolders.ResolveUnder(outputsRoot, output.Path[prefix.Length..])
                ?? throw new ApiStepRefusal(PipelineFailureSentences.InputRefused, "An output of the compile leaves the outputs folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            System.IO.File.Copy(output.Full, destination, overwrite: true);
        }

        var logText = "";
        foreach (var log in InputPath(context, "log"))
        {
            logText = await System.IO.File.ReadAllTextAsync(log.Full, ct);
        }

        var expected = RepositoryScaffold.ExpectedOutputs(build.Outputs, build.MapScale);
        var produced = expected
            .Where(e => System.IO.File.Exists(Path.Combine(project, e.RelativePath)) || Directory.Exists(Path.Combine(project, e.RelativePath)))
            .Select(e => e.RelativePath)
            .ToList();
        var summary = TherionLogParser.LooksLikeTherionLog(SandboxedTherionRunner.LogFileName, logText)
            ? TherionLogParser.Parse(logText)
            : null;

        var compiled = await db.PipelineStepRuns.AsNoTracking()
            .Where(s => s.PipelineRunId == run.Id && s.StepId == compile.Id)
            .Select(s => new { s.ToolVersion, s.ResultData })
            .SingleAsync(ct);
        await SurveyUploadWrites.RecordCompileAsync(db, upload.Id, compiled.ToolVersion, logText, ct);

        var cave = await db.Features.AsNoTracking().FirstAsync(f => f.Id == upload.CaveFeatureId, ct);
        await artefacts.StoreInputsAsync(upload, cave, project, RepositoryScaffold.ConfigFileName, null, ct);
        var note = await new SurveyUploadImport(artefacts).StoreAsync(
            upload,
            cave,
            SurveyUploadImport.Compiled(project, expected, produced, summary, logText),
            expected.Count,
            sketchesDrawn: true,
            LinksSkipped(compiled.ResultData),
            ct);

        // The reading of the model was queued with it; the version does not wait for it, and the
        // model's own status says when it is done.
        await SucceedAsync(upload, SurveyUploadStage.Read, note, ct);
    }

    /// <summary>The version ends succeeded and whoever asked for it is told, in one transaction.</summary>
    private async Task SucceedAsync(SurveyUpload upload, SurveyUploadStage stage, string note, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await SurveyUploadWrites.SucceedAsync(db, upload.Id, stage, note, ct);
        await SurveyUploadNotices.QueueAsync(db, upload, succeeded: true, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// The run's survey version: the one the run already names, or a new one made now — the survey,
    /// the version, the archived snapshot and its source row in one transaction under the run's
    /// lock, with the run naming the version.
    /// </summary>
    private async Task<SurveyUpload> UploadOfAsync(
        PipelineRun run, PipelineProject project, RepositoryBuildOptions build, string snapshot, Guid? requestedBy, CancellationToken ct)
    {
        if (run.SurveyUploadId is { } known && await db.SurveyUploads.AsNoTracking().SingleOrDefaultAsync(u => u.Id == known, ct) is { } existing)
        {
            return existing;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await PipelineRunsSql.LockAsync(db, run.Id, ct))
        {
            throw new InvalidOperationException($"The run {run.Id} is gone.");
        }

        var locked = await db.PipelineRuns.SingleAsync(r => r.Id == run.Id, ct);
        await db.Entry(locked).ReloadAsync(ct);
        if (locked.SurveyUploadId is { } made && await db.SurveyUploads.AsNoTracking().SingleOrDefaultAsync(u => u.Id == made, ct) is { } found)
        {
            await transaction.CommitAsync(ct);
            return found;
        }

        var owner = requestedBy ?? project.OwnerUserId;
        var commit = build.Commit;
        var tracked = await db.PipelineProjects.SingleAsync(p => p.Id == project.Id, ct);
        var survey = tracked.CaveSurveyId is { } surveyId
            ? await db.CaveSurveys.FirstOrDefaultAsync(s => s.Id == surveyId, ct)
            : null;
        if (survey is null)
        {
            survey = new CaveSurvey
            {
                CaveFeatureId = tracked.CaveFeatureId,
                Title = tracked.Name,
                Source = SurveyOrigin.Therion,
                ExternalKey = "repository-" + tracked.Id.ToString("N"),
            };
            db.CaveSurveys.Add(survey);
            tracked.CaveSurveyId = survey.Id;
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
            Label = tracked.Name.Length > 200 ? tracked.Name[..200] : tracked.Name,
            CompletedAt = now,
        };
        db.UploadBatches.Add(batch);

        var upload = new SurveyUpload
        {
            CaveFeatureId = tracked.CaveFeatureId,
            CaveSurveyId = survey.Id,
            UploadBatchId = batch.Id,
            Source = SurveyOrigin.Therion,
            ClientName = "git",
            ClientVersion = commit[..12],
            SurveyTitle = tracked.Name,
            SurveyName = survey.ExternalKey,
            Description = $"{run.Ref} at {commit}",
            VersionAt = SurveyVersionStamp.Next(now, latest),
            Options = build.ToJson(),
            PublicLinkWanted = false,
            RequestedBy = owner,
            ExpiresAt = now.AddDays(1),
            Status = SurveyUploadStatus.Queued,
        };
        db.SurveyUploads.Add(upload);

        StoredContent content;
        await using (var stream = System.IO.File.OpenRead(snapshot))
        {
            content = await intake.FromStreamAsync(stream, SurveySourceFormats.RepositorySnapshotName, SurveySourceFormats.TarMediaType, ct);
        }

        var stored = documents.Create(
            content with { MimeType = SurveySourceFormats.TarMediaType, Kind = FileKind.Survey },
            $"{tracked.Name} {commit[..12]}",
            owner,
            owner);
        var sourceRow = new SurveySource
        {
            CaveFeatureId = tracked.CaveFeatureId,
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

        locked.SurveyUploadId = upload.Id;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return upload;
    }

    /// <summary>
    /// What the version records of the build that made it: the build's settings as this step's own
    /// parameters give them, which are part of its reuse key, so a reused import recorded the same.
    /// </summary>
    private static RepositoryBuildOptions? BuildOf(PipelineRun run, string mode, string? target, JsonElement parameters)
    {
        if (run.CommitSha is not { } commit || parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty("thconfig", out var thconfig) || thconfig.ValueKind != JsonValueKind.String
            || !parameters.TryGetProperty("scale", out var scale) || !scale.TryGetInt32(out var drawnAt))
        {
            return null;
        }

        if (mode == PipelinePlanner.CompiledMode)
        {
            if (!parameters.TryGetProperty("exports", out var exports) || exports.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            if (parameters.TryGetProperty("outputIds", out var named) && named.ValueKind == JsonValueKind.Object)
            {
                foreach (var pair in named.EnumerateObject())
                {
                    ids[pair.Name] = pair.Value.GetString() ?? pair.Name;
                }
            }

            return new RepositoryBuildOptions(
                true,
                [.. exports.EnumerateArray().Select(e => e.GetString()!)],
                drawnAt,
                run.Id,
                commit,
                thconfig.GetString()!,
                ids,
                target,
                run.DefinitionHash);
        }

        return new RepositoryBuildOptions(false, [], drawnAt, run.Id, commit, thconfig.GetString()!, null, target, run.DefinitionHash);
    }

    /// <summary>The input files of a port: where the engine put them, and their path as the step that wrote them named it.</summary>
    private static IEnumerable<(string Path, string Full)> InputPath(ApiStepContext context, string port) =>
        context.Request.Inputs
            .Where(i => i.Port == port)
            .Select(i => (i.Path, StepFolders.ResolveUnder(Path.Combine(context.Folders.Input, i.Port), i.Path)
                ?? throw new ApiStepRefusal(PipelineFailureSentences.InputRefused, "An input's path leaves the inputs folder.")));

    private static string WorkFolder(ApiStepContext context, string name)
    {
        var folder = Path.Combine(context.Folders.Root, StepContract.WorkFolder, name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static int LinksSkipped(string? compileData)
    {
        if (compileData is null)
        {
            return 0;
        }

        using var document = JsonDocument.Parse(compileData);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("linksSkipped", out var links) && links.TryGetInt32(out var count)
            ? count
            : 0;
    }

    private static string? Parameter(JsonElement parameters, string name) =>
        parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static StepResult Done(StepRequest request, Guid uploadId, string mode) =>
        new(
            StepContract.ResultSchema,
            request.AttemptId,
            StepContract.StatusOk,
            null,
            null,
            [],
            null,
            JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["surveyUploadId"] = uploadId, ["mode"] = mode }));

    private static StepResult Failed(StepRequest request, string? code) =>
        new(
            StepContract.ResultSchema,
            request.AttemptId,
            StepContract.StatusFailed,
            StepContract.IsUsableErrorCode(code) ? code : SurveyPipelineFailures.Unexpected,
            null,
            [],
            null,
            null);
}

/// <summary>
/// <c>ingest.archive@1</c>: a build this installation cannot compile, archived as the next version
/// of the project's survey by the import's own code. A type of its own only so that its reuse key
/// holds the snapshot, which the compiled import's does not.
/// </summary>
public sealed class IngestArchiveStep(IngestUploadStep import) : IApiStep
{
    public string Type => PipelineSteps.IngestArchive;

    public Task<StepResult> ExecuteAsync(ApiStepContext context, CancellationToken ct) => import.ExecuteAsync(context, ct);

    public Task<bool> StillHoldsAsync(JsonElement resultData, CancellationToken ct) => import.StillHoldsAsync(resultData, ct);
}
