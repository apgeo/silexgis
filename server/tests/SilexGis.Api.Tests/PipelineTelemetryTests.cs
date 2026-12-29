// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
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
using SilexGis.Infrastructure.Activity;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using ActivityContext = System.Diagnostics.ActivityContext;

namespace SilexGis.Api.Tests;

/// <summary>
/// What a repository build tells an operator's collector: one trace per build with a span per step,
/// the counts and times beside it, nothing at all while nobody listens, and never a word of whose
/// build it was.
/// </summary>
/// <remarks>
/// In one collection with the test that starts a collector: the source belongs to the process, so
/// "nobody listens" is only true while no other test does.
/// </remarks>
[Collection(TelemetryCollection.Name)]
public sealed class PipelineTelemetryTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private static readonly IStepCatalogue Catalogue = new ListedStepCatalogue(
        PipelineSteps.Find(PipelineSteps.GitFetch)!, ConformanceSteps.Make, ConformanceSteps.Join);

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-pipetele-{Guid.NewGuid():N}");
    private readonly InMemoryStepRunner runner = new(StepPlacements.Api, ConformanceSteps.Placement);

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private async Task<QueuePipeline> PipelineAsync()
    {
        var pipeline = await QueuePipeline.CreateAsync(
            postgres,
            new ConformanceSetup(
                Catalogue, runner, ConformancePlans.Diamond, Path.Combine(root, "work"), Path.Combine(root, "store"),
                TimeSpan.FromSeconds(15), null));

        // The tests of this class share a database, and a build another of them only asked for would
        // be run, and counted, by this one's queue.
        await using var scope = pipeline.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.PipelineStep && j.Status == ProcessingJobStatus.Queued)
            .ExecuteDeleteAsync();
        return pipeline;
    }

    private static async Task<PipelineRun> RunAsync(QueuePipeline pipeline, Guid runId)
    {
        await using var scope = pipeline.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
    }

    [Fact]
    public async Task A_build_is_one_trace_with_a_span_per_step_and_one_for_the_whole()
    {
        await using var pipeline = await PipelineAsync();
        using var spans = new Spans();

        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var run = await RunAsync(pipeline, runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        var context = ActivityContext.Parse(run.TraceParent!, null);
        var mine = spans.Of(context.TraceId);
        var asked = mine.Single(s => s.OperationName == PipelineTelemetry.QueuedSpan);
        asked.SpanId.ShouldBe(context.SpanId, "the kept context is the one the later spans are made under");
        asked.GetTagItem("pipeline.trigger").ShouldBe("manual");

        // The fetch and the diamond's three.
        var steps = mine.Where(s => s.OperationName == PipelineTelemetry.StepSpan).ToList();
        steps.Count.ShouldBe(4);
        steps.ShouldAllBe(s => s.ParentSpanId == context.SpanId);
        steps.ShouldAllBe(s => (string?)s.GetTagItem("pipeline.step.result") == "succeeded");
        steps.ShouldAllBe(s => (double)s.GetTagItem("pipeline.step.queue_wait_seconds")! >= 0);
        steps.Select(s => (string)s.GetTagItem("pipeline.step.type")!).ShouldContain(PipelineSteps.GitFetch);

        var whole = mine.Single(s => s.OperationName == PipelineTelemetry.RunSpan);
        whole.ParentSpanId.ShouldBe(context.SpanId);
        whole.GetTagItem("pipeline.run.result").ShouldBe("succeeded");
        whole.StartTimeUtc.ShouldBe(run.CreatedAt.UtcDateTime, TimeSpan.FromMilliseconds(1));
        (whole.StartTimeUtc + whole.Duration).ShouldBe(run.FinishedAt!.Value.UtcDateTime, TimeSpan.FromMilliseconds(1));

        // Another build is another trace, and what it takes over from the first is said to be reused.
        var second = await RunAsync(pipeline, await StartAndDrainAsync(pipeline));
        var secondTrace = ActivityContext.Parse(second.TraceParent!, null).TraceId;
        secondTrace.ShouldNotBe(context.TraceId);
        spans.Of(secondTrace).Count(s => s.GetTagItem("pipeline.step.reused") is true).ShouldBe(3);
    }

    private static async Task<Guid> StartAndDrainAsync(QueuePipeline pipeline)
    {
        var id = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        return id;
    }

    [Fact]
    public async Task Nothing_said_names_the_cave_the_repository_the_commit_a_file_a_machine_or_a_message()
    {
        const string Secret = "ZXinventedZX";
        await using var pipeline = await PipelineAsync();
        await using (var scope = pipeline.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.Features.Where(f => f.Id == pipeline.CaveId).ExecuteUpdateAsync(s => s.SetProperty(f => f.Name, Secret));
            await db.PipelineProjects.Where(p => p.Id == pipeline.ProjectId).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Name, Secret)
                .SetProperty(p => p.RepositoryUrl, $"https://git.invalid/{Secret}.git")
                .SetProperty(p => p.Branch, Secret));
        }

        using var spans = new Spans();
        using var readings = new Readings(pipeline.Services);

        // A step that ends with a code of its own making and a message full of names.
        runner.Scripts["a"] = InMemoryScripts.Fail(1, $"{Secret.ToLowerInvariant()}.code", $"{Secret}/{Secret}.th: {Secret}");
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var run = await RunAsync(pipeline, runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        var mine = spans.Of(ActivityContext.Parse(run.TraceParent!, null).TraceId);
        mine.Count.ShouldBeGreaterThan(3);
        var said = mine
            .SelectMany(s => s.TagObjects.Select(t => (t.Key, Value: t.Value?.ToString() ?? string.Empty))
                .Append((Key: "name", Value: s.DisplayName))
                .Append((Key: "status", Value: s.StatusDescription ?? string.Empty)))
            .Concat(readings.Labels())
            .ToList();
        string[] forbidden =
        [
            Secret, Commit, InMemoryStepRunner.WorkerName, "git.invalid", "refs/heads",
            pipeline.CaveId.ToString(), pipeline.ProjectId.ToString(), pipeline.OwnerId.ToString(), runId.ToString(),
        ];
        foreach (var (key, value) in said)
        {
            forbidden.ShouldAllBe(word => !value.Contains(word, StringComparison.OrdinalIgnoreCase), $"{key} = {value}");
        }

        mine.ShouldAllBe(s => !s.Events.Any() && !s.Links.Any() && !s.Baggage.Any());

        // Every word is one of a closed list, and what is in none of them is only "other".
        var words = PipelineFailureSentences.Codes
            .Concat(PipelineSteps.All.Select(StepTypeName.Of))
            .Concat(StepResourceSummary.KilledByReasons)
            .Concat([
                PipelineTelemetry.Other, "watch", "manual", "retry", "succeeded", "failed", "cancelled", "retried", "lost", "interrupted",
                "server", "service", "worker", PipelineTelemetry.QueuedSpan, PipelineTelemetry.StepSpan, PipelineTelemetry.RunSpan, string.Empty,
            ])
            .ToHashSet(StringComparer.Ordinal);
        said.Where(s => !bool.TryParse(s.Value, out _) && !double.TryParse(s.Value, out _))
            .Select(s => s.Value)
            .Where(v => !words.Contains(v))
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task While_nobody_listens_no_trace_is_kept_and_none_is_passed_on()
    {
        await using var pipeline = await PipelineAsync();
        string? during = "not looked at";
        runner.Scripts["a"] = call =>
        {
            during = Activity.Current?.Source.Name;
            return InMemoryScripts.Succeed()(call);
        };

        var runId = await StartAndDrainAsync(pipeline);

        var run = await RunAsync(pipeline, runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        run.TraceParent.ShouldBeNull();
        during.ShouldNotBe(PipelineTelemetry.SourceName);
    }

    [Fact]
    public async Task The_steps_span_is_current_while_it_runs_so_a_call_it_makes_belongs_to_the_builds_trace()
    {
        await using var pipeline = await PipelineAsync();
        using var spans = new Spans();
        var during = default(ActivityTraceId);
        runner.Scripts["a"] = call =>
        {
            during = Activity.Current?.TraceId ?? default;
            return InMemoryScripts.Succeed()(call);
        };

        var run = await RunAsync(pipeline, await StartAndDrainAsync(pipeline));

        during.ShouldBe(ActivityContext.Parse(run.TraceParent!, null).TraceId);
        Activity.Current?.Source.Name.ShouldNotBe(PipelineTelemetry.SourceName);
    }

    [Fact]
    public void A_build_the_watcher_starts_has_a_trace_of_its_own_and_one_asked_for_has_the_requests()
    {
        using var spans = new Spans();
        using var request = new Activity("request").Start();

        ActivityContext.Parse(PipelineTelemetry.Asked(PipelineTrigger.Manual, trial: false)!, null).TraceId.ShouldBe(request.TraceId);
        ActivityContext.Parse(PipelineTelemetry.Asked(PipelineTrigger.Poll, trial: false)!, null).TraceId.ShouldNotBe(request.TraceId);
        Activity.Current.ShouldBeSameAs(request);
    }

    [Fact]
    public async Task A_build_somebody_asks_for_is_in_the_trace_its_activity_entry_names_and_administrators_are_shown_it()
    {
        await using var world = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString, settings: new Dictionary<string, string?> { ["ActivityLog:Profile"] = "Full" });
        var linkId = (await world.LinkAsync(await world.CreateCaveAsync(), world.Repository().Url)).GetProperty("id").GetGuid();
        using var spans = new Spans();
        const string Trace = "4bf92f3577b34da6a3ce929d0e0e4736";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/pipeline-projects/{linkId}/builds");
        request.Headers.TryAddWithoutValidation("traceparent", $"00-{Trace}-00f067aa0ba902b7-01");

        using var asked = await world["owner"].Client.SendAsync(request);
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        var runId = (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var kept = await world.DbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.Id == runId).Select(r => r.TraceParent).SingleAsync());
        PipelineTelemetry.TraceIdOf(kept).ShouldBe(Trace);
        await world.Factory.Services.GetRequiredService<ActivityQueue>().FlushAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30));
        var trace = Guid.ParseExact(Trace, "N");
        (await world.DbAsync(db => db.ActivityEvents.CountAsync(e => e.TraceId == trace))).ShouldBe(1);

        var builds = await world["admin"].Client.GetFromJsonAsync<JsonElement>("/api/v1/admin/pipelines/builds");
        builds.GetProperty("active").EnumerateArray().Single(b => b.GetProperty("runId").GetGuid() == runId)
            .GetProperty("traceId").GetString().ShouldBe(Trace);
    }

    [Fact]
    public async Task A_step_tried_again_is_counted_as_retried_and_each_attempt_has_its_span()
    {
        await using var pipeline = await PipelineAsync();
        using var spans = new Spans();
        using var readings = new Readings(pipeline.Services);
        runner.Scripts["a"] = InMemoryScripts.Transient(1, InMemoryScripts.Succeed());

        var run = await RunAsync(pipeline, await StartAndDrainAsync(pipeline));

        run.Status.ShouldBe(PipelineStatus.Succeeded);
        spans.Of(ActivityContext.Parse(run.TraceParent!, null).TraceId)
            .Count(s => s.OperationName == PipelineTelemetry.StepSpan).ShouldBe(5);
        readings.Count(PipelineTelemetry.StepsCounter, ("result", "retried")).ShouldBe(1);
        readings.Count(PipelineTelemetry.StepsCounter, ("result", "succeeded")).ShouldBe(4);
        readings.Count(PipelineTelemetry.RunsCounter, ("result", "succeeded")).ShouldBe(1);
        readings.Times(PipelineTelemetry.RunDuration).ShouldBe(1);
        readings.Times(PipelineTelemetry.StepQueueWait).ShouldBe(4, "a second attempt waits for the pause before it, not for its turn");
        readings.Times(PipelineTelemetry.StepDuration).ShouldBe(4);
    }

    [Fact]
    public async Task A_build_cancelled_before_it_starts_is_counted_once()
    {
        await using var pipeline = await PipelineAsync();
        using var readings = new Readings(pipeline.Services);
        var runId = await pipeline.StartAsync(Commit);

        (await pipeline.CancelAsync(runId)).ShouldBeTrue();
        await pipeline.DrainAsync();

        readings.Count(PipelineTelemetry.RunsCounter, ("result", "cancelled")).ShouldBe(1);
        readings.Count(PipelineTelemetry.RunsCounter).ShouldBe(1);
        readings.Times(PipelineTelemetry.RunDuration).ShouldBe(0, "it never began");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("in-process", "server")]
    [InlineData("therion-local", "server")]
    [InlineData("therion-service", "service")]
    [InlineData("ana's laptop", "worker")]
    public void Of_a_machines_name_only_the_kind_of_place_is_told(string? name, string? place) =>
        PipelineTelemetry.PlaceOf(name).ShouldBe(place);

    /// <summary>Hears every span of the pipeline's source.</summary>
    private sealed class Spans : IDisposable
    {
        private readonly ConcurrentQueue<Activity> ended = new();
        private readonly ActivityListener listener;

        public Spans()
        {
            listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == PipelineTelemetry.SourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = ended.Enqueue,
            };
            ActivitySource.AddActivityListener(listener);
        }

        public List<Activity> Of(ActivityTraceId trace) => [.. ended.Where(a => a.TraceId == trace)];

        public void Dispose() => listener.Dispose();
    }

    /// <summary>Hears the pipeline's meter of one application.</summary>
    private sealed class Readings : IDisposable
    {
        private readonly MeterListener listener = new();
        private readonly ConcurrentQueue<(string Instrument, double Value, List<(string Key, string Value)> Labels)> heard = new();

        public Readings(IServiceProvider application)
        {
            var meters = application.GetRequiredService<IMeterFactory>();
            listener.InstrumentPublished = (instrument, subscribe) =>
            {
                if (instrument.Meter.Name == PipelineTelemetry.SourceName && ReferenceEquals(instrument.Meter.Scope, meters))
                {
                    subscribe.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Hear(instrument, value, tags));
            listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Hear(instrument, value, tags));
            listener.Start();
        }

        private void Hear(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var labels = new List<(string, string)>();
            foreach (var tag in tags)
            {
                labels.Add((tag.Key, tag.Value?.ToString() ?? string.Empty));
            }

            heard.Enqueue((instrument.Name, value, labels));
        }

        public double Count(string instrument, params (string, string)[] labels) =>
            heard.Where(h => h.Instrument == instrument && labels.All(h.Labels.Contains)).Sum(h => h.Value);

        public int Times(string instrument) => heard.Count(h => h.Instrument == instrument);

        public IEnumerable<(string Key, string Value)> Labels() => heard.SelectMany(h => h.Labels);

        public void Dispose() => listener.Dispose();
    }
}

/// <summary>The tests that listen to what the application traces, and the one that needs nobody to.</summary>
[CollectionDefinition(Name)]
public sealed class TelemetryCollection
{
    public const string Name = "telemetry";
}
