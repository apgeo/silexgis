// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Documents;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Writes a release's drawing or other file into a document of the cave: a new document at the first
/// publication, a new revision of the same document at every later one.
/// </summary>
/// <remarks>
/// <para>
/// A new document follows the rule a survey upload's drawings follow: of a protected cave it is
/// private and bound to no club, otherwise it takes the cave's audience and club where the publisher
/// may bind to it. It is owned by the publisher, typed as a map when it is a drawing, carries the tag
/// a survey upload's outputs carry, and arrived with the publication's survey version.
/// </para>
/// <para>
/// A document of a protected cave is never attached to the cave: an attachment would list the cave's
/// drawing to everybody who reads the cave, which for a protected cave is publishing its position.
/// And because a cave may become protected after a document was made for it, every publication
/// narrows and detaches its slots' documents of a protected cave again, whatever it did to them.
/// </para>
/// <para>
/// A later publication adds a revision whoever wrote the head — a revision a person added by hand is
/// replaced, and stays in the history beneath the published one. The document's title is not rewritten:
/// a person may have renamed it.
/// </para>
/// </remarks>
public sealed class DocumentSlotWriter(SilexGisDbContext db, DocumentWriteService documents) : ISlotWriter
{
    /// <summary>The document kind a drawing is filed under.</summary>
    public const string DrawingType = "map";

    private const int MaxTitleLength = 300;
    private const string TagSavepoint = "pipeline_document_tag";

    public PipelineSlotRole Role => PipelineSlotRole.Document;

    public async Task<SlotFacts> FactsAsync(PipelineSlot slot, bool forUpdate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(slot);
        if (slot.DocumentId is not { } id)
        {
            return Gone(slot);
        }

        if (forUpdate)
        {
            await PipelineSlotSql.LockDocumentAsync(db, id, ct);
        }

        // The documents' filter hides one in the bin, which counts as gone: the next publication
        // makes the document again rather than writing into one somebody threw away.
        var head = await (
                from document in db.Documents.AsNoTracking()
                where document.Id == id
                join version in db.DocumentVersions.AsNoTracking() on document.Id equals version.DocumentId
                where version.IsCurrent
                select new
                {
                    document.Id,
                    Sha = db.StoredFiles.Where(f => f.DocumentVersionId == version.Id)
                        .OrderBy(f => f.CreatedAt)
                        .Select(f => f.Sha256)
                        .FirstOrDefault(),
                })
            .FirstOrDefaultAsync(ct);
        return head is null
            ? Gone(slot)
            : new SlotFacts(slot.Id, slot.TargetId, slot.OutputId, Role, head.Id, head.Sha, slot.LastSha256, Busy: false);
    }

    public async Task<SlotWritten> WriteAsync(SlotWrite write, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(write);
        var content = write.Files.Count > 0 ? write.Files[0] : throw new InvalidOperationException("A document is written from one file.");
        return write.Kind switch
        {
            PublishActionKind.Create => await CreateAsync(write, content, ct),
            PublishActionKind.Update => await UpdateAsync(write, content, ct),
            _ => throw new InvalidOperationException($"A document is not written for a {write.Kind} action."),
        };
    }

    public async Task<SlotNotes> TendAsync(
        PipelineSlot slot, Feature cave, SurveyUpload? version, AccessContext publisher, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(cave);
        return slot.DocumentId is { } id && cave.IsProtectedEffective
            ? await SlotDocumentProtection.ApplyAsync(db, id, cave.Id, ct)
            : new SlotNotes();
    }

    private async Task<SlotWritten> CreateAsync(SlotWrite write, StoredContent content, CancellationToken ct)
    {
        var cave = write.Cave;
        var audience = SurveyDocumentAudience.Resolve(
            write.Publisher, cave.IsProtectedEffective, cave.Visibility, cave.CavingGroupId, requested: null);
        if (audience.RefusalCode == CreateRules.ForbiddenCode)
        {
            throw new SlotRefused(PublishCodes.CreateForbidden);
        }

        // Only asked-for audiences are refused otherwise, and a publication asks for none: a club
        // audience the publisher may not bind to falls back to private, as for an upload's drawings.
        var (visibility, clubId) = audience.RefusalCode is null
            ? (audience.Visibility, audience.CavingGroupId)
            : (Visibility.Private, (Guid?)null);
        var tagId = await OutputTagAsync(ct);
        var drawing = IsDrawing(write.Output);
        var stored = documents.Create(
            content,
            TitleOf(write),
            write.Publisher.UserId,
            write.Publisher.UserId,
            CommitDay(write.Release),
            clubId);
        var document = db.Documents.Local.First(d => d.Id == stored.Version.DocumentId);
        document.Visibility = visibility;
        document.UploadBatchId = write.Version.UploadBatchId;
        if (drawing)
        {
            document.DocumentTypeId = await db.DocumentTypes.AsNoTracking()
                .Where(t => t.Code == DrawingType)
                .Select(t => (long?)t.Id)
                .FirstOrDefaultAsync(ct);
        }

        stored.Version.ChangeNote = NoteOf(write.Release);
        if (!cave.IsProtectedEffective)
        {
            db.Attachments.Add(new Attachment
            {
                FileId = stored.File.Id,
                FeatureId = cave.Id,
                Role = drawing ? AttachmentRole.Map2d : AttachmentRole.Other,
                AddedBy = write.Publisher.UserId,
            });
        }

        db.Taggings.Add(new Tagging
        {
            TagId = tagId,
            EntityType = AttachedEntityType.StoredFile,
            EntityId = stored.File.Id,
            AddedBy = write.Publisher.UserId,
        });
        return new SlotWritten(document.Id, stored.File.Id, new SlotNotes());
    }

