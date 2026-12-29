// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;

namespace SilexGis.Api.Tests;

/// <summary>
/// The gate every public read of a share passes. For each of its steps a share that fails only that
/// step: every such answer, page and file alike, is the same status, headers and body but for the
/// date and the trace id. A share opens only while every cave its repository is bound to now, every
/// cave it was confirmed for and every cave the served file's publication was held to exists and is
/// publishable by both facts of protection, the first two are the same caves, the repository does not
/// publish every build by itself, and a full administrator has opened it.
/// </summary>
/// <remarks>
/// Shares, releases and publications are written straight into the tables; the files are published
/// as downloads, so no thing of the cave stands between a file and the public here — that half of the
/// gate is in <see cref="PipelinePublicShareRouteTests"/>.
/// </remarks>
public sealed class PipelineShareGateTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private ShareWorld world = null!;
    private HttpClient anonymous = null!;

    public async ValueTask InitializeAsync()
    {
        world = await ShareWorld.StartAsync(postgres.ConnectionString, "pipe-sharegate");
        anonymous = world.Public();
    }

    public async ValueTask DisposeAsync()
    {
        anonymous.Dispose();
        await world.DisposeAsync();
    }

    [Fact]
    public async Task An_opened_share_of_an_unprotected_cave_answers_its_page_and_its_file()
    {
        var made = await world.ShareAsync();

        var page = await anonymous.GetAsync(made.Page);
        page.StatusCode.ShouldBe(HttpStatusCode.OK, await page.Content.ReadAsStringAsync());
        var body = await page.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("title").GetString().ShouldBe("Invented share");
        body.GetProperty("items").GetArrayLength().ShouldBe(1);
        var file = await anonymous.GetAsync(made.File("main-plan"));
        file.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await file.Content.ReadAsStringAsync()).ShouldBe("invented plan");
    }

    [Fact]
    public async Task Every_refusal_of_both_routes_is_the_same_answer_whatever_step_refused_it()
    {
        var open = await world.ShareAsync();
        var withdrawn = await world.ShareAsync();
        await world.ShareRowAsync(withdrawn.Share.Id, s => s.RevokedAt = DateTimeOffset.UtcNow.AddMinutes(-1));
        var ended = await world.ShareAsync();
        await world.ShareRowAsync(ended.Share.Id, s => s.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1));
        var waiting = await world.ShareAsync(opened: false);
        var automatic = await world.ShareAsync();
        await world.ModeAsync(automatic.ProjectId, PipelinePublishMode.EveryBuild);
        var protectedCave = await world.ShareAsync(locationProtected: true);
        var notShareable = await world.ShareAsync(outputs: [new MadeUpOutput("main", "sql", "none", "invented"u8.ToArray(), "survey.sql")]);

        var refusals = new List<(string Why, HttpResponseMessage Answer)>
        {
            ("an unknown token", await anonymous.GetAsync("/api/v1/public/builds/" + new string('x', 43))),
            ("a token of 200 characters", await anonymous.GetAsync("/api/v1/public/builds/" + new string('a', 200))),
            ("a token of other characters", await anonymous.GetAsync("/api/v1/public/builds/%E2%9C%93%20%3Cb%3E")),
            ("an unknown token's file", await anonymous.GetAsync("/api/v1/public/builds/" + new string('x', 43) + "/files/main-plan")),
            ("a slug with a slash", await anonymous.GetAsync($"/api/v1/public/builds/{open.Token}/files/main%2Fplan")),
            ("an unknown slug", await anonymous.GetAsync(open.File("main-elevation"))),
            ("withdrawn", await anonymous.GetAsync(withdrawn.Page)),
            ("withdrawn, its file", await anonymous.GetAsync(withdrawn.File("main-plan"))),
            ("ended", await anonymous.GetAsync(ended.Page)),
            ("not yet opened", await anonymous.GetAsync(waiting.Page)),
            ("not yet opened, its file", await anonymous.GetAsync(waiting.File("main-plan"))),
            ("publishing every build", await anonymous.GetAsync(automatic.Page)),
            ("a protected cave", await anonymous.GetAsync(protectedCave.Page)),
            ("a protected cave, its file", await anonymous.GetAsync(protectedCave.File("main-plan"))),
            ("only an unshareable file", await anonymous.GetAsync(notShareable.Page)),
        };

        // An access key is not a session and opens nothing more.
        var key = await AuthHelper.CreateAccessKeyAsync(world.Kit.Owner, $"share-{Guid.NewGuid():N}"[..20]);
        using (var device = AuthHelper.AccessKeyClient(world.Kit.Factory, key))
        {
            refusals.Add(("withdrawn, with an access key", await device.GetAsync(withdrawn.Page)));
            (await device.GetAsync(open.Page)).StatusCode.ShouldBe(HttpStatusCode.OK, "an access key changes nothing of an open share either");
        }

        // The feature switched off, and sharing switched off, on the same database.
        await using (var off = await ShareWorld.StartAsync(postgres.ConnectionString, "pipe-sharegate-off", new Dictionary<string, string?> { ["Pipeline:PublicSharing"] = "false" }))
        using (var offClient = off.Public())
        {
            refusals.Add(("sharing switched off", await offClient.GetAsync(open.Page)));
            refusals.Add(("sharing switched off, its file", await offClient.GetAsync(open.File("main-plan"))));
        }

        await using (var disabled = await ShareWorld.StartAsync(postgres.ConnectionString, "pipe-sharegate-dis", new Dictionary<string, string?> { ["Pipeline:Enabled"] = "false" }))
        using (var disabledClient = disabled.Public())
        {
            refusals.Add(("the pipeline feature switched off", await disabledClient.GetAsync(open.Page)));
            refusals.Add(("the pipeline feature switched off, its file", await disabledClient.GetAsync(open.File("main-plan"))));
        }

        var first = await ShareWorld.FingerprintAsync(refusals[0].Answer);
        first.ShouldStartWith("404\n");
        (await ShareWorld.CodeAsync(refusals[0].Answer)).ShouldBe(DataOutCodes.Share.NotFound);
        foreach (var (why, answer) in refusals.Skip(1))
        {
            (await ShareWorld.FingerprintAsync(answer)).ShouldBe(first, why);
        }

        // The same share, switched back on, is open again: the rows were left as they were.
        (await anonymous.GetAsync(open.Page)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_cave_protected_by_its_own_mark_or_by_an_ancestor_closes_the_share()
    {
        var own = await world.ShareAsync(locationProtected: true);
        (await anonymous.GetAsync(own.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Protected only through the walk: its own mark and its derived column both say open.
        var underneath = await world.ShareAsync();
        var parent = await world.Kit.CaveAsync(locationProtected: true);
        (await anonymous.GetAsync(underneath.Page)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await world.Kit.DbAsync(db => db.Features.Where(f => f.Id == underneath.CaveId)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.AncestorIds, new[] { underneath.CaveId, parent })));
        (await anonymous.GetAsync(underneath.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync(underneath.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_cave_protected_after_the_share_was_made_closes_it_and_lifting_the_protection_reopens_it()
    {
        var made = await world.ShareAsync();
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await world.ProtectAsync(made.CaveId, on: true);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await world.ProtectAsync(made.CaveId, on: false);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task One_protected_cave_among_several_the_repository_covers_closes_the_whole_share()
    {
        var made = await world.ShareAsync();
        var other = await world.Kit.CaveAsync(locationProtected: false);
        await world.BindAsync(made.ProjectId, "south", other);
        await world.ShareRowAsync(made.Share.Id, s => s.CoveredCaves = [made.CaveId, other]);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.OK, "two unprotected caves, both confirmed");

        await world.ProtectAsync(other, on: true);

        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.NotFound,
            "the plan is of the other target, and the whole share closes all the same");
    }

    [Fact]
    public async Task A_covered_cave_in_the_bin_closes_the_share()
    {
        var made = await world.ShareAsync();
        var other = await world.Kit.CaveAsync(locationProtected: false);
        await world.BindAsync(made.ProjectId, "south", other);
        await world.ShareRowAsync(made.Share.Id, s => s.CoveredCaves = [made.CaveId, other]);

        await world.BinAsync(other);

        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_covered_cave_purged_after_the_share_was_made_closes_it()
    {
        var made = await world.ShareAsync();
        var other = await world.Kit.CaveAsync(locationProtected: false);
        await world.BindAsync(made.ProjectId, "south", other);
        await world.ShareRowAsync(made.Share.Id, s => s.CoveredCaves = [made.CaveId, other]);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await world.PurgeAsync(other);

        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound,
            "an id that names no cave any more is not filtered out: nobody can say whose passages the files show");
        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_cave_purged_that_only_the_published_release_names_closes_the_share_until_it_is_published_again()
    {
        var extra = await world.Kit.CaveAsync(locationProtected: false);
        var made = await world.ShareAsync(releaseCaves: [extra]);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await world.PurgeAsync(extra);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var again = await world.ReleaseAsync(made.ProjectId, [made.CaveId], ShareWorld.Plan("published again"));
        await world.PublishAsync(again);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await (await anonymous.GetAsync(made.File("main-plan"))).Content.ReadAsStringAsync()).ShouldBe("published again");
    }

    [Fact]
    public async Task A_repository_bound_to_another_cave_since_the_share_was_confirmed_is_closed_until_confirmed_again()
    {
        var made = await world.ShareAsync();
        var other = await world.Kit.CaveAsync(locationProtected: false);

        await world.BindAsync(made.ProjectId, "south", other);

        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound,
            "a cave nobody confirmed the share for, though it is not protected");
        await world.ShareRowAsync(made.Share.Id, s => s.CoveredCaves = [made.CaveId, other]);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_repository_unbound_from_one_of_its_caves_since_the_share_was_confirmed_is_closed_until_confirmed_again()
    {
        var made = await world.ShareAsync();
        var other = await world.Kit.CaveAsync(locationProtected: false);
        await world.BindAsync(made.ProjectId, "south", other);
        await world.ShareRowAsync(made.Share.Id, s => s.CoveredCaves = [made.CaveId, other]);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await world.UnbindAsync(made.ProjectId, "south");

        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound,
            "fewer caves than the share was confirmed for are not the caves it was confirmed for, though none is protected");
        await world.ShareRowAsync(made.Share.Id, s => s.CoveredCaves = [made.CaveId]);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_repository_unbound_from_a_protected_cave_stays_closed_and_a_new_publication_does_not_reopen_it()
    {
        var made = await world.ShareAsync();
        var other = await world.Kit.CaveAsync(locationProtected: false);
        await world.BindAsync(made.ProjectId, "south", other);
        await world.ShareRowAsync(made.Share.Id, s => s.CoveredCaves = [made.CaveId, other]);
        await world.ProtectAsync(other, on: true);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await world.UnbindAsync(made.ProjectId, "south");
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound,
            "the caves now are a subset of the confirmed ones, which is not the same caves");

        var again = await world.ReleaseAsync(made.ProjectId, [made.CaveId], ShareWorld.Plan("after the unbinding"));
        await world.PublishAsync(again);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Publishing_every_build_closes_the_share_and_setting_the_mode_back_reopens_it()
    {
        var made = await world.ShareAsync();

        await world.ModeAsync(made.ProjectId, PipelinePublishMode.EveryBuild);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Publishing after an approval is still a person's decision, and does not close it.
        await world.ModeAsync(made.ProjectId, PipelinePublishMode.AfterApproval);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await world.ModeAsync(made.ProjectId, PipelinePublishMode.Manual);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_share_no_full_administrator_has_opened_is_closed()
    {
        var made = await world.ShareAsync(opened: false);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await world.ShareRowAsync(made.Share.Id, s =>
        {
            s.OpenedAt = DateTimeOffset.UtcNow;
            s.OpenedBy = world.Kit.OwnerId;
        });
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_maximum_lifetime_lowered_after_the_share_was_made_closes_it()
    {
        var made = await world.ShareAsync();
        await world.ShareRowAsync(made.Share.Id, s => s.CreatedAt = DateTimeOffset.UtcNow.AddDays(-10));
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.OK, "no maximum is set here");

        await using var shorter = await ShareWorld.StartAsync(
            postgres.ConnectionString, "pipe-sharegate-life", new Dictionary<string, string?> { ["Pipeline:PublicSharingMaxLifetimeDays"] = "5" });
        using var client = shorter.Public();
        (await client.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_confirmation_on_the_row_that_names_no_cave_does_not_open_a_share_of_a_protected_cave()
    {
        var made = await world.ShareAsync(locationProtected: true);
        await world.ShareRowAsync(made.Share.Id, s =>
        {
            s.ProtectedAcknowledgedBy = world.Kit.OwnerId;
            s.ProtectedAcknowledgedAt = DateTimeOffset.UtcNow;
        });

        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_item_fixed_to_a_publication_serves_what_that_one_published_and_nothing_when_it_published_nothing_of_it()
    {
        var made = await world.ShareAsync(outputs: [ShareWorld.Plan("the first plan"), Model()]);
        await FixAsync(made.Share.Id, made.Publication.Id);
        await world.PublishAsync(await world.ReleaseAsync(made.ProjectId, [made.CaveId], ShareWorld.Plan("the second plan"), Model()));
        (await anonymous.GetStringAsync(made.File("main-plan"))).ShouldBe("the first plan");

        // A file that publication withheld from the cave is in its release and was never published.
        await world.Kit.DbAsync(db => db.PipelinePublicationOutputs
            .Where(o => o.PipelinePublicationId == made.Publication.Id && o.OutputId == "model")
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Outcome, PipelinePublishOutcome.Withheld)));
        (await anonymous.GetAsync(made.File("main-model"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // One that did not end well published nothing, nor did one of another link publish this file.
        await world.Kit.DbAsync(db => db.PipelinePublications.Where(p => p.Id == made.Publication.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, PipelinePublicationStatus.Failed)));
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var elsewhere = await world.ShareAsync();
        await FixAsync(made.Share.Id, elsewhere.Publication.Id);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_item_fixed_to_a_publication_goes_when_the_caves_document_is_replaced_by_hand_also_after_its_slot_was_retired()
    {
        var caveId = await world.Kit.CaveAsync(locationProtected: false);
        var projectId = await world.Kit.LinkAsync(caveId);
        static MadeUpOutput Plan(string words) => new("main", "plan", "document", System.Text.Encoding.UTF8.GetBytes(words), "plan.pdf");
        var first = await world.ReleaseAsync(projectId, [caveId], Plan("the first plan"));
        var pass = await world.Kit.Harness.RunAsync(first, await world.Kit.OutputAsync(first, "plan"), caveId, world.Kit.OwnerId, null, PublishActionKind.Create);
        var slot = pass.Slot.ShouldNotBeNull();
        await world.Kit.DbAsync(db =>
        {
            db.PipelinePublicationOutputs.Add(new PipelinePublicationOutput
            {
                PipelinePublicationId = pass.Publication.Id,
                TargetId = "main",
                OutputId = "plan",
                Role = PipelineSlotRole.Document,
                Outcome = PipelinePublishOutcome.Created,
                Sha256 = slot.LastSha256,
                PipelineSlotId = slot.Id,
            });
            return PublishingTestData.ResultAsync(db, pass.Publication.Id, slot);
        });
        var (share, token) = await world.Kit.DbAsync(db => DataOutTestData.ShareAsync(
            db, pass.Publication, world.Kit.OwnerId, [("main", "plan")], openedBy: world.Kit.OwnerId, coveredCaves: [caveId], pinned: true));
        var made = new MadeShare(caveId, projectId, first, pass.Publication, share, token);

        // A later publication writes into the same document: the version's own file is still served.
        var second = await world.ReleaseAsync(projectId, [caveId], Plan("the second plan"));
        await world.Kit.Harness.RunAsync(second, await world.Kit.OutputAsync(second, "plan"), caveId, world.Kit.OwnerId, slot, PublishActionKind.Update);
        (await anonymous.GetStringAsync(made.File("main-plan"))).ShouldBe("the first plan");
        await world.Kit.DbAsync(db => db.PipelineSlots.Where(s => s.Id == slot.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RetiredAt, DateTimeOffset.UtcNow)));
        (await anonymous.GetStringAsync(made.File("main-plan"))).ShouldBe("the first plan", "the output left the file since, and the document is as it was written");

        // The target is bound to another cave since, and writes its document there.
        var elsewhere = await world.Kit.CaveAsync(locationProtected: false);
        var third = await world.ReleaseAsync(projectId, [caveId], Plan("the third plan"));
        var moved = await world.Kit.Harness.RunAsync(
            third, await world.Kit.OutputAsync(third, "plan"), elsewhere, world.Kit.OwnerId, null, PublishActionKind.Create);
        moved.Slot.ShouldNotBeNull().Id.ShouldNotBe(slot.Id);
        (await anonymous.GetStringAsync(made.File("main-plan"))).ShouldBe("the first plan");

        await world.Kit.HandRevisionAsync(slot.DocumentId.ShouldNotBeNull(), "plan.pdf", "a correction made by hand"u8.ToArray());

        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.NotFound, "the first cave's people replaced its document");
    }

    [Fact]
    public async Task An_item_fixed_to_a_publication_goes_when_nothing_tells_any_more_what_it_was_written_into()
    {
        var made = await world.ShareAsync();
        await FixAsync(made.Share.Id, made.Publication.Id);
        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.OK, "given as a download, it was written into nothing");

        await world.Kit.DbAsync(db => db.PipelinePublicationOutputs.Where(o => o.PipelinePublicationId == made.Publication.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Role, PipelineSlotRole.Document).SetProperty(o => o.Outcome, PipelinePublishOutcome.Created)));

        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private static MadeUpOutput Model() => new("main", "model", "none", "invented model"u8.ToArray(), "cave.3d");

    private Task FixAsync(Guid shareId, Guid publicationId) => world.Kit.DbAsync(db => db.PipelineShareItems
        .Where(i => i.PipelineShareId == shareId)
        .ExecuteUpdateAsync(s => s.SetProperty(i => i.PipelinePublicationId, publicationId)));
}
