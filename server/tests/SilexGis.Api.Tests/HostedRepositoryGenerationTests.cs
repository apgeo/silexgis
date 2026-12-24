// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Features.GitAccess;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Messaging;

namespace SilexGis.Api.Tests;

/// <summary>
/// SilexGIS's database and its git server's data restored from different moments, noticed by the
/// number every change of what a hosted repository covers raises on both sides. A database older
/// than the git data holds the repository: the reconciliation only takes access away on it, the full
/// administrators are told once and the administration page marks it, until a full administrator
/// releases it — audited. Git data older than the database is brought up to the database's number
/// and changes nothing else, because the database then knows at least what the repository holds.
/// </summary>
/// <remarks>
/// The restore is made the way an older dump would leave the database: the rows written after the
/// moment of the backup are taken away and the repository's row put back to its number of then, while
/// the stand-in server keeps everything it was told since. Every account, cave and repository is
/// invented.
/// </remarks>
public sealed class HostedRepositoryGenerationTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private HostedWorld world = null!;

    public async ValueTask InitializeAsync() => world = await HostedWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task Every_change_of_what_a_repository_covers_raises_its_number_on_both_sides()
    {
        var caveA = await world.Rights.CreateCaveAsync();
        var caveB = await world.Rights.CreateCaveAsync();
        var caveC = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("numbered");
        var seen = new List<long>();

        var first = await world.HostedLinkAsync(caveA, repository, definition: PipelineSeveralCavesTests.TwoTargets());
        seen.Add(await InLineAsync(repository));

        var second = await world.HostedLinkAsync(caveB, repository, existing: true);
        seen.Add(await InLineAsync(repository));

        var bound = await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{first}/targets/second/cave", new { caveId = caveC });
        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
        seen.Add(await InLineAsync(repository));

        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{second}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        seen.Add(await InLineAsync(repository));

        var removed = await world["admin"].Client.PostAsJsonAsync(
            $"/api/v1/admin/git-server/repositories/{repository}/caves/{caveB}/remove", new { confirm = repository });
        removed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await removed.Content.ReadAsStringAsync());
        seen.Add(await InLineAsync(repository));

        seen.ShouldBe(seen.Order().Distinct().ToList(), "each change raised it: " + string.Join(", ", seen));
        seen[0].ShouldBeGreaterThan(0);

        // A run that changes nothing leaves the number alone.
        await world.SyncAsync();
        (await InLineAsync(repository)).ShouldBe(seen[^1]);
        (await HeldAtAsync(repository)).ShouldBeNull();
    }

    [Fact]
    public async Task A_database_older_than_the_git_data_holds_the_repository_until_a_full_administrator_releases_it()
    {
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Viewer);
        await world.Rights.AddAsync("stranger", GlobalRoles.Viewer);
        var open = await world.Rights.CreateCaveAsync();
        var guarded = await world.Rights.CreateCaveAsync(locationProtected: true);
        await world.Rights.GrantOnCaveAsync(guarded, (reader.Id, "read", "deny"));
        await world.GitAccountAsync("owner");
        await world.GitAccountAsync("reader");
        await world.GitAccountAsync("stranger");
        var repository = world.Unique("restored");
        var first = await world.HostedLinkAsync(open, repository);
        await world.Rights.GrantOnLinkAsync(first, (reader.Id, "read, execute"));
        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.Read, "the fixture: the reader reads the open cave's repository");

        // The moment of the backup.
        var backup = await BackupAsync(repository);

        // After it: a link of the guarded cave joins the repository, its survey would be pushed, and
        // the reader — who may not place the guarded cave — loses the repository.
        var second = await world.HostedLinkAsync(guarded, repository, existing: true);
        await world.Rights.GrantOnLinkAsync(second, (reader.Id, "read, execute"));
        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.None);
        var onServer = world.Server.GenerationOf(repository).ShouldNotBeNull();
        onServer.ShouldBeGreaterThan(backup.Generation);

        // The database is restored from the backup; the git server keeps its newer data. Somebody
        // also gave the stranger access by hand meanwhile.
        await RestoreAsync(repository, backup);
        world.Server.AddCollaborator($"{FakeGitServer.Organization}/{repository}", world.RemoteId("stranger"), GitCollaboration.Read);

        await world.SyncAsync();

        // Held: what the older database would give back is not given, what it takes away is taken.
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.None, "the older database's answer is not given");
        (await world.LevelAsync(repository, "stranger")).ShouldBe(GitCollaboration.None, "removals are still made");
        (await world.LevelAsync(repository, "owner")).ShouldBe(GitCollaboration.Write, "nobody the server had is lowered without cause");
        (await HeldAtAsync(repository)).ShouldNotBeNull();
        world.Server.GenerationOf(repository).ShouldBe(onServer, "the evidence stays on the server");
        (await NoticesAsync()).ShouldBe(1);
        (await AdministrationPageAsync(repository)).GetProperty("heldAt").ValueKind.ShouldBe(JsonValueKind.String);

        // A request that changes what the repository covers meanwhile does not bury the evidence either.
        var third = await world.HostedLinkAsync(await world.Rights.CreateCaveAsync(), repository, existing: true);
        await world.Rights.GrantOnLinkAsync(third, (reader.Id, "read, execute"));
        world.Server.GenerationOf(repository).ShouldBe(onServer);
        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.None);
        (await NoticesAsync()).ShouldBe(1, "told once");

        // Released by a full administrator who has looked: typed, audited, and from then on the
        // database's answer is given again.
        var route = $"/api/v1/admin/git-server/repositories/{repository}/release";
        (await world["owner"].Client.PostAsJsonAsync(route, new { confirm = repository })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await world["admin"].Client.PostAsJsonAsync(route, new { confirm = "another" })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await HeldAtAsync(repository)).ShouldNotBeNull();

        (await world["admin"].Client.PostAsJsonAsync(route, new { confirm = repository })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await HeldAtAsync(repository)).ShouldBeNull();
        var released = await InLineAsync(repository);
        released.ShouldBeGreaterThan(onServer);
        var audited = await world.DbAsync(db => db.AuditEntries.Where(a =>
            a.EntityType == GitServerAdminEndpoints.HostedRepositoryAuditType && a.EntityId == repository && a.UserId == world["admin"].Id)
            .Select(a => a.Changes).ToListAsync());
        // The column is jsonb, which keeps the value and not the spelling, so the row is read as JSON.
        audited.Any(Released).ShouldBeTrue("audited");
        (await PipelineRightsWorld.CodeAsync(await world["admin"].Client.PostAsJsonAsync(route, new { confirm = repository })))
            .ShouldBe(GitAccessCodes.RepositoryNotHeld);

        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.Read, "the database's answer, now that an administrator has looked");
        (await HeldAtAsync(repository)).ShouldBeNull();
    }

    [Fact]
    public async Task Git_data_older_than_the_database_is_given_the_databases_number_and_nothing_is_held()
    {
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Viewer);
        var open = await world.Rights.CreateCaveAsync();
        await world.GitAccountAsync("reader");
        var repository = world.Unique("older-git");
        var link = await world.HostedLinkAsync(open, repository);
        await world.Rights.GrantOnLinkAsync(link, (reader.Id, "read, execute"));
        var number = await InLineAsync(repository);

        // The git volume comes from an earlier moment, or a write of the number failed.
        world.Server.Describe(repository, GitRepositoryGeneration.Describe(number - 1));
        await world.SyncAsync();

        world.Server.GenerationOf(repository).ShouldBe(number);
        (await HeldAtAsync(repository)).ShouldBeNull();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.Read);
        (await NoticesAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_description_that_carries_no_number_is_given_the_rows_number()
    {
        var repository = world.Unique("by-hand");
        await world.HostedLinkAsync(await world.Rights.CreateCaveAsync(), repository);
        var number = await InLineAsync(repository);

        world.Server.Describe(repository, "An invented description somebody wrote by hand");
        await world.SyncAsync();

        world.Server.GenerationOf(repository).ShouldBe(number);
        (await HeldAtAsync(repository)).ShouldBeNull();
    }

    /// <summary>
    /// A repository made before numbers were kept has none on the server and zero on its row. The
    /// first run numbers it from 1, so that a database restored from before the numbers — whose rows
    /// are zero again — is seen to be older; numbered zero on both sides, the two would agree.
    /// </summary>
    [Fact]
    public async Task A_database_from_before_numbers_were_kept_holds_a_repository_numbered_since()
    {
        var repository = world.Unique("unnumbered");
        await world.HostedLinkAsync(await world.Rights.CreateCaveAsync(), repository);
        await SetNumberAsync(repository, 0);
        world.Server.Describe(repository, null);

        await world.SyncAsync();
        (await InLineAsync(repository)).ShouldBe(1);
        (await HeldAtAsync(repository)).ShouldBeNull();

        await SetNumberAsync(repository, 0);
        await world.SyncAsync();
        (await HeldAtAsync(repository)).ShouldNotBeNull();
        world.Server.GenerationOf(repository).ShouldBe(1);
    }

    /// <summary>
    /// While a repository is held, a link's branch changed or the link removed leaves the old
    /// branch's rule where it is: without one, whoever may still write to the repository could push
    /// to it. Not held, the rule goes as before.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_held_repository_keeps_the_rule_of_a_branch_no_link_builds_any_more(bool held)
    {
        var repository = world.Unique("branch-rule");
        var link = await world.HostedLinkAsync(await world.Rights.CreateCaveAsync(), repository);
        if (held)
        {
            var number = await InLineAsync(repository);
            world.Server.Describe(repository, GitRepositoryGeneration.Describe(number + 5));
            await world.SyncAsync();
            (await HeldAtAsync(repository)).ShouldNotBeNull("the fixture");
        }

        var changed = await world["owner"].Client.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{link}", HostedWorld.UpdateBody(repository, branch: "drafts"));
        changed.IsSuccessStatusCode.ShouldBeTrue(await changed.Content.ReadAsStringAsync());
        (await world.Server.BranchRuleAsync(repository, "main", CancellationToken.None) is not null).ShouldBe(held);

        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{link}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await world.Server.BranchRuleAsync(repository, "drafts", CancellationToken.None) is not null).ShouldBe(held);
    }

    [Fact]
    public async Task A_release_of_a_repository_that_is_not_held_is_refused()
    {
        var repository = world.Unique("not-held");
        await world.HostedLinkAsync(await world.Rights.CreateCaveAsync(), repository);
        var response = await world["admin"].Client.PostAsJsonAsync(
            $"/api/v1/admin/git-server/repositories/{repository}/release", new { confirm = repository });
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(response)).ShouldBe(GitAccessCodes.RepositoryNotHeld);
    }

    /// <summary>The repository's number, after asserting the server carries the same one.</summary>
    private async Task<long> InLineAsync(string repository)
    {
        var row = await world.DbAsync(db => db.GitHostedRepositories.Where(r => r.Name == repository).Select(r => r.Generation).SingleAsync());
        world.Server.GenerationOf(repository).ShouldBe(row, "the server carries the row's number");
        return row;
    }

    private Task SetNumberAsync(string repository, long number) => world.DbAsync(db => db.GitHostedRepositories
        .Where(r => r.Name == repository).ExecuteUpdateAsync(s => s.SetProperty(r => r.Generation, number)));

    private static bool Released(string? changes) =>
        changes is not null
        && System.Text.Json.JsonDocument.Parse(changes).RootElement.TryGetProperty("released", out var flag)
        && flag.ValueKind == System.Text.Json.JsonValueKind.True;

    private Task<DateTimeOffset?> HeldAtAsync(string repository) =>
        world.DbAsync(db => db.GitHostedRepositories.Where(r => r.Name == repository).Select(r => r.HeldAt).SingleAsync());

    private Task<int> NoticesAsync() => world.DbAsync(db => db.Notifications
        .CountAsync(n => n.RecipientUserId == world["admin"].Id && n.TemplateKey == MessageTemplateCatalog.NotifyGitServerHeld));

    private async Task<JsonElement> AdministrationPageAsync(string repository)
    {
        var page = await world["admin"].Client.GetFromJsonAsync<JsonElement>("/api/v1/admin/git-server");
        return page.GetProperty("repositories").EnumerateArray().Single(r => r.GetProperty("name").GetString() == repository);
    }

    private sealed record Backup(long Generation, Guid[] Links, Guid[] Caves);

    private async Task<Backup> BackupAsync(string repository) => await world.DbAsync(async db => new Backup(
        await db.GitHostedRepositories.Where(r => r.Name == repository).Select(r => r.Generation).SingleAsync(),
        await db.PipelineProjects.Where(p => p.HostedRepository == repository).Select(p => p.Id).ToArrayAsync(),
        await db.GitHostedRepositoryCaves.Where(c => c.RepositoryName == repository).Select(c => c.CaveFeatureId).ToArrayAsync()));

    /// <summary>The database as the backup holds it, for this repository: what was written later is not there.</summary>
    private Task RestoreAsync(string repository, Backup backup) => world.DbAsync(async db =>
    {
        foreach (var later in await db.PipelineProjects
            .Where(p => p.HostedRepository == repository && !backup.Links.Contains(p.Id)).ToListAsync())
        {
            db.PipelineProjects.Remove(later);
        }

        await db.SaveChangesAsync();
        await db.GitHostedRepositoryCaves
            .Where(c => c.RepositoryName == repository && !backup.Caves.Contains(c.CaveFeatureId))
            .ExecuteDeleteAsync();
        await db.GitHostedRepositories
            .Where(r => r.Name == repository)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Generation, backup.Generation));
    });
}
