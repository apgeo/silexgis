// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>
/// One try at a step of a scan's processing: what the application handed to a worker, for which
/// run, with which parameters and inputs, until when, and how it ended.
/// </summary>
/// <remarks>
/// <para>
/// The row is the application's own memory of the work it gave out. What lies in the directory it
/// shares with the worker is a claim by a container that parses strangers' files; that a job there
/// is the one this run asked for is decided here, by comparing the run, the step, the parameters
/// and the inputs. It is what lets a run whose application was restarted take up the job it left
/// instead of throwing hours of work away, and know which of its steps it has already done.
/// </para>
/// <para>
/// It names no place, no person and no file, and holds no sentence: the worker's own words stay on
/// the upload, behind the right to write to the cave.
/// </para>
/// </remarks>
public class ScanStepRun
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The upload whose processing the step belongs to.</summary>
    public Guid SurveyUploadId { get; set; }

    /// <summary>
    /// The run: the id of its job in the queue, which survives a restart and is new for every time
    /// somebody asks for the scan to be processed. Not a foreign key, because a queue row is the
    /// queue's to delete.
    /// </summary>
    public long JobId { get; set; }

    /// <summary>The step, by its registry id, such as <c>py3dtiles.tile</c>.</summary>
    public required string StepId { get; set; }

    /// <summary>From 1; 2 for the second try after the worker was stopped in the first.</summary>
    public int Attempt { get; set; } = 1;

    public ScanStepRunStatus Status { get; set; } = ScanStepRunStatus.Running;

    /// <summary>The hash of the step's resolved parameters, as on the artefacts it makes.</summary>
    public required string ParamsHash { get; set; }

    /// <summary>The artefacts the step reads, in the step's own order.</summary>
    public Guid[] InputArtifactIds { get; set; } = [];

    /// <summary>
    /// The name of the job's directory in the worker's hand-off directory; null for a step the
    /// application does itself, and for one whose products were kept.
    /// </summary>
    public string? Directory { get; set; }

    /// <summary>
    /// Which worker the step is done by, by a word of the application's own; null for a step no
    /// worker does, and in a row from before two scans could be processed at once, whose step is
    /// taken to need whichever worker is asked about.
    /// </summary>
    public string? Worker { get; set; }

    /// <summary>
    /// What the step was estimated to add to the file store, in bytes, when it was handed over:
    /// another scan's step does not count on that room meanwhile. Null as <see cref="Worker"/> is.
    /// </summary>
    public long? EstimatedStoreBytes { get; set; }

    /// <summary>What the step was estimated to need on the worker's disk, in bytes. As <see cref="EstimatedStoreBytes"/>.</summary>
    public long? EstimatedWorkerBytes { get; set; }

    /// <summary>When the step was handed over: the moment its request was about to be left for the worker.</summary>
    public DateTimeOffset IssuedAt { get; set; }

    /// <summary>
    /// When the job is called off, by the time limit as it stood when it was issued; null while its
    /// inputs are still being copied, and for a step no worker does.
    /// </summary>
    public DateTimeOffset? DeadlineAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>The tool the worker says it ran.</summary>
    public string? Tool { get; set; }

    /// <summary>The tool's version, as the worker reported it.</summary>
    public string? ToolVersion { get; set; }

    /// <summary>How long the worker says it took; null when what it said cannot be so.</summary>
    public double? Seconds { get; set; }

    /// <summary>Why the step failed, as a stable <c>survey_pipeline.*</c> code. Never a sentence.</summary>
    public string? ErrorCode { get; set; }
}

/// <summary>
/// How a try at a scan's step stands. Stored as smallint; values are part of the schema contract —
/// append, never renumber.
/// </summary>
public enum ScanStepRunStatus : short
{
    /// <summary>Under way: with the worker, or being made ready for it, or its products being stored.</summary>
    Running = 0,

    /// <summary>Done, its products stored and what it found recorded.</summary>
    Succeeded = 1,

    /// <summary>Not done, because an earlier run's products still fit.</summary>
    Kept = 2,

    Failed = 3,

    /// <summary>Called off because somebody asked for the run to stop.</summary>
    Stopped = 4,

    /// <summary>Given up without an answer being used: its run ended, or no longer wanted it.</summary>
    Lost = 5,
}
