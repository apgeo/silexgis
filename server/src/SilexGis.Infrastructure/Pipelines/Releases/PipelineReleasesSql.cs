// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using Npgsql;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Infrastructure.Pipelines.Releases;

/// <summary>
/// Raw SQL about releases that the build store's statements and the release routes share: which
/// releases are held, so the builds that name them are never dropped, and whether a release's files
/// are still in the store.
/// </summary>
public static class PipelineReleasesSql
{
    /// <summary>
    /// A condition, true when the release <paramref name="releaseColumn"/> names is held: it is Live
    /// for some target — the release of the newest applied publication of its link whose targets hold
    /// that target — or a live slot last took its file. "Latest", a repair and a rollback start from
    /// these, so a build whose release is held keeps its files. A release published over several
    /// caves is held for good: its snapshot is archived under no cave, so the build store holds the
    /// only copy of the source each of those caves was published from. A release a public share is fixed
    /// to is held while that share is neither withdrawn nor ended, open or closed for now — a share
    /// closed for another reason may open again, and its files must still be there. False for a null
    /// release.
    /// </summary>
    /// <param name="releaseColumn">The column, or alias and column, that names the release.</param>
    /// <param name="maxShareDays">
    /// The longest life the installation allows a share, in days; zero for none. A caller that leaves
    /// it out holds more, never less.
    /// </param>
    /// <remarks>
    /// The one definition every statement that drops builds asks — the count kept, the space limits,
    /// the storage report's offer and its delete — each with its own WHERE, so none can drop what
    /// another keeps. <paramref name="releaseColumn"/> is a column of the statement, never a value.
    /// </remarks>
    public static string Held(string releaseColumn, int maxShareDays = 0) => $"""
        ({releaseColumn} IS NOT NULL AND (
            EXISTS (
                SELECT 1 FROM pipeline_slots held_slot
                WHERE held_slot.last_release_id = {releaseColumn} AND held_slot.retired_at IS NULL)
            OR EXISTS (
                SELECT 1 FROM pipeline_publications held_by
                CROSS JOIN LATERAL unnest(held_by.targets) AS held_target(target)
                WHERE held_by.pipeline_release_id = {releaseColumn} AND held_by.status = 1
                  AND NOT EXISTS (
                      SELECT 1 FROM pipeline_publications later
                      WHERE later.pipeline_project_id = held_by.pipeline_project_id AND later.stage = held_by.stage
                        AND later.status = 1 AND later.number > held_by.number
                        AND held_target.target = ANY(later.targets)))
            OR EXISTS (
                SELECT 1 FROM pipeline_publications published
                WHERE published.pipeline_release_id = {releaseColumn} AND published.status = 1
                  AND (SELECT count(DISTINCT covered) FROM unnest(published.covered_caves) AS covered) > 1)
            OR EXISTS (
                SELECT 1 FROM pipeline_share_items fixed_item
                JOIN pipeline_shares fixed_share ON fixed_share.id = fixed_item.pipeline_share_id
                JOIN pipeline_publications fixed_to ON fixed_to.id = fixed_item.pipeline_publication_id
                WHERE fixed_to.pipeline_release_id = {releaseColumn} AND fixed_share.revoked_at IS NULL
                  AND (fixed_share.expires_at IS NULL OR fixed_share.expires_at > now()){Life(maxShareDays)})))
        """;

    /// <summary>The longest life's part of the condition: a number, never text, so nothing can be written into it.</summary>
    private static string Life(int maxShareDays) => maxShareDays <= 0
        ? string.Empty
        : $" AND fixed_share.created_at + make_interval(days => {maxShareDays.ToString(CultureInfo.InvariantCulture)}) > now()";

    /// <summary>
    /// Of <paramref name="releaseIds"/>, those whose files are all still there: every hash of the
    /// manifest is named by an artefact row of a build of the same link, so the collector keeps it.
    /// Asked by hash, never by the release's own build, which may be gone while later builds that
    /// reused the release still name every file. A release with no file — an archive — has them all.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> FilesAvailableAsync(
        SilexGisDbContext db, IReadOnlyCollection<Guid> releaseIds, CancellationToken ct)
    {
        var found = new HashSet<Guid>();
        if (releaseIds.Count == 0)
        {
            return found;
        }

        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            SELECT r.id FROM pipeline_releases r
            WHERE r.id = ANY(@ids)
              AND NOT EXISTS (
                  SELECT 1 FROM pipeline_release_outputs o
                  WHERE o.pipeline_release_id = r.id
                    AND NOT EXISTS (
                        SELECT 1 FROM pipeline_artefacts a
                        JOIN pipeline_runs u ON u.id = a.pipeline_run_id
                        WHERE a.sha256 = o.sha256 AND u.pipeline_project_id = r.pipeline_project_id))
            """;
        command.Parameters.Add(new NpgsqlParameter("ids", releaseIds.ToArray()));
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            found.Add(reader.GetGuid(0));
        }

        return found;
    }
}
