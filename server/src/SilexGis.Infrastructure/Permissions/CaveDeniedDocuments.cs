// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Permissions;

/// <summary>
/// Resolves, for the entries that reach one caller, the documents a cave deny among them
/// withholds and for which actions — the storage half of <see cref="CaveDenyReach"/>, read once
/// when the caller's context is built, so every decision, list and search of the request asks
/// the same answer and none of them pays for it again.
/// </summary>
/// <remarks>
/// <para>
/// A document's ties are every place this application records that a document is of something,
/// gathered in <see cref="Ties"/>: an attachment of its current file — to the cave, an entrance,
/// any feature inside it, or to something that is not a feature at all, which counts as a tie
/// elsewhere — and every column that names the cave a document was made for. A new such column
/// is a new tie and belongs there; a document whose only link to a cave is missing from it stays
/// open to the person the cave is denied to.
/// </para>
/// <para>
/// Costs nothing for a caller no cave deny reaches, which is nearly every caller. For one it does
/// reach it costs one read of the features inside the denied caves and two reads of the ties —
/// first the documents tied to one of those features, then every tie of those documents — and
/// what it holds is bounded by what the denied caves hold.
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

    public static async Task<IReadOnlyDictionary<Guid, AccessAction>?> ResolveAsync(
        SilexGisDbContext db, IReadOnlyList<AccessEntrySnapshot> entries, CancellationToken ct)
    {
        var caves = entries.Where(e => e.ReachesCaveContents).Select(e => e.ScopeFeatureId!.Value).Distinct().ToArray();
        if (caves.Length == 0)
        {
            return null;
        }

        // A feature's ancestor array holds the feature itself, so this reads the caves as well as
        // what they contain. The bin is read too: a part in the bin is still the cave's.
        var inside = await db.Features.AsNoTracking().IgnoreQueryFilters()
            .Where(f => f.AncestorIds.Any(a => caves.Contains(a)))
            .Select(f => new { f.Id, f.AncestorIds })
            .ToListAsync(ct);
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
            return null;
        }

        Guid[] deniedFeatures = [.. deniedOn.Keys];
        var candidates = await Ties(db)
            .Where(t => t.FeatureId != null && deniedFeatures.Contains(t.FeatureId.Value))
            .Select(t => t.DocumentId)
            .Distinct()
            .ToListAsync(ct);
        if (candidates.Count == 0)
        {
            return null;
        }

        var ties = await Ties(db)
            .Where(t => candidates.Contains(t.DocumentId))
            .Select(t => new { t.DocumentId, t.FeatureId })
            .ToListAsync(ct);

        var withheld = new Dictionary<Guid, AccessAction>();
        foreach (var document in ties.GroupBy(t => t.DocumentId))
        {
            var actions = CaveDenyReach.WithheldOverTies(document.Select(t =>
                t.FeatureId is { } feature && deniedOn.TryGetValue(feature, out var denied)
                    ? denied
                    : AccessAction.None));
            if (actions != AccessAction.None)
            {
                withheld[document.Key] = actions;
            }
        }

        return withheld.Count == 0 ? null : withheld;
    }

    /// <summary>
    /// Every recorded tie of every document, one row each, as one query. It states no tracking
    /// option: both readers project to plain values, which are never tracked.
    /// </summary>
    private static IQueryable<Tie> Ties(SilexGisDbContext db)
    {
        var versions = db.DocumentVersions.IgnoreQueryFilters();
        var files = db.StoredFiles.IgnoreQueryFilters();
        var uploads = db.SurveyUploads.IgnoreQueryFilters();

        // Attachments hang on the current revision's file and move with a new revision.
        var attached =
            from a in db.Attachments.IgnoreQueryFilters()
            join f in files on a.FileId equals f.Id
            join v in versions on f.DocumentVersionId equals v.Id
            where v.IsCurrent
            select new Tie { DocumentId = v.DocumentId, FeatureId = a.FeatureId };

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
            .Concat(sources)
            .Concat(slots)
            .Concat(sheets)
            .Concat(modelFiles)
            .Concat(convertedFiles)
            .Concat(byBatch)
            .Concat(uploadFiles)
            .Concat(artefacts);
    }
}
