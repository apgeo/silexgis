// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Diagnostics.Metrics;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Infrastructure.Pipelines;

// Both names have another meaning nearby: a neighbouring namespace, and a row of the activity log.
using Activity = System.Diagnostics.Activity;
using ActivityContext = System.Diagnostics.ActivityContext;

/// <summary>
/// What repository builds tell an operator's collector: a trace per build with a span per step, and
/// counts, waits, times and resource use as metrics.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing leaves the server unless a collector is named.</b> The source and the meter below are
/// always there, as every .NET library's are, and cost next to nothing while nobody listens: no span
/// is made, no trace is kept with a build, and none is passed on to a compile service or a build
/// worker.
/// </para>
/// <para>
/// <b>Nothing here says whose build it was.</b> Every text put on a span or a metric is one of a
/// closed list this application holds — a trigger, a result, a step type of the catalogue, a known
/// failure code — and anything outside its list becomes <see cref="Other"/>; everything else is a
/// number or a yes or no. No cave, repository, address, branch, commit, file, machine name, person or
/// message is ever handed over, so there is nothing for the export's own scrubbing to miss. It also
/// keeps the number of time series small: no label has more values than its list.
/// </para>
/// <para>
/// <b>A trace outlives the process.</b> A build runs through several jobs, perhaps in several
/// processes, so its trace is not held in memory: a span is written when the build is asked for, its
/// context is kept with the build, and every step's span — and, at the end, one for the whole build —
/// is made under it. A restart loses at most the span of the step it cut short.
/// </para>
/// </remarks>
public sealed class PipelineTelemetry
{
    /// <summary>The name of the source and of the meter; the telemetry setup listens to it by its prefix.</summary>
    public const string SourceName = "SilexGis.Pipeline";

    /// <summary>What a value outside its closed list is reported as.</summary>
    public const string Other = "other";

    public const string QueuedSpan = "pipeline.run.queued";
    public const string StepSpan = "pipeline.step";
    public const string RunSpan = "pipeline.run";

    public const string RunsCounter = "silexgis.pipeline.runs";
    public const string RunDuration = "silexgis.pipeline.run.duration";
    public const string StepsCounter = "silexgis.pipeline.steps";
    public const string StepQueueWait = "silexgis.pipeline.step.queue_wait";
    public const string StepDuration = "silexgis.pipeline.step.duration";
    public const string StepCpuTime = "silexgis.pipeline.step.cpu_time";
    public const string StepPeakMemory = "silexgis.pipeline.step.peak_memory";
    public const string StepOutputSize = "silexgis.pipeline.step.output_size";

    /// <summary>The attempt failed in passing and the queue will try the step again.</summary>
    public const string ResultRetried = "retried";

    /// <summary>The step was found with nobody working on it and given up.</summary>
    public const string ResultLost = "lost";

    /// <summary>The server stopped while the step ran; it starts again with the server.</summary>
    public const string ResultInterrupted = "interrupted";

    public const string PlaceServer = "server";
    public const string PlaceService = "service";
    public const string PlaceWorker = "worker";

    private static readonly ActivitySource Source = new(SourceName);

    /// <summary>From a second to three hours: a build of one cave takes a minute, an atlas an hour.</summary>
    private static readonly double[] SecondBounds = [1, 2, 5, 10, 30, 60, 120, 300, 600, 1200, 1800, 3600, 7200, 10800];

    private static readonly long[] ByteBounds =
        [.. new long[] { 1, 4, 16, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384 }.Select(mebi => mebi << 20)];

    private static readonly HashSet<string> StepTypes = [.. PipelineSteps.All.Select(StepTypeName.Of)];

    private readonly Counter<long> runs;
    private readonly Histogram<double> runDuration;
    private readonly Counter<long> steps;
    private readonly Histogram<double> queueWait;
    private readonly Histogram<double> stepDuration;
    private readonly Histogram<double> cpuTime;
    private readonly Histogram<long> peakMemory;
    private readonly Histogram<long> outputSize;

    public PipelineTelemetry(IMeterFactory meters)
    {
        // Through the factory, so the meter belongs to this application and not to every application
        // a test process builds.
        var meter = meters.Create(SourceName);
        var seconds = new InstrumentAdvice<double> { HistogramBucketBoundaries = SecondBounds };
        var bytes = new InstrumentAdvice<long> { HistogramBucketBoundaries = ByteBounds };
        runs = meter.CreateCounter<long>(RunsCounter, "{run}", "Repository builds that ended, by trigger and result.");
        runDuration = meter.CreateHistogram(RunDuration, "s", "How long a build took from its first step to its end.", tags: null, seconds);
        steps = meter.CreateCounter<long>(StepsCounter, "{step}", "Attempts of build steps that ended, by step type, place and result.");
        queueWait = meter.CreateHistogram(StepQueueWait, "s", "How long a step waited in the queue before its first attempt.", tags: null, seconds);
        stepDuration = meter.CreateHistogram(StepDuration, "s", "How long an attempt of a step ran.", tags: null, seconds);
        cpuTime = meter.CreateHistogram(StepCpuTime, "s", "Processor time an attempt of a step used.", tags: null, seconds);
        peakMemory = meter.CreateHistogram(StepPeakMemory, "By", "Memory of the largest process of an attempt of a step.", tags: null, bytes);
        outputSize = meter.CreateHistogram(StepOutputSize, "By", "Bytes a step's outputs take.", tags: null, bytes);
    }

