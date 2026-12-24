// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>Where one attempt of a step goes, or why it goes nowhere.</summary>
/// <param name="Runner">The runner that takes it; null when none does.</param>
/// <param name="Capabilities">What the step's sandbox is held to on that runner; null exactly when there is no runner.</param>
/// <param name="FailureCode">With no runner: the stable code the attempt ends with.</param>
/// <param name="Passing">With no runner: whether a later attempt may find one, so that the queue tries the step again.</param>
/// <param name="TransferAllowance">What the step's time limit gains for bringing its files to the runner and back; zero for one on this server.</param>
public sealed record StepRoute(
    IStepRunner? Runner, RunnerCapabilities? Capabilities, string? FailureCode, bool Passing, TimeSpan TransferAllowance)
{
    /// <summary>The attempt goes to <paramref name="runner"/>, held to <paramref name="capabilities"/>.</summary>
    public static StepRoute To(IStepRunner runner, RunnerCapabilities capabilities, TimeSpan transferAllowance = default)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(capabilities);
        return new StepRoute(runner, capabilities, null, Passing: false, transferAllowance);
    }

    /// <summary>Nothing takes the attempt, for <paramref name="failureCode"/>.</summary>
    public static StepRoute None(string failureCode, bool passing) => new(null, null, failureCode, passing, TimeSpan.Zero);
}

/// <summary>One attempt that needs a runner.</summary>
/// <param name="Step">What the step is, for whoever may be sent it.</param>
/// <param name="Placement">Where its plan says it runs.</param>
/// <param name="Attempt">The attempt, from 1.</param>
/// <param name="PreviousFailureCode">
/// How the attempt before it ended when a worker had it and failed it, or null. Never the code on
/// that attempt's own row: a failure in passing leaves the row open, and the claim that opened this
/// attempt has stamped it as lost, whatever it was.
/// </param>
public sealed record StepRouteQuestion(WorkerTaskFacts Step, string Placement, int Attempt, string? PreviousFailureCode);

/// <summary>
/// Which runner takes a step, and what follows from that before there is an attempt: the tool a
/// reusable result is looked up by, whether a build can be compiled at all, and how long an honest
/// holder can keep a step. The one place that chooses; everything that needs the choice asks here.
/// </summary>
/// <remarks>
/// It answers for the runners of this installation: a step goes to the first that serves its
/// placement, and a build can be compiled when the installation's compiler can. No answer reads the
/// database.
/// </remarks>
public sealed class StepRouter(IEnumerable<IStepRunner> localRunners, ISurveyCompiler compiler)
{
    private readonly IReadOnlyList<IStepRunner> local = [.. localRunners];

    /// <summary>
    /// What a step on another machine can add to the longest an honest holder keeps a step's fence:
    /// its wait for a machine, that runner's stop, and the transfers. Zero, all three, while steps
    /// run here alone.
    /// </summary>
    public (TimeSpan Wait, TimeSpan Stop, TimeSpan Transfer) RemoteHold => (TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);

    /// <summary>The installation's own runner that serves <paramref name="placement"/> now; null when none does.</summary>
    public IStepRunner? LocalRunner(string placement) => local.FirstOrDefault(r => r.Serves(placement));

    /// <summary>The runner for one attempt, and what the step's sandbox is held to there; or why there is none.</summary>
    public Task<StepRoute> RouteAsync(StepRouteQuestion question, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(question);
        return Task.FromResult(LocalRunner(question.Placement) is { } runner
            ? StepRoute.To(runner, runner.Capabilities)
            : StepRoute.None(PipelineFailureSentences.CapabilityMissing, passing: false));
    }

    /// <summary>
    /// The tool entry of the reuse key (<see cref="StepReuse.ToolEntry"/>) that a step of this
    /// placement would be run with now, or null when it is not known: with no runner, or with one
    /// that does not say.
    /// </summary>
    public Task<string?> ToolEntryAsync(WorkerTaskFacts step, string placement, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(step);
        var capabilities = LocalRunner(placement)?.Capabilities;
        return Task.FromResult(StepReuse.ToolEntry(capabilities?.ToolVersion, capabilities?.ToolEnvironment));
    }

    /// <summary>
    /// Whether a build of the link <paramref name="projectId"/> can be compiled now, and confined;
    /// with no link, whether this installation's own compiler can.
    /// </summary>
    /// <returns>
    /// <c>Confined</c> is false whenever <c>Available</c> is. <c>Warning</c> is the plan's warning to
    /// give when nothing can, in place of the usual one; null for the usual one.
    /// </returns>
    public Task<(bool Available, bool Confined, string? Warning)> CompileStateAsync(Guid? projectId, CancellationToken ct) =>
        Task.FromResult((compiler.IsAvailable, compiler.IsAvailable && compiler.Confined, (string?)null));

    /// <summary>
    /// A step as the question who may be sent it knows it. A step that asks nothing of a worker —
    /// one that runs in the application — has an empty capability, which no worker has.
    /// </summary>
    /// <param name="type">Its type.</param>
    /// <param name="runId">The build it belongs to.</param>
    /// <param name="placement">Where its plan says it runs.</param>
    /// <param name="planned">The sandbox its plan gives it; null for its type's.</param>
    /// <param name="timeoutSeconds">Its time limit.</param>
    /// <param name="inputBytes">Its inputs' sizes, together; 0 when they are not known yet.</param>
    /// <param name="maxOutputBytes">The most it may write; 0 when it is not known yet.</param>
    public static WorkerTaskFacts FactsOf(
        IStepType type, Guid runId, string placement, StepSandbox? planned, int timeoutSeconds, long inputBytes = 0, long maxOutputBytes = 0)
    {
        ArgumentNullException.ThrowIfNull(type);
        return new WorkerTaskFacts(
            runId,
            StepPlacements.CapabilityOf(placement) ?? string.Empty,
            StepTypeName.Of(type),
            planned ?? type.Sandbox,
            type.DisclosesExactLocation,
            timeoutSeconds,
            inputBytes,
            maxOutputBytes);
    }
}
