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
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;

namespace SilexGis.Api.Tests;

/// <summary>
/// A model a publication put in place whose reading fails: its publisher and the people who may
/// publish are told, once, and automatic publishing pauses without a second notice. Told through
/// the one function the reading of a model reports its end to; a model that reads does neither.
/// </summary>
/// <remarks>Publications are applied over the stand-in writers. Every account, cave and file is invented.</remarks>
public sealed class PipelineModelUnreadableNoticeTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private PublishingWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PublishingWorld.CreateAsync(
            postgres.ConnectionString,
            services => services.PostConfigure<PipelineOptions>(o => o.PublishEveryBuildOffered = true));
        await world.UpdateLinkAsync(p => p.LastSeenCommit = Commit);
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    private async Task<PipelineSlot> PublishedModelAsync()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "model", "model", PublishingWorld.Bytes("m1"), "main.lox", Current: true));
        await world.PublishAsync(1, acknowledge: [PublishPowers.CurrentModel]);
        return (await world.SlotsAsync()).Single(s => s.Role == PipelineSlotRole.Model);
    }

    private async Task ReadAsync(PipelineSlot slot, bool succeeded)
    {
        await using var scope = world.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PublicationFollowUps>().ModelReadAsync(slot, succeeded, CancellationToken.None);
    }

    [Fact]
    public async Task A_model_that_cannot_be_read_is_told_once_to_its_publisher_and_those_who_may_publish_and_pauses_automatic_publishing()
    {
        var everywhere = await world.World.AddAsync("everywhere", GlobalRoles.Viewer);
        await world.AllowOnEveryLinkAsync(everywhere.Id, AccessAction.Read | AccessAction.Share);
        await world.SetModeOkAsync("everyBuild", PublishPowers.CurrentModel);
        var slot = await PublishedModelAsync();

        await ReadAsync(slot, succeeded: false);

        (await world.ToldAsync(MessageTemplateCatalog.NotifyPipelineModelUnreadable))
            .ShouldBe(new[] { world.PublisherId, everywhere.Id }.Order().ToList());
        var link = await world.LinkRowAsync();
        link.PublishPausedCode.ShouldBe(PublishCodes.ModelUnreadable);
        link.PublishPausedSince.ShouldNotBeNull();
        (await world.NoticesAsync(MessageTemplateCatalog.NotifyPipelinePublishPaused)).ShouldBeEmpty();
        foreach (var notice in await world.NoticesAsync(MessageTemplateCatalog.NotifyPipelineModelUnreadable))
        {
            notice.Category.ShouldBe(NotificationCategory.JobCompleted);
            NoticeText.Rendered(notice).Count.ShouldBe(MessageTemplateCatalog.Locales.Count);
        }

        // Told again of the same model, nobody is told twice.
        await ReadAsync(slot, succeeded: false);
        (await world.NoticesAsync(MessageTemplateCatalog.NotifyPipelineModelUnreadable)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Published_by_hand_the_people_are_told_and_nothing_pauses_and_a_model_that_reads_does_neither()
    {
        var slot = await PublishedModelAsync();

        await ReadAsync(slot, succeeded: true);
        (await world.NoticesAsync(MessageTemplateCatalog.NotifyPipelineModelUnreadable)).ShouldBeEmpty();

        await ReadAsync(slot, succeeded: false);
        (await world.ToldAsync(MessageTemplateCatalog.NotifyPipelineModelUnreadable)).ShouldBe([world.PublisherId]);
        var link = await world.LinkRowAsync();
        link.PublishMode.ShouldBe(PipelinePublishMode.Manual);
        link.PublishPausedCode.ShouldBeNull();
        (await world.World.DbAsync(db => db.PipelinePublications.CountAsync(p => p.PipelineProjectId == world.LinkId))).ShouldBe(1);
    }
}
