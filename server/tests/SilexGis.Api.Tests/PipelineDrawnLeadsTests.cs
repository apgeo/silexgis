// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Data;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// The continuations drawn on a survey's maps, read from the list the compile writes of them into the
/// leads' own list: with their text and the station near them, found again at the next reading,
/// added as a point only when a person says so, and never changed by a reading once decided.
/// </summary>
/// <remarks>
/// The model's stations are <c>ent.1</c>, <c>lead.1</c> — flagged as a continuation — and
/// <c>plain.1</c>; the export names the surveys <c>plain</c> and <c>lead</c> of an invented cave.
/// Every list is written by the test in the compiler's form.
/// </remarks>
public sealed class PipelineDrawnLeadsTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Plain = "Survey plain";
    private const string Flagged = "Survey lead";

    private static readonly byte[] Export = InventedSqlExport.Of(
        new InventedSqlExport.Session("plain", "2024-08-03", 15.5m, "Ion A."),
        new InventedSqlExport.Session("lead", "2024-08-04", 7m, "Ion A."));

    private StationTestWorld world = null!;

    public async ValueTask InitializeAsync() => world = await StationTestWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task Drawn_continuations_are_listed_with_their_text_and_the_station_near_them_beside_the_flagged_ones()
    {
        await ReadAsync(
            ("Tight, <b>draught</b>", "8.0", Plain, "1"),
            ("Nowhere in the model", "", Plain, "77"),
            ("Said of the station", "", Flagged, "1"));

        var items = (await world.StationsAsync("lead")).GetProperty("items").EnumerateArray().ToList();

        items.Count.ShouldBe(3);
        var drawn = items.Single(i => Text(i) == "Tight, draught");
        drawn.GetProperty("source").GetString().ShouldBe("drawing");
        drawn.GetProperty("stationName").GetString().ShouldBe("plain.1");
        drawn.GetProperty("surveyPath").GetString().ShouldBe(Plain);
        drawn.GetProperty("exploredM").GetDecimal().ShouldBe(8m);
        drawn.GetProperty("verdict").GetString().ShouldBe("new");
        var lost = items.Single(i => Text(i) == "Nowhere in the model");
        lost.GetProperty("stationName").GetString().ShouldBe("");
        lost.GetProperty("verdict").ValueKind.ShouldBe(JsonValueKind.Null);
        lost.GetProperty("caveDistanceM").ValueKind.ShouldBe(JsonValueKind.Null);
        var station = items.Single(i => i.GetProperty("source").GetString() == "station");
        station.GetProperty("stationName").GetString().ShouldBe("lead.1");
        Text(station).ShouldBe("Said of the station");
        var target = await TargetAsync();
        target.GetProperty("drawnLeads").GetString().ShouldBe("read");
        target.GetProperty("drawnLeadsUnreadable").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task A_drawn_lead_becomes_a_private_point_of_the_cave_with_its_text_only_when_a_person_adds_it()
    {
        await ReadAsync(("Tight, draught", "8.0", Plain, "1"), ("Second way on", "", Plain, "1"));
        (await PointsAsync()).ShouldBeEmpty("a reading makes no point");

        var made = await ActAsync("Tight, draught", new { action = "create", name = "Invented way on" });

        made.StatusCode.ShouldBe(HttpStatusCode.OK, await made.Content.ReadAsStringAsync());
        var point = (await PointsAsync()).ShouldHaveSingleItem();
        point.Description.ShouldBe("Tight, draught");
        point.Visibility.ShouldBe(Visibility.Private);
        point.AncestorIds.ShouldContain(world.CaveId);
        var station = await world.World.World.DbAsync(db => db.SurveyStations.AsNoTracking()
            .SingleAsync(s => s.SurveyModelId == world.Model.Id && s.Name == "plain.1"));
        point.Geom!.Coordinate.X.ShouldBe(station.Position.X, 1e-9);
        point.Geom!.Coordinate.Y.ShouldBe(station.Position.Y, 1e-9);

        // The other lead at that station is not said to be the point just made.
        var second = await ItemAsync("Second way on");
        second.GetProperty("verdict").GetString().ShouldBe("new");
        second.GetProperty("nearest").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_lead_with_no_station_near_it_can_be_ignored_and_not_added()
    {
        await ReadAsync(("Nowhere in the model", "", Plain, "77"));

        foreach (var body in new object[] { new { action = "create", name = "x" }, new { action = "bind", featureId = world.EntranceId } })
        {
            var refused = await ActAsync("Nowhere in the model", body);
            refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe(DataOutCodes.Data.NoStation);
        }

        (await ActAsync("Nowhere in the model", new { action = "ignore" })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_later_list_finds_the_same_leads_again_and_undoes_no_decision()
    {
        await ReadAsync(("Added", "", Plain, "1"), ("Ignored", "", Plain, "1"), ("Open", "", Plain, "1"), ("Open and dug", "", Plain, "1"));
        (await ActAsync("Added", new { action = "create", name = "Invented way on" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ActAsync("Ignored", new { action = "ignore" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var before = await RowsAsync();

        // The point is checked by the club; the next build moves one lead's nearest station and drops one.
        await world.World.World.DbAsync(db => db.Features.Where(f => f.Id == before["Added"].FeatureId)
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.Properties, """{"state":"closed"}""")));
        await ReadAsync(("Ignored", "3.0", Plain, "1"), ("Added", "", Plain, "88"), ("Open", "", Plain, "1"), ("New", "", Plain, "1"));

        var after = await RowsAsync();
        after.Keys.Order().ShouldBe(["Added", "Ignored", "New", "Open"]);
        foreach (var text in new[] { "Added", "Ignored", "Open" })
        {
            after[text].Id.ShouldBe(before[text].Id);
            after[text].State.ShouldBe(before[text].State);
            after[text].FeatureId.ShouldBe(before[text].FeatureId);
            after[text].Present.ShouldBeTrue();
        }

        after["Ignored"].ExploredM.ShouldBe(3m);
        (await PointsAsync()).ShouldHaveSingleItem().Properties.ShouldContain("closed");

        // Gone from the drawings: a decided one stays and says so, an open one goes.
        await ReadAsync(("New", "", Plain, "1"));
        after = await RowsAsync();
        after.Keys.Order().ShouldBe(["Added", "Ignored", "New"]);
        after["Added"].Present.ShouldBeFalse();
        after["Added"].State.ShouldBe(PipelineEvidenceState.Bound);
        (await PointsAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_list_that_cannot_be_read_keeps_the_leads_before_it_and_fails_no_reading()
    {
        await ReadAsync(("Kept", "", Plain, "1"));

        await ReadFileAsync(Encoding.UTF8.GetBytes("<html><body>nothing of the kind</body></html>"));

        (await RowsAsync()).Keys.ShouldBe(["Kept"]);
        var target = await TargetAsync();
        target.GetProperty("exportStatus").GetString().ShouldBe("ready");
        target.GetProperty("drawnLeads").GetString().ShouldBe("failed");
        target.GetProperty("drawnLeadsError").GetString().ShouldBe(DataOutCodes.Data.DrawnUnreadable);
    }

    [Fact]
    public async Task A_release_with_no_list_has_no_drawn_leads_and_a_target_that_asks_for_no_leads_reads_none()
    {
        (await TargetAsync()).GetProperty("drawnLeads").GetString().ShouldBe("none");
        await ReadAsync(("Drawn", "", Plain, "1"));

        await world.World.World.DbAsync(db => db.PipelineReleaseOutputs
            .Where(o => o.PipelineReleaseId == world.Release.Id && o.OutputId == "db")
            .ExecuteUpdateAsync(set => set.SetProperty(o => o.Publish, """{"to":"data","bind":{"leads":"off"}}""")));
        await RunAsync(again: true);

        (await RowsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_end_of_the_models_reading_reads_a_list_that_was_waiting_for_its_stations()
    {
        await world.World.World.DbAsync(db => db.PipelineDataStates.Where(s => s.PipelineProjectId == world.World.LinkId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.StationsModelId, (Guid?)null).SetProperty(s => s.StationsReadAt, (DateTimeOffset?)null)));
        await ReadAsync(("Waiting", "", Plain, "1"));
        (await RowsAsync()).ShouldBeEmpty();
        (await TargetAsync()).GetProperty("drawnLeads").GetString().ShouldBe("waiting");

        await world.ModelReadAsync(world.Model.Id);
        await RunQueuedAsync();

        (await RowsAsync())["Waiting"].StationName.ShouldBe("plain.1");

        // Read against that reading of the model, the same list is not read once more.
        await world.ModelReadAsync(world.Model.Id);
        await RunQueuedAsync();
        (await TargetAsync()).GetProperty("drawnLeads").GetString().ShouldBe("read");
    }

    [Fact]
    public async Task A_model_read_again_leaves_the_drawn_leads_where_they_are()
    {
        await ReadAsync(("Drawn", "", Plain, "1"));

        await world.ModelReadAsync(world.Model.Id);

        (await RowsAsync())["Drawn"].Present.ShouldBeTrue();
    }

    private static string? Text(JsonElement row) => row.GetProperty("text").GetString();

    private async Task<JsonElement> ItemAsync(string text) =>
        (await world.StationsAsync("lead")).GetProperty("items").EnumerateArray().Single(i => Text(i) == text);

    private async Task<HttpResponseMessage> ActAsync(string text, object body) =>
        await world.Owner.PutAsJsonAsync($"{world.Data}/stations/{(await RowsAsync())[text].Id}", body);

    private async Task<JsonElement> TargetAsync() =>
        (await world.Owner.GetFromJsonAsync<JsonElement>(world.Data)).GetProperty("targets").EnumerateArray()
            .Single(t => t.GetProperty("targetId").GetString() == StationTestWorld.Target);

    /// <summary>The drawn rows of the link, by their text.</summary>
    private async Task<Dictionary<string, PipelineStationBinding>> RowsAsync() =>
        (await world.World.World.DbAsync(db => db.PipelineStationBindings.AsNoTracking()
            .Where(b => b.PipelineProjectId == world.World.LinkId && b.Source == PipelineStationSource.Drawing).ToListAsync()))
            .ToDictionary(b => b.LeadText!);

    private Task<List<Feature>> PointsAsync() => world.World.World.DbAsync(db => db.Features.AsNoTracking()
        .Where(f => f.AncestorIds.Contains(world.CaveId) && f.Kind == FeatureKind.Generic && f.DeletedAt == null).ToListAsync());

    /// <summary>The list as the compiler writes it, published with the export and read.</summary>
    private Task ReadAsync(params (string Text, string Explored, string Survey, string Station)[] rows)
    {
        var html = new StringBuilder("<html>\n<body>\n<table>\n<tr><th align=\"left\">Comment</th><th align=\"right\">Explored</th><th align=\"left\">Survey</th><th align=\"right\">Station</th></tr>\n");
        foreach (var (text, explored, survey, station) in rows)
        {
            html.Append($"<tr id=\"\"><td align=\"left\">{text}</td><td align=\"right\">{(explored.Length == 0 ? "&nbsp;" : explored)}</td><td align=\"left\">{survey}</td><td align=\"right\">{station}</td></tr>\n");
        }

        return ReadFileAsync(Encoding.UTF8.GetBytes(html.Append("</table>\n</body>\n</html>\n").ToString()));
    }

    /// <summary>Puts the export and the list into the release that is live, as its build would have, and reads them.</summary>
    private async Task ReadFileAsync(byte[] list)
    {
        await PutAsync("db", null, "data", Export);
        await PutAsync("continuations", PipelineDataReads.ContinuationListExport, "none", list);
        await RunAsync(again: false);
    }

    private async Task PutAsync(string output, string? export, string to, byte[] content)
    {
        using var bytes = new MemoryStream(content);
        var blob = await world.World.Services.GetRequiredService<PipelineArtefactStore>().PutAsync(bytes, long.MaxValue, CancellationToken.None);
        await world.World.World.DbAsync(async db =>
        {
            var row = await db.PipelineReleaseOutputs.FirstOrDefaultAsync(o => o.PipelineReleaseId == world.Release.Id && o.OutputId == output);
            if (row is null)
            {
                row = new PipelineReleaseOutput
                {
                    PipelineReleaseId = world.Release.Id,
                    TargetId = StationTestWorld.Target,
                    OutputId = output,
                    Export = export,
                    Path = "main/" + output,
                    Sha256 = blob.Sha256,
                    Publish = $$"""{"to":"{{to}}"}""",
                };
                db.PipelineReleaseOutputs.Add(row);
            }

            row.Sha256 = blob.Sha256;
            row.SizeBytes = blob.SizeBytes;
            await db.SaveChangesAsync();
        });
    }

    private async Task RunAsync(bool again)
    {
        await world.World.World.DbAsync(async db =>
        {
            await PipelineDataReads.QueueLiveAsync(db, world.World.LinkId, [StationTestWorld.Target], again, CancellationToken.None);
            await db.SaveChangesAsync();
        });
        await RunQueuedAsync();
    }

    private async Task RunQueuedAsync()
    {
        foreach (var job in (await QueuedJob.OfKindAsync(world.World.Services, ProcessingJobKinds.PipelineDataRead))
            .Where(j => j.Status == ProcessingJobStatus.Queued && PipelineDataReads.Payload(j)!.PublicationId == world.Publication.Id))
        {
            await QueuedJob.RunAsync(world.World.Services, job.Id);
        }
    }
}
