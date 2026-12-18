// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>
/// Where a run's plan comes from once its fetch has succeeded: the commit's pipeline file, or the
/// project's settings, read and planned. A seam rather than a call because the executor tests run
/// plans of step types the real planner would never make.
/// </summary>
public interface IRunPlanSource
{
    /// <summary>The plan for a run whose fetch succeeded, or its problems. The fetch's artefact rows are saved by then.</summary>
    Task<PlannerResult> PlanAsync(PipelineRun run, PipelineProject project, PipelineStepRun fetch, CancellationToken ct);
}
