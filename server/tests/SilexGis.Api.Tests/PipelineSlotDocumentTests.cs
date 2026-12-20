// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A release's drawing written into a document of an ordinary cave: a new document typed as a map,
/// attached to the cave as its plan, tagged as a survey's output, owned by the publisher and open to
/// the cave's own audience; a new revision at every later publication, noted with the release and
/// keeping its attachment; a revision a person added replaced rather than taken for unchanged; a
/// document deleted or in the bin made again; a second publisher writing into the first one's document.
/// </summary>
public sealed class PipelineSlotDocumentTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Sha = "cdef0123456789abcdef0123456789abcdef0123";

    private PipelineWriterKit kit = null!;

    public async ValueTask InitializeAsync() => kit = await PipelineWriterKit.StartAsync(postgres.ConnectionString, "pipe-slotdoc");

    public ValueTask DisposeAsync() => kit.DisposeAsync();

    [Fact]
    public async Task A_new_plan_of_an_ordinary_cave_is_a_map_attached_as_its_plan_tagged_owned_by_the_publisher_and_open_as_the_cave_is()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var release = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("a plan"), Data("a table"));

        var plan = await kit.Harness.RunAsync(release, await kit.OutputAsync(release, "plan"), caveId, kit.OwnerId, null, PublishActionKind.Create);
        var data = await kit.Harness.RunAsync(release, await kit.OutputAsync(release, "data"), caveId, kit.OwnerId, null, PublishActionKind.Create);

        var written = plan.Written.ShouldNotBeNull();
        await kit.DbAsync(async db =>
        {
            var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == written.EntityId);
            document.OwnerUserId.ShouldBe(kit.OwnerId);
            document.Visibility.ShouldBe(Visibility.Authenticated, "the cave's own audience");
            document.CavingGroupId.ShouldBeNull();
            document.Title.ShouldBe("plan");
            document.UploadBatchId.ShouldBe(plan.Version.UploadBatchId, "it arrived with the publication's survey version");
            var map = await db.DocumentTypes.AsNoTracking().SingleAsync(t => t.Code == DocumentSlotWriter.DrawingType);
            document.DocumentTypeId.ShouldBe(map.Id);
            var version = await db.DocumentVersions.AsNoTracking().SingleAsync(v => v.DocumentId == document.Id);
            version.ChangeNote.ShouldBe("Release 1 · cdef01234567");
            var attachment = await db.Attachments.AsNoTracking().SingleAsync(a => a.FileId == written.StoredFileId);
            attachment.FeatureId.ShouldBe(caveId);
            attachment.Role.ShouldBe(AttachmentRole.Map2d);
            (await db.Taggings.CountAsync(t => t.EntityType == AttachedEntityType.StoredFile && t.EntityId == written.StoredFileId
                && db.Tags.Any(g => g.Id == t.TagId && g.Name == SurveyUploadArtefactStore.OutputTagName))).ShouldBe(1);

            // Anything that is not a drawing is attached as another file and has no kind.
            var other = data.Written.ShouldNotBeNull();
            (await db.Documents.AsNoTracking().SingleAsync(d => d.Id == other.EntityId)).DocumentTypeId.ShouldBeNull();
            (await db.Attachments.AsNoTracking().SingleAsync(a => a.FileId == other.StoredFileId)).Role.ShouldBe(AttachmentRole.Other);
        });
    }

    [Fact]
    public async Task The_next_publication_adds_a_revision_noted_with_its_release_and_the_attachment_follows()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var first = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("first plan"));
        var made = await kit.Harness.RunAsync(first, await kit.OutputAsync(first, "plan"), caveId, kit.OwnerId, null, PublishActionKind.Create);
        var second = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("second plan"));

        var next = await kit.Harness.RunAsync(
            second, await kit.OutputAsync(second, "plan"), caveId, kit.OwnerId, made.Slot, PublishActionKind.Update);

        var written = next.Written.ShouldNotBeNull();
        written.EntityId.ShouldBe(made.Written!.EntityId);
        await kit.DbAsync(async db =>
        {
            var head = await db.DocumentVersions.AsNoTracking().SingleAsync(v => v.DocumentId == written.EntityId && v.IsCurrent);
            head.ChangeNote.ShouldBe("Release 2 · cdef01234567");
            (await db.StoredFiles.AsNoTracking().SingleAsync(f => f.Id == written.StoredFileId)).DocumentVersionId.ShouldBe(head.Id);
            var attachment = await db.Attachments.AsNoTracking().SingleAsync(a => a.FeatureId == caveId);
            attachment.FileId.ShouldBe(written.StoredFileId!.Value, "the attachment moves onto the new revision");
            (await db.Documents.AsNoTracking().SingleAsync(d => d.Id == written.EntityId)).Title.ShouldBe("plan");
        });
    }

    [Fact]
    public async Task A_revision_a_person_added_is_replaced_and_not_taken_for_unchanged()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var first = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("published plan"));
        var made = await kit.Harness.RunAsync(first, await kit.OutputAsync(first, "plan"), caveId, kit.OwnerId, null, PublishActionKind.Create);
        var documentId = made.Written.ShouldNotBeNull().EntityId;
        await kit.HandRevisionAsync(documentId, "hand.pdf", Encoding.UTF8.GetBytes("a plan a person drew over"));

        // The same release published again: unchanged against what the pipeline wrote, changed against
        // what the document holds now — and the latter is what counts.
        var again = await kit.Harness.RunAsync(
            first, await kit.OutputAsync(first, "plan"), caveId, kit.OwnerId, made.Slot, PublishActionKind.Update);

        var before = again.Before.ShouldNotBeNull();
        before.LastSha256.ShouldBe((await kit.OutputAsync(first, "plan")).Sha256);
        before.CurrentSha256.ShouldNotBe(before.LastSha256);
        again.Written.ShouldNotBeNull();
        await kit.DbAsync(async db =>
        {
            var versions = await db.DocumentVersions.AsNoTracking().Where(v => v.DocumentId == documentId).OrderBy(v => v.VersionNumber).ToListAsync();
            versions.Count.ShouldBe(3, "the hand revision stays in the history beneath the published one");
            versions[^1].IsCurrent.ShouldBeTrue();
            versions[^1].ChangeNote.ShouldBe("Release 1 · cdef01234567");
        });
    }

    [Fact]
    public async Task A_document_deleted_or_in_the_bin_is_gone_to_the_facts_refused_as_changed_and_made_again()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var first = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("plan to bin"));
        var made = await kit.Harness.RunAsync(first, await kit.OutputAsync(first, "plan"), caveId, kit.OwnerId, null, PublishActionKind.Create);
        var documentId = made.Written.ShouldNotBeNull().EntityId;
        await kit.DbAsync(db => db.Documents.Where(d => d.Id == documentId)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.DeletedAt, DateTimeOffset.UtcNow).SetProperty(d => d.DeletedByUserId, kit.OwnerId)));

        var second = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("plan after the bin"));
        var refused = await kit.Harness.RunAsync(
            second, await kit.OutputAsync(second, "plan"), caveId, kit.OwnerId, made.Slot, PublishActionKind.Update);
        refused.Before.ShouldNotBeNull().EntityThere.ShouldBeFalse();
        refused.Refused.ShouldBe(PublishCodes.ChangedMeanwhile);

        var remade = await kit.Harness.RunAsync(
            second, await kit.OutputAsync(second, "plan"), caveId, kit.OwnerId, made.Slot, PublishActionKind.Create);
        remade.Written.ShouldNotBeNull().EntityId.ShouldNotBe(documentId);
        remade.Slot.ShouldNotBeNull().DocumentId.ShouldBe(remade.Written.EntityId, "the slot names the document made again");
    }

    [Fact]
    public async Task A_second_publisher_writes_into_the_first_publishers_document()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var first = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("first publisher's plan"));
        var made = await kit.Harness.RunAsync(first, await kit.OutputAsync(first, "plan"), caveId, kit.OwnerId, null, PublishActionKind.Create);
        var otherId = await AuthHelper.CreateUserAsync(kit.Factory, GlobalRoles.Editor, $"pipe-slotdoc-second-{Guid.NewGuid():N}@t.local");
        var second = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("second publisher's plan"));

        var next = await kit.Harness.RunAsync(second, await kit.OutputAsync(second, "plan"), caveId, otherId, made.Slot, PublishActionKind.Update);

        var written = next.Written.ShouldNotBeNull();
        await kit.DbAsync(async db =>
        {
            (await db.Documents.AsNoTracking().SingleAsync(d => d.Id == written.EntityId)).OwnerUserId.ShouldBe(kit.OwnerId);
            (await db.DocumentVersions.AsNoTracking().SingleAsync(v => v.DocumentId == written.EntityId && v.IsCurrent)).UploadedBy.ShouldBe(otherId);
        });
    }

    private async Task<(Guid CaveId, Guid ProjectId)> CaveAndLinkAsync()
    {
        var caveId = await kit.CaveAsync(locationProtected: false);
        return (caveId, await kit.LinkAsync(caveId));
    }

    private static MadeUpOutput Plan(string text) => new("main", "plan", "document", Encoding.UTF8.GetBytes(text), "main/plan.pdf");

    private static MadeUpOutput Data(string text) => new("main", "data", "document", Encoding.UTF8.GetBytes(text), "main/stations.csv");
}
