// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Finished scans as rows, for tests of who is told of one and not of what is in it. Nothing opens
/// their files; every cave they are of is invented.
/// </summary>
internal static class ScanRows
{
    /// <summary>A scan of a cave with one version, tiled and placed nowhere unless it is said otherwise.</summary>
    /// <param name="db">The database.</param>
    /// <param name="caveId">The cave.</param>
    /// <param name="by">Whose the file is.</param>
    /// <param name="title">What the scan is called.</param>
    /// <param name="tiled">Whether the version is ready to be shown.</param>
    public static async Task<(Guid SurveyId, Guid ModelId)> AddAsync(
        SilexGisDbContext db, Guid caveId, Guid by, string title = "Invented scan", bool tiled = true)
    {
        var survey = new CaveSurvey { CaveFeatureId = caveId, Title = title, Source = SurveyOrigin.PointCloud };
        db.CaveSurveys.Add(survey);
        await db.SaveChangesAsync();
        return (survey.Id, await VersionAsync(db, survey, by, tiled));
    }

    /// <summary>Another version of a scan.</summary>
    public static async Task<Guid> VersionAsync(SilexGisDbContext db, CaveSurvey survey, Guid by, bool tiled = true)
    {
        var document = new Document { Title = "Invented scan file", OwnerUserId = by, Visibility = Visibility.Private };
        var version = new DocumentVersion { DocumentId = document.Id, VersionNumber = 1, IsCurrent = true, UploadedBy = by };
        var file = new StoredFile
        {
            DocumentVersionId = version.Id,
            StoragePath = Guid.NewGuid().ToString("N"),
            OriginalName = "invented.laz",
            MimeType = "application/octet-stream",
            SizeBytes = 1,
            Sha256 = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            Kind = FileKind.Survey,
        };
        var facts = new PointCloudFacts
        {
            PointCount = 3,
            LasVersion = "1.4",
            Scale = [0.001, 0.001, 0.001],
            Offset = [0, 0, 0],
            Min = [0, 0, 0],
            Max = [1, 1, 1],
            OriginShift = tiled ? [0.5, 0.5, 0.5] : null,
        };
        var model = new SurveyModel
        {
            CaveFeatureId = survey.CaveFeatureId,
            CaveSurveyId = survey.Id,
            Name = survey.Title,
            FileId = file.Id,
            Format = SurveyModelFormat.Laz,
            Status = tiled ? SurveyModelStatus.Ready : SurveyModelStatus.Processing,
            PointCloud = facts.ToJson(),
        };
        db.AddRange(document, version, file, model);
        await db.SaveChangesAsync();
        return model.Id;
    }
}
