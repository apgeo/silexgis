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
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Domain.Pipelines.Stages;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;

namespace SilexGis.Api.Tests;

/// <summary>
/// The named stages between a build and what the cave shows: who may move a release to one, what the
/// release must have passed, and that a stage adds a condition to publishing and never a way round
/// the right to publish.
/// </summary>
/// <remarks>Every account, cave, repository and file is invented.</remarks>
public sealed class PipelineStageTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly PipelineStageRule Drawn = new("drawn", "Drawn", StageRules.WhoBuild, StageRules.ChecksAny, []);

    private static readonly PipelineStageRule Reviewed = new("reviewed", null, StageRules.WhoPublish, StageRules.ChecksPassed, ["drawn"]);

    private static readonly PipelineStageRule LiveAfterReview = new(StageRules.Live, null, StageRules.WhoPublish, StageRules.ChecksAny, ["reviewed"]);

    private static readonly string Failed = CheckReport.Write([new CheckResult(PipelineChecks.TherionLog, "main", CheckResult.Failed, [], null, true)]);

    private PublishingWorld world = null!;

    private string Link => $"/api/v1/pipeline-projects/{world.LinkId}";

    public async ValueTask InitializeAsync() => world = await PublishingWorld.CreateAsync(
        postgres.ConnectionString, services => services.PostConfigure<PipelineOptions>(o => o.PublishEveryBuildOffered = true));

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    private async Task<PipelineRelease> ReleaseAsync(string label, params PipelineStageRule[] stages)
    {
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes(label)));
        await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Stages, StageRules.Write(stages))));
        return release;
    }

    private Task<HttpResponseMessage> MoveAsync(HttpClient client, string stage, int release) =>
        client.PostAsJsonAsync($"{Link}/stages/{stage}/moves", new { release });

    private async Task MovedAsync(HttpClient client, string stage, int release)
    {
        var answer = await MoveAsync(client, stage, release);
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());
    }

    private static async Task<string?> RefusedAsync(HttpResponseMessage answer, HttpStatusCode status)
    {
        answer.StatusCode.ShouldBe(status, await answer.Content.ReadAsStringAsync());
        return await PipelineRightsWorld.CodeAsync(answer);
    }

    [Fact]
    public async Task A_release_is_moved_through_the_stages_of_its_own_definition_and_each_says_which_release_is_there()
    {
        var first = await ReleaseAsync("a1", Drawn, Reviewed);
        var second = await ReleaseAsync("a2", Drawn, Reviewed);
        var publisher = world.Publisher;
        var builder = world.World["owner"].Client;

        // Not yet: the stage before it, which the answer names.
        var early = await MoveAsync(publisher, "reviewed", first.Number);
        (await RefusedAsync(early, HttpStatusCode.Conflict)).ShouldBe(StageRules.StageNeeded);
        (await early.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("stages")[0].GetString().ShouldBe("drawn");

        await MovedAsync(builder, "drawn", first.Number);
        await MovedAsync(publisher, "reviewed", first.Number);
        await MovedAsync(builder, "drawn", second.Number);
        (await RefusedAsync(await MoveAsync(builder, "drawn", second.Number), HttpStatusCode.Conflict)).ShouldBe(StageRules.AlreadyThere);

        var stages = (await publisher.GetFromJsonAsync<JsonElement>($"{Link}/stages")).EnumerateArray().ToList();
        stages.Select(s => (s.GetProperty("id").GetString(), s.GetProperty("releaseNumber").GetInt32(), s.GetProperty("inDefinition").GetBoolean()))
            .ShouldBe([("drawn", second.Number, true), ("reviewed", first.Number, true)]);
        stages[1].GetProperty("movedBy").GetProperty("id").GetGuid().ShouldBe(world.PublisherId);

        var listed = (await publisher.GetFromJsonAsync<JsonElement>($"{Link}/releases")).GetProperty("items").EnumerateArray()
            .ToDictionary(r => r.GetProperty("number").GetInt32(), r => r.GetProperty("stages").EnumerateArray().ToList());
        bool Says(int release, int stage, string member) => listed[release][stage].GetProperty(member).GetBoolean();
        (Says(first.Number, 0, "here"), Says(first.Number, 0, "been"), Says(first.Number, 1, "here")).ShouldBe((false, true, true));
        (Says(second.Number, 0, "here"), Says(second.Number, 1, "here"), Says(second.Number, 1, "mayMove")).ShouldBe((true, false, true));

        // Nothing was published by any of it, and the cave's history holds every move.
        (await world.LiveAsync()).ShouldBeEmpty();
        world.Fakes.Things.ShouldBeEmpty();
        (await world.World.DbAsync(db => db.AuditEntries.AsNoTracking()
            .CountAsync(a => a.EntityType == nameof(PipelineStageMove) && a.RootEntityId == world.CaveId.ToString()))).ShouldBe(3);
    }

    [Fact]
    public async Task The_file_of_the_release_on_a_stage_is_downloaded_by_the_stages_name()
    {
        var first = await ReleaseAsync("a1", Drawn);
        await world.World.DbAsync(db => ReleaseBuildTestData.BuildOfAsync(db, first));
        await ReleaseAsync("a2", Drawn);
        await MovedAsync(world.World["owner"].Client, "drawn", first.Number);

        var staged = await world.Publisher.GetAsync($"{Link}/latest/atlas?stage=drawn");
        staged.StatusCode.ShouldBe(HttpStatusCode.OK, await staged.Content.ReadAsStringAsync());
        staged.Headers.GetValues("X-SilexGIS-Release").ShouldBe([first.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)]);

        (await world.Publisher.GetAsync($"{Link}/latest/atlas?stage=reviewed")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await world.Publisher.GetAsync($"{Link}/latest/atlas?stage=..%2Fdrawn")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task What_is_published_and_what_the_definition_does_not_have_are_moved_to_by_nobody()
    {
        var release = await ReleaseAsync("a1", Drawn, LiveAfterReview);

        (await RefusedAsync(await MoveAsync(world.Publisher, "live", release.Number), HttpStatusCode.Conflict)).ShouldBe(StageRules.LivePublished);
        (await RefusedAsync(await MoveAsync(world.Publisher, "constructor", release.Number), HttpStatusCode.NotFound)).ShouldBe(StageRules.Unknown);
        (await MoveAsync(world.Publisher, "drawn", 99)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await MoveAsync(world.Publisher, "drawn", 0)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await world.World.DbAsync(db => db.PipelineStageMoves.CountAsync(m => m.PipelineProjectId == world.LinkId))).ShouldBe(0);
    }

    [Fact]
    public async Task Each_stage_asks_the_right_it_names_and_a_failed_check_keeps_a_release_from_one_that_asks_all_passed()
    {
        await world.World.AddAsync("viewer", GlobalRoles.Viewer);
        await world.World.AddAsync("builder", GlobalRoles.Viewer);
        await world.AllowOnLinkAsync(world.World["builder"].Id, AccessAction.Read | AccessAction.Execute);
        var release = await ReleaseAsync("a1", Drawn, Reviewed);

        (await MoveAsync(world.World.Anonymous, "drawn", release.Number)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await world.World.Anonymous.GetAsync($"{Link}/stages")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await MoveAsync(world.World["viewer"].Client, "drawn", release.Number)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await world.World["viewer"].Client.GetAsync($"{Link}/stages")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await MovedAsync(world.World["builder"].Client, "drawn", release.Number);

        // Who builds, who owns the link and who administers the server do not publish, so they do
        // not move to a stage for those who do.
        foreach (var name in new[] { "builder", "owner", "admin" })
        {
            (await MoveAsync(world.World[name].Client, "reviewed", release.Number)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, name);
        }

        await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Checks, Failed)));
        (await RefusedAsync(await MoveAsync(world.Publisher, "reviewed", release.Number), HttpStatusCode.Conflict)).ShouldBe(StageRules.ChecksNeeded);
        await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Checks, "[]")));
        await MovedAsync(world.Publisher, "reviewed", release.Number);
    }

    [Fact]
    public async Task Whoever_cannot_place_the_cave_or_a_cave_of_the_release_there_is_told_nothing_of_it()
    {
        await world.World.AddAsync("hidden", GlobalRoles.Viewer);
        await world.AllowOnLinkAsync(world.World["hidden"].Id, AccessAction.Read | AccessAction.Execute | AccessAction.Share);
        var other = await world.World.CreateCaveAsync(locationProtected: true);
        var release = await ReleaseAsync("a1", Drawn);
        await MovedAsync(world.World["owner"].Client, "drawn", release.Number);
        var hidden = world.World["hidden"].Client;

        // The fixture: with nothing hidden, the account sees where the release is.
        (await hidden.GetFromJsonAsync<JsonElement>($"{Link}/stages"))[0].GetProperty("releaseNumber").GetInt32().ShouldBe(release.Number);

        // A release built over a cave the account does not place is not named on its stage.
        await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CoveredCaves, new[] { world.CaveId, other })));
        (await hidden.GetFromJsonAsync<JsonElement>($"{Link}/stages")).GetArrayLength().ShouldBe(0);
        (await hidden.GetAsync($"{Link}/latest/atlas?stage=drawn")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await MoveAsync(hidden, "drawn", release.Number)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // The link's own cave protected: there is no such link.
        await world.World.DbAsync(db => db.Features.Where(f => f.Id == world.CaveId)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, true).SetProperty(f => f.IsProtectedEffective, true)));
        (await hidden.GetAsync($"{Link}/stages")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Publishing_asks_for_the_stage_the_definition_puts_before_it_and_for_the_right_to_publish_all_the_same()
    {
        var release = await ReleaseAsync("a1", Drawn, Reviewed, LiveAfterReview);

        var preview = await world.Publisher.GetFromJsonAsync<JsonElement>($"{Link}/releases/{release.Number}/publish-preview");
        preview.GetProperty("refusal").GetString().ShouldBe(StageRules.StageNeeded);
        preview.GetProperty("stagesNeeded")[0].GetString().ShouldBe("reviewed");
        (await RefusedAsync(await world.AskAsync(release.Number), HttpStatusCode.Conflict)).ShouldBe(StageRules.StageNeeded);

        await MovedAsync(world.World["owner"].Client, "drawn", release.Number);
        await MovedAsync(world.Publisher, "reviewed", release.Number);

        // On every stage it needs, and still published by nobody without the right.
        (await world.World["owner"].Client.PostAsJsonAsync($"{Link}/publications", new { release = release.Number, rollback = false, acknowledge = Array.Empty<string>() }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await world.PublishAsync(release.Number);
    }

    [Fact]
    public async Task A_release_the_cave_once_showed_is_gone_back_to_whatever_its_stages_ask()
    {
        var first = await ReleaseAsync("a1");
        await world.PublishAsync(first.Number);
        await world.PublishAsync((await ReleaseAsync("a2")).Number);
        await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == first.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Stages, StageRules.Write([Reviewed, LiveAfterReview]))));

        await world.PublishAsync(first.Number, rollback: true);

        (await world.LiveAsync())["main"].ShouldBe(first.Number);
    }

    [Fact]
    public async Task Automatic_publishing_waits_for_the_stage_without_a_pause_and_the_move_tries_the_release_again()
    {
        await world.SetModeOkAsync("everyBuild");
        await world.UpdateLinkAsync(p => p.LastSeenCommit = "0123456789abcdef0123456789abcdef01234567");
        var release = await ReleaseAsync("a1", Drawn, LiveAfterReview with { Needs = ["drawn"] });

        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.LinkRowAsync()).PublishPausedCode.ShouldBeNull();
        (await world.QueuedFollowUpsAsync(release)).ShouldBeEmpty();

        await MovedAsync(world.World["owner"].Client, "drawn", release.Number);

        (await world.QueuedFollowUpsAsync(release)).ShouldHaveSingleItem();
        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Published);
    }
}
