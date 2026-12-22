// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>The row locks a person's act on a link's survey evidence takes.</summary>
/// <remarks>
/// An act reads a row's state, decides from it and writes, in one transaction. Locking the row as it
/// is read makes a second act on it wait and then read the state the first left, so it is refused as
/// already decided instead of deciding the row again.
/// </remarks>
public static class PipelineEvidenceSql
{
    /// <summary>Locks one name of a survey until the caller's transaction ends; nothing when it is gone.</summary>
    public static Task LockPersonAsync(SilexGisDbContext db, Guid personId, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT 1 FROM pipeline_survey_people WHERE id = {0} FOR UPDATE", [personId], ct);

    /// <summary>Locks one session of a survey until the caller's transaction ends; nothing when it is gone.</summary>
    public static Task LockSessionAsync(SilexGisDbContext db, Guid sessionId, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT 1 FROM pipeline_survey_sessions WHERE id = {0} FOR UPDATE", [sessionId], ct);
}
