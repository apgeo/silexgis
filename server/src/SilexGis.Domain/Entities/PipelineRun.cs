// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Linq.Expressions;

namespace SilexGis.Domain.Entities;

/// <summary>What started a run. Stored as smallint; append, never renumber.</summary>
public enum PipelineTrigger : short
{
    /// <summary>The watched branch's head changed.</summary>
    Poll = 0,

    /// <summary>Someone asked for a build.</summary>
    Manual = 1,

    /// <summary>Someone asked for an ended build to be run again, from one of its steps or from where it stopped.</summary>
    Retry = 2,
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

    /// <summary>Stopped, or never started, because somebody asked for the run to stop.</summary>
    Cancelled = 5,
}

/// <summary>How one attempt of a step ended. Stored as smallint; append, never renumber.</summary>
public enum PipelineAttemptStatus : short
{
    Running = 0,
    Succeeded = 1,
    Failed = 2,
    Cancelled = 3,

    /// <summary>Its runner stopped reporting; closed by the next claim of the step or by the sweep.</summary>
    Lost = 4,
}

/// <summary>Where the definition a run was planned from came from. Stored as smallint; append, never renumber.</summary>
public enum PipelineDefinitionSource : short
{
    /// <summary>The project's own settings: the repository has no pipeline file.</summary>
    Project = 0,

    /// <summary>The pipeline file in the commit that was built.</summary>
    Repository = 1,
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

    /// <summary>The hash of the resolved definition the plan was made from; null until planned.</summary>
    public string? DefinitionHash { get; set; }

    /// <summary>Where that definition came from; null until planned.</summary>
    public PipelineDefinitionSource? DefinitionSource { get; set; }

    /// <summary>The commit's time, read from its snapshot; null until fetched, or when the snapshot does not say.</summary>
    public DateTimeOffset? CommitTime { get; set; }

    /// <summary>Why planning failed, as a JSON array of problems; null otherwise.</summary>
    public string? Problems { get; set; }

    /// <summary>
    /// The trace the build belongs to, as the W3C trace context its spans are made under; null when no
    /// collector was being told anything as the build was asked for. It holds two identifiers and
    /// nothing of the build.
    /// </summary>
    public string? TraceParent { get; set; }

    /// <summary>The run this one runs again; null for a run that is not a retry, or once that run was deleted.</summary>
    public Guid? RetryOfRunId { get; set; }

    /// <summary>The step a retry starts again from: it and everything after it run, nothing of theirs is reused.</summary>
    public string? RetryFromStep { get; set; }

    /// <summary>
    /// For a trial build, the scale it draws at in place of the one its definition gives, as 1 to
    /// this; null for an ordinary build. A trial builds a commit as any build does, with this one
    /// difference shown wherever it is listed, and makes no version of the survey: it changes
    /// nothing in the repository, the link's settings or the survey, is never the latest build to
    /// run again, and is kept and removed by the store's rules as any build is.
    /// </summary>
    public int? TrialScale { get; set; }

    /// <summary>
    /// Whether this is the trial build of a survey joined to the project: the commit with the join's
    /// changed files put into it. It stays true when the join is gone, so that what was a trial can
    /// never be taken for an ordinary build of the commit.
    /// </summary>
    public bool JoinTrial { get; set; }

    /// <summary>The join a trial build tries; null for any other build, and once the join is gone.</summary>
    public Guid? JoinId { get; set; }

    /// <summary>The hash of the set of changed files a join's trial builds with, as it was when the trial was asked for.</summary>
    public string? JoinChangeSet { get; set; }

    /// <summary>
    /// Whether the build is a trial of any kind. A trial makes no version of the survey: it records
    /// no release, says nothing new of the branch, tells nobody outside, is never the repository's
    /// latest build and is not run again. Everything that must hold of every trial asks this;
    /// <see cref="TrialScale"/> is read only by what is about a trial of a scale.
    /// </summary>
    public bool IsTrial => TrialScale is not null || JoinTrial;

    /// <summary>The opposite of <see cref="IsTrial"/>, for a query: the builds that stand for the repository.</summary>
    public static Expression<Func<PipelineRun, bool>> IsOrdinary { get; } = r => r.TrialScale == null && !r.JoinTrial;

    /// <summary>
    /// The release the build recorded, or found standing because nothing it reads had changed;
    /// null for a build that recorded none, or once that release is gone.
    /// </summary>
    public Guid? ReleaseId { get; set; }

    /// <summary>
    /// The caves the link covered when the build was planned. The build, its logs and its files are
    /// held to them for good. Null for a build planned before the column existed: it is held to the
    /// link's caves as they are now.
    /// </summary>
    public Guid[]? CoveredCaves { get; set; }

    /// <summary>When somebody asked for the run to stop; null while nobody has.</summary>
    public DateTimeOffset? CancelRequestedAt { get; set; }

    /// <summary>Who asked for it to stop.</summary>
    public Guid? CancelRequestedBy { get; set; }

    /// <summary>
    /// When somebody marked the ended build to be kept; null for a build that is not kept. A kept
    /// build is never removed by the count of builds kept, the space limits or the clean-up — only
    /// with its repository, or once it is no longer kept. Its files still count against its
    /// repository's space limit and the limit of all repositories together.
    /// </summary>
    public DateTimeOffset? KeptAt { get; set; }

    /// <summary>Who marked it to be kept; null when it is not kept.</summary>
    public Guid? KeptBy { get; set; }

    /// <summary>Why it is kept, in the words of who kept it; null for none.</summary>
    public string? KeptNote { get; set; }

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

    /// <summary>The canonical hash of the step's parameters.</summary>
    public string? ParamsHash { get; set; }

