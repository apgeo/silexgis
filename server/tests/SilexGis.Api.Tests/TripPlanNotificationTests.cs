// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// What a trip being planned tells the people it concerns, and what it never tells anybody.
/// <para>
/// Every plan here is created private and then opened to exactly the people a test needs, one
/// explicit grant at a time. That is the only fixture that proves anything about who is left out:
/// the group every ordinary account is put in reads past visibility at the widest scope, so an
/// account that "cannot see" a trip while holding that membership proves nothing. Everybody
/// refused here is a plain reader holding nothing, and the person who is told is asserted in the
/// same test as the person who is not.
/// </para>
/// </summary>
public sealed class TripPlanNotificationTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;

    private HttpClient organiser = null!; // Editor; owns the plan, so writes it
    private HttpClient mate = null!;      // Viewer; given the read on the plan and nothing else
    private HttpClient stranger = null!;  // Viewer; given nothing at all
    private HttpClient keeper = null!;    // Editor; owns the caves, and never does the asking
    private HttpClient administrator = null!; // Admin; a full administrator, who can open anything

    private Guid organiserId;
    private Guid mateId;
    private Guid strangerId;
    private Guid keeperId;
    private Guid administratorId;

    private Guid organiserCaver;
    private Guid mateCaver;
    private Guid strangerCaver;

    /// <summary>Somebody in the directory who has never had an account, which is most people.</summary>
    private Guid accountlessCaver;

    private long caveTypeId;

    public TripPlanNotificationTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    public async ValueTask InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];

        organiserId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"tpn-org-{suffix}@t.local");
        mateId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"tpn-mate-{suffix}@t.local");
        strangerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"tpn-str-{suffix}@t.local");
        keeperId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"tpn-keep-{suffix}@t.local");
        administratorId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"tpn-adm-{suffix}@t.local");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            organiserCaver = await CaverOfAsync(db, organiserId);
            mateCaver = await CaverOfAsync(db, mateId);
            strangerCaver = await CaverOfAsync(db, strangerId);
            caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();

            var accountless = new Caver { FullName = $"Ana Accountless {suffix}" };
            db.Cavers.Add(accountless);
            await db.SaveChangesAsync();
            accountlessCaver = accountless.Id;
        }

        organiser = await AuthHelper.BearerClientAsync(factory, $"tpn-org-{suffix}@t.local");
        mate = await AuthHelper.BearerClientAsync(factory, $"tpn-mate-{suffix}@t.local");
        stranger = await AuthHelper.BearerClientAsync(factory, $"tpn-str-{suffix}@t.local");
        keeper = await AuthHelper.BearerClientAsync(factory, $"tpn-keep-{suffix}@t.local");
        administrator = await AuthHelper.BearerClientAsync(factory, $"tpn-adm-{suffix}@t.local");
    }

    /// <summary>
    /// Being asked on a trip is not being given it. Somebody
    /// put on the list of a plan they hold no reading of is told nothing at all — the message
    /// would be useless to them and would still hand them the plan's title and its date, outside
    /// every filter the reading paths apply.
    /// </summary>
    [Fact]
    public async Task Somebody_who_may_not_read_the_plan_is_not_told_they_were_asked_on_it()
    {
        var trip = await CreatePlanAsync("Asked but shut out");
        await ProposeAsync(trip);

        // The reader and the outsider differ in exactly one thing: an entry saying the reader may
        // read this trip. Both are Viewers holding nothing else.
        await GrantReadAsync(trip, mateId);

        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await InviteAsync(organiser, trip, strangerCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);

        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanInvitation)).Count.ShouldBe(1);
        (await NoticesForAsync(strangerId, MessageTemplateCatalog.NotifyTripPlanInvitation)).ShouldBeEmpty();
    }

    /// <summary>
    /// An explicit refusal, not merely the absence of a grant: a reader who could otherwise open
    /// the plan and is denied it by a rule aimed at them is told nothing either, and the same
    /// invitation reaches the reader beside them.
    /// </summary>
    [Fact]
    public async Task A_reader_denied_the_plan_is_not_told_they_were_asked_on_it()
    {
        var trip = await CreatePlanAsync("Asked but denied");
        await ProposeAsync(trip);

        await GrantReadAsync(trip, mateId);
        await GrantReadAsync(trip, strangerId);
        await DenyReadAsync(trip, strangerId);

        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await InviteAsync(organiser, trip, strangerCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);

        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanInvitation)).Count.ShouldBe(1);
        (await NoticesForAsync(strangerId, MessageTemplateCatalog.NotifyTripPlanInvitation)).ShouldBeEmpty();
    }

    /// <summary>
    /// Nobody is told about their own action, and asking again is not asking again: a create route
    /// a client retries must not put a second message in the post.
    /// </summary>
    [Fact]
    public async Task Nobody_is_told_they_asked_themselves_and_asking_twice_sends_once()
    {
        var trip = await CreatePlanAsync("Asked myself");
        await ProposeAsync(trip);
        await GrantReadAsync(trip, mateId);

        // The organiser puts their own name on the list — a thing somebody organising a trip does
        // — and hears nothing about it, because they did it.
        (await InviteAsync(organiser, trip, organiserCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await NoticesForAsync(organiserId, MessageTemplateCatalog.NotifyTripPlanInvitation)).ShouldBeEmpty();

        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanInvitation)).Count.ShouldBe(1);
    }

    /// <summary>
    /// Somebody who answered a trip nobody asked them on already has a row, but has never been
    /// asked. The first asking afterwards is still the first: it sends the invitation, and it tells
    /// whoever can open the trip's cave that the person asked cannot. Asking once more sends neither
    /// again.
    /// </summary>
    [Fact]
    public async Task Asking_somebody_who_already_answered_unasked_sends_the_first_asking_once()
    {
        var caveName = $"Peștera Nechemată {Guid.NewGuid():N}"[..34];
        var caveId = await CreateCaveAsync(caveName, keeper);
        await GrantCaveReadAsync(caveId, organiserId);

        var trip = await CreatePlanAsync("Answered before asked", caveId);
        await ProposeAsync(trip);
        await GrantReadAsync(trip, mateId);
        (await mate.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await mate.PutAsJsonAsync(
                $"/api/v1/trip-logs/{trip}/invitations/{mateCaver}/response",
                new { response = "maybe", note = (string?)null }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanInvitation)).ShouldBeEmpty();
        (await CaveNoticesForAsync(keeperId, caveId)).ShouldBeEmpty();

        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanInvitation)).Count.ShouldBe(1);
        (await CaveNoticesForAsync(keeperId, caveId)).Count.ShouldBe(1);
        (await NoticesForAsync(strangerId, MessageTemplateCatalog.NotifyTripPlanInvitation)).ShouldBeEmpty();
    }

    /// <summary>
    /// Somebody in the directory with no account is asked without error and told nothing: there is
    /// nowhere to tell them. The person beside them who holds an account is told, so the test is
    /// about the account and not about the invitation failing.
    /// </summary>
    [Fact]
    public async Task An_invitee_with_no_account_is_asked_without_error_and_told_nothing()
    {
        var trip = await CreatePlanAsync("Asked without an account");
        await ProposeAsync(trip);
        await GrantReadAsync(trip, mateId);

        (await InviteAsync(organiser, trip, accountlessCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);

        var sent = await NoticesForTemplateAsync(MessageTemplateCatalog.NotifyTripPlanInvitation, trip);
        sent.Select(x => x.RecipientUserId).ShouldBe([mateId]);
    }

    /// <summary>
    /// Each of the three plan notices names the trip it is about, so the inbox draws a link to it
    /// and decides the reader's access again on every read. The reader who is shut out gets no
    /// notice at all, which is the audience rule the target is added beside and does not widen.
    /// </summary>
    [Fact]
    public async Task Every_plan_notice_names_the_trip_and_still_reaches_only_those_who_may_read_it()
    {
        var trip = await CreatePlanAsync("Named in the inbox");
        await ProposeAsync(trip);
        await GrantReadAsync(trip, mateId);
        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await InviteAsync(organiser, trip, strangerCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        await EditAsync(trip, "Named in the inbox, edited");
        await TransitionAsync(trip, "cancelled");

        foreach (var template in new[]
        {
            MessageTemplateCatalog.NotifyTripPlanInvitation,
            MessageTemplateCatalog.NotifyTripPlanChanged,
            MessageTemplateCatalog.NotifyTripPlanCancelled,
        })
        {
            var mine = await NoticesForAsync(mateId, template);
            mine.Count.ShouldBeGreaterThan(0, template);
            foreach (var notice in mine)
            {
                notice.TargetKind.ShouldBe(NotificationTargetKind.TripLog, template);
                notice.TargetId.ShouldBe(trip, template);
            }

            (await NoticesForAsync(strangerId, template)).ShouldBeEmpty(template);
        }
    }

    /// <summary>
    /// A plan people are expecting to go on changes under them, and they are told — but a draft
    /// changing tells nobody, because telling somebody a draft changed would be telling them it
    /// exists, which is the one thing a draft does not do.
    /// </summary>
    [Fact]
    public async Task A_change_reaches_the_people_asked_but_a_draft_changing_reaches_nobody()
    {
        var trip = await CreatePlanAsync("Changed under them");
        await GrantReadAsync(trip, mateId);
        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        // On the same list and holding nothing on the trip, so the silence asserted at the end is
        // the readability filter refusing somebody who is genuinely a candidate, not the absence
        // of a candidate.
        (await InviteAsync(organiser, trip, strangerCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);

        // Still a draft: an edit to it is the author still deciding what it says.
        await EditAsync(trip, "Changed under them, first thought");
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanChanged)).ShouldBeEmpty();

        await ProposeAsync(trip);
        await EditAsync(trip, "Changed under them, floated");
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanChanged)).Count.ShouldBe(1);

        // And the outsider on the same trip's list, who may not read it, hears about none of it.
        (await NoticesForAsync(strangerId, MessageTemplateCatalog.NotifyTripPlanChanged)).ShouldBeEmpty();
    }

    /// <summary>
    /// Moving a plan is changing it, and the move people most need to hear about — a trip they are
    /// expecting on a date being put back — reaches them exactly as an edit to its text does. A
    /// plan leaving the workshop stays silent, because nobody was expecting it yet, and one going
    /// back into the workshop stays silent too.
    /// </summary>
    [Fact]
    public async Task Moving_a_plan_tells_the_people_expecting_it_while_the_workshop_stays_silent()
    {
        var trip = await CreatePlanAsync("Put back the evening before");
        await GrantReadAsync(trip, mateId);
        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        // On the same list and holding nothing on the trip: the outsider is a real candidate the
        // readability filter refuses, not an absent one.
        (await InviteAsync(organiser, trip, strangerCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);

        // Leaving the workshop: the first anybody outside it hears of the plan should not be that
        // it changed.
        await TransitionAsync(trip, "proposed");
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanChanged)).ShouldBeEmpty();

        await TransitionAsync(trip, "planned");
        await TransitionAsync(trip, "confirmed");
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanChanged)).Count.ShouldBe(2);

        // The one this exists for: a confirmed trip put back to a date not yet chosen.
        await TransitionAsync(trip, "delayed");
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanChanged)).Count.ShouldBe(3);

        // And back to the workshop, which nobody is expecting anything from any more.
        await TransitionAsync(trip, "draft");
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanChanged)).Count.ShouldBe(3);

        (await NoticesForAsync(strangerId, MessageTemplateCatalog.NotifyTripPlanChanged)).ShouldBeEmpty();
    }

    /// <summary>
    /// A write that carries back exactly what it was given tells nobody: no column moved, so there
    /// is no change to announce. Saving an untouched form and restoring the version already loaded
    /// both do this, and on a plan with twenty people asked they would otherwise be twenty
    /// messages about nothing — which is how a whole category earns being muted.
    /// </summary>
    [Fact]
    public async Task A_write_that_changes_nothing_tells_nobody()
    {
        var trip = await CreatePlanAsync("Saved without an edit");
        await ProposeAsync(trip);
        await GrantReadAsync(trip, mateId);
        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);

        var body = Body("Saved without an edit, renamed", []);
        await PutAsync(trip, body);
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanChanged)).Count.ShouldBe(1);

        // The very same body again: the title it names is already the title stored.
        await PutAsync(trip, body);
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanChanged)).Count.ShouldBe(1);

        // A real edit beside it, so the silence above is the unchanged write and not a broken path.
        await EditAsync(trip, "Saved with an edit after all");
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanChanged)).Count.ShouldBe(2);
    }

    /// <summary>
    /// A cave named onto a trip after the people were asked is the same pairing arriving in the
    /// other order — a plan floated before its objective is settled — and it reaches somebody who
    /// can grant the cave just as asking somebody onto a trip that already names one does.
    /// </summary>
    [Fact]
    public async Task A_cave_named_after_the_asking_still_tells_somebody_who_can_grant()
    {
        var caveName = $"Peștera Târzie {Guid.NewGuid():N}"[..34];
        var caveId = await CreateCaveAsync(caveName, keeper);
        await GrantCaveReadAsync(caveId, organiserId);

        // No objective yet, so nothing to weigh anybody against when they are asked.
        var trip = await CreatePlanAsync("A plan with no objective yet");
        await ProposeAsync(trip);
        await GrantReadAsync(trip, mateId);
        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await CaveNoticesForAsync(keeperId, caveId)).ShouldBeEmpty();

        (await mate.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await EditAsync(trip, "A plan with an objective after all", caveId);

        var told = await CaveNoticesForAsync(keeperId, caveId);
        told.Count.ShouldBe(1);
        told[0].Placeholders.ShouldContain(caveName);
        // The message is about a grant, so its link lands on the cave's permissions dialog —
        // the page's address for it — and not merely on the cave's page. And it says who the
        // message is about, by account, so the dialog can open about them.
        LinkOf(told[0]).ShouldBe($"/caves/{caveId}?permissions=1&grantTo={mateId}");
        (await CaveNoticesForAsync(mateId, caveId)).ShouldBeEmpty(
            "the person who cannot open the cave is never told its name");

        // Naming the same cave again names nothing new, so nothing is said twice.
        await EditAsync(trip, "A plan whose objective has not moved", caveId);
        (await CaveNoticesForAsync(keeperId, caveId)).Count.ShouldBe(1);
    }

    /// <summary>
    /// A cave reaches a trip through the general link routes as well as through the trip's own
    /// form, and whoever can open it to the people asked is told either way — once for one naming.
    /// </summary>
    [Theory]
    [InlineData("new link")]
    [InlineData("cave added to a link")]
    [InlineData("trip added to a link")]
    [InlineData("link given a trip's meaning")]
    public async Task A_cave_linked_to_a_trip_by_the_general_routes_tells_somebody_who_can_grant(string route)
    {
        var caveName = $"Peștera Legată {Guid.NewGuid():N}"[..34];
        var caveId = await CreateCaveAsync(caveName, keeper);
        await GrantCaveReadAsync(caveId, organiserId);
        var trip = await CreatePlanAsync("A plan given its cave as a link");
        await ProposeAsync(trip);
        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);

        var visited = await RelationIdAsync("trip-visited");
        switch (route)
        {
            case "new link":
                await LinkAsync(visited, TripMember(trip), CaveMember(caveId));
                break;
            case "cave added to a link":
                await AddMemberAsync(await LinkAsync(visited, SoleMember("tripLog", trip)), CaveMember(caveId));
                break;
            case "trip added to a link":
                await AddMemberAsync(await LinkAsync(visited, SoleMember("feature", caveId)), TripMember(trip));
                break;
            default:
                var related = await LinkAsync(
                    await RelationIdAsync("related-to"), SoleMember("tripLog", trip), CaveMember(caveId));
                (await CaveNoticesForAsync(keeperId, caveId)).ShouldBeEmpty(
                    "a link that names no doing of the trip's puts no cave on the trip");
                var main = related.GetProperty("members").EnumerateArray()
                    .Single(m => m.GetProperty("targetType").GetString() != "feature").GetProperty("id").GetGuid();
                var changed = await organiser.PatchAsJsonAsync(
                    $"/api/v1/reslinks/{related.GetProperty("id").GetGuid()}",
                    new { relationTypeId = visited, mainMemberId = main });
                changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
                break;
        }

        var told = (await CaveNoticesForAsync(keeperId, caveId)).ShouldHaveSingleItem();
        told.Placeholders.ShouldContain(caveName);
        LinkOf(told).ShouldBe($"/caves/{caveId}?permissions=1&grantTo={mateId}");
        (await CaveNoticesForAsync(mateId, caveId)).ShouldBeEmpty(
            "the person who cannot open the cave is never told its name");

        // The same cave named on the same trip again, in another role and then on the trip's own
        // form, is not a new pairing.
        await LinkAsync(await RelationIdAsync("trip-surveyed"), TripMember(trip), CaveMember(caveId));
        await EditAsync(trip, "A plan given its cave as a link, saved", caveId);
        (await CaveNoticesForAsync(keeperId, caveId)).Count.ShouldBe(1);
    }

    /// <summary>
    /// Changing anything else about a link already naming a trip's cave names nothing new.
    /// </summary>
    [Fact]
    public async Task A_link_reworded_after_it_named_the_cave_says_nothing_twice()
    {
        var caveId = await CreateCaveAsync($"Peștera Rescrisă {Guid.NewGuid():N}"[..34], keeper);
        await GrantCaveReadAsync(caveId, organiserId);
        var trip = await CreatePlanAsync("A plan whose link is reworded");
        await ProposeAsync(trip);
        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        var visited = await RelationIdAsync("trip-visited");
        var link = (await LinkAsync(visited, TripMember(trip), CaveMember(caveId))).GetProperty("id").GetGuid();

        (await organiser.PatchAsJsonAsync($"/api/v1/reslinks/{link}", new { description = "Again.", relationTypeId = visited }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await organiser.PatchAsJsonAsync(
                $"/api/v1/reslinks/{link}",
                new { description = "Again.", relationTypeId = await RelationIdAsync("trip-surveyed") }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        (await CaveNoticesForAsync(keeperId, caveId)).Count.ShouldBe(1);
    }

    private async Task<long> RelationIdAsync(string code)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>()
            .ResLinkRelationTypes.Where(r => r.Code == code).Select(r => r.Id).SingleAsync();
    }

    private static object TripMember(Guid tripId) =>
        new { targetType = "tripLog", targetId = tripId, isMain = true, anchorKind = "whole", sortOrder = 0 };

    private static object CaveMember(Guid caveId) => SoleMember("feature", caveId, 1);

    private static object SoleMember(string targetType, Guid targetId, int sortOrder = 0) =>
        new { targetType, targetId, isMain = false, anchorKind = "whole", sortOrder };

    private async Task<JsonElement> LinkAsync(long relationTypeId, params object[] members)
    {
        var response = await organiser.PostAsJsonAsync("/api/v1/reslinks", new { relationTypeId, members });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement;
    }

    private async Task AddMemberAsync(JsonElement link, object member)
    {
        var response = await organiser.PostAsJsonAsync(
            $"/api/v1/reslinks/{link.GetProperty("id").GetGuid()}/members", member);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Calling a trip off tells the people expecting to go on it, while entering the cancelled
    /// state still announces nothing by itself — the two are different questions and the codebase
    /// keeps them apart. The notice is the cancel path's own, sent deliberately.
    /// </summary>
    [Fact]
    public async Task Calling_a_trip_off_tells_its_people_while_the_state_itself_still_announces_nothing()
    {
        var trip = await CreatePlanAsync("Called off");
        await ProposeAsync(trip);
        await GrantReadAsync(trip, mateId);
        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await InviteAsync(organiser, trip, strangerCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);

        await TransitionAsync(trip, "cancelled");

        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanCancelled)).Count.ShouldBe(1);
        (await NoticesForAsync(strangerId, MessageTemplateCatalog.NotifyTripPlanCancelled)).ShouldBeEmpty();

        // The state-entry notice stays silent, which is what the untouched suppression rule says:
        // a cancelled trip does not announce the roster's existence to it.
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripParticipation)).ShouldBeEmpty();
    }

    /// <summary>
    /// Calling off a draft tells nobody: the notice would be the first anybody heard of the trip.
    /// The same person on the same list is told when the trip they were expecting is called off,
    /// so the silence is the draft's and not the notifier being broken.
    /// </summary>
    [Fact]
    public async Task Calling_off_a_draft_tells_nobody()
    {
        var draft = await CreatePlanAsync("Called off from the workshop");
        await GrantReadAsync(draft, mateId);
        (await InviteAsync(organiser, draft, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        await TransitionAsync(draft, "cancelled");
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanCancelled)).ShouldBeEmpty();

        var floated = await CreatePlanAsync("Called off after being floated");
        await ProposeAsync(floated);
        await GrantReadAsync(floated, mateId);
        (await InviteAsync(organiser, floated, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        await TransitionAsync(floated, "cancelled");
        (await NoticesForAsync(mateId, MessageTemplateCatalog.NotifyTripPlanCancelled)).Count.ShouldBe(1);
    }

    /// <summary>
    /// No message a plan sends names a cave, by name or by id.
    /// The recipient here may read the trip and may not read the cave it is about, so a body that
    /// carried either would be the back door around cave visibility that an invitation must not
    /// become. Asserted against the stored message rather than against the template, so that a
    /// placeholder added later fails this test rather than shipping.
    /// </summary>
    [Fact]
    public async Task No_message_a_plan_sends_names_the_cave_it_is_about()
    {
        var caveName = $"Peștera Secretă {Guid.NewGuid():N}"[..34];
        var caveId = await CreateCaveAsync(caveName);

        var trip = await CreatePlanAsync("Somewhere in particular", caveId);
        await ProposeAsync(trip);
        await GrantReadAsync(trip, mateId);

        // The reader holds the trip and nothing on the cave, which is exactly the person the rule
        // exists for. Their reading of the trip is asserted so the test cannot pass by the trip
        // being unreadable too.
        (await mate.GetAsync($"/api/v1/trip-logs/{trip}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await mate.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        await EditAsync(trip, "Somewhere in particular, moved", caveId);
        await TransitionAsync(trip, "cancelled");

        var sent = await NoticesForAsync(mateId);
        sent.Count.ShouldBe(3, "asked, changed, called off");
        foreach (var notice in sent)
        {
            notice.Placeholders.ShouldNotContain(caveName, Case.Insensitive, notice.TemplateKey);
            notice.Placeholders.ShouldNotContain(caveId.ToString(), Case.Insensitive, notice.TemplateKey);
        }
    }

    /// <summary>
    /// Being asked on a trip grants nothing, so somebody who can grant is told instead. The cave's
    /// owner is that somebody: owning a row confers every action on it, including the right to
    /// change who else may read it.
    /// <para>
    /// The person asked is a plain reader holding one explicit grant on the trip and nothing at
    /// all on the cave, and both halves are asserted here — that the owner was told, and that the
    /// person the message is about was not, because a notice naming a cave to somebody shut out of
    /// it would be the disclosure this whole path exists to avoid.
    /// </para>
    /// </summary>
    [Fact]
    public async Task The_cave_s_owner_is_told_when_somebody_asked_cannot_open_it()
    {
        var caveName = $"Peștera Păzită {Guid.NewGuid():N}"[..34];
        var caveId = await CreateCaveAsync(caveName, keeper);
        await GrantCaveReadAsync(caveId, organiserId);

        var trip = await CreatePlanAsync("A trip to somewhere shut", caveId);
        await ProposeAsync(trip);
        await GrantReadAsync(trip, mateId);

        // The two readings the test turns on, asserted rather than assumed.
        (await keeper.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await mate.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);

        var told = await CaveNoticesForAsync(keeperId, caveId);
        told.Count.ShouldBe(1);
        told[0].Category.ShouldBe(NotificationCategory.TripPlanning);
        told[0].Placeholders.ShouldContain(caveName);

        (await CaveNoticesForAsync(mateId, caveId)).ShouldBeEmpty(
            "the person who cannot open the cave is never told its name");
    }

    /// <summary>
    /// A full administrator is told too, because membership of that group is itself the grant and
    /// therefore reaches every row without an entry anywhere. It is also the audience that makes
    /// the notice worth sending at all when the owner is the one doing the asking.
    /// </summary>
    [Fact]
    public async Task A_full_administrator_is_told_as_well()
    {
        var caveName = $"Peștera Adm {Guid.NewGuid():N}"[..30];
        var caveId = await CreateCaveAsync(caveName, keeper);
        await GrantCaveReadAsync(caveId, organiserId);

        var trip = await CreatePlanAsync("A trip an administrator hears about", caveId);
        await ProposeAsync(trip);

        (await InviteAsync(organiser, trip, strangerCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);

        (await CaveNoticesForAsync(administratorId, caveId)).Count.ShouldBe(1);
        (await CaveNoticesForAsync(strangerId, caveId)).ShouldBeEmpty(
            "the person who cannot open the cave is never told its name");
    }

    /// <summary>
    /// Nothing is sent when the person asked can already open the cave: there is nothing for
    /// anybody to grant, and a message asking for a grant nobody needs trains its readers to
    /// ignore the ones that matter. The same asking on the same trip of somebody who genuinely
    /// cannot open it does send, so the silence here is the rule and not a broken path.
    /// </summary>
    [Fact]
    public async Task Nobody_is_told_when_the_person_asked_can_already_open_the_cave()
    {
        var caveName = $"Peștera Deschisă {Guid.NewGuid():N}"[..34];
        var caveId = await CreateCaveAsync(caveName, keeper);
        await GrantCaveReadAsync(caveId, organiserId);
        await GrantCaveReadAsync(caveId, mateId);

        var trip = await CreatePlanAsync("A trip one of them can already reach", caveId);
        await ProposeAsync(trip);

        (await mate.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await stranger.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await CaveNoticesForAsync(keeperId, caveId)).ShouldBeEmpty(
            "nothing needs granting to somebody who can already open it");

        (await InviteAsync(organiser, trip, strangerCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await CaveNoticesForAsync(keeperId, caveId)).Count.ShouldBe(1);
    }

    /// <summary>
    /// The notice names a cave, so it obeys the same rule every message about a protected row
    /// obeys: it goes only to somebody whose own access opens that row, decided freshly for each
    /// of them. An owner locked out of their own cave by an explicit refusal is told nothing —
    /// while the full administrator, who is the recovery path out of exactly that state, still is.
    /// A notifier that disclosed a cave in the course of protecting it would be worse than one
    /// that sent nothing at all.
    /// </summary>
    [Fact]
    public async Task Nobody_is_told_about_a_cave_they_cannot_read_themselves()
    {
        var caveName = $"Peștera Interzisă {Guid.NewGuid():N}"[..34];
        var caveId = await CreateCaveAsync(caveName, keeper);
        await GrantCaveReadAsync(caveId, organiserId);
        // A refusal written straight onto the cave: it beats owning it, which is the one way an
        // owner can genuinely be shut out of their own row.
        await DenyCaveReadAsync(caveId, keeperId);

        var trip = await CreatePlanAsync("A trip its own keeper cannot follow", caveId);
        await ProposeAsync(trip);

        (await keeper.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await administrator.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await InviteAsync(organiser, trip, strangerCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);

        (await CaveNoticesForAsync(keeperId, caveId)).ShouldBeEmpty(
            "the owner cannot read this cave, so nothing may name it to them");
        (await CaveNoticesForAsync(administratorId, caveId)).Count.ShouldBe(1);
    }

    /// <summary>
    /// The link in the message says who the message is about, by account. Whoever is told that
    /// a person cannot open a cave is being asked to do one thing — open it to that person —
    /// and a link that led only to the cave's permissions would leave them to find the person
    /// by hand among everybody the installation knows. Two people shut out of the same cave are
    /// two messages, and each carries its own person: a link naming the other one would draft
    /// a rule for somebody the message never mentioned.
    /// </summary>
    [Fact]
    public async Task The_link_names_the_account_each_message_is_about()
    {
        var caveName = $"Peștera Numită {Guid.NewGuid():N}"[..34];
        var caveId = await CreateCaveAsync(caveName, keeper);
        await GrantCaveReadAsync(caveId, organiserId);

        var trip = await CreatePlanAsync("A trip two people cannot follow", caveId);
        await ProposeAsync(trip);

        (await mate.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await InviteAsync(organiser, trip, strangerCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);

        // In the order the two were asked, which is the order the messages were written in.
        (await CaveNoticesForAsync(keeperId, caveId)).Select(LinkOf).ShouldBe(
            [
                $"/caves/{caveId}?permissions=1&grantTo={mateId}",
                $"/caves/{caveId}?permissions=1&grantTo={strangerId}",
            ]);
    }

    /// <summary>
    /// Somebody asked who holds no account can be granted nothing: a rule names an account or a
    /// club, and they are neither. So no message is written about them at all, on either edge —
    /// rather than one whose link would open a dialog about nobody. The person asked beside them
    /// who does hold an account is the subject of exactly one message each time, so the silence
    /// is about the account and not about a path that has stopped sending.
    /// </summary>
    [Fact]
    public async Task Somebody_asked_who_holds_no_account_is_the_subject_of_no_message_and_no_link()
    {
        var caveId = await CreateCaveAsync($"Peștera Fără Cont {Guid.NewGuid():N}"[..34], keeper);
        await GrantCaveReadAsync(caveId, organiserId);

        // The first edge: asked onto a trip that already names the cave.
        var trip = await CreatePlanAsync("A trip with somebody who never signs in", caveId);
        await ProposeAsync(trip);

        (await InviteAsync(organiser, trip, accountlessCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await CaveNoticesForAsync(keeperId, caveId)).ShouldBeEmpty(
            "there is no account to open the cave to, so there is nothing to ask of its owner");
        (await CaveNoticesForAsync(administratorId, caveId)).ShouldBeEmpty();

        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        LinkOf((await CaveNoticesForAsync(keeperId, caveId)).ShouldHaveSingleItem())
            .ShouldBe($"/caves/{caveId}?permissions=1&grantTo={mateId}");

        // The second edge: a cave named onto the trip after both were asked. Everybody already
        // on the list is weighed against it, and the one without an account is again nobody.
        var laterId = await CreateCaveAsync($"Peștera Ulterioară {Guid.NewGuid():N}"[..34], keeper);
        await GrantCaveReadAsync(laterId, organiserId);
        await EditAsync(trip, "A trip that gained a second cave", caveId, laterId);

        LinkOf((await CaveNoticesForAsync(keeperId, laterId)).ShouldHaveSingleItem())
            .ShouldBe($"/caves/{laterId}?permissions=1&grantTo={mateId}");
    }

    /// <summary>
    /// The message is a line in its reader's inbox before it is a letter in anybody's mailbox —
    /// an installation need not send mail at all — so the line has to be the quick way too.
    /// <para>
    /// Where an inbox line points is never the path its producer stored: it is worked out
    /// again when the line is read, from what the message is about, after the reader's access
    /// to that has been decided afresh. So two things are asserted, and they are one rule. The
    /// line leads to the cave's permissions dialog about the person who was asked, built from
    /// the cave the check was made against. And once its reader can no longer open that cave,
    /// the same line carries neither the cave's name nor any way to it — while still being
    /// there, because that something happened is not the secret.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Read_in_the_inbox_the_message_leads_to_the_dialog_about_that_person_until_its_reader_loses_the_cave()
    {
        var caveName = $"Peștera Citită {Guid.NewGuid():N}"[..34];
        var caveId = await CreateCaveAsync(caveName, keeper);
        await GrantCaveReadAsync(caveId, organiserId);

        var trip = await CreatePlanAsync("A trip its keeper reads about", caveId);
        await ProposeAsync(trip);
        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);

        // What was stored names the cave as its subject, which is what makes the rest possible:
        // a message that named nothing could never be checked against anything.
        var stored = (await CaveNoticesForAsync(keeperId, caveId)).ShouldHaveSingleItem();
        stored.TargetKind.ShouldBe(NotificationTargetKind.Feature);
        stored.TargetId.ShouldBe(caveId);

        var line = await InboxLineAsync(keeper, stored.Id);
        line.GetProperty("targetWithheld").GetBoolean().ShouldBeFalse();
        line.GetProperty("title").GetString()!.ShouldContain(caveName);
        line.GetProperty("url").GetString()
            .ShouldBe($"/caves/{caveId}?permissions=1&grantTo={mateId}");

        // A refusal written straight onto the cave: it beats owning it, which is the one way an
        // owner can genuinely stop being able to read their own row.
        await DenyCaveReadAsync(caveId, keeperId);
        (await keeper.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var response = await keeper.GetAsync($"/api/v1/notifications/{stored.Id}");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        var after = JsonDocument.Parse(payload).RootElement;
        after.GetProperty("targetWithheld").GetBoolean().ShouldBeTrue();
        after.GetProperty("title").ValueKind.ShouldBe(JsonValueKind.Null);
        after.GetProperty("url").ValueKind.ShouldBe(JsonValueKind.Null);
        // Asserted on what was actually sent rather than on two fields of it: neither the name,
        // nor the cave, nor the person the message was about travels in any other member.
        payload.ShouldNotContain(caveName);
        payload.ShouldNotContain(caveId.ToString());
        payload.ShouldNotContain(mateId.ToString());
    }

    // ---- fixture ----

    /// <summary>
    /// Somebody taken off the list is not going, so a cave named onto the trip afterwards is
    /// nothing anybody has to open to them. The person still on the list is weighed as before,
    /// which is what shows the silence about the other to be the rule.
    /// </summary>
    [Fact]
    public async Task A_cave_named_after_somebody_was_taken_off_the_list_is_not_weighed_against_them()
    {
        var caveName = $"Peștera Retrasă {Guid.NewGuid():N}"[..34];
        var caveId = await CreateCaveAsync(caveName, keeper);
        await GrantCaveReadAsync(caveId, organiserId);

        const string title = "A trip one of them was taken off";
        var trip = await CreatePlanAsync(title);
        await ProposeAsync(trip);
        (await InviteAsync(organiser, trip, mateCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await InviteAsync(organiser, trip, strangerCaver)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await organiser.DeleteAsync($"/api/v1/trip-logs/{trip}/invitations/{mateCaver}"))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await EditAsync(trip, title, caveId);

        (await CaveNoticesForAsync(keeperId, caveId)).Select(LinkOf).ShouldBe(
            [$"/caves/{caveId}?permissions=1&grantTo={strangerId}"]);
    }

    private async Task<Guid> CreatePlanAsync(string title, params Guid[] caveIds)
    {
        var response = await organiser.PostAsJsonAsync("/api/v1/trip-logs/", Body(title, caveIds));
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    private Task EditAsync(Guid tripId, string title, params Guid[] caveIds) =>
        PutAsync(tripId, Body(title, caveIds));

    /// <summary>
    /// Writes a body the caller holds, so the same one can be sent twice — which is what a form
    /// saved untouched and a version restored onto itself both do.
    /// </summary>
    private async Task PutAsync(Guid tripId, object body)
    {
        var response = await organiser.PutWithIfMatchAsync($"/api/v1/trip-logs/{tripId}", body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private object Body(string title, Guid[] caveIds) => new
    {
        title = $"{title} {Guid.NewGuid():N}"[..40],
        tripDate = "2026-09-12",
        caveIds,
        participants = Array.Empty<object>(),
        visibility = "private",
    };

    private Task ProposeAsync(Guid tripId) => TransitionAsync(tripId, "proposed");

    private async Task TransitionAsync(Guid tripId, string state)
    {
        var response = await organiser.PostWithIfMatchAsync(
            $"/api/v1/trip-logs/{tripId}/state", new { state });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private async Task<Guid> CreateCaveAsync(string name, HttpClient? owner = null)
    {
        var response = await (owner ?? organiser).PostAsJsonAsync("/api/v1/caves", new
        {
            name,
            caveTypeId,
            visibility = "private",
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> InviteAsync(HttpClient client, Guid tripId, Guid caverId) =>
        client.PostAsJsonAsync($"/api/v1/trip-logs/{tripId}/invitations/", new { caverId });

    private static async Task<Guid> CaverOfAsync(SilexGisDbContext db, Guid userId) =>
        (await db.Cavers.FirstAsync(c => c.UserId == userId)).Id;

    private async Task GrantReadAsync(Guid tripId, Guid userId) =>
        await WriteEntryAsync(tripId, userId, AccessEffect.Allow);

    private async Task DenyReadAsync(Guid tripId, Guid userId) =>
        await WriteEntryAsync(tripId, userId, AccessEffect.Deny);

    private async Task WriteEntryAsync(Guid tripId, Guid userId, AccessEffect effect)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = userId,
            Effect = effect,
            Domain = AccessDomain.TripLogs,
            Actions = AccessAction.Read,
            ScopeKind = AccessScopeKind.Object,
            // Non-feature domains anchor object scope in ScopeId; ScopeFeatureId is reserved for
            // the feature-domain foreign key.
            ScopeId = tripId,
        });
        await db.SaveChangesAsync();
    }

    private async Task<List<Notification>> NoticesForAsync(Guid userId, string? templateKey = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var query = db.Notifications.AsNoTracking().Where(x => x.RecipientUserId == userId);
        if (templateKey is not null)
        {
            query = query.Where(x => x.TemplateKey == templateKey);
        }

        return await query.OrderBy(x => x.Id).ToListAsync();
    }

    private async Task GrantCaveReadAsync(Guid caveId, Guid userId) =>
        await WriteCaveEntryAsync(caveId, userId, AccessEffect.Allow);

    private async Task DenyCaveReadAsync(Guid caveId, Guid userId) =>
        await WriteCaveEntryAsync(caveId, userId, AccessEffect.Deny);

    private async Task WriteCaveEntryAsync(Guid caveId, Guid userId, AccessEffect effect)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = userId,
            Effect = effect,
            Domain = AccessDomain.Features,
            Actions = AccessAction.Read,
            ScopeKind = AccessScopeKind.Object,
            // The feature domain anchors object scope in its own foreign key, not in the generic
            // scope id every other domain uses.
            ScopeFeatureId = caveId,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// The messages one person was sent about one cave. Narrowed in memory on the stored
    /// placeholders, which are jsonb and have no text-matching operator, and on the cave's id
    /// rather than the trip's — this is the one message about a trip that never names it.
    /// </summary>
    private async Task<List<Notification>> CaveNoticesForAsync(Guid userId, Guid caveId)
    {
        var sent = await NoticesForAsync(userId, MessageTemplateCatalog.NotifyTripInviteeCannotOpenCave);
        return [.. sent.Where(x => x.Placeholders.Contains(caveId.ToString(), StringComparison.Ordinal))];
    }

    /// <summary>
    /// Where a stored message points, read out of what its producer recorded rather than
    /// matched in the raw text: the stored form is free to escape an ampersand, and a link is
    /// right as a whole or not at all.
    /// </summary>
    private static string LinkOf(Notification notice) =>
        JsonDocument.Parse(notice.Placeholders).RootElement.GetProperty("url").GetString()!;

    /// <summary>One line of somebody's own inbox, as the application shows it to them.</summary>
    private static async Task<JsonElement> InboxLineAsync(HttpClient reader, long id)
    {
        var response = await reader.GetAsync($"/api/v1/notifications/{id}");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return JsonDocument.Parse(payload).RootElement;
    }

    private async Task<List<Notification>> NoticesForTemplateAsync(string templateKey, Guid tripId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        // Narrowed in memory rather than in the query: the stored placeholders are jsonb, which
        // has no text-matching operator, and the set here is one test's own messages.
        var sent = await db.Notifications.AsNoTracking()
            .Where(x => x.TemplateKey == templateKey)
            .OrderBy(x => x.Id)
            .ToListAsync();
        return [.. sent.Where(x => x.Placeholders.Contains(tripId.ToString(), StringComparison.Ordinal))];
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        organiser?.Dispose();
        mate?.Dispose();
        stranger?.Dispose();
        keeper?.Dispose();
        administrator?.Dispose();
        factory.Dispose();
    }
}
