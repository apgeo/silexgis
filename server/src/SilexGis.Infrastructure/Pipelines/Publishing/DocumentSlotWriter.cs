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
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Writes a release's drawing or other file into a document of the cave: a new document at the first
/// publication, a new revision of the same document at every later one.
/// </summary>
/// <remarks>
/// <para>
/// A new document is made by the rule every document of a build's file is made by
/// (<see cref="CaveDocumentMaker"/>): of a protected cave private and bound to no club, otherwise the
/// cave's audience and club where the publisher may bind to it. It is owned by the publisher and
/// arrived with the publication's survey version.
/// </para>
/// <para>
/// A document of a protected cave is never attached to the cave: an attachment would list the cave's
/// drawing to everybody who reads the cave, which for a protected cave is publishing its position.
/// And because a cave may become protected after a document was made for it, every publication
/// narrows and detaches its slots' documents of a protected cave again, whatever it did to them.
/// </para>
/// <para>
/// A plan of an open cave may draw a protected neighbour the repository covers as well. Its document keeps
/// the open cave's audience and its place on that cave's page, and every read of it asks each of the
/// caves it may draw, which are written on it here (<see cref="SlotCaves"/>): a person who may place all of
/// them finds it where they would look for it, and for anybody else it does not exist.
/// </para>
/// <para>
/// A later publication adds a revision whoever wrote the head — a revision a person added by hand is
/// replaced, and stays in the history beneath the published one. The document's title is not rewritten:
/// a person may have renamed it.
/// </para>
/// </remarks>
public sealed class DocumentSlotWriter(SilexGisDbContext db, CaveDocumentMaker maker, FeatureProtection protection) : ISlotWriter
{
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
        var drawn = await SlotCaves.ToWriteAsync(db, protection, write, ct);
        var content = write.Files.Count > 0 ? write.Files[0] : throw new InvalidOperationException("A document is written from one file.");
        return write.Kind switch
        {
            PublishActionKind.Create => await CreateAsync(write, content, drawn, ct),
            PublishActionKind.Update => await UpdateAsync(write, content, ct),
            _ => throw new InvalidOperationException($"A document is not written for a {write.Kind} action."),
        };
    }

    public async Task<SlotNotes> TendAsync(
        PipelineSlot slot, Feature cave, IReadOnlyCollection<Guid> coveredCaves, SurveyUpload? version, AccessContext publisher, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(cave);
        if (slot.DocumentId is not { } id)
        {
            return new SlotNotes();
        }

        if (await db.Documents.IgnoreQueryFilters().FirstOrDefaultAsync(d => d.Id == id, ct) is { } document)
        {
            SlotCaves.Mark(document, await SlotCaves.DrawnAsync(db, slot.PipelineProjectId, [cave.Id, .. coveredCaves], ct));
        }

        return cave.IsProtectedEffective ? await SlotDocumentProtection.ApplyAsync(db, id, cave.Id, ct) : new SlotNotes();
    }

    private async Task<SlotWritten> CreateAsync(SlotWrite write, StoredContent content, IReadOnlyList<Guid> drawn, CancellationToken ct)
    {
        var made = await maker.CreateAsync(
            new NewCaveDocument(
                content,
                TitleOf(write),
                write.Cave,
                Protected: write.Cave.IsProtectedEffective,
                Drawing: IsDrawing(write.Output),
                write.Publisher,
                CommitDay(write.Release),
                NoteOf(write.Release),
                write.Version.UploadBatchId),
            ct) ?? throw new SlotRefused(PublishCodes.CreateForbidden);

        // In the save that makes it, so that it is at no moment read by its audience alone.
        SlotCaves.Mark(db.Documents.Local.First(d => d.Id == made.DocumentId), drawn);
        return new SlotWritten(made.DocumentId, made.FileId, new SlotNotes());
    }

    private async Task<SlotWritten> UpdateAsync(SlotWrite write, StoredContent content, CancellationToken ct)
    {
        if (write.Slot?.DocumentId is not { } id
            || await maker.ReviseAsync(id, content, write.Publisher.UserId, CommitDay(write.Release), NoteOf(write.Release), ct) is not { } fileId)
        {
            throw new SlotRefused(PublishCodes.ChangedMeanwhile);
        }

        return new SlotWritten(id, fileId, new SlotNotes());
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
        return IsDrawing(output.Export, output.Path);
    }

    /// <summary>The same of an output known by its export, or null for a taken file, and its file's path.</summary>
    public static bool IsDrawing(string? export, string path) => export is null
        ? PublishDefaults.Extension(path) is ".pdf" or ".svg"
        : export is "plan-pdf" or "extended-pdf" or "plan-svg" or "extended-svg";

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

        return string.IsNullOrWhiteSpace(title) ? write.Output.OutputId : title.Trim();
    }
}
