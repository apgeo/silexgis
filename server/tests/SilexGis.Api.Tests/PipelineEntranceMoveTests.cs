// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Api.Tests;

/// <summary>
/// Moving an entrance to where the survey has it: both places shown first, the move made only by a
/// person who saw them, asked about twice when they are far apart, written as an edit of the
/// entrance that its history can undo — and neither place told to somebody who may not make it.
/// </summary>
/// <remarks>
/// The survey's entrance station lies about 111 metres north of the cave's main entrance and at a
/// thousand metres. Every account, cave, repository and place is invented.
/// </remarks>
public sealed class PipelineEntranceMoveTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly (double Longitude, double Latitude) Cave = (25.4321, 45.4321);
    private static readonly (double Longitude, double Latitude) Survey = (25.4321, 45.4331);

    private StationTestWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        world = await StationTestWorld.CreateAsync(postgres.ConnectionString, caveAt: Cave, stationsAt: Survey);
        (await world.ActAsync("ent.1", new { action = "bind", featureId = world.EntranceId })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task Both_places_are_shown_and_the_move_puts_the_main_entrance_and_the_cave_where_the_survey_has_them()
    {
        (await world.StationAsync("entrance", "ent.1")).GetProperty("move").GetString().ShouldBe("available");

        var shown = await ShownAsync();

        shown.GetProperty("isMain").GetBoolean().ShouldBeTrue();
        shown.GetProperty("far").GetBoolean().ShouldBeFalse();
        shown.GetProperty("distanceM").GetDouble().ShouldBe(111, 2);
        shown.GetProperty("from").GetProperty("latitude").GetDouble().ShouldBe(Cave.Latitude, 1e-9);
        shown.GetProperty("to").GetProperty("latitude").GetDouble().ShouldBe(Survey.Latitude, 1e-9);
        shown.GetProperty("to").GetProperty("altitudeM").GetDecimal().ShouldBe(1000m);
        (await PlaceAsync(world.EntranceId)).ShouldBe(Cave, "asking moves nothing");

        var moved = await MoveAsync(shown);

        moved.StatusCode.ShouldBe(HttpStatusCode.OK, await moved.Content.ReadAsStringAsync());
        (await moved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("distanceM").GetInt32().ShouldBe(0);
        (await PlaceAsync(world.EntranceId)).ShouldBe(Survey);
        (await PlaceAsync(world.CaveId)).ShouldBe(Survey, "the cave stands at its main entrance");
        var entrance = await world.World.World.DbAsync(db => db.CaveEntrances.AsNoTracking().SingleAsync(e => e.Id == world.EntranceId));
        entrance.Altitude.ShouldBe(1000m);
        entrance.PositionQuality.ShouldBe(PositionQuality.Unknown);
        entrance.IsMain.ShouldBeTrue();
    }

    [Fact]
    public async Task The_move_is_the_callers_edit_in_the_entrances_history_said_to_come_from_the_survey_and_can_be_put_back()
    {
        (await MoveAsync(await ShownAsync())).StatusCode.ShouldBe(HttpStatusCode.OK);

        var edit = (await world.World.World.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityId == world.EntranceId.ToString() && a.Action == AuditActions.Updated)
            .OrderByDescending(a => a.Id).ToListAsync()))
            .First(a => a.Changes!.Contains("\"Geom\""));
        edit.UserId.ShouldBe(world.OwnerId);
        edit.Source.ShouldBe(ChangeSource.Survey);
        var acts = await world.World.World.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.SurveyBindingChanged && a.EntityId == world.World.LinkId.ToString())
            .Select(a => a.Changes!).ToListAsync());
        acts.ShouldContain(c => c.Contains("\"move\""), "the repository's own history has the act too");

        var back = await world.Owner.PostAsJsonAsync("/api/v1/history/restore", new
        {
            entityType = "feature",
            entityId = world.EntranceId,
            auditEntryId = edit.Id,
            fields = new[] { "Geom" },
        });
        back.StatusCode.ShouldBe(HttpStatusCode.OK, await back.Content.ReadAsStringAsync());
        (await PlaceAsync(world.EntranceId)).ShouldBe(Cave);
        (await PlaceAsync(world.CaveId)).ShouldBe(Cave);
    }

    [Fact]
    public async Task Far_apart_moves_only_when_that_is_confirmed()
    {
        await StationAtAsync(Survey.Latitude + 0.05);
        var shown = await ShownAsync();
        shown.GetProperty("far").GetBoolean().ShouldBeTrue();

        var refused = await MoveAsync(shown);

        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe(DataOutCodes.Data.PositionImplausible);
        (await PlaceAsync(world.EntranceId)).ShouldBe(Cave);
        (await MoveAsync(shown, confirmFar: true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PlaceAsync(world.EntranceId)).Latitude.ShouldBe(Survey.Latitude + 0.05, 1e-9);
    }

    [Fact]
    public async Task A_place_that_changed_since_it_was_shown_is_not_moved_to()
    {
        var shown = await ShownAsync();
        await StationAtAsync(Survey.Latitude + 0.0005);

        var survey = await MoveAsync(shown);

        survey.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(survey)).ShouldBe(DataOutCodes.Data.StateChanged);
        (await PlaceAsync(world.EntranceId)).ShouldBe(Cave);

        shown = await ShownAsync();
        (await MoveAsync(shown)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await MoveAsync(shown)).StatusCode.ShouldBe(HttpStatusCode.Conflict, "the entrance is not where it was shown any more");
        (await MoveAsync(null)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Without_a_coordinate_system_a_station_or_a_binding_there_is_nothing_to_move_to()
    {
        await world.World.World.DbAsync(db => db.PipelineStationBindings.Where(b => b.PipelineProjectId == world.World.LinkId && b.StationName == "ent.1")
            .ExecuteUpdateAsync(set => set.SetProperty(b => b.Present, false)));
        await RefusedAsync("station_gone", DataOutCodes.Data.StationGone);
        await world.ModelReadAsync(world.Model.Id);
        (await world.StationAsync("entrance", "ent.1")).GetProperty("move").GetString().ShouldBe("available");

        await world.World.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == world.Release.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Figures, """{"main":{"lengthM":12.5,"georeferenced":false}}""")));
        await RefusedAsync("not_georeferenced", DataOutCodes.Data.NotGeoreferenced);

        (await world.ActAsync("ent.1", new { action = "unbind" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await RefusedAsync(null, DataOutCodes.Data.StateChanged);

        // A lead is a point its people place by hand.
        var lead = await world.Owner.GetAsync($"{world.Data}/stations/{(await world.BindingAsync("lead.1")).Id}/move");
        lead.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PlaceAsync(world.EntranceId)).ShouldBe(Cave);
    }

    [Fact]
    public async Task Without_an_account_or_the_right_to_edit_the_repository_nothing_is_shown()
    {
        var path = await PathAsync();
        using var anonymous = world.World.World.Factory.CreateClient();
        (await anonymous.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PutAsJsonAsync(path, new { seen = "x" })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var viewer = await world.World.World.AddAsync("move-viewer", GlobalRoles.Viewer);
        await world.World.AllowOnLinkAsync(viewer.Id, AccessAction.Read);
        (await viewer.Client.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.Client.PutAsJsonAsync(path, new { seen = "x" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Editing_the_repository_moves_no_entrance_and_a_rule_on_the_main_entrance_does_not_move_the_cave()
    {
        var binder = await world.World.World.AddAsync("move-binder", GlobalRoles.Viewer);
        await world.World.AllowOnLinkAsync(binder.Id, AccessAction.Read | AccessAction.Write);
        await AssertNeedsAsync(binder.Client, "entrance");

        await RuleAsync(world.EntranceId, binder.Id, AccessAction.Read | AccessAction.Write);
        await AssertNeedsAsync(binder.Client, "cave");

        // Another entrance of the cave is not where the cave stands: the rule on it is enough.
        var side = await StationTestWorld.EntranceAsync(world.World, world.CaveId, (Cave.Longitude + 0.0005, Cave.Latitude), "Invented side entrance");
        (await world.ActAsync("ent.1", new { action = "unbind" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.ActAsync("ent.1", new { action = "bind", featureId = side })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await AssertNeedsAsync(binder.Client, "entrance");
        await RuleAsync(side, binder.Id, AccessAction.Read | AccessAction.Write);
        (await world.StationAsync("entrance", "ent.1", binder.Client)).GetProperty("move").GetString().ShouldBe("available");
        (await MoveAsync(await ShownAsync(binder.Client), client: binder.Client)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PlaceAsync(side)).ShouldBe(Survey);
        (await PlaceAsync(world.CaveId)).ShouldBe(Cave);
    }

    [Fact]
    public async Task A_protected_entrances_place_is_not_told_by_the_move_to_somebody_who_may_not_place_it()
    {
        var binder = await world.World.World.AddAsync("move-blind", GlobalRoles.Editor);
        await world.World.AllowOnLinkAsync(binder.Id, AccessAction.Read | AccessAction.Write);
        await RuleAsync(world.EntranceId, binder.Id, AccessAction.Read | AccessAction.Write);
        await RuleAsync(world.CaveId, binder.Id, AccessAction.Read | AccessAction.Write);
        await world.World.World.DbAsync(db => db.Features.Where(f => f.Id == world.EntranceId).ExecuteUpdateAsync(set => set
            .SetProperty(f => f.LocationProtected, true)
            .SetProperty(f => f.IsProtectedEffective, true)));

        var path = await PathAsync();
        foreach (var answer in new[] { await binder.Client.GetAsync(path), await binder.Client.PutAsJsonAsync(path, new { seen = "x", confirmFar = true }) })
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            var body = await answer.Content.ReadAsStringAsync();
            body.ShouldContain("entrance.location_forbidden");
            body.ShouldNotContain("45.4");
        }

        (await world.StationAsync("entrance", "ent.1", binder.Client)).GetProperty("move").GetString().ShouldBe("no_right");
        (await PlaceAsync(world.EntranceId)).ShouldBe(Cave);
        (await ShownAsync()).GetProperty("isMain").GetBoolean().ShouldBeTrue("its owner still places it");
    }

    private async Task<string> PathAsync() => $"{world.Data}/stations/{(await world.BindingAsync("ent.1")).Id}/move";

    private async Task<JsonElement> ShownAsync(HttpClient? client = null)
    {
        var answer = await (client ?? world.Owner).GetAsync(await PathAsync());
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());
        return await answer.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<HttpResponseMessage> MoveAsync(JsonElement? shown, bool confirmFar = false, HttpClient? client = null) =>
        await (client ?? world.Owner).PutAsJsonAsync(await PathAsync(), new { seen = shown?.GetProperty("seen").GetString() ?? "", confirmFar });

    /// <summary>The list says why the entrance cannot be moved, and the preview and the move refuse with the code.</summary>
    private async Task RefusedAsync(string? offered, string code)
    {
        (await world.StationAsync("entrance", "ent.1")).GetProperty("move").GetString().ShouldBe(offered);
        var path = await PathAsync();
        foreach (var answer in new[] { await world.Owner.GetAsync(path), await world.Owner.PutAsJsonAsync(path, new { seen = "x", confirmFar = true }) })
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe(code);
        }
    }

    private async Task AssertNeedsAsync(HttpClient client, string needs)
    {
        (await world.StationAsync("entrance", "ent.1", client)).GetProperty("move").GetString().ShouldBe("no_right");
        var path = await PathAsync();
        foreach (var answer in new[] { await client.GetAsync(path), await client.PutAsJsonAsync(path, new { seen = "x", confirmFar = true }) })
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("needs").GetString().ShouldBe(needs);
        }
    }

    private Task RuleAsync(Guid featureId, Guid userId, AccessAction actions) => world.World.World.DbAsync(async db =>
    {
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = userId,
            Effect = AccessEffect.Allow,
            Domain = AccessDomain.Features,
            Actions = actions,
            ScopeKind = AccessScopeKind.Object,
            ScopeFeatureId = featureId,
        });
        await db.SaveChangesAsync();
    });

    /// <summary>The survey fixed elsewhere: its entrance station at another latitude.</summary>
    private Task StationAtAsync(double latitude) => world.World.World.DbAsync(async db =>
    {
        var station = await db.SurveyStations.SingleAsync(s => s.SurveyModelId == world.Model.Id && s.Name == "ent.1");
        station.Position = new Point(new CoordinateZ(Survey.Longitude, latitude, 1000)) { SRID = 4326 };
        await db.SaveChangesAsync();
    });

    private Task<(double Longitude, double Latitude)> PlaceAsync(Guid featureId) => world.World.World.DbAsync(async db =>
    {
        var point = (Point)(await db.Features.AsNoTracking().Where(f => f.Id == featureId).Select(f => f.Geom).SingleAsync())!;
        return (point.X, point.Y);
    });
}
