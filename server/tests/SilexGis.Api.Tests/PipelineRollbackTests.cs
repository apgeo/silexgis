// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// Publishing an older release: a rollback, asked for as one, judged per target against what that
/// target holds; written forward as new revisions holding the older files; switching automatic
/// publishing off; and refused when the older files are gone, unless nothing would need them.
/// </summary>
/// <remarks>Run against stand-in writers. Every account, cave and file is invented.</remarks>
public sealed class PipelineRollbackTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PublishingWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PublishingWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_rollback_is_asked_for_per_target()
    {
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("main plan 1")),
            new MadeUpOutput("upper", "plan", "model", PublishingWorld.Bytes("upper plan 1")));
        await world.PublishAsync(1);
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("main plan 2")),
            new MadeUpOutput("upper", "plan", "model", PublishingWorld.Bytes("upper plan 2")));
        await world.PublishAsync(2, targets: ["main"]);

        // Release one is older than what main holds, and what upper holds.
        var back = await world.AskAsync(1, targets: ["main"]);
        back.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(back)).ShouldBe(PublishCodes.OlderThanLive);

        var same = await world.PublishAsync(1, targets: ["upper"]);
        same.GetProperty("kind").GetString().ShouldBe("publish");

        // Release two is newer than what upper holds: a publication, not a rollback.
        var forward = await world.PublishAsync(2, targets: ["upper"]);
        forward.GetProperty("kind").GetString().ShouldBe("publish");
        (await world.LiveAsync()).ShouldBe(new Dictionary<string, int> { ["main"] = 2, ["upper"] = 2 });
    }

    [Fact]
    public async Task A_rollback_is_written_forward_as_new_revisions_of_the_older_files()
    {
        var first = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await world.PublishAsync(1);
        var thing = world.Fakes.Things.Values.Single();
        var older = thing.Sha256;
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 2")));
        await world.PublishAsync(2);
        var writes = world.Fakes.WriteCalls;

        var rollback = await world.PublishAsync(1, rollback: true);

        rollback.GetProperty("kind").GetString().ShouldBe("rollback");
        rollback.GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        rollback.GetProperty("previousReleaseNumber").GetInt32().ShouldBe(2);
        PublishingWorld.Actions(rollback).ShouldBe([("main", "atlas", "update", null)]);
        world.Fakes.WriteCalls.ShouldBe(writes + 1);
        world.Fakes.Things.Values.Single().ShouldBeSameAs(thing);
        thing.Sha256.ShouldBe(older);
        (await world.SlotsAsync()).Single().LastReleaseId.ShouldBe(first.Id);
        (await world.LiveAsync()).ShouldBe(new Dictionary<string, int> { ["main"] = 1 });
    }

    [Fact]
    public async Task A_rollback_switches_automatic_publishing_off()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await world.PublishAsync(1);
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 2")));
        await world.PublishAsync(2);
        await world.World.DbAsync(db => db.PipelineProjects.Where(p => p.Id == world.LinkId).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.PublishMode, PipelinePublishMode.AfterApproval)
            .SetProperty(p => p.AutoPublishBy, world.PublisherId)
            .SetProperty(p => p.AutoPublishSince, DateTimeOffset.UtcNow)));

        var asked = await world.AskAsync(1, rollback: true);

        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoPublish").GetString().ShouldBe("switchedOff");
        var link = await world.World.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == world.LinkId));
        link.PublishMode.ShouldBe(PipelinePublishMode.Manual);
        link.AutoPublishBy.ShouldBeNull();
        (await world.World.DbAsync(db => db.AuditEntries.CountAsync(a =>
            a.EntityType == PipelineAutoPublish.AuditEntityType && a.EntityId == world.LinkId.ToString() && a.UserId == world.PublisherId)))
            .ShouldBe(1);
    }

    [Fact]
    public async Task A_rollback_whose_files_are_gone_is_refused_unless_nothing_would_need_them()
    {
        var first = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await world.PublishAsync(1);
        var thing = world.Fakes.Things.Values.Single();
        var older = thing.Sha256!;
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 2")));
        await world.PublishAsync(2);

        // The first build was not kept: its files left the build store with it.
        File.Delete(world.Services.GetRequiredService<PipelineArtefactStore>().BlobPath(older));

        var refused = await world.AskAsync(1, rollback: true);
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe(PublishCodes.ReleaseFilesGone);

        // The thing already holds the older file again — put back by hand — so nothing needs the files.
        thing.Sha256 = older;
        var rollback = await world.PublishAsync(1, rollback: true);
        PublishingWorld.Actions(rollback).ShouldBe([("main", "atlas", "unchanged", null)]);
        (await world.SlotsAsync()).Single().LastReleaseId.ShouldBe(first.Id);
    }
}
