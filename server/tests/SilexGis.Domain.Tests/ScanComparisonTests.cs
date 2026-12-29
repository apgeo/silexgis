// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Scans;

namespace SilexGis.Domain.Tests;

/// <summary>
/// How far apart a survey and a scan are, on passages made here: a round tunnel four metres across,
/// its wall scanned with two centimetres of noise, and surveys that agree with it or are moved.
/// </summary>
public class ScanComparisonTests
{
    private const double Radius = 2;
    private const double Length = 80;
    private static readonly (double X, double Y, double Z) CloudBase = (351_000, 512_000, 740);

    private static readonly ScanOutline Tunnel = Outline(Wall(0, 0));

    [Fact]
    public void A_survey_that_agrees_with_its_scan_lies_within_a_cell_of_the_rock_and_goes_through_none()
    {
        var (stations, legs) = Survey();

        var found = ScanComparison.Of(Tunnel, stations, legs, CancellationToken.None);

        found.Refusal.ShouldBeNull();
        var figures = found.Figures.ShouldNotBeNull();
        figures.CellM.ShouldBe(0.1);
        figures.Stations.ShouldBe(stations.Count);
        figures.Covered.ShouldBe(stations.Count);
        // The mean point of a cell stands on the wall, but not at the station: up to a cell away along it.
        figures.WorstM!.Value.ShouldBeLessThanOrEqualTo(0.1);
        figures.NineOfTenM!.Value.ShouldBeLessThanOrEqualTo(0.08);
        figures.HalfM!.Value.ShouldBeLessThanOrEqualTo(0.06);
        figures.Legs.ShouldBe(legs.Count);
        figures.LegsThrough.ShouldBe(0);
        figures.Through.ShouldBeEmpty();
        figures.Fitted.ShouldBeEmpty();
        figures.HeightShiftM.ShouldBeNull();
        found.Stations.Count.ShouldBe(stations.Count);
        found.Stations.Select(s => s.DistanceM).ShouldBeInOrder(SortDirection.Descending);
    }

    /// <summary>The figure a person reads: a station a metre off the wall is said to be a metre off it.</summary>
    [Fact]
    public void Distances_are_right_to_a_few_centimetres()
    {
        var stations = new List<ScanComparisonStation>();
        foreach (var (off, i) in new[] { 0.25, 0.5, 1, 1.5, 3, 4.5 }.Select((off, i) => (off, i)))
        {
            // Outward from the wall, in six directions round the tunnel.
            stations.Add(Station($"1.{i}", 20 + (i * 5), Radius + off, i * 60));
        }

        var found = ScanComparison.Of(Tunnel, stations, Chain(stations.Count), CancellationToken.None);

        var distance = found.Stations.ToDictionary(s => s.Name, s => s.DistanceM);
        distance["1.0"].ShouldBe(0.25, 0.05);
        distance["1.1"].ShouldBe(0.5, 0.05);
        distance["1.2"].ShouldBe(1, 0.05);
        distance["1.3"].ShouldBe(1.5, 0.05);
        distance["1.4"].ShouldBe(3, 0.05);
        distance["1.5"].ShouldBe(4.5, 0.05);
        found.Figures!.WorstStation.ShouldBe("1.5");
        found.Figures.WorstM.ShouldBe(distance["1.5"]);
    }

    /// <summary>
    /// One side of the tunnel is now a metre inside the rock and the other a metre out in the air, so
    /// the legs that cross from one to the other go through the wall and those along it do not.
    /// </summary>
    [Fact]
    public void A_survey_moved_sideways_is_off_by_the_move_and_its_crossing_legs_go_through_rock()
    {
        var stations = new List<ScanComparisonStation>();
        for (var i = 0; i < 10; i++)
        {
            // Left, right, left, right, along the tunnel; then a line that keeps to the left wall.
            stations.Add(Station($"across.{i}", 4 + (i * 4), Radius, i % 2 == 0 ? 0 : 180, dy: 1));
        }

        for (var i = 0; i < 5; i++)
        {
            stations.Add(Station($"along.{i}", 45 + (i * 6), Radius, 0, dy: 1));
        }

        var legs = Chain(10).Concat(Enumerable.Range(10, 4).Select(i => new ScanComparisonLeg(i, i + 1))).ToList();

        var figures = ScanComparison.Of(Tunnel, stations, legs, CancellationToken.None).Figures.ShouldNotBeNull();

        figures.WorstM!.Value.ShouldBe(1, 0.05);
        figures.HalfM!.Value.ShouldBe(1, 0.05);
        figures.Legs.ShouldBe(13);
        figures.LegsThrough.ShouldBe(9);
        figures.Through.Count.ShouldBe(9);
        figures.Through.ShouldAllBe(l => l.From.StartsWith("across", StringComparison.Ordinal));
        figures.HeightShiftM.ShouldBeNull("a metre is an error, not another kind of height");
    }

