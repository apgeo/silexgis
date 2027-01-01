// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Trips;

namespace SilexGis.Domain.Geo;

/// <summary>
/// Protection-of-history: the audit trail records precise coordinates (geometry as WKT) and
/// other location-revealing fields in its change diffs. This mirrors the live-DTO masking
/// (see <see cref="LocationProtection"/>) for historical values, so a caller who may not
/// view a protected feature's exact location cannot recover it from the timeline either.
/// <para>
/// Feature-world rows arrive with kind-qualified types ("Feature:Cave", …, see
/// <see cref="FeatureAudit"/>) and carry the merged supertype+subtype diff, so each case
/// below covers both parts of the aggregate.
/// </para>
/// <para>
/// Redacted properties are <em>removed</em> from the payload (no masked placeholder that could
/// leak shape or length) and named so the UI can show an honest "hidden (protected location)"
/// row — the event itself (who, when, "Geom changed") is activity metadata, not location data,
/// and stays visible.
/// </para>
/// <para>
/// <b>Current protection state governs.</b> Redaction follows the present protected-ancestor
/// set and the caller's present grants, not the state at each row's timestamp (which the
/// diffs cannot reconstruct, and which would leak during the pre-protection window anyway —
/// and which the owner confirmed for re-parenting: moving a subtree under a protected root
/// retroactively hides its coordinate history).
/// </para>
/// </summary>
public static class HistoryProtection
{
    // Derived/bookkeeping props that are never interesting in a timeline; dropped silently
    // (not counted as protection-redacted). The cave feature's Geom is the derived
    // main-entrance cache — location data, removed for everyone as defence in depth (the
    // entrance's own row carries the governed original). AncestorIds/IsProtectedEffective
    // are write-service bookkeeping. The schema-version stamps record which version of a
    // kind's schema a row was validated against — a number the write path moves on its own,
    // so a reader would see it change without anyone having changed anything.
    private static readonly string[] AlwaysNoise =
        ["CreatedAt", "UpdatedAt", nameof(Feature.AncestorIds), nameof(Feature.IsProtectedEffective),
         nameof(Feature.PropertiesSchemaVersion), nameof(Document.MetadataSchemaVersion),
         nameof(TripLog.FieldDataSchemaVersion), nameof(TripLog.LogisticsSchemaVersion),
         nameof(TripLog.SafetySchemaVersion)];
    private static readonly string[] CaveNoise = [nameof(Cave.EntranceCount), nameof(Feature.Geom)];

    // A stored file's created/deleted snapshot carries its EXIF capture point (Geom), the raw
    // metadata jsonb (which may itself hold GPS EXIF tags) and the internal storage path. A file
    // is a polymorphic child with no governing feature resolvable here, and its geotag IS
    // location data — so drop all three for everyone (defence in depth), never emitted in any
    // timeline. The page count joins them as bookkeeping rather than as protection: it is
    // filled in by whatever reads the file, so it moves without a person having done anything.
    // The text-extraction state and its error are there for the same reason: they are a
    // background reader's progress notes, and a timeline of them would record the queue's
    // scheduling rather than anybody's decision.
    private static readonly string[] FileNoise =
        [nameof(StoredFile.Geom), nameof(StoredFile.Metadata), nameof(StoredFile.StoragePath),
         nameof(StoredFile.PageCount), nameof(StoredFile.TextExtraction),
         nameof(StoredFile.TextExtractionError)];

    // Coordinate-bearing fields, mirroring the live DTO masking exactly. Named via nameof so a
    // property rename is a compile error here rather than a silent redaction (location) leak.
    private static readonly string[] CaveSensitive =
        [nameof(Cave.ClosestAddress), nameof(Cave.LandRegistryNumber), nameof(Cave.LocationNotes),
         // The height of the main entrance: a part of its position, unlike the lengths and depths.
         nameof(Cave.Altitude)];
    private static readonly string[] EntranceSensitive =
        [nameof(Feature.Geom), nameof(CaveEntrance.Altitude), nameof(CaveEntrance.PositionQuality)];

