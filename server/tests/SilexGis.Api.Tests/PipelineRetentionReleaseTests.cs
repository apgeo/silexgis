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
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// The builds of a held release — Live for some target, or the release a live slot last took its file
/// from — are dropped by none of the statements that drop builds: not by the count kept, not for space,
/// not by a delete that names them. A release a later build reused keeps its files when the build
/// that recorded it goes; one none of whose builds is left answers that its files are gone.
/// </summary>
/// <remarks>
/// Releases, publications, slots and builds are written straight into the tables, each file a few
/// invented bytes put into the build store; the link keeps one build by count and has one byte of
/// room, so every build that may go, goes.
/// </remarks>
public sealed class PipelineRetentionReleaseTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-retainrelease-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private Guid ownerId;
    private long caveTypeId;

    public PipelineRetentionReleaseTests(PostgresFixture postgres)
    {
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Files:Root"] = filesRoot,
                ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
                ["Pipeline:Enabled"] = "true",
                ["Pipeline:AllowLocalRepositories"] = "true",
                ["Pipeline:KeepRuns"] = "1",
                ["Pipeline:KeepNewestRuns"] = "1",
                ["Pipeline:ProjectStoreMaxBytes"] = "1",
                ["Pipeline:StoreMaxBytes"] = "0",
            },
            JobWorkers.RemoveFrom);
    }

    public async ValueTask InitializeAsync()
    {
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-retain-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"pipe-retain-{suffix}@t.local");
        await using var scope = factory.Services.CreateAsyncScope();
        caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        UntrustedFiles.DeleteTree(filesRoot);
    }

    [Fact]
    public async Task The_sweeps_statement_spares_every_build_of_a_held_release_and_drops_the_rest()
    {
        var (projectId, caveId) = await LinkAsync();
        var world = await HeldWorldAsync(projectId, caveId);

        await WithDbAsync(db => PipelineRunsSql.DeleteRunsBeyondAsync(db, 0, CancellationToken.None));

        (await RunsOfAsync(projectId)).ShouldBe([world.Live, world.Slot], ignoreOrder: true);
    }

    [Fact]
    public async Task The_deletes_statement_leaves_a_build_of_a_held_release_it_is_named_and_the_offer_leaves_it_out()
    {
        var (projectId, caveId) = await LinkAsync();
        var world = await HeldWorldAsync(projectId, caveId);
        var every = await RunsOfAsync(projectId);

        // What may go is offered without them, oldest first…
        var offered = await WithDbAsync(db => PipelineStoreSql.DroppableRunsAsync(db, projectId, 0, 100, CancellationToken.None));
        offered.ShouldBe([world.Superseded, world.RetiredSlot, world.Unpublished]);

        // …and named all the same, the delete leaves them: a release can be published between the
        // offer and the delete.
        var deleted = await WithDbAsync(db => PipelineStoreSql.DeleteRunsAsync(db, every, CancellationToken.None));

        deleted.ShouldBe(3);
        (await RunsOfAsync(projectId)).ShouldBe([world.Live, world.Slot], ignoreOrder: true);
    }

    [Fact]
    public async Task A_release_a_share_is_fixed_to_is_held_by_every_statement_until_the_share_is_withdrawn_or_ended()
    {
        var (projectId, caveId) = await LinkAsync();
        var release = await ReleaseAsync(projectId, caveId, "fixed");
        var build = await WithDbAsync(db => ReleaseBuildTestData.BuildOfAsync(db, release, createdAt: DateTimeOffset.UtcNow.AddHours(-5)));
        var publication = await WithDbAsync(db => PublishingTestData.PublicationAsync(db, release, ownerId));
        var newer = await ReleaseAsync(projectId, caveId, "newer");
        await WithDbAsync(db => ReleaseBuildTestData.BuildOfAsync(db, newer, createdAt: DateTimeOffset.UtcNow.AddHours(-1)));
        await WithDbAsync(db => PublishingTestData.PublicationAsync(db, newer, ownerId));
        async Task<bool> OfferedAsync(int days = 0) =>
            (await WithDbAsync(db => PipelineStoreSql.DroppableRunsAsync(db, projectId, 0, 100, CancellationToken.None, days))).Contains(build.Id);
        (await OfferedAsync()).ShouldBeTrue("superseded, and nothing holds it");

        // One that follows the newest holds nothing; the same share fixed to the version does.
        var (following, _) = await WithDbAsync(db => DataOutTestData.ShareAsync(db, publication, ownerId, [("main", "plan")]));
        (await OfferedAsync()).ShouldBeTrue();
        var before = await WithDbAsync(db => PipelineStoreSql.DroppableAsync(db, 0, CancellationToken.None));
        var (share, _) = await WithDbAsync(db => DataOutTestData.ShareAsync(db, publication, ownerId, [("main", "plan")], pinned: true));
        (await OfferedAsync()).ShouldBeFalse("not opened yet, and it may be");
        (await WithDbAsync(db => PipelineStoreSql.DroppableAsync(db, 0, CancellationToken.None))).Runs
            .ShouldBe(before.Runs - 1, "the storage report counts every link's");
        (await WithDbAsync(db => PipelineStoreSql.DeleteRunsAsync(db, [build.Id], CancellationToken.None))).ShouldBe(0);
        await RetentionAsync();
        (await RunsOfAsync(projectId)).ShouldContain(build.Id, "the daily clean-up, by count and for space");

        // Withdrawn, past its end date, or older than the longest life a server allows: let go.
        async Task SetAsync(DateTimeOffset? revoked, DateTimeOffset? ends, DateTimeOffset made) => await WithDbAsync(db => db.PipelineShares
            .Where(s => s.Id == share.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, revoked).SetProperty(x => x.ExpiresAt, ends).SetProperty(x => x.CreatedAt, made)));
        var now = DateTimeOffset.UtcNow;
        await SetAsync(now, null, now);
        (await OfferedAsync()).ShouldBeTrue("withdrawn");
        await SetAsync(null, now.AddMinutes(-1), now);
        (await OfferedAsync()).ShouldBeTrue("ended");
        await SetAsync(null, now.AddDays(1), now.AddDays(-10));
        (await OfferedAsync(days: 11)).ShouldBeFalse();
        (await OfferedAsync(days: 9)).ShouldBeTrue("older than any share may be here");
        await SetAsync(now, null, now);
        await RetentionAsync();
        (await RunsOfAsync(projectId)).ShouldNotContain(build.Id);
        following.Id.ShouldNotBe(share.Id);
    }

    [Fact]
    public async Task A_release_a_later_build_reused_still_has_its_files_once_the_build_that_recorded_it_is_dropped()
    {
        var (projectId, caveId) = await LinkAsync();
        var release = await ReleaseAsync(projectId, caveId, "reused");
        var recording = await WithDbAsync(db => ReleaseBuildTestData.BuildOfAsync(db, release, createdAt: DateTimeOffset.UtcNow.AddHours(-3)));
        var reusing = await WithDbAsync(db => ReleaseBuildTestData.BuildOfAsync(db, release, recorded: false, createdAt: DateTimeOffset.UtcNow.AddHours(-1)));
        AgeEveryBlob(TimeSpan.FromDays(2));

        await RetentionAsync();

        (await RunsOfAsync(projectId)).ShouldBe([reusing.Id]);
        recording.Id.ShouldNotBe(reusing.Id);
        var summary = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{projectId}/releases/{release.Number}");
        summary.GetProperty("summary").GetProperty("filesAvailable").GetBoolean().ShouldBeTrue();
        summary.GetProperty("summary").GetProperty("runId").ValueKind.ShouldBe(JsonValueKind.Null);
        var file = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/releases/{release.Number}/outputs/plan");
        file.StatusCode.ShouldBe(HttpStatusCode.OK, await file.Content.ReadAsStringAsync());
        (await file.Content.ReadAsStringAsync()).ShouldBe("reused main plan");
    }

    [Fact]
    public async Task A_release_none_of_whose_builds_is_left_answers_that_its_files_are_gone()
    {
        var (projectId, caveId) = await LinkAsync();
        var old = await ReleaseAsync(projectId, caveId, "old");
        await WithDbAsync(db => ReleaseBuildTestData.BuildOfAsync(db, old, createdAt: DateTimeOffset.UtcNow.AddHours(-3)));
        var newer = await ReleaseAsync(projectId, caveId, "newer");
        await WithDbAsync(db => ReleaseBuildTestData.BuildOfAsync(db, newer, createdAt: DateTimeOffset.UtcNow.AddHours(-1)));
        AgeEveryBlob(TimeSpan.FromDays(2));

        await RetentionAsync();

        var file = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/releases/{old.Number}/outputs/plan");
        file.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await file.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe(PublishCodes.ReleaseFilesGone);
        var listed = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{projectId}/releases");
        var byNumber = listed.GetProperty("items").EnumerateArray().ToDictionary(r => r.GetProperty("number").GetInt32());
        byNumber[old.Number].GetProperty("filesAvailable").GetBoolean().ShouldBeFalse();
        byNumber[newer.Number].GetProperty("filesAvailable").GetBoolean().ShouldBeTrue();

        // Its record stands: what it was, and that its files cannot be had.
        var record = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/releases/{old.Number}");
        record.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_link_whose_only_builds_left_are_its_newest_and_its_published_releases_is_full_and_the_message_names_them()
    {
        var (projectId, caveId) = await LinkAsync();
        var published = await ReleaseAsync(projectId, caveId, "published");
        var publishedBuild = await WithDbAsync(db => ReleaseBuildTestData.BuildOfAsync(db, published, createdAt: DateTimeOffset.UtcNow.AddHours(-3)));
        await WithDbAsync(db => PublishingTestData.PublicationAsync(db, published, ownerId));
        var newest = await ReleaseAsync(projectId, caveId, "newest");
        var newestBuild = await WithDbAsync(db => ReleaseBuildTestData.BuildOfAsync(db, newest, createdAt: DateTimeOffset.UtcNow.AddHours(-1)));

        var room = await WithScopeAsync(sp => sp.GetRequiredService<PipelineStoreCaps>()
            .MakeRoomAsync(sp.GetRequiredService<SilexGisDbContext>(), projectId, CancellationToken.None));

        room.ShouldBe(StoreRoom.ProjectFull);
        (await RunsOfAsync(projectId)).ShouldBe([publishedBuild.Id, newestBuild.Id], ignoreOrder: true);
        PipelineFailureSentences.For(PipelineFailureSentences.ProjectStoreFull).ShouldContain("published releases");
    }

    [Fact]
    public async Task A_build_offered_to_drop_that_the_delete_refuses_ends_the_making_of_room_instead_of_asking_for_ever()
    {
        var (projectId, caveId) = await LinkAsync();
        var old = await ReleaseAsync(projectId, caveId, "old");
        var oldBuild = await WithDbAsync(db => ReleaseBuildTestData.BuildOfAsync(db, old, createdAt: DateTimeOffset.UtcNow.AddHours(-3)));
        var newest = await ReleaseAsync(projectId, caveId, "newest");
        var newestBuild = await WithDbAsync(db => ReleaseBuildTestData.BuildOfAsync(db, newest, createdAt: DateTimeOffset.UtcNow.AddHours(-1)));

        // The offer and the delete share one predicate, so only something outside them can make the
        // delete refuse what the offer lists: here a trigger that keeps the old build's row.
        var trigger = $"keep_{suffix}";
        var create = $"""
            CREATE FUNCTION {trigger}() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF OLD.id = '{oldBuild.Id}'::uuid THEN RETURN NULL; END IF;
                RETURN OLD;
            END $$;
            CREATE TRIGGER {trigger} BEFORE DELETE ON pipeline_runs FOR EACH ROW EXECUTE FUNCTION {trigger}();
            """;
        var drop = $"DROP TRIGGER {trigger} ON pipeline_runs; DROP FUNCTION {trigger}();";
        await WithDbAsync(db => db.Database.ExecuteSqlRawAsync(create));
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var room = await WithScopeAsync(sp => sp.GetRequiredService<PipelineStoreCaps>()
                .MakeRoomAsync(sp.GetRequiredService<SilexGisDbContext>(), projectId, stop.Token));

            room.ShouldBe(StoreRoom.ProjectFull);
            (await RunsOfAsync(projectId)).ShouldBe([oldBuild.Id, newestBuild.Id], ignoreOrder: true);
        }
        finally
        {
            await WithDbAsync(db => db.Database.ExecuteSqlRawAsync(drop));
        }
    }

    /// <summary>The builds of five releases of one link, one each, oldest first, and which of them is held.</summary>
    private sealed record HeldWorld(Guid Superseded, Guid Live, Guid Slot, Guid RetiredSlot, Guid Unpublished);

    /// <summary>
    /// Five releases, each with the build that recorded it: one published and then superseded for its
    /// only target; one Live; one a live slot last took a file from; one only a retired slot names; one
    /// never published. The second and third are held.
    /// </summary>
    private async Task<HeldWorld> HeldWorldAsync(Guid projectId, Guid caveId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>();
        var start = DateTimeOffset.UtcNow.AddHours(-10);
        var builds = new List<Guid>();
        var releases = new List<PipelineRelease>();
        foreach (var word in new[] { "superseded", "live", "slot", "retired", "unpublished" })
        {
            var release = await PublishingTestData.ReleaseAsync(db, store, projectId, Outputs(word), coveredCaves: [caveId]);
            builds.Add((await ReleaseBuildTestData.BuildOfAsync(db, release, createdAt: start.AddHours(releases.Count))).Id);
            releases.Add(release);
        }

        await PublishingTestData.PublicationAsync(db, releases[0], ownerId);
        var live = await PublishingTestData.PublicationAsync(db, releases[1], ownerId);
        await PublishingTestData.SlotAsync(db, projectId, caveId, "main", "plan", PipelineSlotRole.Document, null, releases[2], live);
        var retired = await PublishingTestData.SlotAsync(db, projectId, caveId, "main", "model", PipelineSlotRole.Model, null, releases[3], live);
        await db.PipelineSlots.Where(s => s.Id == retired.Id).ExecuteUpdateAsync(x => x.SetProperty(s => s.RetiredAt, DateTimeOffset.UtcNow));
        return new HeldWorld(builds[0], builds[1], builds[2], builds[3], builds[4]);
    }

    private static List<MadeUpOutput> Outputs(string word) =>
    [
        new("main", "plan", "document", Encoding.UTF8.GetBytes($"{word} main plan"), "plan.pdf"),
        new("main", "model", "model", Encoding.UTF8.GetBytes($"{word} main model"), "cave.lox"),
    ];

    private async Task<PipelineRelease> ReleaseAsync(Guid projectId, Guid caveId, string word)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await PublishingTestData.ReleaseAsync(
            scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(),
            scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(),
            projectId,
            Outputs(word),
            coveredCaves: [caveId]);
    }

    /// <summary>Makes every stored file older than either clean-up's grace, so a file nothing names goes.</summary>
    private void AgeEveryBlob(TimeSpan age)
    {
        var store = factory.Services.GetRequiredService<PipelineArtefactStore>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(store.Root, "sha256"), "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow - age);
        }
    }

    /// <summary>The daily clean-up, as its job runs it: the count kept, the space limits, then the files nothing names.</summary>
    private Task RetentionAsync() =>
        WithScopeAsync(async sp =>
        {
            var handler = sp.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.PipelineRetention);
            await handler.ExecuteAsync(new ProcessingJob { Kind = ProcessingJobKinds.PipelineRetention, Payload = "{}" }, CancellationToken.None);
            return 0;
        });

    private async Task<List<Guid>> RunsOfAsync(Guid projectId) =>
        await WithDbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.PipelineProjectId == projectId).Select(r => r.Id).ToListAsync());

    private async Task<T> WithDbAsync<T>(Func<SilexGisDbContext, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    private async Task<T> WithScopeAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private async Task<(Guid ProjectId, Guid CaveId)> LinkAsync()
    {
        var cave = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Pipeline Cave {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility = "authenticated",
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        cave.StatusCode.ShouldBe(HttpStatusCode.Created, await cave.Content.ReadAsStringAsync());
        var caveId = (await cave.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("main.thconfig", "encoding utf-8\n"));
        var link = await owner.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", new
        {
            name = "Invented repository",
            repositoryUrl = repository.Url,
            branch = "main",
            username = (string?)null,
            token = (string?)null,
            clearToken = false,
            definition = DefaultSettings.Document("main.thconfig"),
            watching = false,
        });
        link.StatusCode.ShouldBe(HttpStatusCode.Created, await link.Content.ReadAsStringAsync());
        return ((await link.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid(), caveId);
    }
}
