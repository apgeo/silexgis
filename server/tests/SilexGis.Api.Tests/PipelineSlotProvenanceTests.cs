// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;

namespace SilexGis.Api.Tests;

/// <summary>
/// "Which repository writes this?" as a thing's page asks it, and a link's slots as its card lists
/// them. The answer never says more than the caller may know: null for a caller who reads the thing
/// but not the link — the same as for a thing no build writes — and, for a protected cave's slot
/// document, null for everybody but the document's owner. The slot's publications are the twenty
/// newest that changed it. The card's list says which thing was changed by hand since it was written
/// and which protected cave's document still needs narrowing.
/// </summary>
public sealed class PipelineSlotProvenanceTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Sha = "13579bdf02468ace13579bdf02468ace13579bdf";

    private PipelineWriterKit kit = null!;

    public async ValueTask InitializeAsync() => kit = await PipelineWriterKit.StartAsync(postgres.ConnectionString, "pipe-provenance");

    public ValueTask DisposeAsync() => kit.DisposeAsync();

    [Fact]
    public async Task A_caller_who_reads_the_document_and_not_the_link_is_told_nothing_and_the_links_reader_is_told_which_writes_it()
    {
        var (caveId, projectId, pass) = await PublishedPlanAsync(locationProtected: false);
        var documentId = pass.Written!.EntityId;
        // The link reaches its owner alone, the document every signed-in account.
        await kit.DbAsync(db => db.PipelineProjects.Where(p => p.Id == projectId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Visibility, Visibility.Private).SetProperty(p => p.CavingGroupId, (Guid?)null)));

        (await kit.Viewer.GetAsync($"/api/v1/documents/{documentId}")).StatusCode.ShouldBe(HttpStatusCode.OK, "the viewer reads the document");
        (await SlotOfAsync(kit.Viewer, "document", documentId)).ValueKind.ShouldBe(JsonValueKind.Null);

        var slot = await SlotOfAsync(kit.Owner, "document", documentId);
        slot.GetProperty("projectId").GetGuid().ShouldBe(projectId);
        slot.GetProperty("projectName").GetString().ShouldBe("Invented repository");
        slot.GetProperty("caveId").GetGuid().ShouldBe(caveId);
        slot.GetProperty("targetId").GetString().ShouldBe("main");
        slot.GetProperty("outputId").GetString().ShouldBe("plan");
        slot.GetProperty("retired").GetBoolean().ShouldBeFalse();
        slot.GetProperty("lastRelease").GetInt32().ShouldBe(1);

        // A thing no build writes, and one the caller does not read, answer the same.
        var (unwritten, _) = await kit.HandDocumentAsync("hand.pdf", Encoding.UTF8.GetBytes("a hand document"));
        (await SlotOfAsync(kit.Owner, "document", unwritten)).ValueKind.ShouldBe(JsonValueKind.Null);
        (await SlotOfAsync(kit.Viewer, "document", unwritten)).ValueKind.ShouldBe(JsonValueKind.Null);
        (await SlotOfAsync(kit.Owner, "survey-model", Guid.NewGuid())).ValueKind.ShouldBe(JsonValueKind.Null);

        (await kit.Owner.GetAsync("/api/v1/pipeline-slots/by-entity?kind=cave&id=" + documentId)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await kit.Owner.GetAsync("/api/v1/pipeline-slots/by-entity?kind=document")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_slots_publications_are_the_twenty_newest_that_changed_it_newest_first()
    {
        var (_, _, pass) = await PublishedPlanAsync(locationProtected: false);
        var slotId = pass.Slot!.Id;
        var release = await kit.DbAsync(db => db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == pass.Publication.PipelineReleaseId));
        var numbers = new List<int>();
        await kit.DbAsync(async db =>
        {
            for (var i = 0; i < 21; i++)
            {
                var publication = await PublishingTestData.PublicationAsync(
                    db, release, kit.OwnerId, outcome: i % 2 == 0 ? PipelinePublishOutcome.Updated : PipelinePublishOutcome.Created,
                    slots: new Dictionary<(string, string), Guid> { [("main", "plan")] = slotId });
                numbers.Add(publication.Number);
            }

            await PublishingTestData.PublicationAsync(
                db, release, kit.OwnerId, outcome: PipelinePublishOutcome.Unchanged,
                slots: new Dictionary<(string, string), Guid> { [("main", "plan")] = slotId });
        });

        var slot = await SlotOfAsync(kit.Owner, "document", pass.Written!.EntityId);

        var listed = slot.GetProperty("publications").EnumerateArray().Select(p => p.GetProperty("number").GetInt32()).ToList();
        listed.ShouldBe([.. numbers.OrderDescending().Take(20)], "the unchanged one is not a change of the slot");
        slot.GetProperty("publications")[0].GetProperty("releaseNumber").GetInt32().ShouldBe(release.Number);
        slot.GetProperty("publications")[0].GetProperty("kind").GetString().ShouldBe("publish");
    }

    [Fact]
    public async Task A_slots_publications_leave_out_one_made_over_a_cave_the_caller_does_not_place()
    {
        var (_, _, pass) = await PublishedPlanAsync(locationProtected: false);
        var slotId = pass.Slot!.Id;
        var release = await kit.DbAsync(db => db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == pass.Publication.PipelineReleaseId));

        // A publication over a second cave, which is now in the bin and placed by nobody.
        var elsewhere = await kit.CaveAsync(locationProtected: false);
        var (shown, hidden) = await kit.DbAsync(async db =>
        {
            var before = await PublishingTestData.PublicationAsync(
                db, release, kit.OwnerId, outcome: PipelinePublishOutcome.Updated,
                slots: new Dictionary<(string, string), Guid> { [("main", "plan")] = slotId });
            var publication = await PublishingTestData.PublicationAsync(
                db, release, kit.OwnerId, outcome: PipelinePublishOutcome.Updated,
                slots: new Dictionary<(string, string), Guid> { [("main", "plan")] = slotId });
            Guid[] covered = [.. publication.CoveredCaves, elsewhere];
            await db.PipelinePublications.Where(p => p.Id == publication.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(p => p.CoveredCaves, covered));
            return (before.Number, publication.Number);
        });
        (await kit.Owner.DeleteAsync($"/api/v1/caves/{elsewhere}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var slot = await SlotOfAsync(kit.Owner, "document", pass.Written!.EntityId);
        var listed = slot.GetProperty("publications").EnumerateArray().Select(p => p.GetProperty("number").GetInt32()).ToList();
        listed.ShouldNotContain(hidden);
        listed.ShouldBe([shown]);
    }

    [Fact]
    public async Task The_slots_route_says_what_was_changed_by_hand_and_what_needs_protecting()
    {
        var (caveId, projectId, pass) = await PublishedPlanAsync(locationProtected: false);
        var documentId = pass.Written!.EntityId;

        var before = (await SlotsAsync(kit.Owner, projectId)).Single();
        before.GetProperty("role").GetString().ShouldBe("document");
        before.GetProperty("entityKind").GetString().ShouldBe("document");
        before.GetProperty("entityId").GetGuid().ShouldBe(documentId);
        before.GetProperty("entityThere").GetBoolean().ShouldBeTrue();
        before.GetProperty("lastReleaseNumber").GetInt32().ShouldBe(1);
        before.GetProperty("changedByHand").GetBoolean().ShouldBeFalse();
        before.GetProperty("needsProtecting").GetBoolean().ShouldBeFalse();

        await kit.HandRevisionAsync(documentId, "hand.pdf", Encoding.UTF8.GetBytes("a plan a person drew over"));
        await kit.DbAsync(db => db.Features.Where(f => f.Id == caveId).ExecuteUpdateAsync(s => s
            .SetProperty(f => f.LocationProtected, true).SetProperty(f => f.IsProtectedEffective, true)));

        var after = (await SlotsAsync(kit.Owner, projectId)).Single();
        after.GetProperty("changedByHand").GetBoolean().ShouldBeTrue();
        after.GetProperty("needsProtecting").GetBoolean().ShouldBeTrue("the cave became protected and its plan is still open and attached");

        (await kit.Viewer.GetAsync($"/api/v1/pipeline-projects/{projectId}/slots")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_protected_caves_slot_document_is_answered_only_to_the_documents_owner()
    {
        var (_, projectId, pass) = await PublishedPlanAsync(locationProtected: true);
        var documentId = pass.Written!.EntityId;
        var adminEmail = $"pipe-provenance-admin-{Guid.NewGuid():N}@t.local";
        await AuthHelper.CreateUserAsync(kit.Factory, GlobalRoles.Admin, adminEmail);
        using var admin = await AuthHelper.BearerClientAsync(kit.Factory, adminEmail);

        (await admin.GetAsync($"/api/v1/documents/{documentId}")).StatusCode.ShouldBe(HttpStatusCode.OK, "an administrator reads every document");
        (await SlotOfAsync(admin, "document", documentId)).ValueKind.ShouldBe(JsonValueKind.Null);
        (await SlotsAsync(admin, projectId)).Single().GetProperty("entityId").GetGuid().ShouldBe(documentId, "the card is where others see it");
        (await SlotOfAsync(kit.Owner, "document", documentId)).GetProperty("projectId").GetGuid().ShouldBe(projectId);
    }

    private async Task<(Guid CaveId, Guid ProjectId, SlotHarnessResult Pass)> PublishedPlanAsync(bool locationProtected)
    {
        var caveId = await kit.CaveAsync(locationProtected);
        var projectId = await kit.LinkAsync(caveId);
        var release = await kit.ReleaseAsync(projectId, caveId, Sha,
            new MadeUpOutput("main", "plan", "document", Encoding.UTF8.GetBytes("a plan"), "main/plan.pdf"));
        var pass = await kit.Harness.RunAsync(release, await kit.OutputAsync(release, "plan"), caveId, kit.OwnerId, null, PublishActionKind.Create);
        pass.Written.ShouldNotBeNull();
        return (caveId, projectId, pass);
    }

    private static async Task<JsonElement> SlotOfAsync(HttpClient client, string kind, Guid id)
    {
        var answer = await client.GetAsync($"/api/v1/pipeline-slots/by-entity?kind={kind}&id={id}");
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());
        return (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slot");
    }

    private static async Task<List<JsonElement>> SlotsAsync(HttpClient client, Guid projectId)
    {
        var answer = await client.GetAsync($"/api/v1/pipeline-projects/{projectId}/slots");
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());
        return [.. (await answer.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()];
    }
}