    /// <summary>
    /// Writes the span a build's trace starts from and answers its context, to be kept with the build;
    /// null when nobody listens. A build somebody asked for is part of the trace of their request, so
    /// the request's entry in the activity log carries the same trace; one the watcher found has a
    /// trace of its own, whatever the watcher was doing.
    /// </summary>
    public static string? Asked(PipelineTrigger trigger, bool trial)
    {
        var around = Activity.Current;
        if (trigger == PipelineTrigger.Poll)
        {
            Activity.Current = null;
        }

        try
        {
            using var span = Source.StartActivity(QueuedSpan);
            span?.SetTag("pipeline.trigger", TriggerOf(trigger));
            span?.SetTag("pipeline.trial", trial);
            return span is { IdFormat: ActivityIdFormat.W3C } ? span.Id : null;
        }
        finally
        {
            Activity.Current = around;
        }
    }

    /// <summary>The trace a kept context belongs to, in the form the activity log shows; null when there is none.</summary>
    public static string? TraceIdOf(string? traceParent) =>
        ActivityContext.TryParse(traceParent, null, out var context) ? context.TraceId.ToHexString() : null;

    /// <summary>
    /// The span of an attempt that was just opened, current until it is disposed: what the step does
    /// meanwhile — its call to a compile service among it — belongs to it. Null when nobody listens or
    /// the build has no trace. How long it waited in the queue is counted either way.
    /// </summary>
    internal Activity? StepStarted(OpenedAttempt opened)
    {
        ArgumentNullException.ThrowIfNull(opened);
        var type = StepTypeOf(opened.StepType);
        if (opened.Waited is { } wait)
        {
            queueWait.Record(wait.TotalSeconds, new KeyValuePair<string, object?>("step_type", type));
        }

        if (!ActivityContext.TryParse(opened.TraceParent, null, isRemote: true, out var parent))
        {
            return null;
        }

        var span = Source.StartActivity(StepSpan, ActivityKind.Internal, parent);
        span?.SetTag("pipeline.step.type", type);
        span?.SetTag("pipeline.step.attempt", opened.Attempt);
        if (opened.Waited is { } waited)
        {
            span?.SetTag("pipeline.step.queue_wait_seconds", waited.TotalSeconds);
        }

        return span;
    }

    /// <summary>An attempt was closed: its span is completed and it is counted.</summary>
    internal void StepEnded(Activity? span, OpenedAttempt opened, AttemptClosing closing)
    {
        ArgumentNullException.ThrowIfNull(opened);
        ArgumentNullException.ThrowIfNull(closing);
        var type = StepTypeOf(opened.StepType);
        var result = ResultOf(closing.Verdict.Status);
        var place = PlaceOf(closing.Worker);
        if (span is not null)
        {
            span.SetTag("pipeline.step.result", result);
            span.SetTag("pipeline.step.place", place);
            if (closing.Verdict.Status == PipelineAttemptStatus.Failed)
            {
                span.SetTag("pipeline.error_code", CodeOf(closing.Verdict.ErrorCode));
                span.SetStatus(ActivityStatusCode.Error);
            }
        }

        CountStep(type, place, result, reused: false);
        if (closing.Observation is not { } observation)
        {
            // Refused before anything was started: there is no time and no use to speak of.
            return;
        }

        var used = PipelineEngine.ResourcesAtClose(
            closing.Resources, observation, closing.WallSeconds, closing.Stored.Sum(o => o.SizeBytes));
        var labels = new TagList { { "step_type", type }, { "result", result } };
        if (used.WallMs is { } wall)
        {
            stepDuration.Record(wall / 1000.0, labels);
            span?.SetTag("pipeline.step.wall_seconds", wall / 1000.0);
        }

        // Neither is known where nothing measured it, and a zero would pull every average down.
        if (used.UserMs is not null || used.SysMs is not null)
        {
            var cpu = ((used.UserMs ?? 0) + (used.SysMs ?? 0)) / 1000.0;
            cpuTime.Record(cpu, labels);
            span?.SetTag("pipeline.step.cpu_seconds", cpu);
        }

        if (used.MaxRssKiB is { } peak)
        {
            peakMemory.Record(peak * 1024, labels);
            span?.SetTag("pipeline.step.peak_memory_bytes", peak * 1024);
        }

        if (closing.Verdict.Status == PipelineAttemptStatus.Succeeded && used.OutputBytes is { } output)
        {
            outputSize.Record(output, new KeyValuePair<string, object?>("step_type", type));
            span?.SetTag("pipeline.step.output_bytes", output);
        }

        if (used.KilledBy is { } killedBy)
        {
            span?.SetTag("pipeline.step.killed_by", StepResourceSummary.KilledByReasons.Contains(killedBy) ? killedBy : Other);
        }
    }

