// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines;

/// <summary>What a runner can hold a step to, and what it can report. Read before every dispatch.</summary>
/// <param name="CancelStep">It can stop a step midway.</param>
/// <param name="LiveLogs">Output arrives while the step runs, not only at the end.</param>
/// <param name="NetworkIsolation">The step cannot reach the network.</param>
/// <param name="ResourceLimits">Time, memory and file size are bounded by the runner, not by the step.</param>
/// <param name="Confined">The step can read and write nothing but what it is given.</param>
/// <param name="PerJobIsolation">…not even another job's files on the same runner.</param>
/// <param name="ResourceMetrics">It measures CPU and memory.</param>
/// <param name="InputProtection"><c>copy</c> (each attempt gets its own copy of its inputs) or <c>bind</c> (they are mounted read-only).</param>
/// <param name="MaxInputBytes">The most input it takes.</param>
/// <param name="MaxOutputBytes">The most output it hands back.</param>
/// <param name="ToolVersion">Its tool and version, such as <c>therion 6.3.4</c>; null where there is no tool, or where it is not known now.</param>
/// <param name="ToolEnvironment">A fingerprint of the programs its tool runs besides itself; null where it is not known.</param>
public sealed record RunnerCapabilities(
    bool CancelStep,
    bool LiveLogs,
    bool NetworkIsolation,
    bool ResourceLimits,
    bool Confined,
    bool PerJobIsolation,
    bool ResourceMetrics,
    string InputProtection,
    long MaxInputBytes,
    long MaxOutputBytes,
    string? ToolVersion,
    string? ToolEnvironment = null)
{
    public const string CopyInputs = "copy";

    public const string BindInputs = "bind";
}

/// <summary>Where a step's log goes while it runs. Thread-safe.</summary>
public interface IStepLogSink
{
    /// <param name="stream"><see cref="StepLogStreams.Engine"/> or <see cref="StepLogStreams.Tool"/>.</param>
    /// <param name="text">Text, as written; the sink cuts and cleans it.</param>
    void Write(int stream, string text);
}

/// <summary>Which side wrote a line of a step's log.</summary>
public static class StepLogStreams
{
    /// <summary>SilexGIS's own lines about the step.</summary>
    public const int Engine = 0;

    /// <summary>What the step's tool printed.</summary>
    public const int Tool = 1;
}

/// <summary>The folders of one attempt, absolute.</summary>
/// <param name="Root">The attempt's folder.</param>
/// <param name="Control"><c>ctl/</c>: the request and the cancel marker; the step only reads it.</param>
/// <param name="Input"><c>in/</c>: the inputs, one folder per port; the step only reads it.</param>
/// <param name="Output"><c>out/</c>: everything the step writes.</param>
public sealed record StepFolderPaths(string Root, string Control, string Input, string Output);

/// <summary>Everything a runner is handed to start one attempt of a step.</summary>
public sealed record StepInvocation(
    StepRequest Request, StepFolderPaths Folders, IStepLogSink Log, IProgress<StepProgress> Progress);

/// <summary>What the launcher itself saw of an attempt.</summary>
/// <param name="ExitCode">The step's exit code (<see cref="StepExitCodes"/>).</param>
/// <param name="TimedOut">The runner's own timeout fired.</param>
/// <param name="Result">The result, for a runner that holds it as an object rather than a file; null otherwise.</param>
/// <param name="Worker">Which runner ran it, such as <c>in-process</c> or <c>therion-service</c>.</param>
/// <param name="ToolVersion">The tool's version as the runner knew it when the step ended.</param>
/// <param name="WallSeconds">How long it ran.</param>
/// <param name="Resources">
/// What the runner measured of the step — its time, processor and memory, what ended it and what
/// confined it — or null when it measured nothing; the engine completes it with what it knows.
/// </param>
/// <param name="Unsettled">
/// Something the step started may still be running in its folder: the engine neither reads nor
/// deletes the folder, which is left for the work directory's sweep or the administrator.
/// </param>
public sealed record StepLaunchOutcome(
    int ExitCode,
    bool TimedOut,
    StepResult? Result,
    string Worker,
    string? ToolVersion,
    double WallSeconds,
    StepResourceSummary? Resources = null,
    bool Unsettled = false);

