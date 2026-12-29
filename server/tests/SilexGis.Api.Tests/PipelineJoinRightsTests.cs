// SPDX-License-Identifier: AGPL-3.0-or-later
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
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Infrastructure.Pipelines.Joins;

namespace SilexGis.Api.Tests;

/// <summary>
/// Who may join a survey to a repository's project, asked of every route: whoever may edit and build
/// the repository and places every cave of it, for a survey of one of those caves — and a join is its
/// maker's alone.
/// </summary>
/// <remarks>
/// A refusal that must not tell anything is compared with the answer an id that never existed gets,
/// whole. Each account that is refused is let in once the missing piece is given.
/// </remarks>
public sealed class PipelineJoinRightsTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private JoinWorld joins = null!;
    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        joins = await JoinWorld.CreateAsync(postgres.ConnectionString);
        world = joins.Rights;
        await world.AddAsync("worker", GlobalRoles.Viewer);
    }

    public async ValueTask DisposeAsync() => await joins.DisposeAsync();

    /// <summary>Every route of one join, as (method, path below the join, body).</summary>
    private static readonly (HttpMethod Method, string Path, object? Body)[] OwnRoutes =
    [
        (HttpMethod.Get, "", null),
        (HttpMethod.Get, "/stations?side=new", null),
        (HttpMethod.Get, "/places", null),
        (HttpMethod.Put, "/request", new { revision = 1, request = JoinSurveys.Request() }),
        (HttpMethod.Post, "/refresh", new { }),
        (HttpMethod.Get, "/diff", null),
        (HttpMethod.Post, "/trial", null),
        (HttpMethod.Get, "/comparison", null),
        (HttpMethod.Get, "/download", null),
        (HttpMethod.Delete, "", null),
    ];

    private static Task<HttpResponseMessage> AskAsync(HttpClient client, HttpMethod method, string path, object? body) =>
        client.SendAsync(new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) });

    /// <summary>An answer without what names this one request: its status, and its body but for the trace.</summary>
    private static async Task<string> SaidAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (text.Length == 0)
        {
            return $"{(int)response.StatusCode}";
        }

        var members = JsonDocument.Parse(text).RootElement.EnumerateObject()
            .Where(p => p.Name is not ("traceId" or "instance" or "requestId"))
            .Select(p => $"{p.Name}={p.Value}");
        return $"{(int)response.StatusCode} {string.Join(' ', members)}";
    }

    [Fact]
    public async Task Without_a_session_every_route_is_closed()
    {
        var id = await joins.PreparedAsync();
        var anonymous = world.Anonymous;

        foreach (var (method, path, body) in OwnRoutes)
        {
            (await AskAsync(anonymous, method, $"{JoinWorld.Route}/{id}{path}", body)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{method} {path}");
        }

        (await anonymous.GetAsync(JoinWorld.Route)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync($"{JoinWorld.Route}/uploads?projectId={joins.LinkId}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsJsonAsync(JoinWorld.Route, new { uploadId = joins.UploadId, projectId = joins.LinkId })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync($"/api/v1/survey-uploads/{joins.UploadId}/join-targets")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Anothers_join_is_not_there_for_anybody_an_administrator_included()
    {
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id);
        var none = Guid.CreateVersion7();
        await world.AddAsync("editor", GlobalRoles.Editor);

        foreach (var who in new[] { "admin", "editor" })
        {
            foreach (var (method, path, body) in OwnRoutes)
            {
                var asked = await SaidAsync(await AskAsync(world[who].Client, method, $"{JoinWorld.Route}/{id}{path}", body));
                asked.ShouldBe(await SaidAsync(await AskAsync(world[who].Client, method, $"{JoinWorld.Route}/{none}{path}", body)), $"{who} {method} {path}");
                asked.ShouldStartWith("404");
            }

            (await world[who].Client.GetFromJsonAsync<JsonElement>(JoinWorld.Route)).GetArrayLength().ShouldBe(0);
        }

        // Still there, untouched by the attempts, for the one who made it.
        (await joins.GetAsync(id)).GetProperty("state").GetString().ShouldBe("checked");
        (await joins.Owner.GetFromJsonAsync<JsonElement>(JoinWorld.Route)).GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task Joining_needs_the_right_to_edit_the_repository_and_the_right_to_build_it()
    {
        foreach (var actions in new[] { "read", "read, write", "read, execute" })
        {
            await world.GrantOnLinkAsync(joins.LinkId, (world["worker"].Id, actions));

            (await joins.PostAsync("worker")).StatusCode.ShouldBe(HttpStatusCode.Forbidden, actions);
            (await world["worker"].Client.GetAsync($"{JoinWorld.Route}/uploads?projectId={joins.LinkId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden, actions);
            (await TargetsAsync("worker")).ShouldBe(0, actions);
        }

        await world.GrantOnLinkAsync(joins.LinkId, (world["worker"].Id, "read, write, execute"));

        (await TargetsAsync("worker")).ShouldBe(1);
        (await joins.PostAsync("worker")).StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    private async Task<int> TargetsAsync(string who) =>
        (await world[who].Client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{joins.UploadId}/join-targets")).GetArrayLength();

    [Fact]
    public async Task A_survey_whose_cave_the_account_does_not_place_is_not_there()
    {
        await world.GrantOnLinkAsync(joins.LinkId, (world["worker"].Id, "read, write, execute"));
        var hidden = await world.CreateCaveAsync(locationProtected: true);
        var upload = await joins.UploadAsync(hidden);

        var asked = await SaidAsync(await joins.PostAsync("worker", upload));
        asked.ShouldBe(await SaidAsync(await joins.PostAsync("worker", Guid.CreateVersion7())));
        asked.ShouldStartWith("404");
        (await SaidAsync(await world["worker"].Client.GetAsync($"/api/v1/survey-uploads/{upload}/join-targets")))
            .ShouldBe(await SaidAsync(await world["worker"].Client.GetAsync($"/api/v1/survey-uploads/{Guid.CreateVersion7()}/join-targets")));

        // Placed, it is told apart: the repository is not of that cave.
        (await joins.PostAsync(uploadId: upload)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(await joins.PostAsync(uploadId: upload))).ShouldBe("pipeline_join.cave_not_linked");
    }

    [Fact]
    public async Task Whoever_sent_a_survey_and_no_longer_places_its_cave_is_offered_nothing_and_told_no_reason()
    {
        await world.GrantOnLinkAsync(joins.LinkId, (world["worker"].Id, "read, write, execute"));
        var none = await JoinTargetsAsync(await joins.UploadAsync(await world.CreateCaveAsync()));
        none.ShouldBe("[]");

        // Sent while the cave was placed for them, to a cave a repository is linked to.
        await using var other = await JoinWorld.CreateAsync(postgres.ConnectionString, locationProtected: true);
        await other.Rights.AddAsync("worker", GlobalRoles.Viewer);
        var worker = other.Rights["worker"];
        await other.Rights.GrantOnLinkAsync(other.LinkId, (worker.Id, "read, write, execute"));
        await other.Rights.GrantOnCaveAsync(other.CaveId, (worker.Id, "read, write, viewExactLocation", "allow"));
        var sent = await other.UploadAsync(other.CaveId, by: "worker");
        var route = $"/api/v1/survey-uploads/{sent}/join-targets";
        (await worker.Client.GetFromJsonAsync<JsonElement>(route)).GetArrayLength().ShouldBe(1);

        await other.Rights.GrantOnCaveAsync(other.CaveId, (worker.Id, "read, write", "allow"));

        (await worker.Client.GetAsync($"/api/v1/survey-uploads/{sent}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await worker.Client.GetStringAsync(route)).ShouldBe(none);

        // Another's survey of that cave is not there for them, and no other route opens for their own.
        (await SaidAsync(await worker.Client.GetAsync($"/api/v1/survey-uploads/{other.UploadId}/join-targets")))
            .ShouldBe(await SaidAsync(await worker.Client.GetAsync($"/api/v1/survey-uploads/{Guid.CreateVersion7()}/join-targets")));
        (await other.PostAsync("worker", sent)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        async Task<string> JoinTargetsAsync(Guid upload) =>
            await world["worker"].Client.GetStringAsync($"/api/v1/survey-uploads/{upload}/join-targets");
    }

    [Fact]
    public async Task A_repository_with_a_cave_the_account_does_not_place_is_not_there()
    {
        await world.GrantOnLinkAsync(joins.LinkId, (world["worker"].Id, "read, write, execute"));
        (await TargetsAsync("worker")).ShouldBe(1);
        var second = await world.CreateCaveAsync(locationProtected: true);
        await BindAsync(second);

        var asked = await SaidAsync(await joins.PostAsync("worker"));
        asked.ShouldBe(await SaidAsync(await joins.PostAsync("worker", projectId: Guid.CreateVersion7())));
        asked.ShouldStartWith("404");
        (await TargetsAsync("worker")).ShouldBe(0);
        (await world["worker"].Client.GetAsync($"{JoinWorld.Route}/uploads?projectId={joins.LinkId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Whoever places both joins a survey of either.
        (await joins.PostAsync()).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await joins.PostAsync(uploadId: await joins.UploadAsync(second))).StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    private Task BindAsync(Guid caveId) => world.DbAsync(async db =>
    {
        db.PipelineProjectTargets.Add(new PipelineProjectTarget { PipelineProjectId = joins.LinkId, TargetId = "main", CaveFeatureId = caveId });
        await db.SaveChangesAsync();
    });

    [Fact]
    public async Task A_right_taken_away_closes_the_join_at_the_next_request_and_in_its_jobs()
    {
        await world.GrantOnLinkAsync(joins.LinkId, (world["worker"].Id, "read, write, execute"));
        var id = await joins.PreparedAsync("worker");
        (await joins.GetAsync(id, "worker")).GetProperty("state").GetString().ShouldBe("ready");
        (await joins.PutAsync(id, 1, JoinSurveys.Request(), "worker")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await world.GrantOnLinkAsync(joins.LinkId, (world["worker"].Id, "read, write"));
        await joins.RunJobsAsync();

        var none = Guid.CreateVersion7();
        foreach (var (method, path, body) in OwnRoutes.Where(r => r.Method != HttpMethod.Delete))
        {
            (await SaidAsync(await AskAsync(world["worker"].Client, method, $"{JoinWorld.Route}/{id}{path}", body)))
                .ShouldBe(await SaidAsync(await AskAsync(world["worker"].Client, method, $"{JoinWorld.Route}/{none}{path}", body)), $"{method} {path}");
        }

        var kept = await world.DbAsync(db => db.PipelineJoins.AsNoTracking().SingleAsync(j => j.Id == id));
        kept.ErrorCode.ShouldBe(JoinCodes.NoLongerAllowed);
        kept.ChangeSetSha256.ShouldBeNull();

        // What is left behind may still be taken away by the one who made it.
        (await world["worker"].Client.DeleteAsync($"{JoinWorld.Route}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Whoever_may_no_longer_join_or_has_a_locked_account_has_nothing_read_for_them(bool locked)
    {
        var worker = world["worker"].Id;
        await world.GrantOnLinkAsync(joins.LinkId, (worker, "read, write, execute"));
        var started = await joins.PostAsync("worker");
        started.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var id = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await TakeAwayAsync();
        await joins.RunJobsAsync();

        await FailedAsync();
        (await world.DbAsync(db => db.PipelineJoinStations.AnyAsync(s => s.JoinId == id))).ShouldBeFalse();
        Directory.Exists(Folders.Of(id)).ShouldBeFalse();

        // Given back, it is read; taken away again before the check, nothing is checked.
        await GiveBackAsync();
        await joins.AMinuteLaterAsync(id);
        (await world["worker"].Client.PostAsJsonAsync($"{JoinWorld.Route}/{id}/refresh", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await joins.RunJobsAsync();
        var revision = (await joins.GetAsync(id, "worker")).GetProperty("revision").GetInt32();
        (await joins.PutAsync(id, revision, JoinSurveys.Request(), "worker")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await TakeAwayAsync();
        await joins.RunJobsAsync();
        await FailedAsync();

        async Task FailedAsync()
        {
            var kept = await world.DbAsync(db => db.PipelineJoins.AsNoTracking().SingleAsync(j => j.Id == id));
            (kept.State, kept.ErrorCode, kept.ChangeSetSha256).ShouldBe((PipelineJoinState.Failed, JoinCodes.NoLongerAllowed, null));
        }

        Task TakeAwayAsync() => locked ? LockAsync(DateTimeOffset.UtcNow.AddHours(1)) : world.GrantOnLinkAsync(joins.LinkId, (worker, "read, write"));
        Task GiveBackAsync() => locked ? LockAsync(null) : world.GrantOnLinkAsync(joins.LinkId, (worker, "read, write, execute"));
        Task LockAsync(DateTimeOffset? until) => world.DbAsync(db => db.Users.Where(u => u.Id == worker)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, until)));
    }

    private PipelineJoinFolders Folders => world.Factory.Services.GetRequiredService<PipelineJoinFolders>();

    [Theory]
    [InlineData("binned")]
    [InlineData("hidden")]
    [InlineData("linked")]
    public async Task A_cave_that_is_no_longer_placed_closes_the_join_wherever_it_got_to(string how)
    {
        await world.GrantOnLinkAsync(joins.LinkId, (world["worker"].Id, "read, write, execute"));
        var id = await joins.PreparedAsync("worker");
        await joins.CheckedAsync(id, by: "worker");
        var trial = await joins.TrialStartedAsync(id, "worker");
        var compiled = world.Compiler.Calls;

        await (how switch
        {
            "binned" => world.DbAsync(db => db.Features.Where(f => f.Id == joins.CaveId).ExecuteUpdateAsync(s => s.SetProperty(f => f.DeletedAt, DateTimeOffset.UtcNow))),
            "hidden" => ProtectAsync(joins.CaveId),
            _ => BindAsync(await world.CreateCaveAsync(locationProtected: true)),
        });

        var none = Guid.CreateVersion7();
        foreach (var (method, path, body) in OwnRoutes.Where(r => r.Method != HttpMethod.Delete))
        {
            var said = await SaidAsync(await AskAsync(world["worker"].Client, method, $"{JoinWorld.Route}/{id}{path}", body));
            said.ShouldBe(await SaidAsync(await AskAsync(world["worker"].Client, method, $"{JoinWorld.Route}/{none}{path}", body)), $"{method} {path}");
            said.ShouldStartWith("404");
        }

        (await world["worker"].Client.GetFromJsonAsync<JsonElement>(JoinWorld.Route)).GetArrayLength().ShouldBe(0);

        // Nor does the trial that was waiting take the survey into a build.
        await world.RunBuildAsync(trial);
        world.Compiler.Calls.ShouldBe(compiled);
        (await world.DbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.Id == trial).Select(r => r.Status).SingleAsync())).ShouldNotBe(PipelineStatus.Succeeded);
        (await world["worker"].Client.DeleteAsync($"{JoinWorld.Route}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_right_taken_away_while_the_trial_waits_keeps_the_survey_out_of_the_build()
    {
        await world.GrantOnLinkAsync(joins.LinkId, (world["worker"].Id, "read, write, execute"));
        var id = await joins.PreparedAsync("worker");
        await joins.CheckedAsync(id, by: "worker");
        var trial = await joins.TrialStartedAsync(id, "worker");
        var compiled = world.Compiler.Calls;

        await world.GrantOnLinkAsync(joins.LinkId, (world["worker"].Id, "read, write"));
        await world.RunBuildAsync(trial);

        var run = await world.DbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == trial));
        (run.Status, run.ErrorCode).ShouldBe((PipelineStatus.Failed, PipelineFailureSentences.JoinGone));
        world.Compiler.Calls.ShouldBe(compiled);
    }

    [Fact]
    public async Task No_answer_job_notice_or_log_carries_a_coordinate()
    {
        const string number = "500123.5";
        var fix = new JoinTie(JoinTie.Fix, Station: JoinSurveys.Ours("0@branch"), Cs: "UTM34N", X: number, Y: "5100321.5", Z: "812.75");
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id, new JoinRequest(Ties: [fix]));
        var trial = await joins.TriedAsync(id);

        string[] numbers = [number, "5100321.5", "812.75", "24.713596", "46.291847", "5100000"];
        void Clean(string where, string text) => numbers.Where(n => text.Contains(n, StringComparison.Ordinal)).ShouldBeEmpty(where);

        foreach (var side in new[] { "new", "project" })
        {
            Clean("stations", await joins.Owner.GetStringAsync($"{JoinWorld.Route}/{id}/stations?side={side}"));
        }

        var dto = await joins.GetAsync(id);
        Clean("summary", dto.GetProperty("reading").GetRawText() + dto.GetProperty("check").GetRawText());
        Clean("places", await joins.Owner.GetStringAsync($"{JoinWorld.Route}/{id}/places"));
        Clean("list", await joins.Owner.GetStringAsync(JoinWorld.Route));
        Clean("comparison", await joins.Owner.GetStringAsync($"{JoinWorld.Route}/{id}/comparison"));
        Clean("build", await joins.Owner.GetStringAsync($"/api/v1/pipeline-runs/{trial}"));
        await world.DbAsync(async db =>
        {
            Clean("plan", (await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == trial)).Plan!);
            Clean("steps", string.Concat((await db.PipelineStepRuns.AsNoTracking().Where(s => s.PipelineRunId == trial).ToListAsync()).Select(s => s.ResultData + s.ErrorMessage)));
            Clean("jobs", string.Concat((await db.ProcessingJobs.AsNoTracking().ToListAsync()).Select(j => j.Payload + j.Error)));
            var people = world.Accounts.Select(a => a.Id).ToList();
            var notices = await db.Notifications.AsNoTracking()
                .Where(n => people.Contains(n.RecipientUserId) && n.TemplateKey == Domain.Messaging.MessageTemplateCatalog.NotifyPipelineJoinTrialEnded)
                .ToListAsync();
            notices.ShouldHaveSingleItem().RecipientUserId.ShouldBe(world["owner"].Id);
            Clean("notice", notices[0].Placeholders);
            Clean("audit", string.Concat(await db.AuditEntries.AsNoTracking().Where(a => a.EntityType != "SurveyUpload").Select(a => a.Changes).ToListAsync()));
        });

        // The numbers were really there to be found: the maker's own request and the files hold them.
        dto.GetProperty("request").GetRawText().ShouldContain(number);
        (await joins.Owner.GetStringAsync($"{JoinWorld.Route}/{id}/diff")).ShouldContain(number);
    }

    [Fact]
    public async Task A_protected_cave_is_joined_with_its_position_taken_out()
    {
        await using var other = await JoinWorld.CreateAsync(postgres.ConnectionString, locationProtected: true);
        var id = await other.PreparedAsync();
        (await other.GetAsync(id)).GetProperty("reading").GetProperty("caveProtected").GetBoolean().ShouldBeTrue();

        var checkedJoin = await other.CheckedAsync(id);

        checkedJoin.GetProperty("check").GetProperty("choices").GetProperty("ownFixes").GetString().ShouldBe("remove");
        checkedJoin.GetProperty("check").GetProperty("positionInFiles").GetBoolean().ShouldBeTrue();
        (await other.Owner.GetStringAsync($"{JoinWorld.Route}/{id}/diff")).ShouldNotContain("24.713596");
    }

    /// <summary>Protects the cave's place, as its page does.</summary>
    private Task ProtectAsync(Guid caveId) => world.DbAsync(db => db.Features.Where(f => f.Id == caveId)
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, true).SetProperty(f => f.IsProtectedEffective, true)));

    [Theory]
    [InlineData("")]
    [InlineData("/diff")]
    [InlineData("/download")]
    [InlineData("/trial")]
    public async Task Files_made_before_the_cave_was_protected_are_made_again_without_its_position(string asked)
    {
        var id = await joins.PreparedAsync();
        await joins.CheckedAsync(id);
        (await joins.Owner.GetStringAsync($"{JoinWorld.Route}/{id}/diff")).ShouldContain("24.713596");
        await ProtectAsync(joins.CaveId);

        // Whichever route is asked first finds it out.
        var first = await AskAsync(joins.Owner, asked == "/trial" ? HttpMethod.Post : HttpMethod.Get, $"{JoinWorld.Route}/{id}{asked}", null);
        if (asked.Length == 0)
        {
            var read = await first.Content.ReadFromJsonAsync<JsonElement>();
            (read.GetProperty("state").GetString(), read.GetProperty("canDownload").GetBoolean(), read.GetProperty("canTry").GetBoolean())
                .ShouldBe(("checking", false, false));
        }
        else
        {
            first.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await PipelineRightsWorld.CodeAsync(first)).ShouldBe("pipeline_join.not_checked");
        }

        await joins.RunJobsAsync();
        var again = await joins.GetAsync(id);
        again.GetProperty("state").GetString().ShouldBe("checked");
        again.GetProperty("reading").GetProperty("caveProtected").GetBoolean().ShouldBeTrue();
        again.GetProperty("check").GetProperty("choices").GetProperty("ownFixes").GetString().ShouldBe("remove");
        again.GetProperty("canDownload").GetBoolean().ShouldBeTrue();
        (await joins.Owner.GetStringAsync($"{JoinWorld.Route}/{id}/diff")).ShouldNotContain("24.713596");
    }
}
