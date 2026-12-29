// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using SilexGis.Domain.Entities;

namespace SilexGis.Infrastructure.Jobs;

/// <summary>
/// The slice of the queue one worker claims from.
/// </summary>
/// <remarks>
/// The in-process lanes are complements of one another over a single list of kinds: one claims
/// only the kinds it names, the other claims everything else but the render nodes' kinds
/// (<see cref="ProcessingJobKinds.NodeLane"/>), which a third lane claims for the nodes. Building
/// every lane from the same two lists is what makes them a partition of the table. A lane carrying a list of its own would silently stop
/// claiming every kind added after it was written, and two lists that drifted apart would leave a
/// kind claimed by both workers, or by neither — and nothing about the queue would look wrong.
/// </remarks>
/// <param name="Kinds">The job kinds the lane is defined by.</param>
/// <param name="Excluded">
/// True when those kinds are the ones this lane does <b>not</b> take (the general lane); false
/// when they are the only ones it takes.
/// </param>
public sealed record JobLane(IReadOnlyList<string> Kinds, bool Excluded)
{
    /// <summary>Everything except the kinds that have a worker of their own.</summary>
    public static JobLane General { get; } =
        new([.. ProcessingJobKinds.TerrainLane, .. ProcessingJobKinds.ScanLane, .. ProcessingJobKinds.NodeLane, .. ProcessingJobKinds.PipelineLane, .. ProcessingJobKinds.PublishLane, .. ProcessingJobKinds.JoinLane, .. ProcessingJobKinds.GitServerLane, .. ProcessingJobKinds.KarstnetLane], Excluded: true);

    /// <summary>Terrain builds, and nothing else.</summary>
    public static JobLane Terrain { get; } = new(ProcessingJobKinds.TerrainLane, Excluded: false);

    /// <summary>
    /// The runs of scans, and nothing else: each waits on a worker outside this process, which
    /// keeps no other job from being done here meanwhile.
    /// </summary>
    public static JobLane Scans { get; } = new(ProcessingJobKinds.ScanLane, Excluded: false);

    /// <summary>
    /// The render nodes' kinds, and nothing else: claimed only through the render-node routes, by
    /// a machine outside this process. No in-process worker runs this lane.
    /// </summary>
    public static JobLane RenderNode { get; } = new(ProcessingJobKinds.NodeLane, Excluded: false);

    /// <summary>Pipeline steps, and nothing else: claimed by the one pipeline step worker.</summary>
    public static JobLane Pipeline { get; } = new(ProcessingJobKinds.PipelineLane, Excluded: false);

    /// <summary>
    /// Publications and the follow-ups of new releases, and nothing else: they copy files and write
    /// rows, and must wait behind nothing but each other — a publication queued behind an hour of
    /// other work would hold its link's one-at-a-time mark for that hour.
    /// </summary>
    public static JobLane Publish { get; } = new(ProcessingJobKinds.PublishLane, Excluded: false);

    /// <summary>
    /// The preparing and the checking of joins, and nothing else: seconds of work somebody waits for,
    /// over files anybody may have written, one at a time in the whole installation.
    /// </summary>
    public static JobLane Join { get; } = new(ProcessingJobKinds.JoinLane, Excluded: false);

    /// <summary>
    /// The git server's reconciliation and token sweep, and nothing else: the reconciliation takes
    /// access away there, and must wait behind nothing but the sweep.
    /// </summary>
    public static JobLane GitServer { get; } = new(ProcessingJobKinds.GitServerLane, Excluded: false);

    /// <summary>What waits for the karstnet worker, and nothing else.</summary>
    public static JobLane Karstnet { get; } = new(ProcessingJobKinds.KarstnetLane, Excluded: false);

    /// <summary>
    /// The general lane as this installation configures it: map-sheet drawing moves to the heavy
    /// lane when <c>GeoreferencedMaps:SheetJobsOnHeavyLane</c> is set.
    /// </summary>
    public static JobLane GeneralFor(IConfiguration configuration) =>
        new([.. HeavyKinds(configuration), .. ProcessingJobKinds.ScanLane, .. ProcessingJobKinds.NodeLane, .. ProcessingJobKinds.PipelineLane, .. ProcessingJobKinds.PublishLane, .. ProcessingJobKinds.JoinLane, .. ProcessingJobKinds.GitServerLane, .. ProcessingJobKinds.KarstnetLane], Excluded: true);

    /// <summary>
    /// The heavy lane as this installation configures it; with <see cref="Scans"/>, <see cref="RenderNode"/>,
    /// <see cref="Pipeline"/>, <see cref="Publish"/>, <see cref="Join"/>, <see cref="GitServer"/> and
    /// <see cref="Karstnet"/>, the complement of <see cref="GeneralFor"/>.
    /// </summary>
    public static JobLane TerrainFor(IConfiguration configuration) => new(HeavyKinds(configuration), Excluded: false);

    /// <summary>
    /// The kinds the heavy lane takes. Sheets draw in seconds to about a minute, so by default they
    /// stay on the general lane rather than queue behind hour-long terrain builds; an installation
    /// whose sheets are large enough to hold up imports moves them across.
    /// </summary>
    public static IReadOnlyList<string> HeavyKinds(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.GetValue<bool>("GeoreferencedMaps:SheetJobsOnHeavyLane")
            ? [.. ProcessingJobKinds.TerrainLane, ProcessingJobKinds.MapSheetRender, ProcessingJobKinds.MapPlacementWarp]
            : ProcessingJobKinds.TerrainLane;
    }
}
