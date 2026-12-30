// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// A linked repository that feeds several caves: one of its targets bound to a cave other than the
/// link's own. Binding asks Write on both caves and the new one placed exactly; whoever sees the link,
/// its builds, releases, publications, slots and files must place every cave it covers, and a build,
/// a release and a publication stay held to the caves they were made over after a target is unbound;
/// a binding counts until it is unbound, whatever the definition names; a bound cave in the bin is
/// left out of the link's floor and its target published nowhere, while a build planned meanwhile is
/// held to it; what was made over a cave purged since is shown to full administrators alone; such a
/// link's snapshot is archived under no cave, and the builds of its published releases are kept.
/// </summary>
/// <remarks>
/// Every account, cave and repository is invented. A negative row proves its fixture: an account
/// that places both caves is let through by the same call.
/// </remarks>
public sealed class PipelineSeveralCavesTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Second = "second";

    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    /// <summary>A definition of two targets, both from the repository's one configuration: a model, and a plan as a document.</summary>
    public static JsonObject TwoTargets() => new()
    {
        ["version"] = PipelineDefinition.CurrentVersion,
        ["kind"] = PipelineDefinition.TherionProjectKind,
        ["targets"] = new JsonArray(
            new JsonObject { ["id"] = "main", ["thconfig"] = "thconfig", ["outputs"] = new JsonArray("lox") },
            new JsonObject { ["id"] = Second, ["thconfig"] = "thconfig", ["outputs"] = new JsonArray("plan-pdf") }),
    };

    [Fact]
    public async Task Binding_asks_write_on_both_caves_and_the_new_cave_placed_and_unbinding_asks_the_same_of_the_cave_left()
    {
        var noOwnCaveWrite = await world.AddAsync("noOwnCaveWrite", GlobalRoles.Viewer);
        var cannotPlace = await world.AddAsync("cannotPlace", GlobalRoles.Editor);
        var noWriteOnB = await world.AddAsync("noWriteOnB", GlobalRoles.Editor);
        var (linkId, caveA, caveB) = await LinkOfTwoCavesAsync(bind: false);
        await world.GrantOnLinkAsync(linkId,
            (noOwnCaveWrite.Id, PipelineRightsWorld.AllLinkActions),
            (cannotPlace.Id, PipelineRightsWorld.AllLinkActions),
            (noWriteOnB.Id, PipelineRightsWorld.AllLinkActions));
        await world.GrantOnCaveAsync(caveB, (cannotPlace.Id, "read", "deny"), (noWriteOnB.Id, "write", "deny"));

        (await CodeOfAsync(await BindAsync(noOwnCaveWrite.Client, linkId, Second, caveB))).ShouldBe("403:pipeline_project.cave_write_required");
        (await CodeOfAsync(await BindAsync(cannotPlace.Client, linkId, Second, caveB))).ShouldBe("404:cave.not_found");
        (await CodeOfAsync(await BindAsync(noWriteOnB.Client, linkId, Second, caveB))).ShouldBe("403:pipeline_project.cave_write_required");
        (await CodeOfAsync(await BindAsync(world["owner"].Client, linkId, "nowhere", caveB))).ShouldBe("404:pipeline_target.not_found");
        (await CodeOfAsync(await BindAsync(world["owner"].Client, linkId, "Not A Name", caveB))).ShouldBe("400:validation.failed");
        using (var anonymous = world.Anonymous)
        {
            (await BindAsync(anonymous, linkId, Second, caveB)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        (await BindingsAsync(linkId)).ShouldBeEmpty();

        // The owner, who may change both caves, binds; the answer is the targets with the cave each feeds.
        var bound = await BindAsync(world["owner"].Client, linkId, Second, caveB);
        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
        var answer = await bound.Content.ReadFromJsonAsync<JsonElement>();
        answer.GetProperty("autoPublish").GetString().ShouldBe("unchanged");
        var second = TargetOf(answer.GetProperty("targets"), Second);
        second.GetProperty("caveId").GetGuid().ShouldBe(caveB);
        second.GetProperty("bound").GetBoolean().ShouldBeTrue();
        second.GetProperty("caveName").GetString().ShouldNotBeNullOrEmpty();
        TargetOf(answer.GetProperty("targets"), "main").GetProperty("caveId").GetGuid().ShouldBe(caveA);
        (await BindingsAsync(linkId)).ShouldBe([(Second, (Guid?)caveB)]);

        // A change of a link's definition, with its before and after, under the caller's name.
        var audit = (await world.DbAsync(db => db.AuditEntries.AsNoTracking()
                .Where(a => a.EntityType == nameof(PipelineProject) && a.EntityId == linkId.ToString())
                .Select(a => new { a.UserId, a.Changes })
                .ToListAsync()))
            .Where(a => a.Changes is not null && a.Changes.Contains("\"binding\"", StringComparison.Ordinal))
            .ToList();
        audit.Count.ShouldBe(1);
        audit[0].UserId.ShouldBe(world["owner"].Id);
        audit[0].Changes!.ShouldContain(caveB.ToString());

        // Leaving a cave asks of it what binding to it asked; whoever may not change it may not unbind.
        await world.GrantOnLinkAsync(linkId, (noWriteOnB.Id, PipelineRightsWorld.AllLinkActions));
        await world.GrantOnCaveAsync(caveB, (noWriteOnB.Id, "write", "deny"));
        (await CodeOfAsync(await UnbindAsync(noWriteOnB.Client, linkId, Second))).ShouldBe("403:pipeline_project.cave_write_required");
        var unbound = await UnbindAsync(world["owner"].Client, linkId, Second);
        unbound.StatusCode.ShouldBe(HttpStatusCode.OK, await unbound.Content.ReadAsStringAsync());
        TargetOf((await unbound.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("targets"), Second)
            .GetProperty("caveId").GetGuid().ShouldBe(caveA);
        (await BindingsAsync(linkId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_person_who_cannot_place_the_second_cave_is_refused_on_every_route_of_the_slice_and_told_nothing()
    {
        var placesOne = await world.AddAsync("placesOne", GlobalRoles.Editor);
        var placesBoth = await world.AddAsync("placesBoth", GlobalRoles.Editor);
        var (linkId, caveA, caveB) = await LinkOfTwoCavesAsync(bind: true);
        await world.GrantOnLinkAsync(linkId,
            (placesOne.Id, PipelineRightsWorld.AllLinkActions),
            (placesBoth.Id, PipelineRightsWorld.AllLinkActions));
        await world.GrantOnCaveAsync(caveB, (placesOne.Id, "read", "deny"));
        var built = await BuiltAsync(linkId);
        var evidence = await world.DbAsync(async db =>
        {
            var publication = await PublishingTestData.PublicationAsync(db, built.Release, world["owner"].Id);
            await PublishingTestData.SlotAsync(
                db, linkId, caveB, Second, "plan-pdf", PipelineSlotRole.Document, null, built.Release, publication);
            // A name and a session of the second cave's survey, so the data routes that act on a
            // row are tried on one that exists.
            var found = await DataOutTestData.EvidenceAsync(db, publication, Second, world["owner"].Id);
            var station = new PipelineStationBinding
            {
                PipelineProjectId = linkId, TargetId = Second, Kind = PipelineStationKind.Entrance, StationName = "ent.1", Present = true,
            };
            db.PipelineStationBindings.Add(station);

            // Scans of the cave everybody here places: one named for a target of the build, one that can be.
            var scan = await ScanRows.AddAsync(db, caveA, world["owner"].Id);
            var other = await ScanRows.AddAsync(db, caveA, world["owner"].Id);
            var named = new PipelineProjectScan { PipelineProjectId = linkId, Name = "named", CaveSurveyId = scan.SurveyId, TargetId = "main" };
            db.PipelineProjectScans.Add(named);
            await db.SaveChangesAsync();
            return (Evidence: found, StationId: station.Id, Scans: new NamedScans(named.Id, scan.ModelId, other.SurveyId));
        });

        var routes = RouteTable(linkId, caveB, built, placesBoth.Id, evidence.Evidence, evidence.StationId, evidence.Scans);
        AssertTheTableCoversTheSlice(routes);

        var refused = new List<string>();
        foreach (var route in routes)
        {
            var verdict = await PipelineRightsWorld.VerdictAsync(await SendAsync(placesOne.Client, route));
            if (verdict != "404")
            {
                refused.Add($"{route.Method} {route.Pattern}: answered {verdict}");
            }
        }

        refused.ShouldBeEmpty(string.Join("\n", refused));

        // The list of the cave they place answers, without the link.
        (await LinkIdsAsync(placesOne.Client, caveA)).ShouldNotContain(linkId);

        // Nor are they told of it: the notices' audience asks the same floor.
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var audience = scope.ServiceProvider.GetRequiredService<PipelineAudience>();
            var db = scope.ServiceProvider.GetRequiredService<Infrastructure.Persistence.SilexGisDbContext>();
            var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == linkId);
            var cave = await db.Features.AsNoTracking().SingleAsync(f => f.Id == caveA);
            (await audience.MayBeToldAsync(placesOne.Id, project, cave, CancellationToken.None)).ShouldBeNull();
            (await audience.MayBeToldAsync(placesBoth.Id, project, cave, CancellationToken.None)).ShouldNotBeNull();
        }

        // The fixture: whoever places both is let through every reading route of the same table.
        var closed = new List<string>();
        foreach (var route in routes.Where(r => r.Method == "GET"))
        {
            var verdict = await PipelineRightsWorld.VerdictAsync(await SendAsync(placesBoth.Client, route));
            if (verdict is "404" or "403")
            {
                closed.Add($"{route.Method} {route.Pattern}: answered {verdict}");
            }
        }

        closed.ShouldBeEmpty(string.Join("\n", closed));
        (await LinkIdsAsync(placesBoth.Client, caveA)).ShouldContain(linkId);
    }

    [Fact]
    public async Task An_old_build_release_and_publication_stay_closed_after_unbinding_and_after_the_recording_build_is_dropped()
    {
        var placesOne = await world.AddAsync("placesOne", GlobalRoles.Editor);
        var placesBoth = await world.AddAsync("placesBoth", GlobalRoles.Editor);
        var (linkId, _, caveB) = await LinkOfTwoCavesAsync(bind: true);
        await world.GrantOnLinkAsync(linkId,
            (placesOne.Id, PipelineRightsWorld.AllLinkActions),
            (placesBoth.Id, PipelineRightsWorld.AllLinkActions));
        await world.GrantOnCaveAsync(caveB, (placesOne.Id, "read", "deny"));
        var built = await BuiltAsync(linkId);
        built.Run.CoveredCaves.ShouldNotBeNull().ShouldContain(caveB);
        built.Release.CoveredCaves.ShouldContain(caveB);
        await world.DbAsync(db => PublishingTestData.PublicationAsync(db, built.Release, world["owner"].Id));

        (await UnbindAsync(world["owner"].Client, linkId, Second)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The link covers one cave now and opens; what was made while it covered two does not.
        var one = placesOne.Client;
        (await VerdictAsync(one, $"/api/v1/pipeline-projects/{linkId}/runs")).ShouldBe("ok");
        (await VerdictAsync(one, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("404");
        (await VerdictAsync(one, $"/api/v1/pipeline-runs/{built.Run.Id}/artefacts")).ShouldBe("404");
        await ReleaseAndPublicationClosedAsync(one, linkId);

        // Open to whoever places both.
        (await VerdictAsync(placesBoth.Client, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("ok");
        (await VerdictAsync(placesBoth.Client, $"/api/v1/pipeline-projects/{linkId}/releases/1")).ShouldBe("ok");
        (await VerdictAsync(placesBoth.Client, $"/api/v1/pipeline-projects/{linkId}/publications/1")).ShouldBe("ok");
        (await ListedNumbersAsync(placesBoth.Client, $"/api/v1/pipeline-projects/{linkId}/publications")).ShouldBe([1]);

        // The build that recorded them dropped: the release and the publication are held to their own rows.
        await world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == built.Run.Id).ExecuteDeleteAsync());
        await ReleaseAndPublicationClosedAsync(one, linkId);
        (await VerdictAsync(placesBoth.Client, $"/api/v1/pipeline-projects/{linkId}/releases/1")).ShouldBe("ok");
    }

    [Fact]
    public async Task The_page_of_the_bound_cave_lists_the_link_to_whoever_places_every_cave_it_covers()
    {
        var placesBoth = await world.AddAsync("placesBoth", GlobalRoles.Editor);
        var placesOnlyB = await world.AddAsync("placesOnlyB", GlobalRoles.Editor);
        var (linkId, caveA, caveB) = await LinkOfTwoCavesAsync(bind: true);
        await world.GrantOnLinkAsync(linkId,
            (placesBoth.Id, PipelineRightsWorld.AllLinkActions),
            (placesOnlyB.Id, PipelineRightsWorld.AllLinkActions));
        await world.GrantOnCaveAsync(caveA, (placesOnlyB.Id, "read", "deny"));

        var listed = (await placesBoth.Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveB}/pipeline-projects")).EnumerateArray()
            .Single(l => l.GetProperty("id").GetGuid() == linkId);
        listed.GetProperty("caveId").GetGuid().ShouldBe(caveA, "the link is the other cave's: its page is where it is edited");
        listed.GetProperty("caveName").GetString().ShouldNotBeNullOrEmpty();
        TargetOf(listed.GetProperty("targets"), Second).GetProperty("caveId").GetGuid().ShouldBe(caveB);
        listed.GetProperty("can").GetProperty("editSource").GetBoolean().ShouldBeTrue();

        // Who places the bound cave and not the link's own is not shown the link at all.
        (await LinkIdsAsync(placesOnlyB.Client, caveB)).ShouldNotContain(linkId);
        (await LinkIdsAsync(placesBoth.Client, caveA)).ShouldContain(linkId);
    }

    [Fact]
    public async Task A_bound_cave_in_the_bin_is_left_out_of_the_floor_and_its_target_published_nowhere_until_it_is_restored()
    {
        var placesA = await world.AddAsync("placesA", GlobalRoles.Editor);
        var publisher = await world.AddAsync("publisher", GlobalRoles.Editor);
        var (linkId, caveA, caveB) = await LinkOfTwoCavesAsync(bind: true);
        await world.GrantOnLinkAsync(linkId,
            (placesA.Id, PipelineRightsWorld.AllLinkActions),
            (publisher.Id, "read, write, share"));
        await world.GrantOnCaveAsync(caveB, (placesA.Id, "read", "deny"));
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-projects/{linkId}/runs")).ShouldBe("404");

        (await world["owner"].Client.DeleteAsync($"/api/v1/caves/{caveB}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Out of the floor for everybody who places the others, the owner included.
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-projects/{linkId}/runs")).ShouldBe("ok");
        (await VerdictAsync(world["owner"].Client, $"/api/v1/pipeline-projects/{linkId}/runs")).ShouldBe("ok");
        (await LinkIdsAsync(placesA.Client, caveA)).ShouldContain(linkId);
        var second = TargetOf(await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/targets"), Second);
        second.GetProperty("boundCaveGone").GetBoolean().ShouldBeTrue();
        second.GetProperty("caveId").ValueKind.ShouldBe(JsonValueKind.Null);
        second.GetProperty("caveName").ValueKind.ShouldBe(JsonValueKind.Null);

        // A release built meanwhile publishes its other target and withholds this one as unbound.
        await world.DbAsync(async db => await PublishingTestData.ReleaseAsync(
            db,
            world.Factory.Services.GetRequiredService<PipelineArtefactStore>(),
            linkId,
            [
                new MadeUpOutput("main", "notes", "document", "invented notes"u8.ToArray()),
                new MadeUpOutput(Second, "plan-pdf", "document", "invented plan"u8.ToArray()),
            ],
            [caveA]));
        var preview = await publisher.Client.GetAsync($"/api/v1/pipeline-projects/{linkId}/releases/1/publish-preview");
        preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        var actions = (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("actions").EnumerateArray().ToList();
        actions.Single(a => a.GetProperty("targetId").GetString() == Second).GetProperty("code").GetString()
            .ShouldBe(PublishCodes.TargetUnbound);
        actions.Single(a => a.GetProperty("targetId").GetString() == "main").GetProperty("outcome").GetString().ShouldBe("create");

        // Restored, the binding is back as it was, and so is the floor.
        (await world["owner"].Client.PostAsync($"/api/v1/features/{caveB}/restore", null)).IsSuccessStatusCode.ShouldBeTrue();
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-projects/{linkId}/runs")).ShouldBe("404");
        TargetOf(await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/targets"), Second)
            .GetProperty("caveId").GetGuid().ShouldBe(caveB);

        // Purged for good, the binding loses its cave and nobody is held to it. The purge takes the
        // cave's own rules with it first, as the purge does.
        await world.DbAsync(db => db.Database.ExecuteSqlRawAsync(
            "DELETE FROM access_entries WHERE scope_feature_id = {0}; DELETE FROM features WHERE id = {0}", caveB));
        (await BindingsAsync(linkId)).ShouldBe([(Second, (Guid?)null)]);
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-projects/{linkId}/runs")).ShouldBe("ok");

        // The link's own cave in the bin closes the link, as it always did.
        (await world["owner"].Client.DeleteAsync($"/api/v1/caves/{caveA}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await VerdictAsync(world["owner"].Client, $"/api/v1/pipeline-projects/{linkId}/runs")).ShouldBe("404");
    }

    [Fact]
    public async Task A_build_made_over_a_cave_purged_since_is_shown_to_full_administrators_alone_and_one_in_the_bin_is_shown_to_nobody()
    {
        var placesA = await world.AddAsync("placesA", GlobalRoles.Editor);
        var (linkId, _, caveB) = await LinkOfTwoCavesAsync(bind: true);
        await world.GrantOnLinkAsync(linkId, (placesA.Id, PipelineRightsWorld.AllLinkActions));
        var built = await BuiltAsync(linkId);
        (await UnbindAsync(world["owner"].Client, linkId, Second)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("ok");

        // In the bin, the cave is still a cave and nobody places it: the build is closed until it comes back.
        (await world["owner"].Client.DeleteAsync($"/api/v1/caves/{caveB}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("404");
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-projects/{linkId}/releases/1")).ShouldBe("404");
        (await VerdictAsync(world["admin"].Client, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("404");

        // Purged for good, the real cave and its position are still where they were: what was made
        // over it opens to nobody who places the others, and to full administrators, who place every cave.
        await PurgeAsync(caveB);
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("404");
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-runs/{built.Run.Id}/artefacts")).ShouldBe("404");
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-projects/{linkId}/releases/1")).ShouldBe("404");
        (await RunIdsAsync(placesA.Client, linkId)).ShouldNotContain(built.Run.Id);
        (await ListedNumbersAsync(placesA.Client, $"/api/v1/pipeline-projects/{linkId}/releases")).ShouldBeEmpty();
        var admin = world["admin"].Client;
        (await VerdictAsync(admin, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("ok");
        (await VerdictAsync(admin, $"/api/v1/pipeline-projects/{linkId}/releases/1")).ShouldBe("ok");
        (await RunIdsAsync(admin, linkId)).ShouldContain(built.Run.Id);
    }

    [Fact]
    public async Task A_cave_purged_while_bound_holds_the_builds_made_since_to_full_administrators_until_its_target_is_unbound()
    {
        var placesA = await world.AddAsync("placesA", GlobalRoles.Editor);
        var (linkId, caveA, caveB) = await LinkOfTwoCavesAsync(bind: true);
        await world.GrantOnLinkAsync(linkId, (placesA.Id, PipelineRightsWorld.AllLinkActions));
        await PurgeAsync(caveB);
        (await BindingsAsync(linkId)).ShouldBe([(Second, (Guid?)null)]);

        // The link stays open: a purged cave closes it to nobody, as one in the bin does not.
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-projects/{linkId}/runs")).ShouldBe("ok");

        // A build still compiles the purged cave's survey and keeps the repository's snapshot: it is
        // held to the cave that is gone, and shown to full administrators alone.
        var built = await BuiltAsync(linkId);
        built.Run.CoveredCaves.ShouldNotBeNull().ShouldContain(Guid.Empty);
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("404");
        (await VerdictAsync(world["admin"].Client, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("ok");

        // The link's own cave files no compile of the target that was bound to the purged cave.
        var publication = await world.DbAsync(db => PublishingTestData.PublicationAsync(db, built.Release, world["owner"].Id));
        var own = await MakeVersionAsync(linkId, built.Release.Id, publication.Id, null, caveA);
        (await CompiledConfigsOfAsync(own.Version.Id)).ShouldBe(1, "only the link's own target feeds its own cave");

        // Unbound, the target feeds the link's own cave again and the builds made from then on open.
        (await UnbindAsync(world["owner"].Client, linkId, Second)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var next = await world.BuildAsync(linkId);
        await world.RunBuildAsync(next);
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-runs/{next}")).ShouldBe("ok");
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("404");
    }

    [Fact]
    public async Task A_build_planned_while_a_bound_cave_is_in_the_bin_is_held_to_that_cave()
    {
        var placesA = await world.AddAsync("placesA", GlobalRoles.Editor);
        var placesBoth = await world.AddAsync("placesBoth", GlobalRoles.Editor);
        var (linkId, _, caveB) = await LinkOfTwoCavesAsync(bind: true);
        await world.GrantOnLinkAsync(linkId,
            (placesA.Id, PipelineRightsWorld.AllLinkActions),
            (placesBoth.Id, PipelineRightsWorld.AllLinkActions));
        await world.GrantOnCaveAsync(caveB, (placesA.Id, "read", "deny"));
        (await world["owner"].Client.DeleteAsync($"/api/v1/caves/{caveB}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-projects/{linkId}/runs")).ShouldBe("ok", "the link stays open");

        // The planner does not know caves: the build compiles the binned cave's target and keeps the
        // repository's snapshot, so it and its release are held to that cave.
        var built = await BuiltAsync(linkId);
        built.Run.CoveredCaves.ShouldNotBeNull().ShouldContain(caveB);
        built.Release.CoveredCaves.ShouldContain(caveB);

        // Nobody places a cave in the bin: closed to everybody until it is restored.
        var p = $"/api/v1/pipeline-projects/{linkId}";
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("404");
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-runs/{built.Run.Id}/artefacts")).ShouldBe("404");
        (await VerdictAsync(placesA.Client, p + "/releases/1")).ShouldBe("404");
        (await VerdictAsync(placesA.Client, p + "/latest/lox?stage=preview")).ShouldBe("404");
        (await RunIdsAsync(placesA.Client, linkId)).ShouldNotContain(built.Run.Id);
        (await VerdictAsync(world["owner"].Client, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("404");

        // Restored, it opens to whoever places both caves — and after an unbind still only to them.
        (await world["owner"].Client.PostAsync($"/api/v1/features/{caveB}/restore", null)).IsSuccessStatusCode.ShouldBeTrue();
        (await VerdictAsync(placesBoth.Client, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("ok");
        (await UnbindAsync(world["owner"].Client, linkId, Second)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await VerdictAsync(placesA.Client, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("404");
    }

    [Fact]
    public async Task An_old_build_is_absent_from_the_builds_list_after_unbinding()
    {
        var placesOne = await world.AddAsync("placesOne", GlobalRoles.Editor);
        var placesBoth = await world.AddAsync("placesBoth", GlobalRoles.Editor);
        var (linkId, _, caveB) = await LinkOfTwoCavesAsync(bind: true);
        await world.GrantOnLinkAsync(linkId,
            (placesOne.Id, PipelineRightsWorld.AllLinkActions),
            (placesBoth.Id, PipelineRightsWorld.AllLinkActions));
        await world.GrantOnCaveAsync(caveB, (placesOne.Id, "read", "deny"));
        var old = await BuiltAsync(linkId);
        (await UnbindAsync(world["owner"].Client, linkId, Second)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var newer = await world.BuildAsync(linkId);
        await world.RunBuildAsync(newer);

        (await RunIdsAsync(placesOne.Client, linkId)).ShouldBe([newer]);
        (await RunIdsAsync(placesBoth.Client, linkId)).ShouldBe([newer, old.Run.Id]);

        // The page is taken after leaving out: the newest build the caller may open fills a page of one.
        (await RunIdsAsync(placesOne.Client, linkId, limit: 1)).ShouldBe([newer]);
    }

    [Fact]
    public async Task Binding_a_target_to_another_cave_retires_its_slots_and_leaves_the_others()
    {
        var (linkId, caveA, caveB) = await LinkOfTwoCavesAsync(bind: false);
        var (kept, retired) = await world.DbAsync(async db => (
            await PublishingTestData.SlotAsync(db, linkId, caveA, "main", "lox", PipelineSlotRole.Model, null),
            await PublishingTestData.SlotAsync(db, linkId, caveA, Second, "plan-pdf", PipelineSlotRole.Document, null)));

        (await BindAsync(world["owner"].Client, linkId, Second, caveB)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var slots = await world.DbAsync(db => db.PipelineSlots.AsNoTracking().Where(s => s.PipelineProjectId == linkId).ToListAsync());
        slots.Single(s => s.Id == kept.Id).RetiredAt.ShouldBeNull();
        slots.Single(s => s.Id == retired.Id).RetiredAt.ShouldNotBeNull();

        // Bound again to the same cave, nothing changes: the binding was already that.
        var before = await BindingsAsync(linkId);
        (await BindAsync(world["owner"].Client, linkId, Second, caveB)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await BindingsAsync(linkId)).ShouldBe(before);
    }

    [Fact]
    public async Task A_binding_kept_for_a_target_the_definition_no_longer_names_holds_the_link_to_its_cave_until_it_is_unbound()
    {
        var placesOne = await world.AddAsync("placesOne", GlobalRoles.Editor);
        var publisher = await world.AddAsync("publisher", GlobalRoles.Editor);
        var (linkId, caveA, caveB) = await LinkOfTwoCavesAsync(bind: true);
        await world.GrantOnLinkAsync(linkId,
            (placesOne.Id, PipelineRightsWorld.AllLinkActions),
            (publisher.Id, "read, write, share"));
        await world.GrantOnCaveAsync(caveB, (placesOne.Id, "read", "deny"));
        var url = await RepositoryOfAsync(linkId);
        (await VerdictAsync(placesOne.Client, $"/api/v1/pipeline-projects/{linkId}/runs")).ShouldBe("404");

        var oneTarget = TwoTargets();
        ((JsonArray)oneTarget["targets"]!).RemoveAt(1);
        (await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}", PipelineRightsWorld.LinkBody(url, definition: oneTarget)))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // The repository still holds the cave's survey whatever the definition names: the link stays
        // closed, and a build of the shorter definition is held to the cave too.
        (await VerdictAsync(placesOne.Client, $"/api/v1/pipeline-projects/{linkId}/runs")).ShouldBe("404");
        (await BindingsAsync(linkId)).ShouldBe([(Second, (Guid?)caveB)], "the binding is kept for the target's return");
        var built = await BuiltAsync(linkId);
        built.Run.CoveredCaves.ShouldNotBeNull().ShouldContain(caveB);

        // It publishes nothing: a release that still has the target withholds it as unbound.
        await world.DbAsync(async db => await PublishingTestData.ReleaseAsync(
            db,
            world.Factory.Services.GetRequiredService<PipelineArtefactStore>(),
            linkId,
            [
                new MadeUpOutput("main", "notes", "document", "invented notes"u8.ToArray()),
                new MadeUpOutput(Second, "plan-pdf", "document", "invented plan"u8.ToArray()),
            ],
            [caveA, caveB]));
        var actions = await ActionsOfAsync(publisher.Client, linkId, 2, ["main", Second]);
        actions[Second].Code.ShouldBe(PublishCodes.TargetUnbound);
        TargetOf(await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/targets"), Second)
            .GetProperty("caveId").ValueKind.ShouldBe(JsonValueKind.Null);

        // Unbinding takes it back although the definition does not name the target, and the link opens;
        // the build made while it stood does not.
        var unbound = await UnbindAsync(world["owner"].Client, linkId, Second);
        unbound.StatusCode.ShouldBe(HttpStatusCode.OK, await unbound.Content.ReadAsStringAsync());
        (await BindingsAsync(linkId)).ShouldBeEmpty();
        (await VerdictAsync(placesOne.Client, $"/api/v1/pipeline-projects/{linkId}/runs")).ShouldBe("ok");
        (await VerdictAsync(placesOne.Client, $"/api/v1/pipeline-runs/{built.Run.Id}")).ShouldBe("404");

        // A target named by neither the definition nor a binding is still not found.
        (await CodeOfAsync(await UnbindAsync(world["owner"].Client, linkId, Second))).ShouldBe("404:pipeline_target.not_found");
        (await CodeOfAsync(await BindAsync(world["owner"].Client, linkId, Second, caveB))).ShouldBe("404:pipeline_target.not_found");
    }

    [Fact]
    public async Task A_link_of_several_caves_files_its_survey_versions_per_cave_and_archives_its_snapshot_under_none()
    {
        var (linkId, caveA, caveB) = await LinkOfTwoCavesAsync(bind: true);
        var built = await BuiltAsync(linkId);
        var several = await world.DbAsync(db => PublishingTestData.PublicationAsync(db, built.Release, world["owner"].Id));

        var made = await MakeVersionAsync(linkId, built.Release.Id, several.Id, Second, caveB);
        made.Version.CaveFeatureId.ShouldBe(caveB);
        made.Survey.ExternalKey.ShouldBe($"repository-{linkId:N}-{Second}");
        (await world.DbAsync(db => db.PipelineProjectTargets.AsNoTracking()
            .SingleAsync(t => t.PipelineProjectId == linkId && t.TargetId == Second))).CaveSurveyId.ShouldBe(made.Survey.Id);
        (await SnapshotsOfAsync(made.Version.Id)).ShouldBe(0);
        var ofOwnCave = await MakeVersionAsync(linkId, built.Release.Id, several.Id, "main", caveA);
        (await SnapshotsOfAsync(ofOwnCave.Version.Id)).ShouldBe(0, "the link's own cave gets no snapshot either while the link feeds two");

        // The fixture: a link of one cave archives it.
        var (alone, aloneCave, _) = await LinkOfTwoCavesAsync(bind: false);
        var aloneBuilt = await BuiltAsync(alone);
        var alonePublication = await world.DbAsync(db => PublishingTestData.PublicationAsync(db, aloneBuilt.Release, world["owner"].Id));
        var archived = await MakeVersionAsync(alone, aloneBuilt.Release.Id, alonePublication.Id, "main", aloneCave);
        (await SnapshotsOfAsync(archived.Version.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task The_builds_of_every_published_release_of_a_link_of_several_caves_are_kept()
    {
        var (linkId, caveA, caveB) = await LinkOfTwoCavesAsync(bind: false);
        var store = world.Factory.Services.GetRequiredService<PipelineArtefactStore>();
        var (several, single) = await world.DbAsync(async db =>
        {
            async Task<Guid> PublishedAndOvertakenAsync(Guid[] covered, string seed)
            {
                var release = await PublishingTestData.ReleaseAsync(
                    db, store, linkId, [new MadeUpOutput("main", "lox", "none", System.Text.Encoding.UTF8.GetBytes(seed))], covered);
                var run = await ReleaseBuildTestData.BuildOfAsync(db, release);
                await PublishingTestData.PublicationAsync(db, release, world["owner"].Id);
                return run.Id;
            }

            var a = await PublishedAndOvertakenAsync([caveA, caveB], "several");
            var b = await PublishedAndOvertakenAsync([caveA], "single");

            // A newer release, published for every target, takes Live from both.
            var newest = await PublishingTestData.ReleaseAsync(
                db, store, linkId, [new MadeUpOutput("main", "lox", "none", "newest"u8.ToArray())], [caveA]);
            await ReleaseBuildTestData.BuildOfAsync(db, newest);
            await PublishingTestData.PublicationAsync(db, newest, world["owner"].Id);
            return (a, b);
        });

        var offered = await world.DbAsync(db => PipelineStoreSql.DroppableRunsAsync(db, linkId, 1, 100, CancellationToken.None));
        offered.ShouldContain(single, "a published release of one cave has its snapshot under the cave: its build may go");
        offered.ShouldNotContain(several, "a published release of two caves has its snapshot only in the build store");
    }

    [Fact]
    public async Task The_publish_plan_across_caves_refuses_two_targets_asking_one_cave_for_the_same_thing_only_when_they_share_it()
    {
        var publisher = await world.AddAsync("publisher", GlobalRoles.Editor);
        var (linkId, caveA, caveB) = await LinkOfTwoCavesAsync(bind: false);
        await world.GrantOnLinkAsync(linkId, (publisher.Id, "read, write, share"));
        var store = world.Factory.Services.GetRequiredService<PipelineArtefactStore>();
        await world.DbAsync(async db =>
        {
            var release = await PublishingTestData.ReleaseAsync(
                db,
                store,
                linkId,
                [
                    new MadeUpOutput("main", "lox", "model", "invented main"u8.ToArray(), "main.lox", Current: true),
                    new MadeUpOutput(Second, "lox", "model", "invented second"u8.ToArray(), "second.lox", Current: true),
                ],
                [caveA]);
            await db.PipelineReleases.Where(r => r.Id == release.Id).ExecuteUpdateAsync(s => s.SetProperty(
                r => r.Figures,
                """{"main":{"lengthM":10.5,"depthM":2.5,"georeferenced":true,"caveRecord":{"length":"update"}},"second":{"lengthM":20.5,"depthM":3.5,"georeferenced":true,"caveRecord":{"length":"update"}}}"""));
        });

        // One cave fed by both: each asks to be its current model and to write its length.
        (await RefusalOfAsync(publisher.Client, linkId, ["main", Second])).ShouldBe(PublishCodes.CurrentTwice);
        (await RefusalOfAsync(publisher.Client, linkId, ["main"])).ShouldBeNull();

        // Bound apart, each asks its own cave: nothing is asked twice.
        (await BindAsync(world["owner"].Client, linkId, Second, caveB)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RefusalOfAsync(publisher.Client, linkId, ["main", Second])).ShouldBeNull();

        // Only the record asked twice: the record's own refusal.
        await world.DbAsync(db => db.PipelineReleaseOutputs.Where(o => o.TargetId == Second)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Publish, """{"to":"model","title":"lox","current":false}""")));
        (await UnbindAsync(world["owner"].Client, linkId, Second)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RefusalOfAsync(publisher.Client, linkId, ["main", Second])).ShouldBe(PublishCodes.CaveRecordTwice);
    }

    [Fact]
    public async Task Binding_under_automatic_publishing_is_a_change_of_the_definition()
    {
        var bogdan = await world.AddAsync("bogdan", GlobalRoles.Editor);
        var carmen = await world.AddAsync("carmen", GlobalRoles.Editor);
        var (linkId, _, caveB) = await LinkOfTwoCavesAsync(bind: false);
        await world.GrantOnLinkAsync(linkId,
            (world["owner"].Id, "read, share"),
            (bogdan.Id, PipelineRightsWorld.AllLinkActions.Replace(", share", "", StringComparison.Ordinal)),
            (carmen.Id, PipelineRightsWorld.AllLinkActions));
        await AutomaticAsOwnerAsync(linkId);

        // The publisher binding changes nothing of who publishes.
        var bound = await BindAsync(world["owner"].Client, linkId, Second, caveB);
        (await bound.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoPublish").GetString().ShouldBe("unchanged");
        (await LinkRowAsync(linkId)).AutoPublishBy.ShouldBe(world["owner"].Id);

        // Another publisher who may change every cave takes the name, agreeing to nothing yet.
        var unbound = await UnbindAsync(carmen.Client, linkId, Second);
        (await unbound.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoPublish").GetString().ShouldBe("takenOver");
        var taken = await LinkRowAsync(linkId);
        taken.AutoPublishBy.ShouldBe(carmen.Id);
        taken.AutoPublishPowers.ShouldBeEmpty();

        // Somebody who may not publish switches it off.
        var switched = await BindAsync(bogdan.Client, linkId, Second, caveB);
        switched.StatusCode.ShouldBe(HttpStatusCode.OK, await switched.Content.ReadAsStringAsync());
        (await switched.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoPublish").GetString().ShouldBe("switchedOff");
        var off = await LinkRowAsync(linkId);
        off.PublishMode.ShouldBe(PipelinePublishMode.Manual);
        off.AutoPublishBy.ShouldBeNull();
    }

    [Fact]
    public async Task Binding_waits_while_a_publication_of_the_link_applies()
    {
        var (linkId, _, caveB) = await LinkOfTwoCavesAsync(bind: false);
        var store = world.Factory.Services.GetRequiredService<PipelineArtefactStore>();
        await world.DbAsync(async db =>
        {
            var release = await PublishingTestData.ReleaseAsync(
                db, store, linkId, [new MadeUpOutput("main", "lox", "none", "invented"u8.ToArray())], []);
            await PublishingTestData.PublicationAsync(db, release, world["owner"].Id, status: PipelinePublicationStatus.Applying);
        });

        (await CodeOfAsync(await BindAsync(world["owner"].Client, linkId, Second, caveB))).ShouldBe("409:pipeline_publish.in_progress");
        (await BindingsAsync(linkId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task What_a_publisher_may_create_is_decided_by_each_targets_own_cave_in_whatever_order_the_targets_are_asked()
    {
        // A member of the club of cave A, who may create documents through it and not across the
        // installation, and who may write cave B, which belongs to no club.
        var publisher = await world.AddAsync("publisher", GlobalRoles.Viewer);
        await world.EnrolAsync("publisher");
        var repository = world.Repository();
        var caveA = await world.CreateCaveAsync();
        var caveB = await world.CreateCaveAsync(inClub: false);
        var linkId = (await world.LinkAsync(caveA, repository.Url, definition: TwoTargets())).GetProperty("id").GetGuid();
        (await BindAsync(world["owner"].Client, linkId, Second, caveB)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await world.GrantOnLinkAsync(linkId, (publisher.Id, "read, write, share"));
        await world.GrantOnCaveAsync(caveA, (publisher.Id, "read, write", "allow"));
        await world.GrantOnCaveAsync(caveB, (publisher.Id, "read, write", "allow"));
        await world.DbAsync(async db => await PublishingTestData.ReleaseAsync(
            db,
            world.Factory.Services.GetRequiredService<PipelineArtefactStore>(),
            linkId,
            [
                new MadeUpOutput("main", "notes", "document", "invented notes"u8.ToArray()),
                new MadeUpOutput(Second, "plan-pdf", "document", "invented plan"u8.ToArray()),
            ],
            [caveA, caveB]));

        foreach (var order in new[] { new[] { "main", Second }, new[] { Second, "main" } })
        {
            var actions = await ActionsOfAsync(publisher.Client, linkId, 1, order);
            actions["main"].Outcome.ShouldBe("create", string.Join(",", order));
            actions[Second].Code.ShouldBe(PublishCodes.CreateForbidden, string.Join(",", order));
        }
    }

    [Fact]
    public async Task A_version_filed_under_a_bound_cave_never_holds_the_snapshot_whatever_its_two_rows_say()
    {
        var (linkId, caveA, caveB) = await LinkOfTwoCavesAsync(bind: true);
        var built = await BuiltAsync(linkId);

        // A release and a publication whose lists name the link's own cave alone — as when a binding
        // is committed between the two — still file no snapshot under the bound cave.
        var (narrow, publication) = await world.DbAsync(async db =>
        {
            var release = await PublishingTestData.ReleaseAsync(
                db,
                world.Factory.Services.GetRequiredService<PipelineArtefactStore>(),
                linkId,
                [new MadeUpOutput(Second, "plan-pdf", "document", "invented plan"u8.ToArray())],
                [caveA],
                runId: built.Run.Id);
            return (release, await PublishingTestData.PublicationAsync(db, release, world["owner"].Id));
        });
        var made = await MakeVersionAsync(linkId, narrow.Id, publication.Id, Second, caveB);
        (await SnapshotsOfAsync(made.Version.Id)).ShouldBe(0);
    }

    [Fact]
    public async Task What_a_link_says_of_its_releases_and_publications_names_only_those_the_caller_may_open()
    {
        var placesOne = await world.AddAsync("placesOne", GlobalRoles.Editor);
        var placesBoth = await world.AddAsync("placesBoth", GlobalRoles.Editor);
        var (linkId, caveA, caveB) = await LinkOfTwoCavesAsync(bind: true);
        await world.GrantOnLinkAsync(linkId,
            (placesOne.Id, PipelineRightsWorld.AllLinkActions),
            (placesBoth.Id, PipelineRightsWorld.AllLinkActions));
        await world.GrantOnCaveAsync(caveB, (placesOne.Id, "read", "deny"));
        var built = await BuiltAsync(linkId);
        await world.DbAsync(db => PublishingTestData.PublicationAsync(db, built.Release, world["owner"].Id));
        (await UnbindAsync(world["owner"].Client, linkId, Second)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Release 1 and its publication were made over both caves: the link's answer and its targets
        // name neither to whoever places one.
        var one = await LinkOnCaveAsync(placesOne.Client, caveA, linkId);
        one.GetProperty("newestRelease").ValueKind.ShouldBe(JsonValueKind.Null);
        one.GetProperty("live").ValueKind.ShouldBe(JsonValueKind.Null);
        foreach (var target in one.GetProperty("targets").EnumerateArray())
        {
            target.GetProperty("liveReleaseNumber").ValueKind.ShouldBe(JsonValueKind.Null);
        }

        var targets = await placesOne.Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/targets");
        TargetOf(targets, "main").GetProperty("liveReleaseNumber").ValueKind.ShouldBe(JsonValueKind.Null);
        var both = await LinkOnCaveAsync(placesBoth.Client, caveA, linkId);
        both.GetProperty("newestRelease").GetProperty("number").GetInt32().ShouldBe(1);
        both.GetProperty("live").GetProperty("releaseNumber").GetInt32().ShouldBe(1);

        // Release 2 is of the link's own cave, and its publication was made over both.
        await world.DbAsync(async db =>
        {
            var release = await PublishingTestData.ReleaseAsync(
                db,
                world.Factory.Services.GetRequiredService<PipelineArtefactStore>(),
                linkId,
                [new MadeUpOutput("main", "lox", "none", "invented second"u8.ToArray())],
                [caveA]);
            var publication = await PublishingTestData.PublicationAsync(db, release, world["owner"].Id);
            await db.PipelinePublications.Where(x => x.Id == publication.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.CoveredCaves, new[] { caveA, caveB }));
        });
        var p = $"/api/v1/pipeline-projects/{linkId}";
        var page = await placesOne.Client.GetFromJsonAsync<JsonElement>(p + "/releases/2");
        page.GetProperty("publications").GetArrayLength().ShouldBe(0);
        page.GetProperty("summary").GetProperty("liveFor").GetArrayLength().ShouldBe(0);
        page.GetProperty("summary").GetProperty("isNewest").GetBoolean().ShouldBeTrue();
        (await placesBoth.Client.GetFromJsonAsync<JsonElement>(p + "/releases/2")).GetProperty("publications")
            .EnumerateArray().Select(n => n.GetInt32()).ShouldBe([2]);
        var listed = (await placesOne.Client.GetFromJsonAsync<JsonElement>(p + "/releases")).GetProperty("items").EnumerateArray().Single();
        listed.GetProperty("liveFor").GetArrayLength().ShouldBe(0);
        var answer = await LinkOnCaveAsync(placesOne.Client, caveA, linkId);
        answer.GetProperty("newestRelease").GetProperty("number").GetInt32().ShouldBe(2);
        answer.GetProperty("live").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_release_waiting_is_told_only_to_publishers_who_place_every_cave_it_was_made_over()
    {
        var placesOne = await world.AddAsync("placesOne", GlobalRoles.Editor);
        var placesBoth = await world.AddAsync("placesBoth", GlobalRoles.Editor);
        var (linkId, caveA, caveB) = await LinkOfTwoCavesAsync(bind: true);
        await world.GrantOnLinkAsync(linkId,
            (placesOne.Id, PipelineRightsWorld.AllLinkActions),
            (placesBoth.Id, PipelineRightsWorld.AllLinkActions));
        await world.GrantOnCaveAsync(caveB, (placesOne.Id, "read", "deny"));
        var built = await BuiltAsync(linkId);
        (await UnbindAsync(world["owner"].Client, linkId, Second)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Infrastructure.Persistence.SilexGisDbContext>();
            var followUps = scope.ServiceProvider.GetRequiredService<PublicationFollowUps>();
            var project = await db.PipelineProjects.AsNoTracking().SingleAsync(x => x.Id == linkId);
            var cave = await db.Features.AsNoTracking().SingleAsync(f => f.Id == caveA);
            await followUps.TellReleaseWaitingAsync(project, built.Release, cave, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        var told = await world.DbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.TemplateKey == MessageTemplateCatalog.NotifyPipelineReleaseWaiting)
            .Select(n => n.RecipientUserId)
            .ToListAsync());
        told.ShouldContain(placesBoth.Id);
        told.ShouldNotContain(placesOne.Id);
    }

    [Fact]
    public async Task Binding_by_the_account_automatic_publishing_runs_as_clears_what_it_agreed_to_create()
    {
        var (linkId, _, caveB) = await LinkOfTwoCavesAsync(bind: false);
        await world.GrantOnLinkAsync(linkId, (world["owner"].Id, "read, share"));
        await AutomaticAsOwnerAsync(linkId);
        await world.DbAsync(db => db.PipelineProjects.Where(x => x.Id == linkId)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.AutoPublishPowers, new[] { PublishPowers.NewMapSheet })));

        var bound = await BindAsync(world["owner"].Client, linkId, Second, caveB);
        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
        (await bound.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoPublish").GetString().ShouldBe("powersCleared");
        var row = await LinkRowAsync(linkId);
        row.AutoPublishBy.ShouldBe(world["owner"].Id);
        row.AutoPublishPowers.ShouldBeEmpty();
    }

    [Fact]
    public async Task Binding_is_refused_when_it_would_take_the_link_from_its_owner_or_from_the_account_automatic_publishing_runs_as()
    {
        var binder = await world.AddAsync("binder", GlobalRoles.Editor);
        var carmen = await world.AddAsync("carmen", GlobalRoles.Editor);
        var repository = world.Repository();
        var caveA = await world.CreateCaveAsync();
        var caveB = await world.CreateCaveAsync(by: "binder", inClub: false);
        var linkId = (await world.LinkAsync(caveA, repository.Url, definition: TwoTargets())).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (binder.Id, PipelineRightsWorld.AllLinkActions), (carmen.Id, "read, write, share"));

        // The owner cannot place cave B: binding to it would take the link from them.
        (await world.GrantAsync("binder", "feature", caveB, (world["owner"].Id, "read", "deny"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await CodeOfAsync(await BindAsync(binder.Client, linkId, Second, caveB))).ShouldBe("409:pipeline_target.owner_would_lose_link");
        (await BindingsAsync(linkId)).ShouldBeEmpty();

        // Automatic publishing runs as somebody who cannot place cave B: refused the same way.
        (await world.GrantAsync("binder", "feature", caveB, (carmen.Id, "read", "deny"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        var set = await carmen.Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/publish-mode", new { mode = "afterApproval" });
        set.StatusCode.ShouldBe(HttpStatusCode.OK, await set.Content.ReadAsStringAsync());
        (await CodeOfAsync(await BindAsync(binder.Client, linkId, Second, caveB))).ShouldBe("409:pipeline_target.auto_publisher_would_lose_link");
        (await BindingsAsync(linkId)).ShouldBeEmpty();

        // The fixture: once both place the cave, the same binding is made.
        (await world.GrantAsync("binder", "feature", caveB)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var bound = await BindAsync(binder.Client, linkId, Second, caveB);
        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
        (await BindingsAsync(linkId)).ShouldBe([(Second, (Guid?)caveB)]);
    }

    /// <summary>
    /// A target's configuration may draw every cave the repository covers into its own file, so the
    /// layer is shown only to who may place every one of them. The preview says so before anybody presses
    /// Publish, whichever cave the target is bound to.
    /// </summary>
    [Fact]
    public async Task The_preview_says_who_will_see_a_vector_layer_of_a_repository_that_also_covers_a_protected_cave()
    {
        var repository = world.Repository();
        var caveA = await world.CreateCaveAsync();
        var caveB = await world.CreateCaveAsync(locationProtected: true);
        var linkId = (await world.LinkAsync(caveA, repository.Url, definition: TwoTargets())).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (world["owner"].Id, "read, share"));
        var bound = await BindAsync(world["owner"].Client, linkId, Second, caveB);
        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());

        async Task<List<JsonElement>> PreviewAsync(int number)
        {
            var preview = await world["owner"].Client.GetAsync($"/api/v1/pipeline-projects/{linkId}/releases/{number}/publish-preview");
            preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
            return [.. (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("actions").EnumerateArray()];
        }

        MadeUpOutput[] outputs =
        [
            new("main", "outline", "vector-layer", "<kml>invented outline</kml>"u8.ToArray(), Path: "outline.kml"),
            new("main", "notes", "document", "invented notes"u8.ToArray()),
        ];
        var store = world.Factory.Services.GetRequiredService<PipelineArtefactStore>();
        await world.DbAsync(async db => await PublishingTestData.ReleaseAsync(db, store, linkId, outputs, [caveA, caveB]));

        // The target feeds the open cave A, and the repository covers the protected cave B as well.
        var actions = await PreviewAsync(1);
        var layer = actions.Single(a => a.GetProperty("outputId").GetString() == "outline");
        layer.GetProperty("outcome").GetString().ShouldBe("create");
        layer.GetProperty("onlyForPlacers").GetBoolean().ShouldBeTrue();
        var notes = actions.Single(a => a.GetProperty("outputId").GetString() == "notes");
        notes.GetProperty("outcome").GetString().ShouldBe("create");
        notes.GetProperty("onlyForPlacers").GetBoolean().ShouldBeFalse("only a layer is said to be");

        // The fixture: a release over cave A alone, the target bound away from B, offers the same layer without the note.
        (await UnbindAsync(world["owner"].Client, linkId, Second)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await world.DbAsync(async db => await PublishingTestData.ReleaseAsync(db, store, linkId, outputs, [caveA]));
        var open = (await PreviewAsync(2)).Single(a => a.GetProperty("outputId").GetString() == "outline");
        open.GetProperty("outcome").GetString().ShouldBe("create");
        open.GetProperty("onlyForPlacers").GetBoolean().ShouldBeFalse();
    }

    // ---- the route table ----

    /// <summary>The scans of the fixture: the row that names one, that one's version, and another nobody has named.</summary>
    private sealed record NamedScans(Guid RowId, Guid ModelId, Guid FreeSurveyId);

    /// <summary>One request of the slice: its route as the application maps it, and the request made of it.</summary>
    private sealed record Route(string Method, string Pattern, string Url, object? Body = null);

    /// <summary>
    /// Every route of the slice that names a link, a build or a cave, as a request about the link of
    /// two caves and what it made. The order puts the routes that change something last.
    /// </summary>
    private static List<Route> RouteTable(
        Guid linkId, Guid caveB, Built built, Guid someoneElse, DataOutTestData.Evidence evidence, Guid stationId, NamedScans scans)
    {
        var p = $"/api/v1/pipeline-projects/{linkId}";
        var r = $"/api/v1/pipeline-runs/{built.Run.Id}";
        const string P = "/api/v1/pipeline-projects/{id:guid}";
        const string PP = "/api/v1/pipeline-projects/{projectId:guid}";
        const string R = "/api/v1/pipeline-runs/{runId:guid}";
        const string C = "/api/v1/caves/{caveId:guid}/pipeline-projects";
        return
        [
            new("GET", C, $"/api/v1/caves/{caveB}/pipeline-projects"),
            new("GET", C + "/link-options", $"/api/v1/caves/{caveB}/pipeline-projects/link-options"),
            new("GET", P + "/definition/file", p + "/definition/file"),
            new("GET", P + "/runs", p + "/runs"),
            new("GET", R, r),
            new("GET", R + "/steps/{stepId}/log", $"{r}/steps/{built.StepId}/log"),
            new("GET", R + "/artefacts", r + "/artefacts"),
            new("GET", R + "/artefacts/{artefactId:guid}", $"{r}/artefacts/{built.ArtefactId}"),
            new("GET", R + "/artefacts/{artefactId:guid}/document", $"{r}/artefacts/{built.ArtefactId}/document"),
            new("GET", R + "/scale-change", r + "/scale-change"),
            new("GET", PP + "/releases", p + "/releases"),
            new("GET", PP + "/releases/{number:int}", p + "/releases/1"),
            new("GET", PP + "/releases/{number:int}/outputs/{outputId}", p + "/releases/1/outputs/lox"),
            new("GET", PP + "/latest/{outputId}", p + "/latest/lox?stage=preview"),
            new("GET", PP + "/releases/{number:int}/compare", p + "/releases/1/compare?with=1"),
            new("GET", PP + "/targets", p + "/targets"),
            new("GET", PP + "/slots", p + "/slots"),
            new("GET", P + "/releases/{number:int}/publish-preview", p + "/releases/1/publish-preview"),
            new("GET", P + "/publications", p + "/publications"),
            new("GET", P + "/publications/{number:int}", p + "/publications/1"),
            new("GET", PP + "/shares", p + "/shares"),
            new("GET", PP + "/shares/options", p + "/shares/options"),
            new("GET", P + "/data", p + "/data"),
            new("GET", P + "/data/people", p + "/data/people"),
            new("GET", P + "/data/sessions", p + "/data/sessions"),
            new("GET", P + "/data/sessions/{sessionId:guid}/trips", $"{p}/data/sessions/{evidence.Session.Id}/trips"),
            new("GET", P + "/data/sessions/{sessionId:guid}/new-trip", $"{p}/data/sessions/{evidence.Session.Id}/new-trip"),
            new("GET", P + "/data/stations", p + "/data/stations?kind=entrance"),
            new("GET", P + "/data/stations/{bindingId:guid}/move", $"{p}/data/stations/{stationId}/move"),
            new("GET", PP + "/stages", p + "/stages"),
            new("GET", PP + "/scans", p + "/scans"),
            new("GET", PP + "/releases/{number:int}/scans", p + "/releases/1/scans"),
            new("POST", C, $"/api/v1/caves/{caveB}/pipeline-projects", PipelineRightsWorld.LinkBody("file:///nowhere")),
            new("PUT", P, p, PipelineRightsWorld.LinkBody("file:///nowhere", name: "Renamed", definition: TwoTargets())),
            new("POST", P + "/builds", p + "/builds"),
            new("POST", R + "/cancel", r + "/cancel"),
            new("POST", R + "/retry", r + "/retry", new { fromStep = (string?)null }),
            new("PUT", R + "/kept", r + "/kept"),
            new("DELETE", R + "/kept", r + "/kept"),
            new("POST", R + "/trial", r + "/trial", new { scale = 1000 }),
            new("POST", R + "/scale-change", r + "/scale-change"),
            new("POST", R + "/artefacts/{artefactId:guid}/document", $"{r}/artefacts/{built.ArtefactId}/document", new { title = "Invented" }),
            new("POST", P + "/publications", p + "/publications", new { release = 1 }),
            new("PUT", P + "/publish-mode", p + "/publish-mode", new { mode = "manual" }),
            new("PUT", P + "/draft-settings", p + "/draft-settings", new { protectBranch = false }),
            new("PUT", P + "/commands", p + "/commands", new { allowed = false }),
            new("POST", PP + "/stages/{stage}/moves", p + "/stages/review/moves", new { release = 1 }),
            new("POST", PP + "/scans", p + "/scans", new { name = "old", caveSurveyId = scans.FreeSurveyId, targetId = "main" }),
            new("POST", PP + "/releases/{number:int}/scans/{scanModelId:guid}/comparison", $"{p}/releases/1/scans/{scans.ModelId}/comparison?target=main"),
            new("DELETE", PP + "/scans/{id:guid}", $"{p}/scans/{scans.RowId}"),
            new("PUT", P + "/targets/{targetId}/cave", p + "/targets/main/cave", new { caveId = caveB }),
            new("DELETE", P + "/targets/{targetId}/cave", p + "/targets/" + Second + "/cave"),
            // The outside addresses the link may name, and allowing or withdrawing one.
            new("GET", P + "/webhooks", p + "/webhooks"),
            new("POST", P + "/webhooks/{key}/allow", p + "/webhooks/club-site/allow?event=build"),
            new("DELETE", P + "/webhooks/{key}/allow", p + "/webhooks/club-site/allow?event=build"),
            new("POST", PP + "/shares", p + "/shares", ShareBody(caveB)),
            new("PUT", PP + "/shares/{shareId:guid}", $"{p}/shares/{Guid.NewGuid()}", ShareBody(caveB)),
            new("DELETE", PP + "/shares/{shareId:guid}", $"{p}/shares/{Guid.NewGuid()}"),
            new("PUT", P + "/owner", p + "/owner", new { userId = someoneElse }),
            new("POST", P + "/data/allow", p + "/data/allow", new { target = Second }),
            new("POST", P + "/data/read", p + "/data/read"),
            new("PUT", P + "/data/people/{personId:guid}", $"{p}/data/people/{evidence.Person.Id}", new { action = "ignore" }),
            new("PUT", P + "/data/sessions/{sessionId:guid}", $"{p}/data/sessions/{evidence.Session.Id}", new { action = "ignore" }),
            new("PUT", P + "/data/stations/{bindingId:guid}", $"{p}/data/stations/{stationId}", new { action = "ignore" }),
            new("PUT", P + "/data/stations/{bindingId:guid}/move", $"{p}/data/stations/{stationId}/move", new { seen = "x", confirmFar = true }),
            new("POST", P + "/data/stations/source", p + "/data/stations/source", new { target = Second, output = "lox", preview = true }),
            new("DELETE", P, p),
        ];
    }

    /// <summary>A valid public share of the link's first file, so a refusal is the route's and not the body's.</summary>
    private static object ShareBody(Guid cave) => new
    {
        title = "Invented share",
        text = (string?)null,
        expiresAt = (DateTimeOffset?)null,
        items = new[] { new { target = "main", output = "lox" } },
        understood = true,
        @checked = true,
        coveredCaves = new[] { cave },
    };

    /// <summary>
    /// The table names every route the application maps under a link, a build, or a cave's links —
    /// so a route added to the slice is added here, or this goes red.
    /// </summary>
    private void AssertTheTableCoversTheSlice(IReadOnlyList<Route> routes)
    {
        static string Normal(string pattern) => pattern.TrimEnd('/');
        var mapped = world.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } raw
                && (raw.StartsWith("/api/v1/pipeline-projects/{", StringComparison.Ordinal)
                    || raw.StartsWith("/api/v1/pipeline-runs/{", StringComparison.Ordinal)
                    || raw.StartsWith("/api/v1/caves/{caveId:guid}/pipeline-projects", StringComparison.Ordinal)))
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"], (e, m) => $"{m} {Normal(e.RoutePattern.RawText!)}")
            .ToHashSet(StringComparer.Ordinal);
        mapped.Count.ShouldBeGreaterThan(20);
        var named = routes.Select(r => $"{r.Method} {Normal(r.Pattern)}").ToHashSet(StringComparer.Ordinal);
        mapped.Except(named).Order(StringComparer.Ordinal).ToList().ShouldBeEmpty("routes of the slice the table does not try");
        named.Except(mapped).Order(StringComparer.Ordinal).ToList().ShouldBeEmpty("routes of the table the application does not map");
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, Route route)
    {
        var request = new HttpRequestMessage(new HttpMethod(route.Method), route.Url);
        if (route.Body is not null)
        {
            request.Content = JsonContent.Create(route.Body);
        }

        return client.SendAsync(request);
    }

    // ---- the world ----

    /// <summary>A build of the link that ran, the release it recorded, one of its steps and one of its files.</summary>
    private sealed record Built(PipelineRun Run, PipelineRelease Release, string StepId, Guid ArtefactId);

    /// <summary>Two caves of the owner and a link of two targets on the first, the second target bound to the second cave through the route when asked.</summary>
    private async Task<(Guid LinkId, Guid CaveA, Guid CaveB)> LinkOfTwoCavesAsync(bool bind)
    {
        var repository = world.Repository();
        var caveA = await world.CreateCaveAsync();
        var caveB = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveA, repository.Url, definition: TwoTargets())).GetProperty("id").GetGuid();
        if (bind)
        {
            var bound = await BindAsync(world["owner"].Client, linkId, Second, caveB);
            bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
        }

        return (linkId, caveA, caveB);
    }

    private async Task<Built> BuiltAsync(Guid linkId)
    {
        var runId = await world.BuildAsync(linkId);
        var releaseId = (await world.RunBuildAsync(runId)).ShouldNotBeNull("the build records a release");
        return await world.DbAsync(async db =>
        {
            var run = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
            var release = await db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == releaseId);
            var step = await db.PipelineStepRuns.AsNoTracking().Where(s => s.PipelineRunId == runId).OrderBy(s => s.StepId).FirstAsync();
            var artefact = await db.PipelineArtefacts.AsNoTracking()
                .Where(a => a.PipelineRunId == runId && a.Kind == ArtefactKinds.TherionOutput).FirstAsync();
            return new Built(run, release, step.StepId, artefact.Id);
        });
    }

    private static Task<HttpResponseMessage> BindAsync(HttpClient client, Guid linkId, string targetId, Guid caveId) =>
        client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/targets/{Uri.EscapeDataString(targetId)}/cave", new { caveId });

    private static Task<HttpResponseMessage> UnbindAsync(HttpClient client, Guid linkId, string targetId) =>
        client.DeleteAsync($"/api/v1/pipeline-projects/{linkId}/targets/{Uri.EscapeDataString(targetId)}/cave");

    private Task<List<(string TargetId, Guid? CaveId)>> BindingsAsync(Guid linkId) =>
        world.DbAsync(async db => (await db.PipelineProjectTargets.AsNoTracking()
                .Where(t => t.PipelineProjectId == linkId).OrderBy(t => t.TargetId)
                .Select(t => new { t.TargetId, t.CaveFeatureId }).ToListAsync())
            .Select(t => (t.TargetId, t.CaveFeatureId)).ToList());

    private Task<string> RepositoryOfAsync(Guid linkId) =>
        world.DbAsync(db => db.PipelineProjects.AsNoTracking().Where(p => p.Id == linkId).Select(p => p.RepositoryUrl).SingleAsync());

    private Task<PipelineProject> LinkRowAsync(Guid linkId) =>
        world.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == linkId));

    /// <summary>The link publishing after approval in the owner's name, as switching the mode on leaves it.</summary>
    private async Task AutomaticAsOwnerAsync(Guid linkId)
    {
        var set = await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/publish-mode", new { mode = "afterApproval" });
        set.StatusCode.ShouldBe(HttpStatusCode.OK, await set.Content.ReadAsStringAsync());
        (await LinkRowAsync(linkId)).AutoPublishBy.ShouldBe(world["owner"].Id);
    }

    private async Task<PublishedVersion> MakeVersionAsync(Guid linkId, Guid releaseId, Guid publicationId, string? targetId, Guid caveId)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Infrastructure.Persistence.SilexGisDbContext>();
        var writer = scope.ServiceProvider.GetRequiredService<IPublishedVersionWriter>();
        var link = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == linkId);
        var release = await db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == releaseId);
        var publication = await db.PipelinePublications.SingleAsync(p => p.Id == publicationId);
        var cave = await db.Features.AsNoTracking().SingleAsync(f => f.Id == caveId);
        var publisher = await AccessContextResolver.ResolveAsync(db, world["owner"].Id, CancellationToken.None);

        // The sources are staged first, as a publication stages them before its apply.
        var sources = await PublishedSurveyVersion.SourcesToStageAsync(db, release, CancellationToken.None);
        var staged = await scope.ServiceProvider.GetRequiredService<PublishStaging>().StageAsync(
            publication, new PublishPlan(null, [], [], []), [], sources, world["owner"].Id, CancellationToken.None);
        var made = await writer.MakeAsync(link, release, publication, targetId, cave, publisher, staged.Sources, CancellationToken.None);
        await db.SaveChangesAsync();
        return made;
    }

    private Task<int> CompiledConfigsOfAsync(Guid versionId) =>
        world.DbAsync(db => db.SurveySources.AsNoTracking()
            .CountAsync(s => s.SurveyUploadId == versionId && s.Kind == SurveySourceKind.TherionConfig));

    /// <summary>Purges a cave for good, its own rules first, as the purge does.</summary>
    private Task PurgeAsync(Guid caveId) =>
        world.DbAsync(db => db.Database.ExecuteSqlRawAsync(
            "DELETE FROM access_entries WHERE scope_feature_id = {0}; DELETE FROM features WHERE id = {0}", caveId));

    private static async Task<List<Guid>> RunIdsAsync(HttpClient client, Guid linkId, int? limit = null)
    {
        var response = await client.GetAsync($"/api/v1/pipeline-projects/{linkId}/runs" + (limit is { } n ? $"?limit={n}" : ""));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().Select(r => r.GetProperty("id").GetGuid())];
    }

    private static async Task<JsonElement> LinkOnCaveAsync(HttpClient client, Guid caveId, Guid linkId)
    {
        var response = await client.GetAsync($"/api/v1/caves/{caveId}/pipeline-projects");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().Single(l => l.GetProperty("id").GetGuid() == linkId);
    }

    /// <summary>The publish preview of release <paramref name="number"/> for <paramref name="targets"/>, in that order: each target's outcome and code.</summary>
    private static async Task<Dictionary<string, (string? Outcome, string? Code)>> ActionsOfAsync(
        HttpClient client, Guid linkId, int number, string[] targets)
    {
        var query = string.Join("&", targets.Select(t => $"targets={t}"));
        var response = await client.GetAsync($"/api/v1/pipeline-projects/{linkId}/releases/{number}/publish-preview?{query}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("actions").EnumerateArray()
            .ToDictionary(
                a => a.GetProperty("targetId").GetString()!,
                a => (Text(a, "outcome"), Text(a, "code")),
                StringComparer.Ordinal);

        static string? Text(JsonElement action, string name) =>
            action.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private Task<int> SnapshotsOfAsync(Guid versionId) =>
        world.DbAsync(db => db.SurveySources.AsNoTracking()
            .CountAsync(s => s.SurveyUploadId == versionId && s.Kind == SurveySourceKind.RepositorySnapshot));

    private async Task ReleaseAndPublicationClosedAsync(HttpClient client, Guid linkId)
    {
        var p = $"/api/v1/pipeline-projects/{linkId}";
        (await VerdictAsync(client, p + "/releases/1")).ShouldBe("404");
        (await VerdictAsync(client, p + "/releases/1/outputs/lox")).ShouldBe("404");
        (await VerdictAsync(client, p + "/releases/1/compare?with=1")).ShouldBe("404");
        (await VerdictAsync(client, p + "/releases/1/publish-preview")).ShouldBe("404");
        (await VerdictAsync(client, p + "/latest/lox?stage=preview")).ShouldBe("404");
        (await VerdictAsync(client, p + "/publications/1")).ShouldBe("404");
        (await ListedNumbersAsync(client, p + "/releases")).ShouldBeEmpty();
        (await ListedNumbersAsync(client, p + "/publications")).ShouldBeEmpty();
    }

    private static async Task<string> VerdictAsync(HttpClient client, string url) =>
        await PipelineRightsWorld.VerdictAsync(await client.GetAsync(url));

    private static async Task<List<int>> ListedNumbersAsync(HttpClient client, string url)
    {
        var page = await client.GetFromJsonAsync<JsonElement>(url);
        page.GetProperty("totalItems").GetInt32().ShouldBe(page.GetProperty("items").GetArrayLength(), "the count tells of nothing the page leaves out");
        return [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("number").GetInt32())];
    }

    private static async Task<List<Guid>> LinkIdsAsync(HttpClient client, Guid caveId)
    {
        var response = await client.GetAsync($"/api/v1/caves/{caveId}/pipeline-projects");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().Select(l => l.GetProperty("id").GetGuid())];
    }

    private static JsonElement TargetOf(JsonElement targets, string targetId) =>
        targets.EnumerateArray().Single(t => t.GetProperty("targetId").GetString() == targetId);

    private static async Task<string?> RefusalOfAsync(HttpClient client, Guid linkId, string[] targets)
    {
        var query = string.Join("&", targets.Select(t => $"targets={t}"));
        var response = await client.GetAsync($"/api/v1/pipeline-projects/{linkId}/releases/1/publish-preview?{query}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var refusal = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("refusal");
        return refusal.ValueKind == JsonValueKind.Null ? null : refusal.GetString();
    }

    private static async Task<string> CodeOfAsync(HttpResponseMessage response) =>
        $"{(int)response.StatusCode}:{await PipelineRightsWorld.CodeAsync(response)}";
}
