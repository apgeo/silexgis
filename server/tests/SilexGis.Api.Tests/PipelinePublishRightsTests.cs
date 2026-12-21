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
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// Who may publish a linked repository, asked of every kind of account: Publish is the link's
/// Share, given by a rule and never held by owning the link or administering the installation; it
/// is offered only with Write on the cave; and a build, which writes nothing to the cave, needs no
/// right on the cave. Before all of it the floor, over every cave the link covers: a person who
/// cannot place one of them is told there is nothing there.
/// </summary>
/// <remarks>
/// A negative row proves its fixture: an account that holds what the refused one lacks is let
/// through by the same call. Every account, cave and repository is invented.
/// </remarks>
public sealed class PipelinePublishRightsTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    // What each account is answered, in the order: listed (the link on its cave's list), publish
    // (the list's can.publish), setAutoPublish, runs (the link's builds), build (start one).
    private static readonly string[] Columns = ["listed", "publish", "setAutoPublish", "runs", "build"];

    // What each account is answered by the publishing routes, in the order: preview, publications
    // (the list), publication (one of them), publish (ask for one).
    private static readonly string[] PublishingColumns = ["preview", "publications", "publication", "publish"];

    private static readonly Dictionary<string, string[]> ExpectedPublishing = new()
    {
        ["nobody"] = ["403", "ok", "ok", "403"],
        ["seeOnly"] = ["403", "ok", "ok", "403"],
        ["buildOnly"] = ["403", "ok", "ok", "403"],
        ["owner"] = ["403", "ok", "ok", "403"],
        ["admin"] = ["403", "ok", "ok", "403"],
        ["administrators"] = ["403", "ok", "ok", "403"],
        ["publishNoCaveWrite"] = ["cave", "ok", "ok", "cave"],
        ["publisher"] = ["ok", "ok", "ok", "ok"],
        ["denied"] = ["403", "ok", "ok", "403"],
        ["cannotPlace"] = ["404", "404", "404", "404"],
    };

    private static readonly Dictionary<string, string[]> Expected = new()
    {
        // A signed-in account the link's audience admits, holding nothing else.
        ["nobody"] = ["yes", "no", "no", "ok", "403"],
        ["seeOnly"] = ["yes", "no", "no", "ok", "403"],
        // Execute on the link builds: the cave's Write is no longer asked.
        ["buildOnly"] = ["yes", "no", "no", "ok", "ok"],
        // Owning the link gives every right on it but Publish, which nobody gave the owner.
        ["owner"] = ["yes", "no", "no", "ok", "ok"],
        ["admin"] = ["yes", "no", "no", "ok", "ok"],
        // The Administrators group holds every action over links but Share.
        ["administrators"] = ["yes", "no", "no", "ok", "ok"],
        // Publish given, Write on the cave not: nothing can be published.
        ["publishNoCaveWrite"] = ["yes", "no", "no", "ok", "403"],
        ["publisher"] = ["yes", "yes", "yes", "ok", "ok"],
        // Publish given and denied on the same link: the deny wins.
        ["denied"] = ["yes", "no", "no", "ok", "ok"],
        // Everything on the link, and the cave not placed.
        ["cannotPlace"] = ["404", "404", "404", "404", "404"],
    };

    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task Publish_is_given_by_a_rule_with_the_caves_write_and_building_asks_nothing_of_the_cave()
    {
        await world.AddAsync("nobody", GlobalRoles.Viewer);
        await world.AddAsync("seeOnly", GlobalRoles.Viewer);
        await world.AddAsync("buildOnly", GlobalRoles.Viewer);
        await world.AddAsync("administrators", GlobalRoles.Viewer);
        await world.JoinAdministratorsAsync("administrators");
        await world.AddAsync("publishNoCaveWrite", GlobalRoles.Viewer);
        await world.AddAsync("publisher", GlobalRoles.Editor);
        await world.AddAsync("denied", GlobalRoles.Editor);
        await world.AddAsync("cannotPlace", GlobalRoles.Editor);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        (await world.GrantAsync("owner", "pipelineProject", linkId,
            (world["seeOnly"].Id, "read", "allow"),
            (world["buildOnly"].Id, "read, execute", "allow"),
            (world["publishNoCaveWrite"].Id, "read, share", "allow"),
            (world["publisher"].Id, "read, share", "allow"),
            (world["denied"].Id, "read, share", "allow"),
            (world["denied"].Id, "share", "deny"),
            (world["cannotPlace"].Id, PipelineRightsWorld.AllLinkActions, "allow"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        await world.GrantOnCaveAsync(caveId, (world["cannotPlace"].Id, "read", "deny"));
        await PublishedAsync(linkId, caveId);

        var mismatches = new List<string>();
        foreach (var (name, expected) in Expected)
        {
            var answers = await AskAsync(world[name].Client, caveId, linkId);
            for (var i = 0; i < Columns.Length; i++)
            {
                if (answers[i] != expected[i])
                {
                    mismatches.Add($"{name} {Columns[i]}: expected {expected[i]}, answered {answers[i]}");
                }
            }

            var publishing = await AskPublishingAsync(world[name].Client, linkId);
            for (var i = 0; i < PublishingColumns.Length; i++)
            {
                if (publishing[i] != ExpectedPublishing[name][i])
                {
                    mismatches.Add($"{name} {PublishingColumns[i]}: expected {ExpectedPublishing[name][i]}, answered {publishing[i]}");
                }
            }
        }

        using var anonymous = world.Anonymous;
        var closed = await AskAsync(anonymous, caveId, linkId);
        mismatches.AddRange(closed.Select((answer, i) => (answer, i))
            .Where(x => x.answer != "401").Select(x => $"anonymous {Columns[x.i]}: answered {x.answer}"));
        var closedPublishing = await AskPublishingAsync(anonymous, linkId);
        mismatches.AddRange(closedPublishing.Select((answer, i) => (answer, i))
            .Where(x => x.answer != "401").Select(x => $"anonymous {PublishingColumns[x.i]}: answered {x.answer}"));

        mismatches.ShouldBeEmpty(string.Join("\n", mismatches));
    }

    [Fact]
    public async Task A_caller_who_cannot_place_a_second_covered_cave_is_told_there_is_no_such_link()
    {
        await world.AddAsync("placesBoth", GlobalRoles.Editor);
        await world.AddAsync("placesOne", GlobalRoles.Editor);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var secondCaveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url, definition: PipelineSeveralCavesTests.TwoTargets())).GetProperty("id").GetGuid();
        (await world.GrantAsync("owner", "pipelineProject", linkId,
            (world["placesBoth"].Id, PipelineRightsWorld.AllLinkActions, "allow"),
            (world["placesOne"].Id, PipelineRightsWorld.AllLinkActions, "allow"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        var runId = await world.BuildAsync(linkId);
        await world.GrantOnCaveAsync(secondCaveId, (world["placesOne"].Id, "read", "deny"));
        await PublishedAsync(linkId, caveId);

        // The fixture: before the binding, both are answered as the publisher they were made.
        (await AskAsync(world["placesOne"].Client, caveId, linkId)).ShouldBe(["yes", "yes", "yes", "ok", "ok"]);
        (await AskPublishingAsync(world["placesOne"].Client, linkId, ask: false)).ShouldBe(["ok", "ok", "ok"]);

        // The definition's second target bound to the second cave, through the route that binds.
        var bound = await world["owner"].Client.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{linkId}/targets/second/cave", new { caveId = secondCaveId });
        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());

        // The link, its builds and their files are closed to whoever cannot place the second cave,
        // whatever they hold on the link and on the first cave.
        var placesOne = world["placesOne"].Client;
        (await AskAsync(placesOne, caveId, linkId)).ShouldBe(["no", "404", "404", "404", "404"]);
        (await PipelineRightsWorld.VerdictAsync(await placesOne.GetAsync($"/api/v1/pipeline-runs/{runId}"))).ShouldBe("404");
        (await PipelineRightsWorld.VerdictAsync(await placesOne.GetAsync($"/api/v1/pipeline-runs/{runId}/artefacts"))).ShouldBe("404");
        (await PipelineRightsWorld.VerdictAsync(await placesOne.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{linkId}", PipelineRightsWorld.LinkBody(repository.Url, name: "Renamed")))).ShouldBe("404");
        (await AskPublishingAsync(placesOne, linkId)).ShouldBe(["404", "404", "404", "404"]);

        // And open to whoever places both.
        (await AskAsync(world["placesBoth"].Client, caveId, linkId)).ShouldBe(["yes", "yes", "yes", "ok", "ok"]);
        (await PipelineRightsWorld.VerdictAsync(await world["placesBoth"].Client.GetAsync($"/api/v1/pipeline-runs/{runId}"))).ShouldBe("ok");
    }

    [Fact]
    public async Task A_build_is_held_to_the_caves_it_was_planned_for_after_the_link_no_longer_covers_them()
    {
        await world.AddAsync("placesOne", GlobalRoles.Editor);
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var secondCaveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        (await world.GrantAsync("owner", "pipelineProject", linkId,
            (world["placesOne"].Id, PipelineRightsWorld.AllLinkActions, "allow"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        var runId = await world.BuildAsync(linkId);
        await world.GrantOnCaveAsync(secondCaveId, (world["placesOne"].Id, "read", "deny"));
        var client = world["placesOne"].Client;
        (await PipelineRightsWorld.VerdictAsync(await client.GetAsync($"/api/v1/pipeline-runs/{runId}"))).ShouldBe("ok");

        // The build says it was planned while the link also covered the second cave.
        await world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == runId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CoveredCaves, new[] { caveId, secondCaveId })));

        (await PipelineRightsWorld.VerdictAsync(await client.GetAsync($"/api/v1/pipeline-runs/{runId}"))).ShouldBe("404");
        (await PipelineRightsWorld.VerdictAsync(await client.GetAsync($"/api/v1/pipeline-runs/{runId}/artefacts"))).ShouldBe("404");
        // The link itself covers one cave and stays open.
        (await PipelineRightsWorld.VerdictAsync(await client.GetAsync($"/api/v1/pipeline-projects/{linkId}/runs"))).ShouldBe("ok");

        // A cave gone for good still holds the build: its position is still its position, and only a
        // full administrator is let past an id that names no cave.
        var goneId = Guid.CreateVersion7();
        await world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == runId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CoveredCaves, new[] { caveId, goneId })));
        (await PipelineRightsWorld.VerdictAsync(await client.GetAsync($"/api/v1/pipeline-runs/{runId}"))).ShouldBe("404");
        (await PipelineRightsWorld.VerdictAsync(await world["admin"].Client.GetAsync($"/api/v1/pipeline-runs/{runId}"))).ShouldBe("ok");
    }

    [Fact]
    public async Task A_release_of_sources_alone_needs_the_write_of_the_links_own_cave_it_is_filed_under()
    {
        await world.AddAsync("publishNoCaveWrite", GlobalRoles.Viewer);
        await world.AddAsync("publisher", GlobalRoles.Editor);
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, world.Repository().Url)).GetProperty("id").GetGuid();
        (await world.GrantAsync("owner", "pipelineProject", linkId,
            (world["publishNoCaveWrite"].Id, "read, share", "allow"),
            (world["publisher"].Id, "read, share", "allow"))).StatusCode.ShouldBe(HttpStatusCode.OK);

        // All a server without a compiler records: no output, no figure, no target.
        await world.DbAsync(async db =>
        {
            var release = await PublishingTestData.ReleaseAsync(
                db, world.Factory.Services.GetRequiredService<PipelineArtefactStore>(), linkId, [], [caveId]);
            release.ArchiveOnly = true;
            await db.SaveChangesAsync();
        });

        var refused = world["publishNoCaveWrite"].Client;
        (await PipelineRightsWorld.VerdictAsync(
            await refused.GetAsync($"/api/v1/pipeline-projects/{linkId}/releases/1/publish-preview"))).ShouldBe("cave");
        (await PipelineRightsWorld.VerdictAsync(
            await refused.PostAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/publications", new { release = 1 }))).ShouldBe("cave");
        (await world.DbAsync(db => db.PipelinePublications.AnyAsync(p => p.PipelineProjectId == linkId))).ShouldBeFalse();
        (await world.DbAsync(db => db.SurveyUploads.AnyAsync(u => u.CaveFeatureId == caveId))).ShouldBeFalse();

        // The fixture: an account that may change the cave is let through by the same calls.
        var publisher = world["publisher"].Client;
        (await PipelineRightsWorld.VerdictAsync(
            await publisher.GetAsync($"/api/v1/pipeline-projects/{linkId}/releases/1/publish-preview"))).ShouldBe("ok");
        (await PipelineRightsWorld.VerdictAsync(
            await publisher.PostAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/publications", new { release = 1 }))).ShouldBe("ok");
    }

    [Fact]
    public async Task No_seeded_rule_over_linked_repositories_carries_share()
    {
        // A club made, and so its rules: still nobody was given Publish by the installation itself.
        // What the installation seeds is a group's or a role's rule over a scope; a rule on one link
        // is somebody's grant, as the other tests of this class make.
        var seeded = await world.DbAsync(db => db.AccessEntries.AsNoTracking()
            .Where(e => e.Domain == AccessDomain.PipelineProjects && e.ScopeKind != AccessScopeKind.Object)
            .Select(e => e.Actions)
            .ToListAsync());

        seeded.ShouldNotBeEmpty();
        seeded.Count(actions => (actions & AccessAction.Share) != 0).ShouldBe(0);
    }

    /// <summary>
    /// A release of the link, published once by the owner's hand — written into the tables, as no
    /// job ran it — so that the publishing routes have a release and a publication to answer about.
    /// </summary>
    private Task PublishedAsync(Guid linkId, Guid caveId) => world.DbAsync(async db =>
    {
        var release = await PublishingTestData.ReleaseAsync(
            db,
            world.Factory.Services.GetRequiredService<PipelineArtefactStore>(),
            linkId,
            [new MadeUpOutput("main", "plan", "model", "invented plan"u8.ToArray())],
            [caveId]);
        await PublishingTestData.PublicationAsync(db, release, world["owner"].Id);
    });

    /// <summary>The verdicts of <see cref="PublishingColumns"/> for one client; the last left out unless <paramref name="ask"/>.</summary>
    private static async Task<string[]> AskPublishingAsync(HttpClient client, Guid linkId, bool ask = true)
    {
        var preview = await PipelineRightsWorld.VerdictAsync(
            await client.GetAsync($"/api/v1/pipeline-projects/{linkId}/releases/1/publish-preview"));
        var publications = await PipelineRightsWorld.VerdictAsync(await client.GetAsync($"/api/v1/pipeline-projects/{linkId}/publications"));
        var publication = await PipelineRightsWorld.VerdictAsync(await client.GetAsync($"/api/v1/pipeline-projects/{linkId}/publications/1"));
        if (!ask)
        {
            return [preview, publications, publication];
        }

        var publish = await PipelineRightsWorld.VerdictAsync(
            await client.PostAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/publications", new { release = 1 }));
        return [preview, publications, publication, publish];
    }

    /// <summary>The verdicts of <see cref="Columns"/> for one client.</summary>
    private async Task<string[]> AskAsync(HttpClient client, Guid caveId, Guid linkId)
    {
        var list = await client.GetAsync($"/api/v1/caves/{caveId}/pipeline-projects");
        string listed, publish, setAutoPublish;
        var verdict = await PipelineRightsWorld.VerdictAsync(list);
        if (verdict != "ok")
        {
            listed = publish = setAutoPublish = verdict;
        }
        else
        {
            var link = (await list.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
                .SingleOrDefault(l => l.GetProperty("id").GetGuid() == linkId);
            if (link.ValueKind == JsonValueKind.Undefined)
            {
                listed = "no";
                publish = setAutoPublish = "404";
            }
            else
            {
                listed = "yes";
                var can = link.GetProperty("can");
                publish = can.GetProperty("publish").GetBoolean() ? "yes" : "no";
                setAutoPublish = can.GetProperty("setAutoPublish").GetBoolean() ? "yes" : "no";
            }
        }

        var runs = await PipelineRightsWorld.VerdictAsync(await client.GetAsync($"/api/v1/pipeline-projects/{linkId}/runs"));
        var build = await PipelineRightsWorld.VerdictAsync(await client.PostAsync($"/api/v1/pipeline-projects/{linkId}/builds", null));
        return [listed, publish, setAutoPublish, runs, build];
    }
}
