// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.ResLinks;
using SilexGis.Domain.TestData;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.TestData;

namespace SilexGis.Api.Tests;

/// <summary>
/// The busy spots of a run as the application stores them: the busy caver on the trips the plan
/// put them on, a tag on caves, trips and documents alike, one cave linked past what a single link
/// may hold, and the web of relations between the run's things — every link one the link rules
/// accept, the graph answering around each busy spot, and removal taking all of it back.
/// </summary>
public sealed class TestDataHotspotsTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Base = "/api/v1/admin/test-data";

    private readonly SilexGisApiFactory factory;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private HttpClient admin = null!;

    public TestDataHotspotsTests(PostgresFixture postgres)
    {
        factory = new SilexGisApiFactory(postgres.ConnectionString, configureServices: JobWorkers.RemoveFrom);
    }

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"tdh-admin-{suffix}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"tdh-admin-{suffix}@t.local");
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task A_run_writes_its_busy_spots_as_the_application_keeps_them_and_removal_takes_them_back()
    {
        var profile = new
        {
            seed = 7171,
            regions = new[] { "bihor-vladeasa" },
            caves = new { count = 15 },
            people = new { clubs = 2, organisations = 1, cavers = 20, accounts = 10 },
            timeline = new { trips = 60, expeditionYears = 1 },
            documents = new { photosPerCaveMax = 2, documentsPerCaveMax = 1, photoWidth = 320 },
            hotspots = new { busyCaverTrips = 40, busyTagItems = 30, busyCaveLinks = 100, resourceLinks = 80 },
        };
        var plan = TestDataPlanner.Plan(TestDataProfile.FromJson(JsonSerializer.Serialize(profile, TestDataProfile.JsonOptions)));
        var start = await admin.PostAsJsonAsync($"{Base}/runs", new { profile, confirmAlongsideExistingData = true });
        start.StatusCode.ShouldBe(HttpStatusCode.Accepted, await start.Content.ReadAsStringAsync());
        var runId = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var job = (await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.TestDataGenerate))
            .First(j => j.Payload.Contains(runId.ToString(), StringComparison.Ordinal));
        await QueuedJob.RunAsync(factory.Services, job.Id);
        var run = await admin.GetFromJsonAsync<JsonElement>($"{Base}/runs/{runId}");
        run.GetProperty("status").GetString().ShouldBe("succeeded", run.ToString());
        var counts = run.GetProperty("counts");
        counts.GetProperty("busyTagItems").GetInt32().ShouldBe(30);
        counts.GetProperty("busyCaveLinks").GetInt32().ShouldBe(100);

        var pack = TestDataLanguagePacks.For(plan.Profile.Locale);
        Guid caverId, caveId;
        long tagId;
        int caveLinks;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var listed = await db.TestDataRows.Where(r => r.RunId == runId).ToListAsync();
            Guid[] Listed(string table) => [.. listed.Where(r => r.TableName == table).Select(r => Guid.Parse(r.RowId))];

            // The busy caver, on every trip the plan put them on and on more than anybody else.
            var caver = plan.People.Cavers[plan.Activity.BusyCaverIndex.ShouldNotBeNull()];
            var cavers = Listed("cavers");
            caverId = await db.Cavers.Where(c => cavers.Contains(c.Id) && c.FullName == caver.FullName).Select(c => c.Id).SingleAsync();
            var trips = Listed("trip_logs");
            var perCaver = await db.TripLogParticipants.IgnoreQueryFilters()
                .Where(p => trips.Contains(p.TripLogId))
                .GroupBy(p => p.CaverId).Select(g => new { Caver = g.Key, Trips = g.Select(p => p.TripLogId).Distinct().Count() })
                .ToListAsync();
            perCaver.Single(c => c.Caver == caverId).Trips.ShouldBe(40);
            perCaver.Where(c => c.Caver != caverId).Max(c => c.Trips).ShouldBeLessThan(40);

            // The busy tag, on caves, trips and documents alike.
            tagId = await db.Tags.Where(t => t.Slug == Tag.Slugify(pack.Phrases.BusyTagName)).Select(t => t.Id).SingleAsync();
            var tagged = await db.Taggings.Where(t => t.TagId == tagId).ToListAsync();
            tagged.Count.ShouldBe(30);
            tagged.Count(t => t.FeatureId != null).ShouldBeGreaterThan(0);
            tagged.Count(t => t.EntityType == AttachedEntityType.TripLog).ShouldBeGreaterThan(0);
            tagged.Count(t => t.EntityType == AttachedEntityType.Document).ShouldBeGreaterThan(0);
            var documents = Listed("documents");
            tagged.Where(t => t.EntityType == AttachedEntityType.Document).ShouldAllBe(t => documents.Contains(t.EntityId!.Value));
            tagged.Where(t => t.EntityType == AttachedEntityType.TripLog).ShouldAllBe(t => trips.Contains(t.EntityId!.Value));

            // The busy cave: the one most trips went to, linked to a hundred more things than its
            // own trips' links give it, in links of no more than the rules allow.
            var busyCave = plan.Caves[TestDataHotspots.BusyCave(plan, _ => true).ShouldNotBeNull()];
            var features = Listed("features");
            caveId = await db.Features.Where(f => features.Contains(f.Id) && f.Name == busyCave.Name).Select(f => f.Id).SingleAsync();
            var descriptions = new[] { pack.Phrases.TripsInCaveNote, pack.Phrases.CaveDocumentsNote, pack.Phrases.CaversOfCaveNote, pack.Phrases.CavesNearNote };
            var links = Listed("res_links");
            var busyLinks = await db.ResLinks
                .Where(l => links.Contains(l.Id) && descriptions.Contains(l.Description!) && db.ResLinkMembers.Any(m => m.ResLinkId == l.Id && m.FeatureId == caveId))
                .Select(l => l.Id).ToListAsync();
            busyLinks.Count.ShouldBeGreaterThan(1, "a hundred ends and the cave cannot be one link");
            (await db.ResLinkMembers.CountAsync(m => busyLinks.Contains(m.ResLinkId) && m.FeatureId != caveId)).ShouldBe(100);
            caveLinks = await db.ResLinkMembers.Where(m => m.FeatureId == caveId).Select(m => m.ResLinkId).Distinct().CountAsync();

            // Every relation the run wrote is one the link rules accept.
            var relations = await db.ResLinkRelationTypes.AsNoTracking().ToDictionaryAsync(r => r.Id);
            var shapes = await db.ResLinks.Where(l => links.Contains(l.Id))
                .Select(l => new
                {
                    l.RelationTypeId,
                    Members = db.ResLinkMembers.Count(m => m.ResLinkId == l.Id),
                    Main = db.ResLinkMembers.Count(m => m.ResLinkId == l.Id && m.IsMain),
                })
                .ToListAsync();
            shapes.ShouldAllBe(s => s.Members <= ResLinkRules.MaxMembers);
            foreach (var shape in shapes)
            {
                ResLinkRules.MainMarkerProblem(relations[shape.RelationTypeId!.Value], shape.Members, shape.Main).ShouldBeNull();
            }

            // The web of relations: at least the profile's count of hand-drawn kinds, reaching every kind of thing.
            var added = TestDataHotspotsWriter.AddedRelations.Keys.Select(code => relations.Values.Single(r => r.Code == code).Id).ToList();
            var web = await db.ResLinks.Where(l => links.Contains(l.Id) && l.Description == null && l.RelationTypeId != null && added.Contains(l.RelationTypeId.Value))
                .Select(l => l.Id).ToListAsync();
            web.Count.ShouldBeGreaterThanOrEqualTo(80);
            var kinds = await db.ResLinkMembers.Where(m => web.Contains(m.ResLinkId)).Select(m => m.EntityType).Distinct().ToListAsync();
            kinds.ShouldContain((AttachedEntityType?)null);
            kinds.ShouldContain(AttachedEntityType.TripLog);
            kinds.ShouldContain(AttachedEntityType.Document);
            kinds.ShouldContain(AttachedEntityType.Caver);
        }

        // The relations graph answers around each busy spot, the busy cave with every link it is in.
        foreach (var (type, id) in new[] { ("caver", caverId.ToString()), ("tag", tagId.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("feature", caveId.ToString()) })
        {
            var answer = await admin.GetAsync($"/api/v1/graph/neighbourhood?type={type}&id={id}");
            answer.StatusCode.ShouldBe(HttpStatusCode.OK, $"{type}: {await answer.Content.ReadAsStringAsync()}");
            var body = await answer.Content.ReadFromJsonAsync<JsonElement>();
            body.GetProperty("nodes").GetArrayLength().ShouldBeGreaterThan(1, type);
            if (type == "feature")
            {
                body.GetProperty("counts").EnumerateArray().Sum(c => c.GetProperty("total").GetInt32()).ShouldBeGreaterThanOrEqualTo(caveLinks);
            }
        }

        (await admin.PostAsJsonAsync($"{Base}/runs/{runId}/remove", new { confirm = true })).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var removal = (await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.TestDataRemove))
            .First(j => j.Payload.Contains(runId.ToString(), StringComparison.Ordinal));
        await QueuedJob.RunAsync(factory.Services, removal.Id);
        (await admin.GetFromJsonAsync<JsonElement>($"{Base}/runs/{runId}")).GetProperty("status").GetString().ShouldBe("removed");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await TestDataCoverageSql.MeasureAsync(db, runId, CancellationToken.None)).ShouldAllBe(t => t.Rows == 0);
            (await db.Taggings.CountAsync(t => t.TagId == tagId)).ShouldBe(0);
            (await db.Tags.CountAsync(t => t.Id == tagId)).ShouldBe(0);
        }
    }
}
