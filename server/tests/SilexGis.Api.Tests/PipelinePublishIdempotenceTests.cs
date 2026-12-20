// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;

namespace SilexGis.Api.Tests;

/// <summary>
/// Publishing is idempotent on the release: an output is unchanged when the thing it would write
/// holds a file with the release's hash now — asked of the thing, never of what the repository last
/// wrote — so the same release twice copies nothing and writes nothing, and a thing changed by hand
/// since is put back by publishing the release again.
/// </summary>
/// <remarks>Run against stand-in writers. Every account, cave and file is invented.</remarks>
public sealed class PipelinePublishIdempotenceTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PublishingWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PublishingWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task The_same_release_published_twice_is_all_unchanged_and_copies_and_writes_nothing()
    {
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")),
            new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await world.PublishAsync(1);
        var saves = world.FileStore.Saves;
        var writes = world.Fakes.WriteCalls;
        var versions = world.Fakes.VersionsMade;
        var files = world.StoredFiles;
        var surveys = await world.World.DbAsync(db => db.SurveyUploads.CountAsync(u => u.CaveFeatureId == world.CaveId));

        var again = await world.PublishAsync(1);

        PublishingWorld.Actions(again).ShouldBe([("main", "plan", "unchanged", null), ("main", "atlas", "unchanged", null)]);
        world.FileStore.Saves.ShouldBe(saves);
        world.Fakes.WriteCalls.ShouldBe(writes);
        world.Fakes.VersionsMade.ShouldBe(versions);
        world.StoredFiles.ShouldBe(files);
        (await world.World.DbAsync(db => db.SurveyUploads.CountAsync(u => u.CaveFeatureId == world.CaveId))).ShouldBe(surveys);
        (await world.LiveAsync()).ShouldBe(new Dictionary<string, int> { ["main"] = 1 });
    }

    [Fact]
    public async Task After_a_change_by_hand_publishing_the_same_release_again_puts_it_back()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await world.PublishAsync(1);
        var thing = world.Fakes.Things.Values.Single();
        var published = thing.Sha256;

        // Somebody uploads another revision by hand: the thing now holds another file, while the
        // slot still says what the repository last wrote.
        thing.Sha256 = new string('f', 64);
        var again = await world.PublishAsync(1);

        PublishingWorld.Actions(again).ShouldBe([("main", "atlas", "update", null)]);
        again.GetProperty("actions")[0].GetProperty("changedByHand").GetBoolean().ShouldBeTrue();
        thing.Sha256.ShouldBe(published);
    }
}
