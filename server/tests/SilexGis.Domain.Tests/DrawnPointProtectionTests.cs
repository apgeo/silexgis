// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The points people draw on trips and camps: who is shown them exactly, what the others are shown,
/// and that a form handed the coarse one cannot put it in the place of the exact one.
/// </summary>
public class DrawnPointProtectionTests
{
    private const double Grid = 5000;

    private static readonly Guid Open = Guid.NewGuid();
    private static readonly Guid Guarded = Guid.NewGuid();
    private static readonly Guid AlsoGuarded = Guid.NewGuid();

    private static Point At(double lon, double lat) => new(lon, lat) { SRID = 4326 };

    private static LineString Line(params (double Lon, double Lat)[] at) =>
        new([.. at.Select(p => new Coordinate(p.Lon, p.Lat))]) { SRID = 4326 };

    [Fact]
    public void A_point_is_exact_when_every_place_its_record_names_may_be_placed()
    {
        var placeable = new HashSet<Guid> { Open };

        DrawnPointProtection.MayBeShownExactly([Open], [Guarded], placeable).ShouldBeTrue();
        DrawnPointProtection.MayBeShownExactly([Guarded], [Guarded], placeable).ShouldBeFalse();
        // One of two is not enough: nothing says which of them the point is.
        DrawnPointProtection.MayBeShownExactly([Open, Guarded], [Guarded], placeable).ShouldBeFalse();
    }

    [Fact]
    public void A_record_that_names_no_place_is_answered_for_every_guarded_place_at_once()
    {
        DrawnPointProtection.MayBeShownExactly([], [Guarded, AlsoGuarded], new HashSet<Guid> { Guarded }).ShouldBeFalse();
        DrawnPointProtection.MayBeShownExactly([], [Guarded, AlsoGuarded], new HashSet<Guid> { Guarded, AlsoGuarded })
            .ShouldBeTrue();
        // An installation that guards nothing has nothing a point could give away.
        DrawnPointProtection.MayBeShownExactly([], [], new HashSet<Guid>()).ShouldBeTrue();
    }

    [Fact]
    public void Only_points_are_moved_and_a_line_beside_one_stays_as_drawn()
    {
        var line = Line((25.401, 45.501), (25.402, 45.502));
        DrawnPointProtection.HoldsPoint(line).ShouldBeFalse();
        DrawnPointProtection.Coarsen(line, Grid).ShouldBeSameAs(line);

        var mixed = new GeometryCollection([At(25.44721, 45.53127), line]) { SRID = 4326 };
        DrawnPointProtection.HoldsPoint(mixed).ShouldBeTrue();
        var coarse = DrawnPointProtection.Coarsen(mixed, Grid).ShouldBeOfType<GeometryCollection>();
        coarse.SRID.ShouldBe(4326);
        coarse[0].EqualsExact(LocationProtection.Snap(At(25.44721, 45.53127), Grid)).ShouldBeTrue();
        coarse[1].EqualsExact(line).ShouldBeTrue();

        var several = new MultiPoint([At(25.44721, 45.53127), At(25.9, 45.9)]) { SRID = 4326 };
        DrawnPointProtection.Coarsen(several, Grid).ShouldBeOfType<MultiPoint>()
            .Geometries.ShouldAllBe(p => p.EqualsExact(LocationProtection.Snap((Point)p, Grid), 1e-9));
    }

    [Fact]
    public void The_coarse_point_sent_back_is_stored_as_the_exact_one()
    {
        var exact = At(25.44721, 45.53127);
        var shown = LocationProtection.Snap(exact, Grid);

        DrawnPointProtection.KeepExact(exact, shown, Grid)!.EqualsExact(exact).ShouldBeTrue();
        // Through a projected map and back, which is how a form sends it.
        DrawnPointProtection.KeepExact(exact, At(shown.X + 1e-9, shown.Y - 1e-9), Grid)!.EqualsExact(exact).ShouldBeTrue();

        // Moved, removed and replaced are what somebody did on purpose.
        var moved = At(shown.X + 0.001, shown.Y);
        DrawnPointProtection.KeepExact(exact, moved, Grid)!.EqualsExact(moved).ShouldBeTrue();
        DrawnPointProtection.KeepExact(exact, null, Grid).ShouldBeNull();
        var line = Line((25.401, 45.501), (25.402, 45.502));
        DrawnPointProtection.KeepExact(exact, line, Grid).ShouldBeSameAs(line);
        // A first point has nothing standing before it.
        DrawnPointProtection.KeepExact(null, shown, Grid).ShouldBeSameAs(shown);
    }

