// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Features.Permissions;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// Sharing a camp reaching the trips it gathered. Four things are driven here because each of
/// them is a way the obvious implementation goes wrong: the writer adds rather than replaces,
/// so a trip's own rules survive; every row still passes the no-amplification bound against its
/// own trip's facts; a trip the organiser may not administer is skipped without refusing the
/// others, and is named in the answer only where the organiser may read it; and exact location
/// is refused rather than dropped.
/// </summary>
/// <remarks>
/// Driven through the writer rather than a route: the rules are what this proves, and they hold
/// whatever surface eventually calls them.
/// </remarks>
public sealed class ExpeditionSharingCascadeTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;

    private HttpClient organiser = null!;
    private Guid organiserId;

    // Owns a trip the organiser did not write. An Editor so they can create one at all; what
    // makes them a stranger here is ownership, since the seeded Editors ruleset carries no
    // right to administer anybody's rules.
    private HttpClient stranger = null!;
    private Guid strangerId;

    // The person being shared with: a plain reader, holding nothing anywhere.
    private HttpClient reader = null!;
    private Guid readerId;

    public ExpeditionSharingCascadeTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    public async ValueTask InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        organiserId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"xc-org-{suffix}@t.local");
        strangerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"xc-str-{suffix}@t.local");
        readerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"xc-rdr-{suffix}@t.local");
        organiser = await AuthHelper.BearerClientAsync(factory, $"xc-org-{suffix}@t.local");
        stranger = await AuthHelper.BearerClientAsync(factory, $"xc-str-{suffix}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"xc-rdr-{suffix}@t.local");
    }

    [Fact]
    public async Task Exact_location_is_refused_at_the_request_and_again_at_the_writer()
    {
        var reading = new ExpeditionShareEntryWrite(
            AccessSubjectKind.User, readerId, AccessEffect.Allow, AccessAction.Read);
        var alsoExactLocation = reading with
        {
            Actions = AccessAction.Read | AccessAction.ViewExactLocation,
        };

        var validator = new ExpeditionShareRequestValidator();

        var refused = validator.Validate(new ExpeditionShareRequest([alsoExactLocation]));
        refused.IsValid.ShouldBeFalse();
        refused.Errors.Select(e => e.ErrorCode)
            .ShouldContain(AccessCascadeRules.ExactLocationRefusedCode);

        // The positive half: the same rule without that one flag is a perfectly ordinary ask.
        validator.Validate(new ExpeditionShareRequest([reading])).IsValid.ShouldBeTrue();

        // And again where the rows are built, so a caller written later that reaches the writer
        // by some other road is refused too rather than quietly writing what the route refuses.
        var camp = await CreateCampAsync();
        var trip = await CreateTripAsync(organiser, "Camp trip with a cave in it");
        await JoinAsync(camp, trip);

        var writerRefusal = await CascadeAsync(camp, organiserId, alsoExactLocation);
        writerRefusal.Problem.ShouldNotBeNull();
        writerRefusal.Problem!.StatusCode.ShouldBe((int)HttpStatusCode.BadRequest);
        CodeOf(writerRefusal).ShouldBe(AccessCascadeRules.ExactLocationRefusedCode);
        (await RulesOnAsync(trip)).ShouldBeEmpty();

        var allowed = await CascadeAsync(camp, organiserId, reading);
        allowed.Problem.ShouldBeNull();
        (await RulesOnAsync(trip)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_trips_own_rules_survive_a_camps_sharing_and_a_second_application_adds_nothing()
    {
        var camp = await CreateCampAsync();
        var trip = await CreateTripAsync(organiser, "A trip with rules of its own");
        await JoinAsync(camp, trip);

        // Authored by hand on the trip's own permissions tab, through the route that owns that
        // surface — the full-replace writer whose reach is exactly what this test is about.
        var authored = await organiser.PutAsJsonAsync($"/api/v1/objects/tripLog/{trip}/access", new
        {
            entries = new[]
            {
                new
                {
                    subjectKind = "user",
                    subjectId = readerId,
                    effect = "allow",
                    actions = "Read",
                    scopeKind = "object",
                },
            },
        });
        authored.StatusCode.ShouldBe(HttpStatusCode.OK, await authored.Content.ReadAsStringAsync());

        var shared = await CascadeAsync(camp, organiserId, new ExpeditionShareEntryWrite(
            AccessSubjectKind.User, strangerId, AccessEffect.Allow, AccessAction.Read));
        shared.Problem.ShouldBeNull();
        shared.Written.ShouldBe(1);

        var rules = await RulesOnAsync(trip);
        rules.Count.ShouldBe(2, "the camp's rule is added beside the trip's own, never instead of it");
        rules.Single(r => r.SubjectId == readerId).GrantedViaExpeditionId
            .ShouldBeNull("a rule somebody wrote by hand is nobody's cascade");
        rules.Single(r => r.SubjectId == strangerId).GrantedViaExpeditionId
            .ShouldBe(camp, "the camp's own rows carry the marker that lets it find them again");

        // Applied twice — the shape a re-apply takes — writes one rule, not two.
        var again = await CascadeAsync(camp, organiserId, new ExpeditionShareEntryWrite(
            AccessSubjectKind.User, strangerId, AccessEffect.Allow, AccessAction.Read));
        again.Problem.ShouldBeNull();
        again.Written.ShouldBe(0);
        again.Unchanged.ShouldBe(1);
        (await RulesOnAsync(trip)).Count.ShouldBe(2);
    }

    /// <summary>
    /// Inverted from the day one refusing trip refused the whole act. The two bounds on a trip
    /// have not moved; what moved is that a trip answers only for itself.
    /// </summary>
    [Fact]
    public async Task A_member_trip_the_organiser_may_not_administer_is_skipped_and_the_others_are_shared()
    {
        var camp = await CreateCampAsync();
        var mine = await CreateTripAsync(organiser, "The organiser's own trip");
        const string TheirTitle = "Somebody else's trip entirely";
        var theirs = await CreateTripAsync(stranger, TheirTitle);
        await JoinAsync(camp, mine);
        await JoinAsync(camp, theirs);

        var applied = await CascadeAsync(camp, organiserId, new ExpeditionShareEntryWrite(
            AccessSubjectKind.User, readerId, AccessEffect.Allow, AccessAction.Read));

        // Not a refusal any more: the trip that accepts the rule has it.
        applied.Problem.ShouldBeNull();
        applied.Trips.ShouldBe(2);
        applied.Shared.ShouldBe(1);
        applied.Written.ShouldBe(1);
        (await RulesOnAsync(mine)).Count.ShouldBe(1);

        // And the one nobody gave them authority over has nothing: skipping is not sharing less
        // carefully, it is not sharing.
        (await RulesOnAsync(theirs)).ShouldBeEmpty();

        // Named, because the organiser may read it — an Editor reads every trip — and told why,
        // which is whose consent is missing.
        var skipped = applied.Skipped.ShouldHaveSingleItem();
        skipped.TripId.ShouldBe(theirs);
        skipped.Title.ShouldBe(TheirTitle);
        skipped.Reason.ShouldBe(CascadeSkipReason.NotAdministered);
        applied.SkippedNotNamed.ShouldBe(0);

        // The control: with only the trip nobody gave them authority over, the same organiser
        // and the same rule reach nothing, and that is still a refusal — by count, naming nothing.
        var evicted = await organiser.DeleteAsync($"/api/v1/expeditions/{camp}/trips/{mine}");
        evicted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await evicted.Content.ReadAsStringAsync());

        var refused = await CascadeAsync(camp, organiserId, new ExpeditionShareEntryWrite(
            AccessSubjectKind.User, readerId, AccessEffect.Allow, AccessAction.Read));
        refused.Problem.ShouldNotBeNull();
        refused.Problem!.StatusCode.ShouldBe((int)HttpStatusCode.Forbidden);
        CodeOf(refused).ShouldBe(AccessCascadeRules.IncompleteCode);
        refused.Problem.ProblemDetails.Extensions["refusedTripCount"].ShouldBe(1);

        var detail = refused.Problem.ProblemDetails.Detail ?? string.Empty;
        detail.ShouldContain("1");
        detail.ShouldNotContain(TheirTitle, Case.Insensitive);
        detail.ShouldNotContain(theirs.ToString(), Case.Insensitive);
        (await RulesOnAsync(theirs)).ShouldBeEmpty();
    }

    /// <summary>
    /// The camp the change exists for: trips the organiser owns, one somebody else owns and has
    /// not delegated, and one the organiser cannot even read. Shared for the first, skipped and
    /// named for the second, skipped and only counted for the third — and then the rest of the
    /// life of that sharing: picked up after delegation, counted truthfully, withdrawn exactly.
    /// </summary>
    [Fact]
    public async Task A_mixed_camp_is_shared_where_it_may_be_and_says_what_it_skipped_without_naming_what_the_organiser_cannot_read()
    {
        var camp = await CreateCampAsync();
        var first = await CreateTripAsync(organiser, "Organiser's first");
        var second = await CreateTripAsync(organiser, "Organiser's second");
        const string LentTitle = "Lent by another club";
        var lent = await CreateTripAsync(stranger, LentTitle);
        const string HiddenTitle = "Unreadable to the organiser";
        var hidden = await CreateTripAsync(stranger, HiddenTitle);
        foreach (var trip in new[] { first, second, lent, hidden })
        {
            await JoinAsync(camp, trip);
        }

        // Gathered first and closed to the organiser afterwards, which is the order it happens
        // in: a trip's owner tightens it, and the camp it was gathered into still holds it.
        await DenyOnTripAsync(hidden, organiserId, AccessAction.Read);
        (await organiser.GetAsync($"/api/v1/trip-logs/{hidden}")).StatusCode
            .ShouldBe(HttpStatusCode.NotFound, "the fixture: the organiser cannot read this trip");
        (await organiser.GetAsync($"/api/v1/trip-logs/{lent}")).StatusCode
            .ShouldBe(HttpStatusCode.OK, "the fixture: the organiser can read this one");

        // ---- applied: the answer the route gives ----
        var response = await organiser.PostAsJsonAsync($"/api/v1/expeditions/{camp}/sharing", Body(readerId));
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        var answer = JsonDocument.Parse(payload).RootElement;

        answer.GetProperty("sharedTrips").GetInt32().ShouldBe(2);
        var named = answer.GetProperty("skippedTrips").EnumerateArray().ToList();
        named.Count.ShouldBe(1);
        named[0].GetProperty("id").GetGuid().ShouldBe(lent);
        named[0].GetProperty("title").GetString().ShouldBe(LentTitle);
        named[0].GetProperty("reason").GetString().ShouldBe("notAdministered");
        answer.GetProperty("skippedTripsNotNamed").GetInt32().ShouldBe(1);

        // The trip the organiser cannot read is in the answer as that one number and nowhere
        // else — not its title, not its id, in any member of any depth.
        payload.ShouldNotContain(HiddenTitle, Case.Insensitive);
        payload.ShouldNotContain(hidden.ToString(), Case.Insensitive);

        (await RulesOnAsync(first)).Count.ShouldBe(1);
        (await RulesOnAsync(second)).Count.ShouldBe(1);
        (await RulesOnAsync(lent)).ShouldBeEmpty();
        (await RulesOnAsync(hidden)).Count.ShouldBe(1, "only the deny that closed it; the camp wrote nothing here");

        // The coverage the panel shows is counted from the rows, so it is true of a camp shared
        // in part: two of four.
        var sharing = answer.GetProperty("sharing");
        sharing.GetProperty("memberTrips").GetInt32().ShouldBe(4);
        sharing.GetProperty("rules").EnumerateArray().Single().GetProperty("trips").GetInt32().ShouldBe(2);
        var read = await ReadSharingAsync(camp);
        read.MemberTrips.ShouldBe(4);
        read.Rules.Single().Trips.ShouldBe(2);

        // Opened again on another day, the camp's sharing still says which trips it did not reach:
        // by name the one the organiser may read, as a number the one they may not.
        read.UncoveredTrips.ShouldBe([new UncoveredTrip(lent, LentTitle, "notAdministered")]);
        read.UncoveredTripsNotNamed.ShouldBe(1);
        var reread = await organiser.GetStringAsync($"/api/v1/expeditions/{camp}/sharing");
        reread.ShouldNotContain(HiddenTitle, Case.Insensitive);
        reread.ShouldNotContain(hidden.ToString(), Case.Insensitive);

        // The trail says how many were skipped and names none of them: it is read by everybody
        // who may read the camp.
        var act = (await TrailOfAsync(camp)).Last(a => a.EntityType == nameof(Expedition)
            && a.Action == AuditActions.PermissionChanged);
        act.Changes.ShouldNotBeNull();
        act.Changes!.ShouldContain("\"TripsSkipped\"");
        act.Changes.ShouldNotContain(lent.ToString());
        act.Changes.ShouldNotContain(hidden.ToString());
        act.Changes.ShouldNotContain(LentTitle);
        act.Changes.ShouldNotContain(HiddenTitle);

        // ---- the lent trip's owner delegates, and applying again picks it up ----
        await GrantOnTripAsync(lent, organiserId, AccessAction.ManagePermissions);

        var again = await organiser.PostAsync($"/api/v1/expeditions/{camp}/sharing/re-apply", null);
        var againPayload = await again.Content.ReadAsStringAsync();
        again.StatusCode.ShouldBe(HttpStatusCode.OK, againPayload);
        var reapplied = JsonDocument.Parse(againPayload).RootElement;

        reapplied.GetProperty("sharedTrips").GetInt32().ShouldBe(3);
        reapplied.GetProperty("skippedTrips").GetArrayLength().ShouldBe(0);
        reapplied.GetProperty("skippedTripsNotNamed").GetInt32().ShouldBe(1);
        againPayload.ShouldNotContain(HiddenTitle, Case.Insensitive);
        againPayload.ShouldNotContain(hidden.ToString(), Case.Insensitive);

        var onLent = await RulesOnAsync(lent);
        onLent.Count.ShouldBe(2, "the delegation, and the camp's rule beside it");
        onLent.Single(r => r.GrantedViaExpeditionId == camp).SubjectId.ShouldBe(readerId);
        (await RulesOnAsync(first)).Count.ShouldBe(1, "and nothing was written twice");
        var covered = await ReadSharingAsync(camp);
        covered.Rules.Single().Trips.ShouldBe(3);
        covered.UncoveredTrips.ShouldBeEmpty("the lent trip was picked up");
        covered.UncoveredTripsNotNamed.ShouldBe(1);

        // ---- withdrawn: what this camp wrote, and nothing else ----
        var withdrawn = await organiser.DeleteAsync($"/api/v1/expeditions/{camp}/sharing");
        withdrawn.StatusCode.ShouldBe(HttpStatusCode.NoContent, await withdrawn.Content.ReadAsStringAsync());

        (await RulesOnAsync(first)).ShouldBeEmpty();
        (await RulesOnAsync(second)).ShouldBeEmpty();
        var left = (await RulesOnAsync(lent)).ShouldHaveSingleItem();
        left.GrantedViaExpeditionId.ShouldBeNull("the delegation was never the camp's to take back");
        (await RulesOnAsync(hidden)).ShouldHaveSingleItem().Effect.ShouldBe(AccessEffect.Deny);
        var nothing = await ReadSharingAsync(camp);
        nothing.Rules.ShouldBeEmpty();
        nothing.UncoveredTrips.ShouldBeEmpty("a camp that shares nothing leaves no trip out of it");
        nothing.UncoveredTripsNotNamed.ShouldBe(0);
    }

    /// <summary>
    /// The bound on how much may be handed out is taken at each trip, and one trip exceeding it
    /// costs only that trip. The organiser holds everything on a trip they own and only what the
    /// seeded ruleset gives them on one lent to the camp, so a rule carrying Delete lands on the
    /// first and is refused on the second — which is told apart, in the answer, from a trip they
    /// may not administer at all, because what they have to do about it is different.
    /// </summary>
    [Fact]
    public async Task A_rule_carrying_more_than_the_organiser_holds_on_one_trip_skips_that_trip_and_no_other()
    {
        var camp = await CreateCampAsync();
        var mine = await CreateTripAsync(organiser, "Owned outright");
        var lent = await CreateTripAsync(stranger, "Lent with its rules delegated");
        await JoinAsync(camp, mine);
        await JoinAsync(camp, lent);
        await GrantOnTripAsync(lent, organiserId, AccessAction.ManagePermissions);

        var applied = await CascadeAsync(camp, organiserId, new ExpeditionShareEntryWrite(
            AccessSubjectKind.User, readerId, AccessEffect.Allow,
            AccessAction.Read | AccessAction.Delete));

        applied.Problem.ShouldBeNull();
        applied.Shared.ShouldBe(1);
        var written = (await RulesOnAsync(mine)).ShouldHaveSingleItem();
        written.Actions.ShouldBe(AccessAction.Read | AccessAction.Delete);

        // Nothing of the rule reached the trip it would have amplified on — not the part of it
        // the organiser does hold there either. A trip takes the whole of a rule or none.
        (await RulesOnAsync(lent)).ShouldHaveSingleItem().GrantedViaExpeditionId.ShouldBeNull();

        var skipped = applied.Skipped.ShouldHaveSingleItem();
        skipped.TripId.ShouldBe(lent);
        skipped.Reason.ShouldBe(CascadeSkipReason.BeyondHolding);

        (await ReadSharingAsync(camp)).UncoveredTrips.ShouldBe(
            [new UncoveredTrip(lent, "Lent with its rules delegated", "beyondHolding")]);
    }

    /// <summary>
    /// A trip that already carries the camp's sharing is covered whoever asks. Somebody who may
    /// administer the camp but not that trip writes nothing onto it by applying again, so there
    /// is nothing to refuse — and an answer calling it skipped would contradict the coverage the
    /// camp reports for the same rows.
    /// </summary>
    [Fact]
    public async Task Applying_again_does_not_call_a_trip_skipped_that_already_carries_the_sharing()
    {
        var camp = await CreateCampAsync();
        var lent = await CreateTripAsync(stranger, "Shared while it was delegated");
        var mine = await CreateTripAsync(organiser, "The organiser's");
        await JoinAsync(camp, lent);
        await JoinAsync(camp, mine);

        // Delegated, shared, and the delegation then taken back: the camp's rule is on the trip
        // and the organiser may no longer write one there.
        var delegation = await GrantOnTripAsync(lent, organiserId, AccessAction.ManagePermissions);
        var rule = new ExpeditionShareEntryWrite(
            AccessSubjectKind.User, readerId, AccessEffect.Allow, AccessAction.Read);
        (await CascadeAsync(camp, organiserId, rule)).Shared.ShouldBe(2);
        await RemoveRuleAsync(delegation);

        var again = await CascadeAsync(camp, organiserId, rule);
        again.Problem.ShouldBeNull();
        again.Shared.ShouldBe(2);
        again.Written.ShouldBe(0);
        again.Skipped.ShouldBeEmpty();
        again.SkippedNotNamed.ShouldBe(0);

        // The control, so that is a statement about a trip already covered and not about the
        // check having gone: asking for something that trip does not carry is refused there.
        var wider = await CascadeAsync(camp, organiserId, rule with { Actions = AccessAction.Read | AccessAction.Write });
        wider.Problem.ShouldBeNull();
        wider.Skipped.ShouldHaveSingleItem().TripId.ShouldBe(lent);
        (await RulesOnAsync(lent)).Single(r => r.GrantedViaExpeditionId == camp)
            .Actions.ShouldBe(AccessAction.Read, "the row the organiser may no longer write is as it was");
    }

    [Fact]
    public async Task A_camp_may_not_pass_on_more_than_its_organiser_holds_on_the_trip_itself()
    {
        var camp = await CreateCampAsync();
        var theirs = await CreateTripAsync(stranger, "A trip lent to the camp");
        await JoinAsync(camp, theirs);

        // Authority to administer that one trip's rules, and nothing else. Written straight to
        // the table because no route offers a stranger's trip to somebody who cannot yet
        // administer it — which is the whole point of the arrangement.
        await GrantOnTripAsync(theirs, organiserId, AccessAction.ManagePermissions);

        // Delete is the flag the seeded editor ruleset does not carry, so the organiser holds
        // it nowhere: not on this trip, not by owning it, not by any rule of theirs.
        var overreach = await CascadeAsync(camp, organiserId, new ExpeditionShareEntryWrite(
            AccessSubjectKind.User, readerId, AccessEffect.Allow,
            AccessAction.Read | AccessAction.Delete));

        overreach.Problem.ShouldNotBeNull();
        CodeOf(overreach).ShouldBe(AccessCascadeRules.IncompleteCode);
        overreach.Problem!.ProblemDetails.Extensions["refusedTripCount"].ShouldBe(1);
        (await RulesOnAsync(theirs)).Count.ShouldBe(1, "only the rule that arranged this remains");

        // The positive half on the very same trip: the bound refused the extra action, not the
        // trip. Ask for only what the organiser holds there and the same cascade goes through.
        var within = await CascadeAsync(camp, organiserId, new ExpeditionShareEntryWrite(
            AccessSubjectKind.User, readerId, AccessEffect.Allow, AccessAction.Read));
        within.Problem.ShouldBeNull();

        var rules = await RulesOnAsync(theirs);
        rules.Count.ShouldBe(2, "the arranged rule stands and the camp's is added beside it");
        var written = rules.Single(r => r.GrantedViaExpeditionId is not null);
        written.Actions.ShouldBe(AccessAction.Read);
        written.SubjectId.ShouldBe(readerId);
        written.GrantedViaExpeditionId.ShouldBe(camp);
    }

    [Fact]
    public async Task Sharing_a_camp_is_refused_to_somebody_who_cannot_administer_it()
    {
        var camp = await CreateCampAsync();
        var trip = await CreateTripAsync(organiser, "A trip in a camp somebody else runs");
        await JoinAsync(camp, trip);

        // Somebody who cannot see the camp at all is told it is not there: a refusal that
        // admits it exists is a disclosure of its own. A Viewer, deliberately — the seeded
        // editor ruleset reads every camp whoever owns it, so an editor proves nothing here.
        var unseen = await reader.PostAsJsonAsync($"/api/v1/expeditions/{camp}/sharing", Body(readerId));
        unseen.StatusCode.ShouldBe(HttpStatusCode.NotFound, await unseen.Content.ReadAsStringAsync());

        // And somebody who may read the camp but not administer its rules is refused rather
        // than lied to — they already know it is there.
        var refused = await stranger.PostAsJsonAsync($"/api/v1/expeditions/{camp}/sharing", Body(readerId));
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await refused.Content.ReadAsStringAsync());
        (await RulesOnAsync(trip)).ShouldBeEmpty();

        var allowed = await organiser.PostAsJsonAsync($"/api/v1/expeditions/{camp}/sharing", Body(readerId));
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync());
        (await RulesOnAsync(trip)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_re_apply_covers_a_trip_that_joined_later_and_records_an_act_of_its_own()
    {
        var camp = await CreateCampAsync();
        var first = await CreateTripAsync(organiser, "The trip that was there");
        await JoinAsync(camp, first);

        var applied = await organiser.PostAsJsonAsync($"/api/v1/expeditions/{camp}/sharing", Body(readerId));
        applied.StatusCode.ShouldBe(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());

        // Joining afterwards carries nothing with it: a grant nobody performed is a grant
        // nobody can be asked about, so the trip that arrives late arrives unshared.
        var late = await CreateTripAsync(organiser, "The trip that joined afterwards");
        await JoinAsync(camp, late);
        (await RulesOnAsync(late)).ShouldBeEmpty("a trip joining a camp does not inherit its sharing");

        var sharing = await ReadSharingAsync(camp);
        sharing.MemberTrips.ShouldBe(2);
        sharing.Rules.Single().Trips.ShouldBe(1, "one of the two trips carries the rule");
        sharing.UncoveredTrips.ShouldBe(
            [new UncoveredTrip(late, "The trip that joined afterwards", null)],
            "named, and with nothing in the way: applying again covers it");

        var reapplied = await organiser.PostAsync($"/api/v1/expeditions/{camp}/sharing/re-apply", null);
        reapplied.StatusCode.ShouldBe(HttpStatusCode.OK, await reapplied.Content.ReadAsStringAsync());

        (await RulesOnAsync(late)).Count.ShouldBe(1, "the deliberate act is what covers it");
        (await RulesOnAsync(first)).Count.ShouldBe(1, "and it writes nothing twice");
        (await ReadSharingAsync(camp)).Rules.Single().Trips.ShouldBe(2);

        // The act itself is on the camp's trail, and so are the rules it wrote: forty rows
        // nobody authored one at a time are found together by pointing at the camp.
        var trail = await TrailOfAsync(camp);
        var acts = trail.Where(a => a.EntityType == nameof(Expedition)
            && a.Action == AuditActions.PermissionChanged).ToList();
        acts.Count.ShouldBe(2, "applying and re-applying are two acts, each with a row");
        acts[^1].Changes.ShouldNotBeNull();
        acts[^1].Changes!.ShouldContain("re-applied");

        var rules = trail.Where(a => a.EntityType == nameof(AccessEntry)).ToList();
        rules.Count.ShouldBe(2, "one rule per member trip, both rooted at the camp");
        rules.ShouldAllBe(a => a.RootEntityId == camp.ToString());
    }

    [Fact]
    public async Task A_withdrawal_takes_the_camps_own_rules_and_leaves_an_identical_one_alone()
    {
        var camp = await CreateCampAsync();
        var trip = await CreateTripAsync(organiser, "A trip shared twice over");
        await JoinAsync(camp, trip);

        // The same subject, the same effect, the same actions, on the same trip — authored by
        // hand on the trip's own tab. Matching on what a rule says rather than on who wrote it
        // would take this one away too, and its author would never learn why.
        var authored = await organiser.PutAsJsonAsync($"/api/v1/objects/tripLog/{trip}/access", new
        {
            entries = new[]
            {
                new
                {
                    subjectKind = "user",
                    subjectId = readerId,
                    effect = "allow",
                    actions = "Read",
                    scopeKind = "object",
                },
            },
        });
        authored.StatusCode.ShouldBe(HttpStatusCode.OK, await authored.Content.ReadAsStringAsync());

        var applied = await organiser.PostAsJsonAsync($"/api/v1/expeditions/{camp}/sharing", Body(readerId));
        applied.StatusCode.ShouldBe(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        (await RulesOnAsync(trip)).Count.ShouldBe(2);

        var withdrawn = await organiser.DeleteAsync($"/api/v1/expeditions/{camp}/sharing");
        withdrawn.StatusCode.ShouldBe(HttpStatusCode.NoContent, await withdrawn.Content.ReadAsStringAsync());

        var left = await RulesOnAsync(trip);
        left.Count.ShouldBe(1, "the hand-authored rule is nobody's cascade to withdraw");
        left.Single().GrantedViaExpeditionId.ShouldBeNull();
        left.Single().SubjectId.ShouldBe(readerId);
        (await ReadSharingAsync(camp)).Rules.ShouldBeEmpty();

        // And the withdrawal is an act on the trail like the granting was.
        var acts = (await TrailOfAsync(camp))
            .Where(a => a.EntityType == nameof(Expedition) && a.Action == AuditActions.PermissionChanged)
            .ToList();
        acts[^1].Changes!.ShouldContain("withdrawn");
    }

    /// <summary>
    /// A camp's sharing can carry a deny, and withdrawing it lifts that deny on every member trip,
    /// so the withdrawal is bounded like removing a deny anywhere else: somebody who may administer
    /// the camp's rules but does not hold, on the trip, what the deny withholds is refused, and the
    /// rule stays where it was. The organiser, who holds those actions on the trip, withdraws it.
    /// </summary>
    [Fact]
    public async Task Withdrawing_a_camps_deny_takes_the_rights_it_withholds_on_each_trip()
    {
        var camp = await CreateCampAsync();
        var trip = await CreateTripAsync(organiser, "A trip the camp closes to somebody");
        await JoinAsync(camp, trip);

        // Delete is the flag the seeded editor ruleset does not carry, so only the trip's owner
        // holds it there.
        var closed = await CascadeAsync(camp, organiserId, new ExpeditionShareEntryWrite(
            AccessSubjectKind.User, readerId, AccessEffect.Deny, AccessAction.Read | AccessAction.Delete));
        closed.Problem.ShouldBeNull();
        (await CampRuleOnAsync(trip, camp)).Effect.ShouldBe(AccessEffect.Deny);

        // A second administrator of the camp's rules, holding nothing of the kind on the trip.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = strangerId,
                Effect = AccessEffect.Allow,
                Domain = AccessDomain.Expeditions,
                Actions = AccessAction.Read | AccessAction.ManagePermissions,
                ScopeKind = AccessScopeKind.Object,
                ScopeId = camp,
            });
            await db.SaveChangesAsync();
        }

        var refused = await stranger.DeleteAsync($"/api/v1/expeditions/{camp}/sharing");
        var refusedBody = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, refusedBody);
        refusedBody.ShouldContain(AccessEntryRules.RemovalExceedsOwnRightsCode);
        (await CampRuleOnAsync(trip, camp)).Effect.ShouldBe(AccessEffect.Deny, "a refused withdrawal changes nothing");

        var withdrawn = await organiser.DeleteAsync($"/api/v1/expeditions/{camp}/sharing");
        withdrawn.StatusCode.ShouldBe(HttpStatusCode.NoContent, await withdrawn.Content.ReadAsStringAsync());
        (await RulesOnAsync(trip)).ShouldBeEmpty();
    }

    /// <summary>
    /// Taking a trip out of a camp lifts the deny the camp's sharing wrote on it, so it is bounded
    /// exactly as withdrawing that deny is: somebody who may edit the camp's membership but does
    /// not hold, on the trip, what the deny withholds is refused and the trip stays in the camp.
    /// </summary>
    [Fact]
    public async Task Evicting_a_trip_that_carries_a_camps_deny_takes_the_rights_it_withholds()
    {
        var camp = await CreateCampAsync();
        var trip = await CreateTripAsync(organiser, "A trip the camp closes, then lets go");
        await JoinAsync(camp, trip);
        await CampDenyAsync(camp, trip);

        // Allowed to edit the camp, so the eviction itself is theirs to make; holding no Delete
        // on the trip, which the seeded editor ruleset does not carry.
        await AllowAsync(strangerId, AccessDomain.Expeditions, AccessAction.Read | AccessAction.Write, camp);

        var refused = await stranger.DeleteAsync($"/api/v1/expeditions/{camp}/trips/{trip}");
        var refusedBody = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, refusedBody);
        refusedBody.ShouldContain(AccessEntryRules.RemovalExceedsOwnRightsCode);
        (await CampOfAsync(trip)).ShouldBe(camp, "a refused eviction leaves the trip where it was");
        (await CampRuleOnAsync(trip, camp)).Effect.ShouldBe(AccessEffect.Deny);

        var evicted = await organiser.DeleteAsync($"/api/v1/expeditions/{camp}/trips/{trip}");
        evicted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await evicted.Content.ReadAsStringAsync());
        (await CampOfAsync(trip)).ShouldBeNull();
        (await RulesOnAsync(trip)).ShouldBeEmpty();
    }

    /// <summary>
    /// The trip's own side — leaving a camp, or moving to another — lifts the old camp's deny in
    /// the same way, and is bounded the same way.
    /// </summary>
    [Fact]
    public async Task Leaving_or_moving_a_trip_that_carries_a_camps_deny_takes_the_rights_it_withholds()
    {
        var camp = await CreateCampAsync();
        var other = await CreateCampAsync();
        var trip = await CreateTripAsync(organiser, "A trip somebody else may edit");
        await JoinAsync(camp, trip);
        await CampDenyAsync(camp, trip);

        // May edit the trip and the camp it would move to, but holds no Delete on the trip.
        await AllowAsync(strangerId, AccessDomain.TripLogs, AccessAction.Read | AccessAction.Write, trip);
        await AllowAsync(strangerId, AccessDomain.Expeditions, AccessAction.Read | AccessAction.Write, other);

        var left = await stranger.PutAsJsonAsync($"/api/v1/trip-logs/{trip}/expedition", new { expeditionId = (Guid?)null });
        var leftBody = await left.Content.ReadAsStringAsync();
        left.StatusCode.ShouldBe(HttpStatusCode.Forbidden, leftBody);
        leftBody.ShouldContain(AccessEntryRules.RemovalExceedsOwnRightsCode);

        var moved = await stranger.PutAsJsonAsync($"/api/v1/trip-logs/{trip}/expedition", new { expeditionId = other });
        var movedBody = await moved.Content.ReadAsStringAsync();
        moved.StatusCode.ShouldBe(HttpStatusCode.Forbidden, movedBody);
        movedBody.ShouldContain(AccessEntryRules.RemovalExceedsOwnRightsCode);

        (await CampOfAsync(trip)).ShouldBe(camp, "neither refusal moved the trip");
        (await CampRuleOnAsync(trip, camp)).Effect.ShouldBe(AccessEffect.Deny);

        // The trip's owner holds everything the deny withholds, and moves it.
        var ownerMoved = await organiser.PutAsJsonAsync($"/api/v1/trip-logs/{trip}/expedition", new { expeditionId = other });
        ownerMoved.StatusCode.ShouldBe(HttpStatusCode.OK, await ownerMoved.Content.ReadAsStringAsync());
        (await CampOfAsync(trip)).ShouldBe(other);
        (await RulesOnAsync(trip)).ShouldNotContain(r => r.GrantedViaExpeditionId == camp);
    }

    /// <summary>
    /// Deleting a camp takes with it the rules its sharing wrote on the trips it gathered, and the
    /// trips stay: so a deny among them is lifted, and the delete is bounded as withdrawing it is.
    /// </summary>
    [Fact]
    public async Task Deleting_a_camp_whose_sharing_denies_on_a_trip_takes_the_rights_it_withholds()
    {
        var camp = await CreateCampAsync();
        var trip = await CreateTripAsync(organiser, "A trip that outlives its camp");
        await JoinAsync(camp, trip);
        await CampDenyAsync(camp, trip);

        // May delete the camp, holds no Delete on the trip.
        await AllowAsync(strangerId, AccessDomain.Expeditions, AccessAction.Read | AccessAction.Delete, camp);

        var refused = await stranger.DeleteAsync($"/api/v1/expeditions/{camp}");
        var refusedBody = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, refusedBody);
        refusedBody.ShouldContain(AccessEntryRules.RemovalExceedsOwnRightsCode);
        (await CampOfAsync(trip)).ShouldBe(camp, "a refused delete leaves the camp and its trips");
        (await CampRuleOnAsync(trip, camp)).Effect.ShouldBe(AccessEffect.Deny);

        var deleted = await organiser.DeleteAsync($"/api/v1/expeditions/{camp}");
        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync());
        (await CampOfAsync(trip)).ShouldBeNull();
        (await RulesOnAsync(trip)).ShouldBeEmpty();
    }

    /// <summary>
    /// A deleted trip keeps every rule written on it — its own and the camp's alike — so that
    /// putting it back is exact, and the integrity check does not call them orphans meanwhile:
    /// their anchor is still there. They go when the trip is removed for good, and leave nothing
    /// behind then either.
    /// </summary>
    [Fact]
    public async Task A_deleted_trip_keeps_its_rules_and_a_removed_one_leaves_none_the_integrity_check_calls_an_orphan()
    {
        var camp = await CreateCampAsync();
        var trip = await CreateTripAsync(organiser, "A trip that will not be here long");
        await JoinAsync(camp, trip);

        await GrantOnTripAsync(trip, strangerId, AccessAction.Read);
        var applied = await organiser.PostAsJsonAsync($"/api/v1/expeditions/{camp}/sharing", Body(readerId));
        applied.StatusCode.ShouldBe(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        (await RulesOnAsync(trip)).Count.ShouldBe(2);

        var deleted = await organiser.DeleteAsync($"/api/v1/trip-logs/{trip}");
        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync());

        (await RulesOnAsync(trip)).Count.ShouldBe(2, "deleting a trip removes nothing written on it");
        (await OrphansAboutAsync(trip)).ShouldBeEmpty();

        await DeletedTrips.AgePastTheWindowAsync(factory, trip);
        await DeletedTrips.RunPurgeAsync(factory);

        (await RulesOnAsync(trip)).ShouldBeEmpty(
            "a rule anchored on a trip that is gone reads as a live grant and resolves to nothing");
        (await OrphansAboutAsync(trip)).ShouldBeEmpty();
    }

    /// <summary>
    /// How much of a camp carries a rule is counted over the trips the camp has now. A deleted
    /// trip keeps the rule the camp wrote onto it and is in no camp while it is deleted, so
    /// neither figure counts it — and both count it again once it is back.
    /// </summary>
    [Fact]
    public async Task A_camps_sharing_counts_only_the_trips_it_has_now()
    {
        var camp = await CreateCampAsync();
        var stays = await CreateTripAsync(organiser, "A trip that stays in the camp");
        var goes = await CreateTripAsync(organiser, "A trip deleted for a while");
        await JoinAsync(camp, stays);
        await JoinAsync(camp, goes);

        var applied = await organiser.PostAsJsonAsync($"/api/v1/expeditions/{camp}/sharing", Body(readerId));
        applied.StatusCode.ShouldBe(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        var whole = await ReadSharingAsync(camp);
        whole.MemberTrips.ShouldBe(2);
        whole.Rules.Single().Trips.ShouldBe(2);

        (await organiser.DeleteAsync($"/api/v1/trip-logs/{goes}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // One trip, carrying the rule: not "two of one", which is what counting the kept row
        // against the camp's present trips would say.
        var during = await ReadSharingAsync(camp);
        during.MemberTrips.ShouldBe(1);
        during.Rules.Single().Trips.ShouldBe(1);
        (await RulesOnAsync(goes)).Count.ShouldBe(1);

        (await organiser.PostAsync($"/api/v1/trip-logs/{goes}/restore", null)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var back = await ReadSharingAsync(camp);
        back.MemberTrips.ShouldBe(2);
        back.Rules.Single().Trips.ShouldBe(2);
        (await reader.GetAsync($"/api/v1/trip-logs/{goes}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// A trip taken out of a camp takes the camp's grants with it, and keeps its own.
    /// </summary>
    /// <remarks>
    /// The grant existed because the trip was in the camp. Left behind it would be permanent and
    /// invisible: it is anchored on the trip and marked with a camp the trip has left, so the
    /// trip's own permissions page does not offer it to be rewritten, and the only route that
    /// withdraws it asks for authority over a camp the trip's owner need not hold.
    /// </remarks>
    [Fact]
    public async Task A_trip_taken_out_of_a_camp_keeps_its_own_rules_and_loses_the_camps()
    {
        var camp = await CreateCampAsync();
        var leaving = await CreateTripAsync(organiser, "The trip that is evicted");
        var staying = await CreateTripAsync(organiser, "The trip that stays");
        await JoinAsync(camp, leaving);
        await JoinAsync(camp, staying);

        await GrantOnTripAsync(leaving, strangerId, AccessAction.Read);
        var applied = await organiser.PostAsJsonAsync($"/api/v1/expeditions/{camp}/sharing", Body(readerId));
        applied.StatusCode.ShouldBe(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        (await RulesOnAsync(leaving)).Count.ShouldBe(2);

        var evicted = await organiser.DeleteAsync($"/api/v1/expeditions/{camp}/trips/{leaving}");
        evicted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await evicted.Content.ReadAsStringAsync());

        var left = await RulesOnAsync(leaving);
        left.Count.ShouldBe(1, "what the camp granted goes; what somebody wrote on the trip stays");
        left.Single().GrantedViaExpeditionId.ShouldBeNull();
        left.Single().SubjectId.ShouldBe(strangerId);

        // The camp's remaining member is untouched, so the sweep is about the trip that left.
        (await RulesOnAsync(staying)).Count.ShouldBe(1);
        (await ReadSharingAsync(camp)).Rules.Single().Trips
            .ShouldBe(1, "and the camp no longer counts a trip it does not gather");
    }

    /// <summary>
    /// A camp that gathers nothing is told its sharing has nowhere to go, rather than answered
    /// successfully for a grant that was never stored.
    /// </summary>
    /// <remarks>
    /// The rules of a camp's sharing are the rows on its member trips and live nowhere else, so
    /// the natural order of work — make the camp, share it with the partner club, then gather the
    /// trips — would lose the grant entirely, and re-applying could not recover it: there would be
    /// nothing to read back.
    /// </remarks>
    [Fact]
    public async Task A_camp_that_gathers_no_trips_is_told_its_sharing_has_nowhere_to_go()
    {
        var camp = await CreateCampAsync();

        var refused = await organiser.PostAsJsonAsync($"/api/v1/expeditions/{camp}/sharing", Body(readerId));
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync());
        JsonDocument.Parse(await refused.Content.ReadAsStringAsync())
            .RootElement.GetProperty("code").GetString()
            .ShouldBe(ExpeditionAccessCascade.NoMemberTripsCode);

        // The positive half over the same camp: gather a trip and the same request goes through.
        var trip = await CreateTripAsync(organiser, "The trip that arrives");
        await JoinAsync(camp, trip);
        var applied = await organiser.PostAsJsonAsync($"/api/v1/expeditions/{camp}/sharing", Body(readerId));
        applied.StatusCode.ShouldBe(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        (await RulesOnAsync(trip)).Count.ShouldBe(1);
    }

    /// <summary>
    /// A trip's own permissions page shows what a camp granted on it, marked as the camp's, and a
    /// rewrite of that page leaves it exactly where it was.
    /// </summary>
    /// <remarks>
    /// Two different questions, and this batch has to answer them differently. The page may not
    /// rewrite the camp's rule — it replaces the whole set it reads, so the first edit of the
    /// trip's own rules would silently revoke the camp's. But it must show it: a trip whose
    /// permissions page said nobody had access while a partner club held Read on it would leave
    /// its owner with no surface anywhere that could tell them.
    /// </remarks>
    [Fact]
    public async Task A_trips_page_shows_the_camps_rule_and_a_rewrite_there_leaves_it_alone()
    {
        var camp = await CreateCampAsync();
        var trip = await CreateTripAsync(organiser, "A trip a camp shared");
        await JoinAsync(camp, trip);

        var applied = await organiser.PostAsJsonAsync($"/api/v1/expeditions/{camp}/sharing", Body(readerId));
        applied.StatusCode.ShouldBe(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());

        var shown = await ObjectRulesAsync(trip);
        shown.Count.ShouldBe(1);
        shown.Single().GetProperty("grantedViaExpeditionId").GetGuid()
            .ShouldBe(camp, "shown, and shown as the camp's rather than as this page's own");

        // A rewrite of the trip's own rules — the full-replace writer — leaves the camp's alone.
        var rewritten = await organiser.PutAsJsonAsync($"/api/v1/objects/tripLog/{trip}/access", new
        {
            entries = new[]
            {
                new
                {
                    subjectKind = "user",
                    subjectId = strangerId,
                    effect = "allow",
                    actions = "Read",
                    scopeKind = "object",
                },
            },
        });
        rewritten.StatusCode.ShouldBe(HttpStatusCode.OK, await rewritten.Content.ReadAsStringAsync());

        var after = await RulesOnAsync(trip);
        after.Count.ShouldBe(2);
        after.Single(r => r.SubjectId == readerId).GrantedViaExpeditionId.ShouldBe(camp);
        after.Single(r => r.SubjectId == strangerId).GrantedViaExpeditionId.ShouldBeNull();
    }

    /// <summary>
    /// Re-applying is "the camp's sharing, again": the rules the organiser applied last. A trip
    /// skipped by a later apply keeps what an earlier one wrote, so the rows of one rule can
    /// disagree, and which of them is the camp's decision cannot be read off the row ids — a
    /// restated row keeps its id, so the highest one is simply the trip that came last when the
    /// rule was first written.
    /// </summary>
    [Fact]
    public async Task A_re_apply_keeps_a_widened_sharing_that_skipped_a_trip()
    {
        var camp = await CreateCampAsync();
        var (first, last, delegations) = await TwoLentTripsAsync(camp);

        // Widened while the trip whose row came last is out of the organiser's hands: it keeps
        // reading only, the other is restated in place.
        await RemoveRuleAsync(delegations[last]);
        await ApplyAsync(camp, "read, write");
        (await CampRuleOnAsync(last, camp)).Actions.ShouldBe(AccessAction.Read);
        (await CampRuleOnAsync(first, camp)).Actions.ShouldBe(AccessAction.Read | AccessAction.Write);

        // A trip joining since is what the organiser re-applies for. It takes the widened rule,
        // and the trip that already carries it keeps it.
        var late = await CreateTripAsync(organiser, "Joined after the widening");
        await JoinAsync(camp, late);
        await ReapplyAsync(camp);
        (await CampRuleOnAsync(late, camp)).Actions.ShouldBe(AccessAction.Read | AccessAction.Write);
        (await CampRuleOnAsync(first, camp)).Actions.ShouldBe(
            AccessAction.Read | AccessAction.Write, "a re-apply never narrows back what was applied last");
        (await CampRuleOnAsync(last, camp)).Actions.ShouldBe(AccessAction.Read, "still out of the organiser's hands");
    }

    /// <summary>
    /// The same question the other way round, and the reason the time a row last changed does
    /// not answer it either: an apply that finds a trip already carrying what it asks changes
    /// nothing there, while the trip it skipped holds a row an earlier apply changed later.
    /// </summary>
    [Fact]
    public async Task A_re_apply_keeps_a_narrowed_sharing_that_changed_nothing_where_it_was_taken()
    {
        var camp = await CreateCampAsync();
        var (first, last, delegations) = await TwoLentTripsAsync(camp);

        // Widened on the trip whose row came last only; the other, skipped, keeps reading.
        await RemoveRuleAsync(delegations[first]);
        await ApplyAsync(camp, "read, write");
        (await CampRuleOnAsync(first, camp)).Actions.ShouldBe(AccessAction.Read);
        (await CampRuleOnAsync(last, camp)).Actions.ShouldBe(AccessAction.Read | AccessAction.Write);

        // Narrowed while it is the other trip that is out of the organiser's hands. The trip in
        // their hands already reads only, so nothing changes there; the skipped one keeps the
        // wider row, which is the more recently changed of the two.
        delegations[first] = await GrantOnTripAsync(first, organiserId, AccessAction.ManagePermissions);
        await RemoveRuleAsync(delegations[last]);
        await ApplyAsync(camp, "read");
        (await CampRuleOnAsync(first, camp)).Actions.ShouldBe(AccessAction.Read);
        (await CampRuleOnAsync(last, camp)).Actions.ShouldBe(AccessAction.Read | AccessAction.Write);

        // Handed back and re-applied: the camp's sharing is what was applied last, so the
        // re-apply narrows that trip too and widens nothing.
        delegations[last] = await GrantOnTripAsync(last, organiserId, AccessAction.ManagePermissions);
        await ReapplyAsync(camp);
        (await CampRuleOnAsync(last, camp)).Actions.ShouldBe(AccessAction.Read);
        (await CampRuleOnAsync(first, camp)).Actions.ShouldBe(
            AccessAction.Read, "a re-apply never widens past what was applied last");
    }

    // ---- helpers -------------------------------------------------------------------------

    /// <summary>
    /// Two trips somebody else owns, both delegated to the organiser, gathered by the camp and
    /// shared with the reader for reading. Which of the two carries the later row is decided by
    /// the order the trips were listed in, so it is read back rather than assumed.
    /// </summary>
    private async Task<(Guid First, Guid Last, Dictionary<Guid, long> Delegations)> TwoLentTripsAsync(Guid campId)
    {
        var one = await CreateTripAsync(stranger, "Lent to the camp, one");
        var two = await CreateTripAsync(stranger, "Lent to the camp, two");
        await JoinAsync(campId, one);
        await JoinAsync(campId, two);
        var delegations = new Dictionary<Guid, long>
        {
            [one] = await GrantOnTripAsync(one, organiserId, AccessAction.ManagePermissions),
            [two] = await GrantOnTripAsync(two, organiserId, AccessAction.ManagePermissions),
        };

        await ApplyAsync(campId, "read");
        var oneIsLast = (await CampRuleOnAsync(one, campId)).Id > (await CampRuleOnAsync(two, campId)).Id;
        return oneIsLast ? (two, one, delegations) : (one, two, delegations);
    }

    private async Task ApplyAsync(Guid campId, string actions)
    {
        var response = await organiser.PostAsJsonAsync($"/api/v1/expeditions/{campId}/sharing", new
        {
            entries = new[] { new { subjectKind = "user", subjectId = readerId, effect = "allow", actions } },
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private async Task ReapplyAsync(Guid campId)
    {
        var response = await organiser.PostAsync($"/api/v1/expeditions/{campId}/sharing/re-apply", null);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// The camp's sharing closes the trip to the reader for Read and Delete — Delete being the
    /// flag the seeded editor ruleset does not carry, so only the trip's owner holds it there.
    /// </summary>
    private async Task CampDenyAsync(Guid campId, Guid tripId)
    {
        var closed = await CascadeAsync(campId, organiserId, new ExpeditionShareEntryWrite(
            AccessSubjectKind.User, readerId, AccessEffect.Deny, AccessAction.Read | AccessAction.Delete));
        closed.Problem.ShouldBeNull();
        (await CampRuleOnAsync(tripId, campId)).Effect.ShouldBe(AccessEffect.Deny);
    }

    private async Task AllowAsync(Guid userId, AccessDomain domain, AccessAction actions, Guid scopeId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = userId,
            Effect = AccessEffect.Allow,
            Domain = domain,
            Actions = actions,
            ScopeKind = AccessScopeKind.Object,
            ScopeId = scopeId,
        });
        await db.SaveChangesAsync();
    }

    private async Task<Guid?> CampOfAsync(Guid tripId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.ExpeditionTrips.AsNoTracking()
            .Where(x => x.TripLogId == tripId)
            .Select(x => (Guid?)x.ExpeditionId)
            .SingleOrDefaultAsync();
    }

    private async Task<AccessEntry> CampRuleOnAsync(Guid tripId, Guid campId) =>
        (await RulesOnAsync(tripId)).Single(r => r.GrantedViaExpeditionId == campId);

    /// <summary>The rules a trip's own permissions page shows, as it shows them.</summary>
    private async Task<List<JsonElement>> ObjectRulesAsync(Guid tripId)
    {
        var response = await organiser.GetAsync($"/api/v1/objects/tripLog/{tripId}/access");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return [.. JsonDocument.Parse(payload).RootElement.EnumerateArray()];
    }

    private static object Body(Guid subjectId) => new
    {
        entries = new[]
        {
            new { subjectKind = "user", subjectId, effect = "allow", actions = "Read" },
        },
    };

    /// <summary>What the camp says it shares: the subject and how many of its trips carry it.</summary>
    private sealed record SharingRule(Guid SubjectId, int Trips);

    private sealed record UncoveredTrip(Guid Id, string Title, string? Reason);

    private sealed record SharingRead(
        int MemberTrips,
        IReadOnlyList<SharingRule> Rules,
        IReadOnlyList<UncoveredTrip> UncoveredTrips,
        int UncoveredTripsNotNamed);

    private async Task<SharingRead> ReadSharingAsync(Guid campId)
    {
        var response = await organiser.GetAsync($"/api/v1/expeditions/{campId}/sharing");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return JsonSerializer.Deserialize<SharingRead>(
            payload, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    /// <summary>Everything on the camp's trail, its children's rows included, oldest first.</summary>
    private async Task<List<AuditEntry>> TrailOfAsync(Guid campId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.AuditEntries.AsNoTracking()
            .Where(a => (a.EntityType == nameof(Expedition) && a.EntityId == campId.ToString())
                || (a.RootEntityType == nameof(Expedition) && a.RootEntityId == campId.ToString()))
            .OrderBy(a => a.Id)
            .ToListAsync();
    }

    private async Task<List<IntegrityProblem>> OrphansAboutAsync(Guid tripId) =>
        [.. (await VerifyAsync()).Where(p => p.Check == "access_scope_orphan" && p.Detail.Contains(tripId.ToString()))];

    private async Task<IReadOnlyList<IntegrityProblem>> VerifyAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<FeatureIntegrityVerifier>().VerifyAsync();
    }

    private static object? CodeOf(ExpeditionCascadeOutcome outcome) =>
        outcome.Problem is null ? null : outcome.Problem.ProblemDetails.Extensions["code"];

    /// <summary>
    /// Runs the camp's sharing as the named account and saves it when it was not refused —
    /// the writer stages, so the unit of work belongs to whoever called it.
    /// </summary>
    private async Task<ExpeditionCascadeOutcome> CascadeAsync(
        Guid campId, Guid actorId, params ExpeditionShareEntryWrite[] entries)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var access = scope.ServiceProvider.GetRequiredService<IAccessService>();
        var ctx = await AccessContextResolver.ResolveAsync(db, actorId);

        var outcome = await ExpeditionAccessCascade.StageAsync(
            db, access, ctx, campId, entries, CancellationToken.None);
        if (outcome.Problem is null)
        {
            await db.SaveChangesAsync();
        }

        return outcome;
    }

    private async Task<List<AccessEntry>> RulesOnAsync(Guid tripId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.AccessEntries.AsNoTracking()
            .Where(e => e.Domain == AccessDomain.TripLogs
                && e.ScopeKind == AccessScopeKind.Object
                && e.ScopeId == tripId)
            .OrderBy(e => e.Id)
            .ToListAsync();
    }

    private Task<long> GrantOnTripAsync(Guid tripId, Guid userId, AccessAction actions) =>
        RuleOnTripAsync(tripId, userId, AccessEffect.Allow, actions);

    /// <summary>
    /// A refusal on one trip for one account, written straight to the table as the grant above
    /// is: what a trip's owner does when they close it to somebody a wider rule lets in.
    /// </summary>
    private Task<long> DenyOnTripAsync(Guid tripId, Guid userId, AccessAction actions) =>
        RuleOnTripAsync(tripId, userId, AccessEffect.Deny, actions);

    private async Task<long> RuleOnTripAsync(Guid tripId, Guid userId, AccessEffect effect, AccessAction actions)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var entry = new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = userId,
            Effect = effect,
            Domain = AccessDomain.TripLogs,
            Actions = actions,
            ScopeKind = AccessScopeKind.Object,
            ScopeId = tripId,
        };
        db.AccessEntries.Add(entry);
        await db.SaveChangesAsync();
        return entry.Id;
    }

    private async Task RemoveRuleAsync(long entryId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.AccessEntries.Remove(await db.AccessEntries.SingleAsync(e => e.Id == entryId));
        await db.SaveChangesAsync();
    }

    private async Task<Guid> CreateCampAsync()
    {
        var response = await organiser.PostAsJsonAsync("/api/v1/expeditions/", new
        {
            name = $"Cascade camp {Guid.NewGuid():N}"[..24],
            description = (string?)null,
            startDate = "2026-07-01",
            endDate = (string?)null,
            geom = (object?)null,
            cavingGroupId = (Guid?)null,
            visibility = "private",
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateTripAsync(HttpClient client, string title)
    {
        var response = await client.PostAsJsonAsync("/api/v1/trip-logs/", new
        {
            title,
            tripDate = "2026-07-02",
            participants = Array.Empty<object>(),
            visibility = "private",
            hadIncident = false,
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    private async Task JoinAsync(Guid campId, Guid tripId)
    {
        var response = await organiser.PostAsJsonAsync(
            $"/api/v1/expeditions/{campId}/trips", new { tripLogId = tripId });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        organiser?.Dispose();
        stranger?.Dispose();
        reader?.Dispose();
        factory.Dispose();
    }
}
