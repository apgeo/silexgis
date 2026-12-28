// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore.ChangeTracking;
using NetTopologySuite.Geometries;

namespace SilexGis.Infrastructure.Persistence;

/// <summary>
/// How change tracking decides that a stored shape was edited: another shape, another position, or
/// the same positions at other heights.
/// </summary>
/// <remarks>
/// The comparison the provider brings asks only whether two shapes cover the same ground, so an
/// edit that moved nothing but a height compared equal to the stored shape and was never written.
/// The heights of a survey line or an entrance are half of what it records.
/// </remarks>
public sealed class StoredGeometryComparer<T>() : ValueComparer<T>(
    (left, right) => StoredGeometryComparer.Same(left, right),
    geometry => geometry.EnvelopeInternal.GetHashCode(),
    geometry => (T)geometry.Copy())
    where T : Geometry;

/// <summary>The comparison itself, and the comparer of each shape type a column is declared as.</summary>
public static class StoredGeometryComparer
{
    public static bool Same(Geometry? left, Geometry? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return ReferenceEquals(left, right)
            || (left.EqualsExact(right)
                // Two missing heights are the same answer, which double.Equals says of NaN.
                && left.Coordinates.Zip(right.Coordinates).All(pair => pair.First.Z.Equals(pair.Second.Z)));
    }

    /// <summary>A column declared as a type not named here fails when the model is built, not when a height is lost.</summary>
    public static ValueComparer For(Type declared) =>
        declared == typeof(Geometry) ? new StoredGeometryComparer<Geometry>()
        : declared == typeof(Point) ? new StoredGeometryComparer<Point>()
        : declared == typeof(Polygon) ? new StoredGeometryComparer<Polygon>()
        : declared == typeof(LineString) ? new StoredGeometryComparer<LineString>()
        : declared == typeof(MultiLineString) ? new StoredGeometryComparer<MultiLineString>()
        : throw new InvalidOperationException($"No comparer is given for a stored {declared.Name}.");
}
