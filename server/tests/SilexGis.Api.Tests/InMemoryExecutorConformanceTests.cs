// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>The executor conformance suite on the in-memory executor: no database, no queue.</summary>
public sealed class InMemoryExecutorConformanceTests : ExecutorConformance
{
    protected override IConformanceExecutor Create(ConformanceSetup setup)
    {
        var executor = new InMemoryExecutor(
            setup.Catalogue,
            new FixedPlanSource(setup.Plan),
            [setup.Runner],
            new PipelineArtefactStore(setup.StoreRoot),
            setup.WorkRoot)
        {
            CancelGrace = setup.CancelGrace,
            AfterInputs = setup.AfterInputs,
        };
        return new Adapter(executor, Guid.CreateVersion7());
    }

    private sealed class Adapter(InMemoryExecutor executor, Guid projectId) : IConformanceExecutor
    {
        public Task<Guid> StartAsync(string commit) => executor.StartAsync(projectId, "refs/heads/main", commit);

        public Task<Guid> RetryAsync(Guid runId, string fromStep) => executor.RetryAsync(runId, fromStep);

        public Task DrainAsync() => executor.DrainAsync(CancellationToken.None);

        public Task<bool> CancelAsync(Guid runId) => executor.RequestCancelAsync(runId);

        public Task ClaimAgainAsync(Guid stepRunId) => executor.ClaimAgainAsync(stepRunId, CancellationToken.None);

        public Task<ConformanceRun> ReadAsync(Guid runId)
        {
            var run = executor.Run(runId);
            var steps = executor.StepsOf(runId);
            var byId = steps.ToDictionary(s => s.Row.Id, s => s.Row.StepId);
            return Task.FromResult(new ConformanceRun(
                runId,
                run.Row.Status,
                run.Row.ErrorCode,
                run.Row.ErrorMessage,
                [
                    .. steps.Select(s => new ConformanceStep(
                        s.Row.Id,
                        s.Row.StepId,
                        s.Row.Status,
                        s.Row.ErrorCode,
                        s.ErrorMessage,
                        s.ReusedFrom,
                        s.ReuseKey,
                        s.LogBytes,
                        [.. executor.AttemptsOf(s.Row.Id).Select(a => new ConformanceAttempt(a.Attempt, a.Status, a.ExitCode, a.TimedOut, a.ErrorCode, a.LogOffset))])),
                ],
                [.. executor.ArtefactsOf(runId).Select(a => new ConformanceArtefact(byId[a.StepRunId], a.Port, a.Path, a.Sha256, a.SizeBytes))]));
        }

        public Task<IReadOnlyList<ConformanceLogChunk>> ReadLogAsync(Guid stepRunId, long offset, int limit) =>
            Task.FromResult<IReadOnlyList<ConformanceLogChunk>>(
                [.. executor.ReadLog(stepRunId, offset, limit).Select(c => new ConformanceLogChunk(c.Attempt, c.Stream, c.ByteOffset, c.Content))]);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
