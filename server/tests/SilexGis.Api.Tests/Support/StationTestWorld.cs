// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Pipelines.Data;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// A repository whose survey is published as data and whose model's stations carry the entrance and
/// continuation flags, over a cave with one entrance: release 1 publishes the export of target
/// <c>main</c> and a Loch model of it, the reading is allowed, and the model's reading has ended, so
/// the station evidence was taken by the observer as a publication's reading would take it.
/// </summary>
/// <remarks>
/// The model's stations are <c>ent.1</c> at <see cref="StationsAt"/>, <c>lead.1</c> about twenty
/// metres from it, an unnamed continuation and a plain station (<see cref="DataOutTestData.FlaggedModelSlotAsync"/>).
/// The cave's entrance — and so the cave's own point — is at <see cref="CaveAt"/>. Every account,
/// cave, repository and place is invented.
/// </remarks>
internal sealed class StationTestWorld : IAsyncDisposable
{
    public const string Target = "main";

    private StationTestWorld(PublishingWorld world, PipelineRelease release, PipelinePublication publication, SurveyModel model,
        Guid entranceId, (double Longitude, double Latitude) caveAt, (double Longitude, double Latitude) stationsAt)
    {
        World = world;
        Release = release;
        Publication = publication;
        Model = model;
        EntranceId = entranceId;
        CaveAt = caveAt;
        StationsAt = stationsAt;
    }

    public PublishingWorld World { get; }

    public PipelineRelease Release { get; }

    public PipelinePublication Publication { get; }

    public SurveyModel Model { get; }

    /// <summary>The cave's one entrance, its main one.</summary>
    public Guid EntranceId { get; }

    public (double Longitude, double Latitude) CaveAt { get; }

    public (double Longitude, double Latitude) StationsAt { get; }

    public Guid CaveId => World.CaveId;

    public HttpClient Owner => World.World["owner"].Client;

    public Guid OwnerId => World.World["owner"].Id;

    public string Data => $"/api/v1/pipeline-projects/{World.LinkId}/data";

    /// <summary>
    /// The world, its cave's entrance at <paramref name="caveAt"/> and the flagged stations about
    /// <paramref name="stationsAt"/>; by default the two coincide.
    /// </summary>
    public static async Task<StationTestWorld> CreateAsync(
        string connectionString, (double Longitude, double Latitude)? caveAt = null, (double Longitude, double Latitude)? stationsAt = null,
        bool georeferenced = true, string? bind = null)
    {
        var cave = caveAt ?? (25.4321, 45.4321);
        var stations = stationsAt ?? cave;
        var world = await PublishingWorld.CreateAsync(connectionString);
        var release = await world.ReleaseAsync(new MadeUpOutput(Target, "db", "data", InventedSqlExport.Of(), "main/out.sql"));
        if (bind is not null)
        {
            await world.World.DbAsync(db => db.PipelineReleaseOutputs
                .Where(o => o.PipelineReleaseId == release.Id && o.OutputId == "db")
                .ExecuteUpdateAsync(set => set.SetProperty(o => o.Publish, bind)));
        }

        if (!georeferenced)
        {
            await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.Figures, """{"main":{"lengthM":12.5,"georeferenced":false}}""")));
        }

        await world.PublishAsync(1);
        var publication = await world.PublicationAsync(1);
        await world.World.DbAsync(db => DataOutTestData.EvidenceAsync(db, publication, Target, world.World["owner"].Id));
        var entrance = await EntranceAsync(world, world.CaveId, cave, "Invented entrance");
        var (model, _) = await world.World.DbAsync(db => DataOutTestData.FlaggedModelSlotAsync(
            db, world.LinkId, world.CaveId, world.World["owner"].Id, Target, "lox", stations, release, publication));
        await world.World.DbAsync(db => db.SurveyModels.Where(m => m.Id == model.Id).ExecuteUpdateAsync(set => set
            .SetProperty(m => m.Status, SurveyModelStatus.Ready)
            .SetProperty(m => m.ReaderVersion, 1)));
        var built = new StationTestWorld(world, release, publication, model, entrance, cave, stations);
        await built.ModelReadAsync(model.Id);
        return built;
    }

    /// <summary>A further entrance of a cave, through the entrances' own route, as the cave's owner.</summary>
    public static async Task<Guid> EntranceAsync(PublishingWorld world, Guid caveId, (double Longitude, double Latitude) at, string name)
    {
        var type = await world.World.DbAsync(db => db.EntranceTypes.Select(t => t.Id).FirstAsync());
        var made = await world.World["owner"].Client.PostAsJsonAsync($"/api/v1/caves/{caveId}/entrances", new
        {
            name,
            entranceTypeId = type,
            isMain = false,
            geom = new { type = "Point", coordinates = new[] { at.Longitude, at.Latitude } },
            positionQuality = "Gps",
        });
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        return (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>What a model's reading's end tells its observers — here only the data's.</summary>
    public async Task ModelReadAsync(Guid modelId, bool succeeded = true)
    {
        await using var scope = World.Services.CreateAsyncScope();
        var observer = scope.ServiceProvider.GetServices<ISurveyModelReadObserver>().OfType<StationEvidenceObserver>().ShouldHaveSingleItem();
        await observer.ReadEndedAsync(modelId, succeeded, CancellationToken.None);
    }

    /// <summary>The stations of one kind as the list answers them, to the owner unless another client is given.</summary>
    public async Task<JsonElement> StationsAsync(string kind, HttpClient? client = null, string? state = null)
    {
        var answer = await (client ?? Owner).GetAsync($"{Data}/stations?kind={kind}" + (state is null ? string.Empty : $"&state={state}"));
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());
        return await answer.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>The one row of a station, by its name.</summary>
    public async Task<JsonElement> StationAsync(string kind, string name, HttpClient? client = null) =>
        (await StationsAsync(kind, client)).GetProperty("items").EnumerateArray()
            .Single(r => r.GetProperty("stationName").GetString() == name);

    /// <summary>The binding row of a station, by its name.</summary>
    public Task<PipelineStationBinding> BindingAsync(string name) =>
        World.World.DbAsync(db => db.PipelineStationBindings.AsNoTracking()
            .SingleAsync(b => b.PipelineProjectId == World.LinkId && b.StationName == name));

    public async Task<HttpResponseMessage> ActAsync(string name, object body, HttpClient? client = null) =>
        await (client ?? Owner).PutAsJsonAsync($"{Data}/stations/{(await BindingAsync(name)).Id}", body);

    public ValueTask DisposeAsync() => World.DisposeAsync();
}
