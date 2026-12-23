// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Data;
using SilexGis.Infrastructure.Pipelines.Events;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// What leaves a repository's publication, in one story through the whole server: an outside address
/// defined by an administrator and named by the link's settings; a build and a publication of a
/// project whose file asks for a model, a plan and the survey's SQL export read as data; the reading,
/// allowed by the save that kept the file, reading the export's people and sessions; a name added to
/// the roster; a continuation station of the model made a lead of the cave; the build's and the
/// publication's messages received and verified by a receiver on this machine; a public share of
/// the plan made, opened by a full administrator, read with no session and its file downloaded.
/// Then the cave is protected through its own route: the share is a 404 and so is its file, the next
/// build's message is withheld and the receiver hears nothing, and the lead is no longer placed for a
/// reader who may not place the cave.
/// </summary>
/// <remarks>
/// Only the compiler is a stand-in: it writes an invented model, a PDF of nothing for the plan and an
/// invented SQL export. Its model cannot be read for stations, so the model's flagged stations are
/// written into the published model and its reading's end is told to the observers, as the model's
/// reading would. The receiver listens on <c>127.0.0.1</c>, reachable only because the test lets
/// messages go to addresses inside the server's network; the outbox is driven by hand, as the worker
/// never runs in tests. Every project, name, account, cave and place is invented.
/// </remarks>
public sealed class PipelineDataOutEndToEndTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string EndpointKey = "club-site";

    private const string InventedConfig =
        "encoding utf-8\n"
        + "source cave.th\n"
        + "export database -o out.sql\n";

    private static readonly byte[] PlanPdf = PdfSheetFixtures.PlainPdf();

    private static readonly byte[] Export = InventedSqlExport.Of(
        new InventedSqlExport.Session("upper", "2024-08-03", 120.5m, "Ionel Inventat", "Maria Inventata"),
        new InventedSqlExport.Session("lower", "2024-08-04", 80m, "Ionel Inventat"));

    private PipelineRightsWorld world = null!;
    private LocalWebhookReceiver receiver = null!;
    private readonly string caveName = $"Data out cave {Guid.NewGuid():N}"[..30];
    private readonly string tag = Guid.NewGuid().ToString("N")[..8];

    /// <summary>Where the survey places the flagged stations; somewhere of this test's own.</summary>
    private readonly (double Longitude, double Latitude) stationsAt = (25 + Random.Shared.NextDouble(), 45 + Random.Shared.NextDouble());

    private (double Longitude, double Latitude) LeadAt => (stationsAt.Longitude + 0.0002, stationsAt.Latitude + 0.0001);

    public async ValueTask InitializeAsync()
    {
        receiver = await LocalWebhookReceiver.StartAsync();
        world = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString,
            configure: services =>
            {
                services.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(new FilesCompiler(new FakeSurveyCompiler())));
                services.PostConfigure<PipelineOptions>(o => o.WebhookAllowInternalAddresses = true);
            },
            settings: new Dictionary<string, string?> { ["Pipeline:PublicSharing"] = "true" });
    }

    public async ValueTask DisposeAsync()
    {
        await world.DisposeAsync();
        await receiver.DisposeAsync();
    }

    [Fact]
    public async Task A_publication_is_read_bound_told_and_shared_and_once_its_cave_is_protected_nothing_of_it_leaves()
    {
        var publisher = await world.AddAsync("publisher", GlobalRoles.Editor);
        var reader = await world.AddAsync("reader", GlobalRoles.Viewer);
        var caveId = await CreateCaveAsync();
        await world.GrantOnCaveAsync(caveId, (reader.Id, "read", "allow"));

        // An administrator defines the outside address; the secret is answered once.
        var defined = await world["admin"].Client.PostAsJsonAsync("/api/v1/admin/pipelines/webhooks", new
        {
            key = EndpointKey,
            name = "Invented club site",
            url = receiver.BaseUrl + "/hook",
            events = new[] { PipelineEventTypes.RunFinished, PipelineEventTypes.ReleasePublished },
            scope = "installation",
            cavingGroupId = (Guid?)null,
        });
        defined.StatusCode.ShouldBe(HttpStatusCode.Created, await defined.Content.ReadAsStringAsync());
        var endpoint = await defined.Content.ReadFromJsonAsync<JsonElement>();
        var endpointId = endpoint.GetProperty("endpoint").GetProperty("id").GetGuid();
        var secret = endpoint.GetProperty("secret").GetString().ShouldNotBeNull();

        // The link, whose settings ask for the survey data and name the address after builds and
        // publications: the save that keeps them allows both.
        var repository = TestGitRepository.Create(world.FilesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", PipelineRightsWorld.InventedSurvey));
        var linkId = (await world.LinkAsync(caveId, repository.Url, definition: Definition())).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (publisher.Id, "read, share"));
        LinkEventWiring.Read(await world.DbAsync(db => db.PipelineProjects.AsNoTracking()
                .Where(p => p.Id == linkId).Select(p => p.EventEndpoints).SingleAsync()))
            .ShouldSatisfyAllConditions(
                w => w.AllowedBuild.ShouldBe([EndpointKey]),
                w => w.AllowedPublish.ShouldBe([EndpointKey]));
        (await world.DbAsync(db => db.PipelineDataStates.AsNoTracking().SingleAsync(s => s.PipelineProjectId == linkId && s.TargetId == "main")))
            .AllowedBy.ShouldBe(world["owner"].Id);

        // The build records a release; its end is told.
        var runId = await world.BuildAsync(linkId);
        (await world.RunBuildAsync(runId)).ShouldNotBeNull();
        (await world.DbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId))).Status.ShouldBe(PipelineStatus.Succeeded);
        (await DeliverAsync()).ShouldBe(1);
        var built = receiver.Received.ShouldHaveSingleItem();
        built.Headers["X-SilexGIS-Event"].ShouldBe(PipelineEventTypes.RunFinished);
        Verifies(built, secret).ShouldBeTrue();

        // The publication writes the model and the plan, files the export as a download, and is told.
        var preview = await publisher.Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/releases/1/publish-preview");
        preview.GetProperty("refusal").ValueKind.ShouldBe(JsonValueKind.Null, preview.ToString());
        var powers = preview.GetProperty("powersAsked").EnumerateArray().Select(p => p.GetProperty("name").GetString()!).Distinct().ToArray();
        await PublishAsync(publisher.Client, linkId, powers);
        (await DeliverAsync()).ShouldBe(1);
        var published = receiver.Received[1];
        published.Headers["X-SilexGIS-Event"].ShouldBe(PipelineEventTypes.ReleasePublished);
        Verifies(published, secret).ShouldBeTrue();
        published.Body.ShouldNotContain(caveName);
        published.Body.ShouldNotContain(caveId.ToString());

        // The reading the publication queued reads the export's people and sessions.
        var reading = (await QueuedJob.OfKindAsync(world.Factory.Services, ProcessingJobKinds.PipelineDataRead)).ShouldHaveSingleItem();
        (await QueuedJob.RunAsync(world.Factory.Services, reading.Id)).Status.ShouldBe(ProcessingJobStatus.Succeeded);
        var data = $"/api/v1/pipeline-projects/{linkId}/data";
        var people = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"{data}/people");
        var names = people.GetProperty("items").EnumerateArray()
            .Select(p => (p.GetProperty("given").GetString(), p.GetProperty("surname").GetString())).Order().ToList();
        names.ShouldBe([("Ionel", "Inventat"), ("Maria", "Inventata")]);
        (await world["owner"].Client.GetFromJsonAsync<JsonElement>($"{data}/sessions")).GetProperty("items").GetArrayLength().ShouldBe(2);

        // A name added to the roster and bound to it, by the link's owner, who keeps the roster too as
        // a club's keeper of names would.
        await world.DbAsync(async db =>
        {
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = world["owner"].Id,
                Effect = AccessEffect.Allow,
                Domain = AccessDomain.Cavers,
                Actions = AccessAction.Write,
                ScopeKind = AccessScopeKind.All,
            });
            await db.SaveChangesAsync();
        });
        var maria = people.GetProperty("items").EnumerateArray().Single(p => p.GetProperty("given").GetString() == "Maria");
        var added = await world["owner"].Client.PutAsJsonAsync(
            $"{data}/people/{maria.GetProperty("id").GetGuid()}", new { action = "create", fullName = $"Maria Inventata {tag}" });
        added.StatusCode.ShouldBe(HttpStatusCode.OK, await added.Content.ReadAsStringAsync());
        var caverId = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bound").GetProperty("id").GetGuid();
        (await world.DbAsync(db => db.Cavers.AsNoTracking().AnyAsync(c => c.Id == caverId))).ShouldBeTrue();

        // The model's reading ends with a continuation station, which is made a lead of the cave.
        var modelId = (await world.DbAsync(db => db.PipelineSlots.AsNoTracking()
                .SingleAsync(s => s.PipelineProjectId == linkId && s.Role == PipelineSlotRole.Model && s.RetiredAt == null)))
            .SurveyModelId.ShouldNotBeNull();
        await ModelReadAsync(modelId);
        var leads = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"{data}/stations?kind=lead");
        var station = leads.GetProperty("items").EnumerateArray().Single(s => s.GetProperty("stationName").GetString() == "lead.1");
        var made = await world["owner"].Client.PutAsJsonAsync(
            $"{data}/stations/{station.GetProperty("id").GetGuid()}", new { action = "create", name = $"Invented lead {tag}" });
        made.StatusCode.ShouldBe(HttpStatusCode.OK, await made.Content.ReadAsStringAsync());
        var leadId = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bound").GetProperty("id").GetGuid();
        var placed = await reader.Client.GetFromJsonAsync<JsonElement>($"/api/v1/features/{leadId}");
        placed.GetProperty("feature").GetProperty("approximateLocation").GetBoolean().ShouldBeFalse();
        placed.GetProperty("feature").GetProperty("geometry").GetProperty("coordinates")[0].GetDouble().ShouldBe(LeadAt.Longitude, 1e-9);

        // A share of the plan, closed until a full administrator opens it, then read with no session.
        var shared = await publisher.Client.PostAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/shares", new
        {
            title = "Invented share",
            text = "Invented text",
            items = new object[] { new { target = "main", output = "plan" } },
            understood = true,
            @checked = true,
            coveredCaves = new[] { caveId },
        });
        shared.StatusCode.ShouldBe(HttpStatusCode.Created, await shared.Content.ReadAsStringAsync());
        var share = await shared.Content.ReadFromJsonAsync<JsonElement>();
        var address = share.GetProperty("address").GetString().ShouldNotBeNull();
        var page = $"/api/v1/public/builds/{address[(address.LastIndexOf('/') + 1)..]}";
        using var anonymous = world.Anonymous;
        (await anonymous.GetAsync(page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var opened = await world["admin"].Client.PostAsync($"/api/v1/admin/pipelines/shares/{share.GetProperty("id").GetGuid()}/open", null);
        opened.StatusCode.ShouldBe(HttpStatusCode.OK, await opened.Content.ReadAsStringAsync());

        var envelope = await anonymous.GetAsync(page);
        envelope.StatusCode.ShouldBe(HttpStatusCode.OK, await envelope.Content.ReadAsStringAsync());
        var item = (await envelope.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        var file = new Uri(item.GetProperty("url").GetString()!).PathAndQuery;
        var downloaded = await anonymous.GetAsync(file);
        downloaded.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await downloaded.Content.ReadAsByteArrayAsync()).ShouldBe(PlanPdf);

        // The cave is protected through its own route.
        var protect = await world["owner"].Client.PutWithIfMatchAsync($"/api/v1/caves/{caveId}", CaveBody(locationProtected: true));
        protect.StatusCode.ShouldBe(HttpStatusCode.OK, await protect.Content.ReadAsStringAsync());

        // The share answers as an address that leads nowhere, and so does its file.
        (await anonymous.GetAsync(page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync(file)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // The next build's message is withheld, and the receiver hears nothing more.
        var next = await world.BuildAsync(linkId);
        await world.RunBuildAsync(next);
        await DeliverAsync();
        receiver.Received.Count.ShouldBe(2);
        var withheld = await world.DbAsync(db => db.PipelineWebhookDeliveries.AsNoTracking()
            .Where(d => d.PipelineWebhookEndpointId == endpointId)
            .OrderByDescending(d => d.CreatedAt).ThenByDescending(d => d.Id).FirstAsync());
        withheld.Status.ShouldBe(PipelineWebhookDeliveryStatus.Withheld);
        withheld.ErrorCode.ShouldBe("pipeline_webhook.cave_protected");

        // The lead, protected with its cave, is no longer placed for the reader.
        var own = await reader.Client.GetAsync($"/api/v1/features/{leadId}");
        if (own.StatusCode == HttpStatusCode.OK)
        {
            (await own.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("feature").GetProperty("approximateLocation").GetBoolean().ShouldBeTrue();
            ShouldNotPlace(await own.Content.ReadAsStringAsync());
        }
        else
        {
            own.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        var map = await reader.Client.GetAsync(string.Create(CultureInfo.InvariantCulture,
            $"/api/v1/map/features?bbox={LeadAt.Longitude - 0.05},{LeadAt.Latitude - 0.05},{LeadAt.Longitude + 0.05},{LeadAt.Latitude + 0.05}"));
        map.StatusCode.ShouldBe(HttpStatusCode.OK);
        ShouldNotPlace(await map.Content.ReadAsStringAsync());

        // The fixture: the cave's owner, who may place it, still is shown the lead where the survey put it.
        var exact = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/features/{leadId}");
        exact.GetProperty("feature").GetProperty("geometry").GetProperty("coordinates")[0].GetDouble().ShouldBe(LeadAt.Longitude, 1e-9);
    }

    /// <summary>
    /// The model, a plan published as the cave's document, and the survey's SQL export as the
    /// configuration writes it, read as data — with the address named after builds and publications.
    /// </summary>
    private static JsonObject Definition() => new()
    {
        ["version"] = PipelineDefinition.CurrentVersion,
        ["kind"] = PipelineDefinition.TherionProjectKind,
        ["targets"] = new JsonArray(new JsonObject
        {
            ["id"] = "main",
            ["thconfig"] = "thconfig",
            ["ownExports"] = true,
            ["outputs"] = new JsonArray(
                "lox",
                new JsonObject
                {
                    ["id"] = "plan",
                    ["export"] = new JsonObject { ["type"] = "map", ["format"] = "pdf", ["projection"] = "plan" },
                    ["publish"] = new JsonObject { ["to"] = "document" },
                },
                new JsonObject
                {
                    ["id"] = "db",
                    ["from-thconfig"] = "out.sql",
                    ["publish"] = new JsonObject { ["to"] = "data" },
                }),
        }),
        [PipelineFileRules.AfterBuildKey] = Steps(),
        [PipelineFileRules.AfterPublishKey] = Steps(),
    };

    private static JsonArray Steps() =>
        [new JsonObject { ["uses"] = "webhook", ["with"] = new JsonObject { ["endpoint"] = EndpointKey } }];

    /// <summary>Asks for a publication of release 1 and runs its job as the queue would.</summary>
    private async Task PublishAsync(HttpClient client, Guid linkId, string[] acknowledge)
    {
        var asked = await client.PostAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/publications", new { release = 1, acknowledge });
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        var number = (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("number").GetInt32();
        var jobId = await world.DbAsync(db => db.PipelinePublications.AsNoTracking()
            .Where(p => p.PipelineProjectId == linkId && p.Number == number).Select(p => p.JobId).SingleAsync());
        var (end, failure) = await PublishJob.RunAsync(world.Factory.Services, jobId!.Value);
        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
    }

    /// <summary>Routes what waits to be routed, then sends every delivery due now; answers how many were sent.</summary>
    private async Task<int> DeliverAsync()
    {
        async Task<T> ServiceAsync<T>(Func<PipelineEventDeliveryService, Task<T>> work)
        {
            using var scope = world.Factory.Services.CreateScope();
            return await work(scope.ServiceProvider.GetRequiredService<PipelineEventDeliveryService>());
        }

        while (await ServiceAsync(s => s.RouteAsync(CancellationToken.None)) > 0)
        {
        }

        var taken = 0;
        while (await ServiceAsync(s => s.DeliverOneAsync(CancellationToken.None)))
        {
            taken++;
        }

        return taken;
    }

    /// <summary>
    /// Gives the published model its flagged stations — an entrance and a named continuation — and
    /// tells the observers its reading ended, as the model's reading would.
    /// </summary>
    private async Task ModelReadAsync(Guid modelId)
    {
        await world.DbAsync(async db =>
        {
            Point At(double east, double north, double altitude) =>
                new(new CoordinateZ(stationsAt.Longitude + east, stationsAt.Latitude + north, altitude)) { SRID = 4326 };
            db.SurveyStations.AddRange(
                new SurveyStation
                {
                    SurveyModelId = modelId,
                    Name = "ent.1",
                    Position = At(0, 0, 1000),
                    Flags = SurveyStationFlags.Entrance | SurveyStationFlags.Surface,
                },
                new SurveyStation
                {
                    SurveyModelId = modelId,
                    Name = "lead.1",
                    Position = At(0.0002, 0.0001, 980),
                    Flags = SurveyStationFlags.Continuation | SurveyStationFlags.Underground,
                });
            await db.SaveChangesAsync();
            await db.SurveyModels.Where(m => m.Id == modelId).ExecuteUpdateAsync(set => set
                .SetProperty(m => m.Status, SurveyModelStatus.Ready)
                .SetProperty(m => m.ReaderVersion, 1));
        });

        await using var scope = world.Factory.Services.CreateAsyncScope();
        foreach (var observer in scope.ServiceProvider.GetServices<ISurveyModelReadObserver>().OfType<StationEvidenceObserver>())
        {
            await observer.ReadEndedAsync(modelId, true, CancellationToken.None);
        }
    }

    private async Task<Guid> CreateCaveAsync()
    {
        var response = await world["owner"].Client.PostAsJsonAsync("/api/v1/caves", CaveBody(locationProtected: false));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private object CaveBody(bool locationProtected) => new
    {
        name = caveName,
        caveTypeId = world.CaveTypeId,
        visibility = "authenticated",
        locationProtected,
        explorationStatus = "Unknown",
        isShowCave = false,
        cavingGroupId = world.ClubId,
    };

    /// <summary>Checks a message's signature as the guide tells a receiver to: the time within five minutes, then the HMAC.</summary>
    private static bool Verifies(ReceivedWebhook message, string secret)
    {
        var parts = message.Headers["X-SilexGIS-Signature"].Split(',').Select(p => p.Split('=', 2)).ToList();
        var t = parts.Single(p => p[0] == "t")[1];
        if (Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - long.Parse(t, CultureInfo.InvariantCulture)) > 300)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(t + "." + message.Body));
        return parts.Where(p => p[0] == "v1").Any(p => CryptographicOperations.FixedTimeEquals(Convert.FromHexString(p[1]), expected));
    }

    /// <summary>No number of the answer is either of the lead's exact coordinates.</summary>
    private void ShouldNotPlace(string body)
    {
        using var document = JsonDocument.Parse(body);
        var numbers = new List<double>();
        Numbers(document.RootElement, numbers);
        numbers.ShouldNotContain(n => Math.Abs(n - LeadAt.Longitude) < 1e-9 || Math.Abs(n - LeadAt.Latitude) < 1e-9);
    }

    private static void Numbers(JsonElement element, List<double> into)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                into.Add(element.GetDouble());
                break;
            case JsonValueKind.String when double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var spelled):
                into.Add(spelled);
                break;
            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    Numbers(child, into);
                }

                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    Numbers(property.Value, into);
                }

                break;
        }
    }

    /// <summary>
    /// The stand-in compiler, with the files a publication reads as what they claim to be: the plan a
    /// PDF of nothing, the export the invented survey's SQL.
    /// </summary>
    private sealed class FilesCompiler(FakeSurveyCompiler inner) : ISurveyCompiler
    {
        public bool IsAvailable => inner.IsAvailable;

        public bool Confined => inner.Confined;

        public string? Version => inner.Version;

        public async Task<SurveyCompileResult> CompileAsync(
            SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            var result = await inner.CompileAsync(request, progress, ct);
            foreach (var relative in result.OutputFiles)
            {
                var path = Path.Combine([request.ProjectDirectory, .. relative.Split('/')]);
                var bytes = Path.GetExtension(relative).ToLower(CultureInfo.InvariantCulture) switch
                {
                    ".pdf" => PlanPdf,
                    ".sql" => Export,
                    _ => null,
                };
                if (bytes is not null)
                {
                    await File.WriteAllBytesAsync(path, bytes, ct);
                }
            }

            return result;
        }
    }
}