    /// <summary>A leg from one passage to the next through solid rock crosses two walls, whatever its slant.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(60)]
    public void A_leg_across_the_rock_between_two_passages_goes_through_it_at_any_slant(double along)
    {
        var two = Outline([.. Wall(0, 0), .. Wall(20, 0)]);
        List<ScanComparisonStation> stations =
        [
            new("a.1", CloudBase.X + 10, CloudBase.Y, CloudBase.Z),
            new("b.1", CloudBase.X + 10 + along, CloudBase.Y + 20, CloudBase.Z),
        ];

        ScanComparison.Of(two, stations, Chain(2), CancellationToken.None).Figures!.LegsThrough.ShouldBe(1);
    }

    /// <summary>
    /// What the figures cannot show, held here so that the page goes on saying so: along a straight
    /// passage there is rock beside a station wherever it stands.
    /// </summary>
    [Fact]
    public void A_survey_moved_along_a_straight_passage_hardly_shows()
    {
        var (stations, legs) = Survey(dx: 3);

        var figures = ScanComparison.Of(Tunnel, stations, legs, CancellationToken.None).Figures.ShouldNotBeNull();

        figures.NineOfTenM!.Value.ShouldBeLessThanOrEqualTo(0.1);
        figures.LegsThrough.ShouldBe(0);
    }

    [Fact]
    public void Stations_the_scan_does_not_reach_are_counted_and_are_in_no_other_figure()
    {
        var (stations, legs) = Survey();
        var known = stations.Count;
        for (var i = 0; i < 6; i++)
        {
            stations.Add(new ScanComparisonStation($"far.{i}", CloudBase.X + Length + 10 + (i * 10), CloudBase.Y, CloudBase.Z));
        }

        var found = ScanComparison.Of(Tunnel, stations, legs, CancellationToken.None);

        found.Figures!.Stations.ShouldBe(known + 6);
        found.Figures.Covered.ShouldBe(known);
        found.Figures.WorstM!.Value.ShouldBeLessThanOrEqualTo(0.1);
        found.Stations.ShouldNotContain(s => s.Name.StartsWith("far", StringComparison.Ordinal));
    }

    [Fact]
    public void Stations_the_scan_was_placed_on_are_listed_apart_and_counted_in_no_figure()
    {
        var (stations, legs) = Survey();
        stations[3] = stations[3] with { FittedResidualM = 0.04 };
        stations[5] = new ScanComparisonStation("wrong pair", CloudBase.X + 30, CloudBase.Y, CloudBase.Z + 5, 0.9);
        stations.Add(new ScanComparisonStation("far", CloudBase.X + 30, CloudBase.Y, CloudBase.Z + 30, 0.2));

        var figures = ScanComparison.Of(Tunnel, stations, legs, CancellationToken.None).Figures.ShouldNotBeNull();

        figures.Stations.ShouldBe(stations.Count - 3);
        figures.Covered.ShouldBe(stations.Count - 3);
        figures.WorstM!.Value.ShouldBeLessThanOrEqualTo(0.1);
        figures.Fitted.Select(f => (f.Name, f.ResidualM)).ShouldBe([("wrong pair", 0.9), ("far", 0.2), (stations[3].Name, 0.04)]);
        figures.Fitted[0].DistanceM!.Value.ShouldBe(3, 0.05);
        figures.Fitted[1].DistanceM.ShouldBeNull();
    }

