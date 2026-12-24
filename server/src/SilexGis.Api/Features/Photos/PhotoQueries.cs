// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Photos;

/// <summary>
/// The photographs inside a map extent a caller may be told the position of, and whether reading
/// stopped at its ceiling with candidates still unread.
/// </summary>
public sealed record PhotoExtent(IReadOnlyCollection<Guid> DocumentIds, bool CutShort);

/// <summary>
/// The reads the gallery is built from: which photographs a caller may see, narrowed by what
/// they asked about, and the rows a response is drawn from.
///
/// <para>
/// A gallery is a <em>bulk</em> path to material that per-object pages release one at a time,
/// so every narrowing here is applied on top of the ordinary document read rule rather than
/// instead of it. Nothing in this file decides who may see what; it composes the filter that
/// does, which is why the visibility term is applied first and every condition after it can
/// only ever narrow.
/// </para>
/// </summary>
public static class PhotoQueries
{
    /// <summary>
    /// How many photographs a map-extent query answers with at most: the newest this many whose
    /// position the caller may be told.
    ///
    /// <para>
    /// A bbox needs the positions resolved before the page can be counted, because whether a
    /// photograph's fix may be shown is a per-caller answer and not a condition SQL can carry.
    /// Resolving it after paging would leave the total announcing how many were withheld, which
    /// is exactly the number that must not be published — so the answer is bounded instead and
    /// the bound is stated rather than silent. The bound counts photographs the caller may place
    /// and never photographs looked at: see <see cref="InExtentAsync"/>.
    /// </para>
    /// </summary>
    public const int MaxExtentCandidates = 3000;

    /// <summary>
    /// How many batches of <see cref="MaxExtentCandidates"/> an extent reads at most before it
    /// answers with what it has, cut short. Without it, an extent crowded with photographs whose
    /// position the caller may not be told is read to its end for one request.
    /// </summary>
    public const int MaxExtentBatches = 10;

    /// <summary>
    /// Narrows a photograph query by what the caller asked about.
    /// </summary>
    /// <remarks>
    /// Every condition is a term of the same visibility-filtered query rather than a pass over
    /// its results, so naming an object the caller may not read is indistinguishable from naming
    /// one that is not there. That is what keeps the filters from becoming a way to test whether
    /// something exists — asking "photographs of cave X" when X is invisible answers empty, not
    /// forbidden.
    /// </remarks>
    public static IQueryable<Document> Narrow(
        this IQueryable<Document> photographs, SilexGisDbContext db, AccessContext ctx, PhotoQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        // Every condition below that talks about the picture's bytes is written as the same
        // nested existence test, spelled out rather than factored into a helper: a method call
        // inside an expression tree is not something the database can be asked, and one that
        // silently ran in memory instead would fetch the whole archive to filter it.
        if (query.CaveId is { } caveId)
        {
            // The cave has to be one the caller may read. The pictures are already the ones they
            // may see, but which of those hang on a cave is a fact about the cave: asked about one
            // they cannot read, the answer would say that it exists and what is filed against it.
            var caveReadable = db.Features
                .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
                .Where(f => f.Id == caveId)
                .Select(f => f.Id);

            // The cave and everything below it: a cave's pictures include its entrances'.
            photographs = photographs
                .Where(d => caveReadable.Any())
                .Where(PhotographReads.HangingUnder(db, [caveId]));
        }

        if (query.FeatureId is { } featureId)
        {
            // Held to the feature being readable for the same reason as the cave above: a picture
            // also hung on something the caller may read stays theirs to see, but that it hangs on
            // a feature kept from them — a cave denied to them, one of its entrances — is the
            // feature's fact, and asking would tell it.
            var featureReadable = db.Features
                .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
                .Where(f => f.Id == featureId)
                .Select(f => f.Id);

            photographs = photographs.Where(d => featureReadable.Any() && db.Attachments.Any(a =>
                a.FeatureId == featureId
                && db.StoredFiles.Any(f => f.Id == a.FileId
                    && db.DocumentVersions.Any(v =>
                        v.Id == f.DocumentVersionId && v.IsCurrent && v.DocumentId == d.Id))));
        }

        if (query.TripLogId is { } tripId)
        {
            photographs = photographs.AttachedToTrip(db, tripId);
        }

        if (query.ExpeditionId is { } expeditionId)
        {
            // The one narrowing that has to ask who is asking: which trips a camp gathers is
            // itself a reading, taken through the caller's own visibility over trips and over
            // the camp, so the filter reaches no trip the caller could not list on the camp's
            // own page.
            photographs = photographs.AttachedToExpedition(db, ctx, expeditionId);
        }

        if (query.CaverId is { } caverId)
        {
            photographs = photographs.Where(PhotographerResolution.TakenBy(db, caverId));
        }

        if (query.TagId is { } tagId)
        {
            // Tags sit on the file, where every other tag in this application sits.
            photographs = photographs.Where(d => db.Taggings.Any(t =>
                t.TagId == tagId
                && t.EntityType == AttachedEntityType.StoredFile
                && db.StoredFiles.Any(f => f.Id == t.EntityId
                    && db.DocumentVersions.Any(v =>
                        v.Id == f.DocumentVersionId && v.IsCurrent && v.DocumentId == d.Id))));
        }

        if (query.AlbumId is { } albumId)
        {
            photographs = photographs.Where(d =>
                db.AlbumItems.Any(i => i.AlbumId == albumId && i.DocumentId == d.Id));
        }

        if (query.UploadBatchId is { } batchId)
        {
            photographs = photographs.Where(d => d.UploadBatchId == batchId);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = LikePatterns.Containing(query.Search.Trim());
            photographs = photographs.Where(d =>
                EF.Functions.ILike(d.Title, term, LikePatterns.Escape)
                || db.PhotoDetails.Any(p => p.DocumentId == d.Id
                    && (EF.Functions.ILike(p.Caption ?? string.Empty, term, LikePatterns.Escape)
                        || EF.Functions.ILike(p.PlaceName ?? string.Empty, term, LikePatterns.Escape))));
        }

        if (!string.IsNullOrWhiteSpace(query.Camera))
        {
            // Read out of the metadata bag the picture's own facts live in. Not indexed and not
            // meant to be: a camera filter is chosen from the cameras this archive actually
            // holds, so the candidate set is already narrow by the time it is applied.
            var pattern = LikePatterns.Containing(query.Camera.Trim());
            photographs = photographs.Where(d => db.StoredFiles.Any(f =>
                EF.Functions.ILike(f.Metadata, pattern, LikePatterns.Escape)
                && db.DocumentVersions.Any(v =>
                    v.Id == f.DocumentVersionId && v.IsCurrent && v.DocumentId == d.Id)));
        }

        if (query.From is { } from)
        {
            var at = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            photographs = photographs.Where(d => db.StoredFiles.Any(f =>
                (f.ContentCreatedAt ?? f.CreatedAt) >= at
                && db.DocumentVersions.Any(v =>
                    v.Id == f.DocumentVersionId && v.IsCurrent && v.DocumentId == d.Id)));
        }

        if (query.To is { } to)
        {
            var at = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            photographs = photographs.Where(d => db.StoredFiles.Any(f =>
                (f.ContentCreatedAt ?? f.CreatedAt) < at
                && db.DocumentVersions.Any(v =>
                    v.Id == f.DocumentVersionId && v.IsCurrent && v.DocumentId == d.Id)));
        }

        if (query.Unplaced == true)
        {
            photographs = photographs.Where(d => db.StoredFiles.Any(f =>
                f.Geom == null
                && db.DocumentVersions.Any(v =>
                    v.Id == f.DocumentVersionId && v.IsCurrent && v.DocumentId == d.Id)));
        }

        return photographs;
    }

