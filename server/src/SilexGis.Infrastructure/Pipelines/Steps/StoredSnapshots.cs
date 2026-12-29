// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Steps;

/// <summary>The snapshots of a project's commits that its earlier builds left in the store.</summary>
public static class StoredSnapshots
{
    /// <summary>How many of a project's earlier fetches are looked through for a commit.</summary>
    private const int LookBack = 20;

    /// <summary>
    /// The stored snapshot of <paramref name="commit"/> from one of the project's recent fetches, when
    /// it is still in the store; <paramref name="besides"/> is a build whose own fetch does not count.
    /// </summary>
    public static async Task<PipelineArtefact?> FindAsync(
        SilexGisDbContext db, PipelineArtefactStore store, Guid projectId, string commit, Guid? besides, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(store);
        var fetches = await (
            from step in db.PipelineStepRuns.AsNoTracking()
            join run in db.PipelineRuns.AsNoTracking() on step.PipelineRunId equals run.Id
            where run.PipelineProjectId == projectId && run.Id != besides && run.CommitSha == commit
                && step.StepId == PipelineEngine.FetchStepId && step.Status == PipelineStatus.Succeeded
            orderby step.FinishedAt descending
            select new { step.Id, step.ResultData })
            .Take(LookBack)
            .ToListAsync(ct);
        foreach (var fetch in fetches.Where(f => CommitOf(f.ResultData) == commit))
        {
            var snapshot = await db.PipelineArtefacts.AsNoTracking()
                .Where(a => a.PipelineStepRunId == fetch.Id && a.Port == "source")
                .FirstOrDefaultAsync(ct);
            if (snapshot is not null && store.Exists(snapshot.Sha256))
            {
                return snapshot;
            }
        }

        return null;
    }

    private static string? CommitOf(string? resultData)
    {
        if (resultData is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(resultData);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("commit", out var commit) && commit.ValueKind == JsonValueKind.String
            ? commit.GetString()
            : null;
    }
}
