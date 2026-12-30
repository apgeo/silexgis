// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Terrain;

namespace SilexGis.Domain.Entities;

/// <summary>Where one water-flow run has got to.</summary>
/// <remarks>Stored as a number: appended to, never renumbered.</remarks>
public enum TerrainFlowResultStatus : short
{
    Queued = 0,
    Computing = 1,
    Ready = 2,
    Failed = 3,
}

/// <summary>
/// One water-flow run over one area: where surface water would run, gather and linger on the bare
/// shape of the ground, as pictures and as the directions a catchment is walked over.
/// </summary>
/// <remarks>
/// <para>
/// <b>It is made from the elevation and from nothing else.</b> No recorded feature, position or
/// note goes into it, so unlike a cave-potential map there is no list of what it was made from to
/// ask a reader about. What it does show is the outline of the area it was run over: its pictures
/// stop there. So it is read by an account that may read the terrain and may place that area, asked
/// afresh at each reading, and it carries no owner's choice of audience.
/// </para>
/// <para>
/// <b>Its files live on the disk</b>, in a folder named by its identifier, and are not part of a
/// backup: they are arithmetic over elevation the installation holds, and can be asked for again.
/// </para>
/// </remarks>
public class TerrainFlowResult : ITimestamped, IAuditable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The area the run was over.</summary>
    public Guid AreaFeatureId { get; set; }

    /// <summary>The cell size asked for, in metres on the ground.</summary>
    public double CellMeters { get; set; }

    /// <summary>How far past the area's own box the ground was computed, in metres.</summary>
    public double MarginMeters { get; set; }

    /// <summary>What was done with the closed hollows of the ground.</summary>
    public TerrainFlowDepressions Depressions { get; set; }

    /// <summary>
    /// When hollows are kept, how deep one may be and still be filled as a flaw of the elevation,
    /// in metres. Nought keeps every one.
    /// </summary>
    public double ShallowMeters { get; set; }

    /// <summary>The account the run was asked by.</summary>
    public Guid RequestedByUserId { get; set; }

    /// <summary>The elevation build the ground was read from.</summary>
    public Guid? TerrainBuildId { get; set; }

    public TerrainFlowResultStatus Status { get; set; }

    /// <summary>Why the run failed, as a stable code.</summary>
    public string? ErrorCode { get; set; }

    public string? Message { get; set; }

    public long? ProcessingJobId { get; set; }

    /// <summary>What the run found, as JSON (jsonb). Written by the server only.</summary>
    public string Summary { get; set; } = "{}";

    // The computed ground: the area's box and the margin round it.
    public double? West { get; set; }

    public double? South { get; set; }

    public double? East { get; set; }

    public double? North { get; set; }

    public int? Columns { get; set; }

    public int? Rows { get; set; }

    public long SizeBytes { get; set; }

    public DateTimeOffset? ComputedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string AuditId => Id.ToString();
}