    // Which document is attached to a feature is the association, and whether a caller is
    // told it is decided by one rule that lives beside this one. The timeline does not
    // re-derive that decision — a second copy of it is how one surface comes to disagree
    // with the others — it is handed the answer and removes the pairing when the answer is
    // that the pairing is withheld.
    private static readonly string[] AttachmentSensitive =
        [nameof(Attachment.FileId), nameof(Attachment.Caption)];

    // A resource-link membership rooted at a feature is the same association stated the
    // other way around: which links name a guarded feature is what the live link reads
    // withhold from callers without exact view. Those reads can weigh the installation's
    // reveal setting and the link's sibling members; an audit row carries neither, so a
    // hidden timeline keeps the event — a membership changed — and names no link at all.
    // The note and the adder travel with the membership they describe, and the anchor
    // fields join them as defence in depth (a feature membership is whole-only today, but
    // a payload can quote and a pin can route, so neither may outlive that rule here).
    private static readonly string[] ResLinkMemberSensitive =
        [nameof(ResLinkMember.ResLinkId), nameof(ResLinkMember.Note), nameof(ResLinkMember.AddedBy),
         nameof(ResLinkMember.Anchor), nameof(ResLinkMember.AnchorFileId)];

    // A tracking report's station name, depth and model — and the tracking config's
    // reference station and filter prefixes — are station vocabulary of a cave the timeline
    // cannot resolve protection for (the row's cave snapshot is data, not ancestry this
    // reader walks). The live tracking reads answer positions to whoever holds exact view;
    // the timeline keeps the event — a report landed, a config changed — and names no
    // station for anyone, the StoredFile.Geom defence-in-depth stance.
    //
    // These names are matched against keys already written into history rows, so renaming an
    // audited property is only half done when this file compiles again: the rows written before
    // the rename still carry the old key, and a name this list no longer mentions is a name the
    // timeline stops dropping. The migration that renames the column renames the key in those
    // rows with it, which is what keeps one spelling here sufficient.
    private static readonly string[] TripPositionEventNoise =
        [nameof(TripPositionEvent.ViewerStationName), nameof(TripPositionEvent.ViewerToStationName),
         nameof(TripPositionEvent.DepthEnteredM),
         nameof(TripPositionEvent.SurveyModelId), nameof(TripPositionEvent.CaveFeatureId)];
    private static readonly string[] TripTrackingNoise =
        [nameof(Entities.TripTracking.ReferenceStationName), nameof(Entities.TripTracking.DepthFilter),
         nameof(Entities.TripTracking.SurveyModelId), nameof(Entities.TripTracking.CaveFeatureId)];

    // What a follow link's address is recognised by. It says nothing to a reader of the timeline,
    // which keeps that the link was made, how long it works and when it was taken back.
    private static readonly string[] TripTrackingShareNoise = [nameof(TripTrackingShare.TokenHash)];

    // A compiler's log tail is told only to the cave's writers: station names and fixed
    // coordinates appear in it. The timeline has no per-row answer to "may this caller write the
    // cave", so the tail never appears in it for anybody; its writes are direct updates and do
    // not reach the audit trail in the first place, and this keeps it out should one ever be a
    // tracked save.
    private static readonly string[] SurveyUploadNoise = [nameof(SurveyUpload.LogTail)];

    /// <summary>
    /// Every property by which a history row can name a feature, whatever kind of row it is.
    /// </summary>
    /// <remarks>
    /// Naming a feature is a read of it. A timeline is opened on the strength of reading its own
    /// entity, and that says nothing about the features its rows name: an entrance somebody was
    /// shown by a rule of its own names the cave kept from them, and a layer or a map sheet names
    /// the caves it was tied to before. So each of these is told only to a caller who may read the
    /// feature it names, on every row alike. By name rather than by kind of row, so that a kind
    /// added later is covered by using the name the others use; a test compares the list with the
    /// properties the audited kinds have.
    /// </remarks>
    public static readonly IReadOnlyList<string> FeatureReferences =
        [nameof(FeatureLink.FromId), nameof(FeatureLink.ToId), nameof(ResLinkMember.FeatureId),
         nameof(CaveEntrance.CaveFeatureId), nameof(TripRecordingPoint.PlaceFeatureId)];

