// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Persistence.Configurations;

namespace SilexGis.Api.Tests;

/// <summary>
/// The registry over time, over real HTTP: caves by discovery and by registration, trips and the
/// depth they reached, and passage by survey date.
///
/// Every request names an area or a group minted for its own test, because the tests of this class
/// share a database and a question about the whole registry would count every other test's caves.
/// The withheld caller is a genuine Viewer: the seeded Editors group reads past visibility, so an
/// Editor seeing nothing would prove nothing. Each withholding stands beside the same request
/// answered for the owner over the same fixture.
/// </summary>
public sealed class RegistryTimelineTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private HttpClient viewer = null!;
    private HttpClient anonymous = null!;
    private Guid ownerId;
    private Guid viewerId;
    private long caveTypeId;
    private long karstAreaTypeId;

    public RegistryTimelineTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString, configureServices: JobWorkers.RemoveFrom);

    public async ValueTask InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"time-own-{suffix}@t.local");
        viewerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"time-view-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"time-own-{suffix}@t.local");
        viewer = await AuthHelper.BearerClientAsync(factory, $"time-view-{suffix}@t.local");
        anonymous = factory.CreateClient();

        await InDatabaseAsync(async db =>
        {
            caveTypeId = await db.CaveTypes.OrderBy(t => t.Id).Select(t => t.Id).FirstAsync();
            karstAreaTypeId = await db.FeatureTypes
                .Where(t => t.Code == "karst_area").Select(t => t.Id).SingleAsync();
        });
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        owner?.Dispose();
        viewer?.Dispose();
        anonymous?.Dispose();
        factory.Dispose();
    }

    [Fact]
    public async Task Caves_stand_in_the_year_their_text_names_and_the_rest_are_counted_beside_it()
    {
        var area = await CreateAreaAsync();
        foreach (var text in new[]
        {
            "1952", "1952-07", "12.07.1952", "1954", "1954", "1954-01-02",
            "the 1970s", "about 1960", "2190", null, "  ",
        })
        {
            await CreateCaveAsync(area, text);
        }

        var discovered = (await TimelineAsync(viewer, $"areaId={area}")).GetProperty("discovered");

        discovered.GetProperty("caveCount").GetInt32().ShouldBe(11);
        discovered.GetProperty("withoutDateCount").GetInt32().ShouldBe(2);
        // A year that has not come is a mistyped one, and stands with the texts that name no year.
        discovered.GetProperty("unclearDateCount").GetInt32().ShouldBe(3);
        PeriodsOf(discovered).ShouldBe([(1952, 1952, 3, 3), (1953, 1953, 0, 3), (1954, 1954, 3, 6)]);
    }

    [Fact]
    public async Task A_year_with_fewer_caves_than_the_floor_is_joined_and_no_cave_is_lost()
    {
        var area = await CreateAreaAsync();
        foreach (var text in new[] { "1950", "1951", "1951", "1951", "1960" })
        {
            await CreateCaveAsync(area, text);
        }

        var body = await TimelineAsync(viewer, $"areaId={area}");
        var floor = body.GetProperty("minimumPeriodCaveCount").GetInt32();
        floor.ShouldBe(3);

        var periods = PeriodsOf(body.GetProperty("discovered"));
        periods.ShouldAllBe(p => p.Count == 0 || p.Count >= floor);
        periods.Sum(p => p.Count).ShouldBe(5);
        periods[^1].SoFar.ShouldBe(5);
    }

    [Fact]
    public async Task Fewer_caves_than_the_floor_are_counted_and_stand_in_no_year()
    {
        var area = await CreateAreaAsync();
        await CreateCaveAsync(area, "1950");
        await CreateCaveAsync(area, "1960");

        var body = await TimelineAsync(viewer, $"areaId={area}");

        body.GetProperty("discovered").GetProperty("caveCount").GetInt32().ShouldBe(2);
        PeriodsOf(body.GetProperty("discovered")).ShouldBeEmpty();
        Periods(body.GetProperty("registered")).ShouldBeEmpty();
    }

    [Fact]
    public async Task When_a_cave_was_registered_is_a_series_of_its_own()
    {
        var area = await CreateAreaAsync();
        for (var i = 0; i < 3; i++)
        {
            await CreateCaveAsync(area, "1952");
        }

        var body = await TimelineAsync(viewer, $"areaId={area}");

        PeriodsOf(body.GetProperty("discovered")).ShouldHaveSingleItem().From.ShouldBe(1952);
        var registered = Periods(body.GetProperty("registered")).ShouldHaveSingleItem();
        registered.From.ShouldBeGreaterThanOrEqualTo(2025);
        registered.Count.ShouldBe(3);
    }

    [Fact]
    public async Task The_year_follows_the_text_through_an_edit_and_a_restore_and_is_in_no_history()
    {
        var area = await CreateAreaAsync();
        var cave = await CreateCaveAsync(area, "1952");
        (await YearOfAsync(cave)).ShouldBe(1952);

        await UpdateCaveAsync(cave, "before the war");
        (await YearOfAsync(cave)).ShouldBeNull();

        await UpdateCaveAsync(cave, "1963");
        (await YearOfAsync(cave)).ShouldBe(1963);

        var edit = await InDatabaseAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityId == cave.ToString() && a.Action == AuditActions.Updated)
            .OrderByDescending(a => a.Id).FirstAsync());
        edit.Changes.ShouldNotBeNull().ShouldContain("DiscoveryDate");
        // The year is worked out from the text beside it, so a history line of its own would be the
        // same edit said twice — and an offer to put back a figure the next save overwrites.
        edit.Changes.ShouldNotContain("DiscoveryYear");

        // One edit back is the text that names no year.
        await RestoreAsync(cave, edit.Id);
        (await YearOfAsync(cave)).ShouldBeNull();

        await UpdateCaveAsync(cave, "14 July 1970");
        await UpdateCaveAsync(cave, null);
        (await YearOfAsync(cave)).ShouldBeNull();
        var cleared = await InDatabaseAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityId == cave.ToString() && a.Action == AuditActions.Updated)
            .OrderByDescending(a => a.Id).Select(a => a.Id).FirstAsync());
        await RestoreAsync(cave, cleared);
        (await YearOfAsync(cave)).ShouldBe(1970);
    }

    [Fact]
    public async Task Caves_written_before_the_year_was_kept_are_filled_in_once_and_left_as_they_were()
    {
        var area = await CreateAreaAsync();
        var dated = await CreateCaveAsync(area, "1952-07-14");
        var unclear = await CreateCaveAsync(area, "the 1970s");
        await InDatabaseAsync(db => db.Caves
            .Where(c => c.Id == dated || c.Id == unclear)
            .ExecuteUpdateAsync(s => s.SetProperty(
                c => EF.Property<int?>(c, CaveConfiguration.DiscoveryYear), (int?)null)));
        // And one whose stored year has drifted from its text.
        var drifted = await CreateCaveAsync(area, "long ago");
        await InDatabaseAsync(db => db.Caves
            .Where(c => c.Id == drifted)
            .ExecuteUpdateAsync(s => s.SetProperty(
                c => EF.Property<int?>(c, CaveConfiguration.DiscoveryYear), (int?)1800)));
        var before = await InDatabaseAsync(db => db.Features.AsNoTracking()
            .Where(f => f.Id == dated).Select(f => f.UpdatedAt).SingleAsync());
        var history = await InDatabaseAsync(db => db.AuditEntries.CountAsync(a => a.EntityId == dated.ToString()));

        (await InDatabaseAsync(db => DiscoveryYearBackfill.RunAsync(db))).ShouldBeGreaterThanOrEqualTo(2);

        (await YearOfAsync(dated)).ShouldBe(1952);
        (await YearOfAsync(unclear)).ShouldBeNull();
        (await YearOfAsync(drifted)).ShouldBeNull();
        (await InDatabaseAsync(db => db.Features.AsNoTracking()
            .Where(f => f.Id == dated).Select(f => f.UpdatedAt).SingleAsync())).ShouldBe(before);
        (await InDatabaseAsync(db => db.AuditEntries.CountAsync(a => a.EntityId == dated.ToString())))
            .ShouldBe(history);

        (await InDatabaseAsync(db => DiscoveryYearBackfill.RunAsync(db))).ShouldBe(0);
    }

    [Fact]
    public async Task A_cave_the_caller_may_not_read_is_in_no_count()
    {
        var area = await CreateAreaAsync();
        for (var i = 0; i < 3; i++)
        {
            await CreateCaveAsync(area, "1952");
        }

        // Closed to the viewer by name and not by private visibility: a cave filed under an area may
        // be read by whoever may read the area.
        var closed = await CreateCaveAsync(area, "1953");
        await DenyReadAsync(closed);
        (await viewer.GetAsync($"/api/v1/caves/{closed}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await TimelineAsync(owner, $"areaId={area}"))
            .GetProperty("discovered").GetProperty("caveCount").GetInt32().ShouldBe(4);
        var body = await TimelineAsync(viewer, $"areaId={area}");
        body.GetProperty("discovered").GetProperty("caveCount").GetInt32().ShouldBe(3);
        PeriodsOf(body.GetProperty("discovered")).ShouldBe([(1952, 1952, 3, 3)]);
        Periods(body.GetProperty("registered")).Sum(p => p.Count).ShouldBe(3);
    }

    [Fact]
    public async Task A_cave_the_caller_may_not_place_is_counted_in_a_group_and_not_under_an_area()
    {
        var area = await CreateAreaAsync();
        var group = await CreateGroupAsync();
        for (var i = 0; i < 3; i++)
        {
            await FileUnderAsync(await CreateCaveAsync(area, "1952"), group);
        }

        var guarded = await CreateCaveAsync(area, "1952", locationProtected: true);
        await FileUnderAsync(guarded, group);
        await SeedSurveyAsync(guarded, (new DateOnly(1999, 5, 1), 40, SurveyShotFlags.None));

        // Readable, which is the half that has to be true for the rest to mean anything.
        (await viewer.GetAsync($"/api/v1/caves/{guarded}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var inGroup = await TimelineAsync(viewer, $"cavingGroupId={group}");
        inGroup.GetProperty("discovered").GetProperty("caveCount").GetInt32().ShouldBe(4);
        // The dates of its survey are read off its legs, which are its position: they are withheld
        // whatever the question was about.
        inGroup.GetProperty("surveyedLength").GetProperty("surveyedCaveCount").GetInt32().ShouldBe(0);
        inGroup.GetProperty("surveyedLength").GetProperty("years").GetArrayLength().ShouldBe(0);

        (await TimelineAsync(viewer, $"areaId={area}"))
            .GetProperty("discovered").GetProperty("caveCount").GetInt32().ShouldBe(3);

        var ownersArea = await TimelineAsync(owner, $"areaId={area}");
        ownersArea.GetProperty("discovered").GetProperty("caveCount").GetInt32().ShouldBe(4);
        ownersArea.GetProperty("surveyedLength").GetProperty("datedLengthM").GetDouble().ShouldBe(40, 1e-6);
    }

    [Fact]
    public async Task Passage_stands_in_the_year_its_leg_was_surveyed_and_undated_passage_beside_it()
    {
        var area = await CreateAreaAsync();
        var cave = await CreateCaveAsync(area, null);
        await SeedSurveyAsync(
            cave,
            (new DateOnly(2001, 3, 1), 10, SurveyShotFlags.None),
            (new DateOnly(2001, 9, 1), 15, SurveyShotFlags.None),
            (new DateOnly(2003, 1, 1), 5, SurveyShotFlags.None),
            (null, 7, SurveyShotFlags.None),
            (new DateOnly(2190, 1, 1), 3, SurveyShotFlags.None),
            // Wall shots, legs above ground and re-measured passage are not new passage.
            (new DateOnly(2001, 3, 1), 1000, SurveyShotFlags.Splay),
            (new DateOnly(2001, 3, 1), 2000, SurveyShotFlags.Surface),
            (new DateOnly(2003, 1, 1), 4000, SurveyShotFlags.Duplicate));

        foreach (var scope in new[] { $"areaId={area}", $"caveId={cave}" })
        {
            var surveyed = (await TimelineAsync(viewer, scope)).GetProperty("surveyedLength");
            surveyed.GetProperty("surveyedCaveCount").GetInt32().ShouldBe(1, scope);
            surveyed.GetProperty("datedLengthM").GetDouble().ShouldBe(30, 1e-6, scope);
            surveyed.GetProperty("undatedLengthM").GetDouble().ShouldBe(10, 1e-6, scope);
            surveyed.GetProperty("years").EnumerateArray()
                .Select(y => (
                    y.GetProperty("year").GetInt32(),
                    y.GetProperty("lengthM").GetDouble(),
                    y.GetProperty("soFarM").GetDouble()))
                .ShouldBe([(2001, 25d, 25d), (2002, 0d, 25d), (2003, 5d, 30d)]);
        }
    }

    [Fact]
    public async Task Trips_that_took_place_are_counted_and_the_deepest_so_far_never_rises_back_up()
    {
        var area = await CreateAreaAsync();
        var cave = await CreateCaveAsync(area, null);
        var group = await CreateGroupAsync();
        await CreateTripAsync(cave, group, "2001-05-01", ActivityState.Done, 80);
        await CreateTripAsync(cave, group, "2001-06-01", ActivityState.Published, 50);
        await CreateTripAsync(cave, group, "2003-06-01", ActivityState.Draft, 60);
        await CreateTripAsync(cave, group, "2004-06-01", ActivityState.Confirmed, 120);
        // None of these happened, or has happened yet.
        await CreateTripAsync(cave, group, "2002-06-01", ActivityState.Cancelled, 900);
        await CreateTripAsync(cave, group, "2002-06-01", ActivityState.Planned, 900);
        await CreateTripAsync(cave, group, "2002-06-01", ActivityState.Proposed, 900);
        await CreateTripAsync(cave, group, "2002-06-01", ActivityState.Delayed, 900);
        await CreateTripAsync(cave, group, "2190-06-01", ActivityState.Done, 900);
        // And this one is not the viewer's to read.
        await CreateTripAsync(cave, group, "2003-07-01", ActivityState.Done, 700, visibility: "private");

        foreach (var scope in new[] { $"areaId={area}", $"caveId={cave}", $"cavingGroupId={group}" })
        {
            var trips = (await TimelineAsync(viewer, scope)).GetProperty("trips");
            trips.GetProperty("tripCount").GetInt32().ShouldBe(4, scope);
            trips.GetProperty("tripsWithDepth").GetInt32().ShouldBe(4, scope);
            YearsOf(trips).ShouldBe(
                [(2001, 2, 80m, 80m), (2002, 0, null, 80m), (2003, 1, 60m, 80m), (2004, 1, 120m, 120m)], scope);

            (await TimelineAsync(owner, scope)).GetProperty("trips").GetProperty("tripCount").GetInt32()
                .ShouldBe(5, scope);
        }
    }

    [Fact]
    public async Task One_cave_has_no_series_of_caves()
    {
        var cave = await CreateCaveAsync(await CreateAreaAsync(), "1952");

        var body = await TimelineAsync(viewer, $"caveId={cave}");

        body.GetProperty("discovered").ValueKind.ShouldBe(JsonValueKind.Null);
        body.GetProperty("registered").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_cave_that_may_be_read_and_not_placed_answers_with_no_trips()
    {
        var cave = await CreateCaveAsync(await CreateAreaAsync(), null, locationProtected: true);
        var group = await CreateGroupAsync();
        await CreateTripAsync(cave, group, "2001-05-01", ActivityState.Done, 80);

        (await TimelineAsync(owner, $"caveId={cave}"))
            .GetProperty("trips").GetProperty("tripCount").GetInt32().ShouldBe(1);
        (await TimelineAsync(viewer, $"caveId={cave}"))
            .GetProperty("trips").GetProperty("tripCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task A_scope_that_may_not_be_read_is_answered_as_one_that_is_not_there()
    {
        var area = await CreateAreaAsync();
        (await viewer.GetAsync(Route($"areaId={area}"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        await DenyReadAsync(area);
        await StudyAreaRefusal.ShouldBeTheSharedRefusalAsync(
            await viewer.GetAsync(Route($"areaId={area}")), "an area denied to the viewer");
        await StudyAreaRefusal.ShouldBeTheSharedRefusalAsync(
            await viewer.GetAsync(Route($"areaId={Guid.NewGuid()}")), "an area that does not exist");

        var hidden = await CreateCaveAsync(await CreateAreaAsync(), "1952");
        (await viewer.GetAsync(Route($"caveId={hidden}"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        await DenyReadAsync(hidden);
        (await owner.GetAsync(Route($"caveId={hidden}"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        await ShouldBeRefusedAsync(viewer, $"caveId={hidden}", HttpStatusCode.NotFound, "feature.not_found");
        await ShouldBeRefusedAsync(viewer, $"caveId={Guid.NewGuid()}", HttpStatusCode.NotFound, "feature.not_found");

        // An area is not a cave, whoever asks.
        await ShouldBeRefusedAsync(owner, $"caveId={area}", HttpStatusCode.NotFound, "feature.not_found");
        await ShouldBeRefusedAsync(
            viewer, $"cavingGroupId={Guid.NewGuid()}", HttpStatusCode.NotFound, "caving_group.not_found");
    }

    [Fact]
    public async Task A_question_about_two_things_at_once_is_refused()
    {
        await ShouldBeRefusedAsync(
            viewer,
            $"areaId={Guid.NewGuid()}&cavingGroupId={Guid.NewGuid()}",
            HttpStatusCode.BadRequest,
            "validation.failed");
    }

    [Fact]
    public async Task Nothing_here_is_answered_to_a_caller_who_is_not_signed_in()
    {
        (await anonymous.GetAsync(Route(string.Empty))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await viewer.GetAsync(Route(string.Empty))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private static string Route(string scope) => $"/api/v1/stats/registry/timeline?{scope}";

    private static async Task<JsonElement> TimelineAsync(HttpClient client, string scope)
    {
        var response = await client.GetAsync(Route(scope));
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return JsonDocument.Parse(payload).RootElement.Clone();
    }

    private static async Task ShouldBeRefusedAsync(
        HttpClient client, string scope, HttpStatusCode status, string code)
    {
        var response = await client.GetAsync(Route(scope));
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, payload);
        JsonDocument.Parse(payload).RootElement.GetProperty("code").GetString().ShouldBe(code, payload);
    }

    private static List<(int From, int To, int Count, int SoFar)> PeriodsOf(JsonElement series) =>
        Periods(series.GetProperty("periods"));

    private static List<(int From, int To, int Count, int SoFar)> Periods(JsonElement periods) =>
    [
        .. periods.EnumerateArray().Select(p => (
            p.GetProperty("fromYear").GetInt32(),
            p.GetProperty("toYear").GetInt32(),
            p.GetProperty("count").GetInt32(),
            p.GetProperty("soFar").GetInt32())),
    ];

    private static List<(int Year, int Trips, decimal? Deepest, decimal? SoFar)> YearsOf(JsonElement trips) =>
    [
        .. trips.GetProperty("years").EnumerateArray().Select(y => (
            y.GetProperty("year").GetInt32(),
            y.GetProperty("trips").GetInt32(),
            Metres(y.GetProperty("deepestM")),
            Metres(y.GetProperty("deepestSoFarM")))),
    ];

    private static decimal? Metres(JsonElement value) =>
        value.ValueKind == JsonValueKind.Null ? null : value.GetDecimal();

    private async Task InDatabaseAsync(Func<SilexGisDbContext, Task> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await work(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    private async Task<T> InDatabaseAsync<T>(Func<SilexGisDbContext, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    private Task<int?> YearOfAsync(Guid cave) => InDatabaseAsync(db => db.Caves.AsNoTracking()
        .Where(c => c.Id == cave)
        .Select(c => EF.Property<int?>(c, CaveConfiguration.DiscoveryYear)).SingleAsync());

    private Task<Guid> CreateAreaAsync() => CreatedAsync("/api/v1/features", new
    {
        kind = "generic",
        name = $"Time area {Guid.NewGuid():N}"[..30],
        featureTypeId = karstAreaTypeId,
        visibility = "authenticated",
    });

    private Task<Guid> CreateGroupAsync() => CreatedAsync("/api/v1/caving-groups", new
    {
        name = $"Time club {Guid.NewGuid():N}"[..30],
        type = "cavingClub",
        description = (string?)null,
        website = (string?)null,
    });

    private Task<Guid> CreateCaveAsync(
        Guid areaId, string? discoveryDate, bool locationProtected = false) =>
        CreatedAsync("/api/v1/caves", new
        {
            name = $"Time {Guid.NewGuid():N}"[..30],
            caveTypeId,
            discoveryDate,
            parentId = areaId,
            visibility = "authenticated",
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });

    private async Task UpdateCaveAsync(Guid cave, string? discoveryDate)
    {
        var response = await owner.PutWithIfMatchAsync($"/api/v1/caves/{cave}", new
        {
            name = "Edited cave",
            caveTypeId,
            discoveryDate,
            visibility = "authenticated",
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
    }

    private async Task RestoreAsync(Guid cave, long auditEntryId)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/history/restore", new
        {
            entityType = "feature",
            entityId = cave,
            auditEntryId,
            fields = new[] { "DiscoveryDate" },
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        JsonDocument.Parse(payload).RootElement.GetProperty("applied").GetArrayLength().ShouldBe(1, payload);
    }

    private async Task<Guid> CreatedAsync(string route, object body)
    {
        var response = await owner.PostAsJsonAsync(route, body);
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    private Task FileUnderAsync(Guid cave, Guid group) => InDatabaseAsync(db => db.Features
        .Where(f => f.Id == cave)
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.CavingGroupId, (Guid?)group)));

    /// <summary>A trip as it would stand after its life so far, the state set directly: how a trip
    /// moves between states is not what is asked here.</summary>
    private async Task CreateTripAsync(
        Guid cave, Guid group, string date, ActivityState state, decimal depth, string visibility = "authenticated")
    {
        var trip = await CreatedAsync("/api/v1/trip-logs/", new
        {
            title = $"Time {Guid.NewGuid():N}",
            tripDate = date,
            organizingCavingGroupId = group,
            caveIds = new[] { cave },
            participants = Array.Empty<object>(),
            visibility,
            depthReachedM = depth,
        });
        await InDatabaseAsync(db => db.TripLogs.Where(t => t.Id == trip)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, state)));
    }

    private Task SeedSurveyAsync(
        Guid cave, params (DateOnly? On, double LengthM, SurveyShotFlags Flags)[] legs) => InDatabaseAsync(async db =>
    {
        var document = new Document { Title = $"Time {Guid.NewGuid():N}"[..20], OwnerUserId = ownerId };
        var version = new DocumentVersion
        {
            DocumentId = document.Id, VersionNumber = 1, IsCurrent = true, UploadedBy = ownerId,
        };
        var file = new StoredFile
        {
            DocumentVersionId = version.Id,
            StoragePath = Guid.NewGuid().ToString("N"),
            OriginalName = "invented.lox",
            MimeType = "application/octet-stream",
            SizeBytes = 1,
            Sha256 = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            Kind = FileKind.Other,
        };
        var model = new SurveyModel
        {
            CaveFeatureId = cave,
            Name = "Invented model",
            FileId = file.Id,
            Format = SurveyModelFormat.Lox,
            Status = SurveyModelStatus.Ready,
            IsCurrent = true,
        };
        db.AddRange(document, version, file, model);

        var geometries = NtsGeometryServices.Instance.CreateGeometryFactory(4326);
        for (var i = 0; i < legs.Length; i++)
        {
            db.SurveyShots.Add(new SurveyShot
            {
                SurveyModelId = model.Id,
                FromStationName = $"{i}",
                ToStationName = $"{i + 1}",
                Geom = geometries.CreateLineString(
                    [new CoordinateZ(25.4 + (i * 1e-5), 45.5, 900), new CoordinateZ(25.4 + ((i + 1) * 1e-5), 45.5, 899)]),
                LengthM = legs[i].LengthM,
                SurveyedOn = legs[i].On,
                Flags = legs[i].Flags,
            });
        }

        await db.SaveChangesAsync();
    });

    private async Task DenyReadAsync(Guid featureId)
    {
        var response = await owner.PutAsJsonAsync($"/api/v1/objects/feature/{featureId}/access", new
        {
            entries = new[]
            {
                new { subjectKind = "user", subjectId = viewerId, effect = "deny", actions = "Read", scopeKind = "object" },
            },
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }
}
