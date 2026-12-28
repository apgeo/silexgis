// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>The notice a survey version sends whoever asked for it when its run ends.</summary>
public static class SurveyUploadNotices
{
    /// <summary>
    /// Whether whoever asked for the upload is told that its run was stopped: when somebody else
    /// stopped it. Who stopped it themselves knows; and where nobody is named, the application
    /// stopped it because the scan is being taken away, and a notice would lead to nothing.
    /// </summary>
    /// <remarks>
    /// Nobody is named either when the account that asked was deleted in the seconds before the run
    /// ended. That one uploader is then not told; their upload's page still says what happened.
    /// </remarks>
    public static bool TellsOfStop(SurveyUpload upload, Guid? stoppedBy) =>
        stoppedBy is { } by && by != upload.RequestedBy;

    /// <summary>
    /// Adds the notice to <paramref name="db"/> for the caller's save to write. Its words are the
    /// survey's title and the cave's name and nothing else: the run's own messages stay on the
    /// version's page, because the compiler's words over the caver's files can name stations and
    /// positions. Addressed to the cave, so whether the reader may still open it is decided when
    /// they read it, and again before a mail of it leaves.
    /// </summary>
    public static async Task QueueAsync(SilexGisDbContext db, SurveyUpload upload, bool succeeded, CancellationToken ct)
    {
        var caveName = await db.Features.AsNoTracking()
            .Where(f => f.Id == upload.CaveFeatureId)
            .Select(f => f.Name)
            .FirstOrDefaultAsync(ct);
        var title = await db.CaveSurveys.AsNoTracking()
            .Where(s => s.Id == upload.CaveSurveyId)
            .Select(s => s.Title)
            .FirstOrDefaultAsync(ct) ?? upload.SurveyTitle;

        NotificationQueue.Enqueue(
            db,
            upload.RequestedBy,
            NotificationCategory.JobCompleted,
            succeeded ? MessageTemplateCatalog.NotifySurveyUploadSucceeded : MessageTemplateCatalog.NotifySurveyUploadFailed,
            new Dictionary<string, string>
            {
                ["surveyTitle"] = title,
                ["caveName"] = caveName ?? string.Empty,
                ["url"] = SurveyUploadLinks.StatusPage(upload.CaveFeatureId, upload.CaveSurveyId, upload.Id),
            },
            NotificationTargetKind.Feature,
            upload.CaveFeatureId);
    }
}
