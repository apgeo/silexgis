// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Permissions;

/// <summary>
/// Resolves, for the entries that reach one caller, the documents a cave deny among them
/// withholds and for which actions — the storage half of <see cref="CaveDenyReach"/>, read once
/// per context, by the first question it is asked about a document, so every decision, list and
/// search of the request asks the same answer and none of them pays for it again.
/// </summary>
/// <remarks>
/// <para>
/// A document's ties are every place this application records that a document is of something,
/// gathered in <see cref="Ties"/>: an attachment of a file of any of its versions — to the cave,
/// an entrance, any feature inside it, or to something that is not a feature at all, which counts as a tie
/// elsewhere unless that something is itself of one cave (a map layer, a map sheet, a phone's
/// recording and its scans) — and every column that names the cave a document was made for. A new
/// such column is a new tie and belongs there; a document whose only link to a cave is missing from
/// it stays open to the person the cave is denied to.
/// </para>
/// <para>
/// A report filed on a trip or a camp is the one document read the other way, by what it names
/// rather than what it hangs on (<see cref="Named"/>): the trip's or the camp's own attachment
/// keeps it by its ties, and one denied cave among the ones it names withholds it all the same.
/// A write-up the application made says on its own row which trip or camp it is of, so it is
/// still read that way after a newer one took its place and it hangs on nothing. A drawing saved
/// out of a linked repository's build is read that way too: its file may draw every cave the build
/// covered, so one denied cave among them withholds it, whatever it hangs on.
/// </para>
/// <para>
/// Costs nothing for a caller no cave deny reaches, which is nearly every caller, nor for a
/// request that asks about no document. Otherwise it costs one read of the features inside the
/// denied caves, two reads of the ties — first the documents tied to one of those features, then
/// every tie of those documents — and two of what reports name, in the same order. What it holds
/// is bounded by what the denied caves hold and by the reports of the trips into them.
/// </para>
/// </remarks>
internal static class CaveDeniedDocuments
{
    /// <summary>One recorded link of a document: a feature, or something else (null).</summary>
    private sealed class Tie
    {
        public Guid DocumentId { get; init; }

        public Guid? FeatureId { get; init; }
    }

    /// <summary>A <see cref="Tie"/>, with the layer or the map sheet it goes through when the document hangs on one.</summary>
    private sealed class HungTie
    {
        public Guid DocumentId { get; init; }

        public Guid? FeatureId { get; init; }

        public Guid? LayerId { get; init; }
    }

    private static readonly Dictionary<Guid, AccessAction> None = [];

    /// <remarks>
    /// Not asynchronous on purpose. The rule is asked in places that cannot wait — a decision
    /// about one row, a filter being composed — and making the caller prepare the answer first
    /// would make forgetting to do so an open door. It is a handful of indexed reads, once per
    /// request, for the few callers a cave deny reaches.
    /// </remarks>
    public static IReadOnlyDictionary<Guid, AccessAction> Resolve(
        SilexGisDbContext db, IReadOnlyList<AccessEntrySnapshot> entries)
    {
        var caves = entries.Where(e => e.ReachesCaveContents).Select(e => e.ScopeFeatureId!.Value).Distinct().ToArray();
        if (caves.Length == 0)
        {
            return None;
        }

        // A feature's ancestor array holds the feature itself, so this reads the caves as well as
        // what they contain. The bin is read too: a part in the bin is still the cave's.
        var inside = db.Features.AsNoTracking().IgnoreQueryFilters()
            .Where(f => f.AncestorIds.Any(a => caves.Contains(a)))
            .Select(f => new { f.Id, f.AncestorIds })
            .ToList();
        var deniedOn = new Dictionary<Guid, AccessAction>();
        foreach (var feature in inside)
        {
            var denied = CaveDenyReach.DeniedOnFeature(feature.Id, feature.AncestorIds, entries);
            if (denied != AccessAction.None)
            {
                deniedOn[feature.Id] = denied;
            }
        }

        if (deniedOn.Count == 0)
        {
            return None;
        }

        Guid[] deniedFeatures = [.. deniedOn.Keys];
        AccessAction DeniedOn(Guid? feature) =>
            feature is { } id && deniedOn.TryGetValue(id, out var denied) ? denied : AccessAction.None;

        var withheld = new Dictionary<Guid, AccessAction>();
        var candidates = Ties(db)
            .Where(t => t.FeatureId != null && deniedFeatures.Contains(t.FeatureId.Value))
            .Select(t => t.DocumentId)
            .Distinct()
            .ToList();
        if (candidates.Count > 0)
        {
            var ties = Ties(db)
                .Where(t => candidates.Contains(t.DocumentId))
                .Select(t => new { t.DocumentId, t.FeatureId, t.LayerId })
                .ToList();
            foreach (var document in ties.GroupBy(t => t.DocumentId))
            {
                // A layer or a sheet is one tie however many caves it draws, and denies what any of them denies.
                var layers = document.Where(t => t.LayerId != null).GroupBy(t => t.LayerId)
                    .Select(layer => layer.Aggregate(AccessAction.None, (denied, t) => denied | DeniedOn(t.FeatureId)));
                var actions = CaveDenyReach.WithheldOverTies(
                    [.. document.Where(t => t.LayerId == null).Select(t => DeniedOn(t.FeatureId)), .. layers]);
                if (actions != AccessAction.None)
                {
                    withheld[document.Key] = actions;
                }
            }
        }

        // The reports naming one of the denied features, then everything each of them names: a
        // report naming none of them is decided by its ties alone, above.
        var reports = Named(db)
            .Where(n => n.FeatureId != null && deniedFeatures.Contains(n.FeatureId.Value))
            .Select(n => n.DocumentId)
            .Distinct()
            .ToList();
        var named = reports.Count == 0
            ? []
            : Named(db)
                .Where(n => reports.Contains(n.DocumentId))
                .Select(n => new { n.DocumentId, n.FeatureId })
                .Distinct()
                .ToList();
        foreach (var report in named.GroupBy(n => n.DocumentId))
        {
            var actions = CaveDenyReach.WithheldOverNamed(report.Select(n => DeniedOn(n.FeatureId)));
            if (actions != AccessAction.None)
            {
                withheld[report.Key] = withheld.GetValueOrDefault(report.Key) | actions;
            }
        }

        return withheld;
    }

