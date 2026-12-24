// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>The model a target's survey data is read against: the one its model slot names, and whether its reading has ended.</summary>
/// <param name="ModelId">The model.</param>
/// <param name="Read">Its stations are there: its reading ended and wrote them.</param>
/// <param name="ReadAt">
/// Its read stamp — the model row's last change, which its reading's end is — compared with what a
/// reading of the export was filtered by.
/// </param>
public sealed record PipelineTargetModel(Guid ModelId, bool Read, DateTimeOffset ReadAt);

/// <summary>Finds the model of a target that its survey data is read against.</summary>
public static class PipelineTargetModels
{
    /// <summary>
    /// The model the target's live model slot names — a Loch model before a Survex one when the
    /// target publishes both — or null when it has none.
    /// </summary>
    public static async Task<PipelineTargetModel?> OfAsync(SilexGisDbContext db, Guid projectId, string targetId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var models = await (
                from slot in db.PipelineSlots.AsNoTracking()
                where slot.PipelineProjectId == projectId && slot.TargetId == targetId
                    && slot.Role == PipelineSlotRole.Model && slot.RetiredAt == null
                join model in db.SurveyModels.AsNoTracking() on slot.SurveyModelId equals model.Id
                orderby model.Format == SurveyModelFormat.Lox descending, slot.OutputId
                select new { model.Id, model.Status, model.ReaderVersion, model.UpdatedAt })
            .ToListAsync(ct);
        return models.FirstOrDefault() is { } first
            ? new PipelineTargetModel(first.Id, first.Status == SurveyModelStatus.Ready && first.ReaderVersion != null, first.UpdatedAt)
            : null;
    }
}