    [Fact]
    public void Every_station_placed_leaves_the_figures_empty_and_not_wrong()
    {
        var (stations, legs) = Survey();
        var all = stations.Select(s => s with { FittedResidualM = 0.01 }).ToList();

        var figures = ScanComparison.Of(Tunnel, all, legs, CancellationToken.None).Figures.ShouldNotBeNull();

        figures.Stations.ShouldBe(0);
        figures.Covered.ShouldBe(0);
        figures.HalfM.ShouldBeNull();
        figures.WorstM.ShouldBeNull();
        figures.WorstStation.ShouldBeNull();
        figures.NineOfTenM.ShouldBeNull();
        figures.Fitted.Count.ShouldBe(all.Count);
    }

    /// <summary>Half of two stations is one station: said as a share it would read as a finding about the survey.</summary>
    [Fact]
    public void Shares_are_given_of_five_covered_stations_and_not_of_fewer()
    {
        var (stations, legs) = Survey();
        var away = Enumerable.Range(0, 196).Select(i =>
            new ScanComparisonStation($"far.{i}", CloudBase.X + Length + 10 + i, CloudBase.Y, CloudBase.Z)).ToList();

        var few = ScanComparison.Of(Tunnel, [.. stations.Take(4), .. away], legs.Take(3).ToList(), CancellationToken.None).Figures.ShouldNotBeNull();
        (few.Stations, few.Covered).ShouldBe((200, 4));
        few.HalfM.ShouldBeNull();
        few.NineOfTenM.ShouldBeNull();
        few.WorstM.ShouldNotBeNull();
        few.WorstStation.ShouldNotBeNull();

        var enough = ScanComparison.Of(Tunnel, [.. stations.Take(5), .. away], legs.Take(4).ToList(), CancellationToken.None).Figures.ShouldNotBeNull();
        enough.HalfM.ShouldNotBeNull();
        enough.NineOfTenM.ShouldNotBeNull();
    }

    /// <summary>No rock beside a leg means that nothing is known of it, not that it goes through none.</summary>
    [Fact]
    public void A_leg_where_nothing_was_scanned_is_not_counted_among_those_looked_at()
    {
        var (stations, legs) = Survey();
        var known = legs.Count;
        stations.Add(new ScanComparisonStation("far.1", CloudBase.X + Length + 10, CloudBase.Y, CloudBase.Z));
        stations.Add(new ScanComparisonStation("far.2", CloudBase.X + Length + 40, CloudBase.Y, CloudBase.Z));

        ScanComparison.Of(Tunnel, stations, [.. legs, new(stations.Count - 2, stations.Count - 1)], CancellationToken.None)
            .Figures!.Legs.ShouldBe(known);

        var outside = ScanComparison.Of(Tunnel, stations, [new(stations.Count - 2, stations.Count - 1)], CancellationToken.None).Figures!;
        outside.Legs.ShouldBe(0);
        outside.LegsThrough.ShouldBe(0);
    }

    /// <summary>
    /// At forty centimetres the two walls of a passage a metre across run into one another: legs that
    /// stay inside would be reported, and legs that leave would not. At twenty they are told apart.
    /// </summary>
    [Theory]
    [InlineData(0.4, null)]
    [InlineData(0.2, 1)]
    public void Legs_are_not_looked_at_where_the_scan_is_compared_too_coarsely(double cellM, int? through)
    {
        const double narrow = 0.6;
        var tube = Outline(Wall(0, 0, narrow), cellM);
        List<ScanComparisonStation> stations =
        [
            .. Enumerable.Range(0, 10).Select(i => Station($"in.{i}", 4 + (i * 4), narrow, i * 75)),
            // The last one inside stands on the other wall, so the leg to this one crosses the passage and then the rock.
            new("out", CloudBase.X + 42, CloudBase.Y - 4, CloudBase.Z),
        ];

        var figures = ScanComparison.Of(tube, stations, Chain(stations.Count), CancellationToken.None).Figures.ShouldNotBeNull();

        figures.LegsThrough.ShouldBe(through);
        figures.Legs.ShouldBe(through is null ? 0 : 10);
        figures.Through.Count.ShouldBe(through ?? 0);
        figures.Covered.ShouldBe(11, "the distances are still good to a cell");
    }

