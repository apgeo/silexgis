// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Joins;

namespace SilexGis.Api.Tests;

/// <summary>
/// Joining an upload's survey to a linked repository's project, from reading both to the download:
/// what is offered to choose from, a request changed by two people's hands at once, the branch moving
/// on, and what is left when the time of a join is over.
/// </summary>
public sealed class PipelineJoinTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private JoinWorld joins = null!;

    public async ValueTask InitializeAsync() => joins = await JoinWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await joins.DisposeAsync();

    private string FolderOf(Guid id) => joins.Rights.Factory.Services.GetRequiredService<PipelineJoinFolders>().Of(id);

    private Task<string> TextAsync(string path) => joins.Owner.GetStringAsync(JoinWorld.Route + path);

    private Task<JsonElement> JsonAsync(string path) => joins.Owner.GetFromJsonAsync<JsonElement>(JoinWorld.Route + path);

    [Fact]
    public async Task A_survey_is_read_checked_and_handed_over_as_files_and_a_patch()
    {
        var before = joins.Repository.Git("rev-parse", "HEAD");
        var id = await joins.PreparedAsync();

        var read = await joins.GetAsync(id);
        read.GetProperty("state").GetString().ShouldBe("ready");
        read.GetProperty("commit").GetString().ShouldBe(joins.Commit);
        read.GetProperty("canDownload").GetBoolean().ShouldBeFalse();
        var reading = read.GetProperty("reading");
        reading.GetProperty("newStations").GetInt32().ShouldBe(3);
        reading.GetProperty("projectStations").GetInt32().ShouldBe(6);
        reading.GetProperty("rootCount").GetInt32().ShouldBe(1);
        reading.GetProperty("newMaps").EnumerateArray().Select(m => m.GetProperty("name").GetString()).ShouldBe(["branch-plan@branch"]);

        var stations = await JsonAsync($"/{id}/stations?side=project");
        stations.GetProperty("total").GetInt32().ShouldBe(6);
        stations.GetProperty("items").EnumerateArray().Select(s => s.GetProperty("name").GetString())
            .ShouldBe(["1@north.system", "2@north.system", "3@north.system", "4@north.system", "1@south.system", "2@south.system"], ignoreOrder: true);
        var found = (await JsonAsync($"/{id}/stations?side=project&q=4@")).GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        found.GetProperty("path").GetString().ShouldBe("system.north.4");
        found.GetProperty("file").GetString().ShouldBe("caves/north.th");
        foreach (var wrong in new[] { "", "?side=both", "?side=0" })
        {
            var refused = await joins.Owner.GetAsync($"{JoinWorld.Route}/{id}/stations{wrong}");
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await refused.Content.ReadAsStringAsync()).ShouldContain("validation.invalid_enum");
        }

        var done = await joins.CheckedAsync(id);
        done.GetProperty("state").GetString().ShouldBe("checked");
        done.GetProperty("checkCurrent").GetBoolean().ShouldBeTrue();
        done.GetProperty("canTry").GetBoolean().ShouldBeTrue();
        done.GetProperty("canDownload").GetBoolean().ShouldBeTrue();
        done.GetProperty("check").GetProperty("files").EnumerateArray().Select(f => f.GetProperty("path").GetString())
            .ShouldBe(["caves/branch-1p.th2", "caves/branch.th", "caves/system.th"]);
        (await JsonAsync($"/{id}/places")).EnumerateArray().Single(p => p.GetProperty("chosen").GetBoolean())
            .GetProperty("file").GetString().ShouldBe("caves/system.th");

        var diff = await JsonAsync($"/{id}/diff");
        diff.GetProperty("truncated").GetBoolean().ShouldBeFalse();
        diff.GetProperty("text").GetString().ShouldNotBeNull().ShouldContain("+  equate 0@branch 4@north");

        var download = await joins.Owner.GetAsync($"{JoinWorld.Route}/{id}/download");
        download.StatusCode.ShouldBe(HttpStatusCode.OK);
        download.Content.Headers.ContentDisposition!.FileName!.Trim('"').ShouldBe($"join-{joins.Commit[..8]}.zip");
        download.Headers.CacheControl!.NoStore.ShouldBeTrue();
        using var zip = new ZipArchive(await download.Content.ReadAsStreamAsync());
        zip.Entries.Select(e => e.FullName).ShouldBe(
            ["changed-files/caves/branch-1p.th2", "changed-files/caves/branch.th", "changed-files/caves/system.th", "join.patch", "README.txt"], ignoreOrder: true);

        // The repository's own files are as they were, and the audit says who took a copy.
        joins.Repository.Git("rev-parse", "HEAD").ShouldBe(before);
        joins.Repository.Git("status", "--porcelain").ShouldBeEmpty();
        (await joins.Rights.DbAsync(db => db.AuditEntries.CountAsync(a => a.Action == AuditActions.PipelineJoinDownloaded && a.EntityId == id.ToString()))).ShouldBe(1);
    }

    [Fact]
    public async Task The_same_two_have_one_open_join_and_a_person_only_so_many()
    {
        var id = await joins.PreparedAsync();

        var again = await joins.PostAsync();
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid().ShouldBe(id);
        (await joins.Owner.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{joins.UploadId}/join-targets"))
            .EnumerateArray().ShouldHaveSingleItem().GetProperty("joinId").GetGuid().ShouldBe(id);
        (await JsonAsync($"/uploads?projectId={joins.LinkId}")).EnumerateArray().ShouldHaveSingleItem().GetProperty("joinId").GetGuid().ShouldBe(id);

        HttpResponseMessage last;
        var made = 1;
        do
        {
            last = await joins.PostAsync(uploadId: await joins.UploadAsync(joins.CaveId, JoinSurveys.New + $"# {made}\n"));
            made++;
        }
        while (last.StatusCode == HttpStatusCode.Accepted && made < 30);

        last.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(last)).ShouldBe("pipeline_join.too_many_open");
        (await joins.Owner.DeleteAsync($"{JoinWorld.Route}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await joins.PostAsync()).StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task A_change_made_from_an_older_revision_is_refused_and_a_check_overtaken_does_nothing()
    {
        var id = await joins.PreparedAsync();
        var revision = (await joins.GetAsync(id)).GetProperty("revision").GetInt32();

        (await joins.PutAsync(id, revision, JoinSurveys.Request() with { Nest = true })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var late = await joins.PutAsync(id, revision, JoinSurveys.Request());
        late.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(late)).ShouldBe("pipeline_join.out_of_date");

        // The first check is still queued when the request is changed again: only the second counts.
        (await joins.PutAsync(id, revision + 1, JoinSurveys.Request())).StatusCode.ShouldBe(HttpStatusCode.OK);
        await joins.RunJobsAsync();
        var done = await joins.GetAsync(id);
        done.GetProperty("check").GetProperty("revision").GetInt32().ShouldBe(revision + 2);
        done.GetProperty("check").GetProperty("choices").GetProperty("place").GetProperty("survey").GetString().ShouldBe("system");
    }

    [Theory]
    [InlineData("""{"revision":1,"request":{"version":1,"ties":[]}}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"revision":1,"request":{"version":1,"ties":[{"kind":"equate","stations":[{"side":"new","name":"0@branch"},{"side":"project","name":"4@north.system"}]}],"comment":"a\nsource b"}}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"revision":1,"request":{"version":1,"run":"rm"}}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"revision":1}""", HttpStatusCode.BadRequest)]
    public async Task A_request_of_the_wrong_form_is_refused_and_nothing_changes(string body, HttpStatusCode status)
    {
        var id = await joins.PreparedAsync();

        var answer = await joins.Owner.PutAsync($"{JoinWorld.Route}/{id}/request", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        answer.StatusCode.ShouldBe(status, await answer.Content.ReadAsStringAsync());
        (await joins.GetAsync(id)).GetProperty("revision").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task What_a_check_finds_stops_the_trial_and_the_download()
    {
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id);

        var stopped = await joins.CheckedAsync(id, new JoinRequest(Ties: [JoinSurveys.Equate(JoinSurveys.Ours("0@branch"), JoinSurveys.Theirs("9@north.system"))]));

        stopped.GetProperty("check").GetProperty("findings").EnumerateArray().ShouldContain(f => f.GetProperty("code").GetString() == JoinCodes.StationUnknown);
        stopped.GetProperty("canDownload").GetBoolean().ShouldBeFalse();
        stopped.GetProperty("cannotTryCode").GetString().ShouldBe("pipeline_join.stopped");
        foreach (var answer in new[] { await joins.Owner.PostAsync($"{JoinWorld.Route}/{id}/trial", null), await joins.Owner.GetAsync($"{JoinWorld.Route}/{id}/download"), await joins.Owner.GetAsync($"{JoinWorld.Route}/{id}/diff") })
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe("pipeline_join.stopped");
        }

        File.Exists(Path.Combine(FolderOf(id), PipelineJoinFolders.ChangeFile)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_newer_commit_is_read_when_asked_and_the_same_request_is_checked_on_it()
    {
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id);
        var newer = joins.Repository.Commit(("caves/north.th", JoinSurveys.North.Replace("3 4 6.0", "3 four 6.0", StringComparison.Ordinal)));

        var soon = await joins.Owner.PostAsJsonAsync($"{JoinWorld.Route}/{id}/refresh", new { });
        soon.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(soon)).ShouldBe("pipeline_join.too_soon");
        await joins.AMinuteLaterAsync(id);
        (await joins.Owner.PostAsJsonAsync($"{JoinWorld.Route}/{id}/refresh", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await joins.RunJobsAsync();

        var read = await joins.GetAsync(id);
        read.GetProperty("commit").GetString().ShouldBe(newer);
        read.GetProperty("request").GetProperty("ties").GetArrayLength().ShouldBe(1);
        read.GetProperty("check").GetProperty("findings").EnumerateArray()
            .ShouldContain(f => f.GetProperty("code").GetString() == JoinCodes.StationUnknown && f.GetProperty("field").GetString() == "ties[0]");
        read.GetProperty("canDownload").GetBoolean().ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_read_of_another_branch_or_address_is_neither_tried_nor_handed_over(bool branch)
    {
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id);
        await joins.Rights.DbAsync(db => branch
            ? db.PipelineProjects.Where(p => p.Id == joins.LinkId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Branch, "gone"))
            : db.PipelineProjects.Where(p => p.Id == joins.LinkId).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.RepositoryUrl, p => p.RepositoryUrl + "-gone")
                .SetProperty(p => p.SourceChangedAt, DateTimeOffset.UtcNow)));
        await ShouldBeRefusedAsync();

        // The new one cannot be read. The join still holds the old commit and says so, also once the
        // same request is checked on it again.
        await joins.AMinuteLaterAsync(id);
        (await joins.Owner.PostAsJsonAsync($"{JoinWorld.Route}/{id}/refresh", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await joins.RunJobsAsync();
        (await joins.GetAsync(id)).GetProperty("state").GetString().ShouldBe("failed");
        var soon = await joins.Owner.PostAsJsonAsync($"{JoinWorld.Route}/{id}/refresh", new { });
        (await PipelineRightsWorld.CodeAsync(soon)).ShouldBe("pipeline_join.too_soon");
        (await joins.CheckedAsync(id)).GetProperty("state").GetString().ShouldBe("checked");
        await ShouldBeRefusedAsync();

        async Task ShouldBeRefusedAsync()
        {
            var read = await joins.GetAsync(id);
            read.GetProperty("commit").GetString().ShouldBe(joins.Commit);
            read.GetProperty("canTry").GetBoolean().ShouldBeFalse();
            read.GetProperty("canDownload").GetBoolean().ShouldBeFalse();
            read.GetProperty("cannotTryCode").GetString().ShouldBe("pipeline_join.repository_changed");
            foreach (var answer in new[] { await joins.Owner.PostAsync($"{JoinWorld.Route}/{id}/trial", null), await joins.Owner.GetAsync($"{JoinWorld.Route}/{id}/download"), await joins.Owner.GetAsync($"{JoinWorld.Route}/{id}/diff") })
            {
                answer.StatusCode.ShouldBe(HttpStatusCode.Conflict);
                (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe("pipeline_join.repository_changed");
            }
        }
    }

    [Fact]
    public async Task A_survey_that_would_end_the_process_or_reads_outside_itself_fails_with_its_code()
    {
        async Task<string?> FailedAsync(string text)
        {
            var id = await joins.PreparedAsync(uploadId: await joins.UploadAsync(joins.CaveId, text));
            var read = await joins.GetAsync(id);
            read.GetProperty("state").GetString().ShouldBe("failed");
            return read.GetProperty("errorCode").GetString();
        }

        (await FailedAsync(string.Concat(Enumerable.Repeat("survey a\n", 10_000)))).ShouldBe(JoinCodes.TooDeep);
        (await FailedAsync(JoinSurveys.New.Replace("  # map branch-plan", "  input /etc/hostname\n  # map branch-plan", StringComparison.Ordinal)))
            .ShouldBe(JoinCodes.OutsideReference);
        (await FailedAsync("survey a\nendsurvey\n")).ShouldBe(JoinCodes.NoStations);
    }

    [Fact]
    public async Task A_reading_that_ended_with_the_application_is_begun_again_only_when_asked_for_and_only_once()
    {
        Task<PipelineJoin> RowAsync(Guid id) => joins.Rights.DbAsync(db => db.PipelineJoins.AsNoTracking().SingleAsync(j => j.Id == id));

        // As the row is left when the process goes in the middle of the reading its job is queued for.
        async Task<string?> LostAsync(Guid id)
        {
            await joins.Rights.DbAsync(db => db.PipelineJoins.Where(j => j.Id == id).ExecuteUpdateAsync(s => s.SetProperty(j => j.ReadingSince, DateTimeOffset.UtcNow)));
            await joins.RunJobsAsync();
            var row = await RowAsync(id);
            (row.State, row.ReadingSince).ShouldBe((PipelineJoinState.Failed, null));
            return row.ErrorCode;
        }

        async Task RefreshAsync(Guid id)
        {
            await joins.AMinuteLaterAsync(id);
            (await joins.Owner.PostAsJsonAsync($"{JoinWorld.Route}/{id}/refresh", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // A reading that ends leaves no mark, nor does one that is refused.
        var refused = await RowAsync(await joins.PreparedAsync(uploadId: await joins.UploadAsync(joins.CaveId, string.Concat(Enumerable.Repeat("survey a\n", 10_000)))));
        (refused.ErrorCode, refused.ReadingSince, refused.Interruptions).ShouldBe((JoinCodes.TooDeep, null, 0));

        // Lost once, it is not carried on by itself; asked for again it is read, and the count begins anew.
        var started = await joins.PostAsync();
        var id = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await LostAsync(id)).ShouldBe(JoinCodes.Interrupted);
        (await joins.Rights.DbAsync(db => db.PipelineJoinStations.AnyAsync(s => s.JoinId == id))).ShouldBeFalse();
        await RefreshAsync(id);
        await joins.RunJobsAsync();
        var row = await RowAsync(id);
        (row.State, row.ReadingSince, row.Interruptions).ShouldBe((PipelineJoinState.Ready, null, 0));

        // The check is a reading like any other. Lost twice in a row, no asking helps.
        (await joins.PutAsync(id, row.Revision, JoinSurveys.Request())).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await LostAsync(id)).ShouldBe(JoinCodes.Interrupted);
        await RefreshAsync(id);
        (await LostAsync(id)).ShouldBe(JoinCodes.InterruptedTwice);
        for (var i = 0; i < 2; i++)
        {
            await RefreshAsync(id);
            await joins.RunJobsAsync();
            (await RowAsync(id)).ErrorCode.ShouldBe(JoinCodes.InterruptedTwice);
        }

        // The same request sent again is the same reading; another one is read.
        (await joins.PutAsync(id, (await RowAsync(id)).Revision, JoinSurveys.Request())).StatusCode.ShouldBe(HttpStatusCode.OK);
        await joins.RunJobsAsync();
        (await RowAsync(id)).ErrorCode.ShouldBe(JoinCodes.InterruptedTwice);
        (await joins.PutAsync(id, (await RowAsync(id)).Revision, JoinSurveys.Request() with { Comment = "another try" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await joins.RunJobsAsync();
        row = await RowAsync(id);
        (row.State, row.Interruptions).ShouldBe((PipelineJoinState.Checked, 0));
    }

    [Fact]
    public async Task A_join_whose_time_is_over_goes_with_its_files_its_stations_and_its_trials()
    {
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id);
        var trial = await joins.TriedAsync(id);
        Directory.Exists(FolderOf(id)).ShouldBeTrue();
        await joins.Rights.DbAsync(db => db.PipelineJoins.Where(j => j.Id == id).ExecuteUpdateAsync(s => s.SetProperty(j => j.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));

        (await joins.Owner.GetAsync($"{JoinWorld.Route}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await using (var scope = joins.Rights.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<PipelineJoins>().SweepAsync(CancellationToken.None)).ShouldBe(1);
        }

        await joins.Rights.DbAsync(async db =>
        {
            (await db.PipelineJoins.AnyAsync(j => j.Id == id)).ShouldBeFalse();
            (await db.PipelineJoinStations.AnyAsync(s => s.JoinId == id)).ShouldBeFalse();
            (await db.PipelineRuns.AnyAsync(r => r.Id == trial)).ShouldBeFalse();
        });
        Directory.Exists(FolderOf(id)).ShouldBeFalse();
    }

    [Fact]
    public async Task With_builds_switched_off_nothing_is_read_and_what_is_over_still_goes()
    {
        var over = await joins.PreparedAsync();
        await joins.Rights.DbAsync(db => db.PipelineJoins.Where(j => j.Id == over).ExecuteUpdateAsync(s => s.SetProperty(j => j.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        var waiting = (await (await joins.PostAsync(uploadId: await joins.UploadAsync(joins.CaveId, JoinSurveys.New + "# other\n")))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var services = joins.Rights.Factory.Services;
        using var worker = new PipelineJoinWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Jobs:PollSeconds"] = "1", ["Jobs:SweepSeconds"] = "1" }).Build(),
            Options.Create(new PipelineOptions { Enabled = false }),
            services.GetRequiredService<IOptions<PipelineJoinOptions>>(),
            NullLogger<PipelineJoinWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);
        for (var i = 0; i < 300 && Directory.Exists(FolderOf(over)); i++)
        {
            await Task.Delay(100);
        }

        // Two polls more, in which it would have taken the job that waits.
        await Task.Delay(2500);
        await worker.StopAsync(CancellationToken.None);
        Directory.Exists(FolderOf(over)).ShouldBeFalse();
        (await joins.Rights.DbAsync(db => db.PipelineJoins.Where(j => j.Id == over || j.Id == waiting).Select(j => j.Id).ToListAsync())).ShouldBe([waiting]);
        (await joins.GetAsync(waiting)).GetProperty("state").GetString().ShouldBe("preparing");
    }

    [Fact]
    public async Task An_upload_deleted_takes_its_joins_along_and_the_sweep_the_trial_that_was_under_way()
    {
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id);
        var started = await joins.Owner.PostAsync($"{JoinWorld.Route}/{id}/trial", null);
        started.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var trial = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("runId").GetGuid();

        await joins.Rights.DbAsync(db => db.SurveyUploads.Where(u => u.Id == joins.UploadId).ExecuteDeleteAsync());

        (await joins.Owner.GetAsync($"{JoinWorld.Route}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await joins.Rights.RunBuildAsync(trial);
        (await joins.Rights.DbAsync(db => db.PipelineRuns.Where(r => r.Id == trial).Select(r => r.Status).SingleAsync())).ShouldNotBe(PipelineStatus.Succeeded);
        for (var i = 0; i < 2; i++)
        {
            await using var scope = joins.Rights.Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PipelineJoins>().SweepAsync(CancellationToken.None);
        }

        (await joins.Rights.DbAsync(db => db.PipelineRuns.AnyAsync(r => r.Id == trial))).ShouldBeFalse();
        Directory.Exists(FolderOf(id)).ShouldBeFalse();
    }

    [Fact]
    public async Task Switched_off_there_is_nothing_of_it()
    {
        await using var off = await JoinWorld.CreateAsync(
            postgres.ConnectionString, settings: new Dictionary<string, string?> { ["Pipeline:Joins:Enabled"] = "false" });

        (await off.PostAsync()).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await off.Owner.GetAsync(JoinWorld.Route)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await off.Owner.GetStringAsync($"/api/v1/survey-uploads/{off.UploadId}/join-targets")).ShouldBe("[]");
        (await off.Owner.GetAsync($"/api/v1/survey-uploads/{Guid.CreateVersion7()}/join-targets")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await off.Owner.GetFromJsonAsync<JsonElement>("/api/v1/pipelines/status")).GetProperty("joinsOffered").GetBoolean().ShouldBeFalse();
        (await joins.Owner.GetFromJsonAsync<JsonElement>("/api/v1/pipelines/status")).GetProperty("joinsOffered").GetBoolean().ShouldBeTrue();
    }
}
