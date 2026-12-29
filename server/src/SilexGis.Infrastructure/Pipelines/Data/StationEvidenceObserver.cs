// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>
/// What the end of a model's reading means for the survey data of the targets whose live model slot
/// names it: their entrance and lead stations are taken from it, and the export of a target read
/// before this model was is read again against its surveys.
/// </summary>
/// <remarks>
/// <para>
/// The model's reading and the export's are two jobs started by one publication, in either order.
/// An export read first kept every session and took nothing as gone; this reading is the one that
/// filters it. Nothing happens for a target whose reading is not allowed, nor after a reading that
/// failed: the model has no stations to take or to filter by.
/// </para>
/// <para>
/// The station evidence stays with the model it was first taken from (see
/// <see cref="StationBindings.RefreshForModelAsync"/>).
/// </para>
/// </remarks>
public sealed class StationEvidenceObserver(SilexGisDbContext db, TimeProvider clock) : ISurveyModelReadObserver
{
    public async Task ReadEndedAsync(Guid modelId, bool succeeded, CancellationToken ct)
    {
        if (!succeeded)
        {
            return;
        }

        var targets = await db.PipelineSlots.AsNoTracking()
            .Where(s => s.SurveyModelId == modelId && s.Role == PipelineSlotRole.Model && s.RetiredAt == null)
            .Select(s => new { s.PipelineProjectId, s.TargetId })
            .Distinct()
            .ToListAsync(ct);
        var readAt = await db.SurveyModels.AsNoTracking().Where(m => m.Id == modelId).Select(m => m.UpdatedAt).FirstOrDefaultAsync(ct);
        var queued = false;
        foreach (var target in targets)
        {
            await StationBindings.RefreshForModelAsync(
                db, target.PipelineProjectId, target.TargetId, modelId, readAt, clock.GetUtcNow(), ct);
            var model = await PipelineTargetModels.OfAsync(db, target.PipelineProjectId, target.TargetId, ct);
            if (model is not { Read: true } || model.ModelId != modelId)
            {
                continue;
            }

            var state = await db.PipelineDataStates.AsNoTracking()
                .FirstOrDefaultAsync(s => s.PipelineProjectId == target.PipelineProjectId && s.TargetId == target.TargetId, ct);
            // Read against this reading already, the drawn leads too; or not read yet, in which case a
            // reading may be under way that saw the model unread, and one more queued costs a skip at most.
            if (state?.AllowedAt is null
                || (state.FilterModelId == modelId && state.FilterModelReadAt >= model.ReadAt
                    && await StationBindings.DrawnLeadsReadAsync(db, state, ct)))
            {
                continue;
            }

            queued |= (await PipelineDataReads.QueueLiveAsync(db, target.PipelineProjectId, [target.TargetId], again: false, ct)).Count > 0;
        }

        if (queued)
        {
            await db.SaveChangesAsync(ct);
        }
    }
}
