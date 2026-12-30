// SPDX-License-Identifier: AGPL-3.0-or-later
using NetTopologySuite.Geometries;

namespace SilexGis.Domain.Geo;

/// <summary>
/// What becomes of a point somebody drew on a trip or a camp — the trip's own sketch, where its
/// party meets, where the camp works — for a reader who may not be told where a protected place is.
/// </summary>
/// <remarks>
/// <para>
/// Such a point belongs to no feature and carries no protection of its own, and it is still very
/// often the entrance itself, dropped where the party went in. So it follows the rule a cave's own
/// point follows: exact for whoever may place what it stands for, snapped to the protection grid
/// for everybody else. A line and an area stay as drawn. They say where a party walked or which
/// hillside a camp worked, and snapping an extended shape means nothing.
/// </para>
/// <para>
/// <b>Whether a point is guarded is never decided by what it lies near.</b> That would answer the
/// question it is meant to keep: draw a point, look at how somebody else is shown it, and the
/// answer says whether a protected cave is within reach; a few dozen points later it says where.
/// The decision is made from two things that say nothing about the ground. The first is what the
/// record says it is about: if every place it names is one the reader may be shown exactly, so is
/// the point. A reader who is refused one of them is already told that places were withheld, so a
/// coarse point tells them nothing new. The second is for a record that names no place at all:
/// nothing in it says what the point stands for, so it could be any guarded place there is, and it
/// is exact only for a reader who may place every one of them. That is one answer for all such
/// records at once, wherever their points are.
/// </para>
/// </remarks>
public static class DrawnPointProtection
{
    /// <summary>
    /// How far, in degrees, a point sent back may stand from the grid point it was shown at and
    /// still be that point. A form that draws on a projected map carries a position through the
    /// projection and back, which moves it by far less than this; a tenth of a metre is far less
    /// than anybody can draw.
    /// </summary>
    private const double EchoTolerance = 1e-6;

    /// <summary>
    /// Whether a reader may be shown the points of a record exactly.
    /// </summary>
    /// <param name="named">Every place the record names, whatever kind and whatever role.</param>
    /// <param name="guarded">
    /// Every guarded place of the installation. Looked at only for a record that names none.
    /// </param>
    /// <param name="placeable">The places the reader may both read and be shown exactly.</param>
    public static bool MayBeShownExactly(
        IReadOnlyCollection<Guid> named, IReadOnlyCollection<Guid> guarded, IReadOnlySet<Guid> placeable) =>
        (named.Count > 0 ? named : guarded).All(placeable.Contains);

    /// <summary>
    /// Whether a shape has a point in it that could give a place away. Lines and areas have none.
    /// </summary>
    public static bool HoldsPoint(Geometry? shape) => shape switch
    {
        null => false,
        Point point => !point.IsEmpty,
        GeometryCollection parts => parts.Geometries.Any(HoldsPoint),
        _ => false,
    };

    /// <summary>The shape with every point in it snapped to the grid, and the rest as it was drawn.</summary>
    public static Geometry Coarsen(Geometry shape, double gridMeters) =>
        Rewrite(shape, point => LocationProtection.Snap(point, gridMeters));

    /// <summary>
    /// The shape to store when somebody sends one back: every point that is only the coarse form of
    /// a stored point becomes the stored point again.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An editor who may not be shown a point exactly is handed it snapped, and a form sends back
    /// everything it was handed. Stored as it came, the first correction of a title would replace
    /// the exact position with a grid point, for everybody and for good. So a point is taken as
    /// drawn only where it is somewhere other than where the reader was shown it. A point an editor
    /// moves is still moved, and one they remove is removed.
    /// </para>
    /// <para>
    /// Asked whoever is writing, rather than only of a writer who is refused the exact position:
    /// a right gained between opening a form and saving it would otherwise be exactly the case that
    /// loses the point. It discloses nothing, since what is answered afterwards is decided afresh.
    /// </para>
    /// </remarks>
    public static Geometry? KeepExact(Geometry? stored, Geometry? sent, double gridMeters)
    {
        if (stored is null || sent is null || !HoldsPoint(sent))
        {
            return sent;
        }

        var kept = PointsOf(stored).ToList();
        if (kept.Count == 0)
        {
            return sent;
        }

        // One stored point answers for one point sent, so two that share a grid cell stay two.
        return Rewrite(sent, point =>
        {
            var match = kept.FindIndex(exact => exact.X == point.X && exact.Y == point.Y);
            if (match < 0)
            {
                match = kept.FindIndex(exact => IsEchoOf(LocationProtection.Snap(exact, gridMeters), point));
            }

            if (match < 0)
            {
                return point;
            }

            var found = kept[match];
            kept.RemoveAt(match);

            // A point sent back exactly as stored is the writer's own, height and all.
            return found.X == point.X && found.Y == point.Y ? point : found;
        });
    }

    private static bool IsEchoOf(Point shown, Point sent) =>
        Math.Abs(shown.X - sent.X) <= EchoTolerance && Math.Abs(shown.Y - sent.Y) <= EchoTolerance;

    private static IEnumerable<Point> PointsOf(Geometry shape) => shape switch
    {
        Point point => point.IsEmpty ? [] : [point],
        GeometryCollection parts => parts.Geometries.SelectMany(PointsOf),
        _ => [],
    };

    private static Geometry Rewrite(Geometry shape, Func<Point, Point> change)
    {
        switch (shape)
        {
            case Point point:
                return point.IsEmpty ? point : change(point);
            case GeometryCollection parts when HoldsPoint(parts):
                var rewritten = parts.Geometries.Select(part => Rewrite(part, change)).ToArray();
                Geometry whole = parts is MultiPoint
                    ? new MultiPoint([.. rewritten.Cast<Point>()])
                    : new GeometryCollection(rewritten);
                whole.SRID = shape.SRID;
                return whole;
            default:
                return shape;
        }
    }
}
