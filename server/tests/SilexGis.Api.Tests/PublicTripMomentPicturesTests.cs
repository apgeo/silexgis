// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ImageMagick;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The photographs hung on moments of a finished trip, as the four published-trip routes tell them
/// to somebody without an account — which, on an installation as it is installed, is every one of
/// them the public gallery holds for a moment of the replay.
/// </summary>
/// <remarks>
/// <para>
/// <b>What these hold down.</b> An installation that has switched the setting off sends the list
/// there and empty with every replay — never absent — whatever the trip holds. On, the one read
/// that replays a
/// finished trip carries the photographs that are in the public gallery, hang on a moment inside
/// the replay and are reached through a link naming nothing guarded — each as a moment, an address
/// of a rendering, the gallery's caption and a number in the party or nothing — and the other
/// three reads are what they were.
/// </para>
/// <para>
/// <b>Every "nothing is told" here is read beside a "something is told".</b> Four hosts stand
/// over one database and one clock: one told the setting is off, one told it is on, one that
/// publishes these while naming nobody, and one given no word about the setting at all. So an
/// empty list on the first is the setting's doing and not a trip with no photographs; a search
/// that finds no trace of a person is run over an answer known to carry pictures of them; and
/// what the last answers is what the shipped default really is, asserted against the other two
/// rather than read off the source.
/// </para>
/// </remarks>
public sealed class PublicTripMomentPicturesTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string PublishKey = "TripPastTracks:PublishMomentPictures";
    private const string WordsKey = "TripPastTracks:PublishReportWords";

    // Nobody else in this fixture — no title, no station, no file name, no caption — shares a word
    // with these, so finding one in an answer can only mean a person was named.
    private const string Ana = "Quorvix Dalthane";
    private const string Bogdan = "Ysolde Brannick";
    private const string Leaver = "Thessaly Wrenmoor";

    // Typed beside a picture when it was hung on the trip: one names the person it is of.
    private const string NoteNamingAna = "Quorvix pe coarda Vextral";

    private readonly SilexGisApiFactory switchedOff;
    private readonly SilexGisApiFactory publishing;
    private readonly SilexGisApiFactory asInstalled;
    private readonly SilexGisApiFactory publishingUnnamed;
    private readonly SilexGisApiFactory publishingWords;
    private readonly TestTimeProvider clock = new(DateTimeOffset.UtcNow);
    private readonly string filesRoot;
    private readonly string connectionString;

    private HttpClient owner = null!;
    private HttpClient curator = null!;
    private HttpClient reader = null!;
    private HttpClient visitorOfSwitchedOff = null!;
    private HttpClient visitorOfPublishing = null!;
    private HttpClient visitorOfUnnamed = null!;
    private HttpClient visitorOfInstallation = null!;
    private long caveTypeId;

    public PublicTripMomentPicturesTests(PostgresFixture postgres)
    {
        connectionString = postgres.ConnectionString;
        filesRoot = Path.Combine(AppContext.BaseDirectory, "test-data", $"trippics-{Guid.NewGuid():N}");
        // The first host is told the setting is off in so many words — what an installation
        // answers that has decided against these photographs. The last is given no word about it
        // at all, which is what decides what the shipped default really is: its answers are
        // asserted to be the publishing host's, not the switched-off host's. The words host pins
        // this setting off so that it answers for its own setting and nothing else.
        switchedOff = HostWith((PublishKey, "false"));
        publishing = HostWith((PublishKey, "true"));
        publishingUnnamed = HostWith((PublishKey, "true"), ("TripTracking:PublishRealNames", "false"));
        publishingWords = HostWith((WordsKey, "true"), (PublishKey, "false"));
        asInstalled = HostWith();
    }

    /// <summary>
    /// A host over this class's database, file store, signing keys and clock, with the given
    /// settings on top.
    /// </summary>
    private SilexGisApiFactory HostWith(params (string Key, string Value)[] settings)
    {
        var host = new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
        };
        foreach (var (key, value) in settings) host[key] = value;
        return new SilexGisApiFactory(connectionString, host, services =>
        {
            // Workers off: the survey file below is four bytes, and a worker reading it would fail
            // the model and rewrite the stations seeded beside it.
            JobWorkers.RemoveFrom(services);
            services.AddSingleton<TimeProvider>(clock);
        });
    }

    public async ValueTask InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        _ = await AuthHelper.CreateUserAsync(switchedOff, GlobalRoles.Editor, $"pics-own-{suffix}@t.local");
        _ = await AuthHelper.CreateUserAsync(switchedOff, GlobalRoles.Admin, $"pics-adm-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(switchedOff, $"pics-own-{suffix}@t.local");
        curator = await AuthHelper.BearerClientAsync(switchedOff, $"pics-adm-{suffix}@t.local");
        // An account that may read the trips below — they are open to every account — and edit none.
        _ = await AuthHelper.CreateUserAsync(switchedOff, GlobalRoles.Viewer, $"pics-read-{suffix}@t.local");
        reader = await AuthHelper.BearerClientAsync(switchedOff, $"pics-read-{suffix}@t.local");
        visitorOfSwitchedOff = switchedOff.CreateClient();
        visitorOfPublishing = publishing.CreateClient();
        visitorOfUnnamed = publishingUnnamed.CreateClient();
        visitorOfInstallation = asInstalled.CreateClient();

        using var scope = switchedOff.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        asInstalled.Dispose();
        publishingUnnamed.Dispose();
        publishingWords.Dispose();
        publishing.Dispose();
        switchedOff.Dispose();
        try { Directory.Delete(filesRoot, recursive: true); } catch { /* best effort */ }
    }

    /// <summary>
    /// <b>The load-bearing one.</b> A finished trip holds seven photographs on its moments: of one
    /// person, of the party, of somebody later taken off the trip, one nobody put in the gallery,
    /// one whose moment is days before the trip, one on a link that comes to name a guarded cave —
    /// and the trip being followed now holds one too. As installed no route carries any of them;
    /// with the setting on, the replay alone carries exactly the ones every gate lets through, and
    /// the rest of every answer is what it was.
    /// </summary>
    [Fact]
    public async Task Photographs_at_their_moment_are_told_only_where_the_installation_publishes_them_and_only_through_every_gate()
    {
        var cave = await PublishedCaveAsync();
        var then = cave.Then.Trip;
        var people = await PeopleOfAsync(then);
        var (ana, bogdan, leaver) = (people[Ana], people[Bogdan], people[Leaver]);

        var start = Stamp(clock.Now.AddDays(-6));
        var (first, second, third) = (start.AddHours(2), start.AddHours(3), start.AddHours(4));

        var ofAna = await PhotographAsync("of-one");
        var ofTheParty = await PhotographAsync("of-all");
        var unpublished = await PhotographAsync("kept");
        var ofTheLeaver = await PhotographAsync("of-gone");
        var beforeTheTrip = await PhotographAsync("early");
        var entangled = await PhotographAsync("tangled");
        var ofTonight = await PhotographAsync("tonight");
        foreach (var photograph in new[] { ofAna, ofTheParty, ofTheLeaver, beforeTheTrip, entangled, ofTonight })
        {
            await PutInGalleryAsync(photograph.Document);
        }

        await AttachAsync(then,
            new { documentId = ofAna.Document, at = first, caverId = (Guid?)ana, caption = NoteNamingAna },
            new { documentId = ofTheParty.Document, at = first, caverId = (Guid?)null, caption = (string?)null },
            new { documentId = unpublished.Document, at = second, caverId = (Guid?)bogdan, caption = (string?)null },
            new { documentId = ofTheLeaver.Document, at = second, caverId = (Guid?)leaver, caption = (string?)null },
            new { documentId = beforeTheTrip.Document, at = start.AddDays(-3), caverId = (Guid?)ana, caption = (string?)null },
            new { documentId = entangled.Document, at = third, caverId = (Guid?)bogdan, caption = (string?)null });
        // The party still underground has a photograph on a moment as well, which no page of a
        // trip being followed is to carry whichever way the setting stands.
        await AttachAsync(cave.Now.Trip,
            new { documentId = ofTonight.Document, at = Stamp(clock.Now.AddMinutes(-5)), caverId = (Guid?)null, caption = (string?)null });

        await FinishAsync(then, start, start.AddHours(8));

        // ---- an installation that publishes them, before anything is taken back ---------------
        var whole = await ReadAsync(visitorOfPublishing, cave.PastTrip);
        var numberOf = NumbersByLabel(whole);
        PicturesOf(whole).ShouldBe(Expecting(
            (first, null, ofTheParty.File),
            (first, numberOf[Ana], ofAna.File),
            (second, numberOf[Leaver], ofTheLeaver.File),
            (third, numberOf[Bogdan], entangled.File)));

        // Somebody is taken off the trip, and a link comes to name a cave whose position is kept.
        await TakeOffTheTripAsync(then, leaver);
        await AlsoNamingAsync(entangled.Document, await CaveAsync(locationProtected: true));

        // ---- as installed ------------------------------------------------------------------
        var everyPhotograph = new[] { ofAna, ofTheParty, unpublished, ofTheLeaver, beforeTheTrip, entangled, ofTonight };
        var off = new Dictionary<string, Answer>();
        foreach (var route in cave.Routes)
        {
            off[route] = await ReadAsync(visitorOfSwitchedOff, route);
            off[route].Status.ShouldBe(HttpStatusCode.OK, route);
            foreach (var photograph in everyPhotograph)
            {
                ShouldNotHold(off[route].Body, photograph.File, route);
                ShouldNotHold(off[route].Body, photograph.Document, route);
            }
        }

        // Present and empty on the replay, so a page reads "no photographs" and not "an older
        // server"; and not a member of the other three answers at all.
        PicturesOf(off[cave.PastTrip]).ShouldBeEmpty();
        foreach (var route in new[] { cave.Follow, cave.Live, cave.Past })
        {
            Json(off[route]).TryGetProperty("pictures", out _).ShouldBeFalse(route);
        }

        // ---- the same trips, the same instant, an installation that publishes them -----------
        var on = new Dictionary<string, Answer>();
        foreach (var route in cave.Routes)
        {
            on[route] = await ReadAsync(visitorOfPublishing, route);
            on[route].Status.ShouldBe(HttpStatusCode.OK, route);
        }

        // Oldest moment first; the party's before a person's. The one of somebody no longer on the
        // trip stays a picture of its moment and is about nobody; the unpublished one, the one
        // from before the trip and the one whose link names a guarded cave are not there.
        PicturesOf(on[cave.PastTrip]).ShouldBe(Expecting(
            (first, null, ofTheParty.File),
            (first, numberOf[Ana], ofAna.File),
            (second, null, ofTheLeaver.File)));
        foreach (var kept in new[] { unpublished, beforeTheTrip, entangled, ofTonight })
        {
            ShouldNotHold(on[cave.PastTrip].Body, kept.File, "replay");
        }

        // No identifier of a person, of a photograph's document or of anything else about how it
        // was hung; and not the words typed beside it, which named somebody.
        foreach (var route in cave.Routes)
        {
            foreach (var person in new[] { ana, bogdan, leaver }) ShouldNotHold(on[route].Body, person, route);
            foreach (var photograph in everyPhotograph) ShouldNotHold(on[route].Body, photograph.Document, route);
            on[route].Body.ShouldNotContain("Vextral", Case.Insensitive, route);
            on[route].Body.ShouldNotContain("coarda", Case.Insensitive, route);
        }

        // ---- and that is the whole of the difference -----------------------------------------
        // The two lists hand out no signed address: the same bytes on both hosts.
        on[cave.Live].Body.ShouldBe(off[cave.Live].Body);
        on[cave.Past].Body.ShouldBe(off[cave.Past].Body);
        // The followed page signs its survey's address afresh on every read, and so does the
        // replay, which is compared with its one new list left out.
        Comparable(Json(on[cave.Follow]), null).ShouldBe(Comparable(Json(off[cave.Follow]), null));
        Comparable(Json(on[cave.PastTrip]), "pictures").ShouldBe(Comparable(Json(off[cave.PastTrip]), "pictures"));

        // ---- a reader holding the installed answer is not told "nothing changed" -------------
        on[cave.PastTrip].Tag.ShouldNotBe(off[cave.PastTrip].Tag);
        (await ReadAsync(visitorOfSwitchedOff, cave.PastTrip, off[cave.PastTrip].Tag)).Status.ShouldBe(HttpStatusCode.NotModified);
        (await ReadAsync(visitorOfPublishing, cave.PastTrip, off[cave.PastTrip].Tag)).Status.ShouldBe(HttpStatusCode.OK);
        // Where the setting changes nothing it changes no validator.
        foreach (var route in new[] { cave.Follow, cave.Live, cave.Past })
        {
            on[route].Tag.ShouldBe(off[route].Tag, route);
        }

        // ---- the address opens a rendering and never the upload ------------------------------
        var address = Json(on[cave.PastTrip]).GetProperty("pictures")[0].GetProperty("thumbnailUrl").GetString()!;
        address.ShouldStartWith($"/api/v1/files/{ofTheParty.File}/thumbnail?");
        (await visitorOfPublishing.GetAsync(address)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await visitorOfPublishing.GetAsync(ContentInsteadOf(address))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        // No photograph is offered as its upload in the first place. (The survey is, on the same
        // answer and by design: a drawing is only useful as its own bytes.)
        Json(on[cave.PastTrip]).GetProperty("pictures").GetRawText().ShouldNotContain("/content");

        // ---- a photograph taken out of the gallery is taken off the replay --------------------
        await PutInGalleryAsync(ofAna.Document, published: false);
        var after = await ReadAsync(visitorOfPublishing, cave.PastTrip, on[cave.PastTrip].Tag);
        after.Status.ShouldBe(HttpStatusCode.OK);
        PicturesOf(after).Select(p => p.File).ShouldBe([ofTheParty.File, ofTheLeaver.File]);
    }

    /// <summary>
    /// A photograph on a moment that may itself draw a guarded cave is not replayed, though no link of it
    /// names one; the photograph beside it is, and both are once the cave is guarded no more.
    /// </summary>
    [Fact]
    public async Task A_picture_that_may_draw_a_guarded_cave_is_left_out_of_the_replay()
    {
        var cave = await PublishedCaveAsync();
        var then = cave.Then.Trip;
        var start = Stamp(clock.Now.AddDays(-6));
        var (plain, drawing) = (await PhotographAsync("plain"), await PhotographAsync("drawing"));
        foreach (var photograph in new[] { plain, drawing })
        {
            await PutInGalleryAsync(photograph.Document);
        }

        await AttachAsync(then,
            new { documentId = plain.Document, at = start.AddHours(2), caverId = (Guid?)null, caption = (string?)null },
            new { documentId = drawing.Document, at = start.AddHours(3), caverId = (Guid?)null, caption = (string?)null });
        await FinishAsync(then, start, start.AddHours(8));
        PicturesOf(await ReadAsync(visitorOfPublishing, cave.PastTrip)).Select(p => p.File).ShouldBe([plain.File, drawing.File]);

        var guarded = await CaveAsync(locationProtected: true);
        using (var scope = switchedOff.Services.CreateScope())
        {
            await DrawnCaveRows.AddAsync(
                scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), DrawnBy.Publication, drawing.Document, drawing.File, guarded);
        }

        var replay = await ReadAsync(visitorOfPublishing, cave.PastTrip);
        PicturesOf(replay).Select(p => p.File).ShouldBe([plain.File]);
        ShouldNotHold(replay.Body, drawing.File, "replay");

        using (var scope = switchedOff.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<FeatureWriteService>().SetLocationProtectedAsync(guarded, false);
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().SaveChangesAsync();
        }

        PicturesOf(await ReadAsync(visitorOfPublishing, cave.PastTrip)).Count.ShouldBe(2);
    }

    /// <summary>
    /// <b>What an installation that was never told about the setting does.</b> The shipped default
    /// is to carry the photographs: a host given no word about the setting answers a replay byte
    /// for byte as the host told to publish them does, under the same validator, while the host
    /// told to switch it off answers the member there and empty. The text is read in both
    /// positions — an array of objects as installed, <c>"pictures":[]</c> switched off, and the
    /// member absent in neither — and the two positions do not share a validator, so a reader
    /// holding one answer is sent the whole of the other rather than "nothing changed" when an
    /// installation moves the setting either way.
    /// </summary>
    /// </summary>
    [Fact]
    public async Task As_installed_a_replay_carries_its_photographs_and_only_switching_the_setting_off_empties_them()
    {
        var cave = await PublishedCaveAsync();
        var then = cave.Then.Trip;
        var people = await PeopleOfAsync(then);
        var start = Stamp(clock.Now.AddDays(-6));
        var moment = start.AddHours(2);

        var ofAna = await PhotographAsync("as-installed");
        await PutInGalleryAsync(ofAna.Document);
        await AttachAsync(then, new
        {
            documentId = ofAna.Document,
            at = moment,
            caverId = (Guid?)people[Ana],
            caption = (string?)null,
        });
        await FinishAsync(then, start, start.AddHours(8));

        var installed = await ReadAsync(visitorOfInstallation, cave.PastTrip);
        var told = await ReadAsync(visitorOfPublishing, cave.PastTrip);
        var off = await ReadAsync(visitorOfSwitchedOff, cave.PastTrip);

        // Given no word, the host answers what the host told to publish them answers — the same
        // photograph, and the same bytes once the addresses signed afresh are set aside.
        PicturesOf(installed).ShouldBe(Expecting((moment, NumbersByLabel(installed)[Ana], ofAna.File)));
        installed.Body.ShouldContain("\"pictures\":[{", Case.Sensitive);
        Comparable(Json(installed), null).ShouldBe(Comparable(Json(told), null));
        installed.Tag.ShouldBe(told.Tag);

        // Switched off in so many words: the member is there and empty, never absent, and nothing
        // of the photograph or of the link that hung it is anywhere in the answer.
        PicturesOf(off).ShouldBeEmpty();
        off.Body.ShouldContain("\"pictures\":[]", Case.Sensitive);
        ShouldNotHold(off.Body, ofAna.File, "switched off");
        ShouldNotHold(off.Body, ofAna.Document, "switched off");

        // Neither position confirms the other's copy, so nobody is told "nothing changed" across
        // a change of the setting; each still confirms its own.
        off.Tag.ShouldNotBeNull();
        installed.Tag.ShouldNotBe(off.Tag);
        (await ReadAsync(visitorOfInstallation, cave.PastTrip, off.Tag)).Status.ShouldBe(HttpStatusCode.OK);
        (await ReadAsync(visitorOfSwitchedOff, cave.PastTrip, installed.Tag)).Status.ShouldBe(HttpStatusCode.OK);
        (await ReadAsync(visitorOfInstallation, cave.PastTrip, installed.Tag))
            .Status.ShouldBe(HttpStatusCode.NotModified);
        (await ReadAsync(visitorOfSwitchedOff, cave.PastTrip, off.Tag))
            .Status.ShouldBe(HttpStatusCode.NotModified);

        // The three reads that are not a replay carry no photograph whichever way it is set.
        foreach (var route in new[] { cave.Follow, cave.Live, cave.Past })
        {
            var one = await ReadAsync(visitorOfInstallation, route);
            var other = await ReadAsync(visitorOfSwitchedOff, route);
            one.Status.ShouldBe(HttpStatusCode.OK, route);
            ShouldNotHold(one.Body, ofAna.File, route);
            Comparable(Json(one), null).ShouldBe(Comparable(Json(other), null), route);
        }
    }

    /// <summary>
    /// What a report says the party was doing, and what was noted with it, reach a replay only on
    /// an installation that publishes a report's words — and the page of a party still underground
    /// on neither.
    /// </summary>
    [Fact]
    public async Task A_reports_own_words_are_told_only_where_the_installation_publishes_them()
    {
        var cave = await PublishedCaveAsync();
        var then = cave.Then.Trip;
        // Words no title, station or name in this fixture shares, so that finding one in an
        // answer can only mean the report's own text was sent.
        const string doing = "lucru: vextralare";
        const string noted = "Zorvath la baza putului";
        using (var scope = switchedOff.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            foreach (var report in await db.TripPositionEvents.Where(e => e.TripLogId == then || e.TripLogId == cave.Now.Trip).ToListAsync())
            {
                report.Activity = doing;
                report.Note = noted;
            }

            await db.SaveChangesAsync();
        }

        var start = Stamp(clock.Now.AddDays(-6));
        await FinishAsync(then, start, start.AddHours(8));

        // As installed: the members are there and say nothing, and neither text is anywhere.
        var quiet = await ReadAsync(visitorOfSwitchedOff, cave.PastTrip);
        quiet.Status.ShouldBe(HttpStatusCode.OK, quiet.Body);
        var quietFix = Json(quiet).GetProperty("participants").EnumerateArray()
            .SelectMany(p => p.GetProperty("track").EnumerateArray()).ShouldHaveSingleItem();
        quietFix.GetProperty("activity").ValueKind.ShouldBe(JsonValueKind.Null);
        quietFix.GetProperty("note").ValueKind.ShouldBe(JsonValueKind.Null);
        quiet.Body.ShouldNotContain("vextralare");
        quiet.Body.ShouldNotContain("Zorvath");

        // Publishing them: the same fix, with its two texts as they were stored.
        var told = await ReadAsync(publishingWords.CreateClient(), cave.PastTrip);
        told.Status.ShouldBe(HttpStatusCode.OK, told.Body);
        var toldFix = Json(told).GetProperty("participants").EnumerateArray()
            .SelectMany(p => p.GetProperty("track").EnumerateArray()).ShouldHaveSingleItem();
        toldFix.GetProperty("activity").GetString().ShouldBe(doing);
        toldFix.GetProperty("note").GetString().ShouldBe(noted);
        toldFix.GetProperty("stationName").GetString().ShouldBe(quietFix.GetProperty("stationName").GetString());

        // And the party underground now is told as it always was, on either installation: the
        // three other reads carry neither text.
        foreach (var route in new[] { cave.Follow, cave.Live, cave.Past })
        {
            var answer = await ReadAsync(publishingWords.CreateClient(), route);
            answer.Status.ShouldBe(HttpStatusCode.OK, $"{route}: {answer.Body}");
            answer.Body.ShouldNotContain("vextralare", Case.Insensitive, route);
            answer.Body.ShouldNotContain("Zorvath", Case.Insensitive, route);
        }
    }

    /// <summary>
    /// On an installation that publishes these and names nobody, a replay carrying pictures of
    /// people carries no word of anybody's name on any of the four routes — although a note typed
    /// beside one of the pictures names its subject.
    /// </summary>
    [Fact]
    public async Task With_names_switched_off_a_replay_carrying_pictures_of_people_carries_no_word_of_a_name()
    {
        var cave = await PublishedCaveAsync();
        var then = cave.Then.Trip;
        var people = await PeopleOfAsync(then);
        var start = Stamp(clock.Now.AddDays(-6));

        var ofAna = await PhotographAsync("of-one");
        var ofBogdan = await PhotographAsync("of-two");
        await PutInGalleryAsync(ofAna.Document);
        await PutInGalleryAsync(ofBogdan.Document);
        await AttachAsync(then,
            new { documentId = ofAna.Document, at = start.AddHours(2), caverId = (Guid?)people[Ana], caption = NoteNamingAna },
            new { documentId = ofBogdan.Document, at = start.AddHours(3), caverId = (Guid?)people[Bogdan], caption = (string?)$"{Bogdan} la sifon" });
        await FinishAsync(then, start, start.AddHours(8));

        // The same answer on the host that names the party does carry the names, so the search
        // below is one that finds a name when it is there.
        var named = await ReadAsync(visitorOfPublishing, cave.PastTrip);
        named.Body.ShouldContain("Dalthane");
        NumbersByLabel(named).Keys.ShouldBe([Ana, Bogdan, Leaver], ignoreOrder: true);

        foreach (var route in cave.Routes)
        {
            var answer = await ReadAsync(visitorOfUnnamed, route);
            answer.Status.ShouldBe(HttpStatusCode.OK, route);
            foreach (var word in new[] { Ana, Bogdan, Leaver }.SelectMany(name => name.Split(' ')))
            {
                answer.Body.ShouldNotContain(word, Case.Insensitive, route);
            }

            foreach (var person in people.Values) ShouldNotHold(answer.Body, person, route);
        }

        // And the replay that was searched is one that carries both pictures, each about a number.
        var pictures = PicturesOf(await ReadAsync(visitorOfUnnamed, cave.PastTrip));
        pictures.Select(p => p.File).ShouldBe([ofAna.File, ofBogdan.File]);
        pictures.ShouldAllBe(p => p.Ordinal != null);
    }

    /// <summary>
    /// A cave whose position becomes protected after its trips were published has no published
    /// answer at all, so its photographs travel nowhere — on an installation that publishes them,
    /// where a moment earlier the same link told them.
    /// </summary>
    [Fact]
    public async Task A_protected_cave_has_no_published_answer_for_its_photographs_to_travel_in()
    {
        var cave = await PublishedCaveAsync();
        var start = Stamp(clock.Now.AddDays(-6));
        var photograph = await PhotographAsync("of-all");
        await PutInGalleryAsync(photograph.Document);
        await AttachAsync(cave.Then.Trip,
            new { documentId = photograph.Document, at = start.AddHours(2), caverId = (Guid?)null, caption = (string?)null });
        await FinishAsync(cave.Then.Trip, start, start.AddHours(8));

        // Told, while the cave may be published.
        PicturesOf(await ReadAsync(visitorOfPublishing, cave.PastTrip)).Select(p => p.File).ShouldBe([photograph.File]);

        using (var scope = switchedOff.Services.CreateScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<FeatureWriteService>();
            await writer.SetLocationProtectedAsync(cave.Cave, true);
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().SaveChangesAsync();
        }

        foreach (var client in new[] { visitorOfSwitchedOff, visitorOfPublishing })
        {
            foreach (var route in cave.Routes)
            {
                var refused = await ReadAsync(client, route);
                refused.Status.ShouldBe(HttpStatusCode.NotFound, route);
                ShouldNotHold(refused.Body, photograph.File, route);
            }
        }
    }

    /// <summary>
    /// What a published replay shows at a moment, and of whom, is said by somebody who may edit
    /// the trip — by whichever route it is said. An account that can only read the trip can relate
    /// a photograph to one of its moments through the general link route, as anybody may relate
    /// two things they can read; what it cannot do is give that link the shape a replay draws
    /// from, at once or in two steps. The trip's editor can, by the same route with the same body.
    /// </summary>
    [Fact]
    public async Task A_photograph_reaches_the_published_replay_only_through_somebody_who_may_edit_the_trip()
    {
        var cave = await PublishedCaveAsync();
        var then = cave.Then.Trip;
        var ana = (await PeopleOfAsync(then))[Ana];
        var start = Stamp(clock.Now.AddDays(-6));
        var at = start.AddHours(2);

        var smuggled = await PhotographAsync("smuggled");
        var sidelong = await PhotographAsync("sidelong");
        var hung = await PhotographAsync("hung");
        var related = await PhotographAsync("related");
        foreach (var photograph in new[] { smuggled, sidelong, hung, related })
        {
            await PutInGalleryAsync(photograph.Document);
        }

        // A photograph is born private to whoever uploaded it. These two are opened to every
        // account, so that the account below may name them in a link at all — and what it is then
        // refused is the trip's say, not the sight of a picture.
        await OpenToEveryAccountAsync(smuggled.Document);
        await OpenToEveryAccountAsync(sidelong.Document);

        await FinishAsync(then, start, start.AddHours(8));

        long documenting;
        using (var scope = switchedOff.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            documenting = await db.ResLinkRelationTypes.AsNoTracking()
                .Where(r => r.Code == TripMomentPictures.RelationCode).Select(r => r.Id).FirstAsync();
        }

        // ---- somebody who can only read the trip ---------------------------------------------
        // Straight: the trip's moment as what the link is about, a photograph, a person.
        var straight = await reader.PostAsJsonAsync(
            "/api/v1/reslinks/", MomentLink(documenting, then, at, smuggled.Document, ana, aboutTheTrip: true));
        straight.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await straight.Content.ReadAsStringAsync());

        // Roundabout: the same three things with the photograph as what the link is about. That
        // much is this account's to say — which is what makes the refusals around it refusals of
        // a right, and not of an account that may name none of these things.
        var beside = await reader.PostAsJsonAsync(
            "/api/v1/reslinks/", MomentLink(documenting, then, at, sidelong.Document, ana, aboutTheTrip: false));
        beside.StatusCode.ShouldBe(HttpStatusCode.Created, await beside.Content.ReadAsStringAsync());
        var link = JsonDocument.Parse(await beside.Content.ReadAsStringAsync()).RootElement;
        var linkId = link.GetProperty("id").GetGuid();
        var moment = link.GetProperty("members").EnumerateArray()
            .Single(m => m.GetProperty("targetType").GetString() == "tripLog")
            .GetProperty("id").GetGuid();

        // …and then the marker moved onto the trip's moment, by either of the two writes that move it.
        var promoted = await reader.PatchAsJsonAsync(
            $"/api/v1/reslinks/{linkId}/members/{moment}", new { isMain = true, sortOrder = 1, note = (string?)null });
        promoted.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await promoted.Content.ReadAsStringAsync());
        var remade = await reader.PatchAsJsonAsync(
            $"/api/v1/reslinks/{linkId}",
            new { description = (string?)null, relationTypeId = documenting, mainMemberId = moment });
        remade.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await remade.Content.ReadAsStringAsync());

        // ---- somebody who may edit it, by the route built for this and by the general one ------
        await AttachAsync(then,
            new { documentId = hung.Document, at, caverId = (Guid?)ana, caption = (string?)null });
        var general = await owner.PostAsJsonAsync(
            "/api/v1/reslinks/", MomentLink(documenting, then, at.AddHours(1), related.Document, ana, aboutTheTrip: true));
        general.StatusCode.ShouldBe(HttpStatusCode.Created, await general.Content.ReadAsStringAsync());

        // ---- the replay an installation publishes carries the editor's two and neither other ---
        var replay = await ReadAsync(visitorOfPublishing, cave.PastTrip);
        var number = NumbersByLabel(replay)[Ana];
        PicturesOf(replay).ShouldBe(Expecting(
            (at, number, hung.File),
            (at.AddHours(1), number, related.File)));
        ShouldNotHold(replay.Body, smuggled.File, "replay");
        ShouldNotHold(replay.Body, sidelong.File, "replay");
    }

    /// <summary>Widens a photograph's document from its uploader to every signed-in account.</summary>
    private async Task OpenToEveryAccountAsync(Guid documentId)
    {
        var response = await owner.GetAsync($"/api/v1/documents/{documentId}");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        var current = JsonDocument.Parse(body).RootElement;

        var updated = await owner.PutAsJsonAsync($"/api/v1/documents/{documentId}", new
        {
            title = current.GetProperty("title").GetString(),
            documentTypeId = current.GetProperty("documentTypeId").ValueKind == JsonValueKind.Number
                ? current.GetProperty("documentTypeId").GetInt64()
                : (long?)null,
            metadata = (object?)null,
            visibility = "authenticated",
            cavingGroupId = (Guid?)null,
        });
        updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// The body of a link relating a moment of a trip, a photograph and a person, with either the
    /// trip's moment or the photograph as the member the link is about.
    /// </summary>
    private static object MomentLink(
        long relation, Guid trip, DateTimeOffset at, Guid document, Guid caver, bool aboutTheTrip) => new
        {
            relationTypeId = relation,
            description = (string?)null,
            members = new object[]
            {
                new
                {
                    targetType = "tripLog",
                    targetId = trip,
                    isMain = aboutTheTrip,
                    sortOrder = 0,
                    note = (string?)null,
                    anchorKind = "tripMoment",
                    anchor = new { at = at.ToString("O") },
                    anchorFileId = (Guid?)null,
                },
                new
                {
                    targetType = "document",
                    targetId = document,
                    isMain = !aboutTheTrip,
                    sortOrder = 1,
                    note = (string?)null,
                    anchorKind = "whole",
                    anchor = (object?)null,
                    anchorFileId = (Guid?)null,
                },
                new
                {
                    targetType = "caver",
                    targetId = caver,
                    isMain = false,
                    sortOrder = 2,
                    note = (string?)null,
                    anchorKind = "whole",
                    anchor = (object?)null,
                    anchorFileId = (Guid?)null,
                },
            },
        };

    // ---- what a reader sees ------------------------------------------------------------------

    private sealed record Answer(HttpStatusCode Status, string? Tag, string Body);

    private static async Task<Answer> ReadAsync(HttpClient client, string url, string? ifNoneMatch = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (ifNoneMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch).ShouldBeTrue();
        }

        using var response = await client.SendAsync(request);
        return new Answer(
            response.StatusCode, response.Headers.ETag?.ToString(), await response.Content.ReadAsStringAsync());
    }

    private static JsonElement Json(Answer answer) => JsonDocument.Parse(answer.Body).RootElement;

    /// <summary>
    /// The photographs a replay came with, each as its moment, its number in the party and the
    /// file its address opens a rendering of.
    /// </summary>
    private static List<(DateTimeOffset At, int? Ordinal, Guid File)> PicturesOf(Answer answer)
    {
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        var pictures = Json(answer).GetProperty("pictures");
        pictures.ValueKind.ShouldBe(JsonValueKind.Array);
        return [.. pictures.EnumerateArray().Select(picture =>
        {
            // Exactly these four members: no id of the photograph, of its link or of a person.
            picture.EnumerateObject().Select(m => m.Name).ShouldBe(["at", "ordinal", "thumbnailUrl", "caption"]);
            var address = picture.GetProperty("thumbnailUrl").GetString()!;
            address.ShouldStartWith("/api/v1/files/");
            address.ShouldContain("/thumbnail?");
            address.ShouldContain("token=");
            var ordinal = picture.GetProperty("ordinal");
            return (
                picture.GetProperty("at").GetDateTimeOffset(),
                ordinal.ValueKind == JsonValueKind.Null ? (int?)null : ordinal.GetInt32(),
                Guid.Parse(address["/api/v1/files/".Length..address.IndexOf("/thumbnail", StringComparison.Ordinal)]));
        })];
    }

    private static List<(DateTimeOffset At, int? Ordinal, Guid File)> Expecting(
        params (DateTimeOffset At, int? Ordinal, Guid File)[] pictures) => [.. pictures];

    /// <summary>Each person's number in the party, by the name the answer gives them.</summary>
    private static Dictionary<string, int> NumbersByLabel(Answer answer) =>
        Json(answer).GetProperty("participants").EnumerateArray().ToDictionary(
            p => p.GetProperty("label").GetString()!,
            p => p.GetProperty("ordinal").GetInt32());

    /// <summary>An identifier in neither of the two spellings an answer could write it in.</summary>
    private static void ShouldNotHold(string body, Guid id, string where)
    {
        body.ShouldNotContain(id.ToString("D"), Case.Insensitive, where);
        body.ShouldNotContain(id.ToString("N"), Case.Insensitive, where);
    }

    /// <summary>
    /// An answer as text that two reads of one state share: one member of the answer itself left
    /// out when one is named, and every address that is signed afresh on each read replaced by a
    /// mark.
    /// </summary>
    private static string Comparable(JsonElement node, string? withoutAtTheTop) => node.ValueKind switch
    {
        JsonValueKind.Object => "{" + string.Join(",", node.EnumerateObject()
            .Where(m => m.Name != withoutAtTheTop)
            .Select(m => $"\"{m.Name}\":{Comparable(m.Value, null)}")) + "}",
        JsonValueKind.Array => "[" + string.Join(",", node.EnumerateArray().Select(e => Comparable(e, null))) + "]",
        JsonValueKind.String when node.GetString()!.Contains("token=", StringComparison.Ordinal) => "\"signed\"",
        _ => node.GetRawText(),
    };

    /// <summary>The same delivery address aimed at the route that hands over the upload.</summary>
    private static string ContentInsteadOf(string thumbnailUrl)
    {
        var query = thumbnailUrl[(thumbnailUrl.IndexOf('?') + 1)..]
            .Split('&')
            .Single(part => part.StartsWith("token=", StringComparison.Ordinal));
        return thumbnailUrl[..thumbnailUrl.IndexOf('?')].Replace("/thumbnail", "/content") + "?" + query;
    }

    // ---- seeding -----------------------------------------------------------------------------

    /// <summary>An instant with no fraction of a second, so it reads back as it was written.</summary>
    private static DateTimeOffset Stamp(DateTimeOffset value) =>
        new(value.Year, value.Month, value.Day, value.Hour, value.Minute, value.Second, TimeSpan.Zero);

    private sealed record Photograph(Guid Document, Guid File);

    /// <summary>A photograph uploaded the real way, as both of its identities.</summary>
    private async Task<Photograph> PhotographAsync(string label)
    {
        using var image = new MagickImage(MagickColors.SlateGray, 64, 64);
        var content = new ByteArrayContent(image.ToByteArray(MagickFormat.Jpeg));
        content.Headers.ContentType = new("image/jpeg");
        using var form = new MultipartFormDataContent { { content, "file", $"{label}-{Guid.NewGuid():N}.jpg" } };
        var response = await owner.PostAsync("/api/v1/files/?allowDuplicate=true", form);
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        var fileId = JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();

        using var scope = switchedOff.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var file = await db.StoredFiles.AsNoTracking().FirstAsync(f => f.Id == fileId);
        var version = await db.DocumentVersions.AsNoTracking().FirstAsync(v => v.Id == file.DocumentVersionId);
        return new Photograph(version.DocumentId, fileId);
    }

    /// <summary>
    /// Puts a photograph in the installation's public gallery, or takes it out — the act of
    /// publication a published page takes as consent, by the only kind of account allowed it.
    /// </summary>
    private async Task PutInGalleryAsync(Guid documentId, bool published = true)
    {
        var response = await curator.PutAsync(
            $"/api/v1/photos/{documentId}/public?published={(published ? "true" : "false")}", null);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Hangs photographs on moments of a trip through the route a member uses.</summary>
    private async Task AttachAsync(Guid trip, params object[] items)
    {
        var response = await owner.PostAsJsonAsync($"/api/v1/trip-logs/{trip}/tracking/pictures", new { items });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Adds a member naming a feature to the link a photograph hangs by — how a link about a
    /// moment of one trip comes to touch a cave the trip is not about.
    /// </summary>
    private async Task AlsoNamingAsync(Guid documentId, Guid feature)
    {
        using var scope = switchedOff.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var link = await db.ResLinkMembers
            .Where(m => m.EntityType == AttachedEntityType.Document && m.EntityId == documentId)
            .Select(m => m.ResLinkId)
            .SingleAsync();
        db.ResLinkMembers.Add(new ResLinkMember { ResLinkId = link, FeatureId = feature, SortOrder = 50 });
        await db.SaveChangesAsync();
    }

    /// <summary>Takes somebody off a trip's list, leaving everything hung about them where it was.</summary>
    private async Task TakeOffTheTripAsync(Guid trip, Guid caver)
    {
        using var scope = switchedOff.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var rows = await db.TripLogParticipants.Where(p => p.TripLogId == trip && p.CaverId == caver).ToListAsync();
        rows.ShouldNotBeEmpty();
        db.TripLogParticipants.RemoveRange(rows);
        await db.SaveChangesAsync();
    }

    /// <summary>The people of a trip by name.</summary>
    private async Task<Dictionary<string, Guid>> PeopleOfAsync(Guid trip)
    {
        using var scope = switchedOff.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var ids = await db.TripLogParticipants.Where(p => p.TripLogId == trip)
            .Select(p => p.CaverId).Distinct().ToListAsync();
        return await db.Cavers.Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.FullName, c => c.Id);
    }

    /// <summary>
    /// Closes the watch through the API, then writes the trip's hours as they would have been had
    /// it run days ago: when it was started, when it was closed, and every report an hour in.
    /// </summary>
    private async Task FinishAsync(Guid trip, DateTimeOffset armedAt, DateTimeOffset closedAt)
    {
        (await PutConfigAsync(trip, new { state = "closed" })).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var scope = switchedOff.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var tracking = await db.TripTrackings.SingleAsync(t => t.TripLogId == trip);
        tracking.ArmedAt = armedAt;
        tracking.ClosedAt = closedAt;
        foreach (var report in await db.TripPositionEvents.Where(e => e.TripLogId == trip).ToListAsync())
        {
            report.RecordedAt = armedAt.AddHours(1);
        }

        await db.SaveChangesAsync();
    }

    private static string Shares(Guid trip) => $"/api/v1/trip-logs/{trip}/tracking/shares";

    private sealed record Published(Guid Trip, string Token);

    /// <summary>
    /// One cave with a party in it now and a trip of three people that is to be finished, both
    /// published, and the four addresses the first trip's link reads.
    /// </summary>
    private sealed record PublishedCave(Guid Cave, Published Now, Published Then)
    {
        public string Follow => $"/api/v1/public/trips/{Uri.EscapeDataString(Now.Token)}";

        public string Live => $"{Follow}/live";

        public string Past => $"{Follow}/past";

        public string PastTrip => $"{Past}/{Then.Trip}";

        public string[] Routes => [Follow, Live, Past, PastTrip];
    }

    private async Task<PublishedCave> PublishedCaveAsync()
    {
        var cave = await CaveAsync(locationProtected: false);
        var model = await ModelAsync(cave);
        var then = await PublishedTripAsync("Last week", model, Ana, Bogdan, Leaver);
        var now = await PublishedTripAsync("Tonight", model, $"Guest {Guid.NewGuid():N}"[..24]);
        return new PublishedCave(cave, now, then);
    }

    /// <summary>A trip of the named people, armed on the model, the first of them placed, and published.</summary>
    private async Task<Published> PublishedTripAsync(string title, Guid model, params string[] party)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/trip-logs/", new
        {
            title = $"{title} {Guid.NewGuid():N}",
            tripDate = "2026-09-12",
            participants = party.Select(name => new { newCaverName = name }).ToArray(),
            visibility = "authenticated",
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        var trip = JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();

        Guid caver;
        using (var scope = switchedOff.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caver = await db.TripLogParticipants.Where(p => p.TripLogId == trip)
                .OrderBy(p => p.Id).Select(p => p.CaverId).FirstAsync();
        }

        (await PutConfigAsync(trip, new { state = "armed", surveyModelId = model }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.PostAsJsonAsync(
            $"/api/v1/trip-logs/{trip}/tracking/events",
            new { caverIds = new[] { caver }, kind = "atStation", stationName = "cave.upper.2" }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var minted = await owner.PostAsync(Shares(trip), null);
        minted.StatusCode.ShouldBe(HttpStatusCode.Created, await minted.Content.ReadAsStringAsync());
        var link = JsonDocument.Parse(await minted.Content.ReadAsStringAsync()).RootElement;
        return new Published(trip, link.GetProperty("token").GetString()!);
    }

    private async Task<Guid> CaveAsync(bool locationProtected)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Pictures Cave {Guid.NewGuid():N}"[..30],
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
    /// A survey model created the real way — so it has a file, and the answers that draw it hand
    /// out a signed address — then stations seeded straight into the graph tables.
    /// </summary>
    private async Task<Guid> ModelAsync(Guid caveId)
    {
        using var form = new MultipartFormDataContent();
        var bytes = new ByteArrayContent([1, 2, 3, 4]);
        bytes.Headers.ContentType = new("application/octet-stream");
        form.Add(bytes, "file", "trippics.3d");
        var created = await owner.PostAsync($"/api/v1/caves/{caveId}/survey-models", form);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var modelId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var scope = switchedOff.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var model = await db.SurveyModels.SingleAsync(m => m.Id == modelId);
        model.Status = SurveyModelStatus.Ready;
        model.SourceEpsg = 31700;
        db.SurveyStations.AddRange(
            Station(modelId, "cave.ent.0", 350, SurveyStationFlags.Entrance),
            Station(modelId, "cave.upper.2", 300, SurveyStationFlags.Underground));
        await db.SaveChangesAsync();
        return modelId;
    }

    private static SurveyStation Station(Guid modelId, string name, double z, SurveyStationFlags flags) =>
        new()
        {
            SurveyModelId = modelId,
            Name = name,
            SurveyName = name[..name.LastIndexOf('.')],
            Position = new Point(new CoordinateZ(25.5, 45.5, z)) { SRID = 4326 },
            Flags = flags,
        };

    private async Task<HttpResponseMessage> PutConfigAsync(Guid trip, object body)
    {
        var current = await owner.GetAsync($"/api/v1/trip-logs/{trip}/tracking");
        current.StatusCode.ShouldBe(HttpStatusCode.OK, await current.Content.ReadAsStringAsync());
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/trip-logs/{trip}/tracking")
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.TryAddWithoutValidation("If-Match", current.Headers.ETag!.ToString());
        return await owner.SendAsync(request);
    }
}
