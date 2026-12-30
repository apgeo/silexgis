// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Permissions;

namespace SilexGis.Api.Tests;

/// <summary>
/// A repository's drawing of a protected cave never reaches a reader who may not place the cave:
/// the publication files it private and attaches it to nothing of the cave, so such a reader cannot
/// list it, find it or fetch its file, while a reader who may place the cave has it from the
/// repository. A cave protected after its drawing was published is caught up by the next
/// publication, which narrows the document and takes it off the cave and says so; an attachment a
/// person made to something else stays and is counted.
/// </summary>
/// <remarks>
/// The writer runs through the harness that calls it as a publication will. The cave is protected
/// in the last case straight in the table, so what is proved is the publication's own guarantee and
/// not what the path that protects a cave may also do.
/// </remarks>
public sealed class ProtectedCaveSlotDocumentTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Sha = "89abcdef0123456789abcdef0123456789abcdef";

    private PipelineWriterKit kit = null!;

    public async ValueTask InitializeAsync() => kit = await PipelineWriterKit.StartAsync(postgres.ConnectionString, "pipe-protdoc");

    public ValueTask DisposeAsync() => kit.DisposeAsync();

    [Fact]
    public async Task A_protected_caves_plan_reaches_no_reader_who_may_not_place_the_cave_and_reaches_a_placer_through_the_repository()
    {
        var caveId = await kit.CaveAsync(locationProtected: true);
        var projectId = await kit.LinkAsync(caveId);
        var release = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("protected plan"));

        var pass = await kit.Harness.RunAsync(release, await kit.OutputAsync(release, "plan"), caveId, kit.OwnerId, null, PublishActionKind.Create);

        var written = pass.Written.ShouldNotBeNull();
        var documentId = written.EntityId;
        var fileId = written.StoredFileId.ShouldNotBeNull();
        await kit.DbAsync(async db =>
        {
            var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == documentId);
            document.Visibility.ShouldBe(Visibility.Private);
            document.CavingGroupId.ShouldBeNull();
            (await db.Attachments.CountAsync(a => a.FileId == fileId && a.FeatureId == caveId))
                .ShouldBe(0, "a protected cave's drawing is attached to nothing of the cave");
        });

        // The reader reads the cave but not its position.
        (await kit.Viewer.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var listed = await kit.Viewer.GetAsync($"/api/v1/attachments?entityType=feature&entityId={caveId}");
        listed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await listed.Content.ReadAsStringAsync()).ShouldNotContain(fileId.ToString());
        (await kit.Viewer.GetAsync($"/api/v1/documents/{documentId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await kit.Viewer.GetAsync($"/api/v1/files/{fileId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Search admits a document a caller does not own only by the reach through what it hangs on;
        // that reach is empty for the reader.
        await kit.DbAsync(async db =>
        {
            var reader = await AccessContextResolver.ResolveAsync(db, kit.ViewerId);
            (await DocumentAccessRules.ReachedByAttachmentAsync(db, reader, [documentId], CancellationToken.None)).ShouldBeEmpty();
        });

        // A placer has the plan from the repository: the published file, and the slot naming the document.
        await kit.DbAsync(db => PublishingTestData.StageAsync(db, pass.Publication, caveId));
        var latest = await kit.Owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/plan");
        latest.StatusCode.ShouldBe(HttpStatusCode.OK, await latest.Content.ReadAsStringAsync());
        (await latest.Content.ReadAsStringAsync()).ShouldBe("protected plan");
        var slots = await kit.Owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/slots");
        slots.StatusCode.ShouldBe(HttpStatusCode.OK, await slots.Content.ReadAsStringAsync());
        var slot = (await slots.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
            .Single(s => s.GetProperty("outputId").GetString() == "plan");
        slot.GetProperty("entityId").GetGuid().ShouldBe(documentId);
        slot.GetProperty("needsProtecting").GetBoolean().ShouldBeFalse();

        // The reader gets neither.
        (await kit.Viewer.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/plan")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await kit.Viewer.GetAsync($"/api/v1/pipeline-projects/{projectId}/slots")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_cave_protected_after_a_publication_has_its_document_narrowed_and_detached_by_the_next_and_the_result_says_so()
    {
        var caveId = await kit.CaveAsync(locationProtected: false);
        var projectId = await kit.LinkAsync(caveId);
        var first = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("open plan"));
        var made = await kit.Harness.RunAsync(first, await kit.OutputAsync(first, "plan"), caveId, kit.OwnerId, null, PublishActionKind.Create);
        var documentId = made.Written.ShouldNotBeNull().EntityId;
        await kit.DbAsync(async db =>
        {
            (await db.Documents.AsNoTracking().SingleAsync(d => d.Id == documentId)).Visibility.ShouldBe(Visibility.Authenticated);
            (await db.Attachments.CountAsync(a => a.FileId == made.Written.StoredFileId && a.FeatureId == caveId)).ShouldBe(1);
        });

        await ProtectAsync(caveId);
        var second = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("plan after protection"));
        var next = await kit.Harness.RunAsync(
            second, await kit.OutputAsync(second, "plan"), caveId, kit.OwnerId, made.Slot, PublishActionKind.Update);

        next.Refused.ShouldBeNull();
        var notes = next.Notes.ShouldNotBeNull();
        notes.Narrowed.ShouldBeTrue();
        notes.Detached.ShouldBeTrue();
        notes.AttachedElsewhere.ShouldBe(0);
        await kit.DbAsync(async db =>
        {
            var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == documentId);
            document.Visibility.ShouldBe(Visibility.Private);
            document.CavingGroupId.ShouldBeNull();
            var files = await kit.FilesOfAsync(documentId);
            (await db.Attachments.CountAsync(a => files.Contains(a.FileId) && a.FeatureId == caveId)).ShouldBe(0);
        });
    }

    [Fact]
    public async Task A_publication_that_changes_nothing_of_the_plan_still_narrows_and_detaches_it()
    {
        var caveId = await kit.CaveAsync(locationProtected: false);
        var projectId = await kit.LinkAsync(caveId);
        var release = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("unchanged plan"));
        var made = await kit.Harness.RunAsync(release, await kit.OutputAsync(release, "plan"), caveId, kit.OwnerId, null, PublishActionKind.Create);

        await ProtectAsync(caveId);

        // The plan is unchanged, so the publication writes nothing into it; tending the slot is all it does.
        var notes = await TendOnlyAsync(made.Slot.ShouldNotBeNull(), caveId);
        notes.Narrowed.ShouldBeTrue();
        notes.Detached.ShouldBeTrue();
        await kit.DbAsync(async db =>
            (await db.Documents.AsNoTracking().SingleAsync(d => d.Id == made.Written!.EntityId)).Visibility.ShouldBe(Visibility.Private));
    }

    [Fact]
    public async Task A_hand_attachment_to_a_trip_stays_and_is_counted()
    {
        var caveId = await kit.CaveAsync(locationProtected: false);
        var projectId = await kit.LinkAsync(caveId);
        var first = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("plan for a trip"));
        var made = await kit.Harness.RunAsync(first, await kit.OutputAsync(first, "plan"), caveId, kit.OwnerId, null, PublishActionKind.Create);
        var tripId = Guid.CreateVersion7();
        await kit.DbAsync(async db =>
        {
            db.Attachments.Add(new Attachment
            {
                FileId = made.Written!.StoredFileId!.Value,
                EntityType = AttachedEntityType.TripLog,
                EntityId = tripId,
                Role = AttachmentRole.Other,
                AddedBy = kit.OwnerId,
            });
            await db.SaveChangesAsync();
        });

        await ProtectAsync(caveId);
        var second = await kit.ReleaseAsync(projectId, caveId, Sha, Plan("plan for a trip, again"));
        var next = await kit.Harness.RunAsync(
            second, await kit.OutputAsync(second, "plan"), caveId, kit.OwnerId, made.Slot, PublishActionKind.Update);

        var notes = next.Notes.ShouldNotBeNull();
        notes.Detached.ShouldBeTrue();
        notes.AttachedElsewhere.ShouldBe(1);
        await kit.DbAsync(async db =>
        {
            var files = await kit.FilesOfAsync(made.Written!.EntityId);
            (await db.Attachments.CountAsync(a => files.Contains(a.FileId) && a.EntityType == AttachedEntityType.TripLog && a.EntityId == tripId))
                .ShouldBe(1, "the trip's attachment is a person's and stays");
        });
    }

    private static MadeUpOutput Plan(string text) => new("main", "plan", "document", Encoding.UTF8.GetBytes(text), "main/plan.pdf");

    /// <summary>Protects the cave in the table, as no path that would also narrow its documents does.</summary>
    private Task ProtectAsync(Guid caveId) =>
        kit.DbAsync(db => db.Features.Where(f => f.Id == caveId).ExecuteUpdateAsync(s => s
            .SetProperty(f => f.LocationProtected, true)
            .SetProperty(f => f.IsProtectedEffective, true)));

    private async Task<SlotNotes> TendOnlyAsync(PipelineSlot slot, Guid caveId)
    {
        await using var scope = kit.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGis.Infrastructure.Persistence.SilexGisDbContext>();
        var writer = scope.ServiceProvider.GetServices<SilexGis.Infrastructure.Pipelines.Publishing.ISlotWriter>()
            .Single(w => w.Role == PipelineSlotRole.Document);
        var cave = await db.Features.SingleAsync(f => f.Id == caveId);
        var publisher = await AccessContextResolver.ResolveAsync(db, kit.OwnerId);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var notes = await writer.TendAsync(slot, cave, [cave.Id], null, publisher, CancellationToken.None);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return notes;
    }
}
