// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Joins;

namespace SilexGis.Api.Tests;

/// <summary>
/// The trial build of a join: the commit with the join's files in it, compiled once to be looked at.
/// It is never a version of the survey, and nothing that follows a build follows it.
/// </summary>
public sealed class PipelineJoinTrialTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private readonly FakeSurveyCompiler compiler = new();
    private JoinWorld joins = null!;
    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        joins = await JoinWorld.CreateAsync(postgres.ConnectionString, compiler);
        world = joins.Rights;
    }

    public async ValueTask DisposeAsync() => await joins.DisposeAsync();

    private Task<JsonElement> RunAsync(Guid run) => joins.Owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{run}");

    [Fact]
    public async Task A_trial_makes_no_release_and_no_version_and_changes_nothing_of_its_link()
    {
        var built = await world.BuildAsync(joins.LinkId);
        await world.RunBuildAsync(built);
        var link = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == joins.LinkId));
        var counted = await CountedAsync();
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id);

        var trial = await joins.TriedAsync(id);

        var run = await RunAsync(trial);
        run.GetProperty("status").GetString().ShouldBe("succeeded");
        run.GetProperty("joinTrial").GetBoolean().ShouldBeTrue();
        run.GetProperty("trialScale").ValueKind.ShouldBe(JsonValueKind.Null);
        run.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("stepId").GetString()).ShouldBe(["fetch", "join", "inputs.main", "compile.main"]);
        run.GetProperty("commitSha").GetString().ShouldBe(joins.Commit);
        run.GetProperty("releaseNumber").ValueKind.ShouldBe(JsonValueKind.Null);
        run.GetProperty("canRetry").GetBoolean().ShouldBeFalse();
        (await CountedAsync()).ShouldBe(counted);

        // It is held to the caves of the repository and of the survey, as whoever may see it and
        // whichever build worker may be sent it are asked of those; and it compiles what the join made.
        var stored = await world.DbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == trial));
        stored.CoveredCaves.ShouldNotBeNull().ShouldBe([joins.CaveId]);
        RunPlan.Parse(stored.Plan!).ShouldNotBeNull().Steps.Where(s => s.Id is "inputs.main" or "compile.main").ShouldAllBe(s => s.DependsOn.Contains("join") && !s.DependsOn.Contains("fetch"));

        // The ordinary build before it is still the latest, and the link has seen what it had seen.
        (await RunAsync(built)).GetProperty("superseded").GetBoolean().ShouldBeFalse();
        var after = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == joins.LinkId));
        after.LastSeenCommit.ShouldBe(link.LastSeenCommit);

        // It is neither run again nor kept nor drawn at another scale: it lives as long as its join.
        (await joins.Owner.PostAsync($"/api/v1/pipeline-runs/{trial}/retry", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var dto = await joins.GetAsync(id);
        dto.GetProperty("trial").GetProperty("runId").GetGuid().ShouldBe(trial);
        dto.GetProperty("trial").GetProperty("current").GetBoolean().ShouldBeTrue();
        dto.GetProperty("before").GetProperty("runId").GetGuid().ShouldBe(built);
        dto.GetProperty("before").GetProperty("sameCommit").GetBoolean().ShouldBeTrue();

        // Whoever sees the repository's builds sees it among them, marked.
        var listed = await joins.Owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{joins.LinkId}/runs");
        var rows = listed.ValueKind == JsonValueKind.Array ? listed : listed.GetProperty("items");
        rows.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == trial).GetProperty("joinTrial").GetBoolean().ShouldBeTrue();
    }

    /// <summary>What a build may leave behind besides itself: releases, survey versions, models, events told outside.</summary>
    private Task<(int Releases, int Uploads, int Models, int Events)> CountedAsync() => world.DbAsync(async db => (
        await db.PipelineReleases.CountAsync(),
        await db.SurveyUploads.CountAsync(),
        await db.SurveyModels.CountAsync(),
        await db.PipelineEvents.CountAsync()));

    [Fact]
    public async Task What_is_compiled_is_the_commit_with_exactly_the_files_that_are_handed_over()
    {
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id);

        await joins.TriedAsync(id);

        var expected = JoinSurveys.Project();
        using var zip = new System.IO.Compression.ZipArchive(await joins.Owner.GetStreamAsync($"{JoinWorld.Route}/{id}/download"));
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("changed-files/", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(await entry.OpenAsync(), Encoding.UTF8);
            expected[entry.FullName["changed-files/".Length..]] = await reader.ReadToEndAsync();
        }

        expected.Count.ShouldBe(JoinSurveys.Project().Count + 2);
        foreach (var (path, text) in compiler.LastProject.Where(f => f.Key.StartsWith("caves/", StringComparison.Ordinal)))
        {
            text.ShouldBe(expected[path], path);
        }

        compiler.LastProject.Keys.Where(k => k.StartsWith("caves/", StringComparison.Ordinal)).Order(StringComparer.Ordinal)
            .ShouldBe(expected.Keys.Where(k => k.StartsWith("caves/", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_same_files_are_compiled_once_and_other_files_on_the_same_commit_again()
    {
        await world.RunBuildAsync(await world.BuildAsync(joins.LinkId));
        var calls = compiler.Calls;
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id);

        await joins.TriedAsync(id);
        compiler.Calls.ShouldBe(calls + 1, "the commit's own compile must not stand in for the join's");
        await joins.TriedAsync(id);
        compiler.Calls.ShouldBe(calls + 1);

        await joins.CheckedAsync(id, new JoinRequest(Ties: [JoinSurveys.Equate(JoinSurveys.Ours("2@branch"), JoinSurveys.Theirs("2@south.system"))]));
        (await joins.GetAsync(id)).GetProperty("trial").GetProperty("current").GetBoolean().ShouldBeFalse();
        await joins.TriedAsync(id);
        compiler.Calls.ShouldBe(calls + 2);

        // And the ordinary build of the commit is not given a join's.
        await world.RunBuildAsync(await world.BuildAsync(joins.LinkId));
        compiler.Calls.ShouldBe(calls + 2);
        compiler.LastProject.Keys.ShouldContain("caves/branch.th");
    }

    [Fact]
    public async Task A_trial_waits_for_the_builds_of_its_repository_and_for_nothing_when_there_is_no_compiler()
    {
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id);
        var running = await world.BuildAsync(joins.LinkId);

        (await joins.GetAsync(id)).GetProperty("cannotTryCode").GetString().ShouldBe("pipeline_project.busy");
        var busy = await joins.Owner.PostAsync($"{JoinWorld.Route}/{id}/trial", null);
        busy.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(busy)).ShouldBe("pipeline_project.busy");
        await world.RunBuildAsync(running);
        (await joins.GetAsync(id)).GetProperty("canTry").GetBoolean().ShouldBeTrue();

        await using var unconfined = await JoinWorld.CreateAsync(postgres.ConnectionString, new FakeSurveyCompiler { Confined = false });
        var other = await unconfined.PreparedAsync();
        var there = await unconfined.CheckedAsync(other);
        there.GetProperty("cannotTryCode").GetString().ShouldBe("pipeline_join.trial_needs_compiler");
        there.GetProperty("canDownload").GetBoolean().ShouldBeTrue();
        (await unconfined.Owner.PostAsync($"{JoinWorld.Route}/{other}/trial", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Only_whoever_started_a_trial_is_told_that_it_ended()
    {
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id);

        await joins.TriedAsync(id);

        // The people of this test: the others of the class leave notices in the same database.
        var people = world.Accounts.Select(a => a.Id).ToList();
        var told = await world.DbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => people.Contains(n.RecipientUserId) && n.TemplateKey.StartsWith("notify.pipeline"))
            .ToListAsync());
        var notice = told.ShouldHaveSingleItem();
        notice.TemplateKey.ShouldBe(MessageTemplateCatalog.NotifyPipelineJoinTrialEnded);
        notice.RecipientUserId.ShouldBe(world["owner"].Id);
        notice.Placeholders.ShouldContain($"/pipelines/joins/{id}");
    }

    [Fact]
    public async Task The_figures_of_the_three_are_side_by_side_once_the_trial_ended()
    {
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id);
        var none = await joins.Owner.GetFromJsonAsync<JsonElement>($"{JoinWorld.Route}/{id}/comparison");
        none.GetProperty("trialRunId").ValueKind.ShouldBe(JsonValueKind.Null);
        none.GetProperty("figures").ValueKind.ShouldBe(JsonValueKind.Null);

        var trial = await joins.TriedAsync(id);

        var compared = await joins.Owner.GetFromJsonAsync<JsonElement>($"{JoinWorld.Route}/{id}/comparison");
        compared.GetProperty("trialRunId").GetGuid().ShouldBe(trial);
        compared.GetProperty("beforeRunId").ValueKind.ShouldBe(JsonValueKind.Null);
        compared.GetProperty("commit").GetString().ShouldBe(joins.Commit);
        var figures = compared.GetProperty("figures");
        figures.GetProperty("project").ValueKind.ShouldBe(JsonValueKind.Null);
        figures.GetProperty("joined").ValueKind.ShouldBe(JsonValueKind.Object);
        figures.GetProperty("remarks").EnumerateArray().Select(r => r.GetProperty("code").GetString()).ShouldContain(JoinRemarks.OneTie);
    }
}
