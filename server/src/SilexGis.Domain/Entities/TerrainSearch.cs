// SPDX-License-Identifier: AGPL-3.0-or-later
using NetTopologySuite.Geometries;

namespace SilexGis.Domain.Entities;

/// <summary>What a search of the ground looks for. Stored as a number: appended to, never renumbered.</summary>
public enum TerrainSearchKind : short
{
    /// <summary>Closed depressions: possible sinkholes.</summary>
    Depressions = 0,

    /// <summary>Small steep-sided depressions and short sharp steps: possible cave entrances.</summary>
    Entrances = 1,
}

/// <summary>Where a search has got to. Stored as a number: appended to, never renumbered.</summary>
public enum TerrainSearchStatus : short
{
    Queued = 0,
    Computing = 1,
    Ready = 2,
    Failed = 3,
}

/// <summary>What one candidate is. Stored as a number: appended to, never renumbered.</summary>
public enum TerrainCandidateKind : short
{
    /// <summary>A closed depression.</summary>
    Depression = 0,

    /// <summary>A small closed depression with steep sides.</summary>
    Pit = 1,

    /// <summary>A short sharp step in the ground.</summary>
    Drop = 2,
}

/// <summary>What the reviewer decided about a candidate. Stored as a number: appended to, never renumbered.</summary>
public enum TerrainCandidateState : short
{
    New = 0,

    /// <summary>A feature was made from it.</summary>
    Accepted = 1,

    Rejected = 2,

    /// <summary>Set aside to be looked at again, on the ground or on another map.</summary>
    Unsure = 3,
}

/// <summary>
/// One search of the ground over one area: what was asked, which elevation it read, and how many
/// candidates came of it.
/// </summary>
/// <remarks>
/// <para>
/// <b>It belongs to the account that asked for it.</b> The candidates are read off the elevation
/// alone and would give nothing away, but the decisions on them would: an accepted candidate says
/// that a sinkhole is recorded at that spot, and the sinkhole made from it may be private or
/// protected. So a list, with its decisions, is read by its reviewer and by full administrators,
/// who may place everything, and only the reviewer decides. Anybody else with the right to the
/// terrain can make the same search and gets the same candidates, undecided.
/// </para>
/// <para>
/// Nothing here says which candidates are already recorded. That depends on who is reading and is
/// worked out at each reading, from the features that reader may place exactly.
/// </para>
/// </remarks>
public class TerrainSearch : ITimestamped, IAuditable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public TerrainSearchKind Kind { get; set; }

    /// <summary>The area searched. A candidate is kept when its lowest point lies inside it.</summary>
    public Guid AreaFeatureId { get; set; }

    /// <summary>The size of a cell on the ground, in metres.</summary>
    public double CellMeters { get; set; }

    /// <summary>The thresholds asked for (jsonb).</summary>
    public string Parameters { get; set; } = "{}";

    /// <summary>The account that asked and that reviews the candidates.</summary>
    public Guid RequestedByUserId { get; set; }

    /// <summary>The elevation build read, once computed. Kept after that build is gone.</summary>
    public Guid? TerrainBuildId { get; set; }

    /// <summary>
    /// The ground spacing of the elevation when it was read, in metres: what the build states, or
    /// the spacing of its rasters where that is coarser or nothing is stated.
    /// </summary>
    public double? ResolutionM { get; set; }

    /// <summary>Whether the build stated its spacing itself.</summary>
    public bool ResolutionStated { get; set; }

    /// <summary>The program that filled the ground and its version.</summary>
    public string? ToolVersion { get; set; }

    /// <summary>How many candidates met the thresholds, kept or not.</summary>
    public int FoundCount { get; set; }

    public TerrainSearchStatus Status { get; set; }

    /// <summary>Why the search failed, as a stable code.</summary>
    public string? ErrorCode { get; set; }

    public string? Message { get; set; }

    public long? ProcessingJobId { get; set; }

    /// <summary>
    /// The import record the features made from this search are filed under, until it is undone;
    /// the next one accepted after that starts another.
    /// </summary>
    public Guid? ImportBatchId { get; set; }

    public DateTimeOffset? ComputedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string AuditId => Id.ToString();
}

/// <summary>
/// One place a search found, waiting to be looked at. It is not a feature: nothing else in the
/// application counts, draws or exports it until somebody accepts it.
/// </summary>
/// <remarks>
/// The shape figures are measured by the same statement that measures a recorded sinkhole's
/// outline, so accepting a candidate does not change its numbers.
/// </remarks>
public class TerrainCandidate
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid TerrainSearchId { get; set; }

    /// <summary>Its number in the list, from one: the deepest first, or the highest score.</summary>
    public int Number { get; set; }

    /// <summary>The candidate this depression lies in, when that one was kept.</summary>
    public Guid? ParentId { get; set; }

    public TerrainCandidateKind Kind { get; set; }

    public required Polygon Outline { get; set; }

    /// <summary>The middle of the lowest cell.</summary>
    public required Point LowestPoint { get; set; }

    /// <summary>From the rim to the lowest point, or the height of a step.</summary>
    public double DepthM { get; set; }

    /// <summary>The height of the lowest point of the rim, or of the top of a step.</summary>
    public double RimElevationM { get; set; }

    public double FloorElevationM { get; set; }

    public double AreaM2 { get; set; }

    public double PerimeterM { get; set; }

    /// <summary>4πA/P²: one for a circle.</summary>
    public double Roundness { get; set; }

    public double? LongAxisM { get; set; }

    public double? ShortAxisM { get; set; }

    public double? LongAxisAzimuthDegrees { get; set; }

    /// <summary>The space below the rim; null for a step.</summary>
    public double? VolumeM3 { get; set; }

    /// <summary>The average slope of a depression's sides, or the steepest fall of a step.</summary>
    public double SteepnessDegrees { get; set; }

    /// <summary>Whether it reaches the end of what was read, so that its depth and size are the least they can be.</summary>
    public bool TouchesEdge { get; set; }

    /// <summary>The ground draining into it or over it, in square metres; only for entrances.</summary>
    public double? DrainedM2 { get; set; }

    /// <summary>What the score is made of, each from nought to one; only for entrances.</summary>
    public double? DepthScore { get; set; }

    public double? SteepnessScore { get; set; }

    public double? DrainageScore { get; set; }

    /// <summary>The order to look at entrances in, from nought to a hundred.</summary>
    public double? Score { get; set; }

    public TerrainCandidateState State { get; set; }

    public Guid? DecidedByUserId { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>The feature made from it, while it is accepted and that feature still exists.</summary>
    public Guid? FeatureId { get; set; }

    /// <summary>The import record that feature is a line of.</summary>
    public Guid? ImportBatchId { get; set; }
}
