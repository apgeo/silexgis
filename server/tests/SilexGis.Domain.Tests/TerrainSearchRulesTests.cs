// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GroundSearch;
using SilexGis.Domain.Potential;

namespace SilexGis.Domain.Tests;

public sealed class TerrainSearchRulesTests
{
    // About a kilometre by a kilometre.
    private const double West = 23d;
    private const double South = 46d;
    private const double East = 23.0129d;
    private const double North = 46.009d;

    [Fact]
    public void The_grid_runs_past_the_area_on_every_side()
    {
        var grid = TerrainSearchRules.GridOver(West, South, East, North, 5d).ShouldNotBeNull();

        var around = (West - grid.West) / grid.CellWidthDegrees;
        around.ShouldBeInRange(19.9d, 21.1d);
        ((grid.East - East) / grid.CellWidthDegrees).ShouldBeGreaterThan(19d);
        ((grid.North - North) / grid.CellHeightDegrees).ShouldBeGreaterThan(19d);
        ((South - grid.South) / grid.CellHeightDegrees).ShouldBeGreaterThan(19d);
        grid.CellMeters.ShouldBe(5d);
    }

    [Theory]
    [InlineData(0.1d, EvidenceGridRules.CellSizeCode)]
    [InlineData(200d, EvidenceGridRules.CellSizeCode)]
    [InlineData(double.NaN, EvidenceGridRules.CellSizeCode)]
    [InlineData(0.25d, EvidenceGridRules.TooManyCellsCode)]
    [InlineData(1d, null)]
    public void A_cell_size_is_refused_with_its_reason(double cell, string? reason) =>
        TerrainSearchRules.GridProblem(West, South, East, North, cell).ShouldBe(reason);

    [Fact]
    public void A_box_that_is_not_one_is_refused() =>
        TerrainSearchRules.GridProblem(East, South, West, North, 5d).ShouldBe(EvidenceGridRules.ExtentCode);

    [Fact]
    public void The_suggested_cell_is_the_elevations_own_when_the_area_fits_and_coarser_when_it_does_not()
    {
        TerrainSearchRules.SuggestedCell(West, South, East, North, 1d).ShouldBe(1d);
        TerrainSearchRules.SuggestedCell(West, South, East, North, 0.05d).ShouldNotBeNull().ShouldBeGreaterThan(0.25d);

        var wide = TerrainSearchRules.SuggestedCell(23d, 46d, 23.2d, 46.15d, 1d).ShouldNotBeNull();
        wide.ShouldBeGreaterThan(5d);
        TerrainSearchRules.GridProblem(23d, 46d, 23.2d, 46.15d, wide).ShouldBeNull();

        TerrainSearchRules.SuggestedCell(0d, 30d, 40d, 60d, 1d).ShouldBeNull();
    }

    [Theory]
    [InlineData(TerrainSearchKind.Depressions, 1d, null)]
    [InlineData(TerrainSearchKind.Depressions, 30d, 4d)]
    [InlineData(TerrainSearchKind.Entrances, 0.5d, 0.2d)]
    [InlineData(TerrainSearchKind.Entrances, 2d, null)]
    public void What_a_search_starts_from_is_something_it_accepts(TerrainSearchKind kind, double cell, double? accuracy) =>
        TerrainSearchRules.ParametersProblem(kind, TerrainSearchRules.Defaults(kind, cell, accuracy)).ShouldBeNull();

    [Fact]
    public void No_depth_under_twice_the_elevations_error_is_suggested()
    {
        TerrainSearchRules.Defaults(TerrainSearchKind.Depressions, 1d, 0.1d).MinDepthM.ShouldBe(1d);
        TerrainSearchRules.Defaults(TerrainSearchKind.Depressions, 30d, 4d).MinDepthM.ShouldBe(8d);
    }

    [Fact]
    public void Thresholds_out_of_bounds_are_refused()
    {
        var good = new TerrainSearchParameters(1d, 100d, 5_000d, 0.3d, 0d, 0d);
        Problem(good).ShouldBeNull();
        Problem(null).ShouldNotBeNull();
        Problem(good with { MinDepthM = 0d }).ShouldNotBeNull();
        Problem(good with { MinDepthM = double.NaN }).ShouldNotBeNull();
        Problem(good with { MinAreaM2 = -1d }).ShouldNotBeNull();
        Problem(good with { MaxAreaM2 = 50d }).ShouldNotBeNull();
        Problem(good with { MaxAreaM2 = double.NaN }).ShouldNotBeNull();
        Problem(good with { MinRoundness = 1.1d }).ShouldNotBeNull();
        Problem(good with { MinSideSteepnessDegrees = 90d }).ShouldNotBeNull();

        var entrances = new TerrainSearchParameters(1d, 4d, 400d, 0d, 30d, 60d);
        TerrainSearchRules.ParametersProblem(TerrainSearchKind.Entrances, entrances).ShouldBeNull();
        TerrainSearchRules.ParametersProblem(TerrainSearchKind.Entrances, entrances with { MaxAreaM2 = null }).ShouldNotBeNull();
        TerrainSearchRules.ParametersProblem(
            TerrainSearchKind.Entrances, entrances with { MinDropSteepnessDegrees = 10d }).ShouldNotBeNull();

        static string? Problem(TerrainSearchParameters? p) =>
            TerrainSearchRules.ParametersProblem(TerrainSearchKind.Depressions, p);
    }

    [Fact]
    public void Thresholds_are_kept_and_read_back_and_nonsense_reads_as_nothing()
    {
        var kept = new TerrainSearchParameters(1.5d, 100d, null, 0.3d, 0d, 0d);
        TerrainSearchParameters.Deserialize(TerrainSearchParameters.Serialize(kept)).ShouldBe(kept);
        TerrainSearchParameters.Deserialize("[1").ShouldBeNull();
    }
}
