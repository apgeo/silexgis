// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Steps;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Shell;

/// <summary>
/// <c>run.shell@1</c>: runs a definition's commands over copies of its target's outputs, in the
/// container of the image it names, and keeps what they leave as one ZIP.
/// </summary>
/// <remarks>
/// The commands see copies of what the build itself holds and nothing else: no secret, no other
/// build, no network. They are never sent to a build worker on another machine, because the step is
/// placed on the application, which only the runner beside it serves.
/// </remarks>
public sealed class RunShellStep(
    SilexGisDbContext db,
    PipelineArtefactStore store,
    ShellGate gate,
    IOptions<PipelineOptions> options,
    TimeProvider clock) : IApiStep
{
    /// <summary>The most the commands may be given, and the most they may have written at any moment, in bytes.</summary>
    public const long MaxBytes = 512L * 1024 * 1024;

    /// <summary>How long a runner that is starting anew is waited for before the queue is asked to try later.</summary>
    public static readonly TimeSpan RunnerWait = TimeSpan.FromSeconds(60);

    public string Type => PipelineSteps.RunShell;

    public async Task<StepResult> ExecuteAsync(ApiStepContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var parameters = context.Request.Parameters;
        var (target, file) = ExtraStepFile.Read(parameters);
        var name = parameters.GetProperty("image").GetString()!;
        var script = parameters.GetProperty("script").GetString()!;
        int? seconds = parameters.TryGetProperty("seconds", out var most) ? most.GetInt32() : null;

        var run = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == context.Request.RunId, ct);
        if (await gate.RefusalAsync(run, [name], ct) is { } refusal)
        {
            throw new ApiStepRefusal(refusal, PipelineFailureSentences.For(refusal));
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, context.CancelRequested);
        var runner = new ShellRunner(options.Value.ShellImage(name)!, clock);
        var started = await WaitAsync(runner, stop.Token);
        var job = runner.MakeJob()
            ?? throw new StepTransientException(PipelineFailureSentences.ShellUnavailable, "The command runner's folder is not as it makes it.");
        var settled = true;
        try
        {
            foreach (var given in await ExtraStepFile.GatherAsync(db, context, target, MaxBytes, stop.Token))
            {
                var path = Path.Combine([job, "in", .. given.Name.Split('/')]);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await using var from = store.OpenRead(given.Sha256);
                await using var into = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await from.CopyToAsync(into, stop.Token);
            }

            context.Log.Write(StepLogStreams.Engine, $"Running commands in {name}:\n{script.TrimEnd('\n')}\n");

            // Whatever the commands write counts, in their output or beside it, for as long as they run.
            using var enough = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            using var ended = new CancellationTokenSource();
            settled = false;
            var watch = RunSizeWatch.WatchAsync(Path.Combine(job, "run"), MaxBytes, enough, ended.Token);
            var outcome = await runner.RunAsync(
                job, started, script, seconds, text => context.Log.Write(StepLogStreams.Tool, text), enough.Token);
            await ended.CancelAsync();
            var tooMuch = await watch;
            if (outcome is not { Settled: true })
            {
                throw outcome is null
                    ? new StepTransientException(PipelineFailureSentences.ShellUnavailable, "The command runner went away while it ran a step's commands.")
                    : new ApiStepRefusal(PipelineFailureSentences.ShellFailed, "The commands left something running; what they wrote was not used.");
            }

            settled = true;
            stop.Token.ThrowIfCancellationRequested();
            if (tooMuch)
            {
                throw new ApiStepRefusal(PipelineFailureSentences.OutputTooLarge, "The commands were stopped: they wrote more than a step may, or the disk is nearly full.");
            }

            if (outcome.KilledBy is not null || outcome.ExitCode != 0)
            {
                context.Log.Write(StepLogStreams.Engine, Ending(outcome));
                return new StepResult(
                    StepContract.ResultSchema, context.Request.AttemptId, StepContract.StatusFailed, PipelineFailureSentences.ShellFailed, null, [], null, null);
            }

            var output = Path.Combine(job, "run", "out");
            var (files, refused) = ShellOutputs.List(output, MaxBytes);
            if (refused is not null)
            {
                throw new ApiStepRefusal(PipelineFailureSentences.ShellOutputRefused, refused);
            }

            return await ExtraStepFile.WriteAsync(
                context,
                file,
                into => ExtraStepFile.ZipAsync(
                    into,
                    files.Select(f => (f, (Func<Stream>)(() =>
                        UntrustedFiles.OpenRegularFile(Path.Combine([output, .. f.Split('/')])) ?? throw new IOException("A file the commands left is gone.")))),
                    stop.Token),
                stop.Token);
        }
        finally
        {
            // While something of the commands may still run, what they can write is left alone: the
            // runner starts anew then, and a later job removes the folder.
            if (settled)
            {
                UntrustedFiles.DeleteTree(job);
            }
        }
    }

    private async Task<string> WaitAsync(ShellRunner runner, CancellationToken ct)
    {
        var since = clock.GetTimestamp();
        while (true)
        {
            if (await runner.StartedAsync(ct) is { } started)
            {
                return started;
            }

            if (clock.GetElapsedTime(since) > RunnerWait)
            {
                throw new StepTransientException(
                    PipelineFailureSentences.ShellUnavailable,
                    "The command runner is not there, was built from another image than the one configured, or its kernel cannot confine a command.");
            }

            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
    }

    private static string Ending(ShellOutcome outcome) => outcome.KilledBy switch
    {
        null => $"The commands ended with exit code {outcome.ExitCode}.\n",
        StepResourceSummary.KilledByTimeout => "The commands were stopped: they took longer than they may.\n",
        StepResourceSummary.KilledByCpu => "The commands were stopped: they used more processor time than they may.\n",
        StepResourceSummary.KilledByFileSize => "The commands were stopped: a file they wrote grew larger than it may.\n",
        StepResourceSummary.KilledByMemory => "The commands were stopped: they used more memory than there is for them.\n",
        StepResourceSummary.KilledByProcesses => "The commands were stopped: they started more processes than they may.\n",
        _ => "The commands were stopped.\n",
    };
}
