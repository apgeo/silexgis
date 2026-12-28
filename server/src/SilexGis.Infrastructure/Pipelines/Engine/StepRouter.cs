// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Runners;
using SilexGis.Infrastructure.Pipelines.Workers;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>Where one attempt of a step goes, or why it goes nowhere.</summary>
/// <param name="Runner">The runner that takes it; null when none does.</param>
/// <param name="Capabilities">What the step's sandbox is held to on that runner; null exactly when there is no runner.</param>
/// <param name="FailureCode">With no runner: the stable code the attempt ends with.</param>
/// <param name="Passing">With no runner: whether a later attempt may find one, so that the queue tries the step again.</param>
/// <param name="Elsewhere">The step is offered to build workers first, so that this server has nothing to do for it until one has ended it or none took it.</param>
/// <param name="TransferAllowance">What the step's time limit gains for bringing its files to the runner and back; zero for one on this server.</param>
public sealed record StepRoute(
    IStepRunner? Runner, RunnerCapabilities? Capabilities, string? FailureCode, bool Passing, bool Elsewhere, TimeSpan TransferAllowance)
{
    /// <summary>The attempt goes to <paramref name="runner"/>, held to <paramref name="capabilities"/>.</summary>
    public static StepRoute To(IStepRunner runner, RunnerCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(capabilities);
        return new StepRoute(runner, capabilities, null, Passing: false, Elsewhere: false, TimeSpan.Zero);
    }

    /// <summary>The attempt is put on offer to build workers by <paramref name="runner"/>, held to <paramref name="capabilities"/>.</summary>
    public static StepRoute Offered(IStepRunner runner, RunnerCapabilities capabilities, TimeSpan transferAllowance) =>
        To(runner, capabilities) with { Elsewhere = true, TransferAllowance = transferAllowance };

    /// <summary>Nothing takes the attempt, for <paramref name="failureCode"/>.</summary>
    public static StepRoute None(string failureCode, bool passing) => new(null, null, failureCode, passing, Elsewhere: false, TimeSpan.Zero);
}

/// <summary>One attempt that needs a runner.</summary>
/// <param name="Step">What the step is, for whoever may be sent it.</param>
/// <param name="Placement">Where its plan says it runs.</param>
/// <param name="Attempt">The attempt, from 1.</param>
/// <param name="PreviousFailureCode">
/// How the attempt before it ended when a worker had it and failed it, or none was there to have it,
/// or null. Of a worker's failure it is read from the task the worker had, not from that attempt's
/// own row, which may say only that it was lost, or carry the worker's own code.
/// </param>
public sealed record StepRouteQuestion(WorkerTaskFacts Step, string Placement, int Attempt, string? PreviousFailureCode);

