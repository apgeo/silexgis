// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>One file of a build a person saves, with what it is saved as.</summary>
/// <param name="Project">The link the build is of.</param>
/// <param name="Run">The build.</param>
/// <param name="Artefact">Its file: one of its compiled outputs.</param>
/// <param name="CaveId">The cave the document is of: the one the file's target feeds.</param>
/// <param name="Author">Who saves it.</param>
public sealed record OutputToSave(PipelineProject Project, PipelineRun Run, PipelineArtefact Artefact, Guid CaveId, AccessContext Author);

/// <summary>The document an output was last saved to, when the person asking may change it.</summary>
/// <param name="SameFile">Whether it holds this very file now.</param>
public sealed record SavedBefore(Guid DocumentId, string Title, bool SameFile, DateTimeOffset SavedAt);

/// <summary>What saving an output did.</summary>
public enum OutputSaveOutcome
{
    Created,
    Revised,

    /// <summary>The document held this very file already.</summary>
    Unchanged,
}

/// <summary>The document an output is now in.</summary>
/// <param name="Notes">What saving a revision had to do to the document first, because it has to be private now.</param>
public sealed record OutputSaved(OutputSaveOutcome Outcome, Guid DocumentId, Guid FileId, SlotNotes Notes);

/// <summary>Why a document of an output is made private and kept off the cave's page.</summary>
public enum OutputPrivacy
{
    /// <summary>It is not: it is listed on the cave, for whoever may read and place every cave it may draw.</summary>
    AsTheCave,

    /// <summary>The location of a cave it may draw is protected, or that cave is gone for good.</summary>
    Protected,

    /// <summary>Another cave it may draw is read by fewer people than the cave it is of.</summary>
    ReadByFewer,
}

