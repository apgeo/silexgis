// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>Where a comparison of a scan with a survey has got to.</summary>
public enum ScanComparisonStatus : short
{
    /// <summary>Asked for; it waits for its turn, or for the scan to be prepared.</summary>
    Pending = 0,

    Running = 1,

    /// <summary>There are figures.</summary>
    Done = 2,

    /// <summary>The two cannot be compared, for the reason the row's code gives.</summary>
    Refused = 3,

    /// <summary>It broke off for a reason that says nothing about either. Figures made before stay.</summary>
    Failed = 4,
}

/// <summary>
/// How far apart a scan of a cave and a survey of it are, worked out by a background job: one row
/// for a pair, written over when the two are compared again. The survey is a line plot of the cave,
/// or what a build of a linked repository made of one target.
/// </summary>
/// <remarks>
/// <para>
/// It holds station names and distances, which are the survey's shape, so it is read only where the
/// scan and the survey themselves are: with the cave's exact location open to the reader.
/// </para>
/// <para>
/// Whether the figures are out of date is not kept but worked out when they are read, from the hashes
/// of what they were made of: a scan is moved and a survey is given its height by code that knows
/// nothing of comparisons.
/// </para>
/// </remarks>
public class ScanComparisonRow
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The cave both are of.</summary>
    public Guid CaveFeatureId { get; set; }

    /// <summary>The scan.</summary>
    public Guid ScanModelId { get; set; }

    /// <summary>The line plot it is compared with; null when it is the survey of a release.</summary>
    public Guid? LineModelId { get; set; }

    /// <summary>
    /// The release whose survey it is compared with; null for a line plot. Such a row is in no list of
    /// the scan's or the cave's: it is read where the release is, by whoever may open that as well.
    /// </summary>
    public Guid? PipelineReleaseId { get; set; }

    /// <summary>The target of the release whose survey it is; null for a line plot.</summary>
    public string? TargetId { get; set; }

    /// <summary>
    /// The outline the figures were made from. Not a foreign key: preparing the scan again replaces
    /// the outline, and that is how figures made of the earlier one are known to be out of date.
    /// </summary>
    public Guid? OutlineArtifactId { get; set; }

    /// <summary>Of the scan's placement and its tiles' zero point, when the figures were made, or the refusal; null where it had none.</summary>
    public string? PlacementHash { get; set; }

    /// <summary>Of the line plot's file and of everything that places it, when the figures were made.</summary>
    public string? LineHash { get; set; }

    /// <summary>
    /// Of all the job that runs is comparing, so that somebody who asks for the same meanwhile is not
    /// given a second one.
    /// </summary>
    public string? RunningOf { get; set; }

    public ScanComparisonStatus Status { get; set; }

    /// <summary>Why it was refused or broke off.</summary>
    public string? ErrorCode { get; set; }

    /// <summary>The figures (<see cref="Scans.ScanComparisonFigures"/>) as JSON; null until there are any.</summary>
    public string? Figures { get; set; }

    /// <summary>The stations near scanned rock (<see cref="Scans.ScanComparisonDistance"/>), the furthest from it first, as JSON.</summary>
    public string? Stations { get; set; }

    /// <summary>Who asked for it; null for a release's that nobody asked for.</summary>
    public Guid? RequestedBy { get; set; }

    /// <summary>When it was last asked for.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the figures were made, or the refusal.</summary>
    public DateTimeOffset? FinishedAt { get; set; }
}
