// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Dapper;
using Microsoft.EntityFrameworkCore;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Analysis;

/// <summary>A result that was kept, and when it was computed.</summary>
public sealed record KeptAnalysis<T>(T Value, DateTimeOffset ComputedAt);

/// <summary>
/// Reads and writes kept analysis results (raw SQL lives only in *Sql.cs files).
/// </summary>
/// <remarks>
/// <b>No access walk: only for a caller that has already decided</b> that this reader may have the
/// result computed for them. The fingerprint is no substitute, being the same for every reader.
/// </remarks>
public static class AnalysisResultSql
{
    /// <summary>The kept result, or null when there is none or its inputs are no longer these.</summary>
    public static async Task<KeptAnalysis<T>?> FindAsync<T>(
        SilexGisDbContext db, string kind, Guid subjectId, Guid? otherSubjectId, string fingerprint, CancellationToken ct)
        where T : class
    {
        var row = await db.AnalysisResults.AsNoTracking()
            .Where(r => r.Kind == kind && r.SubjectId == subjectId && r.OtherSubjectId == otherSubjectId
                && r.Fingerprint == fingerprint)
            .Select(r => new { r.Result, r.ComputedAt })
            .FirstOrDefaultAsync(ct);

        return row is null || JsonSerializer.Deserialize<T>(row.Result, JsonSerializerOptions.Web) is not { } value
            ? null
            : new KeptAnalysis<T>(value, row.ComputedAt);
    }

    /// <summary>Keeps a result in place of whatever was kept for the same question before.</summary>
    public static Task SaveAsync<T>(
        SilexGisDbContext db, string kind, Guid subjectId, Guid? otherSubjectId, string fingerprint,
        KeptAnalysis<T> result, CancellationToken ct)
        where T : class
    {
        var parameters = new DynamicParameters();
        parameters.Add("id", Guid.CreateVersion7());
        parameters.Add("kind", kind);
        parameters.Add("subject", subjectId);
        parameters.Add("other", otherSubjectId, System.Data.DbType.Guid);
        parameters.Add("fingerprint", fingerprint);
        parameters.Add("result", JsonSerializer.Serialize(result.Value, JsonSerializerOptions.Web));
        parameters.Add("computed_at", result.ComputedAt);

        return db.Database.GetDbConnection().ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO analysis_results (id, kind, subject_id, other_subject_id, fingerprint, result, computed_at)
            VALUES (@id, @kind, @subject, @other, @fingerprint, @result::jsonb, @computed_at)
            ON CONFLICT (kind, subject_id, other_subject_id) DO UPDATE
            SET fingerprint = excluded.fingerprint, result = excluded.result, computed_at = excluded.computed_at
            """,
            parameters,
            cancellationToken: ct));
    }
}
