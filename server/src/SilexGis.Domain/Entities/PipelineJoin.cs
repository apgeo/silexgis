// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>Where the preparing of a join stands. Stored as smallint; append, never renumber.</summary>
public enum PipelineJoinState : short
{
    /// <summary>The repository's newest commit and the survey are being read.</summary>
    Preparing = 0,

    /// <summary>Both sides are read; stations can be chosen. The present request has not been checked.</summary>
    Ready = 1,

    /// <summary>The present request is being checked.</summary>
    Checking = 2,

    /// <summary>The present request was checked; its findings, and its changed files when nothing stops them, are kept.</summary>
    Checked = 3,

    /// <summary>The preparing or the checking ended for a reason the code names.</summary>
    Failed = 4,
}

/// <summary>Which of the two surveys being joined a station belongs to. Stored as smallint; append, never renumber.</summary>
public enum PipelineJoinSide : short
{
    /// <summary>The survey being joined.</summary>
    New = 0,

    /// <summary>The project it is joined to.</summary>
    Project = 1,
}

/// <summary>Why a station is offered first when somebody chooses one. Stored as smallint; append, never renumber.</summary>
public enum PipelineJoinStationHint : short
{
    /// <summary>The other survey has a station of the same name.</summary>
    SameName = 0,

    /// <summary>One shot only reaches it: the end of a passage.</summary>
    EndOfPassage = 1,
}

/// <summary>
/// One person's preparing of the files that join a survey of SilexGIS to a Therion project in a
/// linked repository: what the repository held when it was read, what the person asked for, and
/// what came of checking it.
/// </summary>
/// <remarks>
/// <para>
/// A join writes nothing to the repository. What it makes is a set of changed files, kept in the
/// build store's own folder for joins, which its maker downloads and which a trial build tries.
/// It is its maker's alone, and is removed with its files and its trial builds a few days after its
/// last change.
/// </para>
/// <para>
/// No coordinate is ever kept on the row or its stations outside <see cref="Request"/>, which holds
/// the coordinates its maker typed for a fixed point, when they typed one.
/// </para>
/// </remarks>
public class PipelineJoin : ITimestamped
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineProjectId { get; set; }

    /// <summary>The upload that holds the survey being joined.</summary>
    public Guid SurveyUploadId { get; set; }

    public Guid RequestedBy { get; set; }

    public PipelineJoinState State { get; set; } = PipelineJoinState.Preparing;

    /// <summary>The ref <see cref="BaseSha"/> was read from, such as <c>refs/heads/main</c>; the one to be read until it was.</summary>
    public required string BaseRef { get; set; }

    /// <summary>The commit read, full hexadecimal; null until it was.</summary>
    public string? BaseSha { get; set; }

    /// <summary>
    /// The build target whose Therion configuration said where the project begins; null until the
    /// project was read.
    /// </summary>
    public string? TargetId { get; set; }

    /// <summary>What its maker asked for, as JSON; null until they asked for anything.</summary>
    public string? Request { get; set; }

    /// <summary>The version of <see cref="Request"/>'s form.</summary>
    public int RequestVersion { get; set; } = 1;

    /// <summary>Raised by every change of the request and by every reading of the repository.</summary>
    public int Revision { get; set; }

    /// <summary>Counts, choices and findings as JSON; no coordinate and no text of a file.</summary>
    public string? Summary { get; set; }

    /// <summary>The hash of the kept set of changed files; null when none is kept.</summary>
    public string? ChangeSetSha256 { get; set; }

    /// <summary>The revision that set was made for.</summary>
    public int? ChangeSetRevision { get; set; }

    /// <summary>A stable code for why it failed; null otherwise.</summary>
    public string? ErrorCode { get; set; }

    /// <summary>When the reading that is kept began: what changed of the repository's link after it, the join does not know.</summary>
    public DateTimeOffset PreparedAt { get; set; }

    /// <summary>When the repository was last asked for on this join's behalf, whatever came of it.</summary>
    public DateTimeOffset AskedAt { get; set; }

    /// <summary>
    /// Since when its files are being read; null while they are not. Found set by a job that is about
    /// to read them, it says that the application ended during the last reading.
    /// </summary>
    public DateTimeOffset? ReadingSince { get; set; }

    /// <summary>How many readings in a row ended with the application; the next one that ends by itself sets it back.</summary>
    public int Interruptions { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// One station of one side of a join, by name. It has no coordinates, on purpose: the list exists
/// so that a station can be chosen by its name.
/// </summary>
public class PipelineJoinStation
{
    /// <summary>Raised in the order the stations are offered in, so a list goes on from a row.</summary>
    public long Id { get; set; }

    public Guid JoinId { get; set; }

    public PipelineJoinSide Side { get; set; }

    /// <summary>As Therion writes it: <c>point@inner.outer</c>.</summary>
    public required string Name { get; set; }

    /// <summary>As a compiled model names it, outermost first: <c>outer.inner.point</c>.</summary>
    public required string Path { get; set; }

    /// <summary>The file that holds it, relative to its side's root.</summary>
    public required string File { get; set; }

    public PipelineJoinStationHint? Hint { get; set; }
}
