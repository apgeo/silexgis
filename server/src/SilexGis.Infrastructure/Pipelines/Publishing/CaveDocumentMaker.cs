// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>A document of a cave to make from a file a linked repository's build wrote.</summary>
/// <param name="Content">The file, already in the file store.</param>
/// <param name="Title">The document's title.</param>
/// <param name="Cave">The cave it is of.</param>
/// <param name="Protected">
/// Whether it is made as a document of a protected cave: private, bound to no club and attached to
/// nothing. Said by the caller, because the file may draw more caves than this one.
/// </param>
/// <param name="Drawing">Whether it is a map, filed and attached as one.</param>
/// <param name="Author">Who makes it and owns it.</param>
/// <param name="Day">The day its content is of.</param>
/// <param name="Note">What its first revision says of itself.</param>
/// <param name="UploadBatchId">What it arrived with, if anything.</param>
/// <param name="BuildCaves">The caves the build covered, for a document no survey upload stands behind; see <see cref="Document.BuildCaves"/>.</param>
public sealed record NewCaveDocument(
    StoredContent Content,
    string Title,
    Feature Cave,
    bool Protected,
    bool Drawing,
    AccessContext Author,
    DateOnly? Day,
    string Note,
    Guid? UploadBatchId = null,
    IReadOnlyCollection<Guid>? BuildCaves = null);

/// <summary>
/// Makes a document of a cave from a build's file: the one place a publication's documents and those
/// a person saves out of a build are made, so both follow the same rule.
/// </summary>
/// <remarks>
/// The rule a survey upload's drawings follow: of a protected cave the document is private, bound to
/// no club and attached to nothing — an attachment would list the cave's drawing to everybody who
/// reads the cave, which for a protected cave is publishing its position. Otherwise it takes the
/// cave's audience, and its club where the author may bind to it — unless it names the caves of its
/// build, whose readers may change apart from this cave's. Such a document is given no audience of its
/// own, which would go on answering after one of them was made private; it is read through the cave it
/// is attached to, by whoever may read and place every one of them at that moment. It is typed as a map
/// when it is a drawing and carries the tag a survey upload's outputs carry.
/// </remarks>
public sealed class CaveDocumentMaker(SilexGisDbContext db, DocumentWriteService documents)
{
    /// <summary>The document kind a drawing is filed under.</summary>
    public const string DrawingType = "map";

    public const int MaxTitleLength = 300;

    private const string TagSavepoint = "pipeline_document_tag";

    /// <summary>
    /// Who a document of the cave made by <paramref name="author"/> would be open to, with
    /// <see cref="CreateRules.ForbiddenCode"/> when they may not make one.
    /// </summary>
    public static SurveyCaveAudience AudienceOf(AccessContext author, Feature cave, bool asProtected)
    {
        ArgumentNullException.ThrowIfNull(cave);
        var audience = SurveyDocumentAudience.Resolve(author, asProtected, cave.Visibility, cave.CavingGroupId, requested: null);

        // Only asked-for audiences are refused otherwise, and none is asked for: a club audience the
        // author may not bind to falls back to private, as for an upload's drawings.
        return audience.RefusalCode is null || audience.RefusalCode == CreateRules.ForbiddenCode
            ? audience
            : new SurveyCaveAudience(Visibility.Private, null);
    }

    /// <summary>
    /// The document, added to the context of the caller's transaction and not saved; null when the
    /// author may not make documents.
    /// </summary>
    public async Task<(Guid DocumentId, Guid FileId)?> CreateAsync(NewCaveDocument source, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        var audience = AudienceOf(source.Author, source.Cave, source.Protected);
        if (audience.Refused)
        {
            return null;
        }

        var tagId = await OutputTagAsync(ct);
        var title = source.Title.Length <= MaxTitleLength ? source.Title : source.Title[..MaxTitleLength];
        var stored = documents.Create(
            source.Content,
            title,
            source.Author.UserId,
            source.Author.UserId,
            source.Day,
            source.BuildCaves is null ? audience.CavingGroupId : null);
        var document = db.Documents.Local.First(d => d.Id == stored.Version.DocumentId);
        document.Visibility = source.BuildCaves is null ? audience.Visibility : Visibility.Private;
        document.UploadBatchId = source.UploadBatchId;
        document.BuildCaves = source.BuildCaves is null ? null : [.. source.BuildCaves];
        if (source.Drawing)
        {
            document.DocumentTypeId = await db.DocumentTypes.AsNoTracking()
                .Where(t => t.Code == DrawingType)
                .Select(t => (long?)t.Id)
                .FirstOrDefaultAsync(ct);
        }

        stored.Version.ChangeNote = source.Note;
        if (!source.Protected)
        {
            db.Attachments.Add(new Attachment
            {
                FileId = stored.File.Id,
                FeatureId = source.Cave.Id,
                Role = source.Drawing ? AttachmentRole.Map2d : AttachmentRole.Other,
                AddedBy = source.Author.UserId,
            });
        }

        db.Taggings.Add(new Tagging
        {
            TagId = tagId,
            EntityType = AttachedEntityType.StoredFile,
            EntityId = stored.File.Id,
            AddedBy = source.Author.UserId,
        });
        return (document.Id, stored.File.Id);
    }

    /// <summary>
    /// A new revision of <paramref name="documentId"/>, whoever wrote its head; the head's attachments
    /// and tags move onto it. Null when the document is gone or in the bin.
    /// </summary>
    public async Task<Guid?> ReviseAsync(
        Guid documentId, StoredContent content, Guid by, DateOnly? day, string note, CancellationToken ct)
    {
        if (await HeadVersionAsync(documentId, ct) is not { } head)
        {
            return null;
        }

        var revision = await documents.AddVersionAsync(head, content, by, ct);
        revision.Version.ChangeNote = note;
        revision.Version.DocumentDate = day;
        return revision.File.Id;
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
    /// attempt is rolled back alone and theirs is taken — the rest of the transaction is untouched.
    /// </summary>
    private async Task<long> OutputTagAsync(CancellationToken ct)
    {
        var slug = Tag.Slugify(SurveyUploadArtefactStore.OutputTagName);
        if (await db.Tags.AsNoTracking().Where(t => t.Slug == slug).Select(t => (long?)t.Id).FirstOrDefaultAsync(ct) is { } id)
        {
            return id;
        }

        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("A document of a build's file is made inside its caller's transaction.");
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
}
