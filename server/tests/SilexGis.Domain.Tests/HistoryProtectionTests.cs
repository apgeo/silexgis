// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;

namespace SilexGis.Domain.Tests;

public class HistoryProtectionTests
{
    private static readonly Func<Guid, bool> NoLinkHidden = _ => false;

    private static readonly Func<Guid, bool> NoFeatureUnreadable = _ => false;

    private static readonly Func<Guid, bool> NoMemberHidden = _ => false;

    private static JsonObject Changes(params (string Prop, string? Old, string? New)[] props)
    {
        var obj = new JsonObject();
        foreach (var (prop, oldValue, newValue) in props)
        {
            obj[prop] = new JsonObject { ["old"] = oldValue, ["new"] = newValue };
        }

        return obj;
    }

    [Fact]
    public void Cave_location_fields_removed_when_hidden_others_kept()
    {
        // A merged Feature:Cave row: supertype props (Name, Geom) + subtype props.
        var changes = Changes(
            ("Name", "Old", "New"),
            ("ClosestAddress", "Str. X 1", "Str. Y 2"),
            ("LandRegistryNumber", "123", "456"),
            ("LocationNotes", "near the spring", "moved"),
            ("Altitude", "1480", "1487"),
            ("Depth", "80", "95"),
            ("Geom", "POINT (25 45)", "POINT (26 46)"),
            ("UpdatedAt", "t1", "t2"));

        var result = HistoryProtection.Redact("Feature:Cave", changes, governingHidden: true, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes!.ContainsKey("Name").ShouldBeTrue();
        result.Changes.ContainsKey("ClosestAddress").ShouldBeFalse();
        result.Changes.ContainsKey("LandRegistryNumber").ShouldBeFalse();
        result.Changes.ContainsKey("LocationNotes").ShouldBeFalse();
        result.Changes.ContainsKey("Altitude").ShouldBeFalse();
        result.Changes.ContainsKey("Depth").ShouldBeTrue();      // a size of the cave, not a place
        result.Changes.ContainsKey("Geom").ShouldBeFalse();      // noise-dropped (main-entrance cache)
        result.Changes.ContainsKey("UpdatedAt").ShouldBeFalse(); // noise-dropped
        result.Redacted.ShouldBe(["ClosestAddress", "LandRegistryNumber", "LocationNotes", "Altitude"], ignoreOrder: true);
        result.Changes.ToJsonString().ShouldNotContain("POINT"); // no WKT leaks
    }

    [Fact]
    public void Cave_location_fields_kept_when_caller_can_view_exact()
    {
        var changes = Changes(("ClosestAddress", "Str. X", "Str. Y"));

        var result = HistoryProtection.Redact("Feature:Cave", changes, governingHidden: false, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes!.ContainsKey("ClosestAddress").ShouldBeTrue();
        result.Redacted.ShouldBeEmpty();
    }

    [Fact]
    public void Entrance_coordinate_fields_removed_when_hidden_name_kept()
    {
        var changes = Changes(
            ("Name", "N1", "N2"),
            ("Geom", "POINT (25 45)", "POINT (26 46)"),
            ("Altitude", "100", "200"),
            ("PositionQuality", "Gps", "Estimated"));

        var result = HistoryProtection.Redact("Feature:CaveEntrance", changes, governingHidden: true, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes!.ContainsKey("Name").ShouldBeTrue();
        result.Redacted.ShouldBe(["Geom", "Altitude", "PositionQuality"], ignoreOrder: true);
        result.Changes.ToJsonString().ShouldNotContain("POINT");
    }

    [Fact]
    public void Centerline_payload_dropped_entirely_when_hidden()
    {
        var changes = Changes(
            ("Geom", null, "MULTILINESTRING ((25 45, 26 46))"),
            ("Name", null, "Survey A"));

        var result = HistoryProtection.Redact("Feature:Centerline", changes, governingHidden: true, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes.ShouldBeNull();
        result.Redacted.ShouldContain("Geom");
        result.Redacted.ShouldContain("Name");
    }

    [Fact]
    public void Survey_compilation_payload_dropped_entirely_when_hidden()
    {
        // The closure figures are not a position, but they are only ever readable through a
        // survey record withheld from this caller, so the timeline withholds them on the same
        // terms rather than becoming the surface that hands them over.
        var changes = Changes(
            ("Outcome", null, "Succeeded"),
            ("LoopCount", null, "26"),
            ("AverageLoopErrorPercent", null, "1.49"),
            ("TotalLengthM", null, "4605.77"),
            ("Status", "Pending", "Read"));

        var result = HistoryProtection.Redact(nameof(SurveyCompilation), changes, governingHidden: true, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes.ShouldBeNull();
        result.Redacted.ShouldContain("Outcome");
        result.Redacted.ShouldContain("LoopCount");
        result.Redacted.ShouldContain("AverageLoopErrorPercent");
        result.Redacted.ShouldContain("TotalLengthM");
    }

    [Theory]
    [InlineData(nameof(SurveyUpload))]
    [InlineData(nameof(CaveSurvey))]
    public void A_surveys_and_its_uploads_payload_dropped_entirely_when_hidden(string entityType)
    {
        // A survey's title and an upload's status are read only through records withheld whole
        // from a caller who may not place the cave; the timeline withholds them the same way.
        var changes = Changes(("SurveyTitle", null, "Inventata"), ("Title", null, "Inventata"), ("Status", "Receiving", "Queued"));

        var result = HistoryProtection.Redact(entityType, changes, governingHidden: true, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes.ShouldBeNull();
        result.Redacted.ShouldContain("Status");
    }

    /// <summary>The pairs a scan was placed by name stations of the survey and say where they are in it.</summary>
    [Fact]
    public void The_stations_a_scan_was_placed_on_are_dropped_with_everything_else_of_it_when_hidden()
    {
        var changes = Changes(("PlacementControlPoints", null, "{\"pairs\":[{\"station\":\"invented.1\"}]}"), ("Name", "one", "two"));

        var result = HistoryProtection.Redact(nameof(SurveyModel), changes, governingHidden: true, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: true, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes.ShouldBeNull();
        result.Redacted.ShouldContain("PlacementControlPoints");
    }

    [Fact]
    public void What_a_follow_link_is_recognised_by_never_reaches_the_timeline_and_its_life_does()
    {
        var changes = Changes(("TokenHash", null, "invented-hash"), ("ExpiresAt", null, "2026-01-02T00:00:00+00:00"));

        var result = HistoryProtection.Redact(nameof(TripTrackingShare), changes, governingHidden: false, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: true, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes!.ContainsKey("TokenHash").ShouldBeFalse();
        result.Changes!.ContainsKey("ExpiresAt").ShouldBeTrue();
    }

    [Fact]
    public void An_uploads_log_tail_never_reaches_the_timeline_and_the_rest_does_with_the_exact_view()
    {
        var changes = Changes(("LogTail", "invented log line", null), ("Status", "Failed", "Queued"));

        var result = HistoryProtection.Redact(nameof(SurveyUpload), changes, governingHidden: false, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: true, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes!.ContainsKey("LogTail").ShouldBeFalse();
        result.Changes.ContainsKey("Status").ShouldBeTrue();
    }

    [Fact]
    public void Survey_compilation_figures_kept_when_caller_can_view_exact()
    {
        var changes = Changes(("LoopCount", null, "26"), ("TotalLengthM", null, "4605.77"));

        var result = HistoryProtection.Redact(nameof(SurveyCompilation), changes, governingHidden: false, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes!.ContainsKey("LoopCount").ShouldBeTrue();
        result.Changes.ContainsKey("TotalLengthM").ShouldBeTrue();
        result.Redacted.ShouldBeEmpty();
    }

    [Fact]
    public void Generic_feature_geometry_removed_when_under_a_protected_root()
    {
        var changes = Changes(("Geom", "POINT (25 45)", "POINT (26 46)"), ("Name", "a", "b"));

        var result = HistoryProtection.Redact("Feature:Generic", changes, governingHidden: true, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes!.ContainsKey("Name").ShouldBeTrue();
        result.Redacted.ShouldBe(["Geom"]);
        result.Changes.ToJsonString().ShouldNotContain("POINT");
    }

    [Fact]
    public void Feature_link_endpoints_removed_when_either_side_hidden()
    {
        var hidden = Guid.NewGuid();
        var changes = Changes(
            ("FromId", null, Guid.NewGuid().ToString()),
            ("ToId", null, hidden.ToString()),
            ("Note", null, "spring connection"));

        var result = HistoryProtection.Redact("FeatureLink", changes, governingHidden: false, id => id == hidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes!.ContainsKey("ToId").ShouldBeFalse();
        result.Changes.ContainsKey("FromId").ShouldBeTrue(); // that endpoint is not hidden
        result.Changes.ContainsKey("Note").ShouldBeTrue();
        result.Redacted.ShouldBe(["ToId"]);
    }

    [Fact]
    public void Feature_link_kept_when_both_sides_visible()
    {
        var changes = Changes(("FromId", null, Guid.NewGuid().ToString()), ("ToId", null, Guid.NewGuid().ToString()));

        var result = HistoryProtection.Redact("FeatureLink", changes, governingHidden: false, _ => false, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes!.Count.ShouldBe(2);
        result.Redacted.ShouldBeEmpty();
    }

    /// <summary>
    /// An attachment row names the document it pairs with exactly when the association rule
    /// says the pairing may be disclosed — and that is the only thing that decides it here.
    ///
    /// Both halves are asserted over the same row with the same protected ancestry, so the
    /// withheld case cannot pass on a build that had simply stopped looking at the flag, and
    /// the disclosed case cannot pass on one that had stopped redacting. This is where the
    /// timeline stopped having an opinion of its own: it used to withhold whenever the
    /// feature's location was hidden, whatever the installation had chosen and whatever the
    /// document behind the attachment was.
    /// </summary>
    [Fact]
    public void Attachment_names_its_document_exactly_when_the_association_may_be_disclosed()
    {
        var fileId = Guid.NewGuid().ToString();

        JsonObject Row() => Changes(
            ("FileId", null, fileId), ("Caption", null, "Entrance from the north"), ("SortOrder", null, "0"));

        // Withheld: the event stays — something was attached — while which document it was
        // does not.
        var hidden = HistoryProtection.Redact(
            "Attachment", Row(), governingHidden: true, NoLinkHidden, NoFeatureUnreadable, associationHidden: true, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);
        hidden.Redacted.Order().ShouldBe(["Caption", "FileId"]);
        hidden.Changes!.ContainsKey("FileId").ShouldBeFalse();
        hidden.Changes.ContainsKey("SortOrder").ShouldBeTrue();

        // Disclosed, with the location still protected: the pairing is a name, and naming it
        // is a decision the association rule takes, not this one.
        var shown = HistoryProtection.Redact(
            "Attachment", Row(), governingHidden: true, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);
        shown.Redacted.ShouldBeEmpty();
        shown.Changes!.Count.ShouldBe(3);
    }

    [Fact]
    public void ResLink_membership_names_no_link_in_a_protected_features_timeline()
    {
        var linkId = Guid.NewGuid().ToString();
        (string, string?, string?)[] props =
        [
            ("ResLinkId", null, linkId),
            ("FeatureId", null, Guid.NewGuid().ToString()),
            ("Note", null, "seen from the ridge"),
            ("AddedBy", null, Guid.NewGuid().ToString()),
            ("IsMain", null, "false"),
            ("SortOrder", null, "0"),
        ];

        // Hidden: the event stays — a membership changed — while which link it joined does
        // not, because that association is exactly what the live link reads withhold. The
        // timeline can consult neither the reveal setting nor the link's siblings, so it is
        // strictly more restrictive than the live answer, the only direction it may differ in.
        var hidden = HistoryProtection.Redact(
            "ResLinkMember", Changes(props), governingHidden: true, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);
        hidden.Redacted.Order().ShouldBe(["AddedBy", "Note", "ResLinkId"]);
        hidden.Changes!.ContainsKey("ResLinkId").ShouldBeFalse();
        hidden.Changes.ContainsKey("SortOrder").ShouldBeTrue();
        hidden.Changes.ToJsonString().ShouldNotContain(linkId);

        // And a caller who may place the feature exactly reads the whole row.
        var shown = HistoryProtection.Redact(
            "ResLinkMember", Changes(props), governingHidden: false, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);
        shown.Redacted.ShouldBeEmpty();
        shown.Changes!.ContainsKey("ResLinkId").ShouldBeTrue();
        shown.Changes.ContainsKey("Note").ShouldBeTrue();
    }

    /// <summary>
    /// A membership anchored to a moment of a tracked trip goes through the same door, without a
    /// line being added for it — which is a property of hanging the picture on a link rather than
    /// on the report row, not luck. The anchor is already in the membership's sensitive list (a
    /// payload can quote what it anchors to), so a moment travels to a reader of an unguarded
    /// timeline and is named as redacted, never silently dropped, in a guarded one.
    /// </summary>
    [Fact]
    public void A_moment_anchor_on_a_membership_is_redacted_by_name_in_a_guarded_timeline()
    {
        var moment = "2026-09-12T14:05:00.0000000Z";
        (string, string?, string?)[] props =
        [
            ("ResLinkId", null, Guid.NewGuid().ToString()),
            ("EntityType", null, "TripLog"),
            ("AnchorKind", null, "TripMoment"),
            ("Anchor", null, $$"""{"at":"{{moment}}"}"""),
            ("SortOrder", null, "0"),
        ];

        var hidden = HistoryProtection.Redact(
            "ResLinkMember", Changes(props), governingHidden: true, NoLinkHidden,
            NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false,
            memberHidden: NoMemberHidden);
        hidden.Redacted.ShouldContain("Anchor");
        hidden.Changes!.ToJsonString().ShouldNotContain(moment);
        // The event survives it: a membership changed, and when, is activity metadata.
        hidden.Changes.ContainsKey("AnchorKind").ShouldBeTrue();

        var shown = HistoryProtection.Redact(
            "ResLinkMember", Changes(props), governingHidden: false, NoLinkHidden,
            NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false,
            memberHidden: NoMemberHidden);
        shown.Redacted.ShouldBeEmpty();
        shown.Changes!.ToJsonString().ShouldContain(moment);
    }

    [Fact]
    public void A_trips_account_of_what_went_wrong_is_only_in_the_timeline_of_somebody_who_may_change_it()
    {
        var incident = "Wrong turn at the sump; Ana out of light on the way back.";
        (string, string?, string?)[] props =
        [
            ("Title", "Old title", "New title"),
            ("HadIncident", "false", "true"),
            ("Safety", null, $$"""{"incident_account":"{{incident}}"}"""),
            ("SafetySchemaVersion", null, "1"),
        ];

        // Withheld: the trip says that something went wrong — that is the fact a club counts,
        // and it stays — while what went wrong does not, because the live record withholds it
        // from the same caller and a diff would be the way around that.
        var reader = HistoryProtection.Redact(
            nameof(TripLog), Changes(props), governingHidden: false, NoLinkHidden,
            NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);
        reader.Redacted.ShouldBe(["Safety"]);
        reader.Changes!.ContainsKey("Safety").ShouldBeFalse();
        reader.Changes.ContainsKey("HadIncident").ShouldBeTrue();
        reader.Changes.ContainsKey("Title").ShouldBeTrue();
        reader.Changes.ToJsonString().ShouldNotContain(incident);

        // And whoever may change the trip reads the account, which is the half that proves the
        // rule is a rule about the audience and not about the field always being dropped.
        var writer = HistoryProtection.Redact(
            nameof(TripLog), Changes(props), governingHidden: false, NoLinkHidden,
            NoFeatureUnreadable, associationHidden: false, mayWriteSubject: true, peopleHidden: false, memberHidden: NoMemberHidden);
        writer.Redacted.ShouldBeEmpty();
        writer.Changes!.ToJsonString().ShouldContain(incident);
    }

    /// <summary>
    /// A camp's timeline is read by everybody who may read the camp, which is routinely a wider
    /// audience than the trips gathered into it — so a membership row names the trip only to
    /// somebody who may read that trip. Without this, an id the camp's trip listing and its
    /// roll-up both withhold arrives by a side door, which is the enumeration those two are
    /// composed to prevent.
    /// </summary>
    [Fact]
    public void Camp_membership_names_a_trip_only_to_somebody_who_may_read_it()
    {
        var closed = Guid.CreateVersion7();
        var open = Guid.CreateVersion7();
        var campId = Guid.CreateVersion7().ToString();

        JsonObject Joining(Guid tripId) => Changes(
            ("ExpeditionId", null, campId),
            ("TripLogId", null, tripId.ToString()),
            ("JoinedAt", null, "2026-07-18T09:00:00+00:00"));

        // Withheld: the event stays — a trip joined the camp, and when — while which trip it
        // was does not, and the camp it joined is the timeline's own subject.
        var hidden = HistoryProtection.Redact(
            nameof(ExpeditionTrip), Joining(closed), governingHidden: false, NoLinkHidden,
            NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: id => id == closed);
        hidden.Redacted.ShouldBe([nameof(ExpeditionTrip.TripLogId)]);
        hidden.Changes!.ContainsKey(nameof(ExpeditionTrip.TripLogId)).ShouldBeFalse();
        hidden.Changes.ToJsonString().ShouldNotContain(closed.ToString());
        hidden.Changes.ContainsKey("JoinedAt").ShouldBeTrue();
        hidden.Changes.ContainsKey("ExpeditionId").ShouldBeTrue();

        // And a trip the caller may read is named, which is what proves the removal is driven by
        // the predicate rather than by the property name.
        var shown = HistoryProtection.Redact(
            nameof(ExpeditionTrip), Joining(open), governingHidden: false, NoLinkHidden,
            NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: id => id == closed);
        shown.Redacted.ShouldBeEmpty();
        shown.Changes!.ToJsonString().ShouldContain(open.ToString());

        // A trip leaving discloses exactly as much as one joining, so the departure row is read
        // on the same side of the diff.
        var left = HistoryProtection.Redact(
            nameof(ExpeditionTrip),
            Changes(("ExpeditionId", campId, null), ("TripLogId", closed.ToString(), null)),
            governingHidden: false, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false,
            peopleHidden: false, memberHidden: id => id == closed);
        left.Redacted.ShouldBe([nameof(ExpeditionTrip.TripLogId)]);
        left.Changes?.ToJsonString().ShouldNotContain(closed.ToString());
    }

    /// <summary>
    /// The live roster is stricter than the camp that holds it: it answers a caller who may read
    /// the camp and may read people, and refuses the whole listing to the one who holds only the
    /// first. A roster row on the camp's timeline is read by everybody who may read the camp, so
    /// it says exactly what the live route says under the same condition — nothing — otherwise
    /// the timeline is the way around a refusal the roster route makes on purpose.
    /// </summary>
    [Fact]
    public void Camp_roster_names_a_person_only_to_somebody_who_may_read_people()
    {
        var caver = Guid.CreateVersion7();
        var campId = Guid.CreateVersion7().ToString();

        JsonObject Stay() => Changes(
            ("ExpeditionId", null, campId),
            ("CaverId", null, caver.ToString()),
            ("FromDate", null, "2026-07-18"),
            ("ToDate", null, "2026-07-25"));

        // Withheld: the whole stay goes, not only the name on it. The live route refuses the
        // listing outright and says why — rows with the names struck out would still say how many
        // people were there and when — so keeping the dates here would be the softer answer the
        // route deliberately does not give. The event that a stay was recorded remains.
        var hidden = HistoryProtection.Redact(
            nameof(ExpeditionRosterEntry), Stay(), governingHidden: false, NoLinkHidden,
            NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: true, memberHidden: NoMemberHidden);
        hidden.Changes.ShouldBeNull();
        hidden.Redacted.ShouldBe(
            ["ExpeditionId", nameof(ExpeditionRosterEntry.CaverId), "FromDate", "ToDate"],
            ignoreOrder: true);

        // A per-person note is free text on the row beside the name, so it is the property that
        // most often gives back the identity the redaction removed. It goes with the rest.
        var noteOnly = HistoryProtection.Redact(
            nameof(ExpeditionRosterEntry),
            Changes(("Note", "half days only", "drove the van")),
            governingHidden: false, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false,
            peopleHidden: true, memberHidden: NoMemberHidden);
        noteOnly.Changes.ShouldBeNull();
        noteOnly.Redacted.ShouldBe(["Note"]);

        // And a caller who may read people is told everything, which is what proves the removal
        // is driven by the right rather than by the entity type.
        var shown = HistoryProtection.Redact(
            nameof(ExpeditionRosterEntry), Stay(), governingHidden: false, NoLinkHidden,
            NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);
        shown.Redacted.ShouldBeEmpty();
        shown.Changes!.ToJsonString().ShouldContain(caver.ToString());
        shown.Changes.ContainsKey("FromDate").ShouldBeTrue();

        // Somebody removed from the roster discloses exactly as much as somebody added, so the
        // departure row is read on the same side of the diff.
        var removed = HistoryProtection.Redact(
            nameof(ExpeditionRosterEntry),
            Changes(("ExpeditionId", campId, null), ("CaverId", caver.ToString(), null)),
            governingHidden: false, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false,
            peopleHidden: true, memberHidden: NoMemberHidden);
        removed.Changes.ShouldBeNull();
        removed.Redacted.ShouldContain(nameof(ExpeditionRosterEntry.CaverId));
    }

    [Fact]
    public void An_invitation_s_change_repeats_only_what_its_list_shows_now()
    {
        var caver = Guid.CreateVersion7();
        var answered = new DateTimeOffset(2026, 5, 1, 9, 30, 0, TimeSpan.Zero).AddTicks(1234567);
        // As the database gives the moment back: to the microsecond.
        var row = new TripInvitation
        {
            CaverId = caver,
            Response = TripInvitationResponse.Yes,
            Note = "second",
            RespondedAt = answered.AddTicks(-7),
        };
        JsonObject Entry() => Changes(
            ("CaverId", null, caver.ToString()),
            ("Response", "no", "yes"),
            ("Note", "first", "second"),
            ("RespondedAt", null, answered.ToString("O")),
            ("SelectedAt", null, answered.ToString("O")));

        var reader = Invitation(Entry(), mayWriteSubject: false, row);
        reader.Changes.ShouldNotBeNull();
        reader.Changes!["Response"]!["new"]!.GetValue<string>().ShouldBe("yes");
        reader.Changes["Response"]!.AsObject().ContainsKey("old").ShouldBeFalse();
        reader.Changes["Note"]!.AsObject().ContainsKey("old").ShouldBeFalse();
        reader.Changes.ContainsKey("CaverId").ShouldBeTrue();
        reader.Changes.ContainsKey("RespondedAt").ShouldBeTrue();
        // Picked then, and not picked now: the list says nothing of it.
        reader.Redacted.ShouldBe(["SelectedAt"]);

        // An older change of the same row states an answer that no longer stands.
        var older = Invitation(Changes(("Note", null, "first"), ("Response", "pending", "no")), mayWriteSubject: false, row);
        older.Changes.ShouldBeNull();
        older.Redacted.ShouldBe(["Note", "Response"], ignoreOrder: true);

        // Whoever runs it reads the change as it was written.
        var organiser = Invitation(Entry(), mayWriteSubject: true, null);
        organiser.Redacted.ShouldBeEmpty();
        organiser.Changes!["Note"]!["old"]!.GetValue<string>().ShouldBe("first");
    }

    [Fact]
    public void An_invitation_no_longer_on_the_list_says_nothing_of_whom_or_what_it_was()
    {
        var gone = Invitation(
            Changes(("InvitedAt", null, "2026-05-01T09:30:00+00:00")), mayWriteSubject: false, null);

        gone.Changes.ShouldBeNull();
        // The same names whatever moved, so the names do not say what kind of change it was.
        gone.Redacted.ShouldBe(["CaverId", "Response", "Note"]);
    }

    private static RedactionResult Invitation(JsonObject changes, bool mayWriteSubject, TripInvitation? onTheList) =>
        HistoryProtection.Redact(
            nameof(TripInvitation), changes, governingHidden: false, NoLinkHidden, NoFeatureUnreadable, associationHidden: false,
            mayWriteSubject, peopleHidden: false, memberHidden: NoMemberHidden, onTheList);

    [Theory]
    [InlineData(nameof(Geofile))]
    [InlineData(nameof(GeoreferencedMap))]
    [InlineData("Feature:CaveEntrance")]
    [InlineData("Feature:Centerline")]
    [InlineData("AKindAddedLater")]
    public void A_feature_a_row_names_is_told_only_to_whom_may_read_it(string entityType)
    {
        var kept = Guid.NewGuid();
        var open = Guid.NewGuid();
        var changes = Changes(("Name", "a", "b"), (nameof(CaveEntrance.CaveFeatureId), kept.ToString(), open.ToString()));

        // On either side of the change, and then both sides go: which of them was kept is not said.
        var result = Named(entityType, changes, unreadable: id => id == kept, unplaced: _ => false);
        result.Changes!.ContainsKey("Name").ShouldBeTrue();
        result.Changes.ToJsonString().ShouldNotContain(open.ToString());
        result.Redacted.ShouldBe([nameof(CaveEntrance.CaveFeatureId)]);

        var told = Changes((nameof(CaveEntrance.CaveFeatureId), null, open.ToString()));
        var shown = Named(entityType, told, unreadable: id => id == kept, unplaced: _ => false);
        shown.Changes!.ToJsonString().ShouldContain(open.ToString());
        shown.Redacted.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(nameof(Geofile), true)]
    [InlineData(nameof(GeoreferencedMap), true)]
    [InlineData(nameof(FeatureLink), true)]
    [InlineData("Feature:CaveEntrance", false)]
    public void What_is_drawn_on_the_ground_names_only_a_feature_the_caller_may_place(string entityType, bool withheld)
    {
        var cave = Guid.NewGuid();
        var property = entityType == nameof(FeatureLink) ? nameof(FeatureLink.ToId) : nameof(CaveEntrance.CaveFeatureId);

        var result = Named(
            entityType, Changes(("Name", "a", "b"), (property, cave.ToString(), null)), unreadable: _ => false, unplaced: id => id == cave);

        result.Changes!.ContainsKey(property).ShouldBe(!withheld);
        result.Redacted.Contains(property).ShouldBe(withheld);
    }

    [Fact]
    public void The_features_a_change_names_are_read_off_both_of_its_sides()
    {
        var (before, after, linked) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        HistoryProtection.NamedFeatureIds(Changes(
                (nameof(Geofile.CaveFeatureId), before.ToString(), after.ToString()),
                (nameof(FeatureLink.FromId), null, linked.ToString()),
                ("OwnerUserId", null, Guid.NewGuid().ToString()),
                ("Name", "a", "b")))
            .ShouldBe([before, after, linked], ignoreOrder: true);
        HistoryProtection.NamedFeatureIds(null).ShouldBeEmpty();
    }

    private static RedactionResult Named(
        string entityType, JsonObject changes, Func<Guid, bool> unreadable, Func<Guid, bool> unplaced) =>
        HistoryProtection.Redact(
            entityType, changes, governingHidden: false, unplaced, unreadable, associationHidden: false,
            mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);

    [Fact]
    public void Null_changes_pass_through()
    {
        var result = HistoryProtection.Redact("Feature:Cave", null, governingHidden: true, NoLinkHidden, NoFeatureUnreadable, associationHidden: false, mayWriteSubject: false, peopleHidden: false, memberHidden: NoMemberHidden);

        result.Changes.ShouldBeNull();
        result.Redacted.ShouldBeEmpty();
    }
}
