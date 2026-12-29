// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>Asks for an upload to be processed.</summary>
public static class SurveyUploadRunQueue
{
    /// <summary>
    /// The processing job for an upload, added to the same save as the status change that asks
    /// for it. No requester is named: the generic "your job finished" notice would arrive with
    /// nothing to say about a survey, and the notice an upload deserves links to its own page.
    /// </summary>
    public static void Add(SilexGisDbContext db, SurveyUpload upload)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(upload);
        db.ProcessingJobs.Add(new ProcessingJob
        {
            // A point cloud waits on a worker for minutes to hours, so its run goes on the
            // scans' lane under a kind of its own; the run itself is the same.
            Kind = ScanOrigins.IsScan(upload.Source) ? ProcessingJobKinds.PointCloudPipeline : ProcessingJobKinds.SurveyUploadPipeline,
            Payload = JsonSerializer.Serialize(new SurveyUploadPipelinePayload(upload.Id), JsonSerializerOptions.Web),
        });
    }
}
