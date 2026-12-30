// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.TestData;

/// <summary>What the geodata part of a removal left behind for the caller to finish once its transaction commits.</summary>
public sealed record TestDataGeodataLeftovers(IReadOnlyList<StoredFile> Files, IReadOnlyList<string> Paths, IReadOnlyList<Guid> TerrainBuilds, int TerrainKept);

/// <summary>
/// The part of a run's removal that is its geodata and its devices' traces: the uploads and what
/// their processing made of them (models drawn from a survey, a scan's outputs, the documents of
/// its results), imports left waiting and the notices that told reviewers about them, map files,
/// maps, plans, recordings, the phones' people and sets, profiles and rule sets, and an account's
/// export with its file. It runs first, because everything here hangs on caves, documents and
/// accounts the later parts remove, and none of it is anybody's use of them. Rows an access rule
/// can name — map files, maps, recordings — go through the change tracker, so the rules naming them
/// go with them.
/// </summary>
public static class TestDataGeodataRemoval
{
    public static async Task<TestDataGeodataLeftovers> RemoveAsync(
        SilexGisDbContext db, DocumentWriteService documents, FeatureWriteService writer, ILookup<string, string> listed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(listed);
        var files = new List<StoredFile>();
        var paths = new List<string>();
        var listedDocuments = Guids(listed["documents"]).ToHashSet();

        // What the jobs told the run's own accounts — an export is ready, an upload waits for review —
        // is the accounts' own inbox, made from the run's data; it goes with them rather than keep them.
        var accounts = Guids(listed["users"]);
        await db.Notifications.Where(n => accounts.Contains(n.RecipientUserId)).ExecuteDeleteAsync(ct);

        var exports = Guids(listed["account_data_exports"]);
        paths.AddRange(await db.AccountDataExports.Where(e => exports.Contains(e.Id) && e.StoragePath != null).Select(e => e.StoragePath!).ToListAsync(ct));
        await db.AccountDataExports.Where(e => exports.Contains(e.Id)).ExecuteDeleteAsync(ct);

        // Held imports, their waiting lines, and the notices that sent reviewers to them.
        var batches = Guids(listed["import_batches"]);
        await RemoveNoticesOfAsync(db, batches, ct);
        await db.ImportBatchItems.Where(i => batches.Contains(i.ImportBatchId)).ExecuteDeleteAsync(ct);
        await db.ImportBatches.Where(b => batches.Contains(b.Id)).ExecuteDeleteAsync(ct);

        var geofileSessions = Guids(listed["geofile_import_sessions"]);
        await db.GeofileImportSessions.Where(s => geofileSessions.Contains(s.Id)).ExecuteDeleteAsync(ct);
        var photoSessions = Guids(listed["photo_import_sessions"]);
        await db.PhotoImportSessions.Where(s => photoSessions.Contains(s.Id)).ExecuteDeleteAsync(ct);
        var tripSessions = Guids(listed["trip_import_sessions"]);
        await db.TripImportSessions.Where(s => tripSessions.Contains(s.Id)).ExecuteDeleteAsync(ct);
        var archiveSessions = Guids(listed["speleoloc_import_sessions"]);
        await db.SpeleolocImportSessions.Where(s => archiveSessions.Contains(s.Id)).ExecuteDeleteAsync(ct);

        var recordings = Guids(listed["trip_recordings"]);
        await db.TripRecordingPoints.Where(p => recordings.Contains(p.RecordingId)).ExecuteDeleteAsync(ct);
        db.TripRecordings.RemoveRange(await db.TripRecordings.IgnoreQueryFilters().Where(r => recordings.Contains(r.Id)).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        var phonePeople = Guids(listed["device_persons"]);
        await db.DevicePersons.Where(p => phonePeople.Contains(p.DeviceUserId)).ExecuteDeleteAsync(ct);
        var sets = Guids(listed["sync_sets"]);
        await db.SyncSetMembers.Where(m => sets.Contains(m.SyncSetId)).ExecuteDeleteAsync(ct);
        await db.SyncSets.Where(s => sets.Contains(s.Id)).ExecuteDeleteAsync(ct);
        var ruleSets = Guids(listed["term_rule_sets"]);
        await db.TermRuleSets.Where(s => ruleSets.Contains(s.Id)).ExecuteDeleteAsync(ct);

        // Uploads, and what their processing drew from them: the models and their centrelines, the
        // documents of results and logs, the scan's artefacts.
        var uploads = Guids(listed["survey_uploads"]);
        if (uploads.Count > 0)
        {
            var models = await db.SurveyModels.IgnoreQueryFilters().Where(m => m.SurveyUploadId != null && uploads.Contains(m.SurveyUploadId.Value)).Select(m => m.Id).ToListAsync(ct);
            var centrelines = await db.Centerlines.IgnoreQueryFilters().Where(c => c.SurveyModelId != null && models.Contains(c.SurveyModelId.Value)).Select(c => c.Id).ToListAsync(ct);
            foreach (var id in centrelines)
            {
                files.AddRange(await writer.PurgeAsync(id, ct));
                await db.SaveChangesAsync(ct);
            }

            var madeDocuments = await db.SurveyUploadFiles.Where(f => uploads.Contains(f.SurveyUploadId) && f.DocumentId != null)
                .Select(f => f.DocumentId!.Value).ToListAsync(ct);
            var madeFiles = await db.ScanArtifacts.Where(a => uploads.Contains(a.SurveyUploadId)).Select(a => a.FileId).ToListAsync(ct);
            madeFiles.AddRange(await db.DocumentVersions
                .Where(v => madeDocuments.Contains(v.DocumentId) && !listedDocuments.Contains(v.DocumentId))
                .Join(db.StoredFiles, v => v.Id, f => f.DocumentVersionId, (_, f) => f.Id)
                .ToListAsync(ct));
            await db.ScanArtifacts.Where(a => uploads.Contains(a.SurveyUploadId)).ExecuteDeleteAsync(ct);
            await db.SurveyUploadFiles.Where(f => uploads.Contains(f.SurveyUploadId)).ExecuteDeleteAsync(ct);
            await db.SurveyUploadPublicLinks.Where(l => uploads.Contains(l.SurveyUploadId)).ExecuteDeleteAsync(ct);
            await db.SurveySources.Where(s => s.SurveyUploadId != null && uploads.Contains(s.SurveyUploadId.Value)).ExecuteDeleteAsync(ct);
            await db.SurveyModels.Where(m => models.Contains(m.Id)).ExecuteDeleteAsync(ct);
            await db.SurveyUploads.Where(u => uploads.Contains(u.Id)).ExecuteDeleteAsync(ct);
            foreach (var file in madeFiles.Distinct())
            {
                files.AddRange(await documents.DeleteDocumentOfFileAsync(file, ct));
            }
        }

        var preferences = Guids(listed["user_survey_upload_preferences"]);
        await db.SurveyUploadPreferences.Where(p => preferences.Contains(p.UserId)).ExecuteDeleteAsync(ct);
        var profiles = Guids(listed["processing_profiles"]);
        await db.ScanProfileChoices.Where(c => profiles.Contains(c.ProfileId)).ExecuteDeleteAsync(ct);
        await db.ProcessingProfiles.Where(p => profiles.Contains(p.Id)).ExecuteDeleteAsync(ct);

        var maps = Guids(listed["georeferenced_maps"]);
        db.GeoreferencedMaps.RemoveRange(await db.GeoreferencedMaps.IgnoreQueryFilters().Where(m => maps.Contains(m.Id)).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        var plans = Guids(listed["raster_maps"]);
        await db.RasterMaps.Where(m => plans.Contains(m.Id)).ExecuteDeleteAsync(ct);
        var geofiles = Guids(listed["geofiles"]);
        await db.GeofileFeatures.Where(f => geofiles.Contains(f.GeofileId)).ExecuteDeleteAsync(ct);
        db.Geofiles.RemoveRange(await db.Geofiles.IgnoreQueryFilters().Where(g => geofiles.Contains(g.Id)).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        var layers = listed["map_layers"].Select(id => long.Parse(id, CultureInfo.InvariantCulture)).ToList();
        await db.MapLayers.Where(l => layers.Contains(l.Id)).ExecuteDeleteAsync(ct);

        // Terrain: a layer computed over somebody's terrain goes; a build of the run's own goes only
        // when it has stopped and is not the terrain the scene draws — that is the owner's to change.
        var derivatives = Guids(listed["terrain_derivative_layers"]);
        await db.TerrainDerivativeLayers.Where(l => derivatives.Contains(l.Id)).ExecuteDeleteAsync(ct);
        var builds = Guids(listed["terrain_builds"]);
        var removable = await db.TerrainBuilds
            .Where(b => builds.Contains(b.Id) && !b.IsActive && b.Status != TerrainBuildStatus.Queued && b.Status != TerrainBuildStatus.Running)
            .Select(b => b.Id).ToListAsync(ct);
        await db.TerrainBuildSources.Where(s => removable.Contains(s.TerrainBuildId)).ExecuteDeleteAsync(ct);
        await db.TerrainBuilds.Where(b => removable.Contains(b.Id)).ExecuteDeleteAsync(ct);

        // Work still waiting on any of it goes with it.
        var gone = new HashSet<Guid>(exports.Concat(geofiles).Concat(maps).Concat(uploads).Concat(derivatives).Concat(removable));
        var waiting = await db.ProcessingJobs.Where(j => j.Status == ProcessingJobStatus.Queued).ToListAsync(ct);
        var dropped = waiting.Where(j => TestDataUndergroundRemoval.NamesAny(j.Payload, gone)).ToList();

        // A file waiting to replace a layer's is named by its job alone, so it goes with the job.
        paths.AddRange(dropped
            .Where(j => j.Kind == ProcessingJobKinds.GeofileImport)
            .Select(j => AbandonedJob.PayloadOf<GeofileImportPayload>(j)?.Replacement?.StoragePath)
            .OfType<string>());
        db.ProcessingJobs.RemoveRange(dropped);
        await db.SaveChangesAsync(ct);
        return new TestDataGeodataLeftovers(files, paths, removable, builds.Count - removable.Count);
    }

    /// <summary>The notices about uploads waiting for review, or reviewed, that point at one of <paramref name="batches"/>.</summary>
    public static async Task RemoveNoticesOfAsync(SilexGisDbContext db, IReadOnlyCollection<Guid> batches, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(batches);
        if (batches.Count == 0)
        {
            return;
        }

        // The batch is named only in the notice's link, inside its placeholders, so the few notices
        // of these two kinds are read and matched here rather than searched for in the database.
        string[] kinds = [Domain.Messaging.MessageTemplateCatalog.NotifyUploadAwaitingReview, Domain.Messaging.MessageTemplateCatalog.NotifyUploadReviewed];
        var markers = batches.Select(b => b.ToString()).ToList();
        var notices = await db.Notifications.Where(n => kinds.Contains(n.TemplateKey)).Select(n => new { n.Id, n.Placeholders }).ToListAsync(ct);
        var ids = notices.Where(n => markers.Any(m => n.Placeholders.Contains(m, StringComparison.Ordinal))).Select(n => n.Id).ToList();
        await db.Notifications.Where(n => ids.Contains(n.Id)).ExecuteDeleteAsync(ct);
    }

    private static List<Guid> Guids(IEnumerable<string> ids) => [.. ids.Select(id => Guid.Parse(id, CultureInfo.InvariantCulture))];
}
