// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Migrations;

/// <summary>
/// The hand-written statement of the migration that has a generated write-up say which trip or camp
/// it is of.
/// </summary>
/// <remarks>
/// <para>
/// Kept beside the migration and called from it by one line, because it reaches installations that
/// already hold write-ups: one that was replaced by a newer one stayed in the library and lost its
/// only link to the trip or camp it describes, and with it every reason to withhold it from a
/// person a cave it names is denied to.
/// </para>
/// <para>
/// <b>Filled only where the data proves it.</b> Two facts have to agree: the file was filed in the
/// report slot of one trip or camp — it still is, or the history holds the row that took it out —
/// and its name carries that same record's mark, which only a generated write-up does. A document
/// that answers to two records is left alone, and so is one the history no longer covers: nothing
/// guesses from a title or a date, and nothing is deleted.
/// </para>
/// <para>
/// The numbers and words are the stored values as they stand here, frozen like the rest of a
/// migration: the report role 7, a trip 3, a camp 15, and what the history writes for a removed
/// attachment. An identifier in the history is compared as text and turned into one only after its
/// shape is checked, so no old row can stop the migration. Running it again changes nothing.
/// </para>
/// </remarks>
public static class WriteUpOfSql
{
    /// <summary>Fills the column for the write-ups whose trip or camp is proven.</summary>
    public const string Backfill = """
        with filed as (
            select a.file_id::text as file_id, a.entity_id::text as record_id, a.entity_type = 3 as on_trip
            from attachments a
            where a.role = 7 and a.entity_type in (3, 15) and a.entity_id is not null
            union
            select h.changes -> 'FileId' ->> 'old', h.root_entity_id, h.root_entity_type = 'TripLog'
            from audit_log h
            where h.entity_type = 'Attachment'
              and h.action = 'deleted'
              and h.root_entity_type in ('TripLog', 'Expedition')
              and lower(h.changes -> 'Role' ->> 'old') = 'report'
        ),
        marked as (
            select v.document_id, f.record_id
            from filed f
            join files s on s.id::text = f.file_id
            join document_versions v on v.id = s.document_version_id
            where f.record_id ~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
              and case when f.on_trip
                  then starts_with(s.original_name, 'trip-report-' || left(f.record_id, 8) || '-')
                      or s.original_name ~ (' - ' || left(f.record_id, 8) || '(\.[^.]*)?$')
                  else starts_with(s.original_name, 'expedition-report-' || left(f.record_id, 8) || '-')
              end
        ),
        proven as (
            select document_id, min(record_id) as record_id
            from marked
            group by document_id
            having count(distinct record_id) = 1
        )
        update documents d
        set write_up_of_id = p.record_id::uuid
        from proven p
        where p.document_id = d.id
          and d.write_up_of_id is null;
        """;
}
