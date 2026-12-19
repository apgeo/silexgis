// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;

namespace SilexGis.Api.Tests;

/// <summary>
/// The owner of a linked repository: the account automatic builds run as, which may not be deleted
/// while it owns a link; who may hand a link over and to whom; the watch that pauses rather than
/// builds as an owner who could no longer build; finding and moving an account's links; and the
/// audit trail each of these leaves.
/// </summary>
public sealed class PipelineOwnerTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task An_owner_of_a_link_that_never_built_may_be_deleted_once_it_is_handed_over()
    {
        await world.AddAsync("leaver", GlobalRoles.Viewer);
        await world.AddAsync("heir", GlobalRoles.Editor);
        var (_, linkId) = await LeaversLinkAsync();

        var refused = await world["admin"].Client.DeleteAsync($"/api/v1/users/{world["leaver"].Id}");
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var body = await refused.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("code").GetString().ShouldBe("user.delete_blocked");
        var blocking = body.GetProperty("blocking").EnumerateArray().ShouldHaveSingleItem();
        blocking.GetProperty("kind").GetString().ShouldBe("pipeline_projects");
        blocking.GetProperty("count").GetInt32().ShouldBe(1);

        await HandOverAsync("admin", linkId, "heir", HttpStatusCode.NoContent);
        (await world["admin"].Client.DeleteAsync($"/api/v1/users/{world["leaver"].Id}")).IsSuccessStatusCode.ShouldBeTrue();
    }

    [Fact]
    public async Task An_owner_whose_link_built_automatically_is_still_held_by_its_versions_and_the_next_build_acts_as_the_heir()
    {
        await world.AddAsync("leaver", GlobalRoles.Viewer);
        await world.AddAsync("heir", GlobalRoles.Editor);
        var repository = world.Repository();
        var (_, linkId) = await LeaversLinkAsync(repository, watching: true);

        await world.PollAsync();
        var firstRun = await SingleNewRunAsync(linkId, []);
        (await world.RunBuildAsync(firstRun)).ShouldNotBeNull();

        await HandOverAsync("admin", linkId, "heir", HttpStatusCode.NoContent);

        // The link no longer holds the account; the versions its builds made do, and handing over
        // does not move them.
        var refused = await world["admin"].Client.DeleteAsync($"/api/v1/users/{world["leaver"].Id}");
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var kinds = (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("blocking").EnumerateArray()
            .Select(b => b.GetProperty("kind").GetString()).ToList();
        kinds.ShouldContain("survey_uploads");
        kinds.ShouldContain("upload_batches");
        kinds.ShouldNotContain("pipeline_projects");

        // The heir is told, and the next automatic build acts as the heir.
        (await world.DbAsync(db => db.Notifications.CountAsync(n => n.RecipientUserId == world["heir"].Id
            && n.TemplateKey == MessageTemplateCatalog.NotifyPipelineProjectHandedOver))).ShouldBe(1);
        repository.Commit(("cave.th", PipelineRightsWorld.InventedSurvey + "# moved\n"));
        await world.ForgetLastPollAsync(linkId);
        await world.PollAsync();
        var nextRun = await SingleNewRunAsync(linkId, [firstRun]);
        var upload = (await world.RunBuildAsync(nextRun)).ShouldNotBeNull();
        (await world.DbAsync(db => db.SurveyUploads.AsNoTracking().Where(u => u.Id == upload).Select(u => u.RequestedBy).SingleAsync()))
            .ShouldBe(world["heir"].Id);
    }

    [Fact]
    public async Task A_link_is_handed_only_to_an_account_that_could_build_it()
    {
        await world.AddAsync("reader", GlobalRoles.Viewer);
        await world.AddAsync("locked", GlobalRoles.Editor);
        await world.AddAsync("caveWriter", GlobalRoles.Viewer);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();

        // Sees the cave and the link, may not change the cave.
        var unfit = await HandOverAsync("owner", linkId, "reader", HttpStatusCode.UnprocessableEntity);
        (await PipelineRightsWorld.CodeAsync(unfit)).ShouldBe(PipelineProjectRules.OwnerUnfitCode);

        // An account that may not sign in.
        await world.DbAsync(db => db.Users.Where(u => u.Id == world["locked"].Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, DateTimeOffset.UtcNow.AddDays(1))));
        await HandOverAsync("owner", linkId, "locked", HttpStatusCode.UnprocessableEntity);

        // Holding nothing on the link is no bar: ownership gives Execute. A deny naming them is.
        await world.GrantOnCaveAsync(caveId, (world["caveWriter"].Id, "read, write", "allow"));
        (await world.GrantAsync("owner", "pipelineProject", linkId, (world["caveWriter"].Id, "execute", "deny")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        await HandOverAsync("owner", linkId, "caveWriter", HttpStatusCode.UnprocessableEntity);
        (await world.GrantAsync("owner", "pipelineProject", linkId)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await HandOverAsync("owner", linkId, "caveWriter", HttpStatusCode.NoContent);

        // The token stays with the link, and the address with it.
        var stored = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == linkId));
        stored.OwnerUserId.ShouldBe(world["caveWriter"].Id);
        stored.RepositoryUrl.ShouldBe(repository.Url);
    }

    [Fact]
    public async Task Only_somebody_who_holds_every_owners_right_may_give_a_link()
    {
        await world.AddAsync("manager", GlobalRoles.Editor);
        await world.AddAsync("trustee", GlobalRoles.Editor);
        await world.AddAsync("heir", GlobalRoles.Editor);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url, token: "an-invented-token")).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId,
            (world["manager"].Id, "managePermissions"),
            (world["trustee"].Id, PipelineRightsWorld.AllLinkActions));

        // ManagePermissions alone hands out rules, and makes nobody the owner — itself included.
        var toAnother = await HandOverAsync("manager", linkId, "heir", HttpStatusCode.Forbidden);
        (await PipelineRightsWorld.CodeAsync(toAnother)).ShouldBe("pipeline_project.hand_over_exceeds");
        var toItself = await HandOverAsync("manager", linkId, "manager", HttpStatusCode.Forbidden);
        (await PipelineRightsWorld.CodeAsync(toItself)).ShouldBe("pipeline_project.hand_over_exceeds");

        await HandOverAsync("trustee", linkId, "heir", HttpStatusCode.NoContent);
        await HandOverAsync("heir", linkId, "owner", HttpStatusCode.NoContent);
        await HandOverAsync("admin", linkId, "heir", HttpStatusCode.NoContent);

        var stored = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == linkId));
        stored.ProtectedToken.ShouldNotBeNull();
        stored.RepositoryUrl.ShouldBe(repository.Url);

        // Each hand-over is in the audit trail with the owner before and after.
        var rows = await world.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == nameof(PipelineProject) && a.EntityId == linkId.ToString()
                && a.Action == AuditActions.PermissionChanged)
            .OrderBy(a => a.Id).Select(a => a.Changes).ToListAsync());
        rows.Count.ShouldBe(3);
        var last = JsonDocument.Parse(rows[^1]!).RootElement.GetProperty("ownerUserId");
        last.GetProperty("old").GetString().ShouldBe(world["owner"].Id.ToString());
        last.GetProperty("new").GetString().ShouldBe(world["heir"].Id.ToString());
    }

    [Fact]
    public async Task An_owner_who_may_no_longer_change_the_cave_pauses_the_watch_without_the_repository_being_asked()
    {
        await world.AddAsync("heir", GlobalRoles.Viewer);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        await world.GrantOnCaveAsync(caveId, (world["heir"].Id, "read, write", "allow"));
        var linkId = (await world.LinkAsync(caveId, repository.Url, watching: true)).GetProperty("id").GetGuid();
        await HandOverAsync("owner", linkId, "heir", HttpStatusCode.NoContent);
        await world.PollAsync();
        var firstRun = await SingleNewRunAsync(linkId, []);
        await world.RunBuildAsync(firstRun);

        // The owner loses Write on the cave, and a commit arrives meanwhile. The repository is
        // moved out of reach: had the watch asked it, the link would record that it could not.
        await world.GrantOnCaveAsync(caveId, (world["heir"].Id, "read", "allow"));
        var waiting = repository.Commit(("cave.th", PipelineRightsWorld.InventedSurvey + "# waiting\n"));
        var aside = repository.Path.TrimEnd(Path.DirectorySeparatorChar) + "-aside";
        Directory.Move(repository.Path, aside);
        await world.ForgetLastPollAsync(linkId);
        await world.PollAsync();

        var paused = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == linkId));
        paused.WatchPausedCode.ShouldBe(PipelineProjectRules.OwnerUnfitCode);
        paused.WatchPausedSince.ShouldNotBeNull();
        paused.PollErrorCode.ShouldBeNull();
        (await world.DbAsync(db => db.PipelineRuns.CountAsync(r => r.PipelineProjectId == linkId))).ShouldBe(1);
        var listed = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects");
        listed.EnumerateArray().Single(l => l.GetProperty("id").GetGuid() == linkId)
            .GetProperty("watchPausedCode").GetString().ShouldBe(PipelineProjectRules.OwnerUnfitCode);

        // The right comes back: the commit that waited is built, and both marks are gone.
        Directory.Move(aside, repository.Path);
        await world.GrantOnCaveAsync(caveId, (world["heir"].Id, "read, write", "allow"));
        await world.ForgetLastPollAsync(linkId);
        await world.PollAsync();
        var resumed = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == linkId));
        resumed.WatchPausedCode.ShouldBeNull();
        resumed.WatchPausedSince.ShouldBeNull();
        var next = await SingleNewRunAsync(linkId, [firstRun]);
        await world.RunBuildAsync(next);
        (await world.DbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.Id == next).Select(r => r.CommitSha).SingleAsync()))
            .ShouldBe(waiting);
    }

    [Fact]
    public async Task An_accounts_links_are_listed_and_moved_only_as_far_as_the_caller_may_see_and_give_them()
    {
        await world.AddAsync("leaver", GlobalRoles.Editor);
        await world.AddAsync("heir", GlobalRoles.Editor);
        await world.AddAsync("administrators", GlobalRoles.Viewer);
        await world.JoinAdministratorsAsync("administrators");
        await world.AddAsync("viewer", GlobalRoles.Viewer);
        var repository = world.Repository();

        var openCave = await world.CreateCaveAsync(by: "admin", inClub: false);
        var hiddenCave = await world.CreateCaveAsync(by: "admin", inClub: false, locationProtected: true);
        var heirlessCave = await world.CreateCaveAsync(by: "admin", inClub: false);
        (await world.GrantAsync("admin", "feature", hiddenCave,
            (world["leaver"].Id, "read, viewExactLocation", "allow"),
            (world["administrators"].Id, "viewExactLocation", "deny"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.GrantAsync("admin", "feature", heirlessCave, (world["heir"].Id, "write", "deny")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var open = (await world.LinkAsync(openCave, repository.Url, by: "leaver")).GetProperty("id").GetGuid();
        var hidden = (await world.LinkAsync(hiddenCave, repository.Url, by: "leaver")).GetProperty("id").GetGuid();
        var heirless = (await world.LinkAsync(heirlessCave, repository.Url, by: "leaver")).GetProperty("id").GetGuid();
        var leaver = world["leaver"].Id;

        (await world.Anonymous.GetAsync($"/api/v1/users/{leaver}/pipeline-projects")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await world.Anonymous.PostAsJsonAsync($"/api/v1/users/{leaver}/pipeline-projects/hand-over", new { toUserId = world["heir"].Id }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await world["viewer"].Client.GetAsync($"/api/v1/users/{leaver}/pipeline-projects")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await world["viewer"].Client.PostAsJsonAsync($"/api/v1/users/{leaver}/pipeline-projects/hand-over", new { toUserId = world["heir"].Id }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // The Administrators group may delete accounts: it is told of the links it sees, and only
        // counts the one on a cave it may not place.
        var listed = await world["administrators"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/users/{leaver}/pipeline-projects");
        listed.GetProperty("visible").EnumerateArray().Select(l => l.GetProperty("id").GetGuid())
            .ShouldBe([open, heirless], ignoreOrder: true);
        listed.GetProperty("others").GetInt32().ShouldBe(1);
        listed.GetRawText().ShouldNotContain(hidden.ToString());

        // It holds every action over links but Share, so it may give none of them.
        var byAdministrators = await world["administrators"].Client.PostAsJsonAsync(
            $"/api/v1/users/{leaver}/pipeline-projects/hand-over", new { toUserId = world["heir"].Id });
        byAdministrators.StatusCode.ShouldBe(HttpStatusCode.OK, await byAdministrators.Content.ReadAsStringAsync());
        var outOfReach = await byAdministrators.Content.ReadFromJsonAsync<JsonElement>();
        outOfReach.GetProperty("moved").GetInt32().ShouldBe(0);
        outOfReach.GetProperty("notMovedOutOfReach").GetInt32().ShouldBe(3);

        // A full administrator moves what the heir could build, and says what it could not.
        var byAdmin = await world["admin"].Client.PostAsJsonAsync(
            $"/api/v1/users/{leaver}/pipeline-projects/hand-over", new { toUserId = world["heir"].Id });
        byAdmin.StatusCode.ShouldBe(HttpStatusCode.OK);
        var moved = await byAdmin.Content.ReadFromJsonAsync<JsonElement>();
        moved.GetProperty("notMovedOutOfReach").GetInt32().ShouldBe(0);
        moved.GetProperty("notMovedUnfit").GetInt32().ShouldBe(2);
        moved.GetProperty("moved").GetInt32().ShouldBe(1);
        (await world.DbAsync(db => db.PipelineProjects.AsNoTracking().Where(p => p.Id == open).Select(p => p.OwnerUserId).SingleAsync()))
            .ShouldBe(world["heir"].Id);
        (await world.DbAsync(db => db.AuditEntries.CountAsync(a => a.EntityType == nameof(PipelineProject)
            && a.EntityId == open.ToString() && a.Action == AuditActions.PermissionChanged))).ShouldBe(1);
    }

    [Fact]
    public async Task A_change_of_a_links_audience_or_club_is_in_the_audit_trail()
    {
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();

        var narrowed = await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}",
            PipelineRightsWorld.LinkBody(repository.Url, visibility: "private"));
        narrowed.StatusCode.ShouldBe(HttpStatusCode.OK, await narrowed.Content.ReadAsStringAsync());
        var clubbed = await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}",
            PipelineRightsWorld.LinkBody(repository.Url, visibility: "cavingGroup", cavingGroupId: world.ClubId));
        clubbed.StatusCode.ShouldBe(HttpStatusCode.OK, await clubbed.Content.ReadAsStringAsync());

        var rows = await world.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == nameof(PipelineProject) && a.EntityId == linkId.ToString()
                && a.Action == AuditActions.PermissionChanged)
            .OrderBy(a => a.Id).Select(a => a.Changes).ToListAsync());
        rows.Count.ShouldBe(2);
        var first = JsonDocument.Parse(rows[0]!).RootElement;
        first.GetProperty("visibility").GetProperty("old").GetString().ShouldBe(nameof(Visibility.Authenticated));
        first.GetProperty("visibility").GetProperty("new").GetString().ShouldBe(nameof(Visibility.Private));
    }

    /// <summary>
    /// A cave of the full administrator's, which the leaver may change by a grant, and a link the
    /// leaver makes to it — so that the leaver owns the link and nothing else that would hold it.
    /// </summary>
    private async Task<(Guid CaveId, Guid LinkId)> LeaversLinkAsync(TestGitRepository? repository = null, bool watching = false)
    {
        repository ??= world.Repository();
        var caveId = await world.CreateCaveAsync(by: "admin", inClub: false);
        (await world.GrantAsync("admin", "feature", caveId, (world["leaver"].Id, "read, write", "allow")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var linkId = (await world.LinkAsync(caveId, repository.Url, by: "leaver", watching: watching)).GetProperty("id").GetGuid();
        return (caveId, linkId);
    }

    private async Task<HttpResponseMessage> HandOverAsync(string by, Guid linkId, string to, HttpStatusCode expected)
    {
        var response = await world[by].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/owner", new { userId = world[to].Id });
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
        return response;
    }

    private async Task<Guid> SingleNewRunAsync(Guid linkId, Guid[] known)
    {
        var runs = await world.DbAsync(db => db.PipelineRuns.AsNoTracking()
            .Where(r => r.PipelineProjectId == linkId && !known.Contains(r.Id)).Select(r => r.Id).ToListAsync());
        return runs.ShouldHaveSingleItem();
    }
}
