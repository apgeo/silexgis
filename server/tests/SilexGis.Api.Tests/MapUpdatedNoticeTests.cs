// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;

namespace SilexGis.Api.Tests;

/// <summary>
/// A publication that writes into a cave tells the people who watch that cave — those who may see
/// its surveys, not the publisher — once per publication and cave, and a publication that wrote
/// nothing tells nobody. What they are told is the cave's name and nothing else of the publication,
/// in both languages.
/// </summary>
/// <remarks>Publications are applied over the stand-in writers. Every account, cave and file is invented.</remarks>
public sealed class MapUpdatedNoticeTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PublishingWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PublishingWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    private static MadeUpOutput Doc(string label, string id = "atlas") => new("main", id, "document", PublishingWorld.Bytes(label));

    private Task WatchAsync(Guid userId) => world.World.DbAsync(db => PublishingTestData.WatchAsync(db, userId, world.CaveId));

    [Fact]
    public async Task A_watcher_who_may_see_the_caves_surveys_is_told_and_a_watcher_who_cannot_see_them_is_not()
    {
        var watcher = await world.World.AddAsync("watcher", GlobalRoles.Viewer);
        var unseeing = await world.World.AddAsync("unseeing", GlobalRoles.Viewer);
        await world.World.GrantOnCaveAsync(world.CaveId, (unseeing.Id, "read", "deny"));
        await WatchAsync(watcher.Id);
        await WatchAsync(unseeing.Id);

        // The publisher watches too, and is not told of what they did.
        await WatchAsync(world.PublisherId);

        await world.ReleaseAsync(Doc("a1"));
        await world.PublishAsync(1);

        var notice = (await world.NoticesAsync(MessageTemplateCatalog.NotifyCaveMapUpdated)).ShouldHaveSingleItem();
        notice.RecipientUserId.ShouldBe(watcher.Id);
        notice.Category.ShouldBe(NotificationCategory.MapUpdated);
        notice.TargetId.ShouldBe(world.CaveId);
    }

    [Fact]
    public async Task A_watcher_is_told_once_per_publication_and_cave_and_not_of_a_publication_that_wrote_nothing()
    {
        var watcher = await world.World.AddAsync("watcher", GlobalRoles.Viewer);
        await WatchAsync(watcher.Id);

        // Two outputs into one cave: one notice.
        await world.ReleaseAsync(Doc("a1"), Doc("e1", "extra"));
        await world.PublishAsync(1);
        (await world.ToldAsync(MessageTemplateCatalog.NotifyCaveMapUpdated)).ShouldBe([watcher.Id]);

        // The next publication that writes: one more.
        await world.ReleaseAsync(Doc("a2"), Doc("e1", "extra"));
        await world.PublishAsync(2);
        (await world.ToldAsync(MessageTemplateCatalog.NotifyCaveMapUpdated)).ShouldBe([watcher.Id, watcher.Id]);

        // A release whose files are what the cave holds already writes nothing and tells nobody.
        await world.ReleaseAsync(Doc("a2"), Doc("e1", "extra"));
        var unchanged = await world.PublishAsync(3);
        PublishingWorld.Actions(unchanged).ShouldAllBe(a => a.Outcome == "unchanged");
        (await world.ToldAsync(MessageTemplateCatalog.NotifyCaveMapUpdated)).ShouldBe([watcher.Id, watcher.Id]);
    }

    [Fact]
    public async Task The_notice_says_the_caves_name_and_nothing_else_of_the_publication_in_both_languages()
    {
        var watcher = await world.World.AddAsync("watcher", GlobalRoles.Viewer);
        await WatchAsync(watcher.Id);
        var release = await world.ReleaseAsync(Doc("a1"));
        await world.PublishAsync(1);
        var cave = await world.World.DbAsync(db => db.Features.AsNoTracking().SingleAsync(f => f.Id == world.CaveId));
        var link = await world.LinkRowAsync();

        var notice = (await world.NoticesAsync(MessageTemplateCatalog.NotifyCaveMapUpdated)).ShouldHaveSingleItem();
        NoticeText.Recorded(notice).OrderBy(v => v.Key, StringComparer.Ordinal)
            .ShouldBe([new("caveName", cave.Name!), new("url", $"/caves/{world.CaveId}")]);
        foreach (var (locale, text) in NoticeText.Rendered(notice))
        {
            text.ShouldContain(cave.Name!, customMessage: locale);
            text.ShouldNotContain(link.Name, customMessage: locale);
            text.ShouldNotContain(link.RepositoryUrl, customMessage: locale);
            text.ShouldNotContain(release.CommitSha, customMessage: locale);
            text.ShouldNotContain(world.LinkId.ToString(), customMessage: locale);
        }
    }
}
