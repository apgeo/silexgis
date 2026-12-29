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
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// The tag a publication leaves in a repository on the installation's own git server: written after the
/// publication and apart from it, on the release's commit, with nobody's name in it; tried again while
/// the server does not answer, without touching the publication; never moved onto another commit; and
/// none for a repository elsewhere, or one whose tags are switched off.
/// </summary>
/// <remarks>Every account, cave and repository is invented; the git server is the tests' stand-in.</remarks>
public sealed class PublicationTagTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string FirstCommit = "1111111111111111111111111111111111111111";
    private const string SecondCommit = "2222222222222222222222222222222222222222";

    private HostedWorld world = null!;
    private Guid caveId;
    private Guid linkId;
    private string repository = null!;

    private HttpClient Owner => world["owner"].Client;

    public async ValueTask InitializeAsync()
    {
        world = await HostedWorld.CreateAsync(postgres.ConnectionString);
        caveId = await world.Rights.CreateCaveAsync();
        repository = world.Unique("tagged");
        linkId = await world.HostedLinkAsync(caveId, repository);
        await world.Rights.AddAsync("publisher", GlobalRoles.Editor);
        await MayPublishAsync(linkId);
    }

    public ValueTask DisposeAsync() => world.DisposeAsync();

    [Fact]
    public async Task Each_publication_leaves_one_tag_on_its_commit_that_names_nobody()
    {
        var number = await PublishAsync(await ReleaseAsync(FirstCommit));

        var before = await TagAsync(number);
        before.GetProperty("name").GetString().ShouldBe(PublicationTags.NameOf(linkId, number));
        before.GetProperty("writtenAt").ValueKind.ShouldBe(JsonValueKind.Null);
        world.Server.TagsOf(repository).ShouldBeEmpty("the publication does not wait for it");

        await RunTagJobsAsync();

        var tag = world.Server.TagsOf(repository).ShouldHaveSingleItem();
        (tag.Name, tag.Commit).ShouldBe((PublicationTags.NameOf(linkId, number), FirstCommit));
        var cave = await world.DbAsync(db => db.Features.Where(f => f.Id == caveId).Select(f => f.Name!).SingleAsync());
        var email = await world.DbAsync(db => db.Users.Where(u => u.Id == world["publisher"].Id).Select(u => u.Email!).SingleAsync());
        foreach (var text in new[] { cave, email, email.Split('@')[0], "Hosted survey", caveId.ToString("N"), linkId.ToString("N") })
        {
            (tag.Name + tag.Message).ShouldNotContain(text, Case.Insensitive);
        }

        var after = await TagAsync(number);
        after.GetProperty("writtenAt").ValueKind.ShouldBe(JsonValueKind.String);
        after.GetProperty("errorCode").ValueKind.ShouldBe(JsonValueKind.Null);

        // The next publication has a tag of its own; the first stays where it is.
        await PublishAsync(await ReleaseAsync(SecondCommit));
        await RunTagJobsAsync();
        world.Server.TagsOf(repository).Select(t => t.Commit).ShouldBe([FirstCommit, SecondCommit], ignoreOrder: true);
    }

    [Fact]
    public async Task A_server_that_does_not_answer_costs_the_publication_nothing_and_the_tag_is_written_later()
    {
        var number = await PublishAsync(await ReleaseAsync(FirstCommit));
        world.Server.Down = true;

        await RunTagJobsAsync();

        var publication = await PublicationAsync(number);
        publication.Status.ShouldBe(PipelinePublicationStatus.Applied);
        publication.ErrorCode.ShouldBeNull();
        (await TagAsync(number)).GetProperty("errorCode").GetString().ShouldBe(PublicationTags.RetryingCode);
        var retry = (await QueuedAsync()).ShouldHaveSingleItem();
        retry.NotBefore.ShouldNotBeNull().ShouldBeGreaterThan(DateTimeOffset.UtcNow);

        world.Server.Down = false;
        await RunTagJobsAsync();

        world.Server.TagsOf(repository).ShouldHaveSingleItem().Commit.ShouldBe(FirstCommit);
        (await TagAsync(number)).GetProperty("errorCode").ValueKind.ShouldBe(JsonValueKind.Null);
        (await QueuedAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task After_a_week_of_failing_the_tag_is_given_up_and_said_so_and_the_publication_stands()
    {
        var number = await PublishAsync(await ReleaseAsync(FirstCommit));
        await world.DbAsync(db => db.PipelinePublications.Where(p => p.PipelineProjectId == linkId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.FinishedAt, DateTimeOffset.UtcNow - PublicationTags.TriedFor)));
        world.Server.Down = true;

        await RunTagJobsAsync();

        (await TagAsync(number)).GetProperty("errorCode").GetString().ShouldBe(PublicationTags.FailedCode);
        (await QueuedAsync()).ShouldBeEmpty();
        (await PublicationAsync(number)).Status.ShouldBe(PipelinePublicationStatus.Applied);
    }

    /// <summary>
    /// A job the queue gave up — its runner lost on every attempt — or one that failed for another reason
    /// than the server's says so on the publication, which otherwise would read "being written" for good.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_tag_whose_job_ended_without_writing_it_says_so(bool abandoned)
    {
        var number = await PublishAsync(await ReleaseAsync(FirstCommit));
        var job = (await QueuedAsync()).ShouldHaveSingleItem();
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.GitPublishTag);
            handler.RunsAgainAfter(new ProcessingJob { Kind = job.Kind, Payload = job.Payload, Attempts = 1 }, new TimeoutException(), CancellationToken.None)
                .ShouldBeTrue("a database away for a moment costs the tag nothing");
            if (abandoned)
            {
                await handler.AbandonedAsync(job, CancellationToken.None);
            }
            else
            {
                world.Server.Broken = true;
                await Should.ThrowAsync<InvalidOperationException>(() => handler.ExecuteAsync(job, CancellationToken.None));
            }
        }

        (await TagAsync(number)).GetProperty("errorCode").GetString().ShouldBe(PublicationTags.FailedCode);
        (await PublicationAsync(number)).Status.ShouldBe(PipelinePublicationStatus.Applied);
    }

    [Fact]
    public async Task A_name_somebody_pushed_on_another_commit_is_left_alone_and_one_already_written_is_not_written_twice()
    {
        var first = await PublishAsync(await ReleaseAsync(FirstCommit));
        world.Server.PushTag(repository, PublicationTags.NameOf(linkId, first), SecondCommit);
        await RunTagJobsAsync();
        (await TagAsync(first)).GetProperty("errorCode").GetString().ShouldBe(PublicationTags.NameTakenCode);
        world.Server.TagsOf(repository).ShouldHaveSingleItem().Commit.ShouldBe(SecondCommit);

        // Written by an earlier try whose answer was lost: the same name on the same commit is ours.
        var second = await PublishAsync(await ReleaseAsync(SecondCommit));
        world.Server.PushTag(repository, PublicationTags.NameOf(linkId, second), SecondCommit);
        await RunTagJobsAsync();
        var tag = await TagAsync(second);
        tag.GetProperty("errorCode").ValueKind.ShouldBe(JsonValueKind.Null);
        tag.GetProperty("writtenAt").ValueKind.ShouldBe(JsonValueKind.String);
    }

    [Fact]
    public async Task The_switch_is_the_links_and_only_for_whoever_may_change_where_it_fetches_from()
    {
        (await HostedAsync()).GetProperty("tagPublications").GetBoolean().ShouldBeTrue("on unless somebody says otherwise");
        await world.Rights.AddAsync("watcher", GlobalRoles.Viewer);
        await world.Rights.GrantOnLinkAsync(linkId, (world["watcher"].Id, "read, write"), (world["publisher"].Id, "read, share"));
        (await SwitchAsync(world["watcher"].Client, false)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Queued while on, and switched off before it was written: none is written.
        var queued = await PublishAsync(await ReleaseAsync(FirstCommit));
        (await SwitchAsync(Owner, false)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await HostedAsync()).GetProperty("tagPublications").GetBoolean().ShouldBeFalse();
        await RunTagJobsAsync();
        (await DetailAsync(queued)).GetProperty("tag").ValueKind.ShouldBe(JsonValueKind.Null);

        var off = await PublishAsync(await ReleaseAsync(SecondCommit));
        (await DetailAsync(off)).GetProperty("tag").ValueKind.ShouldBe(JsonValueKind.Null);
        (await QueuedAsync()).ShouldBeEmpty();
        world.Server.TagsOf(repository).ShouldBeEmpty();

        // A caller that says nothing of tags leaves the switch as it is, and one that says nothing of the
        // branch leaves its rule: the two are changed by different people at different times.
        await world.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId).ExecuteUpdateAsync(s => s.SetProperty(p => p.ProtectBranch, true)));
        (await Owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/draft-settings", new { tagPublications = false }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await world.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId).Select(p => p.ProtectBranch).SingleAsync())).ShouldBeTrue();
        (await Owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/draft-settings", new { protectBranch = false }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await HostedAsync()).GetProperty("tagPublications").GetBoolean().ShouldBeFalse();
    }

    /// <summary>Somebody else's server is only ever read: nothing is queued for it, whatever its row says.</summary>
    [Fact]
    public async Task A_repository_elsewhere_gets_no_tag()
    {
        linkId = (await world.Rights.LinkAsync(caveId, world.Rights.Repository().Url)).GetProperty("id").GetGuid();
        await MayPublishAsync(linkId);
        (await world.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId).Select(p => p.TagPublications).SingleAsync())).ShouldBeTrue();

        var number = await PublishAsync(await ReleaseAsync(FirstCommit));

        (await DetailAsync(number)).GetProperty("tag").ValueKind.ShouldBe(JsonValueKind.Null);
        (await QueuedAsync()).ShouldBeEmpty();
    }

    // ---- set-up -----------------------------------------------------------------------------------

    private Task<int> ReleaseAsync(string commit) => world.DbAsync(async db =>
    {
        var release = await PublishingTestData.ReleaseAsync(
            db, world.Factory.Services.GetRequiredService<PipelineArtefactStore>(), linkId,
            [new MadeUpOutput("main", "table", "document", Encoding.UTF8.GetBytes($"invented table of {commit}"), "files/table.csv")],
            [caveId], commitSha: commit);
        await ReleaseBuildTestData.BuildOfAsync(db, release);
        return release.Number;
    });

    private async Task<int> PublishAsync(int release)
    {
        var asked = await world["publisher"].Client.PostAsJsonAsync(
            $"/api/v1/pipeline-projects/{linkId}/publications", new { release, targets = (string[]?)null, rollback = false, acknowledge = (string[]?)null });
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        var number = (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("number").GetInt32();
        await QueuedJob.RunAsync(world.Factory.Services, (await PublicationAsync(number)).JobId!.Value);
        (await PublicationAsync(number)).Status.ShouldBe(PipelinePublicationStatus.Applied);
        return number;
    }

    /// <summary>Publishing is given by a rule on the link, not by owning it.</summary>
    private Task MayPublishAsync(Guid link) => world.Rights.GrantOnLinkAsync(link, (world["publisher"].Id, "read, share"));

    private Task<PipelinePublication> PublicationAsync(int number) =>
        world.DbAsync(db => db.PipelinePublications.AsNoTracking().SingleAsync(p => p.PipelineProjectId == linkId && p.Number == number));

    private Task<List<ProcessingJob>> QueuedAsync() => world.DbAsync(db => db.ProcessingJobs.AsNoTracking()
        .Where(j => j.Kind == ProcessingJobKinds.GitPublishTag && j.Status == ProcessingJobStatus.Queued).ToListAsync());

    /// <summary>Runs the tag jobs queued now, as their lane would once each is due; not those they queue.</summary>
    private async Task RunTagJobsAsync()
    {
        foreach (var job in await QueuedAsync())
        {
            await QueuedJob.RunAsync(world.Factory.Services, job.Id);
        }
    }

    private async Task<JsonElement> DetailAsync(int number)
    {
        var response = await Owner.GetAsync($"/api/v1/pipeline-projects/{linkId}/publications/{number}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<JsonElement> TagAsync(int number) => (await DetailAsync(number)).GetProperty("tag");

    private Task<HttpResponseMessage> SwitchAsync(HttpClient client, bool on) =>
        client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/draft-settings", new { protectBranch = false, tagPublications = on });

    private async Task<JsonElement> HostedAsync() =>
        (await Owner.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects")).EnumerateArray()
            .Single(p => p.GetProperty("id").GetGuid() == linkId).GetProperty("hosted");
}
