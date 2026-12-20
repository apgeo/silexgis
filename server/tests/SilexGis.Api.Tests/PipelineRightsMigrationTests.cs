// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Migrations;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The migration that gives linked repositories rights of their own, over a database that already
/// holds links and permission groups: every link comes out with an owner who exists, its cave's
/// audience and club, and its template column; every existing group comes out holding over links
/// what it held over the caves — Read alone for a group with any deny over the caves, whose denies
/// links cannot carry; whoever linked owns the link whatever they hold on the cave; nothing fails on a stored definition that does not validate; and
/// running its statements again, or going down and up again, changes nothing.
/// </summary>
public sealed class PipelineRightsMigrationTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Before = "20261218114556_PipelineSandboxAndStore";

    private const short Allow = (short)AccessEffect.Allow;
    private const short Deny = (short)AccessEffect.Deny;
    private const short All = (short)AccessScopeKind.All;
    private const short Club = (short)AccessScopeKind.CavingGroup;
    private const short Features = (short)AccessDomain.Features;
    private const short Links = (short)AccessDomain.PipelineProjects;
    private const short Templates = (short)AccessDomain.PipelineTemplates;

    private const int Read = (int)AccessAction.Read;
    private const int Work = (int)PipelineProjectRules.StarterActions;

    private readonly string adminConnectionString = postgres.ConnectionString;
    private readonly List<string> databases = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(adminConnectionString);
        await admin.OpenAsync();
        foreach (var name in databases)
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public void The_template_pattern_is_the_pipeline_files_own()
    {
        // The backfill fills the template column only for a reference the file's schema accepts.
        // Written into the statement by hand, so it is held here to the schema's own: the schema
        // anchors its end with a lookahead because .NET's "$" admits a final newline, and the
        // statement with "$", which in PostgreSQL matches only at the end of the text.
        var schemaPattern = JsonDocument.Parse(PipelineSchemas.TherionProjectV1).RootElement
            .GetProperty("properties").GetProperty("extends").GetProperty("pattern").GetString()!;
        var sqlPattern = Regex.Match(PipelineRightsSql.Backfill, @"->> 'extends' ~ '([^']+)'").Groups[1].Value;

        schemaPattern.ShouldEndWith(@"(?![\s\S])");
        sqlPattern.ShouldEndWith("$");
        sqlPattern[..^1].ShouldBe(schemaPattern[..^@"(?![\s\S])".Length]);
    }

    [Fact]
    public void The_listed_rights_are_the_ones_the_seeders_give()
    {
        // The statements carry these as numbers; the seeder for groups made later carries them as
        // flags. A difference would give an installation's existing groups other rights than its
        // new ones.
        PipelineRightsSql.SeedEntries.ShouldContain($"g.id, 0, {Links}, {(int)(PipelineProjectRules.GrantableActions & ~AccessAction.Share)}, 0,");
        PipelineRightsSql.SeedEntries.ShouldContain(
            $"g.id, 0, {Templates}, {(int)(AccessAction.Read | AccessAction.Write | AccessAction.Delete | AccessAction.Create)}, 0,");
        PipelineRightsSql.Backfill.ShouldContain($"'{PipelineProjectRules.OwnerUnconfirmedCode}'");
    }

    [Fact]
    public async Task Existing_links_and_groups_come_through_with_owners_audiences_and_rights()
    {
        var connectionString = await DatabaseAtAsync(Before);
        var f = new Fixture();
        await MigrationFixtureSql.ExecuteAsync(connectionString, f.Sql());

        await using (var db = Context(connectionString))
        {
            await db.GetService<IMigrator>().MigrateAsync();
            (await db.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
        }

        await using (var db = Context(connectionString))
        {
            var links = await db.PipelineProjects.AsNoTracking().IgnoreQueryFilters().ToDictionaryAsync(p => p.Id);
            links.Count.ShouldBe(7);
            var users = await db.Users.Select(u => u.Id).ToListAsync();
            links.Values.ShouldAllBe(p => users.Contains(p.OwnerUserId));

            // The linker exists: the link is theirs, and a public cave gives every signed-in account.
            var kept = links[f.LinkByLinker];
            kept.OwnerUserId.ShouldBe(f.Linker);
            kept.Visibility.ShouldBe(Visibility.Authenticated);
            kept.CavingGroupId.ShouldBeNull();
            kept.Watching.ShouldBeTrue();
            kept.WatchPausedCode.ShouldBeNull();
            kept.WatchPausedSince.ShouldBeNull();
            kept.Template.ShouldBe("silexgis/default@1");

            // The linker is gone: the cave's owner has it, with automatic builds off and the reason.
            var given = links[f.LinkByGone];
            given.OwnerUserId.ShouldBe(f.CaveOwner);
            given.CreatedBy.ShouldBe(f.Gone);
            given.Watching.ShouldBeFalse();
            given.WatchPausedCode.ShouldBe(PipelineProjectRules.OwnerUnconfirmedCode);
            given.WatchPausedSince.ShouldNotBeNull();
            given.Visibility.ShouldBe(Visibility.CavingGroup);
            given.CavingGroupId.ShouldBe(f.ClubOne);
            given.Template.ShouldBeNull("it gives sections of its own");

            // The linker owns the cave too: an ordinary link, not one given away.
            var same = links[f.LinkByCaveOwner];
            same.OwnerUserId.ShouldBe(f.CaveOwner);
            same.Watching.ShouldBeTrue();
            same.WatchPausedCode.ShouldBeNull();
            same.Visibility.ShouldBe(Visibility.Private);
            same.CavingGroupId.ShouldBe(f.ClubTwo);
            same.Template.ShouldBeNull("its reference does not have a reference's shape");

            // A cave in the bin still has its row, so its link is filled like any other.
            var binned = links[f.LinkOnBinnedCave];
            binned.OwnerUserId.ShouldBe(f.Linker);
            binned.Visibility.ShouldBe(Visibility.Authenticated);
            binned.Template.ShouldBeNull("its document is not an object");

            // "Its club" with no club named stays exactly that: visible by audience to nobody.
            var clubless = links[f.LinkOnClublessCave];
            clubless.Visibility.ShouldBe(Visibility.CavingGroup);
            clubless.CavingGroupId.ShouldBeNull();
            clubless.Template.ShouldBeNull("extends is not a text");

            links[f.LinkWithBadReference].Template.ShouldBeNull("the reference has text after it");

            // Whoever linked owns the link whatever they hold on the cave today — here nothing but
            // what its audience gives. Not narrowed, on purpose: they hold every action on it, and
            // changing where it is fetched from still asks the cave's Write on every route, while a
            // build, which writes nothing to the cave, asks nothing of it.
            var demoted = links[f.LinkByDemoted];
            demoted.OwnerUserId.ShouldBe(f.Demoted);
            demoted.Watching.ShouldBeTrue();
            demoted.WatchPausedCode.ShouldBeNull();
            PipelineProjectRules.NeedsCaveWrite(PipelineRight.Build).ShouldBeFalse();
            PipelineProjectRules.NeedsCaveWrite(PipelineRight.EditSource).ShouldBeTrue();
        }

        (await EntriesAsync(connectionString, Links)).ShouldBe(f.ExpectedLinkEntries(), ignoreOrder: true);
        (await EntriesAsync(connectionString, Templates)).ShouldBe(
            [$"{f.Administrators}|{Allow}|{Templates}|71|{All}|"], ignoreOrder: true);
        (await MigrationFixtureSql.CountAsync(connectionString,
            $"select count(*) from access_entries where domain = {Links} and (actions & {(int)(AccessAction.Share | AccessAction.Delete | AccessAction.ManagePermissions)}) <> 0 and permission_group_id <> '{f.Administrators}'"))
            .ShouldBe(0);
        (await MigrationFixtureSql.CountAsync(connectionString,
            $"select count(*) from access_entries where domain = {Links} and granted_by is not null")).ShouldBe(0);

        // Run again, the statements change nothing.
        var links1 = await LinksAsync(connectionString);
        var entries1 = await EntriesAsync(connectionString, null);
        await MigrationFixtureSql.ExecuteAsync(connectionString, PipelineRightsSql.Backfill + PipelineRightsSql.SeedEntries);
        (await LinksAsync(connectionString)).ShouldBe(links1);
        (await EntriesAsync(connectionString, null)).ShouldBe(entries1, ignoreOrder: true);

        // Down and up again leaves the same rows, but for when the pause began.
        await using (var db = Context(connectionString))
        {
            await db.GetService<IMigrator>().MigrateAsync(Before);
        }

        (await MigrationFixtureSql.CountAsync(connectionString, $"select count(*) from access_entries where domain in ({Links}, {Templates})")).ShouldBe(0);
        (await MigrationFixtureSql.CountAsync(connectionString, "select count(*) from information_schema.tables where table_name = 'pipeline_templates'")).ShouldBe(0);
        (await MigrationFixtureSql.CountAsync(connectionString, "select count(*) from pipeline_projects")).ShouldBe(7);

        await using (var db = Context(connectionString))
        {
            await db.GetService<IMigrator>().MigrateAsync();
        }

        (await LinksAsync(connectionString)).ShouldBe(links1);
        (await EntriesAsync(connectionString, null)).ShouldBe(entries1, ignoreOrder: true);
    }

    /// <summary>A link's columns this migration writes, one line per link, without when a pause began.</summary>
    private static async Task<List<string>> LinksAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            select concat_ws('|', id, owner_user_id, visibility, coalesce(caving_group_id::text, '-'), coalesce(template, '-'),
                   watching, coalesce(watch_paused_code, '-'), watch_paused_since is not null)
            from pipeline_projects order by id
            """, connection);
        var lines = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        return lines;
    }

    /// <summary>Entries as group|effect|domain|actions|scope|scope id, of one domain or of all.</summary>
    private static async Task<List<string>> EntriesAsync(string connectionString, short? domain)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"""
            select concat_ws('|', coalesce(permission_group_id::text, subject_id::text), effect, domain, actions, scope_kind, coalesce(scope_id::text, ''))
            from access_entries {(domain is null ? "" : $"where domain = {domain}")}
            """, connection);
        var lines = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        return lines;
    }

    private async Task<string> DatabaseAtAsync(string target)
    {
        var name = $"silexgis_piperights_{Guid.NewGuid():N}";
        databases.Add(name);
        await using (var admin = new NpgsqlConnection(adminConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = name }.ConnectionString;
        await using var db = Context(connectionString);
        await db.GetService<IMigrator>().MigrateAsync(target);
        return connectionString;
    }

    private static SilexGisDbContext Context(string connectionString) =>
        new(new DbContextOptionsBuilder<SilexGisDbContext>()
            .UseNpgsql(connectionString, o => o.UseNetTopologySuite())
            .UseSnakeCaseNamingConvention()
            .UseOpenIddict()
            .Options);

    /// <summary>Invented accounts, clubs, caves, links and permission groups, as an installation could hold them.</summary>
    private sealed class Fixture
    {
        public Guid Linker { get; } = Guid.CreateVersion7();
        public Guid CaveOwner { get; } = Guid.CreateVersion7();
        public Guid Gone { get; } = Guid.CreateVersion7();
        public Guid ClubOne { get; } = Guid.CreateVersion7();
        public Guid ClubTwo { get; } = Guid.CreateVersion7();

        public Guid PublicCave { get; } = Guid.CreateVersion7();
        public Guid ClubCave { get; } = Guid.CreateVersion7();
        public Guid PrivateCave { get; } = Guid.CreateVersion7();
        public Guid BinnedCave { get; } = Guid.CreateVersion7();
        public Guid ClublessCave { get; } = Guid.CreateVersion7();

        public Guid LinkByLinker { get; } = Guid.CreateVersion7();
        public Guid LinkByGone { get; } = Guid.CreateVersion7();
        public Guid LinkByCaveOwner { get; } = Guid.CreateVersion7();
        public Guid LinkOnBinnedCave { get; } = Guid.CreateVersion7();
        public Guid LinkOnClublessCave { get; } = Guid.CreateVersion7();
        public Guid LinkWithBadReference { get; } = Guid.CreateVersion7();
        public Guid Demoted { get; } = Guid.CreateVersion7();
        public Guid LinkByDemoted { get; } = Guid.CreateVersion7();

        public Guid Administrators { get; } = Guid.CreateVersion7();
        public Guid FullAdministrators { get; } = Guid.CreateVersion7();
        public Guid AllUsers { get; } = Guid.CreateVersion7();
        public Guid Editors { get; } = Guid.CreateVersion7();
        public Guid NarrowedEditors { get; } = Guid.CreateVersion7();
        public Guid Reviewers { get; } = Guid.CreateVersion7();
        public Guid ClubOneMembers { get; } = Guid.CreateVersion7();
        public Guid ClubTwoReaders { get; } = Guid.CreateVersion7();
        public Guid TwoClubs { get; } = Guid.CreateVersion7();
        public Guid OnlyDeny { get; } = Guid.CreateVersion7();
        public Guid OnlyNarrowed { get; } = Guid.CreateVersion7();
        public Guid DeniedOnOneCave { get; } = Guid.CreateVersion7();
        public Guid DeniedWriters { get; } = Guid.CreateVersion7();

        /// <summary>What statement C and the administrators' lists leave over links, and nothing else.</summary>
        public IEnumerable<string> ExpectedLinkEntries() =>
        [
            $"{Administrators}|{Allow}|{Links}|151|{All}|",
            $"{Editors}|{Allow}|{Links}|{Work}|{All}|",
            $"{NarrowedEditors}|{Allow}|{Links}|{Read}|{All}|",
            $"{Reviewers}|{Allow}|{Links}|{Read}|{All}|",
            $"{ClubOneMembers}|{Allow}|{Links}|{Work}|{Club}|{ClubOne}",
            $"{ClubTwoReaders}|{Allow}|{Links}|{Read}|{Club}|{ClubTwo}",
            // Two entries at the first club's scope fold into one; the second club's is its own.
            $"{TwoClubs}|{Allow}|{Links}|{Work}|{Club}|{ClubOne}",
            $"{TwoClubs}|{Allow}|{Links}|{Read}|{Club}|{ClubTwo}",
            // Write over every cave but one: Read alone over links, since no link entry can
            // refuse that one cave's link, and its members never worked that link before.
            $"{DeniedOnOneCave}|{Allow}|{Links}|{Read}|{All}|",
            // Write alone, and a deny at a club's scope: Read alone is nothing, so no entry.
        ];

        public string Sql()
        {
            const string definitionAlone = """{"version": 1, "kind": "therion-project", "extends": "silexgis/default@1", "inputs": {"thconfig": "thconfig"}}""";
            const string definitionWithTargets = """{"version": 1, "kind": "therion-project", "extends": "silexgis/default@1", "targets": []}""";
            const string definitionBadShape = """{"version": 1, "extends": "Not/A-Reference"}""";
            const string definitionNotObject = """["extends", "silexgis/default@1"]""";
            const string definitionNotText = """{"extends": 42}""";
            var definitionTrailing = "{\"extends\": \"silexgis/default@1\\n\"}";

            static string Cave(Guid id, string name, Guid owner, Visibility visibility, Guid? club, bool binned) => $"""
                INSERT INTO features (id, kind, category, name, owner_user_id, caving_group_id, visibility, location_protected,
                    is_protected_effective, ancestor_ids, deleted_at, created_at, updated_at)
                VALUES ('{id}', {(short)FeatureKind.Cave}, 0, '{name}', '{owner}', {(club is { } c ? $"'{c}'" : "NULL")},
                    {(short)visibility}, false, false, '{"{}"}', {(binned ? "now()" : "NULL")}, now(), now());
                INSERT INTO caves (id, cave_type_id, exploration_status, is_show_cave, entrance_count)
                SELECT '{id}', t.id, 0, false, 0 FROM cave_types t WHERE t.code = 'invented_rights_class';
                """;

            static string Link(Guid id, Guid cave, Guid linker, string definition) => $"""
                INSERT INTO pipeline_projects (id, kind, cave_feature_id, name, repository_url, branch, definition, watching,
                    created_by, created_at, updated_at)
                VALUES ('{id}', 0, '{cave}', 'invented', 'https://git.invalid/{id:N}.git', 'main', '{definition}', true,
                    '{linker}', now(), now());
                """;

            static string Group(Guid id, string slug) => $"""
                INSERT INTO permission_groups (id, name, slug, is_protected, is_seeded, created_at, updated_at)
                VALUES ('{id}', 'Invented {slug}', '{slug}', false, true, now(), now());
                """;

            static string Entry(Guid group, short effect, short domain, int actions, short scope, Guid? scopeId = null, string extra = "", string extraValue = "") => $"""
                INSERT INTO access_entries (permission_group_id, effect, domain, actions, scope_kind, scope_id{extra}, created_at, updated_at)
                VALUES ('{group}', {effect}, {domain}, {actions}, {scope}, {(scopeId is { } s ? $"'{s}'" : "NULL")}{extraValue}, now(), now());
                """;

            const int everything = (int)AccessActions.Everything;
            var seededEditors = (int)(AccessAction.Read | AccessAction.Create | AccessAction.Write | AccessAction.Share | AccessAction.Execute);
            var seededMembers = (int)(AccessAction.Read | AccessAction.Write | AccessAction.Create | AccessAction.ViewExactLocation);
            const int readWrite = (int)(AccessAction.Read | AccessAction.Write);

            return $"""
                {MigrationFixtureSql.User(Linker, "rights-linker")}
                {MigrationFixtureSql.User(CaveOwner, "rights-cave-owner")}
                {MigrationFixtureSql.User(Demoted, "rights-demoted")}
                INSERT INTO caving_groups (id, name, slug, type, created_at, updated_at)
                VALUES ('{ClubOne}', 'Club 1', 'club-1-{ClubOne:N}', 0, now(), now()),
                       ('{ClubTwo}', 'Club 2', 'club-2-{ClubTwo:N}', 0, now(), now());
                INSERT INTO cave_types (code, name, sort_order, created_at, updated_at)
                VALUES ('invented_rights_class', 'Invented class', 992, now(), now());
                {Cave(PublicCave, "pestera 1", CaveOwner, Visibility.Public, null, binned: false)}
                {Cave(ClubCave, "pestera 2", CaveOwner, Visibility.CavingGroup, ClubOne, binned: false)}
                {Cave(PrivateCave, "pestera 3", CaveOwner, Visibility.Private, ClubTwo, binned: false)}
                {Cave(BinnedCave, "pestera 4", CaveOwner, Visibility.Authenticated, null, binned: true)}
                {Cave(ClublessCave, "pestera 5", CaveOwner, Visibility.CavingGroup, null, binned: false)}
                {Link(LinkByLinker, PublicCave, Linker, definitionAlone)}
                {Link(LinkByGone, ClubCave, Gone, definitionWithTargets)}
                {Link(LinkByCaveOwner, PrivateCave, CaveOwner, definitionBadShape)}
                {Link(LinkOnBinnedCave, BinnedCave, Linker, definitionNotObject)}
                {Link(LinkOnClublessCave, ClublessCave, Linker, definitionNotText)}
                {Link(LinkWithBadReference, PublicCave, Linker, definitionTrailing)}
                {Link(LinkByDemoted, PublicCave, Demoted, definitionAlone)}
                {Group(Administrators, SeededPermissionGroups.AdministratorsSlug)}
                {Group(FullAdministrators, SeededPermissionGroups.FullAdministratorsSlug)}
                {Group(AllUsers, SeededPermissionGroups.AllUsersSlug)}
                {Group(Editors, SeededPermissionGroups.EditorsSlug)}
                {Group(NarrowedEditors, "editors-narrowed")}
                {Group(Reviewers, SeededPermissionGroups.ReviewersSlug)}
                {Group(ClubOneMembers, "club-1-members")}
                {Group(ClubTwoReaders, "club-2-members")}
                {Group(TwoClubs, "two-clubs")}
                {Group(OnlyDeny, "only-deny")}
                {Group(OnlyNarrowed, "only-narrowed")}
                {Group(DeniedOnOneCave, "denied-on-one-cave")}
                {Group(DeniedWriters, "denied-writers")}
                {Entry(Administrators, Allow, Features, everything, All)}
                {Entry(FullAdministrators, Allow, Features, Read, All)}
                {Entry(AllUsers, Allow, (short)AccessDomain.Tags, Read, All)}
                {Entry(Editors, Allow, Features, seededEditors, All)}
                {Entry(Editors, Allow, (short)AccessDomain.TripLogs, seededEditors, All)}
                {Entry(NarrowedEditors, Allow, Features, Read, All)}
                {Entry(Reviewers, Allow, Features, Read, All)}
                {Entry(ClubOneMembers, Allow, Features, seededMembers, Club, ClubOne)}
                {Entry(ClubTwoReaders, Allow, Features, Read, Club, ClubTwo)}
                {Entry(TwoClubs, Allow, Features, Read, Club, ClubOne)}
                {Entry(TwoClubs, Allow, Features, (int)AccessAction.Write, Club, ClubOne)}
                {Entry(TwoClubs, Allow, Features, Read, Club, ClubTwo)}
                {Entry(OnlyDeny, Deny, Features, Read | (int)AccessAction.Write, All)}
                {Entry(OnlyNarrowed, Allow, Features, Read | (int)AccessAction.Write, All, null, ", feature_kind", $", {(short)FeatureKind.Cave}")}
                {Entry(OnlyNarrowed, Allow, Features, everything, (short)AccessScopeKind.Object, null, ", scope_feature_id", $", '{PublicCave}'")}
                {Entry(OnlyNarrowed, Allow, Features, (int)AccessAction.Create, Club, ClubTwo)}
                {Entry(DeniedOnOneCave, Allow, Features, readWrite, All)}
                {Entry(DeniedOnOneCave, Deny, Features, (int)AccessAction.Write, (short)AccessScopeKind.Object, null, ", scope_feature_id", $", '{PublicCave}'")}
                {Entry(DeniedWriters, Allow, Features, (int)AccessAction.Write, Club, ClubOne)}
                {Entry(DeniedWriters, Deny, Features, (int)AccessAction.Execute, Club, ClubTwo)}
                INSERT INTO access_entries (subject_kind, subject_id, effect, domain, actions, scope_kind, created_at, updated_at)
                VALUES ({(short)AccessSubjectKind.User}, '{Linker}', {Allow}, {Features}, {everything}, {All}, now(), now());
                """;
        }
    }
}
