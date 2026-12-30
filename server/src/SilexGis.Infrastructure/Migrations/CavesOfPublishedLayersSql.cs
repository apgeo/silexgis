// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Migrations;

/// <summary>
/// The hand-written statement of the migration that has a vector layer keep the caves a linked
/// repository's builds may have drawn into it.
/// </summary>
/// <remarks>
/// <para>
/// Kept beside the migration and called from it by one line, because it reaches installations whose
/// repositories have published layers already. Such a layer says only which cave it is tied to; that its
/// file may draw others is known as long as the repository is linked to them, and nothing would say it
/// once a cave is unlinked or the link deleted.
/// </para>
/// <para>
/// A layer is given the cave it is tied to, the cave its slot was made for, every cave its repository is
/// linked to now — a repository on the installation's own git server is linked to all that one is held
/// to — and those on the rows of every publication that wrote it and of the releases these published. A
/// binding whose cave was purged counts as the all-zero id, which names no cave and so is placed by
/// nobody, as everywhere else. Only layers a slot names are touched, and only ones that say nothing yet,
/// so running it again changes nothing. A layer whose link is gone already keeps its tie alone: nothing
/// is left that says what else it draws.
/// </para>
/// </remarks>
public static class CavesOfPublishedLayersSql
{
    /// <summary>Fills the column for the layers a repository's slot names.</summary>
    public const string Backfill = """
        with written as (
            select s.id as slot_id, s.geofile_id, s.cave_feature_id, s.last_release_id, s.last_publication_id,
                   p.id as project_id, p.cave_feature_id as own_cave_id, p.hosted_repository
            from pipeline_slots s
            join pipeline_projects p on p.id = s.pipeline_project_id
            where s.geofile_id is not null
        ),
        published as (
            select w.geofile_id, u.covered_caves, u.pipeline_release_id
            from written w
            join pipeline_publication_outputs o on o.pipeline_slot_id = w.slot_id
            join pipeline_publications u on u.id = o.pipeline_publication_id
            union all
            select w.geofile_id, u.covered_caves, u.pipeline_release_id
            from written w
            join pipeline_publications u on u.id = w.last_publication_id
        ),
        drawn as (
            select geofile_id, cave_feature_id as cave_id from written
            union
            select geofile_id, own_cave_id from written
            union
            select w.geofile_id, g.cave_feature_id
            from written w
            join geofiles g on g.id = w.geofile_id
            where g.cave_feature_id is not null
            union
            select w.geofile_id, coalesce(t.cave_feature_id, '00000000-0000-0000-0000-000000000000'::uuid)
            from written w
            join pipeline_project_targets t on t.pipeline_project_id = w.project_id
            union
            select w.geofile_id, h.cave_feature_id
            from written w
            join git_hosted_repository_caves h on h.repository_name = w.hosted_repository
            union
            select b.geofile_id, unnest(b.covered_caves) from published b
            union
            select b.geofile_id, unnest(r.covered_caves)
            from published b
            join pipeline_releases r on r.id = b.pipeline_release_id
            union
            select w.geofile_id, unnest(r.covered_caves)
            from written w
            join pipeline_releases r on r.id = w.last_release_id
        ),
        caves as (
            select geofile_id, array_agg(distinct cave_id) as cave_ids
            from drawn
            where cave_id is not null
            group by geofile_id
        )
        update geofiles g
        set build_caves = c.cave_ids
        from caves c
        where g.id = c.geofile_id and g.build_caves is null;
        """;
}
