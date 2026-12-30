// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;

namespace SilexGis.Api.Tests;

/// <summary>
/// A file a build compiled, saved as a document of its cave because a person asked: whose it is and
/// who may read it, a second saving offered as a revision of the same document, who may do it, and
/// a cave whose location is protected — whether it is the document's own or another the build covers.
/// </summary>
/// <remarks>Every account, cave and repository is invented; the compiler is the tests' stand-in.</remarks>
public sealed class PipelineOutputDocumentTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PipelineRightsWorld world = null!;

    private HttpClient Owner => world["owner"].Client;

    public async ValueTask InitializeAsync() => world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);

    public ValueTask DisposeAsync() => world.DisposeAsync();

    [Fact]
    public async Task A_plan_saved_is_a_map_of_the_cave_the_persons_own_and_read_as_the_cave_is()
    {
        var caveId = await world.CreateCaveAsync();
        var (runId, plan) = await BuiltAsync(await LinkAsync(caveId));
        plan.GetProperty("maySaveAsDocument").GetBoolean().ShouldBeTrue();

        var offer = await OfferAsync(runId, plan);
        offer.GetProperty("caveId").GetGuid().ShouldBe(caveId);
        offer.GetProperty("title").GetString().ShouldBe("Invented repository · plan-pdf");
        offer.GetProperty("private").GetBoolean().ShouldBeFalse();
        offer.GetProperty("existing").ValueKind.ShouldBe(JsonValueKind.Null);

        var saved = await SavedAsync(runId, plan, new { title = " Invented plan " });
        saved.GetProperty("outcome").GetString().ShouldBe("created");
        var (document, attachment) = await ReadAsync(saved);
        document.Title.ShouldBe("Invented plan");
        document.OwnerUserId.ShouldBe(world["owner"].Id);
        document.Visibility.ShouldBe(Visibility.Private, "it is read through the cave, by whoever reads every cave it may draw at that moment");
        attachment.ShouldNotBeNull().FeatureId.ShouldBe(caveId);
        attachment.Role.ShouldBe(AttachmentRole.Map2d);
        var reader = await ReaderAsync();
        await ReachedAsync(reader, caveId, saved, reached: true);
        (await reader.GetStringAsync("/api/v1/documents/unfiled?pageSize=100")).ShouldContain(document.Id.ToString());
        (await Owner.GetAsync($"/api/v1/documents/{document.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Saving_the_output_of_a_later_build_adds_a_revision_and_the_same_file_changes_nothing()
    {
        var linkId = await LinkAsync(await world.CreateCaveAsync());
        var (firstRun, first) = await BuiltAsync(linkId);
        var made = await SavedAsync(firstRun, first, new { });
        var documentId = made.GetProperty("documentId").GetGuid();

        var again = await OfferAsync(firstRun, first);
        again.GetProperty("existing").GetProperty("documentId").GetGuid().ShouldBe(documentId);
        again.GetProperty("existing").GetProperty("sameFile").GetBoolean().ShouldBeTrue();
        (await SavedAsync(firstRun, first, new { revisionOf = documentId })).GetProperty("outcome").GetString().ShouldBe("unchanged");

        var (secondRun, second) = await LaterAsync(linkId);
        secondRun.ShouldNotBe(firstRun);
        (await OfferAsync(secondRun, second)).GetProperty("existing").GetProperty("sameFile").GetBoolean().ShouldBeFalse();
        var revised = await SavedAsync(secondRun, second, new { revisionOf = documentId });
        revised.GetProperty("outcome").GetString().ShouldBe("revised");
        revised.GetProperty("documentId").GetGuid().ShouldBe(documentId);
        revised.GetProperty("fileId").GetGuid().ShouldNotBe(made.GetProperty("fileId").GetGuid());
        (await world.DbAsync(db => db.DocumentVersions.CountAsync(v => v.DocumentId == documentId))).ShouldBe(2);
        (await ReadAsync(revised)).Attachment.ShouldNotBeNull("the cave's page lists the new revision");

        // Another document is a choice, and then the one the output is saved to.
        var other = await SavedAsync(secondRun, second, new { title = "Another" });
        other.GetProperty("outcome").GetString().ShouldBe("created");
        (await OfferAsync(secondRun, second)).GetProperty("existing").GetProperty("documentId").GetGuid()
            .ShouldBe(other.GetProperty("documentId").GetGuid());
        await RefusedAsync(PostAsync(Owner, secondRun, second, new { revisionOf = documentId }), HttpStatusCode.NotFound, "pipeline_artefact.document_not_found");
    }

    [Fact]
    public async Task Of_a_protected_cave_the_document_is_private_and_attached_to_nothing()
    {
        var caveId = await world.CreateCaveAsync(locationProtected: true);
        var (runId, plan) = await BuiltAsync(await LinkAsync(caveId));

        (await OfferAsync(runId, plan)).GetProperty("private").GetBoolean().ShouldBeTrue();
        var (document, attachment) = await ReadAsync(await SavedAsync(runId, plan, new { }));

        document.Visibility.ShouldBe(Visibility.Private);
        document.CavingGroupId.ShouldBeNull();
        attachment.ShouldBeNull("an attachment would list the drawing to everybody who reads the cave");
        await world.AddAsync("reader", GlobalRoles.Viewer);
        (await world["reader"].Client.GetAsync($"/api/v1/documents/{document.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>A target's file may draw every cave of the repository, so any protected one makes it private.</summary>
    [Fact]
    public async Task A_protected_cave_the_build_also_covers_makes_the_document_private_too()
    {
        var caveId = await world.CreateCaveAsync();
        var linkId = await LinkAsync(caveId);
        var (runId, plan) = await BuiltAsync(linkId);
        var neighbour = await world.CreateCaveAsync(locationProtected: true);
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "neighbour", neighbour, world["owner"].Id));

        (await OfferAsync(runId, plan)).GetProperty("private").GetBoolean().ShouldBeTrue();
        var (document, attachment) = await ReadAsync(await SavedAsync(runId, plan, new { }));
        document.Visibility.ShouldBe(Visibility.Private);
        attachment.ShouldBeNull();
    }

    /// <summary>A document made while the cave was open does not come out of a revision wider than one made now.</summary>
    [Fact]
    public async Task A_revision_after_the_cave_was_protected_narrows_the_document_first()
    {
        var caveId = await world.CreateCaveAsync();
        var linkId = await LinkAsync(caveId);
        var (firstRun, first) = await BuiltAsync(linkId);
        var made = await SavedAsync(firstRun, first, new { });
        var (before, hung) = await ReadAsync(made);
        hung.ShouldNotBeNull("the fixture: an open cave's document");
        await world.DbAsync(db => db.Documents.Where(d => d.Id == before.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.Visibility, Visibility.Authenticated)));
        var trip = await TripAsync(hung.FileId);
        var (secondRun, second) = await LaterAsync(linkId);
        await world.DbAsync(db => db.Features.Where(f => f.Id == caveId)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, true).SetProperty(f => f.IsProtectedEffective, true)));

        var revised = await SavedAsync(secondRun, second, new { revisionOf = before.Id });

        // What saving did to the document, and where else it is still reached from, is answered.
        revised.GetProperty("detached").GetBoolean().ShouldBeTrue();
        revised.GetProperty("attachedElsewhere").GetInt32().ShouldBe(1);
        (await ReadAsync(revised)).Document.Visibility.ShouldBe(Visibility.Private);
        var revisedFile = revised.GetProperty("fileId").GetGuid();
        (await world.DbAsync(db => db.Attachments.Where(a => a.FileId == revisedFile).Select(a => a.EntityId).ToListAsync())).ShouldBe([trip]);
    }

    /// <summary>
    /// Nothing comes back to a saved document, so protecting the cave takes it from its readers in the same
    /// save: the document, its file and its line on the cave's page — whatever became of the link and of what
    /// the link remembers of it.
    /// </summary>
    [Theory]
    [InlineData("left")]
    [InlineData("saved again as another")]
    [InlineData("link removed")]
    public async Task A_cave_protected_later_takes_the_saved_document_from_who_may_not_place_it(string meanwhile)
    {
        var caveId = await world.CreateCaveAsync();
        var linkId = await LinkAsync(caveId);
        var (runId, plan) = await BuiltAsync(linkId);
        var saved = await SavedAsync(runId, plan, new { });
        var reader = await ReaderAsync();
        await ReachedAsync(reader, caveId, saved, reached: true);
        if (meanwhile == "saved again as another")
        {
            (await SavedAsync(runId, plan, new { title = "Another" })).GetProperty("documentId").GetGuid().ShouldNotBe(saved.GetProperty("documentId").GetGuid());
        }
        else if (meanwhile == "link removed")
        {
            (await Owner.DeleteAsync($"/api/v1/pipeline-projects/{linkId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            (await world.DbAsync(db => db.PipelineSavedDocuments.CountAsync(s => s.PipelineProjectId == linkId))).ShouldBe(0);
        }

        await ProtectAsync(caveId);

        await ReachedAsync(reader, caveId, saved, reached: false);
        (await ReadAsync(saved)).Document.Visibility.ShouldBe(Visibility.Private);
        (await Owner.GetAsync($"/api/v1/documents/{saved.GetProperty("documentId").GetGuid()}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>The file may draw every cave the build covered, so another one protected later counts as much as the document's own.</summary>
    [Fact]
    public async Task Another_cave_the_build_covered_protected_later_takes_the_document_too()
    {
        var caveId = await world.CreateCaveAsync();
        var neighbour = await world.CreateCaveAsync();
        var linkId = await LinkAsync(caveId);
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "neighbour", neighbour, world["owner"].Id));
        var (runId, plan) = await BuiltAsync(linkId);
        var saved = await SavedAsync(runId, plan, new { });
        var reader = await ReaderAsync();
        await ReachedAsync(reader, caveId, saved, reached: true);

        await ProtectAsync(neighbour);

        await ReachedAsync(reader, caveId, saved, reached: false);

        // Opened again by hand it is its owner's word for its audience, and still not the cave's page's.
        var documentId = saved.GetProperty("documentId").GetGuid();
        var fileId = saved.GetProperty("fileId").GetGuid();
        await world.DbAsync(db => db.Documents.Where(d => d.Id == documentId).ExecuteUpdateAsync(s => s.SetProperty(d => d.Visibility, Visibility.Authenticated)));
        (await reader.GetAsync($"/api/v1/documents/{documentId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.DbAsync(db => db.Attachments.CountAsync(a => a.FileId == fileId && a.FeatureId == caveId))).ShouldBe(1);
    }

    /// <summary>
    /// The audience of a cave the file may draw is not a thing of the day it was saved: made private later,
    /// that cave takes the document from its readers as a protected one does, and gives it back when opened.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cave_the_build_covered_made_private_later_takes_the_document_from_who_may_not_read_it(bool ownCave)
    {
        var caveId = await world.CreateCaveAsync();
        var neighbour = await world.CreateCaveAsync();
        var linkId = await LinkAsync(caveId);
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "neighbour", neighbour, world["owner"].Id));
        var (runId, plan) = await BuiltAsync(linkId);
        var saved = await SavedAsync(runId, plan, new { });
        var reader = await ReaderAsync();
        await ReachedAsync(reader, caveId, saved, reached: true);
        var narrowed = ownCave ? caveId : neighbour;

        await ChangeAsync(narrowed, "visibility", "private");

        (await reader.GetAsync($"/api/v1/caves/{narrowed}")).StatusCode.ShouldBe(HttpStatusCode.NotFound, "the fixture: the reader reads the cave no more");
        var document = $"/api/v1/documents/{saved.GetProperty("documentId").GetGuid()}";
        var file = $"/api/v1/files/{saved.GetProperty("fileId").GetGuid()}";
        if (ownCave)
        {
            (await reader.GetAsync(document)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await reader.GetAsync(file)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        else
        {
            await ReachedAsync(reader, caveId, saved, reached: false);
        }

        (await Owner.GetAsync(document)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Owner.GetAsync(file)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await ChangeAsync(narrowed, "visibility", "authenticated");
        await ReachedAsync(reader, caveId, saved, reached: true);
    }

    /// <summary>
    /// A cave open to a club is not read by somebody given the private one beside it by name, though no
    /// audience is the narrower one of the two. In the bin it is read by nobody, and asks only for its place.
    /// </summary>
    [Fact]
    public async Task Somebody_given_only_the_documents_own_cave_does_not_read_a_drawing_of_the_clubs()
    {
        var caveId = await world.CreateCaveAsync(visibility: "private");
        var neighbour = await world.CreateCaveAsync(visibility: "cavingGroup");
        var linkId = await LinkAsync(caveId);
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "neighbour", neighbour, world["owner"].Id));
        var (runId, plan) = await BuiltAsync(linkId);
        (await OfferAsync(runId, plan)).GetProperty("private").GetBoolean().ShouldBeFalse("the fixture: neither audience is the narrower");
        var saved = await SavedAsync(runId, plan, new { });
        (await ReadAsync(saved)).Attachment.ShouldNotBeNull();
        var reader = await ReaderAsync();
        await world.GrantOnCaveAsync(caveId, (world["reader"].Id, "read", "allow"));

        await ReachedAsync(reader, caveId, saved, reached: false);

        await world.GrantOnCaveAsync(neighbour, (world["reader"].Id, "read", "allow"));
        await ReachedAsync(reader, caveId, saved, reached: true);

        await world.GrantOnCaveAsync(neighbour);
        await ReachedAsync(reader, caveId, saved, reached: false);
        (await Owner.DeleteAsync($"/api/v1/caves/{neighbour}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ReachedAsync(reader, caveId, saved, reached: true);
    }

    /// <summary>A rule that denies somebody a cave reaches the drawings saved of it, whichever of the build's caves it names.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cave_denied_to_somebody_who_reads_every_document_withholds_the_saved_one(bool ownCave)
    {
        var caveId = await world.CreateCaveAsync();
        var neighbour = await world.CreateCaveAsync();
        var linkId = await LinkAsync(caveId);
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "neighbour", neighbour, world["owner"].Id));
        var (runId, plan) = await BuiltAsync(linkId);
        var saved = await SavedAsync(runId, plan, new { });
        // An editor holds a read over every document of the installation.
        await world.AddAsync("editor", GlobalRoles.Editor);
        var editor = world["editor"].Client;
        await ReachedAsync(editor, caveId, saved, reached: true);

        await world.GrantOnCaveAsync(ownCave ? caveId : neighbour, (world["editor"].Id, "read", "deny"));

        var documentId = saved.GetProperty("documentId").GetGuid();
        (await editor.GetAsync($"/api/v1/documents/{documentId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await editor.GetAsync($"/api/v1/files/{saved.GetProperty("fileId").GetGuid()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>A cave the link was unbound from is still one the build covered, and its file draws it.</summary>
    [Fact]
    public async Task A_protected_cave_that_only_the_build_covers_makes_the_document_private()
    {
        var caveId = await world.CreateCaveAsync();
        var neighbour = await world.CreateCaveAsync(locationProtected: true);
        var linkId = await LinkAsync(caveId);
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "neighbour", neighbour, world["owner"].Id));
        var (runId, plan) = await BuiltAsync(linkId);
        await world.DbAsync(db => db.PipelineProjectTargets.Where(t => t.PipelineProjectId == linkId && t.CaveFeatureId == neighbour).ExecuteDeleteAsync());

        var offer = await OfferAsync(runId, plan);
        offer.GetProperty("private").GetBoolean().ShouldBeTrue();
        offer.GetProperty("privateReason").GetString().ShouldBe("protected");
        var (document, attachment) = await ReadAsync(await SavedAsync(runId, plan, new { }));
        document.Visibility.ShouldBe(Visibility.Private);
        document.BuildCaves.ShouldNotBeNull().ShouldBe([caveId, neighbour], ignoreOrder: true);
        attachment.ShouldBeNull();
    }

    [Fact]
    public async Task A_cave_the_build_covers_that_is_gone_for_good_makes_the_document_private()
    {
        var caveId = await world.CreateCaveAsync();
        var linkId = await LinkAsync(caveId);
        var (runId, plan) = await BuiltAsync(linkId);
        var gone = Guid.CreateVersion7();
        await world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == runId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CoveredCaves, new[] { caveId, gone })));

        // Only full administrators see such a build at all.
        var saved = await SavedAsync(runId, plan, new { }, world["admin"].Client);

        var (document, attachment) = await ReadAsync(saved);
        document.Visibility.ShouldBe(Visibility.Private);
        attachment.ShouldBeNull();
    }

    /// <summary>The cave's page is read by more people than the other cave the file may draw.</summary>
    [Fact]
    public async Task A_cave_the_build_covers_that_fewer_people_read_makes_the_document_private_and_says_why()
    {
        var caveId = await world.CreateCaveAsync();
        var neighbour = await world.CreateCaveAsync(visibility: "private");
        var linkId = await LinkAsync(caveId);
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "neighbour", neighbour, world["owner"].Id));
        var (runId, plan) = await BuiltAsync(linkId);

        var offer = await OfferAsync(runId, plan);
        offer.GetProperty("private").GetBoolean().ShouldBeTrue();
        offer.GetProperty("privateReason").GetString().ShouldBe("readByFewer");
        var (document, attachment) = await ReadAsync(await SavedAsync(runId, plan, new { }));
        document.Visibility.ShouldBe(Visibility.Private);
        attachment.ShouldBeNull();
    }

    /// <summary>The target feeds another cave since the build: the old file is not that cave's drawing.</summary>
    [Fact]
    public async Task A_build_is_not_saved_to_a_cave_it_never_covered()
    {
        var caveId = await world.CreateCaveAsync();
        var linkId = await LinkAsync(caveId);
        var (runId, plan) = await BuiltAsync(linkId);
        var other = await world.CreateCaveAsync();
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, plan.GetProperty("targetId").GetString()!, other, world["owner"].Id));

        await RefusedAsync(PostAsync(Owner, runId, plan, new { }), HttpStatusCode.Conflict, "pipeline_artefact.cave_not_covered");
        (await PlanAsync(runId)).GetProperty("maySaveAsDocument").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task It_takes_seeing_the_build_changing_the_cave_and_making_documents()
    {
        // A cave only those given it read, so that somebody given nothing does not see the build.
        var caveId = await world.CreateCaveAsync(visibility: "private");
        var linkId = await LinkAsync(caveId);
        var (runId, plan) = await BuiltAsync(linkId);
        await world.AddAsync("stranger", GlobalRoles.Viewer);
        await world.AddAsync("watcher", GlobalRoles.Viewer);
        await world.GrantOnCaveAsync(caveId, (world["watcher"].Id, "read", "allow"));
        await world.GrantOnLinkAsync(linkId, (world["watcher"].Id, "read"));

        (await PostAsync(world.Anonymous, runId, plan, new { })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await PostAsync(world["stranger"].Client, runId, plan, new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await RefusedAsync(PostAsync(world["watcher"].Client, runId, plan, new { }), HttpStatusCode.Forbidden, "pipeline_project.cave_write_required");
        (await ArtefactsAsync(world["watcher"].Client, runId)).ShouldAllBe(f => !f.GetProperty("maySaveAsDocument").GetBoolean());

        // Changing the cave is not yet making documents.
        await world.GrantOnCaveAsync(caveId, (world["watcher"].Id, "read, write, viewExactLocation", "allow"));
        await RefusedAsync(PostAsync(world["watcher"].Client, runId, plan, new { }), HttpStatusCode.Forbidden, "access.create_forbidden");
        (await world.DbAsync(db => db.PipelineSavedDocuments.CountAsync(s => s.PipelineProjectId == linkId))).ShouldBe(0);
    }

    [Fact]
    public async Task Only_a_compiled_output_is_saved_and_a_title_has_a_length()
    {
        var (runId, plan) = await BuiltAsync(await LinkAsync(await world.CreateCaveAsync()));
        var log = (await ArtefactsAsync(Owner, runId)).First(f => f.GetProperty("kind").GetString() == "therion.log");

        log.GetProperty("maySaveAsDocument").GetBoolean().ShouldBeFalse();
        await RefusedAsync(PostAsync(Owner, runId, log, new { }), HttpStatusCode.Conflict, "pipeline_artefact.not_an_output");
        (await PostAsync(Owner, runId, plan, new { title = new string('t', 301) })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await RefusedAsync(PostAsync(Owner, runId, plan, new { revisionOf = Guid.NewGuid() }), HttpStatusCode.NotFound, "pipeline_artefact.document_not_found");
    }

    // ---- set-up -----------------------------------------------------------------------------------

    private async Task<Guid> LinkAsync(Guid caveId)
    {
        var definition = DefaultSettings.Document();
        definition["inputs"]!["outputs"] = new JsonArray("lox", "plan-pdf");
        return (await world.LinkAsync(caveId, world.Repository().Url, definition: definition)).GetProperty("id").GetGuid();
    }

    /// <summary>A build of the link, run to its end, and its plan.</summary>
    private async Task<(Guid RunId, JsonElement Plan)> BuiltAsync(Guid linkId)
    {
        var runId = await world.BuildAsync(linkId);
        (await world.RunBuildAsync(runId)).ShouldNotBeNull();
        return (runId, await PlanAsync(runId));
    }

    private async Task<JsonElement> PlanAsync(Guid runId) =>
        (await ArtefactsAsync(Owner, runId)).Single(f => f.GetProperty("fileName").GetString()!.EndsWith(".pdf", StringComparison.Ordinal));

    /// <summary>A second build of the link, whose plan came out different.</summary>
    private async Task<(Guid RunId, JsonElement Plan)> LaterAsync(Guid linkId)
    {
        var (runId, plan) = await BuiltAsync(linkId);
        var store = (SilexGis.Infrastructure.Pipelines.Store.PipelineArtefactStore)world.Factory.Services
            .GetService(typeof(SilexGis.Infrastructure.Pipelines.Store.PipelineArtefactStore))!;
        using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes($"another invented plan {Guid.NewGuid():N}"));
        var blob = await store.PutAsync(content, long.MaxValue, CancellationToken.None);
        var id = plan.GetProperty("id").GetGuid();
        await world.DbAsync(db => db.PipelineArtefacts.Where(a => a.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Sha256, blob.Sha256).SetProperty(a => a.SizeBytes, blob.SizeBytes)));
        return (runId, await PlanAsync(runId));
    }

    private static async Task<List<JsonElement>> ArtefactsAsync(HttpClient client, Guid runId)
    {
        var response = await client.GetAsync($"/api/v1/pipeline-runs/{runId}/artefacts");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()];
    }

    private static string Url(Guid runId, JsonElement file) =>
        $"/api/v1/pipeline-runs/{runId}/artefacts/{file.GetProperty("id").GetGuid()}/document";

    private async Task<JsonElement> OfferAsync(Guid runId, JsonElement file)
    {
        var response = await Owner.GetAsync(Url(runId, file));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, Guid runId, JsonElement file, object body) =>
        client.PostAsJsonAsync(Url(runId, file), body);

    private async Task<HttpClient> ReaderAsync()
    {
        await world.AddAsync("reader", GlobalRoles.Viewer);
        return world["reader"].Client;
    }

    /// <summary>Protects a cave as a person does, through its route.</summary>
    private Task ProtectAsync(Guid caveId) => ChangeAsync(caveId, "locationProtected", true);

    private async Task ChangeAsync(Guid caveId, string field, JsonNode value)
    {
        var cave = JsonNode.Parse(await Owner.GetStringAsync($"/api/v1/caves/{caveId}"))!.AsObject();
        cave[field] = value;
        var response = await Owner.PutWithIfMatchAsync($"/api/v1/caves/{caveId}", cave);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Whether a person reaches a saved document: itself, its file, and its line on the cave's page.</summary>
    private static async Task ReachedAsync(HttpClient client, Guid caveId, JsonElement saved, bool reached)
    {
        var expected = reached ? HttpStatusCode.OK : HttpStatusCode.NotFound;
        (await client.GetAsync($"/api/v1/documents/{saved.GetProperty("documentId").GetGuid()}")).StatusCode.ShouldBe(expected);
        (await client.GetAsync($"/api/v1/files/{saved.GetProperty("fileId").GetGuid()}")).StatusCode.ShouldBe(expected);
        var listed = await client.GetAsync($"/api/v1/attachments?entityType=feature&entityId={caveId}");
        listed.StatusCode.ShouldBe(HttpStatusCode.OK, await listed.Content.ReadAsStringAsync());
        (await listed.Content.ReadAsStringAsync()).Contains(saved.GetProperty("fileId").GetString()!, StringComparison.Ordinal).ShouldBe(reached);
    }

    /// <summary>A trip the file also hangs on, as somebody hung it there on purpose.</summary>
    private Task<Guid> TripAsync(Guid fileId) => world.DbAsync(async db =>
    {
        var trip = Guid.CreateVersion7();
        db.Attachments.Add(new Attachment
        {
            FileId = fileId, EntityType = AttachedEntityType.TripLog, EntityId = trip, Role = AttachmentRole.Other, AddedBy = world["owner"].Id,
        });
        await db.SaveChangesAsync();
        return trip;
    });

    private async Task<JsonElement> SavedAsync(Guid runId, JsonElement file, object body, HttpClient? by = null)
    {
        var response = await PostAsync(by ?? Owner, runId, file, body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task RefusedAsync(Task<HttpResponseMessage> asked, HttpStatusCode status, string code)
    {
        var response = await asked;
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync());
        (await PipelineRightsWorld.CodeAsync(response)).ShouldBe(code);
    }

    /// <summary>The document a saving answered with, and the attachment of its current file, if any.</summary>
    private Task<(Document Document, Attachment? Attachment)> ReadAsync(JsonElement saved) => world.DbAsync(async db =>
    {
        var documentId = saved.GetProperty("documentId").GetGuid();
        var fileId = saved.GetProperty("fileId").GetGuid();
        return (
            await db.Documents.AsNoTracking().SingleAsync(d => d.Id == documentId),
            await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a => a.FileId == fileId));
    });
}
