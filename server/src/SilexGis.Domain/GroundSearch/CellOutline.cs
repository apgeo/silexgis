// SPDX-License-Identifier: AGPL-3.0-or-later
using NetTopologySuite.Geometries;
using SilexGis.Domain.Potential;

namespace SilexGis.Domain.GroundSearch;

/// <summary>
/// Draws the line around a connected group of cells, between the cells inside and those outside.
/// </summary>
/// <remarks>
/// The line crosses between two cell centres where the ground passes the given height, so the
/// outline of a round hollow is round: the staircase along the cells' own sides would be a quarter
/// longer than the true rim, and a roundness worked out from it would call every circle ragged.
/// Cells touching only at a corner are inside one line. Only the outermost line is kept; higher
/// ground standing inside it is not cut out.
/// </remarks>
internal sealed class CellOutline(EvidenceGrid grid)
{
    /// <summary>
    /// The nearest the line comes to a cell centre, as a share of the way between two. It keeps
    /// two crossings beside one centre from falling on the same point.
    /// </summary>
    private const double Nearest = 0.02d;

    private static readonly GeometryFactory Factory = new(new PrecisionModel(), 4326);

    private readonly bool[] inside = new bool[grid.CellCount];

    /// <summary>The line at a height around cells lying below it.</summary>
    public Polygon AtLevel(IReadOnlyList<int> cells, float[] elevation, double levelM) =>
        Trace(cells, (within, without) =>
        {
            double low = elevation[within];
            double high = without < 0 ? double.NaN : elevation[without];
            return high > low ? Math.Clamp((levelM - low) / (high - low), Nearest, 1d - Nearest) : 0.5d;
        });

    /// <summary>The line half way between the cells and their neighbours.</summary>
    public Polygon Halfway(IReadOnlyList<int> cells) => Trace(cells, (_, _) => 0.5d);

    /// <param name="share">
    /// How far along from an inside cell's centre to an outside one's the line crosses; the outside
    /// cell is -1 when it is off the grid.
    /// </param>
    private Polygon Trace(IReadOnlyList<int> cells, Func<int, int, double> share)
    {
        foreach (var cell in cells)
        {
            inside[cell] = true;
        }

        // Each square between four neighbouring cell centres is crossed by the line where one of
        // its sides joins an inside centre to an outside one. Walking the four corners in one
        // direction, the crossing back in is joined to the crossing out before it: that cuts off
        // each outside corner by itself, which is what keeps cells touching at a corner together.
        var next = new Dictionary<(long From, bool Down), (long From, bool Down)>();
        var points = new Dictionary<(long From, bool Down), Coordinate>();
        var squares = new HashSet<long>();
        Span<(int Column, int Row)> corners = stackalloc (int, int)[4];
        foreach (var cell in cells)
        {
            var row = Math.DivRem(cell, grid.Columns, out var column);
            for (var r = row - 1; r <= row; r++)
            {
                for (var c = column - 1; c <= column; c++)
                {
                    if (!squares.Add(Key(c, r)))
                    {
                        continue;
                    }

                    corners[0] = (c, r);
                    corners[1] = (c + 1, r);
                    corners[2] = (c + 1, r + 1);
                    corners[3] = (c, r + 1);
                    for (var i = 0; i < 4; i++)
                    {
                        if (Inside(corners[i]) || !Inside(corners[(i + 1) % 4]))
                        {
                            continue;
                        }

                        var back = i;
                        while (!Inside(corners[(back + 3) % 4]))
                        {
                            back = (back + 3) % 4;
                        }

                        var entering = Crossing(corners[(i + 1) % 4], corners[i], share, points);
                        var leaving = Crossing(corners[(back + 3) % 4], corners[back], share, points);
                        next[entering] = leaving;
                    }
                }
            }
        }

        foreach (var cell in cells)
        {
            inside[cell] = false;
        }

        // The outermost of the closed lines encloses the most ground.
        Coordinate[]? outermost = null;
        var most = 0d;
        foreach (var start in points.Keys)
        {
            if (!next.ContainsKey(start))
            {
                continue;
            }

            var ring = new List<Coordinate>();
            var at = start;
            while (next.Remove(at, out var following))
            {
                ring.Add(points[at]);
                at = following;
            }

            ring.Add(ring[0].Copy());
            var closed = ring.ToArray();
            var enclosed = Math.Abs(NetTopologySuite.Algorithm.Area.OfRingSigned(closed));
            if (enclosed > most)
            {
                (outermost, most) = (closed, enclosed);
            }
        }

        return outermost is null ? Factory.CreatePolygon() : Factory.CreatePolygon(outermost);
    }

    private (long From, bool Down) Crossing(
        (int Column, int Row) within,
        (int Column, int Row) without,
        Func<int, int, double> share,
        Dictionary<(long From, bool Down), Coordinate> points)
    {
        var down = within.Column == without.Column;
        var key = (Key(Math.Min(within.Column, without.Column), Math.Min(within.Row, without.Row)), down);
        if (!points.ContainsKey(key))
        {
            var t = share(
                grid.IndexOf(within.Column, within.Row),
                OnGrid(without) ? grid.IndexOf(without.Column, without.Row) : -1);
            points[key] = new Coordinate(
                grid.West + ((within.Column + 0.5d + (t * (without.Column - within.Column))) * grid.CellWidthDegrees),
                grid.North - ((within.Row + 0.5d + (t * (without.Row - within.Row))) * grid.CellHeightDegrees));
        }

        return key;
    }

    private bool Inside((int Column, int Row) at) => OnGrid(at) && inside[grid.IndexOf(at.Column, at.Row)];

    private bool OnGrid((int Column, int Row) at) =>
        at.Column >= 0 && at.Row >= 0 && at.Column < grid.Columns && at.Row < grid.Rows;

    // One past the grid on every side is a corner too, so the numbering starts a row and a column early.
    private long Key(int column, int row) => ((row + 1L) * (grid.Columns + 2L)) + column + 1L;
}
