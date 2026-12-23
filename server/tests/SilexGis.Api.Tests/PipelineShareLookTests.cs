// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// What a full administrator looked at, and what happens to an open share after it: a later
/// publication that changes one of its files keeps it open and serving the newest file, writes an
/// audit row, tells the full administrators who may be told of the cave, and marks the share
/// "published since it was opened" until one of them looks again; a change of its title, text or end
/// date marks it the same way; and an opening names what the administrator saw, so a share or a file
/// that changed in between is refused rather than opened unseen.
/// </summary>
/// <remarks>
/// Publications are written straight into the tables and then given the follow-ups an applied
/// publication runs inside its transaction, through the same service the apply calls.
/// </remarks>
public sealed class PipelineShareLookTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PipelineRightsWorld world = null!;
    private Guid caveId;
    private Guid linkId;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString, settings: new Dictionary<string, string?> { ["Pipeline:PublicSharing"] = "true" });
        await world.AddAsync("publisher", GlobalRoles.Editor);
        caveId = await world.CreateCaveAsync();
        linkId = (await world.LinkAsync(caveId, world.Repository().Url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"));
        await world.GrantOnCaveAsync(caveId, (world["publisher"].Id, "read, share", "allow"));
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_publication_that_changes_an_open_shares_file_is_audited_told_and_marked_until_a_full_administrator_looks_again()
    {
        await PublishAsync("the first plan");
        var shareId = await MakeAsync();
        (await OpenAsync(shareId)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AdminShareAsync(shareId)).GetProperty("publishedSinceOpenedAt").ValueKind.ShouldBe(JsonValueKind.Null);

        var second = await PublishAsync("the second plan");

        // Still open, serving the newest file: a later publication is public without a second look.
        var admin = await AdminItemAsync(shareId);
        admin.GetProperty("state").GetString().ShouldBe("open");
        var marked = admin.GetProperty("share");
        marked.GetProperty("publishedSinceOpenedAt").ValueKind.ShouldBe(JsonValueKind.String, "marked on the administrators' tab");
        (await CardShareAsync(shareId)).GetProperty("publishedSinceOpenedAt").ValueKind.ShouldBe(JsonValueKind.String, "and on the card");
        (await PublicFileAsync(shareId)).ShouldBe("the second plan");

        // One audit row naming the publication and the file, by the publisher.
        var audited = await AuditAsync(shareId, "publishedSinceOpened");
        var row = audited.ShouldHaveSingleItem();
        row.UserId.ShouldBe(world["owner"].Id);
        using (var changes = JsonDocument.Parse(row.Changes!))
        {
            changes.RootElement.GetProperty("publication").GetInt32().ShouldBe(second.Number);
            changes.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetString()).ShouldBe(["main-plan"]);
        }

        // One notice to each full administrator; nobody else, and never the address.
        var told = await ToldAsync();
        var recipients = told.Select(n => n.RecipientUserId).ToList();
        recipients.ShouldContain(world["admin"].Id);
        recipients.ShouldNotContain(world["owner"].Id, "the publisher, who is no full administrator");
        recipients.ShouldNotContain(world["publisher"].Id);
        recipients.Distinct().Count().ShouldBe(recipients.Count);
        told.ShouldAllBe(n => !n.Placeholders.Contains("/p/builds/"));

        // A publication that leaves the file as it is changes nothing of it: no row, no notice.
        await PublishAsync("the second plan");
        (await AuditAsync(shareId, "publishedSinceOpened")).Count.ShouldBe(1);
        (await ToldAsync()).Count.ShouldBe(told.Count);

        // A second look clears the mark and leaves the share open.
        var again = await OpenAsync(shareId);
        again.StatusCode.ShouldBe(HttpStatusCode.OK, await again.Content.ReadAsStringAsync());
        var looked = await AdminItemAsync(shareId);
        looked.GetProperty("state").GetString().ShouldBe("open");
        looked.GetProperty("share").GetProperty("publishedSinceOpenedAt").ValueKind.ShouldBe(JsonValueKind.Null);
        (await AuditAsync(shareId, "lookedAgain")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_change_of_title_text_or_end_date_after_opening_marks_the_share_and_leaves_it_open()
    {
        await PublishAsync("the first plan");
        var shareId = await MakeAsync();
        (await OpenAsync(shareId)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var renamed = await world["publisher"].Client.PutAsJsonAsync($"{Shares}/{shareId}", Request("A better title"));
        renamed.StatusCode.ShouldBe(HttpStatusCode.OK, await renamed.Content.ReadAsStringAsync());
        var body = await renamed.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("state").GetString().ShouldBe("open", "a change of words does not close the share");
        body.GetProperty("changedSinceOpenedAt").ValueKind.ShouldBe(JsonValueKind.String);
        (await AdminShareAsync(shareId)).GetProperty("changedSinceOpenedAt").ValueKind.ShouldBe(JsonValueKind.String);

        (await OpenAsync(shareId)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AdminShareAsync(shareId)).GetProperty("changedSinceOpenedAt").ValueKind.ShouldBe(JsonValueKind.Null, "a second look clears it");

        // The same words again change nothing.
        (await world["publisher"].Client.PutAsJsonAsync($"{Shares}/{shareId}", Request("A better title"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AdminShareAsync(shareId)).GetProperty("changedSinceOpenedAt").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task An_opening_is_refused_when_the_share_or_its_files_changed_after_the_administrator_saw_them()
    {
        await PublishAsync("the first plan");
        var shareId = await MakeAsync();

        // The share is renamed between the administrator's look and their opening.
        var seen = await AdminShareAsync(shareId);
        (await world["publisher"].Client.PutAsJsonAsync($"{Shares}/{shareId}", Request("Renamed meanwhile"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        var stale = await OpenAsync(shareId, seen);
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(stale)).ShouldBe(DataOutCodes.Share.ChangedSinceSeen);
        (await AdminItemAsync(shareId)).GetProperty("state").GetString().ShouldBe("waitingForAdministrator");

        // A file is published again between the look and the opening.
        seen = await AdminShareAsync(shareId);
        await PublishAsync("a newer plan");
        var newer = await OpenAsync(shareId, seen);
        newer.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(newer)).ShouldBe(DataOutCodes.Share.ChangedSinceSeen);

        // An opening that names nothing it saw is not an opening.
        (await world["admin"].Client.PostAsync($"/api/v1/admin/pipelines/shares/{shareId}/open", null)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Looked at as it is now, it opens.
        var opened = await OpenAsync(shareId);
        opened.StatusCode.ShouldBe(HttpStatusCode.OK, await opened.Content.ReadAsStringAsync());
        (await AdminItemAsync(shareId)).GetProperty("state").GetString().ShouldBe("open");
    }

    private string Shares => $"/api/v1/pipeline-projects/{linkId}/shares";

    /// <summary>A release of the plan, its publication, and the follow-ups the apply runs before it commits.</summary>
    private async Task<PipelinePublication> PublishAsync(string plan)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var release = await PublishingTestData.ReleaseAsync(
            db, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(), linkId, [ShareWorld.Plan(plan)], coveredCaves: [caveId]);
        await ReleaseBuildTestData.BuildOfAsync(db, release);
        var publication = await PublishingTestData.PublicationAsync(db, release, world["owner"].Id);
        await scope.ServiceProvider.GetRequiredService<PublicationFollowUps>().QueueAsync(publication, [caveId], CancellationToken.None);
        await db.SaveChangesAsync();
        return publication;
    }

    private async Task<Guid> MakeAsync()
    {
        var made = await world["publisher"].Client.PostAsJsonAsync(Shares, Request("Invented share"));
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        return (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>Opens a share as the administrators' tab does: naming the share and the files it was shown.</summary>
    private async Task<HttpResponseMessage> OpenAsync(Guid shareId, JsonElement? seen = null)
    {
        var share = seen ?? await AdminShareAsync(shareId);
        return await world["admin"].Client.PostAsJsonAsync($"/api/v1/admin/pipelines/shares/{shareId}/open", new
        {
            updatedAt = share.GetProperty("updatedAt").GetDateTimeOffset(),
            items = share.GetProperty("items").EnumerateArray()
                .Select(i => new { slug = i.GetProperty("slug").GetString(), sha256 = i.GetProperty("sha256").GetString() })
                .ToArray(),
        });
    }

    private async Task<JsonElement> AdminItemAsync(Guid shareId) =>
        (await world["admin"].Client.GetFromJsonAsync<JsonElement>("/api/v1/admin/pipelines/shares"))
            .GetProperty("items").EnumerateArray().Single(i => i.GetProperty("shareId").GetGuid() == shareId);

    private async Task<JsonElement> AdminShareAsync(Guid shareId) => (await AdminItemAsync(shareId)).GetProperty("share");

    private async Task<JsonElement> CardShareAsync(Guid shareId) =>
        (await world["publisher"].Client.GetFromJsonAsync<JsonElement>(Shares))
            .GetProperty("shares").EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == shareId);

    private async Task<string> PublicFileAsync(Guid shareId)
    {
        var address = (await CardShareAsync(shareId)).GetProperty("address").GetString().ShouldNotBeNull();
        using var anonymous = world.Anonymous;
        return await anonymous.GetStringAsync($"/api/v1/public/builds/{address[(address.LastIndexOf('/') + 1)..]}/files/main-plan");
    }

    private Task<List<AuditEntry>> AuditAsync(Guid shareId, string act) => world.DbAsync(async db =>
        (await db.AuditEntries.AsNoTracking().Where(a => a.EntityId == shareId.ToString()).OrderBy(a => a.Id).ToListAsync())
            .Where(a => a.Changes is { } c && JsonDocument.Parse(c).RootElement.TryGetProperty("act", out var p) && p.GetString() == act)
            .ToList());

    private Task<List<Notification>> ToldAsync() => world.DbAsync(db => db.Notifications.AsNoTracking()
        .Where(n => n.TemplateKey == MessageTemplateCatalog.NotifyPipelineSharePublished && n.TargetId == caveId)
        .OrderBy(n => n.Id)
        .ToListAsync());

    private object Request(string title) => new
    {
        title,
        text = "Invented text",
        expiresAt = (DateTimeOffset?)null,
        items = new object[] { new { target = "main", output = "plan" } },
        understood = true,
        @checked = true,
        coveredCaves = new[] { caveId },
    };
}
