// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Publishing;

namespace SilexGis.Api.Tests;

/// <summary>
/// Who is told about a repository's releases: the people who may publish it — Publish held by a rule
/// on the link or by a rule over every link that somebody gave, and the caves' surveys visible — and
/// nobody else, not the full administrator nor the owner nor whoever may only build it. What they
/// are told holds only the values its template declares, in both languages. And the notice that
/// builds no longer reach the cave by themselves is sent once, however often the server starts.
/// </summary>
/// <remarks>Every account, cave and repository is invented.</remarks>
public sealed class PipelineReleaseNoticeTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private PublishingWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PublishingWorld.CreateAsync(postgres.ConnectionString);
        await world.UpdateLinkAsync(p => p.LastSeenCommit = Commit);
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    private static MadeUpOutput Atlas(string label) => new("main", "atlas", "document", PublishingWorld.Bytes(label));

    [Fact]
    public async Task A_release_that_waits_is_told_to_those_who_may_publish_and_to_nobody_else()
    {
        // Publish by a rule over every link, given by somebody: told.
        var everywhere = await world.World.AddAsync("everywhere", GlobalRoles.Viewer);
        await world.AllowOnEveryLinkAsync(everywhere.Id, AccessAction.Read | AccessAction.Share);

        // May build the link and not publish it: not told.
        var builder = await world.World.AddAsync("builder", GlobalRoles.Editor);
        await world.AllowOnLinkAsync(builder.Id, AccessAction.Read | AccessAction.Execute);

        // Publish on the link, but the cave's surveys out of sight: not told.
        var unseeing = await world.World.AddAsync("unseeing", GlobalRoles.Editor);
        await world.AllowOnLinkAsync(unseeing.Id, AccessAction.Read | AccessAction.Share);
        await world.World.GrantOnCaveAsync(world.CaveId, (unseeing.Id, "read", "deny"));

        await world.SetModeOkAsync("afterApproval");
        var release = await world.ReleaseAsync(Atlas("a1"));
        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Waits);

        // The full administrator and the link's owner hold every right on it but Publish, which no rule gave them.
        (await world.ToldAsync(MessageTemplateCatalog.NotifyPipelineReleaseWaiting))
            .ShouldBe(new[] { world.PublisherId, everywhere.Id }.Order().ToList());
        (await world.NoticesAsync(MessageTemplateCatalog.NotifyPipelineReleaseWaiting))
            .ShouldAllBe(n => n.Category == NotificationCategory.JobCompleted && n.TargetId == world.CaveId);
    }

    [Fact]
    public async Task A_pause_is_told_to_the_account_automatic_publishing_runs_as_and_those_who_may_publish()
    {
        var everywhere = await world.World.AddAsync("everywhere", GlobalRoles.Viewer);
        await world.AllowOnEveryLinkAsync(everywhere.Id, AccessAction.Read | AccessAction.Share);
        await world.SetModeOkAsync("afterApproval");
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "model", "model", PublishingWorld.Bytes("m1"), "main.lox", Current: true));
        await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Origin, PipelineReleaseOrigin.Approved)));

        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Waits);

        (await world.LinkRowAsync()).PublishPausedCode.ShouldBe(PublishCodes.NewPower);
        (await world.ToldAsync(MessageTemplateCatalog.NotifyPipelinePublishPaused))
            .ShouldBe(new[] { world.PublisherId, everywhere.Id }.Order().ToList());
    }

    [Fact]
    public async Task The_notices_hold_only_what_their_templates_declare_in_both_languages()
    {
        await world.SetModeOkAsync("afterApproval");
        var release = await world.ReleaseAsync(Atlas("a1"));
        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        var cave = await world.World.DbAsync(db => db.Features.AsNoTracking().SingleAsync(f => f.Id == world.CaveId));
        var link = await world.LinkRowAsync();

        var notice = (await world.NoticesAsync(MessageTemplateCatalog.NotifyPipelineReleaseWaiting)).ShouldHaveSingleItem();
        NoticeText.Recorded(notice).Keys.Order(StringComparer.Ordinal)
            .ShouldBe(["caveName", "projectName", "releaseNumber", "url"]);
        foreach (var (locale, text) in NoticeText.Rendered(notice))
        {
            text.ShouldContain(cave.Name!, customMessage: locale);
            text.ShouldContain(link.Name, customMessage: locale);
            text.ShouldNotContain(link.RepositoryUrl, customMessage: locale);
            text.ShouldNotContain(release.CommitSha, customMessage: locale);
        }
    }

    [Fact]
    public async Task The_notice_that_builds_wait_for_publish_is_sent_once_across_two_starts()
    {
        await world.World.DbAsync(async db =>
        {
            db.PipelineRuns.Add(new PipelineRun
            {
                PipelineProjectId = world.LinkId,
                Trigger = PipelineTrigger.Manual,
                Ref = "refs/heads/main",
                CommitSha = Commit,
                Status = PipelineStatus.Succeeded,
                RequestedBy = world.World["owner"].Id,
                FinishedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        });

        await StartAsync();
        await StartAsync();

        var notice = (await world.NoticesAsync(MessageTemplateCatalog.NotifyPipelinePublishArrived)).ShouldHaveSingleItem();
        notice.RecipientUserId.ShouldBe(world.World["owner"].Id);
        notice.TargetId.ShouldBe(world.CaveId);
        (await world.LinkRowAsync()).PublishArrivalNotifiedAt.ShouldNotBeNull();
        foreach (var (locale, text) in NoticeText.Rendered(notice))
        {
            text.ShouldContain((await world.LinkRowAsync()).Name, customMessage: locale);
        }

        // A link that has recorded a release has met publishing already: it is not told.
        await using var other = await PublishingWorld.CreateAsync(postgres.ConnectionString);
        await other.ReleaseAsync(Atlas("a1"));
        await other.World.DbAsync(async db =>
        {
            db.PipelineRuns.Add(new PipelineRun
            {
                PipelineProjectId = other.LinkId,
                Trigger = PipelineTrigger.Manual,
                Ref = "refs/heads/main",
                CommitSha = Commit,
                Status = PipelineStatus.Succeeded,
                RequestedBy = other.World["owner"].Id,
                FinishedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        });
        await using (var scope = other.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PublishArrivalNotices>().SendAsync(CancellationToken.None);
        }

        (await other.NoticesAsync(MessageTemplateCatalog.NotifyPipelinePublishArrived)).ShouldAllBe(n => n.TargetId != other.CaveId);
    }

    /// <summary>What a start of the server does for these notices, in a scope of its own.</summary>
    private async Task StartAsync()
    {
        await using var scope = world.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PublishArrivalNotices>().SendAsync(CancellationToken.None);
    }
}
