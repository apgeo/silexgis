// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines.Joins;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>What a request to join a survey may say: nothing it holds can become a line of Therion of its own.</summary>
public class JoinRequestRulesTests
{
    private static readonly JoinTie Equate = new(JoinTie.Equate, [new("new", "0@branch"), new("project", "12@north.system")]);

    private static readonly JoinTie Fix = new(JoinTie.Fix, Station: new("new", "0@branch"), Cs: "UTM34N", X: "500000.0", Y: "5100000", Z: "-12.25");

    private static JoinRequest With(params JoinTie[] ties) => new(Ties: ties);

    private static string[] FieldsOf(JoinRequest request) => [.. JoinRequestRules.Problems(request).Select(p => p.Field)];

    [Fact]
    public void One_tie_between_the_two_surveys_is_enough_and_the_rest_is_left_to_choose()
    {
        FieldsOf(With(Equate)).ShouldBeEmpty();
        FieldsOf(With(Fix)).ShouldBeEmpty();
    }

    [Fact]
    public void A_request_without_a_tie_is_right_only_when_the_surveys_own_points_place_it()
    {
        FieldsOf(With()).ShouldBe(["ties"]);
        FieldsOf(new JoinRequest()).ShouldBe(["ties"]);
        FieldsOf(new JoinRequest(OwnFixes: JoinRequest.OwnFixesKeep)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("first\nsource other.th")]
    [InlineData("first\rsecond")]
    [InlineData("first\u2028second")]
    [InlineData("first\u0085second")]
    public void A_comment_with_a_line_break_is_refused(string comment) =>
        FieldsOf(With(Equate) with { Comment = comment }).ShouldBe(["comment"]);

    [Theory]
    [InlineData("ends in one \\")]
    [InlineData("ends in one \\  ")]
    [InlineData("ends in one \\\u00e9")]
    public void A_comment_that_would_take_the_next_line_with_it_is_refused(string comment)
    {
        FieldsOf(With(Equate) with { Comment = comment }).ShouldBe(["comment"]);
        FieldsOf(With(Equate) with { Comment = comment + "." }).ShouldBeEmpty();
    }

    [Fact]
    public void A_comment_of_two_hundred_letters_is_the_longest() =>
        (FieldsOf(With(Equate) with { Comment = new string('a', 200) }).Length, FieldsOf(With(Equate) with { Comment = new string('a', 201) }).Length)
            .ShouldBe((0, 1));

    [Theory]
    [InlineData("UTM34N\n  fix 0 1 2 3")]
    [InlineData("UTM99N")]
    [InlineData("local")]
    [InlineData("")]
    [InlineData(null)]
    public void A_position_names_a_coordinate_system_of_the_list(string? cs) =>
        FieldsOf(With(Fix with { Cs = cs })).ShouldBe(["ties[0].cs"]);

    [Theory]
    [InlineData("1,000")]
    [InlineData("1e5")]
    [InlineData("123456789")]
    [InlineData("1.23456")]
    [InlineData("+5")]
    [InlineData("5\n")]
    [InlineData("٣")]
    [InlineData("")]
    [InlineData(null)]
    public void A_coordinate_is_digits_with_at_most_one_point(string? number) =>
        FieldsOf(With(Fix with { Y = number })).ShouldBe(["ties[0].y"]);

    [Fact]
    public void A_tie_names_a_station_of_each_side_once_and_at_most_ten()
    {
        FieldsOf(With(Equate with { Stations = [new("new", "0"), new("new", "1")] })).ShouldBe(["ties[0].stations"]);
        FieldsOf(With(Equate with { Stations = [new("new", "0"), new("project", "1"), new("project", "1")] })).ShouldBe(["ties[0].stations"]);
        FieldsOf(With(Equate with { Stations = [new("new", "0")] })).ShouldBe(["ties[0].stations"]);
        FieldsOf(With(Equate with { Stations = [new("new", "0"), .. Enumerable.Range(0, 10).Select(i => new JoinStationRef("project", $"{i}"))] }))
            .ShouldBe(["ties[0].stations"]);
        FieldsOf(With(Equate with { Stations = [new("other", "0"), new("project", "1")] })).ShouldBe(["ties[0].stations"]);
        FieldsOf(With([.. Enumerable.Repeat(Equate, 21)])).ShouldBe(["ties"]);
    }

    [Theory]
    [InlineData("0 1@branch")]
    [InlineData("0#@branch")]
    [InlineData("0\n@branch")]
    [InlineData("0\\")]
    public void A_station_whose_name_would_end_a_word_or_begin_a_comment_is_refused(string name) =>
        FieldsOf(With(Equate with { Stations = [new("new", name), new("project", "1")] })).ShouldBe(["ties[0].stations"]);

    [Theory]
    [InlineData("../other")]
    [InlineData("/etc")]
    [InlineData("surveys/.git")]
    [InlineData("surveys/con")]
    [InlineData("surveys\\new")]
    [InlineData("surveys//new")]
    [InlineData("new.")]
    [InlineData("a\"b")]
    public void A_folder_stays_inside_the_repository_and_has_a_name_every_system_can_hold(string folder) =>
        FieldsOf(With(Equate) with { Folder = folder }).ShouldBe(["folder"]);

    [Theory]
    [InlineData("")]
    [InlineData("surveys/2026 spring")]
    [InlineData("topografii/peșteră")]
    public void A_folder_may_be_the_root_or_have_spaces_and_letters_of_any_language(string folder) =>
        FieldsOf(With(Equate) with { Folder = folder }).ShouldBeEmpty();

    [Fact]
    public void A_coordinate_system_of_its_own_points_goes_only_with_keeping_them()
    {
        FieldsOf(With(Equate) with { CoordinateSystem = "UTM34N" }).ShouldBe(["coordinateSystem"]);
        FieldsOf(With(Equate) with { CoordinateSystem = "UTM34N", OwnFixes = JoinRequest.OwnFixesKeep }).ShouldBeEmpty();
        FieldsOf(With(Equate) with { CoordinateSystem = "UTM34N\ninput x", OwnFixes = JoinRequest.OwnFixesKeep }).ShouldBe(["coordinateSystem"]);
        FieldsOf(With(Equate) with { OwnFixes = "burn" }).ShouldBe(["ownFixes"]);
    }

    [Theory]
    [InlineData("4.5", 0)]
    [InlineData("-180", 0)]
    [InlineData("181", 1)]
    [InlineData("4.5 degrees", 1)]
    public void A_declination_is_a_number_of_degrees(string declination, int problems) =>
        FieldsOf(With(Equate) with { Declination = declination }).Length.ShouldBe(problems);

    [Fact]
    public void A_place_is_a_file_inside_the_project_and_a_survey_by_its_name()
    {
        FieldsOf(With(Equate) with { Place = new("caves/system.th", "north.system") }).ShouldBeEmpty();
        FieldsOf(With(Equate) with { Place = new("caves/system.th", "") }).ShouldBeEmpty();
        FieldsOf(With(Equate) with { Place = new("../system.th", "north system") }).ShouldBe(["place.file", "place.survey"]);
    }

    [Fact]
    public void What_is_stored_is_read_back_and_a_member_nobody_knows_makes_it_none()
    {
        var request = With(Equate, Fix) with { Nest = true, Folder = "a", Maps = [new("m@branch", "all@system")] };

        JoinRequest.Parse(request.ToJson())!.ToJson().ShouldBe(request.ToJson());
        JoinRequest.Parse("""{"version":1,"ties":[],"run":"x"}""").ShouldBeNull();
        JoinRequest.Parse(null).ShouldBeNull();
    }
}
