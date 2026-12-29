// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;

namespace SilexGis.Api.Tests;

/// <summary>
/// The figures of repository builds over time: what the database counts for a day, a week and a
/// machine, who may read the installation's and a repository's, and what neither answer names.
/// </summary>
/// <remarks>Every build here is a row written by the test, with times and figures a person can add up.</remarks>
public sealed class PipelineChartTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Installation = "/api/v1/admin/pipelines/charts";

    private PipelineRightsWorld world = null!;

    private static DateTimeOffset Today => new(DateTime.UtcNow.Date, TimeSpan.Zero);

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);

        // The database is the class's, and the installation's figures count every build in it.
        await world.DbAsync(db => db.PipelineRuns.ExecuteDeleteAsync());
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_day_holds_what_ended_in_it_and_a_day_with_nothing_is_there_with_noughts()
    {
        var (_, linkId) = await LinkAsync();
        var day = Today.AddDays(-3).AddHours(6);
        // Three builds of one day: waits of 10, 20 and 60 seconds; 100, 200 and 600 seconds long.
        await BuildRowAsync(linkId, day, PipelineStatus.Succeeded, wait: 10, took: 100,
            new Step("invented-a", UserMs: 4000, SysMs: 1000, MaxRssKiB: 1024, OutputBytes: 500));
        await BuildRowAsync(linkId, day.AddHours(1), PipelineStatus.Succeeded, wait: 20, took: 200,
            new Step("invented-a", UserMs: 1000, SysMs: null, MaxRssKiB: 4096, OutputBytes: 700),
            new Step("in-process"));
        await BuildRowAsync(linkId, day.AddHours(2), PipelineStatus.Failed, wait: 60, took: 600,
            new Step("invented-b", PipelineAttemptStatus.Failed, UserMs: 2000, SysMs: 0, MaxRssKiB: 2048, OutputBytes: 9999));
        await BuildRowAsync(linkId, day.AddHours(3), PipelineStatus.Cancelled, wait: null, took: null);
        // Outside: one still running, one a day too old.
        await BuildRowAsync(linkId, null, PipelineStatus.Running, wait: 5, took: null);
        await BuildRowAsync(linkId, Today.AddDays(-7).AddHours(23), PipelineStatus.Succeeded, wait: 1, took: 1);

        var answer = await world["admin"].Client.GetFromJsonAsync<JsonElement>($"{Installation}?days=7");

        var charts = answer.GetProperty("charts");
        charts.GetProperty("unit").GetString().ShouldBe("builds");
        charts.GetProperty("daysPerRow").GetInt32().ShouldBe(1);
        charts.GetProperty("from").GetString().ShouldBe(Day(Today.AddDays(-6)));
        charts.GetProperty("to").GetString().ShouldBe(Day(Today));
        charts.GetProperty("oldestBuild").GetDateTimeOffset().ShouldBe(Today.AddDays(-7).AddHours(23));
        var rows = charts.GetProperty("rows").EnumerateArray().ToList();
        rows.Select(r => r.GetProperty("day").GetString()).ShouldBe(
            Enumerable.Range(0, 7).Select(i => Day(Today.AddDays(i - 6))));

        var full = rows[3];
        Counts(full).ShouldBe((2, 1, 1));
        full.GetProperty("waitMedianSeconds").GetDouble().ShouldBe(20, 0.001);
        full.GetProperty("waitLongestSeconds").GetDouble().ShouldBe(60, 0.001);
        full.GetProperty("durationMedianSeconds").GetDouble().ShouldBe(200, 0.001);
        full.GetProperty("durationLongestSeconds").GetDouble().ShouldBe(600, 0.001);
        full.GetProperty("cpuSeconds").GetDouble().ShouldBe(8, 0.001);
        full.GetProperty("peakMemoryBytes").GetInt64().ShouldBe(4096 * 1024);
        full.GetProperty("storedBytes").GetInt64().ShouldBe(1200, "what a failed attempt left was not stored");

        foreach (var empty in rows.Where((_, i) => i != 3))
        {
            Counts(empty).ShouldBe((0, 0, 0));
            empty.GetProperty("waitMedianSeconds").ValueKind.ShouldBe(JsonValueKind.Null);
            empty.GetProperty("cpuSeconds").ValueKind.ShouldBe(JsonValueKind.Null);
            empty.GetProperty("storedBytes").GetInt64().ShouldBe(0);
        }
    }

    [Fact]
    public async Task A_build_belongs_to_the_day_it_ended_by_utc_to_the_second()
    {
        var (_, linkId) = await LinkAsync();
        await BuildRowAsync(linkId, Today.AddDays(-2), PipelineStatus.Succeeded, wait: 1, took: 60);
        await BuildRowAsync(linkId, Today.AddDays(-2).AddSeconds(-1), PipelineStatus.Failed, wait: 1, took: 60);

        var rows = await RowsAsync($"{Installation}?days=7");

        Counts(rows[4]).ShouldBe((1, 0, 0));
        Counts(rows[3]).ShouldBe((0, 1, 0));
    }

    [Fact]
    public async Task The_longest_period_is_counted_by_the_week()
    {
        var (_, linkId) = await LinkAsync();
        // The last row's week is the seven days that end today.
        await BuildRowAsync(linkId, Today.AddDays(-6), PipelineStatus.Succeeded, wait: 10, took: 10);
        await BuildRowAsync(linkId, Today.AddDays(-1), PipelineStatus.Succeeded, wait: 10, took: 30);
        await BuildRowAsync(linkId, Today.AddDays(-7), PipelineStatus.Failed, wait: 10, took: 10);
        await BuildRowAsync(linkId, Today.AddDays(-363), PipelineStatus.Cancelled, wait: 10, took: 10);

        var charts = (await world["admin"].Client.GetFromJsonAsync<JsonElement>($"{Installation}?days=364")).GetProperty("charts");
        var rows = charts.GetProperty("rows").EnumerateArray().ToList();

        charts.GetProperty("daysPerRow").GetInt32().ShouldBe(7);
        rows.Count.ShouldBe(52);
        rows[51].GetProperty("day").GetString().ShouldBe(Day(Today.AddDays(-6)));
        Counts(rows[51]).ShouldBe((2, 0, 0));
        rows[51].GetProperty("durationMedianSeconds").GetDouble().ShouldBe(20, 0.001);
        Counts(rows[50]).ShouldBe((0, 1, 0));
        Counts(rows[0]).ShouldBe((0, 0, 1));
    }

    [Fact]
    public async Task One_machine_is_counted_by_the_steps_it_ran_and_the_machines_are_listed()
    {
        var (_, linkId) = await LinkAsync();
        var day = Today.AddDays(-1).AddHours(5);
        await BuildRowAsync(linkId, day, PipelineStatus.Failed, wait: 10, took: 100,
            new Step("invented-a", QueuedSeconds: 50, WallMs: 30_000, UserMs: 9000, SysMs: 1000, MaxRssKiB: 10, OutputBytes: 40),
            new Step("invented-a", PipelineAttemptStatus.Failed, QueuedSeconds: 100, WallMs: 10_000),
            new Step("invented-b", QueuedSeconds: 5, WallMs: 1000));

        var answer = await world["admin"].Client.GetFromJsonAsync<JsonElement>($"{Installation}?days=7&machine=invented-a");

        var charts = answer.GetProperty("charts");
        charts.GetProperty("unit").GetString().ShouldBe("steps");
        var row = charts.GetProperty("rows").EnumerateArray().ToList()[5];
        Counts(row).ShouldBe((1, 1, 0));
        // Queued 50 and 100 seconds before the end, of which 30 and 10 were the run itself.
        row.GetProperty("waitLongestSeconds").GetDouble().ShouldBe(90, 0.001);
        row.GetProperty("waitMedianSeconds").GetDouble().ShouldBe(55, 0.001);
        row.GetProperty("durationLongestSeconds").GetDouble().ShouldBe(30, 0.001);
        row.GetProperty("cpuSeconds").GetDouble().ShouldBe(10, 0.001);
        row.GetProperty("storedBytes").GetInt64().ShouldBe(40);

        // The list is of every machine, whichever one the charts are about.
        var machines = answer.GetProperty("machines").EnumerateArray().ToList();
        machines.Select(m => m.GetProperty("name").GetString()).ShouldBe(["invented-a", "invented-b"]);
        machines[0].GetProperty("steps").GetInt32().ShouldBe(2);
        machines[0].GetProperty("failed").GetInt32().ShouldBe(1);
        machines[0].GetProperty("busySeconds").GetDouble().ShouldBe(40, 0.001);
        machines[0].GetProperty("cpuSeconds").GetDouble().ShouldBe(10, 0.001);
        machines[1].GetProperty("cpuSeconds").ValueKind.ShouldBe(JsonValueKind.Null, "nothing measured it");

        // A name nothing ran under is a machine with nothing, and not an error.
        (await RowsAsync($"{Installation}?days=7&machine=nowhere")).Select(Counts).ShouldAllBe(c => c.Succeeded + c.Failed + c.Cancelled == 0);
    }

    [Theory]
    [InlineData("days=0")]
    [InlineData("days=8")]
    [InlineData("days=3650")]
    [InlineData("days=-7")]
    public async Task A_period_that_is_not_offered_is_refused(string query)
    {
        var (_, linkId) = await LinkAsync();
        (await world["admin"].Client.GetAsync($"{Installation}?{query}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await world["owner"].Client.GetAsync($"{Of(linkId)}?{query}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await world["admin"].Client.GetAsync($"{Installation}?machine={new string('x', 201)}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_installations_figures_are_for_readers_of_the_jobs_and_name_nothing_of_a_build()
    {
        var (caveId, linkId) = await LinkAsync();
        var runId = await BuildRowAsync(linkId, Today.AddDays(-1), PipelineStatus.Succeeded, wait: 1, took: 1, new Step("invented-a"));
        var jobs = await world.AddAsync("jobs", GlobalRoles.Editor);
        await GrantJobsAsync(jobs.Id);

        using var anonymous = world.Anonymous;
        (await anonymous.GetAsync(Installation)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var refused = await world["owner"].Client.GetAsync(Installation);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe("access.forbidden");

        var answer = await jobs.Client.GetAsync(Installation);
        var body = await answer.Content.ReadAsStringAsync();
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        JsonDocument.Parse(body).RootElement.GetProperty("charts").GetProperty("rows").GetArrayLength().ShouldBe(30);
        foreach (var name in new[] { runId.ToString(), linkId.ToString(), caveId.ToString(), "Rights Cave", "Invented repository" })
        {
            body.ShouldNotContain(name, Case.Insensitive);
        }
    }

    [Fact]
    public async Task A_repositorys_figures_are_its_own_and_for_whoever_may_see_it()
    {
        var (caveId, linkId) = await LinkAsync();
        var (_, otherId) = await LinkAsync();
        await BuildRowAsync(linkId, Today.AddDays(-1).AddHours(1), PipelineStatus.Succeeded, wait: 1, took: 30, new Step("invented-a"));
        await BuildRowAsync(otherId, Today.AddDays(-1).AddHours(1), PipelineStatus.Failed, wait: 1, took: 30);
        var denied = await world.AddAsync("denied", GlobalRoles.Editor);
        await world.GrantOnCaveAsync(caveId, (denied.Id, "read", "deny"));

        using var anonymous = world.Anonymous;
        (await anonymous.GetAsync(Of(linkId))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await denied.Client.GetAsync(Of(linkId))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await denied.Client.GetAsync(Of(otherId))).StatusCode.ShouldBe(HttpStatusCode.OK, "the account may see the other repository");
        (await world["owner"].Client.GetAsync(Of(Guid.NewGuid()))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var answer = await world["owner"].Client.GetAsync($"{Of(linkId)}?days=7");
        var body = await answer.Content.ReadAsStringAsync();
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        Counts(JsonDocument.Parse(body).RootElement.GetProperty("rows")[5]).ShouldBe((1, 0, 0));
        body.ShouldNotContain("invented-a", Case.Insensitive, "a repository's readers are not told the names of build machines");
    }

    [Fact]
    public async Task A_build_made_over_a_cave_the_reader_may_not_place_is_not_counted_for_them()
    {
        var (_, linkId) = await LinkAsync();
        var hidden = await world.CreateCaveAsync();
        var reader = await world.AddAsync("reader", GlobalRoles.Editor);
        await world.GrantOnCaveAsync(hidden, (reader.Id, "read", "deny"));
        await BuildRowAsync(linkId, Today.AddDays(-1).AddHours(1), PipelineStatus.Succeeded, wait: 1, took: 30);
        await BuildRowAsync(linkId, Today.AddDays(-2).AddHours(1), PipelineStatus.Failed, wait: 1, took: 900, alsoOver: hidden);

        var seen = await reader.Client.GetFromJsonAsync<JsonElement>($"{Of(linkId)}?days=7");
        var all = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"{Of(linkId)}?days=7");

        seen.GetProperty("rows").EnumerateArray().Select(Counts).ShouldBe(
            [(0, 0, 0), (0, 0, 0), (0, 0, 0), (0, 0, 0), (0, 0, 0), (1, 0, 0), (0, 0, 0)]);
        seen.GetProperty("oldestBuild").GetDateTimeOffset().ShouldBe(Today.AddDays(-1).AddHours(1), "nor told of by the oldest one's day");
        Counts(all.GetProperty("rows")[4]).ShouldBe((0, 1, 0), "the owner, who places both caves, has it");
    }

    [Fact]
    public async Task With_builds_switched_off_neither_is_found()
    {
        await using var off = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString, enabled: false);
        (await off["admin"].Client.GetAsync(Installation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await off["admin"].Client.GetAsync(Of(Guid.NewGuid()))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private static string Of(Guid linkId) => $"/api/v1/pipelines/{linkId}/charts";

    private static string Day(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static (int Succeeded, int Failed, int Cancelled) Counts(JsonElement row) =>
        (row.GetProperty("succeeded").GetInt32(), row.GetProperty("failed").GetInt32(), row.GetProperty("cancelled").GetInt32());

    private async Task<List<JsonElement>> RowsAsync(string address) =>
        [.. (await world["admin"].Client.GetFromJsonAsync<JsonElement>(address)).GetProperty("charts").GetProperty("rows").EnumerateArray()];

    private async Task<(Guid CaveId, Guid LinkId)> LinkAsync()
    {
        var caveId = await world.CreateCaveAsync();
        return (caveId, (await world.LinkAsync(caveId, world.Repository().Url)).GetProperty("id").GetGuid());
    }

    private Task GrantJobsAsync(Guid accountId) => world.DbAsync(async db =>
    {
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = accountId,
            Domain = AccessDomain.Jobs,
            Actions = AccessAction.Read,
            Effect = AccessEffect.Allow,
            ScopeKind = AccessScopeKind.All,
        });
        await db.SaveChangesAsync();
    });

    /// <summary>One attempt of one step, ended with its build.</summary>
    private sealed record Step(
        string Worker,
        PipelineAttemptStatus Status = PipelineAttemptStatus.Succeeded,
        int QueuedSeconds = 1,
        long? WallMs = 1000,
        long? UserMs = null,
        long? SysMs = null,
        long? MaxRssKiB = null,
        long? OutputBytes = null);

    private Task<Guid> BuildRowAsync(
        Guid linkId, DateTimeOffset? ended, PipelineStatus status, int? wait, int? took, params Step[] steps) =>
        BuildRowAsync(linkId, ended, status, wait, took, null, steps);

    private Task<Guid> BuildRowAsync(
        Guid linkId, DateTimeOffset? ended, PipelineStatus status, int? wait, int? took, Guid? alsoOver, params Step[] steps) =>
        world.DbAsync(async db =>
        {
            var caveId = await db.PipelineProjects.Where(p => p.Id == linkId).Select(p => p.CaveFeatureId).SingleAsync();
            var end = ended ?? DateTimeOffset.UtcNow;
            DateTimeOffset? started = wait is null ? null : end.AddSeconds(-(took ?? 0));
            var asked = (started ?? end).AddSeconds(-(wait ?? 0));
            var run = new PipelineRun
            {
                PipelineProjectId = linkId,
                Trigger = PipelineTrigger.Manual,
                Ref = "main",
                Status = status,
                CoveredCaves = alsoOver is { } other ? [caveId, other] : [caveId],
                StartedAt = started,
                FinishedAt = ended,
            };
            db.PipelineRuns.Add(run);
            var position = 0;
            foreach (var step in steps)
            {
                var row = new PipelineStepRun
                {
                    PipelineRunId = run.Id,
                    StepId = $"step-{position}",
                    StepType = "invented",
                    Position = position++,
                    Status = step.Status == PipelineAttemptStatus.Succeeded ? PipelineStatus.Succeeded : PipelineStatus.Failed,
                    Attempt = 1,
                    EnqueuedAt = end.AddSeconds(-step.QueuedSeconds),
                    Worker = step.Worker,
                    FinishedAt = end,
                };
                db.PipelineStepRuns.Add(row);
                db.PipelineStepAttempts.Add(new PipelineStepAttempt
                {
                    PipelineStepRunId = row.Id,
                    Attempt = 1,
                    Status = step.Status,
                    Worker = step.Worker,
                    Resources = JsonSerializer.Serialize(new
                    {
                        wallMs = step.WallMs,
                        userMs = step.UserMs,
                        sysMs = step.SysMs,
                        maxRssKiB = step.MaxRssKiB,
                        outputBytes = step.OutputBytes,
                    }),
                    StartedAt = end.AddSeconds(-1),
                    FinishedAt = end,
                });
            }

            await db.SaveChangesAsync();
            // The moment a row is written is stamped as it is saved, whatever it said before.
            await db.PipelineRuns.Where(r => r.Id == run.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.CreatedAt, asked));
            return run.Id;
        });
}
