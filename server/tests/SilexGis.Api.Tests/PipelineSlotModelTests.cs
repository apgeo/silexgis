// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A release's model written into the cave's survey model: made at the first publication, given the
/// next file under the same id at every later one with the reading queued again and the person's
/// name and placement untouched; the cave's current mark moved only when asked for and agreed to; a
/// file a person put there reported as the model's own and replaced; the Therion and the Survex model
/// of one compile kept on one version; and a publication's version pruned without its model.
/// </summary>
/// <remarks>
/// The writer runs through the harness that calls it as a publication will. A model's reading is a
/// job of its own and is not run: what is checked is that it is queued, or that it is not.
/// </remarks>
public sealed class PipelineSlotModelTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Sha = "456789abcdef0123456789abcdef0123456789ab";

    private PipelineWriterKit kit = null!;

    public async ValueTask InitializeAsync() => kit = await PipelineWriterKit.StartAsync(postgres.ConnectionString, "pipe-slotmodel");

    public ValueTask DisposeAsync() => kit.DisposeAsync();

    [Fact]
    public async Task The_first_publication_makes_a_model_and_queues_its_reading_and_the_next_replaces_its_file_under_the_same_id()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var first = await ReleaseAsync(projectId, caveId, Lox("first lox"));
        var made = await kit.Harness.RunAsync(
            first, await kit.OutputAsync(first, "lox"), caveId, kit.OwnerId, null, PublishActionKind.Create,
            acknowledged: [PublishPowers.CurrentModel]);

        var modelId = made.Written.ShouldNotBeNull().EntityId;
        var firstFile = made.Written.StoredFileId.ShouldNotBeNull();
        await kit.DbAsync(async db =>
        {
            var model = await db.SurveyModels.AsNoTracking().SingleAsync(m => m.Id == modelId);
            model.Format.ShouldBe(SurveyModelFormat.Lox);
            model.SurveyUploadId.ShouldBe(made.Version.Id);
            model.CaveSurveyId.ShouldBe(made.Version.CaveSurveyId);
            model.SourceEpsg.ShouldBe(32635);
            model.IsCurrent.ShouldBeTrue("asked for and agreed to");
            (await SurveyModelReading.OutstandingAsync(db, CancellationToken.None)).ShouldContain(modelId);

            // A person names and places the model; the next publication leaves both.
            var tracked = await db.SurveyModels.SingleAsync(m => m.Id == modelId);
            tracked.Name = "Named by hand";
            tracked.Description = "Described by hand";
            tracked.PlacementHeadingDeg = 12.5;
            await db.SaveChangesAsync();
        });

        var second = await ReleaseAsync(projectId, caveId, Lox("second lox"));
        var replaced = await kit.Harness.RunAsync(
            second, await kit.OutputAsync(second, "lox"), caveId, kit.OwnerId, made.Slot, PublishActionKind.Update,
            acknowledged: [PublishPowers.CurrentModel]);

        replaced.Before.ShouldNotBeNull().CurrentSha256.ShouldBe((await kit.OutputAsync(first, "lox")).Sha256);
        replaced.Written.ShouldNotBeNull().EntityId.ShouldBe(modelId, "the same model, under the same id");
        replaced.Written.StoredFileId.ShouldNotBe(firstFile);
        await kit.DbAsync(async db =>
        {
            var model = await db.SurveyModels.AsNoTracking().SingleAsync(m => m.Id == modelId);
            model.FileId.ShouldBe(replaced.Written.StoredFileId!.Value);
            model.Name.ShouldBe("Named by hand");
            model.Description.ShouldBe("Described by hand");
            model.PlacementHeadingDeg.ShouldBe(12.5);
            (await db.SurveyModels.CountAsync(m => m.CaveFeatureId == caveId)).ShouldBe(1);
            (await SurveyModelReading.OutstandingAsync(db, CancellationToken.None)).ShouldContain(modelId);
            var revisions = await db.DocumentVersions.AsNoTracking()
                .Where(v => db.StoredFiles.Any(f => f.DocumentVersionId == v.Id && (f.Id == firstFile || f.Id == model.FileId)))
                .Select(v => v.DocumentId).Distinct().CountAsync();
            revisions.ShouldBe(1, "the new file is a revision of the model's own document");
        });
    }

    [Fact]
    public async Task The_current_mark_moves_only_when_the_publication_was_agreed_to()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var release = await ReleaseAsync(projectId, caveId, Lox("lox asking for the mark"));

        var notAgreed = await kit.Harness.RunAsync(
            release, await kit.OutputAsync(release, "lox"), caveId, kit.OwnerId, null, PublishActionKind.Create);

        await kit.DbAsync(async db =>
            (await db.SurveyModels.AsNoTracking().SingleAsync(m => m.Id == notAgreed.Written!.EntityId)).IsCurrent.ShouldBeFalse());

        var next = await ReleaseAsync(projectId, caveId, Lox("lox asking again"));
        await kit.Harness.RunAsync(
            next, await kit.OutputAsync(next, "lox"), caveId, kit.OwnerId, notAgreed.Slot, PublishActionKind.Update,
            acknowledged: [PublishPowers.CurrentModel]);
        await kit.DbAsync(async db =>
            (await db.SurveyModels.AsNoTracking().SingleAsync(m => m.Id == notAgreed.Written!.EntityId)).IsCurrent.ShouldBeTrue());
    }

    [Fact]
    public async Task A_model_whose_file_a_person_replaced_reports_its_own_hash_and_is_replaced()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var first = await ReleaseAsync(projectId, caveId, Lox("published lox"));
        var made = await kit.Harness.RunAsync(first, await kit.OutputAsync(first, "lox"), caveId, kit.OwnerId, null, PublishActionKind.Create);
        var modelId = made.Written.ShouldNotBeNull().EntityId;

        // A person replaces the model's file by hand, as the model's own page does.
        var documentId = await kit.DbAsync(db => db.DocumentVersions.AsNoTracking()
            .Where(v => db.StoredFiles.Any(f => f.DocumentVersionId == v.Id && f.Id == made.Written.StoredFileId))
            .Select(v => v.DocumentId).SingleAsync());
        var handFile = await kit.HandRevisionAsync(documentId, "hand.lox", Encoding.UTF8.GetBytes("a lox a person put there"));
        await kit.DbAsync(db => db.SurveyModels.Where(m => m.Id == modelId).ExecuteUpdateAsync(s => s.SetProperty(m => m.FileId, handFile)));
        var handSha = await kit.DbAsync(db => db.StoredFiles.AsNoTracking().Where(f => f.Id == handFile).Select(f => f.Sha256).SingleAsync());

        var second = await ReleaseAsync(projectId, caveId, Lox("published lox"));
        var replaced = await kit.Harness.RunAsync(
            second, await kit.OutputAsync(second, "lox"), caveId, kit.OwnerId, made.Slot, PublishActionKind.Update);

        var before = replaced.Before.ShouldNotBeNull();
        before.CurrentSha256.ShouldBe(handSha, "the facts read the file the model holds now");
        before.CurrentSha256.ShouldNotBe(before.LastSha256);
        replaced.Written.ShouldNotBeNull().EntityId.ShouldBe(modelId);
        await kit.DbAsync(async db =>
            (await db.SurveyModels.AsNoTracking().SingleAsync(m => m.Id == modelId)).FileId.ShouldBe(replaced.Written.StoredFileId!.Value));
    }

    [Fact]
    public async Task The_Therion_and_the_Survex_model_of_one_target_stay_on_one_version_when_only_one_of_them_changed()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var first = await ReleaseAsync(projectId, caveId, Lox("twin lox"), Survex("twin 3d"));
        var lox = await kit.Harness.RunAsync(first, await kit.OutputAsync(first, "lox"), caveId, kit.OwnerId, null, PublishActionKind.Create);
        var survex = await kit.Harness.RunAsync(first, await kit.OutputAsync(first, "3d"), caveId, kit.OwnerId, null, PublishActionKind.Create);
        var loxId = lox.Written.ShouldNotBeNull().EntityId;
        var survexId = survex.Written.ShouldNotBeNull().EntityId;

        await kit.DbAsync(async db =>
        {
            // Read beside the Therion model it would give the cave a second set of the same stations.
            (await SurveyModelReading.OutstandingAsync(db, CancellationToken.None)).ShouldNotContain(survexId);
            (await db.SurveyModels.AsNoTracking().SingleAsync(m => m.Id == survexId)).IsCurrent
                .ShouldBeTrue("a Survex model takes the mark when nobody holds it, as an upload's does");
        });

        // The next publication changes the Therion model only; the Survex model is tended all the same.
        var second = await ReleaseAsync(projectId, caveId, Lox("changed twin lox"), Survex("twin 3d"));
        var changed = await kit.Harness.RunAsync(
            second, await kit.OutputAsync(second, "lox"), caveId, kit.OwnerId, lox.Slot, PublishActionKind.Update);
        await TendAsync(survex.Slot.ShouldNotBeNull(), caveId, changed.Version.Id);

        await kit.DbAsync(async db =>
        {
            var models = await db.SurveyModels.AsNoTracking().Where(m => m.CaveFeatureId == caveId).ToListAsync();
            models.Count.ShouldBe(2);
            models.ShouldAllBe(m => m.SurveyUploadId == changed.Version.Id, "the twins name one version");
            (await SurveyModelReading.OutstandingAsync(db, CancellationToken.None)).ShouldNotContain(survexId);
        });
    }

    [Fact]
    public async Task Pruning_a_publications_version_leaves_its_model_and_the_models_document()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var release = await ReleaseAsync(projectId, caveId, Lox("lox to keep"));
        var made = await kit.Harness.RunAsync(release, await kit.OutputAsync(release, "lox"), caveId, kit.OwnerId, null, PublishActionKind.Create);
        var modelId = made.Written.ShouldNotBeNull().EntityId;
        var documentId = await kit.DbAsync(db => db.DocumentVersions.AsNoTracking()
            .Where(v => db.StoredFiles.Any(f => f.DocumentVersionId == v.Id && f.Id == made.Written.StoredFileId))
            .Select(v => v.DocumentId).SingleAsync());

        await kit.DbAsync(async db =>
        {
            (await db.SurveyUploadFiles.CountAsync(f => f.SurveyModelId == modelId || f.DocumentId == documentId))
                .ShouldBe(0, "a publication's version records no output: the slot holds what it wrote");
        });

        await using (var scope = kit.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SurveyUploadArtefactStore>().PruneAsync(made.Version.Id, CancellationToken.None);
        }

        await kit.DbAsync(async db =>
        {
            (await db.SurveyModels.AnyAsync(m => m.Id == modelId)).ShouldBeTrue();
            (await db.Documents.AnyAsync(d => d.Id == documentId)).ShouldBeTrue();
        });
    }

    private async Task<(Guid CaveId, Guid ProjectId)> CaveAndLinkAsync()
    {
        var caveId = await kit.CaveAsync(locationProtected: false);
        return (caveId, await kit.LinkAsync(caveId));
    }

    private async Task<PipelineRelease> ReleaseAsync(Guid projectId, Guid caveId, params MadeUpOutput[] outputs)
    {
        var release = await kit.ReleaseAsync(projectId, caveId, Sha, outputs);
        await kit.PlaceAsync(release, 32635);
        return release;
    }

    private static MadeUpOutput Lox(string text) =>
        new("main", "lox", "model", Encoding.UTF8.GetBytes(text), "main/survey.lox", Current: true);

    private static MadeUpOutput Survex(string text) => new("main", "3d", "model", Encoding.UTF8.GetBytes(text), "main/survey.3d");

    /// <summary>Tends one model slot with a publication's version, as a publication tends every live slot of a target it covers.</summary>
    private async Task TendAsync(PipelineSlot slot, Guid caveId, Guid versionId)
    {
        await using var scope = kit.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var writer = scope.ServiceProvider.GetServices<ISlotWriter>().Single(w => w.Role == PipelineSlotRole.Model);
        var cave = await db.Features.SingleAsync(f => f.Id == caveId);
        var version = await db.SurveyUploads.SingleAsync(u => u.Id == versionId);
        var publisher = await AccessContextResolver.ResolveAsync(db, kit.OwnerId);
        await writer.TendAsync(slot, cave, [cave.Id], version, publisher, CancellationToken.None);
        await db.SaveChangesAsync();
    }
}
