// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Jobs;

/// <summary>Payload contract for <see cref="ProcessingJobKinds.GeofileImport"/> jobs.</summary>
/// <param name="GeofileId">The geofile to read.</param>
/// <param name="Replacement">
/// Another file to read it from, already in the file store and named by nothing else until it has been
/// read; null for an import of the file the geofile holds.
/// </param>
public sealed record GeofileImportPayload(
    Guid GeofileId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StoredContent? Replacement = null);

/// <summary>
/// Materializes an uploaded geofile into geofile_features rows (geometries normalized
/// to 4326 by the vector reader) and stamps count/bbox/status on the geofile.
/// Re-import is safe: previous rows are replaced.
/// </summary>
/// <remarks>
/// A replacement is read before anything of the geofile changes. Read whole, it becomes the geofile's
/// file in the transaction that replaces the rows; not read, the geofile keeps its file, its rows and
/// its status, says why beside them, and the replacement leaves the file store.
/// </remarks>
public sealed class GeofileImportHandler(
    SilexGisDbContext db,
    IFileStore fileStore,
    IVectorIO vectorIO,
    GeofileSources sources) : IProcessingJobHandler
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

        if (payload.Replacement is { } replacement)
        {
            await NotTakenAsync(payload.GeofileId, replacement, AbandonedJob.Reason, ct);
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
        if (payload.Replacement is { } replacement)
        {
            await ReplaceAsync(job, payload.GeofileId, replacement, ct);
            return;
        }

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
                fileStore.GetAbsolutePath(file.StoragePath), geofile.Format, GeofileSources.OptionsOf(geofile));

            // The old rows go and the new ones come in one transaction: a file that fails half-way
            // through — a row the table refuses, a connection lost — leaves the rows the layer had,
            // rather than a layer that was fine left empty.
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                await PutRowsAsync(geofile, dataset, ct);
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
                geofile.ImportError = ReasonOf(e);
                await db.SaveChangesAsync(CancellationToken.None);
            }

            throw;
        }
    }

    /// <summary>Reads the replacement and, when it could be read, puts it in the geofile's place.</summary>
    private async Task ReplaceAsync(ProcessingJob job, Guid geofileId, StoredContent replacement, CancellationToken ct)
    {
        // An attempt whose commit went through without its worker hearing so has done the work already.
        if (await NamedAsync(replacement, ct))
        {
            return;
        }

        try
        {
            var geofile = await db.Geofiles.FirstOrDefaultAsync(g => g.Id == geofileId, ct) ?? throw Gone(geofileId);
            var dataset = vectorIO.Read(
                fileStore.GetAbsolutePath(replacement.StoragePath), geofile.Format, GeofileSources.OptionsOf(geofile));

            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            // The reading took its time: the row is held and read again before anything is changed on it.
            await GeodataSql.LockGeofileAsync(db, geofileId, ct);
            await db.Entry(geofile).ReloadAsync(ct);
            if (db.Entry(geofile).State == EntityState.Detached)
            {
                throw Gone(geofileId);
            }

            await sources.TakeAsync(geofile, replacement, job.RequestedBy, ct);
            await PutRowsAsync(geofile, dataset, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception e)
        {
            // Nothing of the attempt is saved on the way out: neither here nor with the job's own end.
            db.ChangeTracker.Clear();
            if (!ct.IsCancellationRequested && !JobRetry.WillBeRetried(job, e, ct))
            {
                await NotTakenAsync(geofileId, replacement, ReasonOf(e), CancellationToken.None);
            }

            throw;
        }
    }

    /// <summary>
    /// Says beside the geofile why its replacement was not taken, and removes the file nothing names. The
    /// geofile itself stays as it is; one that was deleted meanwhile has nothing to say it on.
    /// </summary>
    private async Task NotTakenAsync(Guid geofileId, StoredContent replacement, string reason, CancellationToken ct)
    {
        if (await NamedAsync(replacement, ct))
        {
            return;
        }

        await db.Geofiles
            .Where(g => g.Id == geofileId && g.ReplacementSha256 != null)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.ReplacementError, reason), ct);
        await fileStore.DeleteAsync(replacement.StoragePath, CancellationToken.None);
    }

    /// <summary>Whether the replacement has become a file of a document, the only thing that keeps it.</summary>
    private Task<bool> NamedAsync(StoredContent replacement, CancellationToken ct) =>
        db.StoredFiles.IgnoreQueryFilters().AnyAsync(f => f.StoragePath == replacement.StoragePath, ct);

    private static InvalidOperationException Gone(Guid geofileId) => new($"Geofile {geofileId} no longer exists.");

    /// <summary>Puts what was read in the place of the geofile's rows and stamps the row with it. The caller saves.</summary>
    private async Task PutRowsAsync(Geofile geofile, VectorDataset dataset, CancellationToken ct)
    {
        var envelope = new Envelope();
        foreach (var feature in dataset.Features)
        {
            envelope.ExpandToInclude(feature.Geom.EnvelopeInternal);
        }

        await db.GeofileFeatures.Where(f => f.GeofileId == geofile.Id).ExecuteDeleteAsync(ct);
        await GeodataSql.BulkInsertFeaturesAsync(db, geofile.Id, dataset.Features, ct);

        geofile.FeatureCount = dataset.Features.Count;
        geofile.Srid = dataset.SourceSrid ?? geofile.Srid;
        geofile.Bbox = ToBboxPolygon(envelope);
        geofile.ImportStatus = GeofileImportStatus.Imported;
        geofile.ImportError = null;
    }

    /// <summary>
    /// What a person is told of a failure. Cut to the column's length: a reader message longer than the
    /// row holds would fail the save that records it, and the geofile would be left showing "importing".
    /// </summary>
    private static string ReasonOf(Exception e) => e is not VectorIOException
        ? "Import failed unexpectedly."
        : e.Message.Length <= MaxImportErrorLength ? e.Message : e.Message[..(MaxImportErrorLength - 1)] + "…";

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