    // Rows that carry a position of their own, or draw one: a link's two ends, an uploaded layer, a
    // map sheet. Naming a feature on them places it by proximity, so beside reading the feature the
    // caller must be able to place it — the two questions a trip's list of caves asks. A row that
    // is itself part of a cave names it without placing it any better than the page of that part
    // does, and is asked the first question alone.
    private static readonly string[] PlacesWhatItNames =
        [nameof(FeatureLink), nameof(Geofile), nameof(GeoreferencedMap)];

    private static readonly string FeatureCave = FeatureAudit.TypeName(FeatureKind.Cave);
    private static readonly string FeatureEntrance = FeatureAudit.TypeName(FeatureKind.CaveEntrance);
    private static readonly string FeatureCenterline = FeatureAudit.TypeName(FeatureKind.Centerline);
    private static readonly string FeatureGeneric = FeatureAudit.TypeName(FeatureKind.Generic);

    /// <summary>Property names dropped as noise for the given entity type (never shown).</summary>
    public static IReadOnlyList<string> NoiseFor(string entityType) =>
        entityType == FeatureCave ? [.. AlwaysNoise, .. CaveNoise]
        : entityType == nameof(StoredFile) ? [.. AlwaysNoise, .. FileNoise]
        : entityType == nameof(TripPositionEvent) ? [.. AlwaysNoise, .. TripPositionEventNoise]
        : entityType == nameof(Entities.TripTracking) ? [.. AlwaysNoise, .. TripTrackingNoise]
        : entityType == nameof(TripTrackingShare) ? [.. AlwaysNoise, .. TripTrackingShareNoise]
        : entityType == nameof(SurveyUpload) ? [.. AlwaysNoise, .. SurveyUploadNoise]
        : AlwaysNoise;

    /// <summary>Every feature a change set names in <see cref="FeatureReferences"/>, on either side of the change.</summary>
    public static IEnumerable<Guid> NamedFeatureIds(JsonObject? changes)
    {
        foreach (var reference in FeatureReferences)
        {
            if (changes?[reference] is not JsonObject pair)
            {
                continue;
            }

            foreach (var side in new[] { pair["old"], pair["new"] })
            {
                if (IdOf(side) is { } id)
                {
                    yield return id;
                }
            }
        }
    }

