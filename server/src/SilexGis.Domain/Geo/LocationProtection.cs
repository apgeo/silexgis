// SPDX-License-Identifier: AGPL-3.0-or-later
using NetTopologySuite.Geometries;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Geo;

/// <summary>
/// Server-side protection of sensitive feature locations. A feature marked
/// <c>LocationProtected</c> is a protection root covering itself and every containment
/// descendant; a caller sees exact coordinates only when they hold ViewExactLocation on
/// EVERY protected root above the row (most-restrictive veto — under the DAG a feature
/// can sit beneath two protected areas). Every path that emits protected coordinates
/// (DTOs, map endpoints, exports) must go through this — never rely on the client to
/// hide data.
///
/// Whether the caller "holds ViewExactLocation on a root" is answered by the access
/// walk (<see cref="AccessEvaluator"/>) against that root — allow entries reaching the
/// root at any level, minus denies per precedence. The veto direction is independent of
/// that grant source: a VEL deny can only further restrict exact view, never widen it
/// past the protected-roots rule.
/// </summary>
public static class LocationProtection
{
    private const double MetersPerDegreeLat = 111_320d;

    /// <summary>One root's veto: an unprotected root never vetoes; a protected one is
    /// satisfied only by the caller's walk-granted ViewExactLocation on it.</summary>
    public static bool RootSatisfied(ProtectionRootGrant root) =>
        !root.Root.LocationProtected || root.ViewExactLocationGranted;

    /// <summary>
    /// The multi-root veto: exact view requires ViewExactLocation on every protected
    /// root in the row's ancestry. An empty set means the row is unprotected.
    /// </summary>
    public static bool CanViewExactLocation(IReadOnlyCollection<ProtectionRootGrant> roots) =>
        roots.All(RootSatisfied);

    /// <summary>
    /// The full row rule, mirrored bit-identically by the SQL exact-view fragment:
    /// full administrators and the row's own owner always see their row exactly (a
    /// foreign protected area above someone's own cave must not lock the owner out);
    /// everyone else needs ViewExactLocation on EVERY protected root above the row
    /// (most-restrictive veto — under the DAG a feature can sit beneath two protected
    /// areas).
    /// </summary>
    public static bool CanViewExactLocation(
        AccessContext? ctx, Feature row, IReadOnlyCollection<ProtectionRootGrant> protectedRoots)
    {
        if (ctx is null)
        {
            return protectedRoots.Count == 0 && !row.LocationProtected;
        }

        return ctx.IsFullAdmin
            || row.OwnerUserId == ctx.UserId
            || CanViewExactLocation(protectedRoots);
    }

    /// <summary>Grid cell size in degrees for a protection grid of <paramref name="gridMeters"/>.</summary>
    public static double CellDegrees(double gridMeters) => gridMeters / MetersPerDegreeLat;

    /// <summary>
    /// Snaps a point to the nearest grid intersection of <paramref name="gridMeters"/>,
    /// removing precision deterministically (same input → same output; no jitter to average
    /// away). Uses one cell size in degrees on both axes and away-from-zero rounding so it
    /// is exactly reproducible in SQL as round((x / cell)::numeric) * cell — the two MUST stay
    /// identical, or combining endpoints would leak location by grid intersection. The cast is
    /// load-bearing and is not decoration: PostgreSQL's round(double precision) rounds half to
    /// EVEN, and only round(numeric) rounds half away from zero as this does. Written without it
    /// the two disagree at exactly the halfway values every snapped coordinate can land on.
    /// </summary>
    public static Point Snap(Point point, double gridMeters)
    {
        var cell = CellDegrees(gridMeters);
        return new Point(SnapValue(point.X, cell), SnapValue(point.Y, cell)) { SRID = point.SRID };
    }

    /// <summary>
    /// The window a search has to look in to find every point that is <em>shown</em> inside
    /// <paramref name="window"/>, snapped points included.
    /// </summary>
    /// <remarks>
    /// A search over stored positions asked about the window itself would answer by where a point
    /// really is: narrowed box by box it finds the exact position of a point it only ever draws on
    /// the grid. So the search looks in whole grid cells, whose edges say nothing about where in a
    /// cell a point lies, and whoever asks then keeps what is shown inside the window.
    /// </remarks>
    public static Envelope SearchWindow(Envelope window, double gridMeters)
    {
        var cell = CellDegrees(gridMeters);
        return new Envelope(
            (Math.Floor(window.MinX / cell) - 0.5) * cell,
            (Math.Ceiling(window.MaxX / cell) + 0.5) * cell,
            (Math.Floor(window.MinY / cell) - 0.5) * cell,
            (Math.Ceiling(window.MaxY / cell) + 0.5) * cell);
    }

    private static double SnapValue(double value, double cell) =>
        Math.Round(value / cell, MidpointRounding.AwayFromZero) * cell;
}

/// <summary>One protected root above a row plus whether the access walk grants the
/// caller ViewExactLocation on it.</summary>
public readonly record struct ProtectionRootGrant(Feature Root, bool ViewExactLocationGranted);

/// <summary>
/// The installation's location-protection grid, in metres, handed to the services that decide
/// spatial questions below the endpoint layer — the same number every endpoint snaps with, so a
/// filter cannot measure on a lattice different from the one the map draws.
/// </summary>
public sealed record LocationProtectionGrid(double Meters);