    /// <summary>What the page says of a leg that meets a wall at a flat angle, held here so that it goes on saying so.</summary>
    [Theory]
    [InlineData(20, 1)]
    [InlineData(10, 0)]
    public void A_leg_that_meets_a_wall_at_a_flat_angle_is_not_found(double degrees, int through)
    {
        var random = new Random(3);
        var flat = Outline([.. Enumerable.Range(0, 60_000).Select(_ =>
            (random.NextDouble() * 20, (random.NextDouble() - 0.5) * 0.02, (random.NextDouble() - 0.5) * 6))]);
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        List<ScanComparisonStation> stations =
        [
            new("a", CloudBase.X + 10 - (cos * 6), CloudBase.Y - (sin * 6), CloudBase.Z),
            new("b", CloudBase.X + 10 + (cos * 6), CloudBase.Y + (sin * 6), CloudBase.Z),
        ];

        var figures = ScanComparison.Of(flat, stations, Chain(2), CancellationToken.None).Figures!;
        (figures.Legs, figures.LegsThrough).ShouldBe((1, through));
    }

    /// <summary>
    /// Every walk through an outline can be broken off, and none is longer than a cave is deep: one with
    /// rock at each of forty-five thousand heights over one place would hold the queue for minutes.
    /// </summary>
    [Fact]
    public void An_outline_made_to_be_slow_is_neither_walked_to_its_end_nor_past_a_stop()
    {
        var column = new ScanOutline(CloudBase, 0.1, [.. Enumerable.Range(0, 45_000).SelectMany(z => new[] { 500, 500, z * 1000 })]);
        var under = Enumerable.Range(0, 30_000)
            .Select(i => new ScanComparisonStation($"u.{i}", CloudBase.X + 0.5, CloudBase.Y + 0.5, CloudBase.Z - 10)).ToList();

        // Hundreds of thousands of steps a station without the bound, and three thousand with it.
        using var plenty = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        ScanComparison.Of(column, under.Take(10_000).ToList(), Chain(2), plenty.Token).Refusal.ShouldBeNull();

        // Stopped in the middle of the longest part of it, which nothing before it takes this long to reach.
        using var soon = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        Should.Throw<OperationCanceledException>(() => ScanComparison.Of(column, under, Chain(2), soon.Token));

        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        var crowded = new ScanOutline(CloudBase, 0.1, [.. Enumerable.Range(0, 3 * 5000).Select(i => i % 900)]);
        Should.Throw<OperationCanceledException>(() => ScanComparison.Of(crowded, under, Chain(2), stopped.Token));
    }

    [Fact]
    public void What_cannot_be_compared_is_refused_with_its_reason_and_no_figure()
    {
        var (stations, legs) = Survey();

        Refusal(Tunnel, [], []).ShouldBe(ScanComparisonRefusals.NoSurvey);
        Refusal(Tunnel, stations, []).ShouldBe(ScanComparisonRefusals.NoSurvey);

        var elsewhere = stations.Select(s => s with { X = s.X + 1000 }).ToList();
        Refusal(Tunnel, elsewhere, legs).ShouldBe(ScanComparisonRefusals.FarApart);
        var deep = stations.Select(s => s with { Z = s.Z - 300 }).ToList();
        Refusal(Tunnel, deep, legs).ShouldBe(ScanComparisonRefusals.HeightsApart, "on the map they lie one over the other");
        Refusal(Tunnel, elsewhere.Select(s => s with { Z = s.Z - 300 }).ToList(), legs).ShouldBe(ScanComparisonRefusals.FarApart);
        var nowhere = stations.Select(s => s with { X = double.NaN }).ToList();
        Refusal(Tunnel, nowhere, legs).ShouldBe(ScanComparisonRefusals.FarApart);

        var crowd = Enumerable.Range(0, ScanComparison.MaxStations + 1).Select(i => stations[0]).ToList();
        Refusal(Tunnel, crowd, legs).ShouldBe(ScanComparisonRefusals.TooLarge);
    }

    /// <summary>
    /// An outline whose every point lies in one cube passes every check of its values, and would turn
    /// each question asked of it into a walk through all of them.
    /// </summary>
    [Fact]
    public void An_outline_with_more_points_in_a_place_than_cells_fit_there_is_refused()
    {
        var (stations, legs) = Survey();
        var crowded = new ScanOutline(CloudBase, 0.1, [.. Enumerable.Range(0, 3 * 5000).Select(i => i % 900)]);

        Refusal(crowded, stations, legs).ShouldBe(ScanComparisonRefusals.OutlineInvalid);
    }

