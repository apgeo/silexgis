// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Geo;
using SilexGis.Infrastructure.Geodata;

namespace SilexGis.Api.Tests;

/// <summary>
/// What is said of a zipped shapefile before it becomes a layer: whole and in a coordinate system on
/// the Earth, or what is missing; and an archive that states too much is refused from what it states.
/// </summary>
public sealed class ShapefileArchiveTests : IDisposable
{
    private static readonly (string, double, double)[] Points = [("Invented shaft", 25.6, 45.8)];

    private readonly string root = Directory.CreateDirectory(Path.Combine(TestScratch.Root, $"silexgis-test-shparchive-{Guid.NewGuid():N}")).FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Theory]
    [InlineData(4326)]
    [InlineData(32635)]
    public void A_whole_shapefile_in_degrees_or_in_a_projection_is_taken(int epsg) =>
        Check(MadeUpShapefile.Zip(Points, epsg)).ShouldBeNull();

    [Theory]
    [InlineData(".shp", ShapefileProblem.Incomplete)]
    [InlineData(".shx", ShapefileProblem.Incomplete)]
    [InlineData(".dbf", ShapefileProblem.Incomplete)]
    [InlineData(".prj", ShapefileProblem.NoCoordinateSystem)]
    public void A_part_left_out_is_named_by_what_it_costs(string part, ShapefileProblem problem) =>
        Check(MadeUpShapefile.Zip(Points, leaveOut: [part])).ShouldBe(problem);

    /// <summary>The import reads the top of an archive: a shapefile in a folder of it would be no layer at all.</summary>
    [Fact]
    public void A_shapefile_in_a_folder_of_the_archive_is_not_found() =>
        Check(MadeUpShapefile.Zip(Points, folder: "maps/")).ShouldBe(ShapefileProblem.Incomplete);

    [Theory]
    [InlineData("")]
    [InlineData("this is no coordinate system")]
    [InlineData("LOCAL_CS[\"Invented local grid\",UNIT[\"metre\",1]]")]
    public void A_prj_that_names_no_place_on_the_earth_is_no_coordinate_system(string prj) =>
        Check(Whole(prj)).ShouldBe(ShapefileProblem.NoCoordinateSystem);

    /// <summary>
    /// The check and the import have to find the same coordinate system: an archive the check takes and the
    /// reader finds none in would be drawn wherever its numbers fall as degrees.
    /// </summary>
    [Theory]
    [InlineData("points.shp", "points.shx", "points.dbf", "points.prj", true)]
    [InlineData("POINTS.SHP", "POINTS.SHX", "POINTS.DBF", "POINTS.PRJ", true)]
    [InlineData("points.shp", "points.SHX", "points.DBF", "points.PRJ", true)]
    [InlineData("points.shp", "points.shx", "points.dbf", "Points.prj", false)]
    [InlineData("points.shp", "points.shx", "points.dbf", "points.Prj", false)]
    public void What_the_check_takes_the_reader_places_and_what_the_reader_cannot_place_is_refused(
        string shp, string shx, string dbf, string prj, bool taken)
    {
        var parts = MadeUpShapefile.Files(Projected, epsg: 32635);
        var archive = MadeUpShapefile.Archive((shp, parts[".shp"]), (shx, parts[".shx"]), (dbf, parts[".dbf"]), (prj, parts[".prj"]));

        Check(archive).ShouldBe(taken ? null : ShapefileProblem.NoCoordinateSystem);
        ReadsRightly(archive).ShouldBe(taken);
    }

    /// <summary>The newer way of writing a coordinate system down, which the shapefile reader may or may not know.</summary>
    [Fact]
    public void A_coordinate_system_in_the_newer_notation_is_judged_as_the_reader_judges_it()
    {
        var parts = MadeUpShapefile.Files(Projected, epsg: 32635);
        var archive = MadeUpShapefile.Archive(
            ("points.shp", parts[".shp"]), ("points.shx", parts[".shx"]), ("points.dbf", parts[".dbf"]),
            ("points.prj", Encoding.UTF8.GetBytes(MadeUpShapefile.NewerNotationOf(32635))));

        (Check(archive) is null).ShouldBe(ReadsRightly(archive));
    }

    /// <summary>An upload is not held to the check, so the import itself must not take metres for degrees, or degrees of nowhere for a place.</summary>
    [Fact]
    public void The_import_refuses_a_shapefile_that_names_no_coordinate_system()
    {
        var refused = Should.Throw<VectorIOException>(() => Read(MadeUpShapefile.Zip(Points, leaveOut: [".prj"])));
        refused.Message.ShouldContain("coordinate system");
        Read(MadeUpShapefile.Zip(Points)).Features.Count.ShouldBe(1);
    }

    /// <summary>A table left in the archive holds nothing to place, so it needs no coordinate system; one alone is no layer.</summary>
    [Fact]
    public void A_table_that_belongs_to_no_shapefile_does_not_refuse_the_archive_it_lies_in()
    {
        (string, byte[]) table = ("notes.dbf", MadeUpShapefile.Files(Points)[".dbf"]);
        var parts = MadeUpShapefile.Files(Projected, epsg: 32635);

        ReadsRightly(MadeUpShapefile.Archive([.. parts.Select(p => ("points" + p.Key, p.Value)), table])).ShouldBeTrue();

        Should.Throw<VectorIOException>(() => Read(MadeUpShapefile.Archive(table)));
        Should.Throw<VectorIOException>(() => Read(MadeUpShapefile.Archive(
            [.. parts.Where(p => p.Key != ".prj").Select(p => ("points" + p.Key, p.Value)), table]))).Message.ShouldContain("coordinate system");
    }

    /// <summary>A place in metres of a projection, which are no degrees: 25.6 east, 45.8 north.</summary>
    private static readonly (string, double, double)[] Projected = [("Invented shaft", 391205.1, 5072779.5)];

    private bool ReadsRightly(byte[] archive)
    {
        try
        {
            var place = Read(archive).Features.ShouldHaveSingleItem().Geom.Coordinate;
            (Math.Abs(place.X - 25.6) < 0.01 && Math.Abs(place.Y - 45.8) < 0.01).ShouldBeTrue($"placed at {place}");
            return true;
        }
        catch (VectorIOException)
        {
            return false;
        }
    }

    private VectorDataset Read(byte[] archive)
    {
        var path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllBytes(path, archive);
        return new GdalVectorIO().Read(path, GeofileFormat.Shapefile);
    }

    [Fact]
    public void A_prj_larger_than_one_can_be_is_no_coordinate_system() =>
        Check(Whole(new string('x', ShapefileSet.MaxPrjBytes + 1))).ShouldBe(ShapefileProblem.NoCoordinateSystem);

    [Fact]
    public void A_file_that_is_no_archive_or_states_more_than_a_shapefile_may_hold_is_not_accepted()
    {
        Check(Encoding.UTF8.GetBytes("not a zip")).ShouldBe(ShapefileProblem.NotAccepted);
        var whole = MadeUpShapefile.Zip(Points);
        Check(whole, maxUnpacked: 10).ShouldBe(ShapefileProblem.NotAccepted);
        Check(MadeUpShapefile.Archive([.. Enumerable.Range(0, 1001).Select(i => ($"{i}.txt", Array.Empty<byte>()))]))
            .ShouldBe(ShapefileProblem.NotAccepted);
    }

    [Fact]
    public void Two_files_of_one_name_are_not_accepted() =>
        Check(MadeUpShapefile.Archive([.. Parts("x"), ("points.shp", [1])])).ShouldBe(ShapefileProblem.NotAccepted);

    private static byte[] Whole(string prj) => MadeUpShapefile.Archive(Parts(prj));

    private static (string, byte[])[] Parts(string prj) =>
        [("points.shp", [1]), ("points.shx", [1]), ("points.dbf", [1]), ("points.prj", Encoding.UTF8.GetBytes(prj))];

    private ShapefileProblem? Check(byte[] archive, long? maxUnpacked = null)
    {
        var path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllBytes(path, archive);
        var options = new UploadedGeodataOptions();
        if (maxUnpacked is { } most)
        {
            options.MaxZippedShapefileBytes = most;
        }

        return new ShapefileArchive(Options.Create(options)).Check(path);
    }
}
