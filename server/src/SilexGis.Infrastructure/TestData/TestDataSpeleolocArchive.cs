// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;

namespace SilexGis.Infrastructure.TestData;

/// <summary>A place a phone knows in a cave: a marker with its code, and how deep it lies.</summary>
public sealed record TestDataPhonePlace(Guid Id, string Title, string Code, double? DepthM, bool Entrance);

/// <summary>A place scanned on a recorded trip, and when.</summary>
public sealed record TestDataPhoneScan(Guid PlaceId, DateTimeOffset At, string? Notes);

/// <summary>
/// Writes the archive a SpeleoLoc phone exports: its SQLite database of caves, places and recorded
/// trips with their scans, zipped with the manifest the phone writes beside it. The tables and
/// columns are the ones the application's archive reader reads; identifiers are stored as sixteen
/// bytes in the order the standard prints them, as the phone stores them.
/// </summary>
public static class TestDataSpeleolocArchive
{
    public static byte[] Write(
        string scratchDirectory,
        Guid deviceUserId,
        Guid caveId,
        string caveTitle,
        string caveCode,
        IReadOnlyList<TestDataPhonePlace> places,
        Guid tripId,
        string tripTitle,
        DateTimeOffset startedAt,
        DateTimeOffset endedAt,
        string? log,
        IReadOnlyList<TestDataPhoneScan> scans)
    {
        ArgumentNullException.ThrowIfNull(places);
        ArgumentNullException.ThrowIfNull(scans);
        var directory = Path.Combine(scratchDirectory, $"speleoloc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "speleo_loc.sqlite");
        try
        {
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            }.ToString()))
            {
                connection.Open();
                Execute(connection, """
                    create table caves (
                        uuid blob primary key not null, title text not null, description text,
                        surface_area_uuid blob, cave_local_index text,
                        created_at integer, updated_at integer, deleted_at integer,
                        created_by_user_uuid blob, last_modified_by_user_uuid blob);
                    create table cave_places (
                        uuid blob primary key not null, title text not null, description text,
                        cave_uuid blob not null, place_code_identifier text, qr_code_resource_identifier text,
                        cave_area_uuid blob, latitude numeric(10,8), longitude numeric(11,8),
                        altitude numeric(7,2), depth_in_cave numeric(7,2),
                        is_entrance integer not null default 0, is_main_entrance integer not null default 0,
                        created_at integer, updated_at integer, deleted_at integer,
                        created_by_user_uuid blob, last_modified_by_user_uuid blob);
                    create table cave_trips (
                        uuid blob primary key not null, cave_uuid blob not null, title text not null,
                        description text, trip_started_at integer not null, trip_ended_at integer, log text,
                        created_at integer, updated_at integer, deleted_at integer,
                        created_by_user_uuid blob, last_modified_by_user_uuid blob, device_uuid blob);
                    create table cave_trip_points (
                        uuid blob primary key not null, cave_trip_uuid blob not null, cave_place_uuid blob,
                        scanned_at integer not null, notes text,
                        created_at integer, updated_at integer, deleted_at integer,
                        created_by_user_uuid blob, last_modified_by_user_uuid blob);
                    create table documentation_files (
                        uuid blob primary key not null, title text not null, file_name text not null,
                        file_size integer not null, file_hash text, file_type text not null,
                        created_at integer, updated_at integer, deleted_at integer);
                    create table documentation_files_to_cave_trips (
                        uuid blob primary key not null, documentation_file_uuid blob not null,
                        cave_trip_uuid blob not null, created_at integer, deleted_at integer);
                    """);
                Insert(connection, "insert into caves (uuid, title, cave_local_index, created_by_user_uuid) values (@u, @t, @i, @b)",
                    ("@u", Bytes(caveId)), ("@t", caveTitle), ("@i", caveCode), ("@b", Bytes(deviceUserId)));
                foreach (var place in places)
                {
                    Insert(connection,
                        "insert into cave_places (uuid, title, cave_uuid, place_code_identifier, qr_code_resource_identifier, "
                        + "depth_in_cave, is_entrance, is_main_entrance, created_by_user_uuid) values (@u, @t, @c, @p, @q, @d, @e, @m, @b)",
                        ("@u", Bytes(place.Id)), ("@t", place.Title), ("@c", Bytes(caveId)), ("@p", place.Code), ("@q", "Q" + place.Code),
                        ("@d", place.DepthM is { } depth ? depth : DBNull.Value), ("@e", place.Entrance ? 1 : 0), ("@m", place.Entrance ? 1 : 0),
                        ("@b", Bytes(deviceUserId)));
                }

                Insert(connection,
                    "insert into cave_trips (uuid, cave_uuid, title, trip_started_at, trip_ended_at, log, created_by_user_uuid, device_uuid) "
                    + "values (@u, @c, @t, @s, @e, @l, @b, @d)",
                    ("@u", Bytes(tripId)), ("@c", Bytes(caveId)), ("@t", tripTitle), ("@s", startedAt.ToUnixTimeMilliseconds()),
                    ("@e", endedAt.ToUnixTimeMilliseconds()), ("@l", log is null ? DBNull.Value : log), ("@b", Bytes(deviceUserId)),
                    ("@d", Bytes(deviceUserId)));
                foreach (var scan in scans)
                {
                    Insert(connection,
                        "insert into cave_trip_points (uuid, cave_trip_uuid, cave_place_uuid, scanned_at, notes, created_by_user_uuid) "
                        + "values (@u, @t, @p, @s, @n, @b)",
                        ("@u", Bytes(Guid.CreateVersion7())), ("@t", Bytes(tripId)), ("@p", Bytes(scan.PlaceId)),
                        ("@s", scan.At.ToUnixTimeMilliseconds()), ("@n", scan.Notes is null ? DBNull.Value : scan.Notes), ("@b", Bytes(deviceUserId)));
                }
            }

            using var buffer = new MemoryStream();
            using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                Entry(archive, "speleo_loc.sqlite", File.ReadAllBytes(databasePath));
                Entry(archive, "manifest.json", Encoding.UTF8.GetBytes(
                    $$"""{"version":1,"exportedAt":{{endedAt.AddHours(2).ToUnixTimeMilliseconds()}},"isDiff":false}"""));
            }

            return buffer.ToArray();
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // A scratch directory left behind holds an invented archive and nothing else.
            }
        }
    }

    private static void Entry(ZipArchive archive, string name, byte[] content)
    {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(content);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void Insert(SqliteConnection connection, string sql, params (string Name, object Value)[] values)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    private static byte[] Bytes(Guid id)
    {
        var bytes = new byte[16];
        id.TryWriteBytes(bytes, bigEndian: true, out _);
        return bytes;
    }
}
