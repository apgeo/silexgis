// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Documents;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// The survey version a publication files under a cave it wrote to: what a repository's build used to
/// make on its own, made now only when something reaches the cave, inside the publication's
/// transaction and ended as succeeded in it.
/// </summary>
/// <remarks>
/// <para>
/// The version is of the cave's survey for the link — the link's own, or a bound target's — made with
/// the first publication as a build's import made it. It records the build's settings, so it is known
/// as a build's and never run again on its own, and the release's and the publication's numbers.
/// </para>
/// <para>
/// It holds what the build was made from: the commit's snapshot, when the link covers that one cave
/// (a repository built into several caves holds them all, and the snapshot filed under one cave would
/// be read by that cave's writers, who may not place the others), and the compiled configuration and
/// the compiler's log of each of the cave's targets, unless another cave of the repository has a protected
/// location: both may name its stations and its fixed points. It holds <b>no output</b>: what the publication
/// wrote is in the slots, rewritten by the next publication, and a version's output rows are what its
/// clean-up removes.
/// </para>
/// </remarks>
public sealed class PublishedSurveyVersion(
    SilexGisDbContext db,
    DocumentWriteService documents,
    PipelineArtefactStore store,
    SurveyUploadArtefactStore artefacts,
    FeatureProtection protection,
    TimeProvider clock) : IPublishedVersionWriter
{
    /// <summary>The options member holding the release's number.</summary>
    public const string ReleaseNumberOption = "releaseNumber";

    /// <summary>The options member holding the release itself, by which an archive-only release's version is found again.</summary>
    public const string ReleaseIdOption = "releaseId";

    /// <summary>The options member holding the publication's number.</summary>
    public const string PublicationNumberOption = "publicationNumber";

    private const int MaxLabelLength = 200;

    /// <summary>What a published version says of itself.</summary>
    public static string NoteOf(PipelineRelease release)
    {
        ArgumentNullException.ThrowIfNull(release);
        return $"Published as release {release.Number}.";
    }

    public async Task<PublishedVersion> MakeAsync(
        PipelineProject link,
        PipelineRelease release,
        PipelinePublication publication,
        string? targetId,
        Feature cave,
        AccessContext publisher,
        PublishSources sources,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(publication);
        ArgumentNullException.ThrowIfNull(cave);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(sources);

        var archiveOnly = !await db.PipelineReleaseOutputs.AsNoTracking().AnyAsync(o => o.PipelineReleaseId == release.Id, ct);
        var survey = await SurveyOfAsync(link, targetId, cave, ct);
        if (archiveOnly && await VersionOfReleaseAsync(survey.Id, release.Id, ct) is { } made)
        {
            // An archive-only release writes nothing but its version, so only its first publication
            // writes anything at all.
            return new PublishedVersion(survey, made);
        }

        var run = await RunOfAsync(db, release, ct);
        var plan = run?.Plan is { } json ? RunPlan.Parse(json) : null;
        var targets = await TargetsOfAsync(link, release, run, targetId, ct);
        var now = clock.GetUtcNow();
        var latest = await db.SurveyUploads.AsNoTracking()
            .Where(u => u.CaveSurveyId == survey.Id)
            .MaxAsync(u => (DateTimeOffset?)u.VersionAt, ct);
        var commit = release.CommitSha;
        var batch = new UploadBatch
        {
            Source = UploadSource.SurveyUpload,
            Status = UploadBatchStatus.Completed,
            StartedByUserId = publisher.UserId,
            Label = link.Name.Length > MaxLabelLength ? link.Name[..MaxLabelLength] : link.Name,
            CompletedAt = now,
        };
        db.UploadBatches.Add(batch);
        var version = new SurveyUpload
        {
            CaveFeatureId = cave.Id,
            CaveSurveyId = survey.Id,
            UploadBatchId = batch.Id,
            Source = SurveyOrigin.Therion,
            ClientName = "git",
            ClientVersion = commit.Length <= 12 ? commit : commit[..12],
            SurveyTitle = survey.Title,
            SurveyName = survey.ExternalKey,
            Description = $"{release.SourceRef} at {commit}",
            VersionAt = SurveyVersionStamp.Next(now, latest),
            Options = OptionsOf(release, publication, run, plan, targets, archiveOnly),
            PublicLinkWanted = false,
            RequestedBy = publisher.UserId,
            ExpiresAt = now.AddDays(1),
            Status = SurveyUploadStatus.Succeeded,
            Stage = archiveOnly ? SurveyUploadStage.Unpack : SurveyUploadStage.Read,
            Progress = 100,
            Message = archiveOnly ? ArchiveNote(plan) : NoteOf(release),
            FinishedAt = now,
        };
        db.SurveyUploads.Add(version);
        await db.SaveChangesAsync(ct);

        // A snapshot of the source would hand every cave's readers the fixed points of the others:
        // it is archived under the cave only while the link feeds that cave alone, and a link of
        // several caves keeps its source in the build store, whose builds are then held. The cave
        // must be the link's own as well: a version under any other cave is of a bound target, so
        // the repository covers two caves whatever the two rows were given.
        if (run is not null && cave.Id == link.CaveFeatureId && PipelineCaves.OneCave(link, release, publication))
        {
            await ArchiveSnapshotAsync(link, release, run, cave, survey, version, batch, publisher, sources, ct);
        }

        if (run is not null)
        {
            // Read by whoever may place the version's own cave, in the cave's lists, on the version's page
            // and through its public link. Without them, the version still says which compiler made it, and
            // the log stays with the build, which is held to every cave.
            var others = (await SlotCaves.DrawnAsync(db, link.Id, [.. release.CoveredCaves, .. publication.CoveredCaves], ct))
                .Where(id => id != cave.Id).ToList();
            if ((await SlotCaves.ProtectedAsync(db, protection, others, ct)).Count == 0)
            {
                await ArchiveCompilesAsync(release, run, cave, version, targets, sources, ct);
            }
            else if (targets.Count > 0)
            {
                await SurveyUploadWrites.RecordCompileAsync(db, version.Id, ToolVersionOf(release, targets[0]), logTail: null, ct);
            }
        }

        return new PublishedVersion(survey, version);
    }

    /// <summary>
    /// Takes back a version <see cref="MakeAsync"/> made in the same transaction, for a cave the
    /// publication in the end wrote nothing to — every write to it refused — so that a publication that
    /// changed nothing of a cave leaves no version of it. The survey goes too when the version made it.
    /// </summary>
    /// <remarks>
    /// Everything is removed through the change tracker, inside the caller's transaction. The files the
    /// version's sources were filed from stay in the file store, as the publication staged them: no row
    /// names them once this commits, so the publication deletes them after the commit with its other
    /// unused files. Deleting them here, before the transaction commits, would leave a rolled-back
    /// publication's rows naming files that are gone.
    /// </remarks>
    public async Task WithdrawAsync(PublishedVersion made, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(made);
        var versionId = made.Version.Id;
        var sources = await db.SurveySources.Where(s => s.SurveyUploadId == versionId).ToListAsync(ct);
        var sourceIds = sources.Select(s => s.Id).ToList();
        var compilations = await db.SurveyCompilations.Where(c => sourceIds.Contains(c.SurveySourceId)).ToListAsync(ct);
        var compilationIds = compilations.Select(c => c.Id.ToString()).ToList();
        var readings = (await db.ProcessingJobs
                .Where(j => j.Kind == ProcessingJobKinds.SurveyCompilation && j.Status == ProcessingJobStatus.Queued)
                .ToListAsync(ct))
            .Where(j => compilationIds.Any(id => j.Payload.Contains(id, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        db.ProcessingJobs.RemoveRange(readings);
        db.SurveyCompilations.RemoveRange(compilations);
        db.SurveyUploadFiles.RemoveRange(await db.SurveyUploadFiles.Where(f => f.SurveyUploadId == versionId).ToListAsync(ct));
        db.SurveySources.RemoveRange(sources);
        await db.SaveChangesAsync(ct);

        foreach (var documentId in sources.Select(s => s.DocumentId).Distinct())
        {
            var current = await (
                    from version in db.DocumentVersions.AsNoTracking()
                    where version.DocumentId == documentId && version.IsCurrent
                    join file in db.StoredFiles.AsNoTracking() on version.Id equals file.DocumentVersionId
                    select (Guid?)file.Id)
                .FirstOrDefaultAsync(ct);
            if (current is { } fileId)
            {
                await documents.DeleteDocumentOfFileAsync(fileId, ct);
            }
        }

        var upload = await db.SurveyUploads.SingleAsync(u => u.Id == versionId, ct);
        var batch = await db.UploadBatches.FirstOrDefaultAsync(b => b.Id == upload.UploadBatchId, ct);
        db.SurveyUploads.Remove(upload);
        if (batch is not null)
        {
            db.UploadBatches.Remove(batch);
        }

        await db.SaveChangesAsync(ct);
        if (!await db.SurveyUploads.AnyAsync(u => u.CaveSurveyId == made.Survey.Id, ct)
            && !await db.SurveyModels.AnyAsync(m => m.CaveSurveyId == made.Survey.Id, ct)
            && !await db.SurveySources.AnyAsync(s => s.CaveSurveyId == made.Survey.Id, ct))
        {
            await db.PipelineProjects.Where(p => p.CaveSurveyId == made.Survey.Id)
                .ForEachAsync(p => p.CaveSurveyId = null, ct);
            await db.PipelineProjectTargets.Where(t => t.CaveSurveyId == made.Survey.Id)
                .ForEachAsync(t => t.CaveSurveyId = null, ct);
            var survey = await db.CaveSurveys.FirstOrDefaultAsync(s => s.Id == made.Survey.Id, ct);
            if (survey is not null)
            {
                db.CaveSurveys.Remove(survey);
            }

            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// The cave's survey for the link: the link's own for its cave, the binding's for a bound target —
    /// made the first time, as a build's import made it.
    /// </summary>
    private async Task<CaveSurvey> SurveyOfAsync(PipelineProject link, string? targetId, Feature cave, CancellationToken ct)
    {
        var tracked = await db.PipelineProjects.SingleAsync(p => p.Id == link.Id, ct);
        var binding = targetId is null
            ? null
            : await db.PipelineProjectTargets.FirstOrDefaultAsync(t => t.PipelineProjectId == link.Id && t.TargetId == targetId, ct);
        var known = binding is null ? tracked.CaveSurveyId : binding.CaveSurveyId;
        if (known is { } id && await db.CaveSurveys.FirstOrDefaultAsync(s => s.Id == id, ct) is { } found)
        {
            return found;
        }

        var survey = new CaveSurvey
        {
            CaveFeatureId = cave.Id,
            Title = tracked.Name,
            Source = SurveyOrigin.Therion,
            ExternalKey = "repository-" + tracked.Id.ToString("N") + (binding is null ? "" : "-" + binding.TargetId),
        };
        db.CaveSurveys.Add(survey);
        if (binding is null)
        {
            tracked.CaveSurveyId = survey.Id;
        }
        else
        {
            binding.CaveSurveyId = survey.Id;
        }

        return survey;
    }

    private async Task<SurveyUpload?> VersionOfReleaseAsync(Guid surveyId, Guid releaseId, CancellationToken ct)
    {
        var candidates = await db.SurveyUploads
            .Where(u => u.CaveSurveyId == surveyId && u.Source == SurveyOrigin.Therion)
            .ToListAsync(ct);
        return candidates.FirstOrDefault(u => ReleaseOf(u.Options) == releaseId);
    }

    /// <summary>The release a published version records, or null for any other version.</summary>
    public static Guid? ReleaseOf(string options)
    {
        try
        {
            return JsonNode.Parse(options) is JsonObject read
                && read[ReleaseIdOption] is JsonValue value && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var id)
                    ? id
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The build artefacts a version of <paramref name="release"/> may be filed with, for staging before
    /// the apply: the commit's snapshot where the release covers at most one cave, and the first
    /// configuration and log of each compiled target. Which of them a version files is decided when it
    /// is made; the rest are deleted unused.
    /// </summary>
    public static async Task<IReadOnlyList<PipelineArtefact>> SourcesToStageAsync(
        SilexGisDbContext db, PipelineRelease release, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(release);
        if (await RunOfAsync(db, release, ct) is not { } run)
        {
            return [];
        }

        var artefacts = await db.PipelineArtefacts.AsNoTracking()
            .Where(a => a.PipelineRunId == run.Id
                && (a.Kind == ArtefactKinds.GitSnapshot
                    || ((a.Kind == ArtefactKinds.TherionConfig || a.Kind == ArtefactKinds.TherionLog) && a.TargetId != null)))
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(ct);
        var snapshot = release.CoveredCaves.Length <= 1
            ? artefacts.FirstOrDefault(a => a.Kind == ArtefactKinds.GitSnapshot)
            : null;
        var compiled = artefacts
            .Where(a => a.Kind != ArtefactKinds.GitSnapshot)
            .OrderBy(a => a.TargetId, StringComparer.Ordinal).ThenBy(a => a.CreatedAt)
            .GroupBy(a => (a.TargetId, a.Kind))
            .Select(g => g.First());
        return [.. (snapshot is null ? [] : new[] { snapshot }).Concat(compiled)];
    }

    /// <summary>The build that made the release: the one that recorded it, else any that reused it.</summary>
    private static async Task<PipelineRun?> RunOfAsync(SilexGisDbContext db, PipelineRelease release, CancellationToken ct) =>
        release.RunId is { } id && await db.PipelineRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct) is { } recorded
            ? recorded
            : await db.PipelineRuns.AsNoTracking()
                .Where(r => r.ReleaseId == release.Id)
                .OrderBy(r => r.CreatedAt)
                .FirstOrDefaultAsync(ct);

    /// <summary>
    /// The targets whose compiles feed the cave: the bound one, or every compiled target of the release
    /// that has no binding — a bound target never feeds the link's own cave, also once the cave it was
    /// bound to is purged and its binding names no cave.
    /// </summary>
    private async Task<IReadOnlyList<string>> TargetsOfAsync(
        PipelineProject link, PipelineRelease release, PipelineRun? run, string? targetId, CancellationToken ct)
    {
        if (targetId is not null)
        {
            return [targetId];
        }

        var compiled = run is null
            ? []
            : await db.PipelineStepRuns.AsNoTracking()
                .Where(s => s.PipelineRunId == run.Id && s.StepType == PipelineSteps.TherionCompile && s.TargetId != null)
                .Select(s => s.TargetId!)
                .ToListAsync(ct);
        var produced = await db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == release.Id)
            .Select(o => o.TargetId)
            .ToListAsync(ct);
        var bound = await db.PipelineProjectTargets.AsNoTracking()
            .Where(t => t.PipelineProjectId == link.Id)
            .Select(t => t.TargetId)
            .ToListAsync(ct);
        return [.. compiled.Concat(produced).Distinct(StringComparer.Ordinal).Except(bound, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The build's settings as a build's import recorded them — from the compile of the cave's first
    /// target, as the plan gave it its parameters — with the release and the publication added.
    /// </summary>
    private static string OptionsOf(
        PipelineRelease release, PipelinePublication publication, PipelineRun? run, RunPlan? plan, IReadOnlyList<string> targets, bool archiveOnly)
    {
        var compile = plan?.Steps.FirstOrDefault(s => s.Type == PipelineSteps.TherionCompile && targets.Contains(s.Target ?? "", StringComparer.Ordinal));
        var parameters = compile?.Parameters ?? default;
        string Text(string name) =>
            parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()!
                : "";
        var scale = parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("scale", out var s) && s.TryGetInt32(out var drawnAt)
            ? drawnAt
            : 0;
        var exports = parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("exports", out var e) && e.ValueKind == JsonValueKind.Array
            ? e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : [];
        Dictionary<string, string>? ids = null;
        if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("outputIds", out var named) && named.ValueKind == JsonValueKind.Object)
        {
            ids = named.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? p.Name, StringComparer.Ordinal);
        }

        // A release whose builds were all dropped is named by its own id, so its version is still
        // known as a build's and is never run again on its own.
        var build = new RepositoryBuildOptions(
            !archiveOnly && compile is not null,
            archiveOnly ? [] : exports,
            scale,
            run?.Id ?? release.Id,
            release.CommitSha,
            Text("thconfig"),
            ids,
            targets.Count == 1 ? targets[0] : null,
            release.DefinitionHash);
        var options = JsonNode.Parse(build.ToJson())!.AsObject();
        options[ReleaseIdOption] = release.Id.ToString();
        options[ReleaseNumberOption] = release.Number;
        options[PublicationNumberOption] = publication.Number;
        return options.ToJsonString();
    }

    private static string ArchiveNote(RunPlan? plan) =>
        plan?.Warnings?.Any(w => w.Code == PipelinePlanner.CompilerUnconfinedWarning) == true
            ? SurveyPipelineNotes.CompilerUnconfined
            : SurveyPipelineNotes.NoCompiler;

    /// <summary>The commit's snapshot, as a survey source of the cave and the version's archive file.</summary>
    private async Task ArchiveSnapshotAsync(
        PipelineProject link,
        PipelineRelease release,
        PipelineRun run,
        Feature cave,
        CaveSurvey survey,
        SurveyUpload version,
        UploadBatch batch,
        AccessContext publisher,
        PublishSources sources,
        CancellationToken ct)
    {
        var snapshot = await db.PipelineArtefacts.AsNoTracking()
            .Where(a => a.PipelineRunId == run.Id && a.Kind == ArtefactKinds.GitSnapshot)
            .OrderBy(a => a.CreatedAt)
            .FirstOrDefaultAsync(ct);
        if (snapshot is null || sources.Of(snapshot) is not { } content)
        {
            return;
        }

        var commit = release.CommitSha.Length <= 12 ? release.CommitSha : release.CommitSha[..12];
        var stored = documents.Create(
            content with { MimeType = SurveySourceFormats.TarMediaType, Kind = FileKind.Survey },
            $"{link.Name} {commit}",
            publisher.UserId,
            publisher.UserId);
        var source = new SurveySource
        {
            CaveFeatureId = cave.Id,
            DocumentId = stored.Version.DocumentId,
            Kind = SurveySourceKind.RepositorySnapshot,
            Name = SurveySourceFormats.RepositorySnapshotName,
            OriginalFileName = SurveySourceFormats.RepositorySnapshotName,
            CaveSurveyId = survey.Id,
            SurveyUploadId = version.Id,
        };
        db.SurveySources.Add(source);
        db.Documents.Local.First(d => d.Id == stored.Version.DocumentId).UploadBatchId = batch.Id;
        db.SurveyUploadFiles.Add(new SurveyUploadFile
        {
            SurveyUploadId = version.Id,
            Name = SurveySourceFormats.RepositorySnapshotName,
            Role = SurveyUploadFileRole.Archive,
            DeclaredSize = content.SizeBytes,
            ReceivedSize = content.SizeBytes,
            Sha256 = content.Sha256,
            Status = SurveyUploadFileStatus.Stored,
            DocumentId = stored.Version.DocumentId,
            SurveySourceId = source.Id,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Each target's compiled configuration and compiler's log, archived as a survey upload's run
    /// archives its own — the log with its compilation record and the reading of it. Named with the
    /// target when the cave is fed by more than one, so two targets' files do not take one name.
    /// </summary>
    private async Task ArchiveCompilesAsync(
        PipelineRelease release,
        PipelineRun run,
        Feature cave,
        SurveyUpload version,
        IReadOnlyList<string> targets,
        PublishSources sources,
        CancellationToken ct)
    {
        var surveyName = string.IsNullOrWhiteSpace(version.SurveyName) ? version.SurveyTitle : version.SurveyName;
        var compiled = await db.PipelineArtefacts.AsNoTracking()
            .Where(a => a.PipelineRunId == run.Id
                && (a.Kind == ArtefactKinds.TherionConfig || a.Kind == ArtefactKinds.TherionLog)
                && a.TargetId != null && targets.Contains(a.TargetId))
            .OrderBy(a => a.TargetId).ThenBy(a => a.CreatedAt)
            .ToListAsync(ct);
        string? firstLog = null;
        foreach (var artefact in compiled
            .GroupBy(a => (a.TargetId, a.Kind))
            .Select(g => g.First()))
        {
            if (sources.Of(artefact) is not { } staged)
            {
                continue;
            }

            var prefix = targets.Count > 1 ? artefact.TargetId + "-" : "";
            var isLog = artefact.Kind == ArtefactKinds.TherionLog;
            var name = prefix + (isLog
                ? SurveyUploadArtefacts.LogFileName(surveyName, version.VersionAt)
                : SurveyUploadArtefacts.ConfigFileName(surveyName, version.VersionAt));
            var kind = isLog ? SurveySourceKind.TherionLog : SurveySourceKind.TherionConfig;
            var content = staged with { OriginalName = name };

            await artefacts.ArchiveSourceAsync(
                version, cave, content with { Kind = FileKind.Survey }, kind,
                isLog ? SurveyUploadFileRole.Log : SurveyUploadFileRole.GeneratedConfig, compiledModelId: null, ct);
            if (isLog && firstLog is null && store.Exists(artefact.Sha256))
            {
                await using var text = store.OpenRead(artefact.Sha256);
                using var reader = new StreamReader(text);
                firstLog = await reader.ReadToEndAsync(ct);
            }
        }

        if (firstLog is not null)
        {
            await SurveyUploadWrites.RecordCompileAsync(db, version.Id, ToolVersionOf(release, targets[0]), firstLog, ct);
        }
    }

    private static string? ToolVersionOf(PipelineRelease release, string target)
    {
        try
        {
            return JsonNode.Parse(release.Tools) is JsonObject tools
                && tools[target] is JsonObject entry && entry["toolVersion"] is JsonValue value && value.TryGetValue<string>(out var text)
                    ? text
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
