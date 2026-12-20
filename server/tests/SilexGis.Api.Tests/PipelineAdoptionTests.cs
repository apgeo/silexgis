// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Storage;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Storage;

namespace SilexGis.Api.Tests;

/// <summary>
/// The first publication of a link whose survey an earlier build already gave the cave its current
/// model: the publication takes that model over — same id — and takes it away from the version that
/// made it, so that version's clean-up, its page and its public link no longer reach it. Pruning that
/// old version afterwards, with the model no longer current, by the installation's sweep and by the
/// storage report's reclaim, leaves the model with its centreline, its station links and its document.
/// </summary>
/// <remarks>
/// The earlier build is written straight into the tables as the import used to leave it: a version of
/// the link's survey with an output row naming the model and the model's document, the model current,
/// a centreline read from it, stations and a link to one of them; and a newer version of the same
/// survey with an output of its own, so the old one is among the versions the clean-up may prune.
/// Every file is a few invented bytes.
/// </remarks>
public sealed class PipelineAdoptionTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PipelineWriterKit kit = null!;

    public async ValueTask InitializeAsync() =>
        kit = await PipelineWriterKit.StartAsync(
            postgres.ConnectionString,
            "pipe-adopt",
            new Dictionary<string, string?> { ["SurveyUploads:KeepArtefactVersions"] = "1" });

    public ValueTask DisposeAsync() => kit.DisposeAsync();

    [Fact]
    public async Task The_first_publication_takes_the_earlier_builds_current_model_over_and_takes_it_away_from_that_version()
    {
        var earlier = await EarlierBuildAsync();
        var token = await PublicLinkAsync(earlier.OldVersionId);
        (await PublicPageAsync(token)).ShouldContain("old.lox", Case.Sensitive, "the old version's public link lists its model before the publication");
        (await PagesOfAsync(earlier.OldVersionId)).ShouldContain(earlier.ModelId.ToString());

        var pass = await PublishAsync(earlier, "first published lox");

        pass.Refused.ShouldBeNull();
        pass.Written.ShouldNotBeNull().EntityId.ShouldBe(earlier.ModelId, "the slot takes the model over under the same id");
        pass.Written.Notes.AdoptedFromVersion.ShouldBe(earlier.OldVersionId);
        await kit.DbAsync(async db =>
        {
            (await db.SurveyUploadFiles.CountAsync(f => f.SurveyModelId == earlier.ModelId || f.DocumentId == earlier.ModelDocumentId))
                .ShouldBe(0, "no version's output row names the adopted model or its document any more");
            var model = await db.SurveyModels.AsNoTracking().SingleAsync(m => m.Id == earlier.ModelId);
            model.SurveyUploadId.ShouldBe(pass.Version.Id, "the model belongs to the publication's version now");
            model.IsCurrent.ShouldBeTrue();
        });

        // The old version's page lists no model, and its public link does not serve the file the
        // publication has just put into it.
        (await PagesOfAsync(earlier.OldVersionId)).ShouldNotContain(earlier.ModelId.ToString());
        var page = await PublicPageAsync(token);
        page.ShouldNotContain("old.lox");
        page.ShouldNotContain("survey.lox");
    }

    [Fact]
    public async Task The_old_versions_page_says_its_model_was_taken_over_once_a_publication_that_took_it_has_applied()
    {
        var earlier = await EarlierBuildAsync();
        (await PagesOfAsync(earlier.OldVersionId)).ShouldNotContain("modelTakenOver");

        var pass = await PublishAsync(earlier, "first published lox");
        pass.Written.ShouldNotBeNull().Notes.AdoptedFromVersion.ShouldBe(earlier.OldVersionId);

        // The harness writes the slot alone; the publication's row, with the result the apply writes,
        // is added here — first still applying, then applied.
        var publicationId = Guid.CreateVersion7();
        await kit.DbAsync(async db =>
        {
            var release = await db.PipelineReleases.AsNoTracking().Where(r => r.PipelineProjectId == earlier.ProjectId).Select(r => r.Id).FirstAsync();
            var number = (await db.PipelinePublications.Where(p => p.PipelineProjectId == earlier.ProjectId).MaxAsync(p => (int?)p.Number) ?? 0) + 1;
            db.PipelinePublications.Add(new PipelinePublication
            {
                Id = publicationId,
                PipelineProjectId = earlier.ProjectId,
                Number = number,
                PipelineReleaseId = release,
                Targets = ["main"],
                CoveredCaves = [earlier.CaveId],
                Kind = PipelinePublicationKind.Publish,
                Mode = PipelinePublicationMode.Manual,
                PublishedBy = kit.OwnerId,
                Status = PipelinePublicationStatus.Applying,
                Result = new PublicationResult(
                    [new PublicationResultAction("main", "lox", "model", "created", EntityId: earlier.ModelId, Notes: pass.Written.Notes)],
                    []).ToJson(),
            });
            await db.SaveChangesAsync();
        });
        (await PagesOfAsync(earlier.OldVersionId)).ShouldNotContain("modelTakenOver", Case.Sensitive, "a publication still applying has taken nothing over yet");

        await kit.DbAsync(async db =>
            await db.PipelinePublications.Where(p => p.Id == publicationId)
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.Status, PipelinePublicationStatus.Applied)));
        using var page = JsonDocument.Parse(await PagesOfAsync(earlier.OldVersionId));
        page.RootElement.GetProperty("modelTakenOver").GetBoolean().ShouldBeTrue();
        (await PagesOfAsync(pass.Version.Id)).ShouldNotContain("modelTakenOver", Case.Sensitive, "the publication's own version took nothing over from itself");
    }

    [Theory]
    [InlineData("sweep")]
    [InlineData("reclaim")]
    public async Task Pruning_the_old_version_after_adoption_leaves_the_model_its_centreline_its_station_links_and_its_document(string how)
    {
        var earlier = await EarlierBuildAsync();
        await PublishAsync(earlier, "first published lox");

        // A person moves the cave's current mark elsewhere: the model no longer stays for being current.
        await kit.DbAsync(db => db.SurveyModels.Where(m => m.Id == earlier.ModelId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.IsCurrent, false)));

        await PruneAsync(how);

        await kit.DbAsync(async db =>
        {
            (await db.SurveyModels.AnyAsync(m => m.Id == earlier.ModelId)).ShouldBeTrue("the model a live slot names is not pruned");
            (await db.Centerlines.AnyAsync(c => c.SurveyModelId == earlier.ModelId)).ShouldBeTrue("its centreline stays");
            (await db.SurveyStations.CountAsync(s => s.SurveyModelId == earlier.ModelId)).ShouldBe(2);
            (await db.ResLinkMembers.CountAsync(m => m.EntityType == AttachedEntityType.SurveyModel && m.EntityId == earlier.ModelId))
                .ShouldBe(1, "the link to its station stays");
            (await db.Documents.AnyAsync(d => d.Id == earlier.ModelDocumentId)).ShouldBeTrue("its document stays");

            // The prune did run: the old version's own rows are gone, so the model's survival is the
            // detaching and the slot's doing, not a prune that never happened.
            (await db.SurveyUploadFiles.CountAsync(f => f.SurveyUploadId == earlier.OldVersionId && f.Role == SurveyUploadFileRole.Output))
                .ShouldBe(0, $"the {how} pruned the old version");
        });
    }

    [Fact]
    public async Task A_model_named_by_a_live_slot_survives_the_prune_of_a_version_whose_row_still_names_it()
    {
        // Whatever path names a slot's model in an output row again, the prune asks the slot table.
        var earlier = await EarlierBuildAsync();
        var pass = await PublishAsync(earlier, "first published lox");
        await kit.DbAsync(async db =>
        {
            db.SurveyUploadFiles.Add(new SurveyUploadFile
            {
                SurveyUploadId = earlier.OldVersionId,
                Name = "again.lox",
                Role = SurveyUploadFileRole.Output,
                Status = SurveyUploadFileStatus.Stored,
                Output = "lox",
                SurveyModelId = earlier.ModelId,
                DocumentId = earlier.ModelDocumentId,
            });
            await db.SaveChangesAsync();
            await db.SurveyModels.Where(m => m.Id == earlier.ModelId).ExecuteUpdateAsync(s => s.SetProperty(m => m.IsCurrent, false));
        });
        pass.Slot.ShouldNotBeNull();

        await PruneAsync("reclaim");

        await kit.DbAsync(async db =>
        {
            (await db.SurveyModels.AnyAsync(m => m.Id == earlier.ModelId)).ShouldBeTrue();
            (await db.Centerlines.AnyAsync(c => c.SurveyModelId == earlier.ModelId)).ShouldBeTrue();
            (await db.Documents.AnyAsync(d => d.Id == earlier.ModelDocumentId)).ShouldBeTrue();
        });
    }

    private sealed record EarlierBuild(Guid CaveId, Guid ProjectId, Guid SurveyId, Guid OldVersionId, Guid ModelId, Guid ModelDocumentId);

    /// <summary>
    /// A link of a new cave whose survey an earlier build compiled twice: the older version made the
    /// cave's current model, the newer one stored an output of its own.
    /// </summary>
    private async Task<EarlierBuild> EarlierBuildAsync()
    {
        var caveId = await kit.CaveAsync(locationProtected: false);
        var projectId = await kit.LinkAsync(caveId);
        await using var scope = kit.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var intake = scope.ServiceProvider.GetRequiredService<ContentIntake>();
        var documents = scope.ServiceProvider.GetRequiredService<DocumentWriteService>();

        var survey = new CaveSurvey
        {
            CaveFeatureId = caveId,
            Title = "Invented repository",
            Source = SurveyOrigin.Therion,
            ExternalKey = "repository-" + projectId.ToString("N"),
        };
        db.CaveSurveys.Add(survey);
        var link = await db.PipelineProjects.SingleAsync(p => p.Id == projectId);
        link.CaveSurveyId = survey.Id;

        var old = Version(caveId, survey.Id, DateTimeOffset.UtcNow.AddDays(-2), db);
        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes("old invented lox"));
        var content = await intake.FromStreamAsync(bytes, "old.lox", null, CancellationToken.None);
        var stored = documents.Create(content, "old.lox", kit.OwnerId, kit.OwnerId);
        db.Documents.Local.First(d => d.Id == stored.Version.DocumentId).UploadBatchId = old.UploadBatchId;
        var model = new SurveyModel
        {
            CaveFeatureId = caveId,
            Name = "Invented survey",
            FileId = stored.File.Id,
            Format = SurveyModelFormat.Lox,
            CaveSurveyId = survey.Id,
            SurveyUploadId = old.Id,
            IsCurrent = true,
            SourceEpsg = 32635,
        };
        db.SurveyModels.Add(model);
        db.SurveyUploadFiles.Add(new SurveyUploadFile
        {
            SurveyUploadId = old.Id,
            Name = "old.lox",
            Role = SurveyUploadFileRole.Output,
            Status = SurveyUploadFileStatus.Stored,
            Output = "lox",
            Sha256 = content.Sha256,
            DocumentId = stored.Version.DocumentId,
            SurveyModelId = model.Id,
        });

        // A drawing of the old version beside its model, so the version still holds bytes to reclaim
        // once the model is taken away from it.
        using var planBytes = new MemoryStream(Encoding.UTF8.GetBytes("old invented plan"));
        var plan = documents.Create(
            await intake.FromStreamAsync(planBytes, "old-plan.pdf", null, CancellationToken.None), "old-plan.pdf", kit.OwnerId, kit.OwnerId);
        db.Documents.Local.First(d => d.Id == plan.Version.DocumentId).UploadBatchId = old.UploadBatchId;
        db.SurveyUploadFiles.Add(new SurveyUploadFile
        {
            SurveyUploadId = old.Id,
            Name = "old-plan.pdf",
            Role = SurveyUploadFileRole.Output,
            Status = SurveyUploadFileStatus.Stored,
            Output = "plan-pdf",
            DocumentId = plan.Version.DocumentId,
        });

        var newer = Version(caveId, survey.Id, DateTimeOffset.UtcNow.AddDays(-1), db);
        db.SurveyUploadFiles.Add(new SurveyUploadFile
        {
            SurveyUploadId = newer.Id,
            Name = "newer.pdf",
            Role = SurveyUploadFileRole.Output,
            Status = SurveyUploadFileStatus.Stored,
            Output = "plan-pdf",
        });

        foreach (var name in new[] { "S.1", "S.2" })
        {
            db.SurveyStations.Add(new SurveyStation
            {
                SurveyModelId = model.Id,
                Name = name,
                Position = new Point(new CoordinateZ(25.2, 45.5, 1200)) { SRID = 4326 },
                Flags = SurveyStationFlags.Underground,
            });
        }

        var resLink = new ResLink { ShortCode = Guid.NewGuid().ToString("N")[..8], CreatedBy = kit.OwnerId };
        db.ResLinks.Add(resLink);
        db.ResLinkMembers.Add(new ResLinkMember { ResLinkId = resLink.Id, FeatureId = caveId, IsMain = true, AddedBy = kit.OwnerId });
        db.ResLinkMembers.Add(new ResLinkMember
        {
            ResLinkId = resLink.Id,
            EntityType = AttachedEntityType.SurveyModel,
            EntityId = model.Id,
            AnchorKind = AnchorKind.ModelStation,
            Anchor = """{"station":"S.1"}""",
            SortOrder = 1,
            AddedBy = kit.OwnerId,
        });
        await db.SaveChangesAsync();

        var geometries = NtsGeometryServices.Instance.CreateGeometryFactory(4326);
        var path = geometries.CreateLineString([new Coordinate(25.2, 45.5), new Coordinate(25.201, 45.5005)]);
        await scope.ServiceProvider.GetRequiredService<FeatureWriteService>().CreateCenterlineAsync(
            new Feature { Name = "linie_inventata", Geom = geometries.CreateMultiLineString([path]) },
            new Centerline { CaveFeatureId = caveId, SurveyModelId = model.Id, PathCount = 1, Source = CenterlineSource.Extracted },
            firstBecomesDefault: false);
        await db.SaveChangesAsync();

        return new EarlierBuild(caveId, projectId, survey.Id, old.Id, model.Id, stored.Version.DocumentId);
    }

    private SurveyUpload Version(Guid caveId, Guid surveyId, DateTimeOffset at, SilexGisDbContext db)
    {
        var batch = new UploadBatch { StartedByUserId = kit.OwnerId, Source = UploadSource.SurveyUpload, Label = "earlier build", Status = UploadBatchStatus.Completed };
        db.UploadBatches.Add(batch);
        var version = new SurveyUpload
        {
            CaveFeatureId = caveId,
            CaveSurveyId = surveyId,
            UploadBatchId = batch.Id,
            Source = SurveyOrigin.Therion,
            SurveyTitle = "Invented repository",
            VersionAt = at,
            RequestedBy = kit.OwnerId,
            ExpiresAt = at.AddHours(24),
            Status = SurveyUploadStatus.Succeeded,
        };
        db.SurveyUploads.Add(version);
        return version;
    }

    /// <summary>The link's first publication of a release whose Loch model asks for the current mark, agreed to.</summary>
    private async Task<SlotHarnessResult> PublishAsync(EarlierBuild earlier, string text)
    {
        var release = await kit.ReleaseAsync(
            earlier.ProjectId,
            earlier.CaveId,
            "0123456789abcdef0123456789abcdef01234567",
            new MadeUpOutput("main", "lox", "model", Encoding.UTF8.GetBytes(text), "main/survey.lox", Current: true));
        return await kit.Harness.RunAsync(
            release,
            await kit.OutputAsync(release, "lox"),
            earlier.CaveId,
            kit.OwnerId,
            slot: null,
            PublishActionKind.Create,
            surveyId: earlier.SurveyId,
            acknowledged: [PublishPowers.CurrentModel]);
    }

    private async Task PruneAsync(string how)
    {
        await using var scope = kit.Factory.Services.CreateAsyncScope();
        if (how == "sweep")
        {
            var sweep = scope.ServiceProvider.GetServices<IProcessingJobHandler>()
                .Single(h => h.Kind == ProcessingJobKinds.SurveyUploadSweep);
            await sweep.ExecuteAsync(new ProcessingJob { Kind = ProcessingJobKinds.SurveyUploadSweep }, CancellationToken.None);
        }
        else
        {
            await scope.ServiceProvider.GetRequiredService<StorageReportService>()
                .ReclaimAsync(StorageReclaimGroups.OlderSurveyVersions, kit.OwnerId);
        }
    }

    private async Task<string> PublicLinkAsync(Guid versionId)
    {
        var made = await kit.Owner.PostAsJsonAsync(
            $"/api/v1/survey-uploads/{versionId}/public-link", new { audience = "organization", allowProtected = false });
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        return (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!["/p/survey/".Length..];
    }

    private async Task<string> PublicPageAsync(string token)
    {
        var page = await kit.Owner.GetAsync($"/api/v1/public/survey-uploads/{token}");
        var body = await page.Content.ReadAsStringAsync();
        page.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        return body;
    }

    private async Task<string> PagesOfAsync(Guid versionId)
    {
        var page = await kit.Owner.GetAsync($"/api/v1/survey-uploads/{versionId}");
        var body = await page.Content.ReadAsStringAsync();
        page.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        return body;
    }
}