    /// <summary>
    /// Every feature a report filed on a trip or a camp names, one row each, as one query: the
    /// features the trip's roles name, and for a camp those of every trip it gathered. A report is
    /// whatever fills the report slot of a trip or a camp — the write-up the application built for
    /// it and a club's own account filed in the same slot alike, since both describe the trip —
    /// and whatever document says of itself that it is such a write-up, on the trip still or not.
    /// With them, every cave a document saved out of a build may draw, and each protected one that a document
    /// a repository published may.
    /// </summary>
    private static IQueryable<Tie> Named(SilexGisDbContext db)
    {
        var versions = db.DocumentVersions.IgnoreQueryFilters();
        var files = db.StoredFiles.IgnoreQueryFilters();
        var members = db.ResLinkMembers.IgnoreQueryFilters();
        var roleIds = TripRoleLinks.RoleIds(db);

        // The features each trip's roles name, keyed by the trip.
        var tripNames =
            from tripMember in members
            where tripMember.EntityType == AttachedEntityType.TripLog && tripMember.EntityId != null
            join link in db.ResLinks.IgnoreQueryFilters() on tripMember.ResLinkId equals link.Id
            where link.RelationTypeId != null && roleIds.Contains(link.RelationTypeId.Value)
            join featureMember in members on tripMember.ResLinkId equals featureMember.ResLinkId
            where featureMember.FeatureId != null
            select new { TripId = tripMember.EntityId!.Value, featureMember.FeatureId };

        // Reports hang on the current revision's file, as every attachment does, and one hung on
        // an earlier revision by hand is the same report of the same trip.
        var filed =
            from a in db.Attachments.IgnoreQueryFilters()
            where a.Role == AttachmentRole.Report && a.EntityId != null
                && (a.EntityType == AttachedEntityType.TripLog || a.EntityType == AttachedEntityType.Expedition)
            join f in files on a.FileId equals f.Id
            join v in versions on f.DocumentVersionId equals v.Id
            select new { v.DocumentId, RecordId = a.EntityId!.Value };
        var made =
            from d in db.Documents.IgnoreQueryFilters()
            where d.WriteUpOfId != null
            select new { DocumentId = d.Id, RecordId = d.WriteUpOfId!.Value };
        var reports = filed.Concat(made);

        // A trip and a camp never share an identifier, so asking both of every record finds the
        // one it is.
        var onTrips =
            from r in reports
            join n in tripNames on r.RecordId equals n.TripId
            select new Tie { DocumentId = r.DocumentId, FeatureId = n.FeatureId };

        var onCamps =
            from r in reports
            join m in db.ExpeditionTrips.IgnoreQueryFilters() on r.RecordId equals m.ExpeditionId
            join n in tripNames on m.TripLogId equals n.TripId
            select new Tie { DocumentId = r.DocumentId, FeatureId = n.FeatureId };

        // A drawing a person saved is read by every cave of its build; one a repository publishes by those
        // it is judged by anywhere else. The cave it is published on is a tie of its own.
        var asked = DrawnCaves.AskedBeside(db, DrawingKind.Document);
        var drawn = db.Documents.IgnoreQueryFilters()
            .Where(d => d.BuildCaves != null)
            .SelectMany(d => d.BuildCaves!, (d, cave) => new { d.Id, d.WrittenByRepository, Cave = cave })
            .Where(d => !d.WrittenByRepository || asked.Any(f => f.Id == d.Cave))
            .Select(d => new Tie { DocumentId = d.Id, FeatureId = d.Cave });

        return onTrips.Concat(onCamps).Concat(drawn);
    }