    private async Task<SlotWritten> UpdateAsync(SlotWrite write, StoredContent content, CancellationToken ct)
    {
        if (write.Slot?.DocumentId is not { } id
            || await HeadVersionAsync(id, ct) is not { } head)
        {
            throw new SlotRefused(PublishCodes.ChangedMeanwhile);
        }

        // The attachments and the tags of the head move onto the new revision with it.
        var revision = await documents.AddVersionAsync(head, content, write.Publisher.UserId, ct);
        revision.Version.ChangeNote = NoteOf(write.Release);
        revision.Version.DocumentDate = CommitDay(write.Release);
        return new SlotWritten(id, revision.File.Id, new SlotNotes());
    }

    private async Task<Guid?> HeadVersionAsync(Guid documentId, CancellationToken ct) =>
        await (
                from document in db.Documents.AsNoTracking()
                where document.Id == documentId
                join version in db.DocumentVersions.AsNoTracking() on document.Id equals version.DocumentId
                where version.IsCurrent
                select (Guid?)version.Id)
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// The tag a survey upload's outputs carry, made the first time anything needs it. Made under a
    /// savepoint of its own: tags are installation-wide, so when another writer made it first, the
    /// attempt is rolled back alone and theirs is taken — the rest of the publication is untouched.
    /// </summary>
    private async Task<long> OutputTagAsync(CancellationToken ct)
    {
        var slug = Tag.Slugify(SurveyUploadArtefactStore.OutputTagName);
        if (await db.Tags.AsNoTracking().Where(t => t.Slug == slug).Select(t => (long?)t.Id).FirstOrDefaultAsync(ct) is { } id)
        {
            return id;
        }

        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("A publication writes inside its transaction.");
        var tag = new Tag { Name = SurveyUploadArtefactStore.OutputTagName, Slug = slug };
        await transaction.CreateSavepointAsync(TagSavepoint, ct);
        db.Tags.Add(tag);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.ReleaseSavepointAsync(TagSavepoint, ct);
            return tag.Id;
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackToSavepointAsync(TagSavepoint, ct);
            db.Entry(tag).State = EntityState.Detached;
            return await db.Tags.AsNoTracking().Where(t => t.Slug == slug).Select(t => t.Id).FirstAsync(ct);
        }
    }

    private SlotFacts Gone(PipelineSlot slot) =>
        new(slot.Id, slot.TargetId, slot.OutputId, Role, null, null, slot.LastSha256, Busy: false);

    /// <summary>
    /// Whether the output is a drawing — a plan or an elevation of the catalogue, or a PDF or an SVG
    /// taken from the configuration's own exports, which Therion makes only of maps and atlases.
    /// </summary>
    public static bool IsDrawing(PipelineReleaseOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Export is { } export
            ? export is "plan-pdf" or "extended-pdf" or "plan-svg" or "extended-svg"
            : PublishDefaults.Extension(output.Path) is ".pdf" or ".svg";
    }

    /// <summary>What a published revision says of itself: the release, and the commit it was built from.</summary>
    public static string NoteOf(PipelineRelease release)
    {
        ArgumentNullException.ThrowIfNull(release);
        var commit = release.CommitSha.Length <= 12 ? release.CommitSha : release.CommitSha[..12];
        return $"Release {release.Number} · {commit}";
    }

    private static DateOnly? CommitDay(PipelineRelease release) =>
        release.CommitTime is { } at ? DateOnly.FromDateTime(at.UtcDateTime) : null;

    private static string TitleOf(SlotWrite write)
    {
        string? title = null;
        using (var publish = JsonDocument.Parse(write.Output.Publish))
        {
            if (publish.RootElement.TryGetProperty("title", out var member) && member.ValueKind == JsonValueKind.String)
            {
                title = member.GetString();
            }
        }

        var name = string.IsNullOrWhiteSpace(title) ? write.Output.OutputId : title.Trim();
        return name.Length <= MaxTitleLength ? name : name[..MaxTitleLength];
    }
}
