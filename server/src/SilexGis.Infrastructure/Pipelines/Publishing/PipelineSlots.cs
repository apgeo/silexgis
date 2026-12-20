// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>Questions about the things a repository's publications write.</summary>
public static class PipelineSlots
{
    /// <summary>
    /// Whether a slot that is not retired names the thing: a repository writes it, so nothing that
    /// cleans up after others may remove it.
    /// </summary>
    /// <param name="db">The context.</param>
    /// <param name="role">What kind of thing it is.</param>
    /// <param name="id">The thing's id.</param>
    /// <param name="ct">Stops the query.</param>
    public static Task<bool> NamesAsync(SilexGisDbContext db, PipelineSlotRole role, Guid id, CancellationToken ct)
    {
        var live = db.PipelineSlots.Where(s => s.RetiredAt == null);
        return role switch
        {
            PipelineSlotRole.Model => live.AnyAsync(s => s.SurveyModelId == id, ct),
            PipelineSlotRole.Document => live.AnyAsync(s => s.DocumentId == id, ct),
            PipelineSlotRole.MapSheet => live.AnyAsync(s => s.GeoreferencedMapId == id, ct),
            PipelineSlotRole.VectorLayer => live.AnyAsync(s => s.GeofileId == id, ct),
            _ => Task.FromResult(false),
        };
    }

    /// <summary>
    /// How many documents the link's live slots name belong to a cave that is protected now and are
    /// still wider than private, or still attached to the cave: a document reached that way gives
    /// the drawing of a protected cave to readers who may not place it.
    /// </summary>
    /// <param name="db">The context.</param>
    /// <param name="projectId">The link.</param>
    /// <param name="ct">Stops the query.</param>
    public static Task<int> NeedProtectingAsync(SilexGisDbContext db, Guid projectId, CancellationToken ct) =>
        NeedingProtection(db, projectId).CountAsync(ct);

    /// <summary>The link's live slots <see cref="NeedProtectingAsync"/> counts, by id.</summary>
    public static Task<List<Guid>> NeedingProtectionAsync(SilexGisDbContext db, Guid projectId, CancellationToken ct) =>
        NeedingProtection(db, projectId).ToListAsync(ct);

    /// <summary>
    /// The slot that writes a thing: the live one, else the newest retired one, or null when no
    /// publication of any link ever wrote it.
    /// </summary>
    /// <param name="db">The context.</param>
    /// <param name="role">What kind of thing it is.</param>
    /// <param name="id">The thing's id.</param>
    /// <param name="ct">Stops the query.</param>
    public static Task<PipelineSlot?> OfEntityAsync(SilexGisDbContext db, PipelineSlotRole role, Guid id, CancellationToken ct)
    {
        var slots = db.PipelineSlots.AsNoTracking();
        slots = role switch
        {
            PipelineSlotRole.Model => slots.Where(s => s.SurveyModelId == id),
            PipelineSlotRole.Document => slots.Where(s => s.DocumentId == id),
            PipelineSlotRole.MapSheet => slots.Where(s => s.GeoreferencedMapId == id),
            PipelineSlotRole.VectorLayer => slots.Where(s => s.GeofileId == id),
            _ => slots.Where(_ => false),
        };
        return slots
            .OrderBy(s => s.RetiredAt == null ? 0 : 1)
            .ThenByDescending(s => s.RetiredAt)
            .ThenByDescending(s => s.UpdatedAt)
            .FirstOrDefaultAsync(ct);
    }

    private static IQueryable<Guid> NeedingProtection(SilexGisDbContext db, Guid projectId) =>
        from slot in db.PipelineSlots
        where slot.PipelineProjectId == projectId && slot.RetiredAt == null && slot.Role == PipelineSlotRole.Document
        join cave in db.Features on slot.CaveFeatureId equals cave.Id
        where cave.IsProtectedEffective
        join document in db.Documents on slot.DocumentId equals document.Id
        where document.Visibility != Visibility.Private
            || document.CavingGroupId != null
            || db.Attachments.Any(a => a.FeatureId == slot.CaveFeatureId
                && db.StoredFiles.Any(f => f.Id == a.FileId
                    && db.DocumentVersions.Any(v => v.Id == f.DocumentVersionId && v.DocumentId == document.Id)))
        select slot.Id;
}
