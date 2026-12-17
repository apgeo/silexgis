// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>What started a run. Stored as smallint; append, never renumber.</summary>
public enum PipelineTrigger : short
{
    /// <summary>The watched branch's head changed.</summary>
    Poll = 0,

    /// <summary>Someone asked for a build.</summary>
    Manual = 1,
}

/// <summary>Where a run or one of its steps stands. Stored as smallint; append, never renumber.</summary>
public enum PipelineStatus : short
{
    Queued = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,

    /// <summary>Never run, because a step before it failed.</summary>
    Skipped = 4,
}

/// <summary>
/// One build of a pipeline project: a commit, the plan it was run by, and how it ended.
/// </summary>
/// <remarks>
/// The plan is stored with the run in its tool-neutral, versioned form, so that what a run did can
/// be read back whatever later code plans differently. The run's steps are rows of their own
/// (<see cref="PipelineStepRun"/>), one per step of the plan, written when the run is planned —
/// when it starts, because a build somebody asked for learns its commit only then.
/// </remarks>
public class PipelineRun : ITimestamped
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineProjectId { get; set; }

    public PipelineTrigger Trigger { get; set; }

    /// <summary>The ref that was built, such as <c>refs/heads/main</c>.</summary>
    public required string Ref { get; set; }

    /// <summary>
    /// The commit built, full hexadecimal; null for a build somebody asked for until the run has
    /// read the branch's head.
    /// </summary>
    public string? CommitSha { get; set; }

    /// <summary>The run plan, as JSON; null until the run knows its commit and is planned.</summary>
    public string? Plan { get; set; }

    /// <summary>The plan's schema, such as <c>silexgis/run-plan@1</c>; null until planned.</summary>
    public string? PlanSchema { get; set; }

    public PipelineStatus Status { get; set; } = PipelineStatus.Queued;

    /// <summary>A stable code for why the run failed; null otherwise.</summary>
    public string? ErrorCode { get; set; }

    /// <summary>A sentence for the reader saying why it failed; null otherwise.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>The survey upload the build was imported as, once the snapshot is stored.</summary>
    public Guid? SurveyUploadId { get; set; }

    /// <summary>Who asked; null for a run the watched branch started.</summary>
    public Guid? RequestedBy { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One step of a run, as its plan names it.</summary>
public class PipelineStepRun : ITimestamped
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineRunId { get; set; }

    /// <summary>The step's id within the plan.</summary>
    public required string StepId { get; set; }

    /// <summary>The step type and its version, such as <c>therion.compile@1</c>.</summary>
    public required string StepType { get; set; }

    /// <summary>The step's position in the plan, from zero.</summary>
    public int Position { get; set; }

    public PipelineStatus Status { get; set; } = PipelineStatus.Queued;

    /// <summary>How many times the step has been started.</summary>
    public int Attempt { get; set; }

    /// <summary>The ids of the steps this one waits for, as the plan names them.</summary>
    public string[] DependsOn { get; set; } = [];

    /// <summary>The hash of the step's parameters. Unfilled until steps are reused across runs.</summary>
    public string? ParamsHash { get; set; }

    /// <summary>The worker that ran the step. Unfilled while every step runs in the application.</summary>
    public string? Worker { get; set; }

    /// <summary>The tool and its version, such as <c>therion 6.3.4</c>, where the step ran one.</summary>
    public string? ToolVersion { get; set; }

    public int? ExitCode { get; set; }

    public string? ErrorCode { get; set; }

    /// <summary>Resource use as JSON. Unfilled until steps measure themselves.</summary>
    public string? Resources { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
