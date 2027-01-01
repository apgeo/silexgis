// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests.Support;

/// <summary>How a picture comes to draw a cave, for a page that shows pictures to people without an account.</summary>
public enum DrawnBy
{
    /// <summary>A linked repository published it, over a build that covered the cave.</summary>
    Publication,

    /// <summary>A linked repository publishes it, and is linked to the cave now.</summary>
    Link,

    /// <summary>A person saved it out of a build that covered the cave.</summary>
    SavedOutput,

    /// <summary>It keeps the file of a map sheet somebody uploaded and tied to the cave.</summary>
    SheetTiedByHand,

    /// <summary>It keeps the file of a map sheet a repository published over a build that covered the cave.</summary>
    PublishedSheet,

    /// <summary>It kept the file of a map sheet of the cave that was deleted since.</summary>
    DeletedSheet,

    /// <summary>It is the picture of a phone's map of the cave.</summary>
    PhoneMap,

    /// <summary>A survey upload of the cave stored it.</summary>
    SurveyUpload,
}

/// <summary>Says of a picture already uploaded that it draws a cave, in the rows each way of it leaves.</summary>
internal static class DrawnCaveRows
{
    public static async Task AddAsync(SilexGisDbContext db, DrawnBy how, Guid documentId, Guid fileId, Guid cave)
    {
        var owner = await db.Documents.Where(d => d.Id == documentId).Select(d => d.OwnerUserId).SingleAsync();
        Guid[] caves = [cave];
        var document = db.Documents.Where(d => d.Id == documentId);
        switch (how)
        {
            case DrawnBy.Publication:
                await document.ExecuteUpdateAsync(s => s.SetProperty(d => d.BuildCaves, caves).SetProperty(d => d.WrittenByRepository, true));
                break;
            case DrawnBy.SavedOutput:
                await document.ExecuteUpdateAsync(s => s.SetProperty(d => d.BuildCaves, caves));
                break;
            case DrawnBy.DeletedSheet:
                await document.ExecuteUpdateAsync(s => s.SetProperty(d => d.LayerCaves, caves));
                break;
            case DrawnBy.Link:
                await document.ExecuteUpdateAsync(s => s.SetProperty(d => d.BuildCaves, Array.Empty<Guid>()).SetProperty(d => d.WrittenByRepository, true));
                var link = new PipelineProject
                {
                    CaveFeatureId = cave, Name = "invented", RepositoryUrl = $"https://git.invalid/{Guid.NewGuid():N}.git", Branch = "main", OwnerUserId = owner,
                };
                db.PipelineProjects.Add(link);
                db.PipelineSlots.Add(new PipelineSlot
                {
                    PipelineProjectId = link.Id, TargetId = "main", OutputId = "plan", Role = PipelineSlotRole.Document, CaveFeatureId = cave, DocumentId = documentId,
                });
                break;
            case DrawnBy.SheetTiedByHand:
            case DrawnBy.PublishedSheet:
                db.GeoreferencedMaps.Add(new GeoreferencedMap
                {
                    Name = "invented", FileId = fileId, SourceFileId = fileId, MapKind = MapKind.CaveMap, OwnerUserId = owner,
                    CaveFeatureId = how == DrawnBy.SheetTiedByHand ? cave : null,
                    BuildCaves = how == DrawnBy.PublishedSheet ? caves : null,
                });
                break;
            case DrawnBy.PhoneMap:
                db.RasterMaps.Add(new RasterMap { Id = Guid.CreateVersion7(), CaveFeatureId = cave, Title = "invented", DocumentId = documentId, OwnerUserId = owner });
                break;
            case DrawnBy.SurveyUpload:
                var survey = new CaveSurvey { CaveFeatureId = cave, Title = "invented" };
                var batch = new UploadBatch { StartedByUserId = owner };
                db.CaveSurveys.Add(survey);
                db.UploadBatches.Add(batch);
                db.SurveyUploads.Add(new SurveyUpload
                {
                    SurveyTitle = "invented", CaveFeatureId = cave, CaveSurveyId = survey.Id, UploadBatchId = batch.Id, RequestedBy = owner,
                });
                await db.SaveChangesAsync();
                await document.ExecuteUpdateAsync(s => s.SetProperty(d => d.UploadBatchId, batch.Id));
                break;
        }

        await db.SaveChangesAsync();
    }
}
