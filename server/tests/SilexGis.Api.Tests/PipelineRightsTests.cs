// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Storage;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// Who may do what with a linked repository: every route asked of every kind of account, the
/// floor that comes before every right (a link is reached only by somebody who may place its cave
/// exactly), the split of a link's settings into those that decide what is built and those that do
/// not, linking by the cave's Write, the audience a link takes and who sees it in a list, grants on
/// a link and the notices they send, a build's files and keeping one, who is told of a failed
/// build and of a repository filling its space, and the whole feature switched off.
/// </summary>
/// <remarks>
/// A negative case proves its fixture: the same call is seen to succeed for an account that holds
/// the right, or for the same account once the missing piece is given.
/// </remarks>
public sealed class PipelineRightsTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    // The routes of the matrix, in the order they are asked.
    private static readonly string[] Routes =
    [
        "list", "options", "link", "runs", "run", "name", "source", "build", "cancel", "retry", "log",
        "access", "effective", "owner", "unlink",
    ];

    // What each account is answered, route by route, in the order of Routes.
    private static readonly Dictionary<string, string[]> Expected = new()
    {
        ["owner"] = ["ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok"],
        // The club's starter entry over its links: work with them, never unlink, grant or give.
        ["member"] = ["ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "403", "ok", "403", "403"],
        // Editors hold the same over every link, and Write over every cave.
        ["editor"] = ["ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "403", "ok", "403", "403"],
        // Write on the cave links a repository of one's own and does not work anybody else's.
        ["caveWriter"] = ["ok", "ok", "ok", "ok", "ok", "403", "403", "403", "403", "403", "403", "403", "ok", "403", "403"],
        // Write and Execute on the link alone: everything but changing the source, which the cave's
        // Write vouches for. Building writes nothing to the cave and asks nothing of it.
        ["linkOnly"] = ["ok", "ok", "cave", "ok", "ok", "ok", "cave", "ok", "ok", "ok", "ok", "403", "ok", "403", "403"],
        // ManagePermissions alone: the rules, and not the ownership.
        ["manager"] = ["ok", "ok", "cave", "ok", "ok", "403", "403", "403", "403", "403", "403", "ok", "ok", "exceeds", "403"],
        // The Administrators group holds every action over links but Share, so it may not give one.
        ["administrators"] = ["ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "exceeds", "ok"],
        ["admin"] = ["ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok", "ok"],
        // A signed-in account the link's audience admits, holding nothing else.
        ["nobody"] = ["ok", "ok", "cave", "ok", "ok", "403", "403", "403", "403", "403", "403", "403", "ok", "403", "403"],
    };

    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task Every_route_answers_every_account_as_its_rights_on_the_link_and_the_cave_say()
    {
        await AddMatrixAccountsAsync();
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        await world.GrantOnCaveAsync(caveId, (world["caveWriter"].Id, "read, write", "allow"));
        await world.GrantOnLinkAsync(linkId,
            (world["linkOnly"].Id, "read, write, execute"),
            (world["manager"].Id, "managePermissions"));
        var runId = await world.BuildAsync(linkId);

        var mismatches = new List<string>();
        var username = (string?)null;
        foreach (var (name, expected) in Expected)
        {
            var account = world[name];
            var answers = await AskEveryRouteAsync(account.Client, caveId, linkId, runId, repository.Url,
                username: () => username, sourceChanged: value => username = value, unlinkable: expected[^1] == "ok");
            for (var i = 0; i < Routes.Length; i++)
            {
                if (answers[i] != expected[i])
                {
                    mismatches.Add($"{name} {Routes[i]}: expected {expected[i]}, answered {answers[i]}");
                }
            }
        }

        // Without a session every route is closed before anything is looked up.
        var anonymous = await AskEveryRouteAsync(world.Anonymous, caveId, linkId, runId, repository.Url,
            username: () => username, sourceChanged: _ => { }, unlinkable: false);
        mismatches.AddRange(anonymous.Select((answer, i) => (answer, i))
            .Where(x => x.answer != "401").Select(x => $"anonymous {Routes[x.i]}: answered {x.answer}"));

        mismatches.ShouldBeEmpty(string.Join("\n", mismatches));
    }

    [Fact]
    public async Task What_the_list_says_each_account_may_do_is_what_the_routes_then_let_it_do()
    {
        await AddMatrixAccountsAsync();
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        await world.GrantOnCaveAsync(caveId, (world["caveWriter"].Id, "read, write", "allow"));
        await world.GrantOnLinkAsync(linkId,
            (world["linkOnly"].Id, "read, write, execute"),
            (world["manager"].Id, "managePermissions"));

        var mismatches = new List<string>();
        foreach (var (name, expected) in Expected)
        {
            var listed = await world[name].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects");
            var can = listed.EnumerateArray().Single(l => l.GetProperty("id").GetGuid() == linkId).GetProperty("can");
            var options = await world[name].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects/link-options");
            var said = new Dictionary<string, bool>
            {
                ["link"] = options.GetProperty("canLink").GetBoolean(),
                ["name"] = can.GetProperty("edit").GetBoolean(),
                ["source"] = can.GetProperty("editSource").GetBoolean(),
                ["cancel"] = can.GetProperty("operate").GetBoolean(),
                ["build"] = can.GetProperty("build").GetBoolean(),
                ["log"] = can.GetProperty("logs").GetBoolean(),
                ["access"] = can.GetProperty("manage").GetBoolean(),
                ["owner"] = can.GetProperty("handOver").GetBoolean(),
                ["unlink"] = can.GetProperty("unlink").GetBoolean(),
            };
            foreach (var (route, says) in said)
            {
                var allowed = expected[Array.IndexOf(Routes, route)] == "ok";
                if (says != allowed)
                {
                    mismatches.Add($"{name} {route}: the list says {says}, the route answers {(allowed ? "ok" : "no")}");
                }
            }
        }

        mismatches.ShouldBeEmpty(string.Join("\n", mismatches));
    }

    [Fact]
    public async Task An_account_that_cannot_place_the_cave_is_told_there_is_nothing_there_whatever_it_holds_on_the_link()
    {
        await world.AddAsync("hidden", GlobalRoles.Viewer);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync(locationProtected: true);
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (world["hidden"].Id, PipelineRightsWorld.AllLinkActions));
        var runId = await world.BuildAsync(linkId);

        // The account reads the cave itself; only where it is stays closed to it.
        (await world["hidden"].Client.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var answers = await AskEveryRouteAsync(world["hidden"].Client, caveId, linkId, runId,
            repository.Url, username: () => null, sourceChanged: _ => { }, unlinkable: false);
        answers.Select((answer, i) => $"{Routes[i]}={answer}").Where(x => !x.EndsWith("=404", StringComparison.Ordinal))
            .ToList().ShouldBeEmpty();

        // The fixture: with the position open the same account holds every right it was given.
        await world.DbAsync(db => db.Features.Where(f => f.Id == caveId)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, false).SetProperty(f => f.IsProtectedEffective, false)));
        var opened = await AskEveryRouteAsync(world["hidden"].Client, caveId, linkId, runId,
            repository.Url, username: () => null, sourceChanged: _ => { }, unlinkable: false);
        opened[Array.IndexOf(Routes, "runs")].ShouldBe("ok");
        opened[Array.IndexOf(Routes, "cancel")].ShouldBe("ok");
        opened[Array.IndexOf(Routes, "access")].ShouldBe("ok");
    }

    [Fact]
    public async Task Write_and_execute_on_the_link_alone_build_stop_and_change_the_settings_but_not_the_source()
    {
        await world.AddAsync("linkOnly", GlobalRoles.Viewer);
        await world.AddAsync("member", GlobalRoles.Viewer);
        await world.EnrolAsync("member");
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url, token: "an-invented-token")).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (world["linkOnly"].Id, "read, write, execute"));
        var linkOnly = world["linkOnly"].Client;
        var runId = await world.BuildAsync(linkId);

        // The build is offered to be stopped, and a build writes nothing to the cave, so it is
        // built and run again without the cave's Write.
        var run = await linkOnly.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}");
        run.GetProperty("canCancel").GetBoolean().ShouldBeTrue();
        await world.RunBuildAsync(runId);
        (await linkOnly.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}")).GetProperty("canRetry").GetBoolean().ShouldBeTrue();
        var retry = await linkOnly.PostAsJsonAsync($"/api/v1/pipeline-runs/{runId}/retry", new { fromStep = PipelinePlanner.FetchStepId });
        retry.StatusCode.ShouldBe(HttpStatusCode.Accepted, await retry.Content.ReadAsStringAsync());
        var retryId = (await retry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await linkOnly.PostAsync($"/api/v1/pipeline-runs/{retryId}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await world.RunBuildAsync(retryId);
        var build = await linkOnly.PostAsync($"/api/v1/pipeline-projects/{linkId}/builds", null);
        (await PipelineRightsWorld.VerdictAsync(build)).ShouldBe("ok", await build.Content.ReadAsStringAsync());

        // The settings that decide nothing about what is built: the name.
        var renamed = await linkOnly.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}",
            PipelineRightsWorld.LinkBody(repository.Url, name: "Renamed by the link's grantee"));
        renamed.StatusCode.ShouldBe(HttpStatusCode.OK, await renamed.Content.ReadAsStringAsync());

        // Each setting that decides what is built is refused to it, and seen to pass for a club
        // member who may change the cave.
        var other = world.Repository();
        object[] sourceChanges =
        [
            PipelineRightsWorld.LinkBody(other.Url),
            PipelineRightsWorld.LinkBody(repository.Url, branch: "other"),
            PipelineRightsWorld.LinkBody(repository.Url, username: "invented-user"),
            PipelineRightsWorld.LinkBody(repository.Url, token: "another-invented-token"),
            PipelineRightsWorld.LinkBody(repository.Url, clearToken: true),
        ];
        foreach (var change in sourceChanges)
        {
            var refused = await linkOnly.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}", change);
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, JsonSerializer.Serialize(change));
            (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe("pipeline_project.cave_write_required");
        }

        foreach (var change in sourceChanges)
        {
            var passed = await world["member"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}", change);
            passed.StatusCode.ShouldBe(HttpStatusCode.OK, await passed.Content.ReadAsStringAsync());
            // Back to the first source, so the next change is a change again.
            (await world["member"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}",
                PipelineRightsWorld.LinkBody(repository.Url))).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // And with Write on the cave given, the same account changes the source.
        await world.GrantOnCaveAsync(caveId, (world["linkOnly"].Id, "read, write", "allow"));
        (await linkOnly.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}", PipelineRightsWorld.LinkBody(repository.Url, branch: "other")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Changing_the_address_without_a_token_forgets_the_stored_one_and_a_branch_alone_keeps_it()
    {
        await world.AddAsync("member", GlobalRoles.Viewer);
        await world.EnrolAsync("member");
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url, token: "an-invented-token")).GetProperty("id").GetGuid();
        var member = world["member"].Client;

        async Task<bool> HasTokenAsync() =>
            await world.DbAsync(db => db.PipelineProjects.AsNoTracking().Where(p => p.Id == linkId)
                .Select(p => p.ProtectedToken != null).SingleAsync());

        (await member.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}",
            PipelineRightsWorld.LinkBody(repository.Url, branch: "other"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HasTokenAsync()).ShouldBeTrue();

        // Another path on the same host is another repository, and the token was not given for it.
        var moved = world.Repository();
        (await member.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}",
            PipelineRightsWorld.LinkBody(moved.Url))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HasTokenAsync()).ShouldBeFalse();

        (await member.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}",
            PipelineRightsWorld.LinkBody(repository.Url, token: "a-new-invented-token"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HasTokenAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task Write_on_the_cave_links_a_repository_and_without_it_linking_is_refused()
    {
        await world.AddAsync("caveWriter", GlobalRoles.Viewer);
        await world.AddAsync("cavesOwner", GlobalRoles.Viewer);
        await world.AddAsync("nobody", GlobalRoles.Viewer);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        await world.GrantOnCaveAsync(caveId, (world["caveWriter"].Id, "read, write", "allow"));

        var options = await world["caveWriter"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects/link-options");
        options.GetProperty("canLink").GetBoolean().ShouldBeTrue();
        var linked = await world.LinkAsync(caveId, repository.Url, by: "caveWriter");
        linked.GetProperty("owner").GetProperty("id").GetGuid().ShouldBe(world["caveWriter"].Id);

        // The owner of a cave bound to no club, who is not an Editor, links to it.
        var ownCave = await world.CreateCaveAsync(by: "admin", inClub: false);
        await world.DbAsync(db => db.Features.Where(f => f.Id == ownCave)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.OwnerUserId, world["cavesOwner"].Id)));
        await world.LinkAsync(ownCave, repository.Url, by: "cavesOwner");

        var nobodyOptions = await world["nobody"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects/link-options");
        nobodyOptions.GetProperty("canLink").GetBoolean().ShouldBeFalse();
        var refused = await world["nobody"].Client.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects",
            PipelineRightsWorld.LinkBody(repository.Url));
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe("pipeline_project.cave_write_required");
    }

    [Fact]
    public async Task A_link_takes_its_caves_audience_never_a_public_one_and_only_a_club_the_caller_may_bind()
    {
        await world.AddAsync("outsider", GlobalRoles.Editor);
        var repository = world.Repository();

        var clubCave = await world.CreateCaveAsync(visibility: "cavingGroup");
        var link = await world.LinkAsync(clubCave, repository.Url);
        link.GetProperty("visibility").GetString().ShouldBe("cavingGroup");
        link.GetProperty("cavingGroupId").GetGuid().ShouldBe(world.ClubId);
        link.GetProperty("audienceWiderThanCave").GetBoolean().ShouldBeFalse();

        var publicCave = await world.CreateCaveAsync(visibility: "public", inClub: false);
        (await world.LinkAsync(publicCave, repository.Url)).GetProperty("visibility").GetString().ShouldBe("authenticated");

        // The club list offered is the caller's own clubs it may bind a link to.
        var options = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{publicCave}/pipeline-projects/link-options");
        options.GetProperty("cavingGroups").EnumerateArray().Select(g => g.GetProperty("id").GetGuid()).ShouldContain(world.ClubId);
        var outsiderOptions = await world["outsider"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{publicCave}/pipeline-projects/link-options");
        outsiderOptions.GetProperty("canLink").GetBoolean().ShouldBeTrue();
        outsiderOptions.GetProperty("cavingGroups").GetArrayLength().ShouldBe(0);

        // An Editor outside the club may link, and may not bind the link to a club it is not in
        // (the cave's own club, the default, is not a binding the caller makes: this cave has none).
        var bound = await world["outsider"].Client.PostAsJsonAsync($"/api/v1/caves/{publicCave}/pipeline-projects",
            PipelineRightsWorld.LinkBody(repository.Url, visibility: "cavingGroup", cavingGroupId: world.ClubId));
        bound.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PipelineRightsWorld.CodeAsync(bound)).ShouldBe(CavingGroupBindingRules.ForbiddenCode);
        (await world["outsider"].Client.PostAsJsonAsync($"/api/v1/caves/{publicCave}/pipeline-projects",
            PipelineRightsWorld.LinkBody(repository.Url, visibility: "private"))).StatusCode.ShouldBe(HttpStatusCode.Created);

        // A link may not be public.
        (await world["owner"].Client.PostAsJsonAsync($"/api/v1/caves/{publicCave}/pipeline-projects",
            PipelineRightsWorld.LinkBody(repository.Url, visibility: "public"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_list_holds_exactly_the_links_an_account_may_open()
    {
        await world.AddAsync("member", GlobalRoles.Viewer);
        await world.EnrolAsync("member");
        await world.AddAsync("editor", GlobalRoles.Editor);
        await world.AddAsync("denied", GlobalRoles.Editor);
        await world.AddAsync("nobody", GlobalRoles.Viewer);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();

        var privateLink = (await world.LinkAsync(caveId, repository.Url, visibility: "private")).GetProperty("id").GetGuid();
        var clubPrivate = (await world.LinkAsync(caveId, repository.Url, visibility: "private", cavingGroupId: world.ClubId))
            .GetProperty("id").GetGuid();
        var open = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        // The audience "its club" with no club named admits nobody but those who hold it otherwise.
        var noClub = (await world.LinkAsync(caveId, repository.Url, visibility: "cavingGroup", cavingGroupId: world.ClubId))
            .GetProperty("id").GetGuid();
        await world.DbAsync(db => db.PipelineProjects.Where(p => p.Id == noClub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.CavingGroupId, (Guid?)null)));
        // A deny on one link takes it from one account.
        (await world.GrantAsync("owner", "pipelineProject", open, (world["denied"].Id, "read", "deny")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        async Task<HashSet<Guid>> ListedAsync(string name) =>
        [
            .. (await world[name].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects"))
                .EnumerateArray().Select(l => l.GetProperty("id").GetGuid()),
        ];

        (await ListedAsync("member")).ShouldNotContain(privateLink);
        (await ListedAsync("member")).ShouldContain(clubPrivate);
        (await ListedAsync("owner")).ShouldContain(privateLink);
        (await ListedAsync("editor")).ShouldContain(privateLink);
        (await ListedAsync("denied")).ShouldNotContain(open);
        (await ListedAsync("editor")).ShouldContain(open);

        // The list is a query and each single route asks the evaluator: they must agree.
        Guid[] links = [privateLink, clubPrivate, open, noClub];
        var disagreements = new List<string>();
        foreach (var name in new[] { "owner", "member", "editor", "denied", "nobody", "admin" })
        {
            var listed = await ListedAsync(name);
            foreach (var link in links)
            {
                var opens = (await world[name].Client.GetAsync($"/api/v1/pipeline-projects/{link}/runs")).StatusCode == HttpStatusCode.OK;
                if (opens != listed.Contains(link))
                {
                    disagreements.Add($"{name} {link}: listed {listed.Contains(link)}, opens {opens}");
                }
            }
        }

        disagreements.ShouldBeEmpty(string.Join("\n", disagreements));
    }

    [Fact]
    public async Task A_cave_made_private_after_linking_closes_its_links_and_says_they_reach_further()
    {
        await world.AddAsync("reader", GlobalRoles.Viewer);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync(inClub: false);
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        (await world["reader"].Client.GetAsync($"/api/v1/pipeline-projects/{linkId}/runs")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await world.DbAsync(db => db.Features.Where(f => f.Id == caveId)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Visibility, Visibility.Private)));

        (await world["reader"].Client.GetAsync($"/api/v1/pipeline-projects/{linkId}/runs")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await world["reader"].Client.PostAsync($"/api/v1/pipeline-projects/{linkId}/builds", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var listed = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects");
        listed.EnumerateArray().Single().GetProperty("audienceWiderThanCave").GetBoolean().ShouldBeTrue();

        // Sent to the bin: nobody reaches the link, and nothing is built.
        (await world["owner"].Client.DeleteAsync($"/api/v1/caves/{caveId}")).IsSuccessStatusCode.ShouldBeTrue();
        (await world["owner"].Client.PostAsync($"/api/v1/pipeline-projects/{linkId}/builds", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await world.DbAsync(db => db.PipelineRuns.CountAsync(r => r.PipelineProjectId == linkId))).ShouldBe(0);
    }

    [Fact]
    public async Task A_grant_on_the_link_lets_the_grantee_build_and_grants_no_more_than_the_granter_holds()
    {
        await world.AddAsync("grantee", GlobalRoles.Viewer);
        await world.AddAsync("manager", GlobalRoles.Viewer);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        await world.GrantOnCaveAsync(caveId, (world["grantee"].Id, "read, write", "allow"));

        (await world["grantee"].Client.PostAsync($"/api/v1/pipeline-projects/{linkId}/builds", null))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await world.GrantOnLinkAsync(linkId,
            (world["grantee"].Id, "read, execute"),
            (world["manager"].Id, "managePermissions"));
        (await world["grantee"].Client.PostAsync($"/api/v1/pipeline-projects/{linkId}/builds", null))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);

        // A manager hands out rules up to what it holds, and holds no Execute.
        var exceeding = await world.GrantAsync("manager", "pipelineProject", linkId,
            (world["grantee"].Id, "read, execute", "allow"),
            (world["manager"].Id, "managePermissions", "allow"));
        exceeding.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await exceeding.Content.ReadAsStringAsync());

        // A rule over links carries no Create and no exact location.
        var meaningless = await world.GrantAsync("owner", "pipelineProject", linkId, (world["grantee"].Id, "read, create", "allow"));
        meaningless.StatusCode.ShouldBeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task A_grant_tells_only_those_who_may_place_the_cave_and_points_at_the_cave()
    {
        await world.AddAsync("hidden", GlobalRoles.Viewer);
        await world.AddAsync("reader", GlobalRoles.Viewer);
        var repository = world.Repository();
        var protectedCave = await world.CreateCaveAsync(locationProtected: true);
        var hiddenLink = (await world.LinkAsync(protectedCave, repository.Url)).GetProperty("id").GetGuid();
        var openCave = await world.CreateCaveAsync();
        var openLink = (await world.LinkAsync(openCave, repository.Url)).GetProperty("id").GetGuid();

        await world.GrantOnLinkAsync(hiddenLink, (world["hidden"].Id, "read, execute"));
        await world.GrantOnLinkAsync(openLink, (world["reader"].Id, "read, execute"));

        var told = await world.DbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.RecipientUserId == world["hidden"].Id || n.RecipientUserId == world["reader"].Id)
            .Select(n => new { n.RecipientUserId, n.TargetKind, n.TargetId })
            .ToListAsync());
        told.ShouldNotContain(n => n.RecipientUserId == world["hidden"].Id);
        var notice = told.ShouldHaveSingleItem();
        notice.RecipientUserId.ShouldBe(world["reader"].Id);
        notice.TargetKind.ShouldBe(NotificationTargetKind.PlacedCave);
        notice.TargetId.ShouldBe(openCave);
    }

    [Fact]
    public async Task Changing_who_sees_a_link_or_its_club_needs_the_right_to_manage_it()
    {
        // Write alone on the link, and a member of a club of her own: re-binding the link to that
        // club would give her, and the club, Read, Write and Execute over it.
        var ana = await world.AddAsync("ana", GlobalRoles.Viewer);
        await world.AddAsync("manager", GlobalRoles.Viewer);
        var otherClub = await world["admin"].Client.PostAsJsonAsync("/api/v1/caving-groups", new
        {
            name = $"Other Invented Club {Guid.NewGuid():N}"[..30],
            description = (string?)null,
            website = (string?)null,
        });
        otherClub.StatusCode.ShouldBe(HttpStatusCode.Created, await otherClub.Content.ReadAsStringAsync());
        var otherClubId = (await otherClub.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await world["admin"].Client.PostAsJsonAsync($"/api/v1/caving-groups/{otherClubId}/members", new
        {
            caverId = await RosterHelper.CaverIdForAsync(world.Factory, ana.Id),
            role = "member",
        })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url, visibility: "private")).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId,
            (ana.Id, "read, write"),
            (world["manager"].Id, "read, write, managePermissions"));
        var runId = await world.BuildAsync(linkId);

        var url = $"/api/v1/pipeline-projects/{linkId}";
        var rebound = await ana.Client.PutAsJsonAsync(url,
            PipelineRightsWorld.LinkBody(repository.Url, visibility: "cavingGroup", cavingGroupId: otherClubId));
        rebound.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await rebound.Content.ReadAsStringAsync());
        (await PipelineRightsWorld.CodeAsync(rebound)).ShouldBe("pipeline_project.audience_manage_required");
        var widened = await ana.Client.PutAsJsonAsync(url, PipelineRightsWorld.LinkBody(repository.Url, visibility: "authenticated"));
        (await PipelineRightsWorld.CodeAsync(widened)).ShouldBe("pipeline_project.audience_manage_required");
        (await ana.Client.GetAsync($"/api/v1/pipeline-runs/{runId}/steps/fetch/log")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var kept = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == linkId));
        kept.Visibility.ShouldBe(Visibility.Private);
        kept.CavingGroupId.ShouldBeNull();

        // What Write alone still changes: the link's own settings, sent with the audience as it is.
        (await ana.Client.PutAsJsonAsync(url, PipelineRightsWorld.LinkBody(repository.Url, name: "Renamed by Ana", visibility: "private")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // A manager and the owner change it.
        (await world["manager"].Client.PutAsJsonAsync(url, PipelineRightsWorld.LinkBody(repository.Url, visibility: "authenticated")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var owner = await world["owner"].Client.PutAsJsonAsync(url,
            PipelineRightsWorld.LinkBody(repository.Url, visibility: "cavingGroup", cavingGroupId: world.ClubId));
        owner.StatusCode.ShouldBe(HttpStatusCode.OK, await owner.Content.ReadAsStringAsync());
        var after = await owner.Content.ReadFromJsonAsync<JsonElement>();
        after.GetProperty("visibility").GetString().ShouldBe("cavingGroup");
        after.GetProperty("cavingGroupId").GetGuid().ShouldBe(world.ClubId);
    }

    [Fact]
    public async Task Managing_a_links_rules_without_reading_the_link_finds_nothing_to_manage()
    {
        var rulesOnly = await world.AddAsync("rulesOnly", GlobalRoles.Viewer);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        // Private: the audience gives the account nothing, so its own entry is all it holds.
        var linkId = (await world.LinkAsync(caveId, repository.Url, visibility: "private")).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (rulesOnly.Id, "managePermissions"));

        foreach (var route in new[] { "access", "effective-access" })
        {
            var hidden = await rulesOnly.Client.GetAsync($"/api/v1/objects/pipelineProject/{linkId}/{route}");
            hidden.StatusCode.ShouldBe(HttpStatusCode.NotFound, route);
            (await PipelineRightsWorld.CodeAsync(hidden)).ShouldBe("access.entity_not_found");
        }

        (await world.GrantAsync("rulesOnly", "pipelineProject", linkId, (rulesOnly.Id, "read, managePermissions", "allow")))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // With Read beside it, the same account reads and writes the rules.
        await world.GrantOnLinkAsync(linkId, (rulesOnly.Id, "read, managePermissions"));
        (await rulesOnly.Client.GetAsync($"/api/v1/objects/pipelineProject/{linkId}/access")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_grant_notice_is_withheld_in_the_inbox_once_its_reader_can_no_longer_place_the_cave()
    {
        var reader = await world.AddAsync("reader", GlobalRoles.Viewer);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync(locationProtected: true);
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        await world.GrantOnCaveAsync(caveId, (reader.Id, "read, viewExactLocation", "allow"));
        await world.GrantOnLinkAsync(linkId, (reader.Id, "read, execute"));

        // The grant on the cave tells the reader too; the notice about the link is the one whose
        // target is the placed cave.
        var noticeId = await world.DbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.RecipientUserId == reader.Id && n.TargetKind == NotificationTargetKind.PlacedCave)
            .Select(n => n.Id).SingleAsync());

        async Task<JsonElement> NoticeAsync()
        {
            var page = await reader.Client.GetFromJsonAsync<JsonElement>("/api/v1/notifications/");
            var listed = page.GetProperty("items").EnumerateArray().Single(n => n.GetProperty("id").GetInt64() == noticeId);
            var single = await reader.Client.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/{noticeId}");
            single.GetProperty("targetWithheld").GetBoolean().ShouldBe(listed.GetProperty("targetWithheld").GetBoolean());
            listed.GetProperty("templateKey").GetString().ShouldBe(MessageTemplateCatalog.NotifyPermissionGranted);
            return listed;
        }

        var told = await NoticeAsync();
        told.GetProperty("targetWithheld").GetBoolean().ShouldBeFalse();
        told.GetProperty("url").GetString().ShouldBe($"/caves/{caveId}");

        // The exact position withdrawn, Read on the cave kept: the reader still opens the cave,
        // and no longer the notice that names its repository.
        await world.GrantOnCaveAsync(caveId, (reader.Id, "read", "allow"));
        (await reader.Client.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await reader.Client.GetAsync($"/api/v1/caves/{caveId}/pipeline-projects")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var withheld = await NoticeAsync();
        withheld.GetProperty("targetWithheld").GetBoolean().ShouldBeTrue();
        withheld.GetProperty("url").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_club_that_is_not_there_is_refused_as_such_when_linking_and_when_changing()
    {
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync(by: "admin");
        var admin = world["admin"].Client;
        var nowhere = Guid.NewGuid();

        var linked = await admin.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects",
            PipelineRightsWorld.LinkBody(repository.Url, visibility: "cavingGroup", cavingGroupId: nowhere));
        linked.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await linked.Content.ReadAsStringAsync());
        (await PipelineRightsWorld.CodeAsync(linked)).ShouldBe("pipeline_project.caving_group_unknown");

        var linkId = (await world.LinkAsync(caveId, repository.Url, by: "admin")).GetProperty("id").GetGuid();
        var changed = await admin.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}",
            PipelineRightsWorld.LinkBody(repository.Url, visibility: "cavingGroup", cavingGroupId: nowhere));
        changed.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await changed.Content.ReadAsStringAsync());
        (await PipelineRightsWorld.CodeAsync(changed)).ShouldBe("pipeline_project.caving_group_unknown");

        // A club that is there is taken, both ways.
        (await admin.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects",
            PipelineRightsWorld.LinkBody(repository.Url, visibility: "cavingGroup", cavingGroupId: world.ClubId)))
            .StatusCode.ShouldBe(HttpStatusCode.Created);
        (await admin.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}",
            PipelineRightsWorld.LinkBody(repository.Url, visibility: "cavingGroup", cavingGroupId: world.ClubId)))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_rule_written_on_a_link_through_a_permission_group_needs_an_author_who_places_its_cave()
    {
        await world.AddAsync("hidden", GlobalRoles.Viewer);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync(locationProtected: true);
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (world["hidden"].Id, PipelineRightsWorld.AllLinkActions));
        var admin = world["admin"].Client;

        async Task<Guid> GroupAsync()
        {
            var group = await admin.PostAsJsonAsync("/api/v1/permission-groups", new
            {
                name = $"Invented group {Guid.NewGuid():N}"[..24],
                description = (string?)null,
            });
            group.StatusCode.ShouldBe(HttpStatusCode.Created, await group.Content.ReadAsStringAsync());
            return (await group.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        static object Rules(string domain, string actions, Guid scopeId) => new
        {
            entries = new[]
            {
                new
                {
                    effect = "allow", domain, actions, scopeKind = "object", scopeId = (Guid?)scopeId,
                    featureKind = (string?)null, featureTypeId = (long?)null,
                },
            },
        };

        // The hidden account may write the rules of one group, through another it belongs to.
        var edited = await GroupAsync();
        var editors = await GroupAsync();
        (await admin.PutAsJsonAsync($"/api/v1/permission-groups/{editors}/entries", Rules("permissionGroups", "read, write", edited)))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync($"/api/v1/permission-groups/{editors}/members",
            new { memberKind = "user", memberId = world["hidden"].Id })).IsSuccessStatusCode.ShouldBeTrue();

        var unplaced = await world["hidden"].Client.PutAsJsonAsync(
            $"/api/v1/permission-groups/{edited}/entries", Rules("pipelineProjects", "read", linkId));
        unplaced.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await unplaced.Content.ReadAsStringAsync());
        (await PipelineRightsWorld.CodeAsync(unplaced)).ShouldBe("access_entry.anchor_not_found");

        // The fixture: an author who places the cave writes the same rule.
        var placed = await admin.PutAsJsonAsync($"/api/v1/permission-groups/{edited}/entries", Rules("pipelineProjects", "read", linkId));
        placed.StatusCode.ShouldBe(HttpStatusCode.OK, await placed.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Switched_off_the_link_routes_answer_not_found_and_the_ownership_routes_still_answer()
    {
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        await using var off = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString, enabled: false);
        var admin = off["admin"].Client;

        (await admin.GetAsync($"/api/v1/caves/{caveId}/pipeline-projects")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await admin.GetAsync($"/api/v1/caves/{caveId}/pipeline-projects/link-options")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await admin.PostAsync($"/api/v1/pipeline-projects/{linkId}/builds", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var grants = await admin.GetAsync($"/api/v1/objects/pipelineProject/{linkId}/access");
        grants.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PipelineRightsWorld.CodeAsync(grants)).ShouldBe("access.entity_not_found");

        var owned = await admin.GetAsync($"/api/v1/users/{world["owner"].Id}/pipeline-projects");
        owned.StatusCode.ShouldBe(HttpStatusCode.OK, await owned.Content.ReadAsStringAsync());
        (await admin.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/owner", new { userId = world["owner"].Id }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await admin.PostAsJsonAsync($"/api/v1/users/{world["owner"].Id}/pipeline-projects/hand-over", new { toUserId = world["owner"].Id }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_builds_files_and_keeping_it_answer_every_account_as_its_rights_on_the_link_say()
    {
        await AddMatrixAccountsAsync();
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        await world.GrantOnCaveAsync(caveId, (world["caveWriter"].Id, "read, write", "allow"));
        await world.GrantOnLinkAsync(linkId,
            (world["linkOnly"].Id, "read, write, execute"),
            (world["manager"].Id, "managePermissions"));
        var runId = await world.BuildAsync(linkId);
        await world.RunBuildAsync(runId);
        var files = await world.DbAsync(db => db.PipelineArtefacts.AsNoTracking()
            .Where(a => a.PipelineRunId == runId).Select(a => new { a.Id, a.Kind }).ToListAsync());
        // The fixture: the build ended and made both a file for readers and one that quotes the repository.
        (await world.DbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.Id == runId).Select(r => r.FinishedAt).SingleAsync()))
            .ShouldNotBeNull();
        var forReaders = files.First(f => f.Kind == ArtefactKinds.TherionOutput).Id;
        var quoting = files.First(f => f.Kind == ArtefactKinds.GitSnapshot).Id;
        var allKinds = files.Select(f => f.Kind).Distinct().Order(StringComparer.Ordinal).ToList();
        allKinds.Count.ShouldBeGreaterThan(1);

        var mismatches = new List<string>();
        void Expect(string who, string what, string expected, string answered)
        {
            if (expected != answered)
            {
                mismatches.Add($"{who} {what}: expected {expected}, answered {answered}");
            }
        }

        foreach (var (name, routes) in Expected)
        {
            var client = world[name].Client;
            string Of(string route) => routes[Array.IndexOf(Routes, route)];

            // Keeping a build is building's right, on the link alone: a kept build writes nothing to the cave.
            var canKeep = (await client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}")).GetProperty("canKeep").GetBoolean();
            Expect(name, "canKeep", Of("build") == "ok" ? "True" : "False", canKeep.ToString());
            Expect(name, "keep", Of("build"),
                await PipelineRightsWorld.VerdictAsync(await client.PutAsJsonAsync($"/api/v1/pipeline-runs/{runId}/kept", new { note = (string?)null })));
            Expect(name, "unkeep", Of("build"),
                await PipelineRightsWorld.VerdictAsync(await client.DeleteAsync($"/api/v1/pipeline-runs/{runId}/kept")));

            // Seeing the build lists and downloads its outputs; the files that quote the repository
            // the way a log does need the right to read its logs.
            var list = await client.GetAsync($"/api/v1/pipeline-runs/{runId}/artefacts");
            Expect(name, "artefacts", Of("runs"), await PipelineRightsWorld.VerdictAsync(list));
            if (list.IsSuccessStatusCode)
            {
                var kinds = (await list.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
                    .Select(a => a.GetProperty("kind").GetString()!).Distinct().Order(StringComparer.Ordinal).ToList();
                Expect(name, "listed kinds", Of("log") == "ok" ? string.Join(",", allKinds) : ArtefactKinds.TherionOutput, string.Join(",", kinds));
            }

            Expect(name, "output", Of("runs"),
                await PipelineRightsWorld.VerdictAsync(await client.GetAsync($"/api/v1/pipeline-runs/{runId}/artefacts/{forReaders}")));
            Expect(name, "snapshot", Of("log"),
                await PipelineRightsWorld.VerdictAsync(await client.GetAsync($"/api/v1/pipeline-runs/{runId}/artefacts/{quoting}")));
        }

        using var anonymous = world.Anonymous;
        (await anonymous.PutAsJsonAsync($"/api/v1/pipeline-runs/{runId}/kept", new { note = (string?)null }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.DeleteAsync($"/api/v1/pipeline-runs/{runId}/kept")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync($"/api/v1/pipeline-runs/{runId}/artefacts")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync($"/api/v1/pipeline-runs/{runId}/artefacts/{forReaders}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        mismatches.ShouldBeEmpty(string.Join("\n", mismatches));
    }

    [Fact]
    public async Task Only_who_may_unlink_is_asked_about_kept_builds_and_the_space_limit_stays_a_full_administrators()
    {
        await world.AddAsync("editor", GlobalRoles.Editor);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        var runId = await world.BuildAsync(linkId);
        await world.RunBuildAsync(runId);
        (await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-runs/{runId}/kept", new { note = (string?)null }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // Editors work with every link and unlink none: refused for the right, not asked about the kept build.
        var editor = await world["editor"].Client.DeleteAsync($"/api/v1/pipeline-projects/{linkId}");
        editor.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PipelineRightsWorld.CodeAsync(editor)).ShouldNotBe("pipeline_project.kept_builds");
        (await world["editor"].Client.PutAsJsonAsync($"/api/v1/admin/pipelines/projects/{linkId}/store-limit", new { storeMaxBytes = 2_000_000L }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // The owner holds every right on the link and is no full administrator: asked, then let through.
        var owner = world["owner"].Client;
        (await owner.PutAsJsonAsync($"/api/v1/admin/pipelines/projects/{linkId}/store-limit", new { storeMaxBytes = 2_000_000L }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var listed = (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects")).EnumerateArray().Single();
        listed.GetProperty("canSetStoreLimit").GetBoolean().ShouldBeFalse();
        listed.GetProperty("can").GetProperty("unlink").GetBoolean().ShouldBeTrue();
        var asked = await owner.DeleteAsync($"/api/v1/pipeline-projects/{linkId}");
        asked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(asked)).ShouldBe("pipeline_project.kept_builds");
        (await world["admin"].Client.PutAsJsonAsync($"/api/v1/admin/pipelines/projects/{linkId}/store-limit", new { storeMaxBytes = 2_000_000L }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await owner.DeleteAsync($"/api/v1/pipeline-projects/{linkId}?deleteKept=true")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_failed_build_is_told_only_to_a_requester_who_still_places_the_cave_and_withheld_once_they_no_longer_do()
    {
        var withdrawn = await world.AddAsync("withdrawn", GlobalRoles.Viewer);
        var kept = await world.AddAsync("kept", GlobalRoles.Viewer);
        // A commit with no Therion configuration where the link says it is: every build of it fails.
        var repository = TestGitRepository.Create(world.FilesRoot);
        repository.Commit(("cave.th", PipelineRightsWorld.InventedSurvey));
        var caveId = await world.CreateCaveAsync(locationProtected: true);
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (withdrawn.Id, "read, write, execute"), (kept.Id, "read, write, execute"));
        async Task CaveRulesAsync(bool withdrawnPlaces, bool keptPlaces) => await world.GrantOnCaveAsync(caveId,
            (withdrawn.Id, withdrawnPlaces ? "read, write, viewExactLocation" : "read, write", "allow"),
            (kept.Id, keptPlaces ? "read, write, viewExactLocation" : "read, write", "allow"));
        Task<List<Notification>> ToldAsync(Guid account) => world.DbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.RecipientUserId == account && n.TemplateKey == MessageTemplateCatalog.NotifyPipelineRunFailed).ToListAsync());

        // Asked for while the requester placed the cave; the exact position withdrawn before it failed.
        await CaveRulesAsync(withdrawnPlaces: true, keptPlaces: true);
        var first = await world.BuildAsync(linkId, by: "withdrawn");
        await CaveRulesAsync(withdrawnPlaces: false, keptPlaces: true);
        await world.RunBuildAsync(first);
        (await world.DbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.Id == first).Select(r => r.Status).SingleAsync()))
            .ShouldBe(PipelineStatus.Failed);
        (await ToldAsync(withdrawn.Id)).ShouldBeEmpty("a requester who no longer places the cave was told of its repository's build");

        // The control: the same failure asked for by a requester who still places it.
        var second = await world.BuildAsync(linkId, by: "kept");
        await world.RunBuildAsync(second);
        var notice = (await ToldAsync(kept.Id)).ShouldHaveSingleItem();
        notice.TargetKind.ShouldBe(NotificationTargetKind.PlacedCave);
        notice.TargetId.ShouldBe(caveId);

        // Told, and then the position withdrawn: the inbox withholds what the notice points at.
        (await InboxWithheldAsync(kept.Client, notice.Id)).ShouldBeFalse();
        await CaveRulesAsync(withdrawnPlaces: false, keptPlaces: false);
        (await InboxWithheldAsync(kept.Client, notice.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_repository_filling_its_space_is_told_to_its_owner_and_its_managers_who_place_the_cave_and_to_nobody_else()
    {
        var manager = await world.AddAsync("manager", GlobalRoles.Viewer);
        var unplaced = await world.AddAsync("unplaced", GlobalRoles.Viewer);
        var builder = await world.AddAsync("builder", GlobalRoles.Viewer);
        var caveId = await world.CreateCaveAsync(locationProtected: true);
        var linkId = (await world.LinkAsync(caveId, world.Repository().Url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId,
            (manager.Id, "read, managePermissions"),
            (unplaced.Id, "read, managePermissions"),
            (builder.Id, "read, write, execute"));
        async Task CaveRulesAsync(bool managerPlaces) => await world.GrantOnCaveAsync(caveId,
            (manager.Id, managerPlaces ? "read, viewExactLocation" : "read", "allow"),
            (unplaced.Id, "read", "allow"),
            (builder.Id, "read, write, viewExactLocation", "allow"));
        await CaveRulesAsync(managerPlaces: true);

        // The builder asked for the repository's one build and kept it; a link of its own limit is nine-tenths full.
        await world.DbAsync(async db =>
        {
            await db.PipelineProjects.Where(p => p.Id == linkId).ExecuteUpdateAsync(u => u.SetProperty(p => p.StoreMaxBytes, 1000L));
            var run = new PipelineRun
            {
                PipelineProjectId = linkId,
                Trigger = PipelineTrigger.Manual,
                Ref = "refs/heads/main",
                CommitSha = "0123456789abcdef0123456789abcdef01234567",
                Status = PipelineStatus.Succeeded,
                RequestedBy = builder.Id,
                KeptBy = builder.Id,
                KeptAt = DateTimeOffset.UtcNow,
                FinishedAt = DateTimeOffset.UtcNow,
            };
            db.PipelineRuns.Add(run);
            var step = new PipelineStepRun
            {
                PipelineRunId = run.Id, StepId = "fetch", StepType = PipelineSteps.GitFetch, Status = PipelineStatus.Succeeded,
            };
            db.PipelineStepRuns.Add(step);
            db.PipelineArtefacts.Add(new PipelineArtefact
            {
                PipelineRunId = run.Id,
                PipelineStepRunId = step.Id,
                Port = "source",
                Kind = ArtefactKinds.GitSnapshot,
                Path = "file-0",
                Sha256 = new string('a', 64),
                SizeBytes = 950,
            });
            await db.SaveChangesAsync();
        });

        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<PipelineProjectStoreAlerts>().CheckAsync())
                .ShouldContain(c => c.ProjectId == linkId && c.To == StorageLevel.Warning);
        }

        var told = await world.DbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.TemplateKey == MessageTemplateCatalog.NotifyPipelineProjectStore && n.TargetId == caveId).ToListAsync());
        told.Select(n => n.RecipientUserId).Order().ShouldBe(new[] { world["owner"].Id, manager.Id }.Order());
        told.ShouldAllBe(n => n.TargetKind == NotificationTargetKind.PlacedCave);

        // The manager's position withdrawn after the notice: the inbox withholds it.
        var managers = told.Single(n => n.RecipientUserId == manager.Id).Id;
        (await InboxWithheldAsync(manager.Client, managers)).ShouldBeFalse();
        await CaveRulesAsync(managerPlaces: false);
        (await InboxWithheldAsync(manager.Client, managers)).ShouldBeTrue();
    }

    /// <summary>Whether the reader's inbox withholds what a notice points at, the list and the single answer agreeing.</summary>
    private static async Task<bool> InboxWithheldAsync(HttpClient reader, long noticeId)
    {
        var page = await reader.GetFromJsonAsync<JsonElement>("/api/v1/notifications/");
        var listed = page.GetProperty("items").EnumerateArray().Single(n => n.GetProperty("id").GetInt64() == noticeId);
        var single = await reader.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/{noticeId}");
        single.GetProperty("targetWithheld").GetBoolean().ShouldBe(listed.GetProperty("targetWithheld").GetBoolean());
        return listed.GetProperty("targetWithheld").GetBoolean();
    }

    private async Task AddMatrixAccountsAsync()
    {
        await world.AddAsync("member", GlobalRoles.Viewer);
        await world.EnrolAsync("member");
        await world.AddAsync("editor", GlobalRoles.Editor);
        await world.AddAsync("caveWriter", GlobalRoles.Viewer);
        await world.AddAsync("linkOnly", GlobalRoles.Viewer);
        await world.AddAsync("manager", GlobalRoles.Viewer);
        await world.AddAsync("administrators", GlobalRoles.Viewer);
        await world.JoinAdministratorsAsync("administrators");
        await world.AddAsync("nobody", GlobalRoles.Viewer);
    }

    /// <summary>
    /// Asks every route of the matrix once, in the order of <see cref="Routes"/>, and answers the
    /// verdicts. The calls that would change the link leave it as the next account needs it: the
    /// source changed is tracked so the next "name only" change sends it back unchanged, the
    /// hand-over names the present owner, and unlinking is tried on a link of its own when it is
    /// expected to succeed.
    /// </summary>
    private async Task<string[]> AskEveryRouteAsync(
        HttpClient client, Guid caveId, Guid linkId, Guid runId, string url,
        Func<string?> username, Action<string?> sourceChanged, bool unlinkable)
    {
        var answers = new List<string>();
        async Task Ask(Func<Task<HttpResponseMessage>> call) => answers.Add(await PipelineRightsWorld.VerdictAsync(await call()));

        await Ask(() => client.GetAsync($"/api/v1/caves/{caveId}/pipeline-projects"));
        await Ask(() => client.GetAsync($"/api/v1/caves/{caveId}/pipeline-projects/link-options"));
        await Ask(() => client.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", PipelineRightsWorld.LinkBody(url)));
        await Ask(() => client.GetAsync($"/api/v1/pipeline-projects/{linkId}/runs"));
        await Ask(() => client.GetAsync($"/api/v1/pipeline-runs/{runId}"));
        await Ask(() => client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}",
            PipelineRightsWorld.LinkBody(url, name: $"Renamed {Guid.NewGuid():N}"[..20], username: username())));
        var newUsername = $"user-{Guid.NewGuid():N}"[..13];
        var source = await client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}",
            PipelineRightsWorld.LinkBody(url, username: newUsername));
        if (source.IsSuccessStatusCode)
        {
            sourceChanged(newUsername);
        }

        answers.Add(await PipelineRightsWorld.VerdictAsync(source));
        await Ask(() => client.PostAsync($"/api/v1/pipeline-projects/{linkId}/builds", null));
        await Ask(() => client.PostAsync($"/api/v1/pipeline-runs/{runId}/cancel", null));
        await Ask(() => client.PostAsJsonAsync($"/api/v1/pipeline-runs/{runId}/retry", new { fromStep = (string?)null }));
        await Ask(() => client.GetAsync($"/api/v1/pipeline-runs/{runId}/steps/fetch/log"));
        await Ask(() => client.GetAsync($"/api/v1/objects/pipelineProject/{linkId}/access"));
        await Ask(() => client.GetAsync($"/api/v1/objects/pipelineProject/{linkId}/effective-access"));
        var owner = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().Where(p => p.Id == linkId)
            .Select(p => p.OwnerUserId).SingleOrDefaultAsync());
        await Ask(() => client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/owner", new { userId = owner }));

        var target = linkId;
        if (unlinkable)
        {
            // A link of its own, made the way the link under test was, so the matrix goes on.
            var spare = await world.LinkAsync(caveId, url);
            target = spare.GetProperty("id").GetGuid();
        }

        await Ask(() => client.DeleteAsync($"/api/v1/pipeline-projects/{target}"));
        return [.. answers];
    }
}