    /// <summary>
    /// Strips noise and — when the row's protected ancestry denies the caller exact view —
    /// the location-revealing properties from one history row's change set.
    /// </summary>
    /// <param name="entityType">Audit type name of the row ("Feature:Cave", "SurveyModel", …).</param>
    /// <param name="changes">Parsed change JSON (mutated in place); null when the row has none.</param>
    /// <param name="governingHidden">
    /// The row's protected ancestry (its own protection root or any protected ancestor)
    /// denies the caller exact view.
    /// </param>
    /// <param name="linkTargetHidden">
    /// Predicate over a referenced feature id: whether a locating link to it must be hidden
    /// (for rows that merely reference a protected feature and carry a position of their own —
    /// feature links, layers, map sheets).
    /// </param>
    /// <param name="featureUnreadable">
    /// Predicate over a referenced feature id: whether this caller may not read the feature at
    /// all, as its own page would answer them — asked of every reference in
    /// <see cref="FeatureReferences"/>, on every kind of row.
    /// </param>
    /// <param name="associationHidden">
    /// Whether the caller is kept from being told what this row's attachment points at, as
    /// the association rule decides it — which weighs the installation's reveal setting and
    /// whether the document behind the attachment carries coordinates of its own. Passed in
    /// rather than derived here, so the timeline and the live surfaces cannot come to
    /// different answers about the same pairing. Also true when the caller may not read the
    /// document itself, which the live list of attachments leaves out whole: its caption says
    /// what it is about. Ignored for every other entity type.
    /// </param>
    /// <param name="mayWriteSubject">
    /// Whether the caller may change the entity this timeline is about. Some rows hold a part
    /// that is told to a narrower audience than the row itself — a trip's account of what went
    /// wrong names identifiable people making mistakes — and reading it out of a diff would be
    /// a way around the live rule. Passed in for the same reason the association answer is:
    /// the timeline does not re-derive a disclosure decision, it is handed the answer.
    /// Ignored for every entity type that has no such part.
    /// </param>
    /// <param name="peopleHidden">
    /// Whether this caller may not read people at all. Asked as one flag rather than per id
    /// because that is the shape of the right: reading people is held across the board or not
    /// held, which is exactly the question the live roster asks before it will answer at all. A
    /// caller who fails it is refused the whole roster listing — and a roster row on the camp's
    /// timeline carries the same stay, so keeping its dates, its note and its role while striking
    /// out the person would still say how many people were at the camp and when, and a per-person
    /// note frequently names the person the redaction just removed. The row's whole change set
    /// goes; the event stays, so the page can show an honest hidden row.
    /// </param>
    /// <param name="memberHidden">
    /// Predicate over an id a camp's membership row names — the trip it joined — answering whether
    /// this caller may not read that trip. Those rows are rooted at the camp, so they reach
    /// everybody who may read the camp, an audience wider than the trips gathered into it, each
    /// governed in its own right. The camp's own listing withholds what the caller may not read,
    /// and the timeline says the same thing rather than handing the id over by a side door.
    /// </param>
    /// <param name="invitationOnTheList">
    /// For an invitation's row: the invitation as the list of its trip or event would show it to
    /// this caller now, or null when that list would not show it. Left out, the row is withheld from
    /// everybody but whoever may change the trip or event. Ignored for every other entity type.
    /// </param>
    /// <param name="drawnPointsHidden">
    /// For a trip's or a camp's own row: whether this caller is shown the points somebody drew on it
    /// on the protection grid instead of where they are, as <see cref="DrawnPointProtection"/>
    /// decides it. A change of a shape that was or became a point is then named and not quoted; a
    /// line or an area is quoted, as it is served. Left out, the points are withheld. Ignored for
    /// every other entity type.
    /// </param>
    public static RedactionResult Redact(
        string entityType,
        JsonObject? changes,
        bool governingHidden,
        Func<Guid, bool> linkTargetHidden,
        Func<Guid, bool> featureUnreadable,
        bool associationHidden,
        bool mayWriteSubject,
        bool peopleHidden,
        Func<Guid, bool> memberHidden,
        TripInvitation? invitationOnTheList = null,
        bool drawnPointsHidden = true)
    {
        if (changes is null)
        {
            return new RedactionResult(null, []);
        }

        foreach (var key in NoiseFor(entityType))
        {
            changes.Remove(key);
        }

        var redacted = new List<string>();
        var placesWhatItNames = PlacesWhatItNames.Contains(entityType);
        foreach (var reference in FeatureReferences)
        {
            RemoveHiddenReference(
                changes, reference, id => featureUnreadable(id) || (placesWhatItNames && linkTargetHidden(id)), redacted);
        }

        if (entityType == FeatureCave)
        {
            if (governingHidden)
            {
                RemoveNamed(changes, CaveSensitive, redacted);
            }
        }
        else if (entityType == FeatureEntrance)
        {
            if (governingHidden)
            {
                RemoveNamed(changes, EntranceSensitive, redacted);
            }
        }
        else if (entityType == FeatureCenterline
            || entityType == nameof(SurveyModel)
            || entityType == nameof(SurveyCompilation)
            || entityType == nameof(CaveSurvey)
            || entityType == nameof(SurveyUpload))
        {
            // Survey-borne rows in a protected timeline: when hidden, drop the whole payload
            // but keep the event. These rows only reach a caller who already failed the
            // exact-location check. A compilation's figures, a survey's title or an upload's
            // status are not themselves a position, but they are only readable through survey
            // records that are withheld whole from that caller, and they inherit that gate
            // rather than getting a looser one — the timeline must not become the one surface
            // that hands over what the others refuse.
            if (governingHidden && changes.Count > 0)
            {
                redacted.AddRange(changes.Select(kv => kv.Key));
                return new RedactionResult(null, redacted);
            }
        }
        else if (entityType == FeatureGeneric)
        {
            // A generic feature under a protected root: its geometry is governed by the
            // ancestry like any descendant (snap/withhold live; here: removed when hidden).
            if (governingHidden)
            {
                RemoveNamed(changes, [nameof(Feature.Geom)], redacted);
            }
        }
        else if (entityType == nameof(Attachment))
        {
            if (associationHidden)
            {
                RemoveNamed(changes, AttachmentSensitive, redacted);
            }
        }
        else if (entityType == nameof(ResLinkMember))
        {
            if (governingHidden)
            {
                RemoveNamed(changes, ResLinkMemberSensitive, redacted);
            }
        }
        else if (entityType == nameof(TripLog))
        {
            // The trip's account of what went wrong is told only to whoever may change the
            // trip, so a diff of it is too — otherwise the timeline would hand a read-only
            // caller the very text the record withholds from them. Named rather than dropped
            // as noise, so the page can show an honest "hidden" row instead of pretending the
            // edit never happened.
            if (!mayWriteSubject)
            {
                RemoveNamed(changes, TripDisclosure.WriterOnly, redacted);
            }

            if (drawnPointsHidden)
            {
                RemoveDrawnPoints(changes, nameof(TripLog.Geom), redacted);
                RemoveDrawnPoints(changes, nameof(TripLog.MeetingGeom), redacted);
            }
        }
        else if (entityType == nameof(Expedition))
        {
            if (drawnPointsHidden)
            {
                RemoveDrawnPoints(changes, nameof(Expedition.Geom), redacted);
            }
        }
        else if (entityType == nameof(ExpeditionTrip))
        {
            // Which trip joined or left, named only to somebody who may read that trip. The row
            // hangs on the camp, and a camp is routinely readable by a wider audience than the
            // trips in it; the event — a membership changed, and when — is activity metadata and
            // stays, exactly as it does for a hidden resource-link membership.
            RemoveHiddenReference(changes, nameof(ExpeditionTrip.TripLogId), memberHidden, redacted);
        }
        else if (entityType == nameof(ExpeditionRosterEntry))
        {
            // Who was at the camp, and every other thing the stay records, told only to somebody
            // who may read people at all. The live roster is stricter than the camp itself on
            // purpose — it answers a caller who holds the read over the camp and the read over
            // people, and refuses the one who holds only the first, giving as its reason that rows
            // with the names struck out would still say how many people were there and when. The
            // timeline is the same rows, so it withholds the same thing: the whole change set
            // goes, not just the id. Anything less and the free-text note beside the id — "half
            // days only, drove the van" — hands back the identity the redaction just removed.
            if (peopleHidden && changes.Count > 0)
            {
                redacted.AddRange(changes.Select(kv => kv.Key));
                return new RedactionResult(null, redacted);
            }
        }
        else if (entityType == nameof(TripInvitation))
        {
            // Who was asked, what they said and the note beside it. Whoever runs the trip or event
            // reads every change of it; everybody else reads what its list shows them now, because
            // an answer somebody has since replaced, and an invitation no longer on the list, are
            // told by no list and must not be told by its history either.
            if (!mayWriteSubject)
            {
                // Taking somebody off the list is told to whoever edits it, so for anybody else such
                // a change is withheld whole even when the person has been asked again since, and the
                // asking again does not say what it undid.
                var withdrawal = changes[nameof(TripInvitation.WithdrawnAt)] is JsonObject pair && pair["new"] is not null;
                if (invitationOnTheList is null || withdrawal)
                {
                    return new RedactionResult(null, TripInvitationDisclosure.WithheldNames);
                }

                changes.Remove(nameof(TripInvitation.WithdrawnAt));
                changes.Remove(nameof(TripInvitation.WithdrawnByUserId));
                KeepWhatTheListStates(changes, invitationOnTheList, redacted);
            }
        }

        return new RedactionResult(changes.Count == 0 ? null : changes, redacted);
    }

