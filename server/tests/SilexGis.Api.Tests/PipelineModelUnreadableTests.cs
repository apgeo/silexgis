// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The end of the reading of a model a publication wrote is written into that publication's result,
/// under the model's action: a file that could not be read says so — the reading's own job tells it,
/// either way — and a file that was read counts the links to stations it no longer has. A model no
/// slot names is nobody's business here.
/// </summary>
/// <remarks>
/// The model is written through the harness that calls the writer as a publication will, and the
/// publication's result is given the model's action as a publication leaves it. The reading that fails
/// is the real reading job, run on a few invented bytes no reader takes for a survey.
/// </remarks>
public sealed class PipelineModelUnreadableTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Sha = "abcdef0123456789abcdef0123456789abcdef01";

    private PipelineWriterKit kit = null!;

    public async ValueTask InitializeAsync() => kit = await PipelineWriterKit.StartAsync(postgres.ConnectionString, "pipe-unreadable");

    public ValueTask DisposeAsync() => kit.DisposeAsync();

    [Fact]
    public async Task A_published_model_whose_reading_fails_has_its_publication_say_reading_failed()
    {
        var (modelId, publicationId) = await PublishedModelAsync("not a survey at all");

        var job = (await QueuedJob.OfKindAsync(kit.Factory.Services, ProcessingJobKinds.SurveyGraph))
            .Single(j => JsonSerializer.Deserialize<SurveyGraphPayload>(j.Payload, JsonSerializerOptions.Web)?.SurveyModelId == modelId);
        try
        {
            await QueuedJob.RunAsync(kit.Factory.Services, job.Id);
        }
        catch (Exception)
        {
            // The reading rethrows so the job records its failure too; what is checked is what it told.
        }

        var action = await ModelActionAsync(publicationId);
        action["readingFailed"]!.GetValue<bool>().ShouldBeTrue();
        action["stationLinksLost"].ShouldBeNull();
    }

    [Fact]
    public async Task A_published_model_that_reads_counts_the_links_to_stations_it_no_longer_has()
    {
        var (modelId, publicationId) = await PublishedModelAsync("a survey read elsewhere");
        await kit.DbAsync(async db =>
        {
            db.SurveyStations.Add(new SurveyStation
            {
                SurveyModelId = modelId,
                Name = "S.1",
                Position = new Point(new CoordinateZ(25.2, 45.5, 1200)) { SRID = 4326 },
                Flags = SurveyStationFlags.Underground,
            });
            var link = new ResLink { ShortCode = Guid.NewGuid().ToString("N")[..8], CreatedBy = kit.OwnerId };
            db.ResLinks.Add(link);
            db.ResLinkMembers.Add(Member(link, modelId, AnchorKind.ModelStation, """{"station":"S.1"}""", 1));
            db.ResLinkMembers.Add(Member(link, modelId, AnchorKind.ModelStation, """{"station":"S.9"}""", 2));
            db.ResLinkMembers.Add(Member(link, modelId, AnchorKind.ModelStationRange, """{"fromStation":"S.1","toStation":"S.8"}""", 3));
            await db.SaveChangesAsync();
        });

        await ReadEndedAsync(modelId, succeeded: true);

        var action = await ModelActionAsync(publicationId);
        action["stationLinksLost"]!.GetValue<int>().ShouldBe(2, "the station gone, and the range whose end is gone");
        action["readingFailed"].ShouldBeNull();
    }

    [Fact]
    public async Task A_model_no_slot_names_is_left_alone()
    {
        var (modelId, publicationId) = await PublishedModelAsync("a survey");
        await kit.DbAsync(db => db.PipelineSlots.Where(s => s.SurveyModelId == modelId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RetiredAt, DateTimeOffset.UtcNow)));

        await ReadEndedAsync(modelId, succeeded: false);

        (await ModelActionAsync(publicationId))["readingFailed"].ShouldBeNull();
    }

    /// <summary>
    /// A model a publication wrote, with that publication's result holding the model's action as the
    /// publication leaves it.
    /// </summary>
    private async Task<(Guid ModelId, Guid PublicationId)> PublishedModelAsync(string bytes)
    {
        var caveId = await kit.CaveAsync(locationProtected: false);
        var projectId = await kit.LinkAsync(caveId);
        var release = await kit.ReleaseAsync(projectId, caveId, Sha,
            new MadeUpOutput("main", "lox", "model", Encoding.UTF8.GetBytes(bytes), "main/survey.lox", Current: true));
        await kit.PlaceAsync(release, 32635);
        var pass = await kit.Harness.RunAsync(
            release, await kit.OutputAsync(release, "lox"), caveId, kit.OwnerId, null, PublishActionKind.Create,
            acknowledged: [PublishPowers.CurrentModel]);
        var modelId = pass.Written.ShouldNotBeNull().EntityId;
        var result = new JsonObject
        {
            ["actions"] = new JsonArray(new JsonObject
            {
                ["target"] = "main",
                ["output"] = "lox",
                ["role"] = "model",
                ["outcome"] = "created",
                ["entityKind"] = "survey-model",
                ["entityId"] = modelId.ToString(),
            }),
            ["caveRecord"] = new JsonArray(),
        };
        await kit.DbAsync(db => db.PipelinePublications.Where(p => p.Id == pass.Publication.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Result, result.ToJsonString())));
        return (modelId, pass.Publication.Id);
    }

    private static ResLinkMember Member(ResLink link, Guid modelId, AnchorKind kind, string anchor, int order) => new()
    {
        ResLinkId = link.Id,
        EntityType = AttachedEntityType.SurveyModel,
        EntityId = modelId,
        AnchorKind = kind,
        Anchor = anchor,
        SortOrder = order,
    };

    private async Task ReadEndedAsync(Guid modelId, bool succeeded)
    {
        await using var scope = kit.Factory.Services.CreateAsyncScope();
        // The publications' observer, of the several a model's reading calls.
        var observer = scope.ServiceProvider.GetServices<ISurveyModelReadObserver>()
            .OfType<SilexGis.Infrastructure.Pipelines.Publishing.PublishedModelReadObserver>().ShouldHaveSingleItem();
        await observer.ReadEndedAsync(modelId, succeeded, CancellationToken.None);
    }

    private async Task<JsonObject> ModelActionAsync(Guid publicationId)
    {
        var result = await kit.DbAsync(db => db.PipelinePublications.AsNoTracking().Where(p => p.Id == publicationId).Select(p => p.Result).SingleAsync());
        return JsonNode.Parse(result)!["actions"]!.AsArray().Single()!.AsObject();
    }
}
