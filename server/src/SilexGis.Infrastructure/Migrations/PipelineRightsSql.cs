// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Migrations;

/// <summary>
/// The hand-written statements of the migration that gives linked repositories rights of their own
/// and brings in the installation's pipeline templates.
/// </summary>
/// <remarks>
/// <para>
/// Kept beside the migration rather than inside it, and called from it by one line each, because
/// the migration reaches installations that already hold links and access entries: every existing
/// link must come out with an owner who exists, an audience and a club, and every existing
/// permission group with the rights over links it held through the cave. A migration that ever has
/// to be generated again keeps its columns and loses only these calls, and the test of the
/// migration fails until they are back.
/// </para>
/// <para>
/// The statements are frozen as written, like the rest of a migration: the numbers in them are the
/// stored values of the access vocabulary (domain 0 features, 26 linked repositories, 27 templates;
/// allow 0, deny 1; whole-domain scope 0, caving-group scope 2; Read 1, Write 2, Delete 4,
/// ManagePermissions 16, Create 64, Execute 128; the public audience 3, every signed-in account 2),
/// which are append-only and pinned by tests of their own. Every statement is guarded so that
/// running it again changes nothing.
/// </para>
/// </remarks>
public static class PipelineRightsSql
{
    /// <summary>
    /// Gives every existing link an owner, an audience, a club and its template column. Runs between
    /// adding the columns as nullable and setting the two that must be filled to not null.
    /// </summary>
    public const string Backfill = """
        -- 1. The owner is whoever linked, where that account still exists — whatever they hold on
        --    the cave today, on purpose. A linker who has since lost Write on the cave and still
        --    places it holds every action on the link: its settings, its logs, its grants, handing
        --    it over and unlinking it. Building it and changing where it is fetched from still ask
        --    the cave's Write, and its automatic builds pause at the next look, when the owner is
        --    found unable to build. A link is its linker's work, and they are the one to hand it on.
        update pipeline_projects p
        set owner_user_id = p.created_by
        where p.owner_user_id is null
          and exists (select 1 from users u where u.id = p.created_by);

        -- 2. Where the linker is gone, the link goes to the cave's owner, who never linked anything:
        --    automatic builds are switched off and the row says why. A feature's owner is held by a
        --    restricting key, so that account exists.
        update pipeline_projects p
        set owner_user_id = f.owner_user_id,
            watching = false,
            watch_paused_code = 'pipeline_project.owner_unconfirmed',
            watch_paused_since = now()
        from features f
        where f.id = p.cave_feature_id
          and p.owner_user_id is null;

        -- 3. The audience and the club are the cave's, as they are when this runs; a public cave
        --    gives every signed-in account, because nothing about a link is shown to a visitor.
        update pipeline_projects p
        set visibility = case when f.visibility = 3 then 2 else f.visibility end,
            caving_group_id = f.caving_group_id
        from features f
        where f.id = p.cave_feature_id
          and p.visibility is null;

        -- 4. The template a link takes its sections from. A stored document that is not an object,
        --    gives sections of its own, or names something that is not a reference leaves the
        --    column null: this statement must never fail the migration on a document that does
        --    not validate. The pattern is the pipeline file schema's own for "extends".
        update pipeline_projects
        set template = definition ->> 'extends'
        where template is null
          and jsonb_typeof(definition) = 'object'
          and jsonb_typeof(definition -> 'extends') = 'string'
          and not (definition ? 'targets')
          and definition ->> 'extends' ~ '^[a-z][a-z0-9-]{0,39}/[a-z][a-z0-9-]{0,39}@[1-9][0-9]{0,3}$';
        """;

    /// <summary>
    /// The entries over the two new domains for permission groups that exist when the migration
    /// runs. A domain added to the seeders reaches only groups created afterwards, so the groups
    /// an installation already has are given their rights here, once.
    /// </summary>
    public const string SeedEntries = """
        -- A. Administrators, linked repositories: Read, Write, Delete, ManagePermissions, Execute.
        --    An explicit list: no Share, which is held back for publishing and is nobody's by a
        --    seed, and no flag the domain does not take.
        insert into access_entries (permission_group_id, effect, domain, actions, scope_kind, created_at, updated_at)
        select g.id, 0, 26, 151, 0, now(), now()
        from permission_groups g
        where g.slug = 'administrators'
          and not exists (select 1 from access_entries e where e.permission_group_id = g.id and e.domain = 26);

        -- B. Administrators, templates: Read, Write, Delete, Create.
        insert into access_entries (permission_group_id, effect, domain, actions, scope_kind, created_at, updated_at)
        select g.id, 0, 27, 71, 0, now(), now()
        from permission_groups g
        where g.slug = 'administrators'
          and not exists (select 1 from access_entries e where e.permission_group_id = g.id and e.domain = 27);

        -- C. Every other permission group receives over linked repositories what it holds over
        --    features now, at the same scope: Read where it reads, Write and Execute where it
        --    writes. A group an operator narrowed gets the narrowed right; a group with no entry
        --    over features at a scope gets none there; several entries of one group at one scope
        --    fold into one. Not copied: denies, entries held by one account or club directly,
        --    entries narrowed to a kind, a type, a subtree, a set or one object, and entries given
        --    through an expedition. No Share, Delete or ManagePermissions comes out of it.
        --
        --    A group that holds any deny over features, at any scope, gets Read alone over links.
        --    Its denies are not copied, and a deny narrower than the whole domain — Write refused
        --    on one cave, a kind, a subtree, a set — has no counterpart over links, whose entries
        --    are by club or for the whole domain. Before this migration such a group's members
        --    could change a link, stop its builds and read its logs only where the cave's Write was
        --    not refused them; copying the allow alone would give them all three on the caves the
        --    deny was written for. Read takes nothing away that they had — seeing a link was
        --    always the cave's Read and its exact position — and an owner gives more by hand where
        --    it is meant.
        insert into access_entries (permission_group_id, effect, domain, actions, scope_kind, scope_id, created_at, updated_at)
        select e.permission_group_id, 0, 26,
               bit_or(case when d.permission_group_id is null
                           then (e.actions & 1) | (e.actions & 2) | (case when (e.actions & 2) <> 0 then 128 else 0 end)
                           else (e.actions & 1)
                      end),
               e.scope_kind, e.scope_id, now(), now()
        from access_entries e
        join permission_groups g on g.id = e.permission_group_id
        left join (
            select distinct x.permission_group_id
            from access_entries x
            where x.domain = 0
              and x.effect = 1
              and x.permission_group_id is not null) d on d.permission_group_id = e.permission_group_id
        where e.domain = 0
          and e.effect = 0
          and e.scope_kind in (0, 2)
          and e.feature_kind is null
          and e.feature_type_id is null
          and e.granted_via_expedition_id is null
          and (e.actions & 3) <> 0
          and g.slug not in ('administrators', 'full-administrators')
          and not exists (
              select 1 from access_entries x
              where x.permission_group_id = e.permission_group_id
                and x.domain = 26
                and x.scope_kind = e.scope_kind
                and x.scope_id is not distinct from e.scope_id)
        group by e.permission_group_id, e.scope_kind, e.scope_id
        having bit_or(case when d.permission_group_id is null then e.actions & 3 else e.actions & 1 end) <> 0;
        """;

    /// <summary>The entries over the two domains, removed before the columns and the table go.</summary>
    public const string Down = """
        delete from access_entries where domain in (26, 27);
        """;
}
