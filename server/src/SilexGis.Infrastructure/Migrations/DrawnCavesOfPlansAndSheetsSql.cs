// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Migrations;

/// <summary>
/// The hand-written statements of the migration that has a published document and a map sheet keep the
/// caves a linked repository's builds may have drawn into them.
/// </summary>
/// <remarks>
/// <para>
/// Kept beside the migration and called from it, because it reaches installations whose repositories have
/// published plans and sheets already. Such a thing says at most which cave it is tied to; that its file may
/// draw others is known as long as the repository is linked to them, and nothing would say it once a cave is
/// unlinked or the link deleted. Nor does a document say that a repository writes it once its slot is gone.
/// </para>
/// <para>
/// Each is given the caves the same step gave the vector layers: the cave a sheet is tied to, the cave its
/// slot was made for, every cave its repository is linked to now — a repository on the installation's own git
/// server is linked to all that one is held to — and those on the rows of every publication that wrote it
/// and of the releases these published. A binding whose cave was purged counts as the all-zero id, which
/// names no cave and so is placed by nobody. Only things a slot names are touched, a document in the bin
/// among them, and only those that say nothing yet, so running it again changes nothing. A cave a document
/// was already given is kept.
/// </para>
/// <para>
/// Two kinds of thing are not found, and stay as open as they were. A thing whose link is gone keeps what it
/// has: nothing is left that says what else it draws. And so does the document of a published sheet that was
/// deleted: only the bytes of its file say that a repository wrote it, and somebody may have filed the same
/// bytes as a document of their own, which must not be taken from them.
/// </para>
/// </remarks>
public static class DrawnCavesOfPlansAndSheetsSql
{
    private const string Caves = """
        with written as (
            select s.id as slot_id, coalesce(s.document_id, s.georeferenced_map_id) as thing_id, s.cave_feature_id, s.last_release_id, s.last_publication_id,
                   p.id as project_id, p.cave_feature_id as own_cave_id, p.hosted_repository
            from pipeline_slots s
            join pipeline_projects p on p.id = s.pipeline_project_id
            where s.document_id is not null or s.georeferenced_map_id is not null
        ),
        published as (
            select w.thing_id, u.covered_caves, u.pipeline_release_id
            from written w
            join pipeline_publication_outputs o on o.pipeline_slot_id = w.slot_id
            join pipeline_publications u on u.id = o.pipeline_publication_id
            union all
            select w.thing_id, u.covered_caves, u.pipeline_release_id
            from written w
            join pipeline_publications u on u.id = w.last_publication_id
        ),
        drawn as (
            select thing_id, cave_feature_id as cave_id from written
            union
            select thing_id, own_cave_id from written
            union
            select w.thing_id, m.cave_feature_id
            from written w
            join georeferenced_maps m on m.id = w.thing_id
            where m.cave_feature_id is not null
            union
            select w.thing_id, coalesce(t.cave_feature_id, '00000000-0000-0000-0000-000000000000'::uuid)
            from written w
            join pipeline_project_targets t on t.pipeline_project_id = w.project_id
            union
            select w.thing_id, h.cave_feature_id
            from written w
            join git_hosted_repository_caves h on h.repository_name = w.hosted_repository
            union
            select b.thing_id, unnest(b.covered_caves) from published b
            union
            select b.thing_id, unnest(r.covered_caves)
            from published b
            join pipeline_releases r on r.id = b.pipeline_release_id
            union
            select w.thing_id, unnest(r.covered_caves)
            from written w
            join pipeline_releases r on r.id = w.last_release_id
        ),
        caves as (
            select thing_id, array_agg(distinct cave_id) as cave_ids
            from drawn
            where cave_id is not null
            group by thing_id
        )
        """;

    /// <summary>Marks the documents a repository's slot names as written by it, with their caves.</summary>
    public const string Documents = Caves + """

        update documents d
        set build_caves = (
                select array_agg(distinct cave_id)
                from unnest(coalesce(d.build_caves, '{}'::uuid[]) || c.cave_ids) as cave_id),
            written_by_repository = true
        from caves c
        where d.id = c.thing_id and not d.written_by_repository;
        """;

    /// <summary>Fills the column for the sheets a repository's slot names.</summary>
    public const string Sheets = Caves + """

        update georeferenced_maps m
        set build_caves = c.cave_ids
        from caves c
        where m.id = c.thing_id and m.build_caves is null;
        """;
}
