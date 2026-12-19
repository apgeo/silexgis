// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Features.Pipelines;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// Keeping a build, through its routes: keeping an ended one with a note and letting it go again,
/// the kept builds listed apart, at most ten kept per repository, a build that has not ended
/// refused, and who may — a reader of the cave is forbidden and one who may not place it is told
/// there is no such build. Unlinking a repository with kept builds asks first. A full
/// administrator's space limit for one repository, shown on its link and on the administrators'
/// builds page. And the notice a repository's people get as its builds fill that limit: once per
/// crossing, and never to somebody who can no longer see the cave's survey.
/// </summary>
/// <remarks>
/// Builds are rows seeded directly, with invented file names and sizes — keeping a build and the
/// space limits read rows, not the disk — and repositories are links whose address nothing fetches.
/// Nothing here is a real cave.
/// </remarks>
public sealed class PipelineKeptBuildTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private readonly PostgresFixture postgres;
    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-pipekept-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private HttpClient viewer = null!;
    private HttpClient admin = null!;
    private Guid ownerId;
    private Guid viewerId;
    private Guid readerId;
    private long caveTypeId;

    public PipelineKeptBuildTests(PostgresFixture postgres)
    {
        this.postgres = postgres;
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Files:Root"] = filesRoot,
                ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
                ["Pipeline:Enabled"] = "true",
                ["Pipeline:ProjectStoreMaxBytes"] = "1000",
                ["Pipeline:StoreMaxBytes"] = "0",
            },
            services =>
            {
                JobWorkers.RemoveFrom(services);
                foreach (var scheduler in services.Where(s => s.ImplementationType == typeof(PipelineScheduler)).ToList())
                {
                    services.Remove(scheduler);
                }
            });
    }

    public async ValueTask InitializeAsync()
    {
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-kept-own-{suffix}@t.local");
        viewerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"pipe-kept-read-{suffix}@t.local");
        readerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"pipe-kept-other-{suffix}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"pipe-kept-admin-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"pipe-kept-own-{suffix}@t.local");
        viewer = await AuthHelper.BearerClientAsync(factory, $"pipe-kept-read-{suffix}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"pipe-kept-admin-{suffix}@t.local");
        caveTypeId = await WithDbAsync(db => db.CaveTypes.Select(t => t.Id).FirstAsync());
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

    // ---- keeping a build -------------------------------------------------------------------

    [Fact]
    public async Task An_ended_build_is_kept_with_its_note_listed_apart_and_let_go_again()
    {
        var (_, projectId) = await LinkedAsync();
        var older = await SeedRunAsync(projectId, 20, PipelineStatus.Failed);
        var newer = await SeedRunAsync(projectId, 10, PipelineStatus.Succeeded);

        var kept = await KeepAsync(owner, older, "  survey before the invented expedition  ");
        kept.StatusCode.ShouldBe(HttpStatusCode.OK, await kept.Content.ReadAsStringAsync());
        var run = await kept.Content.ReadFromJsonAsync<JsonElement>();
        run.GetProperty("keptAt").ValueKind.ShouldBe(JsonValueKind.String);
        run.GetProperty("keptNote").GetString().ShouldBe("survey before the invented expedition");
        run.GetProperty("canKeep").GetBoolean().ShouldBeTrue();
        var keptAt = run.GetProperty("keptAt").GetDateTimeOffset();
        (await WithDbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.Id == older).Select(r => r.KeptBy).SingleAsync())).ShouldBe(ownerId);

        // The kept builds are listed apart, and the link counts them.
        (await RunIdsAsync(owner, projectId, kept: true)).ShouldBe([older]);
        (await RunIdsAsync(owner, projectId, kept: false)).ShouldBe([newer, older]);
        (await ProjectAsync(owner, projectId)).GetProperty("keptRuns").GetInt32().ShouldBe(1);

        // Kept again, only the note changes; a blank note is none.
        var again = await (await KeepAsync(owner, older, " ")).Content.ReadFromJsonAsync<JsonElement>();
        again.GetProperty("keptNote").ValueKind.ShouldBe(JsonValueKind.Null);
        again.GetProperty("keptAt").GetDateTimeOffset().ShouldBe(keptAt);

        var let = await owner.DeleteAsync($"/api/v1/pipeline-runs/{older}/kept");
        let.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await let.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("keptAt").ValueKind.ShouldBe(JsonValueKind.Null);
        (await RunIdsAsync(owner, projectId, kept: true)).ShouldBeEmpty();
        (await WithDbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.Id == older).Select(r => r.KeptBy).SingleAsync())).ShouldBeNull();
    }

    [Fact]
    public async Task A_build_that_has_not_ended_is_not_kept_and_a_long_or_broken_note_is_refused()
    {
        var (_, projectId) = await LinkedAsync();
        var running = await SeedRunAsync(projectId, 5, PipelineStatus.Running);
        var ended = await SeedRunAsync(projectId, 10, PipelineStatus.Succeeded);

        var refused = await KeepAsync(owner, running, null);
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(refused)).ShouldBe(PipelineRunEndpoints.NotFinishedCode);
        (await GetRunAsync(owner, running)).GetProperty("canKeep").GetBoolean().ShouldBeFalse();

        (await KeepAsync(owner, ended, new string('n', 301))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await KeepAsync(owner, ended, "two\nlines")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await RunIdsAsync(owner, projectId, kept: true)).ShouldBeEmpty();
    }

    [Fact]
    public async Task At_most_ten_builds_of_a_repository_are_kept_at_once()
    {
        var (_, projectId) = await LinkedAsync();
        var runs = new List<Guid>();
        for (var i = 0; i < PipelineRunEndpoints.MaxKeptRuns + 1; i++)
        {
            runs.Add(await SeedRunAsync(projectId, 100 - i, PipelineStatus.Succeeded));
        }

        foreach (var run in runs[..PipelineRunEndpoints.MaxKeptRuns])
        {
            (await KeepAsync(owner, run, null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var eleventh = await KeepAsync(owner, runs[^1], null);
        eleventh.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await eleventh.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe(PipelineRunEndpoints.KeepLimitCode);
        problem.GetProperty("limit").GetInt32().ShouldBe(PipelineRunEndpoints.MaxKeptRuns);

        // A build kept already may have its note changed at the limit; one let go makes room.
        (await KeepAsync(owner, runs[0], "a new note")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.DeleteAsync($"/api/v1/pipeline-runs/{runs[0]}/kept")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await KeepAsync(owner, runs[^1], null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ProjectAsync(owner, projectId)).GetProperty("keptRuns").GetInt32().ShouldBe(PipelineRunEndpoints.MaxKeptRuns);
    }

    [Fact]
    public async Task A_reader_of_the_cave_may_not_keep_a_build_and_one_who_may_not_place_it_is_told_there_is_no_such_build()
    {
        var (_, projectId) = await LinkedAsync();
        var run = await SeedRunAsync(projectId, 10, PipelineStatus.Succeeded);

        (await GetRunAsync(viewer, run)).GetProperty("canKeep").GetBoolean().ShouldBeFalse();
        foreach (var response in new[] { await KeepAsync(viewer, run, null), await viewer.DeleteAsync($"/api/v1/pipeline-runs/{run}/kept") })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        var (_, hiddenProject) = await LinkedAsync(locationProtected: true);
        var hidden = await SeedRunAsync(hiddenProject, 10, PipelineStatus.Succeeded);
        foreach (var response in new[] { await KeepAsync(viewer, hidden, null), await viewer.DeleteAsync($"/api/v1/pipeline-runs/{hidden}/kept") })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await CodeAsync(response)).ShouldBe("pipeline_run.not_found");
        }

        using var anonymous = factory.CreateClient();
        (await anonymous.PutAsJsonAsync($"/api/v1/pipeline-runs/{run}/kept", new { note = (string?)null })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.DeleteAsync($"/api/v1/pipeline-runs/{run}/kept")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await RunIdsAsync(owner, projectId, kept: true)).ShouldBeEmpty();
        (await WithDbAsync(db => db.PipelineRuns.CountAsync(r => r.Id == hidden && r.KeptAt != null))).ShouldBe(0);
    }

    [Fact]
    public async Task Unlinking_a_repository_with_kept_builds_says_how_many_and_goes_ahead_only_when_told_to()
    {
        var (_, projectId) = await LinkedAsync();
        var runs = new[] { await SeedRunAsync(projectId, 30, PipelineStatus.Succeeded), await SeedRunAsync(projectId, 20, PipelineStatus.Failed) };
        foreach (var run in runs)
        {
            (await KeepAsync(owner, run, null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var asked = await owner.DeleteAsync($"/api/v1/pipeline-projects/{projectId}");
        asked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await asked.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe(PipelineEndpoints.KeptBuildsCode);
        problem.GetProperty("count").GetInt32().ShouldBe(2);
        (await WithDbAsync(db => db.PipelineProjects.CountAsync(p => p.Id == projectId))).ShouldBe(1);

        (await owner.DeleteAsync($"/api/v1/pipeline-projects/{projectId}?deleteKept=true")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await WithDbAsync(db => db.PipelineProjects.CountAsync(p => p.Id == projectId))).ShouldBe(0);

        // A repository with no kept build is unlinked at once, as before.
        var (_, plain) = await LinkedAsync();
        await SeedRunAsync(plain, 10, PipelineStatus.Succeeded);
        (await owner.DeleteAsync($"/api/v1/pipeline-projects/{plain}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_build_kept_while_unlinking_waits_for_the_store_is_asked_about_and_not_deleted_unasked()
    {
        var (_, projectId) = await LinkedAsync();
        var run = await SeedRunAsync(projectId, 30, PipelineStatus.Succeeded);

        // A keep holds the store's lock and has kept the build, not yet committed: the unlinking
        // comes now, and must count that build once the keep is through rather than before it.
        await using var keeperScope = factory.Services.CreateAsyncScope();
        var keeper = keeperScope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using (var keeping = await keeper.Database.BeginTransactionAsync())
        {
            await PipelineStoreSql.LockAsync(keeper, CancellationToken.None);
            await keeper.PipelineRuns.Where(r => r.Id == run).ExecuteUpdateAsync(u => u.SetProperty(r => r.KeptAt, DateTimeOffset.UtcNow));
            var unlinking = owner.DeleteAsync($"/api/v1/pipeline-projects/{projectId}");
            await UntilWaitingForALockAsync();
            await keeping.CommitAsync();

            var answer = await unlinking.WaitAsync(TimeSpan.FromSeconds(30));
            answer.StatusCode.ShouldBe(HttpStatusCode.Conflict, "the build kept meanwhile was deleted without the question");
            (await CodeAsync(answer)).ShouldBe(PipelineEndpoints.KeptBuildsCode);
        }

        (await WithDbAsync(db => db.PipelineRuns.CountAsync(r => r.Id == run && r.KeptAt != null))).ShouldBe(1);
    }

    [Fact]
    public async Task A_build_kept_while_the_count_clean_up_waits_for_its_row_is_spared()
    {
        var (_, projectId) = await LinkedAsync();
        var old = await SeedRunAsync(projectId, 30, PipelineStatus.Succeeded);
        var newest = await SeedRunAsync(projectId, 20, PipelineStatus.Succeeded);

        // Kept, not yet committed: the clean-up's snapshot sees the build unkept and beyond the one
        // kept by count, and waits for its row. No store lock is taken by either side here — the
        // statement alone must spare it.
        await using var keeperScope = factory.Services.CreateAsyncScope();
        var keeper = keeperScope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using (var keeping = await keeper.Database.BeginTransactionAsync())
        {
            await keeper.PipelineRuns.Where(r => r.Id == old).ExecuteUpdateAsync(u => u.SetProperty(r => r.KeptAt, DateTimeOffset.UtcNow));
            var cleaning = WithDbAsync(db => PipelineRunsSql.DeleteRunsBeyondAsync(db, keep: 1, CancellationToken.None));
            await UntilWaitingForALockAsync();
            await keeping.CommitAsync();
            // The clean-up runs over every repository, and other tests of this class leave builds of
            // their own beyond the count: what it deleted is told by the rows, not by its total.
            await cleaning.WaitAsync(TimeSpan.FromSeconds(30));
        }

        (await WithDbAsync(db => db.PipelineRuns.CountAsync(r => r.Id == old || r.Id == newest))).ShouldBe(2, "the build kept meanwhile was deleted");
    }

    // ---- one repository's own limit ---------------------------------------------------------

    [Fact]
    public async Task A_full_administrator_gives_one_repository_its_own_limit_shown_on_its_link_and_the_builds_page()
    {
        var (_, projectId) = await LinkedAsync();
        await SeedRunAsync(projectId, 10, PipelineStatus.Succeeded, 400);

        var link = await ProjectAsync(owner, projectId);
        link.GetProperty("storeMaxBytes").ValueKind.ShouldBe(JsonValueKind.Null);
        link.GetProperty("storeLimitBytes").GetInt64().ShouldBe(1000);
        link.GetProperty("storeBytes").GetInt64().ShouldBe(400);
        link.GetProperty("canSetStoreLimit").GetBoolean().ShouldBeFalse();
        link.GetProperty("maxKeptRuns").GetInt32().ShouldBe(PipelineRunEndpoints.MaxKeptRuns);

        const long Limit = 20L * 1024 * 1024 * 1024;
        var route = $"/api/v1/admin/pipelines/projects/{projectId}/store-limit";
        (await owner.PutAsJsonAsync(route, new { storeMaxBytes = Limit })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.PutAsJsonAsync(route, new { storeMaxBytes = 0L })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PutAsJsonAsync($"/api/v1/admin/pipelines/projects/{Guid.NewGuid()}/store-limit", new { storeMaxBytes = Limit }))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await admin.PutAsJsonAsync(route, new { storeMaxBytes = Limit })).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        link = await ProjectAsync(owner, projectId);
        link.GetProperty("storeMaxBytes").GetInt64().ShouldBe(Limit);
        link.GetProperty("storeLimitBytes").GetInt64().ShouldBe(Limit);
        (await ProjectAsync(admin, projectId)).GetProperty("canSetStoreLimit").GetBoolean().ShouldBeTrue();

        var builds = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/pipelines/builds");
        var row = builds.GetProperty("largest").EnumerateArray().Single(p => p.GetProperty("projectId").GetGuid() == projectId);
        row.GetProperty("storeMaxBytes").GetInt64().ShouldBe(Limit);
        row.GetProperty("storeLimitBytes").GetInt64().ShouldBe(Limit);
        row.GetProperty("keptRuns").GetInt32().ShouldBe(0);

        (await admin.PutAsJsonAsync(route, new { storeMaxBytes = (long?)null })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ProjectAsync(owner, projectId)).GetProperty("storeLimitBytes").GetInt64().ShouldBe(1000);
    }

    // ---- the repository's notice -------------------------------------------------------------

    [Fact]
    public async Task A_repositorys_people_are_told_once_per_crossing_of_its_limit_and_not_once_they_cannot_see_the_survey()
    {
        // The cave is the owner's; the link was made by the viewer, who owns it and may see the
        // cave and not change it; a third account, a reader too, once asked for a build.
        var (caveId, projectId) = await LinkedAsync(linkedBy: viewerId);
        var first = await SeedRunAsync(projectId, 50, PipelineStatus.Succeeded, 800, requestedBy: readerId);

        async Task<(int LinkOwner, int CaveOwner, int Reader)> PassAsync()
        {
            await WithScopeAsync(sp => sp.GetRequiredService<PipelineProjectStoreAlerts>().CheckAsync());
            return (
                (await ToldAsync(viewerId)).Count,
                (await ToldAsync(ownerId)).Count,
                (await ToldAsync(readerId)).Count);
        }

        (await PassAsync()).ShouldBe((0, 0, 0), "three quarters is not told to a repository's people");

        var second = await SeedRunAsync(projectId, 40, PipelineStatus.Succeeded, 100);
        (await PassAsync()).ShouldBe((1, 0, 0), "the warning: the link's owner, not the cave's owner who may not manage it, nor a reader who asked for a build");
        var notice = (await ToldAsync(viewerId)).Single();
        notice.TargetKind.ShouldBe(NotificationTargetKind.PlacedCave);
        notice.TargetId.ShouldBe(caveId);
        notice.Category.ShouldBe(NotificationCategory.JobCompleted);
        var placeholders = JsonSerializer.Deserialize<Dictionary<string, string>>(notice.Placeholders, JsonSerializerOptions.Web)!;
        placeholders["percent"].ShouldBe("90");
        placeholders["url"].ShouldBe($"/caves/{caveId}");
        (await PassAsync()).ShouldBe((1, 0, 0), "still at the warning: nothing new");

        await SeedRunAsync(projectId, 30, PipelineStatus.Succeeded, 100);
        (await PassAsync()).ShouldBe((2, 0, 0), "full is a crossing of its own");

        await WithDbAsync(db => db.PipelineRuns.Where(r => r.Id == first || r.Id == second).ExecuteDeleteAsync());
        (await PassAsync()).ShouldBe((2, 0, 0), "a fall back is remembered, not told");

        // The cave becomes its owner's alone: the link's owner can no longer see its survey, and
        // the next crossing is recorded and told to nobody.
        await WithDbAsync(db => db.Features.Where(f => f.Id == caveId).ExecuteUpdateAsync(u => u.SetProperty(f => f.Visibility, Visibility.Private)));
        await SeedRunAsync(projectId, 20, PipelineStatus.Succeeded, 850);
        (await PassAsync()).ShouldBe((2, 0, 0));
        (await WithDbAsync(db => db.PipelineProjectStoreStates.AsNoTracking().Where(s => s.PipelineProjectId == projectId).Select(s => s.Level).SingleAsync()))
            .ShouldBe(Domain.Storage.StorageLevel.Warning);
    }

    [Fact]
    public async Task A_repository_living_at_its_limit_is_told_it_is_full_once_until_it_has_clearly_come_down()
    {
        var (_, projectId) = await LinkedAsync();
        var a = await SeedRunAsync(projectId, 90, PipelineStatus.Succeeded, 500);
        var b = await SeedRunAsync(projectId, 80, PipelineStatus.Succeeded, 480);
        var newest = await SeedRunAsync(projectId, 70, PipelineStatus.Succeeded, 40);

        async Task<int> PassAsync()
        {
            await WithScopeAsync(sp => sp.GetRequiredService<PipelineProjectStoreAlerts>().CheckAsync());
            return (await ToldAsync(ownerId)).Count;
        }

        (await PassAsync()).ShouldBe(1, "full");

        // Room made down to the limit — 98 % — and the next build past it again, day after day.
        for (var day = 0; day < 3; day++)
        {
            await WithDbAsync(db => db.PipelineRuns.Where(r => r.Id == newest).ExecuteDeleteAsync());
            (await PassAsync()).ShouldBe(1);
            newest = await SeedRunAsync(projectId, 60 - day, PipelineStatus.Succeeded, 40);
            (await PassAsync()).ShouldBe(1, $"a repository living at its limit was told it is full again on day {day + 1}");
        }

        // Clearly come down — half of it — and full again is a crossing of its own.
        await WithDbAsync(db => db.PipelineRuns.Where(r => r.Id == b || r.Id == newest).ExecuteDeleteAsync());
        (await PassAsync()).ShouldBe(1);
        await SeedRunAsync(projectId, 10, PipelineStatus.Succeeded, 520);
        (await PassAsync()).ShouldBe(2);
        (await WithDbAsync(db => db.PipelineRuns.CountAsync(r => r.Id == a))).ShouldBe(1);
    }

    [Fact]
    public async Task A_deleted_caves_repository_keeps_its_builds_is_named_so_to_administrators_and_records_no_crossing()
    {
        var (caveId, projectId) = await LinkedAsync();
        var run = await SeedRunAsync(projectId, 10, PipelineStatus.Succeeded, 1000);
        await WithDbAsync(db => db.Features.IgnoreQueryFilters().Where(f => f.Id == caveId)
            .ExecuteUpdateAsync(u => u.SetProperty(f => f.DeletedAt, DateTimeOffset.UtcNow)));

        await WithScopeAsync(sp => sp.GetRequiredService<PipelineProjectStoreAlerts>().CheckAsync());
        (await ToldAsync(ownerId)).ShouldBeEmpty();
        (await WithDbAsync(db => db.PipelineProjectStoreStates.CountAsync(s => s.PipelineProjectId == projectId)))
            .ShouldBe(0, "a crossing was recorded for a deleted cave's repository");

        var builds = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/pipelines/builds");
        var recent = builds.GetProperty("recent").EnumerateArray().Single(b => b.GetProperty("runId").GetGuid() == run);
        recent.GetProperty("caveDeleted").GetBoolean().ShouldBeTrue();
        recent.GetProperty("caveId").GetGuid().ShouldBe(caveId);
        builds.GetProperty("largest").EnumerateArray().Single(p => p.GetProperty("projectId").GetGuid() == projectId)
            .GetProperty("caveDeleted").GetBoolean().ShouldBeTrue();
        (await WithDbAsync(db => db.PipelineRuns.CountAsync(r => r.Id == run))).ShouldBe(1, "the deleted cave's build went");

        // Restored, the cave's repository is measured again, and its crossing told then.
        await WithDbAsync(db => db.Features.IgnoreQueryFilters().Where(f => f.Id == caveId)
            .ExecuteUpdateAsync(u => u.SetProperty(f => f.DeletedAt, (DateTimeOffset?)null)));
        await WithScopeAsync(sp => sp.GetRequiredService<PipelineProjectStoreAlerts>().CheckAsync());
        (await ToldAsync(ownerId)).ShouldHaveSingleItem();
        (await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/pipelines/builds")).GetProperty("recent").EnumerateArray()
            .Single(b => b.GetProperty("runId").GetGuid() == run).GetProperty("caveDeleted").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_limit_set_on_the_link_is_the_one_its_notice_measures_against()
    {
        var (_, projectId) = await LinkedAsync();
        await SeedRunAsync(projectId, 10, PipelineStatus.Succeeded, 950);
        await WithDbAsync(db => db.PipelineProjects.Where(p => p.Id == projectId).ExecuteUpdateAsync(u => u.SetProperty(p => p.StoreMaxBytes, 100_000L)));

        await WithScopeAsync(sp => sp.GetRequiredService<PipelineProjectStoreAlerts>().CheckAsync());
        (await ToldAsync(ownerId)).ShouldBeEmpty("under a hundred kilobytes of its own, it is nowhere near full");
    }

    // ---- helpers -----------------------------------------------------------------------------

    /// <summary>
    /// A cave of the owner's and a repository linked to it, by <paramref name="linkedBy"/> or the
    /// owner, who then owns the link; seen, as a link takes from such a cave, by every signed-in account.
    /// </summary>
    private async Task<(Guid CaveId, Guid ProjectId)> LinkedAsync(bool locationProtected = false, Guid? linkedBy = null)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Kept Cave {Guid.NewGuid():N}"[..25],
            caveTypeId,
            visibility = "authenticated",
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var caveId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var projectId = await WithDbAsync(async db =>
        {
            var project = new PipelineProject
            {
                CaveFeatureId = caveId,
                Name = $"invented-{tag}",
                RepositoryUrl = $"https://git.invalid/kept-{tag}.git",
                Branch = "main",
                Watching = false,
                CreatedBy = linkedBy ?? ownerId,
                OwnerUserId = linkedBy ?? ownerId,
                Visibility = Visibility.Authenticated,
            };
            db.PipelineProjects.Add(project);
            await db.SaveChangesAsync();
            return project.Id;
        });
        return (caveId, projectId);
    }

    /// <summary>A build as its rows would stand, made <paramref name="minutesAgo"/> minutes ago, naming one invented stored file of <paramref name="bytes"/>.</summary>
    private Task<Guid> SeedRunAsync(Guid projectId, int minutesAgo, PipelineStatus status, long bytes = 0, Guid? requestedBy = null) =>
        WithDbAsync(async db =>
        {
            var ended = PipelineStates.IsTerminal(status);
            var run = new PipelineRun
            {
                PipelineProjectId = projectId,
                Trigger = PipelineTrigger.Manual,
                Ref = "refs/heads/main",
                CommitSha = Commit,
                Status = status,
                RequestedBy = requestedBy,
                FinishedAt = ended ? DateTimeOffset.UtcNow : null,
            };
            db.PipelineRuns.Add(run);
            var step = new PipelineStepRun
            {
                PipelineRunId = run.Id,
                StepId = "fetch",
                StepType = PipelineSteps.GitFetch,
                Status = ended ? PipelineStatus.Succeeded : PipelineStatus.Running,
            };
            db.PipelineStepRuns.Add(step);
            if (bytes > 0)
            {
                db.PipelineArtefacts.Add(new PipelineArtefact
                {
                    PipelineRunId = run.Id,
                    PipelineStepRunId = step.Id,
                    Port = "source",
                    Kind = ArtefactKinds.GitSnapshot,
                    Path = "file-0",
                    Sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"kept-{run.Id}"))),
                    SizeBytes = bytes,
                });
            }

            await db.SaveChangesAsync();
            var at = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo);
            await db.PipelineRuns.Where(r => r.Id == run.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, at));
            return run.Id;
        });

    /// <summary>Until a session of this test's database waits for a lock another one holds.</summary>
    private async Task UntilWaitingForALockAsync()
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (await WithDbAsync(db => db.Database.SqlQueryRaw<int>(
                   "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'")
                   .SingleAsync()) == 0)
        {
            DateTime.UtcNow.ShouldBeLessThan(until, "nothing ever waited for the lock");
            await Task.Delay(50);
        }
    }

    private static Task<HttpResponseMessage> KeepAsync(HttpClient client, Guid runId, string? note) =>
        client.PutAsJsonAsync($"/api/v1/pipeline-runs/{runId}/kept", new { note });

    private static async Task<JsonElement> GetRunAsync(HttpClient client, Guid runId)
    {
        var response = await client.GetAsync($"/api/v1/pipeline-runs/{runId}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<List<Guid>> RunIdsAsync(HttpClient client, Guid projectId, bool kept)
    {
        var answer = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/pipeline-projects/{projectId}/runs?kept={kept.ToString(CultureInfo.InvariantCulture).ToLowerInvariant()}");
        return [.. answer.EnumerateArray().Select(r => r.GetProperty("id").GetGuid())];
    }

    private async Task<JsonElement> ProjectAsync(HttpClient client, Guid projectId)
    {
        var caveId = await WithDbAsync(db => db.PipelineProjects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.CaveFeatureId).SingleAsync());
        var answer = await client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects");
        return answer.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == projectId);
    }

    private Task<List<Notification>> ToldAsync(Guid userId) =>
        WithDbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.RecipientUserId == userId && n.TemplateKey == MessageTemplateCatalog.NotifyPipelineProjectStore)
            .OrderBy(n => n.Id)
            .ToListAsync());

    private async Task<T> WithDbAsync<T>(Func<SilexGisDbContext, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    private async Task WithScopeAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await work(scope.ServiceProvider);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var code) ? code.GetString() : null;
}