    // A field whose new value is the one standing keeps it. The earlier value goes unless it was
    // nothing at all, and the side is left out rather than emptied: an empty one would state that
    // there was nothing before.
    private static void KeepWhatTheListStates(JsonObject changes, TripInvitation row, List<string> redacted)
    {
        foreach (var name in changes.Select(kv => kv.Key).ToList())
        {
            if (changes[name] is not JsonObject pair || !TripInvitationDisclosure.IsStated(row, name, pair["new"]))
            {
                changes.Remove(name);
                redacted.Add(name);
            }
            else if (pair["old"] is not null && !TripInvitationDisclosure.IsStated(row, name, pair["old"]))
            {
                pair.Remove("old");
            }
        }
    }

    private static void RemoveNamed(JsonObject changes, string[] names, List<string> redacted)
    {
        foreach (var name in names)
        {
            if (changes.Remove(name))
            {
                redacted.Add(name);
            }
        }
    }

    // The shapes recorded in full whoever reads them. Anything else — a point, several, a kind
    // nobody thought of here — counts as holding a point.
    private static readonly string[] ExtendedShapes = ["LINESTRING", "MULTILINESTRING", "POLYGON", "MULTIPOLYGON"];

    // Removes a drawn shape when it was a point on either side of the change. Both sides go
    // together: the side left over would say which way the position moved.
    private static void RemoveDrawnPoints(JsonObject changes, string property, List<string> redacted)
    {
        if (changes[property] is JsonObject pair
            && (MayHoldPoint(pair["old"]) || MayHoldPoint(pair["new"]))
            && changes.Remove(property))
        {
            redacted.Add(property);
        }
    }

