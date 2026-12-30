// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests.Support;

/// <summary>One file of a release made up for a test: its target, its output, where it is published, its bytes.</summary>
/// <param name="TargetId">The target.</param>
/// <param name="OutputId">The output.</param>
/// <param name="To"><c>model</c>, <c>document</c>, <c>map-sheet</c>, <c>vector-layer</c> or <c>none</c>.</param>
/// <param name="Content">The file's bytes, put into the build store by their hash.</param>
/// <param name="Path">The path the compile named; the output's id with a <c>.bin</c> ending when left out.</param>
/// <param name="Current">For a model: whether the definition asks it to be made the cave's current one.</param>
public sealed record MadeUpOutput(string TargetId, string OutputId, string To, byte[] Content, string? Path = null, bool Current = false, string? Export = null);

/// <summary>
/// Rows of releases and publishing written straight into the tables, as no build and no publication
/// job made them: a release with its manifest and its bytes in the build store, a publication with its
/// targets and output rows, the stage, a slot naming a thing of the cave, a target bound to another
/// cave, a watch. For tests of what reads these rows, written before — or apart from — what makes them.
/// </summary>
/// <remarks>
/// Each method adds to the context and saves, so the rows are there when it returns. Nothing here
/// checks the rules the application holds; a test that needs a row the application would refuse can
/// make it.
/// </remarks>
public static class PublishingTestData
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    /// <summary>
    /// A release of the link, numbered after the link's last, whose outputs are <paramref name="outputs"/>
    /// with their bytes put into <paramref name="store"/>. Each target named by an output gets figures.
    /// </summary>
    public static async Task<PipelineRelease> ReleaseAsync(
        SilexGisDbContext db,
        PipelineArtefactStore store,
        Guid projectId,
        IReadOnlyList<MadeUpOutput> outputs,
        Guid[]? coveredCaves = null,
        Guid? runId = null,
        IReadOnlyList<(string TargetId, string OutputId)>? missing = null,
        string commitSha = "0123456789abcdef0123456789abcdef01234567")
    {
        var number = (await db.PipelineReleases.Where(r => r.PipelineProjectId == projectId).MaxAsync(r => (int?)r.Number) ?? 0) + 1;
        var targets = outputs.Select(o => o.TargetId).Distinct(StringComparer.Ordinal).ToList();
        var release = new PipelineRelease
        {
            PipelineProjectId = projectId,
            Number = number,
            RunId = runId,
            CoveredCaves = coveredCaves ?? [],
            SourceRef = "main",
            CommitSha = commitSha,
            CommitTime = DateTimeOffset.UtcNow,
            DefinitionHash = new string('d', 64),
            DefinitionSource = PipelineDefinitionSource.Project,
            Template = "default@2",
            Tools = JsonSerializer.Serialize(targets.ToDictionary(t => t, _ => new { toolVersion = "invented 1.0" }), Json),
            Figures = JsonSerializer.Serialize(
                targets.ToDictionary(t => t, _ => new { lengthM = 1234.5, depthM = 67.8, georeferenced = true }), Json),
            Missing = JsonSerializer.Serialize((missing ?? []).Select(m => new { target = m.TargetId, output = m.OutputId }), Json),
        };
        db.PipelineReleases.Add(release);

        var manifest = new List<PipelineReleaseOutput>();
        foreach (var output in outputs)
        {
            using var content = new MemoryStream(output.Content);
            var blob = await store.PutAsync(content, long.MaxValue, CancellationToken.None);
            manifest.Add(new PipelineReleaseOutput
            {
                PipelineReleaseId = release.Id,
                TargetId = output.TargetId,
                OutputId = output.OutputId,
                Export = output.Export,
                Path = output.Path ?? output.OutputId + ".bin",
                Sha256 = blob.Sha256,
                SizeBytes = blob.SizeBytes,
                Publish = JsonSerializer.Serialize(new { to = output.To, title = output.OutputId, current = output.Current }, Json),
            });
        }

        db.PipelineReleaseOutputs.AddRange(PipelineReleaseOutput.InOrder(manifest, DateTimeOffset.UtcNow));

        await db.SaveChangesAsync();
        return release;
    }

    /// <summary>
    /// A publication of <paramref name="release"/>, numbered after the link's last, covering
    /// <paramref name="targets"/> — every target of the release when left out — with an output row
    /// per file of those targets, each given <paramref name="outcome"/>.
    /// </summary>
    public static async Task<PipelinePublication> PublicationAsync(
        SilexGisDbContext db,
        PipelineRelease release,
        Guid? publishedBy,
        IReadOnlyList<string>? targets = null,
        PipelinePublicationStatus status = PipelinePublicationStatus.Applied,
        PipelinePublishOutcome outcome = PipelinePublishOutcome.Created,
        Guid? previousReleaseId = null,
        IReadOnlyDictionary<(string TargetId, string OutputId), Guid>? slots = null)
    {
        var files = await db.PipelineReleaseOutputs.AsNoTracking().Where(o => o.PipelineReleaseId == release.Id).ToListAsync();
        var covered = targets ?? [.. files.Select(o => o.TargetId).Distinct(StringComparer.Ordinal)];
        var number = (await db.PipelinePublications
            .Where(p => p.PipelineProjectId == release.PipelineProjectId && p.Stage == PipelineStageNames.Live)
            .MaxAsync(p => (int?)p.Number) ?? 0) + 1;
        var now = DateTimeOffset.UtcNow;
        var publication = new PipelinePublication
        {
            PipelineProjectId = release.PipelineProjectId,
            Number = number,
            PipelineReleaseId = release.Id,
            PreviousReleaseId = previousReleaseId,
            Targets = [.. covered],
            CoveredCaves = release.CoveredCaves,
            Kind = PipelinePublicationKind.Publish,
            Mode = PipelinePublicationMode.Manual,
            PublishedBy = publishedBy,
            Status = status,
            StartedAt = now,
            FinishedAt = status == PipelinePublicationStatus.Applying ? null : now,
        };
        db.PipelinePublications.Add(publication);
        foreach (var file in files.Where(f => covered.Contains(f.TargetId, StringComparer.Ordinal) && f.Part == 0))
        {
            var role = RoleOf(file.Publish);
            db.PipelinePublicationOutputs.Add(new PipelinePublicationOutput
            {
                PipelinePublicationId = publication.Id,
                TargetId = file.TargetId,
                OutputId = file.OutputId,
                Role = role,
                Outcome = role == PipelineSlotRole.Download ? PipelinePublishOutcome.Download : outcome,
                Sha256 = file.Sha256,
                PipelineSlotId = slots is not null && slots.TryGetValue((file.TargetId, file.OutputId), out var slot) ? slot : null,
            });
        }

        await db.SaveChangesAsync();
        return publication;
    }

    /// <summary>Puts the link's stage on <paramref name="publication"/> and its release, as an applied publication leaves it.</summary>
    public static async Task<PipelineStage> StageAsync(SilexGisDbContext db, PipelinePublication publication, Guid caveFeatureId)
    {
        var stage = await db.PipelineStages.SingleOrDefaultAsync(
            s => s.PipelineProjectId == publication.PipelineProjectId && s.Name == PipelineStageNames.Live);
        if (stage is null)
        {
            stage = new PipelineStage { PipelineProjectId = publication.PipelineProjectId, CaveFeatureId = caveFeatureId };
            db.PipelineStages.Add(stage);
        }

        stage.PipelineReleaseId = publication.PipelineReleaseId;
        stage.PipelinePublicationId = publication.Id;
        await db.SaveChangesAsync();
        return stage;
    }

    /// <summary>
    /// A slot of the link for one output, naming <paramref name="entityId"/> in the column its role
    /// says (or nothing, for a thing that is gone), as the last publication left it.
    /// </summary>
    public static async Task<PipelineSlot> SlotAsync(
        SilexGisDbContext db,
        Guid projectId,
        Guid caveFeatureId,
        string targetId,
        string outputId,
        PipelineSlotRole role,
        Guid? entityId,
        PipelineRelease? lastRelease = null,
        PipelinePublication? lastPublication = null,
        string? lastSha256 = null)
    {
        var slot = new PipelineSlot
        {
            PipelineProjectId = projectId,
            TargetId = targetId,
            OutputId = outputId,
            Role = role,
            CaveFeatureId = caveFeatureId,
            SurveyModelId = role == PipelineSlotRole.Model ? entityId : null,
            DocumentId = role == PipelineSlotRole.Document ? entityId : null,
            GeoreferencedMapId = role == PipelineSlotRole.MapSheet ? entityId : null,
            GeofileId = role == PipelineSlotRole.VectorLayer ? entityId : null,
            LastReleaseId = lastRelease?.Id,
            LastPublicationId = lastPublication?.Id,
            LastSha256 = lastSha256,
        };
        db.PipelineSlots.Add(slot);
        await db.SaveChangesAsync();
        return slot;
    }

    /// <summary>
    /// What a publication written straight into the tables says it did, as the apply writes it: the
    /// thing each of <paramref name="slots"/> names was made for its output. Saves what the context holds.
    /// </summary>
    public static async Task ResultAsync(SilexGisDbContext db, Guid publicationId, params PipelineSlot[] slots)
    {
        await db.SaveChangesAsync();
        var result = new PublicationResult(
            [.. slots.Select(s => new PublicationResultAction(
                s.TargetId, s.OutputId, PublicationResult.RoleName(s.Role), PublicationResult.OutcomeName(PipelinePublishOutcome.Created),
                EntityKind: PublicationResult.EntityKindOf(s.Role),
                EntityId: s.SurveyModelId ?? s.DocumentId ?? s.GeoreferencedMapId ?? s.GeofileId))],
            []).ToJson();
        await db.PipelinePublications.Where(p => p.Id == publicationId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Result, result));
    }

    /// <summary>Binds one target of the link to another cave, as the binding route would.</summary>
    public static async Task<PipelineProjectTarget> BindAsync(
        SilexGisDbContext db, Guid projectId, string targetId, Guid caveFeatureId, Guid? boundBy, Guid? caveSurveyId = null)
    {
        var binding = new PipelineProjectTarget
        {
            PipelineProjectId = projectId,
            TargetId = targetId,
            CaveFeatureId = caveFeatureId,
            CaveSurveyId = caveSurveyId,
            BoundBy = boundBy,
        };
        db.PipelineProjectTargets.Add(binding);
        await db.SaveChangesAsync();
        return binding;
    }

    /// <summary>An account's watch of a cave.</summary>
    public static async Task<CaveWatch> WatchAsync(SilexGisDbContext db, Guid userId, Guid caveFeatureId)
    {
        var watch = new CaveWatch { UserId = userId, CaveFeatureId = caveFeatureId, CreatedAt = DateTimeOffset.UtcNow };
        db.CaveWatches.Add(watch);
        await db.SaveChangesAsync();
        return watch;
    }

    /// <summary>The slot role an output's resolved <c>to</c> names; <see cref="PipelineSlotRole.Download"/> for <c>none</c>.</summary>
    public static PipelineSlotRole RoleOf(string publish)
    {
        using var document = JsonDocument.Parse(publish);
        var to = document.RootElement.TryGetProperty("to", out var member) ? member.GetString() : null;
        return to switch
        {
            "model" => PipelineSlotRole.Model,
            "document" => PipelineSlotRole.Document,
            "map-sheet" => PipelineSlotRole.MapSheet,
            "vector-layer" => PipelineSlotRole.VectorLayer,
            _ => PipelineSlotRole.Download,
        };
    }
}