/// <summary>
/// Which runner takes a step, and what follows from that before there is an attempt: the tool a
/// reusable result is looked up by, whether a build can be compiled at all, and how long an honest
/// holder can keep a step. The one place that chooses; everything that needs the choice asks here.
/// </summary>
/// <remarks>
/// <para>
/// With build workers switched off it answers for the runners of this installation alone, and reads
/// nothing: a step goes to the first that serves its placement, and a build can be compiled when the
/// installation's compiler can.
/// </para>
/// <para>
/// With them on, a step that names a capability may also go to a worker: to one that may be sent the
/// build now, by the rule a claim and every download ask again. Which side is preferred is a setting,
/// and either stands in for the other: where this server could run the step itself, only a worker with
/// room for it is waited for, and not for long. The questions about workers are asked in a scope of its own,
/// because two of them come from inside the engine's transaction: they lock nothing, and do not see
/// what that transaction has not committed.
/// </para>
/// </remarks>
public sealed class StepRouter(
    IEnumerable<IStepRunner> localRunners,
    ISurveyCompiler compiler,
    RemoteWorkerStepRunner remote,
    IServiceScopeFactory scopes,
    IOptions<PipelineWorkerOptions> workers,
    IOptions<SurveyCompilerOptions> compilerOptions)
{
    /// <summary>
    /// The longest a worker that is there is waited for by a step this server could run itself: many
    /// times what one that is idle takes to answer, and short beside a compile.
    /// </summary>
    public static readonly TimeSpan ShortOffer = TimeSpan.FromSeconds(30);

    private readonly IReadOnlyList<IStepRunner> local = [.. localRunners];

    /// <summary>
    /// What a step on another machine can add to the longest an honest holder keeps a step's fence:
    /// its wait for a machine, that runner's stop, and the transfers. Zero, all three, while steps
    /// run here alone.
    /// </summary>
    /// <remarks>
    /// The wait is a lease longer than the setting: a step claimed at the last moment starts its own
    /// clock when its holder first shows itself, and that may be as late as the lease's end.
    /// </remarks>
    public (TimeSpan Wait, TimeSpan Stop, TimeSpan Transfer) RemoteHold => workers.Value is { Enabled: true } settings
        ? (settings.OfferWait + TimeSpan.FromSeconds(settings.LeaseSeconds), remote.StopAllowance, settings.TransferAllowance)
        : (TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);

    /// <summary>The installation's own runner that serves <paramref name="placement"/> now; null when none does.</summary>
    public IStepRunner? LocalRunner(string placement) => local.FirstOrDefault(r => r.Serves(placement));

    /// <summary>The runner for one attempt, and what the step's sandbox is held to there; or why there is none.</summary>
    public async Task<StepRoute> RouteAsync(StepRouteQuestion question, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(question);
        var (own, field) = await ChooseAsync(question.Step, question.Placement, WorkerFailed(question.PreviousFailureCode), ct);
        if (field is null)
        {
            return own is null
                ? StepRoute.None(PipelineFailureSentences.CapabilityMissing, passing: false)
                : StepRoute.To(own, own.Capabilities);
        }

        // Those who are there; with none, those who may come back, whom a step waits for once: one that
        // no worker took in all that time is not put on offer again until a worker is there.
        var asked = field.Ready.Count > 0 ? field.Ready
            : question.PreviousFailureCode == PipelineFailureSentences.WorkerUnavailable ? []
            : field.Able;
        if (asked.Count > 0)
        {
            return StepRoute.Offered(
                own is null ? remote : new OfferedStepRunner(remote, own, TermsFor(question.Step, field)),
                Least([.. asked.Select(r => r.Capabilities)]),
                workers.Value.TransferAllowance);
        }

        // One that may have the step and is not calling now may call later; the rest is for an administrator.
        return field.Able.Count > 0 ? StepRoute.None(PipelineFailureSentences.WorkerUnavailable, passing: true)
            : field.Refusals.Any(IsAboutTheBuild) ? StepRoute.None(PipelineFailureSentences.WorkerNotTrusted, passing: false)
            : field.Refusals.Any(r => r is WorkerRefusal.SandboxNotAttested or WorkerRefusal.SandboxUnmet)
                ? StepRoute.None(PipelineFailureSentences.RequirementRefused, passing: false)
            : field.AnyIssued ? StepRoute.None(PipelineFailureSentences.NoWorkerLeft, passing: false)
            : StepRoute.None(PipelineFailureSentences.CapabilityMissing, passing: false);
    }

    /// <summary>
    /// The tool entry of the reuse key (<see cref="StepReuse.ToolEntry"/>) that a step of this
    /// placement would be run with now, or null when it is not known: with no runner, with one that
    /// does not say, or with workers of which one would run it with another tool than the next.
    /// </summary>
    public async Task<string?> ToolEntryAsync(WorkerTaskFacts step, string placement, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(step);
        var (own, field) = await ChooseAsync(step, placement, workerFailed: false, ct);
        if (field is null)
        {
            var capabilities = own?.Capabilities;
            return StepReuse.ToolEntry(capabilities?.ToolVersion, capabilities?.ToolEnvironment);
        }

        var entries = field.Ready.Select(r => r.ToolEntry).Distinct(StringComparer.Ordinal).ToList();
        return entries.Count == 1 ? entries[0] : null;
    }

    /// <summary>
    /// Whether a build of the link <paramref name="projectId"/> is to be compiled, and confined; with
    /// no link, whether builds are compiled here at all: by this installation's own compiler, or by a
    /// worker that could be given a compile of some build — which one, is each build's own question.
    /// </summary>
    /// <remarks>
    /// Where nothing here can compile, a worker that may have the build is counted on also while it
    /// is not calling: the compile is planned, waits, and fails saying that no worker is there, and
    /// can be started again. Archived without a compile instead, the commit would count as built, and
    /// no look at the repository would come back to it once the worker is there.
    /// </remarks>
    /// <returns>
    /// <c>Confined</c> is false whenever <c>Available</c> is. <c>Warning</c> is the plan's warning to
    /// give when nothing can, in place of the usual one; null for the usual one.
    /// </returns>
    public async Task<(bool Available, bool Confined, string? Warning)> CompileStateAsync(Guid? projectId, CancellationToken ct)
    {
        var settings = workers.Value;
        var here = (Available: compiler.IsAvailable, Confined: compiler.IsAvailable && compiler.Confined);
        if (!settings.Enabled || here.Confined || (here.Available && settings.Prefer == WorkerPreference.Local))
        {
            return (here.Available, here.Confined, null);
        }

        var type = PipelineSteps.Find(PipelineSteps.TherionCompile)!;
        var limits = compilerOptions.Value;
        var step = FactsOf(type, Guid.Empty, type.Placement, null, (int)(limits.Timeout + PipelinePlanner.CompileAllowance).TotalSeconds, 0, limits.MaxOutputBytes);
        if (projectId is not { } id)
        {
            return await AnyWorkerCouldAsync(step, ct) ? (true, true, null) : (here.Available, false, null);
        }

        var field = await AskWorkersAsync(step, id, ct);
        return field.Ready.Count > 0 || (!here.Available && field.Able.Count > 0) ? (true, true, null)
            : (here.Available, false,
                !here.Available && field.Refusals.Count > 0 && field.Refusals.All(IsAboutTheBuild)
                    ? PipelinePlanner.WorkersMayNotReceiveWarning
                    : null);
    }

    /// <summary>A worker that may be sent a step.</summary>
    /// <param name="Capabilities">What it can hold the step to.</param>
    /// <param name="ToolEntry">The tool it would run it with.</param>
    /// <param name="Calls">It called of late.</param>
    /// <param name="OnDemand">It is started when there is work, so its silence says nothing.</param>
    /// <param name="Full">It holds as many steps as it may: by what this server gave it, not by what it says.</param>
    private sealed record AbleWorker(RunnerCapabilities Capabilities, string? ToolEntry, bool Calls, bool OnDemand, bool Full)
    {
        public bool Ready => Calls || OnDemand;

        public bool Free => Ready && !Full;
    }

    /// <summary>What the workers are to one step.</summary>
    /// <param name="Able">Those that may have it, calling or not.</param>
    /// <param name="Refusals">Why each other worker with the step's capability may not, but for those switched off or withdrawn.</param>
    /// <param name="AnyIssued">A worker was issued for the step's capability, whatever became of it since.</param>
    private sealed record WorkerField(IReadOnlyList<AbleWorker> Able, IReadOnlyList<WorkerRefusal> Refusals, bool AnyIssued)
    {
        /// <summary>Those that may have it and called of late, or are started when there is work.</summary>
        public IReadOnlyList<AbleWorker> Ready { get; } = [.. Able.Where(w => w.Ready)];
    }

    /// <summary>
    /// The one choice between the two sides: this installation's own runner for the step, or null
    /// also where that one could not hold it to its sandbox and a worker could; and what the workers
    /// are to it, null when the step is not for them and is run here if it can be. With both, the
    /// workers go first, and one of them has room for it.
    /// </summary>
    /// <param name="workerFailed">
    /// A worker had the step and failed it just now. It is run here then, if it can be, whatever is
    /// preferred: a worker that has died is taken for one that is there for a while yet, and one
    /// started on demand always is.
    /// </param>
    private async Task<(IStepRunner? Own, WorkerField? Workers)> ChooseAsync(
        WorkerTaskFacts step, string placement, bool workerFailed, CancellationToken ct)
    {
        var own = LocalRunner(placement);
        var settings = workers.Value;
        if (!settings.Enabled || StepPlacements.CapabilityOf(placement) is null
            || (own is not null && settings.Prefer == WorkerPreference.Local))
        {
            return (own, null);
        }

        // One of this server's that cannot hold the step to its sandbox would only refuse it.
        var fit = own is not null && SandboxRequirements.Unmet(step.Sandbox, own.Capabilities).Count == 0;
        if (fit && workerFailed)
        {
            return (own, null);
        }

        var field = await AskWorkersAsync(step, null, ct);
        if (own is not null && !fit)
        {
            return field.Able.Count > 0 ? (null, field) : (own, null);
        }

        return fit && !field.Able.Any(w => w.Free) ? (own, null) : (own, field);
    }

    /// <summary>
    /// How long a step this server could run itself is offered first: briefly to a worker that calls;
    /// where only one started on demand has room for it, for as long as any step waits, since starting
    /// a machine takes its time. Either way until no worker has room for it any more.
    /// </summary>
    private OfferTerms TermsFor(WorkerTaskFacts step, WorkerField field)
    {
        var longest = workers.Value.OfferWait;
        return new OfferTerms(
            field.Able.Any(w => w is { Free: true, Calls: true }) && ShortOffer < longest ? ShortOffer : longest,
            async ct => (await AskWorkersAsync(step, null, ct)).Able.Any(w => w.Free));
    }

    /// <summary>Whether a worker, calling or not, could be given such a step of some build: everything but whose build it is.</summary>
    private async Task<bool> AnyWorkerCouldAsync(WorkerTaskFacts step, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var trust = scope.ServiceProvider.GetRequiredService<WorkerTrust>();
        foreach (var worker in await scope.ServiceProvider.GetRequiredService<WorkerRegistry>().ListAsync(ct))
        {
            var facts = WorkerTrust.FactsOf(worker, await trust.HasOperatorAsync(worker, ct));
            if (WorkerOffer.Refusal(facts, WorkerTrust.AnnouncementOf(worker), step) == WorkerRefusal.None)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Asks of every worker whether it may be sent a step of its build, or, with a link, of the link's builds in general.</summary>
    private async Task<WorkerField> AskWorkersAsync(WorkerTaskFacts step, Guid? projectId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var project = projectId is { } id ? await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) : null;
        if (projectId is not null && project is null)
        {
            return new WorkerField([], [], AnyIssued: false);
        }

        var registry = scope.ServiceProvider.GetRequiredService<WorkerRegistry>();
        var trust = scope.ServiceProvider.GetRequiredService<WorkerTrust>();
        var online = await registry.OnlineAsync(TimeSpan.FromSeconds(workers.Value.OnlineSeconds), ct);
        var holding = await registry.HoldingAsync(ct);
        var able = new List<AbleWorker>();
        var refusals = new List<WorkerRefusal>();
        var issued = (await registry.ListAsync(ct)).Where(w => w.Capabilities.Contains(step.Capability)).ToList();
        foreach (var worker in issued.Where(w => w is { Enabled: true, RevokedAt: null }))
        {
            var account = await trust.OperatorAsync(worker, ct);
            var refusal = (project is null
                ? await trust.MayReceiveAsync(worker, account, step, ct)
                : await trust.MayReceiveAsync(worker, account, step, project, ct)).Refusal;
            if (refusal != WorkerRefusal.None)
            {
                refusals.Add(refusal);
                continue;
            }

            var said = WorkerTrust.AnnouncementOf(worker)!;
            able.Add(new AbleWorker(
                WorkerOffer.Effective(said.Runner, worker.SandboxAttested),
                said.Steps.First(s => s.Type == step.StepType).ToolEntry,
                online.Contains(worker.Id),
                worker.OnDemand,
                holding.GetValueOrDefault(worker.Id) >= worker.MaxConcurrent));
        }

        return new WorkerField(able, refusals, issued.Count > 0);
    }

    private static bool WorkerFailed(string? previousFailureCode) =>
        previousFailureCode is PipelineFailureSentences.WorkerUnavailable or PipelineFailureSentences.WorkerLost;

    /// <summary>A refusal that a change of the build's caves or of the account's rights would lift, not one of the machine.</summary>
    private static bool IsAboutTheBuild(WorkerRefusal refusal) =>
        refusal is WorkerRefusal.OperatorMayNotHold or WorkerRefusal.ExactLocationsOff;

    /// <summary>What every one of several can be held to, member by member: which of them will take the step is not known.</summary>
    private static RunnerCapabilities Least(IReadOnlyList<RunnerCapabilities> each) => new(
        each.All(c => c.CancelStep),
        each.All(c => c.LiveLogs),
        each.All(c => c.NetworkIsolation),
        each.All(c => c.ResourceLimits),
        each.All(c => c.Confined),
        each.All(c => c.PerJobIsolation),
        each.All(c => c.ResourceMetrics),
        each.Select(c => c.InputProtection).Distinct(StringComparer.Ordinal).Count() == 1 ? each[0].InputProtection : RunnerCapabilities.CopyInputs,
        each.Min(c => c.MaxInputBytes),
        each.Min(c => c.MaxOutputBytes),
        ToolVersion: null);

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
