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
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// A cave's document deleted or replaced by hand takes the published version out of a public share, and
/// a later publication into the same document does not bring that version back; it serves the later
/// version, to a share that follows the newest.
/// </summary>
/// <remarks>Published by the job itself, through the writers that write a cave's documents.</remarks>
public sealed class PipelineShareLaterPublicationTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PipelineRightsWorld world = null!;
    private HttpClient anonymous = null!;
    private Guid caveId;
    private Guid linkId;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString, settings: new Dictionary<string, string?> { ["Pipeline:PublicSharing"] = "true" });
        await world.AddAsync("publisher", GlobalRoles.Editor);
        anonymous = world.Anonymous;
        caveId = await world.CreateCaveAsync();
        linkId = (await world.LinkAsync(caveId, world.Repository().Url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"));
        await world.GrantOnCaveAsync(caveId, (world["publisher"].Id, "read, write, share, viewExactLocation", "allow"));
    }

    public async ValueTask DisposeAsync()
    {
        anonymous.Dispose();
        await world.DisposeAsync();
    }

    [Theory]
    [InlineData("left as it was", true)]
    [InlineData("deleted", false)]
    [InlineData("replaced", false)]
    [InlineData("replaced with the very file published next", false)]
    public async Task What_a_person_did_to_the_document_holds_for_the_older_version_whatever_is_published_next(string document, bool served)
    {
        var first = await PublishAsync("the first plan");
        var keeps = await SharedAsync(first, pinned: true);
        var follows = await SharedAsync(first, pinned: false);
        (await anonymous.GetStringAsync(File(keeps))).ShouldBe("the first plan");

        var id = await world.DbAsync(db => db.PipelineSlots.Where(s => s.PipelineProjectId == linkId).Select(s => s.DocumentId!.Value).SingleAsync());
        if (document == "deleted")
        {
            (await world["publisher"].Client.DeleteAsync($"/api/v1/documents/{id}")).IsSuccessStatusCode.ShouldBeTrue();
        }
        else if (!served)
        {
            await ReplaceAsync(id, document == "replaced" ? "a correction made by hand" : "the second plan");
        }

        foreach (var token in new[] { keeps, follows })
        {
            (await anonymous.GetAsync(File(token))).StatusCode.ShouldBe(served ? HttpStatusCode.OK : HttpStatusCode.NotFound, document);
        }

        var second = await PublishAsync("the second plan");

        var older = await anonymous.GetAsync(File(keeps));
        older.StatusCode.ShouldBe(served ? HttpStatusCode.OK : HttpStatusCode.NotFound, $"{document}, and published again");
        if (served)
        {
            (await older.Content.ReadAsStringAsync()).ShouldBe("the first plan");
        }

        (await anonymous.GetStringAsync(File(follows))).ShouldBe("the second plan");
        (await anonymous.GetStringAsync(File(await SharedAsync(second, pinned: true)))).ShouldBe("the second plan", "nobody touched what it wrote");
    }

    private static string File(string token) => $"/api/v1/public/builds/{token}/files/main-plan";

    /// <summary>A release of the plan, a document of the cave, published by its job.</summary>
    private async Task<PipelinePublication> PublishAsync(string words)
    {
        var number = await world.DbAsync(async db =>
        {
            await using var scope = world.Factory.Services.CreateAsyncScope();
            var release = await PublishingTestData.ReleaseAsync(
                db, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(), linkId,
                [new MadeUpOutput("main", "plan", "document", Encoding.UTF8.GetBytes(words), "plan.pdf")], coveredCaves: [caveId]);
            await ReleaseBuildTestData.BuildOfAsync(db, release);
            return release.Number;
        });
        var asked = await world["publisher"].Client.PostAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/publications", new { release = number });
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        var publication = (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("number").GetInt32();
        Task<PipelinePublication> RowAsync() => world.DbAsync(db => db.PipelinePublications.AsNoTracking()
            .SingleAsync(p => p.PipelineProjectId == linkId && p.Number == publication));
        var (end, failure) = await PublishJob.RunAsync(world.Factory.Services, (await RowAsync()).JobId!.Value);
        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
        var row = await RowAsync();
        (await world.DbAsync(db => db.PipelinePublicationOutputs.AsNoTracking().SingleAsync(o => o.PipelinePublicationId == row.Id)))
            .Code.ShouldBeNull("the fixture: the plan is written into the cave");
        return row;
    }

    /// <summary>An opened share of the plan; answers its token.</summary>
    private Task<string> SharedAsync(PipelinePublication publication, bool pinned) => world.DbAsync(async db =>
        (await DataOutTestData.ShareAsync(
            db, publication, world["publisher"].Id, [("main", "plan")], openedBy: world["admin"].Id, coveredCaves: [caveId], pinned: pinned)).Token);

    /// <summary>A new revision of the document, uploaded by a person.</summary>
    private async Task ReplaceAsync(Guid documentId, string words)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var head = await db.DocumentVersions.AsNoTracking().SingleAsync(v => v.DocumentId == documentId && v.IsCurrent);
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(words));
        var stored = await scope.ServiceProvider.GetRequiredService<ContentIntake>().FromStreamAsync(content, "plan.pdf", null, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<DocumentWriteService>().AddVersionAsync(head.Id, stored, world["publisher"].Id);
        await db.SaveChangesAsync();
    }
}