    /// <summary>Where the plan says the step runs, such as <c>api</c> or <c>worker:therion</c>.</summary>
    public string? Placement { get; set; }

    /// <summary>The runner that ran it, such as <c>in-process</c> or <c>therion-service</c>.</summary>
    public string? Worker { get; set; }

    /// <summary>The pipeline file's target the step belongs to; null for a step of no one target.</summary>
    public string? TargetId { get; set; }

    /// <summary>The plan's resource class for the step.</summary>
    public string? ResourceClass { get; set; }

    /// <summary>How long the plan lets the step run.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>Whether the step can be stopped midway without leaving a half-written record.</summary>
    public bool Cancellable { get; set; }

    /// <summary>When its job was queued; null while it waits for the steps before it.</summary>
    public DateTimeOffset? EnqueuedAt { get; set; }

    /// <summary>Its inputs as JSON, <c>{ "port": ["path:sha256", …] }</c>, written when it became runnable.</summary>
    public string? InputHashes { get; set; }

    /// <summary>What an equal earlier result is found by; null for a step that is not reused.</summary>
    public string? ReuseKey { get; set; }

    /// <summary>
    /// Whether an earlier step's result stands in for this one, which was then not run. Kept apart
    /// from <see cref="ReusedFromStepRunId"/>, which retention sets null when that step's run goes:
    /// the step was reused all the same.
    /// </summary>
    public bool Reused { get; set; }

    /// <summary>The earlier step whose result stands in for this one, which was then not run; null once its run is pruned.</summary>
    public Guid? ReusedFromStepRunId { get; set; }

    /// <summary>The tool and its version, such as <c>therion 6.3.4</c>, where the step ran one.</summary>
    public string? ToolVersion { get; set; }

    /// <summary>
    /// A fingerprint of the programs the tool ran besides itself, as the result reported it; copied
    /// with <see cref="ToolVersion"/> when the step is reused.
    /// </summary>
    public string? ToolEnvironment { get; set; }

    public int? ExitCode { get; set; }

    public string? ErrorCode { get; set; }

    /// <summary>The fixed sentence for <see cref="ErrorCode"/>; never the step's or the tool's own words.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>Resource use as JSON: the wall time and the bytes of output the engine measured.</summary>
    public string? Resources { get; set; }

    /// <summary>The <c>data</c> of the step's result, as JSON.</summary>
    public string? ResultData { get; set; }

    /// <summary>How far the running step says it has got, from 0 to 1.</summary>
    public float? ProgressFraction { get; set; }

    /// <summary>The English words for the running step's stage; <see cref="ProgressCode"/> is the stage itself.</summary>
    public string? ProgressMessage { get; set; }

    /// <summary>The running step's stage, a code of the closed list of stages, which the client words in the reader's language.</summary>
    public string? ProgressCode { get; set; }

    public DateTimeOffset? ProgressAt { get; set; }

    /// <summary>How many bytes of log the step has: the offset its next line is written at.</summary>
    public long LogBytes { get; set; }

    /// <summary>The log reached its cap and the rest was dropped.</summary>
    public bool LogTruncated { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One time a step was started. The step row carries the latest attempt's outcome; these keep them all.</summary>
public class PipelineStepAttempt
{
    /// <summary>The attempt's id, which the step contract names it by.</summary>
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineStepRunId { get; set; }

    /// <summary>From 1: the job's attempt count when it was claimed.</summary>
    public int Attempt { get; set; }

    public PipelineAttemptStatus Status { get; set; } = PipelineAttemptStatus.Running;

    public string? Worker { get; set; }

    /// <summary>The exit code as the launcher saw it; null for an attempt refused before it was dispatched.</summary>
    public int? ExitCode { get; set; }

    /// <summary>A timeout fired, as the launcher recorded it.</summary>
    public bool TimedOut { get; set; }

    public string? ErrorCode { get; set; }

    /// <summary>The fixed sentence for <see cref="ErrorCode"/>.</summary>
    public string? ErrorMessage { get; set; }

    public string? Resources { get; set; }

    /// <summary>The step's log length when the attempt started: where its lines begin.</summary>
    public long LogOffset { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }
}

/// <summary>
/// One chunk of a step's log. A step's log is its chunks in offset order, across attempts; they are
/// only ever appended.
/// </summary>
public class PipelineStepLog
{
    public long Id { get; set; }

    public Guid PipelineStepRunId { get; set; }

    public int Attempt { get; set; }

    /// <summary>0 for SilexGIS's own lines, 1 for the tool's output.</summary>
    public short Stream { get; set; }

    /// <summary>Where the chunk starts in the step's log, in bytes of UTF-8.</summary>
    public long ByteOffset { get; set; }

    /// <summary>The chunk's length in bytes of UTF-8.</summary>
    public int Length { get; set; }

    public required string Content { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// One file a step wrote on one of its output ports, as the engine stored it: the content is in the
/// pipeline's store under <see cref="Sha256"/>, which the engine computed while copying it in.
/// </summary>
public class PipelineArtefact
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineRunId { get; set; }

    /// <summary>The step of this run whose output it is; for a reused step, the step that stood in.</summary>
    public Guid PipelineStepRunId { get; set; }

    /// <summary>The output port it was written on.</summary>
    public required string Port { get; set; }

    public required string Kind { get; set; }

    /// <summary>Its path within the step's outputs, in normal form.</summary>
    public required string Path { get; set; }

    public required string Sha256 { get; set; }

    public long SizeBytes { get; set; }

    /// <summary>The pipeline file's target it belongs to.</summary>
    public string? TargetId { get; set; }

    /// <summary>The pipeline file's id for the output it is.</summary>
    public string? OutputId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
