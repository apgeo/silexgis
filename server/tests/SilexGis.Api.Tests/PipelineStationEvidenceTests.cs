// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Api.Tests;

/// <summary>
/// The station evidence a model's reading leaves: the named entrance and continuation stations as
/// rows a person decides, the unnamed ones only counted; taken again by every reading of the model
/// it came from and by nothing else; marked gone, never forgotten, when a decided station leaves the
/// survey; and taken from another model only when a person says so, after seeing what it would cost.
/// </summary>
/// <remarks>Every account, cave, repository and place is invented.</remarks>
public sealed class PipelineStationEvidenceTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private readonly List<StationTestWorld> worlds = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var world in worlds)
        {
            await world.DisposeAsync();
        }
    }

    private async Task<StationTestWorld> WorldAsync(string? bind = null)
    {
        var world = await StationTestWorld.CreateAsync(postgres.ConnectionString, bind: bind);
        worlds.Add(world);
        return world;
    }

    [Fact]
    public async Task A_reading_takes_the_named_entrances_and_leads_and_counts_the_unnamed()
    {
        var world = await WorldAsync();

        var rows = await RowsAsync(world);
        rows.Select(r => (r.StationName, r.Kind, r.Present, r.State)).OrderBy(r => r.StationName).ShouldBe(
        [
            ("ent.1", PipelineStationKind.Entrance, true, PipelineEvidenceState.Open),
            ("lead.1", PipelineStationKind.Lead, true, PipelineEvidenceState.Open),
        ]);
        var target = await TargetAsync(world);
        target.GetProperty("unnamedStations").GetInt32().ShouldBe(1);
        target.GetProperty("stationsFromOutput").GetString().ShouldBe("lox");
        target.GetProperty("stationsModelGone").GetBoolean().ShouldBeFalse();

        // Read again, the same rows: one per station, however often.
        await world.ModelReadAsync(world.Model.Id);
        (await RowsAsync(world)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_kind_the_file_turns_off_is_not_taken()
    {
        var world = await WorldAsync(bind: """{"to":"data","title":"db","bind":{"leads":"off"}}""");

        (await RowsAsync(world)).Select(r => r.StationName).ShouldBe(["ent.1"]);
        (await TargetAsync(world)).GetProperty("unnamedStations").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task Nothing_is_taken_while_the_reading_is_not_allowed()
    {
        var world = await WorldAsync();
        await world.World.World.DbAsync(async db =>
        {
            await db.PipelineStationBindings.Where(b => b.PipelineProjectId == world.World.LinkId).ExecuteDeleteAsync();
            await db.PipelineDataStates.Where(s => s.PipelineProjectId == world.World.LinkId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.AllowedAt, (DateTimeOffset?)null).SetProperty(s => s.StationsModelId, (Guid?)null));
        });

        await world.ModelReadAsync(world.Model.Id);

        (await RowsAsync(world)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_station_gone_from_the_survey_is_marked_gone_when_decided_and_forgotten_when_not()
    {
        var world = await WorldAsync();
        (await world.ActAsync("ent.1", new { action = "bind", featureId = world.EntranceId })).StatusCode.ShouldBe(HttpStatusCode.OK);

        // A failed reading leaves everything as it was, even when the model's stations changed.
        await RemoveStationsAsync(world, world.Model.Id, "ent.1", "lead.1");
        await world.ModelReadAsync(world.Model.Id, succeeded: false);
        (await RowsAsync(world)).Count(r => r.Present).ShouldBe(2);

        await world.ModelReadAsync(world.Model.Id);

        var rows = await RowsAsync(world);
        rows.Select(r => (r.StationName, r.Present, r.State)).ShouldBe([("ent.1", false, PipelineEvidenceState.Bound)]);
        (await world.StationsAsync("entrance", state: "gone")).GetProperty("items").GetArrayLength().ShouldBe(1);

        // A gone station takes no new decision; its binding can still be undone.
        var refused = await world.ActAsync("ent.1", new { action = "ignore" });
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBeOneOf(DataOutCodes.Data.StateChanged, DataOutCodes.Data.StationGone);
        (await world.ActAsync("ent.1", new { action = "unbind" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.ActAsync("ent.1", new { action = "create", name = "Invented entrance" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Another_models_reading_takes_nothing_and_a_person_switches_the_source_after_a_preview()
    {
        var world = await WorldAsync();
        (await world.ActAsync("ent.1", new { action = "bind", featureId = world.EntranceId })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var other = await SecondModelAsync(world);

        await world.ModelReadAsync(other);

        var before = await TargetAsync(world);
        before.GetProperty("stationsFromOutput").GetString().ShouldBe("lox");
        before.GetProperty("stationsOtherOutputs").EnumerateArray().Select(o => o.GetString()).ShouldBe(["3d"]);
        (await RowsAsync(world)).Single(r => r.StationName == "ent.1").Present.ShouldBeTrue();

        var source = $"{world.Data}/stations/source";
        var preview = await world.Owner.PostAsJsonAsync(source, new { target = StationTestWorld.Target, output = "3d", preview = true });
        preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("boundMissing").GetInt32().ShouldBe(1);
        (await TargetAsync(world)).GetProperty("stationsFromOutput").GetString().ShouldBe("lox");

        var taken = await world.Owner.PostAsJsonAsync(source, new { target = StationTestWorld.Target, output = "3d" });
        taken.StatusCode.ShouldBe(HttpStatusCode.OK, await taken.Content.ReadAsStringAsync());
        var answer = await taken.Content.ReadFromJsonAsync<JsonElement>();
        answer.GetProperty("boundMissing").GetInt32().ShouldBe(1);
        answer.GetProperty("data").GetProperty("targets")[0].GetProperty("stationsFromOutput").GetString().ShouldBe("3d");
        var rows = await RowsAsync(world);
        rows.Single(r => r.StationName == "ent.1").ShouldSatisfyAllConditions(
            r => r.Present.ShouldBeFalse(), r => r.State.ShouldBe(PipelineEvidenceState.Bound));
        rows.Single(r => r.StationName == "ent.one").State.ShouldBe(PipelineEvidenceState.Open);

        // From now on the Loch model's readings take nothing.
        await world.ModelReadAsync(world.Model.Id);
        (await RowsAsync(world)).Single(r => r.StationName == "ent.1").Present.ShouldBeFalse();

        var missing = await world.Owner.PostAsJsonAsync(source, new { target = StationTestWorld.Target, output = "nothing" });
        missing.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(missing)).ShouldBe(DataOutCodes.Data.NoModel);
    }

    [Fact]
    public async Task When_the_evidences_model_is_no_longer_published_its_rows_are_gone_and_nothing_else_is_taken()
    {
        var world = await WorldAsync();
        var other = await SecondModelAsync(world);
        await world.World.World.DbAsync(db => db.PipelineSlots
            .Where(s => s.PipelineProjectId == world.World.LinkId && s.OutputId == "lox")
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RetiredAt, DateTimeOffset.UtcNow)));

        await world.ModelReadAsync(other);

        (await RowsAsync(world)).ShouldAllBe(r => !r.Present);
        (await RowsAsync(world)).ShouldNotContain(r => r.StationName == "ent.one");
        (await TargetAsync(world)).GetProperty("stationsModelGone").GetBoolean().ShouldBeTrue();
        (await world.StationAsync("entrance", "ent.1")).GetProperty("present").GetBoolean().ShouldBeFalse();
    }

    private static Task<List<PipelineStationBinding>> RowsAsync(StationTestWorld world) =>
        world.World.World.DbAsync(db => db.PipelineStationBindings.AsNoTracking()
            .Where(b => b.PipelineProjectId == world.World.LinkId).OrderBy(b => b.StationName).ToListAsync());

    private static async Task<JsonElement> TargetAsync(StationTestWorld world) =>
        (await world.Owner.GetFromJsonAsync<JsonElement>(world.Data)).GetProperty("targets").EnumerateArray()
            .Single(t => t.GetProperty("targetId").GetString() == StationTestWorld.Target);

    private static Task RemoveStationsAsync(StationTestWorld world, Guid modelId, params string[] names) =>
        world.World.World.DbAsync(db => db.SurveyStations.Where(s => s.SurveyModelId == modelId && names.Contains(s.Name)).ExecuteDeleteAsync());

    /// <summary>A Survex model of the same target, published as <c>3d</c>, whose entrance station is spelled otherwise.</summary>
    private static async Task<Guid> SecondModelAsync(StationTestWorld world)
    {
        var (model, _) = await world.World.World.DbAsync(db => DataOutTestData.FlaggedModelSlotAsync(
            db, world.World.LinkId, world.CaveId, world.OwnerId, StationTestWorld.Target, "3d", world.StationsAt, world.Release, world.Publication));
        await world.World.World.DbAsync(async db =>
        {
            await db.SurveyModels.Where(m => m.Id == model.Id).ExecuteUpdateAsync(set => set
                .SetProperty(m => m.Format, SurveyModelFormat.Survex3d)
                .SetProperty(m => m.Status, SurveyModelStatus.Ready)
                .SetProperty(m => m.ReaderVersion, 1));
            await db.SurveyStations.Where(s => s.SurveyModelId == model.Id && s.Name == "ent.1")
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.Name, "ent.one"));
        });
        return model.Id;
    }
}
