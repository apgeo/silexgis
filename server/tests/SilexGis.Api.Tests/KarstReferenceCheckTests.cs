// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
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
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Karstnet;
using SilexGis.Infrastructure.Persistence;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;

namespace SilexGis.Api.Tests;

/// <summary>
/// The check of a survey's network figures by karstnet: queued with every reading, answered by a
/// stand-in for the worker on the far side of the shared directory, and told to the people it is for.
/// One test at the end runs the real worker, where its image is on the machine.
/// </summary>
public sealed class KarstReferenceCheckTests : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Version = "2.0-test";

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

    public KarstReferenceCheckTests(PostgresFixture postgres)
    {
        connectionString = postgres.ConnectionString;
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-karst-{Guid.NewGuid():N}");
        handoffRoot = Path.Combine(filesRoot, "handoff");
        factory = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            ["Karstnet:Enabled"] = "true",
            ["Karstnet:HandoffRoot"] = handoffRoot,
            ["Karstnet:PickupSeconds"] = "1",
            ["Karstnet:JobTimeoutSeconds"] = "60",
            ["Karstnet:MaxStations"] = "50",
        }, JobWorkers.RemoveFrom);
    }

    public async ValueTask InitializeAsync()
    {
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"krc-adm-{suffix}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"krc-own-{suffix}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"krc-read-{suffix}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"krc-adm-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"krc-own-{suffix}@t.local");
        viewer = await AuthHelper.BearerClientAsync(factory, $"krc-read-{suffix}@t.local");
        caveTypeId = await QueryAsync(db => db.CaveTypes.Select(t => t.Id).FirstAsync());

        var handoff = factory.Services.GetRequiredService<KarstnetHandoff>();
        handoff.PollInterval = TimeSpan.FromMilliseconds(20);
        handoff.WithdrawalWait = TimeSpan.FromMilliseconds(500);

        Announce(Version);
        worker = new CannedScanWorker(handoffRoot);
    }

    public async ValueTask DisposeAsync()
    {
        await worker.DisposeAsync();
        await factory.DisposeAsync();
        if (Directory.Exists(filesRoot))
        {
            Directory.Delete(filesRoot, recursive: true);
        }
    }

    [Fact]
    public async Task A_reading_is_checked_and_a_reader_of_the_cave_is_told_that_the_figures_are_confirmed()
    {
        var (cave, model) = await ReadSurveyAsync();
        (await TopologyAsync(viewer, cave)).GetProperty("karstnetConfirmation").ValueKind.ShouldBe(JsonValueKind.Null);

        JsonElement network = default;
        worker.Answer = async (directory, request) =>
        {
            request.GetProperty("step").GetString().ShouldBe(KarstReferenceReadingHandler.Step);
            network = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "network.json"))).RootElement.Clone();
            await AnswerFiguresAsync(directory, model);
        };
        await RunCheckAsync(model);

        // The file's own metres, not the longitudes and latitudes the stations are stored as.
        network.GetProperty("stations").EnumerateArray()
            .Select(s => s.EnumerateArray().Select(v => Math.Round(v.GetDouble(), 6)).ToArray())
            .ShouldBe(Positions.Select(p => new[] { p.X, p.Y, p.Z }), ignoreOrder: true);
        network.GetProperty("legs").GetArrayLength().ShouldBe(Legs.Length);

        var confirmed = (await TopologyAsync(viewer, cave)).GetProperty("karstnetConfirmation");
        confirmed.GetProperty("karstnetVersion").GetString().ShouldBe(Version);

        // No copy of the survey stays behind in the shared directory.
        Directory.GetFileSystemEntries(Path.Combine(handoffRoot, "jobs")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_disagreement_is_told_to_administrators_and_not_to_readers()
    {
        var (cave, model) = await ReadSurveyAsync();
        worker.Answer = (directory, _) => AnswerFiguresAsync(directory, model, f => f["reducedGraph.junctionCount"] += 1);
        await RunCheckAsync(model);

        // The reader gets the application's own figure, and no word of the check either way.
        var shown = await TopologyAsync(viewer, cave);
        shown.GetProperty("junctionCount").GetInt32().ShouldBe(1);
        shown.GetProperty("karstnetConfirmation").ValueKind.ShouldBe(JsonValueKind.Null);

        var survey = (await StatusAsync(admin)).GetProperty("surveys").EnumerateArray()
            .Single(s => s.GetProperty("surveyModelId").GetGuid() == model);
        survey.GetProperty("caveId").GetGuid().ShouldBe(cave);
        survey.GetProperty("failureCode").ValueKind.ShouldBe(JsonValueKind.Null);
        var difference = survey.GetProperty("differences").EnumerateArray().ShouldHaveSingleItem();
        difference.GetProperty("figure").GetString().ShouldBe("reducedGraph.junctionCount");
        difference.GetProperty("ours").GetDouble().ShouldBe(1);
        difference.GetProperty("karstnet").GetDouble().ShouldBe(2);
    }

    [Fact]
    public async Task The_status_is_for_whoever_may_read_jobs()
    {
        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync("/api/v1/admin/karstnet")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await viewer.GetAsync("/api/v1/admin/karstnet")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await owner.GetAsync("/api/v1/admin/karstnet")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var status = await StatusAsync(admin);
        status.GetProperty("enabled").GetBoolean().ShouldBeTrue();
        status.GetProperty("workerRunning").GetBoolean().ShouldBeTrue();
        status.GetProperty("karstnetVersion").GetString().ShouldBe(Version);

        // A worker silent for longer than its sign of life lasts is not running, and is still named.
        File.SetLastWriteTimeUtc(Path.Combine(handoffRoot, "alive"), DateTime.UtcNow.AddMinutes(-10));
        status = await StatusAsync(admin);
        status.GetProperty("workerRunning").GetBoolean().ShouldBeFalse();
        status.GetProperty("karstnetVersion").GetString().ShouldBe(Version);
    }

    [Fact]
    public async Task A_network_karstnet_cannot_measure_is_recorded_under_a_code_and_without_the_workers_words()
    {
        var (_, model) = await ReadSurveyAsync();
        worker.Answer = (directory, _) =>
        {
            CannedScanWorker.Finish(directory, "failed", [], reason: "ZeroDivisionError in karstnet.py:1", tool: "karstnet", toolVersion: Version);
            return Task.CompletedTask;
        };
        await RunCheckAsync(model);

        var row = await ReferenceAsync(model);
        row!.Outcome.ShouldBe(KarstReferenceOutcome.Failed);
        row.FailureCode.ShouldBe(KarstnetException.Failed);
        var survey = (await StatusAsync(admin)).GetProperty("surveys").EnumerateArray()
            .Single(s => s.GetProperty("surveyModelId").GetGuid() == model);
        survey.GetProperty("failureCode").GetString().ShouldBe(KarstnetException.Failed);
        survey.GetRawText().ShouldNotContain("ZeroDivisionError");
    }

    [Theory]
    [InlineData("not json", KarstnetException.Unreadable)]
    [InlineData("""{"status":"ok","data":{"figures":{}}}""", KarstnetException.Unreadable)]
    [InlineData("""{"status":"grand"}""", KarstnetException.Unreadable)]
    [InlineData("""{"status":"ok","data":{"figures":{"howard":{"alpha":1e999}}}}""", KarstnetException.Unreadable)]
    [InlineData("""{"status":"refused","reason":"no"}""", KarstnetException.Refused)]
    [InlineData("""{"status":"failed","reason":"the job reached its time limit of 5 s and was stopped"}""", KarstnetException.TimeLimit)]
    public async Task An_answer_that_cannot_be_used_is_never_an_agreement(string answer, string code)
    {
        var (_, model) = await ReadSurveyAsync();
        worker.Answer = (directory, _) => WriteResultAsync(directory, answer);
        await RunCheckAsync(model);

        var row = await ReferenceAsync(model);
        row!.Outcome.ShouldBe(KarstReferenceOutcome.Failed);
        row.FailureCode.ShouldBe(code);
    }

    [Fact]
    public async Task A_link_left_at_the_results_name_is_not_followed()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Making a link needs a right of its own on Windows.");
        }

        var (_, model) = await ReadSurveyAsync();
        var elsewhere = Path.Combine(filesRoot, "elsewhere.json");
        await AnswerFiguresAsync(filesRoot, model);
        File.Move(Path.Combine(filesRoot, "result.json"), elsewhere);
        worker.Answer = (directory, _) =>
        {
            File.CreateSymbolicLink(Path.Combine(directory, "result.json"), elsewhere);
            return Task.CompletedTask;
        };
        await RunCheckAsync(model);

        (await ReferenceAsync(model))!.FailureCode.ShouldBe(KarstnetException.Unreadable);
        File.Exists(elsewhere).ShouldBeTrue();
    }

    [Fact]
    public async Task With_no_worker_running_the_check_waits_in_the_queue_and_records_nothing()
    {
        var (cave, model) = await ReadSurveyAsync();
        File.Delete(Path.Combine(handoffRoot, "alive"));

        // The failure of the surroundings the queue tries again, not a word about this survey.
        await Should.ThrowAsync<TimeoutException>(() => RunCheckAsync(model));
        (await ReferenceAsync(model)).ShouldBeNull();
        worker.Taken.ShouldBe(0);

        // The reading itself did not suffer.
        (await TopologyAsync(viewer, cave)).GetProperty("junctionCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task A_worker_that_takes_nothing_is_given_up_on_and_its_job_removed()
    {
        var (_, model) = await ReadSurveyAsync();
        await Should.ThrowAsync<TimeoutException>(() => RunCheckAsync(model));
        (await ReferenceAsync(model)).ShouldBeNull();
        Directory.GetFileSystemEntries(Path.Combine(handoffRoot, "jobs")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_network_over_the_limit_is_not_handed_over()
    {
        var points = Enumerable.Range(0, 60).Select(i => new CaveVector3(i * 10d, i % 2, 0)).ToArray();
        var (_, model) = await ReadSurveyAsync(points, [.. Enumerable.Range(1, 59).Select(i => (i - 1, i))]);
        await RunCheckAsync(model);

        (await ReferenceAsync(model))!.FailureCode.ShouldBe(KarstnetException.TooLarge);
        worker.Taken.ShouldBe(0);
    }

    [Fact]
    public async Task Reading_a_survey_again_drops_its_check_and_queues_a_new_one()
    {
        var (_, model) = await ReadSurveyAsync();
        worker.Answer = (directory, _) => AnswerFiguresAsync(directory, model);
        await RunCheckAsync(model);
        (await ReferenceAsync(model)).ShouldNotBeNull();

        await ReadAgainAsync(model);
        (await ReferenceAsync(model)).ShouldBeNull();
        (await ChecksOfAsync(model)).Count.ShouldBe(2);

        await RunCheckAsync(model);
        (await ReferenceAsync(model))!.Outcome.ShouldBe(KarstReferenceOutcome.Agrees);
    }

    [Fact]
    public async Task A_check_overtaken_by_a_new_reading_is_dropped()
    {
        var (_, model) = await ReadSurveyAsync();
        worker.Answer = async (directory, _) =>
        {
            // The answer is about figures that are gone by the time it arrives.
            await ReadAgainAsync(model);
            await AnswerFiguresAsync(directory, model, f => f["branches.count"] += 1);
        };
        await RunCheckAsync(model, oldest: true);

        (await ReferenceAsync(model)).ShouldBeNull();
        (await ChecksOfAsync(model)).Count(j => j.Status == ProcessingJobStatus.Queued).ShouldBe(1);
    }

    [Fact]
    public async Task The_sweep_queues_what_was_never_checked_and_what_an_older_release_checked()
    {
        var (_, never) = await ReadSurveyAsync();
        var (_, done) = await ReadSurveyAsync();
        await ExecuteAsync(db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.KarstReferenceReading).ExecuteDeleteAsync());
        await AddAgreementAsync(done, Version);

        await SweepAsync();
        (await ChecksOfAsync(never)).Count.ShouldBe(1);
        (await ChecksOfAsync(done)).ShouldBeEmpty();

        // Again: the one waiting is not queued twice.
        await SweepAsync();
        (await ChecksOfAsync(never)).Count.ShouldBe(1);

        // One karstnet could not measure is tried again: what stopped it may have been a limit since raised.
        await ExecuteAsync(db => db.SurveyTopologyReferences.Where(r => r.SurveyModelId == done)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Outcome, KarstReferenceOutcome.Failed)));
        await SweepAsync();
        (await ChecksOfAsync(done)).Count.ShouldBe(1);
        await ExecuteAsync(db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.KarstReferenceReading).ExecuteDeleteAsync());
        await ExecuteAsync(db => db.SurveyTopologyReferences.Where(r => r.SurveyModelId == done)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Outcome, KarstReferenceOutcome.Agrees)));

        // A worker of another release has everything to check anew.
        Announce("3.0-test");
        await SweepAsync();
        (await ChecksOfAsync(done)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task The_figures_of_one_file_are_not_checked_against_the_next()
    {
        var (_, model) = await ReadSurveyAsync();
        var (_, other) = await ReadSurveyAsync([new(0, 0, 0), new(30, 10, -5)], [(0, 1)]);
        // A new file is in place and not read yet, or could not be read: the figures are the old one's.
        await ExecuteAsync(async db =>
        {
            var next = await db.SurveyModels.Where(m => m.Id == other).Select(m => m.FileId).SingleAsync();
            await db.SurveyModels.Where(m => m.Id == model).ExecuteUpdateAsync(s => s.SetProperty(m => m.FileId, next));
        });
        var legs = 0;
        worker.Answer = async (directory, _) =>
        {
            legs = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "network.json"))).RootElement.GetProperty("legs").GetArrayLength();
            await AnswerFiguresAsync(directory, model);
        };
        await RunCheckAsync(model);

        // What is handed over is the file the figures were measured over.
        legs.ShouldBe(Legs.Length);
        (await ReferenceAsync(model))!.Outcome.ShouldBe(KarstReferenceOutcome.Agrees);
    }

    [Fact]
    public async Task A_worker_killed_under_a_job_is_not_waited_for_and_says_nothing_of_the_survey()
    {
        var (_, model) = await ReadSurveyAsync();
        worker.Answer = (_, _) =>
        {
            File.SetLastWriteTimeUtc(Path.Combine(handoffRoot, "alive"), DateTime.UtcNow.AddMinutes(-10));
            return Task.CompletedTask;
        };
        await Should.ThrowAsync<TimeoutException>(() => RunCheckAsync(model));
        (await ReferenceAsync(model)).ShouldBeNull();
    }

    [Fact]
    public async Task The_lane_leaves_its_queue_alone_until_a_worker_is_there()
    {
        var (_, model) = await ReadSurveyAsync();
        worker.Answer = (directory, _) => AnswerFiguresAsync(directory, model);
        File.Delete(Path.Combine(handoffRoot, "alive"));
        using var lane = new KarstnetJobWorker(
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection([new("Jobs:PollSeconds", "1")]).Build(),
            factory.Services.GetRequiredService<IOptions<KarstnetOptions>>(),
            factory.Services.GetRequiredService<KarstnetHandoff>(),
            TimeProvider.System,
            NullLogger<KarstnetJobWorker>.Instance);
        await lane.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            var waiting = (await ChecksOfAsync(model)).ShouldHaveSingleItem();
            waiting.Status.ShouldBe(ProcessingJobStatus.Queued);
            waiting.Attempts.ShouldBe(0);

            await File.WriteAllTextAsync(Path.Combine(handoffRoot, "alive"), "");
            var until = DateTime.UtcNow.AddSeconds(60);
            while (await ReferenceAsync(model) is null)
            {
                DateTime.UtcNow.ShouldBeLessThan(until, "the lane never took the job up again");
                await Task.Delay(100);
            }
        }
        finally
        {
            await lane.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task What_a_dead_attempt_left_in_the_shared_directory_is_removed()
    {
        var jobs = Path.Combine(handoffRoot, "jobs");
        var left = Path.Combine(jobs, "reference-41");
        Directory.CreateDirectory(left);
        await File.WriteAllTextAsync(Path.Combine(left, "network.json"), "{}");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.KarstReferenceReading)
                .AbandonedAsync(new ProcessingJob { Id = 41, Kind = ProcessingJobKinds.KarstReferenceReading }, CancellationToken.None);
        }

        Directory.Exists(left).ShouldBeFalse();

        // And all of it once the worker is switched off, when nothing comes back for any.
        Directory.CreateDirectory(left);
        factory.Services.GetRequiredService<KarstnetHandoff>().DiscardAll();
        Directory.GetFileSystemEntries(jobs).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_survey_is_named_only_to_somebody_who_may_place_its_cave()
    {
        var mail = $"krc-jobs-{suffix}@t.local";
        var id = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, mail);
        await ExecuteAsync(async db =>
        {
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = id,
                Effect = AccessEffect.Allow,
                Domain = AccessDomain.Jobs,
                Actions = AccessAction.Read,
                ScopeKind = AccessScopeKind.All,
            });
            await db.SaveChangesAsync();
        });
        using var jobsReader = await AuthHelper.BearerClientAsync(factory, mail);
        var (cave, model) = await ReadSurveyAsync(locationProtected: true);
        var (_, open) = await ReadSurveyAsync();
        foreach (var checkedModel in new[] { model, open })
        {
            worker.Answer = (directory, _) => AnswerFiguresAsync(directory, checkedModel, f => f["branches.count"] += 1);
            await RunCheckAsync(checkedModel);
        }

        // The cave itself is open to them; where it lies is not.
        (await jobsReader.GetAsync($"/api/v1/caves/{cave}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var seen = await StatusAsync(jobsReader);
        seen.GetProperty("surveys").EnumerateArray().Select(s => s.GetProperty("surveyModelId").GetGuid()).ShouldContain(open);
        seen.GetRawText().ShouldNotContain(model.ToString());
        seen.GetProperty("hiddenSurveys").GetInt32().ShouldBeGreaterThanOrEqualTo(1);
        (await StatusAsync(admin)).GetRawText().ShouldContain(model.ToString());
    }

    [Fact]
    public async Task An_installation_without_the_worker_queues_no_check_and_offers_no_sweep()
    {
        await using var without = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            ["Karstnet:Enabled"] = "false",
        }, JobWorkers.RemoveFrom);
        using var there = await AuthHelper.BearerClientAsync(without, $"krc-adm-{suffix}@t.local");

        var refused = await there.PostAsync("/api/v1/jobs/karst-reference-backfill", null);
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe("karstnet.not_enabled");
        (await there.GetStringAsync("/api/v1/jobs/sweeps")).ShouldNotContain("karst-reference-backfill");
        var status = await there.GetFromJsonAsync<JsonElement>("/api/v1/admin/karstnet");
        status.GetProperty("enabled").GetBoolean().ShouldBeFalse();

        // With it, the sweep is on the list and starts.
        (await admin.GetStringAsync("/api/v1/jobs/sweeps")).ShouldContain("karst-reference-backfill");
        (await admin.PostAsync("/api/v1/jobs/karst-reference-backfill", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.PostAsync("/api/v1/jobs/karst-reference-backfill", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var (_, model) = await ReadSurveyAsync(services: without.Services);
        (await ChecksOfAsync(model)).ShouldBeEmpty();
    }

    [KarstnetFact]
    public async Task The_real_worker_confirms_what_this_application_measured()
    {
        var uid = File.ReadLines("/proc/self/status").First(l => l.StartsWith("Uid:", StringComparison.Ordinal)).Split('\t')[1];
        File.Delete(Path.Combine(handoffRoot, "capabilities.json"));
        File.Delete(Path.Combine(handoffRoot, "alive"));
        var name = $"silexgis-karstnet-test-{suffix}";
        var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[]
        {
            "run", "-d", "--rm", "--name", name, "--network", "none", "--read-only", "--tmpfs", "/tmp", "--cap-drop", "ALL",
            "--user", uid, "-e", "SILEXGIS_KARSTNET_POLL_SECONDS=1", "-v", $"{handoffRoot}:/data/karstnet", KarstnetFactAttribute.Image!,
        })
        {
            start.ArgumentList.Add(argument);
        }

        using (var run = Process.Start(start)!)
        {
            await run.WaitForExitAsync();
            run.ExitCode.ShouldBe(0, await run.StandardError.ReadToEndAsync());
        }

        try
        {
            var handoff = factory.Services.GetRequiredService<KarstnetHandoff>();
            var until = DateTime.UtcNow.AddMinutes(1);
            while (handoff.ReadWorker() is not { Alive: true })
            {
                DateTime.UtcNow.ShouldBeLessThan(until, "the worker never announced itself");
                await Task.Delay(200);
            }

            var (_, model) = await ReadSurveyAsync();
            await RunCheckAsync(model);
            var row = await ReferenceAsync(model);
            row!.Outcome.ShouldBe(KarstReferenceOutcome.Agrees, row.Differences);

            // The shortest survey there is: one leg.
            var (_, single) = await ReadSurveyAsync([new(0, 0, 0), new(30, 10, -5)], [(0, 1)]);
            await RunCheckAsync(single);
            row = await ReferenceAsync(single);
            row!.Outcome.ShouldBe(KarstReferenceOutcome.Agrees, row.Differences);

            // A pit of plumb legs, and a passage whose legs point along the lines between the direction bins.
            CaveVector3[] pit = [new(0, 0, 0), new(0, 0, -30), new(0, 0, -55)];
            var turning = Enumerable.Range(0, 37).Aggregate(new List<CaveVector3> { new(0, 0, 0) }, (all, i) =>
            {
                var (sin, cos) = Math.SinCos(i * Math.PI / 18);
                all.Add(new(all[^1].X + (17.3 * sin), all[^1].Y + (17.3 * cos), all[^1].Z - 1.1));
                return all;
            });
            foreach (var points in new[] { pit, [.. turning] })
            {
                var (_, shape) = await ReadSurveyAsync(points, [.. Enumerable.Range(1, points.Length - 1).Select(i => (i - 1, i))]);
                await RunCheckAsync(shape);
                row = await ReferenceAsync(shape);
                row!.Outcome.ShouldBe(KarstReferenceOutcome.Agrees, row.Differences);
            }
        }
        finally
        {
            using var stop = Process.Start("docker", ["rm", "-f", "-v", name]);
            await stop.WaitForExitAsync();
        }
    }

    // A loop of four legs with a passage of two leaving it: one junction, one dead end.
    private static readonly CaveVector3[] Positions =
    [
        new(0, 0, 0), new(40, 5, -2), new(45, 50, -6), new(3, 44, -3), new(80, 70, -12), new(130, 60, -20),
    ];

    private static readonly (int From, int To)[] Legs = [(0, 1), (1, 2), (2, 3), (3, 0), (2, 4), (4, 5)];

    private async Task<(Guid Cave, Guid Model)> ReadSurveyAsync(
        CaveVector3[]? positions = null, (int From, int To)[]? legs = null, IServiceProvider? services = null, bool locationProtected = false)
    {
        var created = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Checked Cave {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility = "authenticated",
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var cave = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(SurveyFile(positions ?? Positions, legs ?? Legs));
        file.Headers.ContentType = new("application/octet-stream");
        form.Add(file, "file", "Local.lox");
        form.Add(new StringContent("25.5"), "originLongitude");
        form.Add(new StringContent("45.5"), "originLatitude");
        form.Add(new StringContent("1000"), "originHeightM");
        var uploaded = await owner.PostAsync($"/api/v1/caves/{cave}/survey-models", form);
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        var model = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await RunReadingAsync(services ?? factory.Services, model);
        return (cave, model);
    }

    private static byte[] SurveyFile(CaveVector3[] positions, (int From, int To)[] legs) => LoxWriter.Write(new CaveModel
    {
        SourceFormat = CaveSourceFormat.Lox,
        Stations = [.. positions.Select((p, i) => new CaveStation { Id = (uint)(i + 1), Name = $"s{i}", Position = p })],
        Shots = [.. legs.Select(l => new CaveShot { FromStationId = (uint)(l.From + 1), ToStationId = (uint)(l.To + 1), RawFlags = 0 })],
    });

    private async Task ReadAgainAsync(Guid model)
    {
        await ExecuteAsync(async db =>
        {
            db.ProcessingJobs.Add(new ProcessingJob
            {
                Kind = ProcessingJobKinds.SurveyGraph,
                Payload = JsonSerializer.Serialize(new SurveyGraphPayload(model), JsonSerializerOptions.Web),
            });
            await db.SaveChangesAsync();
        });
        await RunReadingAsync(factory.Services, model);
    }

    private static async Task RunReadingAsync(IServiceProvider services, Guid model)
    {
        var mine = (await QueuedJob.OfKindAsync(services, ProcessingJobKinds.SurveyGraph))
            .First(j => JsonSerializer.Deserialize<SurveyGraphPayload>(j.Payload, JsonSerializerOptions.Web)?.SurveyModelId == model);
        await QueuedJob.RunAsync(services, mine.Id);
    }

    private async Task RunCheckAsync(Guid model, bool oldest = false)
    {
        var waiting = (await ChecksOfAsync(model)).Where(j => j.Status == ProcessingJobStatus.Queued).ToList();
        await QueuedJob.RunAsync(factory.Services, (oldest ? waiting[^1] : waiting[0]).Id);
    }

    private async Task<List<ProcessingJob>> ChecksOfAsync(Guid model) =>
        [.. (await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.KarstReferenceReading))
            .Where(j => JsonSerializer.Deserialize<KarstReferencePayload>(j.Payload, JsonSerializerOptions.Web)?.SurveyModelId == model)];

    private async Task SweepAsync()
    {
        var id = await QueryAsync(async db =>
        {
            var job = new ProcessingJob { Kind = ProcessingJobKinds.KarstReferenceBackfill, Payload = "{}" };
            db.ProcessingJobs.Add(job);
            await db.SaveChangesAsync();
            return job.Id;
        });
        await QueuedJob.RunAsync(factory.Services, id);
    }

    /// <summary>Answers with the application's own stored figures, as altered.</summary>
    private async Task AnswerFiguresAsync(string directory, Guid model, Action<Dictionary<string, double?>>? alter = null)
    {
        var ours = await QueryAsync(db => db.SurveyTopologies.AsNoTracking().SingleAsync(t => t.SurveyModelId == model));
        var figures = KarstReferenceComparison.Figures.ToDictionary(f => f.Figure, f => f.Ours(ours));
        alter?.Invoke(figures);
        var grouped = figures.GroupBy(f => f.Key.Split('.')[0])
            .ToDictionary(g => g.Key, g => g.ToDictionary(f => f.Key.Split('.')[1], f => f.Value));
        CannedScanWorker.Finish(directory, "ok", [], new { figures = grouped, undefined = Array.Empty<string>() }, tool: "karstnet", toolVersion: Version);
    }

    private static async Task WriteResultAsync(string directory, string text)
    {
        var part = Path.Combine(directory, "result.json.part");
        await File.WriteAllTextAsync(part, text);
        File.Move(part, Path.Combine(directory, "result.json"));
    }

    private void Announce(string version)
    {
        Directory.CreateDirectory(handoffRoot);
        File.WriteAllText(Path.Combine(handoffRoot, "capabilities.json"), JsonSerializer.Serialize(new
        {
            worker = "canned",
            steps = new[] { new { id = KarstReferenceReadingHandler.Step, tool = "karstnet", version } },
        }));
        File.WriteAllText(Path.Combine(handoffRoot, "alive"), "");
    }

    private Task AddAgreementAsync(Guid model, string version) => ExecuteAsync(async db =>
    {
        db.SurveyTopologyReferences.Add(new SurveyTopologyReference
        {
            SurveyModelId = model,
            Outcome = KarstReferenceOutcome.Agrees,
            KarstnetVersion = version,
            CheckedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
    });

    private Task<SurveyTopologyReference?> ReferenceAsync(Guid model) =>
        QueryAsync(db => db.SurveyTopologyReferences.AsNoTracking().SingleOrDefaultAsync(r => r.SurveyModelId == model));

    private static async Task<JsonElement> TopologyAsync(HttpClient client, Guid cave) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{cave}/topology")).GetProperty("topology");

    private static Task<JsonElement> StatusAsync(HttpClient client) =>
        client.GetFromJsonAsync<JsonElement>("/api/v1/admin/karstnet");

    private async Task<T> QueryAsync<T>(Func<SilexGisDbContext, Task<T>> read)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    private Task ExecuteAsync(Func<SilexGisDbContext, Task> write) =>
        QueryAsync(async db =>
        {
            await write(db);
            return true;
        });
}
