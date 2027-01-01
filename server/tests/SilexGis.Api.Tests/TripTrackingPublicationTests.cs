// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ImageMagick;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Profiles;
using SilexGis.Domain.ResLinks;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.PlaceStations;
using SilexGis.Infrastructure.RasterMaps;

namespace SilexGis.Api.Tests;

/// <summary>
/// Publishing a tracked trip: a link an administrator hands out, and the page somebody with no
/// account follows the party on.
/// </summary>
/// <remarks>
/// <para>
/// Every test that asserts something is invisible builds the state that would disclose it and
/// asserts the disclosure in the same test — the refused publication beside the granted one, the
/// dead token beside the live one, the anonymous envelope beside the signed-in read of the same
/// trip. A negative that passes for any reason is not a protection test: a page that 404s because
/// the token was typed wrongly proves nothing about protection, and only its twin says which of
/// the two happened.
/// </para>
/// <para>
/// Protection is switched on here through the write service that maintains the derived columns,
/// never by writing <c>location_protected</c> straight into the row. Writing the column by hand
/// leaves <c>is_protected_effective</c> stale, and a test doing that would pass whether or not
/// the rule under test works.
/// </para>
/// </remarks>
public sealed class TripTrackingPublicationTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;
    private readonly string connectionString;

    private HttpClient owner = null!;
    private HttpClient reader = null!;
    private HttpClient anonymous = null!;
    /// <summary>Putting a photograph in the public gallery is an administrator's act and nobody else's.</summary>
    private HttpClient publisher = null!;
    private string ownerEmail = null!;
    private long caveTypeId;

    public TripTrackingPublicationTests(PostgresFixture postgres)
    {
        connectionString = postgres.ConnectionString;
        filesRoot = Path.Combine(AppContext.BaseDirectory, "test-data", $"trkpub-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(
            connectionString,
            HostSettings(),
            // Workers off: the graph-extraction job would otherwise pick up the fake survey file
            // below, fail to parse it, and rewrite the very station rows these tests seed.
            JobWorkers.RemoveFrom);
    }

    /// <summary>
    /// What every host this class builds is configured with. Shared so a second host reads the
    /// same file store and signs delivery URLs with the same keys as the first.
    /// </summary>
    private Dictionary<string, string?> HostSettings() => new()
    {
        ["Files:Root"] = filesRoot,
        ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
    };

    /// <summary>
    /// A second host over the same database, run by an operator who has turned published names off.
    /// </summary>
    /// <remarks>
    /// The setting is read where the envelope is built rather than stored anywhere, so this is how
    /// a test compares the two answers to <em>one</em> published link: the trip, the share and the
    /// reports are the same rows, and the only difference between the two envelopes is the setting.
    /// </remarks>
    private SilexGisApiFactory NamesOffFactory()
    {
        var settings = HostSettings();
        settings["TripTracking:PublishRealNames"] = "false";
        return new SilexGisApiFactory(connectionString, settings, JobWorkers.RemoveFrom);
    }

    /// <summary>
    /// The members by which a published page learns what this installation has decided it may do.
    /// </summary>
    private static readonly string[] PresentationChoices =
    [
        "offersSiblingWatch", "offersLanguageChoice", "offersMomentLinks", "compactsReplayBarInFrame",
    ];

    /// <summary>
    /// A second host over the same database, run by an operator who has switched off every one of
    /// the things a published page does of its own accord.
    /// </summary>
    private SilexGisApiFactory PresentationOffFactory()
    {
        var settings = HostSettings();
        settings["TripTracking:OfferSiblingWatch"] = "false";
        settings["TripTracking:OfferLanguageChoice"] = "false";
        settings["TripPastTracks:OfferMomentLinks"] = "false";
        settings["TripPastTracks:CompactReplayBarInFrame"] = "false";
        return new SilexGisApiFactory(connectionString, settings, JobWorkers.RemoveFrom);
    }

    /// <summary>
    /// The whole of an envelope but those choices, with every signature taken out of the addresses
    /// it carries: each is signed afresh on every read, so they are what two answers to one link
    /// always differ in and nothing else is.
    /// </summary>
    private static string WithoutChoices(JsonElement envelope)
    {
        var node = JsonNode.Parse(envelope.GetRawText())!.AsObject();
        foreach (var choice in PresentationChoices) node.Remove(choice);
        return SignaturesBlanked.Replace(node.ToJsonString(), "token=");
    }

    private static readonly Regex SignaturesBlanked = new(@"token=[^&""]*", RegexOptions.Compiled);

    /// <summary>What a followed page calls each member of the party, in the envelope's order.</summary>
    private static List<string?> Labels(JsonElement envelope) =>
        [.. envelope.GetProperty("participants").EnumerateArray()
            .Select(p => p.GetProperty("label").ValueKind == JsonValueKind.Null
                ? null
                : p.GetProperty("label").GetString())];

    public async ValueTask InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        ownerEmail = $"pub-own-{suffix}@t.local";
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pub-own-{suffix}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"pub-read-{suffix}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"pub-adm-{suffix}@t.local");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
        }

        owner = await AuthHelper.BearerClientAsync(factory, $"pub-own-{suffix}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"pub-read-{suffix}@t.local");
        publisher = await AuthHelper.BearerClientAsync(factory, $"pub-adm-{suffix}@t.local");
        anonymous = factory.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        try { Directory.Delete(filesRoot, recursive: true); } catch { /* best effort */ }
    }

    /// <summary>
    /// The load-bearing one. A trip in a protected cave cannot be published at all — not
    /// blurred, not partial — and the identical trip in an open cave publishes and hands a
    /// follower the party, the stations and the survey model to draw them in. Without the second
    /// half the first proves only that minting can fail.
    /// </summary>
    [Fact]
    public async Task A_protected_caves_trip_is_refused_publication_and_an_open_ones_is_followed()
    {
        var guarded = await TrackedTripAsync("Guarded", locationProtected: true);
        var refused = await owner.PostAsync(Shares(guarded.Trip), null);
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync());
        (await refused.Content.ReadAsStringAsync()).ShouldContain("tracking.publication_refused_protected");
        // Nothing was published, so nothing is listed — a refusal that had written a row would
        // leave a link somebody could later revoke and believe had been live.
        (await BodyAsync(await owner.GetAsync(Shares(guarded.Trip)))).GetArrayLength().ShouldBe(0);

        var open = await TrackedTripAsync("Open", locationProtected: false);
        var (_, token) = await PublishAsync(open.Trip);

        // The token is in the mint response and nowhere else — the managing list carries
        // metadata only, because the plaintext is not stored to be listed.
        var listed = await owner.GetAsync(Shares(open.Trip));
        var listedRaw = await listed.Content.ReadAsStringAsync();
        listedRaw.ShouldNotContain(token);
        JsonDocument.Parse(listedRaw).RootElement.GetArrayLength().ShouldBe(1);

        var page = await FollowAsync(token);
        page.GetProperty("title").GetString().ShouldNotBeNullOrWhiteSpace();
        page.GetProperty("tripDate").GetString().ShouldBe("2026-09-12");
        page.GetProperty("state").GetString().ShouldBe("armed");
        page.GetProperty("positionsWithheld").GetBoolean().ShouldBeFalse();
        var follower = page.GetProperty("participants").EnumerateArray().Single();
        follower.GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
        follower.GetProperty("in").GetBoolean().ShouldBeTrue();
        follower.GetProperty("out").GetBoolean().ShouldBeFalse();
        follower.GetProperty("lastRecordedAt").ValueKind.ShouldNotBe(JsonValueKind.Null);

        // The model travels as a short-lived signed URL the viewer can fetch with no account,
        // and the coordinate system travels as a string beside it rather than as a second
        // anonymous route to go and ask.
        var model = page.GetProperty("model");
        model.GetProperty("sourceEpsg").GetInt32().ShouldBe(31700);
        model.GetProperty("proj4").GetString().ShouldNotBeNullOrWhiteSpace();
        var modelUrl = model.GetProperty("modelUrl").GetString()!;
        modelUrl.ShouldContain("token=");
        var delivered = await anonymous.GetAsync(modelUrl);
        delivered.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await delivered.Content.ReadAsByteArrayAsync()).ShouldBe(new byte[] { 1, 2, 3, 4 });
    }

    /// <summary>
    /// Publishing hands over the cave's survey drawing and its station names, so it takes the
    /// right to share that cave and not only the right to run the trip. The same person, the
    /// same trip and the same cave publish the moment that one right is there — which is what
    /// says the refusal was about the right and not about anything else in the arrangement.
    /// </summary>
    [Fact]
    public async Task Publishing_takes_the_right_to_share_the_trips_cave()
    {
        // The cave and its model belong to one account; another runs a trip in it. Both are
        // editors, so the trip is unambiguously theirs to write — the only thing in question is
        // whether the cave may leave the installation.
        var cave = await CreateCaveAsync(locationProtected: false);
        var model = await SeedModelWithStationsAsync(cave);

        var email = $"pub-guide-{Guid.NewGuid():N}"[..20] + "@t.local";
        var guideId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, email);
        var guide = await AuthHelper.BearerClientAsync(factory, email);

        var (trip, cavers, _) = await CreateTripAsync("Guided", guests: 1, client: guide);
        (await PutConfigAsync(guide, trip, new { state = "armed", surveyModelId = model }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await guide.PostAsJsonAsync($"/api/v1/trip-logs/{trip}/tracking/events", new
        {
            caverIds = new[] { cavers[0] },
            kind = "atStation",
            stationName = "cave.upper.2",
        })).StatusCode.ShouldBe(HttpStatusCode.OK);

        // One right taken away and nothing else: they still read the cave, still place it, still
        // write the trip — the tracking configuration above proves all three.
        await SetCaveShareDenyAsync(guideId, cave, denied: true);

        var refused = await guide.PostAsync(Shares(trip), null);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await refused.Content.ReadAsStringAsync());
        (await refused.Content.ReadAsStringAsync()).ShouldContain("tracking.publication_refused_cave");
        // A refusal that had written a row would leave a link somebody could later revoke and
        // believe had been live.
        (await BodyAsync(await guide.GetAsync(Shares(trip)))).GetArrayLength().ShouldBe(0);

        // The positive twin: one right restored, everything else untouched.
        await SetCaveShareDenyAsync(guideId, cave, denied: false);
        var (_, token) = await PublishAsync(trip, guide);
        (await FollowAsync(token)).GetProperty("participants").EnumerateArray().Single()
            .GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
    }

    /// <summary>
    /// The right to share a cave is not the right to read it: a person a cave is denied to may
    /// still hold the share right their role gives over every cave. A published page shows the
    /// trip's cave and the station a report placed somebody at in any other cave, so publishing
    /// asks Read of each of them as well — refused with the same answer a missing share right
    /// gets, and the same trip publishes the moment the deny is gone.
    /// </summary>
    [Fact]
    public async Task Publishing_takes_the_right_to_read_every_cave_the_page_shows()
    {
        var cave = await CreateCaveAsync(locationProtected: false);
        var model = await SeedModelWithStationsAsync(cave);
        var earlierCave = await CreateCaveAsync(locationProtected: false);
        var earlierModel = await SeedModelWithStationsAsync(earlierCave);

        var email = $"pub-reader-{Guid.NewGuid():N}"[..20] + "@t.local";
        var guideId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, email);
        var guide = await AuthHelper.BearerClientAsync(factory, email);

        // A report placed on the earlier cave's survey, then the watch closed, moved to the trip's
        // cave and armed again: the page shows the earlier cave's station beside the trip's cave.
        var (trip, cavers, _) = await CreateTripAsync("Read", guests: 1, client: guide);
        (await PutConfigAsync(guide, trip, new { state = "armed", surveyModelId = earlierModel }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await guide.PostAsJsonAsync($"/api/v1/trip-logs/{trip}/tracking/events", new
        {
            caverIds = new[] { cavers[0] },
            kind = "atStation",
            stationName = "cave.upper.2",
        })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PutConfigAsync(guide, trip, new { state = "closed", surveyModelId = model }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PutConfigAsync(guide, trip, new { state = "armed" })).StatusCode.ShouldBe(HttpStatusCode.OK);

        foreach (var denied in new[] { cave, earlierCave })
        {
            await SetCaveReadDenyAsync(guideId, denied, deny: true);
            var refused = await guide.PostAsync(Shares(trip), null);
            var body = await refused.Content.ReadAsStringAsync();
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, body);
            body.ShouldContain("tracking.publication_refused_cave");
            (await BodyAsync(await guide.GetAsync(Shares(trip)))).GetArrayLength().ShouldBe(0);
            await SetCaveReadDenyAsync(guideId, denied, deny: false);
        }

        var (shareId, _) = await PublishAsync(trip, guide);

        // Replacing a link publishes it again, and is asked the same.
        await SetCaveReadDenyAsync(guideId, earlierCave, deny: true);
        var replaced = await guide.PostAsync($"{Shares(trip)}/{shareId}/replace", null);
        replaced.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await replaced.Content.ReadAsStringAsync());

        // Once the earlier cave's position is protected the page leaves its station out, so the
        // page shows nothing of it, and who may read it is no longer asked.
        await SetLocationProtectedAsync(earlierCave, true);
        var without = await guide.PostAsync($"{Shares(trip)}/{shareId}/replace", null);
        without.IsSuccessStatusCode.ShouldBeTrue(await without.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// The publication refusal does not rest on the derived protection column alone. A cave
    /// whose root flag is set while that column still says otherwise is refused — and the same
    /// trip through the same link was being followed a moment earlier, which is what says the
    /// disagreement closed it rather than anything else about the fixture.
    /// </summary>
    /// <remarks>
    /// The one place in this file that writes <c>location_protected</c> by hand, and the reason
    /// is the opposite of the usual one: the state under test IS the state where the flag and
    /// the derived column disagree, and only a write that skips the service can produce it. The
    /// disagreement is asserted below rather than assumed, so a future write path that did
    /// recompute the column would fail this test instead of quietly making it prove nothing.
    /// </remarks>
    [Fact]
    public async Task A_cave_whose_protection_column_has_gone_stale_is_still_refused()
    {
        var trip = await TrackedTripAsync("Drift", locationProtected: false);
        var (_, token) = await PublishAsync(trip.Trip);

        var open = await FollowAsync(token);
        open.GetProperty("participants").EnumerateArray().Single()
            .GetProperty("stationName").GetString().ShouldBe("cave.upper.2");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.Features.Where(f => f.Id == trip.Cave)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, true));
        }

        (await ProtectionColumnsAsync(trip.Cave)).ShouldBe((Root: true, Derived: false),
            "this test is only about a disagreement, so the disagreement has to exist");

        (await anonymous.GetAsync(Follow(token))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var refused = await owner.PostAsync(Shares(trip.Trip), null);
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync());
        (await refused.Content.ReadAsStringAsync()).ShouldContain("tracking.publication_refused_protected");
    }

    /// <summary>
    /// What a follower is actually handed: a capability for one file. The same token against
    /// another file — one belonging to the very same cave — opens nothing, so the envelope is a
    /// drawing rather than a way into the file store.
    /// </summary>
    [Fact]
    public async Task The_delivery_url_a_follower_is_handed_reaches_that_file_alone()
    {
        var trip = await TrackedTripAsync("Delivery", locationProtected: false);
        var (_, token) = await PublishAsync(trip.Trip);

        var modelUrl = (await FollowAsync(token)).GetProperty("model").GetProperty("modelUrl").GetString()!;
        (await anonymous.GetAsync(modelUrl)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var neighbour = await FileIdOfModelAsync(await SeedModelWithStationsAsync(trip.Cave));
        var pointedElsewhere = modelUrl.Replace(
            (await FileIdOfModelAsync(trip.Model)).ToString(), neighbour.ToString(), StringComparison.OrdinalIgnoreCase);
        pointedElsewhere.ShouldNotBe(modelUrl, "the two files must differ for this to prove anything");
        (await anonymous.GetAsync(pointedElsewhere)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// The address a follower is handed names the file it delivers, so a re-read of the same trip
    /// is recognisably the same survey and a survey that has been swapped is recognisably not.
    /// </summary>
    /// <remarks>
    /// <b>A page keeps the address it first loaded, and it has to know when not to.</b> The
    /// envelope is re-read every minute and re-signs the same file each time, so a viewer handed
    /// the newest string would re-download the survey and reset its camera once a minute. But a
    /// coordinator may re-point an armed watch at a corrected survey while the party is
    /// underground, and a page that kept the first address forever would then draw the old
    /// geometry under the new survey's station names. The followed page tells the two apart by the
    /// address's path — everything before the signature — and this is the property of the server
    /// that makes that reading sound. There is deliberately no survey identifier on the envelope
    /// to compare instead.
    /// </remarks>
    [Fact]
    public async Task The_delivery_url_keeps_its_path_across_re_reads_and_changes_it_when_the_survey_does()
    {
        var trip = await TrackedTripAsync("Same survey, fresh signature", locationProtected: false);
        var (_, token) = await PublishAsync(trip.Trip);

        static string PathOf(JsonElement envelope)
        {
            var url = envelope.GetProperty("model").GetProperty("modelUrl").GetString()!;
            var query = url.IndexOf('?', StringComparison.Ordinal);
            return query < 0 ? url : url[..query];
        }

        var first = PathOf(await FollowAsync(token));
        // A minute later, the same trip and the same survey: whatever the signature says, the file
        // being delivered is the one already in the browser.
        PathOf(await FollowAsync(token)).ShouldBe(first);

        // And the corrected survey, uploaded and pointed at mid-trip: a different drawing, said by
        // a different address, which is the only thing telling the page to take it up.
        var corrected = await SeedModelWithStationsAsync(trip.Cave);
        (await PutConfigAsync(owner, trip.Trip, new { state = "armed", surveyModelId = corrected }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        PathOf(await FollowAsync(token)).ShouldNotBe(first);
    }

    /// <summary>
    /// The drawing a stranger downloads says nothing about the upload it came from: not what
    /// somebody called the file, and not the number the file store keeps it under.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A survey file is named by whoever uploaded it, and surveyors name files after caves. The
    /// published envelope is built to carry no cave or survey identity, so a download that
    /// announced <c>filename=…</c> would hand over, in a header nobody looks at, the one thing the
    /// body was kept clear of.
    /// </para>
    /// <para>
    /// <b>The same file fetched by a signed-in member keeps its name</b> — that is the half that
    /// shows the first assertion is about the published address and not about a route that has
    /// simply stopped naming anything. A member downloading a survey to work on it needs the file
    /// to arrive called what it is called.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task The_published_drawing_arrives_without_the_uploads_name_and_a_members_download_keeps_it()
    {
        var trip = await TrackedTripAsync("Nameless", locationProtected: false);
        var (_, token) = await PublishAsync(trip.Trip);
        var fileId = await FileIdOfModelAsync(trip.Model);

        var modelUrl = (await FollowAsync(token)).GetProperty("model").GetProperty("modelUrl").GetString()!;
        using var published = await anonymous.GetAsync(modelUrl);
        published.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await published.Content.ReadAsByteArrayAsync()).ShouldBe(
            new byte[] { 1, 2, 3, 4 }, "the bytes are the survey's own, or this proves nothing about delivering it");

        // Every header of the answer, read as text: the name could travel in more than one of
        // them, and in more than one spelling of the same header.
        var headers = string.Join(
            '\n',
            published.Headers.Concat(published.Content.Headers)
                .Select(h => $"{h.Key}: {string.Join(", ", h.Value)}"));
        headers.ShouldNotContain("publication", Case.Insensitive);
        headers.ShouldNotContain(fileId.ToString("D"), Case.Insensitive);
        headers.ShouldNotContain(fileId.ToString("N"), Case.Insensitive);
        // Still a download and not a page: these are bytes somebody uploaded, and a browser sent
        // to this address must save them rather than render them under the application's origin.
        published.Content.Headers.ContentDisposition.ShouldNotBeNull().DispositionType.ShouldBe("attachment");

        var own = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-models/{trip.Model}");
        using var members = await owner.GetAsync(own.GetProperty("modelUrl").GetString()!);
        members.StatusCode.ShouldBe(HttpStatusCode.OK);
        members.Content.Headers.ContentDisposition.ShouldNotBeNull()
            .FileName.ShouldNotBeNull().Trim('"').ShouldBe("publication.3d");
    }

    /// <summary>
    /// Revoked, unknown, malformed and oversized tokens are one answer, and the live link beside
    /// them is the half that says the answer means something.
    /// </summary>
    [Fact]
    public async Task A_revoked_link_answers_exactly_as_an_invented_one_while_a_live_link_opens()
    {
        var trip = await TrackedTripAsync("Two links", locationProtected: false);
        var doomed = await PublishAsync(trip.Trip);
        var kept = await PublishAsync(trip.Trip);

        // Positive half, before anything is revoked: both open.
        (await anonymous.GetAsync(Follow(doomed.Token))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anonymous.GetAsync(Follow(kept.Token))).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await RevokeAsync(trip.Trip, doomed.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var revoked = await anonymous.GetAsync(Follow(doomed.Token));
        var unknown = await anonymous.GetAsync(Follow("Zm9yZ2VkLXRva2VuLXRoYXQtd2FzLW5ldmVyLW1pbnRlZA"));
        var malformed = await anonymous.GetAsync(Follow("not a token"));
        var oversized = await anonymous.GetAsync(Follow(new string('a', 400)));

        var shapes = new List<string>();
        foreach (var answer in new[] { revoked, unknown, malformed, oversized })
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            shapes.Add(await RefusalShapeAsync(answer));
        }

        shapes[0].ShouldContain("tracking.share_not_found");
        shapes.Distinct().Count().ShouldBe(1, "a follower must not be able to tell why a token failed");

        // And the other link is untouched: revoking is per link, not per trip.
        (await anonymous.GetAsync(Follow(kept.Token))).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Revoking twice is the same fact said twice.
        (await RevokeAsync(trip.Trip, doomed.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    /// <summary>
    /// A deleted trip's address answers exactly as one nobody ever minted, on the followed page
    /// and on every route the same link opens — and opens again when the trip is put back,
    /// because deleting the trip kept the link.
    /// </summary>
    /// <remarks>
    /// The link is found by looking its token up with nobody signed in to ask anything else of,
    /// so the lookup itself has to miss while the trip is deleted. An answer that said "deleted"
    /// — or differed from the invented token's in any way — would tell a stranger holding the
    /// address that it had once been real, and that the trip behind it still exists somewhere.
    /// </remarks>
    [Fact]
    public async Task A_deleted_trips_address_answers_exactly_as_an_invented_one_until_the_trip_is_back()
    {
        var followed = await TrackedTripAsync("Followed, then deleted", locationProtected: false);
        var (_, token) = await PublishAsync(followed.Trip);
        var invented = "Zm9yZ2VkLXRva2VuLXRoYXQtd2FzLW5ldmVyLW1pbnRlZA";

        // Positive half: the page, the live list and the archive all open on this link.
        string[] routes = ["", "/live", "/past"];
        foreach (var route in routes)
        {
            (await anonymous.GetAsync(Follow(token) + route)).StatusCode
                .ShouldBe(HttpStatusCode.OK, $"the link never opened '{route}'");
        }

        (await owner.DeleteAsync($"/api/v1/trip-logs/{followed.Trip}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // One answer per route, and the same one an invented token gets on that route.
        foreach (var route in routes.Append($"/past/{followed.Trip}"))
        {
            var deleted = await anonymous.GetAsync(Follow(token) + route);
            var unknown = await anonymous.GetAsync(Follow(invented) + route);
            deleted.StatusCode.ShouldBe(HttpStatusCode.NotFound, $"a deleted trip still answers on '{route}'");
            unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await RefusalShapeAsync(deleted)).ShouldBe(
                await RefusalShapeAsync(unknown),
                $"'{route}' tells a deleted trip's address from an invented one");
        }

        // The link was not removed, and nobody who may run the trip can list it meanwhile either.
        (await owner.GetAsync(Shares(followed.Trip))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.TripTrackingShares.AsNoTracking().CountAsync(s => s.TripLogId == followed.Trip)).ShouldBe(0);
            (await db.TripTrackingShares.AsNoTracking().IgnoreQueryFilters()
                .CountAsync(s => s.TripLogId == followed.Trip)).ShouldBe(1);
        }

        (await owner.PostAsync($"/api/v1/trip-logs/{followed.Trip}/restore", null))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // Back, on the same address, with the party where it was last reported.
        var page = await FollowAsync(token);
        page.GetProperty("participants").EnumerateArray().Single()
            .GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
    }

    /// <summary>
    /// A link with an end, and the end is not a distinguishable answer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Until this existed a follow link ended in exactly one way — somebody revoking it — and that
    /// is the one remedy the workflow does not actually cover: the paste-in block puts the token
    /// into a club's own article, which is indexed and archived, so an address handed over in March
    /// is still fetchable in November from a page nobody has edited since. The expiry needs nobody
    /// to remember anything.
    /// </para>
    /// <para>
    /// The live link beside the lapsed one is what makes this a test of the window rather than of
    /// the route 404ing: the two rows differ in one column. And the refusal is compared against an
    /// invented token's, because an answer that said "expired" would tell a stranger holding a
    /// guess that their guess was once real.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task A_lapsed_link_answers_exactly_as_an_invented_one_while_a_live_link_opens()
    {
        var trip = await TrackedTripAsync("A link that ends", locationProtected: false);
        var doomed = await PublishAsync(trip.Trip);
        var kept = await PublishAsync(trip.Trip);

        // Both open while both are inside their window. Without this the assertion below proves
        // only that the route can 404.
        (await anonymous.GetAsync(Follow(doomed.Token))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anonymous.GetAsync(Follow(kept.Token))).StatusCode.ShouldBe(HttpStatusCode.OK);

        await ExpireAsync(doomed.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

        var lapsed = await anonymous.GetAsync(Follow(doomed.Token));
        var unknown = await anonymous.GetAsync(Follow("Zm9yZ2VkLXRva2VuLXRoYXQtd2FzLW5ldmVyLW1pbnRlZA"));

        lapsed.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await RefusalShapeAsync(lapsed)).ShouldBe(
            await RefusalShapeAsync(unknown),
            "a lapsed link must be indistinguishable from one that never existed");

        // Per link, not per trip: the other one is inside its own window and untouched.
        (await anonymous.GetAsync(Follow(kept.Token))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// The mint says when the link ends, and the managing list goes on saying it.
    /// </summary>
    /// <remarks>
    /// The token exists in one response and can never be shown again, so the mint is the only
    /// moment somebody pasting an address into an article can be told how long it will answer — and
    /// the list is the only place they can come back to and find out afterwards. Both are asserted
    /// against the same instant, because two surfaces disagreeing about when a publication ends
    /// would be worse than neither saying.
    /// </remarks>
    [Fact]
    public async Task The_mint_and_the_list_say_the_same_end()
    {
        var trip = await TrackedTripAsync("Published until", locationProtected: false);

        var minted = await owner.PostAsync(Shares(trip.Trip), null);
        minted.StatusCode.ShouldBe(HttpStatusCode.Created, await minted.Content.ReadAsStringAsync());
        var expiresAt = (await BodyAsync(minted)).GetProperty("expiresAt").GetDateTimeOffset();

        // A real end rather than a placeholder, and inside the configured window rather than at
        // some far horizon: an expiry ten years out is not an expiry.
        expiresAt.ShouldBeGreaterThan(DateTimeOffset.UtcNow);
        expiresAt.ShouldBeLessThan(DateTimeOffset.UtcNow.AddDays(60));

        var listed = await owner.GetAsync(Shares(trip.Trip));
        listed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var row = JsonDocument.Parse(await listed.Content.ReadAsStringAsync()).RootElement
            .EnumerateArray().Single();
        row.GetProperty("expiresAt").GetDateTimeOffset().ShouldBe(expiresAt);
        // And the list still carries no token, which is the thing it must never start doing.
        row.EnumerateObject().Select(m => m.Name).ShouldNotContain("token");
    }

    /// <summary>
    /// Closing the watch closes the page, after a window in which it can still say the party is out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Three hosts over one database, and only the grace setting differs between them — so what
    /// is being read is the window rather than the fact that the watch was closed. The same token,
    /// the same rows: one answer where a grace is kept, and the other both where none was set and
    /// where none was written out, which is the same installation said two ways.
    /// </para>
    /// <para>
    /// The grace window is the half that is easy to argue away: the instant a coordinator closes
    /// the watch is the instant the page has its most important thing to say, to the people who
    /// have been refreshing it all evening. A page that went dark then would look exactly like the
    /// party having stopped being reported.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task Closing_the_watch_leaves_a_grace_window_and_an_installation_may_have_none()
    {
        var trip = await TrackedTripAsync("Everybody out", locationProtected: false);
        var share = await PublishAsync(trip.Trip);

        (await PutConfigAsync(owner, trip.Trip, new { state = "closed" }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // Where a grace is kept: still answering, and still answering with the party — which is
        // the whole point of the window rather than merely of the status code.
        using var graced = GraceFactory();
        using var reader = graced.CreateClient();
        var final = await FollowAsync(share.Token, reader);
        final.GetProperty("state").GetString().ShouldBe("closed");
        final.GetProperty("participants").GetArrayLength().ShouldBeGreaterThan(0);

        // Where none is: the followed page is over the moment the watch is closed. The settings as
        // shipped and a zero an operator wrote are read alike.
        using var noGrace = NoGraceFactory();
        using var strangerElsewhere = noGrace.CreateClient();
        foreach (var stranger in new[] { anonymous, strangerElsewhere })
        {
            var refused = await stranger.GetAsync(Follow(share.Token));
            refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await RefusalShapeAsync(refused)).ShouldBe(
                await RefusalShapeAsync(
                    await stranger.GetAsync(Follow("Zm9yZ2VkLXRva2VuLXRoYXQtd2FzLW5ldmVyLW1pbnRlZA"))),
                "a link whose watch has closed must be indistinguishable from one that never existed");
        }
    }

    /// <summary>
    /// A watch that is not running is not published, and minting says so rather than handing over
    /// an address that opens nothing.
    /// </summary>
    [Fact]
    public async Task Publishing_takes_a_running_watch_and_refuses_one_that_is_not()
    {
        var trip = await TrackedTripAsync("Stood down", locationProtected: false);

        // The positive half first, so the refusal below cannot be the trip simply being
        // unpublishable for some other reason.
        (await owner.PostAsync(Shares(trip.Trip), null)).StatusCode.ShouldBe(HttpStatusCode.Created);

        (await PutConfigAsync(owner, trip.Trip, new { state = "closed" }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var refused = await owner.PostAsync(Shares(trip.Trip), null);
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await RefusalShapeAsync(refused)).ShouldContain("tracking.publication_refused_not_armed");
    }

    /// <summary>
    /// A member of the party who cannot publish can still learn that the trip is published.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The gap this closes: the list of links takes write access to the trip, the tracking state
    /// carried no fact about publication, and nothing told anybody — so somebody whose real name
    /// was on a public page, by this installation's default, had no way at all to find out.
    /// </para>
    /// <para>
    /// Asserted through a reader who cannot write the trip, and paired in both directions: before
    /// anything is published the same reader is told nothing, and after the link is taken back they
    /// are told nothing again. A field that always answered would be no better than the silence it
    /// replaced. And the read is checked for carrying no token, because the fact must not become a
    /// second copy of the capability.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task The_trips_own_read_says_it_is_published_to_somebody_who_cannot_publish_it()
    {
        var trip = await TrackedTripAsync("Told at last", locationProtected: false);

        var before = await StateAsync(reader, trip.Trip);
        before.GetProperty("publishedAt").ValueKind.ShouldBe(JsonValueKind.Null);
        before.GetProperty("publishedUntil").ValueKind.ShouldBe(JsonValueKind.Null);

        var share = await PublishAsync(trip.Trip);

        // The reader may not even list the links, which is the surface this one exists beside.
        (await reader.GetAsync(Shares(trip.Trip))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var published = await StateAsync(reader, trip.Trip);
        published.GetProperty("publishedAt").ValueKind.ShouldBe(JsonValueKind.String);
        published.GetProperty("publishedUntil").GetDateTimeOffset()
            .ShouldBeGreaterThan(DateTimeOffset.UtcNow);
        published.ToString().ShouldNotContain(share.Token);

        (await RevokeAsync(trip.Trip, share.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var after = await StateAsync(reader, trip.Trip);
        after.GetProperty("publishedAt").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    /// <summary>
    /// The trip's own read tells each participant what the published page calls them, in the same
    /// words the page uses.
    /// </summary>
    /// <remarks>
    /// Read off both surfaces in one test and compared, because the value of the field is that it
    /// is the page's answer and not an approximation of it: a signed-in surface that said "a place
    /// in the party" about somebody the page names would be worse than saying nothing. The captions
    /// are what let the two be lined up at all — the published envelope carries no caver id, by
    /// design.
    /// </remarks>
    [Fact]
    public async Task The_trips_own_read_says_what_the_published_page_calls_each_person()
    {
        var trip = await TrackedTripAsync("Named where they can see it", locationProtected: false, guests: 2);
        await CaptionAsync(trip.Trip, trip.Cavers[0], "The trip leader");
        var share = await PublishAsync(trip.Trip);

        var signedIn = await StateAsync(owner, trip.Trip);
        var page = await FollowAsync(share.Token);

        var told = signedIn.GetProperty("participants").EnumerateArray()
            .ToDictionary(
                p => p.GetProperty("caverId").GetGuid(),
                p => p.GetProperty("publishedAs").ValueKind == JsonValueKind.Null
                    ? null
                    : p.GetProperty("publishedAs").GetString());

        // The captioned one, by the id that was captioned: the caption is what the page prints, and
        // it is what the reader is told.
        told[trip.Cavers[0]].ShouldBe("The trip leader");
        Member(page, "The trip leader").GetProperty("label").GetString().ShouldBe("The trip leader");

        // And the whole answer, compared as a set against the page's own. Deliberately not by
        // position: the helper hands back cavers ordered by id and the names it invented in the
        // order it invented them, so a test that lined the two lists up would be right about half
        // the time and would fail on the other half with nothing to say why.
        //
        // This is also the stronger claim. What matters is not that some name arrived but that the
        // two surfaces say the same thing about the same party — the signed-in read cannot be
        // approximating the page, because a follower is looking at the second list and a member is
        // reading the first.
        told.Values.Order(StringComparer.Ordinal).ShouldBe(Labels(page).Order(StringComparer.Ordinal));

        // And the uncaptioned half really is the roster's own name rather than an echo of the
        // caption column: of the two people on this trip the page names one by the caption and the
        // other by a name the trip was built with.
        var named = told.Values.OfType<string>().ToList();
        named.Count.ShouldBe(2);
        named.ShouldContain("The trip leader");
        named.ShouldContain(name => trip.Names.Contains(name));
    }

    /// <summary>
    /// An installation that publishes nobody's name tells them that too.
    /// </summary>
    /// <remarks>
    /// The twin of the test above, and the one that proves the field runs the published page's rule
    /// rather than reading the roster: same rows, same trip, one setting different, and the answer
    /// on the signed-in read changes with it.
    /// </remarks>
    [Fact]
    public async Task Where_no_names_are_published_the_read_says_the_page_will_name_nobody()
    {
        var trip = await TrackedTripAsync("Numbered party", locationProtected: false);
        (await StateAsync(owner, trip.Trip)).GetProperty("participants").EnumerateArray()
            .ShouldAllBe(p => p.GetProperty("publishedAs").ValueKind == JsonValueKind.String);

        using var namesOff = NamesOffFactory();
        using var quiet = await AuthHelper.BearerClientAsync(namesOff, ownerEmail);

        (await StateAsync(quiet, trip.Trip)).GetProperty("participants").EnumerateArray()
            .ShouldAllBe(p => p.GetProperty("publishedAs").ValueKind == JsonValueKind.Null);
    }

    /// <summary>
    /// The people a published page names are told that it exists.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The trip's own page says a trip is published and cannot be muted, but it only helps somebody
    /// who goes and looks — and nobody opens a trip they were on last week to check whether
    /// something changed about it. A publication is an event with a moment, so the thing that
    /// matches it is a message sent at that moment.
    /// </para>
    /// <para>
    /// Both directions in one test. Nothing is queued at all for a trip nobody published — which is
    /// what keeps this from passing against a build that notified on every trip write — and after
    /// the link is minted the recipients are exactly the one roster member who holds an account.
    /// Asserted as an equality rather than as "contains", because the two ways this goes wrong are
    /// telling nobody and telling everybody, and only an equality catches the second: the trip's
    /// other participant is a guest with no account and must be reached by nothing, and no account
    /// off the roster may be reached at all.
    /// </para>
    /// <para>
    /// That the person who published is not told is the shared recipient rule's doing and is tested
    /// where that rule lives; it is deliberately not claimed here, because the account that
    /// publishes in this test is not on the trip's roster and an assertion about it would read as a
    /// proof while being true for the wrong reason.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task Publishing_tells_the_party_and_reaches_nobody_else()
    {
        var memberEmail = $"pub-member-{Guid.NewGuid():N}"[..24] + "@t.local";
        var memberUserId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, memberEmail);
        var memberCaver = await CaverOfUserAsync(memberUserId);

        var trip = await TrackedTripAsync(
            "Somebody should know", locationProtected: false, memberCaver: memberCaver);

        // Nothing has been published, so nothing has been said. Without this the assertion below
        // would pass against a server that queued a notice on every trip write.
        (await PublishedNoticesAsync(trip.Trip)).ShouldBeEmpty();

        _ = await PublishAsync(trip.Trip);

        (await PublishedNoticesAsync(trip.Trip)).ShouldBe([memberUserId]);
    }

    /// <summary>
    /// A follower is told the party's names — the roster's own, which is what this installation
    /// publishes by default — and still nothing that identifies anybody beyond that.
    /// </summary>
    /// <remarks>
    /// The two halves are one test on purpose. That names arrive says nothing on its own unless
    /// the same body is also shown to carry no caver identity: a page that published the names by
    /// publishing the people would satisfy the first sentence and defeat the point of the second.
    /// The signed-in read of the same trip is here for the other direction — it keys by
    /// <c>caverId</c> and it keeps doing so, so publishing names widened the public envelope and
    /// changed nothing about what a caller with an account is told.
    /// </remarks>
    [Fact]
    public async Task The_published_party_is_named_from_the_roster_and_still_carries_no_caver_identity()
    {
        var trip = await TrackedTripAsync("Naming", locationProtected: false, guests: 2);
        var (_, token) = await PublishAsync(trip.Trip);

        var raw = await (await anonymous.GetAsync(Follow(token))).Content.ReadAsStringAsync();
        foreach (var caver in trip.Cavers)
        {
            raw.Contains(caver.ToString(), StringComparison.OrdinalIgnoreCase).ShouldBeFalse(
                "the published envelope is keyed by a place in the party, never by a person");
        }

        var before = JsonDocument.Parse(raw).RootElement.GetProperty("participants").EnumerateArray().ToList();
        before.Count.ShouldBe(2);
        before.Select(p => p.GetProperty("ordinal").GetInt32()).ShouldBe(new[] { 1, 2 });
        // The names the roster holds, and exactly those: not a rendering of the ordinal, and not
        // somebody else's name — which is why the trip's own names are compared and not merely
        // the fact that some string arrived.
        before.Select(p => p.GetProperty("label").GetString()).Order()
            .ShouldBe(trip.Names.Order());

        // The signed-in read of the same trip is unchanged by any of this: it names the cavers by
        // identity, as it always has, and the caption field stays empty because nobody typed one.
        var signedIn = await StateAsync(owner, trip.Trip);
        signedIn.GetProperty("participants").EnumerateArray()
            .Select(p => p.GetProperty("caverId").GetGuid())
            .Order()
            .ShouldBe(trip.Cavers.Order());
        signedIn.GetProperty("participants").EnumerateArray()
            .ShouldAllBe(p => p.GetProperty("label").ValueKind == JsonValueKind.Null);
        signedIn.GetProperty("publishesRealNames").GetBoolean().ShouldBeTrue(
            "the panel that mints a link words itself from this, so it has to say what the page does");

        // Naming somebody is still a deliberate act and still wins: the caption is what the page
        // shows, and the person nobody captioned keeps the roster's name.
        var named = await owner.PutAsJsonAsync(
            $"/api/v1/trip-logs/{trip.Trip}/tracking/participants/{trip.Cavers[0]}",
            new { label = "Ana P." });
        named.StatusCode.ShouldBe(HttpStatusCode.OK, await named.Content.ReadAsStringAsync());

        var after = (await FollowAsync(token)).GetProperty("participants").EnumerateArray().ToList();
        after.Count(p => p.GetProperty("label").GetString() == "Ana P.").ShouldBe(1);
        after.Count(p => trip.Names.Contains(p.GetProperty("label").GetString() ?? "")).ShouldBe(1);

        // Clearing the caption puts that person back to the roster's name rather than to nothing:
        // the caption overrode a name, it did not create the only one there was.
        (await owner.PutAsJsonAsync(
            $"/api/v1/trip-logs/{trip.Trip}/tracking/participants/{trip.Cavers[0]}",
            new { label = "   " })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await FollowAsync(token)).GetProperty("participants").EnumerateArray()
            .Select(p => p.GetProperty("label").GetString()).Order()
            .ShouldBe(trip.Names.Order());
    }

    /// <summary>
    /// What a published page does of its own accord is this installation's choice, and the page
    /// learns each choice from the one answer every reader of it fetches first: each is yes as
    /// installed, each is no where the installation has switched it off, and switching them moves
    /// nothing else the answer says.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Asserted against the whole answer rather than against the four members alone.</b> These
    /// are presentation choices and widen nothing, so the thing that could go wrong is not that a
    /// reader is told too much but that a switch reaches something it has no business reaching —
    /// a party counted differently, a place name withheld, a plan published. So the two answers to
    /// one published link are compared whole, with only the four choices and the freshly signed
    /// survey address taken out.
    /// </para>
    /// <para>
    /// The two lists and a finished trip's replay carry none of these: a page reads them only
    /// after it has read this, so one home for each choice is this one.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task What_a_published_page_may_do_is_the_installations_choice_and_moves_nothing_else()
    {
        var trip = await TrackedTripAsync("What the page may do", locationProtected: false);
        var (_, token) = await PublishAsync(trip.Trip);

        var asInstalled = await FollowAsync(token);
        foreach (var choice in PresentationChoices)
        {
            asInstalled.GetProperty(choice).GetBoolean().ShouldBeTrue(choice);
        }

        using var off = PresentationOffFactory();
        using var visitor = off.CreateClient();
        var switchedOff = await FollowAsync(token, visitor);
        foreach (var choice in PresentationChoices)
        {
            switchedOff.GetProperty(choice).GetBoolean().ShouldBeFalse(choice);
        }

        WithoutChoices(switchedOff).ShouldBe(WithoutChoices(asInstalled));

        // The lists and the replay are not where a page asks any of this, and must not become a
        // second place it could be answered differently. Read on the host that offers the other
        // parties, because on the other one that address answers nobody — which is the next
        // assertion, and the reason this one cannot be made there: a refusal's own body carries
        // none of these members either, and would pass this loop while proving nothing.
        var listed = await BodyAsync(await anonymous.GetAsync($"{Follow(token)}/live"));
        foreach (var choice in PresentationChoices)
        {
            listed.TryGetProperty(choice, out _).ShouldBeFalse(choice);
        }

        // One of the four is more than a presentation choice: the other parties of the cave are
        // read from an address of their own, so switching the control off closes that address as
        // well. The rest of what the link opens is untouched — the envelope above was served to
        // this very visitor.
        (await visitor.GetAsync($"{Follow(token)}/live")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// The published party is the trip's roster and nothing wider, and the envelope has exactly
    /// the members it had.
    /// </summary>
    /// <remarks>
    /// The signed-in watch lists everybody its log speaks of, the trip's roster or not, and marks
    /// the difference. None of that may reach this page: who a club publishes is who the trip
    /// names, and whether somebody taken off a finished trip should still appear in its public
    /// replay is a decision nobody has made. So the member names are pinned outright — a field
    /// added to the signed-in row and copied here by habit fails by name — and the party is
    /// counted on a trip where the two reads are known to differ, with the signed-in read asserted
    /// beside it so that the shorter public list is shown to be a choice and not an empty log.
    /// </remarks>
    [Fact]
    public async Task The_published_party_is_the_roster_alone_and_the_envelope_has_gained_no_member()
    {
        string[] envelopeMembers =
        [
            "tripLogId", "expedition", "title", "tripDate", "tripDateEnd", "state", "armedAt", "closedAt",
            "expectedReturnAt", "positionsWithheld", "model", "teams", "participants",
            // What this installation has decided its published pages do. Pinned with the rest on
            // purpose: these are the one place a page learns those choices, so one of them going
            // missing is a page that quietly falls back to a default nobody chose.
            "offersSiblingWatch", "offersLanguageChoice", "offersMomentLinks",
            "compactsReplayBarInFrame",
        ];
        string[] participantMembers =
        [
            "ordinal", "label", "teamId", "stationName", "depthM", "lastRecordedAt", "positionRecordedAt",
            "positionOnOtherModel", "in", "out",
            // Null here: this installation publishes nobody's clubs (see the archive's tests for one that does).
            "clubs",
        ];

        var trip = await TrackedTripAsync("Roster only", locationProtected: false, guests: 2);
        var (placed, other) = (trip.Cavers[0], trip.Cavers[1]);
        (await owner.PostAsJsonAsync($"/api/v1/trip-logs/{trip.Trip}/tracking/events", new
        {
            caverIds = new[] { other },
            kind = "entered",
        })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var (_, token) = await PublishAsync(trip.Trip);

        var before = await FollowAsync(token);
        before.EnumerateObject().Select(m => m.Name).ShouldBe(envelopeMembers, ignoreOrder: true);
        var party = before.GetProperty("participants").EnumerateArray().ToList();
        party.Count.ShouldBe(2);
        party.ShouldAllBe(p => p.EnumerateObject().Select(m => m.Name).Order()
            .SequenceEqual(participantMembers.Order()));
        party.Select(p => p.GetProperty("ordinal").GetInt32()).ShouldBe([1, 2]);
        var numberOfThePlaced = party.Single(p => p.GetProperty("stationName").GetString() == "cave.upper.2")
            .GetProperty("ordinal").GetInt32();

        // The watch closes and the second person is taken off the trip; their reports remain.
        (await PutConfigAsync(owner, trip.Trip, new { state = "closed" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var rewritten = await owner.PutWithIfMatchAsync($"/api/v1/trip-logs/{trip.Trip}", new
        {
            title = $"Roster only {Guid.NewGuid():N}"[..28],
            tripDate = "2026-09-12",
            participants = new[] { new { caverId = placed } },
            visibility = "authenticated",
        });
        rewritten.StatusCode.ShouldBe(HttpStatusCode.OK, await rewritten.Content.ReadAsStringAsync());

        // Signed in: both, one of them marked as no longer on the trip's list.
        var signedIn = (await StateAsync(owner, trip.Trip)).GetProperty("participants").EnumerateArray().ToList();
        signedIn.Count.ShouldBe(2);
        signedIn.Single(p => !p.GetProperty("onRoster").GetBoolean())
            .GetProperty("caverId").GetGuid().ShouldBe(other);

        // Published: the roster, in the shape it always had — and the one who stayed under the
        // number they already had, whichever of the two that was. Read where the followed page is
        // kept up after its watch closes: nobody is taken off a running watch, so the page that
        // shows a roster with somebody gone from it is always a closed one.
        using var graced = GraceFactory();
        using var reader = graced.CreateClient();
        var raw = await (await reader.GetAsync(Follow(token))).Content.ReadAsStringAsync();
        raw.Contains("onRoster", StringComparison.OrdinalIgnoreCase).ShouldBeFalse();
        var after = JsonDocument.Parse(raw).RootElement;
        after.EnumerateObject().Select(m => m.Name).ShouldBe(envelopeMembers, ignoreOrder: true);
        var published = after.GetProperty("participants").EnumerateArray().ToList();
        published.Count.ShouldBe(1);
        published[0].GetProperty("ordinal").GetInt32().ShouldBe(numberOfThePlaced);
        published[0].GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
        published[0].EnumerateObject().Select(m => m.Name).ShouldBe(participantMembers, ignoreOrder: true);
    }

    /// <summary>
    /// A person's number in the party is given once and stays theirs through everything a roster
    /// goes through: a change of job, somebody else leaving, their own leaving and coming back,
    /// and two entries for one person being folded into one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The number is what a follower reads back over a telephone and what a published page keys
    /// its markers and its "follow this person" choice on. It used to be a rank among the roster's
    /// rows, and a row is rewritten when a job changes — so giving the first person a different
    /// job sent them to the end of the party and renumbered everybody.
    /// </para>
    /// <para>
    /// <b>The last part proves the fixture.</b> With the stored numbers taken away behind the
    /// application, the same roster is listed by the old rule, and the person whose job changed is
    /// no longer first: so the roster built here is one the old rule really did renumber, and what
    /// holds the numbers still above is the stored number and nothing else. It also shows what a
    /// writer that forgot to number somebody costs — a moving number, never a missing person —
    /// and that the next save of the roster writes down the numbers the page had been showing.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task A_number_in_the_party_is_given_once_and_survives_every_change_to_the_roster()
    {
        var trip = await ArmedTripAsync("Numbers", locationProtected: false, guests: 3);
        var roster = await RosterAsync(trip.Trip);
        var (first, second, third) = (roster[0], roster[1], roster[2]);
        await CaptionAsync(trip.Trip, first, "First");
        await CaptionAsync(trip.Trip, second, "Second");
        await CaptionAsync(trip.Trip, third, "Third");
        var (_, token) = await PublishAsync(trip.Trip);

        async Task<List<string>> PublishedAsync() =>
            [.. (await FollowAsync(token)).GetProperty("participants").EnumerateArray()
                .Select(p => $"{p.GetProperty("ordinal").GetInt32()}={p.GetProperty("label").GetString()}")];

        async Task<List<string>> SignedInAsync() =>
            [.. (await StateAsync(owner, trip.Trip)).GetProperty("participants").EnumerateArray()
                .Select(p => $"{p.GetProperty("ordinal").GetInt32()}={p.GetProperty("caverId").GetGuid()}")];

        async Task RewriteAsync(IEnumerable<Guid> participants, IEnumerable<Guid> proposers)
        {
            var rewritten = await owner.PutWithIfMatchAsync($"/api/v1/trip-logs/{trip.Trip}", new
            {
                title = $"Numbers {Guid.NewGuid():N}"[..28],
                tripDate = "2026-09-12",
                participants = participants.Select(id => new { caverId = id }).ToArray(),
                proposers = proposers.Select(id => new { caverId = id }).ToArray(),
                visibility = "authenticated",
            });
            rewritten.StatusCode.ShouldBe(HttpStatusCode.OK, await rewritten.Content.ReadAsStringAsync());
            await EveryoneOnTheRosterHoldsANumberAsync(trip.Trip);
        }

        (await PublishedAsync()).ShouldBe(["1=First", "2=Second", "3=Third"]);
        (await SignedInAsync()).ShouldBe([$"1={first}", $"2={second}", $"3={third}"]);
        await EveryoneOnTheRosterHoldsANumberAsync(trip.Trip);

        // A change of job and nothing else: the first person stops being listed as having gone and
        // is listed as having proposed the trip, which removes one roster row and writes another.
        await RewriteAsync([second, third], proposers: [first]);
        (await PublishedAsync()).ShouldBe(["1=First", "2=Second", "3=Third"]);
        (await SignedInAsync()).ShouldBe([$"1={first}", $"2={second}", $"3={third}"]);

        // Somebody leaves: a gap where they were, and nobody after them moves up.
        await RewriteAsync([third], proposers: [first]);
        (await PublishedAsync()).ShouldBe(["1=First", "3=Third"]);

        // They come back to the number they had, and a newcomer takes the next one — not the gap.
        var newcomer = (await CreateTripAsync("Numbers newcomer", guests: 1)).Cavers[0];
        await RewriteAsync([third, newcomer], proposers: [first]);
        (await SignedInAsync()).ShouldBe([$"1={first}", $"3={third}", $"4={newcomer}"]);
        await RewriteAsync([third, newcomer, second], proposers: [first]);
        (await SignedInAsync()).ShouldBe([$"1={first}", $"2={second}", $"3={third}", $"4={newcomer}"]);
        (await PublishedAsync()).Take(3).ShouldBe(["1=First", "2=Second", "3=Third"]);

        // Two entries for one person are folded into one. The survivor here is the newcomer, who
        // holds the higher number; they keep the lower of the two, and the higher is given to
        // nobody afterwards.
        var merged = await publisher.PostAsJsonAsync($"/api/v1/cavers/{newcomer}/merge", new
        {
            sourceCaverId = second,
        });
        merged.StatusCode.ShouldBe(HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());
        (await SignedInAsync()).ShouldBe([$"1={first}", $"2={newcomer}", $"3={third}"]);
        await EveryoneOnTheRosterHoldsANumberAsync(trip.Trip);
        var afterTheMerge = (await CreateTripAsync("Numbers later", guests: 1)).Cavers[0];
        await RewriteAsync([third, newcomer, afterTheMerge], proposers: [first]);
        (await SignedInAsync()).ShouldBe(
            [$"1={first}", $"2={newcomer}", $"3={third}", $"5={afterTheMerge}"]);

        // The stored numbers taken away: the same roster, listed by the order its rows were first
        // written in — the old rule. Nobody is missing, and the first person is first no longer.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.TripPartyNumbers.Where(n => n.TripLogId == trip.Trip).ExecuteDeleteAsync())
                .ShouldBe(5);
        }
        var unnumbered = await SignedInAsync();
        unnumbered.Count.ShouldBe(4);
        unnumbered[0].ShouldBe($"1={third}");
        unnumbered.ShouldContain(entry => entry.EndsWith($"={first}", StringComparison.Ordinal));
        unnumbered.ShouldNotContain($"1={first}");

        // And the next save of the roster writes down exactly what was being shown.
        await RewriteAsync([third, newcomer, afterTheMerge], proposers: [first]);
        (await SignedInAsync()).ShouldBe(unnumbered);
    }

    /// <summary>The people a trip names, in the order it first named each of them.</summary>
    private async Task<List<Guid>> RosterAsync(Guid trip)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var rows = await db.TripLogParticipants.Where(p => p.TripLogId == trip)
            .OrderBy(p => p.Id).Select(p => p.CaverId).ToListAsync();
        return [.. rows.Distinct()];
    }

    /// <summary>
    /// Counts numbers against people: everybody on the trip's roster holds exactly one, and no two
    /// rows of the trip share a number. Asked after each path that writes a roster, because a path
    /// that forgets is invisible on a read — the read lists the person anyway.
    /// </summary>
    private async Task EveryoneOnTheRosterHoldsANumberAsync(Guid trip)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var onRoster = await db.TripLogParticipants.Where(p => p.TripLogId == trip)
            .Select(p => p.CaverId).Distinct().ToListAsync();
        var numbers = await db.TripPartyNumbers.Where(n => n.TripLogId == trip)
            .Select(n => new { n.CaverId, n.Number }).ToListAsync();
        onRoster.Count.ShouldBeGreaterThan(0);
        numbers.Where(n => n.CaverId is not null).Select(n => n.CaverId!.Value)
            .Intersect(onRoster).Count().ShouldBe(onRoster.Count);
        numbers.Select(n => n.Number).Distinct().Count().ShouldBe(numbers.Count);
        numbers.ShouldAllBe(n => n.Number >= 1);
    }

    /// <summary>
    /// The installation-wide switch, and the one thing that outranks it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Both settings are exercised against <b>one trip and one live token</b>, which is the only
    /// way the negative means anything: the same link that answers a party of names here answers
    /// places in the party to a server told not to publish names, so what changed is the setting
    /// and not the fixture. A second host over the same database is what makes that comparison
    /// possible — the setting is read where the envelope is built, not stored on the trip.
    /// </para>
    /// <para>
    /// And the caption an administrator typed wins on both, because that field is how one person
    /// who does not want to appear is kept off a public page without the whole installation
    /// turning the feature off. If the switch could override it, somebody who asked not to be
    /// named would be named the moment a setting somewhere else moved.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task An_installation_can_publish_no_names_and_a_caption_still_outranks_the_setting()
    {
        var trip = await TrackedTripAsync("Quiet", locationProtected: false, guests: 2);
        var (_, token) = await PublishAsync(trip.Trip);

        using var quiet = NamesOffFactory();
        using var visitor = quiet.CreateClient();

        // As this installation is configured, the link names the party.
        Labels(await FollowAsync(token)).Order().ShouldBe(trip.Names.Order());
        // The same link, read by a server whose operator has turned names off, names nobody.
        var quietBefore = await FollowAsync(token, visitor);
        Labels(quietBefore).ShouldAllBe(label => label == null);
        quietBefore.GetProperty("participants").EnumerateArray()
            .Select(p => p.GetProperty("ordinal").GetInt32()).ShouldBe(new[] { 1, 2 });
        // What the page is still for does not depend on the setting: where the party is, is there.
        quietBefore.GetProperty("participants").EnumerateArray()
            .Count(p => p.GetProperty("stationName").GetString() == "cave.upper.2").ShouldBe(1);

        (await owner.PutAsJsonAsync(
            $"/api/v1/trip-logs/{trip.Trip}/tracking/participants/{trip.Cavers[0]}",
            new { label = "Ana P." })).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The caption is shown whichever way the setting is set; only what an uncaptioned
        // participant is called differs between the two.
        var quietAfter = Labels(await FollowAsync(token, visitor));
        quietAfter.Count(label => label == "Ana P.").ShouldBe(1);
        quietAfter.Count(label => label == null).ShouldBe(1);

        var loudAfter = Labels(await FollowAsync(token));
        loudAfter.Count(label => label == "Ana P.").ShouldBe(1);
        loudAfter.Count(label => trip.Names.Contains(label ?? "")).ShouldBe(1);

        // And each server's own trip read says which of the two a link minted there would be —
        // which is what the panel that mints one words itself from. Both halves, because a flag
        // that answered the same thing everywhere would tell an administrator nothing.
        (await StateAsync(owner, trip.Trip)).GetProperty("publishesRealNames").GetBoolean().ShouldBeTrue();
        using var quietOwner = await AuthHelper.BearerClientAsync(quiet, ownerEmail);
        (await StateAsync(quietOwner, trip.Trip)).GetProperty("publishesRealNames").GetBoolean()
            .ShouldBeFalse();
    }

    /// <summary>
    /// A member who holds an account is published under the <b>roster's</b> name for them, not under
    /// the display name their account carries — a decision, pinned here so it cannot drift silently.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The two names are asserted against each other in one test because either alone proves
    /// nothing. That the page says "Ana Popescu" is unremarkable until the same person is shown to
    /// be called something else everywhere a caller is signed in; that the signed-in page says
    /// "Ana P." is unremarkable until the published page is shown not to follow it. Together they
    /// say what is actually true: this application calls one person by two names, on purpose, and
    /// which surface uses which is fixed.
    /// </para>
    /// <para>
    /// Why the roster's, when the shared resolver would have preferred the account's: that resolver
    /// composes "display name, or user name, or <c>user-</c> and eight hex digits", and accounts are
    /// created with the address as the user name — so on a page whose whole point is naming people,
    /// deferring to it would publish <c>user-1a2b3c4d</c> for every member who never chose a display
    /// name. The second half of this test is that demonstration, not a decoration: the account made
    /// the ordinary way resolves to exactly that string, and the published page does not use it.
    /// </para>
    /// <para>
    /// What a member does have is the caption, so the last assertion is that it reaches them like
    /// anybody else — the person who wants a different name on a public page is not without a way
    /// to get one.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task A_member_is_published_under_the_roster_name_and_not_under_their_account_label()
    {
        var member = await MemberWithOwnDisplayNameAsync();
        var trip = await TrackedTripAsync("Member", locationProtected: false, guests: 1,
            memberCaver: member.Caver);
        var (_, token) = await PublishAsync(trip.Trip);

        // The published page: the roster's name for them, and not the one their account carries.
        var published = Labels(await FollowAsync(token));
        published.ShouldContain(member.RosterName);
        published.ShouldNotContain(member.AccountLabel);

        // The signed-in page, which is where the account's own name is honoured — so the line above
        // is this application preferring one existing name over another, not a page that had only
        // one to choose from.
        var detail = await BodyAsync(await owner.GetAsync($"/api/v1/trip-logs/{trip.Trip}"));
        // Both lists: the roster is split by role on that surface, and which side a row lands on is
        // not what this test is about.
        var onTrip = detail.GetProperty("participants").EnumerateArray()
            .Concat(detail.GetProperty("proposers").EnumerateArray())
            .Single(p => p.GetProperty("caverId").GetGuid() == member.Caver);
        onTrip.GetProperty("name").GetString().ShouldBe(member.AccountLabel);

        // And the alternative is worse rather than merely different. The trip's own owner holds an
        // account made the ordinary way — nobody chose a display name for it, and the address is its
        // user name — and the resolver the published page deliberately does not use renders exactly
        // that account as a placeholder. Publishing through it would put that string on the page in
        // place of a person's name, for every member who never chose one.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var ordinary = await db.Users.AsNoTracking().FirstAsync(u => u.Email == ownerEmail);
            ordinary.DisplayName.ShouldBeNull("this account is the ordinary case: nobody named it");
            ProfileProtection.Label(ordinary.Id, ordinary.DisplayName, ordinary.UserName, ordinary.Email)
                .ShouldStartWith(ProfileProtection.AnonymousLabelPrefix);
        }

        // Turned off, a member is a place in the party exactly as a guest is: holding an account
        // neither exempts somebody from the setting nor subjects them to a different rule.
        using var quiet = NamesOffFactory();
        using var visitor = quiet.CreateClient();
        Labels(await FollowAsync(token, visitor)).ShouldAllBe(label => label == null);

        // The caption reaches a member like anybody else, which is the way somebody who holds an
        // account gets a different name onto a public page.
        (await owner.PutAsJsonAsync(
            $"/api/v1/trip-logs/{trip.Trip}/tracking/participants/{member.Caver}",
            new { label = "A club member" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var captioned = Labels(await FollowAsync(token));
        captioned.ShouldContain("A club member");
        captioned.ShouldNotContain(member.RosterName);
    }

    /// <summary>
    /// The re-check that makes the refusal mean something after the fact: a link handed out last
    /// week stops opening the moment somebody decides the cave needs protecting. The page working
    /// beforehand, and the trip still being readable by its owner afterwards, are what say the
    /// protection closed the publication rather than the test breaking the trip.
    /// </summary>
    [Fact]
    public async Task Protection_switched_on_after_the_link_was_handed_out_closes_the_page()
    {
        var trip = await TrackedTripAsync("Late protection", locationProtected: false);
        var (_, token) = await PublishAsync(trip.Trip);

        var open = await FollowAsync(token);
        open.GetProperty("participants").EnumerateArray().Single()
            .GetProperty("stationName").GetString().ShouldBe("cave.upper.2");

        await SetLocationProtectedAsync(trip.Cave, true);

        var closed = await anonymous.GetAsync(Follow(token));
        closed.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var unknown = await anonymous.GetAsync(Follow("Zm9yZ2VkLXRva2VuLXRoYXQtd2FzLW5ldmVyLW1pbnRlZA"));
        (await RefusalShapeAsync(closed)).ShouldBe(await RefusalShapeAsync(unknown),
            "a link the cave has closed must not be distinguishable from one that never existed");

        // The trip itself is untouched — this closed a publication, not a record.
        (await StateAsync(owner, trip.Trip)).GetProperty("participants").EnumerateArray().Single()
            .GetProperty("stationName").GetString().ShouldBe("cave.upper.2");

        // And a fresh link cannot be minted while the protection stands.
        var refused = await owner.PostAsync(Shares(trip.Trip), null);
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await refused.Content.ReadAsStringAsync()).ShouldContain("tracking.publication_refused_protected");

        // Taking the protection back off re-opens the link that was never revoked: the page reads
        // the cave's state now, and remembers no verdict of its own.
        await SetLocationProtectedAsync(trip.Cave, false);
        (await anonymous.GetAsync(Follow(token))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// The trip's own read stops calling the trip published at the moment the cave does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two answers about one page, which have to move together — and for a while only one of
    /// them moved.</b> The published read refuses on three grounds: the link's own window, the
    /// watch, and the cave. The trip's read consulted the window alone, so a cave protected after a
    /// link had been handed out left every follower with a 404 while the tab the trip is
    /// administered from went on drawing "this trip is published … anybody holding the link can
    /// open a page about this trip". A participant who read that banner and asked for a caption
    /// would have been acting on a page that no longer existed.
    /// </para>
    /// <para>
    /// Read from both surfaces at the same instant, so what is pinned is that they agree rather
    /// than that either says something in particular. Both directions, because the refusal is taken
    /// again on every read and written down nowhere: published, then not, then published again once
    /// the protection comes off, with the link never revoked and never re-minted.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task The_trips_own_read_stops_saying_published_when_the_cave_refuses()
    {
        var trip = await TrackedTripAsync("Published until protected", locationProtected: false);
        var (_, token) = await PublishAsync(trip.Trip);

        (await anonymous.GetAsync(Follow(token))).StatusCode.ShouldBe(HttpStatusCode.OK);
        var published = await StateAsync(reader, trip.Trip);
        published.GetProperty("publishedAt").ValueKind.ShouldBe(JsonValueKind.String);
        published.GetProperty("publishedUntil").ValueKind.ShouldBe(JsonValueKind.String);

        await SetLocationProtectedAsync(trip.Cave, true);

        (await anonymous.GetAsync(Follow(token))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var refused = await StateAsync(reader, trip.Trip);
        refused.GetProperty("publishedAt").ValueKind.ShouldBe(JsonValueKind.Null,
            "the page answers nothing, so the trip's own read must not call the trip published");
        // Together, because "published" and "until" are one answer: an until with no since would
        // put a date on a publication this read has just denied.
        refused.GetProperty("publishedUntil").ValueKind.ShouldBe(JsonValueKind.Null);

        await SetLocationProtectedAsync(trip.Cave, false);

        (await anonymous.GetAsync(Follow(token))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await StateAsync(reader, trip.Trip)).GetProperty("publishedAt").ValueKind
            .ShouldBe(JsonValueKind.String,
                "the refusal is re-decided on every read, so lifting it publishes the trip again");
    }

    /// <summary>
    /// The published page withholds a position exactly where the signed-in read does. Both halves
    /// of the same trip, before and after the anchor is severed: with the anchor in place both
    /// name the station, without it neither does and both say so.
    /// </summary>
    [Fact]
    public async Task The_published_envelope_withholds_what_the_signed_in_read_withholds()
    {
        var trip = await TrackedTripAsync("Anchors", locationProtected: false);
        var (_, token) = await PublishAsync(trip.Trip);

        var publishedBefore = await FollowAsync(token);
        var signedInBefore = await StateAsync(owner, trip.Trip);
        publishedBefore.GetProperty("participants").EnumerateArray().Single()
            .GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
        signedInBefore.GetProperty("participants").EnumerateArray().Single()
            .GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
        publishedBefore.GetProperty("positionsWithheld").GetBoolean().ShouldBeFalse();
        signedInBefore.GetProperty("positionsWithheld").GetBoolean().ShouldBeFalse();
        // The hour a position was reported at travels with the station on both surfaces, so the
        // negative below is a withholding rather than a field neither read ever fills in.
        TimeOf(publishedBefore.GetProperty("participants").EnumerateArray().Single(), "positionRecordedAt")
            .ShouldNotBeNull();
        TimeOf(signedInBefore.GetProperty("participants").EnumerateArray().Single(), "positionRecordedAt")
            .ShouldNotBeNull();

        // Sever the row's own anchor — the cave the protection rule would be evaluated against.
        // The configuration keeps its own, so the page still opens; the row, with nothing left to
        // decide about, is withheld from everyone.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.TripPositionEvents
                .Where(e => e.TripLogId == trip.Trip)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.CaveFeatureId, (Guid?)null));
        }

        var publishedAfter = await FollowAsync(token);
        var signedInAfter = await StateAsync(owner, trip.Trip);
        publishedAfter.GetProperty("positionsWithheld").GetBoolean().ShouldBeTrue();
        signedInAfter.GetProperty("positionsWithheld").GetBoolean().ShouldBeTrue();
        publishedAfter.GetProperty("participants").EnumerateArray().Single()
            .GetProperty("stationName").ValueKind.ShouldBe(JsonValueKind.Null);
        signedInAfter.GetProperty("participants").EnumerateArray().Single()
            .GetProperty("stationName").ValueKind.ShouldBe(JsonValueKind.Null);
        // And the hour goes with it, on both, so that no surface can put an age on a place it was
        // refused. What it does not do is make the hour a secret — the last-heard time is still
        // sent to a follower who cannot be shown a position, because a page whose whole purpose is
        // that somebody is still being heard from has to keep saying when. Asserted beside the
        // null so the pair is read together rather than as a protection it is not.
        TimeOf(publishedAfter.GetProperty("participants").EnumerateArray().Single(), "positionRecordedAt")
            .ShouldBeNull();
        TimeOf(signedInAfter.GetProperty("participants").EnumerateArray().Single(), "positionRecordedAt")
            .ShouldBeNull();
        TimeOf(publishedAfter.GetProperty("participants").EnumerateArray().Single(), "lastRecordedAt")
            .ShouldNotBeNull();

        // What is not withheld is who is still underground: a follower keeps the fact the page
        // exists for even when a position cannot be shown. That this one caver — placed by a
        // station report and never by an `entered` — reads as underground is the presence rule
        // itself: a station of the cave's own model is a place inside the cave.
        publishedAfter.GetProperty("participants").EnumerateArray().Single()
            .GetProperty("in").GetBoolean().ShouldBeTrue();
        signedInAfter.GetProperty("participants").EnumerateArray().Single()
            .GetProperty("in").GetBoolean().ShouldBeTrue();
    }

    /// <summary>
    /// The page a family is watching does not move somebody between the counts because a note was
    /// written about them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Three people, one report apiece to tell them apart, and each is the twin of another: the
    /// note after an exit against the note after an entry, and the person nothing has been said
    /// about against the same person once they go in. Somebody reading only the first would not
    /// know whether the page had stopped folding reports altogether.
    /// </para>
    /// <para>
    /// This is the published half of a rule that now lives in one place in Domain and is asked for
    /// by both reads. The signed-in half of it is asserted in the tracking tests; what this one
    /// adds is that the envelope a stranger is handed agrees, since the two used to compute
    /// standing from hand-written copies that could differ.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task A_note_about_somebody_already_out_leaves_them_out_on_the_followed_page()
    {
        var trip = await ArmedTripAsync("Standing", locationProtected: false, guests: 3);
        await CaptionAsync(trip.Trip, trip.Cavers[0], "Waiting");
        await CaptionAsync(trip.Trip, trip.Cavers[1], "Inside");
        await CaptionAsync(trip.Trip, trip.Cavers[2], "Home");
        var (_, token) = await PublishAsync(trip.Trip);

        // Word about the first arrives before the party sets off; the other two go in.
        await ReportAsync(trip.Trip, new { caverIds = new[] { trip.Cavers[0] }, kind = "note", note = "running late" }, At(8, 0));
        await ReportAsync(trip.Trip, new { caverIds = new[] { trip.Cavers[1], trip.Cavers[2] }, kind = "entered" }, At(9, 0));
        await ReportAsync(trip.Trip, new { caverIds = new[] { trip.Cavers[1] }, kind = "note", note = "asked for rope" }, At(9, 5));
        await ReportAsync(trip.Trip, new { caverIds = new[] { trip.Cavers[2] }, kind = "exited" }, At(17, 0));
        await ReportAsync(trip.Trip, new { caverIds = new[] { trip.Cavers[2] }, kind = "note", note = "got a lift home" }, At(17, 5));

        var page = await FollowAsync(token);

        // Neither in nor out, and it has to stay that way: to somebody waiting at home the
        // difference between "they have not gone in yet" and "they are safely back" is the page.
        var waiting = Member(page, "Waiting");
        waiting.GetProperty("in").GetBoolean().ShouldBeFalse();
        waiting.GetProperty("out").GetBoolean().ShouldBeFalse();
        TimeOf(waiting, "lastRecordedAt").ShouldBe(At(8, 0), "the note was heard, it just said nothing about presence");

        // The twin: the same kind of report about somebody underground leaves them underground.
        var inside = Member(page, "Inside");
        inside.GetProperty("in").GetBoolean().ShouldBeTrue();
        inside.GetProperty("out").GetBoolean().ShouldBeFalse();

        // And the defect this test is named for: a note about somebody already out.
        var home = Member(page, "Home");
        home.GetProperty("out").GetBoolean().ShouldBeTrue();
        home.GetProperty("in").GetBoolean().ShouldBeFalse();
        TimeOf(home, "lastRecordedAt").ShouldBe(At(17, 5), "the note landed after the exit, and still did not undo it");

        // The other twin: the page does still move when something that speaks to presence arrives.
        await ReportAsync(trip.Trip, new { caverIds = new[] { trip.Cavers[0] }, kind = "entered" }, At(18, 0));
        var arrived = Member(await FollowAsync(token), "Waiting");
        arrived.GetProperty("in").GetBoolean().ShouldBeTrue();
        arrived.GetProperty("out").GetBoolean().ShouldBeFalse();
    }

    /// <summary>
    /// A place reported after somebody came out does not put them back underground on the page
    /// their family is watching; a recorded entry does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The published half of the rule, and the half that matters most, because this page has no
    /// author present when it changes. A report's time is the clock at the moment it was written
    /// unless somebody set it, and rows also arrive from a device-export import carrying a
    /// recorder's own clock — a cave affords no fix to correct that clock against, and an archive
    /// from Saturday is routinely imported on Monday. A page gated on the share token and on its
    /// cave still being publishable, never on whether the trip is over, will re-render either of
    /// those. Under the rule this replaces, that re-render moved somebody who is at home back into
    /// the underground count with nothing on the page to explain it.
    /// </para>
    /// <para>
    /// The second caver is the twin: the same exit, then the one report that is meant to undo it.
    /// Without them this would pass on a page whose standings had simply stopped changing.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task A_place_reported_after_an_exit_does_not_return_a_follower_to_the_underground_count()
    {
        var trip = await ArmedTripAsync("Backfilled", locationProtected: false, guests: 2);
        await CaptionAsync(trip.Trip, trip.Cavers[0], "Home");
        await CaptionAsync(trip.Trip, trip.Cavers[1], "Back inside");
        var (_, token) = await PublishAsync(trip.Trip);

        await ReportAsync(trip.Trip, new { caverIds = trip.Cavers, kind = "entered" }, At(9, 0));
        await ReportAsync(trip.Trip, new { caverIds = trip.Cavers, kind = "exited" }, At(17, 0));

        var home = Member(await FollowAsync(token), "Home");
        home.GetProperty("out").GetBoolean().ShouldBeTrue();

        // Word about where one of them was, stamped after the exit it describes the run-up to.
        await ReportAsync(
            trip.Trip,
            new { caverIds = new[] { trip.Cavers[0] }, kind = "atStation", stationName = "cave.deep.3" },
            At(17, 20));
        // And the other really did go back in, with somebody saying so.
        await ReportAsync(trip.Trip, new { caverIds = new[] { trip.Cavers[1] }, kind = "entered" }, At(17, 20));

        var page = await FollowAsync(token);

        // The place lands and is shown with its own hour — this is not a rule that drops the
        // report — and the person it is about is still out.
        var stillHome = Member(page, "Home");
        stillHome.GetProperty("stationName").GetString().ShouldBe("cave.deep.3");
        TimeOf(stillHome, "positionRecordedAt").ShouldBe(At(17, 20));
        stillHome.GetProperty("out").GetBoolean().ShouldBeTrue();
        stillHome.GetProperty("in").GetBoolean().ShouldBeFalse();

        var backInside = Member(page, "Back inside");
        backInside.GetProperty("in").GetBoolean().ShouldBeTrue();
        backInside.GetProperty("out").GetBoolean().ShouldBeFalse();
    }

    /// <summary>
    /// A published position carries the hour it was reported at, and a later note does not age it.
    /// </summary>
    /// <remarks>
    /// The twin is the first read: while the station <em>is</em> the latest word the two times
    /// agree, so the second read's disagreement is the note arriving and nothing else. This page is
    /// read by people judging how old a place is, and it used to carry only the time of the last
    /// report of any kind — beside a station that could be hours older.
    /// </remarks>
    [Fact]
    public async Task A_published_positions_time_is_its_own_report_and_a_later_note_does_not_age_it()
    {
        var trip = await ArmedTripAsync("Ages", locationProtected: false, guests: 2);
        await CaptionAsync(trip.Trip, trip.Cavers[0], "Placed");
        await CaptionAsync(trip.Trip, trip.Cavers[1], "Unplaced");
        var (_, token) = await PublishAsync(trip.Trip);

        await ReportAsync(trip.Trip, new { caverIds = trip.Cavers, kind = "entered" }, At(9, 0));
        await ReportAsync(
            trip.Trip,
            new { caverIds = new[] { trip.Cavers[0] }, kind = "atStation", stationName = "cave.upper.2" },
            At(9, 30));

        var fresh = await FollowAsync(token);
        var placed = Member(fresh, "Placed");
        placed.GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
        TimeOf(placed, "lastRecordedAt").ShouldBe(At(9, 30));
        TimeOf(placed, "positionRecordedAt").ShouldBe(At(9, 30));

        // Nobody has placed the other one; they still have a last word.
        var unplaced = Member(fresh, "Unplaced");
        unplaced.GetProperty("stationName").ValueKind.ShouldBe(JsonValueKind.Null);
        TimeOf(unplaced, "positionRecordedAt").ShouldBeNull();
        TimeOf(unplaced, "lastRecordedAt").ShouldBe(At(9, 0));

        // Four hours later a note lands. The station is four hours old and has to keep saying so.
        await ReportAsync(trip.Trip, new { caverIds = new[] { trip.Cavers[0] }, kind = "note", note = "asked for rope" }, At(13, 30));

        var aged = Member(await FollowAsync(token), "Placed");
        aged.GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
        TimeOf(aged, "lastRecordedAt").ShouldBe(At(13, 30));
        TimeOf(aged, "positionRecordedAt").ShouldBe(At(9, 30));
    }

    /// <summary>
    /// Who may publish, and what each refusal looks like. Publishing is a write on the trip, so a
    /// caller who may only read it is told so, and one who was never shown the trip is told
    /// nothing at all.
    /// </summary>
    [Fact]
    public async Task Publishing_is_a_trip_write_and_each_refusal_keeps_its_own_shape()
    {
        var trip = await TrackedTripAsync("Authority", locationProtected: false);

        // No account: the route is behind the default-deny group, so it never reaches a handler.
        (await anonymous.PostAsync(Shares(trip.Trip), null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync(Shares(trip.Trip))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PutAsJsonAsync(
            $"/api/v1/trip-logs/{trip.Trip}/tracking/participants/{trip.Cavers[0]}", new { label = "x" }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // Readable but not writable: forbidden, and the same for naming somebody.
        (await reader.PostAsync(Shares(trip.Trip), null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await reader.GetAsync(Shares(trip.Trip))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await reader.PutAsJsonAsync(
            $"/api/v1/trip-logs/{trip.Trip}/tracking/participants/{trip.Cavers[0]}", new { label = "x" }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Never shown the trip at all: indistinguishable from a trip that does not exist.
        var (hidden, _, _) = await CreateTripAsync("Private", guests: 1, visibility: "private");
        var unseen = await reader.PostAsync(Shares(hidden), null);
        unseen.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await unseen.Content.ReadAsStringAsync()).ShouldContain("trip_log.not_found");
        var invented = await owner.PostAsync(Shares(Guid.NewGuid()), null);
        invented.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // A trip nobody is tracking has nothing to follow.
        var untracked = await owner.PostAsync(Shares(hidden), null);
        untracked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await untracked.Content.ReadAsStringAsync()).ShouldContain("tracking.model_missing");

        // A link that is not this trip's is not found, and neither is one that never existed.
        (await RevokeAsync(trip.Trip, Guid.NewGuid())).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Naming somebody the trip does not name is refused rather than invented.
        var stranger = await owner.PutAsJsonAsync(
            $"/api/v1/trip-logs/{trip.Trip}/tracking/participants/{Guid.NewGuid()}", new { label = "Nobody" });
        stranger.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await stranger.Content.ReadAsStringAsync()).ShouldContain("tracking.caver_not_participant");

        // And a label longer than the column is a validation refusal, not a truncation.
        var tooLong = await owner.PutAsJsonAsync(
            $"/api/v1/trip-logs/{trip.Trip}/tracking/participants/{trip.Cavers[0]}",
            new { label = new string('x', 400) });
        tooLong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await tooLong.Content.ReadAsStringAsync()).ShouldContain("validation.failed");
    }

    // ---- the pictures on a followed page -----------------------------------------------------

    /// <summary>
    /// A photograph an administrator published is shown at the station it was taken at, and the
    /// identical photograph that nobody published is not.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Both halves in one test because either alone proves nothing. A page that showed no pictures
    /// at all would pass the absence; a page that showed everything linked to the model would pass
    /// the presence. The two photographs here are alike in every way that could matter — same
    /// upload path, same link shape, same station, same trip — and differ only in the flag that
    /// says a person decided this one may be seen by anybody.
    /// </para>
    /// <para>
    /// What the URL opens is asserted by spending it rather than by reading it, and spent by the
    /// caller it was actually minted for: somebody with no account at all. The rendering is served
    /// and the upload is refused, which is the whole difference between the reach a photograph gets
    /// here and the reach the survey model gets.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task A_published_photograph_is_shown_at_its_station_and_an_unpublished_one_is_not()
    {
        var trip = await TrackedTripAsync("Pictures", locationProtected: false);

        var shown = await PhotographAsync("shown");
        var kept = await PhotographAsync("kept");
        await LinkAsync(trip.Model, "cave.upper.2", shown.Document);
        await LinkAsync(trip.Model, "cave.upper.2", kept.Document);
        await PublishPhotographAsync(shown.Document);

        var (_, token) = await PublishAsync(trip.Trip);
        var page = await FollowAsync(token);
        var pictures = Pictures(page);

        var picture = pictures.ShouldHaveSingleItem();
        picture.GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
        var url = picture.GetProperty("thumbnailUrl").GetString()!;
        url.ShouldStartWith($"/api/v1/files/{shown.File}/thumbnail?");
        url.ShouldContain("token=");

        // The absence, said against the fixture rather than against the count alone: nothing
        // anywhere in this envelope names the photograph nobody published.
        var whole = page.GetRawText();
        whole.ShouldNotContain(kept.File.ToString());
        whole.ShouldNotContain(kept.Document.ToString());

        // The rendering is served to a caller carrying nothing...
        (await anonymous.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // ...and the same token, moved to the route that hands over the upload, opens nothing.
        // That is what a renderings-only reach is for: a photograph's own bytes carry the fix its
        // camera wrote, and a rendering is drawn here with every metadata profile stripped.
        (await anonymous.GetAsync(ContentInsteadOf(url))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // And nothing on this surface offers the upload in the first place — the model is the one
        // thing handed over whole, because a survey is only useful as its own bytes.
        whole.ShouldNotContain($"/api/v1/files/{shown.File}/content");
    }

    /// <summary>
    /// A photograph's caption travels; where there is none, its title does. Both are already
    /// published for this very picture by the gallery the flag above put it in.
    /// </summary>
    [Fact]
    public async Task A_published_photographs_caption_travels_and_its_title_stands_in_for_one()
    {
        var trip = await TrackedTripAsync("Captions", locationProtected: false);

        var captioned = await PhotographAsync("captioned");
        var bare = await PhotographAsync("bare");
        await LinkAsync(trip.Model, "cave.upper.2", captioned.Document);
        await LinkAsync(trip.Model, "cave.deep.3", bare.Document);
        await PublishPhotographAsync(captioned.Document);
        await PublishPhotographAsync(bare.Document);
        var credited = await owner.PutAsJsonAsync($"/api/v1/photos/{captioned.Document}/credit", new
        {
            photographerCaverId = (Guid?)null,
            photographerName = (string?)null,
            caption = "Head of the second pitch",
            licenceCode = (string?)null,
            placeName = (string?)null,
        });
        credited.StatusCode.ShouldBe(HttpStatusCode.OK, await credited.Content.ReadAsStringAsync());

        var (_, token) = await PublishAsync(trip.Trip);
        var pictures = Pictures(await FollowAsync(token));

        Picture(pictures, "cave.upper.2").GetProperty("caption").GetString()
            .ShouldBe("Head of the second pitch");
        // Not null, and not the empty string: a nameless thumbnail is worse than a plainly-named one.
        Picture(pictures, "cave.deep.3").GetProperty("caption").GetString()
            .ShouldNotBeNullOrWhiteSpace();
    }

    /// <summary>
    /// Protecting the cave after the link was handed out closes the page, pictures and all.
    /// </summary>
    /// <remarks>
    /// The decision that matters is not a picture decision at all: a trip in a protected cave is
    /// refused the whole envelope, re-decided on every read, so there is no answer for a picture to
    /// ride out on. Asserted in three moves over one unchanged token — published and shown, guarded
    /// and gone, unguarded and shown again — because a 404 on its own is what a mistyped token also
    /// answers, and only the recovery says which of the two happened.
    /// </remarks>
    [Fact]
    public async Task Protecting_the_cave_after_minting_takes_the_pictures_with_the_page()
    {
        var trip = await TrackedTripAsync("Guarded later", locationProtected: false);
        var photograph = await PhotographAsync("later");
        await LinkAsync(trip.Model, "cave.upper.2", photograph.Document);
        await PublishPhotographAsync(photograph.Document);

        var (_, token) = await PublishAsync(trip.Trip);
        Pictures(await FollowAsync(token)).Count.ShouldBe(1);

        await SetLocationProtectedAsync(trip.Cave, true);
        var refused = await anonymous.GetAsync(Follow(token));
        refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        // The refusal carries nothing of the picture either — not a file id, not a URL.
        (await refused.Content.ReadAsStringAsync()).ShouldNotContain(photograph.File.ToString());

        await SetLocationProtectedAsync(trip.Cave, false);
        Pictures(await FollowAsync(token)).Count.ShouldBe(1);
    }

    /// <summary>
    /// A published, geotagged photograph whose link also names a guarded cave is withheld, and the
    /// same photograph on a link that names no guarded thing is shown.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the case the gallery flag cannot answer. Marking a picture public is a decision
    /// about whether it may be <em>seen</em>; it says nothing about where a cave is. A link is an
    /// assertion that its members belong together, so publishing one of them at a point in the
    /// drawing gives the whole assertion a position — and a link that also names a cave whose
    /// coordinates are guarded would then stand that cave beside a position. That is the same
    /// pairing the association rule withholds elsewhere, spelled for a surface that names no
    /// feature at all.
    /// </para>
    /// <para>
    /// The twin is the same rows with the flag turned off, so what is being proved is the
    /// protection and not some accident of the fixture: one picture is withheld while its
    /// neighbour on the clean link is shown, and the withheld one appears the moment the second
    /// cave stops being guarded.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task A_published_photograph_whose_link_names_a_guarded_cave_is_withheld()
    {
        var trip = await TrackedTripAsync("Entangled", locationProtected: false);
        var guarded = await CreateCaveAsync(locationProtected: true);

        // Both are geotagged: what decides between them is the company their link keeps, never
        // whether the file happens to carry a fix — the reach already answers that one.
        var clean = await PhotographAsync("clean", GeotaggedJpeg(45.6, 25.6));
        var entangled = await PhotographAsync("entangled", GeotaggedJpeg(45.6, 25.6));
        await PublishPhotographAsync(clean.Document);
        await PublishPhotographAsync(entangled.Document);

        await LinkAsync(trip.Model, "cave.upper.2", clean.Document);
        await LinkAsync(trip.Model, "cave.deep.3", entangled.Document, alsoNaming: guarded);

        var (_, token) = await PublishAsync(trip.Trip);
        var page = await FollowAsync(token);

        Pictures(page).ShouldHaveSingleItem()
            .GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
        page.GetRawText().ShouldNotContain(entangled.File.ToString());
        // And the guarded cave is not named anywhere either — it never could be, which is the
        // structural half of why this surface is safe at all.
        page.GetRawText().ShouldNotContain(guarded.ToString());

        // The twin: one flag, and the withheld picture arrives.
        await SetLocationProtectedAsync(guarded, false);
        var reopened = Pictures(await FollowAsync(token));
        reopened.Count.ShouldBe(2);
        Picture(reopened, "cave.deep.3").GetProperty("thumbnailUrl").GetString()
            .ShouldStartWith($"/api/v1/files/{entangled.File}/thumbnail?");
    }

    /// <summary>
    /// A published trip whose stations nobody has linked a published photograph to carries an
    /// empty list — never a null, and never a station with a URL behind nothing.
    /// </summary>
    /// <remarks>
    /// The ordinary answer for most installations, and it has to be a shape the page can draw: an
    /// absent field and a list of one broken URL are the two ways this goes wrong quietly.
    /// </remarks>
    [Fact]
    public async Task A_trip_with_no_published_photographs_carries_an_empty_list()
    {
        var trip = await TrackedTripAsync("Nothing published", locationProtected: false);
        var (_, token) = await PublishAsync(trip.Trip);

        var model = (await FollowAsync(token)).GetProperty("model");
        model.GetProperty("pictures").ValueKind.ShouldBe(JsonValueKind.Array);
        model.GetProperty("pictures").GetArrayLength().ShouldBe(0);
    }

    /// <summary>
    /// A photograph published on a model that already carries a full window of older station
    /// links still reaches the page.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The number of links one model is read for is bounded, and a bound is only half of a window:
    /// which end it is taken from decides what a club with a long-worked cave actually sees. The
    /// signed-in strip pages a model's links newest first, so a photograph linked last week is the
    /// first thing on it. A published page reading the other end would answer with the oldest links
    /// on the model and nothing else — and the failure is silent in the worst way, because "no
    /// photograph of the new pitch appears" is exactly what a correctly-working page answers for an
    /// installation that has published nothing.
    /// </para>
    /// <para>
    /// The filler links are backdated in both the ways a window could be taken from: their creation
    /// stamps and their time-ordered identifiers. Two hundred of them is the window the server
    /// reads; if that number ever rises, this one has to rise with it or the test stops asking
    /// anything. Its twin is every other test in this section, each of which publishes a photograph
    /// on a model carrying only its own handful of links.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task A_photograph_linked_after_a_full_window_of_older_links_is_still_published()
    {
        var trip = await TrackedTripAsync("Long-worked cave", locationProtected: false);
        await OlderStationLinksAsync(trip.Model, "cave.deep.3", 200);

        var photograph = await PhotographAsync("newest");
        await LinkAsync(trip.Model, "cave.upper.2", photograph.Document);
        await PublishPhotographAsync(photograph.Document);

        var (_, token) = await PublishAsync(trip.Trip);
        var picture = Pictures(await FollowAsync(token)).ShouldHaveSingleItem();

        picture.GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
        picture.GetProperty("thumbnailUrl").GetString()
            .ShouldStartWith($"/api/v1/files/{photograph.File}/thumbnail?");
    }

    /// <summary>
    /// A place reported before the trip's survey was changed is not handed to a follower as a
    /// place on the survey the page draws — it is dropped, and said to have been dropped.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This page is a drawing, and a station name printed beside it reads as a place on it. The
    /// two surveys here spell their stations identically, so the collision is exact: publishing
    /// <c>cave.upper.2</c> of the earlier survey next to the later survey's drawing would put a
    /// person at a named place in a cave on a page their family is reading.
    /// </para>
    /// <para>
    /// What is kept is that somebody <em>is</em> placed. The envelope carries one bit for it, not
    /// the survey's id — a follower is handed no survey identifiers at all — and the bit exists
    /// because "known, not shown here" and "nobody has reported where they are" are the two
    /// readings this page must never merge.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task A_place_reported_on_the_earlier_survey_is_not_published_beside_the_later_ones_drawing()
    {
        var trip = await TrackedTripAsync("Re-surveyed mid-trip", locationProtected: false);

        // The twin first, while the watch is still on the survey that place was measured in: the
        // station is published and the page says nothing about another survey.
        var (_, before) = await PublishAsync(trip.Trip);
        var published = (await FollowAsync(before)).GetProperty("participants").EnumerateArray().Single();
        published.GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
        published.GetProperty("positionOnOtherModel").GetBoolean().ShouldBeFalse();
        TimeOf(published, "positionRecordedAt").ShouldNotBeNull();

        // A corrected survey of the same cave arrives and the watch is moved onto it.
        var corrected = await SeedModelWithStationsAsync(trip.Cave);
        (await PutConfigAsync(owner, trip.Trip, new { state = "armed", surveyModelId = corrected }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var envelope = await FollowAsync(before);
        var moved = envelope.GetProperty("participants").EnumerateArray().Single();
        moved.GetProperty("stationName").ValueKind.ShouldBe(JsonValueKind.Null);
        moved.GetProperty("depthM").ValueKind.ShouldBe(JsonValueKind.Null);
        moved.GetProperty("positionOnOtherModel").GetBoolean().ShouldBeTrue();
        // The hour goes with the place: a time beside no place is dated from whatever is nearest,
        // and on this page the nearest thing is the drawing.
        TimeOf(moved, "positionRecordedAt").ShouldBeNull();
        // What is not lost: the page still says somebody is underground and still says when they
        // were last heard from, which is the whole reason a family opens it.
        moved.GetProperty("in").GetBoolean().ShouldBeTrue();
        TimeOf(moved, "lastRecordedAt").ShouldNotBeNull();
        // Nothing here is a withholding, and the flag that means that must not have moved.
        envelope.GetProperty("positionsWithheld").GetBoolean().ShouldBeFalse();

        // And the second twin: a report made against the survey now in use is published again, so
        // the rule is about which survey a place was measured in and not about a page that has
        // stopped showing places.
        (await owner.PostAsJsonAsync($"/api/v1/trip-logs/{trip.Trip}/tracking/events", new
        {
            caverIds = new[] { trip.Cavers[0] },
            kind = "atStation",
            stationName = "cave.deep.3",
        })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var again = (await FollowAsync(before)).GetProperty("participants").EnumerateArray().Single();
        again.GetProperty("stationName").GetString().ShouldBe("cave.deep.3");
        again.GetProperty("positionOnOtherModel").GetBoolean().ShouldBeFalse();
    }

    /// <summary>
    /// A scanned map declared on the published model travels with its station points, and its
    /// URL opens a rendering and never the upload.
    /// </summary>
    /// <remarks>
    /// The map is declared and pinned exactly as the survey viewer authors it — a map-of link
    /// with the document as main member, a pin link pairing an image-region point with a model
    /// station — because what this proves is that the published page reads back what the
    /// signed-in surfaces wrote, not a shape invented for the envelope. The reach assertion is
    /// the same pair the pictures make: the rendering answers a caller carrying nothing, and
    /// the very same token moved to the content route opens nothing, which is what
    /// renderings-only means for a scan whose printed margins may carry more than its drawing.
    /// </remarks>
    [Fact]
    public async Task A_declared_map_travels_with_its_points_and_opens_as_a_rendering_only()
    {
        var trip = await TrackedTripAsync("Mapped", locationProtected: false);
        var sheet = await PhotographAsync("sheet");
        await DeclareMapAsync(sheet.Document, trip.Model);
        await PinAsync(sheet.Document, sheet.File, trip.Model, "cave.upper.2", 0.25, 0.75);

        var (_, token) = await PublishAsync(trip.Trip);
        var page = await FollowAsync(token);
        var map = Maps(page).ShouldHaveSingleItem();

        map.GetProperty("viewKind").GetString().ShouldBe("plan");
        map.GetProperty("title").GetString().ShouldNotBeNullOrWhiteSpace();
        var url = map.GetProperty("imageUrl").GetString()!;
        url.ShouldStartWith($"/api/v1/files/{sheet.File}/thumbnail?");
        url.ShouldContain("token=");

        var point = map.GetProperty("points").EnumerateArray().ShouldHaveSingleItem();
        point.GetProperty("station").GetString().ShouldBe("cave.upper.2");
        point.GetProperty("x").GetDouble().ShouldBe(0.25, 1e-9);
        point.GetProperty("y").GetDouble().ShouldBe(0.75, 1e-9);

        // The rendering is served to a caller carrying nothing...
        (await anonymous.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.OK);
        // ...and the same token, moved to the route that hands over the upload, opens nothing.
        (await anonymous.GetAsync(ContentInsteadOf(url))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        // And nothing on this surface offers the scan's upload in the first place.
        page.GetRawText().ShouldNotContain($"/api/v1/files/{sheet.File}/content");
    }

    /// <summary>
    /// A place a phone pinned on the very picture a model declares as its map never travels: the
    /// page reads map declarations, station pins and model-anchored links only, and a place pin is
    /// none of them — a position of a place on a page strangers read.
    /// </summary>
    [Fact]
    public async Task A_place_pinned_by_a_phone_on_a_declared_map_never_reaches_the_page()
    {
        var trip = await TrackedTripAsync("Phone map", locationProtected: false);
        var sheet = await PhotographAsync("phone-sheet");
        await DeclareMapAsync(sheet.Document, trip.Model);
        await PinAsync(sheet.Document, sheet.File, trip.Model, "cave.upper.2", 0.25, 0.75);
        var placePin = Guid.CreateVersion7();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var ownerId = await db.Users.AsNoTracking().Where(u => u.Email == ownerEmail).Select(u => u.Id).SingleAsync();
            var map = new RasterMap
            {
                Id = Guid.CreateVersion7(), CaveFeatureId = trip.Cave, Title = "phone", DocumentId = sheet.Document, OwnerUserId = ownerId,
            };
            db.RasterMaps.Add(map);
            var file = await db.StoredFiles.AsNoTracking().SingleAsync(f => f.Id == sheet.File);
            await new PlacePointStore(db).AddAsync(map, file, placePin, trip.Cave, 2, 3, ownerId);
            await db.SaveChangesAsync();
        }

        var (_, token) = await PublishAsync(trip.Trip);
        var page = await FollowAsync(token);
        Maps(page).ShouldHaveSingleItem().GetProperty("points").EnumerateArray().ShouldHaveSingleItem()
            .GetProperty("station").GetString().ShouldBe("cave.upper.2");
        page.GetRawText().ShouldNotContain(placePin.ToString());
    }

    /// <summary>
    /// A place a phone mapped to a station of the very model on the page never travels, though its
    /// link anchors that station as a published photograph's does: the page reads photographs off
    /// station links, and the place is a position of a place on a page strangers read.
    /// </summary>
    [Fact]
    public async Task A_place_a_phone_mapped_to_a_station_never_reaches_the_page()
    {
        var trip = await TrackedTripAsync("Phone station", locationProtected: false);
        var photograph = await PhotographAsync("station");
        await LinkAsync(trip.Model, "cave.upper.2", photograph.Document);
        await PublishPhotographAsync(photograph.Document);
        var mapping = Guid.CreateVersion7();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var ownerId = await db.Users.AsNoTracking().Where(u => u.Email == ownerEmail).Select(u => u.Id).SingleAsync();
            await new PlaceStationStore(db).AddAsync(mapping, trip.Cave, trip.Model, null, "cave.upper.2", [1, 2, 3], ownerId);
            await db.SaveChangesAsync();
        }

        var (_, token) = await PublishAsync(trip.Trip);
        var page = await FollowAsync(token);
        Pictures(page).ShouldHaveSingleItem().GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
        page.GetRawText().ShouldNotContain(mapping.ToString());
        page.GetRawText().ShouldNotContain("splay");
    }

    /// <summary>
    /// The absence twin: a model with nothing declared answers an empty list, not a missing
    /// member and not an error — the ordinary state of most models.
    /// </summary>
    [Fact]
    public async Task A_model_with_no_declared_maps_carries_an_empty_list()
    {
        var trip = await TrackedTripAsync("Unmapped", locationProtected: false);
        var (_, token) = await PublishAsync(trip.Trip);

        var model = (await FollowAsync(token)).GetProperty("model");
        model.GetProperty("rasterMaps").ValueKind.ShouldBe(JsonValueKind.Array);
        model.GetProperty("rasterMaps").GetArrayLength().ShouldBe(0);
    }

    /// <summary>
    /// Which points travel is decided against the very file being served: a pin measured on a
    /// superseded scan is absent rather than drawn mislocated, and duplicate pins fold to the
    /// newest — the same two rules the signed-in fold applies, proven here on the envelope.
    /// </summary>
    /// <remarks>
    /// Three moves over one map. The point travels while its scan is current; replacing the
    /// scan re-points the envelope at the new rendering and takes the point with the old one
    /// (fractions of last year's scan mean nothing on this year's); and pinning the same
    /// station twice on the new scan publishes the newer of the two claims, deterministically.
    /// </remarks>
    [Fact]
    public async Task A_superseded_pin_is_withheld_and_the_newest_duplicate_wins()
    {
        var trip = await TrackedTripAsync("Re-scanned map", locationProtected: false);
        var sheet = await PhotographAsync("scan-one");
        await DeclareMapAsync(sheet.Document, trip.Model);
        await PinAsync(sheet.Document, sheet.File, trip.Model, "cave.upper.2", 0.2, 0.2);
        var (_, token) = await PublishAsync(trip.Trip);

        // The twin first: on the scan it was measured against, the point is published.
        Maps(await FollowAsync(token)).ShouldHaveSingleItem()
            .GetProperty("points").GetArrayLength().ShouldBe(1);

        // A better scan of the same document arrives; the pin was measured on the old one.
        var replacement = await ReplaceFileAsync(sheet.File);
        var replaced = Maps(await FollowAsync(token)).ShouldHaveSingleItem();
        replaced.GetProperty("imageUrl").GetString()!
            .ShouldStartWith($"/api/v1/files/{replacement}/thumbnail?");
        replaced.GetProperty("points").GetArrayLength().ShouldBe(0);

        // Re-placed on the new scan, then corrected: create-then-delete is the viewer's move
        // gesture, so a moment with both duplicates standing is an ordinary state, and what
        // the page publishes for it is the newest claim.
        await PinAsync(sheet.Document, replacement, trip.Model, "cave.upper.2", 0.6, 0.6);
        await PinAsync(sheet.Document, replacement, trip.Model, "cave.upper.2", 0.9, 0.1);
        var corrected = Maps(await FollowAsync(token)).ShouldHaveSingleItem()
            .GetProperty("points").EnumerateArray().ShouldHaveSingleItem();
        corrected.GetProperty("x").GetDouble().ShouldBe(0.9, 1e-9);
        corrected.GetProperty("y").GetDouble().ShouldBe(0.1, 1e-9);
    }

    /// <summary>
    /// A declaration or a pin whose link names a guarded feature publishes nothing, while its
    /// plainly-linked twin on the same model publishes — the pictures' link-level gate, holding
    /// on both new kinds of link.
    /// </summary>
    /// <remarks>
    /// The reasoning is the association one, restated for sheets: a link relates everything it
    /// names, and publishing a drawing (or a printed position on one) under a link that also
    /// names a guarded cave would stand as a fact about that cave on a page strangers read.
    /// </remarks>
    [Fact]
    public async Task A_map_or_pin_whose_link_names_a_guarded_cave_is_withheld()
    {
        var trip = await TrackedTripAsync("Guarded association", locationProtected: false);
        var guarded = await CreateCaveAsync(locationProtected: true);

        var shown = await PhotographAsync("plain-sheet");
        await DeclareMapAsync(shown.Document, trip.Model);
        var kept = await PhotographAsync("entangled-sheet");
        await DeclareMapAsync(kept.Document, trip.Model, alsoNaming: guarded);

        // On the shown map: a plain pin travels, one whose link names the guarded cave does not.
        await PinAsync(shown.Document, shown.File, trip.Model, "cave.upper.2", 0.3, 0.3);
        await PinAsync(shown.Document, shown.File, trip.Model, "cave.deep.3", 0.7, 0.7, alsoNaming: guarded);

        var (_, token) = await PublishAsync(trip.Trip);
        var page = await FollowAsync(token);
        var map = Maps(page).ShouldHaveSingleItem();
        map.GetProperty("imageUrl").GetString()!.ShouldStartWith($"/api/v1/files/{shown.File}/thumbnail?");
        var point = map.GetProperty("points").EnumerateArray().ShouldHaveSingleItem();
        point.GetProperty("station").GetString().ShouldBe("cave.upper.2");

        // Nothing anywhere in the envelope names the withheld sheet.
        page.GetRawText().ShouldNotContain(kept.File.ToString());
        page.GetRawText().ShouldNotContain(kept.Document.ToString());
    }

    /// <summary>
    /// A map, and a published photograph, that may itself draw a guarded cave is left out with its points
    /// though nothing its links name is guarded; an unguarded cave fewer people may read leaves nothing out.
    /// </summary>
    /// <remarks>
    /// The page of an open cave is the one place a stranger meets a plan of a repository that holds its
    /// neighbour too. The file says nothing of what it draws, so the answer is in the rows around it, and
    /// each way a picture comes by them is asked. The plain sheet and the plain photograph beside them are
    /// there throughout: what is withheld is withheld by the cave and not by the fixture.
    /// </remarks>
    [Theory]
    [InlineData(DrawnBy.Publication)]
    [InlineData(DrawnBy.Link)]
    [InlineData(DrawnBy.SavedOutput)]
    [InlineData(DrawnBy.SheetTiedByHand)]
    [InlineData(DrawnBy.PublishedSheet)]
    [InlineData(DrawnBy.DeletedSheet)]
    [InlineData(DrawnBy.PhoneMap)]
    [InlineData(DrawnBy.SurveyUpload)]
    public async Task A_map_or_photograph_that_may_draw_a_guarded_cave_is_left_out(DrawnBy how)
    {
        var trip = await TrackedTripAsync("Drawn neighbour", locationProtected: false);
        var guarded = await CreateCaveAsync(locationProtected: true);
        var plain = await PhotographAsync("plain-sheet");
        var drawing = await PhotographAsync("neighbour-sheet");
        foreach (var (document, file) in new[] { plain, drawing })
        {
            await DeclareMapAsync(document, trip.Model);
            await PinAsync(document, file, trip.Model, "cave.upper.2", 0.3, 0.3);
            await LinkAsync(trip.Model, "cave.deep.3", document);
            await PublishPhotographAsync(document);
        }

        using (var scope = factory.Services.CreateScope())
        {
            await DrawnCaveRows.AddAsync(
                scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), how, drawing.Document, drawing.File, guarded);
        }

        var (_, token) = await PublishAsync(trip.Trip);
        var page = await FollowAsync(token);
        Maps(page).ShouldHaveSingleItem().GetProperty("imageUrl").GetString()!.ShouldStartWith($"/api/v1/files/{plain.File}/thumbnail?");
        string[] stations = ["cave.deep.3", "cave.upper.2"];
        Pictures(page).Select(p => p.GetProperty("stationName").GetString()).ShouldBe(stations, ignoreOrder: true);
        page.GetRawText().ShouldNotContain(drawing.File.ToString());
        page.GetRawText().ShouldNotContain(drawing.Document.ToString());

        // The twin: nothing but the protection, lifted, and the cave made one that only its owner reads.
        await SetLocationProtectedAsync(guarded, false);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Features.Where(f => f.Id == guarded)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.Visibility, Visibility.Private));
        }

        var opened = await FollowAsync(token);
        var maps = Maps(opened);
        maps.Count.ShouldBe(2);
        maps.ShouldAllBe(m => m.GetProperty("points").GetArrayLength() == 1);
        Pictures(opened).Select(p => p.GetProperty("stationName").GetString()).ShouldBe([.. stations, .. stations], ignoreOrder: true);
    }

    /// <summary>
    /// Protecting the cave after the link was handed out closes the page, sheets and all — the
    /// refusal is the whole envelope, so there is no answer for a map to ride out on.
    /// </summary>
    [Fact]
    public async Task Protecting_the_cave_after_minting_takes_the_maps_with_the_page()
    {
        var trip = await TrackedTripAsync("Guarded later, mapped", locationProtected: false);
        var sheet = await PhotographAsync("late-sheet");
        await DeclareMapAsync(sheet.Document, trip.Model);
        var (_, token) = await PublishAsync(trip.Trip);
        Maps(await FollowAsync(token)).Count.ShouldBe(1);

        await SetLocationProtectedAsync(trip.Cave, true);
        (await anonymous.GetAsync(Follow(token))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await SetLocationProtectedAsync(trip.Cave, false);
        Maps(await FollowAsync(token)).Count.ShouldBe(1);
    }

    // ---- plumbing --------------------------------------------------------------------------

    /// <summary>
    /// Backdates one link's own end, which is the only part of the window a test cannot reach
    /// through the API: the expiry is fixed at mint and deliberately never extended or shortened
    /// by anything a caller can do.
    /// </summary>
    /// <remarks>
    /// Written straight into the column because it is a plain recorded fact with nothing derived
    /// from it — unlike protection, where writing the root by hand leaves the effective column
    /// stale and makes a test pass whether or not the rule works. Here the value is read on every
    /// request and compared against the clock, so a row written this way is exactly a row that was
    /// minted that long ago.
    /// </remarks>
    private async Task ExpireAsync(Guid shareId, DateTimeOffset at)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var share = await db.TripTrackingShares.SingleAsync(s => s.Id == shareId);
        share.ExpiresAt = at;
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// A second host over the same database, run by an operator who has chosen no grace window
    /// after a watch closes.
    /// </summary>
    /// <remarks>
    /// The same device as the names-off host above, and for the same reason: the window is read
    /// where the request is answered rather than stored anywhere, so this is how one token gets two
    /// answers with the trip, the share and the watch being the very same rows. The alternative —
    /// backdating the close — would also work and would prove less, because it could not tell a
    /// window being applied from a window of zero.
    /// </remarks>
    private SilexGisApiFactory NoGraceFactory()
    {
        var settings = HostSettings();
        settings["TripTracking:ShareGraceAfterClose"] = "00:00:00";
        return new SilexGisApiFactory(connectionString, settings, JobWorkers.RemoveFrom);
    }

    /// <summary>
    /// A second host over the same database, run by an operator who keeps the followed page up
    /// for two days after a watch closes. An installation keeps it up for no time at all unless it
    /// says so, so a check that reads a closed watch's own page reads it here.
    /// </summary>
    private SilexGisApiFactory GraceFactory()
    {
        var settings = HostSettings();
        settings["TripTracking:ShareGraceAfterClose"] = "2.00:00:00";
        return new SilexGisApiFactory(connectionString, settings, JobWorkers.RemoveFrom);
    }

    /// <summary>The caver row an account was given when it was created.</summary>
    private async Task<Guid> CaverOfUserAsync(Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.Cavers.AsNoTracking().Where(c => c.UserId == userId).Select(c => c.Id).SingleAsync();
    }

    /// <summary>
    /// Who has been told that this trip was published, read off the notification rows themselves.
    /// </summary>
    /// <remarks>
    /// The row's existence is the in-app notice and is what the delivery pass later reads, so this
    /// is the whole of what "somebody was told" means at the moment the mint commits. Narrowed by
    /// template key as well as by target, because a trip collects notices for several reasons and a
    /// test that counted all of them would pass on the strength of the roster announcement.
    /// </remarks>
    private async Task<List<Guid>> PublishedNoticesAsync(Guid tripLogId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.Notifications.AsNoTracking()
            .Where(n => n.TemplateKey == MessageTemplateCatalog.NotifyTripPublished
                && n.TargetKind == NotificationTargetKind.TripLog
                && n.TargetId == tripLogId)
            .Select(n => n.RecipientUserId)
            .ToListAsync();
    }

    /// <summary>
    /// A report taken off the log leaves the published page with it, and the page's validator
    /// changes — a follower holding the earlier answer is sent the new one, not told that nothing
    /// changed. Put back, it is published again.
    /// </summary>
    [Fact]
    public async Task A_report_taken_off_the_log_leaves_the_published_page_and_changes_its_validator()
    {
        var trip = await ArmedTripAsync("Published, then taken off", locationProtected: false);
        await CaptionAsync(trip.Trip, trip.Cavers[0], "Placed");
        var (_, token) = await PublishAsync(trip.Trip);
        await ReportAsync(trip.Trip, new { caverIds = trip.Cavers, kind = "entered" }, At(9, 0));
        await ReportAsync(
            trip.Trip, new { caverIds = trip.Cavers, kind = "atStation", stationName = "cave.upper.2" }, At(9, 30));
        var log = await BodyAsync(await owner.GetAsync($"/api/v1/trip-logs/{trip.Trip}/tracking/events"));
        var eventId = log.GetProperty("items").EnumerateArray()
            .Single(e => e.GetProperty("kind").GetString() == "atStation").GetProperty("id").GetGuid();

        // Positive half: the report is published, and the answer carries a validator that holds.
        var before = await anonymous.GetAsync(Follow(token));
        before.StatusCode.ShouldBe(HttpStatusCode.OK);
        var validatorBefore = before.Headers.ETag.ShouldNotBeNull().ToString();
        Member(await BodyAsync(before), "Placed").GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
        (await ConditionalAsync(token, validatorBefore)).StatusCode.ShouldBe(HttpStatusCode.NotModified);

        (await owner.DeleteAsync($"/api/v1/trip-logs/{trip.Trip}/tracking/events/{eventId}"))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Negative half: the earlier validator no longer holds, and the answer names no station —
        // nor carries the removed report in any other form.
        var after = await ConditionalAsync(token, validatorBefore);
        after.StatusCode.ShouldBe(HttpStatusCode.OK, "a follower holding the earlier answer must be sent the new one");
        after.Headers.ETag.ShouldNotBeNull().ToString().ShouldNotBe(validatorBefore);
        var afterText = await after.Content.ReadAsStringAsync();
        afterText.ShouldNotContain("cave.upper.2");
        afterText.ShouldNotContain(eventId.ToString());
        var placed = Member(JsonDocument.Parse(afterText).RootElement, "Placed");
        placed.GetProperty("stationName").ValueKind.ShouldBe(JsonValueKind.Null);
        TimeOf(placed, "positionRecordedAt").ShouldBeNull();
        TimeOf(placed, "lastRecordedAt").ShouldBe(At(9, 0));

        var restored = await owner.PostAsync(
            $"/api/v1/trip-logs/{trip.Trip}/tracking/events/{eventId}/restore", null);
        restored.StatusCode.ShouldBe(HttpStatusCode.OK, await restored.Content.ReadAsStringAsync());
        Member(await FollowAsync(token), "Placed").GetProperty("stationName").GetString().ShouldBe("cave.upper.2");
    }

    /// <summary>The followed page asked for by somebody who already holds an answer to it.</summary>
    private async Task<HttpResponseMessage> ConditionalAsync(string token, string validator)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Follow(token));
        request.Headers.TryAddWithoutValidation("If-None-Match", validator);
        return await anonymous.SendAsync(request);
    }

    private static string Shares(Guid trip) => $"/api/v1/trip-logs/{trip}/tracking/shares";

    private static string Follow(string token) => $"/api/v1/public/trips/{Uri.EscapeDataString(token)}";

    /// <summary>A trip, armed against a survey model of its own cave, with nothing reported yet.</summary>
    private async Task<(Guid Trip, Guid Cave, Guid Model, List<Guid> Cavers, List<string> Names)> ArmedTripAsync(
        string title, bool locationProtected, int guests = 1, Guid? memberCaver = null)
    {
        var (trip, cavers, names) = await CreateTripAsync(title, guests, existingCaver: memberCaver);
        var cave = await CreateCaveAsync(locationProtected);
        var model = await SeedModelWithStationsAsync(cave);
        (await PutConfigAsync(owner, trip, new { state = "armed", surveyModelId = model }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        return (trip, cave, model, cavers, names);
    }

    /// <summary>A trip, armed against a survey model of its own cave, with one caver placed.</summary>
    private async Task<(Guid Trip, Guid Cave, Guid Model, List<Guid> Cavers, List<string> Names)> TrackedTripAsync(
        string title, bool locationProtected, int guests = 1, Guid? memberCaver = null)
    {
        var armed = await ArmedTripAsync(title, locationProtected, guests, memberCaver);
        (await owner.PostAsJsonAsync($"/api/v1/trip-logs/{armed.Trip}/tracking/events", new
        {
            caverIds = new[] { armed.Cavers[0] },
            kind = "atStation",
            stationName = "cave.upper.2",
        })).StatusCode.ShouldBe(HttpStatusCode.OK);
        return armed;
    }

    /// <summary>
    /// The trip's own day. Reports are folded in the order the <em>reporter</em> gave, not the
    /// order they were typed, so a test about that order has to state its own times.
    /// </summary>
    private static DateTimeOffset At(int hour, int minute) =>
        new(2026, 9, 12, hour, minute, 0, TimeSpan.Zero);

    /// <summary>One report, stamped with the hour the reporter gave, asserted to have landed.</summary>
    private async Task ReportAsync(Guid trip, object body, DateTimeOffset recordedAt)
    {
        var json = JsonSerializer.SerializeToNode(body)!.AsObject();
        json["recordedAt"] = recordedAt.ToString("O");
        var response = await owner.PostAsJsonAsync($"/api/v1/trip-logs/{trip}/tracking/events", json);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Captions the party so that a test can name who it is asserting about.
    /// </summary>
    /// <remarks>
    /// The envelope is keyed by a place in the party and carries no caver id, which is the whole
    /// point of it — so a test cannot look somebody up by identity and must not be given a way to.
    /// A caption is the one label this page shows whatever else is configured, so captioning the
    /// party is how a test says "this row is that person" without the response carrying a person.
    /// </remarks>
    private async Task CaptionAsync(Guid trip, Guid caver, string caption)
    {
        var response = await owner.PutAsJsonAsync(
            $"/api/v1/trip-logs/{trip}/tracking/participants/{caver}", new { label = caption });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static JsonElement Member(JsonElement envelope, string caption) =>
        envelope.GetProperty("participants").EnumerateArray()
            .Single(p => p.GetProperty("label").GetString() == caption);

    /// <summary>A nullable instant off the wire — null is a real answer on every time this page sends.</summary>
    private static DateTimeOffset? TimeOf(JsonElement element, string property) =>
        element.GetProperty(property).ValueKind == JsonValueKind.Null
            ? null
            : element.GetProperty(property).GetDateTimeOffset();

    private async Task<(Guid Id, string Token)> PublishAsync(Guid trip, HttpClient? client = null)
    {
        var minted = await (client ?? owner).PostAsync(Shares(trip), null);
        minted.StatusCode.ShouldBe(HttpStatusCode.Created, await minted.Content.ReadAsStringAsync());
        var body = await BodyAsync(minted);
        return (body.GetProperty("id").GetGuid(), body.GetProperty("token").GetString()!);
    }

    /// <summary>
    /// Denies (or stops denying) one account the right to share one cave, written straight into
    /// storage: a rule naming a person on an object is exactly what the permissions tab writes,
    /// and the deny is scoped to <c>Share</c> alone so everything else that account holds over
    /// the cave — reading it, placing it — is demonstrably untouched.
    /// </summary>
    private async Task SetCaveShareDenyAsync(Guid userId, Guid caveFeatureId, bool denied)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var existing = await db.AccessEntries.FirstOrDefaultAsync(e =>
            e.SubjectKind == AccessSubjectKind.User && e.SubjectId == userId
            && e.Domain == AccessDomain.Features && e.ScopeFeatureId == caveFeatureId);

        if (denied && existing is null)
        {
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = userId,
                Domain = AccessDomain.Features,
                Actions = AccessAction.Share,
                Effect = AccessEffect.Deny,
                ScopeKind = AccessScopeKind.Object,
                ScopeFeatureId = caveFeatureId,
            });
        }
        else if (!denied && existing is not null)
        {
            db.AccessEntries.Remove(existing);
        }

        await db.SaveChangesAsync();
    }

    /// <summary>Denies (or stops denying) one account Read on one cave, the rule a cave's permissions tab writes.</summary>
    private async Task SetCaveReadDenyAsync(Guid userId, Guid caveFeatureId, bool deny)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        if (deny)
        {
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = userId,
                Domain = AccessDomain.Features,
                Actions = AccessAction.Read,
                Effect = AccessEffect.Deny,
                ScopeKind = AccessScopeKind.Object,
                ScopeFeatureId = caveFeatureId,
            });
        }
        else
        {
            db.AccessEntries.RemoveRange(await db.AccessEntries.Where(e =>
                e.SubjectKind == AccessSubjectKind.User && e.SubjectId == userId
                && e.Domain == AccessDomain.Features && e.ScopeFeatureId == caveFeatureId
                && e.Actions == AccessAction.Read).ToListAsync());
        }

        await db.SaveChangesAsync();
    }

    /// <summary>The root flag an operator sets, and the column derived from it.</summary>
    private async Task<(bool Root, bool Derived)> ProtectionColumnsAsync(Guid featureId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var row = await db.Features.AsNoTracking()
            .Where(f => f.Id == featureId)
            .Select(f => new { f.LocationProtected, f.IsProtectedEffective })
            .SingleAsync();
        return (row.LocationProtected, row.IsProtectedEffective);
    }

    private async Task<Guid> FileIdOfModelAsync(Guid modelId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.SurveyModels.AsNoTracking().Where(m => m.Id == modelId).Select(m => m.FileId).SingleAsync();
    }

    /// <summary>
    /// A refusal as a follower can see it, with the trace identifier left out: that one differs
    /// per request by design and says nothing about the token, while every other member of the
    /// answer has to be the same whichever way the token was wrong.
    /// </summary>
    private static async Task<string> RefusalShapeAsync(HttpResponseMessage response)
    {
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var members = body.EnumerateObject()
            .Where(p => p.Name != "traceId")
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => $"{p.Name}={p.Value}");
        return $"{(int)response.StatusCode} {string.Join('&', members)}";
    }

    private Task<HttpResponseMessage> RevokeAsync(Guid trip, Guid shareId) =>
        owner.DeleteAsync($"{Shares(trip)}/{shareId}");

    /// <summary>
    /// The page a follower sees. A client may be named so that one link can be read through more
    /// than one host — the same token, answered by a differently-configured server.
    /// </summary>
    private async Task<JsonElement> FollowAsync(string token, HttpClient? client = null)
    {
        var response = await (client ?? anonymous).GetAsync(Follow(token));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BodyAsync(response);
    }

    /// <summary>
    /// Flips the protection root through the service that owns the derived columns, so
    /// <c>is_protected_effective</c> is recomputed exactly as a real edit recomputes it.
    /// </summary>
    private async Task SetLocationProtectedAsync(Guid caveFeatureId, bool value)
    {
        using var scope = factory.Services.CreateScope();
        var writer = scope.ServiceProvider.GetRequiredService<FeatureWriteService>();
        await writer.SetLocationProtectedAsync(caveFeatureId, value);
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().SaveChangesAsync();
    }

    /// <summary>
    /// A trip with a roster, created through the real API.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The names it invents are returned as well as the ids, because the roster's name is what a
    /// published page now shows: a test that asserted only "some string arrived" would pass on a
    /// server that published the wrong person's name, or a rendering of the ordinal.
    /// </para>
    /// <para>
    /// <paramref name="existingCaver"/> puts somebody already in the roster on the trip instead of
    /// inventing them — the only way to build a participant who holds an account, since a guest
    /// added by name never has one. Their name is not in <c>Names</c>: whoever asked for them knows
    /// it, and the point of the ones returned is that they were invented here.
    /// </para>
    /// </remarks>
    private async Task<(Guid Trip, List<Guid> Cavers, List<string> Names)> CreateTripAsync(
        string title, int guests, string visibility = "authenticated", HttpClient? client = null,
        Guid? existingCaver = null)
    {
        var invented = Enumerable.Range(1, guests)
            .Select(i => $"Guest {i} {Guid.NewGuid():N}"[..24])
            .ToList();
        var participants = invented
            .Select(name => (object)new { newCaverName = name })
            .Concat(existingCaver is { } already ? [new { caverId = already }] : [])
            .ToArray();
        var response = await (client ?? owner).PostAsJsonAsync("/api/v1/trip-logs/", new
        {
            title = $"{title} {Guid.NewGuid():N}",
            tripDate = "2026-09-12",
            participants,
            visibility,
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        var trip = JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var cavers = await db.TripLogParticipants.Where(p => p.TripLogId == trip)
            .Select(p => p.CaverId).Distinct().OrderBy(c => c).ToListAsync();
        cavers.Count.ShouldBe(guests + (existingCaver is null ? 0 : 1));
        return (trip, cavers, invented);
    }

    /// <summary>
    /// A club member: an account, its roster entry renamed to what a roster-keeper would have typed,
    /// and a display name of their own that differs from it.
    /// </summary>
    /// <remarks>
    /// Written straight to the database rather than through the profile routes because what is being
    /// set up is a <em>disagreement</em> between two names — the state every account reaches the
    /// moment somebody edits either one — and the fastest way to it is to state both.
    /// </remarks>
    private async Task<(Guid Caver, string RosterName, string AccountLabel)> MemberWithOwnDisplayNameAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var email = $"pub-member-{suffix}@t.local";
        var rosterName = $"Ana Popescu {suffix}";
        var accountLabel = $"Ana P. {suffix}";

        var userId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, email);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var user = await db.Users.FirstAsync(u => u.Id == userId);
        user.DisplayName = accountLabel;
        var caver = await db.Cavers.FirstAsync(c => c.UserId == userId);
        caver.FullName = rosterName;
        await db.SaveChangesAsync();
        return (caver.Id, rosterName, accountLabel);
    }

    private async Task<Guid> CreateCaveAsync(bool locationProtected)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Pub Cave {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility = "authenticated",
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>
    /// A survey model created the real way (upload — a file row cannot exist outside the
    /// documents chain), then stations seeded straight into the graph tables. The declared
    /// coordinate system is Stereo70, which is the case the CRS answer exists for.
    /// </summary>
    private async Task<Guid> SeedModelWithStationsAsync(Guid caveId)
    {
        using var form = new MultipartFormDataContent();
        var bytes = new ByteArrayContent([1, 2, 3, 4]);
        bytes.Headers.ContentType = new("application/octet-stream");
        form.Add(bytes, "file", "publication.3d");
        var created = await owner.PostAsync($"/api/v1/caves/{caveId}/survey-models", form);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var modelId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var model = await db.SurveyModels.SingleAsync(m => m.Id == modelId);
        model.Status = SurveyModelStatus.Ready;
        model.SourceEpsg = 31700;
        db.SurveyStations.AddRange(
            Station(modelId, "cave.ent.0", "cave.ent", 350, SurveyStationFlags.Entrance),
            Station(modelId, "cave.upper.2", "cave.upper", 300, SurveyStationFlags.Underground),
            Station(modelId, "cave.deep.3", "cave.deep", 230, SurveyStationFlags.Underground));
        await db.SaveChangesAsync();
        return modelId;
    }

    private static SurveyStation Station(Guid modelId, string name, string survey, double z, SurveyStationFlags flags) =>
        new()
        {
            SurveyModelId = modelId,
            Name = name,
            SurveyName = survey,
            Position = new Point(new CoordinateZ(25.5, 45.5, z)) { SRID = 4326 },
            Flags = flags,
        };

    /// <summary>Config writes ride the trip's version: fetch the ETag, then PUT with If-Match.</summary>
    private static async Task<HttpResponseMessage> PutConfigAsync(HttpClient client, Guid trip, object body)
    {
        var current = await client.GetAsync($"/api/v1/trip-logs/{trip}/tracking");
        current.StatusCode.ShouldBe(HttpStatusCode.OK, await current.Content.ReadAsStringAsync());
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/trip-logs/{trip}/tracking")
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.TryAddWithoutValidation("If-Match", current.Headers.ETag!.ToString());
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> StateAsync(HttpClient client, Guid trip)
    {
        var response = await client.GetAsync($"/api/v1/trip-logs/{trip}/tracking");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BodyAsync(response);
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    // ---- pictures ----------------------------------------------------------------------------

    private static List<JsonElement> Pictures(JsonElement envelope) =>
        [.. envelope.GetProperty("model").GetProperty("pictures").EnumerateArray()];

    private static JsonElement Picture(IEnumerable<JsonElement> pictures, string station) =>
        pictures.Single(p => p.GetProperty("stationName").GetString() == station);

    /// <summary>
    /// The same delivery URL aimed at the route that hands over the upload, token and all.
    /// </summary>
    /// <remarks>
    /// The reach a token was signed with is the whole of what it opens and the delivery routes
    /// re-decide nothing, so moving one between routes is exactly the attempt the reach exists to
    /// refuse — and the only honest way to assert which reach was minted.
    /// </remarks>
    private static string ContentInsteadOf(string thumbnailUrl)
    {
        var query = thumbnailUrl[(thumbnailUrl.IndexOf('?') + 1)..]
            .Split('&')
            .Single(part => part.StartsWith("token=", StringComparison.Ordinal));
        return thumbnailUrl[..thumbnailUrl.IndexOf('?')].Replace("/thumbnail", "/content") + "?" + query;
    }

    /// <summary>
    /// A photograph uploaded the real way — a file row cannot exist outside the documents chain —
    /// returned as both identities, because the envelope names a file and the gallery flag names a
    /// document.
    /// </summary>
    private async Task<(Guid Document, Guid File)> PhotographAsync(string label, byte[]? bytes = null)
    {
        var content = new ByteArrayContent(bytes ?? PlainJpeg());
        content.Headers.ContentType = new("image/jpeg");
        using var form = new MultipartFormDataContent { { content, "file", $"{label}-{Guid.NewGuid():N}.jpg" } };
        var response = await owner.PostAsync("/api/v1/files/?allowDuplicate=true", form);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var fileId = (await BodyAsync(response)).GetProperty("id").GetGuid();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var file = await db.StoredFiles.AsNoTracking().FirstAsync(f => f.Id == fileId);
        var version = await db.DocumentVersions.AsNoTracking().FirstAsync(v => v.Id == file.DocumentVersionId);
        return (version.DocumentId, fileId);
    }

    /// <summary>
    /// Puts a photograph in the installation's public gallery — the act of publication this page
    /// takes as consent, performed by the only kind of account allowed to perform it.
    /// </summary>
    private async Task PublishPhotographAsync(Guid documentId)
    {
        var response = await publisher.PutAsync($"/api/v1/photos/{documentId}/public?published=true", null);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// "This photograph was taken at that station", authored exactly as the viewer authors it: a
    /// link whose one member anchors to a station of the model and whose other is the picture.
    /// <paramref name="alsoNaming"/> adds a third member, which is how a link comes to touch a
    /// feature the trip is not about.
    /// </summary>
    private async Task<Guid> LinkAsync(
        Guid surveyModelId, string station, Guid documentId, Guid? alsoNaming = null)
    {
        List<object> members =
        [
            new
            {
                targetType = "surveyModel",
                targetId = surveyModelId,
                isMain = false,
                sortOrder = 0,
                anchorKind = "modelStation",
                anchor = new { station },
            },
            new { targetType = "document", targetId = documentId, isMain = false, sortOrder = 1 },
        ];
        if (alsoNaming is { } feature)
        {
            members.Add(new { targetType = "feature", targetId = feature, isMain = false, sortOrder = 2 });
        }

        var response = await owner.PostAsJsonAsync("/api/v1/reslinks", new
        {
            relationTypeId = (long?)null,
            description = (string?)null,
            members,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await BodyAsync(response)).GetProperty("id").GetGuid();
    }

    /// <summary>
    /// Older links anchored to a station of one model, enough of them to fill the window a
    /// published page reads — and carrying no photograph, so what they contribute is their number
    /// and their age and nothing else.
    /// </summary>
    /// <remarks>
    /// Written straight into storage rather than authored through the route: what a test needs of
    /// these is that they are old, and nothing minted this second can be. Both of the things a
    /// window could be taken from are made old — the creation stamp, and the time-ordered
    /// identifier — so a query reading either end by either key is answered honestly.
    /// </remarks>
    private async Task OlderStationLinksAsync(Guid surveyModelId, string station, int count)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();

        var earlier = DateTimeOffset.UtcNow.AddYears(-1);
        var ids = new List<Guid>(count);
        for (var i = 0; i < count; i++)
        {
            var id = Guid.CreateVersion7(earlier.AddSeconds(i));
            ids.Add(id);
            db.ResLinks.Add(new ResLink { Id = id, ShortCode = Guid.NewGuid().ToString("N")[..8] });
            db.ResLinkMembers.Add(new ResLinkMember
            {
                Id = Guid.CreateVersion7(earlier.AddSeconds(i)),
                ResLinkId = id,
                EntityType = AttachedEntityType.SurveyModel,
                EntityId = surveyModelId,
                AnchorKind = AnchorKind.ModelStation,
                Anchor = JsonSerializer.Serialize(new { station }),
            });
        }
        await db.SaveChangesAsync();

        // Every insert is stamped with the moment it was inserted, so the ages these rows exist
        // for are written afterwards, by a statement that does not go through that stamping.
        (await db.ResLinks.Where(l => ids.Contains(l.Id))
            .ExecuteUpdateAsync(rows => rows.SetProperty(l => l.CreatedAt, earlier)))
            .ShouldBe(count);
    }

    // ---- maps ------------------------------------------------------------------------------

    private static List<JsonElement> Maps(JsonElement envelope) =>
        [.. envelope.GetProperty("model").GetProperty("rasterMaps").EnumerateArray()];

    /// <summary>A seeded relation row's id — links store the id, the vocabulary speaks codes.</summary>
    private async Task<long> RelationTypeIdAsync(string code)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.ResLinkRelationTypes.AsNoTracking()
            .Where(r => r.Code == code).Select(r => r.Id).SingleAsync();
    }

    /// <summary>
    /// "This image is the plan view of that model", authored exactly as the survey viewer
    /// authors it: a link under a seeded map-of code with the document as the main member.
    /// <paramref name="alsoNaming"/> adds a feature member, which is how a declaration comes
    /// to touch a cave the trip is not about.
    /// </summary>
    private async Task<Guid> DeclareMapAsync(
        Guid documentId, Guid surveyModelId,
        string code = ResLinkRelationTypeSeeds.MapPlanOfCode, Guid? alsoNaming = null)
    {
        List<object> members =
        [
            new { targetType = "document", targetId = documentId, isMain = true, sortOrder = 0 },
            new { targetType = "surveyModel", targetId = surveyModelId, isMain = false, sortOrder = 1 },
        ];
        if (alsoNaming is { } feature)
        {
            members.Add(new { targetType = "feature", targetId = feature, isMain = false, sortOrder = 2 });
        }

        var response = await owner.PostAsJsonAsync("/api/v1/reslinks", new
        {
            relationTypeId = (long?)await RelationTypeIdAsync(code),
            description = (string?)null,
            members,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await BodyAsync(response)).GetProperty("id").GetGuid();
    }

    /// <summary>
    /// "This point on the image is that station", authored as the viewer's define-points mode
    /// writes it: an image-region point in fractions pinned to the file it was measured
    /// against, paired with a station of the model.
    /// </summary>
    private async Task<Guid> PinAsync(
        Guid documentId, Guid fileId, Guid surveyModelId, string station, double x, double y,
        Guid? alsoNaming = null)
    {
        List<object> members =
        [
            new
            {
                targetType = "document", targetId = documentId, isMain = true, sortOrder = 0,
                anchorKind = "imageRegion", anchor = new { shape = "point", x, y },
                anchorFileId = fileId,
            },
            new
            {
                targetType = "surveyModel", targetId = surveyModelId, isMain = false, sortOrder = 1,
                anchorKind = "modelStation", anchor = new { station },
            },
        ];
        if (alsoNaming is { } feature)
        {
            members.Add(new { targetType = "feature", targetId = feature, isMain = false, sortOrder = 2 });
        }

        var response = await owner.PostAsJsonAsync("/api/v1/reslinks", new
        {
            relationTypeId = (long?)await RelationTypeIdAsync(ResLinkRelationTypeSeeds.MapStationPointCode),
            description = (string?)null,
            members,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await BodyAsync(response)).GetProperty("id").GetGuid();
    }

    /// <summary>
    /// Uploads a new scan of the same document — the real versions route, so the current
    /// version moves exactly as it moves when a club replaces a map — answering the new
    /// current file the envelope should now serve.
    /// </summary>
    private async Task<Guid> ReplaceFileAsync(Guid fileId)
    {
        var content = new ByteArrayContent(PlainJpeg());
        content.Headers.ContentType = new("image/jpeg");
        using var form = new MultipartFormDataContent { { content, "file", $"v2-{Guid.NewGuid():N}.jpg" } };
        var response = await owner.PostAsync($"/api/v1/files/{fileId}/versions", form);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await BodyAsync(response)).GetProperty("id").GetGuid();
    }

    private static byte[] PlainJpeg()
    {
        using var image = new MagickImage(MagickColors.SlateGray, 64, 64);
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    /// <summary>A JPEG stamped with a capture point — a photograph that can place what it shows.</summary>
    private static byte[] GeotaggedJpeg(double lat, double lon)
    {
        using var image = new MagickImage(MagickColors.ForestGreen, 64, 64);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.GPSLatitudeRef, lat >= 0 ? "N" : "S");
        exif.SetValue(ExifTag.GPSLatitude, ToDms(Math.Abs(lat)));
        exif.SetValue(ExifTag.GPSLongitudeRef, lon >= 0 ? "E" : "W");
        exif.SetValue(ExifTag.GPSLongitude, ToDms(Math.Abs(lon)));
        image.SetProfile(exif);
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    /// <summary>Degrees → EXIF degrees/minutes/seconds rationals.</summary>
    private static Rational[] ToDms(double degrees)
    {
        var d = (uint)degrees;
        var minutesFull = (degrees - d) * 60d;
        var m = (uint)minutesFull;
        var seconds = (minutesFull - m) * 60d;
        return [new Rational(d), new Rational(m), new Rational(seconds)];
    }
}