    /// <summary>
    /// The photographs inside a map extent whose position this caller may actually be told.
    /// </summary>
    /// <remarks>
    /// The two conditions are separate and a picture needs both: its point has to be in the box,
    /// and this caller has to be allowed to know where it was taken. The second is the shared
    /// rule about a capture point, asked here exactly as the map layer asks it — a gallery whose
    /// map mode showed a pin the map itself withholds would be a way round the map.
    /// </remarks>
    public static Task<PhotoExtent> InExtentAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        PhotoPositionDisclosure disclosure,
        IQueryable<Document> photographs,
        Geometry extent,
        CancellationToken ct) =>
        InExtentAsync(db, ctx, disclosure, photographs, extent, MaxExtentCandidates, MaxExtentBatches, ct);

    /// <summary>The same, with both bounds named — so a test can reach them with a handful of rows.</summary>
    public static async Task<PhotoExtent> InExtentAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        PhotoPositionDisclosure disclosure,
        IQueryable<Document> photographs,
        Geometry extent,
        int limit,
        int maxBatches,
        CancellationToken ct)
    {
        var inExtent = from file in db.StoredFiles.AsNoTracking()
                       join version in db.DocumentVersions.AsNoTracking()
                           on file.DocumentVersionId equals version.Id
                       where version.IsCurrent
                           && file.Geom != null
                           && file.Geom!.Intersects(extent)
                           && photographs.Any(d => d.Id == version.DocumentId)
                       orderby file.CreatedAt descending, file.Id
                       select new { file.Id, version.DocumentId };

        // The bound is applied to photographs the caller may place, never to photographs looked
        // at. Cut first and filtered after, an extent holding more than the bound let a picture
        // whose position is withheld take a place, and the picture it displaced came back as soon
        // as an edge moved past the hidden one's capture point — which located it. So candidates
        // are read newest first a bound's worth at a time, each batch is decided in full, and
        // reading stops once the bound is filled: the answer is the newest placeable photographs
        // in the extent, whatever else it holds — up to the batch ceiling, past which the answer
        // says it was cut short rather than reading on.
        var shown = new List<Guid>();
        var cutShort = false;
        for (var batch = 0; ; batch++)
        {
            if (batch == maxBatches)
            {
                cutShort = await inExtent.Skip(batch * limit).AnyAsync(ct);
                break;
            }

            var candidates = await inExtent.Skip(batch * limit).Take(limit).ToListAsync(ct);
            var disclosable = await disclosure.DisclosableIdsAsync(
                ctx, [.. candidates.Select(c => c.Id)], ct);
            shown.AddRange(candidates.Where(c => disclosable.Contains(c.Id)).Select(c => c.DocumentId));
            if (shown.Count >= limit || candidates.Count < limit)
            {
                break;
            }
        }

        return new PhotoExtent([.. shown.Take(limit)], cutShort);
    }

}
