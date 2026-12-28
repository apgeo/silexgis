// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Features.Permissions;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// Which permission groups a new account joins, saved on the settings page. The saved list wins
/// over the deployment's own, an empty one included; a name of no group is refused; and because a
/// group on the list is handed to everybody who gets an account from then on, a name can be put on
/// it or taken off it only by somebody who could have added or removed one trustee of that group.
/// </summary>
/// <remarks>
/// The callers the bound is about are not full administrators: a "keeper" who may change the
/// settings and nothing of the permission model, and an "author" who may write the permission model
/// as well but holds only some of the rules the groups carry.
/// </remarks>
public sealed class NewAccountSettingsTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Route = "/api/v1/admin/settings/new-accounts";

    private readonly SilexGisApiFactory factory;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private HttpClient admin = null!;
    private HttpClient keeper = null!;
    private HttpClient author = null!;

    public NewAccountSettingsTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?> { ["Auth:DefaultPermissionGroups"] = $"configured-{suffix}" });

    private string Configured => $"configured-{suffix}";

    private string Readers => $"readers-{suffix}";

    private string Shapers => $"shapers-{suffix}";

    private string Refusers => $"refusers-{suffix}";

    public async ValueTask InitializeAsync()
    {
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"nas-adm-{suffix}@t.local");
        var keeperId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"nas-keep-{suffix}@t.local");
        var authorId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"nas-auth-{suffix}@t.local");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            // Another test of this class may have left the section saved in the shared database.
            await db.AppSettings.Where(s => s.Key == "newAccounts").ExecuteDeleteAsync();

            Group(db, Configured, (AccessEffect.Allow, AccessDomain.Tags, AccessAction.Read));
            // What the author holds, and what they do not.
            Group(db, Readers, (AccessEffect.Allow, AccessDomain.Settings, AccessAction.Read));
            Group(db, Shapers, (AccessEffect.Allow, AccessDomain.Users, AccessAction.Write));
            Group(db, Refusers, (AccessEffect.Deny, AccessDomain.Users, AccessAction.Read));

            const AccessAction change = AccessAction.Read | AccessAction.Write;
            var keepers = Group(db, $"keepers-{suffix}", (AccessEffect.Allow, AccessDomain.Settings, change));
            var authors = Group(db, $"authors-{suffix}",
                (AccessEffect.Allow, AccessDomain.Settings, change),
                (AccessEffect.Allow, AccessDomain.PermissionGroups, change));
            Join(db, keepers, keeperId);
            Join(db, authors, authorId);
            await db.SaveChangesAsync();
        }

        admin = await AuthHelper.BearerClientAsync(factory, $"nas-adm-{suffix}@t.local");
        keeper = await AuthHelper.BearerClientAsync(factory, $"nas-keep-{suffix}@t.local");
        author = await AuthHelper.BearerClientAsync(factory, $"nas-auth-{suffix}@t.local");
        Forget();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        admin.Dispose();
        keeper.Dispose();
        author.Dispose();
        factory.Dispose();
    }

    [Fact]
    public async Task The_saved_list_replaces_the_deployments_own_for_every_account_made_from_then_on()
    {
        (await ShownAsync(admin)).ShouldBe([Configured], "never saved, the page shows what the deployment set");
        (await GroupsOfANewAccountAsync("before")).ShouldBe([Configured]);

        await SavedAsync(admin, $" {Readers.ToUpperInvariant()} ", Shapers, Readers);
        (await ShownAsync(keeper)).ShouldBe([Readers, Shapers], "read back by somebody else, trimmed and each once");
        (await GroupsOfANewAccountAsync("after")).ShouldBe([Readers, Shapers], ignoreOrder: true);

        // An empty list is an answer, not an absence: the deployment's own does not come back.
        await SavedAsync(admin);
        (await ShownAsync(keeper)).ShouldBeEmpty();
        (await GroupsOfANewAccountAsync("none")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_name_of_no_group_and_the_two_protected_groups_are_refused_to_everybody()
    {
        await RefusedAsync(admin, HttpStatusCode.BadRequest, DefaultMembershipBound.UnknownCode, Readers, $"nobody-{suffix}");
        await RefusedAsync(admin, HttpStatusCode.BadRequest, DefaultMembershipBound.ImplicitCode, SeededPermissionGroups.AllUsersSlug);
        await RefusedAsync(admin, HttpStatusCode.Conflict, DefaultMembershipBound.FullAdministratorsCode,
            SeededPermissionGroups.FullAdministratorsSlug);
        await RefusedAsync(admin, HttpStatusCode.Conflict, DefaultMembershipBound.FullAdministratorsCode,
            $" {SeededPermissionGroups.FullAdministratorsSlug.ToUpperInvariant()}", Readers);
        (await admin.PutAsJsonAsync(Route, new { defaultPermissionGroups = new[] { "a,full-administrators" } }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PutAsJsonAsync(Route, new { })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await ShownAsync(admin)).ShouldBe([Configured], "a refused save stores nothing");
    }

    [Fact]
    public async Task Changing_the_settings_alone_is_not_enough_to_hand_out_a_group_or_to_take_one_back()
    {
        await RefusedAsync(keeper, HttpStatusCode.Forbidden, DefaultMembershipBound.NotYoursCode, Configured, Readers);
        await RefusedAsync(keeper, HttpStatusCode.Forbidden, DefaultMembershipBound.NotYoursCode);
        // What stands already is not judged again: the section can still be saved as it is.
        await SavedAsync(keeper, Configured);
        (await GroupsOfANewAccountAsync("kept")).ShouldBe([Configured]);
    }

    [Fact]
    public async Task A_group_goes_on_the_list_only_by_somebody_who_holds_everything_it_grants()
    {
        await RefusedAsync(author, HttpStatusCode.Forbidden, AccessEntryRules.ExceedsOwnRightsCode, Configured, Shapers);
        (await GroupsOfANewAccountAsync("refused")).ShouldBe([Configured]);

        await SavedAsync(author, Configured, Readers);
        (await GroupsOfANewAccountAsync("allowed")).ShouldBe([Configured, Readers], ignoreOrder: true);

        // Put there by somebody who could, a group the author does not hold stays put through a
        // save of theirs, and they may add beside it what they do hold.
        await SavedAsync(admin, Shapers);
        await SavedAsync(author, Shapers, Readers);
        (await ShownAsync(admin)).ShouldBe([Shapers, Readers]);
    }

    [Fact]
    public async Task A_group_that_refuses_things_comes_off_the_list_only_by_somebody_who_holds_them()
    {
        await SavedAsync(admin, Refusers, Readers);

        await RefusedAsync(author, HttpStatusCode.Forbidden, AccessEntryRules.RemovalExceedsOwnRightsCode, Readers);
        (await ShownAsync(admin)).ShouldBe([Refusers, Readers]);

        await SavedAsync(author, Refusers);
        await SavedAsync(admin, Readers);
        (await ShownAsync(author)).ShouldBe([Readers]);
    }

    [Fact]
    public async Task A_group_on_the_saved_list_is_not_deleted_and_one_taken_off_it_is()
    {
        await SavedAsync(admin, Readers);
        var id = await GroupIdAsync(Readers);

        var held = await admin.DeleteAsync($"/api/v1/permission-groups/{id}");
        held.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await held.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()
            .ShouldBe(PermissionGroupEndpoints.DefaultMembershipCode);

        // The deployment still names this one; the saved list no longer does, and it is the one that counts.
        (await admin.DeleteAsync($"/api/v1/permission-groups/{await GroupIdAsync(Configured)}"))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await SavedAsync(admin);
        (await admin.DeleteAsync($"/api/v1/permission-groups/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Somebody_outside_the_settings_neither_reads_nor_saves_the_list()
    {
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"nas-vie-{suffix}@t.local");
        using var viewer = await AuthHelper.BearerClientAsync(factory, $"nas-vie-{suffix}@t.local");
        using var visitor = factory.CreateClient();

        (await viewer.GetAsync("/api/v1/admin/settings")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await RefusedAsync(viewer, HttpStatusCode.Forbidden, "access.forbidden", Configured);
        (await visitor.PutAsJsonAsync(Route, new { defaultPermissionGroups = new[] { Configured } }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static PermissionGroup Group(
        SilexGisDbContext db, string slug, params (AccessEffect Effect, AccessDomain Domain, AccessAction Actions)[] rules)
    {
        var group = new PermissionGroup { Name = slug, Slug = slug };
        db.PermissionGroups.Add(group);
        foreach (var (effect, domain, actions) in rules)
        {
            db.AccessEntries.Add(new AccessEntry
            {
                PermissionGroupId = group.Id,
                Effect = effect,
                Domain = domain,
                Actions = actions,
                ScopeKind = AccessScopeKind.All,
            });
        }

        return group;
    }

    private static void Join(SilexGisDbContext db, PermissionGroup group, Guid userId) =>
        db.PermissionGroupMembers.Add(new PermissionGroupMember
        {
            PermissionGroupId = group.Id,
            MemberKind = AccessSubjectKind.User,
            MemberId = userId,
        });

    private void Forget() =>
        factory.Services.GetRequiredService<IServiceScopeFactory>().CreateScope().ServiceProvider
            .GetRequiredService<SilexGis.Domain.Settings.IAppSettingsService>().Forget("newAccounts");

    private static async Task<string[]> ShownAsync(HttpClient client)
    {
        var page = await client.GetFromJsonAsync<JsonElement>("/api/v1/admin/settings");
        return [.. page.GetProperty("newAccounts").GetProperty("defaultPermissionGroups")
            .EnumerateArray().Select(s => s.GetString()!)];
    }

    private static async Task SavedAsync(HttpClient client, params string[] slugs)
    {
        var saved = await client.PutAsJsonAsync(Route, new { defaultPermissionGroups = slugs });
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
    }

    private static async Task RefusedAsync(HttpClient client, HttpStatusCode status, string code, params string[] slugs)
    {
        var refused = await client.PutAsJsonAsync(Route, new { defaultPermissionGroups = slugs });
        refused.StatusCode.ShouldBe(status, await refused.Content.ReadAsStringAsync());
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe(code);
    }

    private async Task<Guid> GroupIdAsync(string slug)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.PermissionGroups.Where(g => g.Slug == slug).Select(g => g.Id).SingleAsync();
    }

    private async Task<string[]> GroupsOfANewAccountAsync(string name)
    {
        var email = $"nas-{name}-{suffix}@t.local";
        var created = await admin.PostAsJsonAsync("/api/v1/users", new { email, displayName = name });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        return await db.PermissionGroupMembers
            .Where(m => m.MemberKind == AccessSubjectKind.User && m.MemberId == id)
            .Join(db.PermissionGroups, m => m.PermissionGroupId, g => g.Id, (_, g) => g.Slug)
            .OrderBy(s => s)
            .ToArrayAsync();
    }
}
