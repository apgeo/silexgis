// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests.Support;

/// <summary>What one pass of a writer gave, and the facts it read before and after.</summary>
/// <param name="Before">The slot's facts read under lock before the write; null when there was no slot.</param>
/// <param name="Written">What the write made; null when it refused.</param>
/// <param name="Refused">The refusal's code, when the writer refused.</param>
/// <param name="Notes">What tending the slot did; null when there was no slot to tend.</param>
/// <param name="Slot">The slot as the pass left it — a new one for a create.</param>
/// <param name="Publication">The made-up publication the pass wrote under.</param>
/// <param name="Version">The made-up survey version the pass wrote under.</param>
public sealed record SlotHarnessResult(
    SlotFacts? Before,
    SlotWritten? Written,
    string? Refused,
    SlotNotes? Notes,
    PipelineSlot? Slot,
    PipelinePublication Publication,
    SurveyUpload Version);

/// <summary>
/// Calls one slot writer's three methods the way a publication will — facts under lock, the write under
/// a savepoint, the slot tended — inside one transaction, for a publication made up for the purpose.
/// For tests of a writer that nothing applies yet.
/// </summary>
/// <remarks>
/// The release's files are taken out of the build store into the file store first, as a publication
/// stages them. The transaction is committed when <c>commit</c> is true, and rolled back otherwise —
/// which is how a test sees that a failing write leaves nothing behind. A refusal is answered, not
/// thrown; any other exception is thrown after the rollback.
/// </remarks>
public sealed class SlotWriterHarness(IServiceProvider services)
{
    /// <summary>
    /// One pass of the writer of <paramref name="output"/>'s role over <paramref name="slot"/> (or a new
    /// slot, for a create), in the name of <paramref name="publisherId"/>. The pass's survey version
    /// belongs to <paramref name="surveyId"/> when given — the survey an earlier build made — and to a
    /// new survey otherwise; <paramref name="acknowledged"/> are the powers the publication was agreed to.
    /// </summary>
    public async Task<SlotHarnessResult> RunAsync(
        PipelineRelease release,
        PipelineReleaseOutput output,
        Guid caveFeatureId,
        Guid publisherId,
        PipelineSlot? slot,
        PublishActionKind kind,
        bool commit = true,
        Func<IServiceProvider, ISlotWriter>? writerOf = null,
        CancellationToken ct = default,
        Guid? surveyId = null,
        IReadOnlyList<string>? acknowledged = null)
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var db = provider.GetRequiredService<SilexGisDbContext>();
        var role = PublishingTestData.RoleOf(output.Publish);
        var writer = writerOf?.Invoke(provider)
            ?? provider.GetServices<ISlotWriter>().SingleOrDefault(w => w.Role == role)
            ?? throw new InvalidOperationException($"No slot writer is registered for {role}.");

        var files = new List<StoredContent>();
        var store = provider.GetRequiredService<PipelineArtefactStore>();
        var intake = provider.GetRequiredService<ContentIntake>();
        await using (var content = store.OpenRead(output.Sha256))
        {
            files.Add(await intake.FromStreamAsync(content, Path.GetFileName(output.Path), null, ct));
        }

        var publisher = await AccessContextResolver.ResolveAsync(db, publisherId);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var cave = await db.Features.SingleAsync(f => f.Id == caveFeatureId, ct);
        var publication = new PipelinePublication
        {
            PipelineProjectId = release.PipelineProjectId,
            Number = (await db.PipelinePublications.Where(p => p.PipelineProjectId == release.PipelineProjectId)
                .MaxAsync(p => (int?)p.Number, ct) ?? 0) + 1,
            PipelineReleaseId = release.Id,
            Targets = [output.TargetId],
            CoveredCaves = [caveFeatureId],
            PublishedBy = publisherId,
            StartedAt = DateTimeOffset.UtcNow,
            Acknowledged = [.. acknowledged ?? []],
        };
        db.PipelinePublications.Add(publication);
        CaveSurvey survey;
        if (surveyId is { } given)
        {
            survey = await db.CaveSurveys.SingleAsync(s => s.Id == given, ct);
        }
        else
        {
            survey = new CaveSurvey { CaveFeatureId = caveFeatureId, Title = "Invented published survey", Source = SurveyOrigin.Therion };
            db.CaveSurveys.Add(survey);
        }

        if (slot is not null)
        {
            db.PipelineSlots.Attach(slot);
        }

        var batch = new UploadBatch { StartedByUserId = publisherId, Source = UploadSource.Interactive, Label = "invented publication" };
        db.UploadBatches.Add(batch);
        var version = new SurveyUpload
        {
            CaveFeatureId = caveFeatureId,
            CaveSurveyId = survey.Id,
            UploadBatchId = batch.Id,
            Source = SurveyOrigin.Therion,
            SurveyTitle = survey.Title,
            VersionAt = DateTimeOffset.UtcNow,
            RequestedBy = publisherId,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(24),
            Status = SurveyUploadStatus.Succeeded,
        };
        db.SurveyUploads.Add(version);
        await db.SaveChangesAsync(ct);

        try
        {
            var before = slot is null ? null : await writer.FactsAsync(slot, forUpdate: true, ct);
            SlotWritten? written = null;
            string? refused = null;
            await transaction.CreateSavepointAsync("slot_write", ct);
            try
            {
                written = await writer.WriteAsync(
                    new SlotWrite(publication, release, output, files, slot, cave, survey, version, publisher, kind), ct);
                await transaction.ReleaseSavepointAsync("slot_write", ct);
            }
            catch (SlotRefused refusal)
            {
                await transaction.RollbackToSavepointAsync("slot_write", ct);
                refused = refusal.Code;
            }

            if (slot is null && written is not null)
            {
                slot = new PipelineSlot
                {
                    PipelineProjectId = release.PipelineProjectId,
                    TargetId = output.TargetId,
                    OutputId = output.OutputId,
                    Role = role,
                    CaveFeatureId = caveFeatureId,
                    SurveyModelId = role == PipelineSlotRole.Model ? written.EntityId : null,
                    DocumentId = role == PipelineSlotRole.Document ? written.EntityId : null,
                    GeoreferencedMapId = role == PipelineSlotRole.MapSheet ? written.EntityId : null,
                    GeofileId = role == PipelineSlotRole.VectorLayer ? written.EntityId : null,
                };
                db.PipelineSlots.Add(slot);
            }

            else if (slot is not null && written is not null && kind == PublishActionKind.Create)
            {
                // A slot whose thing is gone is written into again by a create.
                slot.SurveyModelId = role == PipelineSlotRole.Model ? written.EntityId : null;
                slot.DocumentId = role == PipelineSlotRole.Document ? written.EntityId : null;
                slot.GeoreferencedMapId = role == PipelineSlotRole.MapSheet ? written.EntityId : null;
                slot.GeofileId = role == PipelineSlotRole.VectorLayer ? written.EntityId : null;
            }

            SlotNotes? notes = null;
            if (slot is not null)
            {
                notes = await writer.TendAsync(slot, cave, [.. release.CoveredCaves.Union(publication.CoveredCaves)], version, publisher, ct);
                if (written is not null)
                {
                    slot.LastReleaseId = release.Id;
                    slot.LastPublicationId = publication.Id;
                    slot.LastSha256 = output.Sha256;
                }
            }

            publication.Status = PipelinePublicationStatus.Applied;
            publication.FinishedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            if (commit)
            {
                await transaction.CommitAsync(ct);
            }
            else
            {
                await transaction.RollbackAsync(ct);
            }

            return new SlotHarnessResult(before, written, refused, notes, slot, publication, version);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }
}