    [Fact]
    public void Two_points_in_one_grid_cell_come_back_as_two()
    {
        var one = At(25.44721, 45.53127);
        var two = At(25.44731, 45.53137);
        LocationProtection.Snap(one, Grid).ShouldBe(LocationProtection.Snap(two, Grid));
        var stored = new MultiPoint([one, two]) { SRID = 4326 };

        var kept = DrawnPointProtection.KeepExact(stored, DrawnPointProtection.Coarsen(stored, Grid), Grid);

        kept.ShouldNotBeNull().EqualsExact(stored).ShouldBeTrue();
    }

    [Fact]
    public void A_search_window_covers_whole_grid_cells_whatever_part_of_them_was_asked_about()
    {
        var cell = LocationProtection.CellDegrees(Grid);
        var grid = LocationProtection.Snap(At(25.44721, 45.53127), Grid);

        // Two slivers of the same cell, on either side of the grid point's row and column.
        var narrow = LocationProtection.SearchWindow(
            new Envelope(grid.X + (cell * 0.1), grid.X + (cell * 0.2), grid.Y + (cell * 0.1), grid.Y + (cell * 0.2)), Grid);
        var other = LocationProtection.SearchWindow(
            new Envelope(grid.X + (cell * 0.7), grid.X + (cell * 0.9), grid.Y + (cell * 0.7), grid.Y + (cell * 0.9)), Grid);

        narrow.ShouldBe(other);
        // Everything snapped to a grid point inside the window is found from anywhere in its cell.
        var around = LocationProtection.SearchWindow(new Envelope(grid.X, grid.X, grid.Y, grid.Y), Grid);
        around.Contains(grid.X - (cell * 0.499), grid.Y - (cell * 0.499)).ShouldBeTrue();
        around.Contains(grid.X + (cell * 0.499), grid.Y + (cell * 0.499)).ShouldBeTrue();
    }

    [Theory]
    [InlineData("TripLog", "Geom")]
    [InlineData("TripLog", "MeetingGeom")]
    [InlineData("Expedition", "Geom")]
    public void A_timeline_names_a_moved_point_without_quoting_it(string entity, string property)
    {
        JsonObject Changes() => new()
        {
            [property] = new JsonObject
            {
                ["old"] = "SRID=4326;POINT (25.44721 45.53127)",
                ["new"] = "SRID=4326;LINESTRING (25.4 45.5, 25.5 45.6)",
            },
        };

        var withheld = Redact(entity, Changes(), hidden: true);
        withheld.Redacted.ShouldContain(property);
        (withheld.Changes?.ToJsonString() ?? string.Empty).ShouldNotContain("25.");

        var told = Redact(entity, Changes(), hidden: false);
        told.Redacted.ShouldBeEmpty();
        told.Changes!.ToJsonString().ShouldContain("25.44721");
    }

    [Fact]
    public void A_timeline_quotes_a_line_that_was_never_a_point()
    {
        var changes = new JsonObject
        {
            [nameof(TripLog.Geom)] = new JsonObject
            {
                ["old"] = null,
                ["new"] = "SRID=4326;LINESTRING (25.4 45.5, 25.5 45.6)",
            },
        };

        var told = Redact(nameof(TripLog), changes, hidden: true);
        told.Redacted.ShouldBeEmpty();
        told.Changes!.ToJsonString().ShouldContain("LINESTRING");
    }

    private static RedactionResult Redact(string entity, JsonObject changes, bool hidden) =>
        HistoryProtection.Redact(
            entity, changes, governingHidden: false, _ => false, featureUnreadable: _ => false,
            associationHidden: false, mayWriteSubject: true, peopleHidden: false, memberHidden: _ => false, drawnPointsHidden: hidden);
}
