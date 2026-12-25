// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.TherionService.Worker;

/// <summary>What the worker's loop has to ask of its compiler besides running steps with it.</summary>
public interface IWorkerCompiler
{
    /// <summary>
    /// Whether it can compile now. Asked before anything is announced or claimed: a worker whose
    /// compiler is away takes no work, instead of costing every build an attempt.
    /// </summary>
    Task<bool> AnswersAsync(CancellationToken ct);

    /// <summary>
    /// Clears what earlier compiles left where the compiler works: the places of the attempts in
    /// <paramref name="ended"/>, whose processes are known to be gone, and whatever is too old to
    /// belong to anything.
    /// </summary>
    Task SweepAsync(IReadOnlyCollection<Guid> ended, CancellationToken ct);
}

/// <summary>The survey compiler this machine has: the service beside the worker, or one on the machine itself.</summary>
public sealed class WorkerCompiler(ISurveyCompiler compiler, TimeSpan staleAfter, TimeProvider clock, ILogger<WorkerCompiler> logger) : IWorkerCompiler
{
    private readonly HashSet<Guid> owed = [];

    /// <remarks>
    /// A compile service is asked now. What it last said is not enough: it is taken as confining its
    /// compiles until it has said otherwise, and an announcement made on that would promise what
    /// nobody has said.
    /// </remarks>
    public async Task<bool> AnswersAsync(CancellationToken ct)
    {
        if (compiler is not ServiceSurveyCompiler service)
        {
            return compiler.IsAvailable;
        }

        await service.AskVersionAsync().WaitAsync(ct);
        return service.State == SurveyCompilerServiceState.Answered;
    }

    /// <remarks>
    /// Only in the directory shared with a compile service, and only while it compiles in place there:
    /// otherwise it cannot be asked, and an attempt named here is remembered for the next time. Nothing
    /// is removed that the service does not confirm it is done with. Every compile of a task this
    /// process holds has ended when this is called, and a sibling's is younger than the age.
    /// </remarks>
    public async Task SweepAsync(IReadOnlyCollection<Guid> ended, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ended);
        if (compiler is not ServiceSurveyCompiler { SharedPathRoot: { } root } service)
        {
            return;
        }

        owed.UnionWith(ended);
        if (!service.PathModeInUse)
        {
            return;
        }

        var now = clock.GetUtcNow();
        IReadOnlySet<string> none = new HashSet<string>();
        if (owed.Count > 0)
        {
            // Whatever their age: the processes that ran these are gone. Any other run is answered
            // "not confirmed", which leaves it as it is.
            await PipelineWork.SweepSharedAsync(
                root, none, TimeSpan.Zero, now, async (run, c) => owed.Contains(run) && await service.ReleaseProjectPlaceAsync(run, c), ct);
            owed.RemoveWhere(run => !Directory.Exists(Path.Combine(root, run.ToString("N"))));
        }

        await PipelineWork.SweepSharedAsync(root, none, staleAfter, now, service.ReleaseProjectPlaceAsync, ct, logger);
    }
}
