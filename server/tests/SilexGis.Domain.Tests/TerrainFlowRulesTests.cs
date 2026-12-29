// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Potential;
using SilexGis.Domain.Terrain;

namespace SilexGis.Domain.Tests;

/// <summary>What a water-flow run may be asked for, and the pictures and numbers made from it.</summary>
public sealed class TerrainFlowRulesTests
{
    private const double Degree = EvidenceGrid.MetersPerDegree;

    [Fact]
    public void The_grid_covers_the_area_and_the_margin_on_every_side_in_whole_cells()
    {
        var (grid, problem) = TerrainFlowRules.Grid(20d, 45d, 20.01, 45.01, 50d, 1_000d);

        problem.ShouldBeNull();
        grid.ShouldNotBeNull();
        var metersPerDegreeEast = Degree * Math.Cos(45.005 * Math.PI / 180d);
        ((20d - grid.West) * metersPerDegreeEast).ShouldBe(1_000d, 1e-6);
        ((grid.North - 45.01) * Degree).ShouldBe(1_000d, 1e-6);
        ((grid.East - 20.01) * metersPerDegreeEast).ShouldBeInRange(1_000d - 1e-6, 1_050d);
        ((45d - grid.South) * Degree).ShouldBeInRange(1_000d - 1e-6, 1_050d);
        (grid.CellHeightDegrees * Degree).ShouldBe(50d, 1e-9);
        grid.CellMeters.ShouldBe(50d);
    }

    [Theory]
    [InlineData(0.5, 0, TerrainFlowRules.CellSizeCode)]
    [InlineData(1_001, 0, TerrainFlowRules.CellSizeCode)]
    [InlineData(double.NaN, 0, TerrainFlowRules.CellSizeCode)]
    [InlineData(50, -1, TerrainFlowRules.MarginCode)]
    [InlineData(50, 20_001, TerrainFlowRules.MarginCode)]
    [InlineData(1, 1_000, TerrainFlowRules.TooManyCellsCode)]
    public void A_size_outside_the_limits_is_refused_by_name(double cell, double margin, string expected)
    {
        var (grid, problem) = TerrainFlowRules.Grid(20d, 45d, 20.05, 45.05, cell, margin);

        grid.ShouldBeNull();
        problem.ShouldBe(expected);
    }

    [Theory]
    [InlineData(20, 45, 20, 45.1)]
    [InlineData(20, 45, 20.1, 46.01)]
    [InlineData(-180, 45, -179.9, 45.1)]
    [InlineData(20, 89.95, 20.1, 90)]
    public void An_area_one_grid_cannot_cover_is_refused(double west, double south, double east, double north) =>
        TerrainFlowRules.Grid(west, south, east, north, 500d, 1_000d).Problem.ShouldBe(TerrainFlowRules.ExtentCode);

    [Fact]
    public void Every_picture_has_a_name_of_its_own_that_reads_back()
    {
        var all = Enum.GetValues<TerrainFlowProduct>();

        all.Select(TerrainFlowProducts.NameOf).Distinct().Count().ShouldBe(all.Length);
        foreach (var product in all)
        {
            TerrainFlowProducts.Named(TerrainFlowProducts.NameOf(product)).ShouldBe(product);
        }

        TerrainFlowProducts.Named("../flow").ShouldBeNull();
        TerrainFlowProducts.Named(null).ShouldBeNull();
    }

    [Fact]
    public void Drained_ground_is_the_logarithm_of_square_metres()
    {
        var values = TerrainFlowSurfaces.LogArea([1f, 100f, float.NaN], 10d);

        values[0].ShouldBe(2f, 1e-5f); // one cell of ten metres: a hundred square metres
        values[1].ShouldBe(4f, 1e-5f);
        values[2].ShouldBe(float.NaN);
    }

    [Fact]
    public void Wetness_is_the_logarithm_of_drained_ground_a_metre_over_the_slope_and_has_no_answer_on_the_level()
    {
        // A hundred cells of ten metres drain through a cell ten metres wide: a kilometre of
        // ground for each metre of it, over a slope of forty-five degrees, whose tangent is one.
        var values = TerrainFlowSurfaces.Wetness([100f, 100f, 100f, float.NaN], [45f, 0f, float.NaN, 45f], 10d);

        values[0].ShouldBe((float)Math.Log(1_000d), 1e-5f);
        values[1].ShouldBe(float.NaN);
        values[2].ShouldBe(float.NaN);
        values[3].ShouldBe(float.NaN);
    }

    [Fact]
    public void A_curvature_keeps_its_sign_and_is_held_inside_a_bound()
    {
        var values = TerrainFlowSurfaces.Curvature([0.02f, -0.02f, 1e30f, -1e30f, float.NaN]);

        values.ShouldBe([0.02f, -0.02f, 1_000f, -1_000f, float.NaN]);
    }

    [Fact]
    public void A_curvature_is_coloured_evenly_either_side_of_nought()
    {
        var summary = TerrainFlowSurfaces.Summarise(TerrainFlowProduct.PlanCurvature, [-0.1f, 0f, 0.4f, float.NaN]);

        summary.Cells.ShouldBe(3);
        summary.Minimum!.Value.ShouldBe(-0.1, 1e-6);
        summary.Maximum!.Value.ShouldBe(0.4, 1e-6);
        summary.Low.ShouldBe(-summary.High);
        summary.High.ShouldBeGreaterThan(0d);
    }

    [Fact]
    public void One_value_everywhere_and_none_at_all_still_have_a_range_to_colour_over()
    {
        var level = TerrainFlowSurfaces.Summarise(TerrainFlowProduct.ProfileCurvature, [0f, 0f]);
        var nothing = TerrainFlowSurfaces.Summarise(TerrainFlowProduct.Accumulation, [float.NaN]);

        level.High.ShouldBeGreaterThan(level.Low);
        nothing.Cells.ShouldBe(0);
        nothing.Minimum.ShouldBeNull();
        nothing.High.ShouldBeGreaterThan(nothing.Low);
    }

    [Fact]
    public void Nothing_outside_the_area_is_kept()
    {
        float[] values = [1f, 2f, 3f];

        TerrainFlowSurfaces.KeepInside(values, [true, false, true]);

        values.ShouldBe([1f, float.NaN, 3f]);
    }

    [Fact]
    public void A_summary_reads_back_and_an_empty_or_broken_one_is_none()
    {
        var summary = new TerrainFlowSummary(10, 2, 1, 28.5, "A program 1.0",
            [new TerrainFlowProductSummary(TerrainFlowProduct.Wetness, 9, 1d, 9d, 2d, 8d)]);

        var read = TerrainFlowSummary.Deserialize(TerrainFlowSummary.Serialize(summary));

        read.ShouldNotBeNull();
        read.Sinks.ShouldBe(1);
        read.Products.Single().ShouldBe(summary.Products[0]);
        TerrainFlowSummary.Deserialize("{}").ShouldBeNull();
        TerrainFlowSummary.Deserialize("nonsense").ShouldBeNull();
        TerrainFlowSummary.Deserialize(null).ShouldBeNull();
    }
}
