// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines.Data;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// Which rows of a list of continuations are drawn on a map, which station of the model each stands
/// at, and which kept lead each is again at the next reading. Every survey and text is invented.
/// </summary>
public sealed class DrawnLeadsTests
{
    private static readonly SqlExport Export = new(
        [
            new SqlSurvey("cave", "Invented Cave"),
            new SqlSurvey("cave.upper", "Upper  series"),
            new SqlSurvey("cave.north", null),
            new SqlSurvey("cave.north.low", null),
            new SqlSurvey("cave.a", "Side passage"),
            new SqlSurvey("cave.b", "Side passage"),
        ],
        [],
        []);

    private static readonly ListedStation[] Stations =
    [
        new("cave.upper.1", "cave.upper", false),
        new("cave.upper.2", "cave.upper", true),
        new("cave.upper.3", "cave.upper", true),
        new("cave.north.low.1", "cave.north.low", false),
        new("cave.a.1", "cave.a", false),
        new("cave.a.5", "cave.a", false),
        new("cave.b.1", "cave.b", false),
    ];

    private static ContinuationRow Row(string text, string survey, string station) => new(text, null, survey, station);

    [Fact]
    public void A_station_is_found_by_its_surveys_title_or_by_its_full_name()
    {
        var read = DrawnLeads.Read(
            [Row("a", "Upper series", "1"), Row("b", "low.north.cave", "1"), Row("c", "Side passage", "5")], Export, Stations);

        read.Drawn.Select(d => d.StationName).ShouldBe(["cave.upper.1", "cave.north.low.1", "cave.a.5"]);
        read.StationTexts.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Side passage", "1")] // Two surveys of that title have a station 1.
    [InlineData("Upper series", "99")]
    [InlineData("Elsewhere", "1")]
    [InlineData("Upper series", "")]
    public void A_station_that_is_not_exactly_one_is_not_guessed(string survey, string station) =>
        DrawnLeads.Read([Row("a", survey, station)], Export, Stations).Drawn.ShouldHaveSingleItem().StationName.ShouldBeNull();

    [Fact]
    public void A_model_that_starts_at_one_survey_names_its_stations_from_there()
    {
        ListedStation[] stations = [new("upper.1", "upper", false), new("low.1", null, false)];

        DrawnLeads.Read([Row("a", "Upper series", "1"), Row("b", "low.north.cave", "1")], Export, stations)
            .Drawn.Select(d => d.StationName).ShouldBe(["upper.1", "low.1"]);
    }

    [Fact]
    public void The_flagged_stations_own_rows_at_the_end_are_not_drawn_leads()
    {
        var read = DrawnLeads.Read(
            [
                Row("drawn at a plain station", "Upper series", "1"),
                Row("drawn at a flagged one", "Upper series", "2"),
                Row("said of the station", "Upper series", "2"),
                Row("said of the other", "Upper series", "3"),
            ],
            Export,
            Stations);

        read.Drawn.Select(d => d.Text).ShouldBe(["drawn at a plain station", "drawn at a flagged one"]);
        read.StationTexts.ShouldBe(new Dictionary<string, string>
        {
            ["cave.upper.2"] = "said of the station",
            ["cave.upper.3"] = "said of the other",
        }, ignoreOrder: true);
    }

    [Fact]
    public void One_way_on_drawn_on_the_plan_and_on_the_elevation_is_one_lead()
    {
        var read = DrawnLeads.Read(
            [Row("a", "Upper series", "1"), Row("a", "Upper series", "1"), Row("a", "low.north.cave", "1")], Export, Stations);

        read.Drawn.Count.ShouldBe(2);
    }

    [Fact]
    public void The_same_text_at_the_same_station_is_the_same_lead()
    {
        KeptDrawnLead[] kept = [Kept("a", "s1"), Kept("a", "s2"), Kept("b", "s1")];

        DrawnLeads.Match([Drawn("b", "s1"), Drawn("a", "s2"), Drawn("a", "s1")], kept)
            .ShouldBe(new Dictionary<int, Guid> { [0] = kept[2].Id, [1] = kept[1].Id, [2] = kept[0].Id }, ignoreOrder: true);
    }

    [Fact]
    public void A_lead_whose_nearest_station_changed_is_the_same_when_its_survey_has_that_text_once()
    {
        var kept = Kept("a", "s1");

        DrawnLeads.Match([Drawn("a", "s9")], [kept])[0].ShouldBe(kept.Id);
        DrawnLeads.Match([Drawn("a", null)], [kept])[0].ShouldBe(kept.Id);
        DrawnLeads.Match([Drawn("a", "s8"), Drawn("a", "s9")], [kept]).ShouldBeEmpty();
        DrawnLeads.Match([Drawn("a", "s9")], [kept, Kept("a", "s2")]).ShouldBeEmpty();
        DrawnLeads.Match([Drawn("a", "s9") with { Survey = "Other" }], [kept]).ShouldBeEmpty();
    }

    [Fact]
    public void A_changed_text_is_a_new_lead() =>
        DrawnLeads.Match([Drawn("a, dug", "s1")], [Kept("a", "s1")]).ShouldBeEmpty();

    [Fact]
    public void A_row_somebody_decided_about_is_found_before_an_undecided_twin()
    {
        var open = Kept("a", "s1");
        var decided = Kept("a", "s1") with { Decided = true };

        DrawnLeads.Match([Drawn("a", "s1")], [open, decided])[0].ShouldBe(decided.Id);
    }

    [Fact]
    public void A_lead_with_no_station_is_found_again_beside_one_of_the_same_words_that_is_gone()
    {
        var gone = Kept("a", "s1") with { Decided = true };
        var open = Kept("a", null);

        DrawnLeads.Match([Drawn("a", null)], [gone, open])[0].ShouldBe(open.Id);
    }

    private static DrawnLead Drawn(string text, string? station) => new(text, null, "Upper", station);

    private static KeptDrawnLead Kept(string text, string? station) => new(Guid.CreateVersion7(), false, text, "Upper", station);
}