/// <summary>A saving that cannot be done as asked, with the stable code a route answers. Nothing was changed.</summary>
public sealed class OutputSaveRefused(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Saves a file of a linked repository's build as a document of its cave because a person asked for
/// it: outside any publication, owned by that person, and as private as a published one.
/// </summary>
/// <remarks>
/// <para>
/// The document is made by the rule every document of a build's file is made by
/// (<see cref="CaveDocumentMaker"/>), and held to more than a publication's: the file may draw every
/// cave the build or the link covers, and nobody looked it over before it was opened to a cave's
/// readers. So it is made private when <em>any</em> of those caves is protected, is gone for good, or
/// is read by fewer people than the cave the document is of.
/// </para>
/// <para>
/// No publication comes back to it, so the document carries those caves itself
/// (<see cref="Document.BuildCaves"/>) and is given no audience of its own: it is reached through the
/// cave's page, and whoever may not read or place one of them, or is denied one, does not reach it. One
/// of them protected later narrows an audience its owner gave it by hand, in the same save.
/// </para>
/// <para>
/// The link remembers which document an output was last saved to, so saving it again can add a
/// revision to it; only that document can be named, and only by somebody who may change it. A
/// revision of a document whose cave was protected since is narrowed and taken off the cave first.
/// </para>
/// </remarks>
public sealed class OutputDocuments(
    SilexGisDbContext db,
    IAccessService access,
    FeatureProtection protection,
    CaveDocumentMaker maker,
    PipelineArtefactStore buildStore,
    IFileStore fileStore,
    ContentIntake intake)
{
    /// <summary>The document named for a revision is not the one this output was saved to, is gone, or is not the caller's to change.</summary>
    public const string DocumentNotFoundCode = "pipeline_artefact.document_not_found";

    /// <summary>Whether a document of this output is made private and kept off the cave's page, and why.</summary>
    public async Task<OutputPrivacy> PrivacyAsync(OutputToSave output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(output);
        return await PrivacyAsync(await DrawnCavesAsync(output, ct), output.CaveId, ct);
    }

    /// <summary>
    /// Every cave the file may draw: the one it is of, each the link is bound to now, in the bin or
    /// purged as well, and each the build covered when it was planned.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> DrawnCavesAsync(OutputToSave output, CancellationToken ct) =>
    [
        .. new[] { output.CaveId }
            .Concat(await PipelineCaves.UnfilteredAsync(db, output.Project, ct))
            .Concat(output.Run.CoveredCaves ?? [])
            .Distinct(),
    ];

    private async Task<OutputPrivacy> PrivacyAsync(IReadOnlyList<Guid> drawn, Guid caveId, CancellationToken ct)
    {
        if ((await VectorLayerSlotWriter.ProtectedAsync(db, protection, drawn, ct)).Count > 0)
        {
            return OutputPrivacy.Protected;
        }

        var audiences = await db.Features.AsNoTracking().IgnoreQueryFilters()
            .Where(f => drawn.Contains(f.Id))
            .Select(f => new { f.Id, f.Visibility, f.CavingGroupId })
            .ToListAsync(ct);
        return audiences.SingleOrDefault(a => a.Id == caveId) is { } cave
            && audiences.Any(a => a.Id != caveId && PipelineProjectRules.ReadByFewer(a.Visibility, a.CavingGroupId, cave.Visibility, cave.CavingGroupId))
                ? OutputPrivacy.ReadByFewer
                : OutputPrivacy.AsTheCave;
    }

    /// <summary>The title a document of this output is proposed with: the repository's name and the output's.</summary>
    public static string TitleOf(PipelineProject project, PipelineArtefact artefact)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(artefact);
        return $"{project.Name} · {artefact.OutputId}";
    }

    /// <summary>The document this output was last saved to for this cave; null when there is none, or none the caller may change.</summary>
    public async Task<SavedBefore?> BeforeAsync(OutputToSave output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(output);
        return await WritableAsync(output, ct) is { } found
            ? new SavedBefore(
                found.Subject.Document.Id,
                found.Subject.Document.Title,
                found.File.Sha256 == output.Artefact.Sha256,
                found.Row.UpdatedAt)
            : null;
    }

    /// <summary>
    /// Saves the output: a new document, or a revision of <paramref name="revisionOf"/>, which has to
    /// be the document it was last saved to. Whoever calls has settled that the author may see the build
    /// and change the cave.
    /// </summary>
    /// <exception cref="OutputSaveRefused">The author may not make documents, the document named is not one to revise, or the file is gone.</exception>
    public async Task<OutputSaved> SaveAsync(OutputToSave output, string? title, Guid? revisionOf, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(output);
        var content = await CopyAsync(output.Artefact, ct);
        var kept = false;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            // One saving, and one publication, of a link at a time: what the row names is decided once.
            await PipelineStoreSql.LockProjectAsync(db, output.Project.Id, ct);
            var saved = revisionOf is { } documentId
                ? await ReviseAsync(output, documentId, content, ct)
                : await CreateAsync(output, title, content, ct);
            await db.SaveChangesAsync(ct);
            kept = saved.Outcome != OutputSaveOutcome.Unchanged;
            await transaction.CommitAsync(ct);
            return saved;
        }
        finally
        {
            if (!kept)
            {
                await fileStore.DeleteAsync(content.StoragePath, CancellationToken.None);
            }
        }
    }

    private async Task<OutputSaved> CreateAsync(OutputToSave output, string? title, StoredContent content, CancellationToken ct)
    {
        var cave = await db.Features.FirstOrDefaultAsync(f => f.Id == output.CaveId, ct)
            ?? throw new OutputSaveRefused(PublishCodes.TargetUnbound, "The cave the file is of is gone.");
        var drawn = await DrawnCavesAsync(output, ct);
        var made = await maker.CreateAsync(
            new NewCaveDocument(
                content,
                string.IsNullOrWhiteSpace(title) ? TitleOf(output.Project, output.Artefact) : title.Trim(),
                cave,
                Protected: await PrivacyAsync(drawn, cave.Id, ct) != OutputPrivacy.AsTheCave,
                Drawing: DocumentSlotWriter.IsDrawing(export: null, output.Artefact.Path),
                output.Author,
                DayOf(output.Run),
                NoteOf(output.Run),
                BuildCaves: drawn),
            ct) ?? throw new OutputSaveRefused(CreateRules.ForbiddenCode, "You may not add documents.");

        var target = output.Artefact.TargetId ?? string.Empty;
        var row = await db.PipelineSavedDocuments.FirstOrDefaultAsync(
            s => s.PipelineProjectId == output.Project.Id && s.TargetId == target && s.OutputId == output.Artefact.OutputId, ct);
        if (row is null)
        {
            row = new PipelineSavedDocument
            {
                PipelineProjectId = output.Project.Id,
                TargetId = target,
                OutputId = output.Artefact.OutputId!,
                LastSha256 = output.Artefact.Sha256,
            };
            db.PipelineSavedDocuments.Add(row);
        }

        row.CaveFeatureId = cave.Id;
        row.DocumentId = made.DocumentId;
        row.LastSha256 = output.Artefact.Sha256;
        row.SavedBy = output.Author.UserId;
        return new OutputSaved(OutputSaveOutcome.Created, made.DocumentId, made.FileId, new SlotNotes());
    }

    private async Task<OutputSaved> ReviseAsync(OutputToSave output, Guid documentId, StoredContent content, CancellationToken ct)
    {
        if (await WritableAsync(output, ct) is not { } found || found.Subject.Document.Id != documentId)
        {
            throw new OutputSaveRefused(DocumentNotFoundCode, "There is no such document of this file to add a revision to.");
        }

        // Before the revision, which carries the head's attachments onto itself: a document made while
        // the cave was open must not come out of this wider than one made now.
        var drawn = await DrawnCavesAsync(output, ct);
        var document = await db.Documents.FirstAsync(d => d.Id == documentId, ct);
        document.BuildCaves = [.. (document.BuildCaves ?? []).Union(drawn)];
        var notes = await PrivacyAsync(drawn, output.CaveId, ct) == OutputPrivacy.AsTheCave
            ? new SlotNotes()
            : await SlotDocumentProtection.ApplyAsync(db, documentId, output.CaveId, ct);
        await db.SaveChangesAsync(ct);

        if (found.File.Sha256 == output.Artefact.Sha256)
        {
            return new OutputSaved(OutputSaveOutcome.Unchanged, documentId, found.File.Id, notes);
        }

        var fileId = await maker.ReviseAsync(documentId, content, output.Author.UserId, DayOf(output.Run), NoteOf(output.Run), ct)
            ?? throw new OutputSaveRefused(DocumentNotFoundCode, "The document is gone.");
        found.Row.LastSha256 = output.Artefact.Sha256;
        found.Row.SavedBy = output.Author.UserId;
        return new OutputSaved(OutputSaveOutcome.Revised, documentId, fileId, notes);
    }

    /// <summary>
    /// The row, its document and the file it holds, when the document is of this output and this cave,
    /// is there, and the author may change it. A document in the bin is as good as gone.
    /// </summary>
    private async Task<Found?> WritableAsync(OutputToSave output, CancellationToken ct)
    {
        var target = output.Artefact.TargetId ?? string.Empty;
        var row = await db.PipelineSavedDocuments.FirstOrDefaultAsync(
            s => s.PipelineProjectId == output.Project.Id
                && s.TargetId == target
                && s.OutputId == output.Artefact.OutputId
                && s.CaveFeatureId == output.CaveId, ct);
        if (row is null || await DocumentQueries.CurrentFileAsync(db, row.DocumentId, ct) is not { File: { } file })
        {
            return null;
        }

        var subject = await DocumentQueries.FileSubjectAsync(db, file.Id, ct);
        return subject is not null && await DocumentAccessRules.CanWriteFileAsync(db, access, output.Author, subject, ct)
            ? new Found(row, subject, file)
            : null;
    }

    private async Task<StoredContent> CopyAsync(PipelineArtefact artefact, CancellationToken ct)
    {
        if (!buildStore.Holds(artefact.Sha256, artefact.SizeBytes))
        {
            throw Gone();
        }

        StoredContent content;
        await using (var source = buildStore.OpenRead(artefact.Sha256))
        {
            content = await intake.FromStreamAsync(source, Path.GetFileName(artefact.Path), declaredMediaType: null, ct);
        }

        if (content.Sha256 != artefact.Sha256)
        {
            await fileStore.DeleteAsync(content.StoragePath, CancellationToken.None);
            throw Gone();
        }

        return content;
    }

    private static OutputSaveRefused Gone() => new(PublishCodes.ReleaseFilesGone, "The build store no longer holds the file.");

    private static DateOnly? DayOf(PipelineRun run) => run.CommitTime is { } at ? DateOnly.FromDateTime(at.UtcDateTime) : null;

    private static string NoteOf(PipelineRun run) => run.CommitSha is { Length: > 0 } commit
        ? $"Build · {(commit.Length <= 12 ? commit : commit[..12])}"
        : "Build";

    private sealed record Found(PipelineSavedDocument Row, FileSubject Subject, StoredFile File);
}
