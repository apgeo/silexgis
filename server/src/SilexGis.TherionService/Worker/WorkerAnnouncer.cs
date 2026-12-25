// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.TherionService.Worker;

/// <summary>
/// What the worker says of itself: what each of its capabilities' runner can run, for how long, and
/// what that runner can hold a step to. Made anew for every call, from what the runner says then.
/// </summary>
/// <param name="runners">The runners this program has.</param>
/// <param name="capabilities">What it announces.</param>
/// <param name="software">Its program and version.</param>
/// <param name="timeLimit">The longest time limit of a step of a type it can honour whole, in seconds (<see cref="CompileTimeLimit"/> for a compile).</param>
/// <param name="catalogue">The step types there are; the application's own when not given.</param>
/// <param name="freeDisk">Free space where it works; null when it cannot tell.</param>
public sealed class WorkerAnnouncer(
    IReadOnlyList<IStepRunner> runners,
    IReadOnlyList<string> capabilities,
    string software,
    Func<IStepType, int> timeLimit,
    IStepCatalogue? catalogue = null,
    Func<long?>? freeDisk = null)
{
    // What every JSON reader keeps exactly, and the most the protocol's schemas take.
    private const long MaxBytes = 9007199254740991;

    private const int MaxSeconds = 604800;

    private static readonly RunnerCapabilities Nothing = new(
        false, false, false, false, false, false, false, RunnerCapabilities.CopyInputs, 0, 0, ToolVersion: null);

    private readonly IStepCatalogue types = catalogue ?? new PipelineStepCatalogue();

    public IReadOnlyList<string> Capabilities => capabilities;

    /// <summary>
    /// The time limit a compile is announced with: the compiler's own and
    /// <see cref="PipelinePlanner.CompileAllowance"/>, as a plan makes the limit of its compiles.
    /// Announced as the compiler's alone, every compile planned by a server of the same settings would
    /// be longer than the worker says it can honour, and none would ever be offered to it.
    /// </summary>
    public static int CompileTimeLimit(SurveyCompilerOptions compiler)
    {
        ArgumentNullException.ThrowIfNull(compiler);
        return (int)(compiler.Timeout + PipelinePlanner.CompileAllowance).TotalSeconds;
    }

    /// <summary>The runner that runs steps asking for <paramref name="capability"/>, or null.</summary>
    public IStepRunner? RunnerFor(string capability) =>
        capabilities.Contains(capability, StringComparer.Ordinal) ? runners.FirstOrDefault(r => r.Serves(Placement(capability))) : null;

    /// <summary>The step type named, when this worker announces it now; else null.</summary>
    public IStepType? TypeOf(string capability, string stepType) =>
        types.Find(stepType) is { Retired: false } type && type.Placement == Placement(capability) && RunnerFor(capability) is not null
            ? type
            : null;

    /// <summary>The longest a step of <paramref name="type"/> may run here, in seconds.</summary>
    public int TimeLimitOf(IStepType type) => Math.Clamp(timeLimit(type), 1, MaxSeconds);

    public WorkerAnnouncement Announce(bool once)
    {
        var serving = capabilities.Select(c => (Capability: c, Runner: RunnerFor(c))).ToList();
        var reported = (serving.FirstOrDefault(s => s.Runner is not null).Runner?.Capabilities ?? Nothing) switch
        {
            var said => said with { MaxInputBytes = Bytes(said.MaxInputBytes), MaxOutputBytes = Bytes(said.MaxOutputBytes) },
        };
        var steps = new List<WorkerStepSupport>();
        foreach (var (capability, runner) in serving)
        {
            if (runner is null)
            {
                continue;
            }

            var tool = runner.Capabilities;
            steps.AddRange(types.All
                .Where(t => !t.Retired && t.Placement == Placement(capability))
                .Select(t => new WorkerStepSupport(StepTypeName.Of(t), tool.ToolVersion, tool.ToolEnvironment, TimeLimitOf(t))));
        }

        return new WorkerAnnouncement(
            WorkerProtocol.Version, software, capabilities, steps, WorkerRunnerReport.Of(reported), freeDisk?.Invoke() is { } free ? Bytes(free) : null, once);
    }

    private static string Placement(string capability) => "worker:" + capability;

    private static long Bytes(long value) => Math.Clamp(value, 0, MaxBytes);
}