    /// <summary>
    /// Every recorded tie of every document, one row each, as one query. It states no tracking
    /// option: both readers project to plain values, which are never tracked.
    /// </summary>
    private static IQueryable<HungTie> Ties(SilexGisDbContext db)
    {
        var versions = db.DocumentVersions.IgnoreQueryFilters();
        var files = db.StoredFiles.IgnoreQueryFilters();
        var uploads = db.SurveyUploads.IgnoreQueryFilters();

        // Attachments hang on the current revision's file and move with a new revision; one
        // written on an earlier revision's file by hand says what the document is of all the same.
        var attachments =
            from a in db.Attachments.IgnoreQueryFilters()
            join f in files on a.FileId equals f.Id
            join v in versions on f.DocumentVersionId equals v.Id
            select new { v.DocumentId, a.FeatureId, a.EntityType, a.EntityId };

        // Hung on a feature, or on something that is of no cave: a trip, a camp, a club, a view.
        // A file is no such thing — it says nothing of what either document is of, and nothing
        // attaches one to another — so a row that did would tie the document nowhere.
        var attached =
            from a in attachments
            where a.EntityType == null
                || (a.EntityType != AttachedEntityType.StoredFile
                    && a.EntityType != AttachedEntityType.Geofile
                    && a.EntityType != AttachedEntityType.GeoreferencedMap
                    && a.EntityType != AttachedEntityType.TripRecording
                    && a.EntityType != AttachedEntityType.TripRecordingPoint)
            select new Tie { DocumentId = a.DocumentId, FeatureId = a.FeatureId };

        // Hung on a layer or a map sheet: of the cave that one is of, or a tie elsewhere when it
        // is of none. One a repository wrote draws every cave its builds covered, whichever it is
        // tied to: a row for each of them that it is judged by, and all of them together are one tie.
        var onLayers =
            from a in attachments
            where a.EntityType == AttachedEntityType.Geofile
            join g in db.Geofiles.IgnoreQueryFilters() on a.EntityId equals (Guid?)g.Id
            select new HungTie { DocumentId = a.DocumentId, FeatureId = g.CaveFeatureId, LayerId = g.Id };
        var onDrawnCaves =
            from a in attachments
            where a.EntityType == AttachedEntityType.Geofile
            join g in db.Geofiles.IgnoreQueryFilters() on a.EntityId equals (Guid?)g.Id
            from cave in g.BuildCaves!
            select new HungTie { DocumentId = a.DocumentId, FeatureId = cave, LayerId = g.Id };

        var onMaps =
            from a in attachments
            where a.EntityType == AttachedEntityType.GeoreferencedMap
            join m in db.GeoreferencedMaps.IgnoreQueryFilters() on a.EntityId equals (Guid?)m.Id
            select new HungTie { DocumentId = a.DocumentId, FeatureId = m.CaveFeatureId, LayerId = m.Id };
        var askedOfMaps = DrawnCaves.AskedBeside(db, DrawingKind.Sheet);
        var onDrawnCavesOfMaps =
            from a in attachments
            where a.EntityType == AttachedEntityType.GeoreferencedMap
            join m in db.GeoreferencedMaps.IgnoreQueryFilters() on a.EntityId equals (Guid?)m.Id
            from cave in m.BuildCaves!
            where askedOfMaps.Any(f => f.Id == cave)
            select new HungTie { DocumentId = a.DocumentId, FeatureId = cave, LayerId = m.Id };

        // Hung on a phone's recording: of the cave it was made in; on one of its scans, of the
        // place scanned, or of the recording's cave when the scan names no place.
        var recordings = db.TripRecordings.IgnoreQueryFilters();
        var onRecordings =
            from a in attachments
            where a.EntityType == AttachedEntityType.TripRecording
            join r in recordings on a.EntityId equals (Guid?)r.Id
            select new Tie { DocumentId = a.DocumentId, FeatureId = r.CaveFeatureId };

        var onScans =
            from a in attachments
            where a.EntityType == AttachedEntityType.TripRecordingPoint
            join p in db.TripRecordingPoints.IgnoreQueryFilters() on a.EntityId equals (Guid?)p.Id
            join r in recordings on p.RecordingId equals r.Id
            select new Tie { DocumentId = a.DocumentId, FeatureId = p.PlaceFeatureId ?? r.CaveFeatureId };

        // What a cave's layer and map sheet were made from and are served as. The document is its
        // owner's alone by its audience, because the layer is how everybody else sees it, and a
        // reader of every document would otherwise take the cave's outline from there.
        var layerFiles =
            from g in db.Geofiles.IgnoreQueryFilters()
            where g.CaveFeatureId != null
            select new { FileId = (Guid?)g.FileId, g.CaveFeatureId };
        var caveMaps = db.GeoreferencedMaps.IgnoreQueryFilters().Where(m => m.CaveFeatureId != null);
        var layersAndMaps =
            from s in layerFiles
                .Concat(caveMaps.Select(m => new { FileId = (Guid?)m.FileId, m.CaveFeatureId }))
                .Concat(caveMaps.Select(m => new { FileId = m.SourceFileId, m.CaveFeatureId }))
                .Concat(caveMaps.Select(m => new { FileId = m.MasterFileId, m.CaveFeatureId }))
                .Concat(caveMaps.Select(m => new { FileId = m.PreviewFileId, m.CaveFeatureId }))
            join f in files on s.FileId equals (Guid?)f.Id
            join v in versions on f.DocumentVersionId equals v.Id
            select new Tie { DocumentId = v.DocumentId, FeatureId = s.CaveFeatureId };

        var sources =
            from s in db.SurveySources.IgnoreQueryFilters()
            select new Tie { DocumentId = s.DocumentId, FeatureId = s.CaveFeatureId };

        var slots =
            from s in db.PipelineSlots.IgnoreQueryFilters()
            where s.DocumentId != null
            select new Tie { DocumentId = s.DocumentId!.Value, FeatureId = s.CaveFeatureId };

        var sheets =
            from m in db.RasterMaps.IgnoreQueryFilters()
            select new Tie { DocumentId = m.DocumentId, FeatureId = m.CaveFeatureId };

        var modelFiles =
            from m in db.SurveyModels.IgnoreQueryFilters()
            join f in files on m.FileId equals f.Id
            join v in versions on f.DocumentVersionId equals v.Id
            select new Tie { DocumentId = v.DocumentId, FeatureId = m.CaveFeatureId };

        var convertedFiles =
            from m in db.SurveyModels.IgnoreQueryFilters()
            where m.ConvertedFileId != null
            join f in files on m.ConvertedFileId!.Value equals f.Id
            join v in versions on f.DocumentVersionId equals v.Id
            select new Tie { DocumentId = v.DocumentId, FeatureId = m.CaveFeatureId };

        var byBatch =
            from d in db.Documents.IgnoreQueryFilters()
            where d.UploadBatchId != null
            join u in uploads on d.UploadBatchId!.Value equals u.UploadBatchId
            select new Tie { DocumentId = d.Id, FeatureId = u.CaveFeatureId };

        var uploadFiles =
            from uf in db.SurveyUploadFiles.IgnoreQueryFilters()
            where uf.DocumentId != null
            join u in uploads on uf.SurveyUploadId equals u.Id
            select new Tie { DocumentId = uf.DocumentId!.Value, FeatureId = u.CaveFeatureId };

        var artefacts =
            from s in db.ScanArtifacts.IgnoreQueryFilters()
            join f in files on s.FileId equals f.Id
            join v in versions on f.DocumentVersionId equals v.Id
            join u in uploads on s.SurveyUploadId equals u.Id
            select new Tie { DocumentId = v.DocumentId, FeatureId = u.CaveFeatureId };

        return attached
            .Concat(onRecordings)
            .Concat(onScans)
            .Concat(layersAndMaps)
            .Concat(sources)
            .Concat(slots)
            .Concat(sheets)
            .Concat(modelFiles)
            .Concat(convertedFiles)
            .Concat(byBatch)
            .Concat(uploadFiles)
            .Concat(artefacts)
            .Select(t => new HungTie { DocumentId = t.DocumentId, FeatureId = t.FeatureId, LayerId = null })
            .Concat(onLayers)
            .Concat(onDrawnCaves)
            .Concat(onMaps)
            .Concat(onDrawnCavesOfMaps);
    }
}
