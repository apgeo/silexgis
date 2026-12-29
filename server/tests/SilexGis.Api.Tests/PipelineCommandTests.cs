// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Shell;

namespace SilexGis.Api.Tests;

/// <summary>
/// The commands a repository's pipeline file gives: run only in an image the operator offers, for a
/// repository a full administrator allowed, in a build started by somebody who may start one; and
/// what they leave taken only when it is ordinary files.
/// </summary>
/// <remarks>
/// Every account, cave, repository and file is invented. The runner is a stand-in that speaks the
/// same files as the real one and runs nothing; what confines the real one's commands is proved by
/// the repository's own check of the built runner.
/// </remarks>
public sealed class PipelineCommandTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string WithCommands = """
        version: 1
        kind: therion-project
        targets:
          - id: main
            thconfig: thconfig
            outputs: [lox, 3d]
        steps:
          - id: report
            uses: run.shell
            with:
              image: tools
              outputs: [lox]
              script: |
                wc -c "$SILEXGIS_IN"/* > "$SILEXGIS_OUT/sizes.txt"

        """;

    private readonly FakeShellRunner runner = new(Path.Combine(TestScratch.Root, $"silexgis-test-shell-{Guid.NewGuid():N}"));
    private PipelineRightsWorld world = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString, settings: runner.Settings());

    public async ValueTask DisposeAsync()
    {
        await world.DisposeAsync();
        await runner.DisposeAsync();
    }

    private async Task<Guid> LinkAsync(string file = WithCommands, bool watching = false, bool allowed = true)
    {
        var repository = world.Repository();
        repository.Commit((PipelineDefinition.FileName, file));
        var link = (await world.LinkAsync(await world.CreateCaveAsync(), repository.Url, watching: watching)).GetProperty("id").GetGuid();
        if (allowed)
        {
            (await SetAsync(world["admin"].Client, link, true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        return link;
    }

    private static Task<HttpResponseMessage> SetAsync(HttpClient client, Guid link, bool allowed, bool confirmed = true) =>
        client.PutAsJsonAsync($"/api/v1/pipeline-projects/{link}/commands", new { allowed, confirmed }, Ct);

    private async Task<PipelineRun> BuiltAsync(Guid link, string by = "owner")
    {
        var id = await world.BuildAsync(link, by);
        await world.RunBuildAsync(id);
        return await world.DbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == id, Ct));
    }

    [Fact]
    public async Task Commands_run_over_the_outputs_they_ask_for_and_what_they_leave_is_a_download_of_the_release()
    {
        runner.Start();
        runner.Does = job =>
        {
            Directory.CreateDirectory(Path.Combine(job, "run", "out", "tables"));
            File.WriteAllText(Path.Combine(job, "run", "out", "sizes.txt"), "17\n");
            File.WriteAllText(Path.Combine(job, "run", "out", "tables", "a.csv"), "a,b\n");
            return "one line said\n";
        };
        var link = await LinkAsync();

        var run = await BuiltAsync(link);

        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        runner.Scripts.ShouldBe(["wc -c \"$SILEXGIS_IN\"/* > \"$SILEXGIS_OUT/sizes.txt\"\n"]);
        runner.Given.ShouldHaveSingleItem().ShouldHaveSingleItem().ShouldEndWith(".lox");
        var client = world["owner"].Client;
        await using var file = new MemoryStream(await client.GetByteArrayAsync($"/api/v1/pipeline-projects/{link}/releases/1/outputs/report", Ct));
        await using var zip = new ZipArchive(file);
        zip.Entries.Select(e => e.FullName).ShouldBe(["sizes.txt", "tables/a.csv"]);

        // It is a download and nothing a publication would put into the cave.
        var release = await client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{link}/releases/1", Ct);
        release.GetProperty("outputs").EnumerateArray().Single(o => o.GetProperty("outputId").GetString() == "report")
            .GetProperty("publishTo").GetString().ShouldBe("none");

        // What they printed is in the step's log, and nothing of the job is left behind.
        (await LogAsync(run.Id)).ShouldContain("one line said");
        Directory.GetFileSystemEntries(Path.Combine(runner.WorkDir, "jobs")).ShouldBeEmpty();
    }

    private Task<string> LogAsync(Guid run) => world.DbAsync(async db => string.Concat(await (
            from step in db.PipelineStepRuns
            join log in db.PipelineStepLogs on step.Id equals log.PipelineStepRunId
            where step.PipelineRunId == run && step.StepId == "step.report"
            orderby log.ByteOffset
            select log.Content)
        .ToListAsync(Ct)));

    [Fact]
    public async Task A_repository_nobody_allowed_fails_before_anything_is_compiled()
    {
        runner.Start();

        var run = await BuiltAsync(await LinkAsync(allowed: false));

        (run.Status, run.ErrorCode).ShouldBe((PipelineStatus.Failed, PipelineFailureSentences.ShellNotAllowed));
        world.Compiler.LastRequest.ShouldBeNull();
        runner.Scripts.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_image_the_operator_does_not_offer_fails_the_build()
    {
        runner.Start();

        var run = await BuiltAsync(await LinkAsync(WithCommands.Replace("image: tools", "image: other", StringComparison.Ordinal)));

        (run.Status, run.ErrorCode).ShouldBe((PipelineStatus.Failed, PipelineFailureSentences.ShellImageUnknown));
        runner.Scripts.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_build_the_branch_started_runs_no_command_because_nobody_knows_who_pushed()
    {
        runner.Start();
        var link = await LinkAsync(watching: true);

        await world.PollAsync();

        var id = await world.DbAsync(db => db.PipelineRuns.Where(r => r.PipelineProjectId == link).Select(r => r.Id).SingleAsync(Ct));
        await world.RunBuildAsync(id);
        var run = await world.DbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == id, Ct));
        run.RequestedBy.ShouldBeNull();
        (run.Status, run.ErrorCode).ShouldBe((PipelineStatus.Failed, PipelineFailureSentences.ShellStarter));
        runner.Scripts.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_starter_has_to_hold_the_right_to_start_builds_at_the_moment_the_commands_run()
    {
        var member = await world.AddAsync("member", GlobalRoles.Viewer);
        var link = await LinkAsync();
        PipelineRun By(Guid? starter) => new() { PipelineProjectId = link, Ref = "refs/heads/main", RequestedBy = starter };
        async Task<string?> AskAsync(Guid? starter)
        {
            await using var scope = world.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ShellGate>().RefusalAsync(By(starter), ["tools"], Ct);
        }

        (await AskAsync(member.Id)).ShouldBe(PipelineFailureSentences.ShellStarter);
        await world.GrantOnLinkAsync(link, (member.Id, "read, write, managePermissions"));
        (await AskAsync(member.Id)).ShouldBe(PipelineFailureSentences.ShellStarter);
        await world.GrantOnLinkAsync(link, (member.Id, "read, execute"));
        (await AskAsync(member.Id)).ShouldBeNull();
        (await AskAsync(world["owner"].Id)).ShouldBeNull();
        (await AskAsync(Guid.NewGuid())).ShouldBe(PipelineFailureSentences.ShellStarter);
        (await AskAsync(null)).ShouldBe(PipelineFailureSentences.ShellStarter);

        // An account that was locked meanwhile starts nothing any more, whatever its rows still say.
        Task LockAsync(DateTimeOffset? until) => world.DbAsync(db => db.Users.Where(u => u.Id == member.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, until), Ct));
        await LockAsync(DateTimeOffset.UtcNow.AddDays(1));
        (await AskAsync(member.Id)).ShouldBe(PipelineFailureSentences.ShellStarter);
        await LockAsync(DateTimeOffset.UtcNow.AddDays(-1));
        (await AskAsync(member.Id)).ShouldBeNull();
    }

    [Fact]
    public async Task Commands_that_make_files_without_end_are_stopped_though_the_files_are_empty()
    {
        runner.Endless = true;
        runner.Report = FakeShellRunner.Ended(143, "cancelled");
        runner.Does = job =>
        {
            for (var i = 0; i <= RunShellStep.MaxEntries; i++)
            {
                File.Create(Path.Combine(job, "run", "tmp", $"f{i}")).Dispose();
            }

            return string.Empty;
        };
        runner.Start();

        var run = await BuiltAsync(await LinkAsync());

        (run.Status, run.ErrorCode).ShouldBe((PipelineStatus.Failed, PipelineFailureSentences.OutputTooLarge));
        Directory.GetFileSystemEntries(runner.Jobs).ShouldBeEmpty();
    }

    [Fact]
    public async Task Allowing_is_a_full_administrators_is_confirmed_and_is_in_the_history()
    {
        var link = await LinkAsync(allowed: false);
        var admin = world["admin"].Client;
        await world.AddAsync("manager", GlobalRoles.Editor);
        await world.GrantOnLinkAsync(link, (world["manager"].Id, PipelineRightsWorld.AllLinkActions));

        (await SetAsync(world.Anonymous, link, true)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SetAsync(world["owner"].Client, link, true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SetAsync(world["manager"].Client, link, true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SetAsync(admin, Guid.NewGuid(), true)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var unconfirmed = await SetAsync(admin, link, true, confirmed: false);
        unconfirmed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PipelineRightsWorld.CodeAsync(unconfirmed)).ShouldBe("pipeline_commands.confirmation_required");

        var allowed = await SetAsync(admin, link, true);
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync(Ct));
        var commands = (await allowed.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("commands");
        (commands.GetProperty("allowed").GetBoolean(), commands.GetProperty("canSet").GetBoolean(), commands.GetProperty("by").GetProperty("id").GetGuid())
            .ShouldBe((true, true, world["admin"].Id));
        (await SetAsync(admin, link, true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SetAsync(admin, link, false, confirmed: false)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var history = await world.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == nameof(PipelineProject) && a.EntityId == link.ToString()).ToListAsync(Ct));
        history.Where(a => a.Changes?.Contains("commandsAllowed", StringComparison.Ordinal) == true).Select(a => a.UserId)
            .ShouldBe([world["admin"].Id, world["admin"].Id]);
    }

    [Fact]
    public async Task Another_repository_or_branch_takes_the_permission_back()
    {
        var link = await LinkAsync();
        var row = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == link, Ct));
        async Task<bool> SavedAsync(string name, string branch)
        {
            var saved = await world["owner"].Client.PutAsJsonAsync(
                $"/api/v1/pipeline-projects/{link}", PipelineRightsWorld.LinkBody(row.RepositoryUrl, name: name, branch: branch), Ct);
            saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
            return (await saved.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("commands").GetProperty("allowed").GetBoolean();
        }

        (await SavedAsync("Another name", row.Branch)).ShouldBeTrue();
        (await SavedAsync("Another name", "side")).ShouldBeFalse();
        (await world.DbAsync(db => db.PipelineProjects.AsNoTracking().Where(p => p.Id == link).Select(p => p.CommandsAllowedBy).SingleAsync(Ct))).ShouldBeNull();
    }

    public static TheoryData<string, string, string> Endings() => new()
    {
        { "an error", FakeShellRunner.Ended(3), PipelineFailureSentences.ShellFailed },
        { "the time limit", FakeShellRunner.Ended(124, "timeout"), PipelineFailureSentences.ShellFailed },
        { "a limit and yet no error", FakeShellRunner.Ended(0, "oom"), PipelineFailureSentences.ShellFailed },
        { "something left running", FakeShellRunner.Ended(0, null, 2), PipelineFailureSentences.ShellFailed },
        { "never begun", """{"started":false,"exitCode":125}""", PipelineFailureSentences.ShellFailed },
        { "a report that is no report", "[1,2", PipelineFailureSentences.ShellFailed },
        { "a report of something else", """{"exitCode":0}""", PipelineFailureSentences.ShellFailed },
        { "nothing written", FakeShellRunner.Ended(0), PipelineFailureSentences.ShellOutputRefused },
    };

    [Theory]
    [MemberData(nameof(Endings))]
    public async Task Commands_that_do_not_end_well_fail_the_build_and_leave_no_release(string how, string report, string code)
    {
        runner.Start();
        runner.Report = report;
        if (how != "nothing written")
        {
            runner.Does = job =>
            {
                File.WriteAllText(Path.Combine(job, "run", "out", "a"), "a");
                return string.Empty;
            };
        }

        var run = await BuiltAsync(await LinkAsync());

        (run.Status, run.ErrorCode, run.ReleaseId).ShouldBe((PipelineStatus.Failed, code, (Guid?)null), how);
    }

    [Fact]
    public async Task A_link_among_what_the_commands_leave_is_refused_with_all_of_it()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs a privilege there.");
        runner.Start();
        runner.Does = job =>
        {
            File.WriteAllText(Path.Combine(job, "run", "out", "a.txt"), "a");
            File.CreateSymbolicLink(Path.Combine(job, "run", "out", "b.txt"), Path.Combine(world.FilesRoot, "keys"));
            return string.Empty;
        };

        var run = await BuiltAsync(await LinkAsync());

        (run.Status, run.ErrorCode).ShouldBe((PipelineStatus.Failed, PipelineFailureSentences.ShellOutputRefused));
        Directory.Exists(Path.Combine(world.FilesRoot, "keys")).ShouldBeTrue();
    }

    [Fact]
    public async Task What_the_commands_print_cannot_break_the_log()
    {
        runner.Start();
        runner.Does = job =>
        {
            File.WriteAllText(Path.Combine(job, "run", "out", "a.txt"), "a");
            return "before\0\u001b[31mred\u202e" + new string('x', 200_000) + "\nafter\n";
        };

        var run = await BuiltAsync(await LinkAsync());

        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        var log = await LogAsync(run.Id);
        log.ShouldNotContain("\0");
        log.ShouldContain("after");
    }

    [Fact]
    public async Task Without_the_overlay_no_repository_can_be_allowed_and_a_file_with_commands_is_refused()
    {
        await using var bare = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);
        var repository = bare.Repository();
        repository.Commit((PipelineDefinition.FileName, WithCommands));
        var link = (await bare.LinkAsync(await bare.CreateCaveAsync(), repository.Url)).GetProperty("id").GetGuid();

        var refused = await SetAsync(bare["admin"].Client, link, true);
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe("pipeline_commands.not_offered");
        (await bare["owner"].Client.GetFromJsonAsync<JsonElement>("/api/v1/pipelines/status", Ct)).GetProperty("shellImages").GetArrayLength().ShouldBe(0);

        var id = await bare.BuildAsync(link);
        await bare.RunBuildAsync(id);
        (await bare.DbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.Id == id).Select(r => r.ErrorCode).SingleAsync(Ct)))
            .ShouldBe(PipelineFailureSentences.ShellImageUnknown);
    }
}
