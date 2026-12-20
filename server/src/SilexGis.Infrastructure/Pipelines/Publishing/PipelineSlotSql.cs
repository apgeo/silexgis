// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>The row locks the survey model's and the document's slot writers take on the thing a slot names.</summary>
/// <remarks>
/// A publication reads each slot's thing, plans from what it read, and writes — all in one
/// transaction. Locking the thing's row when it is read for the plan makes a person's write to it
/// (a new revision, a rename, a delete) wait for the publication, or commit first and be seen by
/// it; either way the plan is made from what is there when it is applied.
/// </remarks>
public static class PipelineSlotSql
{
    /// <summary>Locks one survey model's row until the caller's transaction ends; nothing when it is gone.</summary>
    public static Task LockModelAsync(SilexGisDbContext db, Guid modelId, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT 1 FROM survey_models WHERE id = {0} FOR UPDATE", [modelId], ct);

    /// <summary>Locks one document's row until the caller's transaction ends; nothing when it is gone.</summary>
    public static Task LockDocumentAsync(SilexGisDbContext db, Guid documentId, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT 1 FROM documents WHERE id = {0} FOR UPDATE", [documentId], ct);
}
