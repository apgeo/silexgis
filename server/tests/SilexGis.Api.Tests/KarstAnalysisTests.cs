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
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Karstnet;
using SilexGis.Infrastructure.Persistence;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;

namespace SilexGis.Api.Tests;

/// <summary>
/// The analyses of a passage network somebody asks the karstnet worker for: who may ask, what is
/// handed over, what comes back, and how a run ends that nobody wants any more. The worker is a
/// stand-in on the far side of the shared directory.
/// </summary>
public sealed class KarstAnalysisTests : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Fractal = KarstAnalysisKinds.FractalDimension;
    private const string Between = KarstAnalysisKinds.EquivalentConductance;

    // A loop of four legs with a passage of two leaving it.
    private static readonly CaveVector3[] Positions =
    [
        new(0, 0, 0), new(40, 5, -2), new(45, 50, -6), new(3, 44, -3), new(80, 70, -12), new(130, 60, -20),
    ];

    private static readonly (int From, int To)[] Legs = [(0, 1), (1, 2), (2, 3), (3, 0), (2, 4), (4, 5)];

    private readonly SilexGisApiFactory factory;
    private readonly string connectionString;
    private readonly string filesRoot;
    private readonly string handoffRoot;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];

    private HttpClient admin = null!;
    private HttpClient owner = null!;
    private HttpClient viewer = null!;
    private CannedScanWorker worker = null!;
    private long caveTypeId;

    public KarstAnalysisTests(PostgresFixture postgres)
    {
        connectionString = postgres.ConnectionString;
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-karst-run-{Guid.NewGuid():N}");
        handoffRoot = Path.Combine(filesRoot, "handoff");
        factory = new SilexGisApiFactory(connectionString, Settings("true"), JobWorkers.RemoveFrom);
    }

    private Dictionary<string, string?> Settings(string enabled) => new()
    {
        ["Files:Root"] = filesRoot,
        ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
        ["Karstnet:Enabled"] = enabled,
        ["Karstnet:HandoffRoot"] = handoffRoot,
        ["Karstnet:PickupSeconds"] = "20",
        ["Karstnet:JobTimeoutSeconds"] = "60",
    };

    public async ValueTask InitializeAsync()
    {
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"kan-adm-{suffix}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"kan-own-{suffix}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"kan-read-{suffix}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"kan-adm-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"kan-own-{suffix}@t.local");
        viewer = await AuthHelper.BearerClientAsync(factory, $"kan-read-{suffix}@t.local");
        caveTypeId = await QueryAsync(db => db.CaveTypes.Select(t => t.Id).FirstAsync());

        var handoff = factory.Services.GetRequiredService<KarstnetHandoff>();
        handoff.PollInterval = TimeSpan.FromMilliseconds(20);
        handoff.WithdrawalWait = TimeSpan.FromMilliseconds(500);
        CannedScanWorker.Announce(handoffRoot, [.. KarstAnalysisKinds.All]);
        await File.WriteAllTextAsync(Path.Combine(handoffRoot, "alive"), "");
        worker = new CannedScanWorker(handoffRoot);
    }

    public async ValueTask DisposeAsync()
    {
        // The setting is the installation's, and the classes sharing this database expect its default.
        await RunByAsync("caveEditors");
        await worker.DisposeAsync();
        await factory.DisposeAsync();
        if (Directory.Exists(filesRoot))
        {
            Directory.Delete(filesRoot, recursive: true);
        }
    }

    [Fact]
    public async Task An_editor_asks_the_worker_answers_and_every_reader_sees_the_figure()
    {
        var (cave, _) = await ReadSurveyAsync();
        var asked = await StartAsync(owner, cave, new { kind = Fractal, parameters = new { maxRadius = 5 } });
        asked.GetProperty("status").GetString().ShouldBe("queued");
        asked.GetProperty("mine").GetBoolean().ShouldBeTrue();

        worker.Answer = AnswerAsync;
        await RunAsync(asked);

        var request = worker.Requests.ShouldHaveSingleItem();
        request.GetProperty("step").GetString().ShouldBe(Fractal);
        request.GetProperty("parameters").GetRawText().ShouldBe("""{"seed":1,"maxRadius":5}""");

        var seen = await ListAsync(viewer, cave);
        seen.GetProperty("mayRun").GetBoolean().ShouldBeFalse();
        seen.GetProperty("stations").GetInt32().ShouldBe(Positions.Length);
        seen.GetProperty("kinds").EnumerateArray().Select(k => k.GetProperty("kind").GetString()).ShouldBe(KarstAnalysisKinds.All);
        var shown = seen.GetProperty("analyses").EnumerateArray().ShouldHaveSingleItem();
        shown.GetProperty("status").GetString().ShouldBe("ready");
        shown.GetProperty("mine").GetBoolean().ShouldBeFalse();
        shown.GetProperty("mayDelete").GetBoolean().ShouldBeFalse();
        shown.GetProperty("karstnetVersion").GetString().ShouldBe("test-1.0");
        var result = shown.GetProperty("result");
        result.GetProperty("value").GetDouble().ShouldBe(1.4);
        result.GetProperty("low").GetDouble().ShouldBe(1.3);
        result.GetProperty("curve").GetProperty("points").GetArrayLength().ShouldBe(2);
        Directory.GetFileSystemEntries(Path.Combine(handoffRoot, "jobs")).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_same_question_is_one_run_and_a_failed_one_may_be_asked_again()
    {
        var (cave, _) = await ReadSurveyAsync();
        var first = await StartAsync(owner, cave, new { kind = Fractal });
        // The defaults written out, and by somebody else: the same question.
        var again = await StartAsync(admin, cave, new { kind = Fractal, parameters = new { seed = 1, maxRadius = 10 } });
        Id(again).ShouldBe(Id(first));
        Id(await StartAsync(owner, cave, new { kind = Fractal, parameters = new { seed = 2 } })).ShouldNotBe(Id(first));

        worker.Answer = (directory, _) =>
        {
            CannedScanWorker.Finish(directory, "failed", [], reason: "ZeroDivisionError in karstnet.py:1", tool: "karstnet", toolVersion: "t");
            return Task.CompletedTask;
        };
        await Should.ThrowAsync<KarstnetException>(() => RunAsync(first));
        var failed = await OneAsync(owner, cave, Id(first));
        failed.GetProperty("status").GetString().ShouldBe("failed");
        failed.GetProperty("failureCode").GetString().ShouldBe(KarstnetException.Failed);
        failed.GetRawText().ShouldNotContain("ZeroDivisionError");

        var anew = await StartAsync(owner, cave, new { kind = Fractal });
        Id(anew).ShouldNotBe(Id(first));
        anew.GetProperty("status").GetString().ShouldBe("queued");
    }

    [Theory]
    [InlineData("impossible", "too_few_points", KarstnetException.TooFewPoints)]
    [InlineData("impossible", "stations_not_connected", KarstnetException.StationsNotConnected)]
    [InlineData("impossible", "no_trend", KarstnetException.NoTrend)]
    public async Task A_network_with_no_such_figure_is_an_answer_and_not_a_failed_job(string status, string reason, string code)
    {
        var (cave, _) = await ReadSurveyAsync();
        var asked = await StartAsync(owner, cave, new { kind = Fractal });
        worker.Answer = (directory, _) =>
        {
            CannedScanWorker.Finish(directory, status, [], reason: reason, tool: "karstnet", toolVersion: "t");
            return Task.CompletedTask;
        };
        var ended = await RunAsync(asked);
        ended.Status.ShouldBe(ProcessingJobStatus.Succeeded);
        // The notice of a finished job promises a result, and there is none.
        ended.RequestedBy.ShouldBeNull();
        (await OneAsync(owner, cave, Id(asked))).GetProperty("failureCode").GetString().ShouldBe(code);
    }

    [Fact]
    public async Task Chosen_stations_are_handed_over_by_where_they_stand_in_the_network()
    {
        var (cave, model) = await ReadSurveyAsync();
        var asked = await StartAsync(owner, cave, new { kind = Between, parameters = new { fromStation = "s5", toStation = "s1" } });
        JsonElement stations = default;
        worker.Answer = async (directory, request) =>
        {
            stations = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "network.json"))).RootElement.GetProperty("stations").Clone();
            await AnswerAsync(directory, request);
        };
        await RunAsync(asked);

        var parameters = worker.Requests.ShouldHaveSingleItem().GetProperty("parameters");
        double X(string end) => Math.Round(stations[parameters.GetProperty(end).GetInt32()][0].GetDouble(), 6);
        // One order for both directions, so the way back is the same question.
        X("from").ShouldBe(Positions[1].X);
        X("to").ShouldBe(Positions[5].X);
        Id(await StartAsync(owner, cave, new { kind = Between, parameters = new { fromStation = "s1", toStation = "s5" } })).ShouldBe(Id(asked));

        var unknown = await PostAsync(owner, cave, new { kind = Between, parameters = new { fromStation = "s1", toStation = "nowhere" } });
        await ShouldRefuseAsync(unknown, HttpStatusCode.BadRequest, "karst_analysis.station_unknown");
        model.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task A_reader_kept_from_the_caves_position_sees_the_figure_and_not_the_stations()
    {
        var (cave, _) = await ReadSurveyAsync(locationProtected: true);
        await StartAsync(owner, cave, new { kind = Between, parameters = new { fromStation = "s0", toStation = "s5" } });
        await RunByAsync("caveReaders");

        (await ListAsync(owner, cave)).GetRawText().ShouldContain("s5");
        var seen = await ListAsync(viewer, cave);
        seen.GetProperty("mayRun").GetBoolean().ShouldBeTrue();
        seen.GetProperty("mayPickStations").GetBoolean().ShouldBeFalse();
        seen.GetProperty("surveyModelId").ValueKind.ShouldBe(JsonValueKind.Null);
        seen.GetProperty("analyses").GetArrayLength().ShouldBe(1);
        seen.GetRawText().ShouldNotContain("\"s0\"");
        seen.GetRawText().ShouldNotContain("\"s5\"");

        // Refused alike whether the names exist or not.
        foreach (var name in new[] { "s1", "nowhere" })
        {
            await ShouldRefuseAsync(
                await PostAsync(viewer, cave, new { kind = Between, parameters = new { fromStation = "s0", toStation = name } }),
                HttpStatusCode.Forbidden, "access.forbidden");
        }

        // What names no station is open to them.
        await StartAsync(viewer, cave, new { kind = Fractal });
    }

    [Fact]
    public async Task Who_may_ask_is_the_installations_choice()
    {
        var (cave, _) = await ReadSurveyAsync();
        async Task<(bool Admin, bool Owner, bool Viewer)> MayAsync()
        {
            async Task<bool> Of(HttpClient client, int seed)
            {
                var may = (await ListAsync(client, cave)).GetProperty("mayRun").GetBoolean();
                var answer = await PostAsync(client, cave, new { kind = Fractal, parameters = new { seed } });
                answer.StatusCode.ShouldBe(may ? HttpStatusCode.OK : HttpStatusCode.Forbidden);
                return may;
            }

            return (await Of(admin, 1), await Of(owner, 2), await Of(viewer, 3));
        }

        (await MayAsync()).ShouldBe((true, true, false));
        await RunByAsync("administrators");
        (await MayAsync()).ShouldBe((true, false, false));
        await RunByAsync("caveReaders");
        (await MayAsync()).ShouldBe((true, true, true));

        (await owner.PutAsJsonAsync("/api/v1/admin/settings/karst-analyses", new { runBy = "caveReaders" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.PutAsJsonAsync("/api/v1/admin/settings/karst-analyses", new { runBy = "anybody" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PutAsJsonAsync("/api/v1/admin/settings/karst-analyses", new { })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync($"/api/v1/caves/{cave}/karst-analyses")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await PostAsync(anonymous, cave, new { kind = Fractal })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_cave_the_caller_may_not_read_has_no_analyses_to_speak_of()
    {
        var (cave, _) = await ReadSurveyAsync(visibility: "private");
        var asked = await StartAsync(owner, cave, new { kind = Fractal });
        await RunByAsync("caveReaders");
        await ShouldRefuseAsync(await viewer.GetAsync($"/api/v1/caves/{cave}/karst-analyses"), HttpStatusCode.NotFound, "cave.not_found");
        await ShouldRefuseAsync(await PostAsync(viewer, cave, new { kind = Fractal }), HttpStatusCode.NotFound, "cave.not_found");
        await ShouldRefuseAsync(await viewer.DeleteAsync($"/api/v1/caves/{cave}/karst-analyses/{Id(asked)}"), HttpStatusCode.NotFound, "cave.not_found");
    }

    [Fact]
    public async Task Bad_parameters_are_refused_by_name()
    {
        var (cave, _) = await ReadSurveyAsync();
        async Task<string> Refused(object body)
        {
            var answer = await PostAsync(owner, cave, body);
            answer.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            return await answer.Content.ReadAsStringAsync();
        }

        (await Refused(new { kind = "reference-figures" })).ShouldContain("kind", Case.Insensitive);
        (await Refused(new { kind = Fractal, parameters = new { walks = 500 } })).ShouldContain("walks", Case.Insensitive);
        (await Refused(new { kind = Between })).ShouldContain("fromStation", Case.Insensitive);
        worker.Taken.ShouldBe(0);
    }

    [Fact]
    public async Task Deleting_a_run_calls_it_off_and_only_the_asker_or_an_editor_may()
    {
        var (cave, _) = await ReadSurveyAsync();
        var asked = await StartAsync(owner, cave, new { kind = Fractal });
        var route = $"/api/v1/caves/{cave}/karst-analyses/{Id(asked)}";
        (await viewer.DeleteAsync(route)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Deleted while the worker has it: the worker is told to stop, and the job ends quietly.
        var stopped = new TaskCompletionSource();
        worker.Answer = async (directory, _) =>
        {
            (await OneAsync(viewer, cave, Id(asked))).GetProperty("status").GetString().ShouldBe("running");
            (await owner.DeleteAsync(route)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            while (!File.Exists(Path.Combine(directory, "cancel")) && Directory.Exists(directory))
            {
                await Task.Delay(20);
            }

            stopped.SetResult();
        };
        var ended = await RunAsync(asked);
        ended.Status.ShouldBe(ProcessingJobStatus.Succeeded);
        ended.RequestedBy.ShouldBeNull();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
        (await ListAsync(owner, cave)).GetProperty("analyses").GetArrayLength().ShouldBe(0);
        (await owner.DeleteAsync(route)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task With_no_worker_running_the_run_waits_to_be_tried_again()
    {
        var (cave, _) = await ReadSurveyAsync();
        var asked = await StartAsync(owner, cave, new { kind = Fractal });
        (await ListAsync(owner, cave)).GetProperty("workerRunning").GetBoolean().ShouldBeTrue();
        File.Delete(Path.Combine(handoffRoot, "alive"));
        (await ListAsync(owner, cave)).GetProperty("workerRunning").GetBoolean().ShouldBeFalse();
        await Should.ThrowAsync<TimeoutException>(() => RunAsync(asked));
        (await OneAsync(owner, cave, Id(asked))).GetProperty("status").GetString().ShouldBe("queued");
    }

    [Fact]
    public async Task Reading_the_survey_again_takes_the_analyses_of_the_old_network_with_it()
    {
        var (cave, model) = await ReadSurveyAsync();
        await StartAsync(owner, cave, new { kind = Fractal });
        await QueryAsync(async db =>
        {
            db.ProcessingJobs.Add(new ProcessingJob
            {
                Kind = ProcessingJobKinds.SurveyGraph,
                Payload = JsonSerializer.Serialize(new SurveyGraphPayload(model), JsonSerializerOptions.Web),
            });
            return await db.SaveChangesAsync();
        });
        await RunReadingAsync(model);
        var after = await ListAsync(owner, cave);
        after.GetProperty("measured").GetBoolean().ShouldBeTrue();
        after.GetProperty("analyses").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task One_account_cannot_fill_the_queue()
    {
        var (cave, _) = await ReadSurveyAsync();
        for (var seed = 0; seed < 10; seed++)
        {
            await StartAsync(owner, cave, new { kind = Fractal, parameters = new { seed } });
        }

        await ShouldRefuseAsync(
            await PostAsync(owner, cave, new { kind = Fractal, parameters = new { seed = 10 } }),
            HttpStatusCode.Conflict, "karst_analysis.too_many_waiting");
        await StartAsync(admin, cave, new { kind = Fractal, parameters = new { seed = 10 } });
    }

    [Fact]
    public async Task A_long_analysis_is_started_only_by_somebody_who_was_told_and_an_endless_one_by_nobody()
    {
        var (cave, model) = await ReadSurveyAsync();
        // The size is all the guard goes by, so it stands in for a survey of that many stations.
        Task Size(int stations) => QueryAsync(db => db.SurveyTopologies
            .Where(t => t.SurveyModelId == model).ExecuteUpdateAsync(s => s.SetProperty(t => t.NodeCount, stations)));

        await Size(9_000);
        await ShouldRefuseAsync(
            await PostAsync(owner, cave, new { kind = KarstAnalysisKinds.ConductanceExponent, confirmed = true }),
            HttpStatusCode.UnprocessableEntity, "karst_analysis.too_large");

        // This installation lets a job run for a minute, so past a minute is too long outright.
        await Size(4_000);
        await ShouldRefuseAsync(
            await PostAsync(owner, cave, new { kind = Fractal, confirmed = true }), HttpStatusCode.UnprocessableEntity, "karst_analysis.too_large");

        var longer = Settings("true");
        longer["Karstnet:JobTimeoutSeconds"] = "3600";
        await using var patient = new SilexGisApiFactory(connectionString, longer, JobWorkers.RemoveFrom);
        using var there = await AuthHelper.BearerClientAsync(patient, $"kan-own-{suffix}@t.local");
        var told = await PostAsync(there, cave, new { kind = Fractal });
        told.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await told.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe("karst_analysis.confirm_long_run");
        problem.GetProperty("estimatedSeconds").GetDouble().ShouldBeGreaterThan(60);
        var accepted = await StartAsync(there, cave, new { kind = Fractal, confirmed = true });

        // Asked again after it failed, and turned away for want of the second yes: the failure is still there.
        await QueryAsync(db => db.KarstAnalyses.ExecuteUpdateAsync(s => s
            .SetProperty(a => a.Status, KarstAnalysisStatus.Failed).SetProperty(a => a.FailureCode, KarstnetException.TimeLimit)));
        await ShouldRefuseAsync(
            await PostAsync(there, cave, new { kind = Fractal }), HttpStatusCode.Conflict, "karst_analysis.confirm_long_run");
        (await OneAsync(owner, cave, Id(accepted))).GetProperty("failureCode").GetString().ShouldBe(KarstnetException.TimeLimit);
    }

    [Fact]
    public async Task Requests_that_arrive_together_do_not_pass_the_limit_together()
    {
        var (cave, _) = await ReadSurveyAsync();
        var answers = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(seed => PostAsync(owner, cave, new { kind = Fractal, parameters = new { seed } })));
        answers.Count(a => a.StatusCode == HttpStatusCode.OK).ShouldBe(10);
        answers.Count(a => a.StatusCode == HttpStatusCode.Conflict).ShouldBe(6);
    }

    [Fact]
    public async Task Two_names_of_one_point_are_told_from_a_station_off_the_passages()
    {
        var (cave, _) = await ReadSurveyAsync(twin: true);
        var asked = await StartAsync(owner, cave, new { kind = Between, parameters = new { fromStation = "s1", toStation = "twin" } });
        (await RunAsync(asked)).Status.ShouldBe(ProcessingJobStatus.Succeeded);
        worker.Requests.ShouldBeEmpty();
        (await OneAsync(owner, cave, Id(asked))).GetProperty("failureCode").GetString().ShouldBe(KarstnetException.SamePlace);
    }

    [Fact]
    public async Task What_nothing_will_finish_is_ended()
    {
        var (cave, _) = await ReadSurveyAsync();
        var stranded = await StartAsync(owner, cave, new { kind = Fractal });
        var waiting = await StartAsync(owner, cave, new { kind = Fractal, parameters = new { seed = 2 } });
        await QueryAsync(async db =>
        {
            var jobs = await db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.KarstAnalysisRun).OrderBy(j => j.Id).ToListAsync();
            var ended = jobs.Single(j => j.Payload.Contains(Id(stranded).ToString()));
            ended.Status = ProcessingJobStatus.Failed;
            await db.KarstAnalyses.Where(a => a.Id == Id(stranded)).ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, KarstAnalysisStatus.Running).SetProperty(a => a.ProcessingJobId, ended.Id));
            return await db.SaveChangesAsync();
        });

        // A run whose job is over.
        (await QueryAsync(db => KarstAnalysisCleanup.CloseStrandedAsync(db, DateTime.UtcNow, default))).ShouldBe(1);
        (await OneAsync(owner, cave, Id(stranded))).GetProperty("status").GetString().ShouldBe("failed");
        (await OneAsync(owner, cave, Id(waiting))).GetProperty("status").GetString().ShouldBe("queued");

        // The worker switched off for good.
        (await QueryAsync(db => KarstAnalysisCleanup.CloseUnfinishedAsync(db, DateTime.UtcNow, default))).ShouldBe(1);
        var closed = await OneAsync(owner, cave, Id(waiting));
        closed.GetProperty("failureCode").GetString().ShouldBe(KarstAnalysisRunHandler.NoWorkerCode);
        // Its job, run after all once the worker is back, does not bring it to life again.
        worker.Answer = AnswerAsync;
        await RunAsync(waiting);
        (await OneAsync(owner, cave, Id(waiting))).GetProperty("status").GetString().ShouldBe("failed");
    }

    [Fact]
    public async Task Without_the_worker_nothing_can_be_asked_and_earlier_results_stay_readable()
    {
        var (cave, _) = await ReadSurveyAsync();
        var asked = await StartAsync(owner, cave, new { kind = Fractal });
        worker.Answer = AnswerAsync;
        await RunAsync(asked);

        await using var without = new SilexGisApiFactory(connectionString, Settings("false"), JobWorkers.RemoveFrom);
        using var there = await AuthHelper.BearerClientAsync(without, $"kan-own-{suffix}@t.local");
        var seen = await ListAsync(there, cave);
        seen.GetProperty("enabled").GetBoolean().ShouldBeFalse();
        seen.GetProperty("mayRun").GetBoolean().ShouldBeFalse();
        seen.GetProperty("analyses").GetArrayLength().ShouldBe(1);
        await ShouldRefuseAsync(await PostAsync(there, cave, new { kind = Fractal }), HttpStatusCode.Conflict, "karstnet.not_enabled");
    }

    [Fact]
    public async Task A_cave_with_no_survey_is_answered_and_cannot_be_analysed()
    {
        var cave = await CreateCaveAsync("authenticated", false);
        (await ListAsync(viewer, cave)).GetProperty("measured").GetBoolean().ShouldBeFalse();
        await ShouldRefuseAsync(await PostAsync(owner, cave, new { kind = Fractal }), HttpStatusCode.Conflict, "karst_analysis.not_measured");
    }

    private static Task AnswerAsync(string directory, JsonElement request)
    {
        CannedScanWorker.Finish(
            directory,
            "ok",
            [],
            new
            {
                value = 1.4,
                low = 1.3,
                high = 1.5,
                confidence = 0.95,
                stations = 6,
                stationsUsed = 6,
                legsUsed = 6,
                pieces = 1,
                curve = new { points = new[] { new { x = 1.0, y = 6.0 }, new { x = 2.0, y = 3.0 } }, fitFrom = 0, fitTo = 2, slope = -1.4, intercept = 0.8 },
            },
            tool: "karstnet",
            toolVersion: "test-1.0");
        return Task.CompletedTask;
    }

    private async Task RunByAsync(string who)
    {
        var saved = await admin.PutAsJsonAsync("/api/v1/admin/settings/karst-analyses", new { runBy = who });
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("karstAnalyses").GetProperty("runBy").GetString().ShouldBe(who);
    }

    private static Guid Id(JsonElement analysis) => analysis.GetProperty("id").GetGuid();

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, Guid cave, object body) =>
        client.PostAsJsonAsync($"/api/v1/caves/{cave}/karst-analyses", body);

    private static async Task<JsonElement> StartAsync(HttpClient client, Guid cave, object body)
    {
        var answer = await PostAsync(client, cave, body);
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());
        return await answer.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<JsonElement> ListAsync(HttpClient client, Guid cave) =>
        client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{cave}/karst-analyses");

    private static async Task<JsonElement> OneAsync(HttpClient client, Guid cave, Guid id) =>
        (await ListAsync(client, cave)).GetProperty("analyses").EnumerateArray().Single(a => Id(a) == id);

    private static async Task ShouldRefuseAsync(HttpResponseMessage answer, HttpStatusCode status, string code)
    {
        var body = await answer.Content.ReadAsStringAsync();
        answer.StatusCode.ShouldBe(status, body);
        JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().ShouldBe(code);
    }

    private async Task<ProcessingJob> RunAsync(JsonElement analysis)
    {
        var job = (await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.KarstAnalysisRun))
            .Single(j => JsonSerializer.Deserialize<KarstAnalysisPayload>(j.Payload, JsonSerializerOptions.Web)?.KarstAnalysisId == Id(analysis));
        return await QueuedJob.RunAsync(factory.Services, job.Id);
    }

    private async Task<Guid> CreateCaveAsync(string visibility, bool locationProtected)
    {
        var created = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Analysed Cave {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility,
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<(Guid Cave, Guid Model)> ReadSurveyAsync(string visibility = "authenticated", bool locationProtected = false, bool twin = false)
    {
        var cave = await CreateCaveAsync(visibility, locationProtected);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(LoxWriter.Write(new CaveModel
        {
            SourceFormat = CaveSourceFormat.Lox,
            Stations =
            [
                .. Positions.Select((p, i) => new CaveStation { Id = (uint)(i + 1), Name = $"s{i}", Position = p }),
                // A second name for where s1 stands, as where two surveys were joined.
                .. twin ? [new CaveStation { Id = 100, Name = "twin", Position = Positions[1] }] : Array.Empty<CaveStation>(),
            ],
            Shots =
            [
                .. Legs.Select(l => new CaveShot { FromStationId = (uint)(l.From + 1), ToStationId = (uint)(l.To + 1), RawFlags = 0 }),
                .. twin ? [new CaveShot { FromStationId = 100, ToStationId = 6, RawFlags = 0 }] : Array.Empty<CaveShot>(),
            ],
        }));
        file.Headers.ContentType = new("application/octet-stream");
        form.Add(file, "file", "Local.lox");
        form.Add(new StringContent("25.5"), "originLongitude");
        form.Add(new StringContent("45.5"), "originLatitude");
        form.Add(new StringContent("1000"), "originHeightM");
        var uploaded = await owner.PostAsync($"/api/v1/caves/{cave}/survey-models", form);
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        var model = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await RunReadingAsync(model);
        return (cave, model);
    }

    private async Task RunReadingAsync(Guid model)
    {
        var mine = (await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.SurveyGraph))
            .First(j => JsonSerializer.Deserialize<SurveyGraphPayload>(j.Payload, JsonSerializerOptions.Web)?.SurveyModelId == model);
        await QueuedJob.RunAsync(factory.Services, mine.Id);
    }

    private async Task<T> QueryAsync<T>(Func<SilexGisDbContext, Task<T>> read)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }
}