    /// <summary>An attempt failed in passing, or was cut short by the server's stop: its step is not over.</summary>
    internal void StepNotOver(Activity? span, OpenedAttempt opened, bool stopping)
    {
        ArgumentNullException.ThrowIfNull(opened);
        var result = stopping ? ResultInterrupted : ResultRetried;
        span?.SetTag("pipeline.step.result", result);
        CountStep(StepTypeOf(opened.StepType), place: null, result, reused: false);
    }

    /// <summary>A step nobody works on any more was failed from outside.</summary>
    internal void StepLost(string stepType) => CountStep(StepTypeOf(stepType), place: null, ResultLost, reused: false);

    /// <summary>A step took an earlier build's result instead of running: a span with no length, and a count.</summary>
    internal void StepReused(string? traceParent, string stepType, DateTimeOffset at)
    {
        var type = StepTypeOf(stepType);
        if (ActivityContext.TryParse(traceParent, null, isRemote: true, out var parent))
        {
            using var span = Source.StartActivity(StepSpan, ActivityKind.Internal, parent, startTime: at);
            span?.SetTag("pipeline.step.type", type);
            span?.SetTag("pipeline.step.reused", true);
            span?.SetTag("pipeline.step.result", ResultOf(PipelineAttemptStatus.Succeeded));
            span?.SetEndTime(at.UtcDateTime);
        }

        CountStep(type, place: null, ResultOf(PipelineAttemptStatus.Succeeded), reused: true);
    }

    /// <summary>A build ended: the span of the whole of it, from when it was asked for, and its counts.</summary>
    internal void RunEnded(PipelineRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var trigger = TriggerOf(run.Trigger);
        var result = ResultOf(run.Status);
        var end = run.FinishedAt ?? run.CreatedAt;
        if (ActivityContext.TryParse(run.TraceParent, null, isRemote: true, out var parent))
        {
            using var span = Source.StartActivity(RunSpan, ActivityKind.Internal, parent, startTime: run.CreatedAt);
            span?.SetTag("pipeline.trigger", trigger);
            span?.SetTag("pipeline.trial", run.TrialScale is not null);
            span?.SetTag("pipeline.run.result", result);
            if (run.Status == PipelineStatus.Failed)
            {
                span?.SetTag("pipeline.error_code", CodeOf(run.ErrorCode));
                span?.SetStatus(ActivityStatusCode.Error);
            }

            span?.SetEndTime(end.UtcDateTime);
        }

        runs.Add(1, new TagList { { "trigger", trigger }, { "result", result } });
        if (run.StartedAt is { } started)
        {
            runDuration.Record(Math.Max(0, (end - started).TotalSeconds), new KeyValuePair<string, object?>("result", result));
        }
    }

    private void CountStep(string type, string? place, string result, bool reused)
    {
        var labels = new TagList { { "step_type", type }, { "result", result }, { "reused", reused } };
        if (place is not null)
        {
            labels.Add("place", place);
        }

        steps.Add(1, labels);
    }

    internal static string StepTypeOf(string stepType) => StepTypes.Contains(stepType) ? stepType : Other;

    internal static string CodeOf(string? code) => code is not null && PipelineFailureSentences.Codes.Contains(code) ? code : Other;

    /// <summary>Where a step ran, from the name its attempt keeps — of which only this much is told; null when it ran nowhere.</summary>
    internal static string? PlaceOf(string? worker) => worker switch
    {
        null => null,
        Runners.InProcessStepRunner.WorkerName or Runners.TherionCompileStepRunner.LocalName => PlaceServer,
        Runners.TherionCompileStepRunner.ServiceName => PlaceService,
        _ => PlaceWorker,
    };

    private static string TriggerOf(PipelineTrigger trigger) => trigger switch
    {
        PipelineTrigger.Poll => "watch",
        PipelineTrigger.Manual => "manual",
        PipelineTrigger.Retry => "retry",
        _ => Other,
    };

    private static string ResultOf(PipelineStatus status) => status switch
    {
        PipelineStatus.Succeeded => "succeeded",
        PipelineStatus.Failed => "failed",
        PipelineStatus.Cancelled => "cancelled",
        _ => Other,
    };

    private static string ResultOf(PipelineAttemptStatus status) => status switch
    {
        PipelineAttemptStatus.Succeeded => "succeeded",
        PipelineAttemptStatus.Failed => "failed",
        PipelineAttemptStatus.Cancelled => "cancelled",
        PipelineAttemptStatus.Lost => ResultLost,
        _ => Other,
    };
}
