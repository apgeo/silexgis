// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Data;

namespace SilexGis.Api.Tests;

/// <summary>
/// An output published as data: to the publication it is a download with no slot, and afterwards its
/// reading is queued — only for a target whose reading somebody allowed. A repository's own file asks,
/// and is allowed once by a person; a definition kept in SilexGIS is allowed by the save that keeps it.
/// </summary>
/// <remarks>Every account, cave, repository and file is invented; the export is the test's own text.</remarks>
public sealed class PipelineDataPublishTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly byte[] Export = InventedSqlExport.Of(new InventedSqlExport.Session("upper", "2024-08-03", 15.5m, "Ion A."));

    private PublishingWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PublishingWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task Data_is_published_as_a_download_with_no_slot_and_publishing_is_otherwise_as_it_was()
    {
        await world.ReleaseAsync(
            new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas")),
            new MadeUpOutput("main", "db", "data", Export, "main/out.sql"));

        var publication = await world.PublishAsync(1);

        PublishingWorld.Actions(publication).ShouldBe([("main", "atlas", "create", null), ("main", "db", "download", null)]);
        (await world.SlotsAsync()).Select(s => s.OutputId).ShouldBe(["atlas"]);
        (await world.LiveAsync()).ShouldBe(new Dictionary<string, int> { ["main"] = 1 });
    }

    [Fact]
    public async Task From_the_repositorys_file_the_reading_is_asked_and_nothing_is_queued_until_somebody_allows_it()
    {
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "db", "data", Export, "main/out.sql"));
        await FromTheRepositoryAsync(release);

        await world.PublishAsync(1);

        (await StateAsync("main")).Status.ShouldBe(PipelineDataStatus.Asked);
        (await ReadingsAsync()).ShouldBeEmpty();
        var data = await DataAsync();
        var target = data.GetProperty("targets").EnumerateArray().ShouldHaveSingleItem();
        target.GetProperty("asked").GetBoolean().ShouldBeTrue();
        target.GetProperty("allowed").GetBoolean().ShouldBeFalse();
        target.GetProperty("exportStatus").GetString().ShouldBe("asked");
        target.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()).ShouldBe(["persons", "sessions", "entrances", "leads"]);
        var link = await LinkAsync();
        link.GetProperty("data").GetProperty("asked").GetInt32().ShouldBe(1);
        link.GetProperty("can").GetProperty("bindData").GetBoolean().ShouldBeTrue();

        var allowed = await world.World["owner"].Client.PostAsJsonAsync($"/api/v1/pipeline-projects/{world.LinkId}/data/allow", new { target = "main" });
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync());

        var state = await StateAsync("main");
        state.AllowedBy.ShouldBe(world.World["owner"].Id);
        state.AllowedAt.ShouldNotBeNull();
        state.Status.ShouldBe(PipelineDataStatus.Queued);
        (await ReadingsAsync()).Count.ShouldBe(1);
        (await world.World.DbAsync(db => db.AuditEntries.AsNoTracking()
                .CountAsync(a => a.Action == AuditActions.SurveyDataAllowed && a.EntityId == world.LinkId.ToString())))
            .ShouldBe(1);

        // Allowed once: asking again is answered that nothing asks.
        var again = await world.World["owner"].Client.PostAsJsonAsync($"/api/v1/pipeline-projects/{world.LinkId}/data/allow", new { target = "main" });
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(again)).ShouldBe(DataOutCodes.Data.NotAsked);

        // And a later publication needs nobody's word.
        await world.ReleaseAsync(new MadeUpOutput("main", "db", "data", InventedSqlExport.Of(), "main/out.sql"));
        await world.PublishAsync(2);
        (await ReadingsAsync()).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Allowing_a_target_nothing_asks_for_is_refused_and_a_reader_may_not_allow()
    {
        var nothing = await world.World["owner"].Client.PostAsJsonAsync($"/api/v1/pipeline-projects/{world.LinkId}/data/allow", new { target = "main" });
        nothing.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(nothing)).ShouldBe(DataOutCodes.Data.NotAsked);

        var invalid = await world.World["owner"].Client.PostAsJsonAsync($"/api/v1/pipeline-projects/{world.LinkId}/data/allow", new { target = "Not A Target" });
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // A viewer given Read on the link sees its data and may not allow its reading.
        var viewer = await world.World.AddAsync("data-viewer", GlobalRoles.Viewer);
        await world.AllowOnLinkAsync(viewer.Id, AccessAction.Read);
        var reader = await viewer.Client.PostAsJsonAsync($"/api/v1/pipeline-projects/{world.LinkId}/data/allow", new { target = "main" });
        reader.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.Client.GetAsync($"/api/v1/pipeline-projects/{world.LinkId}/data")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var anonymous = await world.World.Anonymous.GetAsync($"/api/v1/pipeline-projects/{world.LinkId}/data");
        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Saving_a_definition_that_reads_data_in_the_settings_allows_it_and_the_next_publication_queues_the_reading()
    {
        var row = await world.LinkRowAsync();
        var definition = new JsonObject
        {
            ["version"] = 1,
            ["kind"] = "therion-project",
            ["targets"] = new JsonArray(new JsonObject
            {
                ["id"] = "main",
                ["thconfig"] = "thconfig",
                ["outputs"] = new JsonArray(
                    "lox",
                    new JsonObject
                    {
                        ["id"] = "db",
                        ["export"] = new JsonObject { ["type"] = "database", ["format"] = "sql" },
                        ["publish"] = new JsonObject { ["to"] = "data" },
                    }),
            }),
        };
        var saved = await world.World["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{world.LinkId}", new
        {
            name = row.Name,
            repositoryUrl = row.RepositoryUrl,
            branch = row.Branch,
            clearToken = false,
            watching = false,
            definition,
        });
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

        var state = await StateAsync("main");
        state.AllowedBy.ShouldBe(world.World["owner"].Id);
        state.AllowedAt.ShouldNotBeNull();
        (await ReadingsAsync()).ShouldBeEmpty("nothing is published yet");

        await world.ReleaseAsync(new MadeUpOutput("main", "db", "data", Export, "main/out.sql"));
        await world.PublishAsync(1);
        (await ReadingsAsync()).Count.ShouldBe(1);
        (await StateAsync("main")).Status.ShouldBe(PipelineDataStatus.Queued);
    }

    [Fact]
    public async Task One_reading_is_queued_per_covered_target_that_is_allowed_and_the_others_ask()
    {
        await world.World.DbAsync(async db =>
        {
            var state = await PipelineDataReads.StateAsync(db, world.LinkId, "main", CancellationToken.None);
            state.AllowedAt = DateTimeOffset.UtcNow;
            state.AllowedBy = world.World["owner"].Id;
            await db.SaveChangesAsync();
        });
        var release = await world.ReleaseAsync(
            new MadeUpOutput("main", "db", "data", Export, "main/out.sql"),
            new MadeUpOutput("side", "db", "data", Export, "side/out.sql"),
            new MadeUpOutput("third", "db", "data", Export, "third/out.sql"));
        await FromTheRepositoryAsync(release);

        await world.PublishAsync(1, targets: ["main", "side"]);

        var readings = await ReadingsAsync();
        readings.Select(j => PipelineDataReads.Payload(j)!.TargetId).ShouldBe(["main"]);
        (await StateAsync("side")).Status.ShouldBe(PipelineDataStatus.Asked);
        (await world.World.DbAsync(db => db.PipelineDataStates.AsNoTracking().AnyAsync(s => s.PipelineProjectId == world.LinkId && s.TargetId == "third")))
            .ShouldBeFalse("a target the publication does not cover is not asked about");
    }

    [Fact]
    public async Task A_publication_that_did_not_apply_queues_nothing_whoever_calls()
    {
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "db", "data", Export, "main/out.sql"));
        await world.World.DbAsync(async db =>
        {
            var state = await PipelineDataReads.StateAsync(db, world.LinkId, "main", CancellationToken.None);
            state.AllowedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            var failed = await PublishingTestData.PublicationAsync(db, release, world.PublisherId, status: PipelinePublicationStatus.Failed);
            await PipelineDataReads.QueueAsync(db, failed, CancellationToken.None);
            await db.SaveChangesAsync();
        });

        (await ReadingsAsync()).ShouldBeEmpty();
        (await StateAsync("main")).Status.ShouldBe(PipelineDataStatus.Never);
    }

    [Fact]
    public void The_reading_runs_on_the_general_lane_never_on_the_publish_lane()
    {
        ProcessingJobKinds.PublishLane.ShouldNotContain(ProcessingJobKinds.PipelineDataRead);
        ProcessingJobKinds.PipelineLane.ShouldNotContain(ProcessingJobKinds.PipelineDataRead);
        ProcessingJobKinds.NodeLane.ShouldNotContain(ProcessingJobKinds.PipelineDataRead);
        ProcessingJobKinds.TerrainLane.ShouldNotContain(ProcessingJobKinds.PipelineDataRead);
    }

    /// <summary>Marks the release's definition as the repository's own file.</summary>
    private Task FromTheRepositoryAsync(PipelineRelease release) => world.World.DbAsync(db => db.PipelineReleases
        .Where(r => r.Id == release.Id)
        .ExecuteUpdateAsync(s => s.SetProperty(r => r.DefinitionSource, PipelineDefinitionSource.Repository)));

    private Task<PipelineDataState> StateAsync(string targetId) => world.World.DbAsync(db =>
        db.PipelineDataStates.AsNoTracking().SingleAsync(s => s.PipelineProjectId == world.LinkId && s.TargetId == targetId));

    /// <summary>The readings of this test's link; the class's other tests share its database.</summary>
    private async Task<List<ProcessingJob>> ReadingsAsync()
    {
        var publications = await world.World.DbAsync(db => db.PipelinePublications.AsNoTracking()
            .Where(p => p.PipelineProjectId == world.LinkId).Select(p => p.Id).ToListAsync());
        return [.. (await QueuedJob.OfKindAsync(world.Services, ProcessingJobKinds.PipelineDataRead))
            .Where(j => publications.Contains(PipelineDataReads.Payload(j)!.PublicationId)).OrderBy(j => j.Id)];
    }

    private async Task<JsonElement> DataAsync()
    {
        var response = await world.World["owner"].Client.GetAsync($"/api/v1/pipeline-projects/{world.LinkId}/data");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<JsonElement> LinkAsync()
    {
        var response = await world.World["owner"].Client.GetAsync($"/api/v1/caves/{world.CaveId}/pipeline-projects");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var links = await response.Content.ReadFromJsonAsync<JsonElement>();
        return links.EnumerateArray().Single(l => l.GetProperty("id").GetGuid() == world.LinkId);
    }
}