    [Theory]
    [InlineData(-41)]
    [InlineData(41)]
    public void A_survey_off_by_one_height_everywhere_is_given_as_a_shift(double lower)
    {
        var (stations, legs) = Survey(dz: lower);
        var figures = ScanComparison.Of(Tunnel, stations, legs, CancellationToken.None).Figures.ShouldNotBeNull();

        figures.Covered.ShouldBe(0);
        figures.HeightShiftM.ShouldNotBeNull().ShouldBe(-lower, 1);
    }

    /// <summary>Two passages one above the other: a survey that agrees with both is not told the upper one is a shift.</summary>
    [Fact]
    public void The_next_level_of_a_cave_is_not_taken_for_a_shift_in_height()
    {
        var levels = Outline([.. Wall(0, 0), .. Wall(0, 20)]);
        var (lower, lowerLegs) = Survey();
        var (upper, _) = Survey(dz: 20);

        ScanComparison.Of(levels, lower, lowerLegs, CancellationToken.None).Figures!.HeightShiftM.ShouldBeNull();
        ScanComparison.Of(levels, [.. lower, .. upper], lowerLegs, CancellationToken.None).Figures!.HeightShiftM.ShouldBeNull();

        // Only the upper one scanned: half the stations are where the scan has rock, and that is enough to say nothing.
        var onlyUpper = Outline(Wall(0, 20));
        ScanComparison.Of(onlyUpper, [.. lower, .. upper], lowerLegs, CancellationToken.None).Figures!.HeightShiftM.ShouldBeNull();
    }

    private static string? Refusal(ScanOutline outline, List<ScanComparisonStation> stations, List<ScanComparisonLeg> legs)
    {
        var found = ScanComparison.Of(outline, stations, legs, CancellationToken.None);
        found.Figures.ShouldBeNull();
        found.Stations.ShouldBeEmpty();
        return found.Refusal;
    }

    /// <summary>Stations on the wall, round and round the tunnel, joined one to the next.</summary>
    private static (List<ScanComparisonStation> Stations, List<ScanComparisonLeg> Legs) Survey(double dx = 0, double dz = 0)
    {
        var stations = Enumerable.Range(0, 24).Select(i => Station($"1.{i}", 4 + (i * 3), Radius, i * 75, dx: dx, dz: dz)).ToList();
        return (stations, Chain(stations.Count));
    }

    private static List<ScanComparisonLeg> Chain(int stations) =>
        [.. Enumerable.Range(0, stations - 1).Select(i => new ScanComparisonLeg(i, i + 1))];

    private static ScanComparisonStation Station(
        string name, double along, double outward, double degrees, double dx = 0, double dy = 0, double dz = 0)
    {
        var angle = degrees * Math.PI / 180;
        return new ScanComparisonStation(
            name,
            CloudBase.X + along + dx,
            CloudBase.Y + (outward * Math.Cos(angle)) + dy,
            CloudBase.Z + (outward * Math.Sin(angle)) + dz);
    }

    /// <summary>A tunnel's wall as a scanner sees it: a point every few centimetres, two centimetres of noise.</summary>
    private static List<(double X, double Y, double Z)> Wall(double y, double z, double across = Radius)
    {
        var random = new Random(7);
        var points = new List<(double X, double Y, double Z)>();
        for (var i = 0; i < 400_000; i++)
        {
            var angle = random.NextDouble() * 2 * Math.PI;
            var radius = across + ((random.NextDouble() - 0.5) * 0.04);
            points.Add((random.NextDouble() * Length, y + (radius * Math.Cos(angle)), z + (radius * Math.Sin(angle))));
        }

        return points;
    }

    /// <summary>What the outline step makes of a cloud: the mean point of every cell that holds any.</summary>
    private static ScanOutline Outline(List<(double X, double Y, double Z)> points, double cellM = 0.1)
    {
        var millimetres = points
            .GroupBy(p => ((int)Math.Floor(p.X / cellM), (int)Math.Floor(p.Y / cellM), (int)Math.Floor(p.Z / cellM)))
            .SelectMany(cell => new[]
            {
                (int)Math.Round(cell.Average(p => p.X) * 1000),
                (int)Math.Round(cell.Average(p => p.Y) * 1000),
                (int)Math.Round(cell.Average(p => p.Z) * 1000),
            })
            .ToArray();
        return new ScanOutline(CloudBase, cellM, millimetres);
    }
}