    private static bool MayHoldPoint(JsonNode? side)
    {
        // Nothing, or the summary a long shape is recorded as, which holds no position.
        if (side is null or JsonObject)
        {
            return false;
        }

        // Well-known text, with or without its reference system in front of it.
        var text = side is JsonValue value && value.TryGetValue<string>(out var written) ? written : string.Empty;
        var shape = text[(text.IndexOf(';', StringComparison.Ordinal) + 1)..].TrimStart();
        var kind = new string([.. shape.TakeWhile(char.IsLetter)]);
        return !ExtendedShapes.Contains(kind, StringComparer.OrdinalIgnoreCase);
    }

    // Removes an id-bearing property when either the old or the new thing it names must be hidden:
    // both sides go, since one kept beside a missing other would say that the other was withheld
    // and which change withheld it.
    private static void RemoveHiddenReference(
        JsonObject changes, string property, Func<Guid, bool> hidden, List<string> redacted)
    {
        if (changes[property] is not JsonObject pair)
        {
            return;
        }

        if ((ReferencedHidden(pair["old"], hidden) || ReferencedHidden(pair["new"], hidden))
            && changes.Remove(property))
        {
            redacted.Add(property);
        }
    }

    private static bool ReferencedHidden(JsonNode? side, Func<Guid, bool> hidden) =>
        IdOf(side) is { } id && hidden(id);

    private static Guid? IdOf(JsonNode? side) =>
        side is JsonValue value && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var id) ? id : null;
}

/// <summary>Outcome of <see cref="HistoryProtection.Redact"/>: the surviving change set and the removed property names.</summary>
public sealed record RedactionResult(JsonObject? Changes, IReadOnlyList<string> Redacted);
