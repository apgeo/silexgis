// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Geo;

namespace SilexGis.Domain.Tests.Geo;

/// <summary>Which sets of files are shapefiles a map can take, and what is said of the others.</summary>
public class ShapefileSetTests
{
    private static ShapefileProblem? Check(params string[] names) => ShapefileSet.Check(names, _ => true);

    [Fact]
    public void One_whole_shapefile_and_several_side_by_side_are_taken()
    {
        Check("plan.shp", "plan.shx", "plan.dbf", "plan.prj").ShouldBeNull();
        Check("PLAN.SHP", "PLAN.shx", "PLAN.DBF", "PLAN.PRJ", "PLAN.cpg").ShouldBeNull();
        Check("a.shp", "a.shx", "a.dbf", "a.prj", "b.shp", "b.shx", "b.dbf", "b.prj").ShouldBeNull();
        // A note beside them is nobody's part.
        Check("plan.shp", "plan.shx", "plan.dbf", "plan.prj", "readme.txt").ShouldBeNull();
    }

    [Theory]
    [InlineData("plan.shx", "plan.dbf", "plan.prj")]
    [InlineData("plan.shp", "plan.dbf", "plan.prj")]
    [InlineData("plan.shp", "plan.shx", "plan.prj")]
    [InlineData("readme.txt")]
    [InlineData("a.shp", "a.shx", "a.dbf", "a.prj", "b.dbf")]
    public void A_shapefile_without_its_shapes_its_index_or_its_attributes_is_incomplete(params string[] names) =>
        Check(names).ShouldBe(ShapefileProblem.Incomplete);

    /// <summary>The library that reads them looks for a part under exactly the shapes' name, its extension in small letters or in capitals.</summary>
    [Theory]
    [InlineData(ShapefileProblem.NoCoordinateSystem, "plan.shp", "plan.shx", "plan.dbf", "Plan.prj")]
    [InlineData(ShapefileProblem.NoCoordinateSystem, "plan.shp", "plan.shx", "plan.dbf", "plan.Prj")]
    [InlineData(ShapefileProblem.Incomplete, "PLAN.SHP", "plan.shx", "PLAN.dbf", "PLAN.prj")]
    [InlineData(ShapefileProblem.Incomplete, "plan.Shp", "plan.shx", "plan.dbf", "plan.prj")]
    public void A_part_under_another_spelling_is_a_part_that_is_not_there(ShapefileProblem problem, params string[] names) =>
        Check(names).ShouldBe(problem);

    [Fact]
    public void No_files_are_no_shapefile() => Check().ShouldBe(ShapefileProblem.Incomplete);

    [Fact]
    public void One_shapefile_without_a_coordinate_system_refuses_the_whole_set()
    {
        Check("plan.shp", "plan.shx", "plan.dbf").ShouldBe(ShapefileProblem.NoCoordinateSystem);
        Check("a.shp", "a.shx", "a.dbf", "a.prj", "b.shp", "b.shx", "b.dbf").ShouldBe(ShapefileProblem.NoCoordinateSystem);
        ShapefileSet.Check(["a.shp", "a.shx", "a.dbf", "a.prj"], _ => false).ShouldBe(ShapefileProblem.NoCoordinateSystem);
    }

    [Fact]
    public void Too_many_files_or_a_name_out_of_bounds_are_not_accepted()
    {
        string[] whole = ["plan.shp", "plan.shx", "plan.dbf", "plan.prj"];
        Check([.. whole, .. Enumerable.Range(0, ShapefileSet.MaxFiles - whole.Length).Select(i => $"n{i}.txt")]).ShouldBeNull();
        Check([.. whole, .. Enumerable.Range(0, ShapefileSet.MaxFiles).Select(i => $"n{i}.txt")]).ShouldBe(ShapefileProblem.NotAccepted);
        Check([.. whole, new string('n', ShapefileSet.MaxNameLength + 1)]).ShouldBe(ShapefileProblem.NotAccepted);
        Check([.. whole, "line\nbreak.txt"]).ShouldBe(ShapefileProblem.NotAccepted);
    }

    [Theory]
    [InlineData("outline2d.shp", true)]
    [InlineData("a b-c_d.1.dbf", true)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData(".shp", false)]
    [InlineData("folder/a.shp", false)]
    [InlineData("folder\\a.shp", false)]
    [InlineData("a:b.shp", false)]
    public void A_file_a_build_puts_in_an_archive_has_a_plain_name(string name, bool plain) =>
        ShapefileSet.IsPlainName(name).ShouldBe(plain);
}