/// <summary>One attempt a runner has started.</summary>
/// <param name="attemptId">The attempt.</param>
/// <param name="completion">Ends when the step has ended.</param>
/// <param name="started">
/// Ends when the step has really begun, for a runner that may have to wait for something first — a
/// turn at the compiler. None: the step begins when it is dispatched.
/// </param>
public sealed class StepExecution(Guid attemptId, Task<StepLaunchOutcome> completion, Task? started = null)
{
    public Guid AttemptId { get; } = attemptId;

    /// <summary>Ends when the step has ended, however it ended.</summary>
    public Task<StepLaunchOutcome> Completion { get; } = completion;

    /// <summary>
    /// Ends when the step has really begun — after any wait for a turn — and the step's own time limit
    /// starts to run then, not at dispatch. Never faults; already ended for a runner that starts at once.
    /// A step that ends before it began (stopped while it waited) may leave it never ended.
    /// </summary>
    public Task Started { get; } = started ?? Task.CompletedTask;
}

/// <summary>Where one step runs.</summary>
public interface IStepRunner
{
    string Name { get; }

    /// <summary>Whether this runner runs steps of <paramref name="placement"/> now.</summary>
    bool Serves(string placement);

    RunnerCapabilities Capabilities { get; }

    /// <summary>
    /// The longest this runner's own stop of a step can take: from the step's cancel or abort to the
    /// end of its <see cref="StepExecution.Completion"/>, every wait of the runner's stop sequence
    /// counted. The engine gives a step it asked to stop at least this long before it stops waiting,
    /// and as long again for the step to end before it decides what becomes of the step's folder: one
    /// that has not ended by then may still be working in it, and the folder is left as it is.
    /// </summary>
    TimeSpan StopAllowance { get; }

    /// <summary>
    /// Starts the step and returns when it is started; <see cref="StepExecution.Completion"/> ends
    /// when it has ended. Completion never throws for a failure of the step — that is an exit code.
    /// It throws <see cref="StepTransientException"/> when the runner itself could not run the step
    /// now, and <see cref="OperationCanceledException"/> when <paramref name="ct"/> was cancelled.
    /// </summary>
    Task<StepExecution> DispatchAsync(StepInvocation step, CancellationToken ct);

    /// <summary>Asks the step to stop: writes <c>ctl/cancel</c>, and does whatever else this runner can. Idempotent.</summary>
    Task CancelAsync(StepExecution execution, CancellationToken ct);
}

/// <summary>A runner's "not now": it could not run the step at this moment, and a later attempt may.</summary>
/// <param name="code">The stable code the step fails with when no attempt is left.</param>
/// <param name="message">What happened, for the server's log.</param>
/// <param name="inner">What caused it.</param>
public sealed class StepTransientException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;
}

/// <summary>Whether a runner can hold a step to what its plan asks.</summary>
public static class SandboxRequirements
{
    /// <summary>
    /// What <paramref name="profile"/> asks that <paramref name="runner"/> cannot hold a step to,
    /// each as a short phrase; empty when it can run it. No profile asks nothing.
    /// </summary>
    public static IReadOnlyList<string> Unmet(StepSandbox? profile, RunnerCapabilities runner)
    {
        ArgumentNullException.ThrowIfNull(runner);
        if (profile is null)
        {
            return [];
        }

        var unmet = new List<string>();
        if (profile.Network == StepSandbox.NoNetwork && !runner.NetworkIsolation)
        {
            unmet.Add("no network");
        }
        else if (profile.Network is not (StepSandbox.NoNetwork or StepSandbox.Egress))
        {
            unmet.Add("an unknown network rule");
        }

        // Read-only inputs are met by a copy per attempt as well as by a read-only mount: either
        // way nothing a step does reaches the store or a later step.
        if (profile.Inputs != StepSandbox.ReadOnlyInputs
            || runner.InputProtection is not (RunnerCapabilities.CopyInputs or RunnerCapabilities.BindInputs))
        {
            unmet.Add("read-only inputs");
        }

        switch (profile.Isolation)
        {
            case null:
                break;
            case StepSandbox.Confined or StepSandbox.PerJob:
                if (!runner.Confined)
                {
                    unmet.Add("confinement");
                }

                if (!runner.ResourceLimits)
                {
                    unmet.Add("resource limits");
                }

                if (profile.Isolation == StepSandbox.PerJob && !runner.PerJobIsolation)
                {
                    unmet.Add("isolation from other jobs");
                }

                break;
            default:
                unmet.Add("an unknown isolation");
                break;
        }

        return unmet;
    }
}
