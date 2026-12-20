// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Import;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Jobs;

/// <summary>Payload contract for <see cref="ProcessingJobKinds.GeofileImport"/> jobs.</summary>
public sealed record GeofileImportPayload(Guid GeofileId);

/// <summary>
/// Materializes an uploaded geofile into geofile_features rows (geometries normalized
/// to 4326 by the vector reader) and stamps count/bbox/status on the geofile.
/// Re-import is safe: previous rows are replaced.
/// </summary>
public sealed class GeofileImportHandler(
    SilexGisDbContext db,
    IFileStore fileStore,
    IVectorIO vectorIO) : IProcessingJobHandler
{
    /// <summary>What the geofile row holds of the reason an import failed.</summary>
    private const int MaxImportErrorLength = 2000;

    public string Kind => ProcessingJobKinds.GeofileImport;

    // A second run does nothing twice: it replaces the file's features whole. The failure is
    // recorded on the geofile only when the queue will not try again (see JobRetry.WillBeRetried),
    // so the screens watching the import keep showing "importing" while another attempt is due.
    public bool RetriesPassingFailures => true;

    /// <summary>
    /// An import given up by the queue stops reading "importing" — or "uploaded", when the worker
    /// was lost before it got as far as saying it had started.
    /// </summary>
    public async Task AbandonedAsync(ProcessingJob job, CancellationToken ct)
    {
        if (AbandonedJob.PayloadOf<GeofileImportPayload>(job) is not { } payload)
        {
            return;
        }

        await db.Geofiles
            .Where(g => g.Id == payload.GeofileId
                && (g.ImportStatus == GeofileImportStatus.Importing || g.ImportStatus == GeofileImportStatus.Uploaded))
            .ExecuteUpdateAsync(s => s
                .SetProperty(g => g.ImportStatus, GeofileImportStatus.Failed)
                .SetProperty(g => g.ImportError, AbandonedJob.Reason), ct);
    }

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<GeofileImportPayload>(job.Payload, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Empty geofile-import payload.");

        var geofile = await db.Geofiles.FirstOrDefaultAsync(g => g.Id == payload.GeofileId, ct)
            ?? throw new InvalidOperationException($"Geofile {payload.GeofileId} no longer exists.");
        var file = await db.StoredFiles.FirstOrDefaultAsync(f => f.Id == geofile.FileId, ct)
            ?? throw new InvalidOperationException($"Stored file {geofile.FileId} no longer exists.");

        geofile.ImportStatus = GeofileImportStatus.Importing;
        await db.SaveChangesAsync(ct);
        var (count, srid, bbox) = (geofile.FeatureCount, geofile.Srid, geofile.Bbox);

        try
        {
            var dataset = vectorIO.Read(
                fileStore.GetAbsolutePath(file.StoragePath), geofile.Format, ReadSourceOptions(geofile));

            var envelope = new Envelope();
            foreach (var feature in dataset.Features)
            {
                envelope.ExpandToInclude(feature.Geom.EnvelopeInternal);
            }

            // The old rows go and the new ones come in one transaction: a file that fails half-way
            // through — a row the table refuses, a connection lost — leaves the rows the layer had,
            // rather than a layer that was fine left empty. That matters most for a layer replaced in
            // place, whose old rows are what its readers were looking at a moment ago.
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                await db.GeofileFeatures.Where(f => f.GeofileId == geofile.Id).ExecuteDeleteAsync(ct);
                await GeodataSql.BulkInsertFeaturesAsync(db, geofile.Id, dataset.Features, ct);

                geofile.FeatureCount = dataset.Features.Count;
                geofile.Srid = dataset.SourceSrid ?? geofile.Srid;
                geofile.Bbox = ToBboxPolygon(envelope);
                geofile.ImportStatus = GeofileImportStatus.Imported;
                geofile.ImportError = null;
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
        }
        catch (Exception e)
        {
            // What the rolled-back rows were counted and bounded by stays with them.
            (geofile.FeatureCount, geofile.Srid, geofile.Bbox) = (count, srid, bbox);
            if (!JobRetry.WillBeRetried(job, e, ct))
            {
                geofile.ImportStatus = GeofileImportStatus.Failed;
                // Cut to the column's length: a reader message longer than the row holds would fail
                // this save too, and the geofile would be left showing "importing" for good.
                geofile.ImportError = e is VectorIOException
                    ? (e.Message.Length <= MaxImportErrorLength ? e.Message : e.Message[..(MaxImportErrorLength - 1)] + "…")
                    : "Import failed unexpectedly.";
                await db.SaveChangesAsync(CancellationToken.None);
            }

            throw;
        }
    }

    /// <summary>
    /// The stored parse options, or none. Unreadable options are treated as absent rather than
    /// as a failure: the reader's own detection is a working answer, and refusing to read a
    /// file because a settings blob got mangled would be a worse outcome than reading it the
    /// way the file describes itself.
    /// </summary>
    private static GeofileSourceOptions? ReadSourceOptions(Geofile geofile)
    {
        if (string.IsNullOrWhiteSpace(geofile.SourceOptions))
        {
            return null;
        }

        try
        {
            return ImportJson.Deserialize<GeofileSourceOptions>(geofile.SourceOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Envelope → 4326 polygon; degenerate envelopes get a hair of width.</summary>
    private static Polygon ToBboxPolygon(Envelope envelope)
    {
        if (envelope.Width == 0 || envelope.Height == 0)
        {
            envelope.ExpandBy(0.00001);
        }

        var factory = new GeometryFactory(new PrecisionModel(), 4326);
        return (Polygon)factory.ToGeometry(envelope);
    }
}
